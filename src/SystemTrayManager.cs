using System.Collections.Concurrent;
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
    public Guid GuidItem { get; init; }
    public uint? RealUId { get; init; }
    public bool InOverflow { get; init; }
    public bool IsHidden { get; init; }
    public int IconWidth { get; init; }
    public int IconHeight { get; init; }
    public byte[]? IconBgra { get; init; }
    public uint CallbackMessage { get; init; }
    public uint IconVersion { get; init; }
    public string ExePath { get; init; } = "";
    internal IntPtr RawHIcon { get; init; }

    // 统一抽象字段别名，便于跨版本调用方读取
    public IntPtr hWnd => OwnerHwnd;
    public uint uID => UId;
    public string IconName => DisplayText;
}

public sealed record SecondaryTrayItem(
    string ProcessName,
    string DisplayName,
    string Tooltip,
    string ExePath,
    uint Pid,
    IntPtr OwnerHwnd,
    uint UId,
    Guid GuidItem,
    IntPtr Toolbar,
    int CommandId,
    bool ViaToolbar,
    bool InOverflow,
    uint CallbackMessage,
    uint IconVersion,
    int IconWidth,
    int IconHeight,
    byte[]? IconBgra,
    bool IsRunning,
    bool IsTemporarilyReleased,
    uint? RealUId = null);

public interface ITrayIconEnumerator
{
    IEnumerable<TrayIconInfo> GetTrayIcons(bool withIcons = true, IReadOnlySet<string>? processFilter = null);
}

/// <summary>
/// Windows 10（及早期 Build &lt; 22621）系统托盘图标枚举器：
/// 只读读取 SysPager / NotifyIconOverflowWindow 下 ToolbarWindow32 与 TBBUTTON 元数据并即时释放句柄。
/// </summary>
public sealed class Win10TrayEnumerator : ITrayIconEnumerator
{
    private const uint TB_BUTTONCOUNT = 0x0418;
    private const uint TB_GETBUTTON = 0x0417;
    private const byte TBSTATE_HIDDEN = 0x08;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint MEM_COMMIT_RESERVE = 0x3000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const int TrayDataFullReadSize = 0x460;
    private const int TrayDataGuidOffset = 0x444;
    private const uint NIS_HIDDEN = 0x00000001;

    public IEnumerable<TrayIconInfo> GetTrayIcons(bool withIcons = true, IReadOnlySet<string>? processFilter = null)
    {
        var list = new List<TrayIconInfo>();
        try
        {
            ReadToolbar(FindUserToolbar(), inOverflow: false, withIcons, processFilter, list);
            ReadToolbar(FindOverflowToolbar(), inOverflow: true, withIcons, processFilter, list);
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

    private static void ReadToolbar(IntPtr toolbar, bool inOverflow, bool withIcons, IReadOnlySet<string>? processFilter, List<TrayIconInfo> output)
    {
        if (toolbar == IntPtr.Zero) return;
        if (!SystemTrayManager.SendTimeout(toolbar, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero, out IntPtr cntPtr)) return;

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
            var tdBuf = new byte[TrayDataFullReadSize];
            var strBuf = new byte[512];

            for (int i = 0; i < count; i++)
            {
                if (!SystemTrayManager.SendTimeout(toolbar, TB_GETBUTTON, (IntPtr)i, remote, out IntPtr okPtr) || okPtr == IntPtr.Zero)
                    break;
                if (!Win32.ReadProcessMemory(hProc, remote, tbBuf, 32, out _))
                    continue;

                int cmdId = BitConverter.ToInt32(tbBuf, 4);
                byte fsState = tbBuf[8];
                long dwData = BitConverter.ToInt64(tbBuf, 16);
                long iString = BitConverter.ToInt64(tbBuf, 24);
                if (dwData == 0) continue;

                int tdReadLen = 0;
                if (Win32.ReadProcessMemory(hProc, (IntPtr)dwData, tdBuf, TrayDataFullReadSize, out _))
                {
                    tdReadLen = TrayDataFullReadSize;
                }
                else if (Win32.ReadProcessMemory(hProc, (IntPtr)dwData, tdBuf, 48, out _))
                {
                    tdReadLen = 48;
                }
                else
                {
                    continue;
                }

                long ownerHwnd = BitConverter.ToInt64(tdBuf, 0);
                uint uid = BitConverter.ToUInt32(tdBuf, 8);
                uint callbackMsg = BitConverter.ToUInt32(tdBuf, 12);
                uint dwState = BitConverter.ToUInt32(tdBuf, 16);
                uint iconVer = BitConverter.ToUInt32(tdBuf, 20);
                if (iconVer > 4) iconVer = 0;
                long hIconRaw = BitConverter.ToInt64(tdBuf, 24);
                if (ownerHwnd == 0 || !NativeMethods.IsWindow((IntPtr)ownerHwnd)) continue;

                NativeMethods.GetWindowThreadProcessId((IntPtr)ownerHwnd, out uint ownerPid);
                if (ownerPid == 0 || ownerPid == selfPid) continue;

                string? proc = SystemTrayManager.ResolveProcessName(ownerPid);
                if (string.IsNullOrWhiteSpace(proc)) continue;
                // 系统自带图标（音量/网络/电量/时钟等）归 explorer 所有，不在接管范围内
                if (string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase)) continue;
                if (processFilter != null && !processFilter.Contains(proc)) continue;

                Guid guidItem = TryExtractVerifiedGuid(tdBuf, tdReadLen, (IntPtr)ownerHwnd, uid, dwState);
                bool hiddenState = (fsState & TBSTATE_HIDDEN) != 0;
                bool ours = SystemTrayManager.IsHiddenByUs((IntPtr)ownerHwnd, uid, guidItem);
                // 软件自身设为隐藏的图标不在列表中展示，避免误认
                if (hiddenState && !ours) continue;

                string tip = string.Empty;
                if (iString > 65536)
                {
                    tip = ReadWideString(hProc, (IntPtr)iString, strBuf);
                }
                tip = tip.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (tip.Length > 80) tip = tip[..80];

                string? exePath = NativeMethods.GetProcessFullPath(ownerPid);
                int iw = 0, ih = 0;
                byte[]? bgra = null;
                if (withIcons)
                {
                    SystemTrayManager.TryGetIconPixels(new IntPtr(hIconRaw), ownerPid, out iw, out ih, out bgra);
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
                    GuidItem = guidItem,
                    RealUId = guidItem != Guid.Empty ? uid : null,
                    InOverflow = inOverflow,
                    IsHidden = hiddenState,
                    IconWidth = iw,
                    IconHeight = ih,
                    IconBgra = bgra,
                    CallbackMessage = callbackMsg,
                    IconVersion = iconVer,
                    ExePath = exePath ?? "",
                    RawHIcon = new IntPtr(hIconRaw)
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

    private static readonly int[] s_tipReadSizes = [512, 256, 128, 64];

    private static string ReadWideString(IntPtr hProc, IntPtr address, byte[] buf)
    {
        // 提示文本可能紧贴页尾，逐级缩小读取长度避免整体失败；复用单缓冲区减少堆分配
        foreach (int size in s_tipReadSizes)
        {
            if (Win32.ReadProcessMemory(hProc, address, buf, size, out _))
            {
                string s = Encoding.Unicode.GetString(buf, 0, size);
                int nul = s.IndexOf('\0');
                return nul >= 0 ? s[..nul] : s;
            }
        }
        return string.Empty;
    }

    private static Guid TryExtractVerifiedGuid(byte[] tdBuf, int tdReadLen, IntPtr ownerHwnd, uint uid, uint dwState)
    {
        if (tdReadLen < TrayDataGuidOffset + 16)
            return Guid.Empty;

        Guid primary = new Guid(tdBuf.AsSpan(TrayDataGuidOffset, 16));
        if (primary != Guid.Empty && IsShellRectGuidValid(primary))
            return primary;

        // 跨 Win10 Build 兜底：若非隐藏状态且按 (ownerHwnd, uid) 查不到，说明可能是偏移漂移的 NIF_GUID 图标
        if ((dwState & NIS_HIDDEN) == 0 && !IsShellRectUidValid(ownerHwnd, uid))
        {
            int maxOffset = Math.Min(0x450, tdReadLen - 16);
            for (int offset = 0x420; offset <= maxOffset; offset += 4)
            {
                if (offset == TrayDataGuidOffset) continue;
                var span = tdBuf.AsSpan(offset, 16);
                bool allZero = true;
                for (int k = 0; k < 16; k++)
                {
                    if (span[k] != 0)
                    {
                        allZero = false;
                        break;
                    }
                }
                if (allZero) continue;

                Guid candidate = new Guid(span);
                if (IsShellRectGuidValid(candidate))
                    return candidate;
            }
        }

        return Guid.Empty;
    }

    private static bool IsShellRectGuidValid(Guid guidItem)
    {
        var identifier = new NativeMethods.NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONIDENTIFIER>(),
            hWnd = IntPtr.Zero,
            uID = 0u,
            guidItem = guidItem
        };
        // Win10 溢出区返回 S_FALSE (1)，外显区返回 S_OK (0)，无效返回 E_FAIL (< 0)
        return NativeMethods.Shell_NotifyIconGetRect(ref identifier, out _) >= 0;
    }

    private static bool IsShellRectUidValid(IntPtr ownerHwnd, uint uid)
    {
        var identifier = new NativeMethods.NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONIDENTIFIER>(),
            hWnd = ownerHwnd,
            uID = uid,
            guidItem = Guid.Empty
        };
        return NativeMethods.Shell_NotifyIconGetRect(ref identifier, out _) >= 0;
    }

    private static class Win32
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out IntPtr lpNumberOfBytesRead);
    }
}

/// <summary>
/// 系统托盘图标深度隐藏引擎。
/// 防误报设计：不注入 explorer、不写入远程内存、不创建远程线程、不安装全局钩子；
/// 运行时按系统 Build 自动路由 Win10（ToolbarWindow32）与 Win11（UIA + Shell_NotifyIconGetRect 只读探测）枚举器；
/// 隐藏/恢复统一走微软公开接口 Shell_NotifyIcon(NIM_MODIFY, NIS_HIDDEN)，TB_HIDEBUTTON 仅作 Win10 兜底。
/// 未启用深度隐藏时不轮询、不持有任何句柄。
/// </summary>
public sealed class SystemTrayManager : IDisposable
{
    private const uint TB_HIDEBUTTON = 0x0404;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIF_STATE = 0x00000008;
    private const uint NIF_GUID = 0x00000020;
    private const uint NIS_HIDDEN = 0x00000001;

    internal sealed record HiddenEntry(
        string Proc,
        string DisplayText,
        uint Pid,
        IntPtr Toolbar,
        int Cmd,
        bool ViaToolbar,
        bool InOverflow,
        Guid GuidItem,
        string ExePath = "",
        uint CallbackMessage = 0,
        uint IconVersion = 0,
        int IconWidth = 0,
        int IconHeight = 0,
        byte[]? IconBgra = null,
        string FriendlyName = "",
        uint? RealUId = null);

    private static readonly object s_gate = new();
    private static readonly Dictionary<(long Hwnd, uint UId), HiddenEntry> s_hidden = [];
    private static readonly Dictionary<(long Hwnd, uint UId), HiddenEntry> s_tempReleasedAll = [];
    private static readonly Dictionary<(long Hwnd, uint UId), HiddenEntry> s_singleTempReleased = [];
    private static readonly HashSet<string> s_temporaryBypassProcesses = new(StringComparer.OrdinalIgnoreCase);
    private const long TrayDiagLogMaxBytes = 512 * 1024;
    private const long TrayDiagThrottleWindowMs = 60_000;
    private static readonly object s_diagLogFileGate = new();
    private static readonly Dictionary<string, string> s_lastModifyFailures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(string ProcessName, int ErrorCode), long> s_failureThrottleTicks = [];
    private const long FlickerDetectionWindowMs = 15_000;
    private const int FlickerReappearThreshold = 2;

    private sealed class FlickerTracker
    {
        public long LastHideTick;
        public long FirstReappearTick;
        public int ReappearCount;
    }

    private static readonly Dictionary<(long Hwnd, uint UId), FlickerTracker> s_flickerTrackers = [];
    private static readonly Dictionary<(long Hwnd, uint UId), string> s_antiFlickerSuppressed = [];
    private static bool s_tempReleaseAllActive;
    private static uint s_lastExplorerPid;

    public static string? LastModifyFailureReason { get; private set; }

    public static bool IsProcessAntiFlickerSuppressed(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        lock (s_gate)
        {
            PruneDeadAntiFlickerLocked();
            return s_antiFlickerSuppressed.Values.Any(p =>
                string.Equals(p, processName, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static string? GetAntiFlickerReason(string processName)
    {
        if (!IsProcessAntiFlickerSuppressed(processName)) return null;
        return "该软件持续自行重置托盘可见状态（如定时刷新温度/状态），已自动启用防闪烁保护并停止重复隐藏。";
    }

    public static IReadOnlyList<string> GetAllAntiFlickerSuppressedProcesses()
    {
        lock (s_gate)
        {
            PruneDeadAntiFlickerLocked();
            return s_antiFlickerSuppressed.Values
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public static bool ResetAntiFlickerForProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        bool hadAny;
        lock (s_gate)
        {
            PruneDeadAntiFlickerLocked();
            hadAny = s_antiFlickerSuppressed.Values.Any(p => string.Equals(p, processName, StringComparison.OrdinalIgnoreCase));
            ClearAntiFlickerForProcessLocked(processName);
        }
        App.Current?.TrayManager?.Reconcile();
        return hadAny;
    }

    private static void PruneDeadAntiFlickerLocked()
    {
        if (s_antiFlickerSuppressed.Count > 0)
        {
            var dead = s_antiFlickerSuppressed.Keys
                .Where(k => !NativeMethods.IsWindow((IntPtr)k.Hwnd))
                .ToList();
            foreach (var k in dead) s_antiFlickerSuppressed.Remove(k);
        }
        if (s_flickerTrackers.Count > 0)
        {
            var dead = s_flickerTrackers.Keys
                .Where(k => !NativeMethods.IsWindow((IntPtr)k.Hwnd))
                .ToList();
            foreach (var k in dead) s_flickerTrackers.Remove(k);
        }
    }

    private static void ClearAntiFlickerForProcessLocked(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        var suppressedKeys = s_antiFlickerSuppressed
            .Where(kv => string.Equals(kv.Value, processName, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in suppressedKeys)
        {
            s_antiFlickerSuppressed.Remove(k);
            s_flickerTrackers.Remove(k);
        }
    }

    public static event Action? HiddenStateChanged;
    public static bool IsTemporaryReleaseAllActive
    {
        get { lock (s_gate) return s_tempReleaseAllActive; }
    }

    // 22621 为 Windows 11 22H2 全面启用 XAML 任务栏/托盘的 Build 版本号
    private static readonly ITrayIconEnumerator s_enumerator =
        Environment.OSVersion.Version.Build >= 22621
            ? new Win11TrayEnumerator()
            : new Win10TrayEnumerator();

    private static volatile SystemTrayManager? s_activeInstance;
    private static readonly object s_taskbarRehideExecGate = new();

    private readonly DispatcherQueue _dispatcher;
    private readonly Func<TrayDeepHideSettings> _getSettings;
    private readonly ITrayIconEnumerator _enumerator;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly object _taskbarRehideCtsGate = new();
    private CancellationTokenSource? _taskbarRehideCts;
    private int _pollInFlight;
    private volatile bool _disposed;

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
        _dispatcher = dispatcherQueue;
        _getSettings = getSettings;
        _enumerator = s_enumerator;
        _pollTimer = dispatcherQueue.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromMilliseconds(6000);
        _pollTimer.Tick += (_, _) => OnPoll();
        s_activeInstance = this;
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
        if (!_pollTimer.IsRunning)
        {
            _pollTimer.Start();
        }

        if (_dispatcher.HasThreadAccess)
        {
            var namesCopy = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            _ = Task.Run(() =>
            {
                try
                {
                    if (!_disposed)
                        ApplyHiding(_enumerator, namesCopy);
                }
                catch { }
            });
        }
        else
        {
            ApplyHiding(_enumerator, names);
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

        // 单并发防重入：将跨进程 UIA 枚举与托盘隐藏卸载至后台 MTA 线程池，绝不阻塞 WinUI 3 UI 线程
        if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0)
            return;

        var namesCopy = new HashSet<string>(s.ProcessNames, StringComparer.OrdinalIgnoreCase);
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed) return;
                // 检测 explorer.exe 重启：重启后旧隐藏状态已失效，清空缓存以便重新隐藏
                CheckExplorerRestarted();
                if (_disposed) return;
                // 目标软件重启 / explorer 重启后会重新注册图标并丢失隐藏状态，这里低频重新应用
                ApplyHiding(_enumerator, namesCopy);
            }
            catch
            {
                // 防止后台未观察异常影响主进程
            }
            finally
            {
                Volatile.Write(ref _pollInFlight, 0);
            }
        });
    }

    public void RestoreAll()
    {
        _pollTimer.Stop();
        RestoreAllStatic();
    }

    public bool RestoreAllHiddenTrayIconsSync()
    {
        _pollTimer.Stop();
        return RestoreAllStatic();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(s_activeInstance, this))
        {
            s_activeInstance = null;
        }
        lock (_taskbarRehideCtsGate)
        {
            _taskbarRehideCts?.Cancel();
            _taskbarRehideCts?.Dispose();
            _taskbarRehideCts = null;
        }
        _pollTimer.Stop();
        RestoreAllStatic();
    }

    internal static void NotifyTaskbarCreated() => s_activeInstance?.ScheduleTaskbarCreatedRehide();

    private static bool IsAnyTemporaryReleaseActive()
    {
        lock (s_gate)
        {
            return s_tempReleaseAllActive ||
                   s_tempReleasedAll.Count > 0 ||
                   s_singleTempReleased.Count > 0;
        }
    }

    private static void NotifyHiddenStateChanged()
    {
        var handler = HiddenStateChanged;
        if (handler == null) return;

        var dispatcher = s_activeInstance?._dispatcher;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => HiddenStateChanged?.Invoke());
            return;
        }
        handler.Invoke();
    }

    internal void ScheduleTaskbarCreatedRehide()
    {
        if (_disposed) return;

        CancellationToken token;
        lock (_taskbarRehideCtsGate)
        {
            if (_disposed) return;
            _taskbarRehideCts?.Cancel();
            _taskbarRehideCts?.Dispose();
            _taskbarRehideCts = new CancellationTokenSource();
            token = _taskbarRehideCts.Token;
        }

        _ = Task.Run(() => RunTaskbarCreatedRehideAsync(token));
    }

    private async Task RunTaskbarCreatedRehideAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(1200, token).ConfigureAwait(false);
            ExecuteTaskbarCreatedRehidePass(token);

            await Task.Delay(1800, token).ConfigureAwait(false);
            ExecuteTaskbarCreatedRehidePass(token);
        }
        catch (OperationCanceledException)
        {
            // 防抖取消属正常流程
        }
        catch
        {
            // 防止后台未观察异常影响主进程
        }
    }

    private void ExecuteTaskbarCreatedRehidePass(CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested)
            return;

        TrayDeepHideSettings s = _getSettings();
        if (!s.Enabled || s.ProcessNames.Count == 0 || IsAnyTemporaryReleaseActive())
            return;

        lock (s_taskbarRehideExecGate)
        {
            if (_disposed || token.IsCancellationRequested)
                return;

            s = _getSettings();
            if (!s.Enabled || s.ProcessNames.Count == 0 || IsAnyTemporaryReleaseActive())
                return;

            var names = new HashSet<string>(s.ProcessNames, StringComparer.OrdinalIgnoreCase);

            CheckExplorerRestarted();

            List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> knownEntries;
            lock (s_gate)
            {
                PruneAndDeduplicateLocked(s_hidden);
                knownEntries = s_hidden
                    .Where(kv =>
                        names.Contains(kv.Value.Proc) &&
                        !s_temporaryBypassProcesses.Contains(kv.Value.Proc) &&
                        IsHiddenEntryAlive(kv.Key, kv.Value))
                    .Select(kv => (kv.Key, kv.Value))
                    .ToList();
            }

            foreach (var (key, entry) in knownEntries)
            {
                if (_disposed || token.IsCancellationRequested || IsAnyTemporaryReleaseActive())
                    return;

                try { RehideEntry(key, entry); }
                catch { }
            }

            if (_disposed || token.IsCancellationRequested || IsAnyTemporaryReleaseActive())
                return;

            ApplyHiding(_enumerator, names);
        }
    }

    // ───────────────────────── 枚举路由与快照缓存 ─────────────────────────

    private static readonly ConcurrentDictionary<string, (int W, int H, byte[]? Bgra)> s_exeIconPixelCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object s_enumCacheLock = new();
    private static List<TrayIconInfo>? s_cachedIconsWithPixels;
    private static long s_cachedIconsTick;
    private static int s_warmupInFlight;

    public static List<TrayIconInfo> EnumerateIcons(bool withIcons)
    {
        var list = s_enumerator.GetTrayIcons(withIcons).ToList();
        if (withIcons)
        {
            lock (s_enumCacheLock)
            {
                s_cachedIconsWithPixels = list;
                s_cachedIconsTick = Environment.TickCount64;
            }
        }
        return list;
    }

    /// <summary>
    /// 零 I/O、零枚举直接探测托盘内存缓存中已提取的进程预乘 BGRA 图标像素与可执行文件路径。
    /// </summary>
    public static bool TryPeekCachedProcessIcon(
        string processName,
        out int width,
        out int height,
        out byte[]? premultipliedBgra,
        out string? exePath)
    {
        width = 0;
        height = 0;
        premultipliedBgra = null;
        exePath = null;
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        lock (s_gate)
        {
            foreach (var dict in new[] { s_hidden, s_tempReleasedAll, s_singleTempReleased })
            {
                foreach (var entry in dict.Values)
                {
                    if (!string.Equals(entry.Proc, processName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(entry.ExePath))
                        exePath = entry.ExePath;
                    if (entry.IconBgra != null && entry.IconWidth > 0 && entry.IconHeight > 0)
                    {
                        width = entry.IconWidth;
                        height = entry.IconHeight;
                        premultipliedBgra = entry.IconBgra;
                        return true;
                    }
                }
            }
        }

        lock (s_enumCacheLock)
        {
            if (s_cachedIconsWithPixels != null)
            {
                foreach (var item in s_cachedIconsWithPixels)
                {
                    if (!string.Equals(item.ProcessName, processName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(item.ExePath))
                        exePath = item.ExePath;
                    if (item.IconBgra != null && item.IconWidth > 0 && item.IconHeight > 0)
                    {
                        width = item.IconWidth;
                        height = item.IconHeight;
                        premultipliedBgra = item.IconBgra;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static bool TryGetCachedIconsSnapshot(out List<TrayIconInfo> icons, out long ageMs)
    {
        lock (s_enumCacheLock)
        {
            if (s_cachedIconsWithPixels != null)
            {
                icons = [.. s_cachedIconsWithPixels];
                ageMs = Math.Max(0, Environment.TickCount64 - s_cachedIconsTick);
                return true;
            }
        }
        icons = [];
        ageMs = long.MaxValue;
        return false;
    }

    public static void TriggerBackgroundIconCacheWarmup(int minIntervalMs = 6000)
    {
        if (s_activeInstance != null && Volatile.Read(ref s_activeInstance._pollInFlight) != 0)
            return;
        lock (s_enumCacheLock)
        {
            if (s_cachedIconsWithPixels != null && Environment.TickCount64 - s_cachedIconsTick < minIntervalMs)
                return;
        }
        if (Interlocked.CompareExchange(ref s_warmupInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try { EnumerateIcons(withIcons: true); }
            catch { }
            finally { Interlocked.Exchange(ref s_warmupInFlight, 0); }
        });
    }

    internal static bool IsHiddenByUs(IntPtr ownerHwnd, uint uid, Guid guidItem = default)
    {
        lock (s_gate)
        {
            if (s_hidden.ContainsKey((ownerHwnd.ToInt64(), uid)))
                return true;
            if (guidItem != Guid.Empty)
            {
                foreach (var kv in s_hidden)
                {
                    if (kv.Value.GuidItem == guidItem && IsHiddenEntryAlive(kv.Key, kv.Value))
                        return true;
                }
            }
            return false;
        }
    }

    internal static List<(IntPtr Hwnd, uint UId, HiddenEntry Entry)> GetHiddenEntriesSnapshot()
    {
        lock (s_gate)
        {
            PruneAndDeduplicateLocked(s_hidden);
            var result = new List<(IntPtr Hwnd, uint UId, HiddenEntry Entry)>(s_hidden.Count);
            var seenGuids = new HashSet<Guid>();
            foreach (var kv in s_hidden)
            {
                if (kv.Value.GuidItem != Guid.Empty && !seenGuids.Add(kv.Value.GuidItem))
                    continue;
                result.Add(((IntPtr)kv.Key.Hwnd, kv.Key.UId, kv.Value));
            }
            return result;
        }
    }

    internal static string? ResolveProcessName(uint pid)
    {
        string? proc = NativeMethods.GetProcessExeName(pid);
        if (string.IsNullOrWhiteSpace(proc))
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                proc = p.ProcessName;
            }
            catch { proc = null; }
        }
        return proc;
    }

    internal static bool SendTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result) =>
        NativeMethods.SendMessageTimeoutW(hwnd, msg, wParam, lParam, NativeMethods.SMTO_ABORTIFHUNG, 250, out result) != IntPtr.Zero;

    private static void CheckExplorerRestarted()
    {
        IntPtr tray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return;
        NativeMethods.GetWindowThreadProcessId(tray, out uint explorerPid);
        if (explorerPid == 0) return;

        bool cleared = false;
        lock (s_gate)
        {
            if (s_lastExplorerPid != 0 && s_lastExplorerPid != explorerPid)
            {
                s_hidden.Clear();
                s_tempReleaseAllActive = false;
                s_tempReleasedAll.Clear();
                s_singleTempReleased.Clear();
                s_temporaryBypassProcesses.Clear();
                s_flickerTrackers.Clear();
                s_antiFlickerSuppressed.Clear();
                cleared = true;
            }
            s_lastExplorerPid = explorerPid;
        }
        if (cleared)
        {
            SyncRuntimeSnapshot();
        }
    }

    // ───────────────────────── 隐藏 / 恢复 ─────────────────────────

    private static void ApplyHiding(ITrayIconEnumerator enumerator, HashSet<string> names)
    {
        HashSet<string> effectiveNames;
        lock (s_gate)
        {
            effectiveNames = new HashSet<string>(
                names.Where(n => !s_temporaryBypassProcesses.Contains(n)),
                StringComparer.OrdinalIgnoreCase);
        }
        if (effectiveNames.Count == 0) return;

        bool stateChanged = false;
        foreach (var icon in enumerator.GetTrayIcons(withIcons: false, processFilter: effectiveNames))
        {
            if (icon.IsHidden || !effectiveNames.Contains(icon.ProcessName)) continue;

            var targetKey = (icon.OwnerHwnd.ToInt64(), icon.UId);
            bool skipIcon = false;
            bool triggeredAntiFlicker = false;
            lock (s_gate)
            {
                PruneDeadAntiFlickerLocked();
                if (s_antiFlickerSuppressed.ContainsKey(targetKey))
                {
                    skipIcon = true;
                }
                else if (icon.GuidItem != Guid.Empty && HasTempReleasedGuidLocked(icon.GuidItem))
                {
                    skipIcon = true;
                }
                else if (s_hidden.TryGetValue(targetKey, out var prevHidden) && prevHidden.Pid == icon.Pid)
                {
                    long now = Environment.TickCount64;
                    if (!s_flickerTrackers.TryGetValue(targetKey, out var tracker))
                    {
                        tracker = new FlickerTracker();
                        s_flickerTrackers[targetKey] = tracker;
                    }

                    if (tracker.LastHideTick != 0 && (now - tracker.LastHideTick) <= FlickerDetectionWindowMs)
                    {
                        if (tracker.ReappearCount == 0 || (now - tracker.FirstReappearTick) > FlickerDetectionWindowMs)
                        {
                            tracker.FirstReappearTick = now;
                            tracker.ReappearCount = 1;
                        }
                        else
                        {
                            tracker.ReappearCount++;
                        }

                        if (tracker.ReappearCount >= FlickerReappearThreshold)
                        {
                            s_antiFlickerSuppressed[targetKey] = icon.ProcessName;
                            s_hidden.Remove(targetKey);
                            s_flickerTrackers.Remove(targetKey);
                            triggeredAntiFlicker = true;
                            stateChanged = true;
                        }
                    }
                }
            }

            if (skipIcon) continue;
            if (triggeredAntiFlicker)
            {
                RecordModifyFailure(
                    "AntiFlicker",
                    icon.ProcessName,
                    icon.OwnerHwnd,
                    icon.UId,
                    icon.GuidItem,
                    0,
                    false,
                    "检测到目标软件持续自行重置托盘可见状态（定时刷新清除 NIS_HIDDEN），已自动启用防闪烁保护并停止重复隐藏");
                continue;
            }

            bool viaToolbar = false;
            if (!SetIconHidden(icon.OwnerHwnd, icon.UId, hidden: true, icon.GuidItem, out int hideErr, out bool targetElevated, out string? hideReason, icon.RealUId))
            {
                if (icon.Toolbar != IntPtr.Zero && icon.CommandId != 0)
                {
                    // Win10 个别以 GUID 注册的图标无法按 uID 定位，退回工具栏消息
                    SendTimeout(icon.Toolbar, TB_HIDEBUTTON, (IntPtr)icon.CommandId, (IntPtr)1, out _);
                    viaToolbar = true;
                    RecordModifyFailure("HideFallbackToolbar", icon.ProcessName, icon.OwnerHwnd, icon.UId, icon.GuidItem, hideErr, targetElevated, hideReason);
                }
                else
                {
                    RecordModifyFailure("Hide", icon.ProcessName, icon.OwnerHwnd, icon.UId, icon.GuidItem, hideErr, targetElevated, hideReason);
                    continue;
                }
            }

            string exePath = !string.IsNullOrWhiteSpace(icon.ExePath)
                ? icon.ExePath
                : (NativeMethods.GetProcessFullPath(icon.Pid) ?? "");
            int iw = icon.IconWidth, ih = icon.IconHeight;
            byte[]? bgra = icon.IconBgra;
            if (bgra == null || iw <= 0 || ih <= 0)
            {
                if (!TryGetIconPixels(icon.RawHIcon, icon.Pid, out iw, out ih, out bgra) &&
                    !string.IsNullOrWhiteSpace(exePath))
                {
                    TryGetExeIconPixels(exePath, out iw, out ih, out bgra);
                }
            }
            string friendly = NativeMethods.ResolveAppFriendlyName(icon.ProcessName, string.IsNullOrWhiteSpace(exePath) ? null : exePath);

            lock (s_gate)
            {
                if (icon.GuidItem != Guid.Empty)
                {
                    if (HasTempReleasedGuidLocked(icon.GuidItem))
                        continue;

                    var staleKeys = s_hidden
                        .Where(kv => kv.Value.GuidItem == icon.GuidItem && kv.Key != targetKey)
                        .Select(kv => kv.Key)
                        .ToList();
                    foreach (var sk in staleKeys)
                    {
                        s_hidden.Remove(sk);
                    }
                }

                s_hidden[targetKey] = new HiddenEntry(
                    icon.ProcessName,
                    icon.DisplayText,
                    icon.Pid,
                    icon.Toolbar,
                    icon.CommandId,
                    viaToolbar,
                    icon.InOverflow,
                    icon.GuidItem,
                    exePath,
                    icon.CallbackMessage,
                    icon.IconVersion,
                    iw,
                    ih,
                    bgra,
                    friendly,
                    icon.RealUId);
                if (!s_flickerTrackers.TryGetValue(targetKey, out var tr))
                {
                    tr = new FlickerTracker();
                    s_flickerTrackers[targetKey] = tr;
                }
                tr.LastHideTick = Environment.TickCount64;
                stateChanged = true;
            }
        }
        if (stateChanged)
        {
            SyncRuntimeSnapshot();
            NotifyHiddenStateChanged();
        }
    }

    /// <summary>
    /// 纯只读探测目标 (hWnd, uID)（或 GuidItem）是否确实注册了有效托盘图标。
    /// 100% 仅调用 Shell_NotifyIconGetRect（零副作用、严禁回退调用 Shell_NotifyIconW(NIM_MODIFY)，
    /// 防止被 MyDockFinder 等托盘 Hook 软件拦截并刷出重复幽灵图标）。
    /// 仅判断 HRESULT == 0 (S_OK)，不校验矩形宽高，避免折叠溢出区或隐藏原生任务栏时误判。
    /// </summary>
    internal static bool ProbeIconExists(IntPtr hwnd, uint uid, Guid guidItem = default)
    {
        if (guidItem == Guid.Empty && (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)))
            return false;

        var identifier = new NativeMethods.NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONIDENTIFIER>(),
            hWnd = guidItem != Guid.Empty ? IntPtr.Zero : hwnd,
            uID = guidItem != Guid.Empty ? 0u : uid,
            guidItem = guidItem
        };
        return NativeMethods.Shell_NotifyIconGetRect(ref identifier, out _) == 0;
    }

    internal static bool SetIconHidden(IntPtr hwnd, uint uid, bool hidden, Guid guidItem = default, uint? realUid = null) =>
        SetIconHidden(hwnd, uid, hidden, guidItem, out _, out _, out _, realUid);

    internal static bool SetIconHidden(
        IntPtr hwnd,
        uint uid,
        bool hidden,
        Guid guidItem,
        out int lastError,
        out bool targetElevated,
        out string? failureReason,
        uint? realUid = null)
    {
        uint effectiveUid = (guidItem != Guid.Empty && realUid.HasValue) ? realUid.Value : uid;
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = hwnd,
            uID = effectiveUid,
            uFlags = guidItem != Guid.Empty ? (NIF_STATE | NIF_GUID) : NIF_STATE,
            dwState = hidden ? NIS_HIDDEN : 0u,
            dwStateMask = NIS_HIDDEN,
            guidItem = guidItem,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
        if (Win32.Shell_NotifyIconW(NIM_MODIFY, ref nid))
        {
            lastError = 0;
            targetElevated = false;
            failureReason = null;
            return true;
        }

        lastError = Marshal.GetLastWin32Error();
        targetElevated = NativeMethods.IsTargetWindowElevatedBlocked(hwnd);
        failureReason = targetElevated
            ? $"目标进程以管理员权限(High IL)运行，当前普通权限下 Shell_NotifyIconW(NIM_MODIFY, NIF_STATE, NIS_HIDDEN) 被系统拒绝（Win32Error={lastError}）"
            : $"Shell_NotifyIconW(NIM_MODIFY, NIF_STATE, NIS_HIDDEN) 返回 false（Win32Error={lastError}）";
        return false;
    }

    private static void RecordModifyFailure(
        string operation,
        string? processName,
        IntPtr hwnd,
        uint uid,
        Guid guidItem,
        int lastError,
        bool targetElevated,
        string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(failureReason))
            return;

        string proc = string.IsNullOrWhiteSpace(processName) ? "unknown" : processName;
        string summary = $"[{operation}] {proc} (hwnd=0x{hwnd.ToInt64():X}, uid={uid}, guid={guidItem:D}): {failureReason}";
        var throttleKey = (proc.ToUpperInvariant(), lastError);
        long now = Environment.TickCount64;
        bool shouldLog;
        lock (s_gate)
        {
            LastModifyFailureReason = summary;
            s_lastModifyFailures[proc] = summary;
            if (s_failureThrottleTicks.TryGetValue(throttleKey, out long lastTick) &&
                (now - lastTick) < TrayDiagThrottleWindowMs)
            {
                shouldLog = false;
            }
            else
            {
                s_failureThrottleTicks[throttleKey] = now;
                shouldLog = true;
                if (s_failureThrottleTicks.Count > 256)
                {
                    var staleKeys = s_failureThrottleTicks
                        .Where(kv => (now - kv.Value) > 600_000)
                        .Select(kv => kv.Key)
                        .ToList();
                    foreach (var sk in staleKeys)
                    {
                        s_failureThrottleTicks.Remove(sk);
                    }
                }
            }
        }

        if (!shouldLog)
            return;

        Program.AppendDiagLog(summary);
        System.Diagnostics.Trace.WriteLine($"[EdgeStudio.Tray] {summary}");
        lock (s_diagLogFileGate)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "EdgeStudio");
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "tray_diag.log");
                if (File.Exists(logPath) && new FileInfo(logPath).Length >= TrayDiagLogMaxBytes)
                {
                    string bakPath = logPath + ".bak";
                    try
                    {
                        File.Move(logPath, bakPath, overwrite: true);
                    }
                    catch
                    {
                        File.WriteAllText(logPath, string.Empty, new UTF8Encoding(false));
                    }
                }
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {summary}{Environment.NewLine}", new UTF8Encoding(false));
            }
            catch
            {
                // 诊断日志写入失败不影响主流程
            }
        }
    }

    private static IntPtr ResolveLiveProcessWindow(uint pid)
    {
        if (pid == 0 || !NativeMethods.IsProcessAlive(pid))
            return IntPtr.Zero;

        IntPtr found = IntPtr.Zero;
        IntPtr msgHwnd = IntPtr.Zero;
        int guard = 0;
        IntPtr hwndMessage = new(-3);
        while (guard++ < 2048)
        {
            msgHwnd = NativeMethods.FindWindowExW(hwndMessage, msgHwnd, null, null);
            if (msgHwnd == IntPtr.Zero) break;
            NativeMethods.GetWindowThreadProcessId(msgHwnd, out uint wPid);
            if (wPid == pid)
                return msgHwnd;
        }

        NativeMethods.EnumWindows((h, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(h, out uint wPid);
            if (wPid == pid)
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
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
        IntPtr effectiveHwnd = NativeMethods.IsWindow(hwnd)
            ? hwnd
            : (entry.GuidItem != Guid.Empty ? ResolveLiveProcessWindow(entry.Pid) : IntPtr.Zero);
        if (NativeMethods.IsWindow(effectiveHwnd) || entry.GuidItem != Guid.Empty)
        {
            if (!SetIconHidden(effectiveHwnd, key.UId, hidden: false, entry.GuidItem, out int err, out bool elevated, out string? reason, entry.RealUId))
            {
                uint fallbackUid = entry.RealUId ?? key.UId;
                if (entry.GuidItem == Guid.Empty ||
                    !NativeMethods.IsWindow(effectiveHwnd) ||
                    !SetIconHidden(effectiveHwnd, fallbackUid, hidden: false, Guid.Empty, out err, out elevated, out reason))
                {
                    RecordModifyFailure("Restore", entry.Proc, effectiveHwnd, fallbackUid, entry.GuidItem, err, elevated, reason);
                }
            }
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
            var removedSuppressed = s_antiFlickerSuppressed
                .Where(kv => !keepNames.Contains(kv.Value))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in removedSuppressed)
            {
                s_antiFlickerSuppressed.Remove(k);
                s_flickerTrackers.Remove(k);
            }
        }

        foreach (var (key, entry) in toRestore)
        {
            RestoreEntry(key, entry);
        }
        if (toRestore.Count > 0)
        {
            SyncRuntimeSnapshot();
        }
    }

    public static void ClearTemporaryBypass(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        lock (s_gate)
        {
            s_temporaryBypassProcesses.Remove(processName);
        }
    }

    public bool RestoreForProcess(uint pid, string? processName, bool temporaryBypass = false) =>
        RestoreForProcessStatic(pid, processName, temporaryBypass);

    public static bool RestoreForProcessStatic(uint pid, string? processName, bool temporaryBypass = false)
    {
        List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> toRestore;
        lock (s_gate)
        {
            if (!string.IsNullOrWhiteSpace(processName))
            {
                ClearAntiFlickerForProcessLocked(processName);
            }
            if (temporaryBypass && !string.IsNullOrWhiteSpace(processName))
            {
                s_temporaryBypassProcesses.Add(processName);
            }

            toRestore = s_hidden
                .Where(kv =>
                    (pid != 0 && kv.Value.Pid == pid) ||
                    (!string.IsNullOrWhiteSpace(processName) &&
                     string.Equals(kv.Value.Proc, processName, StringComparison.OrdinalIgnoreCase)))
                .Select(kv => (kv.Key, kv.Value))
                .ToList();

            foreach (var (key, _) in toRestore)
            {
                s_hidden.Remove(key);
            }
        }

        foreach (var (key, entry) in toRestore)
        {
            try { RestoreEntry(key, entry); }
            catch { }
        }

        if (toRestore.Count > 0)
        {
            SyncRuntimeSnapshot();
            NotifyHiddenStateChanged();
            return true;
        }
        return false;
    }

    public void ApplyHidingForProcessIfConfigured(string? processName)
    {
        if (_disposed || string.IsNullOrWhiteSpace(processName)) return;
        var s = _getSettings();
        if (!s.Enabled || s.ProcessNames.Count == 0) return;

        string clean = BindTargetRule.CleanProcessName(processName);
        if (string.IsNullOrEmpty(clean) || !s.ProcessNames.Contains(clean, StringComparer.OrdinalIgnoreCase))
            return;

        ClearTemporaryBypass(clean);
        lock (s_gate)
        {
            ClearAntiFlickerForProcessLocked(clean);
        }
        CheckExplorerRestarted();
        ApplyHiding(_enumerator, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { clean });
        if (!_pollTimer.IsRunning)
        {
            _pollTimer.Start();
        }
    }

    /// <summary>还原所有由本程序隐藏的托盘图标（退出 / 异常 / 注销兜底均可调用，线程安全、可重复调用）。</summary>
    public static bool RestoreAllStatic()
    {
        List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> all;
        lock (s_gate)
        {
            s_temporaryBypassProcesses.Clear();
            s_tempReleaseAllActive = false;
            all = new List<((long Hwnd, uint UId) Key, HiddenEntry Entry)>(
                s_hidden.Count + s_tempReleasedAll.Count + s_singleTempReleased.Count);
            foreach (var kv in s_hidden) all.Add((kv.Key, kv.Value));
            foreach (var kv in s_tempReleasedAll) all.Add((kv.Key, kv.Value));
            foreach (var kv in s_singleTempReleased) all.Add((kv.Key, kv.Value));
            s_hidden.Clear();
            s_tempReleasedAll.Clear();
            s_singleTempReleased.Clear();
            s_flickerTrackers.Clear();
            s_antiFlickerSuppressed.Clear();
        }

        if (all.Count == 0)
        {
            SyncRuntimeSnapshot();
            NotifyHiddenStateChanged();
            return true;
        }

        bool allOk = true;
        foreach (var (key, entry) in all)
        {
            try { RestoreEntry(key, entry); }
            catch { allOk = false; }
        }
        SyncRuntimeSnapshot();
        NotifyHiddenStateChanged();
        return allOk;
    }

    public static int GetTotalManagedTrayItemCount(TrayDeepHideSettings settings)
    {
        return GetSecondaryTrayItemsStatic(settings).Count;
    }

    public static IReadOnlyList<SecondaryTrayItem> GetSecondaryTrayItemsStatic(TrayDeepHideSettings settings)
    {
        var list = new List<SecondaryTrayItem>();
        var presentProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        lock (s_gate)
        {
            PruneAndDeduplicateLocked(s_hidden);
            PruneAndDeduplicateLocked(s_tempReleasedAll);
            PruneAndDeduplicateLocked(s_singleTempReleased);

            IEnumerable<(long Hwnd, uint UId, HiddenEntry Entry, bool TempReleased)> Combined()
            {
                foreach (var kv in s_hidden)
                    yield return (kv.Key.Hwnd, kv.Key.UId, kv.Value, false);
                foreach (var kv in s_tempReleasedAll)
                    yield return (kv.Key.Hwnd, kv.Key.UId, kv.Value, true);
                foreach (var kv in s_singleTempReleased)
                    yield return (kv.Key.Hwnd, kv.Key.UId, kv.Value, true);
            }

            var seenKeys = new HashSet<(long Hwnd, uint UId)>();
            var seenGuids = new HashSet<Guid>();
            foreach (var (hwndRaw, uid, e, tempRel) in Combined())
            {
                if (!seenKeys.Add((hwndRaw, uid))) continue;
                if (e.GuidItem != Guid.Empty && !seenGuids.Add(e.GuidItem)) continue;

                presentProcs.Add(e.Proc);
                string exe = !string.IsNullOrWhiteSpace(e.ExePath)
                    ? e.ExePath
                    : (settings.KnownExePaths.TryGetValue(e.Proc, out var savedExe) ? savedExe : "");
                string friendly = !string.IsNullOrWhiteSpace(e.FriendlyName)
                    ? e.FriendlyName
                    : NativeMethods.ResolveAppFriendlyName(e.Proc, string.IsNullOrWhiteSpace(exe) ? null : exe);

                list.Add(new SecondaryTrayItem(
                    e.Proc,
                    friendly,
                    string.IsNullOrWhiteSpace(e.DisplayText) ? friendly : e.DisplayText,
                    exe,
                    e.Pid,
                    new IntPtr(hwndRaw),
                    uid,
                    e.GuidItem,
                    e.Toolbar,
                    e.Cmd,
                    e.ViaToolbar,
                    e.InOverflow,
                    e.CallbackMessage,
                    e.IconVersion,
                    e.IconWidth,
                    e.IconHeight,
                    e.IconBgra,
                    IsRunning: true,
                    IsTemporarilyReleased: tempRel,
                    RealUId: e.RealUId));
            }
        }

        if (settings.Enabled && settings.EnableResidentMonitor)
        {
            foreach (string proc in settings.ProcessNames)
            {
                if (presentProcs.Contains(proc)) continue;
                bool procRunning = IsProcessRunningByName(proc);
                if (procRunning) continue;

                string exe = settings.KnownExePaths.TryGetValue(proc, out var savedExe) ? savedExe : "";
                string friendly = NativeMethods.ResolveAppFriendlyName(proc, string.IsNullOrWhiteSpace(exe) ? null : exe);
                int iw = 0, ih = 0;
                byte[]? bgra = null;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    TryGetExeIconPixels(exe, out iw, out ih, out bgra);
                }

                list.Add(new SecondaryTrayItem(
                    proc,
                    friendly,
                    "未运行 · 左键点击启动",
                    exe,
                    0,
                    IntPtr.Zero,
                    0,
                    Guid.Empty,
                    IntPtr.Zero,
                    0,
                    false,
                    false,
                    0,
                    0,
                    iw,
                    ih,
                    bgra,
                    IsRunning: false,
                    IsTemporarilyReleased: false));
            }
        }

        return list
            .OrderByDescending(i => i.IsRunning)
            .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static (bool Enabled, int TotalExpected, int RunningCount, List<string> MissingDisplayNames) GetResidentMonitorSummary(TrayDeepHideSettings settings)
    {
        if (!settings.Enabled || !settings.EnableResidentMonitor || settings.ProcessNames.Count == 0)
            return (false, 0, 0, []);

        var hiddenProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (s_gate)
        {
            PruneAndDeduplicateLocked(s_hidden);
            foreach (var kv in s_hidden) hiddenProcs.Add(kv.Value.Proc);
            foreach (var kv in s_tempReleasedAll) hiddenProcs.Add(kv.Value.Proc);
            foreach (var kv in s_singleTempReleased) hiddenProcs.Add(kv.Value.Proc);
        }

        var missing = new List<string>();
        int running = 0;
        foreach (string proc in settings.ProcessNames)
        {
            if (hiddenProcs.Contains(proc) || IsProcessRunningByName(proc))
            {
                running++;
            }
            else
            {
                string exe = settings.KnownExePaths.TryGetValue(proc, out var p) ? p : "";
                missing.Add(NativeMethods.ResolveAppFriendlyName(proc, string.IsNullOrWhiteSpace(exe) ? null : exe));
            }
        }
        return (true, settings.ProcessNames.Count, running, missing);
    }

    public bool ToggleTemporaryReleaseAll()
    {
        bool nowReleased;
        List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> toAct;
        lock (s_gate)
        {
            if (!s_tempReleaseAllActive)
            {
                if (s_hidden.Count == 0) return false;
                s_tempReleaseAllActive = true;
                nowReleased = true;
                toAct = s_hidden.Select(kv => (kv.Key, kv.Value)).ToList();
                foreach (var (k, v) in toAct)
                {
                    s_hidden.Remove(k);
                    s_tempReleasedAll[k] = v;
                    s_temporaryBypassProcesses.Add(v.Proc);
                }
            }
            else
            {
                s_tempReleaseAllActive = false;
                nowReleased = false;
                toAct = s_tempReleasedAll.Select(kv => (kv.Key, kv.Value)).ToList();
                s_tempReleasedAll.Clear();
                foreach (var (k, v) in toAct)
                {
                    if (!s_singleTempReleased.Values.Any(x => string.Equals(x.Proc, v.Proc, StringComparison.OrdinalIgnoreCase)))
                        s_temporaryBypassProcesses.Remove(v.Proc);
                    if (IsHiddenEntryAlive(k, v))
                        s_hidden[k] = v;
                }
            }
        }

        foreach (var (k, v) in toAct)
        {
            try
            {
                if (nowReleased) RestoreEntry(k, v);
                else if (IsHiddenEntryAlive(k, v)) RehideEntry(k, v);
            }
            catch { }
        }
        SyncRuntimeSnapshot();
        NotifyHiddenStateChanged();
        return nowReleased;
    }

    public static bool TemporarilyReleaseSingleIcon(SecondaryTrayItem item)
    {
        if (item.GuidItem == Guid.Empty && (item.OwnerHwnd == IntPtr.Zero || !NativeMethods.IsWindow(item.OwnerHwnd)))
            return false;

        var key = (item.OwnerHwnd.ToInt64(), item.UId);
        HiddenEntry? entry = null;
        lock (s_gate)
        {
            if (s_hidden.TryGetValue(key, out var e))
            {
                s_hidden.Remove(key);
                s_singleTempReleased[key] = e;
                s_temporaryBypassProcesses.Add(e.Proc);
                entry = e;
            }
            else if (item.GuidItem != Guid.Empty)
            {
                var byGuid = s_hidden.FirstOrDefault(kv => kv.Value.GuidItem == item.GuidItem);
                if (byGuid.Value != null)
                {
                    key = byGuid.Key;
                    s_hidden.Remove(key);
                    s_singleTempReleased[key] = byGuid.Value;
                    s_temporaryBypassProcesses.Add(byGuid.Value.Proc);
                    entry = byGuid.Value;
                }
            }
            if (entry == null && s_singleTempReleased.TryGetValue(key, out var existing))
            {
                entry = existing;
            }
        }

        if (entry == null)
        {
            entry = new HiddenEntry(
                item.ProcessName, item.Tooltip, item.Pid, item.Toolbar, item.CommandId,
                item.ViaToolbar, item.InOverflow, item.GuidItem, item.ExePath,
                item.CallbackMessage, item.IconVersion, item.IconWidth, item.IconHeight, item.IconBgra, item.DisplayName, item.RealUId);
            lock (s_gate)
            {
                s_singleTempReleased[key] = entry;
                s_temporaryBypassProcesses.Add(item.ProcessName);
            }
        }

        try { RestoreEntry(key, entry); } catch { }
        SyncRuntimeSnapshot();
        NotifyHiddenStateChanged();
        return true;
    }

    public static bool RehideSingleIcon(SecondaryTrayItem item)
    {
        if (item.OwnerHwnd == IntPtr.Zero && item.GuidItem == Guid.Empty) return false;
        (long Hwnd, uint UId) key = (item.OwnerHwnd.ToInt64(), item.UId);
        HiddenEntry? entry = null;
        lock (s_gate)
        {
            if (!s_singleTempReleased.TryGetValue(key, out var e) && item.GuidItem != Guid.Empty)
            {
                var byGuid = s_singleTempReleased.FirstOrDefault(kv => kv.Value.GuidItem == item.GuidItem);
                if (byGuid.Value != null)
                {
                    key = byGuid.Key;
                    e = byGuid.Value;
                }
            }
            if (e != null)
            {
                s_singleTempReleased.Remove(key);
                entry = e;
                if (!s_tempReleaseAllActive &&
                    !s_singleTempReleased.Values.Any(x => string.Equals(x.Proc, e.Proc, StringComparison.OrdinalIgnoreCase)))
                {
                    s_temporaryBypassProcesses.Remove(e.Proc);
                }
                if (IsHiddenEntryAlive(key, e))
                {
                    s_hidden[key] = e;
                }
            }
        }

        if (entry != null && IsHiddenEntryAlive(key, entry))
        {
            try { RehideEntry(key, entry); } catch { }
        }
        SyncRuntimeSnapshot();
        NotifyHiddenStateChanged();
        return entry != null;
    }

    private static void RehideEntry((long Hwnd, uint UId) key, HiddenEntry entry)
    {
        if (entry.ViaToolbar)
        {
            if (NativeMethods.IsWindow(entry.Toolbar))
                SendTimeout(entry.Toolbar, TB_HIDEBUTTON, (IntPtr)entry.Cmd, (IntPtr)1, out _);
            return;
        }
        IntPtr hwnd = (IntPtr)key.Hwnd;
        IntPtr effectiveHwnd = NativeMethods.IsWindow(hwnd)
            ? hwnd
            : (entry.GuidItem != Guid.Empty ? ResolveLiveProcessWindow(entry.Pid) : IntPtr.Zero);
        if (NativeMethods.IsWindow(effectiveHwnd) || entry.GuidItem != Guid.Empty)
        {
            if (!SetIconHidden(effectiveHwnd, key.UId, hidden: true, entry.GuidItem, out int err, out bool elevated, out string? reason, entry.RealUId))
            {
                uint fallbackUid = entry.RealUId ?? key.UId;
                if (entry.GuidItem == Guid.Empty ||
                    !NativeMethods.IsWindow(effectiveHwnd) ||
                    !SetIconHidden(effectiveHwnd, fallbackUid, hidden: true, Guid.Empty, out err, out elevated, out reason))
                {
                    RecordModifyFailure("Rehide", entry.Proc, effectiveHwnd, fallbackUid, entry.GuidItem, err, elevated, reason);
                }
            }
        }
    }

    private static bool IsHiddenEntryAlive((long Hwnd, uint UId) key, HiddenEntry entry)
    {
        IntPtr hwnd = (IntPtr)key.Hwnd;
        if (NativeMethods.IsWindow(hwnd))
            return true;
        if (entry.GuidItem == Guid.Empty)
            return false;
        bool procAlive = (entry.Pid != 0 && NativeMethods.IsProcessAlive(entry.Pid)) ||
                         (!string.IsNullOrWhiteSpace(entry.Proc) && IsProcessRunningByName(entry.Proc));
        return procAlive && ProbeIconExists(IntPtr.Zero, 0, entry.GuidItem);
    }

    private static bool HasTempReleasedGuidLocked(Guid guidItem)
    {
        if (guidItem == Guid.Empty) return false;
        foreach (var kv in s_tempReleasedAll)
        {
            if (kv.Value.GuidItem == guidItem && IsHiddenEntryAlive(kv.Key, kv.Value))
                return true;
        }
        foreach (var kv in s_singleTempReleased)
        {
            if (kv.Value.GuidItem == guidItem && IsHiddenEntryAlive(kv.Key, kv.Value))
                return true;
        }
        return false;
    }

    private static bool HasLiveGuidLocked(Guid guidItem)
    {
        if (guidItem == Guid.Empty) return false;
        foreach (var kv in s_hidden)
        {
            if (kv.Value.GuidItem == guidItem && IsHiddenEntryAlive(kv.Key, kv.Value))
                return true;
        }
        return HasTempReleasedGuidLocked(guidItem);
    }

    private static void PruneAndDeduplicateLocked(Dictionary<(long Hwnd, uint UId), HiddenEntry> dict)
    {
        if (dict.Count == 0) return;
        var toRemove = new List<(long Hwnd, uint UId)>();
        var seenGuids = new HashSet<Guid>();
        foreach (var kv in dict)
        {
            if (!IsHiddenEntryAlive(kv.Key, kv.Value))
            {
                toRemove.Add(kv.Key);
                continue;
            }
            if (kv.Value.GuidItem != Guid.Empty && !seenGuids.Add(kv.Value.GuidItem))
            {
                toRemove.Add(kv.Key);
            }
        }
        foreach (var k in toRemove) dict.Remove(k);
    }

    private static bool IsProcessRunningByName(string processName)
    {
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName(BindTargetRule.CleanProcessName(processName));
            try
            {
                foreach (var p in procs)
                {
                    if (NativeMethods.IsProcessAlive((uint)p.Id)) return true;
                }
            }
            finally
            {
                foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
        }
        catch { }
        return false;
    }

    private static void SyncRuntimeSnapshot()
    {
        List<HiddenTrayIconRecord> records;
        bool isWin11 = Environment.OSVersion.Version.Build >= 22621;
        lock (s_gate)
        {
            records = new List<HiddenTrayIconRecord>(s_hidden.Count);
            foreach (var kv in s_hidden)
            {
                records.Add(new HiddenTrayIconRecord
                {
                    Hwnd = kv.Key.Hwnd,
                    UId = (kv.Value.GuidItem != Guid.Empty && kv.Value.RealUId.HasValue) ? kv.Value.RealUId.Value : kv.Key.UId,
                    Guid = kv.Value.GuidItem != Guid.Empty ? kv.Value.GuidItem.ToString("D") : string.Empty,
                    Pid = kv.Value.Pid,
                    ProcessName = kv.Value.Proc ?? string.Empty,
                    IsWin11Mode = isWin11,
                    ViaToolbar = kv.Value.ViaToolbar,
                    ToolbarHwnd = kv.Value.Toolbar.ToInt64(),
                    CommandId = kv.Value.Cmd
                });
            }
        }
        RuntimeStateStore.UpdateTrayIcons(records);
    }

    // ───────────────────────── 图标像素提取 ─────────────────────────

    internal static bool TryGetIconPixels(IntPtr hIcon, uint ownerPid, out int w, out int h, out byte[]? bgra)
    {
        w = h = 0;
        bgra = null;

        if (hIcon != IntPtr.Zero && TryIconToBgra(hIcon, out w, out h, out bgra))
            return true;

        // 回退：读取软件 exe 自带的小图标
        string? path = NativeMethods.GetProcessFullPath(ownerPid);
        if (string.IsNullOrWhiteSpace(path)) return false;

        return TryGetExeIconPixels(path, out w, out h, out bgra);
    }

    internal static bool TryGetExeIconPixels(string exePath, out int w, out int h, out byte[]? bgra)
    {
        w = h = 0;
        bgra = null;
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        if (s_exeIconPixelCache.TryGetValue(exePath, out var cached))
        {
            w = cached.W;
            h = cached.H;
            bgra = cached.Bgra;
            return bgra != null;
        }

        var large = new IntPtr[1];
        var small = new IntPtr[1];
        bool ok = false;
        try
        {
            uint extracted = Win32.ExtractIconExW(exePath, 0, large, small, 1);
            if (extracted > 0)
            {
                if (small[0] != IntPtr.Zero)
                    ok = TryIconToBgra(small[0], out w, out h, out bgra);
                if (!ok && large[0] != IntPtr.Zero)
                    ok = TryIconToBgra(large[0], out w, out h, out bgra);
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            if (small[0] != IntPtr.Zero) Win32.DestroyIcon(small[0]);
            if (large[0] != IntPtr.Zero) Win32.DestroyIcon(large[0]);
        }

        if (s_exeIconPixelCache.Count > 256)
            s_exeIconPixelCache.Clear();
        s_exeIconPixelCache[exePath] = (w, h, bgra);
        return ok;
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
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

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
