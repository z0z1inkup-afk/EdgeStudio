using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

/// <summary>
/// 桌面四角锚定 32bpp 预乘 ARGB 玻璃态消息通知区。
/// - 独立分层窗口对象池（Pre-created HWND Pool）：消除多条消息并发时的 CreateWindowEx 首帧卡顿；
/// - 全局 DPI 图标缓存 + 单次离屏 HBITMAP/MemoryDC 烘焙：动画帧零 GDI+ 重绘，纯 UpdateLayeredWindow 硬件合成；
/// - 统一 Stopwatch 时间轴：220ms Cubic Ease-Out 浮出 + 指数平滑 Reflow 补位 + 180ms Quad Ease-In 消散；
/// - 全程 WS_EX_NOACTIVATE + MA_NOACTIVATE 零焦点抢占，支持 Shift+右键 / 中键快捷屏蔽会话。
/// </summary>
internal sealed class NotificationToastOverlay : IDisposable
{
    private const string OverlayClassName = "EdgeStudio_NotificationToast_CardWnd";
    private const int PixelFormat32bppPARGB = 0xE200B;
    private const int PixelFormat32bppARGB = 0x26200A;
    private const int SupersampleFactor = 2;
    private const int NoiseTileSize = 96;

    private const float EnterDurationSec = 0.220f;
    private const float ExitDurationSec = 0.180f;
    private const float ReflowExpRate = 14f;
    private const int InitialPoolCapacity = 7;

    /// <summary>
    /// 桌面通知卡片尺寸预设对应的布局与排版参数（单位：DIP）。
    /// </summary>
    private readonly record struct CardMetrics(
        float CardW,
        float CardH,
        float GapY,
        float PadX,
        float PadTop,
        float PadBottom,
        float CornerRadius,
        float IconSize,
        float IconRadius,
        float InnerPadX,
        float TextGapX,
        float TitleFontDip,
        float BodyFontDip,
        float TimeFontDip,
        float BadgeHeightDip,
        float BadgeFontDip,
        float CloseBtnSizeDip,
        float TitleYOffsetDip,
        float BodyYOffsetDip,
        float BodyHeightDip,
        float TimeAreaWidthDip)
    {
        public float CanvasW => PadX + CardW + PadX;
        public float CanvasH => PadTop + CardH + PadBottom;
    }

    private static CardMetrics ResolveCardMetrics(NotificationCardSizePreset preset) => preset switch
    {
        NotificationCardSizePreset.Compact => new CardMetrics(
            CardW: 274f,
            CardH: 64f,
            GapY: 8f,
            PadX: 12f,
            PadTop: 8f,
            PadBottom: 14f,
            CornerRadius: 12f,
            IconSize: 32f,
            IconRadius: 8f,
            InnerPadX: 12f,
            TextGapX: 10f,
            TitleFontDip: 12.5f,
            BodyFontDip: 11f,
            TimeFontDip: 10f,
            BadgeHeightDip: 14f,
            BadgeFontDip: 9.5f,
            CloseBtnSizeDip: 18f,
            TitleYOffsetDip: 9f,
            BodyYOffsetDip: 27.5f,
            BodyHeightDip: 31f,
            TimeAreaWidthDip: 36f),

        NotificationCardSizePreset.Large => new CardMetrics(
            CardW: 368f,
            CardH: 90f,
            GapY: 12f,
            PadX: 14f,
            PadTop: 9f,
            PadBottom: 16f,
            CornerRadius: 16f,
            IconSize: 44f,
            IconRadius: 11f,
            InnerPadX: 16f,
            TextGapX: 14f,
            TitleFontDip: 14.5f,
            BodyFontDip: 12.5f,
            TimeFontDip: 11f,
            BadgeHeightDip: 17f,
            BadgeFontDip: 10.5f,
            CloseBtnSizeDip: 22f,
            TitleYOffsetDip: 13f,
            BodyYOffsetDip: 36f,
            BodyHeightDip: 44f,
            TimeAreaWidthDip: 42f),

        _ => new CardMetrics(
            CardW: 318f,
            CardH: 78f,
            GapY: 10f,
            PadX: 13f,
            PadTop: 8f,
            PadBottom: 15f,
            CornerRadius: 14f,
            IconSize: 38f,
            IconRadius: 9.5f,
            InnerPadX: 14f,
            TextGapX: 12f,
            TitleFontDip: 13.5f,
            BodyFontDip: 11.5f,
            TimeFontDip: 10.5f,
            BadgeHeightDip: 15.5f,
            BadgeFontDip: 10f,
            CloseBtnSizeDip: 20f,
            TitleYOffsetDip: 11f,
            BodyYOffsetDip: 32f,
            BodyHeightDip: 38f,
            TimeAreaWidthDip: 40f)
    };

    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_wndProcDelegate;
    private static readonly Dictionary<IntPtr, (NotificationToastOverlay Owner, CardWindowSlot Slot)> s_hwndMap = [];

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

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectFBox
    {
        public float Left, Top, Right, Bottom;
        public bool Contains(float x, float y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGraphicsClear(IntPtr graphics, uint color);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetPixelOffsetMode(IntPtr graphics, int pixelOffsetMode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetTextContrast(IntPtr graphics, uint contrast);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateTexture(IntPtr image, int wrapMode, out IntPtr texture);

    [DllImport("gdiplus.dll")]
    private static extern int GdipTranslateTextureTransform(IntPtr brush, float dx, float dy, int order);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateLineBrush(
        ref BookmarkGdiPlus.PointF point1,
        ref BookmarkGdiPlus.PointF point2,
        uint color1,
        uint color2,
        int wrapMode,
        out IntPtr lineGradient);

    private enum ToastPhase
    {
        Entering,
        Holding,
        Exiting
    }

    private sealed class CardWindowSlot
    {
        public IntPtr Hwnd;
        public IntPtr MemDc;
        public IntPtr HDib;
        public IntPtr OldBmp;
        public IntPtr DibBits;
        public int DibW;
        public int DibH;
        public bool IsVisible;
        public bool TrackingLeave;
        public ToastCardState? BoundCard;
    }

    private sealed class ToastCardState
    {
        public required IncomingMessageNotification Notification { get; init; }
        public required bool IsTestCard { get; init; }
        public required CardWindowSlot Slot { get; set; }

        public ToastPhase Phase = ToastPhase.Entering;
        public float PhaseElapsedSec;
        public double RemainingSec;

        public float BaseX;
        public float CurrentX;
        public float CurrentY;
        public float TargetY;
        public float Alpha;
        public float EnterStartOffsetX;
        public float ExitEndOffsetX;

        public int LastPresentedX = int.MinValue;
        public int LastPresentedY = int.MinValue;
        public byte LastPresentedAlpha = 255;
        public bool SurfaceDirty = true;

        public bool IsHovered;
        public bool IsCloseHovered;
        public bool IsPressed;
        public bool IsClosePressed;
        public RectFBox CardHitBox;
        public RectFBox CloseHitBox;
    }

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _animTimer;
    private readonly Stopwatch _frameClock = new();
    private readonly List<ToastCardState> _cards = [];
    private readonly Stack<CardWindowSlot> _slotPool = new();
    private readonly List<CardWindowSlot> _allSlots = [];
    private readonly Dictionary<string, IntPtr> _scaledIconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(bool SingleLine, int HorizontalAlign), IntPtr> _textFormatCache = new();
    private IntPtr _noiseBmpDark;
    private IntPtr _noiseBmpLight;
    private GCHandle _noiseHandleDark;
    private GCHandle _noiseHandleLight;
    private byte[] _ssPixels = [];
    private byte[] _dstPixels = [];

    private NotificationHubSettings _settings = new();
    private bool _isDarkTheme;
    private bool _fullscreenSuppressed;
    private bool _disposed;
    private double _scale = 1.0;
    private double _cachedIconScale = -1.0;
    private long _lastFrameTicks;
    private int _testSequence;
    private bool _poolWarmedUp;
    private int _fullscreenMissedCount;
    private readonly List<string> _fullscreenMissedSenders = [];

    public event Action<IncomingMessageNotification>? CardActivated;
    public event Action<IncomingMessageNotification>? CardMuteRequested;
    public event Action? SummaryCardActivated;

    public NotificationToastOverlay(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        EnsureClassRegistered();

        _animTimer = _dispatcher.CreateTimer();
        _animTimer.Interval = TimeSpan.FromMilliseconds(15);
        _animTimer.Tick += (_, _) => OnAnimTick();
    }

    public void ApplyTheme(PersonalizationSettings personalization)
    {
        bool nextDark = ThemeManager.ResolveIsDark(personalization);
        if (_isDarkTheme == nextDark)
            return;

        _isDarkTheme = nextDark;
        for (int i = 0; i < _cards.Count; i++)
        {
            _cards[i].SurfaceDirty = true;
        }
        PresentAllDirtyOrMoved(forcePresent: true);
    }

    public void InvalidateAllSurfaces()
    {
        if (_disposed || _cards.Count == 0) return;
        for (int i = 0; i < _cards.Count; i++)
        {
            _cards[i].SurfaceDirty = true;
        }
        PresentAllDirtyOrMoved(forcePresent: true);
    }

    public void UpdateSettings(NotificationHubSettings settings)
    {
        _settings = settings.Clone();
        _settings.Normalize();

        if (_settings.Enabled)
        {
            EnsureSlotPoolWarmedUp();
        }
        else
        {
            for (int i = _cards.Count - 1; i >= 0; i--)
            {
                if (!_cards[i].IsTestCard)
                {
                    RemoveAndReturnCardAt(i);
                }
            }
        }

        EnforceMaxCardLimit();
        RelayoutCards(immediate: false);
        for (int i = 0; i < _cards.Count; i++)
        {
            _cards[i].SurfaceDirty = true;
        }
        PresentAllDirtyOrMoved(forcePresent: true);
        if (_cards.Count > 0)
        {
            ResumeHighFreqAnimTimer();
        }
    }

    public void SetFullscreenSuppressed(bool isFullscreenActive)
    {
        bool suppress = isFullscreenActive && _settings.PauseInFullscreen;
        if (_fullscreenSuppressed == suppress)
            return;

        _fullscreenSuppressed = suppress;
        if (suppress)
        {
            _fullscreenMissedCount = 0;
            _fullscreenMissedSenders.Clear();
            for (int i = _cards.Count - 1; i >= 0; i--)
            {
                if (!_cards[i].IsTestCard)
                {
                    RemoveAndReturnCardAt(i);
                }
            }
            RelayoutCards(immediate: true);
            PresentAllDirtyOrMoved(forcePresent: true);
        }
        else if (_fullscreenMissedCount > 0)
        {
            int missedTotal = _fullscreenMissedCount;
            var missedNames = _fullscreenMissedSenders.ToList();
            _fullscreenMissedCount = 0;
            _fullscreenMissedSenders.Clear();

            if (!_disposed && _settings.Enabled && _settings.ShowFullscreenSummaryOnExit)
            {
                bool en = LocalizationService.IsEnglish;
                string sendersPart = missedNames.Count > 0
                    ? string.Join(en ? ", " : "、", missedNames.Take(4))
                    : "";
                string preview = en
                    ? (sendersPart.Length > 0
                        ? $"From {sendersPart} · Click to view Notification History"
                        : "Click to open Notification History drawer")
                    : (sendersPart.Length > 0
                        ? $"来自 {sendersPart} · 点击打开最近通知记录回看"
                        : "点击打开最近通知记录回看");

                EnqueueCard(new IncomingMessageNotification
                {
                    AppKey = "summary",
                    ProcessName = "",
                    SenderName = en
                        ? $"Missed {missedTotal} message(s) during Fullscreen"
                        : $"全屏免打扰期间收到 {missedTotal} 条新消息",
                    MessagePreview = preview,
                    UnreadCount = missedTotal,
                    ReceivedAt = DateTime.Now
                }, isTest: false, _settings, customDurationSec: 7.2);
            }
        }
    }

    public void PushNotification(IncomingMessageNotification notification)
    {
        if (_disposed || !_settings.Enabled)
            return;

        if (_fullscreenSuppressed)
        {
            _fullscreenMissedCount += Math.Max(1, notification.UnreadCount);
            string senderTag = _settings.PrivacyMode
                ? NotificationHubSettings.GetAppDisplayName(notification.AppKey)
                : (!string.IsNullOrWhiteSpace(notification.SenderName)
                    ? notification.SenderName.Trim()
                    : NotificationHubSettings.GetAppDisplayName(notification.AppKey));
            if (!string.IsNullOrWhiteSpace(senderTag) &&
                !_fullscreenMissedSenders.Contains(senderTag, StringComparer.OrdinalIgnoreCase) &&
                _fullscreenMissedSenders.Count < 6)
            {
                _fullscreenMissedSenders.Add(senderTag);
            }
            return;
        }

        EnqueueCard(notification, isTest: false, _settings, customDurationSec: null);
    }

    public void ShowTestNotifications(NotificationHubSettings previewSettings)
    {
        if (_disposed) return;

        var preview = previewSettings.Clone();
        preview.Normalize();
        bool visualChanged = _settings.CardSize != preview.CardSize ||
                             _settings.CardStyle != preview.CardStyle ||
                             _settings.OpacityPercent != preview.OpacityPercent ||
                             _settings.PrivacyMode != preview.PrivacyMode ||
                             _settings.AnchorCorner != preview.AnchorCorner ||
                             _settings.MarginRight != preview.MarginRight ||
                             _settings.MarginTop != preview.MarginTop;
        _settings = preview;

        if (visualChanged && _cards.Count > 0)
        {
            for (int i = 0; i < _cards.Count; i++)
            {
                _cards[i].SurfaceDirty = true;
            }
            RelayoutCards(immediate: false);
        }

        _testSequence++;
        bool useQq = (_testSequence % 2) == 1;

        var sample = useQq
            ? new IncomingMessageNotification
            {
                AppKey = "qq",
                ProcessName = "QQ",
                SenderName = $"技术交流群 #{_testSequence}",
                MessagePreview = "60fps 离屏缓存与平滑补位预览：同时测试连续浮出与堆叠顺滑度。",
                UnreadCount = (_testSequence % 5) + 1,
                ReceivedAt = DateTime.Now
            }
            : new IncomingMessageNotification
            {
                AppKey = "wechat",
                ProcessName = "Weixin",
                SenderName = $"文件传输助手 #{_testSequence}",
                MessagePreview = "EdgeStudio 桌面消息通知区：支持 Shift+右键 快捷屏蔽此会话。",
                UnreadCount = 1,
                ReceivedAt = DateTime.Now
            };

        EnqueueCard(sample, isTest: true, preview, customDurationSec: null);
    }

    private void EnqueueCard(
        IncomingMessageNotification notification,
        bool isTest,
        NotificationHubSettings activeSettings,
        double? customDurationSec)
    {
        EnsureSlotPoolWarmedUp();
        int maxCards = Math.Clamp(activeSettings.MaxVisibleCards, 1, 5);
        int activeCount = 0;
        for (int i = 0; i < _cards.Count; i++)
        {
            if (_cards[i].Phase != ToastPhase.Exiting)
                activeCount++;
        }

        while (activeCount >= maxCards)
        {
            ToastCardState? oldest = null;
            for (int i = _cards.Count - 1; i >= 0; i--)
            {
                if (_cards[i].Phase != ToastPhase.Exiting)
                {
                    oldest = _cards[i];
                    break;
                }
            }
            if (oldest == null) break;
            BeginExit(oldest);
            activeCount--;
        }

        var slot = RentSlot();
        if (slot == null)
            return;

        var layout = ComputeLayoutMetrics(activeSettings);
        float enterOffset = layout.IsLeft
            ? -18f * (float)layout.Scale
            : 18f * (float)layout.Scale;
        float exitOffset = layout.IsLeft
            ? -8f * (float)layout.Scale
            : 8f * (float)layout.Scale;

        bool animate = InteractionMotionHelper.AnimationsEnabled;
        var card = new ToastCardState
        {
            Notification = notification,
            IsTestCard = isTest,
            Slot = slot,
            Phase = animate ? ToastPhase.Entering : ToastPhase.Holding,
            PhaseElapsedSec = 0f,
            RemainingSec = customDurationSec ?? activeSettings.DisplayDurationSeconds,
            BaseX = layout.BaseX,
            EnterStartOffsetX = enterOffset,
            ExitEndOffsetX = exitOffset,
            CurrentX = animate ? layout.BaseX + enterOffset : layout.BaseX,
            Alpha = animate ? 0f : 1f,
            SurfaceDirty = true
        };
        slot.BoundCard = card;

        _cards.Insert(0, card);
        RelayoutCards(immediate: !animate);

        // 新卡片首帧直接置于其目标 Y 位置，旧卡片平滑补位让路
        card.CurrentY = card.TargetY;

        BakeCardSurface(card, layout.Scale, layout.SlotW, layout.SlotH);
        PresentCard(card, layout.SlotW, layout.SlotH, forceShow: true);

        ResumeHighFreqAnimTimer();
    }

    private void EnforceMaxCardLimit()
    {
        int maxCards = Math.Clamp(_settings.MaxVisibleCards, 1, 5);
        int activeCount = 0;
        for (int i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            if (card.Phase == ToastPhase.Exiting) continue;
            activeCount++;
            if (activeCount > maxCards)
            {
                BeginExit(card);
            }
        }
    }

    private void BeginExit(ToastCardState card)
    {
        if (card.Phase == ToastPhase.Exiting) return;
        card.Phase = ToastPhase.Exiting;
        card.PhaseElapsedSec = 0f;
        card.IsHovered = false;
        card.IsCloseHovered = false;
        card.IsPressed = false;
        card.IsClosePressed = false;
        ResumeHighFreqAnimTimer();
    }

    private void ResumeHighFreqAnimTimer(bool resetClock = false)
    {
        if (_disposed || _cards.Count == 0) return;
        if (resetClock || !_frameClock.IsRunning)
        {
            _frameClock.Restart();
            _lastFrameTicks = 0;
        }
        var targetInterval = TimeSpan.FromMilliseconds(15);
        if (_animTimer.Interval != targetInterval)
        {
            _animTimer.Interval = targetInterval;
        }
        if (!_animTimer.IsRunning)
        {
            _animTimer.Start();
        }
    }

    private readonly record struct LayoutMetrics(
        double Scale,
        int SlotW,
        int SlotH,
        float BaseX,
        float AnchorTopY,
        float AnchorBottomY,
        bool IsLeft,
        bool IsBottom);

    private LayoutMetrics ComputeLayoutMetrics(NotificationHubSettings cfg)
    {
        IntPtr hMon = ResolveTargetMonitorHandle(cfg);
        var areas = NativeMethods.GetMonitorAreas(hMon);
        var work = areas?.WorkArea ?? new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        double scale = NativeMethods.GetMonitorDpi(hMon) / 96.0;
        _scale = scale;

        var m = ResolveCardMetrics(cfg.CardSize);
        int slotW = Math.Max(1, (int)Math.Ceiling(m.CanvasW * scale));
        int slotH = Math.Max(1, (int)Math.Ceiling(m.CanvasH * scale));
        int mx = (int)Math.Round(cfg.MarginRight * scale);
        int my = (int)Math.Round(cfg.MarginTop * scale);
        int padX = (int)Math.Round(m.PadX * scale);
        int padT = (int)Math.Round(m.PadTop * scale);
        int padB = (int)Math.Round(m.PadBottom * scale);

        bool isLeft = IsLeftAnchored(cfg.AnchorCorner);
        bool isBottom = IsBottomAnchored(cfg.AnchorCorner);

        float baseX = isLeft
            ? work.Left + mx - padX
            : work.Right - mx - slotW + padX;

        float anchorTopY = work.Top + my - padT;
        float anchorBottomY = work.Bottom - my - slotH + padB;

        return new LayoutMetrics(scale, slotW, slotH, baseX, anchorTopY, anchorBottomY, isLeft, isBottom);
    }

    private static IntPtr ResolveTargetMonitorHandle(NotificationHubSettings cfg)
    {
        if (cfg.MonitorMode == NotificationMonitorMode.CursorMonitor &&
            NativeMethods.GetCursorPos(out var pt))
        {
            IntPtr curMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (curMon != IntPtr.Zero)
                return curMon;
        }
        else if (cfg.MonitorMode == NotificationMonitorMode.SpecificIndex)
        {
            var monitors = NativeMethods.GetAllMonitorsInfo();
            if (cfg.MonitorIndex >= 0 && cfg.MonitorIndex < monitors.Count && monitors[cfg.MonitorIndex].Handle != IntPtr.Zero)
                return monitors[cfg.MonitorIndex].Handle;
        }

        return NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, 1 /* MONITOR_DEFAULTTOPRIMARY */);
    }

    private void RelayoutCards(bool immediate)
    {
        if (_cards.Count == 0) return;

        var layout = ComputeLayoutMetrics(_settings);
        var m = ResolveCardMetrics(_settings.CardSize);
        float stepY = (m.CardH + m.GapY) * (float)layout.Scale;
        float enterOffset = layout.IsLeft
            ? -18f * (float)layout.Scale
            : 18f * (float)layout.Scale;
        float exitOffset = layout.IsLeft
            ? -8f * (float)layout.Scale
            : 8f * (float)layout.Scale;

        for (int i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            card.BaseX = layout.BaseX;
            card.EnterStartOffsetX = enterOffset;
            card.ExitEndOffsetX = exitOffset;

            float targetY = layout.IsBottom
                ? layout.AnchorBottomY - i * stepY
                : layout.AnchorTopY + i * stepY;

            card.TargetY = targetY;
            if (immediate)
            {
                card.CurrentY = targetY;
            }
        }
    }

    private void OnAnimTick()
    {
        if (_disposed)
        {
            _animTimer.Stop();
            return;
        }

        if (_cards.Count == 0)
        {
            _animTimer.Stop();
            _frameClock.Reset();
            _lastFrameTicks = 0;
            return;
        }

        long nowTicks = _frameClock.ElapsedTicks;
        double rawDt = _lastFrameTicks == 0
            ? 0.016
            : (double)(nowTicks - _lastFrameTicks) / Stopwatch.Frequency;
        _lastFrameTicks = nowTicks;
        // 物理补位/动画步进受 50ms 上限保护；停留倒计时使用真实流逝时间以兼容低频休眠唤醒
        double clockDt = Math.Clamp(rawDt, 0.001, 60.0);
        float animDt = (float)Math.Clamp(rawDt, 0.001, 0.05);
        bool animationsEnabled = InteractionMotionHelper.AnimationsEnabled;

        bool anyHovered = false;
        for (int i = 0; i < _cards.Count; i++)
        {
            if (_cards[i].IsHovered)
            {
                anyHovered = true;
                break;
            }
        }

        float reflowFactor = 1f - MathF.Exp(-ReflowExpRate * animDt);
        bool removedAny = false;
        bool anyActiveMotion = false;
        double minHoldingRemainSec = double.PositiveInfinity;

        for (int i = _cards.Count - 1; i >= 0; i--)
        {
            var c = _cards[i];

            if (MathF.Abs(c.TargetY - c.CurrentY) >= 0.5f)
            {
                if (animationsEnabled)
                {
                    c.CurrentY += (c.TargetY - c.CurrentY) * reflowFactor;
                    if (MathF.Abs(c.TargetY - c.CurrentY) < 0.5f)
                        c.CurrentY = c.TargetY;
                    else
                        anyActiveMotion = true;
                }
                else
                {
                    c.CurrentY = c.TargetY;
                }
            }
            else
            {
                c.CurrentY = c.TargetY;
            }

            switch (c.Phase)
            {
                case ToastPhase.Entering:
                {
                    if (!animationsEnabled)
                    {
                        c.Phase = ToastPhase.Holding;
                        c.PhaseElapsedSec = 0f;
                        c.CurrentX = c.BaseX;
                        c.Alpha = 1f;
                        if (c.RemainingSec < minHoldingRemainSec)
                            minHoldingRemainSec = c.RemainingSec;
                        break;
                    }

                    c.PhaseElapsedSec += animDt;
                    float t = Math.Clamp(c.PhaseElapsedSec / EnterDurationSec, 0f, 1f);
                    float inv = 1f - t;
                    float ease = 1f - inv * inv * inv; // Cubic Ease-Out
                    c.CurrentX = c.BaseX + c.EnterStartOffsetX * (1f - ease);
                    c.Alpha = ease;
                    if (t >= 1f)
                    {
                        c.Phase = ToastPhase.Holding;
                        c.PhaseElapsedSec = 0f;
                        c.CurrentX = c.BaseX;
                        c.Alpha = 1f;
                        if (c.RemainingSec < minHoldingRemainSec)
                            minHoldingRemainSec = c.RemainingSec;
                    }
                    else
                    {
                        anyActiveMotion = true;
                    }
                    break;
                }
                case ToastPhase.Holding:
                {
                    c.CurrentX = c.BaseX;
                    c.Alpha = 1f;
                    if (!anyHovered)
                    {
                        c.RemainingSec -= clockDt;
                        if (c.RemainingSec <= 0.0)
                        {
                            BeginExit(c);
                            anyActiveMotion = true;
                        }
                        else if (c.RemainingSec < minHoldingRemainSec)
                        {
                            minHoldingRemainSec = c.RemainingSec;
                        }
                    }
                    break;
                }
                case ToastPhase.Exiting:
                {
                    if (!animationsEnabled)
                    {
                        RemoveAndReturnCardAt(i);
                        removedAny = true;
                        break;
                    }

                    c.PhaseElapsedSec += animDt;
                    float t = Math.Clamp(c.PhaseElapsedSec / ExitDurationSec, 0f, 1f);
                    float ease = t * t; // Quad Ease-In
                    c.CurrentX = c.BaseX + c.ExitEndOffsetX * ease;
                    c.Alpha = 1f - ease;
                    if (t >= 1f)
                    {
                        RemoveAndReturnCardAt(i);
                        removedAny = true;
                    }
                    else
                    {
                        anyActiveMotion = true;
                    }
                    break;
                }
            }
        }

        if (removedAny)
        {
            RelayoutCards(immediate: !animationsEnabled);
            for (int i = 0; i < _cards.Count; i++)
            {
                if (MathF.Abs(_cards[i].TargetY - _cards[i].CurrentY) >= 0.5f)
                {
                    anyActiveMotion = true;
                    break;
                }
            }
        }

        if (_cards.Count == 0)
        {
            _animTimer.Stop();
            _frameClock.Reset();
            _lastFrameTicks = 0;
            return;
        }

        PresentAllDirtyOrMoved(forcePresent: false);

        // 零空转调度：有入退场或补位动画跑 60fps；全静止时悬停立即停表，非悬停切换为最近到期单次长间隔唤醒
        if (anyActiveMotion)
        {
            var fast = TimeSpan.FromMilliseconds(15);
            if (_animTimer.Interval != fast)
                _animTimer.Interval = fast;
        }
        else if (anyHovered)
        {
            _animTimer.Stop();
            _frameClock.Reset();
            _lastFrameTicks = 0;
        }
        else if (!double.IsInfinity(minHoldingRemainSec))
        {
            double sleepMs = Math.Clamp(Math.Ceiling(minHoldingRemainSec * 1000.0) + 12.0, 40.0, 60000.0);
            var nextSleep = TimeSpan.FromMilliseconds(sleepMs);
            if (_animTimer.Interval != nextSleep)
                _animTimer.Interval = nextSleep;
        }
    }

    private void PresentAllDirtyOrMoved(bool forcePresent)
    {
        if (_cards.Count == 0) return;

        var m = ResolveCardMetrics(_settings.CardSize);
        int slotW = Math.Max(1, (int)Math.Ceiling(m.CanvasW * _scale));
        int slotH = Math.Max(1, (int)Math.Ceiling(m.CanvasH * _scale));

        for (int i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            if (card.SurfaceDirty || card.Slot.DibW != slotW || card.Slot.DibH != slotH)
            {
                BakeCardSurface(card, _scale, slotW, slotH);
            }
            PresentCard(card, slotW, slotH, forcePresent);
        }
    }

    private void PresentCard(ToastCardState card, int slotW, int slotH, bool forceShow)
    {
        var slot = card.Slot;
        if (slot.Hwnd == IntPtr.Zero || slot.MemDc == IntPtr.Zero) return;

        int px = (int)MathF.Round(card.CurrentX);
        int py = (int)MathF.Round(card.CurrentY);
        byte alphaByte = (byte)Math.Clamp(MathF.Round(card.Alpha * 255f), 0, 255);

        if (!forceShow &&
            slot.IsVisible &&
            card.LastPresentedX == px &&
            card.LastPresentedY == py &&
            card.LastPresentedAlpha == alphaByte)
        {
            return;
        }

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            var dstPt = new NativeMethods.POINT { X = px, Y = py };
            var size = new NativeMethods.SIZE { cx = slotW, cy = slotH };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = alphaByte,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                slot.Hwnd,
                screenDc,
                ref dstPt,
                ref size,
                slot.MemDc,
                ref srcPt,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA);

            if (!slot.IsVisible)
            {
                NativeMethods.ShowWindow(slot.Hwnd, NativeMethods.SW_SHOWNOACTIVATE);
                NativeMethods.SetWindowPos(
                    slot.Hwnd,
                    NativeMethods.HWND_TOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                slot.IsVisible = true;
            }

            card.LastPresentedX = px;
            card.LastPresentedY = py;
            card.LastPresentedAlpha = alphaByte;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void BakeCardSurface(ToastCardState card, double scale, int slotW, int slotH)
    {
        var slot = card.Slot;
        EnsureSlotDib(slot, slotW, slotH);
        if (slot.MemDc == IntPtr.Zero || slot.DibBits == IntPtr.Zero) return;

        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized) return;

        // 2x 超采样比例：图标缓存与绘制均按超采样分辨率烘焙，降采样后消除中文/数字/圆角边缘锯齿
        float ssScale = (float)(scale * SupersampleFactor);
        if (Math.Abs(_cachedIconScale - ssScale) > 0.001f)
        {
            ClearScaledIconCache();
            _cachedIconScale = ssScale;
        }

        int renderW = slotW * SupersampleFactor;
        int renderH = slotH * SupersampleFactor;
        int ssByteCount = renderW * renderH * 4;
        int dstByteCount = slotW * slotH * 4;

        if (_ssPixels.Length < ssByteCount)
            _ssPixels = new byte[ssByteCount];
        else
            Array.Clear(_ssPixels, 0, ssByteCount);

        if (_dstPixels.Length < dstByteCount)
            _dstPixels = new byte[dstByteCount];

        var metrics = ResolveCardMetrics(_settings.CardSize);
        GCHandle ssHandle = GCHandle.Alloc(_ssPixels, GCHandleType.Pinned);
        IntPtr gdipBmp = IntPtr.Zero;
        IntPtr g = IntPtr.Zero;
        try
        {
            if (GdipCreateBitmapFromScan0(renderW, renderH, renderW * 4, PixelFormat32bppPARGB, ssHandle.AddrOfPinnedObject(), out gdipBmp) != 0 || gdipBmp == IntPtr.Zero)
                return;
            if (GdipGetImageGraphicsContext(gdipBmp, out g) != 0 || g == IntPtr.Zero)
                return;

            GdipGraphicsClear(g, 0x00000000);
            BookmarkGdiPlus.GdipSetSmoothingMode(g, 4);      // AntiAlias / HighQuality
            BookmarkGdiPlus.GdipSetInterpolationMode(g, 7);  // HighQualityBicubic
            GdipSetPixelOffsetMode(g, 2);                    // HighQuality
            // 灰度平滑抗锯齿 + 默认 gamma 对比度 4（修复原 AntiAliasGridFit + Contrast=0 导致笔画发虚毛刺）
            BookmarkGdiPlus.GdipSetTextRenderingHint(g, 4);  // TextRenderingHintAntiAlias
            GdipSetTextContrast(g, 4);

            DrawCardAtFullOpacity(g, card, ssScale, metrics);
            card.SurfaceDirty = false;
        }
        finally
        {
            if (g != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(g);
            if (gdipBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
            ssHandle.Free();
        }

        // 严格数学正确的 2x2 Premultiplied BGRA Box Filter 降采样至 1x DIB（零黑边、零振铃）
        Downsample2xPremultipliedBgra(_ssPixels, renderW, _dstPixels, slotW, slotH);
        Marshal.Copy(_dstPixels, 0, slot.DibBits, dstByteCount);
    }

    private static void Downsample2xPremultipliedBgra(byte[] src, int srcW, byte[] dst, int dstW, int dstH)
    {
        int srcStride = srcW * 4;
        int dstStride = dstW * 4;

        for (int y = 0; y < dstH; y++)
        {
            int sy0 = y * 2 * srcStride;
            int sy1 = sy0 + srcStride;
            int dy = y * dstStride;

            for (int x = 0; x < dstW; x++)
            {
                int sx = x * 8;
                int i00 = sy0 + sx;
                int i10 = i00 + 4;
                int i01 = sy1 + sx;
                int i11 = i01 + 4;

                int b = (src[i00] + src[i10] + src[i01] + src[i11] + 2) >> 2;
                int g = (src[i00 + 1] + src[i10 + 1] + src[i01 + 1] + src[i11 + 1] + 2) >> 2;
                int r = (src[i00 + 2] + src[i10 + 2] + src[i01 + 2] + src[i11 + 2] + 2) >> 2;
                int a = (src[i00 + 3] + src[i10 + 3] + src[i01 + 3] + src[i11 + 3] + 2) >> 2;

                // 保证预乘不变量 B,G,R <= A，彻底杜绝 UpdateLayeredWindow 异常亮边或黑边
                if (b > a) b = a;
                if (g > a) g = a;
                if (r > a) r = a;

                int di = dy + x * 4;
                dst[di] = (byte)b;
                dst[di + 1] = (byte)g;
                dst[di + 2] = (byte)r;
                dst[di + 3] = (byte)a;
            }
        }
    }

    private void DrawCardAtFullOpacity(IntPtr g, ToastCardState card, float s, CardMetrics m)
    {
        float cx = MathF.Round(m.PadX * s);
        float cy = MathF.Round(m.PadTop * s);
        float cw = MathF.Round(m.CardW * s);
        float ch = MathF.Round(m.CardH * s);
        float radius = m.CornerRadius * s;

        // 命中矩形必须按 1x 逻辑窗口像素坐标存储（s 为 2x 超采样比例）
        float hitScale = s / SupersampleFactor;
        float hcx = MathF.Round(m.PadX * hitScale);
        float hcy = MathF.Round(m.PadTop * hitScale);
        float hcw = MathF.Round(m.CardW * hitScale);
        float hch = MathF.Round(m.CardH * hitScale);
        card.CardHitBox = new RectFBox { Left = hcx, Top = hcy, Right = hcx + hcw, Bottom = hcy + hch };

        bool isHovered = card.IsHovered;
        var cardStyle = _settings.CardStyle;
        float opacityFactor = Math.Clamp(_settings.OpacityPercent, 55, 100) / 100f;

        // 1. 多层柔和羽化阴影
        int shadowLayers = cardStyle == NotificationCardStyle.Solid ? 3 : 4;
        for (int i = shadowLayers; i >= 1; i--)
        {
            float spread = i * (cardStyle == NotificationCardStyle.Solid ? 1.8f : 2.1f) * s;
            float baseSh = _isDarkTheme
                ? (cardStyle == NotificationCardStyle.Solid ? 28f : 25f)
                : (cardStyle == NotificationCardStyle.Solid ? 18f : 16f);
            byte shA = (byte)Math.Clamp(MathF.Round((baseSh - i * 4.8f) * (0.65f + 0.35f * opacityFactor)), 0, 255);
            if (shA == 0) continue;

            IntPtr shPath = CreateRoundedRectPath(
                cx - spread * 0.5f,
                cy + 3.5f * s - spread * 0.32f,
                cw + spread,
                ch + spread * 0.92f,
                radius + spread * 0.45f);
            if (shPath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(shA, 6, 10, 18), out IntPtr shBrush) == 0 && shBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, shBrush, shPath);
                    BookmarkGdiPlus.GdipDeleteBrush(shBrush);
                }
                BookmarkGdiPlus.GdipDeletePath(shPath);
            }
        }

        // 2. 材质底板（亚克力毛玻璃 / 磨砂玻璃 / 极简纯色）
        IntPtr cardPath = CreateRoundedRectPath(cx, cy, cw, ch, radius);
        if (cardPath == IntPtr.Zero) return;

        try
        {
            DrawCardMaterialBackground(g, cardPath, cx, cy, cw, ch, radius, s, cardStyle, opacityFactor, isHovered);
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(cardPath);
        }

        // 3. 左侧圆角应用图标容器（柔和底衬 + 细边框 + 预缩放图标）+ 未读角标
        float iconSize = MathF.Round(m.IconSize * s);
        float iconX = MathF.Round(cx + m.InnerPadX * s);
        float iconY = MathF.Round(cy + (ch - iconSize) * 0.5f);
        DrawAppIconWithBadge(g, card.Notification, iconX, iconY, iconSize, m.IconRadius * s, m, s);

        // 4. 右上角时间 / 悬停关闭按钮
        float rightPad = m.InnerPadX * s;
        float closeSize = m.CloseBtnSizeDip * s;
        float closeX = cx + cw - rightPad - closeSize + 2f * s;
        float closeY = cy + m.TitleYOffsetDip * s - 1f * s;

        float hRightPad = m.InnerPadX * hitScale;
        float hCloseSize = m.CloseBtnSizeDip * hitScale;
        float hCloseX = hcx + hcw - hRightPad - hCloseSize + 2f * hitScale;
        float hCloseY = hcy + m.TitleYOffsetDip * hitScale - 1f * hitScale;
        card.CloseHitBox = new RectFBox
        {
            Left = hCloseX - 3f * hitScale,
            Top = hCloseY - 3f * hitScale,
            Right = hCloseX + hCloseSize + 3f * hitScale,
            Bottom = hCloseY + hCloseSize + 3f * hitScale
        };

        if (isHovered)
        {
            bool closeHov = card.IsCloseHovered;
            byte cBgA = (byte)(closeHov ? (_isDarkTheme ? 58 : 34) : (_isDarkTheme ? 26 : 16));
            byte cRgb = _isDarkTheme ? (byte)255 : (byte)15;
            if (BookmarkGdiPlus.GdipCreateSolidFill(
                BookmarkGdiPlus.ToArgb(cBgA, cRgb, _isDarkTheme ? (byte)255 : (byte)23, _isDarkTheme ? (byte)255 : (byte)42),
                out IntPtr cBrush) == 0 && cBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillEllipse(g, cBrush, closeX, closeY, closeSize, closeSize);
                BookmarkGdiPlus.GdipDeleteBrush(cBrush);
            }

            byte xA = (byte)(closeHov ? 250 : 190);
            uint xCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(xA, 245, 247, 250)
                : BookmarkGdiPlus.ToArgb(xA, 24, 28, 36);
            if (BookmarkGdiPlus.GdipCreatePen1(xCol, 1.35f * s, 2, out IntPtr xPen) == 0 && xPen != IntPtr.Zero)
            {
                float d = closeSize * 0.21f;
                float mcx = closeX + closeSize * 0.5f;
                float mcy = closeY + closeSize * 0.5f;
                BookmarkGdiPlus.GdipDrawLine(g, xPen, mcx - d, mcy - d, mcx + d, mcy + d);
                BookmarkGdiPlus.GdipDrawLine(g, xPen, mcx + d, mcy - d, mcx - d, mcy + d);
                BookmarkGdiPlus.GdipDeletePen(xPen);
            }
        }
        else
        {
            string timeText = card.Notification.ReceivedAt.ToString("HH:mm");
            uint tCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(255, 160, 174, 192)
                : BookmarkGdiPlus.ToArgb(255, 96, 112, 134);
            float timeW = m.TimeAreaWidthDip * s;
            float timeH = (m.TitleFontDip + 6f) * s;
            DrawCrispText(
                g,
                timeText,
                cx + cw - rightPad - timeW,
                cy + m.TitleYOffsetDip * s,
                timeW,
                timeH,
                m.TimeFontDip * s,
                tCol,
                bold: false,
                singleLine: true,
                rightAlign: true);
        }

        // 5. 标题与正文（始终使用 255 不透明 RGB 字色 + 2x 超采样灰度抗锯齿，边缘极锐利无黑边）
        float textX = iconX + iconSize + MathF.Round(m.TextGapX * s);
        float titleMaxW = Math.Max(40f * s, (cx + cw - rightPad - (m.TimeAreaWidthDip + 4f) * s) - textX);
        float bodyMaxW = Math.Max(40f * s, (cx + cw - rightPad) - textX);

        bool privacy = _settings.PrivacyMode;
        bool isSummaryCard = string.Equals(card.Notification.AppKey, "summary", StringComparison.OrdinalIgnoreCase);
        string appLabel = NotificationHubSettings.GetAppDisplayName(card.Notification.AppKey);
        string titleText = (privacy && !isSummaryCard)
            ? appLabel
            : (string.IsNullOrWhiteSpace(card.Notification.SenderName) ? appLabel : card.Notification.SenderName);
        string bodyText = (privacy && !isSummaryCard)
            ? (card.Notification.UnreadCount > 1
                ? (LocalizationService.IsEnglish ? $"{card.Notification.UnreadCount} new messages received" : $"收到 {card.Notification.UnreadCount} 条新消息")
                : LocalizationService.Tr("收到一条新消息", "1 new message received"))
            : card.Notification.MessagePreview;

        uint priCol = _isDarkTheme
            ? BookmarkGdiPlus.ToArgb(255, 248, 250, 252)
            : BookmarkGdiPlus.ToArgb(255, 15, 23, 42);
        uint secCol = _isDarkTheme
            ? BookmarkGdiPlus.ToArgb(255, 206, 214, 224)
            : BookmarkGdiPlus.ToArgb(255, 68, 82, 102);

        DrawCrispText(
            g,
            titleText,
            textX,
            cy + m.TitleYOffsetDip * s,
            titleMaxW,
            (m.TitleFontDip + 6f) * s,
            m.TitleFontDip * s,
            priCol,
            bold: true,
            singleLine: true,
            rightAlign: false);

        DrawCrispText(
            g,
            bodyText,
            textX,
            cy + m.BodyYOffsetDip * s,
            bodyMaxW,
            m.BodyHeightDip * s,
            m.BodyFontDip * s,
            secCol,
            bold: false,
            singleLine: false,
            rightAlign: false);
    }

    private void DrawCardMaterialBackground(
        IntPtr g,
        IntPtr cardPath,
        float cx,
        float cy,
        float cw,
        float ch,
        float radius,
        float s,
        NotificationCardStyle style,
        float opacityFactor,
        bool isHovered)
    {
        var p1 = new BookmarkGdiPlus.PointF { X = cx, Y = cy };
        var p2 = new BookmarkGdiPlus.PointF { X = cx, Y = cy + ch };

        if (style == NotificationCardStyle.Solid)
        {
            byte alpha = (byte)Math.Clamp(MathF.Round(255f * Math.Max(0.75f, opacityFactor)), 190, 255);
            uint bgCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(alpha, 24, 27, 33)
                : BookmarkGdiPlus.ToArgb(alpha, 252, 253, 255);
            if (BookmarkGdiPlus.GdipCreateSolidFill(bgCol, out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }
        }
        else if (style == NotificationCardStyle.Frosted)
        {
            byte baseA = (byte)Math.Clamp(MathF.Round((_isDarkTheme ? 242f : 248f) * opacityFactor), 130, 252);
            uint topCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(baseA, 34, 38, 46)
                : BookmarkGdiPlus.ToArgb(baseA, 250, 251, 254);
            uint botCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(baseA, 24, 28, 34)
                : BookmarkGdiPlus.ToArgb(baseA, 236, 240, 246);

            if (GdipCreateLineBrush(ref p1, ref p2, topCol, botCol, 3 /* WrapModeTileFlipXY */, out IntPtr gradBrush) == 0 && gradBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, gradBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(gradBrush);
            }
        }
        else // Acrylic 亚克力毛玻璃
        {
            byte baseA = (byte)Math.Clamp(MathF.Round((_isDarkTheme ? 222f : 230f) * opacityFactor), 112, 248);
            uint topCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(baseA, 38, 43, 52)
                : BookmarkGdiPlus.ToArgb(baseA, 252, 253, 255);
            uint botCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb((byte)Math.Min(255, baseA + 10), 21, 24, 30)
                : BookmarkGdiPlus.ToArgb((byte)Math.Min(255, baseA + 8), 232, 238, 246);

            if (GdipCreateLineBrush(ref p1, ref p2, topCol, botCol, 3 /* WrapModeTileFlipXY */, out IntPtr gradBrush) == 0 && gradBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, gradBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(gradBrush);
            }

            // 顶部镜面高光带，营造亚克力通透折光质感
            float sheenH = MathF.Max(14f * s, ch * 0.42f);
            var sp2 = new BookmarkGdiPlus.PointF { X = cx, Y = cy + sheenH };
            byte sheenTopA = (byte)(_isDarkTheme ? 22 : 95);
            if (GdipCreateLineBrush(
                ref p1,
                ref sp2,
                BookmarkGdiPlus.ToArgb(sheenTopA, 255, 255, 255),
                BookmarkGdiPlus.ToArgb(0, 255, 255, 255),
                3,
                out IntPtr sheenBrush) == 0 && sheenBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, sheenBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(sheenBrush);
            }

            // 细腻程序化微噪点纹理（消除梯度色带，还原 Windows Acrylic 质感）
            IntPtr noiseBmp = EnsureNoiseBitmap(_isDarkTheme);
            if (noiseBmp != IntPtr.Zero &&
                GdipCreateTexture(noiseBmp, 0 /* WrapModeTile */, out IntPtr noiseBrush) == 0 &&
                noiseBrush != IntPtr.Zero)
            {
                try
                {
                    BookmarkGdiPlus.GdipFillPath(g, noiseBrush, cardPath);
                }
                finally
                {
                    BookmarkGdiPlus.GdipDeleteBrush(noiseBrush);
                }
            }
        }

        // 外轮廓细边线（提升卡片与各种壁纸的边界辨识度）
        byte outerA = style switch
        {
            NotificationCardStyle.Solid => (byte)(_isDarkTheme ? (isHovered ? 64 : 42) : (isHovered ? 52 : 34)),
            _ => (byte)(_isDarkTheme ? (isHovered ? 56 : 36) : (isHovered ? 46 : 26))
        };
        uint outerCol = _isDarkTheme
            ? BookmarkGdiPlus.ToArgb(outerA, 255, 255, 255)
            : BookmarkGdiPlus.ToArgb(outerA, 15, 23, 42);
        IntPtr outerRim = CreateRoundedRectPath(cx, cy, cw, ch, radius);
        if (outerRim != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreatePen1(outerCol, 1.0f * s, 2, out IntPtr op) == 0 && op != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipDrawPath(g, op, outerRim);
                BookmarkGdiPlus.GdipDeletePen(op);
            }
            BookmarkGdiPlus.GdipDeletePath(outerRim);
        }

        // 内层高光描边（上亮下柔，Acrylic / Frosted 玻璃感核心）
        if (style != NotificationCardStyle.Solid)
        {
            byte innerTopA = (byte)(_isDarkTheme
                ? (isHovered ? 92 : 52)
                : (isHovered ? 245 : 210));
            byte innerBotA = (byte)(_isDarkTheme
                ? (isHovered ? 38 : 18)
                : (isHovered ? 130 : 95));
            IntPtr innerRim = CreateRoundedRectPath(cx + 0.8f * s, cy + 0.8f * s, cw - 1.6f * s, ch - 1.6f * s, Math.Max(2f, radius - 0.8f * s));
            if (innerRim != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(innerTopA, 255, 255, 255), 0.9f * s, 2, out IntPtr ip) == 0 && ip != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, ip, innerRim);
                    BookmarkGdiPlus.GdipDeletePen(ip);
                }
                BookmarkGdiPlus.GdipDeletePath(innerRim);
            }

            // 顶部极细高光折射条
            float hlInset = Math.Max(radius * 0.85f, 8f * s);
            if (cw - hlInset * 2f > 10f)
            {
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb((byte)Math.Min(255, innerTopA + innerBotA / 4), 255, 255, 255), 0.9f * s, 2, out IntPtr hp) == 0 && hp != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawLine(g, hp, cx + hlInset, cy + 1.0f * s, cx + cw - hlInset, cy + 1.0f * s);
                    BookmarkGdiPlus.GdipDeletePen(hp);
                }
            }
        }
        else if (isHovered)
        {
            byte hovA = (byte)(_isDarkTheme ? 48 : 30);
            uint hovCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(hovA, 255, 255, 255)
                : BookmarkGdiPlus.ToArgb(hovA, 15, 23, 42);
            IntPtr hovRim = CreateRoundedRectPath(cx + 0.8f * s, cy + 0.8f * s, cw - 1.6f * s, ch - 1.6f * s, Math.Max(2f, radius - 0.8f * s));
            if (hovRim != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreatePen1(hovCol, 1.0f * s, 2, out IntPtr hp) == 0 && hp != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, hp, hovRim);
                    BookmarkGdiPlus.GdipDeletePen(hp);
                }
                BookmarkGdiPlus.GdipDeletePath(hovRim);
            }
        }
    }

    private IntPtr EnsureNoiseBitmap(bool isDark)
    {
        ref IntPtr bmp = ref (isDark ? ref _noiseBmpDark : ref _noiseBmpLight);
        if (bmp != IntPtr.Zero)
            return bmp;

        // 确定性微噪点纹理（不随帧抖动，低 alpha，完全消除色带）
        var pixels = new byte[NoiseTileSize * NoiseTileSize * 4];
        uint seed = isDark ? 0x5A3C91u : 0xA92B7Fu;
        byte maxAlpha = isDark ? (byte)10 : (byte)8;
        byte rgb = isDark ? (byte)255 : (byte)20;

        for (int i = 0; i < NoiseTileSize * NoiseTileSize; i++)
        {
            seed = seed * 1664525u + 1013904223u;
            byte a = (byte)((seed >> 24) % (maxAlpha + 1));
            // 预乘 BGRA
            byte premul = (byte)((rgb * a + 127) / 255);
            int idx = i * 4;
            pixels[idx] = premul;
            pixels[idx + 1] = premul;
            pixels[idx + 2] = premul;
            pixels[idx + 3] = a;
        }

        GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        if (GdipCreateBitmapFromScan0(NoiseTileSize, NoiseTileSize, NoiseTileSize * 4, PixelFormat32bppPARGB, handle.AddrOfPinnedObject(), out bmp) != 0)
        {
            handle.Free();
            bmp = IntPtr.Zero;
            return IntPtr.Zero;
        }

        if (isDark)
            _noiseHandleDark = handle;
        else
            _noiseHandleLight = handle;

        return bmp;
    }

    private void DrawAppIconWithBadge(
        IntPtr g,
        IncomingMessageNotification item,
        float x,
        float y,
        float size,
        float radius,
        CardMetrics m,
        float s)
    {
        int ix = (int)MathF.Round(x);
        int iy = (int)MathF.Round(y);
        int isz = Math.Max(1, (int)MathF.Round(size));

        // 图标柔和微投影底衬，增强与卡片材质的层次分离
        IntPtr iconShadowPath = CreateRoundedRectPath(ix, iy + 1.2f * s, isz, isz, radius);
        if (iconShadowPath != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb((byte)(_isDarkTheme ? 42 : 20), 0, 0, 0), out IntPtr shBrush) == 0 && shBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, shBrush, iconShadowPath);
                BookmarkGdiPlus.GdipDeleteBrush(shBrush);
            }
            BookmarkGdiPlus.GdipDeletePath(iconShadowPath);
        }

        IntPtr iconPath = CreateRoundedRectPath(ix, iy, isz, isz, radius);
        if (iconPath == IntPtr.Zero) return;

        try
        {
            IntPtr cachedIconBmp = GetOrCreateScaledIconBitmap(item, isz);
            if (cachedIconBmp != IntPtr.Zero)
            {
                if (GdipCreateTexture(cachedIconBmp, 4 /* WrapModeClamp */, out IntPtr texBrush) == 0 && texBrush != IntPtr.Zero)
                {
                    try
                    {
                        GdipTranslateTextureTransform(texBrush, ix, iy, 0);
                        BookmarkGdiPlus.GdipSetSmoothingMode(g, 4);
                        GdipSetPixelOffsetMode(g, 2);
                        BookmarkGdiPlus.GdipFillPath(g, texBrush, iconPath);
                    }
                    finally
                    {
                        BookmarkGdiPlus.GdipDeleteBrush(texBrush);
                    }
                }
            }
            else
            {
                string keyLower = (item.AppKey ?? "").Trim().ToLowerInvariant();
                (uint topBrand, uint botBrand, string glyph) = keyLower switch
                {
                    "qq" => (BookmarkGdiPlus.ToArgb(255, 42, 198, 255), BookmarkGdiPlus.ToArgb(255, 10, 146, 232), "Q"),
                    "wecom" => (BookmarkGdiPlus.ToArgb(255, 56, 189, 248), BookmarkGdiPlus.ToArgb(255, 37, 99, 235), LocalizationService.Tr("企", "WC")),
                    "tim" => (BookmarkGdiPlus.ToArgb(255, 96, 165, 250), BookmarkGdiPlus.ToArgb(255, 37, 99, 235), "T"),
                    "telegram" => (BookmarkGdiPlus.ToArgb(255, 56, 189, 248), BookmarkGdiPlus.ToArgb(255, 2, 132, 199), "TG"),
                    "discord" => (BookmarkGdiPlus.ToArgb(255, 129, 140, 248), BookmarkGdiPlus.ToArgb(255, 79, 70, 229), "DC"),
                    "feishu" => (BookmarkGdiPlus.ToArgb(255, 45, 212, 191), BookmarkGdiPlus.ToArgb(255, 37, 99, 235), LocalizationService.Tr("飞", "FS")),
                    "dingtalk" => (BookmarkGdiPlus.ToArgb(255, 59, 130, 246), BookmarkGdiPlus.ToArgb(255, 29, 78, 216), LocalizationService.Tr("钉", "DT")),
                    "summary" => (BookmarkGdiPlus.ToArgb(255, 251, 146, 60), BookmarkGdiPlus.ToArgb(255, 234, 88, 12), LocalizationService.Tr("汇", "∑")),
                    _ => (BookmarkGdiPlus.ToArgb(255, 22, 206, 112), BookmarkGdiPlus.ToArgb(255, 5, 168, 82), LocalizationService.Tr("微", "WX"))
                };

                var bp1 = new BookmarkGdiPlus.PointF { X = ix, Y = iy };
                var bp2 = new BookmarkGdiPlus.PointF { X = ix, Y = iy + isz };
                if (GdipCreateLineBrush(ref bp1, ref bp2, topBrand, botBrand, 3, out IntPtr bBrush) == 0 && bBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, bBrush, iconPath);
                    BookmarkGdiPlus.GdipDeleteBrush(bBrush);
                }

                float glyphFont = glyph.Length >= 2 ? isz * 0.36f : isz * 0.46f;
                uint wCol = BookmarkGdiPlus.ToArgb(255, 255, 255, 255);
                DrawCrispText(g, glyph, ix, iy, isz, isz, glyphFont, wCol, bold: true, singleLine: true, rightAlign: false, centerAlign: true);
            }

            // 图标容器精细高光描边
            byte rimA = (byte)(_isDarkTheme ? 48 : 34);
            uint rimCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(rimA, 255, 255, 255)
                : BookmarkGdiPlus.ToArgb(rimA, 15, 23, 42);
            if (BookmarkGdiPlus.GdipCreatePen1(rimCol, 0.9f * s, 2, out IntPtr rimPen) == 0 && rimPen != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipDrawPath(g, rimPen, iconPath);
                BookmarkGdiPlus.GdipDeletePen(rimPen);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(iconPath);
        }

        if (item.UnreadCount > 0)
        {
            string badgeText = item.UnreadCount > 99 ? "99+" : item.UnreadCount.ToString();
            float badgeH = m.BadgeHeightDip * s;
            float badgeW = badgeText.Length >= 3 ? badgeH * 1.48f : (badgeText.Length == 2 ? badgeH * 1.22f : badgeH);
            float bx = ix + isz - badgeW * 0.65f;
            float by = iy - badgeH * 0.28f;

            IntPtr badgePath = CreateRoundedRectPath(bx, by, badgeW, badgeH, badgeH * 0.5f);
            if (badgePath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(255, 239, 68, 68), out IntPtr rBrush) == 0 && rBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, rBrush, badgePath);
                    BookmarkGdiPlus.GdipDeleteBrush(rBrush);
                }
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(255, 255, 255, 255), 1.25f * s, 2, out IntPtr rPen) == 0 && rPen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, rPen, badgePath);
                    BookmarkGdiPlus.GdipDeletePen(rPen);
                }
                BookmarkGdiPlus.GdipDeletePath(badgePath);
            }

            uint txtCol = BookmarkGdiPlus.ToArgb(255, 255, 255, 255);
            DrawCrispText(g, badgeText, bx, by, badgeW, badgeH, m.BadgeFontDip * s, txtCol, bold: true, singleLine: true, rightAlign: false, centerAlign: true);
        }
    }

    private IntPtr GetOrCreateScaledIconBitmap(IncomingMessageNotification item, int dstSize)
    {
        string key = $"{item.AppKey}:{dstSize}";
        if (_scaledIconCache.TryGetValue(key, out IntPtr existing) && existing != IntPtr.Zero)
            return existing;

        var visual = (item.SourceHwnd != IntPtr.Zero || !string.IsNullOrWhiteSpace(item.ExePath))
            ? AppIconColorExtractor.GetVisual(item.SourceHwnd, item.ProcessId, item.ProcessName, item.ExePath)
            : null;

        if (visual is not { IconBgraPixels.Length: > 0, IconWidth: > 0, IconHeight: > 0 })
            return IntPtr.Zero;

        GCHandle handle = GCHandle.Alloc(visual.IconBgraPixels, GCHandleType.Pinned);
        IntPtr srcBmp = IntPtr.Zero;
        IntPtr scaledBmp = IntPtr.Zero;
        IntPtr sg = IntPtr.Zero;

        try
        {
            if (GdipCreateBitmapFromScan0(visual.IconWidth, visual.IconHeight, visual.IconWidth * 4, PixelFormat32bppARGB, handle.AddrOfPinnedObject(), out srcBmp) != 0 ||
                srcBmp == IntPtr.Zero)
                return IntPtr.Zero;

            if (GdipCreateBitmapFromScan0(dstSize, dstSize, 0, PixelFormat32bppPARGB, IntPtr.Zero, out scaledBmp) != 0 ||
                scaledBmp == IntPtr.Zero)
                return IntPtr.Zero;

            if (GdipGetImageGraphicsContext(scaledBmp, out sg) != 0 || sg == IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipDisposeImage(scaledBmp);
                return IntPtr.Zero;
            }

            GdipGraphicsClear(sg, 0x00000000);
            BookmarkGdiPlus.GdipSetInterpolationMode(sg, 7); // HighQualityBicubic
            GdipSetPixelOffsetMode(sg, 2);                    // HighQuality
            BookmarkGdiPlus.GdipSetSmoothingMode(sg, 2);      // HighQuality
            BookmarkGdiPlus.GdipDrawImageRectI(sg, srcBmp, 0, 0, dstSize, dstSize);

            _scaledIconCache[key] = scaledBmp;
            IntPtr result = scaledBmp;
            scaledBmp = IntPtr.Zero; // 移交缓存所有权
            return result;
        }
        finally
        {
            if (sg != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(sg);
            if (scaledBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(scaledBmp);
            if (srcBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(srcBmp);
            handle.Free();
        }
    }

    private void ClearScaledIconCache()
    {
        foreach (IntPtr bmp in _scaledIconCache.Values)
        {
            if (bmp != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipDisposeImage(bmp);
            }
        }
        _scaledIconCache.Clear();
    }

    private void DrawCrispText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        bool bold,
        bool singleLine,
        bool rightAlign,
        bool centerAlign = false)
    {
        if (g == IntPtr.Zero || string.IsNullOrEmpty(text) || w < 6f || h < 6f) return;

        // 直接复用 GdiFontProvider 缓存的 HarmonyOS Sans SC 字体，但独立使用 2x 超采样灰度抗锯齿 + 默认 gamma 4
        IntPtr font = GdiFontProvider.GetFont(bold ? GdiFontWeight.Medium : GdiFontWeight.Regular, fontSizePx);
        if (font == IntPtr.Zero) return;

        int hAlign = centerAlign ? 1 : (rightAlign ? 2 : 0);
        IntPtr fmt = GetOrCreateTextFormat(singleLine, hAlign);
        if (fmt == IntPtr.Zero) return;

        if (BookmarkGdiPlus.GdipCreateSolidFill(argbColor, out IntPtr brush) != 0 || brush == IntPtr.Zero)
            return;

        try
        {
            GdipSetPixelOffsetMode(g, 2);                    // HighQuality
            BookmarkGdiPlus.GdipSetTextRenderingHint(g, 4);  // TextRenderingHintAntiAlias（无 GridFit 扭曲）
            GdipSetTextContrast(g, 4);                       // 默认 Gamma 对比度，杜绝文字发毛

            var rect = new BookmarkGdiPlus.RectF { X = x, Y = y, Width = w, Height = h };
            BookmarkGdiPlus.GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
        }
        finally
        {
            BookmarkGdiPlus.GdipDeleteBrush(brush);
        }
    }

    private IntPtr GetOrCreateTextFormat(bool singleLine, int horizontalAlign)
    {
        var key = (singleLine, horizontalAlign);
        if (_textFormatCache.TryGetValue(key, out IntPtr cached) && cached != IntPtr.Zero)
            return cached;

        IntPtr fmt = IntPtr.Zero;
        IntPtr genericTypo = IntPtr.Zero;
        try
        {
            if (BookmarkGdiPlus.GdipStringFormatGetGenericTypographic(out genericTypo) == 0 && genericTypo != IntPtr.Zero)
            {
                _ = BookmarkGdiPlus.GdipCloneStringFormat(genericTypo, out fmt);
            }
            if (fmt == IntPtr.Zero &&
                (BookmarkGdiPlus.GdipCreateStringFormat(0, 0x0804, out fmt) != 0 || fmt == IntPtr.Zero))
            {
                return IntPtr.Zero;
            }

            _ = BookmarkGdiPlus.GdipGetStringFormatFlags(fmt, out int baseFlags);
            const int noWrapFlag = 0x1000;
            const int ellipsisCharTrimming = 3;
            if (singleLine)
            {
                BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, baseFlags | noWrapFlag);
                BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 1 /* Center */);
            }
            else
            {
                BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, baseFlags & ~noWrapFlag);
                BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 0 /* Near */);
            }

            BookmarkGdiPlus.GdipSetStringFormatTrimming(fmt, ellipsisCharTrimming);
            BookmarkGdiPlus.GdipSetStringFormatAlign(fmt, horizontalAlign);

            _textFormatCache[key] = fmt;
            return fmt;
        }
        catch
        {
            if (fmt != IntPtr.Zero)
            {
                try { BookmarkGdiPlus.GdipDeleteStringFormat(fmt); } catch { }
            }
            return IntPtr.Zero;
        }
        finally
        {
            if (genericTypo != IntPtr.Zero)
            {
                try { BookmarkGdiPlus.GdipDeleteStringFormat(genericTypo); } catch { }
            }
        }
    }

    private static IntPtr CreateRoundedRectPath(float x, float y, float w, float h, float r)
    {
        if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr path) != 0 || path == IntPtr.Zero)
            return IntPtr.Zero;

        float d = Math.Clamp(r * 2f, 0f, Math.Min(w, h));
        if (d <= 0.5f)
        {
            BookmarkGdiPlus.GdipAddPathLine(path, x, y, x + w, y);
            BookmarkGdiPlus.GdipAddPathLine(path, x + w, y, x + w, y + h);
            BookmarkGdiPlus.GdipAddPathLine(path, x + w, y + h, x, y + h);
            BookmarkGdiPlus.GdipClosePathFigure(path);
            return path;
        }

        BookmarkGdiPlus.GdipAddPathArc(path, x, y, d, d, 180f, 90f);
        BookmarkGdiPlus.GdipAddPathArc(path, x + w - d, y, d, d, 270f, 90f);
        BookmarkGdiPlus.GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0f, 90f);
        BookmarkGdiPlus.GdipAddPathArc(path, x, y + h - d, d, d, 90f, 90f);
        BookmarkGdiPlus.GdipClosePathFigure(path);
        return path;
    }

    // ───────────────────────── 分层窗口对象池与消息交互 ─────────────────────────

    private void EnsureSlotPoolWarmedUp()
    {
        if (_poolWarmedUp || _disposed) return;
        _poolWarmedUp = true;
        WarmupSlotPool(InitialPoolCapacity);
    }

    private void WarmupSlotPool(int count)
    {
        for (int i = 0; i < count; i++)
        {
            var slot = CreateSlot();
            if (slot != null)
            {
                _slotPool.Push(slot);
            }
        }
    }

    private CardWindowSlot? RentSlot()
    {
        while (_slotPool.Count > 0)
        {
            var slot = _slotPool.Pop();
            if (slot.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.Hwnd))
            {
                return slot;
            }
            DisposeSlot(slot);
        }
        return CreateSlot();
    }

    private void ReturnSlot(CardWindowSlot slot)
    {
        slot.BoundCard = null;
        slot.TrackingLeave = false;
        if (slot.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.Hwnd))
        {
            if (slot.IsVisible)
            {
                NativeMethods.ShowWindow(slot.Hwnd, NativeMethods.SW_HIDE);
                slot.IsVisible = false;
            }
            if (!_disposed)
            {
                _slotPool.Push(slot);
                return;
            }
        }
        DisposeSlot(slot);
    }

    private void RemoveAndReturnCardAt(int index)
    {
        var card = _cards[index];
        _cards.RemoveAt(index);
        ReturnSlot(card.Slot);
    }

    private CardWindowSlot? CreateSlot()
    {
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        uint exStyle = (uint)(NativeMethods.WS_EX_LAYERED |
                              NativeMethods.WS_EX_TOOLWINDOW |
                              NativeMethods.WS_EX_NOACTIVATE |
                              NativeMethods.WS_EX_TOPMOST);

        IntPtr hwnd = NativeMethods.CreateWindowExW(
            exStyle,
            OverlayClassName,
            "EdgeStudioNotificationCard",
            NativeMethods.WS_POPUP,
            0, 0, 1, 1,
            IntPtr.Zero,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);

        if (hwnd == IntPtr.Zero)
            return null;

        var slot = new CardWindowSlot { Hwnd = hwnd };
        s_hwndMap[hwnd] = (this, slot);
        _allSlots.Add(slot);
        return slot;
    }

    private void DisposeSlot(CardWindowSlot slot)
    {
        ReleaseSlotDib(slot);
        if (slot.Hwnd != IntPtr.Zero)
        {
            s_hwndMap.Remove(slot.Hwnd);
            if (NativeMethods.IsWindow(slot.Hwnd))
            {
                NativeMethods.DestroyWindow(slot.Hwnd);
            }
            slot.Hwnd = IntPtr.Zero;
        }
        slot.IsVisible = false;
        _allSlots.Remove(slot);
    }

    private static void EnsureSlotDib(CardWindowSlot slot, int w, int h)
    {
        if (slot.MemDc != IntPtr.Zero && slot.HDib != IntPtr.Zero && slot.DibW == w && slot.DibH == h)
            return;

        ReleaseSlotDib(slot);
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            slot.MemDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (slot.MemDc == IntPtr.Zero) return;

            var bih = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            slot.HDib = CreateDIBSection(slot.MemDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (slot.HDib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                ReleaseSlotDib(slot);
                return;
            }
            slot.OldBmp = NativeMethods.SelectObject(slot.MemDc, slot.HDib);
            slot.DibW = w;
            slot.DibH = h;
            slot.DibBits = bits;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void ReleaseSlotDib(CardWindowSlot slot)
    {
        if (slot.MemDc != IntPtr.Zero)
        {
            if (slot.OldBmp != IntPtr.Zero)
            {
                NativeMethods.SelectObject(slot.MemDc, slot.OldBmp);
                slot.OldBmp = IntPtr.Zero;
            }
            if (slot.HDib != IntPtr.Zero)
            {
                DeleteObject(slot.HDib);
                slot.HDib = IntPtr.Zero;
            }
            NativeMethods.DeleteDC(slot.MemDc);
            slot.MemDc = IntPtr.Zero;
        }
        slot.DibBits = IntPtr.Zero;
        slot.DibW = 0;
        slot.DibH = 0;
    }

    private static bool IsLeftAnchored(NotificationAnchorCorner corner) =>
        corner is NotificationAnchorCorner.TopLeft or NotificationAnchorCorner.BottomLeft;

    private static bool IsBottomAnchored(NotificationAnchorCorner corner) =>
        corner is NotificationAnchorCorner.BottomLeft or NotificationAnchorCorner.BottomRight;

    private static void EnsureClassRegistered()
    {
        if (s_classRegistered) return;
        s_wndProcDelegate = StaticWndProc;
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProcDelegate),
            hInstance = hInst,
            lpszClassName = OverlayClassName
        };
        NativeMethods.RegisterClassExW(ref wc);
        s_classRegistered = true;
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (s_hwndMap.TryGetValue(hWnd, out var entry))
        {
            return entry.Owner.HandleWndProc(entry.Slot, hWnd, msg, wParam, lParam);
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleWndProc(CardWindowSlot slot, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var card = slot.BoundCard;
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return (IntPtr)NativeMethods.MA_NOACTIVATE;

            case 0x007E: // WM_DISPLAYCHANGE
            case 0x02E0: // WM_DPICHANGED
                if (!_disposed && _cards.Count > 0)
                {
                    for (int i = 0; i < _cards.Count; i++)
                        _cards[i].SurfaceDirty = true;
                    RelayoutCards(immediate: true);
                    PresentAllDirtyOrMoved(forcePresent: true);
                }
                return IntPtr.Zero;

            case NativeMethods.WM_SETCURSOR:
            {
                bool onCard = card is { IsHovered: true };
                SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)(onCard ? NativeMethods.IDC_HAND : NativeMethods.IDC_ARROW)));
                return (IntPtr)1;
            }

            case NativeMethods.WM_MOUSEMOVE:
            {
                if (!slot.TrackingLeave)
                {
                    var tme = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = NativeMethods.TME_LEAVE,
                        hwndTrack = hWnd,
                        dwHoverTime = 0
                    };
                    TrackMouseEvent(ref tme);
                    slot.TrackingLeave = true;
                }

                if (card == null || card.Phase == ToastPhase.Exiting)
                    return IntPtr.Zero;

                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                bool onClose = card.CloseHitBox.Contains(lx, ly);
                bool onCard = onClose || card.CardHitBox.Contains(lx, ly);

                if (card.IsHovered != onCard || card.IsCloseHovered != onClose)
                {
                    bool wasHovered = card.IsHovered;
                    card.IsHovered = onCard;
                    card.IsCloseHovered = onClose;
                    card.SurfaceDirty = true;
                    PresentAllDirtyOrMoved(forcePresent: true);
                    if (wasHovered && !onCard && _cards.Count > 0)
                    {
                        // 从悬停移出卡片主体（仍在阴影留白区）时立即恢复倒计时调度
                        ResumeHighFreqAnimTimer(resetClock: true);
                    }
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_MOUSELEAVE:
                slot.TrackingLeave = false;
                if (card != null && (card.IsHovered || card.IsCloseHovered || card.IsPressed))
                {
                    card.IsHovered = false;
                    card.IsCloseHovered = false;
                    card.IsPressed = false;
                    card.IsClosePressed = false;
                    card.SurfaceDirty = true;
                    PresentAllDirtyOrMoved(forcePresent: true);
                    if (_cards.Count > 0)
                    {
                        ResumeHighFreqAnimTimer(resetClock: true);
                    }
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
            {
                if (card == null || card.Phase == ToastPhase.Exiting) return IntPtr.Zero;
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                bool onClose = card.CloseHitBox.Contains(lx, ly);
                bool onCard = onClose || card.CardHitBox.Contains(lx, ly);
                card.IsPressed = onCard;
                card.IsClosePressed = onClose;
                return IntPtr.Zero;
            }

            case NativeMethods.WM_LBUTTONUP:
            {
                if (card == null || card.Phase == ToastPhase.Exiting) return IntPtr.Zero;
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                bool onClose = card.CloseHitBox.Contains(lx, ly);
                bool onCard = onClose || card.CardHitBox.Contains(lx, ly);

                bool wasPressed = card.IsPressed;
                bool wasClosePressed = card.IsClosePressed;
                card.IsPressed = false;
                card.IsClosePressed = false;

                if (wasPressed && onCard)
                {
                    var notif = card.Notification;
                    DismissCardImmediate(card);
                    if (!(onClose && wasClosePressed))
                    {
                        if (string.Equals(notif.AppKey, "summary", StringComparison.OrdinalIgnoreCase))
                            SummaryCardActivated?.Invoke();
                        else
                            CardActivated?.Invoke(notif);
                    }
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_RBUTTONUP:
            {
                if (card == null || card.Phase == ToastPhase.Exiting) return IntPtr.Zero;
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                if (!card.CardHitBox.Contains(lx, ly)) return IntPtr.Zero;

                bool shiftDown = (NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
                if (shiftDown)
                {
                    HandleQuickMuteCard(card);
                }
                else
                {
                    BeginExit(card);
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_MBUTTONUP:
            {
                if (card == null || card.Phase == ToastPhase.Exiting) return IntPtr.Zero;
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                if (!card.CardHitBox.Contains(lx, ly)) return IntPtr.Zero;

                HandleQuickMuteCard(card);
                return IntPtr.Zero;
            }
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void HandleQuickMuteCard(ToastCardState card)
    {
        var notif = card.Notification;
        bool isTest = card.IsTestCard;
        DismissCardImmediate(card);

        if (isTest || string.IsNullOrWhiteSpace(notif.SenderName))
            return;

        CardMuteRequested?.Invoke(notif);

        // 极简 2 秒屏蔽反馈卡片
        EnqueueCard(new IncomingMessageNotification
        {
            AppKey = notif.AppKey,
            ProcessName = notif.ProcessName,
            ExePath = notif.ExePath,
            ProcessId = notif.ProcessId,
            SourceHwnd = IntPtr.Zero,
            SenderName = LocalizationService.IsEnglish
                ? $"Muted \"{notif.SenderName}\""
                : $"已屏蔽「{notif.SenderName}」",
            MessagePreview = LocalizationService.Tr(
                "该会话将不再弹出桌面通知，可在设置页「清空已屏蔽会话」恢复。",
                "This chat will no longer show desktop toasts. Restore anytime in Notification Hub settings."),
            UnreadCount = 0,
            ReceivedAt = DateTime.Now
        }, isTest: true, _settings, customDurationSec: 2.2);
    }

    private void DismissCardImmediate(ToastCardState card)
    {
        int idx = _cards.IndexOf(card);
        if (idx >= 0)
        {
            RemoveAndReturnCardAt(idx);
        }
        if (_cards.Count == 0)
        {
            _animTimer.Stop();
            _frameClock.Reset();
            _lastFrameTicks = 0;
            return;
        }
        RelayoutCards(immediate: false);
        PresentAllDirtyOrMoved(forcePresent: false);
        ResumeHighFreqAnimTimer(resetClock: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
        _frameClock.Reset();

        for (int i = _cards.Count - 1; i >= 0; i--)
        {
            RemoveAndReturnCardAt(i);
        }
        foreach (var slot in _allSlots.ToList())
        {
            DisposeSlot(slot);
        }
        _slotPool.Clear();
        ClearScaledIconCache();
        foreach (IntPtr fmt in _textFormatCache.Values)
        {
            if (fmt != IntPtr.Zero)
            {
                try { BookmarkGdiPlus.GdipDeleteStringFormat(fmt); } catch { }
            }
        }
        _textFormatCache.Clear();

        if (_noiseBmpDark != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipDisposeImage(_noiseBmpDark);
            _noiseBmpDark = IntPtr.Zero;
        }
        if (_noiseHandleDark.IsAllocated)
            _noiseHandleDark.Free();

        if (_noiseBmpLight != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipDisposeImage(_noiseBmpLight);
            _noiseBmpLight = IntPtr.Zero;
        }
        if (_noiseHandleLight.IsAllocated)
            _noiseHandleLight.Free();
    }
}
