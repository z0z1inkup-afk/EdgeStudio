using System.Runtime.InteropServices;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

internal sealed record BookmarkRenderRequest(
    IntPtr TargetHwnd,
    uint Pid,
    string ProcessName,
    string AppName,
    DockEdge Edge,
    NativeMethods.RECT WindowRect,
    IntPtr MonitorHandle,
    BookmarkStyleSettings Style,
    string RuleId = "",
    int RuleOrder = 0,
    double? EdgeOffsetPercent = null,
    int? MiniDockSlotOrder = null,
    bool IsActiveLocked = false,
    bool IsPinnedCompare = false,
    bool HasUnreadPulse = false,
    long UnreadPulseStartTick = 0,
    BookmarkSlotState SlotState = BookmarkSlotState.Hidden,
    string ExePath = "",
    bool IsWindowPinned = false,
    int UnreadCount = 0,
    string UnreadSummary = "",
    bool IsMediaPlaying = false,
    bool IsTaskbarHidden = false,
    bool IsTrayHidden = false);

internal sealed record BookmarkContextMenuRequest(
    NativeMethods.POINT ScreenPt,
    IntPtr TargetHwnd,
    string RuleId,
    string AppName,
    uint Pid,
    string ProcessName,
    string ExePath,
    BookmarkSlotState SlotState,
    bool IsPinnedCompare,
    bool IsWindowPinned,
    bool IsTaskbarHidden,
    bool IsTrayHidden,
    DockEdge CurrentEdge,
    int GroupSlotCount,
    bool HasUnread);

internal enum BookmarkInteractionKind
{
    LeftClick,
    MiddleClick,
    ContextPinCompare,
    ContextToggleTopmost,
    ContextToggleTaskbarIcon,
    ContextToggleTrayIcon,
    ContextMenuRequested,
    ContextClearUnread,
    ContextOpenNotificationHistory,
    ContextMoveToLeft,
    ContextMoveToRight,
    ContextMoveToTop,
    ContextMoveToBottom,
    ContextReorderPrev,
    ContextReorderNext,
    ContextUndock,
    ContextOpenRuleSettings,
    ContextOpenQuickPanel,
    QuickButtonClick,
    QuickButtonRightClick,
    QuickOpacityWheel,
    DragOffsetChanged,
    MiniDockOffsetChanged,
    MiniDockReorder,
    WheelSwitch,
    XButtonPeekDown,
    XButtonPeekUp
}

internal sealed record BookmarkInteractionEvent(
    BookmarkInteractionKind Kind,
    IntPtr TargetHwnd = default,
    string RuleId = "",
    double OffsetPercent = 0,
    List<string>? OrderedRuleIds = null,
    IntPtr MonitorHandle = default,
    DockEdge Edge = DockEdge.None,
    int WheelDeltaSign = 0,
    List<IntPtr>? AffectedHwnds = null,
    NativeMethods.RECT AnchorRect = default,
    BookmarkContextMenuRequest? ContextMenuRequest = null);

internal sealed record BookmarkHoverSnapshot(
    IntPtr TargetHwnd,
    string ProcessName,
    string ExePath,
    DockEdge Edge,
    NativeMethods.RECT AnchorRect,
    NativeMethods.RECT DockRect,
    IntPtr MonitorHandle,
    long HoverSinceTick);

/// <summary>
/// 贴边隐藏「边缘书签」管理器：
/// - 支持 MiniDock / LuminousThread 两套形态；
/// - 基于原生分层窗口 + GDI+ Flat API 渲染，零 Win11 专属 API；
/// - 支持三段式按需启停插值动画（Idle / Peek / Expanded）、拖拽调位/调序、底座滚轮切窗与原生右键菜单。
/// </summary>
internal sealed class EdgeBookmarkManager : IDisposable
{
    private const string BookmarkClassName = "EdgeStudio_Bookmark_Wnd";

    private static bool s_classRegistered;
    private static readonly Dictionary<IntPtr, EdgeBookmarkManager> s_hwndToManager = [];
    private static NativeMethods.WndProcDelegate? s_wndProcDelegate;

    /// <summary>
    /// 复用 32bpp 预乘 ARGB 离屏 DIB 缓冲（仅尺寸变化时重建，消除 60fps 动画帧频繁 CreateDIBSection/DeleteObject）。
    /// </summary>
    private sealed class LayeredDibBuffer : IDisposable
    {
        public IntPtr MemDc;
        public IntPtr HDib;
        public IntPtr OldBmp;
        public IntPtr BitsPtr;
        public int Width;
        public int Height;

        public bool Ensure(int width, int height)
        {
            if (width <= 0 || height <= 0) return false;
            if (MemDc != IntPtr.Zero && HDib != IntPtr.Zero && BitsPtr != IntPtr.Zero && Width == width && Height == height)
                return true;

            Dispose();

            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;
            try
            {
                MemDc = NativeMethods.CreateCompatibleDC(screenDc);
                if (MemDc == IntPtr.Zero) return false;

                var bih = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                };

                HDib = NativeMethods.CreateDIBSection(MemDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
                if (HDib == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    Dispose();
                    return false;
                }

                OldBmp = NativeMethods.SelectObject(MemDc, HDib);
                BitsPtr = bits;
                Width = width;
                Height = height;
                return true;
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public void Dispose()
        {
            if (MemDc != IntPtr.Zero)
            {
                if (OldBmp != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(MemDc, OldBmp);
                    OldBmp = IntPtr.Zero;
                }
                if (HDib != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(HDib);
                    HDib = IntPtr.Zero;
                }
                NativeMethods.DeleteDC(MemDc);
                MemDc = IntPtr.Zero;
            }
            BitsPtr = IntPtr.Zero;
            Width = 0;
            Height = 0;
        }
    }

    private sealed class BookmarkEntry
    {
        public IntPtr TargetHwnd;
        public string RuleId = "";
        public string AppName = "";
        public uint Pid;
        public string ProcessName = "";
        public string ExePath = "";
        public BookmarkSlotState SlotState = BookmarkSlotState.Hidden;
        public bool IsWindowPinned;
        public bool IsTaskbarHidden;
        public bool IsTrayHidden;
        public bool HasUnread;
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
        public long LastMouseLeaveTick;
        public float ExpandProgress;
        public float AnimStartProgress;
        public float AnimTargetProgress;
        public long AnimStartTick;
        public int AnimDurationMs;
        public float HoverGlow;
        public DockEdge Edge;
        public IntPtr MonitorHandle;
        public bool? AppliedTopmost;
        public bool IsPinnedCompare;
        public int SpanStart;
        public int SpanEnd;
        public bool IsDragging;
        public NativeMethods.POINT DragStartCursor;
        public int DragStartPos;
        public double? DragTempPercent;
        public DockEdge OriginEdge;
        public DockEdge PreviewEdge;
        public IntPtr PreviewMonitor;
        public DockEdge PendingDropEdge;
        public IntPtr PendingDropMonitor;
        public int DragAnchorX;
        public int DragAnchorY;
        public int DragPreviewX;
        public int DragPreviewY;
        public int DragPreviewW;
        public int DragPreviewH;
        public bool IsShiftReordering;
        public int ReorderPreviewX;
        public int ReorderPreviewY;
        public int ReorderTargetIndex = -1;
        public BookmarkStyleSettings? LastStyle;

        // 复用离屏 DIB + 展示态过阻尼弹簧（仅驱动展示坐标，绝不修改目标锚点计算与持久化）
        public readonly LayeredDibBuffer SurfaceDib = new();
        public bool HasDisplayPos;
        public float DisplayX;
        public float DisplayY;
        public float VelX;
        public float VelY;
        public long LastSpringTick;
        public bool PendingMagneticSnap;
        public bool HasActiveSpringMotion;
    }

    private sealed class MiniDockEntry
    {
        public (IntPtr MonitorHandle, DockEdge Edge) Key;
        public IntPtr DockHwnd;
        public IntPtr BubbleHwnd;
        public int X, Y, Width, Height;
        public int BubbleX, BubbleY, BubbleW, BubbleH;
        public string LastRenderKey = "";
        public string LastBubbleKey = "";
        public bool IsShown;
        public bool BubbleShown;
        public bool IsHovered;
        public int HoveredSlotIndex = -1;
        public bool ShowQuickButton;
        public bool IsQuickButtonHovered;
        public bool PressedQuickButton;
        public int PressedSlotIndex = -1;
        public bool IsPressedInside;
        public long LastMouseLeaveTick;
        public long LastWheelTick;
        public long LastOpacityWheelTick;
        public int LastOpacityWheelPercent;
        public bool? AppliedTopmost;
        public double Scale = 1.0;
        public int SpanStart;
        public int SpanEnd;
        public bool IsDraggingSlot;
        public bool IsDraggingPosition;
        public bool IsShiftReorderMode;
        public int DragStartPos;
        public double? DragTempPercent;
        public DockEdge OriginEdge;
        public DockEdge PreviewEdge;
        public IntPtr PreviewMonitor;
        public DockEdge PendingDropEdge;
        public IntPtr PendingDropMonitor;
        public int DragAnchorX;
        public int DragAnchorY;
        public int DragPreviewX;
        public int DragPreviewY;
        public int DragPreviewW;
        public int DragPreviewH;
        public int DragSourceIndex = -1;
        public int DragInsertIndex = -1;
        public NativeMethods.POINT DragStartCursor;
        public List<BookmarkRenderRequest> CurrentSlots = [];
        public BookmarkStyleSettings LastStyle = new();
        public long HoverSinceTick;
        public int LastHoveredSlotForTimer = -1;
        public IntPtr SuppressHoverTargetHwnd;

        // 复用离屏 DIB + MiniDock 悬停/气泡/落位平滑插值状态
        public readonly LayeredDibBuffer DockDib = new();
        public readonly LayeredDibBuffer BubbleDib = new();
        public float HoverProgress;
        public float HoverStartProgress;
        public float HoverTargetProgress;
        public long HoverAnimStartTick;
        public int HoverAnimDurationMs;
        public int PrevHoveredSlotIndex = -1;
        public int LastTrackedSlotIndex = -1;
        public float SlotHoverBlend = 1f;
        public long SlotAnimStartTick;
        public bool HasActiveHoverAnim;

        public bool HasBubbleDisplayPos;
        public float BubbleDisplayX;
        public float BubbleDisplayY;
        public float BubbleVelX;
        public float BubbleVelY;
        public long BubbleLastSpringTick;
        public byte BubbleAlpha;
        public long BubbleFadeStartTick;
        public bool HasActiveBubbleAnim;

        public bool HasDisplayPos;
        public float DisplayX;
        public float DisplayY;
        public float VelX;
        public float VelY;
        public long LastSpringTick;
        public bool PendingMagneticSnap;
        public bool HasActiveSpringMotion;
    }

    private sealed class SingleQuickButtonEntry
    {
        public (IntPtr MonitorHandle, DockEdge Edge) Key;
        public IntPtr ButtonHwnd;
        public IntPtr BubbleHwnd;
        public int X, Y, Width, Height;
        public int BubbleX, BubbleY;
        public string LastRenderKey = "";
        public string LastBubbleKey = "";
        public bool IsShown;
        public bool BubbleShown;
        public bool IsHovered;
        public bool IsPressed;
        public bool? AppliedTopmost;
        public double Scale = 1.0;
        public long LastWheelTick;
        public long LastOpacityWheelTick;
        public int LastOpacityWheelPercent;
        public readonly LayeredDibBuffer ButtonDib = new();
        public readonly LayeredDibBuffer BubbleDib = new();
    }

    private readonly Dictionary<IntPtr, BookmarkEntry> _entries = [];
    private readonly Dictionary<(IntPtr MonitorHandle, DockEdge Edge), MiniDockEntry> _miniDocks = [];
    private readonly Dictionary<(IntPtr MonitorHandle, DockEdge Edge), SingleQuickButtonEntry> _singleQuickButtons = [];
    private readonly Dictionary<(IntPtr MonitorHandle, DockEdge Edge), List<BookmarkRenderRequest>> _singleGroupOrder = [];
    private readonly Dictionary<IntPtr, long> _hoverSuspendedUntil = [];
    private readonly Queue<BookmarkInteractionEvent> _interactions = [];
    private readonly object _interactLock = new();
    private IntPtr _activeMediaFlyoutTargetHwnd;
    public Func<string, bool>? ShouldSuppressHiddenMediaBubble { get; set; }
    public event Action? PointerActivityRequested;
    private bool _contextMenuOpen;
    private bool _lastIsDark;
    private bool _lastIsBookmarkTopmost = true;
    private BookmarkTriggerMode _lastTriggerMode = BookmarkTriggerMode.ClickAutoHide;
    private LuminousDisplayMode _lastLuminousDisplayMode = LuminousDisplayMode.ExpandedList;
    private (byte R, byte G, byte B) _lastThemeAccent = (37, 99, 235);
    private IntPtr _contextMenuHwnd;
    private readonly LayeredDibBuffer _contextMenuDib = new();
    private BookmarkContextMenuModel? _contextMenuModel;
    private IntPtr _contextMenuTargetHwnd;
    private string _contextMenuRuleId = "";
    private DockEdge _contextMenuEdge = DockEdge.None;
    private NativeMethods.POINT _contextMenuScreenPt;
    private int _contextMenuX, _contextMenuY, _contextMenuW, _contextMenuH;
    private long _contextMenuShownTick;
    private IntPtr _xButtonCapturedHwnd;
    private IntPtr _xButtonTargetHwnd;
    private string _xButtonTargetRuleId = "";

    public bool IsContextMenuOpen => _contextMenuOpen;

    public void DismissContextMenuIfOpen()
    {
        if (_contextMenuOpen)
            CloseContextMenu();
    }

    public EdgeBookmarkManager()
    {
        BookmarkGdiPlus.EnsureInitialized();
        EnsureClassRegistered();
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

    public bool IsBookmarkWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (_contextMenuOpen && hwnd == _contextMenuHwnd) return true;
        return s_hwndToManager.ContainsKey(hwnd);
    }

    public int GetTopmostDockReserveThicknessPx(IntPtr monitorHandle, DockEdge edge)
    {
        if (monitorHandle == IntPtr.Zero || edge == DockEdge.None)
            return 0;

        bool horiz = edge is DockEdge.Top or DockEdge.Bottom;
        if (_miniDocks.TryGetValue((monitorHandle, edge), out var dock) &&
            dock.IsShown &&
            dock.AppliedTopmost != false)
        {
            return horiz ? dock.Height : dock.Width;
        }

        int maxReserve = 0;
        foreach (var entry in _entries.Values)
        {
            if (entry.IsShown &&
                entry.MonitorHandle == monitorHandle &&
                entry.Edge == edge &&
                entry.AppliedTopmost != false &&
                entry.IsPinnedCompare)
            {
                int thickness = horiz ? entry.Height : entry.Width;
                if (thickness > maxReserve) maxReserve = thickness;
            }
        }
        return maxReserve;
    }

    /// <summary>
    /// 清空全部渲染缓存键（用于 GdiFontProvider 异步字体预热完成后触发一次全量重绘）。
    /// </summary>
    public void InvalidateAllRenderCaches()
    {
        foreach (var entry in _entries.Values)
        {
            entry.LastRenderKey = "";
        }
        foreach (var dock in _miniDocks.Values)
        {
            dock.LastRenderKey = "";
            dock.LastBubbleKey = "";
        }
        foreach (var btn in _singleQuickButtons.Values)
        {
            btn.LastRenderKey = "";
            btn.LastBubbleKey = "";
        }
    }

    public bool HasAnyHoveredBookmark()
    {
        foreach (var entry in _entries.Values)
        {
            if (entry.IsShown && entry.IsHovered)
                return true;
        }
        foreach (var dock in _miniDocks.Values)
        {
            if (dock.IsShown && dock.IsHovered)
                return true;
        }
        foreach (var btn in _singleQuickButtons.Values)
        {
            if (btn.IsShown && btn.IsHovered)
                return true;
        }
        return false;
    }

    public bool HasActiveAnimation(long nowTick)
    {
        _ = nowTick;
        foreach (var entry in _entries.Values)
        {
            if (entry.IsDragging || entry.IsShiftReordering)
                return true;
            if (!entry.IsShown) continue;
            if (entry.AnimDurationMs > 0 && MathF.Abs(entry.ExpandProgress - entry.AnimTargetProgress) > 0.005f)
                return true;
            if (entry.HasActiveSpringMotion)
                return true;
        }
        foreach (var dock in _miniDocks.Values)
        {
            if (dock.IsDraggingPosition)
                return true;
            if (!dock.IsShown) continue;
            if (dock.HasActiveHoverAnim || dock.HasActiveBubbleAnim || dock.HasActiveSpringMotion)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 临界阻尼弹簧解析积分（ζ=1.0, ω=24 rad/s），任意帧率下绝对稳定、零过冲。
    /// 收敛判定：|diff| &lt; 0.5px 且 |vel| &lt; 2px/s，收敛后立刻归零停表。
    /// </summary>
    private static bool StepCriticallyDampedSpring(
        ref float current,
        ref float velocity,
        float target,
        float dtSec,
        float omega = 24f)
    {
        float diff = current - target;
        if (MathF.Abs(diff) < 0.5f && MathF.Abs(velocity) < 2.0f)
        {
            current = target;
            velocity = 0f;
            return false;
        }

        float exp = MathF.Exp(-omega * dtSec);
        float c2 = velocity + omega * diff;
        float nextDiff = (diff + c2 * dtSec) * exp;
        float nextVel = (velocity - c2 * omega * dtSec) * exp;
        current = target + nextDiff;
        velocity = nextVel;

        if (MathF.Abs(current - target) < 0.5f && MathF.Abs(velocity) < 2.0f)
        {
            current = target;
            velocity = 0f;
            return false;
        }
        return true;
    }

    private readonly record struct CrossEdgeDragResult(
        IntPtr TargetMonitor,
        DockEdge NearestEdge,
        DockEdge PreviewEdge,
        bool IsSnapped,
        int X,
        int Y,
        int W,
        int H,
        double NearestOffsetPercent);

    private static CrossEdgeDragResult EvaluateCrossEdgeDrag(
        NativeMethods.POINT cur,
        int anchorX,
        int anchorY,
        DockEdge originEdge,
        int currentW,
        int currentH,
        Func<DockEdge, double, (int Pw, int Ph)> measureForEdge)
    {
        IntPtr mon = NativeMethods.MonitorFromPoint(cur, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var areas = NativeMethods.GetMonitorAreas(mon);
        if (areas == null)
        {
            return new CrossEdgeDragResult(mon, originEdge, originEdge, false, cur.X - anchorX, cur.Y - anchorY, currentW, currentH, 0.5);
        }

        var work = areas.Value.WorkArea;
        uint dpi = NativeMethods.GetMonitorDpi(mon);
        double scale = Math.Max(1.0, dpi / 96.0);

        int dLeft = Math.Max(0, cur.X - work.Left);
        int dRight = Math.Max(0, work.Right - cur.X);
        int dTop = Math.Max(0, cur.Y - work.Top);
        int dBottom = Math.Max(0, work.Bottom - cur.Y);

        int dMin = dLeft;
        DockEdge nearestEdge = DockEdge.Left;
        if (dRight < dMin) { dMin = dRight; nearestEdge = DockEdge.Right; }
        if (dTop < dMin) { dMin = dTop; nearestEdge = DockEdge.Top; }
        if (dBottom < dMin) { dMin = dBottom; nearestEdge = DockEdge.Bottom; }

        var (snapW, snapH) = measureForEdge(nearestEdge, scale);
        bool snapHoriz = nearestEdge is DockEdge.Top or DockEdge.Bottom;
        int edgeMargin = (int)Math.Round(12 * scale);
        int spanStart = (snapHoriz ? work.Left : work.Top) + edgeMargin;
        int spanEnd = (snapHoriz ? work.Right : work.Bottom) - edgeMargin;
        int len = snapHoriz ? snapW : snapH;
        int avail = Math.Max(1, spanEnd - spanStart - len);
        int rawPos = (snapHoriz ? cur.X : cur.Y) - len / 2;
        int clampedPos = Math.Clamp(rawPos, spanStart, spanStart + avail);
        double nearestPct = Math.Clamp((double)(clampedPos - spanStart) / avail, 0.0, 1.0);

        int snapThreshold = (int)Math.Round(64 * scale);
        if (dMin <= snapThreshold)
        {
            int sx = nearestEdge switch
            {
                DockEdge.Left => work.Left,
                DockEdge.Right => work.Right - snapW,
                _ => clampedPos
            };
            int sy = nearestEdge switch
            {
                DockEdge.Top => work.Top,
                DockEdge.Bottom => work.Bottom - snapH,
                _ => clampedPos
            };
            return new CrossEdgeDragResult(mon, nearestEdge, nearestEdge, true, sx, sy, snapW, snapH, nearestPct);
        }

        return new CrossEdgeDragResult(
            mon,
            nearestEdge,
            originEdge,
            false,
            cur.X - anchorX,
            cur.Y - anchorY,
            currentW,
            currentH,
            nearestPct);
    }

    private void EnqueueInteraction(BookmarkInteractionEvent ev)
    {
        lock (_interactLock)
        {
            _interactions.Enqueue(ev);
        }
    }

    public List<BookmarkInteractionEvent> DrainInteractions()
    {
        var list = new List<BookmarkInteractionEvent>();
        lock (_interactLock)
        {
            while (_interactions.Count > 0)
            {
                list.Add(_interactions.Dequeue());
            }
        }
        return list;
    }

    private IntPtr HandleWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_contextMenuHwnd != IntPtr.Zero && hWnd == _contextMenuHwnd)
            return HandleContextMenuWndProc(hWnd, msg, wParam, lParam);

        BookmarkEntry? entry = null;
        foreach (var kv in _entries.Values)
        {
            if (kv.BookmarkHwnd == hWnd)
            {
                entry = kv;
                break;
            }
        }

        if (entry != null)
            return HandleSingleBookmarkWndProc(entry, hWnd, msg, wParam, lParam);

        MiniDockEntry? dock = null;
        foreach (var d in _miniDocks.Values)
        {
            if (d.DockHwnd == hWnd)
            {
                dock = d;
                break;
            }
        }

        if (dock != null)
            return HandleMiniDockWndProc(dock, hWnd, msg, wParam, lParam);

        foreach (var btn in _singleQuickButtons.Values)
        {
            if (btn.ButtonHwnd == hWnd)
                return HandleSingleQuickButtonWndProc(btn, hWnd, msg, wParam, lParam);
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleSingleQuickButtonWndProc(SingleQuickButtonEntry btn, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return new IntPtr(NativeMethods.MA_NOACTIVATE);

            case NativeMethods.WM_SETCURSOR:
                IntPtr cursorH = NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(NativeMethods.IDC_HAND));
                if (cursorH != IntPtr.Zero)
                {
                    NativeMethods.SetCursor(cursorH);
                    return new IntPtr(1);
                }
                break;

            case NativeMethods.WM_MOUSEMOVE:
                var tme = new NativeMethods.TRACKMOUSEEVENT
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.TRACKMOUSEEVENT>(),
                    dwFlags = NativeMethods.TME_LEAVE,
                    hwndTrack = hWnd,
                    dwHoverTime = 0
                };
                NativeMethods.TrackMouseEvent(ref tme);
                if (!btn.IsHovered)
                {
                    btn.IsHovered = true;
                    btn.LastRenderKey = "";
                    PointerActivityRequested?.Invoke();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSELEAVE:
            case NativeMethods.WM_CAPTURECHANGED:
                btn.IsHovered = false;
                btn.IsPressed = false;
                btn.LastRenderKey = "";
                if (btn.BubbleShown && btn.BubbleHwnd != IntPtr.Zero)
                {
                    NativeMethods.ShowWindow(btn.BubbleHwnd, NativeMethods.SW_HIDE);
                    btn.BubbleShown = false;
                    btn.LastBubbleKey = "";
                }
                PointerActivityRequested?.Invoke();
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
                btn.IsPressed = true;
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONUP:
                if (btn.IsPressed)
                {
                    btn.IsPressed = false;
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.QuickButtonClick,
                        MonitorHandle: btn.Key.MonitorHandle,
                        Edge: btn.Key.Edge,
                        AnchorRect: new NativeMethods.RECT
                        {
                            Left = btn.X,
                            Top = btn.Y,
                            Right = btn.X + btn.Width,
                            Bottom = btn.Y + btn.Height
                        }));
                }
                return IntPtr.Zero;

            case NativeMethods.WM_RBUTTONUP:
                EnqueueInteraction(new BookmarkInteractionEvent(
                    BookmarkInteractionKind.QuickButtonRightClick,
                    MonitorHandle: btn.Key.MonitorHandle,
                    Edge: btn.Key.Edge));
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSEWHEEL:
                long now = Environment.TickCount64;
                if (now - btn.LastWheelTick >= 45)
                {
                    btn.LastWheelTick = now;
                    short wheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                    int opacitySign = wheelDelta > 0 ? 1 : -1;
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.QuickOpacityWheel,
                        MonitorHandle: btn.Key.MonitorHandle,
                        Edge: btn.Key.Edge,
                        WheelDeltaSign: opacitySign));
                }
                return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleSingleBookmarkWndProc(BookmarkEntry entry, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return new IntPtr(NativeMethods.MA_NOACTIVATE);

            case NativeMethods.WM_SETCURSOR:
                bool useMoveCursor = entry.IsDragging || entry.IsShiftReordering ||
                    NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) < 0 ||
                    NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) < 0;
                IntPtr cursorH = NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(useMoveCursor ? NativeMethods.IDC_SIZEALL : NativeMethods.IDC_HAND));
                if (cursorH != IntPtr.Zero)
                {
                    NativeMethods.SetCursor(cursorH);
                    return new IntPtr(1);
                }
                break;

            case NativeMethods.WM_MOUSEMOVE:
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
                    entry.LastMouseLeaveTick = 0;
                    entry.LastRenderKey = "";
                    PointerActivityRequested?.Invoke();
                }

                if (entry.IsDragging)
                {
                    if ((NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0)
                    {
                        entry.IsDragging = false;
                        entry.IsPressedInside = false;
                        entry.PreviewEdge = entry.OriginEdge;
                        entry.DragTempPercent = null;
                        entry.LastRenderKey = "";
                        NativeMethods.ReleaseCapture();
                        return IntPtr.Zero;
                    }

                    NativeMethods.GetCursorPos(out var cur);
                    var res = EvaluateCrossEdgeDrag(
                        cur, entry.DragAnchorX, entry.DragAnchorY,
                        entry.OriginEdge, entry.Width, entry.Height,
                        (e, sc) =>
                        {
                            var style = entry.LastStyle ?? new BookmarkStyleSettings();
                            var renderer = BookmarkRendererFactory.Get(style.ShapeStyle);
                            var (lw, lh) = renderer.MeasureIdleSize(new BookmarkRenderContext
                            {
                                DockEdge = e,
                                Scale = sc,
                                Style = style,
                                LuminousDisplayMode = _lastLuminousDisplayMode
                            });
                            return (Math.Max(14, (int)Math.Round(lw * sc)), Math.Max(14, (int)Math.Round(lh * sc)));
                        });

                    bool needResizeRedraw = res.PreviewEdge != entry.PreviewEdge || res.W != entry.DragPreviewW || res.H != entry.DragPreviewH;
                    entry.PreviewEdge = res.PreviewEdge;
                    entry.PreviewMonitor = res.TargetMonitor;
                    entry.PendingDropEdge = res.NearestEdge;
                    entry.PendingDropMonitor = res.TargetMonitor;
                    entry.DragTempPercent = res.NearestOffsetPercent;
                    entry.DragPreviewX = res.X;
                    entry.DragPreviewY = res.Y;
                    entry.DragPreviewW = res.W;
                    entry.DragPreviewH = res.H;

                    if (needResizeRedraw)
                    {
                        entry.LastRenderKey = "";
                    }
                    else
                    {
                        MoveBookmarkWindow(hWnd, res.X, res.Y, entry.AppliedTopmost ?? _lastIsBookmarkTopmost);
                        entry.X = res.X;
                        entry.Y = res.Y;
                    }
                }
                else if (entry.IsShiftReordering)
                {
                    if ((NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0)
                    {
                        entry.IsShiftReordering = false;
                        entry.IsPressedInside = false;
                        entry.ReorderTargetIndex = -1;
                        entry.LastRenderKey = "";
                        NativeMethods.ReleaseCapture();
                        return IntPtr.Zero;
                    }

                    NativeMethods.GetCursorPos(out var cur);
                    bool horiz = entry.Edge is DockEdge.Top or DockEdge.Bottom;
                    int len = horiz ? entry.Width : entry.Height;
                    int maxPos = Math.Max(entry.SpanStart, entry.SpanEnd - len);
                    int nextX = horiz ? Math.Clamp(cur.X - entry.DragAnchorX, entry.SpanStart, maxPos) : entry.X;
                    int nextY = horiz ? entry.Y : Math.Clamp(cur.Y - entry.DragAnchorY, entry.SpanStart, maxPos);
                    entry.ReorderPreviewX = nextX;
                    entry.ReorderPreviewY = nextY;
                    MoveBookmarkWindow(hWnd, nextX, nextY, entry.AppliedTopmost ?? _lastIsBookmarkTopmost);
                    entry.X = nextX;
                    entry.Y = nextY;
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSELEAVE:
                if (!entry.IsDragging && !entry.IsShiftReordering)
                {
                    entry.IsHovered = false;
                    entry.IsPressedInside = false;
                    entry.SuppressHoverUntilLeave = false;
                    entry.HoverSinceTick = 0;
                    entry.LastMouseLeaveTick = Environment.TickCount64;
                    entry.LastRenderKey = "";
                    PointerActivityRequested?.Invoke();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
                NativeMethods.GetCursorPos(out entry.DragStartCursor);
                entry.DragStartPos = entry.Edge is DockEdge.Top or DockEdge.Bottom ? entry.X : entry.Y;
                if (NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) < 0)
                {
                    entry.IsDragging = true;
                    entry.IsPressedInside = false;
                    entry.OriginEdge = entry.Edge;
                    entry.PreviewEdge = entry.Edge;
                    entry.PreviewMonitor = entry.MonitorHandle;
                    entry.PendingDropEdge = entry.Edge;
                    entry.PendingDropMonitor = entry.MonitorHandle;
                    entry.DragAnchorX = Math.Clamp(entry.DragStartCursor.X - entry.X, 0, Math.Max(1, entry.Width));
                    entry.DragAnchorY = Math.Clamp(entry.DragStartCursor.Y - entry.Y, 0, Math.Max(1, entry.Height));
                    entry.DragPreviewX = entry.X;
                    entry.DragPreviewY = entry.Y;
                    entry.DragPreviewW = entry.Width;
                    entry.DragPreviewH = entry.Height;
                    entry.LastRenderKey = "";
                    NativeMethods.SetCapture(hWnd);
                }
                else if (NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) < 0 &&
                         _lastLuminousDisplayMode == LuminousDisplayMode.ExpandedList)
                {
                    entry.IsShiftReordering = true;
                    entry.IsDragging = false;
                    entry.IsPressedInside = false;
                    entry.DragAnchorX = Math.Clamp(entry.DragStartCursor.X - entry.X, 0, Math.Max(1, entry.Width));
                    entry.DragAnchorY = Math.Clamp(entry.DragStartCursor.Y - entry.Y, 0, Math.Max(1, entry.Height));
                    entry.ReorderPreviewX = entry.X;
                    entry.ReorderPreviewY = entry.Y;
                    entry.ReorderTargetIndex = -1;
                    entry.LastRenderKey = "";
                    NativeMethods.SetCapture(hWnd);
                }
                else
                {
                    entry.IsPressedInside = true;
                    entry.IsDragging = false;
                    entry.IsShiftReordering = false;
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONUP:
                bool wasPressed = entry.IsPressedInside;
                bool wasDragging = entry.IsDragging;
                bool wasShiftReordering = entry.IsShiftReordering;
                entry.IsPressedInside = false;
                entry.IsDragging = false;
                entry.IsShiftReordering = false;
                entry.ReorderTargetIndex = -1;
                if (wasDragging)
                {
                    NativeMethods.ReleaseCapture();
                    NativeMethods.GetCursorPos(out var dropCur);
                    var dropRes = EvaluateCrossEdgeDrag(
                        dropCur, entry.DragAnchorX, entry.DragAnchorY,
                        entry.OriginEdge, entry.Width, entry.Height,
                        (e, sc) =>
                        {
                            var style = entry.LastStyle ?? new BookmarkStyleSettings();
                            var renderer = BookmarkRendererFactory.Get(style.ShapeStyle);
                            var (lw, lh) = renderer.MeasureIdleSize(new BookmarkRenderContext
                            {
                                DockEdge = e,
                                Scale = sc,
                                Style = style,
                                LuminousDisplayMode = _lastLuminousDisplayMode
                            });
                            return (Math.Max(14, (int)Math.Round(lw * sc)), Math.Max(14, (int)Math.Round(lh * sc)));
                        });

                    entry.LastRenderKey = "";
                    entry.DragTempPercent = null;
                    entry.DisplayX = entry.X;
                    entry.DisplayY = entry.Y;
                    entry.VelX = 0f;
                    entry.VelY = 0f;
                    entry.HasDisplayPos = true;
                    entry.PendingMagneticSnap = true;
                    entry.LastSpringTick = Environment.TickCount64;
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.DragOffsetChanged,
                        TargetHwnd: entry.TargetHwnd,
                        RuleId: entry.RuleId,
                        OffsetPercent: dropRes.NearestOffsetPercent,
                        MonitorHandle: dropRes.TargetMonitor,
                        Edge: dropRes.NearestEdge));
                }
                else if (wasShiftReordering)
                {
                    NativeMethods.ReleaseCapture();
                    entry.LastRenderKey = "";
                    entry.DisplayX = entry.X;
                    entry.DisplayY = entry.Y;
                    entry.VelX = 0f;
                    entry.VelY = 0f;
                    entry.HasDisplayPos = true;
                    entry.PendingMagneticSnap = true;
                    entry.LastSpringTick = Environment.TickCount64;
                    if (_singleGroupOrder.TryGetValue((entry.MonitorHandle, entry.Edge), out var groupItems) && groupItems.Count > 1)
                    {
                        bool horiz = entry.Edge is DockEdge.Top or DockEdge.Bottom;
                        var ordered = groupItems
                            .Select((r, idx) =>
                            {
                                IntPtr k = ResolveSingleEntryKey(r);
                                double center = idx * 1000.0;
                                if (_entries.TryGetValue(k, out var ge))
                                {
                                    center = horiz ? (ge.X + ge.Width * 0.5) : (ge.Y + ge.Height * 0.5);
                                }
                                return (Req: r, Center: center, OrigIdx: idx);
                            })
                            .OrderBy(x => x.Center)
                            .ThenBy(x => x.OrigIdx)
                            .Select(x => x.Req.RuleId)
                            .Where(id => !string.IsNullOrEmpty(id))
                            .ToList();

                        if (ordered.Count > 1)
                        {
                            EnqueueInteraction(new BookmarkInteractionEvent(
                                BookmarkInteractionKind.MiniDockReorder,
                                OrderedRuleIds: ordered,
                                MonitorHandle: entry.MonitorHandle,
                                Edge: entry.Edge));
                        }
                    }
                }
                else if (wasPressed && NativeMethods.GetClientRect(hWnd, out var rc))
                {
                    int lx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int ly = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    if (lx >= rc.Left && lx <= rc.Right && ly >= rc.Top && ly <= rc.Bottom)
                    {
                        EnqueueInteraction(new BookmarkInteractionEvent(BookmarkInteractionKind.LeftClick, TargetHwnd: entry.TargetHwnd));
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_CAPTURECHANGED:
                entry.IsPressedInside = false;
                if (_xButtonCapturedHwnd == hWnd)
                {
                    _xButtonCapturedHwnd = IntPtr.Zero;
                    EnqueueInteraction(new BookmarkInteractionEvent(BookmarkInteractionKind.XButtonPeekUp, TargetHwnd: entry.TargetHwnd, RuleId: entry.RuleId));
                }
                if (entry.IsDragging)
                {
                    entry.IsDragging = false;
                    entry.PreviewEdge = entry.OriginEdge;
                    entry.DragTempPercent = null;
                    entry.LastRenderKey = "";
                }
                if (entry.IsShiftReordering)
                {
                    entry.IsShiftReordering = false;
                    entry.ReorderTargetIndex = -1;
                    entry.LastRenderKey = "";
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MBUTTONUP:
                EnqueueInteraction(new BookmarkInteractionEvent(BookmarkInteractionKind.MiddleClick, TargetHwnd: entry.TargetHwnd));
                return IntPtr.Zero;

            case NativeMethods.WM_RBUTTONUP:
                NativeMethods.GetCursorPos(out var rpt);
                int singleGroupCount = _entries.Values.Count(e => e.MonitorHandle == entry.MonitorHandle && e.Edge == entry.Edge);
                EnqueueInteraction(new BookmarkInteractionEvent(
                    BookmarkInteractionKind.ContextMenuRequested,
                    ContextMenuRequest: new BookmarkContextMenuRequest(
                        rpt,
                        entry.TargetHwnd,
                        entry.RuleId,
                        entry.AppName,
                        entry.Pid,
                        entry.ProcessName,
                        entry.ExePath,
                        entry.SlotState,
                        entry.IsPinnedCompare,
                        entry.IsWindowPinned,
                        entry.IsTaskbarHidden,
                        entry.IsTrayHidden,
                        entry.Edge,
                        singleGroupCount,
                        entry.HasUnread)));
                return IntPtr.Zero;

            case NativeMethods.WM_XBUTTONDOWN:
                _xButtonCapturedHwnd = hWnd;
                _xButtonTargetHwnd = entry.TargetHwnd;
                _xButtonTargetRuleId = entry.RuleId;
                NativeMethods.SetCapture(hWnd);
                EnqueueInteraction(new BookmarkInteractionEvent(BookmarkInteractionKind.XButtonPeekDown, TargetHwnd: entry.TargetHwnd, RuleId: entry.RuleId));
                return new IntPtr(1);

            case NativeMethods.WM_XBUTTONUP:
                if (_xButtonCapturedHwnd == hWnd)
                {
                    _xButtonCapturedHwnd = IntPtr.Zero;
                    NativeMethods.ReleaseCapture();
                }
                EnqueueInteraction(new BookmarkInteractionEvent(BookmarkInteractionKind.XButtonPeekUp, TargetHwnd: entry.TargetHwnd, RuleId: entry.RuleId));
                return new IntPtr(1);
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleMiniDockWndProc(MiniDockEntry dock, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return new IntPtr(NativeMethods.MA_NOACTIVATE);

            case NativeMethods.WM_SETCURSOR:
                bool useMove = dock.IsDraggingPosition || NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) < 0;
                IntPtr dockCursor = NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(useMove ? NativeMethods.IDC_SIZEALL : NativeMethods.IDC_HAND));
                if (dockCursor != IntPtr.Zero)
                {
                    NativeMethods.SetCursor(dockCursor);
                    return new IntPtr(1);
                }
                break;

            case NativeMethods.WM_MOUSEMOVE:
                var tme = new NativeMethods.TRACKMOUSEEVENT
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.TRACKMOUSEEVENT>(),
                    dwFlags = NativeMethods.TME_LEAVE,
                    hwndTrack = hWnd,
                    dwHoverTime = 0
                };
                NativeMethods.TrackMouseEvent(ref tme);

                int lx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                int ly = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                bool overQuick = HitTestMiniDockQuickButton(dock, lx, ly);
                int slotIdx = overQuick ? -1 : HitTestMiniDockSlot(dock, lx, ly);

                if (!dock.IsHovered || dock.HoveredSlotIndex != slotIdx || dock.IsQuickButtonHovered != overQuick)
                {
                    dock.IsHovered = true;
                    dock.IsQuickButtonHovered = overQuick;
                    dock.HoveredSlotIndex = slotIdx;
                    dock.LastMouseLeaveTick = 0;
                    dock.LastRenderKey = "";
                    PointerActivityRequested?.Invoke();
                }

                if (dock.IsDraggingPosition)
                {
                    if ((NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0)
                    {
                        dock.IsDraggingPosition = false;
                        dock.PreviewEdge = dock.OriginEdge;
                        dock.DragTempPercent = null;
                        dock.LastRenderKey = "";
                        NativeMethods.ReleaseCapture();
                        return IntPtr.Zero;
                    }

                    NativeMethods.GetCursorPos(out var cur);
                    int slotCount = Math.Max(1, dock.CurrentSlots.Count);
                    var res = EvaluateCrossEdgeDrag(
                        cur, dock.DragAnchorX, dock.DragAnchorY,
                        dock.OriginEdge, dock.Width, dock.Height,
                        (e, sc) => MeasureMiniDockPx(e, slotCount, sc, dock.LastStyle, dock.ShowQuickButton));

                    bool needResizeRedraw = res.PreviewEdge != dock.PreviewEdge || res.W != dock.DragPreviewW || res.H != dock.DragPreviewH;
                    dock.PreviewEdge = res.PreviewEdge;
                    dock.PreviewMonitor = res.TargetMonitor;
                    dock.PendingDropEdge = res.NearestEdge;
                    dock.PendingDropMonitor = res.TargetMonitor;
                    dock.DragTempPercent = res.NearestOffsetPercent;
                    dock.DragPreviewX = res.X;
                    dock.DragPreviewY = res.Y;
                    dock.DragPreviewW = res.W;
                    dock.DragPreviewH = res.H;

                    if (needResizeRedraw)
                    {
                        dock.LastRenderKey = "";
                    }
                    else
                    {
                        MoveBookmarkWindow(hWnd, res.X, res.Y, dock.AppliedTopmost ?? _lastIsBookmarkTopmost);
                        dock.X = res.X;
                        dock.Y = res.Y;
                    }
                }
                else if (dock.IsShiftReorderMode && dock.PressedSlotIndex >= 0)
                {
                    NativeMethods.GetCursorPos(out var cur);
                    bool horiz = dock.Key.Edge is DockEdge.Top or DockEdge.Bottom;
                    int delta = horiz ? (cur.X - dock.DragStartCursor.X) : (cur.Y - dock.DragStartCursor.Y);
                    if (!dock.IsDraggingSlot && Math.Abs(delta) >= 6)
                    {
                        dock.IsDraggingSlot = true;
                        dock.DragSourceIndex = dock.PressedSlotIndex;
                        NativeMethods.SetCapture(hWnd);
                    }
                    if (dock.IsDraggingSlot)
                    {
                        int insertIdx = HitTestMiniDockInsertIndex(dock, lx, ly);
                        if (dock.DragInsertIndex != insertIdx)
                        {
                            dock.DragInsertIndex = insertIdx;
                            dock.LastRenderKey = "";
                        }
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSELEAVE:
                if (!dock.IsDraggingSlot && !dock.IsDraggingPosition)
                {
                    dock.IsHovered = false;
                    dock.IsQuickButtonHovered = false;
                    dock.PressedQuickButton = false;
                    dock.HoveredSlotIndex = -1;
                    dock.IsPressedInside = false;
                    dock.PressedSlotIndex = -1;
                    dock.IsShiftReorderMode = false;
                    dock.HoverSinceTick = 0;
                    dock.LastHoveredSlotForTimer = -1;
                    dock.SuppressHoverTargetHwnd = IntPtr.Zero;
                    dock.LastMouseLeaveTick = Environment.TickCount64;
                    dock.LastRenderKey = "";
                    HideMiniDockBubble(dock);
                    PointerActivityRequested?.Invoke();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
                int dx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                int dy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                bool hitQuick = HitTestMiniDockQuickButton(dock, dx, dy);
                int hitSlot = hitQuick ? -1 : HitTestMiniDockSlot(dock, dx, dy);
                NativeMethods.GetCursorPos(out dock.DragStartCursor);
                dock.DragStartPos = dock.Key.Edge is DockEdge.Top or DockEdge.Bottom ? dock.X : dock.Y;

                if (NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) < 0)
                {
                    dock.IsDraggingPosition = true;
                    dock.IsPressedInside = false;
                    dock.PressedQuickButton = false;
                    dock.IsShiftReorderMode = false;
                    dock.IsDraggingSlot = false;
                    dock.OriginEdge = dock.Key.Edge;
                    dock.PreviewEdge = dock.Key.Edge;
                    dock.PreviewMonitor = dock.Key.MonitorHandle;
                    dock.PendingDropEdge = dock.Key.Edge;
                    dock.PendingDropMonitor = dock.Key.MonitorHandle;
                    dock.DragAnchorX = Math.Clamp(dock.DragStartCursor.X - dock.X, 0, Math.Max(1, dock.Width));
                    dock.DragAnchorY = Math.Clamp(dock.DragStartCursor.Y - dock.Y, 0, Math.Max(1, dock.Height));
                    dock.DragPreviewX = dock.X;
                    dock.DragPreviewY = dock.Y;
                    dock.DragPreviewW = dock.Width;
                    dock.DragPreviewH = dock.Height;
                    dock.LastRenderKey = "";
                    if (dock.BubbleShown && dock.BubbleHwnd != IntPtr.Zero)
                    {
                        NativeMethods.ShowWindow(dock.BubbleHwnd, NativeMethods.SW_HIDE);
                        dock.BubbleShown = false;
                    }
                    NativeMethods.SetCapture(hWnd);
                }
                else if (NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) < 0)
                {
                    dock.IsShiftReorderMode = !hitQuick && hitSlot >= 0;
                    dock.IsPressedInside = false;
                    dock.PressedQuickButton = false;
                    dock.IsDraggingPosition = false;
                    dock.PressedSlotIndex = hitSlot;
                    dock.IsDraggingSlot = false;
                    dock.DragSourceIndex = -1;
                    dock.DragInsertIndex = -1;
                }
                else
                {
                    dock.IsPressedInside = true;
                    dock.PressedQuickButton = hitQuick;
                    dock.IsDraggingPosition = false;
                    dock.IsShiftReorderMode = false;
                    dock.PressedSlotIndex = hitSlot;
                    dock.IsDraggingSlot = false;
                    dock.DragSourceIndex = -1;
                    dock.DragInsertIndex = -1;
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONUP:
                bool wasPressed = dock.IsPressedInside;
                bool wasPressedQuick = dock.PressedQuickButton;
                bool wasDragPos = dock.IsDraggingPosition;
                bool wasDragging = dock.IsDraggingSlot;
                int srcIdx = dock.DragSourceIndex;
                int insIdx = dock.DragInsertIndex;
                dock.IsPressedInside = false;
                dock.PressedQuickButton = false;
                dock.IsDraggingPosition = false;
                dock.IsShiftReorderMode = false;
                dock.IsDraggingSlot = false;
                dock.DragSourceIndex = -1;
                dock.DragInsertIndex = -1;
                dock.LastRenderKey = "";

                if (wasDragPos)
                {
                    NativeMethods.ReleaseCapture();
                    dock.DisplayX = dock.X;
                    dock.DisplayY = dock.Y;
                    dock.VelX = 0f;
                    dock.VelY = 0f;
                    dock.HasDisplayPos = true;
                    dock.PendingMagneticSnap = true;
                    dock.LastSpringTick = Environment.TickCount64;
                    NativeMethods.GetCursorPos(out var dropCur);
                    int slotCount = Math.Max(1, dock.CurrentSlots.Count);
                    var dropRes = EvaluateCrossEdgeDrag(
                        dropCur, dock.DragAnchorX, dock.DragAnchorY,
                        dock.OriginEdge, dock.Width, dock.Height,
                        (e, sc) => MeasureMiniDockPx(e, slotCount, sc, dock.LastStyle, dock.ShowQuickButton));

                    var affectedHwnds = dock.CurrentSlots.Select(s => s.TargetHwnd).ToList();
                    var ruleIds = dock.CurrentSlots.Select(s => s.RuleId).Where(id => !string.IsNullOrEmpty(id)).ToList();
                    dock.DragTempPercent = null;
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.MiniDockOffsetChanged,
                        OffsetPercent: dropRes.NearestOffsetPercent,
                        OrderedRuleIds: ruleIds,
                        MonitorHandle: dropRes.TargetMonitor,
                        Edge: dropRes.NearestEdge,
                        AffectedHwnds: affectedHwnds));
                }
                else if (wasDragging)
                {
                    NativeMethods.ReleaseCapture();
                    if (srcIdx >= 0 && srcIdx < dock.CurrentSlots.Count && insIdx >= 0 && insIdx <= dock.CurrentSlots.Count)
                    {
                        var reordered = new List<BookmarkRenderRequest>(dock.CurrentSlots);
                        var moved = reordered[srcIdx];
                        reordered.RemoveAt(srcIdx);
                        int targetIdx = insIdx > srcIdx ? insIdx - 1 : insIdx;
                        targetIdx = Math.Clamp(targetIdx, 0, reordered.Count);
                        reordered.Insert(targetIdx, moved);
                        var ruleIds = reordered.Select(r => r.RuleId).Where(id => !string.IsNullOrEmpty(id)).ToList();
                        if (ruleIds.Count > 0)
                        {
                            EnqueueInteraction(new BookmarkInteractionEvent(
                                BookmarkInteractionKind.MiniDockReorder,
                                OrderedRuleIds: ruleIds,
                                MonitorHandle: dock.Key.MonitorHandle,
                                Edge: dock.Key.Edge));
                        }
                    }
                }
                else if (wasPressed)
                {
                    int ux = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int uy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    if (wasPressedQuick && HitTestMiniDockQuickButton(dock, ux, uy))
                    {
                        EnqueueInteraction(new BookmarkInteractionEvent(
                            BookmarkInteractionKind.QuickButtonClick,
                            MonitorHandle: dock.Key.MonitorHandle,
                            Edge: dock.Key.Edge,
                            AnchorRect: new NativeMethods.RECT
                            {
                                Left = dock.X,
                                Top = dock.Y,
                                Right = dock.X + dock.Width,
                                Bottom = dock.Y + dock.Height
                            }));
                        return IntPtr.Zero;
                    }
                    int hit = HitTestMiniDockSlot(dock, ux, uy);
                    if (hit >= 0 && hit < dock.CurrentSlots.Count)
                    {
                        EnqueueInteraction(new BookmarkInteractionEvent(
                            BookmarkInteractionKind.LeftClick,
                            TargetHwnd: dock.CurrentSlots[hit].TargetHwnd,
                            RuleId: dock.CurrentSlots[hit].RuleId));
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_CAPTURECHANGED:
                dock.IsPressedInside = false;
                dock.PressedQuickButton = false;
                dock.IsQuickButtonHovered = false;
                dock.IsShiftReorderMode = false;
                if (_xButtonCapturedHwnd == hWnd)
                {
                    _xButtonCapturedHwnd = IntPtr.Zero;
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.XButtonPeekUp,
                        TargetHwnd: _xButtonTargetHwnd,
                        RuleId: _xButtonTargetRuleId));
                }
                if (dock.IsDraggingPosition || dock.IsDraggingSlot)
                {
                    dock.IsDraggingPosition = false;
                    dock.IsDraggingSlot = false;
                    dock.PreviewEdge = dock.OriginEdge;
                    dock.DragTempPercent = null;
                    dock.LastRenderKey = "";
                }
                dock.DragSourceIndex = -1;
                dock.DragInsertIndex = -1;
                return IntPtr.Zero;

            case NativeMethods.WM_MBUTTONUP:
                int mx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                int my = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                int mHit = HitTestMiniDockSlot(dock, mx, my);
                if (mHit >= 0 && mHit < dock.CurrentSlots.Count)
                {
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.MiddleClick,
                        TargetHwnd: dock.CurrentSlots[mHit].TargetHwnd,
                        RuleId: dock.CurrentSlots[mHit].RuleId));
                }
                return IntPtr.Zero;

            case NativeMethods.WM_RBUTTONUP:
                int rx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                int ry = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                if (HitTestMiniDockQuickButton(dock, rx, ry))
                {
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.QuickButtonRightClick,
                        MonitorHandle: dock.Key.MonitorHandle,
                        Edge: dock.Key.Edge));
                    return IntPtr.Zero;
                }
                int rHit = HitTestMiniDockSlot(dock, rx, ry);
                if (rHit >= 0 && rHit < dock.CurrentSlots.Count)
                {
                    var slotReq = dock.CurrentSlots[rHit];
                    NativeMethods.GetCursorPos(out var rpt);
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.ContextMenuRequested,
                        ContextMenuRequest: new BookmarkContextMenuRequest(
                            rpt,
                            slotReq.TargetHwnd,
                            slotReq.RuleId,
                            slotReq.AppName,
                            slotReq.Pid,
                            slotReq.ProcessName,
                            slotReq.ExePath,
                            slotReq.SlotState,
                            slotReq.IsPinnedCompare,
                            slotReq.IsWindowPinned,
                            slotReq.IsTaskbarHidden,
                            slotReq.IsTrayHidden,
                            dock.Key.Edge,
                            dock.CurrentSlots.Count,
                            slotReq.UnreadCount > 0 || slotReq.HasUnreadPulse)));
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSEWHEEL:
                long now = Environment.TickCount64;
                short wheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                if (dock.IsQuickButtonHovered)
                {
                    if (now - dock.LastWheelTick >= 45)
                    {
                        dock.LastWheelTick = now;
                        int opacitySign = wheelDelta > 0 ? 1 : -1;
                        EnqueueInteraction(new BookmarkInteractionEvent(
                            BookmarkInteractionKind.QuickOpacityWheel,
                            MonitorHandle: dock.Key.MonitorHandle,
                            Edge: dock.Key.Edge,
                            WheelDeltaSign: opacitySign));
                    }
                    return IntPtr.Zero;
                }
                if (now - dock.LastWheelTick >= 120)
                {
                    dock.LastWheelTick = now;
                    int sign = wheelDelta > 0 ? -1 : 1; // 向上滚动切换上一个，向下切换下一个
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.WheelSwitch,
                        MonitorHandle: dock.Key.MonitorHandle,
                        Edge: dock.Key.Edge,
                        WheelDeltaSign: sign));
                }
                return IntPtr.Zero;

            case NativeMethods.WM_XBUTTONDOWN:
                if (dock.HoveredSlotIndex >= 0 && dock.HoveredSlotIndex < dock.CurrentSlots.Count)
                {
                    var xSlot = dock.CurrentSlots[dock.HoveredSlotIndex];
                    _xButtonCapturedHwnd = hWnd;
                    _xButtonTargetHwnd = xSlot.TargetHwnd;
                    _xButtonTargetRuleId = xSlot.RuleId;
                    NativeMethods.SetCapture(hWnd);
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.XButtonPeekDown,
                        TargetHwnd: xSlot.TargetHwnd,
                        RuleId: xSlot.RuleId));
                    return new IntPtr(1);
                }
                break;

            case NativeMethods.WM_XBUTTONUP:
                if (_xButtonCapturedHwnd == hWnd)
                {
                    _xButtonCapturedHwnd = IntPtr.Zero;
                    NativeMethods.ReleaseCapture();
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.XButtonPeekUp,
                        TargetHwnd: _xButtonTargetHwnd,
                        RuleId: _xButtonTargetRuleId));
                    return new IntPtr(1);
                }
                if (dock.HoveredSlotIndex >= 0 && dock.HoveredSlotIndex < dock.CurrentSlots.Count)
                {
                    EnqueueInteraction(new BookmarkInteractionEvent(
                        BookmarkInteractionKind.XButtonPeekUp,
                        TargetHwnd: dock.CurrentSlots[dock.HoveredSlotIndex].TargetHwnd,
                        RuleId: dock.CurrentSlots[dock.HoveredSlotIndex].RuleId));
                    return new IntPtr(1);
                }
                break;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static bool HitTestMiniDockQuickButton(MiniDockEntry dock, int clientX, int clientY)
    {
        if (!dock.ShowQuickButton) return false;
        bool horiz = dock.Key.Edge is DockEdge.Top or DockEdge.Bottom;
        double pos = horiz ? clientX : clientY;
        double limit = (MiniDockRenderer.DockPaddingDip + MiniDockRenderer.QuickButtonExtentDip + MiniDockRenderer.QuickButtonDividerDip * 0.5) * dock.Scale;
        return pos >= 0 && pos <= limit;
    }

    private static int HitTestMiniDockSlot(MiniDockEntry dock, int clientX, int clientY)
    {
        if (dock.CurrentSlots.Count == 0 || HitTestMiniDockQuickButton(dock, clientX, clientY)) return -1;
        bool horiz = dock.Key.Edge is DockEdge.Top or DockEdge.Bottom;
        double pos = horiz ? clientX : clientY;
        var (_, slotExtDip) = MiniDockRenderer.ResolveSlotMetrics(dock.LastStyle, dock.Key.Edge);
        double pad = MiniDockRenderer.ResolveSlotStartOffsetDip(dock.ShowQuickButton) * dock.Scale;
        double step = (slotExtDip + MiniDockRenderer.SlotDividerDip) * dock.Scale;
        int idx = (int)Math.Floor((pos - pad) / step);
        return idx >= 0 && idx < dock.CurrentSlots.Count ? idx : -1;
    }

    private static int HitTestMiniDockInsertIndex(MiniDockEntry dock, int clientX, int clientY)
    {
        if (dock.CurrentSlots.Count == 0) return 0;
        bool horiz = dock.Key.Edge is DockEdge.Top or DockEdge.Bottom;
        double pos = horiz ? clientX : clientY;
        var (_, slotExtDip) = MiniDockRenderer.ResolveSlotMetrics(dock.LastStyle, dock.Key.Edge);
        double pad = MiniDockRenderer.ResolveSlotStartOffsetDip(dock.ShowQuickButton) * dock.Scale;
        double step = (slotExtDip + MiniDockRenderer.SlotDividerDip) * dock.Scale;
        int idx = (int)Math.Round((pos - pad) / step);
        return Math.Clamp(idx, 0, dock.CurrentSlots.Count);
    }

    public void NotifyQuickOpacityFeedback(IntPtr monitorHandle, DockEdge edge, int opacityPercent)
    {
        if (_miniDocks.TryGetValue((monitorHandle, edge), out var dock))
        {
            dock.LastOpacityWheelTick = Environment.TickCount64;
            dock.LastOpacityWheelPercent = opacityPercent;
            dock.LastBubbleKey = "";
        }
        if (_singleQuickButtons.TryGetValue((monitorHandle, edge), out var btn))
        {
            btn.LastOpacityWheelTick = Environment.TickCount64;
            btn.LastOpacityWheelPercent = opacityPercent;
            btn.LastBubbleKey = "";
        }
    }

    private void ShowContextMenu(
        NativeMethods.POINT screenPt,
        IntPtr targetHwnd,
        string ruleId,
        string appName,
        uint pid,
        string processName,
        string exePath,
        BookmarkSlotState slotState,
        bool isPinnedCompare,
        bool isWindowTopmost,
        DockEdge currentEdge = DockEdge.None,
        int groupSlotCount = 1,
        bool hasUnread = false)
    {
        CloseContextMenu();

        IntPtr mon = NativeMethods.MonitorFromPoint(screenPt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var areas = NativeMethods.GetMonitorAreas(mon);
        uint dpi = mon != IntPtr.Zero ? NativeMethods.GetMonitorDpi(mon) : 96;
        double scale = Math.Max(1.0, dpi / 96.0);

        var items = new List<BookmarkContextMenuItem>();

        if (hasUnread)
        {
            items.Add(new BookmarkContextMenuItem
            {
                Action = BookmarkInteractionKind.ContextClearUnread,
                Label = LocalizationService.Tr("清除未读消息角标", "Clear Unread Badge"),
                Icon = ContextMenuIconKind.Bell
            });
            items.Add(new BookmarkContextMenuItem
            {
                Action = BookmarkInteractionKind.ContextOpenNotificationHistory,
                Label = LocalizationService.Tr("查看最近通知记录...", "Recent Notification History..."),
                Icon = ContextMenuIconKind.Bell
            });
        }

        items.Add(new BookmarkContextMenuItem
        {
            Action = BookmarkInteractionKind.ContextPinCompare,
            Label = isPinnedCompare
                ? LocalizationService.Tr("取消临时钉住 (中键)", "Unpin Compare (Middle-Click)")
                : LocalizationService.Tr("临时钉住对照 (中键)", "Pin for Compare (Middle-Click)"),
            Icon = ContextMenuIconKind.Pin,
            IsChecked = isPinnedCompare,
            SeparatorBefore = hasUnread
        });
        items.Add(new BookmarkContextMenuItem
        {
            Action = BookmarkInteractionKind.ContextToggleTopmost,
            Label = LocalizationService.Tr("切换窗口置顶", "Toggle Always-on-Top"),
            Icon = ContextMenuIconKind.Topmost,
            IsChecked = isWindowTopmost,
            IsDisabled = slotState == BookmarkSlotState.TrayResident && !NativeMethods.IsWindow(targetHwnd)
        });

        // 显式跨边转移菜单项（附 Ctrl+拖拽 快捷键提示，降低隐形手势学习门槛）
        (DockEdge Edge, BookmarkInteractionKind Kind, string Zh, string En)[] edgeOptions =
        [
            (DockEdge.Left, BookmarkInteractionKind.ContextMoveToLeft, "移至屏幕左侧", "Move to Left Edge"),
            (DockEdge.Right, BookmarkInteractionKind.ContextMoveToRight, "移至屏幕右侧", "Move to Right Edge"),
            (DockEdge.Top, BookmarkInteractionKind.ContextMoveToTop, "移至屏幕顶部", "Move to Top Edge"),
            (DockEdge.Bottom, BookmarkInteractionKind.ContextMoveToBottom, "移至屏幕底部", "Move to Bottom Edge")
        ];
        bool firstEdgeAdded = false;
        foreach (var opt in edgeOptions)
        {
            if (opt.Edge == currentEdge) continue;
            string hint = !firstEdgeAdded
                ? LocalizationService.Tr(" (Ctrl+拖)", " (Ctrl+Drag)")
                : "";
            items.Add(new BookmarkContextMenuItem
            {
                Action = opt.Kind,
                Label = LocalizationService.Tr(opt.Zh, opt.En) + hint,
                Icon = ContextMenuIconKind.MoveEdge,
                SeparatorBefore = !firstEdgeAdded
            });
            firstEdgeAdded = true;
        }

        // 同边多槽位时提供显式组内换位项（附 Shift+拖拽 提示）
        if (groupSlotCount >= 2)
        {
            items.Add(new BookmarkContextMenuItem
            {
                Action = BookmarkInteractionKind.ContextReorderPrev,
                Label = LocalizationService.Tr("组内前移一位 (Shift+拖)", "Move Slot Up/Left (Shift+Drag)"),
                Icon = ContextMenuIconKind.ReorderUp,
                SeparatorBefore = true
            });
            items.Add(new BookmarkContextMenuItem
            {
                Action = BookmarkInteractionKind.ContextReorderNext,
                Label = LocalizationService.Tr("组内后移一位", "Move Slot Down/Right"),
                Icon = ContextMenuIconKind.ReorderDown
            });
        }

        items.Add(new BookmarkContextMenuItem
        {
            Action = BookmarkInteractionKind.ContextOpenQuickPanel,
            Label = LocalizationService.Tr("书签快捷调节...", "Bookmark Quick Tune..."),
            Icon = ContextMenuIconKind.Settings,
            SeparatorBefore = true
        });

        if (!string.IsNullOrEmpty(ruleId))
        {
            items.Add(new BookmarkContextMenuItem
            {
                Action = BookmarkInteractionKind.ContextOpenRuleSettings,
                Label = LocalizationService.Tr("独立规则设置...", "App Rule Settings..."),
                Icon = ContextMenuIconKind.Settings,
                SeparatorBefore = false
            });
        }

        items.Add(new BookmarkContextMenuItem
        {
            Action = BookmarkInteractionKind.ContextUndock,
            Label = LocalizationService.Tr("取消贴边隐藏", "Undock & Restore"),
            Icon = ContextMenuIconKind.Undock,
            IsDanger = true,
            SeparatorBefore = string.IsNullOrEmpty(ruleId)
        });

        var visual = AppIconColorExtractor.GetVisual(
            targetHwnd,
            pid,
            processName,
            string.IsNullOrWhiteSpace(exePath) ? null : exePath);

        var model = new BookmarkContextMenuModel
        {
            AppTitle = string.IsNullOrWhiteSpace(appName) ? processName : appName,
            SlotState = slotState,
            Visual = visual,
            IsDarkTheme = _lastIsDark,
            ThemeAccent = _lastThemeAccent,
            Scale = scale,
            HoveredIndex = -1,
            Items = items
        };

        var (w, h) = BookmarkContextMenuRenderer.MeasureSizePx(model);
        int padPx = (int)Math.Round(BookmarkContextMenuRenderer.ShadowPadDip * scale);
        int x = screenPt.X - padPx;
        int y = screenPt.Y - padPx;

        if (areas != null)
        {
            var work = areas.Value.WorkArea;
            if (x + w - padPx > work.Right - 4)
                x = screenPt.X - w + padPx;
            if (y + h - padPx > work.Bottom - 4)
                y = screenPt.Y - h + padPx;
            x = Math.Clamp(x, work.Left - padPx + 4, Math.Max(work.Left - padPx + 4, work.Right - w + padPx - 4));
            y = Math.Clamp(y, work.Top - padPx + 4, Math.Max(work.Top - padPx + 4, work.Bottom - h + padPx - 4));
        }

        IntPtr hwnd = CreateBookmarkWindow(isTopmost: true);
        if (hwnd == IntPtr.Zero) return;

        _contextMenuHwnd = hwnd;
        _contextMenuModel = model;
        _contextMenuTargetHwnd = targetHwnd;
        _contextMenuRuleId = ruleId;
        _contextMenuEdge = currentEdge;
        _contextMenuScreenPt = screenPt;
        _contextMenuX = x;
        _contextMenuY = y;
        _contextMenuW = w;
        _contextMenuH = h;
        _contextMenuShownTick = Environment.TickCount64;
        _contextMenuOpen = true;
        s_hwndToManager[hwnd] = this;

        RenderContextMenu();
        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
    }

    private void RenderContextMenu()
    {
        if (_contextMenuHwnd == IntPtr.Zero || _contextMenuModel == null) return;
        var model = _contextMenuModel;
        RenderLayeredBitmap(_contextMenuHwnd, _contextMenuDib, _contextMenuX, _contextMenuY, _contextMenuW, _contextMenuH, g =>
            BookmarkContextMenuRenderer.Render(g, _contextMenuW, _contextMenuH, model));
    }

    public void PollContextMenuDismiss(long nowTick)
    {
        if (!_contextMenuOpen) return;

        if ((NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0)
        {
            CloseContextMenu();
            return;
        }

        if (nowTick - _contextMenuShownTick < 140)
            return;

        bool mouseDown = NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) ||
                         NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON) ||
                         NativeMethods.IsKeyDown(0x04);
        if (!mouseDown) return;

        NativeMethods.GetCursorPos(out var pt);
        if (pt.X < _contextMenuX || pt.X > _contextMenuX + _contextMenuW ||
            pt.Y < _contextMenuY || pt.Y > _contextMenuY + _contextMenuH)
        {
            CloseContextMenu();
        }
    }

    public void CloseContextMenu()
    {
        _contextMenuOpen = false;
        _contextMenuModel = null;
        _contextMenuDib.Dispose();
        if (_contextMenuHwnd != IntPtr.Zero)
        {
            s_hwndToManager.Remove(_contextMenuHwnd);
            NativeMethods.DestroyWindow(_contextMenuHwnd);
            _contextMenuHwnd = IntPtr.Zero;
        }
    }

    private IntPtr HandleContextMenuWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return new IntPtr(NativeMethods.MA_NOACTIVATE);

            case NativeMethods.WM_SETCURSOR:
                int cursorId = _contextMenuModel is { HoveredIndex: >= 0 } ? NativeMethods.IDC_HAND : 32512;
                IntPtr ch = NativeMethods.LoadCursorW(IntPtr.Zero, new IntPtr(cursorId));
                if (ch != IntPtr.Zero)
                {
                    NativeMethods.SetCursor(ch);
                    return new IntPtr(1);
                }
                break;

            case NativeMethods.WM_MOUSEMOVE:
                var tme = new NativeMethods.TRACKMOUSEEVENT
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.TRACKMOUSEEVENT>(),
                    dwFlags = NativeMethods.TME_LEAVE,
                    hwndTrack = hWnd,
                    dwHoverTime = 0
                };
                NativeMethods.TrackMouseEvent(ref tme);
                if (_contextMenuModel != null)
                {
                    int lx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int ly = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    int hit = BookmarkContextMenuRenderer.HitTestItemIndex(_contextMenuModel, lx, ly);
                    if (_contextMenuModel.HoveredIndex != hit)
                    {
                        _contextMenuModel.HoveredIndex = hit;
                        RenderContextMenu();
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSELEAVE:
                if (_contextMenuModel != null && _contextMenuModel.HoveredIndex != -1)
                {
                    _contextMenuModel.HoveredIndex = -1;
                    RenderContextMenu();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONUP:
            case NativeMethods.WM_RBUTTONUP:
                if (_contextMenuModel != null)
                {
                    int cx = unchecked((short)(lParam.ToInt64() & 0xFFFF));
                    int cy = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
                    int idx = BookmarkContextMenuRenderer.HitTestItemIndex(_contextMenuModel, cx, cy);
                    if (idx >= 0 && idx < _contextMenuModel.Items.Count)
                    {
                        var action = _contextMenuModel.Items[idx].Action;
                        IntPtr target = _contextMenuTargetHwnd;
                        string ruleId = _contextMenuRuleId;
                        var edge = _contextMenuEdge;
                        var pt = _contextMenuScreenPt;
                        CloseContextMenu();
                        var anchor = action == BookmarkInteractionKind.ContextOpenQuickPanel
                            ? new NativeMethods.RECT { Left = pt.X, Top = pt.Y, Right = pt.X + 1, Bottom = pt.Y + 1 }
                            : default;
                        EnqueueInteraction(new BookmarkInteractionEvent(action, TargetHwnd: target, RuleId: ruleId, Edge: edge, AnchorRect: anchor));
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSEWHEEL:
                CloseContextMenu();
                return IntPtr.Zero;
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void InvalidateRenderCache()
    {
        foreach (var entry in _entries.Values)
            entry.LastRenderKey = "";
        foreach (var dock in _miniDocks.Values)
        {
            dock.LastRenderKey = "";
            dock.LastBubbleKey = "";
        }
    }

    public void MarkSuppressHoverUntilLeave(IntPtr targetHwnd)
    {
        if (_entries.TryGetValue(targetHwnd, out var entry))
        {
            entry.SuppressHoverUntilLeave = true;
            entry.HoverSinceTick = 0;
        }
        foreach (var dock in _miniDocks.Values)
        {
            if (dock.CurrentSlots.Any(s => s.TargetHwnd == targetHwnd))
            {
                dock.SuppressHoverTargetHwnd = targetHwnd;
                dock.HoverSinceTick = 0;
            }
        }
    }

    public void SuspendHoverTrigger(IntPtr targetHwnd, long untilTick, bool suppressUntilLeave = false)
    {
        if (targetHwnd == IntPtr.Zero) return;
        _hoverSuspendedUntil[targetHwnd] = untilTick;
        if (suppressUntilLeave)
        {
            MarkSuppressHoverUntilLeave(targetHwnd);
        }
    }

    public void ClearHoverSuspension(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return;
        _hoverSuspendedUntil.Remove(targetHwnd);
        if (_entries.TryGetValue(targetHwnd, out var entry))
        {
            entry.SuppressHoverUntilLeave = false;
        }
        foreach (var dock in _miniDocks.Values)
        {
            if (dock.SuppressHoverTargetHwnd == targetHwnd)
            {
                dock.SuppressHoverTargetHwnd = IntPtr.Zero;
            }
        }
    }

    private bool IsHoverSuspended(IntPtr targetHwnd, long nowTick)
    {
        if (targetHwnd == IntPtr.Zero || !_hoverSuspendedUntil.TryGetValue(targetHwnd, out long until))
            return false;
        if (nowTick >= until)
        {
            _hoverSuspendedUntil.Remove(targetHwnd);
            return false;
        }
        return true;
    }

    /// <summary>
    /// 评估需要触发唤出的书签目标（仅传统 HoverClassic 模式使用；ClickAutoHide 由单击驱动）。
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
        var activeSet = activeTargets as HashSet<IntPtr> ?? new HashSet<IntPtr>(activeTargets);

        if (triggerMode != BookmarkTriggerMode.HoverClassic)
        {
            // 仅处理被遮挡时边缘 <= 2px 保底提层
            if (!isBookmarkTopmost && !isMouseDown)
            {
                foreach (IntPtr targetHwnd in activeTargets)
                {
                    if (_entries.TryGetValue(targetHwnd, out var entry) && entry.IsShown)
                    {
                        bool occluded = NativeMethods.WindowFromPoint(cursor) != entry.BookmarkHwnd;
                        if (occluded && IsCursorOnRectScreenEdge(entry.Edge, entry.X, entry.Y, entry.Width, entry.Height, cursor))
                        {
                            NativeMethods.SetWindowPos(
                                entry.BookmarkHwnd, IntPtr.Zero, 0, 0, 0, 0,
                                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                        }
                    }
                }
                foreach (var dock in _miniDocks.Values)
                {
                    if (!dock.IsShown) continue;
                    bool occluded = NativeMethods.WindowFromPoint(cursor) != dock.DockHwnd;
                    if (occluded && IsCursorOnRectScreenEdge(dock.Key.Edge, dock.X, dock.Y, dock.Width, dock.Height, cursor))
                    {
                        NativeMethods.SetWindowPos(
                            dock.DockHwnd, IntPtr.Zero, 0, 0, 0, 0,
                            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                    }
                }
            }
            return triggered;
        }

        foreach (IntPtr targetHwnd in activeTargets)
        {
            if (!_entries.TryGetValue(targetHwnd, out var entry) || !entry.IsShown)
                continue;

            bool occluded = !isBookmarkTopmost && NativeMethods.WindowFromPoint(cursor) != entry.BookmarkHwnd;
            var bounds = new NativeMethods.RECT
            {
                Left = entry.X,
                Top = entry.Y,
                Right = entry.X + entry.Width,
                Bottom = entry.Y + entry.Height
            };
            bool cursorInside = occluded
                ? IsCursorOnRectScreenEdge(entry.Edge, entry.X, entry.Y, entry.Width, entry.Height, cursor)
                : bounds.Contains(cursor);

            if (!cursorInside)
            {
                if (entry.IsHovered)
                {
                    entry.IsHovered = false;
                    entry.LastMouseLeaveTick = nowTick;
                    entry.LastRenderKey = "";
                }
                entry.SuppressHoverUntilLeave = false;
                entry.HoverSinceTick = 0;
                continue;
            }

            if (!entry.IsHovered)
            {
                entry.IsHovered = true;
                entry.LastMouseLeaveTick = 0;
                entry.LastRenderKey = "";
            }

            if (isMouseDown || entry.SuppressHoverUntilLeave || IsHoverSuspended(targetHwnd, nowTick))
            {
                entry.HoverSinceTick = 0;
                continue;
            }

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

        foreach (var dock in _miniDocks.Values)
        {
            if (!dock.IsShown || dock.CurrentSlots.Count == 0) continue;

            bool occluded = !isBookmarkTopmost && NativeMethods.WindowFromPoint(cursor) != dock.DockHwnd;
            var bounds = new NativeMethods.RECT
            {
                Left = dock.X,
                Top = dock.Y,
                Right = dock.X + dock.Width,
                Bottom = dock.Y + dock.Height
            };
            bool edgeHit = occluded && IsCursorOnRectScreenEdge(dock.Key.Edge, dock.X, dock.Y, dock.Width, dock.Height, cursor);
            bool cursorInside = occluded ? edgeHit : bounds.Contains(cursor);

            if (!cursorInside)
            {
                dock.HoverSinceTick = 0;
                dock.LastHoveredSlotForTimer = -1;
                dock.SuppressHoverTargetHwnd = IntPtr.Zero;
                continue;
            }

            if (edgeHit)
            {
                NativeMethods.SetWindowPos(
                    dock.DockHwnd, IntPtr.Zero, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
            }

            int slotIdx = HitTestMiniDockSlot(dock, cursor.X - dock.X, cursor.Y - dock.Y);
            if (slotIdx < 0 || slotIdx >= dock.CurrentSlots.Count)
            {
                dock.HoverSinceTick = 0;
                dock.LastHoveredSlotForTimer = -1;
                continue;
            }

            IntPtr slotHwnd = dock.CurrentSlots[slotIdx].TargetHwnd;
            if (dock.LastHoveredSlotForTimer != slotIdx)
            {
                dock.LastHoveredSlotForTimer = slotIdx;
                dock.HoverSinceTick = nowTick;
                if (dock.SuppressHoverTargetHwnd != slotHwnd)
                    dock.SuppressHoverTargetHwnd = IntPtr.Zero;
                if (hoverDelayMs > 0)
                    continue;
            }

            if (isMouseDown || dock.SuppressHoverTargetHwnd == slotHwnd || !activeSet.Contains(slotHwnd) ||
                IsHoverSuspended(slotHwnd, nowTick))
            {
                dock.HoverSinceTick = 0;
                continue;
            }

            if (dock.HoverSinceTick == 0)
            {
                dock.HoverSinceTick = nowTick;
                continue;
            }

            if (nowTick - dock.HoverSinceTick >= hoverDelayMs && !triggered.Contains(slotHwnd))
            {
                triggered.Add(slotHwnd);
            }
        }

        return triggered;
    }

    private static bool IsCursorOnRectScreenEdge(DockEdge edge, int x, int y, int w, int h, NativeMethods.POINT cursor)
    {
        const int edgeBand = 2;
        return edge switch
        {
            DockEdge.Left => cursor.X <= x + edgeBand && cursor.Y >= y && cursor.Y <= y + h,
            DockEdge.Right => cursor.X >= x + w - edgeBand && cursor.Y >= y && cursor.Y <= y + h,
            DockEdge.Top => cursor.Y <= y + edgeBand && cursor.X >= x && cursor.X <= x + w,
            DockEdge.Bottom => cursor.Y >= y + h - edgeBand && cursor.X >= x && cursor.X <= x + w,
            _ => false
        };
    }

    public void ApplyTopmostState(bool isTopmost)
    {
        _lastIsBookmarkTopmost = isTopmost;
        foreach (var entry in _entries.Values)
        {
            if (entry.BookmarkHwnd == IntPtr.Zero || !NativeMethods.IsWindow(entry.BookmarkHwnd))
                continue;
            if (entry.IsShown || entry.AppliedTopmost != isTopmost)
                ApplyWindowZOrder(entry.BookmarkHwnd, entry.TooltipHwnd, isTopmost, ref entry.AppliedTopmost);
        }
        foreach (var dock in _miniDocks.Values)
        {
            if (dock.DockHwnd == IntPtr.Zero || !NativeMethods.IsWindow(dock.DockHwnd))
                continue;
            if (dock.IsShown || dock.AppliedTopmost != isTopmost)
                ApplyWindowZOrder(dock.DockHwnd, dock.BubbleHwnd, isTopmost, ref dock.AppliedTopmost);
        }
        foreach (var btn in _singleQuickButtons.Values)
        {
            if (btn.ButtonHwnd == IntPtr.Zero || !NativeMethods.IsWindow(btn.ButtonHwnd))
                continue;
            if (btn.IsShown || btn.AppliedTopmost != isTopmost)
                ApplyWindowZOrder(btn.ButtonHwnd, btn.BubbleHwnd, isTopmost, ref btn.AppliedTopmost);
        }
    }

    private static bool IsWindowActuallyTopmost(IntPtr hwnd) =>
        hwnd != IntPtr.Zero &&
        NativeMethods.IsWindow(hwnd) &&
        (NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0;

    private static void MoveBookmarkWindow(IntPtr hwnd, int x, int y, bool isTopmost)
    {
        if (isTopmost)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                x, y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                x, y, 0, 0,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
        }
    }

    public void ReinforceTopmostZOrder(IntPtr excludeFullscreenMonitor = default)
    {
        if (!_lastIsBookmarkTopmost)
            return;

        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
        foreach (var entry in _entries.Values)
        {
            if (!entry.IsShown || entry.BookmarkHwnd == IntPtr.Zero || !NativeMethods.IsWindow(entry.BookmarkHwnd))
                continue;
            if (excludeFullscreenMonitor != IntPtr.Zero && entry.MonitorHandle == excludeFullscreenMonitor)
                continue;

            NativeMethods.SetWindowPos(entry.BookmarkHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            if (entry.TooltipHwnd != IntPtr.Zero && NativeMethods.IsWindow(entry.TooltipHwnd))
                NativeMethods.SetWindowPos(entry.TooltipHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            entry.AppliedTopmost = true;
        }

        foreach (var dock in _miniDocks.Values)
        {
            if (!dock.IsShown || dock.DockHwnd == IntPtr.Zero || !NativeMethods.IsWindow(dock.DockHwnd))
                continue;
            if (excludeFullscreenMonitor != IntPtr.Zero && dock.Key.MonitorHandle == excludeFullscreenMonitor)
                continue;

            NativeMethods.SetWindowPos(dock.DockHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            if (dock.BubbleShown && dock.BubbleHwnd != IntPtr.Zero && NativeMethods.IsWindow(dock.BubbleHwnd))
                NativeMethods.SetWindowPos(dock.BubbleHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            dock.AppliedTopmost = true;
        }

        foreach (var btn in _singleQuickButtons.Values)
        {
            if (!btn.IsShown || btn.ButtonHwnd == IntPtr.Zero || !NativeMethods.IsWindow(btn.ButtonHwnd))
                continue;
            if (excludeFullscreenMonitor != IntPtr.Zero && btn.Key.MonitorHandle == excludeFullscreenMonitor)
                continue;

            NativeMethods.SetWindowPos(btn.ButtonHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            if (btn.BubbleShown && btn.BubbleHwnd != IntPtr.Zero && NativeMethods.IsWindow(btn.BubbleHwnd))
                NativeMethods.SetWindowPos(btn.BubbleHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            btn.AppliedTopmost = true;
        }

        if (_contextMenuOpen && _contextMenuHwnd != IntPtr.Zero && NativeMethods.IsWindow(_contextMenuHwnd))
        {
            NativeMethods.SetWindowPos(_contextMenuHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
        }
    }

    private static void ApplyWindowZOrder(IntPtr mainHwnd, IntPtr auxHwnd, bool isTopmost, ref bool? appliedTopmost)
    {
        IntPtr insertAfter = isTopmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
        NativeMethods.SetWindowPos(mainHwnd, insertAfter, 0, 0, 0, 0, flags);
        if (auxHwnd != IntPtr.Zero && NativeMethods.IsWindow(auxHwnd))
        {
            NativeMethods.SetWindowPos(auxHwnd, insertAfter, 0, 0, 0, 0, flags);
        }
        appliedTopmost = isTopmost;
    }

    public void SyncBookmarks(
        IReadOnlyList<BookmarkRenderRequest> requests,
        PersonalizationSettings personalization,
        BookmarkGlobalSettings bookmarkSettings,
        bool isPaused,
        IntPtr activeFullscreenMonitor,
        bool isBookmarkTopmost = true)
    {
        _lastIsBookmarkTopmost = isBookmarkTopmost;
        _lastLuminousDisplayMode = bookmarkSettings.LuminousDisplayMode;
        _lastTriggerMode = bookmarkSettings.TriggerMode;
        if (isPaused || requests.Count == 0)
        {
            DestroyAll();
            return;
        }

        var visibleRequests = new List<BookmarkRenderRequest>(requests.Count);
        foreach (var req in requests)
        {
            if (req.Edge == DockEdge.None ||
                (req.SlotState != BookmarkSlotState.TrayResident &&
                 (req.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(req.TargetHwnd))))
            {
                continue;
            }
            if (activeFullscreenMonitor != IntPtr.Zero && req.MonitorHandle == activeFullscreenMonitor)
                continue;

            visibleRequests.Add(req);
        }

        if (visibleRequests.Count == 0)
        {
            DestroyAll();
            return;
        }

        bool isDark = ThemeManager.ResolveIsDark(personalization);
        var themeAccent = ThemeManager.ResolveAccentRgb(personalization);
        _lastIsDark = isDark;
        _lastThemeAccent = themeAccent;
        long nowTick = Environment.TickCount64;

        var singleWanted = new HashSet<IntPtr>();
        var singleGroupsWanted = new HashSet<(IntPtr, DockEdge)>();
        var singleQuickWanted = new HashSet<(IntPtr, DockEdge)>();
        var dockWanted = new HashSet<(IntPtr, DockEdge)>();

        var groups = visibleRequests.GroupBy(r => (r.MonitorHandle, r.Edge));
        foreach (var group in groups)
        {
            var sorted = group
                .OrderBy(r => r.MiniDockSlotOrder ?? int.MaxValue)
                .ThenBy(r => r.RuleOrder)
                .ThenBy(r => r.TargetHwnd.ToInt64())
                .ToList();

            var dockItems = sorted.Where(r => r.Style.ShapeStyle != BookmarkShapeStyle.LuminousThread).ToList();
            var singleItems = sorted.Where(r => r.Style.ShapeStyle == BookmarkShapeStyle.LuminousThread).ToList();

            if (dockItems.Count > 0)
            {
                dockWanted.Add(group.Key);
                LayoutAndRenderMiniDock(group.Key.MonitorHandle, group.Key.Edge, dockItems, isDark, themeAccent, bookmarkSettings, isBookmarkTopmost, nowTick);
            }
            if (singleItems.Count > 0)
            {
                singleGroupsWanted.Add(group.Key);
                foreach (var r in singleItems) singleWanted.Add(ResolveSingleEntryKey(r));
                LayoutAndRenderSingleGroup(group.Key.MonitorHandle, group.Key.Edge, singleItems, isDark, themeAccent, bookmarkSettings, isBookmarkTopmost, nowTick);
                if (dockItems.Count == 0 && bookmarkSettings.QuickPanel.ShowDockQuickButton)
                {
                    singleQuickWanted.Add(group.Key);
                    LayoutAndRenderSingleQuickButton(group.Key.MonitorHandle, group.Key.Edge, singleItems, isDark, themeAccent, bookmarkSettings, isBookmarkTopmost, nowTick);
                }
            }
        }

        foreach (IntPtr h in _entries.Keys.Where(k => !singleWanted.Contains(k) && !_entries[k].IsDragging).ToList())
            RemoveEntry(h);

        foreach (var k in _singleGroupOrder.Keys.Where(k => !singleGroupsWanted.Contains(k)).ToList())
            _singleGroupOrder.Remove(k);

        foreach (var k in _singleQuickButtons.Keys.Where(k => !singleQuickWanted.Contains(k)).ToList())
            RemoveSingleQuickButton(k);

        foreach (var k in _miniDocks.Keys.Where(k => !dockWanted.Contains(k) && !_miniDocks[k].IsDraggingPosition).ToList())
            RemoveMiniDock(k);
    }

    private void LayoutAndRenderSingleQuickButton(
        IntPtr monitorHandle,
        DockEdge edge,
        List<BookmarkRenderRequest> singleItems,
        bool isDark,
        (byte R, byte G, byte B) themeAccent,
        BookmarkGlobalSettings bookmarkSettings,
        bool isBookmarkTopmost,
        long nowTick)
    {
        var areas = NativeMethods.GetMonitorAreas(monitorHandle);
        if (areas == null) return;
        var work = areas.Value.WorkArea;
        uint dpi = NativeMethods.GetMonitorDpi(monitorHandle);
        double scale = Math.Max(1.0, dpi / 96.0);
        var key = (monitorHandle, edge);

        if (!_singleQuickButtons.TryGetValue(key, out var btn))
        {
            IntPtr hwnd = CreateBookmarkWindow(isBookmarkTopmost);
            if (hwnd == IntPtr.Zero) return;
            IntPtr bubbleHwnd = CreateBookmarkWindow(isBookmarkTopmost);
            btn = new SingleQuickButtonEntry
            {
                Key = key,
                ButtonHwnd = hwnd,
                BubbleHwnd = bubbleHwnd,
                AppliedTopmost = isBookmarkTopmost
            };
            _singleQuickButtons[key] = btn;
            s_hwndToManager[hwnd] = this;
        }

        btn.Scale = scale;
        bool horiz = edge is DockEdge.Top or DockEdge.Bottom;
        int pw = Math.Max(20, (int)Math.Round((horiz ? 24 : 34) * scale));
        int ph = Math.Max(20, (int)Math.Round((horiz ? 34 : 24) * scale));
        int gap = (int)Math.Round(6 * scale);

        int minX = int.MaxValue, minY = int.MaxValue;
        int maxRight = int.MinValue, maxBottom = int.MinValue;
        foreach (var item in singleItems)
        {
            if (_entries.TryGetValue(ResolveSingleEntryKey(item), out var entry) && entry.IsShown)
            {
                minX = Math.Min(minX, entry.X);
                minY = Math.Min(minY, entry.Y);
                maxRight = Math.Max(maxRight, entry.X + entry.Width);
                maxBottom = Math.Max(maxBottom, entry.Y + entry.Height);
            }
        }

        int x, y;
        if (minX == int.MaxValue)
        {
            x = edge switch
            {
                DockEdge.Left => work.Left,
                DockEdge.Right => work.Right - pw,
                _ => work.Left + Math.Max(0, (work.Width - pw) / 2)
            };
            y = edge switch
            {
                DockEdge.Top => work.Top,
                DockEdge.Bottom => work.Bottom - ph,
                _ => work.Top + Math.Max(0, (work.Height - ph) / 2)
            };
        }
        else if (horiz)
        {
            x = minX - pw - gap;
            if (x < work.Left + 4) x = maxRight + gap;
            x = Math.Clamp(x, work.Left + 4, Math.Max(work.Left + 4, work.Right - pw - 4));
            y = edge == DockEdge.Top ? work.Top : work.Bottom - ph;
        }
        else
        {
            y = minY - ph - gap;
            if (y < work.Top + 4) y = maxBottom + gap;
            y = Math.Clamp(y, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - ph - 4));
            x = edge == DockEdge.Left ? work.Left : work.Right - pw;
        }

        var style = singleItems[0].Style;
        int opacity = btn.IsHovered
            ? Math.Max(65, style.HoverOpacityPercent)
            : Math.Max(35, style.IdleOpacityPercent);
        string renderKey = $"{edge}|{pw}x{ph}|{Math.Round(scale, 2)}|{isDark}|{themeAccent}|{style.ColorAccentMode}|{opacity}|{btn.IsHovered}";
        if (btn.LastRenderKey != renderKey)
        {
            RenderLayeredBitmap(btn.ButtonHwnd, btn.ButtonDib, x, y, pw, ph, g =>
                MiniDockRenderer.RenderStandaloneQuickButton(g, pw, ph, edge, scale, style, isDark, themeAccent, opacity, btn.IsHovered),
                (byte)Math.Clamp(Math.Round(255.0 * opacity / 100.0), 40, 255));
            btn.X = x;
            btn.Y = y;
            btn.Width = pw;
            btn.Height = ph;
            btn.LastRenderKey = renderKey;
        }
        else if (btn.X != x || btn.Y != y)
        {
            MoveBookmarkWindow(btn.ButtonHwnd, x, y, isBookmarkTopmost);
            btn.X = x;
            btn.Y = y;
        }

        if (!btn.IsShown)
        {
            NativeMethods.ShowWindow(btn.ButtonHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            ApplyWindowZOrder(btn.ButtonHwnd, btn.BubbleHwnd, isBookmarkTopmost, ref btn.AppliedTopmost);
            btn.IsShown = true;
        }
        else if (btn.AppliedTopmost != isBookmarkTopmost || (isBookmarkTopmost && !IsWindowActuallyTopmost(btn.ButtonHwnd)))
        {
            ApplyWindowZOrder(btn.ButtonHwnd, btn.BubbleHwnd, isBookmarkTopmost, ref btn.AppliedTopmost);
        }

        // 悬停气泡提示
        if (btn.BubbleHwnd != IntPtr.Zero)
        {
            if (!btn.IsHovered)
            {
                if (btn.BubbleShown)
                {
                    NativeMethods.ShowWindow(btn.BubbleHwnd, NativeMethods.SW_HIDE);
                    btn.BubbleShown = false;
                    btn.LastBubbleKey = "";
                }
            }
            else
            {
                bool recentWheel = btn.LastOpacityWheelPercent > 0 && nowTick - btn.LastOpacityWheelTick <= 1400;
                string label = recentWheel
                    ? LocalizationService.Tr($"书签透明度 {btn.LastOpacityWheelPercent}%", $"Bookmark Opacity {btn.LastOpacityWheelPercent}%")
                    : LocalizationService.Tr("书签快调 · 滚轮调透明", "Quick Tune · Wheel Opacity");
                int bw = (int)Math.Round(Math.Clamp(label.Length * 11 + 30, 86, 260) * scale);
                int bh = (int)Math.Round(30 * scale);
                int bx = edge switch
                {
                    DockEdge.Right => btn.X - bw - gap,
                    DockEdge.Left => btn.X + btn.Width + gap,
                    _ => btn.X + (btn.Width - bw) / 2
                };
                int by = edge switch
                {
                    DockEdge.Top => btn.Y + btn.Height + gap,
                    DockEdge.Bottom => btn.Y - bh - gap,
                    _ => btn.Y + (btn.Height - bh) / 2
                };
                bx = Math.Clamp(bx, work.Left + 4, Math.Max(work.Left + 4, work.Right - bw - 4));
                by = Math.Clamp(by, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - bh - 4));
                string bKey = $"{LocalizationService.CurrentLanguage}|{label}|{isDark}|{bw}x{bh}|{GdiFontProvider.IsPrivateFontActive}";
                if (btn.LastBubbleKey != bKey)
                {
                    RenderLayeredBitmap(btn.BubbleHwnd, btn.BubbleDib, bx, by, bw, bh, g =>
                        MiniDockRenderer.RenderPlainBubble(g, bw, bh, scale, label, isDark),
                        255);
                    btn.BubbleX = bx;
                    btn.BubbleY = by;
                    btn.LastBubbleKey = bKey;
                }
                else if (btn.BubbleX != bx || btn.BubbleY != by || !btn.BubbleShown)
                {
                    PresentLayeredDib(btn.BubbleHwnd, btn.BubbleDib, bx, by, 255);
                    btn.BubbleX = bx;
                    btn.BubbleY = by;
                }
                if (!btn.BubbleShown)
                {
                    NativeMethods.ShowWindow(btn.BubbleHwnd, NativeMethods.SW_SHOWNOACTIVATE);
                    IntPtr insertAfter = isBookmarkTopmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
                    NativeMethods.SetWindowPos(btn.BubbleHwnd, insertAfter, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    btn.BubbleShown = true;
                }
            }
        }
    }

    private void RemoveSingleQuickButton((IntPtr MonitorHandle, DockEdge Edge) key)
    {
        if (_singleQuickButtons.Remove(key, out var btn))
        {
            btn.ButtonDib.Dispose();
            btn.BubbleDib.Dispose();
            if (btn.BubbleHwnd != IntPtr.Zero) NativeMethods.DestroyWindow(btn.BubbleHwnd);
            if (btn.ButtonHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(btn.ButtonHwnd);
                NativeMethods.DestroyWindow(btn.ButtonHwnd);
            }
        }
    }

    private static (int Pw, int Ph) MeasureMiniDockPx(DockEdge edge, int slotCount, double scale, BookmarkStyleSettings style, bool showQuickButton = false)
    {
        int count = Math.Max(1, slotCount);
        var (thick, slotExt) = MiniDockRenderer.ResolveSlotMetrics(style, edge);
        int extraQuick = showQuickButton ? MiniDockRenderer.QuickButtonExtentDip + MiniDockRenderer.QuickButtonDividerDip : 0;
        int length = MiniDockRenderer.DockPaddingDip * 2 + extraQuick + count * slotExt + Math.Max(0, count - 1) * MiniDockRenderer.SlotDividerDip;
        int lw = edge is DockEdge.Top or DockEdge.Bottom ? length : thick;
        int lh = edge is DockEdge.Top or DockEdge.Bottom ? thick : length;
        return (Math.Max(26, (int)Math.Round(lw * scale)), Math.Max(26, (int)Math.Round(lh * scale)));
    }

    private void LayoutAndRenderMiniDock(
        IntPtr monitorHandle,
        DockEdge edge,
        List<BookmarkRenderRequest> sortedItems,
        bool isDark,
        (byte R, byte G, byte B) themeAccent,
        BookmarkGlobalSettings bookmarkSettings,
        bool isBookmarkTopmost,
        long nowTick)
    {
        var areas = NativeMethods.GetMonitorAreas(monitorHandle);
        if (areas == null) return;

        var work = areas.Value.WorkArea;
        uint dpi = NativeMethods.GetMonitorDpi(monitorHandle);
        double scale = Math.Max(1.0, dpi / 96.0);
        var key = (monitorHandle, edge);

        if (!_miniDocks.TryGetValue(key, out var dock))
        {
            IntPtr dockHwnd = CreateBookmarkWindow(isBookmarkTopmost);
            if (dockHwnd == IntPtr.Zero) return;
            IntPtr bubbleHwnd = CreateBookmarkWindow(isBookmarkTopmost);
            dock = new MiniDockEntry
            {
                Key = key,
                DockHwnd = dockHwnd,
                BubbleHwnd = bubbleHwnd,
                AppliedTopmost = isBookmarkTopmost
            };
            _miniDocks[key] = dock;
            s_hwndToManager[dockHwnd] = this;
        }

        dock.Scale = scale;
        dock.CurrentSlots = sortedItems;
        dock.ShowQuickButton = bookmarkSettings.QuickPanel.ShowDockQuickButton;

        DockEdge effectiveEdge = dock.IsDraggingPosition ? dock.PreviewEdge : edge;
        var baseStyle = sortedItems[0].Style.Clone();
        baseStyle.ShapeStyle = BookmarkShapeStyle.MiniDock;
        dock.LastStyle = baseStyle;
        var ctx = new BookmarkRenderContext
        {
            DockEdge = effectiveEdge,
            Scale = scale,
            Style = baseStyle,
            IsDarkTheme = isDark,
            ThemeAccent = themeAccent,
            HoveredSlotIndex = dock.HoveredSlotIndex,
            DragSourceSlotIndex = dock.DragSourceIndex,
            DragInsertSlotIndex = dock.DragInsertIndex,
            IsDraggingPosition = dock.IsDraggingPosition,
            ShowQuickButton = dock.ShowQuickButton,
            IsQuickButtonHovered = dock.IsQuickButtonHovered
        };

        foreach (var item in sortedItems)
        {
            var visual = AppIconColorExtractor.GetVisual(
                item.TargetHwnd,
                item.Pid,
                item.ProcessName,
                string.IsNullOrWhiteSpace(item.ExePath) ? null : item.ExePath);
            var (_, _, _, _, _, _, barR, barG, barB) =
                ResolveColors(item.Style, visual, isDark, themeAccent);
            float unreadInt = ComputeUnreadIntensity(item.HasUnreadPulse, item.UnreadPulseStartTick, nowTick);
            ctx.Slots.Add(new BookmarkSlotInfo
            {
                TargetHwnd = item.TargetHwnd,
                RuleId = item.RuleId,
                Title = item.AppName,
                Visual = visual,
                AccentRgb = (barR, barG, barB),
                IsActiveLocked = item.IsActiveLocked,
                IsPinnedCompare = item.IsPinnedCompare,
                SlotState = item.SlotState,
                HasUnreadPulse = item.HasUnreadPulse,
                UnreadPulseIntensity = unreadInt,
                UnreadCount = item.UnreadCount,
                UnreadSummary = item.UnreadSummary,
                IsMediaPlaying = item.IsMediaPlaying
            });
        }
        ctx.Visual = ctx.Slots.FirstOrDefault(s => s.Visual != null)?.Visual;

        var renderer = BookmarkRendererFactory.Get(BookmarkShapeStyle.MiniDock);
        var (lw, lh) = renderer.MeasureIdleSize(ctx);
        int pw = Math.Max(26, (int)Math.Round(lw * scale));
        int ph = Math.Max(26, (int)Math.Round(lh * scale));

        bool horizontalEdge = edge is DockEdge.Top or DockEdge.Bottom;
        int edgeMargin = (int)Math.Round(12 * scale);
        int spanStart = (horizontalEdge ? work.Left : work.Top) + edgeMargin;
        int spanEnd = (horizontalEdge ? work.Right : work.Bottom) - edgeMargin;
        dock.SpanStart = spanStart;
        dock.SpanEnd = spanEnd;

        int dockLen = horizontalEdge ? pw : ph;
        int pos;
        double? customPct = dock.DragTempPercent;
        if (customPct.HasValue)
        {
            int avail = Math.Max(0, spanEnd - spanStart - dockLen);
            pos = spanStart + (int)Math.Round(avail * Math.Clamp(customPct.Value, 0.0, 1.0));
        }
        else if (bookmarkSettings.BookmarkAnchorMode != BookmarkAnchorMode.FreeFollow)
        {
            pos = bookmarkSettings.BookmarkAnchorMode switch
            {
                BookmarkAnchorMode.Start => Math.Clamp(spanStart, spanStart, Math.Max(spanStart, spanEnd - dockLen)),
                BookmarkAnchorMode.End => Math.Max(spanStart, spanEnd - dockLen),
                _ => spanStart + Math.Max(0, (spanEnd - spanStart - dockLen) / 2)
            };
        }
        else
        {
            double? freePct = bookmarkSettings.TryGetMiniDockOffset(work, edge) ??
                              sortedItems.FirstOrDefault(r => r.EdgeOffsetPercent.HasValue)?.EdgeOffsetPercent;

            if (freePct.HasValue)
            {
                int avail = Math.Max(0, spanEnd - spanStart - dockLen);
                pos = spanStart + (int)Math.Round(avail * Math.Clamp(freePct.Value, 0.0, 1.0));
            }
            else
            {
                var firstRect = sortedItems[0].WindowRect;
                int winStart = horizontalEdge ? firstRect.Left : firstRect.Top;
                int winLen = horizontalEdge ? firstRect.Width : firstRect.Height;
                if (winLen >= 20)
                {
                    int naturalPos = winStart + (winLen - dockLen) / 2;
                    pos = Math.Clamp(naturalPos, spanStart, Math.Max(spanStart, spanEnd - dockLen));
                }
                else
                {
                    pos = spanStart + Math.Max(0, (spanEnd - spanStart - dockLen) / 2);
                }
            }
        }

        int x = edge switch
        {
            DockEdge.Left => work.Left,
            DockEdge.Right => work.Right - pw,
            _ => pos
        };
        int y = edge switch
        {
            DockEdge.Top => work.Top,
            DockEdge.Bottom => work.Bottom - ph,
            _ => pos
        };

        bool animationsEnabled = InteractionMotionHelper.AnimationsEnabled;

        // MiniDock 悬停进度插值（移入 110ms / 移出 140ms CubicOut）与槽位高亮交叉淡入淡出
        float targetHover = dock.IsHovered ? 1f : 0f;
        if (!animationsEnabled)
        {
            dock.HoverProgress = targetHover;
            dock.HoverTargetProgress = targetHover;
            dock.HoverAnimDurationMs = 0;
            dock.PrevHoveredSlotIndex = -1;
            dock.LastTrackedSlotIndex = dock.HoveredSlotIndex;
            dock.SlotHoverBlend = 1f;
            dock.HasActiveHoverAnim = false;
        }
        else
        {
            if (MathF.Abs(dock.HoverTargetProgress - targetHover) > 0.01f)
            {
                dock.HoverStartProgress = dock.HoverProgress;
                dock.HoverTargetProgress = targetHover;
                dock.HoverAnimStartTick = nowTick;
                dock.HoverAnimDurationMs = dock.IsHovered ? 75 : 85;
            }

            bool hoverMoving = false;
            if (dock.HoverAnimDurationMs > 0)
            {
                float ht = Math.Clamp((float)(nowTick - dock.HoverAnimStartTick) / dock.HoverAnimDurationMs, 0f, 1f);
                float he = 1f - MathF.Pow(1f - ht, 3f);
                dock.HoverProgress = dock.HoverStartProgress + (dock.HoverTargetProgress - dock.HoverStartProgress) * he;
                if (ht >= 1f || MathF.Abs(dock.HoverProgress - dock.HoverTargetProgress) <= 0.005f)
                {
                    dock.HoverProgress = dock.HoverTargetProgress;
                    dock.HoverAnimDurationMs = 0;
                }
                else
                {
                    hoverMoving = true;
                }
            }

            if (dock.LastTrackedSlotIndex != dock.HoveredSlotIndex)
            {
                dock.PrevHoveredSlotIndex = dock.LastTrackedSlotIndex;
                dock.LastTrackedSlotIndex = dock.HoveredSlotIndex;
                dock.SlotHoverBlend = 0f;
                dock.SlotAnimStartTick = nowTick;
            }

            bool slotMoving = false;
            if (dock.SlotHoverBlend < 0.995f)
            {
                float st = Math.Clamp((float)(nowTick - dock.SlotAnimStartTick) / 60f, 0f, 1f);
                dock.SlotHoverBlend = 1f - MathF.Pow(1f - st, 3f);
                if (st >= 1f)
                {
                    dock.SlotHoverBlend = 1f;
                    dock.PrevHoveredSlotIndex = -1;
                }
                else
                {
                    slotMoving = true;
                }
            }

            dock.HasActiveHoverAnim = hoverMoving || slotMoving;
        }

        ctx.DockHoverProgress = dock.HoverProgress;
        ctx.PrevHoveredSlotIndex = dock.PrevHoveredSlotIndex;
        ctx.SlotHoverBlend = dock.SlotHoverBlend;
        ctx.OpacityPercent = dock.IsDraggingPosition
            ? 85
            : Math.Clamp((int)Math.Round(baseStyle.IdleOpacityPercent + (baseStyle.HoverOpacityPercent - baseStyle.IdleOpacityPercent) * dock.HoverProgress), 20, 100);

        // MiniDock 展示坐标过阻尼弹簧（拖拽磁吸落位 / 沿边平滑居中）
        int renderX = x;
        int renderY = y;
        if (dock.IsDraggingPosition)
        {
            renderX = dock.DragPreviewX;
            renderY = dock.DragPreviewY;
            dock.DisplayX = renderX;
            dock.DisplayY = renderY;
            dock.VelX = 0f;
            dock.VelY = 0f;
            dock.HasDisplayPos = true;
            dock.HasActiveSpringMotion = false;
            dock.LastSpringTick = nowTick;
        }
        else if (!animationsEnabled || !dock.HasDisplayPos ||
                 MathF.Abs(dock.DisplayX - x) > 600f || MathF.Abs(dock.DisplayY - y) > 600f)
        {
            dock.DisplayX = x;
            dock.DisplayY = y;
            dock.VelX = 0f;
            dock.VelY = 0f;
            dock.HasDisplayPos = true;
            dock.PendingMagneticSnap = false;
            dock.HasActiveSpringMotion = false;
            dock.LastSpringTick = nowTick;
        }
        else
        {
            float dtSec = dock.LastSpringTick > 0
                ? Math.Clamp((nowTick - dock.LastSpringTick) / 1000f, 0.004f, 0.05f)
                : 0.016f;
            dock.LastSpringTick = nowTick;

            bool movingX;
            bool movingY;
            if (dock.PendingMagneticSnap)
            {
                movingX = StepCriticallyDampedSpring(ref dock.DisplayX, ref dock.VelX, x, dtSec, 24f);
                movingY = StepCriticallyDampedSpring(ref dock.DisplayY, ref dock.VelY, y, dtSec, 24f);
                if (!movingX && !movingY) dock.PendingMagneticSnap = false;
            }
            else if (horizontalEdge)
            {
                dock.DisplayY = y;
                dock.VelY = 0f;
                movingY = false;
                movingX = StepCriticallyDampedSpring(ref dock.DisplayX, ref dock.VelX, x, dtSec, 24f);
            }
            else
            {
                dock.DisplayX = x;
                dock.VelX = 0f;
                movingX = false;
                movingY = StepCriticallyDampedSpring(ref dock.DisplayY, ref dock.VelY, y, dtSec, 24f);
            }

            dock.HasActiveSpringMotion = movingX || movingY;
            renderX = (int)MathF.Round(dock.DisplayX);
            renderY = (int)MathF.Round(dock.DisplayY);
        }

        int targetW = dock.IsDraggingPosition ? dock.DragPreviewW : pw;
        int targetH = dock.IsDraggingPosition ? dock.DragPreviewH : ph;
        string slotKey = string.Join(';', ctx.Slots.Select(s => $"{s.TargetHwnd}:{s.RuleId}:{s.Title}:{s.SlotState}:{s.IsActiveLocked}:{s.IsPinnedCompare}:{s.HasUnreadPulse}:{s.UnreadCount}:{s.IsMediaPlaying}:{Math.Round(s.UnreadPulseIntensity, 2)}:{(s.Visual != null ? 1 : 0)}"));
        string renderKey = $"{effectiveEdge}|{targetW}x{targetH}|{Math.Round(scale, 2)}|{isDark}|{themeAccent}|{baseStyle.ColorAccentMode}|{baseStyle.ShowIcon}|{baseStyle.ShowName}|{baseStyle.Alignment}|{ctx.OpacityPercent}|{Math.Round(dock.HoverProgress, 2)}|{dock.HoveredSlotIndex}|{dock.PrevHoveredSlotIndex}|{Math.Round(dock.SlotHoverBlend, 2)}|{dock.DragInsertIndex}|{dock.IsDraggingPosition}|{ctx.ShowQuickButton}|{ctx.IsQuickButtonHovered}|{ctx.Visual != null}|{GdiFontProvider.IsPrivateFontActive}|{slotKey}";

        if (dock.LastRenderKey != renderKey)
        {
            RenderViaRenderer(dock.DockHwnd, dock.DockDib, renderX, renderY, targetW, targetH, renderer, ctx, expandProgress: dock.HoverProgress, hoverGlow: dock.HoverProgress);
            dock.X = renderX;
            dock.Y = renderY;
            dock.Width = targetW;
            dock.Height = targetH;
            dock.LastRenderKey = renderKey;
        }
        else if (!dock.IsDraggingPosition && (dock.X != renderX || dock.Y != renderY))
        {
            MoveBookmarkWindow(dock.DockHwnd, renderX, renderY, isBookmarkTopmost);
            dock.X = renderX;
            dock.Y = renderY;
        }

        if (!dock.IsShown)
        {
            NativeMethods.ShowWindow(dock.DockHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            ApplyWindowZOrder(dock.DockHwnd, dock.BubbleHwnd, isBookmarkTopmost, ref dock.AppliedTopmost);
            dock.IsShown = true;
        }
        else if (dock.AppliedTopmost != isBookmarkTopmost || (isBookmarkTopmost && !IsWindowActuallyTopmost(dock.DockHwnd)))
        {
            ApplyWindowZOrder(dock.DockHwnd, dock.BubbleHwnd, isBookmarkTopmost, ref dock.AppliedTopmost);
        }

        SyncMiniDockBubble(dock, ctx, scale, isDark, isBookmarkTopmost, nowTick);
    }

    public void SetActiveMediaFlyoutTarget(IntPtr targetHwnd)
    {
        if (_activeMediaFlyoutTargetHwnd == targetHwnd) return;
        _activeMediaFlyoutTargetHwnd = targetHwnd;
        if (targetHwnd == IntPtr.Zero) return;

        foreach (var dock in _miniDocks.Values)
        {
            if (dock.BubbleShown &&
                dock.HoveredSlotIndex >= 0 &&
                dock.HoveredSlotIndex < dock.CurrentSlots.Count &&
                dock.CurrentSlots[dock.HoveredSlotIndex].TargetHwnd == targetHwnd)
            {
                HideMiniDockBubble(dock);
            }
        }
    }

    private bool ShouldSuppressMediaTooltip(IntPtr targetHwnd, string processName, BookmarkSlotState slotState, bool isPinnedCompare)
    {
        if (slotState != BookmarkSlotState.Hidden || isPinnedCompare)
            return false;
        if (targetHwnd != IntPtr.Zero && targetHwnd == _activeMediaFlyoutTargetHwnd)
            return true;
        return !string.IsNullOrWhiteSpace(processName) &&
               (ShouldSuppressHiddenMediaBubble?.Invoke(processName) ?? false);
    }

    private static void HideMiniDockBubble(MiniDockEntry dock)
    {
        if (dock.BubbleShown && dock.BubbleHwnd != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(dock.BubbleHwnd, NativeMethods.SW_HIDE);
            dock.BubbleShown = false;
            dock.LastBubbleKey = "";
        }
        dock.HasBubbleDisplayPos = false;
        dock.BubbleVelX = 0f;
        dock.BubbleVelY = 0f;
        dock.BubbleAlpha = 0;
        dock.HasActiveBubbleAnim = false;
    }

    private void SyncMiniDockBubble(MiniDockEntry dock, BookmarkRenderContext ctx, double scale, bool isDark, bool isBookmarkTopmost, long nowTick)
    {
        if (dock.BubbleHwnd == IntPtr.Zero) return;
        bool showQuickBubble = dock.IsHovered && !dock.IsDraggingSlot && !dock.IsDraggingPosition && dock.IsQuickButtonHovered;
        int idx = dock.HoveredSlotIndex;
        if (!showQuickBubble && (!dock.IsHovered || dock.IsDraggingSlot || dock.IsDraggingPosition || idx < 0 || idx >= ctx.Slots.Count))
        {
            HideMiniDockBubble(dock);
            return;
        }

        string bubbleLabel;
        string bKey;
        double slotCenterOffset;
        BookmarkSlotInfo? slot = null;

        if (showQuickBubble)
        {
            bool recentOpacityWheel = dock.LastOpacityWheelPercent > 0 && nowTick - dock.LastOpacityWheelTick <= 1400;
            bubbleLabel = recentOpacityWheel
                ? LocalizationService.Tr($"书签透明度 {dock.LastOpacityWheelPercent}%", $"Bookmark Opacity {dock.LastOpacityWheelPercent}%")
                : LocalizationService.Tr("书签快调 · 滚轮调透明", "Quick Tune · Wheel Opacity");
            slotCenterOffset = (MiniDockRenderer.DockPaddingDip + MiniDockRenderer.QuickButtonExtentDip * 0.5) * scale;
            bKey = $"quick|{LocalizationService.CurrentLanguage}|{bubbleLabel}|{isDark}";
        }
        else
        {
            slot = ctx.Slots[idx];
            string slotProcessName = idx < dock.CurrentSlots.Count ? dock.CurrentSlots[idx].ProcessName : string.Empty;
            if (slot.SlotState == BookmarkSlotState.Visible ||
                (ctx.Style.ShowName && slot.SlotState == BookmarkSlotState.Hidden && !slot.IsPinnedCompare) ||
                ShouldSuppressMediaTooltip(slot.TargetHwnd, slotProcessName, slot.SlotState, slot.IsPinnedCompare))
            {
                HideMiniDockBubble(dock);
                return;
            }

            bool isHoverTrigger = _lastTriggerMode == BookmarkTriggerMode.HoverClassic;
            bubbleLabel = BookmarkGdiPlus.FormatSlotTooltip(
                slot.Title,
                slot.SlotState,
                slot.IsPinnedCompare,
                slot.UnreadSummary,
                slot.IsMediaPlaying,
                isHoverTrigger);
            var (_, slotExtDip) = MiniDockRenderer.ResolveSlotMetrics(dock.LastStyle, ctx.DockEdge);
            slotCenterOffset = (MiniDockRenderer.ResolveSlotStartOffsetDip(dock.ShowQuickButton) + idx * (slotExtDip + MiniDockRenderer.SlotDividerDip) + slotExtDip * 0.5) * scale;
            bKey = $"{LocalizationService.CurrentLanguage}|{isHoverTrigger}|{slot.Title}|{slot.SlotState}|{slot.IsPinnedCompare}|{slot.UnreadSummary}|{slot.IsMediaPlaying}|{isDark}";
        }

        int maxBubbleDip = (!showQuickBubble && slot != null && !string.IsNullOrWhiteSpace(slot.UnreadSummary)) ? 350 : 260;
        int bw = (int)Math.Round(Math.Clamp(bubbleLabel.Length * 11 + 30, 86, maxBubbleDip) * scale);
        int bh = (int)Math.Round(30 * scale);
        int gap = (int)Math.Round(6 * scale);
        bKey = $"{bKey}|{bw}x{bh}|{GdiFontProvider.IsPrivateFontActive}";

        int bx, by;
        switch (ctx.DockEdge)
        {
            case DockEdge.Right:
                bx = dock.X - bw - gap;
                by = (int)Math.Round(dock.Y + slotCenterOffset - bh * 0.5);
                break;
            case DockEdge.Top:
                bx = (int)Math.Round(dock.X + slotCenterOffset - bw * 0.5);
                by = dock.Y + dock.Height + gap;
                break;
            case DockEdge.Bottom:
                bx = (int)Math.Round(dock.X + slotCenterOffset - bw * 0.5);
                by = dock.Y - bh - gap;
                break;
            default:
                bx = dock.X + dock.Width + gap;
                by = (int)Math.Round(dock.Y + slotCenterOffset - bh * 0.5);
                break;
        }

        var monAreas = NativeMethods.GetMonitorAreas(dock.Key.MonitorHandle);
        if (monAreas != null)
        {
            var work = monAreas.Value.WorkArea;
            bx = Math.Clamp(bx, work.Left + 4, Math.Max(work.Left + 4, work.Right - bw - 4));
            by = Math.Clamp(by, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - bh - 4));
        }

        bool animate = InteractionMotionHelper.AnimationsEnabled;
        if (!dock.BubbleShown)
        {
            dock.BubbleDisplayX = bx;
            dock.BubbleDisplayY = by;
            dock.BubbleVelX = 0f;
            dock.BubbleVelY = 0f;
            dock.HasBubbleDisplayPos = true;
            dock.BubbleLastSpringTick = nowTick;
            dock.BubbleFadeStartTick = nowTick;
            dock.BubbleAlpha = animate ? (byte)32 : (byte)255;
        }

        bool fadeMoving = false;
        if (animate && dock.BubbleAlpha < 255)
        {
            float ft = Math.Clamp((float)(nowTick - dock.BubbleFadeStartTick) / 100f, 0f, 1f);
            float fe = 1f - MathF.Pow(1f - ft, 3f);
            dock.BubbleAlpha = (byte)Math.Clamp(Math.Round(32f + 223f * fe), 32, 255);
            fadeMoving = ft < 1f;
            if (ft >= 1f) dock.BubbleAlpha = 255;
        }
        else
        {
            dock.BubbleAlpha = 255;
        }

        bool posMoving = false;
        if (!animate || !dock.HasBubbleDisplayPos ||
            MathF.Abs(dock.BubbleDisplayX - bx) > 400f || MathF.Abs(dock.BubbleDisplayY - by) > 400f)
        {
            dock.BubbleDisplayX = bx;
            dock.BubbleDisplayY = by;
            dock.BubbleVelX = 0f;
            dock.BubbleVelY = 0f;
            dock.HasBubbleDisplayPos = true;
            dock.BubbleLastSpringTick = nowTick;
        }
        else
        {
            float dtSec = dock.BubbleLastSpringTick > 0
                ? Math.Clamp((nowTick - dock.BubbleLastSpringTick) / 1000f, 0.004f, 0.05f)
                : 0.016f;
            dock.BubbleLastSpringTick = nowTick;
            bool mx = StepCriticallyDampedSpring(ref dock.BubbleDisplayX, ref dock.BubbleVelX, bx, dtSec, 28f);
            bool my = StepCriticallyDampedSpring(ref dock.BubbleDisplayY, ref dock.BubbleVelY, by, dtSec, 28f);
            posMoving = mx || my;
        }

        dock.HasActiveBubbleAnim = fadeMoving || posMoving;
        int rx = (int)MathF.Round(dock.BubbleDisplayX);
        int ry = (int)MathF.Round(dock.BubbleDisplayY);

        if (dock.LastBubbleKey != bKey)
        {
            RenderLayeredBitmap(dock.BubbleHwnd, dock.BubbleDib, rx, ry, bw, bh, g =>
            {
                if (showQuickBubble || slot == null)
                    MiniDockRenderer.RenderPlainBubble(g, bw, bh, scale, bubbleLabel, isDark);
                else
                    MiniDockRenderer.RenderSlotTitleBubble(g, bw, bh, scale, slot.Title, isDark, slot.AccentRgb, slot.IsPinnedCompare, slot.SlotState, slot.UnreadSummary, slot.IsMediaPlaying, _lastTriggerMode == BookmarkTriggerMode.HoverClassic);
            }, dock.BubbleAlpha);
            dock.BubbleX = rx;
            dock.BubbleY = ry;
            dock.BubbleW = bw;
            dock.BubbleH = bh;
            dock.LastBubbleKey = bKey;
        }
        else if (dock.BubbleX != rx || dock.BubbleY != ry || fadeMoving || !dock.BubbleShown)
        {
            PresentLayeredDib(dock.BubbleHwnd, dock.BubbleDib, rx, ry, dock.BubbleAlpha);
            dock.BubbleX = rx;
            dock.BubbleY = ry;
        }

        if (!dock.BubbleShown)
        {
            NativeMethods.ShowWindow(dock.BubbleHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            IntPtr insertAfter = isBookmarkTopmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
            NativeMethods.SetWindowPos(dock.BubbleHwnd, insertAfter, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            dock.BubbleShown = true;
        }
        else if (isBookmarkTopmost && !IsWindowActuallyTopmost(dock.BubbleHwnd))
        {
            NativeMethods.SetWindowPos(dock.BubbleHwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void LayoutAndRenderSingleGroup(
        IntPtr monitorHandle,
        DockEdge edge,
        List<BookmarkRenderRequest> items,
        bool isDark,
        (byte R, byte G, byte B) themeAccent,
        BookmarkGlobalSettings bookmarkSettings,
        bool isBookmarkTopmost,
        long nowTick)
    {
        var areas = NativeMethods.GetMonitorAreas(monitorHandle);
        if (areas == null) return;

        var work = areas.Value.WorkArea;
        uint dpi = NativeMethods.GetMonitorDpi(monitorHandle);
        double scale = Math.Max(1.0, dpi / 96.0);

        bool isExpandedList = bookmarkSettings.LuminousDisplayMode == LuminousDisplayMode.ExpandedList;
        _singleGroupOrder[(monitorHandle, edge)] = items;

        bool horizontalEdge = edge is DockEdge.Top or DockEdge.Bottom;
        int edgeMargin = (int)Math.Round(12 * scale);
        int itemGap = (int)Math.Round(6 * scale);

        int spanStart = (horizontalEdge ? work.Left : work.Top) + edgeMargin;
        int spanEnd = (horizontalEdge ? work.Right : work.Bottom) - edgeMargin;

        var rawLayouts = new List<(BookmarkRenderRequest Req, BookmarkEntry? Existing, IBookmarkRenderer Renderer, BookmarkRenderContext Ctx, int W, int H, int Desired, float Progress, float Glow)>(items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            var req = items[i];
            _entries.TryGetValue(ResolveSingleEntryKey(req), out var existing);
            var visual = AppIconColorExtractor.GetVisual(
                req.TargetHwnd,
                req.Pid,
                req.ProcessName,
                string.IsNullOrWhiteSpace(req.ExePath) ? null : req.ExePath);
            float unreadInt = ComputeUnreadIntensity(req.HasUnreadPulse, req.UnreadPulseStartTick, nowTick);

            float targetProg = 0f;
            float hoverGlow = 0f;
            int opacityPct = req.Style.IdleOpacityPercent;

            if (existing != null)
            {
                bool hovered = existing.IsHovered;
                targetProg = hovered ? 1f : 0f;

                if (!InteractionMotionHelper.AnimationsEnabled)
                {
                    existing.ExpandProgress = targetProg;
                    existing.AnimTargetProgress = targetProg;
                    existing.AnimDurationMs = 0;
                }
                else
                {
                    if (MathF.Abs(existing.AnimTargetProgress - targetProg) > 0.01f)
                    {
                        existing.AnimStartProgress = existing.ExpandProgress;
                        existing.AnimTargetProgress = targetProg;
                        existing.AnimStartTick = nowTick;
                        existing.AnimDurationMs = hovered ? (isExpandedList ? 130 : 160) : 130;
                    }

                    if (existing.AnimDurationMs > 0)
                    {
                        float t = Math.Clamp((float)(nowTick - existing.AnimStartTick) / existing.AnimDurationMs, 0f, 1f);
                        float eased = 1f - MathF.Pow(1f - t, 3f); // Ease-Out Cubic
                        existing.ExpandProgress = existing.AnimStartProgress + (existing.AnimTargetProgress - existing.AnimStartProgress) * eased;
                        if (t >= 1f || MathF.Abs(existing.ExpandProgress - existing.AnimTargetProgress) <= 0.005f)
                        {
                            existing.ExpandProgress = existing.AnimTargetProgress;
                            existing.AnimDurationMs = 0;
                        }
                    }
                }

                hoverGlow = existing.ExpandProgress;
                opacityPct = isExpandedList
                    ? Math.Clamp((int)Math.Round(req.Style.IdleOpacityPercent + (100 - req.Style.IdleOpacityPercent) * existing.ExpandProgress), 25, 100)
                    : Math.Clamp((int)Math.Round(req.Style.IdleOpacityPercent + (req.Style.HoverOpacityPercent - req.Style.IdleOpacityPercent) * existing.ExpandProgress), 20, 100);
            }

            float curProg = existing?.ExpandProgress ?? 0f;
            var ctx = new BookmarkRenderContext
            {
                DockEdge = edge,
                Scale = scale,
                Style = req.Style,
                LuminousDisplayMode = bookmarkSettings.LuminousDisplayMode,
                Title = req.AppName,
                Visual = visual,
                ThemeAccent = themeAccent,
                IsDarkTheme = isDark,
                IsActiveLocked = req.IsActiveLocked,
                IsPinnedCompare = req.IsPinnedCompare,
                SlotState = req.SlotState,
                HasUnreadPulse = req.HasUnreadPulse,
                UnreadPulseIntensity = unreadInt,
                UnreadCount = req.UnreadCount,
                UnreadSummary = req.UnreadSummary,
                IsMediaPlaying = req.IsMediaPlaying,
                OpacityPercent = opacityPct,
                IsDraggingPosition = existing != null && (existing.IsDragging || existing.IsShiftReordering)
            };

            var renderer = BookmarkRendererFactory.Get(req.Style.ShapeStyle);
            var (iw, ih) = renderer.MeasureIdleSize(ctx);
            var (ew, eh) = renderer.MeasureExpandedSize(ctx);

            int lw = (int)Math.Round(iw + (ew - iw) * curProg);
            int lh = (int)Math.Round(ih + (eh - ih) * curProg);
            int pw = Math.Max(14, (int)Math.Round(lw * scale));
            int ph = Math.Max(14, (int)Math.Round(lh * scale));

            rawLayouts.Add((req, existing, renderer, ctx, pw, ph, 0, curProg, hoverGlow));
        }

        int count = rawLayouts.Count;
        int availAxis = Math.Max(40, spanEnd - spanStart);
        int effectiveGap = itemGap;
        int sumAxis = 0;
        for (int i = 0; i < count; i++)
            sumAxis += horizontalEdge ? rawLayouts[i].W : rawLayouts[i].H;

        if (isExpandedList && count > 1 && sumAxis + effectiveGap * (count - 1) > availAxis)
        {
            int minAxisFloor = Math.Max(16, (int)Math.Round((horizontalEdge ? 36 : 22) * scale));
            int minGap = Math.Max(2, (int)Math.Round(2 * scale));
            int maxTotalGap = Math.Max(0, availAxis - count * minAxisFloor);
            effectiveGap = Math.Clamp(maxTotalGap / (count - 1), minGap, itemGap);

            int budget = Math.Max(count * 16, availAxis - effectiveGap * (count - 1));
            if (sumAxis > budget && sumAxis > 0)
            {
                double ratio = (double)budget / sumAxis;
                sumAxis = 0;
                for (int i = 0; i < count; i++)
                {
                    var item = rawLayouts[i];
                    int curAxis = horizontalEdge ? item.W : item.H;
                    int nextAxis = Math.Max(minAxisFloor, (int)Math.Floor(curAxis * ratio));
                    if (horizontalEdge)
                        rawLayouts[i] = item with { W = nextAxis };
                    else
                        rawLayouts[i] = item with { H = nextAxis };
                    sumAxis += nextAxis;
                }

                // 兜底微调防止极多书签时溢出
                int idx = count - 1;
                while (sumAxis > budget && idx >= 0)
                {
                    var item = rawLayouts[idx];
                    int curAxis = horizontalEdge ? item.W : item.H;
                    int reduce = Math.Min(curAxis - 16, sumAxis - budget);
                    if (reduce > 0)
                    {
                        if (horizontalEdge)
                            rawLayouts[idx] = item with { W = curAxis - reduce };
                        else
                            rawLayouts[idx] = item with { H = curAxis - reduce };
                        sumAxis -= reduce;
                    }
                    idx--;
                }
            }
        }

        int[] positions;
        if (bookmarkSettings.BookmarkAnchorMode != BookmarkAnchorMode.FreeFollow)
        {
            int groupLen = sumAxis + effectiveGap * Math.Max(0, count - 1);
            int groupStart = bookmarkSettings.BookmarkAnchorMode switch
            {
                BookmarkAnchorMode.Start => Math.Clamp(spanStart, spanStart, Math.Max(spanStart, spanEnd - groupLen)),
                BookmarkAnchorMode.End => Math.Max(spanStart, spanEnd - groupLen),
                _ => spanStart + Math.Max(0, (availAxis - groupLen) / 2)
            };

            positions = new int[count];
            int cursorPos = groupStart;
            for (int i = 0; i < count; i++)
            {
                positions[i] = cursorPos;
                cursorPos += (horizontalEdge ? rawLayouts[i].W : rawLayouts[i].H) + effectiveGap;
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                var item = rawLayouts[i];
                var req = item.Req;
                int len = horizontalEdge ? item.W : item.H;
                int desired;
                if (req.EdgeOffsetPercent.HasValue)
                {
                    int avail = Math.Max(0, spanEnd - spanStart - len);
                    desired = spanStart + (int)Math.Round(avail * Math.Clamp(req.EdgeOffsetPercent.Value, 0.0, 1.0));
                }
                else
                {
                    int winStart = horizontalEdge ? req.WindowRect.Left : req.WindowRect.Top;
                    int winLen = horizontalEdge ? req.WindowRect.Width : req.WindowRect.Height;
                    if (winLen >= 20)
                    {
                        int naturalPos = winStart + (winLen - len) / 2;
                        desired = Math.Clamp(naturalPos, spanStart, Math.Max(spanStart, spanEnd - len));
                    }
                    else
                    {
                        desired = spanStart + Math.Max(0, (spanEnd - spanStart - len) / 2);
                    }
                }
                rawLayouts[i] = item with { Desired = desired };
            }

            rawLayouts.Sort((a, b) =>
            {
                int cmp = a.Desired.CompareTo(b.Desired);
                if (cmp != 0) return cmp;
                int oa = a.Req.MiniDockSlotOrder ?? int.MaxValue;
                int ob = b.Req.MiniDockSlotOrder ?? int.MaxValue;
                cmp = oa.CompareTo(ob);
                if (cmp != 0) return cmp;
                cmp = a.Req.RuleOrder.CompareTo(b.Req.RuleOrder);
                if (cmp != 0) return cmp;
                return a.Req.TargetHwnd.ToInt64().CompareTo(b.Req.TargetHwnd.ToInt64());
            });

            var packedSpecs = new (int Desired, int Length)[count];
            for (int i = 0; i < count; i++)
            {
                packedSpecs[i] = (rawLayouts[i].Desired, horizontalEdge ? rawLayouts[i].W : rawLayouts[i].H);
            }
            positions = PackAxisPositions(packedSpecs, spanStart, spanEnd, effectiveGap);
        }

        for (int i = 0; i < rawLayouts.Count; i++)
        {
            var item = rawLayouts[i];
            int x = edge switch
            {
                DockEdge.Left => work.Left,
                DockEdge.Right => work.Right - item.W,
                _ => positions[i]
            };
            int y = edge switch
            {
                DockEdge.Top => work.Top,
                DockEdge.Bottom => work.Bottom - item.H,
                _ => positions[i]
            };

            ApplySingleBookmarkEntry(item.Req, item.Renderer, item.Ctx, x, y, item.W, item.H, spanStart, spanEnd, item.Progress, item.Glow, isBookmarkTopmost, nowTick);
        }
    }

    private void ApplySingleBookmarkEntry(
        BookmarkRenderRequest req,
        IBookmarkRenderer renderer,
        BookmarkRenderContext ctx,
        int x, int y, int width, int height,
        int spanStart, int spanEnd,
        float expandProgress, float hoverGlow,
        bool isBookmarkTopmost,
        long nowTick)
    {
        IntPtr entryKey = ResolveSingleEntryKey(req);
        if (!_entries.TryGetValue(entryKey, out var entry))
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
            _entries[entryKey] = entry;
            s_hwndToManager[bmHwnd] = this;
        }
        entry.TargetHwnd = req.TargetHwnd;

        entry.RuleId = req.RuleId;
        entry.AppName = req.AppName;
        entry.Pid = req.Pid;
        entry.ProcessName = req.ProcessName;
        entry.ExePath = req.ExePath;
        entry.SlotState = req.SlotState;
        entry.IsWindowPinned = req.IsWindowPinned;
        entry.IsTaskbarHidden = req.IsTaskbarHidden;
        entry.IsTrayHidden = req.IsTrayHidden;
        entry.HasUnread = req.UnreadCount > 0 || req.HasUnreadPulse;
        entry.LastStyle = req.Style;
        entry.Edge = entry.IsDragging ? entry.PreviewEdge : req.Edge;
        entry.MonitorHandle = req.MonitorHandle;
        entry.IsPinnedCompare = req.IsPinnedCompare;
        entry.SpanStart = spanStart;
        entry.SpanEnd = spanEnd;
        entry.HoverGlow = hoverGlow;

        if (entry.IsDragging)
        {
            ctx.DockEdge = entry.PreviewEdge;
            ctx.OpacityPercent = 85;
        }
        int targetW = entry.IsDragging ? entry.DragPreviewW : width;
        int targetH = entry.IsDragging ? entry.DragPreviewH : height;

        // 展示坐标临界阻尼弹簧（仅驱动展示坐标，绝不改变 BookmarkAnchorMode / EdgeOffsetPercent / 目标位置）
        int displayX = x;
        int displayY = y;
        bool animationsEnabled = InteractionMotionHelper.AnimationsEnabled;
        if (entry.IsDragging)
        {
            displayX = entry.DragPreviewX;
            displayY = entry.DragPreviewY;
            entry.DisplayX = displayX;
            entry.DisplayY = displayY;
            entry.VelX = 0f;
            entry.VelY = 0f;
            entry.HasDisplayPos = true;
            entry.HasActiveSpringMotion = false;
            entry.LastSpringTick = nowTick;
        }
        else if (entry.IsShiftReordering)
        {
            displayX = entry.ReorderPreviewX;
            displayY = entry.ReorderPreviewY;
            entry.DisplayX = displayX;
            entry.DisplayY = displayY;
            entry.VelX = 0f;
            entry.VelY = 0f;
            entry.HasDisplayPos = true;
            entry.HasActiveSpringMotion = false;
            entry.LastSpringTick = nowTick;
        }
        else if (!animationsEnabled || !entry.HasDisplayPos ||
                 MathF.Abs(entry.DisplayX - x) > 600f || MathF.Abs(entry.DisplayY - y) > 600f)
        {
            entry.DisplayX = x;
            entry.DisplayY = y;
            entry.VelX = 0f;
            entry.VelY = 0f;
            entry.HasDisplayPos = true;
            entry.PendingMagneticSnap = false;
            entry.HasActiveSpringMotion = false;
            entry.LastSpringTick = nowTick;
        }
        else
        {
            float dtSec = entry.LastSpringTick > 0
                ? Math.Clamp((nowTick - entry.LastSpringTick) / 1000f, 0.004f, 0.05f)
                : 0.016f;
            entry.LastSpringTick = nowTick;

            bool horizEdge = req.Edge is DockEdge.Top or DockEdge.Bottom;
            bool movingX;
            bool movingY;
            if (entry.PendingMagneticSnap)
            {
                movingX = StepCriticallyDampedSpring(ref entry.DisplayX, ref entry.VelX, x, dtSec, 24f);
                movingY = StepCriticallyDampedSpring(ref entry.DisplayY, ref entry.VelY, y, dtSec, 24f);
                if (!movingX && !movingY) entry.PendingMagneticSnap = false;
            }
            else if (horizEdge)
            {
                // 顶/底贴边法向轴严格紧贴屏幕边缘，仅沿边堆叠轴弹簧平滑重排
                entry.DisplayY = y;
                entry.VelY = 0f;
                movingY = false;
                movingX = StepCriticallyDampedSpring(ref entry.DisplayX, ref entry.VelX, x, dtSec, 24f);
            }
            else
            {
                // 左/右贴边法向轴严格紧贴屏幕边缘，微探/光丝展开零缝隙，仅沿边堆叠轴弹簧平滑重排
                entry.DisplayX = x;
                entry.VelX = 0f;
                movingX = false;
                movingY = StepCriticallyDampedSpring(ref entry.DisplayY, ref entry.VelY, y, dtSec, 24f);
            }

            entry.HasActiveSpringMotion = movingX || movingY;
            displayX = (int)MathF.Round(entry.DisplayX);
            displayY = (int)MathF.Round(entry.DisplayY);
        }

        string renderKey = string.Join('|',
            req.AppName, ctx.DockEdge, req.Style.ShapeStyle, ctx.LuminousDisplayMode, req.Style.ColorAccentMode,
            req.Style.ShowIcon, req.Style.ShowName, req.Style.FontSize, req.Style.Alignment,
            req.Style.ColorMode, req.Style.ColorScope, req.Style.CustomColorHex, ctx.ThemeAccent,
            targetW, targetH, Math.Round(ctx.Scale, 2), ctx.IsDarkTheme,
            ctx.OpacityPercent, Math.Round(expandProgress, 2), Math.Round(hoverGlow, 2),
            req.SlotState, req.IsPinnedCompare, req.HasUnreadPulse, req.UnreadCount, req.IsMediaPlaying, Math.Round(ctx.UnreadPulseIntensity, 2),
            ctx.IsDraggingPosition, ctx.Visual != null, GdiFontProvider.IsPrivateFontActive);

        bool needRedraw = entry.LastRenderKey != renderKey;
        bool needMove = !entry.IsDragging && !entry.IsShiftReordering &&
                        (entry.X != displayX || entry.Y != displayY || entry.Width != targetW || entry.Height != targetH);

        if (needRedraw)
        {
            RenderViaRenderer(entry.BookmarkHwnd, entry.SurfaceDib, displayX, displayY, targetW, targetH, renderer, ctx, expandProgress, hoverGlow);
            entry.X = displayX;
            entry.Y = displayY;
            entry.Width = targetW;
            entry.Height = targetH;
            entry.LastRenderKey = renderKey;
        }
        else if (needMove)
        {
            MoveBookmarkWindow(entry.BookmarkHwnd, displayX, displayY, isBookmarkTopmost);
            entry.X = displayX;
            entry.Y = displayY;
        }

        string tipText = (req.SlotState == BookmarkSlotState.Visible ||
                          ShouldSuppressMediaTooltip(req.TargetHwnd, req.ProcessName, req.SlotState, req.IsPinnedCompare))
            ? string.Empty
            : BookmarkGdiPlus.FormatSlotTooltip(req.AppName, req.SlotState, req.IsPinnedCompare, req.UnreadSummary, req.IsMediaPlaying, _lastTriggerMode == BookmarkTriggerMode.HoverClassic);
        if (needMove || entry.LastTipText != tipText)
        {
            UpdateTooltip(entry, tipText, width, height);
            entry.LastTipText = tipText;
        }

        if (!entry.IsShown)
        {
            NativeMethods.ShowWindow(entry.BookmarkHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            ApplyWindowZOrder(entry.BookmarkHwnd, entry.TooltipHwnd, isBookmarkTopmost, ref entry.AppliedTopmost);
            entry.IsShown = true;
        }
        else if (entry.AppliedTopmost != isBookmarkTopmost || (isBookmarkTopmost && !IsWindowActuallyTopmost(entry.BookmarkHwnd)))
        {
            ApplyWindowZOrder(entry.BookmarkHwnd, entry.TooltipHwnd, isBookmarkTopmost, ref entry.AppliedTopmost);
        }
    }

    private static float ComputeUnreadIntensity(bool hasUnread, long startTick, long nowTick)
    {
        if (!hasUnread) return 0f;
        long elapsed = nowTick - startTick;
        if (elapsed > 3600) return 0.7f; // 3 周期呼吸后定格常亮，确保 0% CPU
        double phase = (elapsed % 1200) / 1200.0 * Math.PI * 2.0;
        return (float)(0.5 + 0.5 * Math.Sin(phase));
    }

    private static void RenderViaRenderer(
        IntPtr hwnd,
        LayeredDibBuffer dib,
        int screenX, int screenY, int width, int height,
        IBookmarkRenderer renderer,
        BookmarkRenderContext ctx,
        float expandProgress, float hoverGlow)
    {
        byte winAlpha = (byte)Math.Clamp(Math.Round(255.0 * ctx.OpacityPercent / 100.0), 40, 255);
        RenderLayeredBitmap(hwnd, dib, screenX, screenY, width, height, g =>
        {
            renderer.Render(g, width, height, ctx, expandProgress, hoverGlow);
            if (ctx.IsDraggingPosition)
            {
                BookmarkGdiPlus.DrawDragHighlightBorder(g, width, height, ctx.Scale);
            }
        }, winAlpha);
    }

    private static void RenderLayeredBitmap(
        IntPtr hwnd,
        LayeredDibBuffer dib,
        int screenX, int screenY, int width, int height,
        Action<IntPtr> drawAction,
        byte windowAlpha = 255)
    {
        if (!BookmarkGdiPlus.IsInitialized || width <= 0 || height <= 0) return;
        if (!dib.Ensure(width, height)) return;

        int stride = width * 4;
        if (BookmarkGdiPlus.GdipCreateBitmapFromScan0(width, height, stride, 0xE200B, dib.BitsPtr, out IntPtr gdipBmp) == 0 && gdipBmp != IntPtr.Zero)
        {
            try
            {
                if (BookmarkGdiPlus.GdipGetImageGraphicsContext(gdipBmp, out IntPtr g) == 0 && g != IntPtr.Zero)
                {
                    try
                    {
                        BookmarkGdiPlus.GdipGraphicsClear(g, 0x00000000);
                        BookmarkGdiPlus.GdipSetSmoothingMode(g, 4);
                        BookmarkGdiPlus.GdipSetInterpolationMode(g, 7);
                        BookmarkGdiPlus.GdipSetTextRenderingHint(g, 3);
                        drawAction(g);
                    }
                    finally
                    {
                        BookmarkGdiPlus.GdipDeleteGraphics(g);
                    }
                }
            }
            finally
            {
                BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
            }
        }

        PresentLayeredDib(hwnd, dib, screenX, screenY, windowAlpha);
    }

    private static void PresentLayeredDib(
        IntPtr hwnd,
        LayeredDibBuffer dib,
        int screenX, int screenY,
        byte windowAlpha = 255)
    {
        if (hwnd == IntPtr.Zero || dib.MemDc == IntPtr.Zero || dib.Width <= 0 || dib.Height <= 0) return;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            var dstPt = new NativeMethods.POINT { X = screenX, Y = screenY };
            var size = new NativeMethods.SIZE { cx = dib.Width, cy = dib.Height };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = windowAlpha,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                hwnd, screenDc, ref dstPt, ref size, dib.MemDc, ref srcPt, 0, ref blend, NativeMethods.ULW_ALPHA);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    internal static int[] PackAxisPositions(
        IReadOnlyList<(int Desired, int Length)> sortedItems,
        int spanStart, int spanEnd, int itemGap)
    {
        var positions = new int[sortedItems.Count];
        if (sortedItems.Count == 0) return positions;

        for (int i = 0; i < sortedItems.Count; i++)
        {
            int len = sortedItems[i].Length;
            int pos = Math.Clamp(sortedItems[i].Desired, spanStart, Math.Max(spanStart, spanEnd - len));
            if (i > 0)
            {
                int minPos = positions[i - 1] + sortedItems[i - 1].Length + itemGap;
                if (pos < minPos) pos = minPos;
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

    public static (byte BgR, byte BgG, byte BgB, byte TextR, byte TextG, byte TextB, byte BarR, byte BarG, byte BarB)
        ResolveColors(
            BookmarkStyleSettings style,
            AppIconColorExtractor.CachedAppVisual? visual,
            bool isDark,
            (byte R, byte G, byte B) themeAccent)
    {
        var (bgR, bgG, bgB, _, txtR, txtG, txtB, barR, barG, barB) =
            BookmarkGdiPlus.ResolveSurfacePalette(style, visual, isDark, themeAccent, style.IdleOpacityPercent);
        return (bgR, bgG, bgB, txtR, txtG, txtB, barR, barG, barB);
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
            exStyle, BookmarkClassName, "EdgeStudioBookmark", NativeMethods.WS_POPUP,
            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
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
            "tooltips_class32", "",
            NativeMethods.WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
            0, 0, 0, 0, ownerBookmarkHwnd, IntPtr.Zero, hInst, IntPtr.Zero);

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
            finally { Marshal.FreeHGlobal(pTi); }
        }
        finally
        {
            if (ti.lpszText != IntPtr.Zero) Marshal.FreeHGlobal(ti.lpszText);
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

    private void RemoveEntry(IntPtr targetHwnd)
    {
        if (_entries.Remove(targetHwnd, out var entry))
        {
            entry.SurfaceDib.Dispose();
            if (entry.TooltipHwnd != IntPtr.Zero)
                NativeMethods.DestroyWindow(entry.TooltipHwnd);
            if (entry.BookmarkHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(entry.BookmarkHwnd);
                NativeMethods.DestroyWindow(entry.BookmarkHwnd);
            }
        }
    }

    private void RemoveMiniDock((IntPtr MonitorHandle, DockEdge Edge) key)
    {
        if (_miniDocks.Remove(key, out var dock))
        {
            dock.DockDib.Dispose();
            dock.BubbleDib.Dispose();
            if (dock.BubbleHwnd != IntPtr.Zero)
                NativeMethods.DestroyWindow(dock.BubbleHwnd);
            if (dock.DockHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(dock.DockHwnd);
                NativeMethods.DestroyWindow(dock.DockHwnd);
            }
        }
    }

    public void DestroyAll()
    {
        CloseContextMenu();
        foreach (var entry in _entries.Values)
        {
            entry.SurfaceDib.Dispose();
            if (entry.TooltipHwnd != IntPtr.Zero) NativeMethods.DestroyWindow(entry.TooltipHwnd);
            if (entry.BookmarkHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(entry.BookmarkHwnd);
                NativeMethods.DestroyWindow(entry.BookmarkHwnd);
            }
        }
        _entries.Clear();

        foreach (var dock in _miniDocks.Values)
        {
            dock.DockDib.Dispose();
            dock.BubbleDib.Dispose();
            if (dock.BubbleHwnd != IntPtr.Zero) NativeMethods.DestroyWindow(dock.BubbleHwnd);
            if (dock.DockHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(dock.DockHwnd);
                NativeMethods.DestroyWindow(dock.DockHwnd);
            }
        }
        _miniDocks.Clear();
        foreach (var btn in _singleQuickButtons.Values)
        {
            btn.ButtonDib.Dispose();
            btn.BubbleDib.Dispose();
            if (btn.BubbleHwnd != IntPtr.Zero) NativeMethods.DestroyWindow(btn.BubbleHwnd);
            if (btn.ButtonHwnd != IntPtr.Zero)
            {
                s_hwndToManager.Remove(btn.ButtonHwnd);
                NativeMethods.DestroyWindow(btn.ButtonHwnd);
            }
        }
        _singleQuickButtons.Clear();
        _singleGroupOrder.Clear();
        _hoverSuspendedUntil.Clear();
    }

    private static IntPtr ResolveSingleEntryKey(BookmarkRenderRequest req)
    {
        if (req.TargetHwnd != IntPtr.Zero)
            return req.TargetHwnd;
        string seed = !string.IsNullOrWhiteSpace(req.RuleId) ? req.RuleId : req.ProcessName;
        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(seed ?? string.Empty);
        long v = -((long)(uint)hash + 1L);
        return new IntPtr(v);
    }

    public bool TryGetBookmarkAnchorRect(IntPtr targetHwnd, string? ruleId, out NativeMethods.RECT bookmarkRect)
    {
        bookmarkRect = default;
        if (targetHwnd != IntPtr.Zero && _entries.TryGetValue(targetHwnd, out var exact) && exact.Width > 0 && exact.Height > 0)
        {
            bookmarkRect = new NativeMethods.RECT
            {
                Left = exact.X,
                Top = exact.Y,
                Right = exact.X + exact.Width,
                Bottom = exact.Y + exact.Height
            };
            return true;
        }

        if (!string.IsNullOrWhiteSpace(ruleId))
        {
            foreach (var e in _entries.Values)
            {
                if (string.Equals(e.RuleId, ruleId, StringComparison.OrdinalIgnoreCase) && e.Width > 0 && e.Height > 0)
                {
                    bookmarkRect = new NativeMethods.RECT
                    {
                        Left = e.X,
                        Top = e.Y,
                        Right = e.X + e.Width,
                        Bottom = e.Y + e.Height
                    };
                    return true;
                }
            }
        }

        foreach (var dock in _miniDocks.Values)
        {
            if (dock.CurrentSlots.Count == 0 || dock.Width <= 0 || dock.Height <= 0)
                continue;
            for (int i = 0; i < dock.CurrentSlots.Count; i++)
            {
                var slot = dock.CurrentSlots[i];
                bool match = (targetHwnd != IntPtr.Zero && slot.TargetHwnd == targetHwnd) ||
                             (!string.IsNullOrWhiteSpace(ruleId) && string.Equals(slot.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
                if (match)
                {
                    bookmarkRect = GetMiniDockSlotRect(dock, i);
                    return true;
                }
            }
        }

        return false;
    }

    public bool TryGetHoveredHiddenBookmark(NativeMethods.POINT cursor, out BookmarkHoverSnapshot? snapshot)
    {
        snapshot = null;
        if (_contextMenuOpen ||
            NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) < 0 ||
            NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) < 0)
        {
            return false;
        }

        foreach (var entry in _entries.Values)
        {
            if (!entry.IsShown || entry.SlotState != BookmarkSlotState.Hidden || entry.IsDragging || entry.IsShiftReordering || entry.IsPressedInside)
                continue;

            var bounds = new NativeMethods.RECT
            {
                Left = entry.X,
                Top = entry.Y,
                Right = entry.X + entry.Width,
                Bottom = entry.Y + entry.Height
            };
            if (!entry.IsHovered && !bounds.Contains(cursor))
                continue;

            snapshot = new BookmarkHoverSnapshot(
                entry.TargetHwnd,
                entry.ProcessName,
                entry.ExePath,
                entry.Edge,
                bounds,
                bounds,
                entry.MonitorHandle,
                entry.HoverSinceTick);
            return true;
        }

        foreach (var dock in _miniDocks.Values)
        {
            if (!dock.IsShown || dock.IsDraggingPosition || dock.IsDraggingSlot || dock.IsPressedInside || dock.CurrentSlots.Count == 0)
                continue;

            var dockBounds = new NativeMethods.RECT
            {
                Left = dock.X,
                Top = dock.Y,
                Right = dock.X + dock.Width,
                Bottom = dock.Y + dock.Height
            };
            if (!dock.IsHovered && !dockBounds.Contains(cursor))
                continue;

            int idx = dock.HoveredSlotIndex >= 0 && dock.HoveredSlotIndex < dock.CurrentSlots.Count
                ? dock.HoveredSlotIndex
                : HitTestMiniDockSlot(dock, cursor.X - dock.X, cursor.Y - dock.Y);
            if (idx < 0 || idx >= dock.CurrentSlots.Count)
                continue;

            var slot = dock.CurrentSlots[idx];
            if (slot.SlotState != BookmarkSlotState.Hidden)
                continue;

            var slotRect = GetMiniDockSlotRect(dock, idx);
            snapshot = new BookmarkHoverSnapshot(
                slot.TargetHwnd,
                slot.ProcessName,
                slot.ExePath,
                dock.Key.Edge,
                slotRect,
                dockBounds,
                dock.Key.MonitorHandle,
                dock.HoverSinceTick);
            return true;
        }

        return false;
    }

    public bool IsCursorHoveringTargetBookmark(IntPtr targetHwnd, NativeMethods.POINT cursor)
    {
        if (targetHwnd == IntPtr.Zero) return false;

        if (_entries.TryGetValue(targetHwnd, out var entry) && entry.IsShown)
        {
            var bounds = new NativeMethods.RECT
            {
                Left = entry.X,
                Top = entry.Y,
                Right = entry.X + entry.Width,
                Bottom = entry.Y + entry.Height
            };
            if (entry.IsHovered || bounds.Contains(cursor, inflate: 2))
                return true;
        }

        foreach (var dock in _miniDocks.Values)
        {
            if (!dock.IsShown || dock.CurrentSlots.Count == 0) continue;
            var dockBounds = new NativeMethods.RECT
            {
                Left = dock.X,
                Top = dock.Y,
                Right = dock.X + dock.Width,
                Bottom = dock.Y + dock.Height
            };
            if (!dock.IsHovered && !dockBounds.Contains(cursor, inflate: 2))
                continue;

            int idx = dock.HoveredSlotIndex >= 0 && dock.HoveredSlotIndex < dock.CurrentSlots.Count
                ? dock.HoveredSlotIndex
                : HitTestMiniDockSlot(dock, cursor.X - dock.X, cursor.Y - dock.Y);
            if (idx >= 0 && idx < dock.CurrentSlots.Count && dock.CurrentSlots[idx].TargetHwnd == targetHwnd)
                return true;
        }

        return false;
    }

    private static NativeMethods.RECT GetMiniDockSlotRect(MiniDockEntry dock, int slotIndex)
    {
        bool horiz = dock.Key.Edge is DockEdge.Top or DockEdge.Bottom;
        var (_, slotExtDip) = MiniDockRenderer.ResolveSlotMetrics(dock.LastStyle, dock.Key.Edge);
        int pad = (int)Math.Round(MiniDockRenderer.ResolveSlotStartOffsetDip(dock.ShowQuickButton) * dock.Scale);
        int ext = (int)Math.Round(slotExtDip * dock.Scale);
        int step = (int)Math.Round((slotExtDip + MiniDockRenderer.SlotDividerDip) * dock.Scale);

        if (horiz)
        {
            int left = dock.X + pad + slotIndex * step;
            return new NativeMethods.RECT
            {
                Left = left,
                Top = dock.Y,
                Right = Math.Min(dock.X + dock.Width, left + ext),
                Bottom = dock.Y + dock.Height
            };
        }

        int top = dock.Y + pad + slotIndex * step;
        return new NativeMethods.RECT
        {
            Left = dock.X,
            Top = top,
            Right = dock.X + dock.Width,
            Bottom = Math.Min(dock.Y + dock.Height, top + ext)
        };
    }

    public void Dispose()
    {
        DestroyAll();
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
}
