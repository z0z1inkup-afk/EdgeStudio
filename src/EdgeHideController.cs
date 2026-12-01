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

public enum DockState
{
    Unmanaged,
    Visible,
    SlidingToHidden,
    Hidden,
    SlidingToVisible
}

public sealed class EdgeHideController : IDisposable
{
    private sealed class DockedSession
    {
        public required IntPtr Hwnd { get; init; }
        public required uint Pid { get; init; }
        public required string ProcessName { get; init; }
        public required string RuleId { get; set; }
        public required string DisplayName { get; set; }

        public DockEdge Edge = DockEdge.None;
        public DockState State = DockState.Unmanaged;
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
    }

    private AppConfig _config;
    private readonly Action _persistConfigCallback;
    private readonly DispatcherQueueTimer _timer;
    private readonly PinnedBorderOverlayManager _pinOverlayManager = new();
    private readonly EdgeBookmarkManager _bookmarkManager = new();
    private readonly Dictionary<uint, (string? ExeName, long Tick)> _pidCache = [];
    private readonly Dictionary<IntPtr, DockedSession> _sessions = [];
    private readonly HashSet<IntPtr> _pinnedWindows = [];
    private readonly HashSet<IntPtr> _standaloneTaskbarHidden = [];

    private IntPtr _lastActiveStandardAppHwnd;
    private bool _wasMouseDown;
    private long _lastScanTick;
    private long _lastPopupScanTick;
    private long _lastTaskbarSyncTick;
    private readonly HashSet<IntPtr> _promotedPopups = [];
    private bool? _bookmarkTopmostPreviewOverride;

    public bool IsPaused { get; private set; }

    public void SetBookmarkTopmostPreview(bool? isTopmostOverride)
    {
        _bookmarkTopmostPreviewOverride = isTopmostOverride;
        bool effective = isTopmostOverride ?? _config.Bookmark.IsBookmarkTopmost;
        _bookmarkManager.ApplyTopmostState(effective);
    }
    public int DockedCount => _sessions.Values.Count(s => s.Edge != DockEdge.None && s.State != DockState.Unmanaged);
    public int PinnedCount => _pinnedWindows.Count;

    public event Action? StateChanged;

    public EdgeHideController(AppConfig config, DispatcherQueue dispatcherQueue, Action persistConfigCallback)
    {
        _config = config;
        _persistConfigCallback = persistConfigCallback;
        _timer = dispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(30);
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private int GetEffectivePeek(BindTargetRule? rule) =>
        rule is { PeekPixels: >= 2 } ? Math.Clamp(rule.PeekPixels, 2, 60) : _config.PeekPixels;

    private int GetEffectiveHiddenPeek(BindTargetRule? rule) =>
        _config.IsBookmarkEnabledForRule(rule) && _config.Bookmark.HideWindowPeekWhenActive
            ? 0
            : GetEffectivePeek(rule);

    private int GetEffectiveGap(BindTargetRule? rule) =>
        rule is { EdgeGap: > 0 } ? Math.Clamp(rule.EdgeGap, 0, 300) : Math.Clamp(_config.GlobalEdgeGap, 0, 300);

    private static string ResolveSessionBookmarkName(DockedSession s, BindTargetRule? rule)
    {
        if (!string.IsNullOrWhiteSpace(s.CachedFriendlyName))
            return s.CachedFriendlyName;

        string? exePath = s.Pid != 0 ? NativeMethods.GetProcessFullPath(s.Pid) : null;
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

    public HashSet<string> GetActiveSessionProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hwnd, s) in _sessions)
        {
            if (NativeMethods.IsWindow(hwnd) && !string.IsNullOrWhiteSpace(s.ProcessName))
            {
                set.Add(s.ProcessName);
            }
        }
        return set;
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        if (!_config.BlockOnFullscreen)
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            RestoreAllFullscreenHiddenSessions();
        }
        ReconcileSessionsWithRules();
        ScanMatchingWindows();
        var (fsMon, fsHwnd) = _config.BlockOnFullscreen ? GetActiveFullscreenMonitor() : (IntPtr.Zero, IntPtr.Zero);
        _pinOverlayManager.SyncOverlays(_pinnedWindows, _config.PinBorder, fsMon, fsHwnd, IsPaused);
        SyncBookmarksImmediate(fsMon);
        SyncStandaloneTaskbarIcons(Environment.TickCount64, force: true);
        StateChanged?.Invoke();
    }

    public void SetPaused(bool paused)
    {
        if (IsPaused == paused) return;
        IsPaused = paused;
        if (paused)
        {
            NativeMethods.RestoreHiddenSystemTaskbars();
            _pinOverlayManager.DestroyAll();
            _bookmarkManager.DestroyAll();
            RestoreAllStandaloneTaskbarIcons();
            RestoreAllWindows(removeTopMost: false, keepPinned: true);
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

        var docked = _sessions.Values.Where(s => s.Edge != DockEdge.None && NativeMethods.IsWindow(s.Hwnd)).ToList();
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
                s.ManualPinHold = false;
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
            .Where(s => NativeMethods.IsWindow(s.Hwnd) && (selectedIds.Count == 0 || selectedIds.Contains(s.RuleId)))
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

    public bool ToggleWindowBindAndHide(DesktopWindowCandidate win)
    {
        var activeMatches = _config.Targets
            .Where(r => r.Enabled && r.MatchesWindow(win.ProcessName, win.ClassName, win.Title, win.Width))
            .ToList();

        if (activeMatches.Count > 0)
        {
            foreach (var r in activeMatches)
            {
                r.Enabled = false;
            }
            _persistConfigCallback();
            ReconcileSessionsWithRules();
            StateChanged?.Invoke();
            return false;
        }

        BindAndHideWindowImmediately(win);
        return true;
    }

    public void BindAndHideWindowImmediately(DesktopWindowCandidate win)
    {
        if (!NativeMethods.IsWindow(win.Hwnd) || !NativeMethods.GetWindowRect(win.Hwnd, out var winRect))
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
                SavedWidth = winRect.Width,
                SavedHeight = winRect.Height,
                AutoRedock = true,
                LastEdge = fallbackEdge,
                LastOffset = fallbackOffset,
                Enabled = true
            };
            _config.Targets.Add(rule);
        }

        _persistConfigCallback();
        ScanMatchingWindows();

        if (!_sessions.TryGetValue(win.Hwnd, out var session))
        {
            session = new DockedSession
            {
                Hwnd = win.Hwnd,
                Pid = win.Pid,
                ProcessName = win.ProcessName,
                RuleId = rule.Id,
                DisplayName = rule.DisplayName
            };
            _sessions[win.Hwnd] = session;
        }
        else
        {
            session.RuleId = rule.Id;
            session.DisplayName = rule.DisplayName;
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
        EnsureSessionTopMost(s, true);
        SyncTaskbarVisibility(s, rule, forceReapply: true);

        var (desiredW, desiredH) = ResolveDesiredSize(rule, work, rect.Width, rect.Height);
        s.DockWidth = desiredW;
        s.DockHeight = desiredH;
        if (rect.Width != desiredW || rect.Height != desiredH)
        {
            ResizeAndMoveWindowNoActivate(s.Hwnd, rect.Left, rect.Top, desiredW, desiredH, NativeMethods.HWND_TOPMOST);
        }

        RecordWindowSizeIfChanged(rule, desiredW, desiredH);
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
            if (NativeMethods.GetWindowRect(s.Hwnd, out var r))
            {
                var mon = NativeMethods.GetMonitorBounds(s.Hwnd);
                var rule = GetRuleForSession(s);
                if (r.Contains(cursor, inflate: 2) ||
                    (mon != null && s.Edge != DockEdge.None && IsCursorTouchingHiddenStrip(s, rule, cursor, r, mon.Value)))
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

        var docked = _sessions.Values.Where(s => s.Edge != DockEdge.None).ToList();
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
                s.ManualPinHold = false;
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
            RememberSize = true,
            SavedWidth = rect.Width,
            SavedHeight = rect.Height,
            AutoRedock = true,
            LastEdge = initialEdge,
            LastOffset = initialOffset,
            Enabled = true
        };

        _config.Targets.Add(newRule);
        _persistConfigCallback();
        ScanMatchingWindows();
        StateChanged?.Invoke();
        return (true, $"已绑定并贴边记忆：{newRule.DisplayName}");
    }

    public bool IsWindowPinned(IntPtr hWnd) =>
        hWnd != IntPtr.Zero && _pinnedWindows.Contains(hWnd);

    public (bool Changed, bool IsPinned, string Message) TogglePinWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            return (false, false, "目标窗口无效或已关闭");

        IntPtr root = NativeMethods.GetAncestor(hWnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = hWnd;

        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return (false, false, "不能置顶工具自身的控制窗口");

        string cls = NativeMethods.GetWindowClass(root);
        if (NativeMethods.IsSystemIgnoredClass(cls))
            return (false, false, "不能置顶系统桌面或任务栏窗口");

        string title = NativeMethods.GetWindowTitle(root);
        string shortTitle = string.IsNullOrWhiteSpace(title)
            ? (GetProcessExeNameCached(pid) ?? "窗口")
            : (title.Length > 24 ? title[..24] + "..." : title);

        if (_pinnedWindows.Remove(root))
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
            StateChanged?.Invoke();
            return (true, false, $"已取消钉在最前端：{shortTitle}");
        }

        _pinnedWindows.Add(root);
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
        StateChanged?.Invoke();
        return (true, true, $"已钉在最前端：{shortTitle}");
    }

    public (bool Changed, bool IsPinned, string Message) TogglePinWindowUnderCursor()
    {
        NativeMethods.GetCursorPos(out var cursor);
        IntPtr hit = NativeMethods.WindowFromPoint(cursor);
        if (hit == IntPtr.Zero)
            return (false, false, "未检测到鼠标指向的窗口");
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
            foreach (var d in dead) _pinnedWindows.Remove(d);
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
                    if (NativeMethods.IsWindow(pinnedHwnd))
                    {
                        SetTopMostFlag(pinnedHwnd, false);
                    }
                }
                _pinnedWindows.Clear();
                _pinOverlayManager.DestroyAll();
            }
        }
        StateChanged?.Invoke();
    }

    private void RestoreSession(DockedSession s, BindTargetRule? rule, bool removeTopMost)
    {
        if (s.IsHiddenForFullscreen)
        {
            if (s.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(s.Hwnd))
            {
                NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            }
            s.IsHiddenForFullscreen = false;
        }

        bool stillPinned = _pinnedWindows.Contains(s.Hwnd);
        bool dropTop = removeTopMost && !stillPinned;

        if (s.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(s.Hwnd))
        {
            if (NativeMethods.GetWindowRect(s.Hwnd, out var rect))
            {
                if (TryGetDockAreas(s.Hwnd, out var work, out var mon) && s.Edge != DockEdge.None)
                {
                    int w = s.DockWidth > 0 ? s.DockWidth : rect.Width;
                    int h = s.DockHeight > 0 ? s.DockHeight : rect.Height;
                    var (visX, visY) = ComputeTargetPosition(s.Edge, rule, work, mon, rect, w, h, visible: true);
                    MoveWindowNoActivate(
                        s.Hwnd,
                        visX,
                        visY,
                        dropTop ? NativeMethods.HWND_NOTOPMOST : NativeMethods.HWND_TOPMOST);
                }
                else if (dropTop && s.IsTopMostApplied)
                {
                    SetTopMostFlag(s.Hwnd, false);
                }
            }
            if (dropTop)
            {
                s.IsTopMostApplied = false;
            }
        }

        if (removeTopMost)
        {
            if (s.IsTaskbarTabHidden)
            {
                NativeMethods.SetTaskbarIconVisible(s.Hwnd, true);
                s.IsTaskbarTabHidden = false;
            }
            s.Edge = DockEdge.None;
            s.State = DockState.Unmanaged;
            s.ManualPinHold = false;
            s.ManualHideSuppressUntilClear = false;
            s.MouseOutsideSinceTick = 0;
        }
        else if (s.State != DockState.Unmanaged)
        {
            s.State = DockState.Visible;
        }
    }

    private void ReconcileSessionsWithRules()
    {
        var toRemove = new List<IntPtr>();
        foreach (var (hwnd, s) in _sessions)
        {
            if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.GetWindowRect(hwnd, out var rect))
            {
                toRemove.Add(hwnd);
                continue;
            }

            string cls = NativeMethods.GetWindowClass(hwnd);
            string title = NativeMethods.GetWindowTitle(hwnd);
            var matched = FindMatchingRule(s.ProcessName, cls, title, rect.Width);

            if (matched == null)
            {
                var prevRule = _config.Targets.FirstOrDefault(r => r.Id == s.RuleId);
                RestoreSession(s, prevRule, removeTopMost: true);
                toRemove.Add(hwnd);
            }
            else
            {
                s.RuleId = matched.Id;
                s.DisplayName = matched.DisplayName;

                if (TryGetDockAreas(hwnd, out var work, out var mon))
                {
                    if (matched.AutoRedock && matched.LastEdge != DockEdge.None && s.Edge != matched.LastEdge)
                    {
                        s.Edge = matched.LastEdge;
                        EnsureSessionTopMost(s, true);
                        if (s.State == DockState.Unmanaged)
                        {
                            s.State = DockState.Visible;
                        }
                    }
                    else if (!matched.AutoRedock && matched.LastEdge == DockEdge.None && s.Edge != DockEdge.None &&
                             DetectSnapEdge(rect, work, _config.SnapThreshold + GetEffectiveGap(matched)) == DockEdge.None)
                    {
                        RestoreSession(s, matched, removeTopMost: true);
                        continue;
                    }

                    if (s.Edge != DockEdge.None)
                    {
                        SyncTaskbarVisibility(s, matched, forceReapply: true);
                        var (targetW, targetH) = ResolveDesiredSize(matched, work, rect.Width, rect.Height);
                        s.DockWidth = targetW;
                        s.DockHeight = targetH;

                        bool isHidden = s.State is DockState.Hidden or DockState.SlidingToHidden;
                        var (tx, ty) = ComputeTargetPosition(s.Edge, matched, work, mon, rect, targetW, targetH, visible: !isHidden);
                        if (rect.Width != targetW || rect.Height != targetH)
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

    private static (int Width, int Height) ResolveDesiredSize(
        BindTargetRule? rule,
        NativeMethods.RECT mon,
        int currentW,
        int currentH)
    {
        if (rule == null || !rule.RememberSize || rule.SavedWidth <= 0 || rule.SavedHeight <= 0)
            return (currentW, currentH);

        int maxW = mon.Width - 20;
        if (rule.MaxWidth > 0) maxW = Math.Min(maxW, rule.MaxWidth);
        int w = Math.Clamp(rule.SavedWidth, 120, Math.Max(120, maxW));
        int h = Math.Clamp(rule.SavedHeight, 100, Math.Max(100, mon.Height - 20));
        return (w, h);
    }

    private void RecordWindowSizeIfChanged(BindTargetRule? rule, int width, int height)
    {
        if (rule == null || !rule.RememberSize || width < 120 || height < 100)
            return;

        if (rule.MaxWidth > 0 && width > rule.MaxWidth)
            return;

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

        if (NativeMethods.GetWindowRect(s.Hwnd, out var rect))
        {
            if (TryGetDockAreas(s.Hwnd, out var work, out var mon) && s.Edge != DockEdge.None)
            {
                var (desiredW, desiredH) = s.DockWidth > 0 && s.DockHeight > 0
                    ? (s.DockWidth, s.DockHeight)
                    : ResolveDesiredSize(rule, work, rect.Width, rect.Height);
                s.DockWidth = desiredW;
                s.DockHeight = desiredH;

                var (hx, hy) = ComputeTargetPosition(s.Edge, rule, work, mon, rect, desiredW, desiredH, visible: false);
                NativeMethods.SetWindowPos(
                    s.Hwnd,
                    IntPtr.Zero,
                    hx, hy, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
            }
        }

        NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_HIDE);
        s.State = DockState.Hidden;
        s.IsHiddenForFullscreen = true;
        s.IsTopMostApplied = false;
        s.MouseOutsideSinceTick = 0;
    }

    private void RestoreSessionFromFullscreen(DockedSession s)
    {
        s.IsHiddenForFullscreen = false;
        if (s.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(s.Hwnd))
            return;

        var rule = GetRuleForSession(s);
        if (rule == null || s.Edge == DockEdge.None)
        {
            NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            s.Edge = DockEdge.None;
            s.State = DockState.Unmanaged;
            s.IsTopMostApplied = false;
            return;
        }

        if (NativeMethods.GetWindowRect(s.Hwnd, out var rect))
        {
            if (TryGetDockAreas(s.Hwnd, out var work, out var mon))
            {
                int w = s.DockWidth > 0 ? s.DockWidth : rect.Width;
                int h = s.DockHeight > 0 ? s.DockHeight : rect.Height;
                var (hx, hy) = ComputeTargetPosition(s.Edge, rule, work, mon, rect, w, h, visible: false);
                NativeMethods.SetWindowPos(
                    s.Hwnd,
                    IntPtr.Zero,
                    hx, hy, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
            }
        }

        NativeMethods.ShowWindow(s.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        s.IsTopMostApplied = false;
        EnsureSessionTopMost(s, true);
        SyncTaskbarVisibility(s, rule, forceReapply: true);
        s.ReapplyTaskbarHideAtTick = Environment.TickCount64 + 250;
        s.State = DockState.Hidden;
        s.MouseOutsideSinceTick = 0;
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

        NativeMethods.SyncSystemTaskbarsForFullscreen(fullscreenMon);
        MaintainPinnedWindows(fullscreenMon, fullscreenHwnd);
        MaintainAuxiliaryPopups(now, fullscreenMon);
        _pinOverlayManager.SyncOverlays(_pinnedWindows, _config.PinBorder, fullscreenMon, fullscreenHwnd, IsPaused);
        SyncStandaloneTaskbarIcons(now);

        if (now - _lastScanTick >= 650 || _sessions.Count == 0)
        {
            ScanMatchingWindows();
            _lastScanTick = now;
        }

        if (_sessions.Count == 0)
        {
            _bookmarkManager.DestroyAll();
            int idleMs = _pinnedWindows.Count > 0 && _config.PinBorder.Enabled
                ? 24
                : (fullscreenMon != IntPtr.Zero ? 80 : 250);
            _timer.Interval = TimeSpan.FromMilliseconds(idleMs);
            return;
        }

        bool isMouseDown = NativeMethods.IsLeftMouseButtonDown();
        bool justReleasedMouse = _wasMouseDown && !isMouseDown;
        _wasMouseDown = isMouseDown;

        NativeMethods.GetCursorPos(out var cursor);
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
        bool stateChangedFlag = false;
        var deadHandles = new List<IntPtr>();
        var bookmarkRequests = new List<BookmarkRenderRequest>();
        var bookmarkTriggerCandidates = new List<IntPtr>();

        foreach (var (hwnd, s) in _sessions)
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                deadHandles.Add(hwnd);
                stateChangedFlag = true;
                continue;
            }

            IntPtr monHandle = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monHandle != IntPtr.Zero)
                s.LastMonitorHandle = monHandle;
            else
                monHandle = s.LastMonitorHandle;

            bool fullscreenOnThisMonitor = fullscreenMon != IntPtr.Zero && monHandle != IntPtr.Zero && monHandle == fullscreenMon;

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

            if (fullscreenOnThisMonitor && hwnd != fullscreenHwnd && !_pinnedWindows.Contains(hwnd))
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

            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
            {
                if (s.State != DockState.Unmanaged)
                {
                    s.Edge = DockEdge.None;
                    s.State = DockState.Unmanaged;
                    s.IsTopMostApplied = false;
                    stateChangedFlag = true;
                }
                continue;
            }

            if (!NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width < 100 || rect.Height < 80)
                continue;

            var rule = GetRuleForSession(s);
            if (!isMouseDown && (rule == null || (rule.MaxWidth > 0 && rect.Width > rule.MaxWidth)))
            {
                string cls = NativeMethods.GetWindowClass(hwnd);
                string title = NativeMethods.GetWindowTitle(hwnd);
                var fallbackRule = FindMatchingRule(s.ProcessName, cls, title, rect.Width);
                if (fallbackRule == null)
                {
                    RestoreSession(s, rule, removeTopMost: true);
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
                if (s.State == DockState.SlidingToHidden &&
                    !s.ManualHideSuppressUntilClear &&
                    !_config.IsBookmarkEnabledForRule(rule) &&
                    IsCursorInteractingWithSession(s, cursor, rect, hoverRootHwnd, hoverPid))
                {
                    StartSlideAnimation(s, rule, toVisible: true);
                    anyAnimating = true;
                    continue;
                }

                if (StepAnimation(s, now))
                {
                    anyAnimating = true;
                }
                else
                {
                    if (s.State == DockState.Hidden)
                    {
                        SyncTaskbarVisibility(s, rule, forceReapply: true);
                        if (_config.IsBookmarkEnabledForRule(rule))
                            _bookmarkManager.MarkSuppressHoverUntilLeave(s.Hwnd);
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

            int gap = GetEffectiveGap(rule);
            int snapThreshold = _config.SnapThreshold + gap;
            int unsnapThreshold = Math.Max(_config.UnsnapThreshold, gap + 20);

            if (s.State == DockState.Unmanaged)
            {
                var detected = DetectSnapEdge(rect, work, snapThreshold);
                bool autoRedockingFromMemory = false;

                if (detected == DockEdge.None &&
                    rule is { AutoRedock: true, LastEdge: not DockEdge.None } &&
                    rect.Width >= 140 && rect.Height >= 120 &&
                    !HasAnotherDockedWindowForRule(rule.Id, hwnd))
                {
                    detected = rule.LastEdge;
                    autoRedockingFromMemory = true;
                }

                if (detected != DockEdge.None)
                {
                    s.Edge = detected;
                    EnsureSessionTopMost(s, true);
                    SyncTaskbarVisibility(s, rule, forceReapply: true);

                    var (desiredW, desiredH) = ResolveDesiredSize(rule, work, rect.Width, rect.Height);
                    s.DockWidth = desiredW;
                    s.DockHeight = desiredH;
                    RecordWindowSizeIfChanged(rule, desiredW, desiredH);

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
                        s.State = DockState.Hidden;
                        var (hx, hy) = ComputeTargetPosition(s.Edge, rule, work, mon, anchorRect, s.DockWidth, s.DockHeight, visible: false);
                        ResizeAndMoveWindowNoActivate(hwnd, hx, hy, s.DockWidth, s.DockHeight, NativeMethods.HWND_TOPMOST);
                        var updatedRect = new NativeMethods.RECT { Left = hx, Top = hy, Right = hx + s.DockWidth, Bottom = hy + s.DockHeight };
                        RecordDockPlacementIfChanged(rule, s.Edge, updatedRect);
                    }
                    else
                    {
                        var (visX, visY) = ComputeTargetPosition(s.Edge, rule, work, mon, anchorRect, s.DockWidth, s.DockHeight, visible: true);
                        var targetVisRect = new NativeMethods.RECT
                        {
                            Left = visX,
                            Top = visY,
                            Right = visX + s.DockWidth,
                            Bottom = visY + s.DockHeight
                        };

                        if (autoRedockingFromMemory && !targetVisRect.Contains(cursor, inflate: 4) && !_pinnedWindows.Contains(hwnd))
                        {
                            var (hx, hy) = ComputeTargetPosition(s.Edge, rule, work, mon, anchorRect, s.DockWidth, s.DockHeight, visible: false);
                            ResizeAndMoveWindowNoActivate(hwnd, hx, hy, s.DockWidth, s.DockHeight, NativeMethods.HWND_TOPMOST);
                            s.State = DockState.Hidden;
                        }
                        else
                        {
                            if (rect.Width != s.DockWidth || rect.Height != s.DockHeight || autoRedockingFromMemory)
                            {
                                ResizeAndMoveWindowNoActivate(hwnd, visX, visY, s.DockWidth, s.DockHeight, NativeMethods.HWND_TOPMOST);
                            }
                            else
                            {
                                MoveWindowNoActivate(hwnd, visX, visY, NativeMethods.HWND_TOPMOST);
                            }
                            s.State = DockState.Visible;
                        }

                        RecordDockPlacementIfChanged(rule, s.Edge, targetVisRect);
                    }
                    stateChangedFlag = true;
                }
                continue;
            }

            if (s.State == DockState.Visible)
            {
                bool sizeChangedWhileVisible = rect.Width != s.DockWidth || rect.Height != s.DockHeight;
                s.DockWidth = rect.Width;
                s.DockHeight = rect.Height;

                if (justReleasedMouse || sizeChangedWhileVisible)
                {
                    var newEdge = DetectSnapEdge(rect, work, snapThreshold);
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
                        RecordWindowSizeIfChanged(rule, s.DockWidth, s.DockHeight);
                        var alignedRect = new NativeMethods.RECT { Left = visX, Top = visY, Right = visX + s.DockWidth, Bottom = visY + s.DockHeight };
                        RecordDockPlacementIfChanged(rule, s.Edge, alignedRect);
                        stateChangedFlag = true;
                    }
                    else if (justReleasedMouse && IsFarFromAllEdges(rect, work, unsnapThreshold))
                    {
                        if (!_pinnedWindows.Contains(hwnd))
                        {
                            SetTopMostFlag(hwnd, false);
                            s.IsTopMostApplied = false;
                        }
                        if (s.IsTaskbarTabHidden)
                        {
                            NativeMethods.SetTaskbarIconVisible(hwnd, true);
                            s.IsTaskbarTabHidden = false;
                        }
                        s.Edge = DockEdge.None;
                        s.State = DockState.Unmanaged;
                        s.ManualPinHold = false;
                        s.MouseOutsideSinceTick = 0;
                        ClearDockPlacementMemory(rule);
                        stateChangedFlag = true;
                        continue;
                    }
                }

                bool interacting = IsCursorInteractingWithSession(s, cursor, rect, hoverRootHwnd, hoverPid);
                if (_pinnedWindows.Contains(hwnd))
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
                EnsureSessionTopMost(s, true);
                if (s.ReapplyTaskbarHideAtTick > 0 && now >= s.ReapplyTaskbarHideAtTick)
                {
                    s.ReapplyTaskbarHideAtTick = 0;
                    SyncTaskbarVisibility(s, rule, forceReapply: true);
                }

                if (_config.IsBookmarkEnabledForRule(rule))
                {
                    var bmStyle = _config.ResolveBookmarkStyle(rule);
                    string appName = ResolveSessionBookmarkName(s, rule);
                    bookmarkRequests.Add(new BookmarkRenderRequest(
                        s.Hwnd, s.Pid, s.ProcessName, appName, s.Edge, rect, monHandle, bmStyle));
                    bookmarkTriggerCandidates.Add(s.Hwnd);
                }
                else if (!isMouseDown)
                {
                    bool touchingStrip = IsCursorTouchingHiddenStrip(s, rule, cursor, rect, mon);
                    if (!touchingStrip)
                    {
                        s.ManualHideSuppressUntilClear = false;
                    }
                    else if (!s.ManualHideSuppressUntilClear)
                    {
                        s.MouseOutsideSinceTick = 0;
                        StartSlideAnimation(s, rule, toVisible: true);
                        anyAnimating = true;
                    }
                }
            }
        }

        foreach (var h in deadHandles)
            _sessions.Remove(h);

        bool effectiveBookmarkTopmost = _bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost;
        _bookmarkManager.SyncBookmarks(bookmarkRequests, _config.Personalization, IsPaused, fullscreenMon, effectiveBookmarkTopmost);

        if (bookmarkTriggerCandidates.Count > 0)
        {
            var triggered = _bookmarkManager.EvaluateTriggeredTargets(
                bookmarkTriggerCandidates,
                _config.Bookmark.TriggerMode,
                _config.Bookmark.HoverDelayMs,
                cursor,
                isMouseDown,
                now,
                effectiveBookmarkTopmost);

            foreach (IntPtr targetHwnd in triggered)
            {
                if (_sessions.TryGetValue(targetHwnd, out var s) && s.State == DockState.Hidden)
                {
                    var rule = GetRuleForSession(s);
                    s.ManualPinHold = _config.Bookmark.TriggerMode == BookmarkTriggerMode.Click;
                    s.ManualHideSuppressUntilClear = false;
                    s.MouseOutsideSinceTick = 0;
                    StartSlideAnimation(s, rule, toVisible: true);
                    anyAnimating = true;
                    stateChangedFlag = true;
                }
            }
        }

        if (justReleasedMouse)
        {
            MaintainAuxiliaryPopups(now, fullscreenMon, forceImmediate: true);
        }

        _timer.Interval = TimeSpan.FromMilliseconds(anyAnimating ? 14 : 32);

        if (stateChangedFlag)
        {
            StateChanged?.Invoke();
        }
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

        if (fullscreenMon != IntPtr.Zero)
        {
            DemoteAllPromotedPopups();
            return;
        }

        var roots = new Dictionary<IntPtr, string>();
        foreach (var s in _sessions.Values)
        {
            if (s.IsHiddenForFullscreen || s.State is not (DockState.Visible or DockState.SlidingToVisible))
                continue;
            if (NativeMethods.IsWindow(s.Hwnd))
                roots[s.Hwnd] = s.ProcessName;
        }
        foreach (IntPtr h in _pinnedWindows)
        {
            if (roots.ContainsKey(h) || !NativeMethods.IsWindow(h) || !NativeMethods.IsWindowVisible(h))
                continue;
            NativeMethods.GetWindowThreadProcessId(h, out uint pinPid);
            roots[h] = GetProcessExeNameCached(pinPid) ?? string.Empty;
        }

        if (roots.Count == 0)
        {
            DemoteAllPromotedPopups();
            return;
        }

        var rootNames = new HashSet<string>(
            roots.Values.Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var rootSeenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var eligible = new HashSet<IntPtr>();
        var toRaise = new List<(IntPtr Hwnd, bool WasTopMost)>();
        uint selfPid = (uint)Environment.ProcessId;

        // EnumWindows 按 Z-order 自上而下枚举：先遇到主窗口再遇到其弹层，说明弹层被主窗口压在下面
        NativeMethods.EnumWindows((h, _) =>
        {
            if (roots.TryGetValue(h, out string? rootGroup))
            {
                if (NativeMethods.IsWindowVisible(h))
                    rootSeenGroups.Add(rootGroup);
                return true;
            }

            if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h) || _sessions.ContainsKey(h))
                return true;

            int style = NativeMethods.GetWindowLong(h, NativeMethods.GWL_STYLE);
            int ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
            if ((ex & NativeMethods.WS_EX_TRANSPARENT) != 0)
                return true;

            IntPtr owner = NativeMethods.GetWindow(h, NativeMethods.GW_OWNER);
            // 覆盖 Owned 子窗、Popup、ToolWindow、NoActivate 以及无最小化按钮的无边框浮层（如 Qt 表情面板/菜单），
            // 同时排除带标准最小化按钮且无 Owner 的独立主窗口（如多开的独立聊天窗/浏览器新窗口）
            bool hasStandaloneMainChrome = owner == IntPtr.Zero &&
                                           (style & NativeMethods.WS_MINIMIZEBOX) != 0 &&
                                           (ex & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) == 0;
            bool popupLike =
                owner != IntPtr.Zero ||
                ((uint)style & NativeMethods.WS_POPUP) != 0 ||
                (ex & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0 ||
                (style & NativeMethods.WS_CAPTION) == 0;

            if (!popupLike || hasStandaloneMainChrome)
                return true;

            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            string? name = GetProcessExeNameCached(pid);
            bool ownedByManagedRoot = owner != IntPtr.Zero && roots.Keys.Any(r => IsOwnedByWindow(h, r));
            if (!ownedByManagedRoot && (string.IsNullOrEmpty(name) || !rootNames.Contains(name)))
                return true;

            if (!NativeMethods.GetWindowRect(h, out var r) || r.Width < 8 || r.Height < 8)
                return true;
            if (NativeMethods.IsSystemIgnoredClass(NativeMethods.GetWindowClass(h)) || NativeMethods.IsWindowCloaked(h))
                return true;

            eligible.Add(h);
            bool isTop = (ex & NativeMethods.WS_EX_TOPMOST) != 0;
            bool belowRoot = !string.IsNullOrEmpty(name) && rootSeenGroups.Contains(name);
            if (!isTop || belowRoot || (ownedByManagedRoot && rootSeenGroups.Count > 0))
            {
                toRaise.Add((h, isTop));
            }
            return true;
        }, IntPtr.Zero);

        // 逆序提升（从较底层的弹层到较顶层的二级菜单），严格保持多级弹出层原本的相对前后顺序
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

    private bool IsCursorInteractingWithSession(
        DockedSession s,
        NativeMethods.POINT cursor,
        NativeMethods.RECT winRect,
        IntPtr hoverRootHwnd,
        uint hoverPid)
    {
        if (winRect.Contains(cursor, inflate: 2))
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

    private bool IsCursorTouchingHiddenStrip(
        DockedSession s,
        BindTargetRule? rule,
        NativeMethods.POINT cursor,
        NativeMethods.RECT winRect,
        NativeMethods.RECT mon)
    {
        int peek = GetEffectivePeek(rule);
        int triggerThickness = Math.Max(peek + 1, 4);
        return s.Edge switch
        {
            DockEdge.Right =>
                cursor.X >= mon.Right - triggerThickness && cursor.X <= mon.Right + 2 &&
                cursor.Y >= winRect.Top && cursor.Y <= winRect.Bottom,
            DockEdge.Left =>
                cursor.X >= mon.Left - 2 && cursor.X <= mon.Left + triggerThickness &&
                cursor.Y >= winRect.Top && cursor.Y <= winRect.Bottom,
            DockEdge.Top =>
                cursor.Y >= mon.Top - 2 && cursor.Y <= mon.Top + triggerThickness &&
                cursor.X >= winRect.Left && cursor.X <= winRect.Right,
            DockEdge.Bottom =>
                cursor.Y >= mon.Bottom - triggerThickness && cursor.Y <= mon.Bottom + 2 &&
                cursor.X >= winRect.Left && cursor.X <= winRect.Right,
            _ => false
        };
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
        if ((style & NativeMethods.WS_MAXIMIZE) != 0 && (style & NativeMethods.WS_CAPTION) != 0)
            return false;

        monHandle = NativeMethods.MonitorFromWindow(root, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var monBounds = NativeMethods.GetMonitorBounds(root);
        if (monHandle == IntPtr.Zero || monBounds == null || !NativeMethods.GetWindowRect(root, out var fgRect))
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

    private void StartSlideAnimation(DockedSession s, BindTargetRule? rule, bool toVisible)
    {
        if (!NativeMethods.GetWindowRect(s.Hwnd, out var rect))
            return;
        if (!TryGetDockAreas(s.Hwnd, out var work, out var mon)) return;

        int w = s.DockWidth > 0 ? s.DockWidth : rect.Width;
        int h = s.DockHeight > 0 ? s.DockHeight : rect.Height;

        EnsureSessionTopMost(s, true);

        if (toVisible)
        {
            // 滑出展开前仅抢占一次置顶顺序，保证盖过其它置顶窗口；动画帧内不再重复刷 Z-order
            SetTopMostFlag(s.Hwnd, true);
        }

        var (endX, endY) = ComputeTargetPosition(s.Edge, rule, work, mon, rect, w, h, toVisible);

        if (_config.AnimationDurationMs <= 0)
        {
            MoveWindowNoActivate(s.Hwnd, endX, endY, NativeMethods.HWND_TOPMOST);
            s.State = toVisible ? DockState.Visible : DockState.Hidden;
            if (s.State == DockState.Hidden && _config.IsBookmarkEnabledForRule(rule))
                _bookmarkManager.MarkSuppressHoverUntilLeave(s.Hwnd);
            StateChanged?.Invoke();
            return;
        }

        s.AnimStartTick = Environment.TickCount64;
        s.AnimStartX = rect.Left;
        s.AnimStartY = rect.Top;
        s.AnimEndX = endX;
        s.AnimEndY = endY;
        s.State = toVisible ? DockState.SlidingToVisible : DockState.SlidingToHidden;
        _timer.Interval = TimeSpan.FromMilliseconds(14);
        StateChanged?.Invoke();
    }

    private bool StepAnimation(DockedSession s, long now)
    {
        int duration = Math.Max(1, _config.AnimationDurationMs);
        double t = Math.Clamp((double)(now - s.AnimStartTick) / duration, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);

        int curX = s.AnimStartX + (int)Math.Round((s.AnimEndX - s.AnimStartX) * eased);
        int curY = s.AnimStartY + (int)Math.Round((s.AnimEndY - s.AnimStartY) * eased);

        MoveWindowNoActivate(s.Hwnd, curX, curY, NativeMethods.HWND_TOPMOST);

        if (t >= 1.0)
        {
            s.State = s.State == DockState.SlidingToVisible ? DockState.Visible : DockState.Hidden;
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
        int peek = GetEffectiveHiddenPeek(rule);
        int gap = GetEffectiveGap(rule);
        int clampedY = Math.Clamp(currentRect.Top, work.Top, Math.Max(work.Top, work.Bottom - Math.Min(height, 80)));
        int clampedX = Math.Clamp(currentRect.Left, work.Left, Math.Max(work.Left, work.Right - Math.Min(width, 80)));

        return edge switch
        {
            DockEdge.Right => (visible ? work.Right - width - gap : mon.Right - peek, clampedY),
            DockEdge.Left => (visible ? work.Left + gap : mon.Left - width + peek, clampedY),
            DockEdge.Top => (clampedX, visible ? work.Top + gap : mon.Top - height + peek),
            DockEdge.Bottom => (clampedX, visible ? work.Bottom - height - gap : mon.Bottom - peek),
            _ => (currentRect.Left, currentRect.Top)
        };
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

    private static bool IsFarFromAllEdges(NativeMethods.RECT rect, NativeMethods.RECT work, int unsnap) =>
        rect.Left > work.Left + unsnap &&
        rect.Right < work.Right - unsnap &&
        rect.Top > work.Top + unsnap &&
        rect.Bottom < work.Bottom - unsnap;

    private void SyncBookmarksImmediate(IntPtr fullscreenMon)
    {
        if (IsPaused)
        {
            _bookmarkManager.DestroyAll();
            return;
        }

        var list = new List<BookmarkRenderRequest>();
        foreach (var s in _sessions.Values)
        {
            if (s.State != DockState.Hidden || s.IsHiddenForFullscreen || s.Edge == DockEdge.None)
                continue;
            if (!NativeMethods.IsWindow(s.Hwnd) || !NativeMethods.GetWindowRect(s.Hwnd, out var rect))
                continue;

            var rule = GetRuleForSession(s);
            if (!_config.IsBookmarkEnabledForRule(rule))
                continue;

            IntPtr monHandle = NativeMethods.MonitorFromWindow(s.Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monHandle == IntPtr.Zero) continue;

            list.Add(new BookmarkRenderRequest(
                s.Hwnd,
                s.Pid,
                s.ProcessName,
                ResolveSessionBookmarkName(s, rule),
                s.Edge,
                rect,
                monHandle,
                _config.ResolveBookmarkStyle(rule)));
        }

        _bookmarkManager.SyncBookmarks(
            list,
            _config.Personalization,
            IsPaused,
            fullscreenMon,
            _bookmarkTopmostPreviewOverride ?? _config.Bookmark.IsBookmarkTopmost);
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

    private void ScanMatchingWindows()
    {
        if (_config.Targets.All(t => !t.Enabled))
            return;

        uint selfPid = (uint)Environment.ProcessId;
        bool addedAny = false;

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
            if (NativeMethods.IsSystemIgnoredClass(cls))
                return true;

            if (!NativeMethods.GetWindowRect(hWnd, out var r) || r.Width < 100 || r.Height < 80)
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            string? procName = GetProcessExeNameCached(pid);
            if (string.IsNullOrWhiteSpace(procName))
                return true;

            string title = NativeMethods.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title))
                return true;

            var matched = FindMatchingRule(procName, cls, title, r.Width);
            if (matched != null)
            {
                _sessions[hWnd] = new DockedSession
                {
                    Hwnd = hWnd,
                    Pid = pid,
                    ProcessName = procName,
                    RuleId = matched.Id,
                    DisplayName = matched.DisplayName
                };
                addedAny = true;
            }
            return true;
        }, IntPtr.Zero);

        if (addedAny)
        {
            StateChanged?.Invoke();
        }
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
        NativeMethods.SetWindowPos(
            hWnd,
            topMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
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

    private static void MoveWindowNoActivate(IntPtr hWnd, int x, int y, IntPtr insertAfter)
    {
        NativeMethods.SetWindowPos(
            hWnd,
            insertAfter,
            x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING |
            KeepZIfAlreadyTopMost(hWnd, insertAfter));
    }

    private static void ResizeAndMoveWindowNoActivate(IntPtr hWnd, int x, int y, int width, int height, IntPtr insertAfter)
    {
        NativeMethods.SetWindowPos(
            hWnd,
            insertAfter,
            x, y, width, height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING |
            KeepZIfAlreadyTopMost(hWnd, insertAfter));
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
                }
            }
            return true;
        }, IntPtr.Zero);

        if (_standaloneTaskbarHidden.Count > 0)
        {
            var toRestore = _standaloneTaskbarHidden.Where(h => !wanted.Contains(h)).ToList();
            foreach (IntPtr h in toRestore)
            {
                _standaloneTaskbarHidden.Remove(h);
                if (NativeMethods.IsWindow(h) &&
                    !(_sessions.TryGetValue(h, out var s) && s.IsTaskbarTabHidden))
                {
                    NativeMethods.SetTaskbarIconVisible(h, true);
                }
            }
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        NativeMethods.RestoreHiddenSystemTaskbars();
        _pinOverlayManager.Dispose();
        _bookmarkManager.Dispose();
        RestoreAllStandaloneTaskbarIcons();
        RestoreAllWindows(removeTopMost: true, keepPinned: false);
    }
}
