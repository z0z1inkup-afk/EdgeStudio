using System.Runtime.InteropServices;

namespace SteamEdgeHide;

internal sealed record BookmarkRenderRequest(
    IntPtr TargetHwnd,
    uint Pid,
    string ProcessName,
    string AppName,
    DockEdge Edge,
    NativeMethods.RECT WindowRect,
    IntPtr MonitorHandle,
    BookmarkStyleSettings Style);

/// <summary>
/// 贴边隐藏「边缘书签」管理器：
/// - 基于原生 WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW 窗口实现，不抢焦点、不入 Alt+Tab 与任务栏；
/// - 使用系统原生 gdiplus.dll Flat API 进行 32bpp PARGB 抗锯齿圆角、图标与微软雅黑文字绘制；
/// - 自动按显示器工作区避让任务栏并执行同边多窗防重叠排布。
/// </summary>
internal sealed class EdgeBookmarkManager : IDisposable
{
    private const string BookmarkClassName = "EdgeStudio_Bookmark_Wnd";

    private static bool s_classRegistered;
    private static readonly Dictionary<IntPtr, EdgeBookmarkManager> s_hwndToManager = [];
    private static NativeMethods.WndProcDelegate? s_wndProcDelegate;
    private static IntPtr s_gdiplusToken;
    private static bool s_gdiplusInitialized;

    private sealed class BookmarkEntry
    {
        public IntPtr TargetHwnd;
        public IntPtr BookmarkHwnd;
        public IntPtr TooltipHwnd;
        public string LastTipText = "";
        public int X, Y, Width, Height;
        public string LastRenderKey = "";
        public bool IsShown;
        public bool IsHovered;
        public bool IsPressedInside;
        public bool SuppressHoverUntilLeave;
        public long HoverSinceTick;
        public DockEdge Edge;
        public IntPtr MonitorHandle;
        public bool? AppliedTopmost;
    }

    private readonly Dictionary<IntPtr, BookmarkEntry> _entries = [];
    private readonly Queue<IntPtr> _pendingClickHwnds = [];
    private readonly object _clickLock = new();

    public EdgeBookmarkManager()
    {
        EnsureGdiPlusInitialized();
        EnsureClassRegistered();
    }

    private static void EnsureGdiPlusInitialized()
    {
        if (s_gdiplusInitialized) return;
        var input = new GdiPlusStartupInput { GdiplusVersion = 1 };
        if (GdiplusStartup(out s_gdiplusToken, ref input, IntPtr.Zero) == 0)
        {
            s_gdiplusInitialized = true;
        }
    }

    private static void EnsureClassRegistered()
    {
        if (s_classRegistered) return;
        s_wndProcDelegate = StaticBookmarkWndProc;
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProcDelegate),
            hInstance = hInst,
            lpszClassName = BookmarkClassName
        };
        NativeMethods.RegisterClassExW(ref wc);
        s_classRegistered = true;
    }

    private static IntPtr StaticBookmarkWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (s_hwndToManager.TryGetValue(hWnd, out var mgr))
        {
            return mgr.HandleWndProc(hWnd, msg, wParam, lParam);
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        BookmarkEntry? entry = null;
        foreach (var kv in _entries.Values)
        {
            if (kv.BookmarkHwnd == hWnd)
            {
                entry = kv;
                break;
            }
        }

        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return new IntPtr(NativeMethods.MA_NOACTIVATE);

            case NativeMethods.WM_SETCURSOR:
                if (entry != null)
                {
                    IntPtr hand = NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(NativeMethods.IDC_HAND));
                    if (hand != IntPtr.Zero)
                    {
                        NativeMethods.SetCursor(hand);
                        return new IntPtr(1);
                    }
                }
                break;

            case NativeMethods.WM_MOUSEMOVE:
                if (entry != null)
                {
                    var tme = new NativeMethods.TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<NativeMethods.TRACKMOUSEEVENT>(),
                        dwFlags = NativeMethods.TME_LEAVE,
                        hwndTrack = hWnd,
                        dwHoverTime = 0
                    };
                    NativeMethods.TrackMouseEvent(ref tme);

                    if (!entry.IsHovered)
                    {
                        entry.IsHovered = true;
                        entry.HoverSinceTick = Environment.TickCount64;
                        entry.LastRenderKey = "";
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSELEAVE:
                if (entry != null)
                {
                    entry.IsHovered = false;
                    entry.IsPressedInside = false;
                    entry.SuppressHoverUntilLeave = false;
                    entry.HoverSinceTick = 0;
                    entry.LastRenderKey = "";
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
                if (entry != null)
                {
                    entry.IsPressedInside = true;
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONUP:
                if (entry != null)
                {
                    bool wasPressed = entry.IsPressedInside;
                    entry.IsPressedInside = false;
                    if (wasPressed && NativeMethods.GetClientRect(hWnd, out var rc))
                    {
                        int lx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                        int ly = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                        if (lx >= rc.Left && lx <= rc.Right && ly >= rc.Top && ly <= rc.Bottom)
                        {
                            lock (_clickLock)
                            {
                                _pendingClickHwnds.Enqueue(entry.TargetHwnd);
                            }
                        }
                    }
                }
                return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void MarkSuppressHoverUntilLeave(IntPtr targetHwnd)
    {
        if (_entries.TryGetValue(targetHwnd, out var entry))
        {
            entry.SuppressHoverUntilLeave = true;
            entry.HoverSinceTick = 0;
        }
    }

    public List<IntPtr> DrainClickedTargets()
    {
        var list = new List<IntPtr>();
        lock (_clickLock)
        {
            while (_pendingClickHwnds.Count > 0)
            {
                list.Add(_pendingClickHwnds.Dequeue());
            }
        }
        return list;
    }

    /// <summary>
    /// 评估需要触发唤出的书签目标（同时兼顾悬停延迟防误触与点击唤出）。
    /// </summary>
    public List<IntPtr> EvaluateTriggeredTargets(
        IReadOnlyCollection<IntPtr> activeTargets,
        BookmarkTriggerMode triggerMode,
        int hoverDelayMs,
        NativeMethods.POINT cursor,
        bool isMouseDown,
        long nowTick,
        bool isBookmarkTopmost = true)
    {
        var triggered = new List<IntPtr>();

        var clicked = DrainClickedTargets();
        foreach (IntPtr hwnd in clicked)
        {
            if (activeTargets.Contains(hwnd) && !triggered.Contains(hwnd))
            {
                triggered.Add(hwnd);
            }
        }

        foreach (IntPtr targetHwnd in activeTargets)
        {
            if (!_entries.TryGetValue(targetHwnd, out var entry) || !entry.IsShown)
                continue;

            bool occluded = !isBookmarkTopmost && NativeMethods.WindowFromPoint(cursor) != entry.BookmarkHwnd;

            if (triggerMode == BookmarkTriggerMode.Click)
            {
                if (!isBookmarkTopmost && !isMouseDown && occluded && IsCursorOnBookmarkScreenEdge(entry, cursor))
                {
                    NativeMethods.SetWindowPos(
                        entry.BookmarkHwnd,
                        IntPtr.Zero,
                        0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                }
                continue;
            }

            var bounds = new NativeMethods.RECT
            {
                Left = entry.X,
                Top = entry.Y,
                Right = entry.X + entry.Width,
                Bottom = entry.Y + entry.Height
            };
            bool cursorInside = occluded
                ? IsCursorOnBookmarkScreenEdge(entry, cursor)
                : bounds.Contains(cursor);

            if (!cursorInside)
            {
                if (entry.IsHovered)
                {
                    entry.IsHovered = false;
                    entry.LastRenderKey = "";
                }
                entry.SuppressHoverUntilLeave = false;
                entry.HoverSinceTick = 0;
                continue;
            }

            if (!entry.IsHovered)
            {
                entry.IsHovered = true;
                entry.LastRenderKey = "";
            }

            if (isMouseDown || entry.SuppressHoverUntilLeave)
                continue;

            if (entry.HoverSinceTick == 0)
            {
                entry.HoverSinceTick = nowTick;
                continue;
            }

            if (nowTick - entry.HoverSinceTick >= hoverDelayMs && !triggered.Contains(targetHwnd))
            {
                triggered.Add(targetHwnd);
            }
        }

        return triggered;
    }

    private static bool IsCursorOnBookmarkScreenEdge(BookmarkEntry entry, NativeMethods.POINT cursor)
    {
        const int edgeBand = 2;
        return entry.Edge switch
        {
            DockEdge.Left => cursor.X <= entry.X + edgeBand && cursor.Y >= entry.Y && cursor.Y <= entry.Y + entry.Height,
            DockEdge.Right => cursor.X >= entry.X + entry.Width - edgeBand && cursor.Y >= entry.Y && cursor.Y <= entry.Y + entry.Height,
            DockEdge.Top => cursor.Y <= entry.Y + edgeBand && cursor.X >= entry.X && cursor.X <= entry.X + entry.Width,
            DockEdge.Bottom => cursor.Y >= entry.Y + entry.Height - edgeBand && cursor.X >= entry.X && cursor.X <= entry.X + entry.Width,
            _ => false
        };
    }

    public void ApplyTopmostState(bool isTopmost)
    {
        foreach (var entry in _entries.Values)
        {
            if (entry.BookmarkHwnd == IntPtr.Zero || !NativeMethods.IsWindow(entry.BookmarkHwnd))
                continue;

            if (entry.IsShown || entry.AppliedTopmost != isTopmost)
            {
                ApplyBookmarkZOrder(entry, isTopmost);
            }
        }
    }

    private static void ApplyBookmarkZOrder(BookmarkEntry entry, bool isTopmost)
    {
        IntPtr insertAfter = isTopmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING;
        NativeMethods.SetWindowPos(entry.BookmarkHwnd, insertAfter, 0, 0, 0, 0, flags);
        if (entry.TooltipHwnd != IntPtr.Zero && NativeMethods.IsWindow(entry.TooltipHwnd))
        {
            NativeMethods.SetWindowPos(entry.TooltipHwnd, insertAfter, 0, 0, 0, 0, flags);
        }
        entry.AppliedTopmost = isTopmost;
    }

    public void SyncBookmarks(
        IReadOnlyList<BookmarkRenderRequest> requests,
        PersonalizationSettings personalization,
        bool isPaused,
        IntPtr activeFullscreenMonitor,
        bool isBookmarkTopmost = true)
    {
        if (isPaused || requests.Count == 0)
        {
            DestroyAll();
            return;
        }

        var wanted = new HashSet<IntPtr>();
        var visibleRequests = new List<BookmarkRenderRequest>(requests.Count);
        foreach (var req in requests)
        {
            if (req.TargetHwnd == IntPtr.Zero ||
                !NativeMethods.IsWindow(req.TargetHwnd) ||
                req.Edge == DockEdge.None)
            {
                continue;
            }

            if (activeFullscreenMonitor != IntPtr.Zero && req.MonitorHandle == activeFullscreenMonitor)
                continue;

            wanted.Add(req.TargetHwnd);
            visibleRequests.Add(req);
        }

        var stale = _entries.Keys.Where(h => !wanted.Contains(h)).ToList();
        foreach (IntPtr h in stale)
        {
            RemoveEntry(h);
        }

        if (visibleRequests.Count == 0)
            return;

        bool isDark = ThemeManager.ResolveIsDark(personalization);
        var (accentR, accentG, accentB) = ThemeManager.ResolveAccentRgb(personalization);

        // 按 (MonitorHandle, Edge) 分组执行防重叠布局
        var groups = visibleRequests.GroupBy(r => (r.MonitorHandle, r.Edge));
        foreach (var group in groups)
        {
            LayoutAndRenderGroup(group.Key.MonitorHandle, group.Key.Edge, group.ToList(), isDark, (accentR, accentG, accentB), isBookmarkTopmost);
        }
    }

    private void LayoutAndRenderGroup(
        IntPtr monitorHandle,
        DockEdge edge,
        List<BookmarkRenderRequest> items,
        bool isDark,
        (byte R, byte G, byte B) themeAccent,
        bool isBookmarkTopmost)
    {
        var areas = NativeMethods.GetMonitorAreas(monitorHandle);
        if (areas == null) return;

        var work = areas.Value.WorkArea;
        uint dpi = NativeMethods.GetMonitorDpi(monitorHandle);
        double scale = Math.Max(1.0, dpi / 96.0);

        bool horizontalEdge = edge is DockEdge.Top or DockEdge.Bottom;
        int edgeMargin = (int)Math.Round(8 * scale);
        int itemGap = (int)Math.Round(6 * scale);
        int alignInset = (int)Math.Round(4 * scale);

        int spanStart = (horizontalEdge ? work.Left : work.Top) + edgeMargin;
        int spanEnd = (horizontalEdge ? work.Right : work.Bottom) - edgeMargin;
        int availableSpan = Math.Max(40, spanEnd - spanStart);

        var rawLayouts = new List<(BookmarkRenderRequest Req, int W, int H, int Desired)>(items.Count);
        int totalLength = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var (lw, lh) = items[i].Style.ResolveDimensions(edge);
            int pw = Math.Max(22, (int)Math.Round(lw * scale));
            int ph = Math.Max(22, (int)Math.Round(lh * scale));
            totalLength += (horizontalEdge ? pw : ph) + (i > 0 ? itemGap : 0);
            rawLayouts.Add((items[i], pw, ph, 0));
        }

        // 若同一边缘堆叠过多导致超出工作区，则等比收缩长度避免截断
        if (totalLength > availableSpan && rawLayouts.Count > 0)
        {
            int usable = Math.Max(rawLayouts.Count * 24, availableSpan - itemGap * (rawLayouts.Count - 1));
            int rawLengths = Math.Max(1, totalLength - itemGap * (rawLayouts.Count - 1));
            double ratio = (double)usable / rawLengths;
            for (int i = 0; i < rawLayouts.Count; i++)
            {
                var cur = rawLayouts[i];
                if (horizontalEdge)
                    cur.W = Math.Max((int)Math.Round(26 * scale), (int)Math.Floor(cur.W * ratio));
                else
                    cur.H = Math.Max((int)Math.Round(26 * scale), (int)Math.Floor(cur.H * ratio));
                rawLayouts[i] = cur;
            }
        }

        for (int i = 0; i < rawLayouts.Count; i++)
        {
            var cur = rawLayouts[i];
            int len = horizontalEdge ? cur.W : cur.H;
            int winStart = horizontalEdge ? cur.Req.WindowRect.Left : cur.Req.WindowRect.Top;
            int winLen = horizontalEdge ? cur.Req.WindowRect.Width : cur.Req.WindowRect.Height;
            int desired = ComputeDesiredAxisPosition(winStart, winLen, len, cur.Req.Style.Alignment, spanStart, spanEnd, alignInset);
            cur.Desired = desired;
            rawLayouts[i] = cur;
        }

        // 稳定排序：优先按目标对齐后的基准坐标升序，再按窗口原坐标与句柄作 tie-breaker
        rawLayouts.Sort((a, b) =>
        {
            int cmp = a.Desired.CompareTo(b.Desired);
            if (cmp != 0) return cmp;
            int posA = horizontalEdge ? a.Req.WindowRect.Left : a.Req.WindowRect.Top;
            int posB = horizontalEdge ? b.Req.WindowRect.Left : b.Req.WindowRect.Top;
            cmp = posA.CompareTo(posB);
            return cmp != 0 ? cmp : a.Req.TargetHwnd.ToInt64().CompareTo(b.Req.TargetHwnd.ToInt64());
        });

        var packedSpecs = new (int Desired, int Length)[rawLayouts.Count];
        for (int i = 0; i < rawLayouts.Count; i++)
        {
            packedSpecs[i] = (rawLayouts[i].Desired, horizontalEdge ? rawLayouts[i].W : rawLayouts[i].H);
        }
        int[] positions = PackAxisPositions(packedSpecs, spanStart, spanEnd, itemGap);

        for (int i = 0; i < rawLayouts.Count; i++)
        {
            var req = rawLayouts[i].Req;
            int pw = rawLayouts[i].W;
            int ph = rawLayouts[i].H;
            int x, y;
            switch (edge)
            {
                case DockEdge.Left:
                    x = work.Left;
                    y = positions[i];
                    break;
                case DockEdge.Right:
                    x = work.Right - pw;
                    y = positions[i];
                    break;
                case DockEdge.Top:
                    x = positions[i];
                    y = work.Top;
                    break;
                case DockEdge.Bottom:
                    x = positions[i];
                    y = work.Bottom - ph;
                    break;
                default:
                    continue;
            }

            ApplyBookmarkEntry(req, x, y, pw, ph, scale, isDark, themeAccent, isBookmarkTopmost);
        }
    }

    internal static int ComputeDesiredAxisPosition(
        int winStart,
        int winLength,
        int bookmarkLength,
        BookmarkAlignment alignment,
        int spanStart,
        int spanEnd,
        int alignInset)
    {
        int inset = winLength >= bookmarkLength + alignInset * 2 ? alignInset : 0;
        int raw = alignment switch
        {
            BookmarkAlignment.Center => winStart + (winLength - bookmarkLength) / 2,
            BookmarkAlignment.End => winStart + winLength - bookmarkLength - inset,
            _ => winStart + inset
        };
        return Math.Clamp(raw, spanStart, Math.Max(spanStart, spanEnd - bookmarkLength));
    }

    internal static int[] PackAxisPositions(
        IReadOnlyList<(int Desired, int Length)> sortedItems,
        int spanStart,
        int spanEnd,
        int itemGap)
    {
        var positions = new int[sortedItems.Count];
        if (sortedItems.Count == 0)
            return positions;

        for (int i = 0; i < sortedItems.Count; i++)
        {
            int len = sortedItems[i].Length;
            int pos = Math.Clamp(sortedItems[i].Desired, spanStart, Math.Max(spanStart, spanEnd - len));
            if (i > 0)
            {
                int minPos = positions[i - 1] + sortedItems[i - 1].Length + itemGap;
                if (pos < minPos)
                    pos = minPos;
            }
            positions[i] = pos;
        }

        int lastIdx = sortedItems.Count - 1;
        int lastLen = sortedItems[lastIdx].Length;
        if (positions[lastIdx] + lastLen > spanEnd)
        {
            positions[lastIdx] = Math.Max(spanStart, spanEnd - lastLen);
            for (int i = lastIdx - 1; i >= 0; i--)
            {
                int maxPos = positions[i + 1] - itemGap - sortedItems[i].Length;
                if (positions[i] > maxPos)
                    positions[i] = Math.Max(spanStart, maxPos);
            }
        }

        return positions;
    }

    private void ApplyBookmarkEntry(
        BookmarkRenderRequest req,
        int x,
        int y,
        int width,
        int height,
        double scale,
        bool isDark,
        (byte R, byte G, byte B) themeAccent,
        bool isBookmarkTopmost)
    {
        if (!_entries.TryGetValue(req.TargetHwnd, out var entry))
        {
            IntPtr bmHwnd = CreateBookmarkWindow(isBookmarkTopmost);
            if (bmHwnd == IntPtr.Zero) return;
            IntPtr tipHwnd = CreateTooltipWindow(bmHwnd, isBookmarkTopmost);
            entry = new BookmarkEntry
            {
                TargetHwnd = req.TargetHwnd,
                BookmarkHwnd = bmHwnd,
                TooltipHwnd = tipHwnd,
                AppliedTopmost = isBookmarkTopmost
            };
            _entries[req.TargetHwnd] = entry;
            s_hwndToManager[bmHwnd] = this;
        }

        entry.Edge = req.Edge;
        entry.MonitorHandle = req.MonitorHandle;

        var visual = AppIconColorExtractor.GetVisual(req.TargetHwnd, req.Pid, req.ProcessName);
        var (bgR, bgG, bgB, textR, textG, textB, barR, barG, barB) =
            ResolveColors(req.Style, visual, isDark, themeAccent);

        int opacityPct = entry.IsHovered ? req.Style.HoverOpacityPercent : req.Style.IdleOpacityPercent;
        string renderKey = string.Join('|',
            req.AppName,
            req.Edge,
            width,
            height,
            Math.Round(scale, 2),
            bgR, bgG, bgB,
            textR, textG, textB,
            barR, barG, barB,
            opacityPct,
            req.Style.ColorScope,
            req.Style.CornerRadius,
            req.Style.FontSize,
            req.Style.ShowIcon,
            req.Style.ShowName,
            req.Style.SideOrientation,
            entry.IsHovered,
            visual != null);

        bool needRedraw = entry.LastRenderKey != renderKey;
        bool needMove = entry.X != x || entry.Y != y || entry.Width != width || entry.Height != height;

        if (needRedraw)
        {
            RenderLayeredBookmark(
                entry.BookmarkHwnd,
                x, y, width, height,
                scale,
                req,
                visual,
                bgR, bgG, bgB,
                textR, textG, textB,
                barR, barG, barB,
                opacityPct,
                isDark,
                entry.IsHovered);
            entry.X = x;
            entry.Y = y;
            entry.Width = width;
            entry.Height = height;
            entry.LastRenderKey = renderKey;
        }
        else if (needMove)
        {
            NativeMethods.SetWindowPos(
                entry.BookmarkHwnd,
                IntPtr.Zero,
                x, y, 0, 0,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
            entry.X = x;
            entry.Y = y;
        }

        if (needMove || entry.LastTipText != req.AppName)
        {
            UpdateTooltip(entry, req.AppName, width, height);
            entry.LastTipText = req.AppName;
        }

        if (!entry.IsShown)
        {
            NativeMethods.ShowWindow(entry.BookmarkHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            ApplyBookmarkZOrder(entry, isBookmarkTopmost);
            entry.IsShown = true;
        }
        else if (entry.AppliedTopmost != isBookmarkTopmost)
        {
            ApplyBookmarkZOrder(entry, isBookmarkTopmost);
        }
    }

    public static (byte BgR, byte BgG, byte BgB, byte TextR, byte TextG, byte TextB, byte BarR, byte BarG, byte BarB)
        ResolveColors(
            BookmarkStyleSettings style,
            AppIconColorExtractor.CachedAppVisual? visual,
            bool isDark,
            (byte R, byte G, byte B) themeAccent)
    {
        byte rawR, rawG, rawB;
        switch (style.ColorMode)
        {
            case BookmarkColorMode.CustomColor:
                (rawR, rawG, rawB) = PinBorderSettings.ParseRgb(style.CustomColorHex);
                break;
            case BookmarkColorMode.FollowTheme:
                (rawR, rawG, rawB) = themeAccent;
                break;
            default: // AutoAppColor
                if (visual is { HasDominantColor: true })
                    (rawR, rawG, rawB) = (visual.DominantR, visual.DominantG, visual.DominantB);
                else
                    (rawR, rawG, rawB) = themeAccent;
                break;
        }

        var (barR, barG, barB) = AppIconColorExtractor.BuildAccentBarColor(rawR, rawG, rawB);

        if (style.ColorScope == BookmarkColorScope.AccentBarOnly)
        {
            byte bgR = isDark ? (byte)30 : (byte)252;
            byte bgG = isDark ? (byte)30 : (byte)252;
            byte bgB = isDark ? (byte)36 : (byte)254;
            var (tr, tg, tb) = AppIconColorExtractor.ResolveReadableTextColor(bgR, bgG, bgB);
            return (bgR, bgG, bgB, tr, tg, tb, barR, barG, barB);
        }

        var (softBgR, softBgG, softBgB, txtR, txtG, txtB) =
            AppIconColorExtractor.BuildSoftBookmarkPalette(rawR, rawG, rawB, isDark);
        return (softBgR, softBgG, softBgB, txtR, txtG, txtB, barR, barG, barB);
    }

    private static IntPtr CreateBookmarkWindow(bool isTopmost)
    {
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        uint exStyle = (uint)(
            NativeMethods.WS_EX_LAYERED |
            NativeMethods.WS_EX_TOOLWINDOW |
            NativeMethods.WS_EX_NOACTIVATE |
            (isTopmost ? NativeMethods.WS_EX_TOPMOST : 0));

        return NativeMethods.CreateWindowExW(
            exStyle,
            BookmarkClassName,
            "EdgeStudioBookmark",
            NativeMethods.WS_POPUP,
            0, 0, 1, 1,
            IntPtr.Zero,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);
    }

    private static IntPtr CreateTooltipWindow(IntPtr ownerBookmarkHwnd, bool isTopmost)
    {
        const uint TTS_ALWAYSTIP = 0x01;
        const uint TTS_NOPREFIX = 0x02;
        const uint TTF_SUBCLASS = 0x0010;
        const uint TTM_ADDTOOLW = 0x0432;
        const uint TTM_SETMAXTIPWIDTH = 0x0418;

        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        IntPtr tip = NativeMethods.CreateWindowExW(
            (uint)(NativeMethods.WS_EX_NOACTIVATE | (isTopmost ? NativeMethods.WS_EX_TOPMOST : 0)),
            "tooltips_class32",
            "",
            NativeMethods.WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
            0, 0, 0, 0,
            ownerBookmarkHwnd,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);

        if (tip == IntPtr.Zero) return IntPtr.Zero;

        NativeMethods.SendMessageW(tip, TTM_SETMAXTIPWIDTH, IntPtr.Zero, new IntPtr(320));

        var ti = new TOOLINFOW
        {
            cbSize = (uint)Marshal.SizeOf<TOOLINFOW>(),
            uFlags = TTF_SUBCLASS,
            hwnd = ownerBookmarkHwnd,
            uId = new IntPtr(1),
            rect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 32, Bottom = 32 },
            hinst = hInst,
            lpszText = Marshal.StringToHGlobalUni("")
        };

        try
        {
            IntPtr pTi = Marshal.AllocHGlobal(Marshal.SizeOf<TOOLINFOW>());
            try
            {
                Marshal.StructureToPtr(ti, pTi, false);
                NativeMethods.SendMessageW(tip, TTM_ADDTOOLW, IntPtr.Zero, pTi);
            }
            finally
            {
                Marshal.FreeHGlobal(pTi);
            }
        }
        finally
        {
            if (ti.lpszText != IntPtr.Zero)
                Marshal.FreeHGlobal(ti.lpszText);
        }

        return tip;
    }

    private static void UpdateTooltip(BookmarkEntry entry, string text, int width, int height)
    {
        if (entry.TooltipHwnd == IntPtr.Zero) return;

        const uint TTM_NEWTOOLRECTW = 0x0434;
        const uint TTM_UPDATETIPTEXTW = 0x0439;

        IntPtr textPtr = Marshal.StringToHGlobalUni(text ?? "");
        IntPtr pTi = Marshal.AllocHGlobal(Marshal.SizeOf<TOOLINFOW>());
        try
        {
            var ti = new TOOLINFOW
            {
                cbSize = (uint)Marshal.SizeOf<TOOLINFOW>(),
                hwnd = entry.BookmarkHwnd,
                uId = new IntPtr(1),
                rect = new NativeMethods.RECT { Left = 0, Top = 0, Right = width, Bottom = height },
                hinst = NativeMethods.GetModuleHandleW(null),
                lpszText = textPtr
            };
            Marshal.StructureToPtr(ti, pTi, false);
            NativeMethods.SendMessageW(entry.TooltipHwnd, TTM_NEWTOOLRECTW, IntPtr.Zero, pTi);
            NativeMethods.SendMessageW(entry.TooltipHwnd, TTM_UPDATETIPTEXTW, IntPtr.Zero, pTi);
        }
        finally
        {
            Marshal.FreeHGlobal(pTi);
            Marshal.FreeHGlobal(textPtr);
        }
    }

    private static void RenderLayeredBookmark(
        IntPtr hwnd,
        int screenX,
        int screenY,
        int width,
        int height,
        double scale,
        BookmarkRenderRequest req,
        AppIconColorExtractor.CachedAppVisual? visual,
        byte bgR, byte bgG, byte bgB,
        byte textR, byte textG, byte textB,
        byte barR, byte barG, byte barB,
        int opacityPercent,
        bool isDark,
        bool isHovered)
    {
        if (!s_gdiplusInitialized) return;

        var bih = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hDib = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;

        try
        {
            if (memDc == IntPtr.Zero) return;
            hDib = NativeMethods.CreateDIBSection(memDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bits == IntPtr.Zero) return;

            int stride = width * 4;
            // PixelFormat32bppPARGB = 0xE200B
            if (GdipCreateBitmapFromScan0(width, height, stride, 0xE200B, bits, out IntPtr gdipBmp) == 0 && gdipBmp != IntPtr.Zero)
            {
                try
                {
                    if (GdipGetImageGraphicsContext(gdipBmp, out IntPtr g) == 0 && g != IntPtr.Zero)
                    {
                        try
                        {
                            GdipSetSmoothingMode(g, 4);        // AntiAlias
                            GdipSetInterpolationMode(g, 7);   // HighQualityBicubic
                            GdipSetTextRenderingHint(g, 4);   // TextRenderingHintAntiAlias

                            DrawBookmarkContent(
                                g, width, height, scale, req, visual,
                                bgR, bgG, bgB, textR, textG, textB, barR, barG, barB,
                                opacityPercent, isDark, isHovered);
                        }
                        finally
                        {
                            GdipDeleteGraphics(g);
                        }
                    }
                }
                finally
                {
                    GdipDisposeImage(gdipBmp);
                }
            }

            oldBmp = NativeMethods.SelectObject(memDc, hDib);

            var dstPt = new NativeMethods.POINT { X = screenX, Y = screenY };
            var size = new NativeMethods.SIZE { cx = width, cy = height };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                hwnd, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, NativeMethods.ULW_ALPHA);
        }
        finally
        {
            if (oldBmp != IntPtr.Zero && memDc != IntPtr.Zero)
                NativeMethods.SelectObject(memDc, oldBmp);
            if (hDib != IntPtr.Zero)
                NativeMethods.DeleteObject(hDib);
            if (memDc != IntPtr.Zero)
                NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void DrawBookmarkContent(
        IntPtr g,
        int width,
        int height,
        double scale,
        BookmarkRenderRequest req,
        AppIconColorExtractor.CachedAppVisual? visual,
        byte bgR, byte bgG, byte bgB,
        byte textR, byte textG, byte textB,
        byte barR, byte barG, byte barB,
        int opacityPercent,
        bool isDark,
        bool isHovered)
    {
        float rad = (float)(req.Style.CornerRadius * scale);
        float rTL = req.Edge is DockEdge.Left or DockEdge.Top ? 0f : rad;
        float rTR = req.Edge is DockEdge.Right or DockEdge.Top ? 0f : rad;
        float rBR = req.Edge is DockEdge.Right or DockEdge.Bottom ? 0f : rad;
        float rBL = req.Edge is DockEdge.Left or DockEdge.Bottom ? 0f : rad;

        IntPtr bgPath = CreateDockedRoundedPath(0.5f, 0.5f, width - 1f, height - 1f, rTL, rTR, rBR, rBL);
        if (bgPath == IntPtr.Zero) return;

        try
        {
            byte bgAlpha = (byte)Math.Clamp(Math.Round(opacityPercent / 100.0 * 255.0), 40, 255);
            if (GdipCreateSolidFill(ToArgb(bgAlpha, bgR, bgG, bgB), out IntPtr bgBrush) == 0)
            {
                GdipFillPath(g, bgBrush, bgPath);
                GdipDeleteBrush(bgBrush);
            }

            // 裁剪到书签圆角内绘制侧边高亮色条
            GdipSetClipPath(g, bgPath, 0);
            float barThick = (float)Math.Max(2.0, Math.Round((req.Style.ColorScope == BookmarkColorScope.AccentBarOnly ? 3.5 : 2.5) * scale));
            byte barAlpha = req.Style.ColorScope == BookmarkColorScope.AccentBarOnly
                ? (byte)255
                : (byte)(isHovered ? 235 : 185);
            if (GdipCreateSolidFill(ToArgb(barAlpha, barR, barG, barB), out IntPtr barBrush) == 0)
            {
                switch (req.Edge)
                {
                    case DockEdge.Left:
                        GdipFillRectangle(g, barBrush, 0, 0, barThick, height);
                        break;
                    case DockEdge.Right:
                        GdipFillRectangle(g, barBrush, width - barThick, 0, barThick, height);
                        break;
                    case DockEdge.Top:
                        GdipFillRectangle(g, barBrush, 0, 0, width, barThick);
                        break;
                    case DockEdge.Bottom:
                        GdipFillRectangle(g, barBrush, 0, height - barThick, width, barThick);
                        break;
                }
                GdipDeleteBrush(barBrush);
            }
            GdipResetClip(g);

            // 细微边框增强在不同壁纸上的轮廓清晰度
            byte borderAlpha = isHovered ? (byte)200 : (byte)110;
            byte br = isHovered ? barR : (isDark ? (byte)255 : (byte)0);
            byte bg = isHovered ? barG : (isDark ? (byte)255 : (byte)0);
            byte bb = isHovered ? barB : (isDark ? (byte)255 : (byte)0);
            if (GdipCreatePen1(ToArgb(borderAlpha, br, bg, bb), (float)Math.Max(1.0, scale), 2, out IntPtr pen) == 0)
            {
                GdipDrawPath(g, pen, bgPath);
                GdipDeletePen(pen);
            }
        }
        finally
        {
            GdipDeletePath(bgPath);
        }

        bool isVerticalSide = req.Edge is DockEdge.Left or DockEdge.Right &&
                              req.Style.SideOrientation == BookmarkSideOrientation.Vertical &&
                              req.Style.ShowName;

        bool drawIcon = req.Style.ShowIcon && visual != null;
        bool drawName = req.Style.ShowName && !string.IsNullOrWhiteSpace(req.AppName);

        int padMain = (int)Math.Round(8 * scale);
        int iconSize = (int)Math.Round(Math.Clamp(req.Style.FontSize + 4, 14, 22) * scale);
        int gap = (int)Math.Round(6 * scale);

        if (isVerticalSide)
        {
            int curY = padMain;
            if (drawIcon && visual != null)
            {
                int ix = (width - iconSize) / 2;
                DrawIconPixels(g, visual, ix, curY, iconSize, iconSize);
                curY += iconSize + gap;
            }
            if (drawName)
            {
                DrawVerticalText(
                    g, req.AppName,
                    0, curY, width, Math.Max(10, height - curY - padMain / 2),
                    (float)(req.Style.FontSize * scale),
                    ToArgb(255, textR, textG, textB));
            }
            return;
        }

        // 横向紧凑布局
        if (drawIcon && !drawName && visual != null)
        {
            int ix = (width - iconSize) / 2;
            int iy = (height - iconSize) / 2;
            DrawIconPixels(g, visual, ix, iy, iconSize, iconSize);
            return;
        }

        float barOffset = (float)(3 * scale);
        float leftPad = req.Edge == DockEdge.Left ? padMain + barOffset : padMain;
        float rightPad = req.Edge == DockEdge.Right ? padMain + barOffset : padMain;
        float textLeft = leftPad;

        if (drawIcon && visual != null)
        {
            int ix = (int)Math.Round(leftPad);
            int iy = (height - iconSize) / 2;
            DrawIconPixels(g, visual, ix, iy, iconSize, iconSize);
            textLeft = ix + iconSize + gap;
        }

        if (drawName)
        {
            float textWidth = Math.Max(8f, width - textLeft - rightPad);
            DrawSingleLineText(
                g, req.AppName,
                textLeft, 0f, textWidth, height,
                (float)(req.Style.FontSize * scale),
                ToArgb(255, textR, textG, textB),
                centerAlign: !drawIcon);
        }
    }

    private static void DrawIconPixels(IntPtr g, AppIconColorExtractor.CachedAppVisual visual, int x, int y, int w, int h)
    {
        GCHandle handle = GCHandle.Alloc(visual.IconBgraPixels, GCHandleType.Pinned);
        try
        {
            // PixelFormat32bppARGB = 0x26200A
            if (GdipCreateBitmapFromScan0(
                    visual.IconWidth,
                    visual.IconHeight,
                    visual.IconWidth * 4,
                    0x26200A,
                    handle.AddrOfPinnedObject(),
                    out IntPtr iconBmp) == 0 && iconBmp != IntPtr.Zero)
            {
                try
                {
                    GdipDrawImageRectI(g, iconBmp, x, y, w, h);
                }
                finally
                {
                    GdipDisposeImage(iconBmp);
                }
            }
        }
        finally
        {
            handle.Free();
        }
    }

    private static void DrawSingleLineText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        bool centerAlign)
    {
        if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        try
        {
            if (GdipCreateFont(family, fontSizePx, 1, 2, out IntPtr font) != 0 || font == IntPtr.Zero) // Bold(1), UnitPixel(2)
                return;

            try
            {
                if (GdipCreateStringFormat(0, 0x0804, out IntPtr fmt) != 0 || fmt == IntPtr.Zero)
                    return;

                try
                {
                    GdipSetStringFormatFlags(fmt, 0x1000);       // StringFormatFlagsNoWrap
                    GdipSetStringFormatTrimming(fmt, 3);         // StringTrimmingEllipsisCharacter
                    GdipSetStringFormatAlign(fmt, centerAlign ? 1 : 0); // Center / Near
                    GdipSetStringFormatLineAlign(fmt, 1);        // Vertical Center

                    if (GdipCreateSolidFill(argbColor, out IntPtr brush) == 0 && brush != IntPtr.Zero)
                    {
                        try
                        {
                            var rect = new RectF { X = x, Y = y, Width = w, Height = h };
                            GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
                        }
                        finally
                        {
                            GdipDeleteBrush(brush);
                        }
                    }
                }
                finally
                {
                    GdipDeleteStringFormat(fmt);
                }
            }
            finally
            {
                GdipDeleteFont(font);
            }
        }
        finally
        {
            GdipDeleteFontFamily(family);
        }
    }

    private static void DrawVerticalText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor)
    {
        if (string.IsNullOrEmpty(text) || h < fontSizePx) return;
        if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        try
        {
            if (GdipCreateFont(family, fontSizePx, 1, 2, out IntPtr font) != 0 || font == IntPtr.Zero)
                return;

            try
            {
                if (GdipCreateStringFormat(0, 0x0804, out IntPtr fmt) != 0 || fmt == IntPtr.Zero)
                    return;

                try
                {
                    GdipSetStringFormatFlags(fmt, 0x1000);
                    GdipSetStringFormatAlign(fmt, 1);     // Center
                    GdipSetStringFormatLineAlign(fmt, 1); // Center

                    if (GdipCreateSolidFill(argbColor, out IntPtr brush) == 0 && brush != IntPtr.Zero)
                    {
                        try
                        {
                            float step = fontSizePx * 1.18f;
                            int maxChars = Math.Max(1, (int)Math.Floor(h / step));
                            bool truncated = text.Length > maxChars;
                            int drawCount = truncated ? Math.Max(1, maxChars - 1) : text.Length;

                            float totalH = (truncated ? maxChars : drawCount) * step;
                            float startY = y + Math.Max(0f, (h - totalH) * 0.5f);

                            for (int i = 0; i < drawCount; i++)
                            {
                                string ch = text[i].ToString();
                                var rect = new RectF { X = x, Y = startY + i * step, Width = w, Height = step };
                                GdipDrawString(g, ch, ch.Length, font, ref rect, fmt, brush);
                            }

                            if (truncated && maxChars >= 2)
                            {
                                var rect = new RectF { X = x, Y = startY + drawCount * step, Width = w, Height = step };
                                GdipDrawString(g, "…", 1, font, ref rect, fmt, brush);
                            }
                        }
                        finally
                        {
                            GdipDeleteBrush(brush);
                        }
                    }
                }
                finally
                {
                    GdipDeleteStringFormat(fmt);
                }
            }
            finally
            {
                GdipDeleteFont(font);
            }
        }
        finally
        {
            GdipDeleteFontFamily(family);
        }
    }

    private static IntPtr CreateDockedRoundedPath(
        float x, float y, float w, float h,
        float rTL, float rTR, float rBR, float rBL)
    {
        if (GdipCreatePath(0, out IntPtr path) != 0 || path == IntPtr.Zero)
            return IntPtr.Zero;

        float maxR = MathF.Min(w, h) * 0.48f;
        rTL = Math.Clamp(rTL, 0f, maxR);
        rTR = Math.Clamp(rTR, 0f, maxR);
        rBR = Math.Clamp(rBR, 0f, maxR);
        rBL = Math.Clamp(rBL, 0f, maxR);

        // Top-Left
        if (rTL > 0.5f)
            GdipAddPathArc(path, x, y, rTL * 2f, rTL * 2f, 180f, 90f);
        else
            GdipAddPathLine(path, x, y, x, y);

        // Top-Right
        if (rTR > 0.5f)
            GdipAddPathArc(path, x + w - rTR * 2f, y, rTR * 2f, rTR * 2f, 270f, 90f);
        else
            GdipAddPathLine(path, x + w, y, x + w, y);

        // Bottom-Right
        if (rBR > 0.5f)
            GdipAddPathArc(path, x + w - rBR * 2f, y + h - rBR * 2f, rBR * 2f, rBR * 2f, 0f, 90f);
        else
            GdipAddPathLine(path, x + w, y + h, x + w, y + h);

        // Bottom-Left
        if (rBL > 0.5f)
            GdipAddPathArc(path, x, y + h - rBL * 2f, rBL * 2f, rBL * 2f, 90f, 90f);
        else
            GdipAddPathLine(path, x, y + h, x, y + h);

        GdipClosePathFigure(path);
        return path;
    }

    private static uint ToArgb(byte a, byte r, byte g, byte b) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    private void RemoveEntry(IntPtr targetHwnd)
    {
        if (_entries.Remove(targetHwnd, out var entry))
        {
            if (entry.TooltipHwnd != IntPtr.Zero)
                NativeMethods.DestroyWindow(entry.TooltipHwnd);
            if (entry.BookmarkHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(entry.BookmarkHwnd);
                NativeMethods.DestroyWindow(entry.BookmarkHwnd);
            }
        }
    }

    public void DestroyAll()
    {
        if (_entries.Count == 0) return;
        foreach (var entry in _entries.Values)
        {
            if (entry.TooltipHwnd != IntPtr.Zero)
                NativeMethods.DestroyWindow(entry.TooltipHwnd);
            if (entry.BookmarkHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(entry.BookmarkHwnd);
                NativeMethods.DestroyWindow(entry.BookmarkHwnd);
            }
        }
        _entries.Clear();
    }

    public void Dispose()
    {
        DestroyAll();
    }

    #region Native GDI+ Flat API & Tooltip Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiPlusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TOOLINFOW
    {
        public uint cbSize;
        public uint uFlags;
        public IntPtr hwnd;
        public IntPtr uId;
        public NativeMethods.RECT rect;
        public IntPtr hinst;
        public IntPtr lpszText;
        public IntPtr lParam;
        public IntPtr lpReserved;
    }

    [DllImport("gdiplus.dll")]
    private static extern int GdiplusStartup(out IntPtr token, ref GdiPlusStartupInput input, IntPtr output);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDisposeImage(IntPtr image);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeleteGraphics(IntPtr graphics);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetSmoothingMode(IntPtr graphics, int smoothingMode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetInterpolationMode(IntPtr graphics, int interpolationMode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetTextRenderingHint(IntPtr graphics, int mode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreatePath(int brushMode, out IntPtr path);

    [DllImport("gdiplus.dll")]
    private static extern int GdipAddPathArc(IntPtr path, float x, float y, float width, float height, float startAngle, float sweepAngle);

    [DllImport("gdiplus.dll")]
    private static extern int GdipAddPathLine(IntPtr path, float x1, float y1, float x2, float y2);

    [DllImport("gdiplus.dll")]
    private static extern int GdipClosePathFigure(IntPtr path);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeletePath(IntPtr path);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetClipPath(IntPtr graphics, IntPtr path, int combineMode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipResetClip(IntPtr graphics);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateSolidFill(uint color, out IntPtr brush);

    [DllImport("gdiplus.dll")]
    private static extern int GdipFillPath(IntPtr graphics, IntPtr brush, IntPtr path);

    [DllImport("gdiplus.dll")]
    private static extern int GdipFillRectangle(IntPtr graphics, IntPtr brush, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeleteBrush(IntPtr brush);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreatePen1(uint color, float width, int unit, out IntPtr pen);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDrawPath(IntPtr graphics, IntPtr pen, IntPtr path);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeletePen(IntPtr pen);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    private static extern int GdipCreateFontFamilyFromName(string name, IntPtr fontCollection, out IntPtr fontFamily);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeleteFontFamily(IntPtr fontFamily);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateFont(IntPtr fontFamily, float emSize, int style, int unit, out IntPtr font);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeleteFont(IntPtr font);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateStringFormat(int formatAttributes, ushort language, out IntPtr format);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetStringFormatAlign(IntPtr format, int align);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetStringFormatLineAlign(IntPtr format, int align);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetStringFormatTrimming(IntPtr format, int trimming);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetStringFormatFlags(IntPtr format, int flags);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDeleteStringFormat(IntPtr format);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    private static extern int GdipDrawString(IntPtr graphics, string text, int length, IntPtr font, ref RectF layoutRect, IntPtr stringFormat, IntPtr brush);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDrawImageRectI(IntPtr graphics, IntPtr image, int x, int y, int width, int height);

    #endregion
}
