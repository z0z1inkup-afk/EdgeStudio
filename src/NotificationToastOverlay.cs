using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace SteamEdgeHide;

/// <summary>
/// 右上角（支持四角锚定）纯 GDI+ 32bpp 预乘 ARGB 玻璃态桌面消息通知区。
/// - 全程 WS_EX_NOACTIVATE + MA_NOACTIVATE 零焦点抢占；
/// - 物理像素全量绘制（Microsoft YaHei UnitPixel + AntiAliasGridFit + TextureBrush 圆角抗锯齿）；
/// - 支持多卡片平滑堆叠、悬停暂停全卡倒计时、左键唤窗、右键秒关与浅/深色主题实时同步。
/// </summary>
internal sealed class NotificationToastOverlay : IDisposable
{
    private const string OverlayClassName = "EdgeStudio_NotificationToast_Wnd";
    private const int PixelFormat32bppPARGB = 0xE200B;
    private const int PixelFormat32bppARGB = 0x26200A;

    private const float CardDipW = 308f;
    private const float CardDipH = 74f;
    private const float CardGapDip = 10f;
    private const float PadX = 12f;
    private const float PadTop = 10f;
    private const float PadBottom = 14f;
    private const float CanvasDipW = PadX + CardDipW + PadX; // 332

    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_wndProcDelegate;
    private static readonly Dictionary<IntPtr, NotificationToastOverlay> s_hwndMap = [];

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
    private static extern int GdipStringFormatGetGenericTypographic(out IntPtr format);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCloneStringFormat(IntPtr format, out IntPtr newFormat);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetStringFormatFlags(IntPtr format, out int flags);

    private sealed class ToastCardState
    {
        public required IncomingMessageNotification Notification { get; init; }
        public required bool IsTestCard { get; init; }
        public float CurrentYDip;
        public float TargetYDip;
        public float CurrentSlideXDip;
        public float Alpha;
        public bool IsClosing;
        public double RemainingMs;
        public RectFBox CardHitBox;
        public RectFBox CloseHitBox;
    }

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _animTimer;
    private readonly List<ToastCardState> _cards = [];

    private NotificationHubSettings _settings = new();
    private bool _isDarkTheme;
    private bool _fullscreenSuppressed;
    private bool _disposed;

    private IntPtr _hwnd;
    private bool _isWindowVisible;
    private bool _trackingLeave;
    private bool _isPointerInside;
    private string? _hoveredCardId;
    private bool _hoveredCloseBtn;
    private string? _pressedCardId;
    private bool _pressedCloseBtn;

    private long _lastTickMs;
    private double _scale = 1.0;
    private int _winX;
    private int _winY;
    private int _winW;
    private int _winH;

    private IntPtr _memDc;
    private IntPtr _hDib;
    private IntPtr _oldBmp;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;

    public event Action<IncomingMessageNotification>? CardActivated;

    public NotificationToastOverlay(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        EnsureClassRegistered();

        _animTimer = _dispatcher.CreateTimer();
        _animTimer.Interval = TimeSpan.FromMilliseconds(16);
        _animTimer.Tick += (_, _) => OnAnimTick();
    }

    public void ApplyTheme(PersonalizationSettings personalization)
    {
        _isDarkTheme = ThemeManager.ResolveIsDark(personalization);
        if (_cards.Count > 0 && _isWindowVisible)
        {
            RenderAndPresent();
        }
    }

    public void UpdateSettings(NotificationHubSettings settings)
    {
        _settings = settings.Clone();
        _settings.Normalize();

        if (!_settings.Enabled)
        {
            var realCards = _cards.Where(c => !c.IsTestCard).ToList();
            foreach (var c in realCards)
            {
                _cards.Remove(c);
            }
        }

        EnforceMaxCardLimit();
        RelayoutCards(immediate: false);
    }

    public void SetFullscreenSuppressed(bool isFullscreenActive)
    {
        bool suppress = isFullscreenActive && _settings.PauseInFullscreen;
        if (_fullscreenSuppressed == suppress)
            return;

        _fullscreenSuppressed = suppress;
        if (suppress)
        {
            // 全屏期间立即隐藏真实消息卡片，测试预览卡除外
            if (_cards.Any(c => !c.IsTestCard) && _cards.All(c => !c.IsTestCard))
            {
                HideWindowImmediate();
            }
            else if (_cards.Count == 0)
            {
                HideWindowImmediate();
            }
            else
            {
                _cards.RemoveAll(c => !c.IsTestCard);
                RelayoutCards(immediate: true);
            }
        }
        else if (_cards.Count > 0)
        {
            RenderAndPresent();
        }
    }

    public void PushNotification(IncomingMessageNotification notification)
    {
        if (_disposed || !_settings.Enabled)
            return;

        if (_fullscreenSuppressed)
            return;

        EnqueueCard(notification, isTest: false, _settings);
    }

    public void ShowTestNotifications(NotificationHubSettings previewSettings)
    {
        if (_disposed) return;

        var preview = previewSettings.Clone();
        preview.Normalize();
        _settings = preview;

        // 清除旧测试卡并推入两张示例卡片方便预览堆叠与对齐
        _cards.RemoveAll(c => c.IsTestCard);

        EnqueueCard(new IncomingMessageNotification
        {
            AppKey = "qq",
            ProcessName = "QQ",
            SenderName = "技术交流群",
            MessagePreview = "下午三点准时同步最新桌面端 UI 设计规范。",
            UnreadCount = 3,
            ReceivedAt = DateTime.Now
        }, isTest: true, preview);

        EnqueueCard(new IncomingMessageNotification
        {
            AppKey = "wechat",
            ProcessName = "Weixin",
            SenderName = "文件传输助手",
            MessagePreview = "EdgeStudio 桌面消息通知区测试消息：位置与清晰度预览。",
            UnreadCount = 1,
            ReceivedAt = DateTime.Now
        }, isTest: true, preview);
    }

    private void EnqueueCard(IncomingMessageNotification notification, bool isTest, NotificationHubSettings activeSettings)
    {
        int maxCards = Math.Clamp(activeSettings.MaxVisibleCards, 1, 5);
        while (_cards.Count(c => !c.IsClosing) >= maxCards)
        {
            var oldest = _cards.LastOrDefault(c => !c.IsClosing);
            if (oldest != null)
                oldest.IsClosing = true;
            else
                break;
        }

        float slideStart = IsLeftAnchored(activeSettings.AnchorCorner) ? -18f : 18f;
        var card = new ToastCardState
        {
            Notification = notification,
            IsTestCard = isTest,
            CurrentYDip = PadTop,
            TargetYDip = PadTop,
            CurrentSlideXDip = slideStart,
            Alpha = 0.05f,
            IsClosing = false,
            RemainingMs = activeSettings.DisplayDurationSeconds * 1000.0
        };

        _cards.Insert(0, card);
        RelayoutCards(immediate: false);
        EnsureWindowVisible();
        _lastTickMs = Environment.TickCount64;
        if (!_animTimer.IsRunning)
            _animTimer.Start();
        RenderAndPresent();
    }

    private void EnforceMaxCardLimit()
    {
        int maxCards = Math.Clamp(_settings.MaxVisibleCards, 1, 5);
        int activeCount = 0;
        foreach (var card in _cards)
        {
            if (card.IsClosing) continue;
            activeCount++;
            if (activeCount > maxCards)
                card.IsClosing = true;
        }
    }

    private static bool IsLeftAnchored(NotificationAnchorCorner corner) =>
        corner is NotificationAnchorCorner.TopLeft or NotificationAnchorCorner.BottomLeft;

    private static bool IsBottomAnchored(NotificationAnchorCorner corner) =>
        corner is NotificationAnchorCorner.BottomLeft or NotificationAnchorCorner.BottomRight;

    private void RelayoutCards(bool immediate)
    {
        int slotCount = Math.Max(1, _cards.Count);
        float totalCardsH = slotCount * CardDipH + Math.Max(0, slotCount - 1) * CardGapDip;
        bool bottom = IsBottomAnchored(_settings.AnchorCorner);

        int idx = 0;
        for (int i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            float yDip = bottom
                ? PadTop + totalCardsH - (idx + 1) * CardDipH - idx * CardGapDip
                : PadTop + idx * (CardDipH + CardGapDip);

            card.TargetYDip = yDip;
            if (immediate || (_cards.Count == 1 && i == 0))
            {
                card.CurrentYDip = yDip;
            }
            idx++;
        }
    }

    private void OnAnimTick()
    {
        if (_disposed)
        {
            _animTimer.Stop();
            return;
        }

        long now = Environment.TickCount64;
        double dt = _lastTickMs == 0 ? 16.0 : Math.Clamp(now - _lastTickMs, 1.0, 80.0);
        _lastTickMs = now;

        bool anyChanged = false;
        float posLerp = 1f - MathF.Pow(0.0015f, (float)(dt / 1000.0));
        float slideLerp = 1f - MathF.Pow(0.0004f, (float)(dt / 1000.0));

        for (int i = _cards.Count - 1; i >= 0; i--)
        {
            var c = _cards[i];

            if (MathF.Abs(c.CurrentYDip - c.TargetYDip) > 0.25f)
            {
                c.CurrentYDip += (c.TargetYDip - c.CurrentYDip) * posLerp;
                anyChanged = true;
            }
            else if (c.CurrentYDip != c.TargetYDip)
            {
                c.CurrentYDip = c.TargetYDip;
                anyChanged = true;
            }

            if (MathF.Abs(c.CurrentSlideXDip) > 0.25f)
            {
                c.CurrentSlideXDip *= (1f - slideLerp);
                anyChanged = true;
            }
            else if (c.CurrentSlideXDip != 0f)
            {
                c.CurrentSlideXDip = 0f;
                anyChanged = true;
            }

            if (!c.IsClosing)
            {
                if (!_isPointerInside)
                {
                    c.RemainingMs -= dt;
                    if (c.RemainingMs <= 0)
                    {
                        c.IsClosing = true;
                    }
                }

                if (c.Alpha < 1f)
                {
                    c.Alpha = MathF.Min(1f, c.Alpha + (float)(dt / 180.0));
                    anyChanged = true;
                }
            }
            else
            {
                c.Alpha = MathF.Max(0f, c.Alpha - (float)(dt / 200.0));
                anyChanged = true;
                if (c.Alpha <= 0.01f)
                {
                    _cards.RemoveAt(i);
                    RelayoutCards(immediate: false);
                }
            }
        }

        if (_cards.Count == 0)
        {
            _animTimer.Stop();
            HideWindowImmediate();
            return;
        }

        if (anyChanged || !_isWindowVisible)
        {
            RenderAndPresent();
        }
    }

    private void EnsureWindowVisible()
    {
        EnsureWindowCreated();
        if (_hwnd == IntPtr.Zero) return;

        if (!_isWindowVisible)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            _isWindowVisible = true;
        }
    }

    private void HideWindowImmediate()
    {
        _trackingLeave = false;
        _isPointerInside = false;
        _hoveredCardId = null;
        _hoveredCloseBtn = false;
        _pressedCardId = null;
        _pressedCloseBtn = false;

        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd) && _isWindowVisible)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
        }
        _isWindowVisible = false;
    }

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
        if (s_hwndMap.TryGetValue(hWnd, out var owner))
        {
            return owner.HandleWndProc(hWnd, msg, wParam, lParam);
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private IntPtr HandleWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                return (IntPtr)NativeMethods.MA_NOACTIVATE;

            case NativeMethods.WM_SETCURSOR:
                SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)(_hoveredCardId != null ? NativeMethods.IDC_HAND : NativeMethods.IDC_ARROW)));
                return (IntPtr)1;

            case NativeMethods.WM_MOUSEMOVE:
            {
                if (!_trackingLeave)
                {
                    var tme = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = NativeMethods.TME_LEAVE,
                        hwndTrack = hWnd,
                        dwHoverTime = 0
                    };
                    TrackMouseEvent(ref tme);
                    _trackingLeave = true;
                }

                _isPointerInside = true;
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var (cardId, onClose) = HitTest(lx, ly);
                if (cardId != _hoveredCardId || onClose != _hoveredCloseBtn)
                {
                    _hoveredCardId = cardId;
                    _hoveredCloseBtn = onClose;
                    RenderAndPresent();
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_MOUSELEAVE:
                _trackingLeave = false;
                _isPointerInside = false;
                if (_hoveredCardId != null || _hoveredCloseBtn || _pressedCardId != null)
                {
                    _hoveredCardId = null;
                    _hoveredCloseBtn = false;
                    _pressedCardId = null;
                    _pressedCloseBtn = false;
                    RenderAndPresent();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
            {
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var (cardId, onClose) = HitTest(lx, ly);
                _pressedCardId = cardId;
                _pressedCloseBtn = onClose;
                return IntPtr.Zero;
            }

            case NativeMethods.WM_LBUTTONUP:
            {
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var (cardId, onClose) = HitTest(lx, ly);
                string? pressedId = _pressedCardId;
                bool pressedClose = _pressedCloseBtn;
                _pressedCardId = null;
                _pressedCloseBtn = false;

                if (cardId != null && cardId == pressedId)
                {
                    var target = _cards.FirstOrDefault(c => c.Notification.Id == cardId);
                    if (target != null)
                    {
                        DismissCardImmediate(target);
                        if (!(onClose && pressedClose))
                        {
                            CardActivated?.Invoke(target.Notification);
                        }
                    }
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_RBUTTONUP:
            {
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var (cardId, _) = HitTest(lx, ly);
                if (cardId != null)
                {
                    var target = _cards.FirstOrDefault(c => c.Notification.Id == cardId);
                    if (target != null)
                    {
                        DismissCardImmediate(target);
                    }
                }
                return IntPtr.Zero;
            }
        }
        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private (string? CardId, bool OnClose) HitTest(int lx, int ly)
    {
        for (int i = 0; i < _cards.Count; i++)
        {
            var c = _cards[i];
            if (c.IsClosing) continue;
            if (c.CloseHitBox.Contains(lx, ly))
                return (c.Notification.Id, true);
            if (c.CardHitBox.Contains(lx, ly))
                return (c.Notification.Id, false);
        }
        return (null, false);
    }

    private void DismissCardImmediate(ToastCardState card)
    {
        _cards.Remove(card);
        if (_hoveredCardId == card.Notification.Id)
        {
            _hoveredCardId = null;
            _hoveredCloseBtn = false;
        }
        if (_cards.Count == 0)
        {
            _animTimer.Stop();
            HideWindowImmediate();
            return;
        }
        RelayoutCards(immediate: false);
        RenderAndPresent();
    }

    private void UpdateAnchorAndCanvasSize()
    {
        IntPtr hMon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var areas = NativeMethods.GetMonitorAreas(hMon);
        var work = areas?.WorkArea ?? new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        _scale = NativeMethods.GetMonitorDpi(hMon) / 96.0;

        int count = Math.Max(1, _cards.Count);
        float canvasDipH = PadTop + count * CardDipH + Math.Max(0, count - 1) * CardGapDip + PadBottom;

        _winW = Math.Max(1, (int)Math.Ceiling(CanvasDipW * _scale));
        _winH = Math.Max(1, (int)Math.Ceiling(canvasDipH * _scale));

        int mx = (int)Math.Round(_settings.MarginRight * _scale);
        int my = (int)Math.Round(_settings.MarginTop * _scale);
        int padX = (int)Math.Round(PadX * _scale);
        int padT = (int)Math.Round(PadTop * _scale);
        int padB = (int)Math.Round(PadBottom * _scale);

        _winX = IsLeftAnchored(_settings.AnchorCorner)
            ? work.Left + mx - padX
            : work.Right - mx - _winW + padX;

        _winY = IsBottomAnchored(_settings.AnchorCorner)
            ? work.Bottom - my - _winH + padB
            : work.Top + my - padT;
    }

    private void EnsureWindowCreated()
    {
        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd)) return;

        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        uint exStyle = (uint)(NativeMethods.WS_EX_LAYERED |
                              NativeMethods.WS_EX_TOOLWINDOW |
                              NativeMethods.WS_EX_NOACTIVATE |
                              NativeMethods.WS_EX_TOPMOST);

        _hwnd = NativeMethods.CreateWindowExW(
            exStyle,
            OverlayClassName,
            "EdgeStudioNotificationHub",
            NativeMethods.WS_POPUP,
            0, 0, 1, 1,
            IntPtr.Zero,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            s_hwndMap[_hwnd] = this;
        }
    }

    private void EnsureDib(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _hDib != IntPtr.Zero && _dibW == w && _dibH == h)
            return;

        ReleaseDib();
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            _memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return;

            var bih = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            _hDib = CreateDIBSection(_memDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (_hDib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                ReleaseDib();
                return;
            }
            _oldBmp = NativeMethods.SelectObject(_memDc, _hDib);
            _dibW = w;
            _dibH = h;
            _dibBits = bits;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBmp != IntPtr.Zero)
            {
                NativeMethods.SelectObject(_memDc, _oldBmp);
                _oldBmp = IntPtr.Zero;
            }
            if (_hDib != IntPtr.Zero)
            {
                DeleteObject(_hDib);
                _hDib = IntPtr.Zero;
            }
            NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _dibW = 0;
        _dibH = 0;
    }

    private void RenderAndPresent()
    {
        if (_cards.Count == 0)
        {
            HideWindowImmediate();
            return;
        }

        UpdateAnchorAndCanvasSize();
        if (_winW <= 0 || _winH <= 0) return;

        EnsureWindowCreated();
        if (_hwnd == IntPtr.Zero) return;

        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized) return;

        EnsureDib(_winW, _winH);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return;

        IntPtr gdipBmp = IntPtr.Zero;
        IntPtr g = IntPtr.Zero;
        try
        {
            if (GdipCreateBitmapFromScan0(_winW, _winH, _winW * 4, PixelFormat32bppPARGB, _dibBits, out gdipBmp) != 0 || gdipBmp == IntPtr.Zero)
                return;
            if (GdipGetImageGraphicsContext(gdipBmp, out g) != 0 || g == IntPtr.Zero)
                return;

            GdipGraphicsClear(g, 0x00000000);
            BookmarkGdiPlus.GdipSetSmoothingMode(g, 2); // HighQuality
            BookmarkGdiPlus.GdipSetInterpolationMode(g, 7); // HighQualityBicubic
            GdipSetPixelOffsetMode(g, 2); // HighQuality
            BookmarkGdiPlus.GdipSetTextRenderingHint(g, 3); // AntiAliasGridFit
            GdipSetTextContrast(g, 0);

            foreach (var card in _cards)
            {
                DrawCard(g, card);
            }
        }
        finally
        {
            if (g != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(g);
            if (gdipBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
        }

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            var dstPt = new NativeMethods.POINT { X = _winX, Y = _winY };
            var size = new NativeMethods.SIZE { cx = _winW, cy = _winH };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, NativeMethods.ULW_ALPHA);
            if (!_isWindowVisible)
            {
                NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
                _isWindowVisible = true;
            }
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void DrawCard(IntPtr g, ToastCardState card)
    {
        float alpha = Math.Clamp(card.Alpha, 0f, 1f);
        if (alpha <= 0.01f) return;

        float s = (float)_scale;
        float cx = MathF.Round((PadX + card.CurrentSlideXDip) * s);
        float cy = MathF.Round(card.CurrentYDip * s);
        float cw = MathF.Round(CardDipW * s);
        float ch = MathF.Round(CardDipH * s);
        float radius = 14f * s;

        card.CardHitBox = new RectFBox { Left = cx, Top = cy, Right = cx + cw, Bottom = cy + ch };

        bool isHovered = _hoveredCardId == card.Notification.Id;

        // 1. 柔和羽化阴影
        for (int i = 4; i >= 1; i--)
        {
            float spread = i * 2.0f * s;
            byte shA = (byte)Math.Clamp(Math.Round((_isDarkTheme ? (26 - i * 5) : (16 - i * 3)) * alpha), 0, 255);
            if (shA == 0) continue;

            IntPtr shPath = CreateRoundedRectPath(
                cx - spread * 0.5f,
                cy + 3.5f * s - spread * 0.35f,
                cw + spread,
                ch + spread * 0.9f,
                radius + spread * 0.45f);
            if (shPath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(shA, 8, 12, 18), out IntPtr shBrush) == 0 && shBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, shBrush, shPath);
                    BookmarkGdiPlus.GdipDeleteBrush(shBrush);
                }
                BookmarkGdiPlus.GdipDeletePath(shPath);
            }
        }

        // 2. 玻璃态背景
        IntPtr cardPath = CreateRoundedRectPath(cx, cy, cw, ch, radius);
        if (cardPath == IntPtr.Zero) return;

        try
        {
            byte bgAlpha = (byte)Math.Clamp(Math.Round((_isDarkTheme ? 224 : 235) * alpha), 0, 255);
            uint bgCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(bgAlpha, 22, 25, 29)
                : BookmarkGdiPlus.ToArgb(bgAlpha, 242, 245, 249);

            if (BookmarkGdiPlus.GdipCreateSolidFill(bgCol, out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }

            if (!_isDarkTheme)
            {
                byte outerA = (byte)Math.Clamp(Math.Round((isHovered ? 38 : 20) * alpha), 0, 255);
                IntPtr outerRim = CreateRoundedRectPath(cx - 0.5f, cy - 0.5f, cw + 1f, ch + 1f, radius + 0.5f);
                if (outerRim != IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(outerA, 15, 23, 42), 1f, 2, out IntPtr op) == 0 && op != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipDrawPath(g, op, outerRim);
                        BookmarkGdiPlus.GdipDeletePen(op);
                    }
                    BookmarkGdiPlus.GdipDeletePath(outerRim);
                }
            }

            byte innerA = (byte)Math.Clamp(Math.Round((_isDarkTheme ? (isHovered ? 68 : 36) : (isHovered ? 240 : 204)) * alpha), 0, 255);
            IntPtr innerRim = CreateRoundedRectPath(cx + 0.5f, cy + 0.5f, cw - 1f, ch - 1f, radius - 0.5f);
            if (innerRim != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(innerA, 255, 255, 255), 1f, 2, out IntPtr ip) == 0 && ip != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, ip, innerRim);
                    BookmarkGdiPlus.GdipDeletePen(ip);
                }
                BookmarkGdiPlus.GdipDeletePath(innerRim);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(cardPath);
        }

        // 3. 左侧 36×36 圆角应用图标 + 右上角未读红点徽章
        float iconSize = MathF.Round(36f * s);
        float iconX = MathF.Round(cx + 14f * s);
        float iconY = MathF.Round(cy + (ch - iconSize) * 0.5f);
        DrawAppIconWithBadge(g, card.Notification, iconX, iconY, iconSize, 9f * s, alpha, s);

        // 4. 右上角时间 / 悬停关闭按钮
        float rightPad = 14f * s;
        float closeSize = 20f * s;
        float closeX = cx + cw - rightPad - closeSize + 3f * s;
        float closeY = cy + 10f * s;
        card.CloseHitBox = new RectFBox { Left = closeX - 2f * s, Top = closeY - 2f * s, Right = closeX + closeSize + 2f * s, Bottom = closeY + closeSize + 2f * s };

        if (isHovered)
        {
            bool closeHov = _hoveredCloseBtn;
            byte cBgA = (byte)Math.Clamp(Math.Round((closeHov ? (_isDarkTheme ? 48 : 28) : (_isDarkTheme ? 24 : 14)) * alpha), 0, 255);
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(cBgA, _isDarkTheme ? (byte)255 : (byte)15, _isDarkTheme ? (byte)255 : (byte)23, _isDarkTheme ? (byte)255 : (byte)42), out IntPtr cBrush) == 0 && cBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillEllipse(g, cBrush, closeX, closeY, closeSize, closeSize);
                BookmarkGdiPlus.GdipDeleteBrush(cBrush);
            }

            byte xA = (byte)Math.Clamp(Math.Round((closeHov ? 240 : 175) * alpha), 0, 255);
            uint xCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(xA, 244, 246, 248)
                : BookmarkGdiPlus.ToArgb(xA, 24, 28, 34);
            if (BookmarkGdiPlus.GdipCreatePen1(xCol, 1.4f * s, 2, out IntPtr xPen) == 0 && xPen != IntPtr.Zero)
            {
                float d = 4.2f * s;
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
            byte tA = alpha >= 0.99f ? (byte)255 : (byte)Math.Clamp(Math.Round(255f * alpha), 0, 255);
            uint tCol = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(tA, 148, 163, 184)
                : BookmarkGdiPlus.ToArgb(tA, 100, 116, 139);
            DrawCrispText(g, timeText, cx + cw - rightPad - 40f * s, cy + 12f * s, 40f * s, 16f * s, MathF.Round(11f * s), tCol, bold: false, singleLine: true, rightAlign: true);
        }

        // 5. 标题（发信人）与正文（消息预览）
        float textX = iconX + iconSize + MathF.Round(12f * s);
        float titleMaxW = Math.Max(40f, (cx + cw - rightPad - 44f * s) - textX);
        float bodyMaxW = Math.Max(40f, (cx + cw - rightPad) - textX);

        bool privacy = _settings.PrivacyMode;
        string appLabel = card.Notification.AppKey.Equals("qq", StringComparison.OrdinalIgnoreCase) ? "QQ" : "微信";
        string titleText = privacy ? appLabel : (string.IsNullOrWhiteSpace(card.Notification.SenderName) ? appLabel : card.Notification.SenderName);
        string bodyText = privacy
            ? (card.Notification.UnreadCount > 1 ? $"收到 {card.Notification.UnreadCount} 条新消息" : "收到一条新消息")
            : card.Notification.MessagePreview;

        // 稳定展示态文字画刷必须为 A=255 不透明 RGB 分级，防止半透明 PARGB 混合锯齿
        byte txtA = alpha >= 0.99f ? (byte)255 : (byte)Math.Clamp(Math.Round(255f * alpha), 0, 255);
        uint priCol = _isDarkTheme ? BookmarkGdiPlus.ToArgb(txtA, 244, 246, 248) : BookmarkGdiPlus.ToArgb(txtA, 15, 23, 42);
        uint secCol = _isDarkTheme ? BookmarkGdiPlus.ToArgb(txtA, 203, 213, 225) : BookmarkGdiPlus.ToArgb(txtA, 71, 85, 105);

        DrawCrispText(g, titleText, textX, cy + 11f * s, titleMaxW, 20f * s, MathF.Round(14f * s), priCol, bold: true, singleLine: true, rightAlign: false);
        DrawCrispText(g, bodyText, textX, cy + 33f * s, bodyMaxW, 33f * s, MathF.Round(12f * s), secCol, bold: false, singleLine: false, rightAlign: false);
    }

    private static void DrawAppIconWithBadge(
        IntPtr g,
        IncomingMessageNotification item,
        float x,
        float y,
        float size,
        float radius,
        float alpha,
        float s)
    {
        int ix = (int)MathF.Round(x);
        int iy = (int)MathF.Round(y);
        int isz = Math.Max(1, (int)MathF.Round(size));

        IntPtr iconPath = CreateRoundedRectPath(ix, iy, isz, isz, radius);
        if (iconPath == IntPtr.Zero) return;

        try
        {
            var visual = (item.SourceHwnd != IntPtr.Zero || !string.IsNullOrWhiteSpace(item.ExePath))
                ? AppIconColorExtractor.GetVisual(item.SourceHwnd, item.ProcessId, item.ProcessName, item.ExePath)
                : null;

            if (visual is { IconBgraPixels.Length: > 0, IconWidth: > 0, IconHeight: > 0 })
            {
                DrawRoundedBgraWithTextureBrush(g, iconPath, visual.IconBgraPixels, visual.IconWidth, visual.IconHeight, ix, iy, isz);
            }
            else
            {
                bool isQq = item.AppKey.Equals("qq", StringComparison.OrdinalIgnoreCase);
                byte ba = (byte)Math.Clamp(Math.Round(245 * alpha), 0, 255);
                uint brandCol = isQq
                    ? BookmarkGdiPlus.ToArgb(ba, 18, 183, 245)   // QQ Blue
                    : BookmarkGdiPlus.ToArgb(ba, 7, 193, 96);    // WeChat Green
                if (BookmarkGdiPlus.GdipCreateSolidFill(brandCol, out IntPtr bBrush) == 0 && bBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, bBrush, iconPath);
                    BookmarkGdiPlus.GdipDeleteBrush(bBrush);
                }

                string glyph = isQq ? "Q" : "微";
                uint wCol = BookmarkGdiPlus.ToArgb((byte)Math.Clamp(Math.Round(255 * alpha), 0, 255), 255, 255, 255);
                DrawCrispText(g, glyph, ix, iy, isz, isz, isz * 0.46f, wCol, bold: true, singleLine: true, rightAlign: false, centerAlign: true);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(iconPath);
        }

        // 右上角未读红点角标
        if (item.UnreadCount > 0)
        {
            string badgeText = item.UnreadCount > 99 ? "99+" : item.UnreadCount.ToString();
            float badgeH = 15f * s;
            float badgeW = badgeText.Length >= 3 ? 22f * s : (badgeText.Length == 2 ? 18f * s : badgeH);
            float bx = ix + isz - badgeW * 0.7f;
            float by = iy - badgeH * 0.28f;

            IntPtr badgePath = CreateRoundedRectPath(bx, by, badgeW, badgeH, badgeH * 0.5f);
            if (badgePath != IntPtr.Zero)
            {
                byte rA = (byte)Math.Clamp(Math.Round(250 * alpha), 0, 255);
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(rA, 239, 68, 68), out IntPtr rBrush) == 0 && rBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, rBrush, badgePath);
                    BookmarkGdiPlus.GdipDeleteBrush(rBrush);
                }
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(rA, 255, 255, 255), 1.2f * s, 2, out IntPtr rPen) == 0 && rPen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, rPen, badgePath);
                    BookmarkGdiPlus.GdipDeletePen(rPen);
                }
                BookmarkGdiPlus.GdipDeletePath(badgePath);
            }

            uint txtCol = BookmarkGdiPlus.ToArgb((byte)Math.Clamp(Math.Round(255 * alpha), 0, 255), 255, 255, 255);
            DrawCrispText(g, badgeText, bx, by, badgeW, badgeH, MathF.Round(10f * s), txtCol, bold: true, singleLine: true, rightAlign: false, centerAlign: true);
        }
    }

    private static void DrawRoundedBgraWithTextureBrush(
        IntPtr g,
        IntPtr roundedPath,
        byte[] bgra,
        int srcW,
        int srcH,
        int dstX,
        int dstY,
        int dstSize)
    {
        GCHandle handle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        IntPtr srcBmp = IntPtr.Zero;
        IntPtr scaledBmp = IntPtr.Zero;
        IntPtr sg = IntPtr.Zero;
        IntPtr texBrush = IntPtr.Zero;

        try
        {
            if (GdipCreateBitmapFromScan0(srcW, srcH, srcW * 4, PixelFormat32bppARGB, handle.AddrOfPinnedObject(), out srcBmp) != 0 ||
                srcBmp == IntPtr.Zero)
                return;

            if (GdipCreateBitmapFromScan0(dstSize, dstSize, 0, PixelFormat32bppPARGB, IntPtr.Zero, out scaledBmp) != 0 ||
                scaledBmp == IntPtr.Zero)
                return;

            if (GdipGetImageGraphicsContext(scaledBmp, out sg) != 0 || sg == IntPtr.Zero)
                return;

            GdipGraphicsClear(sg, 0x00000000);
            BookmarkGdiPlus.GdipSetInterpolationMode(sg, 7); // HighQualityBicubic
            GdipSetPixelOffsetMode(sg, 2); // HighQuality
            BookmarkGdiPlus.GdipSetSmoothingMode(sg, 2); // HighQuality
            BookmarkGdiPlus.GdipDrawImageRectI(sg, srcBmp, 0, 0, dstSize, dstSize);

            BookmarkGdiPlus.GdipDeleteGraphics(sg);
            sg = IntPtr.Zero;

            if (GdipCreateTexture(scaledBmp, 4 /* WrapModeClamp */, out texBrush) != 0 || texBrush == IntPtr.Zero)
                return;

            GdipTranslateTextureTransform(texBrush, dstX, dstY, 0);
            BookmarkGdiPlus.GdipSetSmoothingMode(g, 2);
            GdipSetPixelOffsetMode(g, 2);
            BookmarkGdiPlus.GdipFillPath(g, texBrush, roundedPath);
        }
        finally
        {
            if (texBrush != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteBrush(texBrush);
            if (sg != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(sg);
            if (scaledBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(scaledBmp);
            if (srcBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(srcBmp);
            handle.Free();
        }
    }

    private static void DrawCrispText(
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
        if (string.IsNullOrEmpty(text) || w < 6f) return;
        if (BookmarkGdiPlus.GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        IntPtr font = IntPtr.Zero;
        IntPtr genericTypo = IntPtr.Zero;
        IntPtr fmt = IntPtr.Zero;
        IntPtr brush = IntPtr.Zero;

        try
        {
            if (BookmarkGdiPlus.GdipCreateFont(family, fontSizePx, bold ? 1 : 0, 2 /* UnitPixel */, out font) != 0 || font == IntPtr.Zero)
                return;

            if (GdipStringFormatGetGenericTypographic(out genericTypo) != 0 || genericTypo == IntPtr.Zero ||
                GdipCloneStringFormat(genericTypo, out fmt) != 0 || fmt == IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateStringFormat(0, 0x0804, out fmt) != 0 || fmt == IntPtr.Zero)
                    return;
            }

            _ = GdipGetStringFormatFlags(fmt, out int baseFlags);
            if (singleLine)
            {
                BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, baseFlags | 0x1000 /* NoWrap */);
                BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 1 /* Center */);
            }
            else
            {
                BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, baseFlags & ~0x1000);
                BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 0 /* Near */);
            }

            BookmarkGdiPlus.GdipSetStringFormatTrimming(fmt, 3 /* EllipsisCharacter */);
            BookmarkGdiPlus.GdipSetStringFormatAlign(fmt, centerAlign ? 1 : (rightAlign ? 2 : 0));

            if (BookmarkGdiPlus.GdipCreateSolidFill(argbColor, out brush) == 0 && brush != IntPtr.Zero)
            {
                GdipSetPixelOffsetMode(g, 0 /* Default：文字必须对齐整像素网格，禁用 -0.5px 偏移 */);
                BookmarkGdiPlus.GdipSetTextRenderingHint(g, 3 /* AntiAliasGridFit */);
                GdipSetTextContrast(g, 0);
                var rect = new BookmarkGdiPlus.RectF
                {
                    X = MathF.Round(x),
                    Y = MathF.Round(y),
                    Width = MathF.Round(w),
                    Height = MathF.Round(h)
                };
                BookmarkGdiPlus.GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
                GdipSetPixelOffsetMode(g, 2 /* 恢复 HighQuality */);
            }
        }
        finally
        {
            if (brush != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteBrush(brush);
            if (fmt != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteStringFormat(fmt);
            if (genericTypo != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteStringFormat(genericTypo);
            if (font != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteFont(font);
            BookmarkGdiPlus.GdipDeleteFontFamily(family);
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
        _cards.Clear();
        ReleaseDib();
        if (_hwnd != IntPtr.Zero)
        {
            s_hwndMap.Remove(_hwnd);
            if (NativeMethods.IsWindow(_hwnd))
            {
                NativeMethods.DestroyWindow(_hwnd);
            }
            _hwnd = IntPtr.Zero;
        }
        _isWindowVisible = false;
    }
}
