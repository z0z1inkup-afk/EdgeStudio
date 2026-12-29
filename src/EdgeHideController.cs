using Microsoft.UI.Dispatching;

namespace SteamEdgeHide;

public enum DockEdge
{
    None,
    Left,
    Right,
    Top,
    Bottom
}

internal sealed record MediaHoverTickInfo(
    long NowTick,
    NativeMethods.POINT Cursor,
    bool IsMouseDown,
    bool IsPaused,
    bool IsFullscreenActive,
    BookmarkHoverSnapshot? HoveredBookmark);

public enum DockState
{
    Unmanaged,
    Visible,
    SlidingToHidden,
    Hidden,
    SlidingToVisible
}

public enum BookmarkSlotState
{
    Hidden = 0,
    Visible = 1,
    Minimized = 2,
    TrayResident = 3
}

internal enum BookmarkSessionMode
{
    None,
    Peeking,
    ActiveLocked,
    PinnedCompare
}

public sealed class EdgeHideController : IDisposable
{
    private sealed class DockedSession
    {
        public required IntPtr Hwnd { get; set; }
        public required uint Pid { get; set; }
        public required string ProcessName { get; set; }
        public required string RuleId { get; set; }
        public required string DisplayName { get; set; }
        public bool HasValidHwnd = true;
        public string CachedExePath = "";
        public string CompanionProcessName = "";

        public DockEdge Edge = DockEdge.None;
        public DockState State = DockState.Unmanaged;
        public BookmarkSlotState SlotState = BookmarkSlotState.Hidden;
        public bool IsHiddenByEdgeStudio { get; set; }
        public bool WasMaximizedBeforeHide;
        public NativeMethods.RECT LastKnownRect;
        public bool HasLastKnownRect;
        public NativeMethods.RECT? BookmarkAnchorSourceRect;
        public long TrayResidentFallbackCheckTick;
        public long HoverWakeCooldownUntilTick;
        public bool TrayFallbackTriggered;
        public bool IsTopMostApplied;
        public bool IsTaskbarTabHidden;
        public bool IsHiddenForFullscreen;
        public IntPtr LastMonitorHandle;
        public long ReapplyTaskbarHideAtTick;
        public bool ManualPinHold;
        public bool ManualHideSuppressUntilClear;
        public long MouseOutsideSinceTick;
        public string CachedFriendlyName = "";

        public long AnimStartTick;
        public int AnimStartX, AnimStartY;
        public int AnimEndX, AnimEndY;

        public int DockWidth;
        public int DockHeight;

        public int RestoreLeft;
        public int RestoreTop;
        public int RestoreRight;
        public int RestoreBottom;
        public bool HasRestoreRect;

        public BookmarkSessionMode InteractionMode = BookmarkSessionMode.None;
        public long ActiveLockedSinceTick;
        public string LastHiddenTitle = "";
        public bool HasUnreadPulse;
        public long UnreadPulseStartTick;
        public int UnreadMessageCount;
        public string LatestUnreadSummary = "";
        public bool DeferAutoDockWhileSiblingVisible;
        public NativeMethods.RECT InitialSpawnRect;

        public long LastHideTick;
        public bool IsDwmTransitionsDisabled;
        public long LaunchAnchoringUntil;
        public bool LaunchAnchorKeepVisible;
        public bool LaunchAnchorWasSplash;
        public long LastAnchorCorrectionTick;
        public string ActiveFormProfileId = "";
        public bool? ActiveFormIsResizable;
        public int ActiveFormStyle;
        public bool LastLoggedFormValid;
        public bool IsUsingTempPlacement;
        public bool IsFullscreenOverrideActive;
        public bool IsTransparentUiaHidden;
        public bool HasSavedPreHideExStyle;
        public int SavedPreHideExStyle;
        public bool OriginalHadTransparentStyle;
        public bool IsOffscreenKeepAliveHidden;
        public int OffscreenTargetX;
        public int OffscreenTargetY;
        public int OffscreenVirtualLeftSnapshot;
        public int OffscreenVirtualTopSnapshot;
        public int OffscreenVirtualRightSnapshot;
        public int OffscreenVirtualBottomSnapshot;
        public bool NeedsRelocateAfterMinimize;
        public int LastAnimX = int.MinValue;
        public int LastAnimY = int.MinValue;
        public bool IsTempPinned => InteractionMode == BookmarkSessionMode.PinnedCompare;
    }

    private const int HideCooldownMs = 80;
    private const int BookmarkLaunchWindowMs = 5000;
    private const int LaunchAnchorDurationMs = 3000;
    private static readonly IntPtr HwndBottom = new(1);
    // 展开/可见定位与 Z-Order 调整：严禁附带 SWP_NOSENDCHANGING，确保 150%/100% 异构 DPI 双屏正常触发 WM_WINDOWPOSCHANGING 重排
    private const uint SwpShowMoveFlags =
        NativeMethods.SWP_NOACTIVATE |
        NativeMethods.SWP_NOOWNERZORDER |
        NativeMethods.SWP_DEFERERASE;
    // 仅用于藏回（Hide）阶段：附带 SWP_NOSENDCHANGING 阻止微信等 Qt/Chromium 窗口在移出瞬间纠偏回弹
    private const uint SwpHideMoveFlags =
        SwpShowMoveFlags |
        NativeMethods.SWP_NOSENDCHANGING;

    private AppConfig _config;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action _persistConfigCallback;
    private readonly DispatcherQueueTimer _timer;
    private readonly PinnedBorderOverlayManager _pinOverlayManager = new();
    private readonly EdgeBookmarkManager _bookmarkManager = new();
    private readonly Dictionary<uint, (string? ExeName, long Tick)> _pidCache = [];
    private readonly Dictionary<IntPtr, DockedSession> _sessions = [];
    private readonly HashSet<IntPtr> _pinnedWindows = [];
    private readonly Dictionary<IntPtr, uint> _pinnedWindowPids = [];
    private readonly HashSet<string> _playingMediaProcesses = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<IntPtr> _standaloneTaskbarHidden = [];

    private readonly NativeMethods.WinEventDelegate _fgEventDelegate;
    private IntPtr _fgWinEventHook;
    private readonly NativeMethods.WinEventDelegate _focusEventDelegate;
    private IntPtr _focusWinEventHook;
    private readonly NativeMethods.WinEventDelegate _showEventDelegate;
    private IntPtr _showWinEventHook;
    private readonly NativeMethods.WinEventDelegate _locEventDelegate;
    private IntPtr _locWinEventHook;
    private volatile HashSet<string> _managedProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _hasActiveLaunchAnchors;
    private volatile bool _hasHiddenManagedSession;
    private readonly Dictionary<string, long> _pendingBookmarkLaunchByRule = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _pendingBookmarkLaunchByProc = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<IntPtr> _handlingShowHwnds = [];
    private NativeMethods.POINT _lastCursorPos;
    private long _lastCursorMovedTick;
    private readonly Dictionary<IntPtr, NativeMethods.RECT> _lastPinnedRects = [];
    private long _lastPinnedMovedTick;

    private IntPtr _lastActiveStandardAppHwnd;
    private bool _wasMouseDown;
    private long _lastScanTick;
    private long _lastPopupScanTick;
    private long _lastTaskbarSyncTick;
    private readonly HashSet<IntPtr> _promotedPopups = [];
    private bool _pendingPopupMaintenance;
    private bool? _bookmarkTopmostPreviewOverride;
    private long _nextVirtualSessionId = -1;
    private long _lastProcessDiscoveryTick = long.MinValue;
    private IntPtr _lastPrimaryActivatedHwnd;
    private long _lastPrimaryActivatedTick;
    private IntPtr _lastObservedFgHwnd;
    private bool _lastObservedFgZoomed;

    public bool IsPaused { get; private set; }

    public void SetBookmarkTopmostPreview(bool? isTopmostOverride)
    {
        _bookmarkTopmostPreviewOverride = isTopmostOverride;
        bool effective = isTopmostOverride ?? _config.Bookmark.IsBookmarkTopmost;
        _bookmarkManager.ApplyTopmostState(effective);
    }

    public void InvalidateBookmarkRenderCaches() => _bookmarkManager.InvalidateAllRenderCaches();
    public int DockedCount => _sessions.Values.Count(s =>
        s.Edge != DockEdge.None &&
        (s.State != DockState.Unmanaged || s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident));
    public int PinnedCount => _pinnedWindows.Count;

    public event Action? StateChanged;
    public event Action<string>? OpenRuleSettingsRequested;
    public event Action? OpenNotificationHistoryRequested;
    internal event Action<NativeMethods.RECT, DockEdge>? OpenQuickPanelRequested;
    internal event Action<BookmarkContextMenuRequest>? OpenContextMenuRequested;
    public event Action<uint, string>? ToggleProcessTrayIconRequested;
    public event Action? OpenMainWindowRequested;
    internal Func<IntPtr, bool>? IsInternalFlyoutHwnd { get; set; }

    internal void DispatchExternalBookmarkInteraction(BookmarkInteractionEvent ev)
    {
        long now = Environment.TickCount64;
        bool anyAnimating = false;
        bool changed = ProcessSingleBookmarkInteraction(ev, now, ref anyAnimating);
        if (changed || anyAnimating)
        {
            var (fsMon, _) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
            SyncBookmarksImmediate(fsMon);
            SyncRuntimeSnapshot();
            StateChanged?.Invoke();
        }
    }
    public event Action<uint, string, bool>? RestoreProcessTrayRequested;
    public event Action<string>? SessionReturnedToDockRequested;
    public event Action<string>? SilentProcessDiscoveredRequested;
    internal event Action<MediaHoverTickInfo>? MediaHoverTick;
    internal event Action? MediaFlyoutDismissRequested;

    private Func<string, bool>? _hasActiveMediaSessionForProcess;
    public Func<string, bool>? HasActiveMediaSessionForProcess
    {
        get => _hasActiveMediaSessionForProcess;
        set
        {
            _hasActiveMediaSessionForProcess = value;
            _bookmarkManager.ShouldSuppressHiddenMediaBubble = value;
        }
    }

    public void HideSiblingVisibleSessionsForMediaOverlay(IntPtr monitorHandle, DockEdge edge, IntPtr mediaTargetHwnd)
    {
        if (IsPaused || _config.Bookmark.TriggerMode != BookmarkTriggerMode.HoverClassic || edge == DockEdge.None)
            return;

        bool anyHidden = false;
        foreach (var other in _sessions.Values)
        {
            if (other.Hwnd == mediaTargetHwnd ||
                other.Edge != edge ||
                (monitorHandle != IntPtr.Zero && other.LastMonitorHandle != monitorHandle) ||
                other.State is not (DockState.Visible or DockState.SlidingToVisible) ||
                _pinnedWindows.Contains(other.Hwnd) ||
                other.InteractionMode == BookmarkSessionMode.PinnedCompare ||
                !IsHwndOwnedBySession(other.Hwnd, other) ||
                NativeMethods.IsZoomed(other.Hwnd))
            {
                continue;
            }

            other.InteractionMode = BookmarkSessionMode.None;
            other.ManualPinHold = false;
            other.MouseOutsideSinceTick = 0;
            StartSlideAnimation(other, GetRuleForSession(other), toVisible: false, notifyStateChanged: false);
            anyHidden = true;
        }

        if (anyHidden)
        {
            SyncRuntimeSnapshot();
            StateChanged?.Invoke();
        }
    }

    public void SetActiveMediaFlyoutTarget(IntPtr targetHwnd) =>
        _bookmarkManager.SetActiveMediaFlyoutTarget(targetHwnd);

    private static void ClearSessionUnreadState(DockedSession s)
    {
        s.HasUnreadPulse = false;
        s.UnreadMessageCount = 0;
        s.LatestUnreadSummary = "";
    }

    private static bool IsSameOrAliasImProcess(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        string ca = BindTargetRule.CleanProcessName(a);
        string cb = BindTargetRule.CleanProcessName(b);
        if (string.Equals(ca, cb, StringComparison.OrdinalIgnoreCase))
            return true;
        return (ca.Equals("Weixin", StringComparison.OrdinalIgnoreCase) || ca.Equals("WeChat", StringComparison.OrdinalIgnoreCase)) &&
               (cb.Equals("Weixin", StringComparison.OrdinalIgnoreCase) || cb.Equals("WeChat", StringComparison.OrdinalIgnoreCase));
    }

    public void NotifyIncomingMessage(
        string processName,
        IntPtr sourceHwnd,
        string? appKey,
        string? senderName,
        string? messagePreview,
        int unreadCount,
        bool privacyMode)
    {
        if (!_config.NotificationHub.SyncBookmarkUnreadBadge)
            return;

        DockedSession? target = null;
        if (sourceHwnd != IntPtr.Zero && _sessions.TryGetValue(sourceHwnd, out var exact))
        {
            target = exact;
        }
        else if (!string.IsNullOrWhiteSpace(processName))
        {
            foreach (var s in _sessions.Values)
            {
                if (IsSameOrAliasImProcess(s.ProcessName, processName))
                {
                    target = s;
                    break;
                }
            }
        }

        if (target == null)
            return;

        if (target.SlotState == BookmarkSlotState.Visible &&
            !target.IsHiddenByEdgeStudio &&
            IsSessionForeground(target))
        {
            return;
        }

        long now = Environment.TickCount64;
        target.HasUnreadPulse = true;
        target.UnreadPulseStartTick = now;
        int nextCount = unreadCount > target.UnreadMessageCount
            ? unreadCount
            : target.UnreadMessageCount + Math.Max(1, unreadCount);
        target.UnreadMessageCount = Math.Clamp(nextCount, 1, 999);

        if (privacyMode)
        {
            target.LatestUnreadSummary = LocalizationService.IsEnglish
                ? $"{target.UnreadMessageCount} unread message(s)"
                : $"{target.UnreadMessageCount} 条新消息";
        }
        else
        {
            string appName = NotificationHubSettings.GetAppDisplayName(appKey);
            string cleanSender = (senderName ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            string cleanPreview = (messagePreview ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            string summary;
            if (!string.IsNullOrEmpty(cleanSender) &&
                !string.IsNullOrEmpty(cleanPreview) &&
                !string.Equals(cleanSender, appName, StringComparison.OrdinalIgnoreCase))
            {
                summary = $"{cleanSender}: {cleanPreview}";
            }
            else if (!string.IsNullOrEmpty(cleanPreview))
            {
                summary = cleanPreview;
            }
            else if (!string.IsNullOrEmpty(cleanSender))
            {
                summary = cleanSender;
            }
            else
            {
                summary = LocalizationService.IsEnglish
                    ? $"{appName}: {target.UnreadMessageCount} unread"
                    : $"{appName}：{target.UnreadMessageCount} 条未读";
            }

            if (summary.Length > 44)
                summary = summary[..43] + "…";
            target.LatestUnreadSummary = summary;
        }

        var (fsMon, _) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
        SyncBookmarksImmediate(fsMon);
        StateChanged?.Invoke();
    }

    public void UpdateActiveMediaPlayingProcesses(IEnumerable<string>? processHints)
    {
        var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (processHints != null)
        {
            foreach (string raw in processHints)
            {
                string clean = BindTargetRule.CleanProcessName(raw);
                if (!string.IsNullOrWhiteSpace(clean))
                    next.Add(clean);
            }
        }

        if (_playingMediaProcesses.SetEquals(next))
            return;

        _playingMediaProcesses.Clear();
        foreach (string item in next)
            _playingMediaProcesses.Add(item);

        var (fsMon, _) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
        SyncBookmarksImmediate(fsMon);
    }

    private bool IsSessionPlayingMedia(DockedSession s)
    {
        if (_playingMediaProcesses.Count == 0)
            return false;
        if (!string.IsNullOrWhiteSpace(s.ProcessName) &&
            _playingMediaProcesses.Contains(BindTargetRule.CleanProcessName(s.ProcessName)))
        {
            return true;
        }
        return !string.IsNullOrWhiteSpace(s.CompanionProcessName) &&
               _playingMediaProcesses.Contains(BindTargetRule.CleanProcessName(s.CompanionProcessName));
    }

    public EdgeHideController(AppConfig config, DispatcherQueue dispatcherQueue, Action persistConfigCallback)
    {
        _config = config;
        _dispatcher = dispatcherQueue;
        _persistConfigCallback = persistConfigCallback;
        RefreshManagedProcessNameCache();
        _fgEventDelegate = OnWinEventForegroundChanged;
        _fgWinEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _fgEventDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        _focusEventDelegate = OnWinEventObjectFocus;
        _focusWinEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_FOCUS,
            NativeMethods.EVENT_OBJECT_FOCUS,
            IntPtr.Zero,
            _focusEventDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        _showEventDelegate = OnWinEventObjectShow;
        _showWinEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_SHOW,
            NativeMethods.EVENT_OBJECT_SHOW,
            IntPtr.Zero,
            _showEventDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        _locEventDelegate = OnWinEventObjectLocationChange;
        _timer = dispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(30);
        _timer.Tick += OnTick;
        _bookmarkManager.PointerActivityRequested += () =>
        {
            if (IsPaused) return;
            if (_dispatcher.HasThreadAccess)
                _timer.Interval = TimeSpan.FromMilliseconds(14);
            else
                _dispatcher.TryEnqueue(() => { if (!IsPaused) _timer.Interval = TimeSpan.FromMilliseconds(14); });
        };
        _timer.Start();
    }

    private static string ResolveSessionBookmarkName(DockedSession s, BindTargetRule? rule)
    {
        if (!string.IsNullOrWhiteSpace(s.CachedFriendlyName))
            return s.CachedFriendlyName;

        string? exePath = !string.IsNullOrWhiteSpace(s.CachedExePath)
            ? s.CachedExePath
            : (s.Pid != 0 ? NativeMethods.GetProcessFullPath(s.Pid) : null);
        if (!string.IsNullOrWhiteSpace(exePath))
            s.CachedExePath = exePath;
        string name = NativeMethods.ResolveAppFriendlyName(s.ProcessName, exePath);
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "未知应用", StringComparison.Ordinal))
            name = !string.IsNullOrWhiteSpace(rule?.DisplayName) ? rule.DisplayName : s.ProcessName;

        s.CachedFriendlyName = name;
        return name;
    }

    private static bool TryGetDockAreas(IntPtr hwnd, out NativeMethods.RECT work, out NativeMethods.RECT mon)
    {
        IntPtr hMon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var areas = NativeMethods.GetMonitorAreas(hMon);
        if (areas != null)
        {
            work = areas.Value.WorkArea;
            mon = areas.Value.MonitorArea;
            return true;
        }
        work = default;
        mon = default;
        return false;
    }

    private BindTargetRule? GetRuleForSession(DockedSession s) =>
        _config.Targets.FirstOrDefault(r => r.Id == s.RuleId && r.Enabled);

    private IntPtr AllocateVirtualKey() => new IntPtr(_nextVirtualSessionId--);

    private bool IsHwndOwnedBySession(IntPtr hwnd, DockedSession s)
    {
        if (!s.HasValidHwnd || hwnd == IntPtr.Zero || hwnd.ToInt64() <= 0 || !NativeMethods.IsWindow(hwnd))
            return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint curPid);
        if (curPid == 0)
            return false;
        if (curPid == s.Pid)
            return true;

        string? curProc = GetProcessExeNameCached(curPid);
        return !string.IsNullOrWhiteSpace(curProc) &&
               string.Equals(curProc, s.ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSessionProcessAlive(DockedSession s)
    {
        if (NativeMethods.IsProcessAlive(s.Pid))
            return true;

        if (string.IsNullOrWhiteSpace(s.ProcessName))
            return false;

        // 若同规则已有另一个带可见主窗的会话，说明原进程已退出，不将另一个实例误认为当前槽位
        bool anotherVisibleExists = _sessions.Values.Any(o =>
            !ReferenceEquals(o, s) &&
            o.RuleId == s.RuleId &&
            IsHwndOwnedBySession(o.Hwnd, o) &&
            NativeMethods.IsWindowVisible(o.Hwnd));
        if (anotherVisibleExists)
            return false;

        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName(BindTargetRule.CleanProcessName(s.ProcessName));
            try
            {
                foreach (var p in procs)
                {
                    uint pid = (uint)p.Id;
                    if (NativeMethods.IsProcessAlive(pid))
                    {
                        s.Pid = pid;
                        string? path = NativeMethods.GetProcessFullPath(pid);
                        if (!string.IsNullOrWhiteSpace(path))
                            s.CachedExePath = path;
                        return true;
                    }
                }
            }
            finally
            {
                foreach (var p in procs)
                {
                    try { p.Dispose(); }
                    catch { }
                }
            }
        }
        catch
        {
        }

        if (!string.IsNullOrWhiteSpace(s.CompanionProcessName))
        {
            try
            {
                var compProcs = System.Diagnostics.Process.GetProcessesByName(BindTargetRule.CleanProcessName(s.CompanionProcessName));
                try
                {
                    foreach (var p in compProcs)
                    {
                        uint pid = (uint)p.Id;
                        if (NativeMethods.IsProcessAlive(pid))
                        {
                            s.Pid = pid;
                            return true;
                        }
                    }
                }
                finally
                {
                    foreach (var p in compProcs)
                    {
                        try { p.Dispose(); }
                        catch { }
                    }
                }
            }
            catch
            {
            }
        }
        return false;
    }

    private static bool IsSessionForeground(DockedSession s)
    {
        if (!s.HasValidHwnd || s.Hwnd == IntPtr.Zero || s.Hwnd.ToInt64() <= 0)
            return false;
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        IntPtr root = NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = fg;
        return root == s.Hwnd || IsOwnedByWindow(root, s.Hwnd);
    }

    private void RebindSessionHwnd(IntPtr oldKey, DockedSession s, IntPtr newHwnd, uint newPid, string? exePath, string? newProcessName = null)
    {
        if (oldKey != newHwnd)
        {
            if (oldKey.ToInt64() > 0 && s.IsDwmTransitionsDisabled && NativeMethods.IsWindow(oldKey))
            {
                NativeMethods.SetDwmTransitionsDisabled(oldKey, false);
            }
            s.IsDwmTransitionsDisabled = false;
            _sessions.Remove(oldKey);
            _sessions[newHwnd] = s;

            // 窗口句柄切换（如登录框销毁转为主窗）：清理旧形态缓存，防止旧尺寸残留压扁新窗
            s.DockWidth = 0;
            s.DockHeight = 0;
            s.HasRestoreRect = false;
            s.HasLastKnownRect = false;
            s.ActiveFormProfileId = "";
            s.ActiveFormIsResizable = null;
            s.ActiveFormStyle = 0;
            s.LastLoggedFormValid = false;
            s.IsUsingTempPlacement = false;
            s.IsFullscreenOverrideActive = false;
            s.IsTransparentUiaHidden = false;
            s.HasSavedPreHideExStyle = false;
            s.SavedPreHideExStyle = 0;
            s.OriginalHadTransparentStyle = false;
            s.IsOffscreenKeepAliveHidden = false;
            s.OffscreenTargetX = 0;
            s.OffscreenTargetY = 0;
            s.OffscreenVirtualLeftSnapshot = 0;
            s.OffscreenVirtualTopSnapshot = 0;
            s.OffscreenVirtualRightSnapshot = 0;
            s.OffscreenVirtualBottomSnapshot = 0;
            s.WasMaximizedBeforeHide = false;
            s.IsHiddenForFullscreen = false;
            s.NeedsRelocateAfterMinimize = false;
        }
        s.Hwnd = newHwnd;
        s.Pid = newPid;
        if (!string.IsNullOrWhiteSpace(newProcessName))
            s.ProcessName = newProcessName;
        s.HasValidHwnd = true;
        if (!string.IsNullOrWhiteSpace(exePath))
            s.CachedExePath = exePath;
    }

    private bool IsSessionStaleOrTrayResident(IntPtr key, DockedSession s)
    {
        if (s.SlotState == BookmarkSlotState.TrayResident)
            return true;
        if (!IsHwndOwnedBySession(key, s))
            return true;
        if (!s.IsHiddenForFullscreen && !s.IsHiddenByEdgeStudio && !NativeMethods.IsWindowVisible(key))
            return true;
        return false;
    }

    private (IntPtr Key, DockedSession Session)? TryFindRebindCandidate(BindTargetRule matched, string procName, string? exePath)
    {
        var stale = _sessions
            .Where(kv => IsSessionStaleOrTrayResident(kv.Key, kv.Value))
            .ToList();
        if (stale.Count == 0)
            return null;

        if (!string.IsNullOrEmpty(matched.Id))
        {
            var byRule = stale
                .Where(kv => string.Equals(kv.Value.RuleId, matched.Id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(kv => kv.Value.Edge != DockEdge.None)
                .ThenByDescending(kv => kv.Value.SlotState == BookmarkSlotState.TrayResident)
                .FirstOrDefault();
            if (byRule.Value != null)
                return (byRule.Key, byRule.Value);
        }

        var byExeOrProc = stale
            .Where(kv =>
                (!string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(kv.Value.CachedExePath) &&
                 string.Equals(kv.Value.CachedExePath, exePath, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(procName) && !string.IsNullOrWhiteSpace(kv.Value.ProcessName) &&
                 string.Equals(kv.Value.ProcessName, procName, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(kv => kv.Value.Edge != DockEdge.None)
            .ThenByDescending(kv => kv.Value.SlotState == BookmarkSlotState.TrayResident)
            .FirstOrDefault();
        if (byExeOrProc.Value != null)
            return (byExeOrProc.Key, byExeOrProc.Value);

        return null;
    }

    private bool DeduplicateRuleSessions()
    {
        var toRemove = new List<IntPtr>();
        foreach (var group in _sessions
                     .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.RuleId))
                     .GroupBy(kv => kv.Value.RuleId, StringComparer.OrdinalIgnoreCase))
        {
            var trayItems = group
                .Where(kv => kv.Value.SlotState == BookmarkSlotState.TrayResident)
                .ToList();
            if (trayItems.Count == 0)
                continue;

            bool hasActiveLive = group.Any(kv =>
                kv.Value.SlotState != BookmarkSlotState.TrayResident &&
                kv.Key.ToInt64() > 0 &&
                IsHwndOwnedBySession(kv.Key, kv.Value) &&
                NativeMethods.IsWindow(kv.Key));

            if (hasActiveLive)
            {
                foreach (var t in trayItems)
                    toRemove.Add(t.Key);
            }
            else if (trayItems.Count > 1)
            {
                var ordered = trayItems
                    .OrderByDescending(kv => kv.Value.Edge != DockEdge.None)
                    .ThenByDescending(kv => kv.Value.HasLastKnownRect)
                    .ThenByDescending(kv => kv.Value.HasValidHwnd && kv.Key.ToInt64() > 0 && NativeMethods.IsWindow(kv.Key))
                    .ToList();
                for (int i = 1; i < ordered.Count; i++)
                    toRemove.Add(ordered[i].Key);
            }
        }

        if (toRemove.Count == 0)
            return false;

        foreach (var key in toRemove)
            _sessions.Remove(key);
        return true;
    }

    private void ReleaseSessionWithSafetyInterlock(DockedSession s, BindTargetRule? prevRule, bool clearConfigHideFlags)
    {
        if (IsHwndOwnedBySession(s.Hwnd, s))
        {
            if (NativeMethods.IsIconic(s.Hwnd))
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_RESTORE);
            }

            bool wasHiddenAny = s.IsHiddenByEdgeStudio ||
                                s.IsHiddenForFullscreen ||
                                s.IsTaskbarTabHidden ||
                                (prevRule is { HideFromTaskbar: true }) ||
                                _config.TrayDeepHide.ProcessNames.Contains(s.ProcessName, StringComparer.OrdinalIgnoreCase);
            if (!NativeMethods.IsWindowVisible(s.Hwnd) && wasHiddenAny)
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            }

            RestoreSession(s, prevRule, removeTopMost: true);

            NativeMethods.SetTaskbarIconVisible(s.Hwnd, true);
            WindowRestoreHelper.TryAddTaskbarTab(s.Hwnd);
            _standaloneTaskbarHidden.Remove(s.Hwnd);
            s.IsTaskbarTabHidden = false;
        }

        if (clearConfigHideFlags && prevRule is { HideFromTaskbar: true })
        {
            prevRule.HideFromTaskbar = false;
            _persistConfigCallback();
        }

        RestoreProcessTrayRequested?.Invoke(s.Pid, s.ProcessName, clearConfigHideFlags);
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        RefreshManagedProcessNameCache();
        if (!_config.BlockOnFullscreen)
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            RestoreAllFullscreenHiddenSessions();
        }
        ReconcileSessionsWithRules();
        ScanMatchingWindows();
        DiscoverSilentPendingProcesses(Environment.TickCount64, force: true);
        DeduplicateRuleSessions();
        var (fsMon, fsHwnd) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
        _pinOverlayManager.SyncOverlays(_pinnedWindows, _config.PinBorder, fsMon, fsHwnd, IsPaused);
        _bookmarkManager.InvalidateRenderCache();
        SyncBookmarksImmediate(fsMon);
        _bookmarkManager.ApplyTopmostState(_bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost);
        SyncStandaloneTaskbarIcons(Environment.TickCount64, force: true);
        StateChanged?.Invoke();
    }

    public void SetPaused(bool paused)
    {
        if (IsPaused == paused) return;
        IsPaused = paused;
        if (paused)
        {
            foreach (var s in _sessions.Values)
            {
                s.LaunchAnchoringUntil = 0;
            }
            _hasActiveLaunchAnchors = false;
            UninstallLocationChangeHook();
            NativeMethods.RestoreHiddenSystemTaskbars();
            _pinOverlayManager.DestroyAll();
            _bookmarkManager.DestroyAll();
            RestoreAllStandaloneTaskbarIcons();
            RestoreAllWindows(removeTopMost: false, keepPinned: true);
            SyncRuntimeSnapshot();
            MediaFlyoutDismissRequested?.Invoke();
        }
        StateChanged?.Invoke();
    }

    public void TogglePause() => SetPaused(!IsPaused);

    public void HandleDesktopDoubleClick()
    {
        if (IsPaused || !_config.DesktopDoubleClick.Enabled)
            return;
        if (_config.BlockOnFullscreen && GetActiveFullscreenMonitor().Monitor != IntPtr.Zero)
            return;

        ScanMatchingWindows();

        switch (_config.DesktopDoubleClick.Mode)
        {
            case DesktopDoubleClickMode.DockLastActiveWindow:
                if (TryDockSpecificWindowImmediately(_lastActiveStandardAppHwnd))
                    return;
                ToggleAllDockedSessions();
                break;

            case DesktopDoubleClickMode.ToggleSelectedRules:
                ToggleSelectedRulesSessions();
                break;

            default:
                ToggleAllDockedSessions();
                break;
        }
    }

    private void ToggleAllDockedSessions()
    {
        foreach (var s in _sessions.Values)
        {
            var rule = GetRuleForSession(s);
            if (s.Edge == DockEdge.None && rule is { LastEdge: not DockEdge.None })
            {
                s.Edge = rule.LastEdge;
            }
        }

        var docked = _sessions.Values.Where(s => s.Edge != DockEdge.None && IsHwndOwnedBySession(s.Hwnd, s)).ToList();
        if (docked.Count == 0 && _sessions.Count == 1)
        {
            var only = _sessions.Values.First();
            var onlyRule = GetRuleForSession(only);
            AutoSnapNearestHorizontalEdge(only, onlyRule);
            if (only.Edge != DockEdge.None)
            {
                ToggleSingleSessionSlide(only, onlyRule);
            }
            return;
        }

        bool anyHidden = docked.Any(s => s.State is DockState.Hidden or DockState.SlidingToHidden);
        foreach (var s in docked)
        {
            var rule = GetRuleForSession(s);
            if (anyHidden)
            {
                if (s.State is DockState.Hidden or DockState.SlidingToHidden or DockState.Unmanaged)
                {
                    s.ManualPinHold = true;
                    s.ManualHideSuppressUntilClear = false;
                    s.MouseOutsideSinceTick = 0;
                    StartSlideAnimation(s, rule, toVisible: true);
                }
            }
            else if (s.State is DockState.Visible or DockState.SlidingToVisible or DockState.Unmanaged)
            {
                s.InteractionMode = BookmarkSessionMode.None;
                s.ManualPinHold = false;
                s.IsUsingTempPlacement = false;
                s.IsFullscreenOverrideActive = false;
                s.ManualHideSuppressUntilClear = true;
                s.MouseOutsideSinceTick = 0;
                StartSlideAnimation(s, rule, toVisible: false);
            }
        }
    }

    private void ToggleSelectedRulesSessions()
    {
        var selectedIds = _config.DesktopDoubleClick.SelectedRuleIds.ToHashSet(StringComparer.Ordinal);
        bool enabledAny = false;
        if (selectedIds.Count > 0)
        {
            foreach (var r in _config.Targets)
            {
                if (selectedIds.Contains(r.Id) && !r.Enabled)
                {
                    r.Enabled = true;
                    enabledAny = true;
                }
            }
            if (enabledAny)
            {
                _persistConfigCallback();
                ScanMatchingWindows();
            }
        }

        var targetSessions = _sessions.Values
            .Where(s => IsHwndOwnedBySession(s.Hwnd, s) && (selectedIds.Count == 0 || selectedIds.Contains(s.RuleId)))
            .ToList();

        if (targetSessions.Count == 0)
            return;

        bool anyNeedHide = targetSessions.Any(s =>
            s.Edge == DockEdge.None || s.State is DockState.Unmanaged or DockState.Visible or DockState.SlidingToVisible);

        foreach (var s in targetSessions)
        {
            var rule = GetRuleForSession(s);
            if (anyNeedHide)
            {
                s.InteractionMode = BookmarkSessionMode.None;
                s.IsUsingTempPlacement = false;
                s.IsFullscreenOverrideActive = false;
                DockSessionToHiddenImmediately(s, rule);
            }
            else
            {
                s.ManualPinHold = true;
                s.ManualHideSuppressUntilClear = false;
                s.MouseOutsideSinceTick = 0;
                StartSlideAnimation(s, rule, toVisible: true);
            }
        }

        StateChanged?.Invoke();
    }

    private bool TryDockSpecificWindowImmediately(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd) ||
            !NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
        {
            return false;
        }

        if (_sessions.TryGetValue(hWnd, out var existing) &&
            existing.Edge != DockEdge.None &&
            existing.State is DockState.Hidden or DockState.SlidingToHidden)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return false;

        string cls = NativeMethods.GetWindowClass(hWnd);
        if (NativeMethods.IsSystemIgnoredClass(cls))
            return false;

        if (NativeMethods.IsTargetWindowElevatedBlocked(hWnd))
            return false;

        string? procName = GetProcessExeNameCached(pid);
        if (string.IsNullOrWhiteSpace(procName))
            return false;

        if (!NativeMethods.GetWindowRect(hWnd, out var rect) || rect.Width < 100 || rect.Height < 80)
            return false;

        string title = NativeMethods.GetWindowTitle(hWnd);
        var candidate = new DesktopWindowCandidate(hWnd, pid, procName, null, cls, title, rect.Width, rect.Height);
        BindAndHideWindowImmediately(candidate);
        return true;
    }

    public void BindAndHideWindowImmediately(DesktopWindowCandidate win)
    {
        if (!NativeMethods.IsWindow(win.Hwnd) || !NativeMethods.GetWindowRect(win.Hwnd, out var winRect))
            return;
        if (NativeMethods.IsTargetWindowElevatedBlocked(win.Hwnd))
            return;

        var mon = NativeMethods.GetMonitorWorkArea(win.Hwnd);
        DockEdge fallbackEdge = mon != null ? ChooseNearestEdge(winRect, mon.Value) : DockEdge.Right;
        int fallbackOffset = fallbackEdge is DockEdge.Top or DockEdge.Bottom ? winRect.Left : winRect.Top;

        var rule = _config.Targets.FirstOrDefault(r =>
            r.MatchesWindow(win.ProcessName, win.ClassName, win.Title, win.Width));

        if (rule == null)
        {
            rule = _config.Targets.FirstOrDefault(r =>
                !r.Enabled &&
                string.Equals(r.ProcessName, win.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(r.ClassName) || string.Equals(r.ClassName, win.ClassName, StringComparison.Ordinal)));
        }

        if (rule != null)
        {
            rule.Enabled = true;
            rule.AutoRedock = true;
            if (rule.LastEdge == DockEdge.None)
            {
                rule.LastEdge = fallbackEdge;
                rule.LastOffset = fallbackOffset;
            }
        }
        else
        {
            string? exePath = win.ExecutablePath ?? NativeMethods.GetProcessFullPath(win.Pid);
            string appDisplayName = NativeMethods.ResolveAppFriendlyName(win.ProcessName, exePath, win.Title);

            rule = new BindTargetRule
            {
                DisplayName = appDisplayName,
                ProcessName = win.ProcessName,
                RememberSize = true,
                EnableMultiFormMemory = true,
                SavedWidth = 0,
                SavedHeight = 0,
                AutoRedock = true,
                LastEdge = fallbackEdge,
                LastOffset = fallbackOffset,
                Enabled = true
            };
            rule.SeedInitialWindowForm(win.Hwnd, winRect.Width, winRect.Height);
            _config.Targets.Add(rule);
        }

        _persistConfigCallback();
        RefreshManagedProcessNameCache();
        ScanMatchingWindows();

        string? cachedExe = win.ExecutablePath ?? NativeMethods.GetProcessFullPath(win.Pid);
        if (!string.IsNullOrWhiteSpace(cachedExe) && !string.Equals(rule.ExePath, cachedExe, StringComparison.OrdinalIgnoreCase))
        {
            rule.ExePath = cachedExe;
            _persistConfigCallback();
        }
        if (!_sessions.TryGetValue(win.Hwnd, out var session))
        {
            var rebind = TryFindRebindCandidate(rule, win.ProcessName, cachedExe);
            if (rebind is { } cand)
            {
                session = cand.Session;
                RebindSessionHwnd(cand.Key, session, win.Hwnd, win.Pid, cachedExe, win.ProcessName);
                session.RuleId = rule.Id;
                session.DisplayName = rule.DisplayName;
                session.SlotState = BookmarkSlotState.Visible;
                session.State = session.Edge != DockEdge.None ? DockState.Visible : DockState.Unmanaged;
                session.TrayResidentFallbackCheckTick = 0;
                session.TrayFallbackTriggered = false;
                session.LastKnownRect = winRect;
                session.HasLastKnownRect = true;
            }
            else
            {
                session = new DockedSession
                {
                    Hwnd = win.Hwnd,
                    Pid = win.Pid,
                    ProcessName = win.ProcessName,
                    RuleId = rule.Id,
                    DisplayName = rule.DisplayName,
                    CachedExePath = cachedExe ?? "",
                    LastKnownRect = winRect,
                    HasLastKnownRect = true
                };
                _sessions[win.Hwnd] = session;
            }
        }
        else
        {
            session.RuleId = rule.Id;
            session.DisplayName = rule.DisplayName;
            session.HasValidHwnd = true;
            if (!string.IsNullOrWhiteSpace(cachedExe))
                session.CachedExePath = cachedExe;
            session.LastKnownRect = winRect;
            session.HasLastKnownRect = true;
        }

        DockSessionToHiddenImmediately(session, rule);
        StateChanged?.Invoke();
    }

    private void DockSessionToHiddenImmediately(DockedSession s, BindTargetRule? rule)
    {
        if (!NativeMethods.GetWindowRect(s.Hwnd, out var rect))
            return;
        if (!TryGetDockAreas(s.Hwnd, out var work, out var mon)) return;

        DockEdge edge = s.Edge != DockEdge.None
            ? s.Edge
            : (rule is { LastEdge: not DockEdge.None } ? rule.LastEdge : ChooseNearestEdge(rect, work));

        s.Edge = edge;
        CaptureSessionRestoreRect(s, rule, rect);
        EnsureDwmTransitionsDisabled(s);

        var (desiredW, desiredH, _) = ResolveDesiredSize(s.Hwnd, rule, work, rect.Width, rect.Height);
        s.DockWidth = desiredW;
        s.DockHeight = desiredH;

        RecordWindowSizeIfChanged(s.Hwnd, rule, desiredW, desiredH);
        RecordDockPlacementIfChanged(rule, s.Edge, rect);

        s.ManualPinHold = false;
        s.ManualHideSuppressUntilClear = true;
        s.MouseOutsideSinceTick = 0;
        StartSlideAnimation(s, rule, toVisible: false);
    }

    public void ToggleSlideManual()
    {
        if (IsPaused) return;
        if (_config.BlockOnFullscreen && GetActiveFullscreenMonitor().Monitor != IntPtr.Zero)
            return;

        ScanMatchingWindows();
        if (_sessions.Count == 0) return;

        NativeMethods.GetCursorPos(out var cursor);

        DockedSession? target = null;
        foreach (var s in _sessions.Values)
        {
            if (IsHwndOwnedBySession(s.Hwnd, s) &&
                !s.IsHiddenByEdgeStudio &&
                NativeMethods.IsWindowVisible(s.Hwnd) &&
                NativeMethods.GetWindowRect(s.Hwnd, out var r))
            {
                if (r.Contains(cursor, inflate: 2))
                {
                    target = s;
                    break;
                }
            }
        }

        if (target != null)
        {
            ToggleSingleSessionSlide(target, GetRuleForSession(target));
            return;
        }

        var docked = _sessions.Values.Where(s => s.Edge != DockEdge.None && IsHwndOwnedBySession(s.Hwnd, s)).ToList();
        if (docked.Count == 0 && _sessions.Count == 1)
        {
            var only = _sessions.Values.First();
            var onlyRule = GetRuleForSession(only);
            AutoSnapNearestHorizontalEdge(only, onlyRule);
            if (only.Edge != DockEdge.None)
            {
                ToggleSingleSessionSlide(only, onlyRule);
            }
            return;
        }

        bool anyHidden = docked.Any(s => s.State is DockState.Hidden or DockState.SlidingToHidden);
        foreach (var s in docked)
        {
            var rule = GetRuleForSession(s);
            if (anyHidden && s.State is DockState.Hidden or DockState.SlidingToHidden)
            {
                s.ManualPinHold = true;
                s.ManualHideSuppressUntilClear = false;
                s.MouseOutsideSinceTick = 0;
                StartSlideAnimation(s, rule, toVisible: true);
            }
            else if (!anyHidden && s.State is DockState.Visible or DockState.SlidingToVisible)
            {
                s.InteractionMode = BookmarkSessionMode.None;
                s.ManualPinHold = false;
                s.IsUsingTempPlacement = false;
                s.IsFullscreenOverrideActive = false;
                s.ManualHideSuppressUntilClear = true;
                s.MouseOutsideSinceTick = 0;
                StartSlideAnimation(s, rule, toVisible: false);
            }
        }
    }

    public (bool Changed, string Message) ToggleBindWindowUnderCursor()
    {
        NativeMethods.GetCursorPos(out var cursor);
        IntPtr hit = NativeMethods.WindowFromPoint(cursor);
        if (hit == IntPtr.Zero)
            return (false, "未检测到鼠标指向的窗口");

        IntPtr root = NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = hit;

        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return (false, "不能绑定贴边工具自身的窗口");

        string cls = NativeMethods.GetWindowClass(root);
        if (NativeMethods.IsSystemIgnoredClass(cls))
            return (false, "不能绑定系统桌面或任务栏窗口");

        if (NativeMethods.IsTargetWindowElevatedBlocked(root))
            return (false, "该窗口以管理员权限运行，请以管理员身份启动 EdgeStudio 后再贴边控制。");

        string? procName = GetProcessExeNameCached(pid);
        if (string.IsNullOrWhiteSpace(procName))
            return (false, "无法读取目标窗口的进程信息");

        string title = NativeMethods.GetWindowTitle(root);
        NativeMethods.GetWindowRect(root, out var rect);
        var mon = NativeMethods.GetMonitorWorkArea(root);

        var matchedRule = _config.Targets.FirstOrDefault(r =>
            r.Enabled && r.MatchesWindow(procName, cls, title, rect.Width));

        if (matchedRule != null)
        {
            matchedRule.Enabled = false;
            _persistConfigCallback();
            RefreshManagedProcessNameCache();
            ReconcileSessionsWithRules();
            StateChanged?.Invoke();
            return (true, $"已停用贴边绑定：{matchedRule.DisplayName}");
        }

        var disabledRule = _config.Targets.FirstOrDefault(r =>
            !r.Enabled &&
            string.Equals(r.ProcessName, procName, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrEmpty(r.ClassName) || string.Equals(r.ClassName, cls, StringComparison.Ordinal)));

        if (disabledRule != null)
        {
            disabledRule.Enabled = true;
            if (disabledRule.LastEdge == DockEdge.None && mon != null)
            {
                disabledRule.LastEdge = ChooseNearestEdge(rect, mon.Value);
                disabledRule.LastOffset = disabledRule.LastEdge is DockEdge.Top or DockEdge.Bottom ? rect.Left : rect.Top;
            }
            _persistConfigCallback();
            ScanMatchingWindows();
            StateChanged?.Invoke();
            return (true, $"已重新启用贴边绑定：{disabledRule.DisplayName}");
        }

        string? fullExePath = NativeMethods.GetProcessFullPath(pid);
        string appDisplayName = NativeMethods.ResolveAppFriendlyName(procName, fullExePath, title);

        DockEdge initialEdge = mon != null ? ChooseNearestEdge(rect, mon.Value) : DockEdge.Right;
        int initialOffset = initialEdge is DockEdge.Top or DockEdge.Bottom ? rect.Left : rect.Top;

        var newRule = new BindTargetRule
        {
            DisplayName = appDisplayName,
            ProcessName = procName,
            ExePath = fullExePath ?? "",
            RememberSize = true,
            EnableMultiFormMemory = true,
            SavedWidth = 0,
            SavedHeight = 0,
            AutoRedock = true,
            LastEdge = initialEdge,
            LastOffset = initialOffset,
            Enabled = true
        };
        newRule.SeedInitialWindowForm(root, rect.Width, rect.Height);

        _config.Targets.Add(newRule);
        _persistConfigCallback();
        RefreshManagedProcessNameCache();
        ScanMatchingWindows();
        StateChanged?.Invoke();
        return (true, $"已绑定并贴边记忆：{newRule.DisplayName}");
    }

    public bool IsWindowPinned(IntPtr hWnd) =>
        hWnd != IntPtr.Zero && _pinnedWindows.Contains(hWnd);

    public (bool Changed, bool IsPinned, string Message) TogglePinWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            return (false, false, LocalizationService.Tr("目标窗口无效或已关闭", "Target window is invalid or closed"));

        IntPtr root = NativeMethods.GetAncestor(hWnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = hWnd;

        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return (false, false, LocalizationService.Tr("不能置顶工具自身的控制窗口", "Cannot pin EdgeStudio's own control window"));

        string cls = NativeMethods.GetWindowClass(root);
        if (NativeMethods.IsSystemIgnoredClass(cls))
            return (false, false, LocalizationService.Tr("不能置顶系统桌面或任务栏窗口", "Cannot pin system desktop or taskbar windows"));

        string title = NativeMethods.GetWindowTitle(root);
        string shortTitle = string.IsNullOrWhiteSpace(title)
            ? (GetProcessExeNameCached(pid) ?? LocalizationService.Tr("窗口", "Window"))
            : (title.Length > 24 ? title[..24] + "..." : title);

        if (_pinnedWindows.Remove(root))
        {
            bool sameOwner = !_pinnedWindowPids.Remove(root, out uint expectedPid) || expectedPid == 0 || expectedPid == pid;
            if (sameOwner)
            {
                if (_sessions.TryGetValue(root, out var dockedSession) && dockedSession.Edge != DockEdge.None)
                {
                    dockedSession.ManualPinHold = false;
                }
                else
                {
                    SetTopMostFlag(root, false);
                }
                var (fsMonOff, fsHwndOff) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
                _pinOverlayManager.SyncOverlays(_pinnedWindows, _config.PinBorder, fsMonOff, fsHwndOff, IsPaused);
                MaintainAuxiliaryPopups(Environment.TickCount64, fsMonOff, forceImmediate: true);
                SyncRuntimeSnapshot();
                StateChanged?.Invoke();
                return (true, false, LocalizationService.IsEnglish ? $"Unpinned: {shortTitle}" : $"已取消钉在最前端：{shortTitle}");
            }
        }

        _pinnedWindows.Add(root);
        _pinnedWindowPids[root] = pid;
        SetTopMostFlag(root, true);

        if (_sessions.TryGetValue(root, out var session) && session.Edge != DockEdge.None)
        {
            session.ManualPinHold = true;
            session.ManualHideSuppressUntilClear = false;
            session.MouseOutsideSinceTick = 0;
            if (session.State is DockState.Hidden or DockState.SlidingToHidden)
            {
                StartSlideAnimation(session, GetRuleForSession(session), toVisible: true);
            }
        }

        var (fsMonOn, fsHwndOn) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
        _pinOverlayManager.SyncOverlays(_pinnedWindows, _config.PinBorder, fsMonOn, fsHwndOn, IsPaused);
        MaintainAuxiliaryPopups(Environment.TickCount64, fsMonOn, forceImmediate: true);
        SyncRuntimeSnapshot();
        StateChanged?.Invoke();
        return (true, true, LocalizationService.IsEnglish ? $"Pinned on top: {shortTitle}" : $"已钉在最前端：{shortTitle}");
    }

    public (bool Changed, bool IsPinned, string Message) TogglePinWindowUnderCursor()
    {
        NativeMethods.GetCursorPos(out var cursor);
        IntPtr hit = NativeMethods.WindowFromPoint(cursor);
        if (hit == IntPtr.Zero)
            return (false, false, LocalizationService.Tr("未检测到鼠标指向的窗口", "No window detected under cursor"));
        return TogglePinWindow(hit);
    }

    private void MaintainPinnedWindows(IntPtr activeFullscreenMon, IntPtr activeFullscreenHwnd)
    {
        if (_pinnedWindows.Count == 0) return;

        var dead = new List<IntPtr>();
        foreach (IntPtr h in _pinnedWindows)
        {
            if (!NativeMethods.IsWindow(h))
            {
                dead.Add(h);
                continue;
            }
            if (_pinnedWindowPids.TryGetValue(h, out uint expectedPid) && expectedPid != 0)
            {
                NativeMethods.GetWindowThreadProcessId(h, out uint livePid);
                if (livePid != expectedPid)
                {
                    dead.Add(h);
                    continue;
                }
            }

            if (activeFullscreenMon != IntPtr.Zero &&
                h != activeFullscreenHwnd &&
                NativeMethods.MonitorFromWindow(h, NativeMethods.MONITOR_DEFAULTTONEAREST) == activeFullscreenMon)
            {
                continue;
            }

            if (NativeMethods.IsWindowVisible(h) && !NativeMethods.IsIconic(h))
            {
                int exStyle = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
                if ((exStyle & NativeMethods.WS_EX_TOPMOST) == 0)
                {
                    SetTopMostFlag(h, true);
                }
            }
        }

        if (dead.Count > 0)
        {
            foreach (var d in dead)
            {
                _pinnedWindows.Remove(d);
                _pinnedWindowPids.Remove(d);
            }
            SyncRuntimeSnapshot();
            StateChanged?.Invoke();
        }
    }

    internal static DockEdge ChooseNearestEdge(NativeMethods.RECT rect, NativeMethods.RECT work)
    {
        int distLeft = Math.Abs(rect.Left - work.Left);
        int distRight = Math.Abs(work.Right - rect.Right);
        int distTop = Math.Abs(rect.Top - work.Top);
        int distBottom = Math.Abs(work.Bottom - rect.Bottom);

        if (distTop <= 80 && distTop <= distLeft && distTop <= distRight && distTop <= distBottom)
            return DockEdge.Top;
        if (distBottom <= 80 && distBottom <= distLeft && distBottom <= distRight)
            return DockEdge.Bottom;
        return distLeft <= distRight ? DockEdge.Left : DockEdge.Right;
    }

    private void ToggleSingleSessionSlide(DockedSession s, BindTargetRule? rule)
    {
        if (s.State is DockState.Hidden or DockState.SlidingToHidden)
        {
            s.ManualPinHold = true;
            s.ManualHideSuppressUntilClear = false;
            s.MouseOutsideSinceTick = 0;
            StartSlideAnimation(s, rule, toVisible: true);
        }
        else
        {
            s.ManualPinHold = false;
            s.ManualHideSuppressUntilClear = true;
            s.MouseOutsideSinceTick = 0;
            StartSlideAnimation(s, rule, toVisible: false);
        }
    }

    private void AutoSnapNearestHorizontalEdge(DockedSession s, BindTargetRule? rule)
    {
        if (!NativeMethods.GetWindowRect(s.Hwnd, out var rect)) return;
        var work = NativeMethods.GetMonitorWorkArea(s.Hwnd);
        if (work == null) return;

        s.Edge = ChooseNearestEdge(rect, work.Value);
        s.DockWidth = rect.Width;
        s.DockHeight = rect.Height;
        EnsureSessionTopMost(s, true);
        RecordDockPlacementIfChanged(rule, s.Edge, rect);
    }

    public void RestoreAllWindows(bool removeTopMost, bool keepPinned = false)
    {
        DemoteAllPromotedPopups();
        _bookmarkManager.DestroyAll();
        RestoreAllStandaloneTaskbarIcons();
        foreach (var s in _sessions.Values.ToList())
        {
            RestoreSession(s, GetRuleForSession(s), removeTopMost);
        }
        if (removeTopMost)
        {
            _sessions.Clear();
            if (!keepPinned)
            {
                foreach (IntPtr pinnedHwnd in _pinnedWindows)
                {
                    try
                    {
                        if (NativeMethods.IsWindow(pinnedHwnd))
                        {
                            NativeMethods.GetWindowThreadProcessId(pinnedHwnd, out uint livePid);
                            if (!_pinnedWindowPids.TryGetValue(pinnedHwnd, out uint expectedPid) || expectedPid == 0 || expectedPid == livePid)
                            {
                                SetTopMostFlag(pinnedHwnd, false);
                            }
                        }
                    }
                    catch { }
                }
                _pinnedWindows.Clear();
                _pinnedWindowPids.Clear();
                _pinOverlayManager.DestroyAll();
            }
        }
        SyncRuntimeSnapshot();
        StateChanged?.Invoke();
    }

    public bool RestoreAllManagedWindowsSync(int maxTotalMs = 1800)
    {
        try { _timer.Stop(); } catch { }
        _hasActiveLaunchAnchors = false;
        _hasHiddenManagedSession = false;
        try { UninstallLocationChangeHook(); } catch { }
        bool allOk = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try { NativeMethods.RestoreHiddenSystemTaskbars(); }
        catch { allOk = false; }

        try { _pinOverlayManager.DestroyAll(); }
        catch { }

        try { _bookmarkManager.DestroyAll(); }
        catch { }

        try { DemoteAllPromotedPopups(); }
        catch { }

        try { RestoreAllStandaloneTaskbarIcons(); }
        catch { allOk = false; }

        foreach (var s in _sessions.Values.ToList())
        {
            try
            {
                bool forceAsync = sw.ElapsedMilliseconds >= maxTotalMs;
                RestoreSession(s, GetRuleForSession(s), removeTopMost: true, forceAsync: forceAsync);
            }
            catch
            {
                allOk = false;
            }
        }

        _sessions.Clear();
        foreach (IntPtr pinnedHwnd in _pinnedWindows)
        {
            try
            {
                if (NativeMethods.IsWindow(pinnedHwnd))
                {
                    NativeMethods.GetWindowThreadProcessId(pinnedHwnd, out uint livePid);
                    if (!_pinnedWindowPids.TryGetValue(pinnedHwnd, out uint expectedPid) || expectedPid == 0 || expectedPid == livePid)
                    {
                        SetTopMostFlag(pinnedHwnd, false);
                    }
                }
            }
            catch
            {
                allOk = false;
            }
        }
        _pinnedWindows.Clear();
        _pinnedWindowPids.Clear();
        SyncRuntimeSnapshot();
        if (_dispatcher.HasThreadAccess)
        {
            StateChanged?.Invoke();
        }
        return allOk;
    }

    public void RestoreAllHiddenNow()
    {
        try { NativeMethods.RestoreHiddenSystemTaskbars(); }
        catch { }

        MediaFlyoutDismissRequested?.Invoke();
        DemoteAllPromotedPopups();
        _bookmarkManager.DestroyAll();
        RestoreAllStandaloneTaskbarIcons();

        foreach (var s in _sessions.Values.ToList())
        {
            if (IsHwndOwnedBySession(s.Hwnd, s))
            {
                RestoreTransparentUiaHide(s);
                if (NativeMethods.IsIconic(s.Hwnd))
                    NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_RESTORE);
                else if (!NativeMethods.IsWindowVisible(s.Hwnd))
                    NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            }
            else
            {
                s.IsTransparentUiaHidden = false;
                s.HasSavedPreHideExStyle = false;
                s.SavedPreHideExStyle = 0;
                s.OriginalHadTransparentStyle = false;
            }

            s.IsOffscreenKeepAliveHidden = false;
            s.IsHiddenByEdgeStudio = false;
            RestoreSession(s, GetRuleForSession(s), removeTopMost: true);
            if (s.IsTaskbarTabHidden && IsHwndOwnedBySession(s.Hwnd, s))
            {
                NativeMethods.SetTaskbarIconVisible(s.Hwnd, true);
                s.IsTaskbarTabHidden = false;
            }
        }

        _sessions.Clear();
        _hasHiddenManagedSession = false;
        SyncRuntimeSnapshot();
        StateChanged?.Invoke();
    }

    private void RestoreSession(DockedSession s, BindTargetRule? rule, bool removeTopMost, bool forceAsync = false)
    {
        try
        {
            bool validHwnd = IsHwndOwnedBySession(s.Hwnd, s);
            bool wasTransparent = s.IsTransparentUiaHidden;
            bool wasOffscreen = s.IsOffscreenKeepAliveHidden;
            bool wasSwHidden = s.IsHiddenByEdgeStudio || wasTransparent || wasOffscreen;
            if (removeTopMost && validHwnd)
            {
                RestoreDwmTransitionsIfNeeded(s);
            }

            if (s.IsHiddenForFullscreen || s.IsHiddenByEdgeStudio || wasTransparent || wasOffscreen)
            {
                if (validHwnd)
                {
                    RestoreTransparentUiaHide(s);
                    NativeMethods.ShowWindow(s.Hwnd, (s.IsHiddenByEdgeStudio || wasTransparent || wasOffscreen) ? NativeMethods.SW_SHOW : NativeMethods.SW_SHOWNOACTIVATE);
                }
                else
                {
                    s.IsTransparentUiaHidden = false;
                    s.HasSavedPreHideExStyle = false;
                    s.SavedPreHideExStyle = 0;
                    s.OriginalHadTransparentStyle = false;
                }
                s.IsOffscreenKeepAliveHidden = false;
                s.NeedsRelocateAfterMinimize = false;
                s.IsHiddenForFullscreen = false;
                s.IsHiddenByEdgeStudio = false;
                s.IsUsingTempPlacement = false;
                s.IsFullscreenOverrideActive = false;
            }

            bool stillPinned = validHwnd && _pinnedWindows.Contains(s.Hwnd);
            bool dropTop = removeTopMost && !stillPinned;

            if (validHwnd)
            {
                bool hung = forceAsync || WindowRestoreHelper.IsWindowHung(s.Hwnd, 300);
                uint asyncBit = hung ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;

                if (NativeMethods.GetWindowRect(s.Hwnd, out var rect))
                {
                    NativeMethods.RECT work = default;
                    NativeMethods.RECT mon = default;
                    bool hasDockAreas = false;
                    if (s.Edge != DockEdge.None)
                    {
                        if (wasOffscreen && s.LastMonitorHandle != IntPtr.Zero &&
                            NativeMethods.GetMonitorAreas(s.LastMonitorHandle) is { } origAreas)
                        {
                            work = origAreas.WorkArea;
                            mon = origAreas.MonitorArea;
                            hasDockAreas = true;
                        }
                        else if (TryGetDockAreas(s.Hwnd, out work, out mon))
                        {
                            hasDockAreas = true;
                        }
                    }

                    if (hasDockAreas && s.Edge != DockEdge.None)
                    {
                        var anchorRect = s.HasRestoreRect
                            ? new NativeMethods.RECT { Left = s.RestoreLeft, Top = s.RestoreTop, Right = s.RestoreRight, Bottom = s.RestoreBottom }
                            : (s.HasLastKnownRect ? s.LastKnownRect : rect);
                        int w = s.DockWidth > 0 ? s.DockWidth : Math.Max(100, anchorRect.Width);
                        int h = s.DockHeight > 0 ? s.DockHeight : Math.Max(80, anchorRect.Height);
                        var (visX, visY) = ComputeTargetPosition(s.Edge, rule, work, mon, anchorRect, w, h, visible: true);
                        WindowRestoreHelper.ComputeSafeVisibleRect(
                            visX, visY, visX + w, visY + h,
                            out int safeX, out int safeY, out _, out _);
                        NativeMethods.SetWindowPos(
                            s.Hwnd,
                            dropTop ? NativeMethods.HWND_NOTOPMOST : NativeMethods.HWND_TOPMOST,
                            safeX,
                            safeY,
                            0,
                            0,
                            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | asyncBit);
                        if (dropTop && (wasOffscreen || wasTransparent))
                        {
                            NativeMethods.SetWindowPos(
                                s.Hwnd,
                                NativeMethods.HWND_TOP,
                                0, 0, 0, 0,
                                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | asyncBit);
                        }
                    }
                    else if (s.HasRestoreRect)
                    {
                        WindowRestoreHelper.ComputeSafeVisibleRect(
                            s.RestoreLeft, s.RestoreTop, s.RestoreRight, s.RestoreBottom,
                            out int safeX, out int safeY, out _, out _);
                        NativeMethods.SetWindowPos(
                            s.Hwnd,
                            dropTop ? NativeMethods.HWND_NOTOPMOST : NativeMethods.HWND_TOPMOST,
                            safeX,
                            safeY,
                            0,
                            0,
                            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | asyncBit);
                        if (dropTop && (wasOffscreen || wasTransparent))
                        {
                            NativeMethods.SetWindowPos(
                                s.Hwnd,
                                NativeMethods.HWND_TOP,
                                0, 0, 0, 0,
                                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | asyncBit);
                        }
                    }
                    else if (dropTop && s.IsTopMostApplied)
                    {
                        NativeMethods.SetWindowPos(
                            s.Hwnd,
                            NativeMethods.HWND_NOTOPMOST,
                            0,
                            0,
                            0,
                            0,
                            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | asyncBit);
                    }
                }
                if (dropTop)
                {
                    s.IsTopMostApplied = false;
                }
            }

            if (removeTopMost)
            {
                if (validHwnd)
                {
                    RestoreDwmTransitionsIfNeeded(s);
                    HealOffsetWindowRgnIfNeeded(s.Hwnd);
                }
                if ((s.IsTaskbarTabHidden || wasSwHidden) && validHwnd)
                {
                    NativeMethods.SetTaskbarIconVisible(s.Hwnd, true);
                    s.IsTaskbarTabHidden = false;
                }
                s.Edge = DockEdge.None;
                s.State = DockState.Unmanaged;
                s.IsHiddenByEdgeStudio = false;
                s.ManualPinHold = false;
                s.ManualHideSuppressUntilClear = false;
                s.MouseOutsideSinceTick = 0;
                MaintainAuxiliaryPopups(Environment.TickCount64, IntPtr.Zero, forceImmediate: true);
            }
            else if (s.State != DockState.Unmanaged && validHwnd)
            {
                s.State = DockState.Visible;
                s.SlotState = BookmarkSlotState.Visible;
                s.IsHiddenByEdgeStudio = false;
            }
        }
        catch
        {
        }
    }

    private void ReconcileSessionsWithRules()
    {
        var toRemove = new List<IntPtr>();
        foreach (var (hwnd, s) in _sessions)
        {
            var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
            bool validHwnd = IsHwndOwnedBySession(hwnd, s);

            if (!validHwnd ||
                s.IsHiddenByEdgeStudio ||
                s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident ||
                !NativeMethods.IsWindowVisible(hwnd) ||
                NativeMethods.IsIconic(hwnd))
            {
                if (prevRule is not { Enabled: true })
                {
                    ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                    toRemove.Add(hwnd);
                }
                else
                {
                    s.DisplayName = prevRule.DisplayName;
                    if (prevRule.AutoRedock && prevRule.LastEdge != DockEdge.None)
                        s.Edge = prevRule.LastEdge;
                    else if (s.Edge == DockEdge.None && prevRule.LastEdge != DockEdge.None)
                        s.Edge = prevRule.LastEdge;

                    if (validHwnd && s.IsHiddenByEdgeStudio)
                        SyncTaskbarVisibility(s, prevRule, forceReapply: true);
                }
                continue;
            }

            if (!NativeMethods.GetWindowRect(hwnd, out var rect))
            {
                continue;
            }

            string cls = NativeMethods.GetWindowClass(hwnd);
            string title = NativeMethods.GetWindowTitle(hwnd);
            bool isZoomed = NativeMethods.IsZoomed(hwnd);
            var matched = FindMatchingRule(s.ProcessName, cls, title, isZoomed ? 0 : rect.Width);

            if (matched == null)
            {
                ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                toRemove.Add(hwnd);
            }
            else
            {
                s.RuleId = matched.Id;
                s.DisplayName = matched.DisplayName;

                if (TryGetDockAreas(hwnd, out var work, out var mon))
                {
                    if (matched.AutoRedock && matched.LastEdge != DockEdge.None && s.Edge != matched.LastEdge &&
                        !s.DeferAutoDockWhileSiblingVisible && !HasActiveVisibleSiblingSession(s.Pid, matched.Id, hwnd))
                    {
                        s.Edge = matched.LastEdge;
                        if (!isZoomed) EnsureSessionTopMost(s, true);
                        if (s.State == DockState.Unmanaged)
                        {
                            s.State = DockState.Visible;
                            s.SlotState = BookmarkSlotState.Visible;
                        }
                    }
                    else if (!isZoomed && !matched.AutoRedock && matched.LastEdge == DockEdge.None && s.Edge != DockEdge.None &&
                             DetectSnapEdge(rect, work, _config.SnapThreshold) == DockEdge.None)
                    {
                        RestoreSession(s, matched, removeTopMost: true);
                        continue;
                    }

                    if (s.Edge != DockEdge.None && !isZoomed)
                    {
                        SyncTaskbarVisibility(s, matched, forceReapply: true);
                        var (targetW, targetH, allowResize) = ResolveDesiredSize(hwnd, matched, work, rect.Width, rect.Height);
                        s.DockWidth = targetW;
                        s.DockHeight = targetH;

                        bool isHidden = s.State is DockState.Hidden or DockState.SlidingToHidden;
                        var (tx, ty) = ComputeTargetPosition(s.Edge, matched, work, mon, rect, targetW, targetH, visible: !isHidden);
                        if (allowResize && (rect.Width != targetW || rect.Height != targetH))
                        {
                            ResizeAndMoveWindowNoActivate(hwnd, tx, ty, targetW, targetH, NativeMethods.HWND_TOPMOST);
                        }
                        else
                        {
                            MoveWindowNoActivate(hwnd, tx, ty, NativeMethods.HWND_TOPMOST);
                        }
                    }
                }
            }
        }

        foreach (var h in toRemove)
            _sessions.Remove(h);
    }

    internal WindowFormProfile? IdentifyCurrentWindowForm(
        IntPtr hwnd,
        BindTargetRule? rule,
        bool allowCreate,
        out bool isResizable,
        out int currentWidth,
        out int currentHeight) =>
        IdentifyCurrentWindowForm(hwnd, rule, allowCreate, out _, out isResizable, out currentWidth, out currentHeight);

    private WindowFormProfile? IdentifyCurrentWindowForm(
        IntPtr hwnd,
        BindTargetRule? rule,
        bool allowCreate,
        out NativeMethods.WindowResizabilityProbe probe,
        out bool isResizable,
        out int currentWidth,
        out int currentHeight)
    {
        probe = default;
        isResizable = true;
        currentWidth = 0;
        currentHeight = 0;

        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return null;

        _sessions.TryGetValue(hwnd, out var cachedSess);
        probe = NativeMethods.ProbeWindowResizability(
            hwnd,
            cachedSess?.ActiveFormIsResizable,
            cachedSess?.ActiveFormStyle ?? 0);
        isResizable = probe.IsResizable;

        bool isIconic = NativeMethods.IsIconic(hwnd);
        bool isZoomed = NativeMethods.IsZoomed(hwnd);
        if (!isIconic && NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            currentWidth = rect.Width;
            currentHeight = rect.Height;
        }

        if (cachedSess != null && NativeMethods.IsWindowVisible(hwnd) && !isIconic && !isZoomed)
        {
            cachedSess.ActiveFormIsResizable = isResizable;
            cachedSess.ActiveFormStyle = probe.Style;
        }

        if (rule == null || !rule.RememberSize || !rule.EnableMultiFormMemory)
            return null;

        rule.FormProfiles ??= [];
        string cls = NativeMethods.GetWindowClass(hwnd).Trim();

        WindowFormProfile? matched = null;
        WindowFormProfile? sameStyleAnyClass = null;
        for (int i = 0; i < rule.FormProfiles.Count; i++)
        {
            var p = rule.FormProfiles[i];
            if (p == null || p.IsResizable != isResizable)
                continue;

            if (!string.IsNullOrEmpty(cls) &&
                string.Equals(p.ClassName, cls, StringComparison.OrdinalIgnoreCase))
            {
                matched = p;
                break;
            }

            if (string.IsNullOrEmpty(p.ClassName) && sameStyleAnyClass == null)
            {
                sameStyleAnyClass = p;
            }
        }

        if (matched == null && sameStyleAnyClass != null)
        {
            if (!string.IsNullOrEmpty(cls))
            {
                sameStyleAnyClass.ClassName = cls;
                sameStyleAnyClass.ProfileId = WindowFormProfile.BuildDefaultProfileId(isResizable, cls);
                _persistConfigCallback();
            }
            matched = sameStyleAnyClass;
        }

        if (matched == null && allowCreate && !isIconic && !isZoomed && WindowFormProfile.IsValidSize(currentWidth, currentHeight))
        {
            if (rule.FormProfiles.Count >= BindTargetRule.MaxFormProfilesPerRule)
            {
                bool targetResizable = isResizable;
                int removeIdx = rule.FormProfiles.FindIndex(p => p == null || p.IsResizable != targetResizable);
                rule.FormProfiles.RemoveAt(removeIdx >= 0 ? removeIdx : 0);
            }

            matched = new WindowFormProfile
            {
                ProfileId = WindowFormProfile.BuildDefaultProfileId(isResizable, cls),
                Width = currentWidth,
                Height = currentHeight,
                IsResizable = isResizable,
                ClassName = cls
            };
            rule.FormProfiles.Add(matched);
            if (isResizable)
            {
                rule.SyncLegacySavedSizeFromProfile(matched);
            }
            _persistConfigCallback();
        }

        if (cachedSess != null)
        {
            string matchedId = matched?.ProfileId ?? string.Empty;
            bool formChanged = !cachedSess.LastLoggedFormValid ||
                               !string.Equals(cachedSess.ActiveFormProfileId, matchedId, StringComparison.Ordinal) ||
                               cachedSess.ActiveFormIsResizable != isResizable;
            cachedSess.ActiveFormProfileId = matchedId;
            cachedSess.ActiveFormIsResizable = isResizable;
            cachedSess.ActiveFormStyle = probe.Style;

            if (formChanged)
            {
                cachedSess.LastLoggedFormValid = true;
                Program.AppendDiagLog(
                    $"MultiForm proc={rule.ProcessName} hwnd=0x{hwnd.ToInt64():X} cls={cls} size={currentWidth}x{currentHeight} " +
                    $"style=0x{probe.Style:X8} thick={probe.HasThickFrame} maxBox={probe.HasMaximizeBox} " +
                    $"mmi=({probe.MinTrackWidth}x{probe.MinTrackHeight}..{probe.MaxTrackWidth}x{probe.MaxTrackHeight}) " +
                    $"ncHit={probe.NcHitTestResizable?.ToString() ?? "null"} resizable={isResizable} reason={probe.Reason} profile={matchedId}");
            }
        }

        return matched;
    }

    private (int Width, int Height, bool AllowResize) ResolveDesiredSize(
        IntPtr hwnd,
        BindTargetRule? rule,
        NativeMethods.RECT mon,
        int currentW,
        int currentH)
    {
        if (rule == null || !rule.RememberSize)
            return (currentW, currentH, false);

        int maxW = mon.Width - 20;
        if (rule.MaxWidth > 0) maxW = Math.Min(maxW, rule.MaxWidth);

        if (rule.EnableMultiFormMemory && hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
        {
            var profile = IdentifyCurrentWindowForm(
                hwnd,
                rule,
                allowCreate: false,
                out var probe,
                out bool isResizable,
                out int liveW,
                out int liveH);

            if (!isResizable)
            {
                if (WindowFormProfile.IsValidSize(liveW, liveH))
                    return (liveW, liveH, false);
                if (profile != null && profile.HasValidSize())
                    return (profile.Width, profile.Height, false);
                return (currentW, currentH, false);
            }

            if (profile != null && profile.HasValidSize())
            {
                if ((probe.MaxTrackWidth > 0 && profile.Width > probe.MaxTrackWidth + 16) ||
                    (probe.MaxTrackHeight > 0 && profile.Height > probe.MaxTrackHeight + 16))
                {
                    return (currentW, currentH, false);
                }

                if (!probe.HasMaximizeBox && profile.Width >= 500 &&
                    WindowFormProfile.IsValidSize(liveW, liveH) && liveW < profile.Width * 0.72)
                {
                    return (liveW, liveH, false);
                }

                int pw = Math.Clamp(profile.Width, 120, Math.Max(120, maxW));
                int ph = Math.Clamp(profile.Height, 100, Math.Max(100, mon.Height - 20));
                return (pw, ph, true);
            }

            return (currentW, currentH, false);
        }

        if (rule.SavedWidth <= 0 || rule.SavedHeight <= 0)
            return (currentW, currentH, false);

        int w = Math.Clamp(rule.SavedWidth, 120, Math.Max(120, maxW));
        int h = Math.Clamp(rule.SavedHeight, 100, Math.Max(100, mon.Height - 20));
        return (w, h, true);
    }

    private void RecordWindowSizeIfChanged(IntPtr hwnd, BindTargetRule? rule, int width, int height)
    {
        if (rule == null || !rule.RememberSize || !WindowFormProfile.IsValidSize(width, height))
            return;

        if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd) &&
            (NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd)))
            return;

        if (rule.MaxWidth > 0 && width > rule.MaxWidth)
            return;

        if (rule.EnableMultiFormMemory && hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
        {
            var profile = IdentifyCurrentWindowForm(hwnd, rule, allowCreate: true, out _, out _, out _);
            if (profile != null)
            {
                bool changed = false;
                if (profile.Width != width || profile.Height != height)
                {
                    profile.Width = width;
                    profile.Height = height;
                    changed = true;
                }
                if (profile.IsResizable && (rule.SavedWidth != width || rule.SavedHeight != height))
                {
                    rule.SyncLegacySavedSizeFromProfile(profile);
                    changed = true;
                }
                if (profile.IsResizable && !string.IsNullOrEmpty(profile.ClassName) && rule.FormProfiles != null)
                {
                    int removed = rule.FormProfiles.RemoveAll(p =>
                        p != null &&
                        !p.IsResizable &&
                        string.Equals(p.ClassName, profile.ClassName, StringComparison.OrdinalIgnoreCase) &&
                        p.Width >= 400 && p.Height >= 300);
                    if (removed > 0)
                        changed = true;
                }
                if (changed)
                {
                    _persistConfigCallback();
                }
            }
            return;
        }

        if (rule.SavedWidth != width || rule.SavedHeight != height)
        {
            rule.SavedWidth = width;
            rule.SavedHeight = height;
            _persistConfigCallback();
        }
    }

    private void RecordDockPlacementIfChanged(BindTargetRule? rule, DockEdge edge, NativeMethods.RECT currentRect)
    {
        if (rule == null || edge == DockEdge.None)
            return;

        int offset = edge is DockEdge.Top or DockEdge.Bottom ? currentRect.Left : currentRect.Top;
        bool changed = rule.LastEdge != edge ||
                       rule.LastOffset == null ||
                       Math.Abs(rule.LastOffset.Value - offset) > 2;

        if (changed)
        {
            rule.LastEdge = edge;
            rule.LastOffset = offset;
            _persistConfigCallback();
        }
    }

    private void ClearDockPlacementMemory(BindTargetRule? rule)
    {
        if (rule == null) return;
        if (rule.LastEdge != DockEdge.None || rule.LastOffset != null)
        {
            rule.LastEdge = DockEdge.None;
            rule.LastOffset = null;
            _persistConfigCallback();
        }
    }

    private bool HasAnotherDockedWindowForRule(string ruleId, IntPtr excludeHwnd) =>
        _sessions.Values.Any(x => x.Hwnd != excludeHwnd && x.RuleId == ruleId && x.Edge != DockEdge.None);

    private static void SyncTaskbarVisibility(DockedSession s, BindTargetRule? rule, bool forceReapply = false)
    {
        bool shouldHide = s.Edge != DockEdge.None && rule is { Enabled: true, HideFromTaskbar: true };
        if (shouldHide && (!s.IsTaskbarTabHidden || forceReapply))
        {
            NativeMethods.SetTaskbarIconVisible(s.Hwnd, false);
            s.IsTaskbarTabHidden = true;
        }
        else if (!shouldHide && s.IsTaskbarTabHidden)
        {
            NativeMethods.SetTaskbarIconVisible(s.Hwnd, true);
            s.IsTaskbarTabHidden = false;
        }
    }

    private void HideSessionForFullscreen(DockedSession s, BindTargetRule? rule)
    {
        if (s.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(s.Hwnd))
            return;

        if (!s.IsHiddenByEdgeStudio && !NativeMethods.IsZoomed(s.Hwnd) &&
            NativeMethods.GetWindowRect(s.Hwnd, out var rect) && rect.Width >= 100 && rect.Height >= 80)
        {
            s.LastKnownRect = rect;
            s.HasLastKnownRect = true;
            if (!s.HasRestoreRect)
            {
                CaptureSessionRestoreRect(s, rule, rect);
            }
        }

        NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_HIDE);
        RestoreTransparentUiaHide(s);
        s.IsOffscreenKeepAliveHidden = false;
        s.State = DockState.Hidden;
        s.IsHiddenForFullscreen = true;
        s.IsFullscreenOverrideActive = false;
        s.IsUsingTempPlacement = false;
        s.InteractionMode = BookmarkSessionMode.None;
        s.ManualPinHold = false;
        s.IsTopMostApplied = false;
        s.MouseOutsideSinceTick = 0;
        SyncRuntimeSnapshot();
    }

    private void RestoreSessionFromFullscreen(DockedSession s)
    {
        s.IsHiddenForFullscreen = false;
        if (s.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(s.Hwnd))
            return;

        var rule = GetRuleForSession(s);
        if (rule == null || s.Edge == DockEdge.None)
        {
            s.IsHiddenByEdgeStudio = false;
            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            s.Edge = DockEdge.None;
            s.State = DockState.Unmanaged;
            s.IsTopMostApplied = false;
            return;
        }

        s.IsHiddenByEdgeStudio = true;
        s.IsOffscreenKeepAliveHidden = false;
        s.State = DockState.Hidden;
        s.SlotState = BookmarkSlotState.Hidden;
        s.MouseOutsideSinceTick = 0;
        if (ShouldUseTransparentUiaHide(s))
        {
            ApplyTransparentUiaHide(s);
        }
        else
        {
            s.IsTransparentUiaHidden = false;
            if (!ShouldUseOffscreenKeepAliveHide(s, rule) || !TryApplyOffscreenKeepAliveHide(s))
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_HIDE);
            }
        }
        SyncTaskbarVisibility(s, rule, forceReapply: true);
        SyncRuntimeSnapshot();
    }

    private void RestoreAllFullscreenHiddenSessions()
    {
        foreach (var s in _sessions.Values)
        {
            if (s.IsHiddenForFullscreen)
            {
                RestoreSessionFromFullscreen(s);
            }
        }
    }

    private void TrackForegroundStandardApp()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return;
        IntPtr root = NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = fg;

        if (!NativeMethods.IsWindowVisible(root) || NativeMethods.IsIconic(root))
            return;

        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return;

        int exStyle = NativeMethods.GetWindowLong(root, NativeMethods.GWL_EXSTYLE);
        if ((exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0 || (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            return;

        string cls = NativeMethods.GetWindowClass(root);
        if (NativeMethods.IsSystemIgnoredClass(cls))
            return;

        _lastActiveStandardAppHwnd = root;
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        long now = Environment.TickCount64;

        if (IsPaused)
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            _pinOverlayManager.DestroyAll();
            _bookmarkManager.DestroyAll();
            _timer.Interval = TimeSpan.FromMilliseconds(220);
            return;
        }

        TrackForegroundStandardApp();

        var (fullscreenMon, fullscreenHwnd) = _config.BlockOnFullscreen
            ? GetActiveFullscreenMonitor()
            : (IntPtr.Zero, IntPtr.Zero);

        bool hasActiveSlide = _sessions.Values.Any(x => x.State is DockState.SlidingToHidden or DockState.SlidingToVisible);

        if (NativeMethods.SyncSystemTaskbarsForFullscreen(fullscreenMon))
        {
            SyncRuntimeSnapshot();
        }
        MaintainPinnedWindows(fullscreenMon, fullscreenHwnd);
        if (!hasActiveSlide)
        {
            MaintainAuxiliaryPopups(now, fullscreenMon);
        }
        _pinOverlayManager.SyncOverlays(_pinnedWindows, _config.PinBorder, fullscreenMon, fullscreenHwnd, IsPaused);
        SyncStandaloneTaskbarIcons(now);

        bool didScanThisTick = false;
        if (!hasActiveSlide && (now - _lastScanTick >= 1500 || _sessions.Count == 0))
        {
            ScanMatchingWindows();
            _lastScanTick = now;
            didScanThisTick = true;
        }

        bool discoveredSilent = !hasActiveSlide && DiscoverSilentPendingProcesses(now);

        if (_sessions.Count == 0)
        {
            _hasHiddenManagedSession = false;
            if (_hasActiveLaunchAnchors || _locWinEventHook != IntPtr.Zero)
            {
                _hasActiveLaunchAnchors = false;
                UninstallLocationChangeHook();
            }
            _bookmarkManager.DestroyAll();
            int idleMs;
            if (_pinnedWindows.Count > 0 && _config.PinBorder.Enabled)
            {
                bool pinnedMoved = CheckPinnedWindowsMoved(now);
                idleMs = (pinnedMoved || now - _lastPinnedMovedTick < 300) ? 24 : 120;
            }
            else
            {
                _lastPinnedRects.Clear();
                idleMs = fullscreenMon != IntPtr.Zero ? 80 : 250;
            }
            _timer.Interval = TimeSpan.FromMilliseconds(idleMs);
            return;
        }

        bool isMouseDown = NativeMethods.IsLeftMouseButtonDown();
        bool justReleasedMouse = _wasMouseDown && !isMouseDown;
        _wasMouseDown = isMouseDown;

        if (_hasActiveLaunchAnchors)
        {
            foreach (var anchored in _sessions.Values)
            {
                if (anchored.LaunchAnchoringUntil > 0 && (isMouseDown || now >= anchored.LaunchAnchoringUntil))
                {
                    anchored.LaunchAnchoringUntil = 0;
                }
            }
            RefreshActiveLaunchAnchorsFlag(now);
        }

        NativeMethods.GetCursorPos(out var cursor);
        if (cursor.X != _lastCursorPos.X || cursor.Y != _lastCursorPos.Y)
        {
            _lastCursorPos = cursor;
            _lastCursorMovedTick = now;
        }
        IntPtr hoverRootHwnd = IntPtr.Zero;
        uint hoverPid = 0;
        IntPtr rawHover = NativeMethods.WindowFromPoint(cursor);
        if (rawHover != IntPtr.Zero)
        {
            hoverRootHwnd = NativeMethods.GetAncestor(rawHover, NativeMethods.GA_ROOT);
            if (hoverRootHwnd == IntPtr.Zero) hoverRootHwnd = rawHover;
            NativeMethods.GetWindowThreadProcessId(hoverRootHwnd, out hoverPid);
        }

        bool anyAnimating = false;
        bool stateChangedFlag = discoveredSilent;
        var deadHandles = new List<IntPtr>();
        var rekeyToVirtual = new List<(IntPtr OldKey, DockedSession Session)>();

        // 使用快照遍历，防止 STA COM 消息泵重入 OnWinEventObjectShow 修改 _sessions 抛出集合已修改异常
        var sessionSnapshot = _sessions.ToList();
        foreach (var (hwnd, s) in sessionSnapshot)
        {
            if (!_sessions.TryGetValue(hwnd, out var liveSess) || !ReferenceEquals(liveSess, s))
                continue;
            if (s.SlotState == BookmarkSlotState.TrayResident &&
                s.TrayResidentFallbackCheckTick > 0 &&
                now >= s.TrayResidentFallbackCheckTick &&
                !s.TrayFallbackTriggered)
            {
                s.TrayFallbackTriggered = true;
                s.TrayResidentFallbackCheckTick = 0;
                RestoreProcessTrayRequested?.Invoke(s.Pid, s.ProcessName, false);
            }

            if (!IsHwndOwnedBySession(hwnd, s))
            {
                bool shouldCheckAlive = s.SlotState != BookmarkSlotState.TrayResident || didScanThisTick;
                if (shouldCheckAlive && !IsSessionProcessAlive(s))
                {
                    deadHandles.Add(hwnd);
                    stateChangedFlag = true;
                    continue;
                }

                var ruleForMissing = GetRuleForSession(s);
                if (ruleForMissing == null)
                {
                    var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                    ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                    deadHandles.Add(hwnd);
                    stateChangedFlag = true;
                    continue;
                }

                if (s.Edge == DockEdge.None && ruleForMissing.LastEdge != DockEdge.None)
                {
                    s.Edge = ruleForMissing.LastEdge;
                }

                if (s.Edge != DockEdge.None)
                {
                    if (s.SlotState != BookmarkSlotState.TrayResident || s.HasValidHwnd)
                    {
                        s.HasValidHwnd = false;
                        s.IsHiddenByEdgeStudio = false;
                        s.SlotState = BookmarkSlotState.TrayResident;
                        s.InteractionMode = BookmarkSessionMode.None;
                        s.ManualPinHold = false;
                        s.IsTopMostApplied = false;
                        stateChangedFlag = true;
                    }
                    if (hwnd.ToInt64() > 0 && NativeMethods.IsWindow(hwnd))
                    {
                        rekeyToVirtual.Add((hwnd, s));
                    }
                }
                continue;
            }

            IntPtr monHandle;
            if (s.IsOffscreenKeepAliveHidden &&
                s.LastMonitorHandle != IntPtr.Zero &&
                NativeMethods.GetMonitorAreas(s.LastMonitorHandle) != null)
            {
                // 屏外保活隐藏窗停留在虚拟桌面右侧之外，必须保持原停靠显示器归属，绝不被屏外坐标篡改导致串屏
                monHandle = s.LastMonitorHandle;
            }
            else
            {
                monHandle = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                if (monHandle != IntPtr.Zero)
                    s.LastMonitorHandle = monHandle;
                else
                    monHandle = s.LastMonitorHandle;
            }

            bool fullscreenOnThisMonitor = fullscreenMon != IntPtr.Zero && monHandle != IntPtr.Zero && monHandle == fullscreenMon;
            if (!fullscreenOnThisMonitor && s.IsFullscreenOverrideActive)
            {
                s.IsFullscreenOverrideActive = false;
            }

            if (s.IsHiddenForFullscreen)
            {
                if (fullscreenOnThisMonitor)
                {
                    if (NativeMethods.IsWindowVisible(hwnd))
                    {
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    }
                    continue;
                }

                RestoreSessionFromFullscreen(s);
                stateChangedFlag = true;
            }

            if (fullscreenOnThisMonitor &&
                hwnd != fullscreenHwnd &&
                !s.IsFullscreenOverrideActive &&
                !_pinnedWindows.Contains(hwnd) &&
                s.SlotState is not (BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident))
            {
                var fsRule = GetRuleForSession(s);
                if (s.Edge == DockEdge.None && fsRule is { AutoRedock: true, LastEdge: not DockEdge.None })
                {
                    s.Edge = fsRule.LastEdge;
                }

                if (s.Edge != DockEdge.None)
                {
                    HideSessionForFullscreen(s, fsRule);
                    stateChangedFlag = true;
                }
                continue;
            }

            if (!NativeMethods.IsWindowVisible(hwnd))
            {
                if (s.IsHiddenByEdgeStudio)
                {
                    if (didScanThisTick && !IsSessionProcessAlive(s))
                    {
                        deadHandles.Add(hwnd);
                        stateChangedFlag = true;
                        continue;
                    }

                    var swHiddenRule = GetRuleForSession(s);
                    if (swHiddenRule == null)
                    {
                        var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                        ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                        deadHandles.Add(hwnd);
                        stateChangedFlag = true;
                        continue;
                    }

                    if (s.Edge == DockEdge.None && swHiddenRule.LastEdge != DockEdge.None)
                    {
                        s.Edge = swHiddenRule.LastEdge;
                    }

                    s.State = DockState.Hidden;
                    s.SlotState = BookmarkSlotState.Hidden;
                    if (s.ReapplyTaskbarHideAtTick > 0 && now >= s.ReapplyTaskbarHideAtTick)
                    {
                        s.ReapplyTaskbarHideAtTick = 0;
                        SyncTaskbarVisibility(s, swHiddenRule, forceReapply: true);
                    }

                    if (_lastScanTick == now)
                    {
                        string curTitle = NativeMethods.GetWindowTitle(hwnd);
                        if (!string.IsNullOrEmpty(s.LastHiddenTitle) && !string.Equals(curTitle, s.LastHiddenTitle, StringComparison.Ordinal))
                        {
                            s.HasUnreadPulse = true;
                            s.UnreadPulseStartTick = now;
                        }
                        s.LastHiddenTitle = curTitle;
                    }
                    continue;
                }

                bool shouldCheckAlive = s.SlotState != BookmarkSlotState.TrayResident || didScanThisTick;
                if (shouldCheckAlive && !IsSessionProcessAlive(s))
                {
                    deadHandles.Add(hwnd);
                    stateChangedFlag = true;
                    continue;
                }

                var hiddenRule = GetRuleForSession(s);
                if (hiddenRule == null)
                {
                    var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                    ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                    deadHandles.Add(hwnd);
                    stateChangedFlag = true;
                    continue;
                }

                if (s.Edge == DockEdge.None && hiddenRule.LastEdge != DockEdge.None)
                {
                    s.Edge = hiddenRule.LastEdge;
                }

                if (s.Edge != DockEdge.None && s.SlotState != BookmarkSlotState.TrayResident)
                {
                    s.HasValidHwnd = true;
                    s.SlotState = BookmarkSlotState.TrayResident;
                    s.InteractionMode = BookmarkSessionMode.None;
                    s.ManualPinHold = false;
                    s.IsTopMostApplied = false;
                    stateChangedFlag = true;
                }
                continue;
            }

            if (NativeMethods.IsIconic(hwnd))
            {
                if (s.IsTransparentUiaHidden)
                {
                    RestoreTransparentUiaHide(s);
                }
                if (s.IsOffscreenKeepAliveHidden)
                {
                    s.IsOffscreenKeepAliveHidden = false;
                    s.NeedsRelocateAfterMinimize = true;
                }
                s.IsHiddenByEdgeStudio = false;
                if (s.State == DockState.Hidden)
                {
                    s.State = s.Edge != DockEdge.None ? DockState.Visible : DockState.Unmanaged;
                }
                var minRule = GetRuleForSession(s);
                if (minRule == null)
                {
                    var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                    ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                    deadHandles.Add(hwnd);
                    stateChangedFlag = true;
                    continue;
                }

                if (s.Edge == DockEdge.None && minRule.LastEdge != DockEdge.None)
                {
                    s.Edge = minRule.LastEdge;
                }

                if (s.Edge != DockEdge.None && s.SlotState != BookmarkSlotState.Minimized)
                {
                    s.SlotState = BookmarkSlotState.Minimized;
                    s.InteractionMode = BookmarkSessionMode.None;
                    s.ManualPinHold = false;
                    s.MouseOutsideSinceTick = 0;
                    s.TrayResidentFallbackCheckTick = 0;
                    s.TrayFallbackTriggered = false;
                    stateChangedFlag = true;
                }
                continue;
            }

            if (s.IsHiddenByEdgeStudio)
            {
                if (s.IsTransparentUiaHidden)
                {
                    IntPtr curFg = NativeMethods.GetForegroundWindow();
                    bool fgIsSelf = curFg == hwnd || (curFg != IntPtr.Zero && NativeMethods.GetAncestor(curFg, NativeMethods.GA_ROOT) == hwnd);
                    if (!fgIsSelf && !IsInHideCooldown(s, now))
                    {
                        var transRule = GetRuleForSession(s);
                        if (transRule == null)
                        {
                            var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                            ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                            deadHandles.Add(hwnd);
                            stateChangedFlag = true;
                            continue;
                        }
                        if (!IsWindowTransparentUiaHiddenNow(hwnd))
                        {
                            ApplyTransparentUiaHide(s);
                        }
                        s.State = DockState.Hidden;
                        s.SlotState = BookmarkSlotState.Hidden;
                        if (s.ReapplyTaskbarHideAtTick > 0 && now >= s.ReapplyTaskbarHideAtTick)
                        {
                            s.ReapplyTaskbarHideAtTick = 0;
                            SyncTaskbarVisibility(s, transRule, forceReapply: true);
                        }
                        if (_lastScanTick == now)
                        {
                            string curTitle = NativeMethods.GetWindowTitle(hwnd);
                            if (!string.IsNullOrEmpty(s.LastHiddenTitle) && !string.Equals(curTitle, s.LastHiddenTitle, StringComparison.Ordinal))
                            {
                                s.HasUnreadPulse = true;
                                s.UnreadPulseStartTick = now;
                            }
                            s.LastHiddenTitle = curTitle;
                        }
                        continue;
                    }
                    if (fgIsSelf)
                    {
                        RestoreTransparentUiaHide(s);
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (s.IsOffscreenKeepAliveHidden)
                {
                    IntPtr curFg = NativeMethods.GetForegroundWindow();
                    bool fgIsSelf = curFg == hwnd || (curFg != IntPtr.Zero && NativeMethods.GetAncestor(curFg, NativeMethods.GA_ROOT) == hwnd);
                    bool hasOffRect = NativeMethods.GetWindowRect(hwnd, out var liveOffRect);
                    bool stillOffscreen = hasOffRect && IsOffscreenKeepAliveWindowOutsideDesktop(liveOffRect);
                    if (!fgIsSelf && !stillOffscreen && hasOffRect)
                    {
                        int curVLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                        int curVTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
                        int curVRight = curVLeft + Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
                        int curVBottom = curVTop + Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
                        bool hasSnapshot = s.OffscreenVirtualRightSnapshot != s.OffscreenVirtualLeftSnapshot;
                        bool desktopExpanded = hasSnapshot && (
                            curVLeft < s.OffscreenVirtualLeftSnapshot ||
                            curVTop < s.OffscreenVirtualTopSnapshot ||
                            curVRight > s.OffscreenVirtualRightSnapshot ||
                            curVBottom > s.OffscreenVirtualBottomSnapshot);
                        bool windowDidNotMove = Math.Abs(liveOffRect.Left - s.OffscreenTargetX) <= 32 &&
                                                Math.Abs(liveOffRect.Top - s.OffscreenTargetY) <= 32;
                        if (desktopExpanded && windowDidNotMove)
                        {
                            // 新接任意方向副屏或分辨率扩展导致原屏外坐标落入新桌面：静默重推至新屏外，绝不误唤醒抢焦点
                            if (!TryApplyOffscreenKeepAliveHide(s))
                            {
                                s.IsOffscreenKeepAliveHidden = false;
                                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                            }
                            continue;
                        }
                    }
                    if (!fgIsSelf && stillOffscreen)
                    {
                        var kaRule = GetRuleForSession(s);
                        if (kaRule == null)
                        {
                            var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                            ReleaseSessionWithSafetyInterlock(s, prevRule, clearConfigHideFlags: true);
                            deadHandles.Add(hwnd);
                            stateChangedFlag = true;
                            continue;
                        }
                        s.State = DockState.Hidden;
                        s.SlotState = BookmarkSlotState.Hidden;
                        if (s.ReapplyTaskbarHideAtTick > 0 && now >= s.ReapplyTaskbarHideAtTick)
                        {
                            s.ReapplyTaskbarHideAtTick = 0;
                            SyncTaskbarVisibility(s, kaRule, forceReapply: true);
                        }
                        if (_lastScanTick == now)
                        {
                            string curTitle = NativeMethods.GetWindowTitle(hwnd);
                            if (!string.IsNullOrEmpty(s.LastHiddenTitle) && !string.Equals(curTitle, s.LastHiddenTitle, StringComparison.Ordinal))
                            {
                                s.HasUnreadPulse = true;
                                s.UnreadPulseStartTick = now;
                            }
                            s.LastHiddenTitle = curTitle;
                        }
                        continue;
                    }
                    BreakHideCooldown(s);
                    StartSlideAnimation(s, GetRuleForSession(s), toVisible: true, activateInput: true);
                    stateChangedFlag = true;
                    continue;
                }
                else if (IsInHideCooldown(s, now))
                {
                    continue;
                }
                else
                {
                    // 外部热键/托盘自发亮出时确保透明样式已彻底剥离，避免出现点击穿透假死
                    RestoreTransparentUiaHide(s);
                }
                // 目标软件在外部被自行 SW_SHOW 亮出：立即自校内部态并防盖住书签底座
                s.IsHiddenByEdgeStudio = false;
                s.State = s.Edge != DockEdge.None ? DockState.Visible : DockState.Unmanaged;
                s.SlotState = BookmarkSlotState.Visible;
                s.InteractionMode = BookmarkSessionMode.ActiveLocked;
                s.ActiveLockedSinceTick = now;
                s.ManualPinHold = true;
                ClearSessionUnreadState(s);
                stateChangedFlag = true;

                if (s.Edge != DockEdge.None && !NativeMethods.IsZoomed(hwnd) &&
                    NativeMethods.GetWindowRect(hwnd, out var shownRect) &&
                    TryGetDockAreas(hwnd, out var shownWork, out _))
                {
                    int w0 = s.DockWidth > 0 ? s.DockWidth : shownRect.Width;
                    int h0 = s.DockHeight > 0 ? s.DockHeight : shownRect.Height;
                    var (sx, sy, sw, sh) = ComputeSafeVisibleRect(monHandle, s.Edge, GetRuleForSession(s), shownWork, shownRect, w0, h0);
                    int reserve = GetEffectiveDockReserveThicknessPx(monHandle, s.Edge, GetRuleForSession(s));
                    bool overlapsTopDock = s.Edge == DockEdge.Top && reserve > 0 && shownRect.Top < shownWork.Top + reserve + 6;
                    bool outOfWork = shownRect.Left < shownWork.Left || shownRect.Top < shownWork.Top ||
                                     shownRect.Right > shownWork.Right || shownRect.Bottom > shownWork.Bottom;
                    if (overlapsTopDock || outOfWork)
                    {
                        s.DockWidth = sw;
                        s.DockHeight = sh;
                        ResizeAndMoveWindowNoActivate(hwnd, sx, sy, sw, sh, NativeMethods.HWND_TOPMOST);
                    }
                }
            }

            if (s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
            {
                s.SlotState = BookmarkSlotState.Visible;
                s.State = s.Edge != DockEdge.None ? DockState.Visible : DockState.Unmanaged;
                s.TrayResidentFallbackCheckTick = 0;
                s.TrayFallbackTriggered = false;
                if (s.NeedsRelocateAfterMinimize)
                {
                    s.NeedsRelocateAfterMinimize = false;
                    if (!NativeMethods.IsZoomed(hwnd) &&
                        NativeMethods.GetWindowRect(hwnd, out var restoredRect) &&
                        IsOffscreenKeepAliveWindowOutsideDesktop(restoredRect))
                    {
                        IntPtr targetMon = s.LastMonitorHandle != IntPtr.Zero ? s.LastMonitorHandle : monHandle;
                        var targetAreas = NativeMethods.GetMonitorAreas(targetMon);
                        if (targetAreas != null)
                        {
                            var anchor = s.HasRestoreRect
                                ? new NativeMethods.RECT { Left = s.RestoreLeft, Top = s.RestoreTop, Right = s.RestoreRight, Bottom = s.RestoreBottom }
                                : (s.HasLastKnownRect ? s.LastKnownRect : restoredRect);
                            int w0 = s.DockWidth > 0 ? s.DockWidth : Math.Max(100, anchor.Width);
                            int h0 = s.DockHeight > 0 ? s.DockHeight : Math.Max(80, anchor.Height);
                            var (sx, sy, sw, sh) = ComputeSafeVisibleRect(targetMon, s.Edge, GetRuleForSession(s), targetAreas.Value.WorkArea, anchor, w0, h0, alignToBookmark: true, targetHwnd: hwnd);
                            MoveWindowNoActivate(hwnd, sx, sy, NativeMethods.HWND_TOP);
                            s.DockWidth = sw;
                            s.DockHeight = sh;
                        }
                    }
                }
                stateChangedFlag = true;
            }

            bool isZoomed = NativeMethods.IsZoomed(hwnd);
            if (!(s.State == DockState.Hidden && s.IsTransparentUiaHidden))
            {
                HealTransparentResidueIfNeeded(s);
                if (s.State == DockState.Visible && !isZoomed)
                {
                    HealOffsetWindowRgnIfNeeded(hwnd);
                }
            }
            if (!NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width < 100 || rect.Height < 80)
                continue;

            if (!isZoomed)
            {
                s.LastKnownRect = rect;
                s.HasLastKnownRect = true;
            }

            var rule = GetRuleForSession(s);
            if (!isMouseDown && (rule == null || (!isZoomed && rule.MaxWidth > 0 && rect.Width > rule.MaxWidth)))
            {
                string cls = NativeMethods.GetWindowClass(hwnd);
                string title = NativeMethods.GetWindowTitle(hwnd);
                var fallbackRule = FindMatchingRule(s.ProcessName, cls, title, isZoomed ? 0 : rect.Width);
                if (fallbackRule == null)
                {
                    ReleaseSessionWithSafetyInterlock(s, rule ?? _config.Targets.FirstOrDefault(r => r.Id == s.RuleId), clearConfigHideFlags: false);
                    deadHandles.Add(hwnd);
                    stateChangedFlag = true;
                    continue;
                }
                rule = fallbackRule;
                s.RuleId = fallbackRule.Id;
                s.DisplayName = fallbackRule.DisplayName;
            }

            if (!TryGetDockAreas(hwnd, out var work, out var mon)) continue;

            if (s.State is DockState.SlidingToHidden or DockState.SlidingToVisible)
            {
                if (StepAnimation(s, now))
                {
                    anyAnimating = true;
                }
                else
                {
                    if (s.State == DockState.Hidden)
                    {
                        CompleteHideWithSwHide(s, rule, notifyStateChanged: false);
                    }
                    else if (s.State == DockState.Visible)
                    {
                        s.IsHiddenByEdgeStudio = false;
                        s.SlotState = BookmarkSlotState.Visible;
                        if (s.WasMaximizedBeforeHide)
                        {
                            if (!_pinnedWindows.Contains(s.Hwnd))
                            {
                                EnsureSessionTopMost(s, false);
                            }
                            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_MAXIMIZE);
                            BringWindowToFrontReliably(s.Hwnd, activateInput: true, keepTopMost: _pinnedWindows.Contains(s.Hwnd));
                        }
                        MaintainAuxiliaryPopups(now, fullscreenMon, forceImmediate: true);
                    }
                    stateChangedFlag = true;
                }
                continue;
            }

            if (isMouseDown && s.State != DockState.Hidden)
            {
                s.MouseOutsideSinceTick = 0;
                continue;
            }

            int snapThreshold = _config.SnapThreshold;
            int unsnapThreshold = Math.Max(_config.UnsnapThreshold, 20);

            if (s.State == DockState.Unmanaged)
            {
                if (s.DeferAutoDockWhileSiblingVisible)
                {
                    bool movedByUser = Math.Abs(rect.Left - s.InitialSpawnRect.Left) >= 24 ||
                                       Math.Abs(rect.Top - s.InitialSpawnRect.Top) >= 24;
                    if (!movedByUser && HasActiveVisibleSiblingSession(s.Pid, s.RuleId, hwnd))
                    {
                        continue;
                    }
                    s.DeferAutoDockWhileSiblingVisible = false;
                }

                DockEdge detected;
                bool autoRedockingFromMemory = false;

                if (rule is { AutoRedock: true, LastEdge: not DockEdge.None } &&
                    rect.Width >= 140 && rect.Height >= 120 &&
                    !HasAnotherDockedWindowForRule(rule.Id, hwnd))
                {
                    detected = rule.LastEdge;
                    autoRedockingFromMemory = true;
                }
                else
                {
                    detected = DetectSnapEdge(rect, work, snapThreshold);
                }

                if (detected != DockEdge.None)
                {
                    s.Edge = detected;
                    EnsureDwmTransitionsDisabled(s);

                    var (desiredW, desiredH, allowResize) = ResolveDesiredSize(hwnd, rule, work, rect.Width, rect.Height);
                    s.DockWidth = desiredW;
                    s.DockHeight = desiredH;
                    RecordWindowSizeIfChanged(hwnd, rule, desiredW, desiredH);

                    var anchorRect = rect;
                    if (autoRedockingFromMemory && rule?.LastOffset != null)
                    {
                        if (detected is DockEdge.Left or DockEdge.Right)
                        {
                            anchorRect.Top = rule.LastOffset.Value;
                            anchorRect.Bottom = anchorRect.Top + desiredH;
                        }
                        else if (detected is DockEdge.Top or DockEdge.Bottom)
                        {
                            anchorRect.Left = rule.LastOffset.Value;
                            anchorRect.Right = anchorRect.Left + desiredW;
                        }
                    }

                    bool alreadyOffScreen =
                        !autoRedockingFromMemory && (
                            (s.Edge == DockEdge.Right && rect.Right > mon.Right + _config.SnapThreshold) ||
                            (s.Edge == DockEdge.Left && rect.Left < mon.Left - _config.SnapThreshold) ||
                            (s.Edge == DockEdge.Top && rect.Top < mon.Top - _config.SnapThreshold) ||
                            (s.Edge == DockEdge.Bottom && rect.Bottom > mon.Bottom + _config.SnapThreshold));

                    if (alreadyOffScreen && !_pinnedWindows.Contains(hwnd))
                    {
                        var (vx, vy, safeW, safeH) = ComputeSafeVisibleRect(monHandle, s.Edge, rule, work, anchorRect, s.DockWidth, s.DockHeight, alignToBookmark: true, targetHwnd: hwnd);
                        s.DockWidth = safeW;
                        s.DockHeight = safeH;
                        var safeVisRect = new NativeMethods.RECT { Left = vx, Top = vy, Right = vx + safeW, Bottom = vy + safeH };
                        s.LastKnownRect = safeVisRect;
                        s.HasLastKnownRect = true;
                        s.BookmarkAnchorSourceRect ??= anchorRect;
                        CaptureSessionRestoreRect(s, rule, safeVisRect);
                        RecordDockPlacementIfChanged(rule, s.Edge, safeVisRect);
                        CompleteHideWithSwHide(s, rule, notifyStateChanged: false);
                    }
                    else
                    {
                        var (visX, visY, safeW, safeH) = ComputeSafeVisibleRect(monHandle, s.Edge, rule, work, anchorRect, s.DockWidth, s.DockHeight, alignToBookmark: autoRedockingFromMemory, targetHwnd: hwnd);
                        s.DockWidth = safeW;
                        s.DockHeight = safeH;
                        var targetVisRect = new NativeMethods.RECT
                        {
                            Left = visX,
                            Top = visY,
                            Right = visX + safeW,
                            Bottom = visY + safeH
                        };

                        if (!autoRedockingFromMemory)
                        {
                            s.BookmarkAnchorSourceRect = targetVisRect;
                        }
                        else
                        {
                            s.BookmarkAnchorSourceRect ??= anchorRect;
                        }

                        if (autoRedockingFromMemory && !targetVisRect.Contains(cursor, inflate: 4) && !_pinnedWindows.Contains(hwnd))
                        {
                            s.LastKnownRect = targetVisRect;
                            s.HasLastKnownRect = true;
                            CaptureSessionRestoreRect(s, rule, targetVisRect);
                            CompleteHideWithSwHide(s, rule, notifyStateChanged: false);
                        }
                        else
                        {
                            EnsureSessionTopMost(s, true);
                            SyncTaskbarVisibility(s, rule, forceReapply: true);
                            if (allowResize && (rect.Width != s.DockWidth || rect.Height != s.DockHeight || autoRedockingFromMemory))
                            {
                                ResizeAndMoveWindowNoActivate(hwnd, visX, visY, s.DockWidth, s.DockHeight, NativeMethods.HWND_TOPMOST);
                            }
                            else
                            {
                                MoveWindowNoActivate(hwnd, visX, visY, NativeMethods.HWND_TOPMOST);
                            }
                            s.State = DockState.Visible;
                            s.SlotState = BookmarkSlotState.Visible;
                        }

                        RecordDockPlacementIfChanged(rule, s.Edge, targetVisRect);
                    }
                    stateChangedFlag = true;
                }
                continue;
            }

            if (s.State == DockState.Visible)
            {
                s.SlotState = BookmarkSlotState.Visible;
                if (isZoomed)
                {
                    if (!s.WasMaximizedBeforeHide)
                    {
                        s.WasMaximizedBeforeHide = true;
                        stateChangedFlag = true;
                    }
                    if (!_pinnedWindows.Contains(hwnd) && s.IsTopMostApplied)
                    {
                        EnsureSessionTopMost(s, false);
                    }
                    s.MouseOutsideSinceTick = 0;
                    continue;
                }

                if (s.WasMaximizedBeforeHide)
                {
                    s.WasMaximizedBeforeHide = false;
                }

                if (rule is { RememberSize: true, EnableMultiFormMemory: true } &&
                    NativeMethods.IsWindowVisible(hwnd))
                {
                    int curStyle = NativeMethods.NormalizeWindowFormStyle(NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE));
                    bool needTransitionProbe =
                        s.ActiveFormIsResizable == null ||
                        s.ActiveFormStyle != curStyle ||
                        (s.ActiveFormIsResizable == false && (curStyle & NativeMethods.WS_MAXIMIZEBOX) != 0);
                    if (needTransitionProbe)
                    {
                        var probeBefore = NativeMethods.ProbeWindowResizability(hwnd, s.ActiveFormIsResizable, s.ActiveFormStyle);
                        bool wasFixed = s.ActiveFormIsResizable == false;
                        s.ActiveFormIsResizable = probeBefore.IsResizable;
                        s.ActiveFormStyle = probeBefore.Style;
                        if (wasFixed && probeBefore.IsResizable)
                        {
                            var (rw, rh, canResize) = ResolveDesiredSize(hwnd, rule, work, rect.Width, rect.Height);
                            if (canResize && (Math.Abs(rw - rect.Width) > 2 || Math.Abs(rh - rect.Height) > 2))
                            {
                                var (vx, vy, sw, sh) = ComputeSafeVisibleRect(monHandle, s.Edge, rule, work, rect, rw, rh);
                                s.DockWidth = sw;
                                s.DockHeight = sh;
                                ResizeAndMoveWindowNoActivate(hwnd, vx, vy, sw, sh, NativeMethods.HWND_TOPMOST);
                                rect = new NativeMethods.RECT { Left = vx, Top = vy, Right = vx + sw, Bottom = vy + sh };
                                s.LastKnownRect = rect;
                                s.HasLastKnownRect = true;
                                CaptureSessionRestoreRect(s, rule, rect);
                            }
                        }
                    }
                }

                bool sizeChangedWhileVisible = rect.Width != s.DockWidth || rect.Height != s.DockHeight;
                s.DockWidth = rect.Width;
                s.DockHeight = rect.Height;

                if (s.IsUsingTempPlacement)
                {
                    if (sizeChangedWhileVisible)
                    {
                        RecordWindowSizeIfChanged(hwnd, rule, s.DockWidth, s.DockHeight);
                        stateChangedFlag = true;
                    }
                    bool movedByUser = justReleasedMouse &&
                                       s.HasRestoreRect &&
                                       (Math.Abs(rect.Left - s.RestoreLeft) > 8 || Math.Abs(rect.Top - s.RestoreTop) > 8);
                    if (movedByUser)
                    {
                        s.IsUsingTempPlacement = false;
                    }
                }

                if (!s.IsUsingTempPlacement && s.Edge != DockEdge.None)
                {
                    int reserveInset = GetEffectiveDockReserveThicknessPx(monHandle, s.Edge, rule);
                    int effectiveUnsnap = unsnapThreshold + (reserveInset > 0 ? reserveInset + 6 : 0);

                    if (justReleasedMouse || sizeChangedWhileVisible)
                    {
                        var newEdge = DetectSnapEdgeForSession(monHandle, rule, s.Edge, rect, work, snapThreshold);
                        if (newEdge != DockEdge.None)
                        {
                            s.Edge = newEdge;
                            var (visX, visY) = ComputeTargetPosition(s.Edge, rule, work, mon, rect, s.DockWidth, s.DockHeight, visible: true);
                            // 仅当窗口真的偏离展开位置时才对齐；窗口内普通点击松开鼠标不得重刷主窗口 Z-order，
                            // 否则会把刚弹出的表情面板/右键菜单压到主窗口背面
                            if (Math.Abs(rect.Left - visX) > 1 || Math.Abs(rect.Top - visY) > 1)
                            {
                                MoveWindowNoActivate(hwnd, visX, visY, NativeMethods.HWND_TOPMOST);
                            }
                            RecordWindowSizeIfChanged(hwnd, rule, s.DockWidth, s.DockHeight);
                            var alignedRect = new NativeMethods.RECT { Left = visX, Top = visY, Right = visX + s.DockWidth, Bottom = visY + s.DockHeight };
                            if (justReleasedMouse)
                            {
                                s.BookmarkAnchorSourceRect = alignedRect;
                            }
                            RecordDockPlacementIfChanged(rule, s.Edge, alignedRect);
                            stateChangedFlag = true;
                        }
                        else if (justReleasedMouse && IsFarFromEdge(rect, work, s.Edge, effectiveUnsnap))
                        {
                            UnsnapSessionToUnmanaged(s, rule);
                            stateChangedFlag = true;
                            continue;
                        }
                        else if (sizeChangedWhileVisible)
                        {
                            RecordWindowSizeIfChanged(hwnd, rule, s.DockWidth, s.DockHeight);
                            stateChangedFlag = true;
                        }
                    }
                    else if (s.InteractionMode != BookmarkSessionMode.PinnedCompare &&
                             IsFarFromEdge(rect, work, s.Edge, effectiveUnsnap + 16) &&
                             DetectSnapEdgeForSession(monHandle, rule, s.Edge, rect, work, snapThreshold) == DockEdge.None)
                    {
                        // 稳态脱钩兜底：防止鼠标松手帧被退避错过或被外部快捷键/程序移离边缘后长期滞留书签组并强制置顶
                        UnsnapSessionToUnmanaged(s, rule);
                        stateChangedFlag = true;
                        continue;
                    }
                }

                if (_config.Bookmark.TriggerMode == BookmarkTriggerMode.HoverClassic &&
                    s.InteractionMode == BookmarkSessionMode.ActiveLocked &&
                    !_pinnedWindows.Contains(hwnd) &&
                    now - s.ActiveLockedSinceTick >= 180 &&
                    !IsSessionForeground(s))
                {
                    s.InteractionMode = BookmarkSessionMode.None;
                    s.ManualPinHold = false;
                }

                bool interacting = IsCursorInteractingWithSession(s, cursor, rect, hoverRootHwnd, hoverPid);
                bool lockByMode = s.InteractionMode is BookmarkSessionMode.ActiveLocked or BookmarkSessionMode.PinnedCompare or BookmarkSessionMode.Peeking;
                if (_pinnedWindows.Contains(hwnd) || lockByMode)
                {
                    s.MouseOutsideSinceTick = 0;
                }
                else if (interacting)
                {
                    s.ManualPinHold = false;
                    s.MouseOutsideSinceTick = 0;
                }
                else if (!s.ManualPinHold)
                {
                    if (s.MouseOutsideSinceTick == 0)
                    {
                        s.MouseOutsideSinceTick = now;
                    }
                    else if (now - s.MouseOutsideSinceTick >= _config.HideDelayMs)
                    {
                        s.MouseOutsideSinceTick = 0;
                        StartSlideAnimation(s, rule, toVisible: false);
                        anyAnimating = true;
                    }
                }
            }
            else if (s.State == DockState.Hidden)
            {
                if (s.IsTransparentUiaHidden)
                {
                    IntPtr curFg = NativeMethods.GetForegroundWindow();
                    bool fgIsSelf = curFg == s.Hwnd || (curFg != IntPtr.Zero && NativeMethods.GetAncestor(curFg, NativeMethods.GA_ROOT) == s.Hwnd);
                    if (!fgIsSelf && IsWindowTransparentUiaHiddenNow(s.Hwnd))
                    {
                        continue;
                    }

                    RestoreTransparentUiaHide(s);
                    s.State = DockState.Visible;
                    s.SlotState = BookmarkSlotState.Visible;
                    s.IsHiddenByEdgeStudio = false;
                    SyncTaskbarVisibility(s, rule, forceReapply: true);
                    stateChangedFlag = true;
                    continue;
                }
                if (s.IsOffscreenKeepAliveHidden)
                {
                    IntPtr curFg = NativeMethods.GetForegroundWindow();
                    bool fgIsSelf = curFg == s.Hwnd || (curFg != IntPtr.Zero && NativeMethods.GetAncestor(curFg, NativeMethods.GA_ROOT) == s.Hwnd);
                    bool stillOffscreen = IsOffscreenKeepAliveWindowOutsideDesktop(rect);
                    if (!fgIsSelf && stillOffscreen)
                    {
                        continue;
                    }

                    BreakHideCooldown(s);
                    StartSlideAnimation(s, rule, toVisible: true, activateInput: true);
                    stateChangedFlag = true;
                    continue;
                }
                if (IsInHideCooldown(s, now))
                {
                    continue;
                }
                // 物理窗口仍可见却处于 Hidden 态（说明未走 SW_HIDE 或被外部打断），立即自校回 Visible 态
                RestoreTransparentUiaHide(s);
                s.State = DockState.Visible;
                s.SlotState = BookmarkSlotState.Visible;
                s.IsHiddenByEdgeStudio = false;
                stateChangedFlag = true;
            }
        }

        foreach (var (oldKey, session) in rekeyToVirtual)
        {
            IntPtr virtualKey = AllocateVirtualKey();
            _sessions.Remove(oldKey);
            session.Hwnd = virtualKey;
            _sessions[virtualKey] = session;
        }

        foreach (var h in deadHandles)
            _sessions.Remove(h);
        if (DeduplicateRuleSessions())
            stateChangedFlag = true;
        if (deadHandles.Count > 0 || rekeyToVirtual.Count > 0 || stateChangedFlag)
        {
            SyncRuntimeSnapshot();
        }

        var bookmarkRequests = BuildCurrentBookmarkRequests(fullscreenMon, out var bookmarkTriggerCandidates);

        bool effectiveBookmarkTopmost = _bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost;
        _bookmarkManager.SyncBookmarks(bookmarkRequests, _config.Personalization, _config.Bookmark, IsPaused, fullscreenMon, effectiveBookmarkTopmost);
        if (effectiveBookmarkTopmost)
        {
            IntPtr curFg = NativeMethods.GetForegroundWindow();
            bool curZoomed = curFg != IntPtr.Zero && NativeMethods.IsZoomed(curFg);
            if (curFg != _lastObservedFgHwnd || curZoomed != _lastObservedFgZoomed)
            {
                _lastObservedFgHwnd = curFg;
                _lastObservedFgZoomed = curZoomed;
                if (curFg != IntPtr.Zero && !_bookmarkManager.IsBookmarkWindow(curFg))
                {
                    _bookmarkManager.ReinforceTopmostZOrder(fullscreenMon);
                }
            }
        }

        _bookmarkManager.PollContextMenuDismiss(now);
        if (ProcessBookmarkInteractions(now, ref anyAnimating))
            stateChangedFlag = true;

        if (bookmarkTriggerCandidates.Count > 0 && _config.Bookmark.TriggerMode == BookmarkTriggerMode.HoverClassic)
        {
            var hoverCandidates = bookmarkTriggerCandidates;
            if (_config.Bookmark.EnableHoverMediaWidget && _hasActiveMediaSessionForProcess != null)
            {
                hoverCandidates = bookmarkTriggerCandidates
                    .Where(h => !(_sessions.TryGetValue(h, out var sess) &&
                                  sess.State == DockState.Hidden &&
                                  _hasActiveMediaSessionForProcess(sess.ProcessName)))
                    .ToList();
            }

            var triggered = _bookmarkManager.EvaluateTriggeredTargets(
                hoverCandidates,
                _config.Bookmark.TriggerMode,
                _config.Bookmark.HoverDelayMs,
                cursor,
                isMouseDown,
                now,
                effectiveBookmarkTopmost);

            foreach (IntPtr targetHwnd in triggered)
            {
                if (!_sessions.TryGetValue(targetHwnd, out var s))
                    continue;

                if (s.SlotState is BookmarkSlotState.TrayResident or BookmarkSlotState.Minimized)
                {
                    if (now < s.HoverWakeCooldownUntilTick)
                        continue;
                    foreach (var other in _sessions.Values)
                    {
                        if (other == s ||
                            other.Edge != s.Edge ||
                            other.LastMonitorHandle != s.LastMonitorHandle ||
                            other.State is not (DockState.Visible or DockState.SlidingToVisible) ||
                            _pinnedWindows.Contains(other.Hwnd) ||
                            other.InteractionMode == BookmarkSessionMode.PinnedCompare ||
                            !IsHwndOwnedBySession(other.Hwnd, other) ||
                            NativeMethods.IsZoomed(other.Hwnd))
                        {
                            continue;
                        }
                        other.InteractionMode = BookmarkSessionMode.None;
                        other.ManualPinHold = false;
                        other.MouseOutsideSinceTick = 0;
                        StartSlideAnimation(other, GetRuleForSession(other), toVisible: false, notifyStateChanged: false);
                    }
                    s.HoverWakeCooldownUntilTick = now + 1500;
                    if (HandleSlotPrimaryActivate(s, GetRuleForSession(s), now, ref anyAnimating))
                    {
                        stateChangedFlag = true;
                    }
                    continue;
                }

                if (s.State is DockState.Hidden or DockState.SlidingToHidden)
                {
                    foreach (var other in _sessions.Values)
                    {
                        if (other == s ||
                            other.Edge != s.Edge ||
                            other.LastMonitorHandle != s.LastMonitorHandle ||
                            other.State is not (DockState.Visible or DockState.SlidingToVisible) ||
                            _pinnedWindows.Contains(other.Hwnd) ||
                            other.InteractionMode == BookmarkSessionMode.PinnedCompare ||
                            !IsHwndOwnedBySession(other.Hwnd, other) ||
                            NativeMethods.IsZoomed(other.Hwnd))
                        {
                            continue;
                        }
                        other.InteractionMode = BookmarkSessionMode.None;
                        other.ManualPinHold = false;
                        other.MouseOutsideSinceTick = 0;
                        StartSlideAnimation(other, GetRuleForSession(other), toVisible: false, notifyStateChanged: false);
                    }

                    var rule = GetRuleForSession(s);
                    s.InteractionMode = BookmarkSessionMode.None;
                    s.ManualPinHold = false;
                    s.ManualHideSuppressUntilClear = false;
                    s.MouseOutsideSinceTick = 0;
                    ClearSessionUnreadState(s);
                    StartSlideAnimation(s, rule, toVisible: true, notifyStateChanged: false);
                    anyAnimating = true;
                    stateChangedFlag = true;
                }
            }
        }
        else if (bookmarkTriggerCandidates.Count > 0)
        {
            _bookmarkManager.EvaluateTriggeredTargets(
                bookmarkTriggerCandidates,
                _config.Bookmark.TriggerMode,
                _config.Bookmark.HoverDelayMs,
                cursor,
                isMouseDown,
                now,
                effectiveBookmarkTopmost);
        }

        if (justReleasedMouse)
        {
            MaintainAuxiliaryPopups(now, fullscreenMon, forceImmediate: true);
        }

        BookmarkHoverSnapshot? hoveredHidden = null;
        if (!IsPaused && fullscreenMon == IntPtr.Zero && _config.Bookmark.EnableHoverMediaWidget)
        {
            _bookmarkManager.TryGetHoveredHiddenBookmark(cursor, out hoveredHidden);
        }
        MediaHoverTick?.Invoke(new MediaHoverTickInfo(
            now,
            cursor,
            isMouseDown,
            IsPaused,
            fullscreenMon != IntPtr.Zero,
            hoveredHidden));

        bool hasBookmarkAnim = _bookmarkManager.HasActiveAnimation(now);
        bool hasPendingTrayFallback = _sessions.Values.Any(s =>
            s.SlotState == BookmarkSlotState.TrayResident && s.TrayResidentFallbackCheckTick > 0);
        bool allIdle = _sessions.Values.All(s =>
            s.State is DockState.Hidden or DockState.Unmanaged ||
            s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident);
        _hasHiddenManagedSession = _sessions.Values.Any(s =>
            s.State == DockState.Hidden && s.IsHiddenByEdgeStudio);

        bool cursorRecentlyIdle = now - _lastCursorMovedTick >= 350;
        int nextInterval = (anyAnimating || hasBookmarkAnim)
            ? 8
            : ((hasPendingTrayFallback || _bookmarkManager.IsContextMenuOpen)
                ? 24
                : (allIdle ? 220 : (cursorRecentlyIdle ? 120 : 32)));
        if (_pinnedWindows.Count > 0 && _config.PinBorder.Enabled && CheckPinnedWindowsMoved(now))
        {
            nextInterval = Math.Min(nextInterval, 24);
        }
        bool anyBookmarkHovered = _bookmarkManager.HasAnyHoveredBookmark();
        bool anyPendingAutoHide = _sessions.Values.Any(s =>
            s.State == DockState.Visible &&
            s.MouseOutsideSinceTick > 0 &&
            !_pinnedWindows.Contains(s.Hwnd));
        if (hoveredHidden != null || anyBookmarkHovered || anyPendingAutoHide)
        {
            nextInterval = Math.Min(nextInterval, anyBookmarkHovered || anyPendingAutoHide ? 16 : 32);
        }
        _timer.Interval = TimeSpan.FromMilliseconds(nextInterval);

        if (stateChangedFlag)
        {
            StateChanged?.Invoke();
        }
    }

    private bool CheckPinnedWindowsMoved(long now)
    {
        if (_pinnedWindows.Count == 0)
        {
            _lastPinnedRects.Clear();
            return false;
        }
        bool changed = false;
        foreach (IntPtr h in _pinnedWindows)
        {
            if (!NativeMethods.TryGetVisibleWindowFrameBounds(h, out var rect))
                continue;
            if (!_lastPinnedRects.TryGetValue(h, out var prev) ||
                prev.Left != rect.Left || prev.Top != rect.Top ||
                prev.Right != rect.Right || prev.Bottom != rect.Bottom)
            {
                _lastPinnedRects[h] = rect;
                changed = true;
            }
        }
        if (_lastPinnedRects.Count > _pinnedWindows.Count)
        {
            var stale = _lastPinnedRects.Keys.Where(k => !_pinnedWindows.Contains(k)).ToList();
            foreach (var k in stale) _lastPinnedRects.Remove(k);
        }
        if (changed) _lastPinnedMovedTick = now;
        return changed;
    }

    private void DemoteAllPromotedPopups()
    {
        if (_promotedPopups.Count == 0) return;
        foreach (IntPtr h in _promotedPopups)
        {
            DemotePopup(h);
        }
        _promotedPopups.Clear();
    }

    private static void DemotePopup(IntPtr h)
    {
        if (!NativeMethods.IsWindow(h)) return;
        int ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
        if ((ex & NativeMethods.WS_EX_TOPMOST) != 0)
        {
            SetTopMostFlag(h, false);
        }
    }

    private static bool IsOwnedByWindow(IntPtr hWnd, IntPtr targetOwner)
    {
        IntPtr cur = hWnd;
        for (int depth = 0; depth < 6 && cur != IntPtr.Zero; depth++)
        {
            cur = NativeMethods.GetWindow(cur, NativeMethods.GW_OWNER);
            if (cur == targetOwner)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 附属弹层层级守护：贴边展开 / 钉住置顶的主窗口自身为 TopMost，而目标软件产生的表情面板、右键菜单、
    /// 提示浮层等同进程弹出窗口通常不是 TopMost（或落在主窗口下方），会被主窗口遮挡。
    /// 这里扫描同进程的弹出式窗口，按原有相对顺序把它们无激活提升到主窗口之上；主窗口收起/解绑后再还原。
    /// </summary>
    private void MaintainAuxiliaryPopups(long now, IntPtr fullscreenMon, bool forceImmediate = false)
    {
        if (!forceImmediate && now - _lastPopupScanTick < 45) return;
        _lastPopupScanTick = now;

        var roots = new Dictionary<IntPtr, (uint Pid, string ProcessName)>();
        if (fullscreenMon != IntPtr.Zero)
        {
            foreach (var s in _sessions.Values)
            {
                if (!s.IsFullscreenOverrideActive || s.State is not (DockState.Visible or DockState.SlidingToVisible))
                    continue;
                if (!NativeMethods.IsWindow(s.Hwnd))
                    continue;
                roots[s.Hwnd] = (s.Pid, s.ProcessName);
            }
            if (roots.Count == 0)
            {
                DemoteAllPromotedPopups();
                return;
            }
        }
        else
        {
            foreach (var s in _sessions.Values)
            {
                if (s.IsHiddenForFullscreen || s.State is not (DockState.Visible or DockState.SlidingToVisible))
                    continue;
                if (!NativeMethods.IsWindow(s.Hwnd))
                    continue;
                bool isRootTopMost = s.IsTopMostApplied ||
                                     _pinnedWindows.Contains(s.Hwnd) ||
                                     (NativeMethods.GetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0;
                if (isRootTopMost)
                    roots[s.Hwnd] = (s.Pid, s.ProcessName);
            }
            foreach (IntPtr h in _pinnedWindows)
            {
                if (roots.ContainsKey(h) || !NativeMethods.IsWindow(h) || !NativeMethods.IsWindowVisible(h))
                    continue;
                NativeMethods.GetWindowThreadProcessId(h, out uint pinPid);
                roots[h] = (pinPid, GetProcessExeNameCached(pinPid) ?? string.Empty);
            }
        }

        if (roots.Count == 0)
        {
            DemoteAllPromotedPopups();
            return;
        }

        var rootPids = new HashSet<uint>(roots.Values.Select(v => v.Pid).Where(p => p != 0));
        var rootNames = new HashSet<string>(
            roots.Values.Select(v => v.ProcessName).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var rootSeenHwnds = new HashSet<IntPtr>();
        var rootSeenPids = new HashSet<uint>();
        var rootSeenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootRects = new Dictionary<IntPtr, NativeMethods.RECT>();
        foreach (IntPtr rh in roots.Keys)
        {
            if (NativeMethods.IsWindowVisible(rh) && NativeMethods.GetWindowRect(rh, out var rr))
            {
                rootRects[rh] = rr;
            }
        }
        var eligible = new HashSet<IntPtr>();
        var toRaise = new List<(IntPtr Hwnd, bool WasTopMost)>();
        uint selfPid = (uint)Environment.ProcessId;

        IntPtr fgWnd = NativeMethods.GetForegroundWindow();
        IntPtr fgRoot = fgWnd != IntPtr.Zero ? NativeMethods.GetAncestor(fgWnd, NativeMethods.GA_ROOT) : IntPtr.Zero;
        if (fgRoot == IntPtr.Zero) fgRoot = fgWnd;

        // EnumWindows 按 Z-order 自上而下枚举：先遇到主窗口再遇到同进程子窗/独立第二窗口，说明后者被主窗口压在下面
        NativeMethods.EnumWindows((h, _) =>
        {
            if (roots.TryGetValue(h, out var rootInfo))
            {
                if (NativeMethods.IsWindowVisible(h))
                {
                    rootSeenHwnds.Add(h);
                    if (rootInfo.Pid != 0) rootSeenPids.Add(rootInfo.Pid);
                    if (rootInfo.ProcessName.Length > 0) rootSeenGroups.Add(rootInfo.ProcessName);
                }
                return true;
            }

            if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h))
                return true;
            if (_sessions.TryGetValue(h, out var dockedSess) && dockedSess.State != DockState.Unmanaged)
                return true;

            int style = NativeMethods.GetWindowLong(h, NativeMethods.GWL_STYLE);
            int ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
            if ((style & NativeMethods.WS_DISABLED) != 0 || (ex & NativeMethods.WS_EX_TRANSPARENT) != 0)
                return true;
            if ((ex & NativeMethods.WS_EX_LAYERED) != 0 &&
                NativeMethods.GetLayeredWindowAttributes(h, out uint _, out byte lwaAlpha, out uint lwaFlags) &&
                (lwaFlags & NativeMethods.LWA_ALPHA) != 0 &&
                lwaAlpha == 0)
                return true;

            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            IntPtr owner = NativeMethods.GetWindow(h, NativeMethods.GW_OWNER);
            bool hasStandaloneMainChrome = owner == IntPtr.Zero &&
                                           (style & NativeMethods.WS_MINIMIZEBOX) != 0 &&
                                           (ex & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) == 0;
            bool popupLike =
                owner != IntPtr.Zero ||
                ((uint)style & NativeMethods.WS_POPUP) != 0 ||
                (ex & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0 ||
                (style & NativeMethods.WS_CAPTION) == 0;

            string? name = GetProcessExeNameCached(pid);
            bool ownedByManagedRoot = owner != IntPtr.Zero && roots.Keys.Any(r => IsOwnedByWindow(h, r));
            bool sameRootPid = rootPids.Contains(pid);
            bool sameRootProc = !string.IsNullOrEmpty(name) && rootNames.Contains(name);

            bool isAuxPopup = popupLike && !hasStandaloneMainChrome && (ownedByManagedRoot || sameRootPid || sameRootProc);
            bool isSamePidSecondaryWindow = sameRootPid;
            if (!isAuxPopup && !isSamePidSecondaryWindow)
                return true;

            if (!NativeMethods.GetWindowRect(h, out var r) || r.Width < 8 || r.Height < 8)
                return true;
            string cls = NativeMethods.GetWindowClass(h);
            string title = NativeMethods.GetWindowTitle(h);
            if (NativeMethods.IsSystemIgnoredClass(cls) ||
                IsPureMessageHostWindow(cls, title) ||
                IsExternalDesktopLyricsWindow(cls) ||
                NativeMethods.IsWindowCloaked(h))
                return true;

            if (isAuxPopup &&
                h != fgRoot &&
                string.IsNullOrWhiteSpace(title) &&
                (ex & NativeMethods.WS_EX_LAYERED) != 0 &&
                !NativeMethods.GetLayeredWindowAttributes(h, out uint _, out byte _, out uint _))
            {
                bool coversManagedRoot = false;
                foreach (var kv in roots)
                {
                    if (!rootRects.TryGetValue(kv.Key, out var rr))
                        continue;
                    bool sameTarget = kv.Value.Pid == pid ||
                                      (!string.IsNullOrEmpty(name) && string.Equals(kv.Value.ProcessName, name, StringComparison.OrdinalIgnoreCase)) ||
                                      IsOwnedByWindow(h, kv.Key);
                    if (sameTarget &&
                        r.Left <= rr.Left + 8 &&
                        r.Top <= rr.Top + 8 &&
                        r.Right >= rr.Right - 8 &&
                        r.Bottom >= rr.Bottom - 8)
                    {
                        coversManagedRoot = true;
                        break;
                    }
                }
                if (coversManagedRoot)
                    return true;
            }

            bool trackEligible = isAuxPopup || (isSamePidSecondaryWindow && h == fgRoot);
            if (!trackEligible)
                return true;

            eligible.Add(h);
            bool isTop = (ex & NativeMethods.WS_EX_TOPMOST) != 0;
            bool belowOwnerRoot = ownedByManagedRoot && rootSeenHwnds.Any(rootHwnd => IsOwnedByWindow(h, rootHwnd));
            bool belowRoot = rootSeenPids.Contains(pid) ||
                             (!string.IsNullOrEmpty(name) && rootSeenGroups.Contains(name)) ||
                             belowOwnerRoot;

            bool shouldRaise = (isAuxPopup && (!isTop || belowRoot)) ||
                               (isSamePidSecondaryWindow && h == fgRoot && (!isTop || belowRoot));
            if (shouldRaise)
            {
                toRaise.Add((h, isTop));
            }
            return true;
        }, IntPtr.Zero);

        // 逆序提升（从较底层的弹层/第二窗到较顶层的浮层），保持原有相对前后顺序并置于主窗口之上
        for (int i = toRaise.Count - 1; i >= 0; i--)
        {
            var (h, wasTop) = toRaise[i];
            SetTopMostFlag(h, true);
            if (!wasTop)
            {
                _promotedPopups.Add(h);
            }
        }

        if (_promotedPopups.Count > 0)
        {
            var stale = _promotedPopups.Where(h => !eligible.Contains(h)).ToList();
            foreach (IntPtr h in stale)
            {
                DemotePopup(h);
                _promotedPopups.Remove(h);
            }
        }
    }

    private bool HasVisibleTopMostRootForProcess(uint pid, string? procName)
    {
        foreach (var s in _sessions.Values)
        {
            if (s.IsHiddenForFullscreen || s.State is not (DockState.Visible or DockState.SlidingToVisible))
                continue;
            if (!s.HasValidHwnd || s.Hwnd.ToInt64() <= 0 || !NativeMethods.IsWindow(s.Hwnd))
                continue;
            bool isRootTopMost = s.IsTopMostApplied ||
                                 _pinnedWindows.Contains(s.Hwnd) ||
                                 (NativeMethods.GetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0;
            if (!isRootTopMost)
                continue;
            if ((pid != 0 && s.Pid == pid) ||
                (!string.IsNullOrEmpty(procName) && string.Equals(s.ProcessName, procName, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        foreach (IntPtr pinHwnd in _pinnedWindows)
        {
            if (!NativeMethods.IsWindow(pinHwnd) || !NativeMethods.IsWindowVisible(pinHwnd))
                continue;
            NativeMethods.GetWindowThreadProcessId(pinHwnd, out uint pinPid);
            if (pid != 0 && pinPid == pid)
                return true;
            if (!string.IsNullOrEmpty(procName))
            {
                string? pinProc = GetProcessExeNameCached(pinPid);
                if (!string.IsNullOrEmpty(pinProc) && string.Equals(pinProc, procName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private void RequestImmediateAuxiliaryPopupMaintenance()
    {
        // 重置节流时间戳，确保下一次 OnTick 也会复扫，兜底 Qt 先 ShowWindow 后再调整真实尺寸的场景
        _lastPopupScanTick = 0;
        if (_pendingPopupMaintenance)
            return;
        _pendingPopupMaintenance = true;
        _dispatcher.TryEnqueue(() =>
        {
            _pendingPopupMaintenance = false;
            if (IsPaused)
                return;
            var (fsMon, _) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
            MaintainAuxiliaryPopups(Environment.TickCount64, fsMon, forceImmediate: true);
        });
    }

    private bool IsCursorInteractingWithSession(
        DockedSession s,
        NativeMethods.POINT cursor,
        NativeMethods.RECT winRect,
        IntPtr hoverRootHwnd,
        uint hoverPid)
    {
        if (winRect.Contains(cursor, inflate: 2))
            return true;

        if (_bookmarkManager.IsCursorHoveringTargetBookmark(s.Hwnd, cursor))
            return true;

        if (hoverRootHwnd == IntPtr.Zero)
            return false;

        if (hoverRootHwnd == s.Hwnd || _promotedPopups.Contains(hoverRootHwnd) || IsOwnedByWindow(hoverRootHwnd, s.Hwnd))
            return true;

        if (hoverPid != 0 &&
            (hoverPid == s.Pid || string.Equals(GetProcessExeNameCached(hoverPid), s.ProcessName, StringComparison.OrdinalIgnoreCase)))
        {
            if (_sessions.ContainsKey(hoverRootHwnd))
                return false;

            if (NativeMethods.GetWindowRect(hoverRootHwnd, out var popupRect) &&
                popupRect.Width <= Math.Max(680, winRect.Width + 120))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsCandidateFullscreenWindow(IntPtr root, out IntPtr monHandle)
    {
        monHandle = IntPtr.Zero;
        if (root == IntPtr.Zero || _sessions.ContainsKey(root) ||
            !NativeMethods.IsWindowVisible(root) || NativeMethods.IsIconic(root))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return false;

        int exStyle = NativeMethods.GetWindowLong(root, NativeMethods.GWL_EXSTYLE);
        if ((exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0 || (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            return false;

        string cls = NativeMethods.GetWindowClass(root);
        if (NativeMethods.IsSystemIgnoredClass(cls))
            return false;

        int style = NativeMethods.GetWindowLong(root, NativeMethods.GWL_STYLE);
        bool isMaximized = NativeMethods.IsZoomed(root) || (style & NativeMethods.WS_MAXIMIZE) != 0;
        bool hasWindowChromeStyle =
            (style & NativeMethods.WS_CAPTION) != 0 ||
            (style & NativeMethods.WS_THICKFRAME) != 0 ||
            (style & NativeMethods.WS_SYSMENU) != 0 ||
            (style & NativeMethods.WS_MAXIMIZEBOX) != 0 ||
            (style & NativeMethods.WS_MINIMIZEBOX) != 0;
        if (isMaximized && hasWindowChromeStyle)
            return false;

        if ((style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION &&
            (style & NativeMethods.WS_THICKFRAME) != 0)
            return false;

        monHandle = NativeMethods.MonitorFromWindow(root, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var monBounds = NativeMethods.GetMonitorBounds(root);
        if (monHandle == IntPtr.Zero || monBounds == null)
            return false;

        if (!NativeMethods.TryGetVisibleWindowFrameBounds(root, out var fgRect) &&
            !NativeMethods.GetWindowRect(root, out fgRect))
            return false;

        var mon = monBounds.Value;
        return fgRect.Left <= mon.Left + 1 &&
               fgRect.Top <= mon.Top + 1 &&
               fgRect.Right >= mon.Right - 1 &&
               fgRect.Bottom >= mon.Bottom - 1;
    }

    private (IntPtr Monitor, IntPtr FullscreenHwnd) GetActiveFullscreenMonitor()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            IntPtr root = NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT);
            if (root == IntPtr.Zero) root = fg;

            return IsCandidateFullscreenWindow(root, out IntPtr mon)
                ? (mon, root)
                : (IntPtr.Zero, IntPtr.Zero);
        }

        // Fallback when foreground handle is transiently null during scene/IME transitions
        IntPtr topApp = IntPtr.Zero;
        uint selfPid = (uint)Environment.ProcessId;
        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (_sessions.ContainsKey(hWnd) || !NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                return true;

            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0 || (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                return true;

            string cls = NativeMethods.GetWindowClass(hWnd);
            if (NativeMethods.IsSystemIgnoredClass(cls))
                return true;

            if (!NativeMethods.GetWindowRect(hWnd, out var r) || r.Width < 100 || r.Height < 80)
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            topApp = hWnd;
            return false;
        }, IntPtr.Zero);

        if (topApp != IntPtr.Zero && IsCandidateFullscreenWindow(topApp, out IntPtr fallbackMon))
        {
            return (fallbackMon, topApp);
        }

        return (IntPtr.Zero, IntPtr.Zero);
    }

    private bool ShouldUseTransparentUiaHide(DockedSession s)
    {
        if (!_config.NotificationHub.Enabled ||
            !_config.NotificationHub.EnableWeChat ||
            !_config.NotificationHub.UseTransparentUiaHideForWeChat)
            return false;
        string pn = BindTargetRule.CleanProcessName(s.ProcessName);
        return pn.Equals("Weixin", StringComparison.OrdinalIgnoreCase) ||
               pn.Equals("WeChat", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldUseOffscreenKeepAliveHide(DockedSession s, BindTargetRule? rule)
    {
        if (rule is { KeepAliveHideForHotkeys: true })
            return true;
        string pn = BindTargetRule.CleanProcessName(s.ProcessName);
        return pn.Equals("QQ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOffscreenKeepAliveWindowOutsideDesktop(NativeMethods.RECT rect)
    {
        int vLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vWidth = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        int vHeight = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        int vRight = vLeft + vWidth;
        int vBottom = vTop + vHeight;
        return rect.Left >= vRight + 40 || rect.Right <= vLeft - 40 ||
               rect.Top >= vBottom + 40 || rect.Bottom <= vTop - 40;
    }

    private static bool TryApplyOffscreenKeepAliveHide(DockedSession s)
    {
        if (s.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(s.Hwnd))
            return false;
        if (NativeMethods.IsZoomed(s.Hwnd))
            return false;
        if (!NativeMethods.GetWindowRect(s.Hwnd, out var curRect))
            return false;

        int curW = Math.Max(1, curRect.Width);
        int curH = Math.Max(1, curRect.Height);
        int vLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vWidth = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        int vHeight = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        int vRight = vLeft + vWidth;
        int vBottom = vTop + vHeight;

        IntPtr monHandle = s.LastMonitorHandle != IntPtr.Zero
            ? s.LastMonitorHandle
            : NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var monAreas = monHandle != IntPtr.Zero ? NativeMethods.GetMonitorAreas(monHandle) : null;

        int offX = vRight + 400;
        int offY = Math.Max(vTop, curRect.Top);
        if (monAreas != null)
        {
            var mon = monAreas.Value.MonitorArea;
            int clampedX = Math.Clamp(curRect.Left, mon.Left, Math.Max(mon.Left, mon.Right - curW));
            int clampedY = Math.Clamp(curRect.Top, mon.Top, Math.Max(mon.Top, mon.Bottom - curH));

            Span<(DockEdge Dir, bool TouchOuter, int X, int Y)> candidates =
            [
                (DockEdge.Right, mon.Right >= vRight - 20, vRight + 400, clampedY),
                (DockEdge.Left, mon.Left <= vLeft + 20, vLeft - curW - 400, clampedY),
                (DockEdge.Bottom, mon.Bottom >= vBottom - 20, clampedX, vBottom + 400),
                (DockEdge.Top, mon.Top <= vTop + 20, clampedX, vTop - curH - 400)
            ];

            // 优先选贴靠同侧且不会跨屏触发异构 DPI 跳变（MonitorFromPoint 仍归属当前显示器）的外边界方向
            bool picked = false;
            for (int pass = 0; pass < 2 && !picked; pass++)
            {
                foreach (var c in candidates)
                {
                    if (!c.TouchOuter)
                        continue;
                    if (pass == 0 && s.Edge != DockEdge.None && c.Dir != s.Edge)
                        continue;
                    var centerPt = new NativeMethods.POINT { X = c.X + curW / 2, Y = c.Y + curH / 2 };
                    if (NativeMethods.MonitorFromPoint(centerPt, NativeMethods.MONITOR_DEFAULTTONEAREST) == monHandle)
                    {
                        offX = c.X;
                        offY = c.Y;
                        picked = true;
                        break;
                    }
                }
            }
        }

        uint asyncBit = NativeMethods.IsHungAppWindow(s.Hwnd) ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;

        // 先移至虚拟桌面外并沉底，确认位置落稳后再确保可见，彻底避免全屏恢复时在桌面闪现一帧
        NativeMethods.SetWindowPos(
            s.Hwnd,
            HwndBottom,
            offX,
            offY,
            0,
            0,
            NativeMethods.SWP_NOSIZE | SwpHideMoveFlags | asyncBit);

        if (!NativeMethods.GetWindowRect(s.Hwnd, out var afterRect) ||
            !IsOffscreenKeepAliveWindowOutsideDesktop(afterRect))
        {
            return false;
        }

        if (!NativeMethods.IsWindowVisible(s.Hwnd))
        {
            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            if (!NativeMethods.GetWindowRect(s.Hwnd, out afterRect) ||
                !IsOffscreenKeepAliveWindowOutsideDesktop(afterRect))
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_HIDE);
                return false;
            }
        }

        s.IsOffscreenKeepAliveHidden = true;
        s.OffscreenTargetX = afterRect.Left;
        s.OffscreenTargetY = afterRect.Top;
        s.OffscreenVirtualLeftSnapshot = vLeft;
        s.OffscreenVirtualTopSnapshot = vTop;
        s.OffscreenVirtualRightSnapshot = vRight;
        s.OffscreenVirtualBottomSnapshot = vBottom;
        s.IsTopMostApplied = false;
        return true;
    }

    private static bool IsWindowTransparentUiaHiddenNow(IntPtr hwnd)
    {
        int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        if ((ex & (NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT)) !=
            (NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT))
        {
            return false;
        }
        if (NativeMethods.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags))
        {
            return (flags & NativeMethods.LWA_ALPHA) != 0 && alpha == 0;
        }
        return false;
    }

    private static void ApplyTransparentUiaHide(DockedSession s)
    {
        int curEx = NativeMethods.GetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE);
        if (!s.HasSavedPreHideExStyle)
        {
            bool alreadyTransparentZero = IsWindowTransparentUiaHiddenNow(s.Hwnd);
            s.SavedPreHideExStyle = alreadyTransparentZero
                ? (curEx & ~(NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT))
                : curEx;
            s.OriginalHadTransparentStyle = !alreadyTransparentZero && (curEx & NativeMethods.WS_EX_TRANSPARENT) != 0;
            s.HasSavedPreHideExStyle = true;
        }

        int targetEx = curEx | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT;
        if (targetEx != curEx)
        {
            NativeMethods.SetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE, targetEx);
        }

        // 先设置 Alpha=0 全透明并静音 DWM 边框/阴影，再保持可见并原地沉底，避免 Qt 窗口边界钳位回弹或幽灵空框残留
        NativeMethods.SetLayeredWindowAttributes(s.Hwnd, 0, 0, NativeMethods.LWA_ALPHA);
        NativeMethods.SetDwmTransparentHideVisualMuted(s.Hwnd, muted: true);
        if (!NativeMethods.IsWindowVisible(s.Hwnd))
        {
            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        }

        uint asyncBit = NativeMethods.IsHungAppWindow(s.Hwnd) ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;
        NativeMethods.SetWindowPos(
            s.Hwnd,
            HwndBottom,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_FRAMECHANGED | SwpHideMoveFlags | asyncBit);

        s.IsTransparentUiaHidden = true;
        s.IsTopMostApplied = false;
    }

    private void RestoreTransparentUiaHide(DockedSession s)
    {
        bool hadState = s.IsTransparentUiaHidden || s.HasSavedPreHideExStyle;
        bool needHeal = false;
        if (IsHwndOwnedBySession(s.Hwnd, s))
        {
            int curEx = NativeMethods.GetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE);
            bool hasTrans = (curEx & NativeMethods.WS_EX_TRANSPARENT) != 0;
            bool hasLayered = (curEx & NativeMethods.WS_EX_LAYERED) != 0;
            if (hadState || (hasTrans && !s.OriginalHadTransparentStyle))
            {
                // 严格顺序：1. 先剥离点击穿透 2. 再恢复 Alpha=255 3. 移除多余 WS_EX_LAYERED 4. 轻量唤醒重绘
                if (hasTrans && (!s.HasSavedPreHideExStyle || !s.OriginalHadTransparentStyle))
                {
                    curEx &= ~NativeMethods.WS_EX_TRANSPARENT;
                    NativeMethods.SetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE, curEx);
                    needHeal = true;
                }

                if (hasLayered)
                {
                    NativeMethods.SetLayeredWindowAttributes(s.Hwnd, 0, 255, NativeMethods.LWA_ALPHA);
                    needHeal = true;
                }

                NativeMethods.SetDwmTransparentHideVisualMuted(s.Hwnd, muted: false);

                int restoredEx = curEx;
                if (s.HasSavedPreHideExStyle)
                {
                    if ((s.SavedPreHideExStyle & NativeMethods.WS_EX_LAYERED) == 0)
                        restoredEx &= ~NativeMethods.WS_EX_LAYERED;
                }
                else
                {
                    restoredEx &= ~NativeMethods.WS_EX_LAYERED;
                }

                if (restoredEx != curEx)
                {
                    NativeMethods.SetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE, restoredEx);
                    needHeal = true;
                }

                if (needHeal)
                {
                    bool hung = NativeMethods.IsHungAppWindow(s.Hwnd);
                    uint asyncBit = hung ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;
                    NativeMethods.SetWindowPos(
                        s.Hwnd,
                        IntPtr.Zero,
                        0,
                        0,
                        0,
                        0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED | asyncBit);
                    if (!hung)
                    {
                        NativeMethods.RedrawWindow(
                            s.Hwnd,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE | NativeMethods.RDW_FRAME | NativeMethods.RDW_ALLCHILDREN);
                    }
                }
            }
        }

        s.IsTransparentUiaHidden = false;
        s.HasSavedPreHideExStyle = false;
        s.SavedPreHideExStyle = 0;
        s.OriginalHadTransparentStyle = false;
    }

    private void HealTransparentResidueIfNeeded(DockedSession s)
    {
        if (!IsHwndOwnedBySession(s.Hwnd, s))
            return;
        if (s.OriginalHadTransparentStyle)
            return;

        int ex = NativeMethods.GetWindowLong(s.Hwnd, NativeMethods.GWL_EXSTYLE);
        bool hasTrans = (ex & NativeMethods.WS_EX_TRANSPARENT) != 0;
        bool lowAlpha = (ex & NativeMethods.WS_EX_LAYERED) != 0 &&
                        NativeMethods.GetLayeredWindowAttributes(s.Hwnd, out _, out byte alpha, out uint flags) &&
                        (flags & NativeMethods.LWA_ALPHA) != 0 &&
                        alpha < 255;
        if (!hasTrans && !lowAlpha)
            return;

        RestoreTransparentUiaHide(s);
    }

    /// <summary>
    /// 自愈自绘无边框窗口（如网易云音乐 OrpheusBrowserHost）在贴边滑出过程中产生的异常偏移 WindowRgn，
    /// 保留原有圆角形状并无损平移回 (0, 0)，消除一侧被裁成透明的缺口。
    /// </summary>
    private static void HealOffsetWindowRgnIfNeeded(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero ||
            !NativeMethods.IsWindow(hwnd) ||
            NativeMethods.IsIconic(hwnd) ||
            NativeMethods.IsZoomed(hwnd) ||
            NativeMethods.IsHungAppWindow(hwnd))
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(hwnd, out var wr) || wr.Width < 100 || wr.Height < 80)
            return;

        int rgnType = NativeMethods.GetWindowRgnBox(hwnd, out var box);
        if (rgnType is not (NativeMethods.SIMPLEREGION or NativeMethods.COMPLEXREGION))
            return;

        if (Math.Abs(box.Width - wr.Width) > 2 || Math.Abs(box.Height - wr.Height) > 2)
            return;

        if (box.Left >= 0 && box.Top >= 0 && box.Right <= wr.Width && box.Bottom <= wr.Height)
            return;

        IntPtr hRgn = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        if (hRgn == IntPtr.Zero)
            return;

        bool transferred = false;
        try
        {
            int copyType = NativeMethods.GetWindowRgn(hwnd, hRgn);
            if (copyType is NativeMethods.SIMPLEREGION or NativeMethods.COMPLEXREGION)
            {
                if (NativeMethods.OffsetRgn(hRgn, -box.Left, -box.Top) != NativeMethods.RGN_ERROR &&
                    NativeMethods.SetWindowRgn(hwnd, hRgn, true) != 0)
                {
                    // SetWindowRgn 成功后系统接管 hRgn 所有权，严禁调用 DeleteObject
                    transferred = true;
                }
            }
        }
        finally
        {
            if (!transferred)
                NativeMethods.DeleteObject(hRgn);
        }
    }

    /// <summary>
    /// 通知区开关变更时，热切换已贴边隐藏微信窗口的隐藏方式（SW_HIDE ↔ 原地透明穿透隐藏）。
    /// </summary>
    public void SyncWeChatOffscreenHideMode()
    {
        foreach (var s in _sessions.Values)
        {
            if (!s.HasValidHwnd || !IsHwndOwnedBySession(s.Hwnd, s))
                continue;
            if (s.State != DockState.Hidden || !s.IsHiddenByEdgeStudio || s.IsHiddenForFullscreen)
                continue;

            string pn = BindTargetRule.CleanProcessName(s.ProcessName);
            if (!pn.Equals("Weixin", StringComparison.OrdinalIgnoreCase) &&
                !pn.Equals("WeChat", StringComparison.OrdinalIgnoreCase))
                continue;

            var rule = GetRuleForSession(s);
            bool wantTransparent = ShouldUseTransparentUiaHide(s);
            if (wantTransparent && (!s.IsTransparentUiaHidden || !IsWindowTransparentUiaHiddenNow(s.Hwnd)))
            {
                ApplyTransparentUiaHide(s);
                SyncTaskbarVisibility(s, rule, forceReapply: true);
            }
            else if (!wantTransparent && s.IsTransparentUiaHidden)
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_HIDE);
                RestoreTransparentUiaHide(s);
                SyncTaskbarVisibility(s, rule, forceReapply: true);
            }
        }
    }

    private void CompleteHideWithSwHide(DockedSession s, BindTargetRule? rule, bool notifyStateChanged = true)
    {
        if (!IsHwndOwnedBySession(s.Hwnd, s))
            return;
        bool alreadyHidden = s.IsTransparentUiaHidden
            ? (NativeMethods.IsWindowVisible(s.Hwnd) && IsWindowTransparentUiaHiddenNow(s.Hwnd))
            : s.IsOffscreenKeepAliveHidden
                ? (NativeMethods.IsWindowVisible(s.Hwnd) && NativeMethods.GetWindowRect(s.Hwnd, out var curOffR) && IsOffscreenKeepAliveWindowOutsideDesktop(curOffR))
                : !NativeMethods.IsWindowVisible(s.Hwnd);
        if (s.State == DockState.Hidden && s.IsHiddenByEdgeStudio && alreadyHidden)
            return;

        long now = Environment.TickCount64;
        EnsureDwmTransitionsDisabled(s);
        s.LastHiddenTitle = NativeMethods.GetWindowTitle(s.Hwnd);

        // 在移至屏外隐藏之前，先确保 s.RestoreLeft..Bottom 保留合法桌面可见坐标，杜绝临时避让位收起后快照被屏外坐标污染
        if (s.IsUsingTempPlacement || !s.HasRestoreRect)
        {
            NativeMethods.RECT basisRect = default;
            bool hasBasis = false;
            if (s.BookmarkAnchorSourceRect is { } anchorSrc && anchorSrc.Width >= 100 && anchorSrc.Height >= 80)
            {
                basisRect = anchorSrc;
                hasBasis = true;
            }
            else if (s.HasLastKnownRect && !IsOffscreenKeepAliveWindowOutsideDesktop(s.LastKnownRect))
            {
                basisRect = s.LastKnownRect;
                hasBasis = true;
            }
            else if (NativeMethods.GetWindowRect(s.Hwnd, out var liveRect) &&
                     !IsOffscreenKeepAliveWindowOutsideDesktop(liveRect) &&
                     liveRect.Width >= 100 && liveRect.Height >= 80)
            {
                basisRect = liveRect;
                hasBasis = true;
            }

            if (hasBasis)
            {
                CaptureSessionRestoreRect(s, rule, basisRect, s.LastMonitorHandle);
            }
        }

        if (ShouldUseTransparentUiaHide(s))
        {
            // 微信 4.0 (Qt 5.15) 在 SW_HIDE 下会清空 UIA 子树、移出屏幕外会触发边界回弹；改用原地全透明穿透隐藏
            s.IsOffscreenKeepAliveHidden = false;
            ApplyTransparentUiaHide(s);
        }
        else if (ShouldUseOffscreenKeepAliveHide(s, rule) && TryApplyOffscreenKeepAliveHide(s))
        {
            // QQNT / 热键兼容规则：保持消息循环与全局快捷键活跃，移至多屏虚拟桌面外并沉底
            RestoreTransparentUiaHide(s);
        }
        else
        {
            // 先执行隐藏，再同步任务栏与副窗属性，避免仍可见期间切换扩展属性引发二次闪烁
            s.IsOffscreenKeepAliveHidden = false;
            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_HIDE);
            RestoreTransparentUiaHide(s);
        }

        s.LastHideTick = now;
        s.IsHiddenByEdgeStudio = true;
        s.State = DockState.Hidden;
        s.SlotState = BookmarkSlotState.Hidden;
        s.InteractionMode = BookmarkSessionMode.None;
        s.ManualPinHold = false;
        s.IsUsingTempPlacement = false;
        s.IsFullscreenOverrideActive = false;
        s.MouseOutsideSinceTick = 0;
        s.LaunchAnchoringUntil = 0;
        _hasHiddenManagedSession = true;
        RefreshActiveLaunchAnchorsFlag(now);

        SyncTaskbarVisibility(s, rule, forceReapply: true);
        SessionReturnedToDockRequested?.Invoke(s.ProcessName);
        _bookmarkManager.SuspendHoverTrigger(s.Hwnd, now + HideCooldownMs);
        RequestImmediateAuxiliaryPopupMaintenance();
        SyncRuntimeSnapshot();
        if (notifyStateChanged)
        {
            StateChanged?.Invoke();
        }
    }

    private void StartSlideAnimation(
        DockedSession s,
        BindTargetRule? rule,
        bool toVisible,
        bool activateInput = true,
        bool useSmartTempPinPlacement = false,
        bool notifyStateChanged = true)
    {
        if (!IsHwndOwnedBySession(s.Hwnd, s))
            return;

        if (toVisible)
        {
            BreakHideCooldown(s);
            bool wasTransparent = s.IsTransparentUiaHidden;
            bool wasOffscreen = s.IsOffscreenKeepAliveHidden;
            s.IsOffscreenKeepAliveHidden = false;
            bool wasSwHidden = s.IsHiddenByEdgeStudio || wasTransparent || wasOffscreen || !NativeMethods.IsWindowVisible(s.Hwnd);
            s.IsHiddenByEdgeStudio = false;

            if (!NativeMethods.GetWindowRect(s.Hwnd, out var rect))
                rect = default;

            IntPtr monHandle = wasOffscreen && s.LastMonitorHandle != IntPtr.Zero
                ? s.LastMonitorHandle
                : NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monHandle == IntPtr.Zero)
                monHandle = s.LastMonitorHandle;
            var areas = NativeMethods.GetMonitorAreas(monHandle);
            if (areas == null)
            {
                RestoreTransparentUiaHide(s);
                return;
            }
            var work = areas.Value.WorkArea;
            var mon = areas.Value.MonitorArea;

            var anchorRect = rect;
            if (wasSwHidden)
            {
                if (s.HasRestoreRect)
                {
                    anchorRect = new NativeMethods.RECT
                    {
                        Left = s.RestoreLeft,
                        Top = s.RestoreTop,
                        Right = s.RestoreRight,
                        Bottom = s.RestoreBottom
                    };
                }
                else if (s.HasLastKnownRect)
                {
                    anchorRect = s.LastKnownRect;
                }
            }

            int baseW = s.DockWidth > 0 ? s.DockWidth : Math.Max(100, anchorRect.Width);
            int baseH = s.DockHeight > 0 ? s.DockHeight : Math.Max(80, anchorRect.Height);
            var (w, h, allowResize) = ResolveDesiredSize(s.Hwnd, rule, work, baseW, baseH);

            if (wasSwHidden || _config.AnimationDurationMs <= 0 || s.Edge == DockEdge.Top)
            {
                if (!s.WasMaximizedBeforeHide)
                {
                    var (endX, endY, safeW, safeH) = ComputeSafeVisibleRect(monHandle, s.Edge, rule, work, anchorRect, w, h, alignToBookmark: true, targetHwnd: s.Hwnd);
                    if (useSmartTempPinPlacement)
                    {
                        var defaultRect = new NativeMethods.RECT
                        {
                            Left = endX,
                            Top = endY,
                            Right = endX + safeW,
                            Bottom = endY + safeH
                        };
                        var (smartX, smartY, usedTempOffset) = ComputeSmartTempPinPosition(s, monHandle, s.Edge, rule, work, defaultRect);
                        endX = smartX;
                        endY = smartY;
                        s.IsUsingTempPlacement = usedTempOffset;
                    }
                    else
                    {
                        s.IsUsingTempPlacement = false;
                    }

                    // 透明隐藏或 SW_HIDE 隐藏态先定位至目标矩形再恢复可见/不透明度，消除旧位闪现与多余 SetWindowPos
                    EnsureSessionTopMost(s, true);
                    s.DockWidth = safeW;
                    s.DockHeight = safeH;
                    if (allowResize || safeW < w || safeH < h)
                    {
                        ResizeAndMoveWindowNoActivate(s.Hwnd, endX, endY, safeW, safeH, NativeMethods.HWND_TOPMOST, forceFrameRefresh: wasTransparent);
                    }
                    else
                    {
                        MoveWindowNoActivate(s.Hwnd, endX, endY, NativeMethods.HWND_TOPMOST, forceFrameRefresh: wasTransparent);
                    }

                    RestoreTransparentUiaHide(s);
                    if (NativeMethods.IsIconic(s.Hwnd))
                    {
                        NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_RESTORE);
                    }
                    else if (!NativeMethods.IsWindowVisible(s.Hwnd))
                    {
                        NativeMethods.ShowWindow(s.Hwnd, activateInput ? NativeMethods.SW_SHOW : NativeMethods.SW_SHOWNOACTIVATE);
                    }

                    if (wasSwHidden && rule is { RememberSize: true, EnableMultiFormMemory: true } &&
                        NativeMethods.IsWindowVisible(s.Hwnd) && NativeMethods.GetWindowRect(s.Hwnd, out var visNowRect))
                    {
                        int curStyle = NativeMethods.NormalizeWindowFormStyle(NativeMethods.GetWindowLong(s.Hwnd, NativeMethods.GWL_STYLE));
                        if (s.ActiveFormIsResizable == null || s.ActiveFormStyle != curStyle || s.ActiveFormIsResizable == true)
                        {
                            var (rw, rh, canR) = ResolveDesiredSize(s.Hwnd, rule, work, visNowRect.Width, visNowRect.Height);
                            if (canR && (Math.Abs(rw - safeW) > 2 || Math.Abs(rh - safeH) > 2))
                            {
                                (endX, endY, safeW, safeH) = ComputeSafeVisibleRect(monHandle, s.Edge, rule, work, visNowRect, rw, rh, alignToBookmark: true, targetHwnd: s.Hwnd);
                                s.DockWidth = safeW;
                                s.DockHeight = safeH;
                                ResizeAndMoveWindowNoActivate(s.Hwnd, endX, endY, safeW, safeH, NativeMethods.HWND_TOPMOST);
                            }
                        }
                    }

                    var visRect = new NativeMethods.RECT { Left = endX, Top = endY, Right = endX + safeW, Bottom = endY + safeH };
                    s.LastKnownRect = visRect;
                    s.HasLastKnownRect = true;
                    if (!s.IsUsingTempPlacement)
                    {
                        CaptureSessionRestoreRect(s, rule, visRect);
                    }
                    else
                    {
                        s.RestoreLeft = visRect.Left;
                        s.RestoreTop = visRect.Top;
                        s.RestoreRight = visRect.Right;
                        s.RestoreBottom = visRect.Bottom;
                        s.HasRestoreRect = true;
                    }
                }
                else
                {
                    RestoreTransparentUiaHide(s);
                    if (NativeMethods.IsIconic(s.Hwnd))
                    {
                        NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_RESTORE);
                    }
                    else if (!NativeMethods.IsWindowVisible(s.Hwnd))
                    {
                        NativeMethods.ShowWindow(s.Hwnd, activateInput ? NativeMethods.SW_SHOW : NativeMethods.SW_SHOWNOACTIVATE);
                    }
                    if (!_pinnedWindows.Contains(s.Hwnd))
                    {
                        EnsureSessionTopMost(s, false);
                    }
                    if (!NativeMethods.IsZoomed(s.Hwnd))
                    {
                        NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_MAXIMIZE);
                    }
                }

                s.State = DockState.Visible;
                s.SlotState = BookmarkSlotState.Visible;
                BringWindowToFrontReliably(s.Hwnd, activateInput: activateInput, keepTopMost: _pinnedWindows.Contains(s.Hwnd) || !s.WasMaximizedBeforeHide);
                HealOffsetWindowRgnIfNeeded(s.Hwnd);
                RequestImmediateAuxiliaryPopupMaintenance();
                SyncRuntimeSnapshot();
                if (notifyStateChanged)
                {
                    StateChanged?.Invoke();
                }
                return;
            }

            RestoreTransparentUiaHide(s);
            EnsureSessionTopMost(s, true);
            var (animEndX, animEndY, animSafeW, animSafeH) = ComputeSafeVisibleRect(monHandle, s.Edge, rule, work, anchorRect, w, h, alignToBookmark: true, targetHwnd: s.Hwnd);
            if (useSmartTempPinPlacement)
            {
                var defaultRect = new NativeMethods.RECT
                {
                    Left = animEndX,
                    Top = animEndY,
                    Right = animEndX + animSafeW,
                    Bottom = animEndY + animSafeH
                };
                var (smartX, smartY, usedTempOffset) = ComputeSmartTempPinPosition(s, monHandle, s.Edge, rule, work, defaultRect);
                animEndX = smartX;
                animEndY = smartY;
                s.IsUsingTempPlacement = usedTempOffset;
            }
            else
            {
                s.IsUsingTempPlacement = false;
            }
            if (allowResize && (animSafeW != rect.Width || animSafeH != rect.Height))
            {
                s.DockWidth = animSafeW;
                s.DockHeight = animSafeH;
                ResizeAndMoveWindowNoActivate(s.Hwnd, rect.Left, rect.Top, animSafeW, animSafeH, NativeMethods.HWND_TOPMOST);
            }

            s.LastAnimX = int.MinValue;
            s.LastAnimY = int.MinValue;
            s.AnimStartTick = Environment.TickCount64;
            s.AnimStartX = rect.Left;
            s.AnimStartY = rect.Top;
            s.AnimEndX = animEndX;
            s.AnimEndY = animEndY;
            s.State = DockState.SlidingToVisible;
            _timer.Interval = TimeSpan.FromMilliseconds(8);
            SyncRuntimeSnapshot();
            if (notifyStateChanged)
            {
                StateChanged?.Invoke();
            }
            return;
        }

        if (s.State is DockState.SlidingToHidden or DockState.Hidden)
        {
            return;
        }
        if (s.IsHiddenByEdgeStudio &&
            (!NativeMethods.IsWindowVisible(s.Hwnd) ||
             (s.IsTransparentUiaHidden && IsWindowTransparentUiaHiddenNow(s.Hwnd)) ||
             (s.IsOffscreenKeepAliveHidden && NativeMethods.GetWindowRect(s.Hwnd, out var offHideR) && IsOffscreenKeepAliveWindowOutsideDesktop(offHideR))))
        {
            s.State = DockState.Hidden;
            s.SlotState = BookmarkSlotState.Hidden;
            return;
        }

        if (!NativeMethods.GetWindowRect(s.Hwnd, out var curRect))
            return;
        IntPtr hideMon = NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var hideAreas = NativeMethods.GetMonitorAreas(hideMon);
        if (hideAreas == null) return;
        var hideWork = hideAreas.Value.WorkArea;
        var hideMonArea = hideAreas.Value.MonitorArea;

        bool isZoomed = NativeMethods.IsZoomed(s.Hwnd);
        if (isZoomed)
        {
            s.WasMaximizedBeforeHide = true;
        }
        else if (!NativeMethods.IsIconic(s.Hwnd) && WindowFormProfile.IsValidSize(curRect.Width, curRect.Height))
        {
            s.DockWidth = curRect.Width;
            s.DockHeight = curRect.Height;
            s.LastKnownRect = curRect;
            s.HasLastKnownRect = true;
            RecordWindowSizeIfChanged(s.Hwnd, rule, curRect.Width, curRect.Height);
            CaptureSessionRestoreRect(s, rule, curRect);
        }

        EnsureDwmTransitionsDisabled(s);
        long hideNow = Environment.TickCount64;
        s.LastHideTick = hideNow;
        s.LaunchAnchoringUntil = 0;
        RefreshActiveLaunchAnchorsFlag(hideNow);

        if (_config.AnimationDurationMs <= 0 || s.Edge == DockEdge.Top || isZoomed || ShouldUseTransparentUiaHide(s))
        {
            CompleteHideWithSwHide(s, rule, notifyStateChanged: true);
            return;
        }

        int hw = s.DockWidth > 0 ? s.DockWidth : curRect.Width;
        int hh = s.DockHeight > 0 ? s.DockHeight : curRect.Height;
        var (hideEndX, hideEndY) = ComputeTargetPosition(s.Edge, rule, hideWork, hideMonArea, curRect, hw, hh, visible: false);

        s.LastAnimX = int.MinValue;
        s.LastAnimY = int.MinValue;
        s.AnimStartTick = hideNow;
        s.AnimStartX = curRect.Left;
        s.AnimStartY = curRect.Top;
        s.AnimEndX = hideEndX;
        s.AnimEndY = hideEndY;
        s.State = DockState.SlidingToHidden;
        s.IsTopMostApplied = true;
        _bookmarkManager.SuspendHoverTrigger(s.Hwnd, hideNow + _config.AnimationDurationMs + HideCooldownMs);
        _timer.Interval = TimeSpan.FromMilliseconds(8);
        SyncRuntimeSnapshot();
        if (notifyStateChanged)
        {
            StateChanged?.Invoke();
        }
    }

    private bool StepAnimation(DockedSession s, long now)
    {
        int duration = Math.Max(1, _config.AnimationDurationMs);
        double t = Math.Clamp((double)(now - s.AnimStartTick) / duration, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);

        int curX = s.AnimStartX + (int)Math.Round((s.AnimEndX - s.AnimStartX) * eased);
        int curY = s.AnimStartY + (int)Math.Round((s.AnimEndY - s.AnimStartY) * eased);

        if (t < 1.0 && curX == s.LastAnimX && curY == s.LastAnimY)
        {
            return true;
        }

        s.LastAnimX = curX;
        s.LastAnimY = curY;

        MoveWindowNoActivate(
            s.Hwnd,
            curX,
            curY,
            NativeMethods.HWND_TOPMOST,
            suppressChanging: s.State == DockState.SlidingToHidden,
            asyncMove: t < 1.0,
            skipZOrder: t < 1.0);

        if (t >= 1.0)
        {
            bool wasSlidingToVisible = s.State == DockState.SlidingToVisible;
            s.State = wasSlidingToVisible ? DockState.Visible : DockState.Hidden;
            if (wasSlidingToVisible)
            {
                HealOffsetWindowRgnIfNeeded(s.Hwnd);
            }
            return false;
        }
        return true;
    }

    private (int X, int Y) ComputeTargetPosition(
        DockEdge edge,
        BindTargetRule? rule,
        NativeMethods.RECT work,
        NativeMethods.RECT mon,
        NativeMethods.RECT currentRect,
        int width,
        int height,
        bool visible)
    {
        if (visible)
        {
            var centerPt = new NativeMethods.POINT { X = work.Left + work.Width / 2, Y = work.Top + work.Height / 2 };
            IntPtr monHandle = NativeMethods.MonitorFromPoint(centerPt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var (vx, vy, _, _) = ComputeSafeVisibleRect(monHandle, edge, rule, work, currentRect, width, height);
            return (vx, vy);
        }

        int clampedY = Math.Clamp(currentRect.Top, work.Top, Math.Max(work.Top, work.Bottom - Math.Min(height, Math.Max(80, work.Height))));
        int clampedX = Math.Clamp(currentRect.Left, work.Left, Math.Max(work.Left, work.Right - Math.Min(width, Math.Max(80, work.Width))));

        return edge switch
        {
            DockEdge.Right => (mon.Right, clampedY),
            DockEdge.Left => (mon.Left - width, clampedY),
            DockEdge.Top => (clampedX, mon.Top - height),
            DockEdge.Bottom => (clampedX, mon.Bottom),
            _ => (currentRect.Left, currentRect.Top)
        };
    }

    private int GetEffectiveDockReserveThicknessPx(IntPtr monHandle, DockEdge edge, BindTargetRule? rule)
    {
        if (monHandle == IntPtr.Zero || edge == DockEdge.None)
            return 0;

        int live = _bookmarkManager.GetTopmostDockReserveThicknessPx(monHandle, edge);
        if (live > 0)
            return live;

        bool isTopmost = _bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost;
        if (!isTopmost)
            return 0;

        var style = _config.ResolveBookmarkStyle(rule);
        if (style.ShapeStyle == BookmarkShapeStyle.LuminousThread)
            return 0;

        var (thickDip, _) = MiniDockRenderer.ResolveSlotMetrics(style, edge);
        double scale = Math.Max(1.0, NativeMethods.GetMonitorDpi(monHandle) / 96.0);
        return Math.Max(1, (int)Math.Round(thickDip * scale));
    }

    private (int X, int Y, int SafeWidth, int SafeHeight) ComputeSafeVisibleRect(
        IntPtr monHandle,
        DockEdge edge,
        BindTargetRule? rule,
        NativeMethods.RECT work,
        NativeMethods.RECT currentRect,
        int width,
        int height,
        bool alignToBookmark = false,
        IntPtr targetHwnd = default)
    {
        int dockReserve = GetEffectiveDockReserveThicknessPx(monHandle, edge, rule);
        int edgeInset = dockReserve > 0 ? dockReserve + 6 : 0;

        int safeLeft = work.Left + (edge == DockEdge.Left ? edgeInset : 0);
        int safeRight = work.Right - (edge == DockEdge.Right ? edgeInset : 0);
        int safeTop = work.Top + (edge == DockEdge.Top ? edgeInset : 0);
        int safeBottom = work.Bottom - (edge == DockEdge.Bottom ? edgeInset : 0);

        if (safeRight - safeLeft < 200)
        {
            safeLeft = work.Left;
            safeRight = work.Right;
        }
        if (safeBottom - safeTop < 160)
        {
            safeTop = work.Top;
            safeBottom = work.Bottom;
        }

        int availW = Math.Max(160, safeRight - safeLeft);
        int availH = Math.Max(120, safeBottom - safeTop);
        int safeW = Math.Min(Math.Max(100, width), availW);
        int safeH = Math.Min(Math.Max(80, height), availH);

        int clampedY = Math.Clamp(currentRect.Top, safeTop, Math.Max(safeTop, safeBottom - safeH));
        int clampedX = Math.Clamp(currentRect.Left, safeLeft, Math.Max(safeLeft, safeRight - safeW));

        if (alignToBookmark && _bookmarkManager.TryGetBookmarkAnchorRect(targetHwnd, rule?.Id, out var bRect))
        {
            var align = _config.ResolveBookmarkStyle(rule).Alignment;
            if (edge is DockEdge.Left or DockEdge.Right)
            {
                int rawY = align switch
                {
                    BookmarkAlignment.Start => bRect.Top,
                    BookmarkAlignment.End => bRect.Bottom - safeH,
                    _ => bRect.Top + (bRect.Height - safeH) / 2
                };
                clampedY = Math.Clamp(rawY, safeTop, Math.Max(safeTop, safeBottom - safeH));
            }
            else if (edge is DockEdge.Top or DockEdge.Bottom)
            {
                int rawX = align switch
                {
                    BookmarkAlignment.Start => bRect.Left,
                    BookmarkAlignment.End => bRect.Right - safeW,
                    _ => bRect.Left + (bRect.Width - safeW) / 2
                };
                clampedX = Math.Clamp(rawX, safeLeft, Math.Max(safeLeft, safeRight - safeW));
            }
        }

        return edge switch
        {
            DockEdge.Right => (safeRight - safeW, clampedY, safeW, safeH),
            DockEdge.Left => (safeLeft, clampedY, safeW, safeH),
            DockEdge.Top => (clampedX, safeTop, safeW, safeH),
            DockEdge.Bottom => (clampedX, safeBottom - safeH, safeW, safeH),
            _ => (clampedX, clampedY, safeW, safeH)
        };
    }

    private (int X, int Y, bool UsedTempOffset) ComputeSmartTempPinPosition(
        DockedSession targetSession,
        IntPtr monHandle,
        DockEdge edge,
        BindTargetRule? rule,
        NativeMethods.RECT work,
        NativeMethods.RECT defaultRect)
    {
        int dockReserve = GetEffectiveDockReserveThicknessPx(monHandle, edge, rule);
        int edgeInset = dockReserve > 0 ? dockReserve + 6 : 0;

        int safeLeft = work.Left + (edge == DockEdge.Left ? edgeInset : 0);
        int safeRight = work.Right - (edge == DockEdge.Right ? edgeInset : 0);
        int safeTop = work.Top + (edge == DockEdge.Top ? edgeInset : 0);
        int safeBottom = work.Bottom - (edge == DockEdge.Bottom ? edgeInset : 0);

        if (safeRight - safeLeft < 200)
        {
            safeLeft = work.Left;
            safeRight = work.Right;
        }
        if (safeBottom - safeTop < 160)
        {
            safeTop = work.Top;
            safeBottom = work.Bottom;
        }

        var safeWork = new NativeMethods.RECT
        {
            Left = safeLeft,
            Top = safeTop,
            Right = safeRight,
            Bottom = safeBottom
        };

        var occupiedRects = new List<NativeMethods.RECT>();
        foreach (var other in _sessions.Values)
        {
            if (other == targetSession || !other.IsTempPinned)
                continue;
            if (other.State is not (DockState.Visible or DockState.SlidingToVisible))
                continue;
            if (!IsHwndOwnedBySession(other.Hwnd, other) ||
                !NativeMethods.IsWindowVisible(other.Hwnd) ||
                NativeMethods.IsIconic(other.Hwnd))
                continue;
            if (NativeMethods.MonitorFromWindow(other.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST) != monHandle)
                continue;

            if (NativeMethods.TryGetVisibleWindowFrameBounds(other.Hwnd, out var frame) &&
                frame.Width > 0 && frame.Height > 0)
            {
                occupiedRects.Add(frame);
            }
            else if (other.HasLastKnownRect && other.LastKnownRect.Width > 0 && other.LastKnownRect.Height > 0)
            {
                occupiedRects.Add(other.LastKnownRect);
            }
        }

        int w = Math.Max(100, defaultRect.Width);
        int h = Math.Max(80, defaultRect.Height);

        static NativeMethods.RECT ClampToSafeWork(int x, int y, int cw, int ch, NativeMethods.RECT sw)
        {
            int cx = cw <= sw.Width ? Math.Clamp(x, sw.Left, sw.Right - cw) : sw.Left;
            int cy = ch <= sw.Height ? Math.Clamp(y, sw.Top, sw.Bottom - ch) : sw.Top;
            return new NativeMethods.RECT { Left = cx, Top = cy, Right = cx + cw, Bottom = cy + ch };
        }

        var level0 = ClampToSafeWork(defaultRect.Left, defaultRect.Top, w, h, safeWork);
        if (occupiedRects.Count == 0)
        {
            return (level0.Left, level0.Top, false);
        }

        static long OverlapArea(NativeMethods.RECT a, NativeMethods.RECT b)
        {
            int iw = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
            int ih = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
            return (iw > 0 && ih > 0) ? (long)iw * ih : 0L;
        }

        static long TotalOverlap(NativeMethods.RECT cand, List<NativeMethods.RECT> occs)
        {
            long sum = 0;
            for (int i = 0; i < occs.Count; i++)
                sum += OverlapArea(cand, occs[i]);
            return sum;
        }

        static long CenterDistSq(NativeMethods.RECT a, NativeMethods.RECT b)
        {
            long dx = (a.Left + a.Width / 2L) - (b.Left + b.Width / 2L);
            long dy = (a.Top + a.Height / 2L) - (b.Top + b.Height / 2L);
            return dx * dx + dy * dy;
        }

        // Level 0: 原位零重叠直出
        if (TotalOverlap(level0, occupiedRects) == 0)
        {
            return (level0.Left, level0.Top, false);
        }

        uint dpi = NativeMethods.GetMonitorDpi(monHandle);
        int gap = Math.Max(6, (int)Math.Round(10.0 * dpi / 96.0));
        int titleBarH = Math.Max(32, (int)Math.Round(40.0 * dpi / 96.0));

        // Level 1: 贴边紧贴并排（零重叠）
        var level1Candidates = new List<NativeMethods.RECT>();
        foreach (var occ in occupiedRects)
        {
            if (OverlapArea(level0, occ) == 0)
                continue;

            switch (edge)
            {
                case DockEdge.Right:
                    level1Candidates.Add(ClampToSafeWork(occ.Left - w - gap, level0.Top, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(level0.Left, occ.Bottom + gap, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(level0.Left, occ.Top - h - gap, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(occ.Left - w - gap, occ.Top, w, h, safeWork));
                    break;
                case DockEdge.Left:
                    level1Candidates.Add(ClampToSafeWork(occ.Right + gap, level0.Top, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(level0.Left, occ.Bottom + gap, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(level0.Left, occ.Top - h - gap, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(occ.Right + gap, occ.Top, w, h, safeWork));
                    break;
                case DockEdge.Top:
                    level1Candidates.Add(ClampToSafeWork(occ.Right + gap, level0.Top, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(occ.Left - w - gap, level0.Top, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(level0.Left, occ.Bottom + gap, w, h, safeWork));
                    break;
                case DockEdge.Bottom:
                    level1Candidates.Add(ClampToSafeWork(occ.Right + gap, level0.Top, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(occ.Left - w - gap, level0.Top, w, h, safeWork));
                    level1Candidates.Add(ClampToSafeWork(level0.Left, occ.Top - h - gap, w, h, safeWork));
                    break;
            }
        }

        NativeMethods.RECT? bestZero = null;
        long bestDist = long.MaxValue;
        foreach (var cand in level1Candidates)
        {
            if (TotalOverlap(cand, occupiedRects) != 0)
                continue;
            long d = CenterDistSq(cand, level0);
            if (d < bestDist)
            {
                bestDist = d;
                bestZero = cand;
            }
        }
        if (bestZero is { } l1)
        {
            return (l1.Left, l1.Top, l1.Left != level0.Left || l1.Top != level0.Top);
        }

        // Level 2: 关键轴空隙扫描（零重叠）
        var candXs = new HashSet<int> { safeWork.Left, safeWork.Right - w, level0.Left };
        var candYs = new HashSet<int> { safeWork.Top, safeWork.Bottom - h, level0.Top };
        foreach (var occ in occupiedRects)
        {
            candXs.Add(occ.Left - w - gap);
            candXs.Add(occ.Right + gap);
            candXs.Add(occ.Left);
            candXs.Add(occ.Right - w);

            candYs.Add(occ.Top - h - gap);
            candYs.Add(occ.Bottom + gap);
            candYs.Add(occ.Top);
            candYs.Add(occ.Bottom - h);
        }

        var level2And3 = new List<NativeMethods.RECT>(candXs.Count * candYs.Count + 8);
        foreach (int cx in candXs)
        {
            foreach (int cy in candYs)
            {
                var cand = ClampToSafeWork(cx, cy, w, h, safeWork);
                level2And3.Add(cand);
                if (TotalOverlap(cand, occupiedRects) == 0)
                {
                    long d = CenterDistSq(cand, level0);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestZero = cand;
                    }
                }
            }
        }
        if (bestZero is { } l2)
        {
            return (l2.Left, l2.Top, l2.Left != level0.Left || l2.Top != level0.Top);
        }

        // Level 3: 原尺寸最小重叠兜底（补充工作区四角与对侧边缘对齐位）
        level2And3.Add(ClampToSafeWork(safeWork.Left, safeWork.Top, w, h, safeWork));
        level2And3.Add(ClampToSafeWork(safeWork.Right - w, safeWork.Top, w, h, safeWork));
        level2And3.Add(ClampToSafeWork(safeWork.Left, safeWork.Bottom - h, w, h, safeWork));
        level2And3.Add(ClampToSafeWork(safeWork.Right - w, safeWork.Bottom - h, w, h, safeWork));
        if (edge == DockEdge.Right)
            level2And3.Add(ClampToSafeWork(safeWork.Left, level0.Top, w, h, safeWork));
        else if (edge == DockEdge.Left)
            level2And3.Add(ClampToSafeWork(safeWork.Right - w, level0.Top, w, h, safeWork));
        else if (edge == DockEdge.Top)
            level2And3.Add(ClampToSafeWork(level0.Left, safeWork.Bottom - h, w, h, safeWork));
        else if (edge == DockEdge.Bottom)
            level2And3.Add(ClampToSafeWork(level0.Left, safeWork.Top, w, h, safeWork));

        static long TitleBarOverlap(NativeMethods.RECT cand, List<NativeMethods.RECT> occs, int tbH)
        {
            long score = 0;
            var candTb = new NativeMethods.RECT
            {
                Left = cand.Left,
                Top = cand.Top,
                Right = cand.Right,
                Bottom = Math.Min(cand.Bottom, cand.Top + tbH)
            };
            for (int i = 0; i < occs.Count; i++)
            {
                var o = occs[i];
                var occTb = new NativeMethods.RECT
                {
                    Left = o.Left,
                    Top = o.Top,
                    Right = o.Right,
                    Bottom = Math.Min(o.Bottom, o.Top + tbH)
                };
                score += OverlapArea(candTb, o) + OverlapArea(cand, occTb);
            }
            return score;
        }

        var bestFallback = level0;
        long bestOverlap = long.MaxValue;
        long bestTitleOverlap = long.MaxValue;
        long bestFallbackDist = long.MaxValue;

        foreach (var cand in level2And3)
        {
            long ov = TotalOverlap(cand, occupiedRects);
            long tb = TitleBarOverlap(cand, occupiedRects, titleBarH);
            long dist = CenterDistSq(cand, level0);

            if (ov < bestOverlap ||
                (ov == bestOverlap && tb < bestTitleOverlap) ||
                (ov == bestOverlap && tb == bestTitleOverlap && dist < bestFallbackDist))
            {
                bestOverlap = ov;
                bestTitleOverlap = tb;
                bestFallbackDist = dist;
                bestFallback = cand;
            }
        }

        return (bestFallback.Left, bestFallback.Top, bestFallback.Left != level0.Left || bestFallback.Top != level0.Top);
    }

    private void RepositionVisibleSessionWithSmartTempPin(DockedSession s, BindTargetRule? rule)
    {
        if (!IsHwndOwnedBySession(s.Hwnd, s) ||
            NativeMethods.IsZoomed(s.Hwnd) ||
            NativeMethods.IsIconic(s.Hwnd) ||
            !NativeMethods.GetWindowRect(s.Hwnd, out var curRect))
            return;
        if (!TryGetDockAreas(s.Hwnd, out var work, out _))
            return;

        IntPtr monHandle = NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var (smartX, smartY, usedTempOffset) = ComputeSmartTempPinPosition(s, monHandle, s.Edge, rule, work, curRect);
        s.IsUsingTempPlacement = usedTempOffset;
        if (Math.Abs(smartX - curRect.Left) > 2 || Math.Abs(smartY - curRect.Top) > 2)
        {
            MoveWindowNoActivate(s.Hwnd, smartX, smartY, NativeMethods.HWND_TOPMOST);
            var visRect = new NativeMethods.RECT
            {
                Left = smartX,
                Top = smartY,
                Right = smartX + curRect.Width,
                Bottom = smartY + curRect.Height
            };
            s.LastKnownRect = visRect;
            s.HasLastKnownRect = true;
            s.RestoreLeft = visRect.Left;
            s.RestoreTop = visRect.Top;
            s.RestoreRight = visRect.Right;
            s.RestoreBottom = visRect.Bottom;
            s.HasRestoreRect = true;
        }
    }

    public bool TryActivateManagedProcess(uint pid, string processName)
    {
        if (IsPaused) return false;
        long now = Environment.TickCount64;
        foreach (var s in _sessions.Values)
        {
            bool match = (pid != 0 && s.Pid == pid) ||
                         (!string.IsNullOrWhiteSpace(processName) &&
                          string.Equals(s.ProcessName, processName, StringComparison.OrdinalIgnoreCase));
            if (!match) continue;

            var rule = GetRuleForSession(s);
            bool dummy = false;
            return HandleSlotPrimaryActivate(s, rule, now, ref dummy, forceShowIfVisible: true);
        }
        return false;
    }

    internal IReadOnlyList<NotificationTargetWindow> GetTrackedTargetWindowsForNotification()
    {
        var list = new List<NotificationTargetWindow>(4);
        foreach (var s in _sessions.Values)
        {
            if (s.Hwnd == IntPtr.Zero || s.Hwnd.ToInt64() < 0 || !NativeMethods.IsWindow(s.Hwnd))
                continue;

            string pn = BindTargetRule.CleanProcessName(s.ProcessName);
            string appKey = MessageNotificationWatcher.ResolveAppKeyForProcess(pn);
            if (appKey.Length == 0)
                continue;

            list.Add(new NotificationTargetWindow(s.Hwnd, s.Pid, pn, s.CachedExePath, appKey));
        }
        return list;
    }

    public bool TryActivateNotificationTarget(
        IntPtr sourceHwnd,
        string processName,
        string? appKey = null,
        string? senderName = null)
    {
        long now = Environment.TickCount64;
        DockedSession? target = null;

        if (sourceHwnd != IntPtr.Zero && _sessions.TryGetValue(sourceHwnd, out var exact))
        {
            target = exact;
        }
        else if (!string.IsNullOrWhiteSpace(processName))
        {
            foreach (var s in _sessions.Values)
            {
                if (IsSameOrAliasImProcess(s.ProcessName, processName))
                {
                    target = s;
                    break;
                }
            }
        }

        if (target != null)
        {
            ClearSessionUnreadState(target);
            var rule = GetRuleForSession(target);
            bool anyAnim = false;
            if (HandleSlotPrimaryActivate(target, rule, now, ref anyAnim, forceShowIfVisible: true))
            {
                if (anyAnim)
                {
                    _timer.Interval = TimeSpan.FromMilliseconds(14);
                }
                StateChanged?.Invoke();
                MessageNotificationWatcher.TryFocusConversationBySenderAsync(target.Hwnd, appKey, senderName);
                return true;
            }
        }

        IntPtr liveHwnd = (sourceHwnd != IntPtr.Zero && NativeMethods.IsWindow(sourceHwnd))
            ? sourceHwnd
            : IntPtr.Zero;
        if (liveHwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(processName))
        {
            var match = NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true)
                .FirstOrDefault(w => IsSameOrAliasImProcess(w.ProcessName, processName));
            if (match != null)
                liveHwnd = match.Hwnd;
        }

        if (liveHwnd != IntPtr.Zero && NativeMethods.IsWindow(liveHwnd))
        {
            if (NativeMethods.IsIconic(liveHwnd))
                NativeMethods.ShowWindow(liveHwnd, NativeMethods.SW_RESTORE);
            else if (!NativeMethods.IsWindowVisible(liveHwnd))
                NativeMethods.ShowWindow(liveHwnd, NativeMethods.SW_SHOW);

            BringWindowToFrontReliably(liveHwnd, activateInput: true, keepTopMost: _pinnedWindows.Contains(liveHwnd));
            MessageNotificationWatcher.TryFocusConversationBySenderAsync(liveHwnd, appKey, senderName);
            return true;
        }

        return false;
    }

    public static void BringWindowToFrontPublic(IntPtr hwnd, bool activateInput = true, bool keepTopMost = false) =>
        BringWindowToFrontReliably(hwnd, activateInput, keepTopMost);

    private static void BringWindowToFrontReliably(IntPtr hwnd, bool activateInput, bool keepTopMost = true)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return;

        bool targetHung = NativeMethods.IsHungAppWindow(hwnd);
        uint asyncBit = targetHung ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;

        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

        IntPtr insertAfter = keepTopMost ? NativeMethods.HWND_TOPMOST : IntPtr.Zero;
        if (!activateInput)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                insertAfter,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | asyncBit);
            return;
        }

        IntPtr fg = NativeMethods.GetForegroundWindow();
        uint curTid = NativeMethods.GetCurrentThreadId();
        uint fgTid = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out _) : 0;
        bool fgHung = fg != IntPtr.Zero && NativeMethods.IsHungAppWindow(fg);
        bool attached = false;
        try
        {
            if (fgTid != 0 && fgTid != curTid && !fgHung && !targetHung)
                attached = NativeMethods.AttachThreadInput(curTid, fgTid, true);

            NativeMethods.SetWindowPos(
                hwnd,
                insertAfter,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW | asyncBit);
            if (!targetHung)
            {
                NativeMethods.BringWindowToTop(hwnd);
            }
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
                NativeMethods.AttachThreadInput(curTid, fgTid, false);
        }
    }

    private static DockEdge DetectSnapEdge(NativeMethods.RECT rect, NativeMethods.RECT work, int threshold)
    {
        if (rect.Left <= work.Left + threshold && rect.Right > work.Left)
            return DockEdge.Left;
        if (rect.Right >= work.Right - threshold && rect.Left < work.Right)
            return DockEdge.Right;
        if (rect.Top <= work.Top + threshold && rect.Bottom > work.Top)
            return DockEdge.Top;
        if (rect.Bottom >= work.Bottom - threshold && rect.Top < work.Bottom)
            return DockEdge.Bottom;
        return DockEdge.None;
    }

    private static bool IsNearEdge(NativeMethods.RECT rect, NativeMethods.RECT work, DockEdge edge, int threshold) =>
        edge switch
        {
            DockEdge.Left => rect.Left <= work.Left + threshold && rect.Right > work.Left,
            DockEdge.Right => rect.Right >= work.Right - threshold && rect.Left < work.Right,
            DockEdge.Top => rect.Top <= work.Top + threshold && rect.Bottom > work.Top,
            DockEdge.Bottom => rect.Bottom >= work.Bottom - threshold && rect.Top < work.Bottom,
            _ => false
        };

    private int GetEdgeSnapThreshold(IntPtr monHandle, DockEdge edge, BindTargetRule? rule, int baseSnapThreshold)
    {
        int reserve = GetEffectiveDockReserveThicknessPx(monHandle, edge, rule);
        return baseSnapThreshold + (reserve > 0 ? reserve + 6 : 0);
    }

    private DockEdge DetectSnapEdgeForSession(
        IntPtr monHandle,
        BindTargetRule? rule,
        DockEdge currentEdge,
        NativeMethods.RECT rect,
        NativeMethods.RECT work,
        int baseSnapThreshold)
    {
        if (currentEdge != DockEdge.None &&
            IsNearEdge(rect, work, currentEdge, GetEdgeSnapThreshold(monHandle, currentEdge, rule, baseSnapThreshold)))
        {
            return currentEdge;
        }

        if (IsNearEdge(rect, work, DockEdge.Left, GetEdgeSnapThreshold(monHandle, DockEdge.Left, rule, baseSnapThreshold)))
            return DockEdge.Left;
        if (IsNearEdge(rect, work, DockEdge.Right, GetEdgeSnapThreshold(monHandle, DockEdge.Right, rule, baseSnapThreshold)))
            return DockEdge.Right;
        if (IsNearEdge(rect, work, DockEdge.Top, GetEdgeSnapThreshold(monHandle, DockEdge.Top, rule, baseSnapThreshold)))
            return DockEdge.Top;
        if (IsNearEdge(rect, work, DockEdge.Bottom, GetEdgeSnapThreshold(monHandle, DockEdge.Bottom, rule, baseSnapThreshold)))
            return DockEdge.Bottom;
        return DockEdge.None;
    }

    private static bool IsFarFromEdge(NativeMethods.RECT rect, NativeMethods.RECT work, DockEdge edge, int threshold) =>
        edge switch
        {
            DockEdge.Left => rect.Left > work.Left + threshold,
            DockEdge.Right => rect.Right < work.Right - threshold,
            DockEdge.Top => rect.Top > work.Top + threshold,
            DockEdge.Bottom => rect.Bottom < work.Bottom - threshold,
            _ => false
        };

    private void UnsnapSessionToUnmanaged(DockedSession s, BindTargetRule? rule)
    {
        RestoreDwmTransitionsIfNeeded(s);
        if (!_pinnedWindows.Contains(s.Hwnd))
        {
            EnsureSessionTopMost(s, false);
            SetTopMostFlag(s.Hwnd, false);
            s.IsTopMostApplied = false;
        }
        if (s.IsTaskbarTabHidden)
        {
            NativeMethods.SetTaskbarIconVisible(s.Hwnd, true);
            s.IsTaskbarTabHidden = false;
        }
        s.Edge = DockEdge.None;
        s.State = DockState.Unmanaged;
        s.SlotState = BookmarkSlotState.Hidden;
        s.InteractionMode = BookmarkSessionMode.None;
        s.ManualPinHold = false;
        s.IsUsingTempPlacement = false;
        s.IsFullscreenOverrideActive = false;
        s.MouseOutsideSinceTick = 0;
        ClearDockPlacementMemory(rule);
    }

    private static bool IsFarFromAllEdges(NativeMethods.RECT rect, NativeMethods.RECT work, int unsnap) =>
        rect.Left > work.Left + unsnap &&
        rect.Right < work.Right - unsnap &&
        rect.Top > work.Top + unsnap &&
        rect.Bottom < work.Bottom - unsnap;

    private List<BookmarkRenderRequest> BuildCurrentBookmarkRequests(IntPtr fullscreenMon, out List<IntPtr> triggerCandidates)
    {
        triggerCandidates = new List<IntPtr>();
        var result = new List<BookmarkRenderRequest>();

        var eligible = new List<(DockedSession Session, BindTargetRule? Rule, IntPtr MonHandle, NativeMethods.RECT Rect)>();
        foreach (var s in _sessions.Values)
        {
            if (s.IsHiddenForFullscreen || s.Edge == DockEdge.None)
                continue;
            if (s.State == DockState.Unmanaged && s.SlotState is not (BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident))
                continue;

            var rule = GetRuleForSession(s);

            IntPtr monH = s.LastMonitorHandle;
            if (IsHwndOwnedBySession(s.Hwnd, s))
            {
                IntPtr liveMon = NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                if (liveMon != IntPtr.Zero)
                {
                    monH = liveMon;
                    s.LastMonitorHandle = liveMon;
                }
            }
            if (monH == IntPtr.Zero)
            {
                monH = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTONEAREST);
            }
            if (fullscreenMon != IntPtr.Zero && monH == fullscreenMon)
                continue;

            NativeMethods.RECT rect = default;
            if (!s.IsHiddenByEdgeStudio &&
                IsHwndOwnedBySession(s.Hwnd, s) &&
                s.SlotState is BookmarkSlotState.Hidden or BookmarkSlotState.Visible &&
                NativeMethods.GetWindowRect(s.Hwnd, out var liveRect) &&
                liveRect.Width >= 40 && liveRect.Height >= 40)
            {
                rect = liveRect;
            }
            else if (s.HasLastKnownRect)
            {
                rect = s.LastKnownRect;
            }
            else if (s.HasRestoreRect)
            {
                rect = new NativeMethods.RECT
                {
                    Left = s.RestoreLeft,
                    Top = s.RestoreTop,
                    Right = s.RestoreRight,
                    Bottom = s.RestoreBottom
                };
            }

            eligible.Add((s, rule, monH, rect));
        }

        foreach (var group in eligible.GroupBy(x => (x.MonHandle, x.Session.Edge)))
        {
            var items = group.ToList();
            foreach (var item in items)
            {
                var s = item.Session;
                bool isMiniDock = _config.ResolveBookmarkStyle(item.Rule).ShapeStyle != BookmarkShapeStyle.LuminousThread;
                bool shouldShow = isMiniDock ||
                                  s.SlotState is BookmarkSlotState.Hidden or BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident ||
                                  (s.SlotState == BookmarkSlotState.Visible && s.InteractionMode == BookmarkSessionMode.PinnedCompare);
                if (!shouldShow)
                    continue;

                result.Add(BuildBookmarkRequest(s, item.Rule, item.Rect, item.MonHandle));
                long nowTick = Environment.TickCount64;
                bool canHoverReviveSliding =
                    _config.Bookmark.TriggerMode == BookmarkTriggerMode.HoverClassic &&
                    s.State == DockState.SlidingToHidden &&
                    nowTick - s.AnimStartTick >= 50;
                bool canHoverWakeResident =
                    _config.Bookmark.TriggerMode == BookmarkTriggerMode.HoverClassic &&
                    s.SlotState is BookmarkSlotState.TrayResident or BookmarkSlotState.Minimized &&
                    nowTick >= s.HoverWakeCooldownUntilTick;
                if ((s.SlotState == BookmarkSlotState.Hidden &&
                     s.State != DockState.SlidingToHidden &&
                     !IsInHideCooldown(s, nowTick)) ||
                    canHoverReviveSliding ||
                    canHoverWakeResident)
                {
                    triggerCandidates.Add(s.Hwnd);
                }
            }
        }

        return result;
    }

    private void SyncBookmarksImmediate(IntPtr fullscreenMon)
    {
        if (IsPaused)
        {
            _bookmarkManager.DestroyAll();
            return;
        }

        var list = BuildCurrentBookmarkRequests(fullscreenMon, out _);
        _bookmarkManager.SyncBookmarks(
            list,
            _config.Personalization,
            _config.Bookmark,
            IsPaused,
            fullscreenMon,
            _bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost);
    }

    private BookmarkRenderRequest BuildBookmarkRequest(DockedSession s, BindTargetRule? rule, NativeMethods.RECT rect, IntPtr monHandle)
    {
        int ruleOrder = rule != null ? _config.Targets.IndexOf(rule) : int.MaxValue;
        if (ruleOrder < 0) ruleOrder = int.MaxValue;
        string cleanProc = BindTargetRule.CleanProcessName(s.ProcessName);
        bool isTaskbarHidden = s.IsTaskbarTabHidden || rule is { Enabled: true, HideFromTaskbar: true };
        bool isTrayHidden = _config.TrayDeepHide.Enabled &&
                            !string.IsNullOrWhiteSpace(cleanProc) &&
                            _config.TrayDeepHide.ProcessNames.Any(p =>
                                string.Equals(BindTargetRule.CleanProcessName(p), cleanProc, StringComparison.OrdinalIgnoreCase));
        return new BookmarkRenderRequest(
            s.Hwnd,
            s.Pid,
            s.ProcessName,
            ResolveSessionBookmarkName(s, rule),
            s.Edge,
            s.BookmarkAnchorSourceRect ?? rect,
            monHandle,
            _config.ResolveBookmarkStyle(rule),
            RuleId: rule?.Id ?? "",
            RuleOrder: ruleOrder,
            EdgeOffsetPercent: rule?.EdgeOffsetPercent,
            MiniDockSlotOrder: rule?.MiniDockSlotOrder,
            IsActiveLocked: s.InteractionMode == BookmarkSessionMode.ActiveLocked && s.State is DockState.Visible or DockState.SlidingToVisible,
            IsPinnedCompare: s.InteractionMode == BookmarkSessionMode.PinnedCompare && s.State is DockState.Visible or DockState.SlidingToVisible,
            HasUnreadPulse: s.HasUnreadPulse,
            UnreadPulseStartTick: s.UnreadPulseStartTick,
            SlotState: s.State == DockState.SlidingToHidden ? BookmarkSlotState.Hidden : s.SlotState,
            ExePath: !string.IsNullOrWhiteSpace(s.CachedExePath) ? s.CachedExePath : (rule?.ExePath ?? ""),
            IsWindowPinned: IsHwndOwnedBySession(s.Hwnd, s) && _pinnedWindows.Contains(s.Hwnd),
            UnreadCount: _config.NotificationHub.SyncBookmarkUnreadBadge ? s.UnreadMessageCount : 0,
            UnreadSummary: _config.NotificationHub.SyncBookmarkUnreadBadge ? s.LatestUnreadSummary : "",
            IsMediaPlaying: IsSessionPlayingMedia(s),
            IsTaskbarHidden: isTaskbarHidden,
            IsTrayHidden: isTrayHidden);
    }

    private bool TryResolveSession(IntPtr targetHwnd, string? ruleId, out DockedSession? session)
    {
        if (targetHwnd != IntPtr.Zero && _sessions.TryGetValue(targetHwnd, out session))
            return true;
        if (!string.IsNullOrWhiteSpace(ruleId))
        {
            session = _sessions.Values.FirstOrDefault(x => string.Equals(x.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            return session != null;
        }
        session = null;
        return false;
    }

    private void OnWinEventForegroundChanged(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        _dispatcher.TryEnqueue(() => HandleForegroundWindowChanged(hwnd));
    }

    private void OnWinEventObjectFocus(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (IsPaused || hwnd == IntPtr.Zero ||
            (idObject != NativeMethods.OBJID_WINDOW && idObject != NativeMethods.OBJID_CLIENT) ||
            _bookmarkManager.IsBookmarkWindow(hwnd))
            return;
        if (!_hasHiddenManagedSession)
            return;

        _dispatcher.TryEnqueue(() => HandleObjectFocusChanged(hwnd));
    }

    private void HandleObjectFocusChanged(IntPtr hwnd)
    {
        if (IsPaused || hwnd == IntPtr.Zero || _bookmarkManager.IsBookmarkWindow(hwnd) || !NativeMethods.IsWindow(hwnd))
            return;

        TryWakeHiddenSessionFromExternalSignal(hwnd);
    }

    private bool TryWakeHiddenSessionFromExternalSignal(IntPtr hwnd)
    {
        IntPtr root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;

        DockedSession? target = null;
        foreach (var s in _sessions.Values)
        {
            if (s.State != DockState.Hidden || !s.IsHiddenByEdgeStudio || s.IsHiddenForFullscreen || !IsHwndOwnedBySession(s.Hwnd, s))
                continue;
            if (s.Hwnd == hwnd || s.Hwnd == root || IsOwnedByWindow(root, s.Hwnd))
            {
                target = s;
                break;
            }
        }

        if (target == null)
            return false;

        bool needWake = target.IsTransparentUiaHidden ||
                        target.IsOffscreenKeepAliveHidden ||
                        !NativeMethods.IsWindowVisible(target.Hwnd);
        if (!needWake)
            return false;

        var rule = GetRuleForSession(target);
        ActivateSessionToLocked(target, rule, Environment.TickCount64);
        return true;
    }

    private void HandleForegroundWindowChanged(IntPtr fgHwnd)
    {
        if (IsPaused || fgHwnd == IntPtr.Zero || _bookmarkManager.IsBookmarkWindow(fgHwnd))
            return;
        if (!NativeMethods.IsWindow(fgHwnd))
            return;

        _bookmarkManager.DismissContextMenuIfOpen();

        // 优先拦截外部热键唤醒信号（如 QQ Ctrl+Alt+Z 仅调 focus() 而未调 SW_SHOW 时主动补全显现）
        bool wokeHidden = TryWakeHiddenSessionFromExternalSignal(fgHwnd);
        if (!NativeMethods.IsWindowVisible(fgHwnd))
            return;

        bool effectiveBookmarkTopmost = _bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost;
        if (effectiveBookmarkTopmost)
        {
            var (fsMon, _) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
            _bookmarkManager.ReinforceTopmostZOrder(fsMon);
        }

        bool transparentRestored = wokeHidden;
        foreach (var ts in _sessions.Values)
        {
            if (ts.State != DockState.Hidden)
            {
                HealTransparentResidueIfNeeded(ts);
            }
            if (ts.IsTransparentUiaHidden &&
                (ts.Hwnd == fgHwnd || NativeMethods.GetAncestor(fgHwnd, NativeMethods.GA_ROOT) == ts.Hwnd))
            {
                RestoreTransparentUiaHide(ts);
                ts.State = DockState.Visible;
                ts.SlotState = BookmarkSlotState.Visible;
                ts.IsHiddenByEdgeStudio = false;
                SyncTaskbarVisibility(ts, GetRuleForSession(ts), forceReapply: true);
                transparentRestored = true;
            }
        }
        if (transparentRestored)
        {
            SyncRuntimeSnapshot();
            StateChanged?.Invoke();
        }

        IntPtr fgRoot = NativeMethods.GetAncestor(fgHwnd, NativeMethods.GA_ROOT);
        if (fgRoot == IntPtr.Zero) fgRoot = fgHwnd;
        if (IsInternalFlyoutHwnd?.Invoke(fgRoot) == true || IsInternalFlyoutHwnd?.Invoke(fgHwnd) == true)
            return;
        uint fgPid = 0;
        string? fgProc = null;
        if (NativeMethods.IsWindow(fgRoot) && NativeMethods.IsWindowVisible(fgRoot))
        {
            NativeMethods.GetWindowThreadProcessId(fgRoot, out fgPid);
            fgProc = fgPid != 0 ? GetProcessExeNameCached(fgPid) : null;
            if (!_sessions.ContainsKey(fgRoot) &&
                !_pinnedWindows.Contains(fgRoot) &&
                HasVisibleTopMostRootForProcess(fgPid, fgProc))
            {
                RequestImmediateAuxiliaryPopupMaintenance();
            }
        }

        bool isHoverClassic = _config.Bookmark.TriggerMode == BookmarkTriggerMode.HoverClassic;
        bool allowNormalAutoHide = _config.Bookmark.TriggerMode == BookmarkTriggerMode.ClickAutoHide;
        bool hasUnlockableVisible = _sessions.Values.Any(x =>
            x.IsFullscreenOverrideActive ||
            (x.SlotState == BookmarkSlotState.Visible &&
             (x.InteractionMode == BookmarkSessionMode.ActiveLocked ||
              (isHoverClassic && x.ManualPinHold && x.InteractionMode == BookmarkSessionMode.None))));
        if (!allowNormalAutoHide && !hasUnlockableVisible)
            return;

        long now = Environment.TickCount64;
        if (!NativeMethods.IsWindow(fgRoot) || !NativeMethods.IsWindowVisible(fgRoot))
            return;
        string fgCls = NativeMethods.GetWindowClass(fgRoot);
        string fgTitle = NativeMethods.GetWindowTitle(fgRoot);
        if (IsPureMessageHostWindow(fgCls, fgTitle))
            return;
        if (!NativeMethods.GetWindowRect(fgRoot, out var fgRect) || fgRect.Width <= 1 || fgRect.Height <= 1)
            return;

        bool changed = false;
        foreach (var s in _sessions.Values)
        {
            if (IsInHideCooldown(s, now))
                continue;
            bool isActiveLocked = s.InteractionMode == BookmarkSessionMode.ActiveLocked;
            bool isHoverHeld = isHoverClassic && s.ManualPinHold && s.InteractionMode == BookmarkSessionMode.None;
            if (s.SlotState != BookmarkSlotState.Visible ||
                (!isActiveLocked && !isHoverHeld) ||
                !IsHwndOwnedBySession(s.Hwnd, s) ||
                NativeMethods.IsZoomed(s.Hwnd))
                continue;
            if (!s.IsFullscreenOverrideActive && !allowNormalAutoHide && !isActiveLocked && !isHoverHeld)
                continue;
            if (s.State is not (DockState.Visible or DockState.SlidingToVisible))
                continue;
            if (_pinnedWindows.Contains(s.Hwnd))
                continue;
            if (isActiveLocked && now - s.ActiveLockedSinceTick < 180)
                continue;

            // 同窗口、同 PID 独立第二窗口、已随动置顶弹层或同进程窗口均豁免，防止点击看图/设置窗时误收主窗
            if (fgHwnd == s.Hwnd || fgRoot == s.Hwnd ||
                (fgPid != 0 && fgPid == s.Pid) ||
                _promotedPopups.Contains(fgHwnd) || _promotedPopups.Contains(fgRoot) ||
                IsOwnedByWindow(fgHwnd, s.Hwnd) || IsOwnedByWindow(fgRoot, s.Hwnd) ||
                (!string.IsNullOrEmpty(fgProc) && string.Equals(fgProc, s.ProcessName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (s.IsFullscreenOverrideActive)
            {
                s.IsFullscreenOverrideActive = false;
                s.InteractionMode = BookmarkSessionMode.None;
                s.ManualPinHold = false;
                s.MouseOutsideSinceTick = 0;
                HideSessionForFullscreen(s, GetRuleForSession(s));
            }
            else
            {
                s.InteractionMode = BookmarkSessionMode.None;
                s.ManualPinHold = false;
                s.MouseOutsideSinceTick = 0;
                StartSlideAnimation(s, GetRuleForSession(s), toVisible: false);
            }
            changed = true;
        }

        if (changed)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(14);
            StateChanged?.Invoke();
        }
    }

    private bool ProcessBookmarkInteractions(long now, ref bool anyAnimating)
    {
        var events = _bookmarkManager.DrainInteractions();
        if (events.Count == 0) return false;

        bool changed = false;
        foreach (var ev in events)
        {
            if (ProcessSingleBookmarkInteraction(ev, now, ref anyAnimating))
                changed = true;
        }
        return changed;
    }

    private bool ProcessSingleBookmarkInteraction(BookmarkInteractionEvent ev, long now, ref bool anyAnimating)
    {
        bool changed = false;
        if (true)
        {
            switch (ev.Kind)
            {
                case BookmarkInteractionKind.LeftClick:
                    MediaFlyoutDismissRequested?.Invoke();
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var lc) && lc != null)
                    {
                        var rule = GetRuleForSession(lc);
                        if (HandleSlotPrimaryActivate(lc, rule, now, ref anyAnimating))
                        {
                            changed = true;
                        }
                    }
                    break;

                case BookmarkInteractionKind.MiddleClick:
                case BookmarkInteractionKind.ContextPinCompare:
                    MediaFlyoutDismissRequested?.Invoke();
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var mc) && mc != null)
                    {
                        var rule = GetRuleForSession(mc);
                        if (mc.InteractionMode == BookmarkSessionMode.PinnedCompare)
                        {
                            mc.InteractionMode = BookmarkSessionMode.None;
                            mc.ManualPinHold = false;
                            mc.IsUsingTempPlacement = false;
                            mc.MouseOutsideSinceTick = 0;
                            if (IsHwndOwnedBySession(mc.Hwnd, mc) && mc.State is DockState.Visible or DockState.SlidingToVisible)
                            {
                                StartSlideAnimation(mc, rule, toVisible: false);
                                anyAnimating = true;
                            }
                        }
                        else
                        {
                            mc.InteractionMode = BookmarkSessionMode.PinnedCompare;
                            mc.ManualPinHold = true;
                            ClearSessionUnreadState(mc);
                            if (mc.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
                            {
                                HandleSlotPrimaryActivate(mc, rule, now, ref anyAnimating);
                                mc.InteractionMode = BookmarkSessionMode.PinnedCompare;
                                mc.ManualPinHold = true;
                                RepositionVisibleSessionWithSmartTempPin(mc, rule);
                            }
                            else if (mc.State is DockState.Hidden or DockState.SlidingToHidden && IsHwndOwnedBySession(mc.Hwnd, mc))
                            {
                                StartSlideAnimation(mc, rule, toVisible: true, activateInput: true, useSmartTempPinPlacement: true);
                                anyAnimating = true;
                            }
                            else if (mc.State is DockState.Visible or DockState.SlidingToVisible && IsHwndOwnedBySession(mc.Hwnd, mc))
                            {
                                RepositionVisibleSessionWithSmartTempPin(mc, rule);
                            }
                        }
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.ContextToggleTopmost:
                    if (ev.TargetHwnd != IntPtr.Zero && _sessions.TryGetValue(ev.TargetHwnd, out var tc) && IsHwndOwnedBySession(tc.Hwnd, tc))
                    {
                        TogglePinWindow(tc.Hwnd);
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.ContextUndock:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var uc) && uc != null)
                    {
                        var rule = GetRuleForSession(uc);
                        ReleaseSessionWithSafetyInterlock(uc, rule, clearConfigHideFlags: true);
                        uc.Edge = DockEdge.None;
                        uc.State = DockState.Unmanaged;
                        uc.SlotState = BookmarkSlotState.Hidden;
                        uc.InteractionMode = BookmarkSessionMode.None;
                        uc.ManualPinHold = false;
                        uc.IsUsingTempPlacement = false;
                        uc.IsFullscreenOverrideActive = false;
                        ClearDockPlacementMemory(rule);
                        if (!IsHwndOwnedBySession(uc.Hwnd, uc))
                        {
                            _sessions.Remove(uc.Hwnd);
                        }
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.ContextMenuRequested:
                    if (ev.ContextMenuRequest != null)
                        OpenContextMenuRequested?.Invoke(ev.ContextMenuRequest);
                    break;

                case BookmarkInteractionKind.ContextToggleTaskbarIcon:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var tbSess) && tbSess != null)
                    {
                        var tbRule = GetRuleForSession(tbSess);
                        if (tbRule == null)
                        {
                            tbRule = new BindTargetRule
                            {
                                DisplayName = ResolveSessionBookmarkName(tbSess, null),
                                ProcessName = BindTargetRule.CleanProcessName(tbSess.ProcessName),
                                ExePath = tbSess.CachedExePath ?? "",
                                ClassName = IsHwndOwnedBySession(tbSess.Hwnd, tbSess) ? NativeMethods.GetWindowClass(tbSess.Hwnd) : "",
                                LastEdge = tbSess.Edge,
                                Enabled = true,
                                HideFromTaskbar = false
                            };
                            _config.Targets.Add(tbRule);
                            tbSess.RuleId = tbRule.Id;
                        }
                        tbRule.HideFromTaskbar = !tbRule.HideFromTaskbar;
                        if (IsHwndOwnedBySession(tbSess.Hwnd, tbSess))
                        {
                            NativeMethods.SetTaskbarIconVisible(tbSess.Hwnd, !tbRule.HideFromTaskbar);
                            tbSess.IsTaskbarTabHidden = tbRule.HideFromTaskbar;
                        }
                        _persistConfigCallback();
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.ContextToggleTrayIcon:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var traySess) && traySess != null)
                    {
                        ToggleProcessTrayIconRequested?.Invoke(traySess.Pid, traySess.ProcessName);
                    }
                    break;

                case BookmarkInteractionKind.ContextOpenRuleSettings:
                    if (!string.IsNullOrEmpty(ev.RuleId))
                        OpenRuleSettingsRequested?.Invoke(ev.RuleId);
                    break;

                case BookmarkInteractionKind.QuickButtonClick:
                case BookmarkInteractionKind.ContextOpenQuickPanel:
                    OpenQuickPanelRequested?.Invoke(ev.AnchorRect, ev.Edge);
                    break;

                case BookmarkInteractionKind.QuickButtonRightClick:
                    OpenMainWindowRequested?.Invoke();
                    break;

                case BookmarkInteractionKind.QuickOpacityWheel:
                {
                    int cur = _config.Bookmark.DefaultStyle.IdleOpacityPercent;
                    int next = Math.Clamp(cur + ev.WheelDeltaSign * 5, 25, 100);
                    if (next != cur)
                    {
                        _config.Bookmark.DefaultStyle.IdleOpacityPercent = next;
                        _config.Bookmark.DefaultStyle.HoverOpacityPercent = Math.Max(
                            _config.Bookmark.DefaultStyle.HoverOpacityPercent,
                            Math.Max(45, next));
                        _persistConfigCallback();
                        changed = true;
                    }
                    _bookmarkManager.NotifyQuickOpacityFeedback(ev.MonitorHandle, ev.Edge, next);
                    var (wheelFsMon, _) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
                    SyncBookmarksImmediate(wheelFsMon);
                    break;
                }

                case BookmarkInteractionKind.ContextClearUnread:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var cu) && cu != null)
                    {
                        ClearSessionUnreadState(cu);
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.ContextOpenNotificationHistory:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var nh) && nh != null)
                    {
                        ClearSessionUnreadState(nh);
                        changed = true;
                    }
                    OpenNotificationHistoryRequested?.Invoke();
                    break;

                case BookmarkInteractionKind.ContextMoveToLeft:
                case BookmarkInteractionKind.ContextMoveToRight:
                case BookmarkInteractionKind.ContextMoveToTop:
                case BookmarkInteractionKind.ContextMoveToBottom:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var moveSess) && moveSess != null)
                    {
                        DockEdge destEdge = ev.Kind switch
                        {
                            BookmarkInteractionKind.ContextMoveToLeft => DockEdge.Left,
                            BookmarkInteractionKind.ContextMoveToRight => DockEdge.Right,
                            BookmarkInteractionKind.ContextMoveToTop => DockEdge.Top,
                            _ => DockEdge.Bottom
                        };
                        var moveRule = GetRuleForSession(moveSess);
                        double pct = moveRule?.EdgeOffsetPercent ?? 0.35;
                        IntPtr targetMon = moveSess.LastMonitorHandle != IntPtr.Zero
                            ? moveSess.LastMonitorHandle
                            : NativeMethods.MonitorFromWindow(moveSess.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                        MigrateDockedEdge([moveSess.Hwnd], destEdge, targetMon, pct, isMiniDock: false);
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.ContextReorderPrev:
                case BookmarkInteractionKind.ContextReorderNext:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var ordSess) && ordSess != null && ordSess.Edge != DockEdge.None)
                    {
                        var groupSlots = GetOrderedEdgeSessions(ordSess.LastMonitorHandle, ordSess.Edge);
                        int idx = groupSlots.FindIndex(s => s.Hwnd == ordSess.Hwnd);
                        int swapIdx = ev.Kind == BookmarkInteractionKind.ContextReorderPrev ? idx - 1 : idx + 1;
                        if (idx >= 0 && swapIdx >= 0 && swapIdx < groupSlots.Count)
                        {
                            (groupSlots[idx], groupSlots[swapIdx]) = (groupSlots[swapIdx], groupSlots[idx]);
                            for (int i = 0; i < groupSlots.Count; i++)
                            {
                                var r = GetRuleForSession(groupSlots[i]);
                                if (r != null) r.MiniDockSlotOrder = i;
                            }
                            _persistConfigCallback();
                            changed = true;
                        }
                    }
                    break;

                case BookmarkInteractionKind.DragOffsetChanged:
                    if (ev.TargetHwnd != IntPtr.Zero && ev.Edge != DockEdge.None)
                    {
                        MigrateDockedEdge([ev.TargetHwnd], ev.Edge, ev.MonitorHandle, ev.OffsetPercent, isMiniDock: false);
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.MiniDockOffsetChanged:
                    if (ev.Edge != DockEdge.None)
                    {
                        var hwnds = ev.AffectedHwnds ?? [];
                        MigrateDockedEdge(hwnds, ev.Edge, ev.MonitorHandle, ev.OffsetPercent, isMiniDock: true);
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.MiniDockReorder:
                    if (ev.OrderedRuleIds != null)
                    {
                        if (_config.Bookmark.LuminousDisplayMode == LuminousDisplayMode.ExpandedList &&
                            _config.Bookmark.BookmarkAnchorMode == BookmarkAnchorMode.FreeFollow &&
                            _config.Bookmark.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread)
                        {
                            var reorderedRules = ev.OrderedRuleIds
                                .Select(id => _config.Targets.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)))
                                .Where(r => r != null)
                                .Cast<BindTargetRule>()
                                .ToList();
                            var existingOffsets = reorderedRules
                                .Where(r => r.EdgeOffsetPercent.HasValue)
                                .Select(r => r.EdgeOffsetPercent!.Value)
                                .OrderBy(v => v)
                                .ToList();
                            if (existingOffsets.Count == reorderedRules.Count && existingOffsets.Count > 1)
                            {
                                for (int i = 0; i < reorderedRules.Count; i++)
                                {
                                    reorderedRules[i].EdgeOffsetPercent = existingOffsets[i];
                                }
                            }
                        }

                        for (int i = 0; i < ev.OrderedRuleIds.Count; i++)
                        {
                            var r = _config.Targets.FirstOrDefault(t => string.Equals(t.Id, ev.OrderedRuleIds[i], StringComparison.OrdinalIgnoreCase));
                            if (r != null) r.MiniDockSlotOrder = i;
                        }
                        _persistConfigCallback();
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.WheelSwitch:
                    if (_config.Bookmark.EnableEdgeWheelSwitch)
                    {
                        var slots = GetOrderedEdgeSessions(ev.MonitorHandle, ev.Edge);
                        if (slots.Count > 0)
                        {
                            int curIdx = slots.FindIndex(s =>
                                s.SlotState == BookmarkSlotState.Visible ||
                                s.State is DockState.Visible or DockState.SlidingToVisible);
                            int nextIdx = curIdx < 0
                                ? 0
                                : (curIdx + ev.WheelDeltaSign + slots.Count) % slots.Count;
                            if (curIdx >= 0 && curIdx != nextIdx &&
                                slots[curIdx].SlotState == BookmarkSlotState.Visible &&
                                slots[curIdx].InteractionMode != BookmarkSessionMode.PinnedCompare &&
                                IsHwndOwnedBySession(slots[curIdx].Hwnd, slots[curIdx]) &&
                                !NativeMethods.IsZoomed(slots[curIdx].Hwnd))
                            {
                                slots[curIdx].InteractionMode = BookmarkSessionMode.None;
                                StartSlideAnimation(slots[curIdx], GetRuleForSession(slots[curIdx]), toVisible: false);
                            }
                            var next = slots[nextIdx];
                            HandleSlotPrimaryActivate(next, GetRuleForSession(next), now, ref anyAnimating, forceShowIfVisible: true);
                            changed = true;
                        }
                    }
                    break;

                case BookmarkInteractionKind.XButtonPeekDown:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var pd) && pd != null && pd.State == DockState.Hidden)
                    {
                        pd.InteractionMode = BookmarkSessionMode.Peeking;
                        ClearSessionUnreadState(pd);
                        StartSlideAnimation(pd, GetRuleForSession(pd), toVisible: true, activateInput: false);
                        anyAnimating = true;
                        changed = true;
                    }
                    break;

                case BookmarkInteractionKind.XButtonPeekUp:
                    if (TryResolveSession(ev.TargetHwnd, ev.RuleId, out var pu) && pu != null && pu.InteractionMode == BookmarkSessionMode.Peeking)
                    {
                        pu.InteractionMode = BookmarkSessionMode.None;
                        StartSlideAnimation(pu, GetRuleForSession(pu), toVisible: false);
                        anyAnimating = true;
                        changed = true;
                    }
                    break;
            }
        }
        return changed;
    }

    private void MigrateDockedEdge(
        IReadOnlyList<IntPtr> hwnds,
        DockEdge newEdge,
        IntPtr targetMonitor,
        double offsetPercent,
        bool isMiniDock)
    {
        if (newEdge == DockEdge.None) return;

        double clampedPct = Math.Clamp(offsetPercent, 0.0, 1.0);
        bool anchorModeAutoReset = false;
        if (_config.Bookmark.BookmarkAnchorMode != BookmarkAnchorMode.FreeFollow)
        {
            _config.Bookmark.BookmarkAnchorMode = BookmarkAnchorMode.FreeFollow;
            anchorModeAutoReset = true;
        }

        if (targetMonitor == IntPtr.Zero)
        {
            targetMonitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }

        var areas = NativeMethods.GetMonitorAreas(targetMonitor);
        if (areas == null) return;
        var work = areas.Value.WorkArea;
        var mon = areas.Value.MonitorArea;
        if (isMiniDock)
        {
            bool isPrimary = mon.Left <= 0 && mon.Right > 0 && mon.Top <= 0 && mon.Bottom > 0;
            _config.Bookmark.SetMiniDockOffset(work, newEdge, clampedPct, isPrimary);
        }

        // 若目标边已存在其他 MiniDock 托管软件（双侧底座自动合并），将迁入槽位顺延追加至尾部
        int nextMergeOrder = 0;
        if (isMiniDock && hwnds.Count > 0)
        {
            var movingSet = new HashSet<IntPtr>(hwnds);
            foreach (var other in _sessions.Values)
            {
                if (movingSet.Contains(other.Hwnd) || other.Edge != newEdge || other.LastMonitorHandle != targetMonitor)
                    continue;
                var otherRule = GetRuleForSession(other);
                int ord = otherRule?.MiniDockSlotOrder ?? 0;
                if (ord >= nextMergeOrder) nextMergeOrder = ord + 1;
            }
        }

        bool anyEdgeOrMonChanged = false;
        foreach (IntPtr hwnd in hwnds)
        {
            if (!_sessions.TryGetValue(hwnd, out var s))
                continue;

            var rule = GetRuleForSession(s);
            bool edgeOrMonChanged = s.Edge != newEdge || (targetMonitor != IntPtr.Zero && s.LastMonitorHandle != targetMonitor);
            if (edgeOrMonChanged) anyEdgeOrMonChanged = true;

            s.Edge = newEdge;
            s.LastMonitorHandle = targetMonitor;

            if (rule != null)
            {
                rule.LastEdge = newEdge;
                rule.AutoRedock = true;
                if (!isMiniDock)
                {
                    rule.EdgeOffsetPercent = clampedPct;
                }
                else if (edgeOrMonChanged && nextMergeOrder > 0)
                {
                    rule.MiniDockSlotOrder = nextMergeOrder++;
                }
            }

            if (edgeOrMonChanged &&
                s.SlotState is BookmarkSlotState.Hidden or BookmarkSlotState.Visible &&
                IsHwndOwnedBySession(s.Hwnd, s) &&
                !NativeMethods.IsIconic(s.Hwnd) &&
                !NativeMethods.IsZoomed(s.Hwnd) &&
                NativeMethods.GetWindowRect(s.Hwnd, out var curRect))
            {
                int w = s.DockWidth > 0 ? s.DockWidth : curRect.Width;
                int h = s.DockHeight > 0 ? s.DockHeight : curRect.Height;
                bool horiz = newEdge is DockEdge.Top or DockEdge.Bottom;
                int spanLen = horiz ? Math.Max(0, work.Width - w) : Math.Max(0, work.Height - h);
                int anchorLeft = horiz ? work.Left + (int)Math.Round(spanLen * clampedPct) : work.Left;
                int anchorTop = horiz ? work.Top : work.Top + (int)Math.Round(spanLen * clampedPct);
                var anchorRect = new NativeMethods.RECT
                {
                    Left = anchorLeft,
                    Top = anchorTop,
                    Right = anchorLeft + w,
                    Bottom = anchorTop + h
                };

                if (s.State == DockState.Hidden)
                {
                    var (vx, vy, safeW, safeH) = ComputeSafeVisibleRect(targetMonitor, newEdge, rule, work, anchorRect, w, h, alignToBookmark: true, targetHwnd: s.Hwnd);
                    s.DockWidth = safeW;
                    s.DockHeight = safeH;
                    var visRect = new NativeMethods.RECT { Left = vx, Top = vy, Right = vx + safeW, Bottom = vy + safeH };
                    s.LastKnownRect = visRect;
                    s.HasLastKnownRect = true;
                    s.BookmarkAnchorSourceRect = anchorRect;
                    CaptureSessionRestoreRect(s, rule, visRect, targetMonitor);
                    // 屏外保活隐藏窗（保留 WS_VISIBLE）严禁移回桌面可见区，否则会打破隐身并被 OnTick 误判唤醒抢焦点
                    if (!s.IsOffscreenKeepAliveHidden)
                    {
                        NativeMethods.SetWindowPos(
                            s.Hwnd,
                            IntPtr.Zero,
                            vx, vy, 0, 0,
                            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOSENDCHANGING);
                    }
                    RecordDockPlacementIfChanged(rule, newEdge, visRect);
                }
                else if (s.State == DockState.Visible)
                {
                    var (vx, vy, safeW, safeH) = ComputeSafeVisibleRect(targetMonitor, newEdge, rule, work, anchorRect, w, h, alignToBookmark: true, targetHwnd: s.Hwnd);
                    s.DockWidth = safeW;
                    s.DockHeight = safeH;
                    ResizeAndMoveWindowNoActivate(s.Hwnd, vx, vy, safeW, safeH, NativeMethods.HWND_TOPMOST);
                    var visRect = new NativeMethods.RECT { Left = vx, Top = vy, Right = vx + safeW, Bottom = vy + safeH };
                    s.BookmarkAnchorSourceRect = anchorRect;
                    RecordDockPlacementIfChanged(rule, newEdge, visRect);
                }
            }
        }

        _persistConfigCallback();
        if (anyEdgeOrMonChanged || anchorModeAutoReset)
        {
            SyncRuntimeSnapshot();
        }
        StateChanged?.Invoke();
    }

    private bool HandleSlotPrimaryActivate(DockedSession s, BindTargetRule? rule, long now, ref bool anyAnimating, bool forceShowIfVisible = false)
    {
        BreakHideCooldown(s);
        // 物理真实状态自校兜底：仅对非透明隐藏/非屏外保活隐藏的物理可见窗生效，绝不绕过透明还原或误把透明隐藏窗当已展开窗收起
        if (!s.IsTransparentUiaHidden &&
            !s.IsOffscreenKeepAliveHidden &&
            IsHwndOwnedBySession(s.Hwnd, s) &&
            NativeMethods.IsWindowVisible(s.Hwnd) &&
            !NativeMethods.IsIconic(s.Hwnd) &&
            NativeMethods.GetWindowRect(s.Hwnd, out var physRect) &&
            TryGetDockAreas(s.Hwnd, out var physWork, out _))
        {
            int interW = Math.Min(physRect.Right, physWork.Right) - Math.Max(physRect.Left, physWork.Left);
            int interH = Math.Min(physRect.Bottom, physWork.Bottom) - Math.Max(physRect.Top, physWork.Top);
            if (interW >= 20 && interH >= 20)
            {
                s.IsHiddenByEdgeStudio = false;
                s.SlotState = BookmarkSlotState.Visible;
                if (s.State is DockState.Hidden or DockState.SlidingToHidden)
                {
                    s.State = DockState.Visible;
                }

                bool isFg = IsSessionForeground(s);
                bool isConsecutiveSameSlot = !forceShowIfVisible &&
                                             _lastPrimaryActivatedHwnd == s.Hwnd &&
                                             (now - _lastPrimaryActivatedTick) <= 2500;
                if (!forceShowIfVisible && (isFg || isConsecutiveSameSlot))
                {
                    s.InteractionMode = BookmarkSessionMode.None;
                    s.ManualPinHold = false;
                    s.IsUsingTempPlacement = false;
                    s.IsFullscreenOverrideActive = false;
                    _lastPrimaryActivatedHwnd = IntPtr.Zero;
                    StartSlideAnimation(s, rule, toVisible: false);
                    _bookmarkManager.MarkSuppressHoverUntilLeave(s.Hwnd);
                    anyAnimating = true;
                    return true;
                }

                if (!s.IsUsingTempPlacement && s.Edge != DockEdge.None && !NativeMethods.IsZoomed(s.Hwnd))
                {
                    IntPtr monH = NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                    int reserve = GetEffectiveDockReserveThicknessPx(monH, s.Edge, rule);
                    bool overlapsTopDock = s.Edge == DockEdge.Top && reserve > 0 && physRect.Top < physWork.Top + reserve + 6;
                    if (overlapsTopDock)
                    {
                        int w0 = s.DockWidth > 0 ? s.DockWidth : physRect.Width;
                        int h0 = s.DockHeight > 0 ? s.DockHeight : physRect.Height;
                        var (sx, sy, sw, sh) = ComputeSafeVisibleRect(monH, s.Edge, rule, physWork, physRect, w0, h0, alignToBookmark: true, targetHwnd: s.Hwnd);
                        s.DockWidth = sw;
                        s.DockHeight = sh;
                        ResizeAndMoveWindowNoActivate(s.Hwnd, sx, sy, sw, sh, NativeMethods.HWND_TOPMOST);
                    }
                }

                s.State = s.Edge != DockEdge.None ? DockState.Visible : DockState.Unmanaged;
                s.InteractionMode = BookmarkSessionMode.ActiveLocked;
                s.ActiveLockedSinceTick = now;
                s.ManualPinHold = true;
                ClearSessionUnreadState(s);
                bool keepTop = _pinnedWindows.Contains(s.Hwnd) || !NativeMethods.IsZoomed(s.Hwnd);
                BringWindowToFrontReliably(s.Hwnd, activateInput: true, keepTopMost: keepTop);
                _lastPrimaryActivatedHwnd = s.Hwnd;
                _lastPrimaryActivatedTick = now;
                return true;
            }
        }

        switch (s.SlotState)
        {
            case BookmarkSlotState.Hidden:
                ActivateSessionToLocked(s, rule, now);
                _lastPrimaryActivatedHwnd = s.Hwnd;
                _lastPrimaryActivatedTick = now;
                anyAnimating = true;
                return true;

            case BookmarkSlotState.Visible:
                if (!IsHwndOwnedBySession(s.Hwnd, s))
                {
                    return ActivateTrayResidentSession(s, rule, now);
                }

                ActivateSessionToLocked(s, rule, now);
                _lastPrimaryActivatedHwnd = s.Hwnd;
                _lastPrimaryActivatedTick = now;
                return true;

            case BookmarkSlotState.Minimized:
                if (!IsHwndOwnedBySession(s.Hwnd, s))
                {
                    return ActivateTrayResidentSession(s, rule, now);
                }

                RestoreTransparentUiaHide(s);
                s.IsOffscreenKeepAliveHidden = false;
                s.NeedsRelocateAfterMinimize = false;
                s.IsHiddenByEdgeStudio = false;
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_RESTORE);
                bool wasZoomed = NativeMethods.IsZoomed(s.Hwnd);
                if (!wasZoomed && NativeMethods.GetWindowRect(s.Hwnd, out var minRect))
                {
                    IntPtr monH = (IsOffscreenKeepAliveWindowOutsideDesktop(minRect) && s.LastMonitorHandle != IntPtr.Zero)
                        ? s.LastMonitorHandle
                        : NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                    var areas = NativeMethods.GetMonitorAreas(monH);
                    if (areas != null)
                    {
                        int baseW = s.DockWidth > 0 ? s.DockWidth : minRect.Width;
                        int baseH = s.DockHeight > 0 ? s.DockHeight : minRect.Height;
                        var (w, h, allowResize) = ResolveDesiredSize(s.Hwnd, rule, areas.Value.WorkArea, baseW, baseH);
                        var (sx, sy, sw, sh) = ComputeSafeVisibleRect(monH, s.Edge, rule, areas.Value.WorkArea, minRect, w, h, alignToBookmark: true, targetHwnd: s.Hwnd);
                        if (allowResize && (sw != minRect.Width || sh != minRect.Height))
                            ResizeAndMoveWindowNoActivate(s.Hwnd, sx, sy, sw, sh, NativeMethods.HWND_TOPMOST);
                        else
                            MoveWindowNoActivate(s.Hwnd, sx, sy, NativeMethods.HWND_TOPMOST);
                        s.DockWidth = sw;
                        s.DockHeight = sh;
                    }
                }
                s.State = DockState.Visible;
                s.SlotState = BookmarkSlotState.Visible;
                s.InteractionMode = BookmarkSessionMode.ActiveLocked;
                s.ActiveLockedSinceTick = now;
                s.ManualPinHold = true;
                ClearSessionUnreadState(s);
                BringWindowToFrontReliably(s.Hwnd, activateInput: true, keepTopMost: _pinnedWindows.Contains(s.Hwnd) || !wasZoomed);
                _lastPrimaryActivatedHwnd = s.Hwnd;
                _lastPrimaryActivatedTick = now;
                return true;

            case BookmarkSlotState.TrayResident:
                bool activated = ActivateTrayResidentSession(s, rule, now);
                _lastPrimaryActivatedHwnd = s.Hwnd;
                _lastPrimaryActivatedTick = now;
                return activated;

            default:
                return false;
        }
    }

    private bool ActivateTrayResidentSession(DockedSession s, BindTargetRule? rule, long now)
    {
        MarkPendingBookmarkLaunch(rule, s.ProcessName, now);

        // 第一级：原窗口句柄仍有效（仅被 SW_HIDE）
        if (IsHwndOwnedBySession(s.Hwnd, s))
        {
            RestoreTransparentUiaHide(s);
            s.IsOffscreenKeepAliveHidden = false;
            s.NeedsRelocateAfterMinimize = false;
            s.IsHiddenByEdgeStudio = false;
            EnsureDwmTransitionsDisabled(s);
            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOW);
            if (NativeMethods.IsIconic(s.Hwnd))
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_RESTORE);
            }
            bool isSplash = IsSplashOrNonResizableWindow(s.Hwnd, rule);
            if (s.Edge != DockEdge.None && !NativeMethods.IsZoomed(s.Hwnd) &&
                NativeMethods.GetWindowRect(s.Hwnd, out var curRect) &&
                TryGetDockAreas(s.Hwnd, out var work, out _))
            {
                ApplyLaunchAnchorPosition(s, rule, isSplash, now);
                if (NativeMethods.GetWindowRect(s.Hwnd, out var anchoredRect))
                {
                    s.LastKnownRect = anchoredRect;
                    s.HasLastKnownRect = true;
                    CaptureSessionRestoreRect(s, rule, anchoredRect);
                }
            }
            s.State = DockState.Visible;
            s.SlotState = BookmarkSlotState.Visible;
            s.InteractionMode = BookmarkSessionMode.ActiveLocked;
            s.ActiveLockedSinceTick = now;
            s.ManualPinHold = true;
            ClearSessionUnreadState(s);
            s.TrayResidentFallbackCheckTick = 0;
            s.TrayFallbackTriggered = false;
            StartLaunchAnchoring(s, keepVisible: true, isSplash: isSplash, now: now);
            BringWindowToFrontReliably(s.Hwnd, activateInput: true, keepTopMost: _pinnedWindows.Contains(s.Hwnd) || !NativeMethods.IsZoomed(s.Hwnd));
            SyncRuntimeSnapshot();
            return true;
        }

        // 第二级（A）：枚举同 PID / 同进程已存在的隐藏顶层窗
        IntPtr hiddenWin = TryFindHiddenTopLevelWindowForSession(s, rule);
        if (hiddenWin != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(hiddenWin, out uint newPid);
            string? exe = newPid != 0 ? NativeMethods.GetProcessFullPath(newPid) : null;
            RebindSessionHwnd(s.Hwnd, s, hiddenWin, newPid != 0 ? newPid : s.Pid, exe);
            s.IsHiddenByEdgeStudio = false;
            EnsureDwmTransitionsDisabled(s);
            NativeMethods.ShowWindow(hiddenWin, NativeMethods.SW_SHOW);
            if (NativeMethods.IsIconic(hiddenWin))
            {
                NativeMethods.ShowWindow(hiddenWin, NativeMethods.SW_RESTORE);
            }
            bool isSplash = IsSplashOrNonResizableWindow(hiddenWin, rule);
            if (s.Edge != DockEdge.None && !NativeMethods.IsZoomed(hiddenWin) &&
                NativeMethods.GetWindowRect(hiddenWin, out var curRect) &&
                TryGetDockAreas(hiddenWin, out var work, out _))
            {
                ApplyLaunchAnchorPosition(s, rule, isSplash, now);
                if (NativeMethods.GetWindowRect(hiddenWin, out var anchoredRect))
                {
                    s.LastKnownRect = anchoredRect;
                    s.HasLastKnownRect = true;
                    CaptureSessionRestoreRect(s, rule, anchoredRect);
                }
            }
            s.State = DockState.Visible;
            s.SlotState = BookmarkSlotState.Visible;
            s.InteractionMode = BookmarkSessionMode.ActiveLocked;
            s.ActiveLockedSinceTick = now;
            s.ManualPinHold = true;
            ClearSessionUnreadState(s);
            s.TrayResidentFallbackCheckTick = 0;
            s.TrayFallbackTriggered = false;
            StartLaunchAnchoring(s, keepVisible: true, isSplash: isSplash, now: now);
            BringWindowToFrontReliably(hiddenWin, activateInput: true, keepTopMost: _pinnedWindows.Contains(hiddenWin) || !NativeMethods.IsZoomed(hiddenWin));
            SyncRuntimeSnapshot();
            return true;
        }

        // 第二级（B）：原窗口已销毁，调用目标软件单实例拉起主窗，并开启 500ms 第三级托盘还原兜底
        string? exePath = !string.IsNullOrWhiteSpace(s.CachedExePath)
            ? s.CachedExePath
            : (!string.IsNullOrWhiteSpace(rule?.ExePath)
                ? rule.ExePath
                : (s.Pid != 0 ? NativeMethods.GetProcessFullPath(s.Pid) : null));
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            s.CachedExePath = exePath;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
            }
            s.TrayResidentFallbackCheckTick = now + 500;
            s.TrayFallbackTriggered = false;
            return true;
        }

        // 第三级：无有效句柄与可执行路径，直接恢复该进程托盘图标
        s.TrayFallbackTriggered = true;
        s.TrayResidentFallbackCheckTick = 0;
        RestoreProcessTrayRequested?.Invoke(s.Pid, s.ProcessName, false);
        return true;
    }

    private static bool IsAuxiliaryOrMessageWindowClass(string cls) =>
        string.Equals(cls, "IME", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "GDI+ Hook Window Class", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "OleMainThreadWndClass", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "CicMarshalWndClass", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "Chrome_WidgetWin_0", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "Chrome_SystemMessageWindow", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(cls, "Intermediate D3D Window", StringComparison.OrdinalIgnoreCase) ||
        cls.Contains("TrayIconMessageWindow", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 纯后台消息宿主窗判定（不包含 Qt 交互弹窗/浮层）：用于随动置顶过滤与前景事件过滤。
    /// </summary>
    private static bool IsPureMessageHostWindow(string cls, string title)
    {
        if (IsAuxiliaryOrMessageWindowClass(cls))
            return true;

        if (!string.IsNullOrEmpty(cls) &&
            (cls.Contains("WxTrayIconMessageWindow", StringComparison.OrdinalIgnoreCase) ||
             cls.Contains("MessageWindow", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(title) &&
            (title.Contains("WxTrayIconMessageWindow", StringComparison.OrdinalIgnoreCase) ||
             title.Contains("TrayIconMessageWindow", StringComparison.OrdinalIgnoreCase) ||
             title.EndsWith("MessageWindow", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 防分身非主窗拦截判定（仅用于书签抓取/重绑/清理）：在纯消息宿主窗基础上额外拦截 Qt 非主窗浮层，避免误抓成新书签会话。
    /// </summary>
    private static bool IsKnownMessageHostWindow(string cls, string title)
    {
        if (IsPureMessageHostWindow(cls, title))
            return true;

        if (!string.IsNullOrEmpty(cls) &&
            cls.StartsWith("Qt", StringComparison.OrdinalIgnoreCase) &&
            (cls.EndsWith("QWindowToolSaveBits", StringComparison.OrdinalIgnoreCase) ||
             cls.EndsWith("QWindowToolDropShadowSaveBits", StringComparison.OrdinalIgnoreCase) ||
             cls.EndsWith("QWindowPopupSaveBits", StringComparison.OrdinalIgnoreCase) ||
             cls.EndsWith("QWindowPopupDropShadowSaveBits", StringComparison.OrdinalIgnoreCase)) &&
            !string.Equals(title, "微信", StringComparison.Ordinal) &&
            !string.Equals(title, "WeChat", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private bool ShouldSkipDuplicateRuleSession(BindTargetRule rule, uint pid, IntPtr candidateHwnd)
    {
        if (string.IsNullOrWhiteSpace(rule.Id))
            return false;

        string cleanProc = BindTargetRule.CleanProcessName(rule.ProcessName);
        bool singleTrayMessenger =
            cleanProc.Equals("Weixin", StringComparison.OrdinalIgnoreCase) ||
            cleanProc.Equals("WeChat", StringComparison.OrdinalIgnoreCase) ||
            cleanProc.Equals("QQ", StringComparison.OrdinalIgnoreCase);

        int candidateStyle = candidateHwnd != IntPtr.Zero ? NativeMethods.GetWindowLong(candidateHwnd, NativeMethods.GWL_STYLE) : 0;
        bool lacksMainMinimizeBox = (candidateStyle & NativeMethods.WS_MINIMIZEBOX) == 0;

        foreach (var s in _sessions.Values)
        {
            if (!string.Equals(s.RuleId, rule.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!s.HasValidHwnd || s.Hwnd == candidateHwnd || s.Hwnd.ToInt64() <= 0)
                continue;
            if (!IsHwndOwnedBySession(s.Hwnd, s))
                continue;

            bool samePidDockedOrHidden = pid != 0 && s.Pid == pid && (s.Edge != DockEdge.None || s.IsHiddenByEdgeStudio);
            if (singleTrayMessenger || lacksMainMinimizeBox || samePidDockedOrHidden)
                return true;
        }

        return false;
    }

    private bool PurgeMessageHostSessions()
    {
        bool removedAny = false;
        foreach (var kv in _sessions.ToList())
        {
            var s = kv.Value;
            if (!s.HasValidHwnd || kv.Key.ToInt64() <= 0 || !IsHwndOwnedBySession(kv.Key, s))
                continue;

            string cls = NativeMethods.GetWindowClass(kv.Key);
            string title = NativeMethods.GetWindowTitle(kv.Key);
            if (!IsKnownMessageHostWindow(cls, title))
                continue;

            RestoreTransparentUiaHide(s);
            RestoreDwmTransitionsIfNeeded(s);
            if (s.IsTaskbarTabHidden)
            {
                NativeMethods.SetTaskbarIconVisible(kv.Key, true);
                s.IsTaskbarTabHidden = false;
            }
            s.IsHiddenByEdgeStudio = false;
            s.IsOffscreenKeepAliveHidden = false;
            _sessions.Remove(kv.Key);
            removedAny = true;
        }
        return removedAny;
    }

    internal static bool IsExternalDesktopLyricsWindow(string className) =>
        !string.IsNullOrWhiteSpace(className) &&
        (className.Contains("DesktopLyrics", StringComparison.OrdinalIgnoreCase) ||
         className.Contains("OrpheusDesktopLyrics", StringComparison.OrdinalIgnoreCase) ||
         className.Contains("QQMusicLyric", StringComparison.OrdinalIgnoreCase) ||
         className.Contains("KugouLyric", StringComparison.OrdinalIgnoreCase) ||
         className.Contains("KwLyric", StringComparison.OrdinalIgnoreCase));

    private IntPtr TryFindHiddenTopLevelWindowForSession(DockedSession s, BindTargetRule? rule)
    {
        var pids = new HashSet<uint>();
        if (s.Pid != 0) pids.Add(s.Pid);
        return TryFindHiddenTopLevelWindowCore(pids, s.ProcessName, rule, out _, ignoreWindowFilters: false);
    }

    private IntPtr TryFindHiddenTopLevelWindowForPids(HashSet<uint> pids, BindTargetRule rule, out uint ownerPid, bool ignoreWindowFilters = false) =>
        TryFindHiddenTopLevelWindowCore(pids, rule.ProcessName, rule, out ownerPid, ignoreWindowFilters);

    private IntPtr TryFindHiddenTopLevelWindowCore(
        HashSet<uint> pids,
        string processName,
        BindTargetRule? rule,
        out uint ownerPid,
        bool ignoreWindowFilters = false)
    {
        IntPtr bestHwnd = IntPtr.Zero;
        uint bestPid = 0;
        long bestArea = 0;
        uint selfPid = (uint)Environment.ProcessId;
        string cleanProc = BindTargetRule.CleanProcessName(processName);

        NativeMethods.EnumWindows((h, _) =>
        {
            if (_sessions.ContainsKey(h)) return true;
            if (NativeMethods.GetWindow(h, NativeMethods.GW_OWNER) != IntPtr.Zero) return true;

            int ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
            if ((ex & (NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
                return true;

            int style = NativeMethods.GetWindowLong(h, NativeMethods.GWL_STYLE);
            const int TopChromeMask = NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME |
                                      NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX | NativeMethods.WS_SYSMENU;
            if ((style & TopChromeMask) == 0)
                return true;

            string cls = NativeMethods.GetWindowClass(h);
            string title = NativeMethods.GetWindowTitle(h);
            if (NativeMethods.IsSystemIgnoredClass(cls) ||
                IsKnownMessageHostWindow(cls, title) ||
                IsExternalDesktopLyricsWindow(cls))
                return true;

            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (pid == 0 || pid == selfPid) return true;
            string? proc = GetProcessExeNameCached(pid);
            bool pidMatched = pids.Count > 0 && pids.Contains(pid);
            bool nameMatched = !string.IsNullOrEmpty(proc) && !string.IsNullOrEmpty(cleanProc) &&
                               string.Equals(proc, cleanProc, StringComparison.OrdinalIgnoreCase);
            if (!pidMatched && !nameMatched)
                return true;

            if (!NativeMethods.GetWindowRect(h, out var r) || r.Width < 160 || r.Height < 120)
                return true;

            if (!ignoreWindowFilters)
            {
                if (string.IsNullOrWhiteSpace(title))
                    return true;
                if (rule != null && !rule.MatchesWindow(proc ?? cleanProc, cls, title, r.Width))
                    return true;
            }
            else if (!string.IsNullOrEmpty(title) &&
                     (title.Contains("TrayIcon", StringComparison.OrdinalIgnoreCase) ||
                      title.Contains("MessageWindow", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            long area = (long)r.Width * r.Height;
            if (area > bestArea)
            {
                bestArea = area;
                bestHwnd = h;
                bestPid = pid;
            }
            return true;
        }, IntPtr.Zero);

        ownerPid = bestPid;
        return bestHwnd;
    }

    private void ActivateSessionToLocked(DockedSession s, BindTargetRule? rule, long now)
    {
        BreakHideCooldown(s);
        s.InteractionMode = BookmarkSessionMode.ActiveLocked;
        s.ActiveLockedSinceTick = now;
        s.ManualPinHold = true;
        s.ManualHideSuppressUntilClear = false;
        s.MouseOutsideSinceTick = 0;
        ClearSessionUnreadState(s);
        if (s.IsHiddenByEdgeStudio || s.State is DockState.Hidden or DockState.SlidingToHidden)
        {
            StartSlideAnimation(s, rule, toVisible: true, activateInput: true);
            return;
        }
        bool keepTop = _pinnedWindows.Contains(s.Hwnd) || !s.WasMaximizedBeforeHide;
        BringWindowToFrontReliably(s.Hwnd, activateInput: true, keepTopMost: keepTop);
        RequestImmediateAuxiliaryPopupMaintenance();
    }

    private List<DockedSession> GetOrderedEdgeSessions(IntPtr monitorHandle, DockEdge edge, bool includeFullscreenHidden = false)
    {
        return _sessions.Values
            .Where(s => (includeFullscreenHidden || !s.IsHiddenForFullscreen) && s.Edge == edge &&
                        (s.State != DockState.Unmanaged || s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident) &&
                        (monitorHandle == IntPtr.Zero || s.LastMonitorHandle == monitorHandle))
            .OrderBy(s => GetRuleForSession(s)?.MiniDockSlotOrder ?? int.MaxValue)
            .ThenBy(s =>
            {
                var r = GetRuleForSession(s);
                int idx = r != null ? _config.Targets.IndexOf(r) : int.MaxValue;
                return idx < 0 ? int.MaxValue : idx;
            })
            .ThenBy(s => s.Hwnd.ToInt64())
            .ToList();
    }

    public void HandleSlotHotkeyHoldPeek(int slotIndex, bool allowInFullscreen = false)
    {
        if (IsPaused) return;
        if (allowInFullscreen ? !_config.Bookmark.EnableFullscreenSlotHotkeys : !_config.Bookmark.EnableSlotHotkeys)
            return;

        bool inFullscreen = _config.BlockOnFullscreen && GetActiveFullscreenMonitor().Monitor != IntPtr.Zero;
        if (inFullscreen && !allowInFullscreen)
            return;

        var slots = ResolveActiveSlotSessions(includeFullscreenHidden: inFullscreen && allowInFullscreen);
        if (slotIndex < 0 || slotIndex >= slots.Count) return;

        var s = slots[slotIndex];
        var rule = GetRuleForSession(s);

        if (inFullscreen && allowInFullscreen)
        {
            if (s.IsHiddenForFullscreen || s.State == DockState.Hidden)
            {
                s.IsHiddenForFullscreen = false;
                s.IsUsingTempPlacement = false;
                s.IsFullscreenOverrideActive = true;
                s.InteractionMode = BookmarkSessionMode.Peeking;
                ClearSessionUnreadState(s);
                StartSlideAnimation(s, rule, toVisible: true, activateInput: false);
                StateChanged?.Invoke();
            }
            return;
        }

        if (s.State == DockState.Hidden)
        {
            s.InteractionMode = BookmarkSessionMode.Peeking;
            ClearSessionUnreadState(s);
            StartSlideAnimation(s, rule, toVisible: true, activateInput: false);
            StateChanged?.Invoke();
        }
    }

    public void HandleSlotHotkeyReleased(int slotIndex, bool wasHold, bool allowInFullscreen = false)
    {
        if (IsPaused) return;
        if (allowInFullscreen ? !_config.Bookmark.EnableFullscreenSlotHotkeys : !_config.Bookmark.EnableSlotHotkeys)
            return;

        bool inFullscreen = _config.BlockOnFullscreen && GetActiveFullscreenMonitor().Monitor != IntPtr.Zero;
        if (inFullscreen && !allowInFullscreen)
            return;

        var slots = ResolveActiveSlotSessions(includeFullscreenHidden: inFullscreen && allowInFullscreen);
        if (slotIndex < 0 || slotIndex >= slots.Count) return;

        var s = slots[slotIndex];
        var rule = GetRuleForSession(s);
        long now = Environment.TickCount64;

        if (inFullscreen && allowInFullscreen)
        {
            if (wasHold)
            {
                if (s.InteractionMode == BookmarkSessionMode.Peeking || s.IsFullscreenOverrideActive)
                {
                    s.InteractionMode = BookmarkSessionMode.None;
                    s.ManualPinHold = false;
                    s.IsFullscreenOverrideActive = false;
                    HideSessionForFullscreen(s, rule);
                    StateChanged?.Invoke();
                }
                return;
            }

            if (s.IsFullscreenOverrideActive && s.State is DockState.Visible or DockState.SlidingToVisible)
            {
                s.IsFullscreenOverrideActive = false;
                s.InteractionMode = BookmarkSessionMode.None;
                s.ManualPinHold = false;
                HideSessionForFullscreen(s, rule);
                StateChanged?.Invoke();
                return;
            }

            foreach (var other in _sessions.Values)
            {
                if (other != s && other.IsFullscreenOverrideActive)
                {
                    other.IsFullscreenOverrideActive = false;
                    other.InteractionMode = BookmarkSessionMode.None;
                    other.ManualPinHold = false;
                    HideSessionForFullscreen(other, GetRuleForSession(other));
                }
            }

            s.IsHiddenForFullscreen = false;
            s.IsUsingTempPlacement = false;
            s.IsFullscreenOverrideActive = true;
            bool fsAnim = false;
            if (s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
            {
                HandleSlotPrimaryActivate(s, rule, now, ref fsAnim, forceShowIfVisible: true);
                s.IsFullscreenOverrideActive = true;
            }
            else
            {
                ActivateSessionToLocked(s, rule, now);
            }
            StateChanged?.Invoke();
            return;
        }

        if (wasHold)
        {
            if (s.InteractionMode == BookmarkSessionMode.Peeking)
            {
                s.InteractionMode = BookmarkSessionMode.None;
                StartSlideAnimation(s, rule, toVisible: false);
                StateChanged?.Invoke();
            }
            return;
        }

        bool dummyAnim = false;
        if (HandleSlotPrimaryActivate(s, rule, now, ref dummyAnim))
        {
            StateChanged?.Invoke();
        }
    }

    private List<DockedSession> ResolveActiveSlotSessions(bool includeFullscreenHidden = false)
    {
        var active = _sessions.Values
            .Where(s => (includeFullscreenHidden || !s.IsHiddenForFullscreen) && s.Edge != DockEdge.None &&
                        (s.State != DockState.Unmanaged || s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident))
            .ToList();
        if (active.Count == 0) return [];

        var dominantGroup = active
            .GroupBy(s => (s.LastMonitorHandle, s.Edge))
            .OrderByDescending(g => g.Count())
            .First();

        return GetOrderedEdgeSessions(dominantGroup.Key.LastMonitorHandle, dominantGroup.Key.Edge, includeFullscreenHidden);
    }

    private BindTargetRule? FindMatchingRule(string procName, string cls, string title, int width)
    {
        foreach (var rule in _config.Targets)
        {
            if (rule.MatchesWindow(procName, cls, title, width))
                return rule;
        }
        return null;
    }

    private bool HasActiveVisibleSiblingSession(uint pid, string ruleId, IntPtr excludeHwnd)
    {
        foreach (var s in _sessions.Values)
        {
            if (s.Hwnd == excludeHwnd || s.Edge == DockEdge.None || s.SlotState != BookmarkSlotState.Visible)
                continue;
            if (s.State is not (DockState.Visible or DockState.SlidingToVisible))
                continue;
            if (!IsHwndOwnedBySession(s.Hwnd, s))
                continue;

            bool samePid = pid != 0 && s.Pid == pid;
            bool sameRule = !string.IsNullOrEmpty(ruleId) &&
                            string.Equals(s.RuleId, ruleId, StringComparison.OrdinalIgnoreCase);
            if (samePid || sameRule)
                return true;
        }
        return false;
    }

    private void ScanMatchingWindows()
    {
        if (_config.Targets.All(t => !t.Enabled))
            return;

        uint selfPid = (uint)Environment.ProcessId;
        bool purgedAny = PurgeMessageHostSessions();
        bool addedAny = purgedAny;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (_sessions.ContainsKey(hWnd))
                return true;

            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                return true;

            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0 || (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                return true;

            string cls = NativeMethods.GetWindowClass(hWnd);
            if (NativeMethods.IsSystemIgnoredClass(cls) || IsExternalDesktopLyricsWindow(cls))
                return true;

            if (!NativeMethods.GetWindowRect(hWnd, out var r) || r.Width < 100 || r.Height < 80)
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            if (NativeMethods.IsTargetWindowElevatedBlocked(hWnd))
                return true;

            string? procName = GetProcessExeNameCached(pid);
            if (string.IsNullOrWhiteSpace(procName))
                return true;

            string title = NativeMethods.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title) || IsKnownMessageHostWindow(cls, title))
                return true;

            var matched = FindMatchingRule(procName, cls, title, r.Width);
            if (matched != null)
            {
                string? exePath = NativeMethods.GetProcessFullPath(pid);
                if (!string.IsNullOrWhiteSpace(exePath) && !string.Equals(matched.ExePath, exePath, StringComparison.OrdinalIgnoreCase))
                {
                    matched.ExePath = exePath;
                    _persistConfigCallback();
                }
                var rebind = TryFindRebindCandidate(matched, procName, exePath);

                if (rebind is { } cand)
                {
                    var oldSession = cand.Session;
                    long scanNow = Environment.TickCount64;
                    bool keepAnchor = oldSession.LaunchAnchoringUntil > scanNow ||
                                      HasPendingBookmarkLaunch(matched, procName, scanNow);
                    RebindSessionHwnd(cand.Key, oldSession, hWnd, pid, exePath, procName);
                    oldSession.RuleId = matched.Id;
                    oldSession.DisplayName = matched.DisplayName;
                    oldSession.IsHiddenByEdgeStudio = false;
                    oldSession.SlotState = BookmarkSlotState.Visible;
                    oldSession.State = oldSession.Edge != DockEdge.None ? DockState.Visible : DockState.Unmanaged;
                    oldSession.TrayResidentFallbackCheckTick = 0;
                    oldSession.TrayFallbackTriggered = false;
                    oldSession.LastKnownRect = r;
                    oldSession.HasLastKnownRect = true;
                    EnsureDwmTransitionsDisabled(oldSession);

                    if (oldSession.Edge != DockEdge.None && !NativeMethods.IsZoomed(hWnd) &&
                        TryGetDockAreas(hWnd, out var rebindWork, out NativeMethods.RECT _rebindMon))
                    {
                        bool isSplash = IsSplashOrNonResizableWindow(hWnd, matched);
                        if (keepAnchor)
                        {
                            ApplyLaunchAnchorPosition(oldSession, matched, isSplash, scanNow);
                            StartLaunchAnchoring(oldSession, keepVisible: true, isSplash: isSplash, now: scanNow);
                        }
                        else
                        {
                            IntPtr monH = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                            int reserve = GetEffectiveDockReserveThicknessPx(monH, oldSession.Edge, matched);
                            if (oldSession.Edge == DockEdge.Top && reserve > 0 && r.Top < rebindWork.Top + reserve + 6)
                            {
                                int w0 = oldSession.DockWidth > 0 ? oldSession.DockWidth : r.Width;
                                int h0 = oldSession.DockHeight > 0 ? oldSession.DockHeight : r.Height;
                                var (sx, sy, sw, sh) = ComputeSafeVisibleRect(monH, oldSession.Edge, matched, rebindWork, r, w0, h0);
                                oldSession.DockWidth = sw;
                                oldSession.DockHeight = sh;
                                ResizeAndMoveWindowNoActivate(hWnd, sx, sy, sw, sh, NativeMethods.HWND_TOPMOST);
                            }
                        }
                    }

                    addedAny = true;
                }
                else if (!ShouldSkipDuplicateRuleSession(matched, pid, hWnd))
                {
                    _sessions[hWnd] = new DockedSession
                    {
                        Hwnd = hWnd,
                        Pid = pid,
                        ProcessName = procName,
                        RuleId = matched.Id,
                        DisplayName = matched.DisplayName,
                        CachedExePath = exePath ?? "",
                        LastKnownRect = r,
                        HasLastKnownRect = true,
                        InitialSpawnRect = r,
                        DeferAutoDockWhileSiblingVisible = HasActiveVisibleSiblingSession(pid, matched.Id, hWnd)
                    };
                    addedAny = true;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (purgedAny)
        {
            SyncRuntimeSnapshot();
        }
        if (addedAny)
        {
            StateChanged?.Invoke();
        }
    }

    private static bool IsHelperOrCrashProcess(string cleanName) =>
        cleanName.Contains("Crashpad", StringComparison.OrdinalIgnoreCase) ||
        cleanName.Contains("Updater", StringComparison.OrdinalIgnoreCase) ||
        cleanName.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
        cleanName.Contains("Installer", StringComparison.OrdinalIgnoreCase) ||
        cleanName.Contains("Setup", StringComparison.OrdinalIgnoreCase) ||
        cleanName.Contains("WerFault", StringComparison.OrdinalIgnoreCase) ||
        cleanName.Contains("ErrorReporter", StringComparison.OrdinalIgnoreCase);

    private static string? TryResolveCompanionTargetExe(string cleanTargetProc, string? companionExePath)
    {
        if (string.IsNullOrWhiteSpace(cleanTargetProc) || string.IsNullOrWhiteSpace(companionExePath))
            return null;
        try
        {
            string? dir = Path.GetDirectoryName(companionExePath);
            if (string.IsNullOrWhiteSpace(dir)) return null;
            string exeName = cleanTargetProc + ".exe";

            string sameDir = Path.Combine(dir, exeName);
            if (File.Exists(sameDir)) return sameDir;

            string? parentDir = Path.GetDirectoryName(dir);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                string parentCandidate = Path.Combine(parentDir, exeName);
                if (File.Exists(parentCandidate)) return parentCandidate;
            }
        }
        catch
        {
        }
        return null;
    }

    private bool DiscoverSilentPendingProcesses(long now, bool force = false)
    {
        if (!force && _lastProcessDiscoveryTick != long.MinValue && now - _lastProcessDiscoveryTick < 3000)
            return false;
        _lastProcessDiscoveryTick = now;

        // 短路优化：仅当存在已启用、已配置停靠边且当前会话中无同 RuleId 会话的规则时才扫描进程
        var pendingRules = new List<BindTargetRule>();
        foreach (var rule in _config.Targets)
        {
            if (!rule.Enabled || rule.LastEdge == DockEdge.None || string.IsNullOrWhiteSpace(rule.ProcessName))
                continue;
            string cleanProc = BindTargetRule.CleanProcessName(rule.ProcessName);
            if (string.IsNullOrEmpty(cleanProc) || string.Equals(cleanProc, "explorer", StringComparison.OrdinalIgnoreCase))
                continue;
            if (_sessions.Values.Any(s => string.Equals(s.RuleId, rule.Id, StringComparison.OrdinalIgnoreCase)))
                continue;
            pendingRules.Add(rule);
        }

        if (pendingRules.Count == 0)
            return false;

        var rulesByProc = new Dictionary<string, List<BindTargetRule>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in pendingRules)
        {
            string key = BindTargetRule.CleanProcessName(r.ProcessName);
            if (!rulesByProc.TryGetValue(key, out var list))
            {
                list = new List<BindTargetRule>();
                rulesByProc[key] = list;
            }
            list.Add(r);
        }

        var matchedPidsByRule = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        var exePathByPid = new Dictionary<uint, string>();
        var runningSnapshot = new List<(uint Pid, string CleanName, string? ExePath)>();
        int selfPid = Environment.ProcessId;

        var procs = System.Diagnostics.Process.GetProcesses();
        try
        {
            foreach (var p in procs)
            {
                try
                {
                    int pidInt = p.Id;
                    if (pidInt <= 4 || pidInt == selfPid)
                        continue;

                    uint pid = (uint)pidInt;
                    string cleanName = BindTargetRule.CleanProcessName(p.ProcessName);
                    string? exe = NativeMethods.GetProcessFullPath(pid);
                    if (string.IsNullOrEmpty(cleanName) && !string.IsNullOrWhiteSpace(exe))
                        cleanName = BindTargetRule.CleanProcessName(exe);
                    if (string.IsNullOrEmpty(cleanName))
                        continue;

                    if (!string.IsNullOrWhiteSpace(exe))
                        exePathByPid[pid] = exe;

                    runningSnapshot.Add((pid, cleanName, exe));

                    if (!rulesByProc.TryGetValue(cleanName, out var matchedList))
                        continue;

                    // 仅在能够明确确认目标进程已提权时跳过；路径不可读时严禁丢弃，仍按 ProcessName 匹配
                    if (!string.IsNullOrWhiteSpace(exe) && WindowRestoreHelper.IsProcessElevatedOrInaccessible(pid))
                        continue;

                    foreach (var r in matchedList)
                    {
                        if (!matchedPidsByRule.TryGetValue(r.Id, out var set))
                        {
                            set = new HashSet<uint>();
                            matchedPidsByRule[r.Id] = set;
                        }
                        set.Add(pid);
                    }
                }
                catch
                {
                }
            }
        }
        finally
        {
            foreach (var p in procs)
            {
                try { p.Dispose(); }
                catch { }
            }
        }

        // Pass 2：对未在 Pass 1 命中的规则，扫描伴生静默启动器（如 GeminiAppLauncher.exe -> Gemini.exe）
        var companionByRule = new Dictionary<string, (uint Pid, string CompanionName, string TargetExePath)>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in pendingRules)
        {
            if (matchedPidsByRule.ContainsKey(rule.Id))
                continue;

            string ruleClean = BindTargetRule.CleanProcessName(rule.ProcessName);
            if (ruleClean.Length < 3)
                continue;

            foreach (var item in runningSnapshot)
            {
                if (IsHelperOrCrashProcess(item.CleanName))
                    continue;

                bool prefixMatch = item.CleanName.StartsWith(ruleClean, StringComparison.OrdinalIgnoreCase);
                bool containsMatch = item.CleanName.Contains(ruleClean, StringComparison.OrdinalIgnoreCase);
                if (!prefixMatch && !containsMatch)
                    continue;

                string? resolvedTargetExe = TryResolveCompanionTargetExe(ruleClean, item.ExePath);
                if (string.IsNullOrWhiteSpace(resolvedTargetExe))
                    continue;

                if (!prefixMatch && !string.IsNullOrWhiteSpace(rule.ExePath))
                {
                    string? ruleRoot = Path.GetDirectoryName(Path.GetDirectoryName(rule.ExePath) ?? "");
                    string? itemRoot = Path.GetDirectoryName(Path.GetDirectoryName(item.ExePath) ?? "");
                    if (string.IsNullOrWhiteSpace(ruleRoot) || !string.Equals(ruleRoot, itemRoot, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                companionByRule[rule.Id] = (item.Pid, item.CleanName, resolvedTargetExe);
                break;
            }
        }

        if (matchedPidsByRule.Count == 0 && companionByRule.Count == 0)
            return false;

        bool createdAny = false;
        bool configDirty = false;
        IntPtr primaryMon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTONEAREST);

        foreach (var rule in pendingRules)
        {
            bool directHit = matchedPidsByRule.TryGetValue(rule.Id, out var pids) && pids.Count > 0;
            bool companionHit = !directHit && companionByRule.ContainsKey(rule.Id);
            if (!directHit && !companionHit)
                continue;

            IntPtr hiddenHwnd = IntPtr.Zero;
            uint chosenPid;
            string? exePath = null;
            string companionName = string.Empty;

            if (directHit && pids != null)
            {
                hiddenHwnd = TryFindHiddenTopLevelWindowForPids(pids, rule, out uint ownerPid, ignoreWindowFilters: true);
                chosenPid = ownerPid != 0 ? ownerPid : pids.First();
                exePathByPid.TryGetValue(chosenPid, out exePath);
                if (string.IsNullOrWhiteSpace(exePath) && !string.IsNullOrWhiteSpace(rule.ExePath) && File.Exists(rule.ExePath))
                    exePath = rule.ExePath;
            }
            else
            {
                var comp = companionByRule[rule.Id];
                chosenPid = comp.Pid;
                companionName = comp.CompanionName;
                exePath = comp.TargetExePath;
            }

            if (!string.IsNullOrWhiteSpace(exePath) && !string.Equals(rule.ExePath, exePath, StringComparison.OrdinalIgnoreCase))
            {
                rule.ExePath = exePath;
                configDirty = true;
            }

            IntPtr sessionKey = hiddenHwnd != IntPtr.Zero ? hiddenHwnd : AllocateVirtualKey();
            if (_sessions.ContainsKey(sessionKey))
                continue;

            IntPtr monH = hiddenHwnd != IntPtr.Zero
                ? NativeMethods.MonitorFromWindow(hiddenHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST)
                : primaryMon;
            if (monH == IntPtr.Zero) monH = primaryMon;

            var primaryProfile = rule.EnableMultiFormMemory ? rule.GetPrimaryResizableProfile() : null;
            int w = rule.RememberSize ? (primaryProfile?.Width ?? (rule.SavedWidth >= 160 ? rule.SavedWidth : 900)) : 900;
            int h = rule.RememberSize ? (primaryProfile?.Height ?? (rule.SavedHeight >= 120 ? rule.SavedHeight : 640)) : 640;
            NativeMethods.RECT lastRect = default;
            var areas = NativeMethods.GetMonitorAreas(monH);
            if (areas != null)
            {
                var work = areas.Value.WorkArea;
                int x = work.Left;
                int y = work.Top;
                if (rule.LastOffset is int off)
                {
                    if (rule.LastEdge is DockEdge.Top or DockEdge.Bottom)
                        x = Math.Clamp(off, work.Left, Math.Max(work.Left, work.Right - w));
                    else
                        y = Math.Clamp(off, work.Top, Math.Max(work.Top, work.Bottom - h));
                }
                lastRect = new NativeMethods.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
            }

            var session = new DockedSession
            {
                Hwnd = sessionKey,
                Pid = chosenPid,
                ProcessName = BindTargetRule.CleanProcessName(rule.ProcessName),
                RuleId = rule.Id,
                DisplayName = rule.DisplayName,
                HasValidHwnd = hiddenHwnd != IntPtr.Zero,
                CachedExePath = exePath ?? string.Empty,
                CompanionProcessName = companionName,
                Edge = rule.LastEdge,
                State = DockState.Unmanaged,
                SlotState = BookmarkSlotState.TrayResident,
                IsHiddenByEdgeStudio = false,
                LastMonitorHandle = monH,
                DockWidth = w,
                DockHeight = h,
                LastKnownRect = lastRect,
                HasLastKnownRect = lastRect.Width >= 100 && lastRect.Height >= 80
            };

            _sessions[sessionKey] = session;
            createdAny = true;
            Program.AppendDiagLog($"DiscoverSilentPendingProcesses matched rule='{rule.ProcessName}' directHit={directHit} companion='{companionName}' pid={chosenPid} hiddenHwnd=0x{hiddenHwnd.ToInt64():X} exe='{exePath ?? ""}'");
            SilentProcessDiscoveredRequested?.Invoke(session.ProcessName);
        }

        if (configDirty)
        {
            _persistConfigCallback();
        }
        if (createdAny)
        {
            SyncRuntimeSnapshot();
            StateChanged?.Invoke();
        }
        return createdAny;
    }

    private string? GetProcessExeNameCached(uint pid)
    {
        if (pid == 0) return null;
        long now = Environment.TickCount64;
        if (_pidCache.TryGetValue(pid, out var entry) && now - entry.Tick < 30_000)
        {
            return entry.ExeName;
        }

        if (_pidCache.Count > 256)
            _pidCache.Clear();

        string? exe = NativeMethods.GetProcessExeName(pid);
        _pidCache[pid] = (exe, now);
        return exe;
    }

    private static void EnsureSessionTopMost(DockedSession s, bool topMost)
    {
        if (s.Hwnd == IntPtr.Zero || s.IsTopMostApplied == topMost) return;
        SetTopMostFlag(s.Hwnd, topMost);
        s.IsTopMostApplied = topMost;
    }

    private static void SetTopMostFlag(IntPtr hWnd, bool topMost)
    {
        uint asyncBit = NativeMethods.IsHungAppWindow(hWnd) ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;
        NativeMethods.SetWindowPos(
            hWnd,
            topMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | SwpShowMoveFlags | asyncBit);
    }

    /// <summary>
    /// 窗口已处于 TopMost 时，位移/缩放保持现有 Z-order，避免每次移动都把主窗口重新拍到置顶栈最顶端而遮挡其弹出层。
    /// </summary>
    private static uint KeepZIfAlreadyTopMost(IntPtr hWnd, IntPtr insertAfter)
    {
        if (insertAfter == NativeMethods.HWND_TOPMOST &&
            (NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0)
        {
            return NativeMethods.SWP_NOZORDER;
        }
        return 0;
    }

    private static void MoveWindowNoActivate(
        IntPtr hWnd,
        int x,
        int y,
        IntPtr insertAfter,
        bool suppressChanging = false,
        bool forceFrameRefresh = false,
        bool asyncMove = false,
        bool skipZOrder = false)
    {
        uint asyncBit = (asyncMove || NativeMethods.IsHungAppWindow(hWnd)) ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;
        uint moveFlags = suppressChanging
            ? SwpHideMoveFlags
            : (forceFrameRefresh ? ((SwpShowMoveFlags & ~NativeMethods.SWP_DEFERERASE) | NativeMethods.SWP_FRAMECHANGED) : SwpShowMoveFlags);
        uint zBit = skipZOrder ? NativeMethods.SWP_NOZORDER : KeepZIfAlreadyTopMost(hWnd, insertAfter);
        NativeMethods.SetWindowPos(
            hWnd,
            insertAfter,
            x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | moveFlags | zBit | asyncBit);
    }

    private static void ResizeAndMoveWindowNoActivate(IntPtr hWnd, int x, int y, int width, int height, IntPtr insertAfter, bool forceFrameRefresh = false)
    {
        uint asyncBit = NativeMethods.IsHungAppWindow(hWnd) ? NativeMethods.SWP_ASYNCWINDOWPOS : 0u;
        uint moveFlags = forceFrameRefresh
            ? ((SwpShowMoveFlags & ~NativeMethods.SWP_DEFERERASE) | NativeMethods.SWP_FRAMECHANGED)
            : SwpShowMoveFlags;
        NativeMethods.SetWindowPos(
            hWnd,
            insertAfter,
            x, y, width, height,
            moveFlags |
            KeepZIfAlreadyTopMost(hWnd, insertAfter) | asyncBit);
    }

    public string GetStatusDescription()
    {
        if (IsPaused)
            return "状态：已暂停贴边隐藏";

        int docked = DockedCount;
        int pinned = PinnedCount;
        if (docked > 0 && pinned > 0)
            return $"运行中 · 贴边 {docked} 项 · 置顶 {pinned} 项";
        if (docked > 0)
            return $"运行中 · 已贴边 {docked} 个窗口";
        if (pinned > 0)
            return $"运行中 · 已置顶 {pinned} 个窗口";

        int activeRules = _config.Targets.Count(t => t.Enabled);
        return activeRules > 0 ? $"监控中 · {activeRules} 条规则启用" : "待命 · 未启用绑定规则";
    }

    private void RestoreAllStandaloneTaskbarIcons()
    {
        if (_standaloneTaskbarHidden.Count == 0) return;
        foreach (IntPtr hwnd in _standaloneTaskbarHidden)
        {
            if (NativeMethods.IsWindow(hwnd))
            {
                NativeMethods.SetTaskbarIconVisible(hwnd, true);
            }
        }
        _standaloneTaskbarHidden.Clear();
        SyncRuntimeSnapshot();
    }

    /// <summary>
    /// 同步未处于贴边状态、但已开启「隐藏任务栏图标」的运行中窗口，支持独立隐身图标操作。
    /// </summary>
    private void SyncStandaloneTaskbarIcons(long now, bool force = false)
    {
        var hideRules = _config.Targets.Where(r => r.HideFromTaskbar).ToList();
        if (hideRules.Count == 0)
        {
            RestoreAllStandaloneTaskbarIcons();
            return;
        }

        if (!force && now - _lastTaskbarSyncTick < 420)
            return;
        _lastTaskbarSyncTick = now;

        var wanted = new HashSet<IntPtr>();
        uint selfPid = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (_sessions.TryGetValue(hWnd, out var docked) && docked.Edge != DockEdge.None)
                return true;

            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                return true;

            int ex = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((ex & NativeMethods.WS_EX_TRANSPARENT) != 0 || (ex & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                return true;

            string cls = NativeMethods.GetWindowClass(hWnd);
            if (NativeMethods.IsSystemIgnoredClass(cls))
                return true;

            if (!NativeMethods.GetWindowRect(hWnd, out var r) || r.Width < 100 || r.Height < 80)
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            if (NativeMethods.IsTargetWindowElevatedBlocked(hWnd))
                return true;

            string? procName = GetProcessExeNameCached(pid);
            if (string.IsNullOrWhiteSpace(procName))
                return true;

            string title = NativeMethods.GetWindowTitle(hWnd);
            bool matched = hideRules.Any(rule => rule.MatchesWindow(procName, cls, title, r.Width, requireEnabled: false));
            if (matched)
            {
                wanted.Add(hWnd);
                if (_standaloneTaskbarHidden.Add(hWnd))
                {
                    NativeMethods.SetTaskbarIconVisible(hWnd, false);
                    SyncRuntimeSnapshot();
                }
            }
            return true;
        }, IntPtr.Zero);

        if (_standaloneTaskbarHidden.Count > 0)
        {
            var toRestore = _standaloneTaskbarHidden.Where(h => !wanted.Contains(h)).ToList();
            bool removedAny = false;
            foreach (IntPtr h in toRestore)
            {
                _standaloneTaskbarHidden.Remove(h);
                removedAny = true;
                if (NativeMethods.IsWindow(h) &&
                    !(_sessions.TryGetValue(h, out var s) && s.IsTaskbarTabHidden))
                {
                    NativeMethods.SetTaskbarIconVisible(h, true);
                }
            }
            if (removedAny)
            {
                SyncRuntimeSnapshot();
            }
        }
    }

    private void CaptureSessionRestoreRect(DockedSession s, BindTargetRule? rule, NativeMethods.RECT currentRect, IntPtr overrideMonitor = default)
    {
        int w = s.DockWidth > 0 ? s.DockWidth : currentRect.Width;
        int h = s.DockHeight > 0 ? s.DockHeight : currentRect.Height;
        NativeMethods.RECT work = default;
        NativeMethods.RECT mon = default;
        bool hasAreas = false;

        if (s.Edge != DockEdge.None)
        {
            IntPtr monToUse = overrideMonitor != IntPtr.Zero
                ? overrideMonitor
                : (s.IsOffscreenKeepAliveHidden && s.LastMonitorHandle != IntPtr.Zero ? s.LastMonitorHandle : IntPtr.Zero);
            if (monToUse != IntPtr.Zero && NativeMethods.GetMonitorAreas(monToUse) is { } explicitAreas)
            {
                work = explicitAreas.WorkArea;
                mon = explicitAreas.MonitorArea;
                hasAreas = true;
            }
            else if (TryGetDockAreas(s.Hwnd, out work, out mon))
            {
                hasAreas = true;
            }
        }

        if (hasAreas && s.Edge != DockEdge.None)
        {
            var (vx, vy) = ComputeTargetPosition(s.Edge, rule, work, mon, currentRect, w, h, visible: true);
            s.RestoreLeft = vx;
            s.RestoreTop = vy;
            s.RestoreRight = vx + w;
            s.RestoreBottom = vy + h;
            s.HasRestoreRect = true;
        }
        else if (currentRect.Width >= 100 && currentRect.Height >= 80 && !IsOffscreenKeepAliveWindowOutsideDesktop(currentRect))
        {
            s.RestoreLeft = currentRect.Left;
            s.RestoreTop = currentRect.Top;
            s.RestoreRight = currentRect.Right;
            s.RestoreBottom = currentRect.Bottom;
            s.HasRestoreRect = true;
        }
    }

    private void SyncRuntimeSnapshot()
    {
        var list = new List<HiddenWindowRecord>();
        var seenHwnds = new HashSet<IntPtr>();

        foreach (var (hwnd, s) in _sessions)
        {
            if (!IsHwndOwnedBySession(hwnd, s)) continue;

            bool isEdgeHidden = s.IsHiddenByEdgeStudio ||
                                s.IsTransparentUiaHidden ||
                                s.IsOffscreenKeepAliveHidden ||
                                (s.Edge != DockEdge.None &&
                                 (s.State is DockState.Hidden or DockState.SlidingToHidden or DockState.Visible or DockState.SlidingToVisible ||
                                  s.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident));
            bool needRecord = isEdgeHidden || s.IsTaskbarTabHidden || s.IsHiddenForFullscreen || s.IsTopMostApplied;
            if (!needRecord) continue;

            if (!s.HasRestoreRect)
            {
                if (s.IsOffscreenKeepAliveHidden)
                {
                    if (s.HasLastKnownRect && !IsOffscreenKeepAliveWindowOutsideDesktop(s.LastKnownRect))
                    {
                        CaptureSessionRestoreRect(s, GetRuleForSession(s), s.LastKnownRect, s.LastMonitorHandle);
                    }
                }
                else if (NativeMethods.GetWindowRect(hwnd, out var rect) && !IsOffscreenKeepAliveWindowOutsideDesktop(rect))
                {
                    CaptureSessionRestoreRect(s, GetRuleForSession(s), rect);
                }
            }

            seenHwnds.Add(hwnd);
            list.Add(new HiddenWindowRecord
            {
                Hwnd = hwnd.ToInt64(),
                Pid = s.Pid,
                ProcessName = s.ProcessName ?? string.Empty,
                RestoreLeft = s.RestoreLeft,
                RestoreTop = s.RestoreTop,
                RestoreRight = s.RestoreRight,
                RestoreBottom = s.RestoreBottom,
                WasTaskbarHidden = s.IsTaskbarTabHidden,
                WasEdgeHidden = isEdgeHidden,
                WasHiddenForFullscreen = s.IsHiddenForFullscreen,
                WasTopMostApplied = s.IsTopMostApplied || _pinnedWindows.Contains(hwnd),
                IsHiddenByEdgeStudio = s.IsHiddenByEdgeStudio,
                HadLayeredBeforeHide = s.HasSavedPreHideExStyle && (s.SavedPreHideExStyle & NativeMethods.WS_EX_LAYERED) != 0,
                WasOffscreenKeepAlive = s.IsOffscreenKeepAliveHidden
            });
        }

        foreach (IntPtr hwnd in _standaloneTaskbarHidden)
        {
            if (seenHwnds.Contains(hwnd) || !NativeMethods.IsWindow(hwnd))
                continue;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            seenHwnds.Add(hwnd);
            list.Add(new HiddenWindowRecord
            {
                Hwnd = hwnd.ToInt64(),
                Pid = pid,
                ProcessName = GetProcessExeNameCached(pid) ?? string.Empty,
                WasTaskbarHidden = true
            });
        }

        foreach (IntPtr hwnd in _pinnedWindows)
        {
            if (seenHwnds.Contains(hwnd) || !NativeMethods.IsWindow(hwnd))
                continue;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            seenHwnds.Add(hwnd);
            list.Add(new HiddenWindowRecord
            {
                Hwnd = hwnd.ToInt64(),
                Pid = pid,
                ProcessName = GetProcessExeNameCached(pid) ?? string.Empty,
                WasTopMostApplied = true
            });
        }

        var taskbars = NativeMethods.GetHiddenSystemTaskbarHandlesSnapshot();
        RuntimeStateStore.UpdateWindows(list, taskbars);
    }

    public bool TryGetManagedRuleStatus(
        BindTargetRule rule,
        out DesktopWindowCandidate? candidate,
        out BookmarkSlotState slotState)
    {
        candidate = null;
        slotState = BookmarkSlotState.Visible;

        static int SlotPriority(BookmarkSlotState st) => st switch
        {
            BookmarkSlotState.Hidden => 0,
            BookmarkSlotState.Visible => 1,
            BookmarkSlotState.Minimized => 2,
            BookmarkSlotState.TrayResident => 3,
            _ => 4
        };

        var matches = new List<(DockedSession Session, BookmarkSlotState EffectiveSlot, bool ValidHwnd)>();
        foreach (var s in _sessions.Values)
        {
            bool ruleMatch = string.Equals(s.RuleId, rule.Id, StringComparison.Ordinal) ||
                             string.Equals(s.ProcessName, rule.ProcessName, StringComparison.OrdinalIgnoreCase);
            if (!ruleMatch)
                continue;

            bool validHwnd = s.HasValidHwnd && s.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(s.Hwnd);
            bool alive = validHwnd || (s.Pid != 0 && NativeMethods.IsProcessAlive(s.Pid));
            if (!alive)
                continue;

            BookmarkSlotState effSlot = (s.State == DockState.Hidden ||
                                         s.State == DockState.SlidingToHidden ||
                                         s.IsHiddenByEdgeStudio)
                ? BookmarkSlotState.Hidden
                : s.SlotState;

            matches.Add((s, effSlot, validHwnd));
        }

        if (matches.Count == 0)
            return false;

        var best = matches
            .OrderByDescending(m => string.Equals(m.Session.RuleId, rule.Id, StringComparison.Ordinal))
            .ThenBy(m => SlotPriority(m.EffectiveSlot))
            .ThenByDescending(m => m.ValidHwnd)
            .First();

        var bestSession = best.Session;
        slotState = best.EffectiveSlot;

        if (best.ValidHwnd)
        {
            string? exePath = !string.IsNullOrWhiteSpace(bestSession.CachedExePath)
                ? bestSession.CachedExePath
                : NativeMethods.GetProcessFullPath(bestSession.Pid);
            string cls = NativeMethods.GetWindowClass(bestSession.Hwnd);
            string title = NativeMethods.GetWindowTitle(bestSession.Hwnd);
            if (string.IsNullOrWhiteSpace(title))
            {
                title = !string.IsNullOrWhiteSpace(bestSession.LastHiddenTitle)
                    ? bestSession.LastHiddenTitle
                    : bestSession.DisplayName;
            }

            int width = bestSession.DockWidth;
            int height = bestSession.DockHeight;
            if (width <= 0 || height <= 0)
            {
                if (NativeMethods.GetWindowRect(bestSession.Hwnd, out var rc) && rc.Width > 0 && rc.Height > 0)
                {
                    width = rc.Width;
                    height = rc.Height;
                }
                else
                {
                    var primaryProfile = rule.EnableMultiFormMemory ? rule.GetPrimaryResizableProfile() : null;
                    width = (primaryProfile?.Width ?? rule.SavedWidth) > 0 ? (primaryProfile?.Width ?? rule.SavedWidth) : 800;
                    height = (primaryProfile?.Height ?? rule.SavedHeight) > 0 ? (primaryProfile?.Height ?? rule.SavedHeight) : 600;
                }
            }

            candidate = new DesktopWindowCandidate(
                bestSession.Hwnd,
                bestSession.Pid,
                bestSession.ProcessName,
                exePath,
                cls,
                title,
                width,
                height);
        }

        return true;
    }

    private void RefreshManagedProcessNameCache()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _config.Targets)
        {
            if (!r.Enabled || string.IsNullOrWhiteSpace(r.ProcessName))
                continue;
            string clean = BindTargetRule.CleanProcessName(r.ProcessName);
            if (!string.IsNullOrWhiteSpace(clean))
                set.Add(clean);
        }
        _managedProcessNames = set;
    }

    private static void EnsureDwmTransitionsDisabled(DockedSession s)
    {
        if (s.IsDwmTransitionsDisabled || !s.HasValidHwnd || s.Hwnd.ToInt64() <= 0)
            return;
        NativeMethods.SetDwmTransitionsDisabled(s.Hwnd, true);
        s.IsDwmTransitionsDisabled = true;
    }

    private static void RestoreDwmTransitionsIfNeeded(DockedSession s)
    {
        if (!s.IsDwmTransitionsDisabled)
            return;
        if (s.HasValidHwnd && s.Hwnd.ToInt64() > 0 && NativeMethods.IsWindow(s.Hwnd))
        {
            NativeMethods.SetDwmTransitionsDisabled(s.Hwnd, false);
        }
        s.IsDwmTransitionsDisabled = false;
    }

    private static bool IsInHideCooldown(DockedSession s, long now) =>
        s.State == DockState.SlidingToHidden ||
        (s.LastHideTick > 0 && now - s.LastHideTick < HideCooldownMs);

    private void BreakHideCooldown(DockedSession s)
    {
        s.LastHideTick = 0;
        if (s.Hwnd != IntPtr.Zero)
        {
            _bookmarkManager.ClearHoverSuspension(s.Hwnd);
        }
    }

    private void MarkPendingBookmarkLaunch(BindTargetRule? rule, string? processName, long now)
    {
        long until = now + BookmarkLaunchWindowMs;
        if (rule != null && !string.IsNullOrWhiteSpace(rule.Id))
        {
            _pendingBookmarkLaunchByRule[rule.Id] = until;
        }
        string clean = BindTargetRule.CleanProcessName(processName ?? rule?.ProcessName ?? "");
        if (!string.IsNullOrWhiteSpace(clean))
        {
            _pendingBookmarkLaunchByProc[clean] = until;
        }
    }

    private bool HasPendingBookmarkLaunch(BindTargetRule? rule, string? processName, long now)
    {
        if (rule != null && !string.IsNullOrWhiteSpace(rule.Id) &&
            _pendingBookmarkLaunchByRule.TryGetValue(rule.Id, out long ruleUntil))
        {
            if (now <= ruleUntil) return true;
            _pendingBookmarkLaunchByRule.Remove(rule.Id);
        }

        string clean = BindTargetRule.CleanProcessName(processName ?? rule?.ProcessName ?? "");
        if (!string.IsNullOrWhiteSpace(clean) &&
            _pendingBookmarkLaunchByProc.TryGetValue(clean, out long procUntil))
        {
            if (now <= procUntil) return true;
            _pendingBookmarkLaunchByProc.Remove(clean);
        }
        return false;
    }

    private void EnsureLocationChangeHookInstalled()
    {
        if (_locWinEventHook != IntPtr.Zero)
            return;
        _locWinEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _locEventDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
    }

    private void UninstallLocationChangeHook()
    {
        if (_locWinEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_locWinEventHook);
            _locWinEventHook = IntPtr.Zero;
        }
    }

    private void StartLaunchAnchoring(DockedSession s, bool keepVisible, bool isSplash, long now)
    {
        if (!s.HasValidHwnd || s.Hwnd.ToInt64() <= 0 || s.Edge == DockEdge.None)
            return;
        s.LaunchAnchoringUntil = now + LaunchAnchorDurationMs;
        s.LaunchAnchorKeepVisible = keepVisible;
        s.LaunchAnchorWasSplash = isSplash;
        s.LastAnchorCorrectionTick = now;
        _hasActiveLaunchAnchors = true;
        EnsureLocationChangeHookInstalled();
    }

    private void RefreshActiveLaunchAnchorsFlag(long now)
    {
        bool any = false;
        foreach (var s in _sessions.Values)
        {
            if (s.LaunchAnchoringUntil > now && s.HasValidHwnd && s.Hwnd.ToInt64() > 0)
            {
                any = true;
                break;
            }
        }
        _hasActiveLaunchAnchors = any;
        if (!any)
        {
            UninstallLocationChangeHook();
        }
    }

    private static bool IsSplashOrNonResizableWindow(IntPtr hwnd, BindTargetRule? rule)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return false;
        if (!NativeMethods.ProbeWindowResizability(hwnd).IsResizable)
            return true;

        if (rule is { RememberSize: true })
        {
            var primary = rule.EnableMultiFormMemory ? rule.GetPrimaryResizableProfile() : null;
            int refW = primary?.Width ?? (rule.EnableMultiFormMemory ? 0 : rule.SavedWidth);
            int refH = primary?.Height ?? (rule.EnableMultiFormMemory ? 0 : rule.SavedHeight);
            if (refW >= 300 && refH >= 240 && NativeMethods.GetWindowRect(hwnd, out var rect))
            {
                if (rect.Width < refW * 0.65 && rect.Height < refH * 0.65)
                    return true;
            }
        }
        return false;
    }

    private void ApplyLaunchAnchorPosition(DockedSession s, BindTargetRule? rule, bool isSplash, long now)
    {
        if (!IsHwndOwnedBySession(s.Hwnd, s) || s.Edge == DockEdge.None || NativeMethods.IsZoomed(s.Hwnd))
            return;
        if (!NativeMethods.GetWindowRect(s.Hwnd, out var curRect))
            return;
        if (!TryGetDockAreas(s.Hwnd, out var work, out _))
            return;

        IntPtr monH = NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var anchor = curRect;
        if (s.HasLastKnownRect)
        {
            anchor = s.LastKnownRect;
        }
        else if (rule?.LastOffset is int off)
        {
            anchor = new NativeMethods.RECT
            {
                Left = s.Edge is DockEdge.Top or DockEdge.Bottom ? off : curRect.Left,
                Top = s.Edge is DockEdge.Left or DockEdge.Right ? off : curRect.Top,
                Right = (s.Edge is DockEdge.Top or DockEdge.Bottom ? off : curRect.Left) + curRect.Width,
                Bottom = (s.Edge is DockEdge.Left or DockEdge.Right ? off : curRect.Top) + curRect.Height
            };
        }

        if (isSplash)
        {
            // Splash 启动页 / 不可调尺寸小窗：仅锚定贴边位置并带 SWP_NOSIZE，禁止强行拉伸
            var (sx, sy, _, _) = ComputeSafeVisibleRect(monH, s.Edge, rule, work, anchor, curRect.Width, curRect.Height, alignToBookmark: true, targetHwnd: s.Hwnd);
            if (Math.Abs(curRect.Left - sx) > 2 || Math.Abs(curRect.Top - sy) > 2)
            {
                MoveWindowNoActivate(s.Hwnd, sx, sy, NativeMethods.HWND_TOPMOST);
                s.IsTopMostApplied = true;
                s.LastAnchorCorrectionTick = now;
            }
            return;
        }

        int baseW = s.DockWidth > 0 ? s.DockWidth : curRect.Width;
        int baseH = s.DockHeight > 0 ? s.DockHeight : curRect.Height;
        var (desiredW, desiredH, allowResize) = ResolveDesiredSize(s.Hwnd, rule, work, baseW, baseH);
        var (tx, ty, tw, th) = ComputeSafeVisibleRect(monH, s.Edge, rule, work, anchor, desiredW, desiredH, alignToBookmark: true, targetHwnd: s.Hwnd);
        s.DockWidth = tw;
        s.DockHeight = th;

        bool needPos = Math.Abs(curRect.Left - tx) > 2 || Math.Abs(curRect.Top - ty) > 2;
        bool needSize = allowResize && (Math.Abs(curRect.Width - tw) > 2 || Math.Abs(curRect.Height - th) > 2);
        if (needSize)
        {
            ResizeAndMoveWindowNoActivate(s.Hwnd, tx, ty, tw, th, NativeMethods.HWND_TOPMOST);
            s.IsTopMostApplied = true;
            s.LastAnchorCorrectionTick = now;
        }
        else if (needPos)
        {
            MoveWindowNoActivate(s.Hwnd, tx, ty, NativeMethods.HWND_TOPMOST);
            s.IsTopMostApplied = true;
            s.LastAnchorCorrectionTick = now;
        }
    }

    private void OnWinEventObjectShow(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (IsPaused || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF || hwnd == IntPtr.Zero)
            return;
        if ((_managedProcessNames.Count == 0 && _pinnedWindows.Count == 0) || _bookmarkManager.IsBookmarkWindow(hwnd))
            return;

        try
        {
            if (!NativeMethods.IsWindow(hwnd))
                return;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId)
                return;
            string? procName = GetProcessExeNameCached(pid);
            if (string.IsNullOrWhiteSpace(procName))
                return;

            if (_managedProcessNames.Contains(procName))
            {
                HandleManagedWindowShownFirstFrame(hwnd, pid, procName);
            }

            if (!_sessions.ContainsKey(hwnd) &&
                !_pinnedWindows.Contains(hwnd) &&
                HasVisibleTopMostRootForProcess(pid, procName))
            {
                RequestImmediateAuxiliaryPopupMaintenance();
            }
        }
        catch
        {
        }
    }

    private void HandleManagedWindowShownFirstFrame(IntPtr hwnd, uint pid, string procName)
    {
        if (!_handlingShowHwnds.Add(hwnd))
            return;
        try
        {
            long now = Environment.TickCount64;
            if (_sessions.TryGetValue(hwnd, out var existing))
            {
                if (existing.LaunchAnchoringUntil > now && existing.LaunchAnchorKeepVisible)
                {
                    var existingRule = GetRuleForSession(existing);
                    ApplyLaunchAnchorPosition(existing, existingRule, existing.LaunchAnchorWasSplash, now);
                }
                return;
            }

            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
                return;
            if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
                return;

            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & (NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
                return;

            string cls = NativeMethods.GetWindowClass(hwnd);
            if (NativeMethods.IsSystemIgnoredClass(cls) || IsExternalDesktopLyricsWindow(cls))
                return;
            if (NativeMethods.IsTargetWindowElevatedBlocked(hwnd))
                return;
            if (!NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width < 100 || rect.Height < 80)
                return;

            string title = NativeMethods.GetWindowTitle(hwnd);
            if (IsKnownMessageHostWindow(cls, title))
                return;
            var matched = FindMatchingRule(procName, cls, title, rect.Width);
            bool hasPending = HasPendingBookmarkLaunch(matched, procName, now);
            if (matched == null && hasPending)
            {
                matched = _config.Targets.FirstOrDefault(r =>
                    r.Enabled &&
                    r.LastEdge != DockEdge.None &&
                    string.Equals(BindTargetRule.CleanProcessName(r.ProcessName), procName, StringComparison.OrdinalIgnoreCase));
            }
            if (matched == null || matched.LastEdge == DockEdge.None)
                return;

            // 多窗守护红线：已有同进程/同规则可见主窗或单主窗分身拦截时不抢管独立副窗或消息宿主窗
            if (HasActiveVisibleSiblingSession(pid, matched.Id, hwnd))
                return;

            string? exePath = NativeMethods.GetProcessFullPath(pid);
            var rebind = TryFindRebindCandidate(matched, procName, exePath);
            if (rebind == null && ShouldSkipDuplicateRuleSession(matched, pid, hwnd))
                return;

            NativeMethods.SetDwmTransitionsDisabled(hwnd, true);
            if (!string.IsNullOrWhiteSpace(exePath) && !string.Equals(matched.ExePath, exePath, StringComparison.OrdinalIgnoreCase))
            {
                matched.ExePath = exePath;
                _persistConfigCallback();
            }

            DockedSession session;
            if (rebind is { } cand)
            {
                session = cand.Session;
                RebindSessionHwnd(cand.Key, session, hwnd, pid, exePath, procName);
            }
            else
            {
                session = new DockedSession
                {
                    Hwnd = hwnd,
                    Pid = pid,
                    ProcessName = procName,
                    RuleId = matched.Id,
                    DisplayName = matched.DisplayName,
                    CachedExePath = exePath ?? "",
                    InitialSpawnRect = rect
                };
                _sessions[hwnd] = session;
            }

            session.RuleId = matched.Id;
            session.DisplayName = matched.DisplayName;
            session.IsDwmTransitionsDisabled = true;
            session.Edge = matched.LastEdge;
            session.TrayResidentFallbackCheckTick = 0;
            session.TrayFallbackTriggered = false;

            bool isSplash = IsSplashOrNonResizableWindow(hwnd, matched);
            if (hasPending)
            {
                session.IsHiddenByEdgeStudio = false;
                session.State = DockState.Visible;
                session.SlotState = BookmarkSlotState.Visible;
                session.InteractionMode = BookmarkSessionMode.ActiveLocked;
                session.ActiveLockedSinceTick = now;
                session.ManualPinHold = true;
                ClearSessionUnreadState(session);

                ApplyLaunchAnchorPosition(session, matched, isSplash, now);
                if (NativeMethods.GetWindowRect(hwnd, out var visRect))
                {
                    session.LastKnownRect = visRect;
                    session.HasLastKnownRect = true;
                    if (!isSplash)
                    {
                        CaptureSessionRestoreRect(session, matched, visRect);
                    }
                }
                SyncTaskbarVisibility(session, matched, forceReapply: true);
                StartLaunchAnchoring(session, keepVisible: true, isSplash: isSplash, now: now);
                SyncRuntimeSnapshot();
                StateChanged?.Invoke();
            }
            else if (matched.AutoRedock && !_pinnedWindows.Contains(hwnd))
            {
                if (TryGetDockAreas(hwnd, out var work, out _))
                {
                    IntPtr monH = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                    int dw = rect.Width;
                    int dh = rect.Height;
                    if (!isSplash)
                    {
                        var (rw, rh, _) = ResolveDesiredSize(hwnd, matched, work, rect.Width, rect.Height);
                        dw = rw;
                        dh = rh;
                    }
                    var anchor = rect;
                    if (matched.LastOffset is int off)
                    {
                        anchor = new NativeMethods.RECT
                        {
                            Left = matched.LastEdge is DockEdge.Top or DockEdge.Bottom ? off : rect.Left,
                            Top = matched.LastEdge is DockEdge.Left or DockEdge.Right ? off : rect.Top,
                            Right = (matched.LastEdge is DockEdge.Top or DockEdge.Bottom ? off : rect.Left) + dw,
                            Bottom = (matched.LastEdge is DockEdge.Left or DockEdge.Right ? off : rect.Top) + dh
                        };
                    }
                    var (vx, vy, safeW, safeH) = ComputeSafeVisibleRect(monH, matched.LastEdge, matched, work, anchor, dw, dh, alignToBookmark: true, targetHwnd: hwnd);
                    session.DockWidth = safeW;
                    session.DockHeight = safeH;
                    var targetVisRect = new NativeMethods.RECT { Left = vx, Top = vy, Right = vx + safeW, Bottom = vy + safeH };
                    session.LastKnownRect = targetVisRect;
                    session.HasLastKnownRect = true;
                    session.BookmarkAnchorSourceRect ??= anchor;
                    CaptureSessionRestoreRect(session, matched, targetVisRect);
                }
                CompleteHideWithSwHide(session, matched, notifyStateChanged: true);
            }
        }
        finally
        {
            _handlingShowHwnds.Remove(hwnd);
        }
    }

    private void OnWinEventObjectLocationChange(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!_hasActiveLaunchAnchors || IsPaused || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF || hwnd == IntPtr.Zero)
            return;

        try
        {
            if (!_sessions.TryGetValue(hwnd, out var s))
                return;

            long now = Environment.TickCount64;
            if (s.LaunchAnchoringUntil <= now)
            {
                s.LaunchAnchoringUntil = 0;
                RefreshActiveLaunchAnchorsFlag(now);
                return;
            }
            HandleLaunchAnchorLocationChange(s, now);
        }
        catch
        {
        }
    }

    private void HandleLaunchAnchorLocationChange(DockedSession s, long now)
    {
        if (NativeMethods.IsLeftMouseButtonDown())
        {
            s.LaunchAnchoringUntil = 0;
            RefreshActiveLaunchAnchorsFlag(now);
            return;
        }
        if (now - s.LastAnchorCorrectionTick < 16)
            return;
        if (!s.LaunchAnchorKeepVisible || s.State != DockState.Visible ||
            !IsHwndOwnedBySession(s.Hwnd, s) || !NativeMethods.IsWindowVisible(s.Hwnd) ||
            NativeMethods.IsIconic(s.Hwnd) || NativeMethods.IsZoomed(s.Hwnd))
            return;

        var rule = GetRuleForSession(s);
        bool isSplash = s.LaunchAnchorWasSplash || IsSplashOrNonResizableWindow(s.Hwnd, rule);
        ApplyLaunchAnchorPosition(s, rule, isSplash, now);
    }

    public void Dispose()
    {
        _timer.Stop();
        _hasActiveLaunchAnchors = false;
        if (_fgWinEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_fgWinEventHook);
            _fgWinEventHook = IntPtr.Zero;
        }
        if (_focusWinEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_focusWinEventHook);
            _focusWinEventHook = IntPtr.Zero;
        }
        if (_showWinEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_showWinEventHook);
            _showWinEventHook = IntPtr.Zero;
        }
        UninstallLocationChangeHook();
        NativeMethods.RestoreHiddenSystemTaskbars();
        _pinOverlayManager.Dispose();
        _bookmarkManager.Dispose();
        MediaFlyoutDismissRequested?.Invoke();
        RestoreAllStandaloneTaskbarIcons();
        RestoreAllWindows(removeTopMost: true, keepPinned: false);
    }
}
