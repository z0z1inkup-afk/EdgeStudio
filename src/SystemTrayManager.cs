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
    public bool InOverflow { get; init; }
    public bool IsHidden { get; init; }
    public int IconWidth { get; init; }
    public int IconHeight { get; init; }
    public byte[]? IconBgra { get; init; }

    // 统一抽象字段别名，便于跨版本调用方读取
    public IntPtr hWnd => OwnerHwnd;
    public uint uID => UId;
    public string IconName => DisplayText;
}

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
            var tdBuf = new byte[48];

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
                if (!Win32.ReadProcessMemory(hProc, (IntPtr)dwData, tdBuf, 48, out _))
                    continue;

                long ownerHwnd = BitConverter.ToInt64(tdBuf, 0);
                uint uid = BitConverter.ToUInt32(tdBuf, 8);
                long hIconRaw = BitConverter.ToInt64(tdBuf, 24);
                if (ownerHwnd == 0 || !NativeMethods.IsWindow((IntPtr)ownerHwnd)) continue;

                NativeMethods.GetWindowThreadProcessId((IntPtr)ownerHwnd, out uint ownerPid);
                if (ownerPid == 0 || ownerPid == selfPid) continue;

                string? proc = SystemTrayManager.ResolveProcessName(ownerPid);
                if (string.IsNullOrWhiteSpace(proc)) continue;
                // 系统自带图标（音量/网络/电量/时钟等）归 explorer 所有，不在接管范围内
                if (string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase)) continue;
                if (processFilter != null && !processFilter.Contains(proc)) continue;

                bool hiddenState = (fsState & TBSTATE_HIDDEN) != 0;
                bool ours = SystemTrayManager.IsHiddenByUs((IntPtr)ownerHwnd, uid);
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
/// 运行时按系统 Build 自动路由 Win10（ToolbarWindow32）与 Win11（UIA + Shell_NotifyIconW 试探）枚举器；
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
        Guid GuidItem);

    private static readonly object s_gate = new();
    private static readonly Dictionary<(long Hwnd, uint UId), HiddenEntry> s_hidden = [];
    private static readonly HashSet<string> s_temporaryBypassProcesses = new(StringComparer.OrdinalIgnoreCase);
    private static uint s_lastExplorerPid;

    // 22621 为 Windows 11 22H2 全面启用 XAML 任务栏/托盘的 Build 版本号
    private static readonly ITrayIconEnumerator s_enumerator =
        Environment.OSVersion.Version.Build >= 22621
            ? new Win11TrayEnumerator()
            : new Win10TrayEnumerator();

    private readonly Func<TrayDeepHideSettings> _getSettings;
    private readonly ITrayIconEnumerator _enumerator;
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
        _enumerator = s_enumerator;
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
        ApplyHiding(_enumerator, names);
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

        // 检测 explorer.exe 重启：重启后旧隐藏状态已失效，清空缓存以便重新隐藏
        CheckExplorerRestarted();

        // 目标软件重启 / explorer 重启后会重新注册图标并丢失隐藏状态，这里低频重新应用
        ApplyHiding(_enumerator, new HashSet<string>(s.ProcessNames, StringComparer.OrdinalIgnoreCase));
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
        _pollTimer.Stop();
        RestoreAllStatic();
    }

    // ───────────────────────── 枚举路由 ─────────────────────────

    public static List<TrayIconInfo> EnumerateIcons(bool withIcons) =>
        s_enumerator.GetTrayIcons(withIcons).ToList();

    internal static bool IsHiddenByUs(IntPtr ownerHwnd, uint uid)
    {
        lock (s_gate)
        {
            return s_hidden.ContainsKey((ownerHwnd.ToInt64(), uid));
        }
    }

    internal static List<(IntPtr Hwnd, uint UId, HiddenEntry Entry)> GetHiddenEntriesSnapshot()
    {
        lock (s_gate)
        {
            var result = new List<(IntPtr Hwnd, uint UId, HiddenEntry Entry)>(s_hidden.Count);
            var dead = new List<(long Hwnd, uint UId)>();
            foreach (var kv in s_hidden)
            {
                IntPtr h = (IntPtr)kv.Key.Hwnd;
                if (!NativeMethods.IsWindow(h))
                {
                    dead.Add(kv.Key);
                    continue;
                }
                result.Add((h, kv.Key.UId, kv.Value));
            }
            foreach (var k in dead)
            {
                s_hidden.Remove(k);
            }
            return result;
        }
    }

    internal static void ClearHiddenForProcess(string processName)
    {
        lock (s_gate)
        {
            var keys = s_hidden
                .Where(kv => string.Equals(kv.Value.Proc, processName, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in keys)
            {
                s_hidden.Remove(k);
            }
        }
        SyncRuntimeSnapshot();
    }

    internal static string? ResolveProcessName(uint pid)
    {
        string? proc = NativeMethods.GetProcessExeName(pid);
        if (string.IsNullOrWhiteSpace(proc))
        {
            try { proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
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

        lock (s_gate)
        {
            if (s_lastExplorerPid != 0 && s_lastExplorerPid != explorerPid)
            {
                s_hidden.Clear();
                SyncRuntimeSnapshot();
            }
            s_lastExplorerPid = explorerPid;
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

        bool addedAny = false;
        foreach (var icon in enumerator.GetTrayIcons(withIcons: false, processFilter: effectiveNames))
        {
            if (icon.IsHidden || !effectiveNames.Contains(icon.ProcessName)) continue;

            bool viaToolbar = false;
            if (!SetIconHidden(icon.OwnerHwnd, icon.UId, hidden: true, icon.GuidItem))
            {
                if (icon.Toolbar != IntPtr.Zero && icon.CommandId != 0)
                {
                    // Win10 个别以 GUID 注册的图标无法按 uID 定位，退回工具栏消息
                    SendTimeout(icon.Toolbar, TB_HIDEBUTTON, (IntPtr)icon.CommandId, (IntPtr)1, out _);
                    viaToolbar = true;
                }
                else
                {
                    continue;
                }
            }

            lock (s_gate)
            {
                s_hidden[(icon.OwnerHwnd.ToInt64(), icon.UId)] = new HiddenEntry(
                    icon.ProcessName,
                    icon.DisplayText,
                    icon.Pid,
                    icon.Toolbar,
                    icon.CommandId,
                    viaToolbar,
                    icon.InOverflow,
                    icon.GuidItem);
                addedAny = true;
            }
        }
        if (addedAny)
        {
            SyncRuntimeSnapshot();
        }
    }

    /// <summary>
    /// 无损试探目标 (hWnd, uID)（或 GuidItem）是否确实注册了有效托盘图标。
    /// 仅对当前处于显示态的候选图标执行（清除 NIS_HIDDEN 对可见图标零视觉闪烁且绝不会误隐藏）。
    /// </summary>
    internal static bool ProbeIconExists(IntPtr hwnd, uint uid, Guid guidItem = default)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return false;

        return SetIconHidden(hwnd, uid, hidden: false, guidItem);
    }

    internal static bool SetIconHidden(IntPtr hwnd, uint uid, bool hidden, Guid guidItem = default)
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = hwnd,
            uID = uid,
            uFlags = guidItem != Guid.Empty ? (NIF_STATE | NIF_GUID) : NIF_STATE,
            dwState = hidden ? NIS_HIDDEN : 0u,
            dwStateMask = NIS_HIDDEN,
            guidItem = guidItem,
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
            if (!SetIconHidden(hwnd, key.UId, hidden: false, entry.GuidItem) && entry.GuidItem != Guid.Empty)
            {
                SetIconHidden(hwnd, key.UId, hidden: false);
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
            return true;
        }
        return false;
    }

    /// <summary>还原所有由本程序隐藏的托盘图标（退出 / 异常 / 注销兜底均可调用，线程安全、可重复调用）。</summary>
    public static bool RestoreAllStatic()
    {
        List<((long Hwnd, uint UId) Key, HiddenEntry Entry)> all;
        lock (s_gate)
        {
            s_temporaryBypassProcesses.Clear();
            if (s_hidden.Count == 0)
            {
                SyncRuntimeSnapshot();
                return true;
            }
            all = s_hidden.Select(kv => (kv.Key, kv.Value)).ToList();
            s_hidden.Clear();
        }

        bool allOk = true;
        foreach (var (key, entry) in all)
        {
            try { RestoreEntry(key, entry); }
            catch { allOk = false; }
        }
        SyncRuntimeSnapshot();
        return allOk;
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
                    UId = kv.Key.UId,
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

        var small = new IntPtr[1];
        try
        {
            if (Win32.ExtractIconExW(exePath, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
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
