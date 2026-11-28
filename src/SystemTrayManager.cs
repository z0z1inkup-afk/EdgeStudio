using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;

namespace SteamEdgeHide;

public sealed class TrayIconInfo
{
    public required string ProcessName { get; init; }
    public required string DisplayText { get; init; }
    public required uint Pid { get; init; }
    public required IntPtr OwnerHwnd { get; init; }
    public required uint UId { get; init; }
    public required int CommandId { get; init; }
    public required IntPtr Toolbar { get; init; }
    public bool InOverflow { get; init; }
    public bool IsHidden { get; init; }
    public int IconWidth { get; init; }
    public int IconHeight { get; init; }
    public byte[]? IconBgra { get; init; }
}

/// <summary>
/// 系统托盘图标深度隐藏引擎。
/// 防误报设计：不注入 explorer、不写入远程内存、不创建远程线程、不安装全局钩子；
/// 读取列表仅以 VM_OPERATION|VM_READ 只读打开 explorer（TB_GETBUTTON 需要的标准做法）并立即释放句柄；
/// 隐藏/恢复统一走微软公开接口 Shell_NotifyIcon(NIM_MODIFY, NIS_HIDDEN)，TB_HIDEBUTTON 仅作兜底。
/// 未启用深度隐藏时不轮询、不持有任何句柄。
/// </summary>
public sealed class SystemTrayManager : IDisposable
{
    private const uint TB_HIDEBUTTON = 0x0404;
    private const uint TB_GETBUTTON = 0x0417;
    private const uint TB_BUTTONCOUNT = 0x0418;
    private const byte TBSTATE_HIDDEN = 0x08;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIF_STATE = 0x00000008;
    private const uint NIS_HIDDEN = 0x00000001;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint MEM_COMMIT_RESERVE = 0x3000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;

    private sealed record HiddenEntry(string Proc, IntPtr Toolbar, int Cmd, bool ViaToolbar);

    private static readonly object s_gate = new();
    private static readonly Dictionary<(long Hwnd, uint UId), HiddenEntry> s_hidden = [];

    private readonly Func<TrayDeepHideSettings> _getSettings;
    private readonly DispatcherQueueTimer _pollTimer;
    private bool _disposed;

    public static int HiddenProcessCount
    {
        get
        {
            lock (s_gate)
            {
                return s_hidden.Values.Select(v => v.Proc).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            }
        }
    }

    public SystemTrayManager(DispatcherQueue dispatcherQueue, Func<TrayDeepHideSettings> getSettings)
    {
        _getSettings = getSettings;
        _pollTimer = dispatcherQueue.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromMilliseconds(2000);
        _pollTimer.Tick += (_, _) => OnPoll();
    }

    /// <summary>按当前配置对齐托盘图标状态：启用则隐藏名单内软件并开始低频巡检；否则还原并停止巡检。</summary>
    public void Reconcile()
    {
        if (_disposed) return;

        var s = _getSettings();
        var names = new HashSet<string>(s.ProcessNames, StringComparer.OrdinalIgnoreCase);
        if (!s.Enabled || names.Count == 0)
        {
            _pollTimer.Stop();
            RestoreAllStatic();
            return;
        }

        RestoreNotIn(names);
        ApplyHiding(names);
        if (!_pollTimer.IsRunning)
        {
            _pollTimer.Start();
        }
    }

    private void OnPoll()
    {
        if (_disposed) return;
        var s = _getSettings();
        if (!s.Enabled || s.ProcessNames.Count == 0)
        {
            _pollTimer.Stop();
            return;
        }

        // 目标软件重启 / explorer 重启后会重新注册图标并丢失隐藏状态，这里低频重新应用
        ApplyHiding(new HashSet<string>(s.ProcessNames, StringComparer.OrdinalIgnoreCase));
    }

    public void RestoreAll()
    {
        _pollTimer.Stop();
        RestoreAllStatic();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();
        RestoreAllStatic();
    }

    // ───────────────────────── 枚举 ─────────────────────────

    public static List<TrayIconInfo> EnumerateIcons(bool withIcons)
    {
        var list = new List<TrayIconInfo>();
        try
        {
            ReadToolbar(FindUserToolbar(), inOverflow: false, withIcons, list);
            ReadToolbar(FindOverflowToolbar(), inOverflow: true, withIcons, list);
        }
        catch
        {
            // explorer 异常或权限不足时返回已读取部分
        }
        return list;
    }

    private static IntPtr FindUserToolbar()
    {
        IntPtr tray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return IntPtr.Zero;
        IntPtr notify = NativeMethods.FindWindowExW(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify == IntPtr.Zero) return IntPtr.Zero;
        IntPtr pager = NativeMethods.FindWindowExW(notify, IntPtr.Zero, "SysPager", null);
        return pager != IntPtr.Zero
            ? NativeMethods.FindWindowExW(pager, IntPtr.Zero, "ToolbarWindow32", null)
            : NativeMethods.FindWindowExW(notify, IntPtr.Zero, "ToolbarWindow32", null);
    }

    private static IntPtr FindOverflowToolbar()
    {
        IntPtr ov = NativeMethods.FindWindowW("NotifyIconOverflowWindow", null);
        return ov == IntPtr.Zero
            ? IntPtr.Zero
            : NativeMethods.FindWindowExW(ov, IntPtr.Zero, "ToolbarWindow32", null);
    }

    private static bool SendTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result) =>
        NativeMethods.SendMessageTimeoutW(hwnd, msg, wParam, lParam, NativeMethods.SMTO_ABORTIFHUNG, 250, out result) != IntPtr.Zero;

    private static void ReadToolbar(IntPtr toolbar, bool inOverflow, bool withIcons, List<TrayIconInfo> output)
    {
        if (toolbar == IntPtr.Zero) return;
        if (!SendTimeout(toolbar, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero, out IntPtr cntPtr)) return;

        int count = cntPtr.ToInt32();
        if (count <= 0 || count > 512) return;

        NativeMethods.GetWindowThreadProcessId(toolbar, out uint explorerPid);
        IntPtr hProc = NativeMethods.OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ, false, explorerPid);
        if (hProc == IntPtr.Zero) return;

        IntPtr remote = IntPtr.Zero;
        uint selfPid = (uint)Environment.ProcessId;
        try
        {
            remote = Win32.VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)64, MEM_COMMIT_RESERVE, PAGE_READWRITE);
            if (remote == IntPtr.Zero) return;

            var tbBuf = new byte[32];
            var tdBuf = new byte[48];

            for (int i = 0; i < count; i++)
            {
                if (!SendTimeout(toolbar, TB_GETBUTTON, (IntPtr)i, remote, out IntPtr okPtr) || okPtr == IntPtr.Zero)
                    break;
                if (!Win32.ReadProcessMemory(hProc, remote, tbBuf, 32, out _))
                    continue;

                int cmdId = BitConverter.ToInt32(tbBuf, 4);
                byte fsState = tbBuf[8];
                long dwData = BitConverter.ToInt64(tbBuf, 16);
                long iString = BitConverter.ToInt64(tbBuf, 24);
                if (dwData == 0) continue;
                if (!Win32.ReadProcessMemory(hProc, (IntPtr)dwData, tdBuf, 48, out _))
                    continue;

                long ownerHwnd = BitConverter.ToInt64(tdBuf, 0);
                uint uid = BitConverter.ToUInt32(tdBuf, 8);
                long hIconRaw = BitConverter.ToInt64(tdBuf, 24);
                if (ownerHwnd == 0 || !NativeMethods.IsWindow((IntPtr)ownerHwnd)) continue;

                NativeMethods.GetWindowThreadProcessId((IntPtr)ownerHwnd, out uint ownerPid);
                if (ownerPid == 0 || ownerPid == selfPid) continue;

                string? proc = NativeMethods.GetProcessExeName(ownerPid);
                if (string.IsNullOrWhiteSpace(proc))
                {
                    try { proc = System.Diagnostics.Process.GetProcessById((int)ownerPid).ProcessName; }
                    catch { proc = null; }
                }
                if (string.IsNullOrWhiteSpace(proc)) continue;
                // 系统自带图标（音量/网络/电量/时钟等）归 explorer 所有，不在接管范围内
                if (string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase)) continue;

                bool hiddenState = (fsState & TBSTATE_HIDDEN) != 0;
                bool ours;
                lock (s_gate)
                {
                    ours = s_hidden.ContainsKey((ownerHwnd, uid));
                }
                // 软件自身设为隐藏的图标不在列表中展示，避免误认
                if (hiddenState && !ours) continue;

                string tip = string.Empty;
                if (iString > 65536)
                {
                    tip = ReadWideString(hProc, (IntPtr)iString);
                }
                tip = tip.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (tip.Length > 80) tip = tip[..80];

                int iw = 0, ih = 0;
                byte[]? bgra = null;
                if (withIcons)
                {
                    TryGetIconPixels(new IntPtr(hIconRaw), ownerPid, out iw, out ih, out bgra);
                }

                output.Add(new TrayIconInfo
                {
                    ProcessName = proc,
                    DisplayText = string.IsNullOrWhiteSpace(tip) ? proc : tip,
                    Pid = ownerPid,
                    OwnerHwnd = (IntPtr)ownerHwnd,
                    UId = uid,
                    CommandId = cmdId,
                    Toolbar = toolbar,
                    InOverflow = inOverflow,
                    IsHidden = hiddenState,
                    IconWidth = iw,
                    IconHeight = ih,
                    IconBgra = bgra
                });
            }
        }
        finally
        {
            if (remote != IntPtr.Zero)
            {
                Win32.VirtualFreeEx(hProc, remote, UIntPtr.Zero, MEM_RELEASE);
            }
            NativeMethods.CloseHandle(hProc);
        }
    }

    private static string ReadWideString(IntPtr hProc, IntPtr address)
    {
        // 提示文本可能紧贴页尾，逐级缩小读取长度避免整体失败
        foreach (int size in new[] { 512, 256, 128, 64 })
        {
            var buf = new byte[size];
            if (Win32.ReadProcessMemory(hProc, address, buf, size, out _))
            {
                string s = Encoding.Unicode.GetString(buf);
                int nul = s.IndexOf('\0');
                return nul >= 0 ? s[..nul] : s;
            }
        }
        return string.Empty;
    }

    // ───────────────────────── 隐藏 / 恢复 ─────────────────────────

    private static void ApplyHiding(HashSet<string> names)
    {
        foreach (var icon in EnumerateIcons(withIcons: false))
        {
            if (icon.IsHidden || !names.Contains(icon.ProcessName)) continue;

            bool viaToolbar = false;
            if (!SetIconHidden(icon.OwnerHwnd, icon.UId, hidden: true))
            {
                // 个别以 GUID 注册的图标无法按 uID 定位，退回工具栏消息
                SendTimeout(icon.Toolbar, TB_HIDEBUTTON, (IntPtr)icon.CommandId, (IntPtr)1, out _);
                viaToolbar = true;
            }

            lock (s_gate)
            {
                s_hidden[(icon.OwnerHwnd.ToInt64(), icon.UId)] =
                    new HiddenEntry(icon.ProcessName, icon.Toolbar, icon.CommandId, viaToolbar);
            }
        }
    }

    private static bool SetIconHidden(IntPtr hwnd, uint uid, bool hidden)
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = hwnd,
            uID = uid,
            uFlags = NIF_STATE,
            dwState = hidden ? NIS_HIDDEN : 0u,
            dwStateMask = NIS_HIDDEN,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
        return Win32.Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    private static void RestoreEntry((long Hwnd, uint UId) key, HiddenEntry entry)
    {
        if (entry.ViaToolbar)
        {
            if (NativeMethods.IsWindow(entry.Toolbar))
            {
                SendTimeout(entry.Toolbar, TB_HIDEBUTTON, (IntPtr)entry.Cmd, IntPtr.Zero, out _);
            }
            return;
        }

        IntPtr hwnd = (IntPtr)key.Hwnd;
        if (NativeMethods.IsWindow(hwnd))
        {
            SetIconHidden(hwnd, key.UId, hidden: false);
        }
    }

    private static void RestoreNotIn(HashSet<string> keepNames)
    {
        List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> toRestore;
        lock (s_gate)
        {
            toRestore = s_hidden
                .Where(kv => !keepNames.Contains(kv.Value.Proc))
                .Select(kv => (kv.Key, kv.Value))
                .ToList();
            foreach (var (key, _) in toRestore)
            {
                s_hidden.Remove(key);
            }
        }

        foreach (var (key, entry) in toRestore)
        {
            RestoreEntry(key, entry);
        }
    }

    /// <summary>还原所有由本程序隐藏的托盘图标（退出 / 异常 / 注销兜底均可调用，线程安全、可重复调用）。</summary>
    public static void RestoreAllStatic()
    {
        List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> all;
        lock (s_gate)
        {
            if (s_hidden.Count == 0) return;
            all = s_hidden.Select(kv => (kv.Key, kv.Value)).ToList();
            s_hidden.Clear();
        }

        foreach (var (key, entry) in all)
        {
            try { RestoreEntry(key, entry); }
            catch { }
        }
    }

    // ───────────────────────── 图标像素提取 ─────────────────────────

    private static bool TryGetIconPixels(IntPtr hIcon, uint ownerPid, out int w, out int h, out byte[]? bgra)
    {
        w = h = 0;
        bgra = null;

        if (hIcon != IntPtr.Zero && TryIconToBgra(hIcon, out w, out h, out bgra))
            return true;

        // 回退：读取软件 exe 自带的小图标
        string? path = NativeMethods.GetProcessFullPath(ownerPid);
        if (string.IsNullOrWhiteSpace(path)) return false;

        var small = new IntPtr[1];
        try
        {
            if (Win32.ExtractIconExW(path, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
            {
                return TryIconToBgra(small[0], out w, out h, out bgra);
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            if (small[0] != IntPtr.Zero) Win32.DestroyIcon(small[0]);
        }
        return false;
    }

    private static bool TryIconToBgra(IntPtr hIcon, out int w, out int h, out byte[]? bgra)
    {
        w = h = 0;
        bgra = null;
        if (!Win32.GetIconInfo(hIcon, out ICONINFO ii)) return false;

        try
        {
            if (ii.hbmColor == IntPtr.Zero) return false;
            if (Win32.GetObjectW(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0) return false;

            w = bm.bmWidth;
            h = bm.bmHeight;
            if (w <= 0 || h <= 0 || w > 256 || h > 256) return false;

            byte[]? pixels = ReadBits(ii.hbmColor, w, h);
            if (pixels == null) return false;

            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0) { hasAlpha = true; break; }
            }

            if (!hasAlpha)
            {
                byte[]? mask = ii.hbmMask != IntPtr.Zero ? ReadBits(ii.hbmMask, w, h) : null;
                for (int i = 0; i < w * h; i++)
                {
                    bool opaque = mask == null || mask[i * 4] == 0;
                    pixels[i * 4 + 3] = (byte)(opaque ? 255 : 0);
                    if (!opaque)
                    {
                        pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = 0;
                    }
                }
            }
            else
            {
                // 若存在颜色分量大于 alpha 的像素，说明数据是非预乘的，统一转成预乘 BGRA 供 WinUI 使用
                bool straight = false;
                for (int i = 0; i < w * h; i++)
                {
                    byte a = pixels[i * 4 + 3];
                    if (pixels[i * 4] > a || pixels[i * 4 + 1] > a || pixels[i * 4 + 2] > a)
                    {
                        straight = true;
                        break;
                    }
                }
                if (straight)
                {
                    for (int i = 0; i < w * h; i++)
                    {
                        int a = pixels[i * 4 + 3];
                        pixels[i * 4] = (byte)(pixels[i * 4] * a / 255);
                        pixels[i * 4 + 1] = (byte)(pixels[i * 4 + 1] * a / 255);
                        pixels[i * 4 + 2] = (byte)(pixels[i * 4 + 2] * a / 255);
                    }
                }
            }

            bgra = pixels;
            return true;
        }
        finally
        {
            if (ii.hbmColor != IntPtr.Zero) Win32.DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) Win32.DeleteObject(ii.hbmMask);
        }
    }

    private static byte[]? ReadBits(IntPtr hbm, int w, int h)
    {
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };
        var buf = new byte[w * h * 4];
        IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            int lines = Win32.GetDIBits(hdc, hbm, 0, (uint)h, buf, ref bi, 0);
            return lines == 0 ? null : buf;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    // ───────────────────────── Win32 互操作（仅限本类使用） ─────────────────────────

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    private static class Win32
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out IntPtr lpNumberOfBytesRead);

        [DllImport("user32.dll")]
        public static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

        [DllImport("gdi32.dll")]
        public static extern int GetObjectW(IntPtr h, int c, out BITMAP pv);

        [DllImport("gdi32.dll")]
        public static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr ho);
    }
}
