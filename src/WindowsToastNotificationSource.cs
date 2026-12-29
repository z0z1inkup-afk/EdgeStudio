using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace SteamEdgeHide;

internal readonly record struct ToastNotificationItem(
    string AppKey,
    string PrimaryId,
    string SenderName,
    string MessagePreview,
    DateTime ReceivedAt);

/// <summary>
/// Windows 系统通知数据库（wpndatabase.db）零依赖只读增量监听源。
/// - 复用系统自带 winsqlite3.dll，零第三方 NuGet、零提权、绿色免安装；
/// - 文件元数据（LastWriteTimeUtc / Length）门控：无新写入时 0 SQLite I/O；
/// - 首轮仅建立 [Order] 水位基线，绝不补发历史通知。
/// </summary>
internal sealed class WindowsToastNotificationSource : IDisposable
{
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_OPEN_READONLY = 0x00000001;
    private const int SQLITE_OPEN_URI = 0x00000040;

    private readonly string _dbPath;
    private readonly string _walPath;
    private readonly string _dbUri;

    private bool _baselineReady;
    private long _lastSeenOrder;
    private long _lastDbWriteTicks;
    private long _lastDbLength = -1;
    private long _lastWalWriteTicks;
    private long _lastWalLength = -1;
    private bool _disposed;

    public bool IsAvailable { get; private set; }

    public WindowsToastNotificationSource()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _dbPath = Path.Combine(localAppData, "Microsoft", "Windows", "Notifications", "wpndatabase.db");
        _walPath = _dbPath + "-wal";
        _dbUri = "file:" + _dbPath.Replace('\\', '/') + "?mode=ro";
    }

    public IReadOnlyList<ToastNotificationItem> PollNewToasts()
    {
        if (_disposed || !File.Exists(_dbPath))
        {
            IsAvailable = false;
            return [];
        }

        try
        {
            var dbInfo = new FileInfo(_dbPath);
            long dbTicks = dbInfo.LastWriteTimeUtc.Ticks;
            long dbLen = dbInfo.Length;

            long walTicks = 0;
            long walLen = -1;
            if (File.Exists(_walPath))
            {
                var walInfo = new FileInfo(_walPath);
                walTicks = walInfo.LastWriteTimeUtc.Ticks;
                walLen = walInfo.Length;
            }

            if (_baselineReady &&
                dbTicks == _lastDbWriteTicks &&
                dbLen == _lastDbLength &&
                walTicks == _lastWalWriteTicks &&
                walLen == _lastWalLength)
            {
                return [];
            }

            _lastDbWriteTicks = dbTicks;
            _lastDbLength = dbLen;
            _lastWalWriteTicks = walTicks;
            _lastWalLength = walLen;
        }
        catch
        {
            return [];
        }

        IntPtr db = IntPtr.Zero;
        try
        {
            byte[] uriBytes = ToNullTerminatedUtf8(_dbUri);
            int openRc = sqlite3_open_v2(uriBytes, out db, SQLITE_OPEN_READONLY | SQLITE_OPEN_URI, IntPtr.Zero);
            if (openRc != SQLITE_OK || db == IntPtr.Zero)
            {
                IsAvailable = false;
                return [];
            }

            sqlite3_busy_timeout(db, 250);
            IsAvailable = true;

            if (!_baselineReady)
            {
                if (TryReadMaxOrder(db, out long maxOrder))
                {
                    _lastSeenOrder = maxOrder;
                    _baselineReady = true;
                }
                return [];
            }

            const string sql = """
                SELECT n.[Order], n.ArrivalTime, h.PrimaryId, n.Payload
                FROM Notification n
                LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId
                WHERE n.[Order] > ?1 AND n.Type IN ('toast', 'toastCondensed')
                ORDER BY n.[Order] ASC
                LIMIT 32
                """;

            byte[] sqlBytes = ToNullTerminatedUtf8(sql);
            int prepRc = sqlite3_prepare_v2(db, sqlBytes, -1, out IntPtr stmt, IntPtr.Zero);
            if (prepRc != SQLITE_OK || stmt == IntPtr.Zero)
                return [];

            List<ToastNotificationItem>? results = null;
            try
            {
                sqlite3_bind_int64(stmt, 1, _lastSeenOrder);

                while (sqlite3_step(stmt) == SQLITE_ROW)
                {
                    long order = sqlite3_column_int64(stmt, 0);
                    if (order > _lastSeenOrder)
                        _lastSeenOrder = order;

                    long arrivalFileTime = sqlite3_column_int64(stmt, 1);
                    IntPtr primaryIdPtr = sqlite3_column_text(stmt, 2);
                    string primaryId = primaryIdPtr != IntPtr.Zero ? (Marshal.PtrToStringUTF8(primaryIdPtr) ?? "") : "";

                    string appKey = MapPrimaryIdToAppKey(primaryId);
                    if (string.IsNullOrEmpty(appKey))
                        continue;

                    string xmlText = ReadBlobAsUtf8(stmt, 3);
                    if (string.IsNullOrWhiteSpace(xmlText))
                        continue;

                    var (sender, preview) = ParseToastXml(xmlText);
                    if (string.IsNullOrWhiteSpace(sender) && string.IsNullOrWhiteSpace(preview))
                        continue;

                    DateTime receivedAt = DateTime.Now;
                    if (arrivalFileTime > 0)
                    {
                        try
                        {
                            receivedAt = DateTime.FromFileTimeUtc(arrivalFileTime).ToLocalTime();
                        }
                        catch { }
                    }

                    results ??= new List<ToastNotificationItem>(4);
                    results.Add(new ToastNotificationItem(
                        appKey,
                        primaryId,
                        string.IsNullOrWhiteSpace(sender) ? appKey : sender,
                        string.IsNullOrWhiteSpace(preview) ? "发来一条新消息" : preview,
                        receivedAt));
                }
            }
            finally
            {
                sqlite3_finalize(stmt);
            }

            return results ?? (IReadOnlyList<ToastNotificationItem>)[];
        }
        catch
        {
            return [];
        }
        finally
        {
            if (db != IntPtr.Zero)
            {
                try { sqlite3_close(db); } catch { }
            }
        }
    }

    public static string MapPrimaryIdToAppKey(string? primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId))
            return "";

        string id = primaryId.Trim();
        string low = id.ToLowerInvariant();

        if (low.Contains("weixinshare"))
            return "";
        if (low.Contains("weixin") || low.Contains("wechat"))
            return "wechat";
        if (low.Equals("qq") || low.Contains("tencent.qq") || low.Contains("qqnt"))
            return "qq";
        if (low.Contains("wxwork") || low.Contains("wecom"))
            return "wecom";
        if (low.Contains("dingtalk"))
            return "dingtalk";
        if (low.Contains("feishu") || low.Contains("lark"))
            return "feishu";
        if (low.Equals("tim") || low.Contains("tencent.tim") || low.Contains("\\tim.exe"))
            return "tim";
        if (low.Contains("telegram"))
            return "telegram";
        if (low.Contains("discord"))
            return "discord";

        return "";
    }

    private static (string Sender, string Preview) ParseToastXml(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml, LoadOptions.None);
            var texts = doc.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "text", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value?.Trim() ?? "")
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            if (texts.Count == 0)
                return ("", "");
            if (texts.Count == 1)
                return ("", texts[0]);

            string sender = texts[0];
            string preview = string.Join(" · ", texts.Skip(1));
            return (sender, preview);
        }
        catch
        {
            return ("", "");
        }
    }

    private static bool TryReadMaxOrder(IntPtr db, out long maxOrder)
    {
        maxOrder = 0;
        byte[] sqlBytes = ToNullTerminatedUtf8("SELECT COALESCE(MAX([Order]), 0) FROM Notification");
        if (sqlite3_prepare_v2(db, sqlBytes, -1, out IntPtr stmt, IntPtr.Zero) != SQLITE_OK || stmt == IntPtr.Zero)
            return false;
        try
        {
            if (sqlite3_step(stmt) == SQLITE_ROW)
            {
                maxOrder = sqlite3_column_int64(stmt, 0);
                return true;
            }
            return false;
        }
        finally
        {
            sqlite3_finalize(stmt);
        }
    }

    private static string ReadBlobAsUtf8(IntPtr stmt, int col)
    {
        int len = sqlite3_column_bytes(stmt, col);
        if (len <= 0)
            return "";
        IntPtr ptr = sqlite3_column_blob(stmt, col);
        if (ptr == IntPtr.Zero)
            return "";
        byte[] buf = new byte[len];
        Marshal.Copy(ptr, buf, 0, len);
        return Encoding.UTF8.GetString(buf).Trim('\0', ' ', '\r', '\n');
    }

    private static byte[] ToNullTerminatedUtf8(string s)
    {
        int byteCount = Encoding.UTF8.GetByteCount(s);
        byte[] bytes = new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, bytes, 0);
        bytes[byteCount] = 0;
        return bytes;
    }

    public void Dispose()
    {
        _disposed = true;
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filenameUtf8, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sqlUtf8, int nByte, out IntPtr ppStmt, IntPtr pzTail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);
}
