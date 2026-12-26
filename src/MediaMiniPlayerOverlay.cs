using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

/// <summary>
/// 灵动岛风 · 纯 GDI+ 32bpp 预乘 ARGB 迷你音乐控件（Win10 / Win11 通用）。
/// - 零 WinUI 3 外框黑角，100% 统一圆角、柔和羽化投影与专辑封面动态氛围光晕；
/// - 挂载 WS_EX_NOACTIVATE + WM_MOUSEACTIVATE=MA_NOACTIVATE，点击与滚轮调音全程零焦点抢占；
/// - 支持 140ms Ease-Out 淡入淡出 + 4px 位移动画与 WM_MOUSEWHEEL 单应用音量 HUD。
/// </summary>
internal sealed class MediaMiniPlayerOverlay : IDisposable
{
    private const string OverlayClassName = "EdgeStudio_MediaMiniPlayer_Wnd";
    private const int PixelFormat32bppPARGB = 0xE200B;
    private const int PixelFormat32bppARGB = 0x26200A;

    private const float CardDipW = 316f;
    private const float CardDipH = 84f;
    private const float PadLeftDip = 12f;
    private const float PadTopDip = 8f;
    private const float PadRightDip = 12f;
    private const float PadBottomDip = 16f;
    private const float CanvasDipW = PadLeftDip + CardDipW + PadRightDip; // 340
    private const float CanvasDipH = PadTopDip + CardDipH + PadBottomDip; // 108

    private const int BtnNone = 0;
    private const int BtnPrev = 1;
    private const int BtnPlayPause = 2;
    private const int BtnNext = 3;
    private const int BtnLyric = 4;

    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_wndProcDelegate;
    private static readonly Dictionary<IntPtr, MediaMiniPlayerOverlay> s_hwndMap = [];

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
    private struct RectI
    {
        public int Left, Top, Right, Bottom;
        public bool Contains(int x, int y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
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
    private static extern int GdipAddPathEllipse(IntPtr path, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreatePathGradientFromPath(IntPtr path, out IntPtr polyGradient);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetPathGradientCenterColor(IntPtr brush, uint color);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetPathGradientSurroundColorsWithCount(IntPtr brush, uint[] colors, ref int count);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetPathGradientCenterPoint(IntPtr brush, ref BookmarkGdiPlus.PointF point);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetPixelOffsetMode(IntPtr graphics, int pixelOffsetMode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetTextContrast(IntPtr graphics, uint contrast);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateTexture(IntPtr image, int wrapMode, out IntPtr texture);

    [DllImport("gdiplus.dll")]
    private static extern int GdipTranslateTextureTransform(IntPtr brush, float dx, float dy, int order);

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _animTimer;

    private IntPtr _hwnd;
    private bool _isShown;
    private bool _disposed;
    private bool _isDarkTheme;
    private (byte R, byte G, byte B) _themeAccent = (37, 99, 235);

    private MediaTrackSnapshot? _snapshot;
    private string _lyricText = "";
    private double _progressRatio;
    private string _fallbackExePath = "";
    private bool _desktopLyricsEnabled;
    private bool _desktopLyricsLocked = true;
    private string _currentSessionKey = "";

    private int _hoveredBtn = BtnNone;
    private int _pressedBtn = BtnNone;
    private bool _trackingLeave;
    // 4 个按钮（索引 1..4）80ms 平滑悬停/按压插值进度
    private readonly float[] _btnHoverProgress = new float[5];
    private float _playPressProgress;
    private long _lastBtnAnimTick;
    private const float BtnAnimDurationMs = 80f;

    private RectI _prevBtnRect;
    private RectI _playBtnRect;
    private RectI _nextBtnRect;
    private RectI _lyricBtnRect;

    private double _scale = 1.0;
    private int _baseWinX;
    private int _baseWinY;
    private int _winW;
    private int _winH;
    private DockEdge _lastEdge = DockEdge.Top;
    private NativeMethods.RECT _cardScreenRect;
    private NativeMethods.RECT _bridgeRect;

    private long _volumeHudUntilTick;
    private int _volumeHudPercent;
    private bool _volumeHudMuted;

    private bool _isAnimating;
    private bool _animClosing;
    private long _animStartTick;
    private byte _currentAlpha;
    private byte _animStartAlpha;
    private byte _animTargetAlpha;
    private float _currentOffsetPx;
    private float _animStartOffsetPx;
    private float _animTargetOffsetPx;
    private const int AnimDurationMs = 140;

    private IntPtr _memDc;
    private IntPtr _hDib;
    private IntPtr _oldBmp;
    private int _dibW;
    private int _dibH;

    public bool IsVisible => _isShown && !_animClosing;

    public event Action<string>? PreviousClicked;
    public event Action<string>? PlayPauseClicked;
    public event Action<string>? NextClicked;
    public event Action? ToggleDesktopLyricsClicked;
    public event Action? ToggleDesktopLyricsLockClicked;
    public event Action<int, int>? OpenDesktopLyricMenuRequested;
    public event Action<float>? VolumeWheelScrolled;

    public MediaMiniPlayerOverlay(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        EnsureClassRegistered();

        _animTimer = _dispatcher.CreateTimer();
        _animTimer.Interval = TimeSpan.FromMilliseconds(16);
        _animTimer.Tick += (_, _) => OnAnimTick();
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
                SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)(_hoveredBtn != BtnNone ? NativeMethods.IDC_HAND : NativeMethods.IDC_ARROW)));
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

                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                int hit = HitTestButton(lx, ly);
                if (hit != _hoveredBtn)
                {
                    _hoveredBtn = hit;
                    KickButtonAnimOrRender();
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_MOUSELEAVE:
                _trackingLeave = false;
                if (_hoveredBtn != BtnNone || _pressedBtn != BtnNone)
                {
                    _hoveredBtn = BtnNone;
                    _pressedBtn = BtnNone;
                    KickButtonAnimOrRender();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONDOWN:
            {
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                _pressedBtn = HitTestButton(lx, ly);
                if (_pressedBtn != BtnNone) KickButtonAnimOrRender();
                return IntPtr.Zero;
            }

            case NativeMethods.WM_LBUTTONUP:
            {
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                int hit = HitTestButton(lx, ly);
                int pressed = _pressedBtn;
                _pressedBtn = BtnNone;
                KickButtonAnimOrRender();

                if (hit != BtnNone && hit == pressed)
                {
                    DispatchButtonClick(hit);
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_RBUTTONUP:
            case NativeMethods.WM_MBUTTONUP:
            {
                int lx = (short)(lParam.ToInt64() & 0xFFFF);
                int ly = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                if (HitTestButton(lx, ly) == BtnLyric)
                {
                    if (OpenDesktopLyricMenuRequested != null)
                    {
                        NativeMethods.GetCursorPos(out var pt);
                        OpenDesktopLyricMenuRequested.Invoke(pt.X, pt.Y);
                    }
                    else
                    {
                        ToggleDesktopLyricsLockClicked?.Invoke();
                    }
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_MOUSEWHEEL:
            {
                short wheelDelta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                if (wheelDelta != 0)
                {
                    VolumeWheelScrolled?.Invoke(wheelDelta > 0 ? 0.04f : -0.04f);
                }
                return IntPtr.Zero;
            }
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private int HitTestButton(int x, int y)
    {
        if (_playBtnRect.Contains(x, y)) return BtnPlayPause;
        if (_prevBtnRect.Contains(x, y)) return BtnPrev;
        if (_nextBtnRect.Contains(x, y)) return BtnNext;
        if (_lyricBtnRect.Contains(x, y)) return BtnLyric;
        return BtnNone;
    }

    private void DispatchButtonClick(int btn)
    {
        switch (btn)
        {
            case BtnPrev:
                PreviousClicked?.Invoke(_currentSessionKey);
                break;
            case BtnPlayPause:
                PlayPauseClicked?.Invoke(_currentSessionKey);
                break;
            case BtnNext:
                NextClicked?.Invoke(_currentSessionKey);
                break;
            case BtnLyric:
                ToggleDesktopLyricsClicked?.Invoke();
                break;
        }
    }

    public void ApplyTheme(PersonalizationSettings personalization)
    {
        if (_disposed) return;
        _isDarkTheme = ThemeManager.ResolveIsDark(personalization);
        _themeAccent = ThemeManager.ResolveAccentRgb(personalization);
        if (_isShown)
        {
            RenderAndPresent();
        }
    }

    public void UpdateState(
        MediaTrackSnapshot? snapshot,
        string lyricText,
        double progressRatio,
        string fallbackExePath,
        bool desktopLyricsEnabled,
        bool desktopLyricsLocked)
    {
        if (_disposed) return;

        _snapshot = snapshot;
        _currentSessionKey = snapshot?.SessionKey ?? "";
        _lyricText = (lyricText ?? "").Trim();
        _progressRatio = Math.Clamp(progressRatio, 0.0, 1.0);
        _fallbackExePath = fallbackExePath ?? "";
        _desktopLyricsEnabled = desktopLyricsEnabled;
        _desktopLyricsLocked = desktopLyricsLocked;

        if (_isShown)
        {
            RenderAndPresent();
        }
    }

    public void InvalidateRenderCache()
    {
        if (_disposed || !_isShown) return;
        RenderAndPresent();
    }

    public void ShowVolumeHud(int percent, bool isMuted)
    {
        if (_disposed) return;
        _volumeHudPercent = Math.Clamp(percent, 0, 100);
        _volumeHudMuted = isMuted;
        _volumeHudUntilTick = Environment.TickCount64 + 900;
        if (_isShown)
        {
            RenderAndPresent();
            ScheduleAnimTimer();
        }
    }

    internal void ShowForAnchor(BookmarkHoverSnapshot hover)
    {
        if (_disposed || App.Current.IsExiting) return;

        EnsureWindowCreated();
        if (_hwnd == IntPtr.Zero) return;

        IntPtr targetMon = hover.MonitorHandle != IntPtr.Zero
            ? hover.MonitorHandle
            : NativeMethods.MonitorFromPoint(
                new NativeMethods.POINT
                {
                    X = (hover.AnchorRect.Left + hover.AnchorRect.Right) / 2,
                    Y = (hover.AnchorRect.Top + hover.AnchorRect.Bottom) / 2
                },
                NativeMethods.MONITOR_DEFAULTTONEAREST);

        uint dpi = NativeMethods.GetMonitorDpi(targetMon);
        _scale = dpi > 0 ? dpi / 96.0 : 1.0;

        int padL = (int)Math.Round(PadLeftDip * _scale);
        int padT = (int)Math.Round(PadTopDip * _scale);
        int cardW = (int)Math.Round(CardDipW * _scale);
        int cardH = (int)Math.Round(CardDipH * _scale);
        _winW = (int)Math.Round(CanvasDipW * _scale);
        _winH = (int)Math.Round(CanvasDipH * _scale);
        int gap = (int)Math.Round(8 * _scale);
        int margin = (int)Math.Round(6 * _scale);

        var areaInfo = NativeMethods.GetMonitorAreas(targetMon) ??
                       NativeMethods.GetWorkAreaFromPoint(new NativeMethods.POINT { X = hover.AnchorRect.Left, Y = hover.AnchorRect.Top });

        var dockRect = hover.DockRect;
        var slotRect = hover.AnchorRect;
        _lastEdge = hover.Edge;

        int dockCx = (dockRect.Left + dockRect.Right) / 2;
        int slotCy = (slotRect.Top + slotRect.Bottom) / 2;

        int cardX = hover.Edge switch
        {
            DockEdge.Left => slotRect.Right + gap,
            DockEdge.Right => slotRect.Left - cardW - gap,
            _ => dockCx - cardW / 2
        };

        int cardY = hover.Edge switch
        {
            DockEdge.Top => dockRect.Bottom + gap,
            DockEdge.Bottom => dockRect.Top - cardH - gap,
            _ => slotCy - cardH / 2
        };

        if (areaInfo is { } info)
        {
            var work = info.WorkArea;
            cardX = Math.Clamp(cardX, work.Left + margin, Math.Max(work.Left + margin, work.Right - cardW - margin));
            cardY = Math.Clamp(cardY, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - cardH - margin));
        }

        _baseWinX = cardX - padL;
        _baseWinY = cardY - padT;

        _cardScreenRect = new NativeMethods.RECT
        {
            Left = cardX,
            Top = cardY,
            Right = cardX + cardW,
            Bottom = cardY + cardH
        };

        _bridgeRect = hover.Edge switch
        {
            DockEdge.Top => new NativeMethods.RECT
            {
                Left = Math.Min(dockRect.Left, cardX),
                Top = dockRect.Bottom - 2,
                Right = Math.Max(dockRect.Right, cardX + cardW),
                Bottom = cardY + 2
            },
            DockEdge.Bottom => new NativeMethods.RECT
            {
                Left = Math.Min(dockRect.Left, cardX),
                Top = cardY + cardH - 2,
                Right = Math.Max(dockRect.Right, cardX + cardW),
                Bottom = dockRect.Top + 2
            },
            DockEdge.Left => new NativeMethods.RECT
            {
                Left = slotRect.Right - 2,
                Top = Math.Min(slotRect.Top, cardY),
                Right = cardX + 2,
                Bottom = Math.Max(slotRect.Bottom, cardY + cardH)
            },
            DockEdge.Right => new NativeMethods.RECT
            {
                Left = cardX + cardW - 2,
                Top = Math.Min(slotRect.Top, cardY),
                Right = slotRect.Left + 2,
                Bottom = Math.Max(slotRect.Bottom, cardY + cardH)
            },
            _ => _cardScreenRect
        };

        bool needRevealAnim = !_isShown || _animClosing;
        if (needRevealAnim)
        {
            _animClosing = false;
            if (InteractionMotionHelper.AnimationsEnabled)
            {
                _isAnimating = true;
                _animStartTick = Environment.TickCount64;
                _animStartAlpha = _isShown ? _currentAlpha : (byte)0;
                _animTargetAlpha = 255;
                _animStartOffsetPx = _isShown ? _currentOffsetPx : (float)(4.0 * _scale);
                _animTargetOffsetPx = 0f;
                _currentAlpha = _animStartAlpha;
                _currentOffsetPx = _animStartOffsetPx;
            }
            else
            {
                _isAnimating = false;
                _currentAlpha = 255;
                _currentOffsetPx = 0f;
            }
        }

        RenderAndPresent();

        if (!_isShown)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
            _isShown = true;
        }

        ScheduleAnimTimer();
    }

    internal bool IsCursorInsideSelfOrBridge(NativeMethods.POINT pt) =>
        _isShown && !_animClosing && (_cardScreenRect.Contains(pt, inflate: 4) || _bridgeRect.Contains(pt, inflate: 2));

    public void HideFlyoutAnimated()
    {
        if (!_isShown || _animClosing) return;
        if (!InteractionMotionHelper.AnimationsEnabled)
        {
            HideImmediate();
            return;
        }
        _animClosing = true;
        _isAnimating = true;
        _animStartTick = Environment.TickCount64;
        _animStartAlpha = _currentAlpha;
        _animTargetAlpha = 0;
        _animStartOffsetPx = _currentOffsetPx;
        _animTargetOffsetPx = (float)(4.0 * _scale);
        ScheduleAnimTimer();
    }

    public void HideImmediate()
    {
        _animTimer.Stop();
        _isAnimating = false;
        _animClosing = false;
        _currentAlpha = 0;
        _currentOffsetPx = 0f;
        _hoveredBtn = BtnNone;
        _pressedBtn = BtnNone;
        Array.Clear(_btnHoverProgress, 0, _btnHoverProgress.Length);
        _playPressProgress = 0f;
        _lastBtnAnimTick = 0;
        _volumeHudUntilTick = 0;

        if (_hwnd != IntPtr.Zero && _isShown)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            _isShown = false;
        }
    }

    private void KickButtonAnimOrRender()
    {
        if (!InteractionMotionHelper.AnimationsEnabled)
        {
            for (int i = 1; i <= 4; i++)
                _btnHoverProgress[i] = (_hoveredBtn == i || _pressedBtn == i) ? 1f : 0f;
            _playPressProgress = _pressedBtn == BtnPlayPause ? 1f : 0f;
            _lastBtnAnimTick = 0;
            RenderAndPresent();
            return;
        }

        _lastBtnAnimTick = Environment.TickCount64;
        RenderAndPresent();
        ScheduleAnimTimer();
    }

    private bool HasActiveButtonAnim()
    {
        for (int i = 1; i <= 4; i++)
        {
            float target = (_hoveredBtn == i || _pressedBtn == i) ? 1f : 0f;
            if (MathF.Abs(_btnHoverProgress[i] - target) > 0.005f)
                return true;
        }
        float playTarget = _pressedBtn == BtnPlayPause ? 1f : 0f;
        return MathF.Abs(_playPressProgress - playTarget) > 0.005f;
    }

    private bool StepButtonAnimations(long now)
    {
        float dtMs = _lastBtnAnimTick > 0 ? Math.Clamp(now - _lastBtnAnimTick, 1L, 50L) : 16f;
        _lastBtnAnimTick = now;
        float step = Math.Clamp(dtMs / BtnAnimDurationMs, 0.05f, 1f);
        bool changed = false;

        for (int i = 1; i <= 4; i++)
        {
            float target = (_hoveredBtn == i || _pressedBtn == i) ? 1f : 0f;
            float cur = _btnHoverProgress[i];
            float diff = target - cur;
            if (MathF.Abs(diff) <= 0.005f)
            {
                if (cur != target)
                {
                    _btnHoverProgress[i] = target;
                    changed = true;
                }
            }
            else
            {
                _btnHoverProgress[i] = Math.Clamp(cur + MathF.Sign(diff) * MathF.Min(MathF.Abs(diff), step), 0f, 1f);
                changed = true;
            }
        }

        float playTarget = _pressedBtn == BtnPlayPause ? 1f : 0f;
        float playDiff = playTarget - _playPressProgress;
        if (MathF.Abs(playDiff) <= 0.005f)
        {
            if (_playPressProgress != playTarget)
            {
                _playPressProgress = playTarget;
                changed = true;
            }
        }
        else
        {
            _playPressProgress = Math.Clamp(_playPressProgress + MathF.Sign(playDiff) * MathF.Min(MathF.Abs(playDiff), step * 1.25f), 0f, 1f);
            changed = true;
        }

        return changed;
    }

    private void ScheduleAnimTimer()
    {
        if (_disposed) return;

        bool needHighFreq = _isAnimating || HasActiveButtonAnim();
        if (needHighFreq)
        {
            var fast = TimeSpan.FromMilliseconds(16);
            if (_animTimer.Interval != fast)
                _animTimer.Interval = fast;
            if (!_animTimer.IsRunning)
                _animTimer.Start();
            return;
        }

        if (_volumeHudUntilTick > 0)
        {
            long remainMs = Math.Clamp(_volumeHudUntilTick - Environment.TickCount64 + 10, 24, 5000);
            var oneshotWait = TimeSpan.FromMilliseconds(remainMs);
            if (_animTimer.Interval != oneshotWait)
                _animTimer.Interval = oneshotWait;
            if (!_animTimer.IsRunning)
                _animTimer.Start();
            return;
        }

        if (_animTimer.IsRunning)
            _animTimer.Stop();
    }

    private void OnAnimTick()
    {
        if (_disposed)
        {
            _animTimer.Stop();
            return;
        }

        long now = Environment.TickCount64;
        bool needRedrawSurface = false;

        if (_volumeHudUntilTick > 0 && now >= _volumeHudUntilTick)
        {
            _volumeHudUntilTick = 0;
            needRedrawSurface = true;
        }

        if (HasActiveButtonAnim() && StepButtonAnimations(now))
        {
            needRedrawSurface = true;
        }

        if (_isAnimating)
        {
            double rawT = Math.Clamp((now - _animStartTick) / (double)AnimDurationMs, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - rawT, 3.0);

            _currentAlpha = (byte)Math.Clamp(Math.Round(_animStartAlpha + (_animTargetAlpha - _animStartAlpha) * ease), 0, 255);
            _currentOffsetPx = (float)(_animStartOffsetPx + (_animTargetOffsetPx - _animStartOffsetPx) * ease);

            if (needRedrawSurface && _isShown)
            {
                RenderAndPresent();
                needRedrawSurface = false;
            }
            else
            {
                PresentCurrentDib();
            }

            if (rawT >= 1.0)
            {
                _isAnimating = false;
                if (_animClosing)
                {
                    HideImmediate();
                    return;
                }
            }
        }

        if (needRedrawSurface && _isShown)
        {
            RenderAndPresent();
        }

        ScheduleAnimTimer();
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
            "EdgeStudioMediaMiniPlayer",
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

    private IntPtr _dibBits;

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
        if (_hwnd == IntPtr.Zero || _winW <= 0 || _winH <= 0) return;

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

            DrawCard(g);
        }
        finally
        {
            if (g != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(g);
            if (gdipBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
        }

        PresentCurrentDib();
    }

    private void PresentCurrentDib()
    {
        if (_hwnd == IntPtr.Zero || _memDc == IntPtr.Zero) return;
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            int dx = 0, dy = 0;
            int off = (int)Math.Round(_currentOffsetPx);
            switch (_lastEdge)
            {
                case DockEdge.Top: dy = -off; break;
                case DockEdge.Bottom: dy = off; break;
                case DockEdge.Left: dx = -off; break;
                case DockEdge.Right: dx = off; break;
            }

            var dstPt = new NativeMethods.POINT { X = _baseWinX + dx, Y = _baseWinY + dy };
            var size = new NativeMethods.SIZE { cx = _winW, cy = _winH };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = _currentAlpha,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, NativeMethods.ULW_ALPHA);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void DrawCard(IntPtr g)
    {
        float s = (float)_scale;
        float cx = PadLeftDip * s;
        float cy = PadTopDip * s;
        float cw = CardDipW * s;
        float ch = CardDipH * s;
        float radius = 16f * s;

        // 1. 柔和羽化阴影（向下偏移 4px，4 层低透明度扩展）
        for (int i = 4; i >= 1; i--)
        {
            float spread = i * 2.2f * s;
            byte alpha = (byte)(_isDarkTheme ? (28 - i * 5) : (18 - i * 3));
            IntPtr shPath = CreateRoundedRectPath(cx - spread * 0.6f, cy + 4f * s - spread * 0.4f, cw + spread * 1.2f, ch + spread * 1.1f, radius + spread * 0.5f);
            if (shPath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(alpha, 8, 12, 18), out IntPtr shBrush) == 0 && shBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, shBrush, shPath);
                    BookmarkGdiPlus.GdipDeleteBrush(shBrush);
                }
                BookmarkGdiPlus.GdipDeletePath(shPath);
            }
        }

        // 2. 卡片玻璃态底色
        IntPtr cardPath = CreateRoundedRectPath(cx, cy, cw, ch, radius);
        if (cardPath == IntPtr.Zero) return;

        try
        {
            uint cardBg = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(224, 22, 25, 29)
                : BookmarkGdiPlus.ToArgb(230, 242, 245, 249);
            if (BookmarkGdiPlus.GdipCreateSolidFill(cardBg, out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }

            // 3. 专辑封面动态氛围径向光晕（裁切于卡片内部）
            var (domR, domG, domB) = ResolveAccentColor();
            BookmarkGdiPlus.GdipSetClipPath(g, cardPath, 0);
            DrawAmbientGlow(g, cx, cy, cw, ch, domR, domG, domB, s);
            BookmarkGdiPlus.GdipResetClip(g);

            // 4. 浅色外圈微描边 + 内高光描边
            if (!_isDarkTheme)
            {
                IntPtr outerRim = CreateRoundedRectPath(cx - 0.5f, cy - 0.5f, cw + 1f, ch + 1f, radius + 0.5f);
                if (outerRim != IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(20, 15, 23, 42), 1f, 2, out IntPtr op) == 0 && op != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipDrawPath(g, op, outerRim);
                        BookmarkGdiPlus.GdipDeletePen(op);
                    }
                    BookmarkGdiPlus.GdipDeletePath(outerRim);
                }
            }

            uint innerHighlight = _isDarkTheme
                ? BookmarkGdiPlus.ToArgb(36, 255, 255, 255)
                : BookmarkGdiPlus.ToArgb(199, 255, 255, 255);
            IntPtr innerRim = CreateRoundedRectPath(cx + 0.5f, cy + 0.5f, cw - 1f, ch - 1f, radius - 0.5f);
            if (innerRim != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreatePen1(innerHighlight, 1f, 2, out IntPtr ip) == 0 && ip != IntPtr.Zero)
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

        // 5. 左侧专辑封面 (52x52, 圆角 10px)
        float covSize = 52f * s;
        float covX = cx + 14f * s;
        float covY = cy + (ch - covSize) * 0.5f;
        DrawAlbumArtwork(g, covX, covY, covSize, 10f * s);

        // 6. 右侧控制按钮区（从右向左固定坐标）
        float lyricW = 26f * s;
        float lyricH = 22f * s;
        float lyricX = cx + cw - 12f * s - lyricW;
        float lyricY = cy + (ch - lyricH) * 0.5f;

        float smallBtn = 28f * s;
        float mainBtn = 34f * s;
        float btnGap = 4f * s;

        float nextX = lyricX - btnGap - smallBtn;
        float playX = nextX - btnGap - mainBtn;
        float prevX = playX - btnGap - smallBtn;

        float smallY = cy + (ch - smallBtn) * 0.5f;
        float playY = cy + (ch - mainBtn) * 0.5f;

        _prevBtnRect = ToRectI(prevX, smallY, smallBtn, smallBtn);
        _playBtnRect = ToRectI(playX, playY, mainBtn, mainBtn);
        _nextBtnRect = ToRectI(nextX, smallY, smallBtn, smallBtn);
        _lyricBtnRect = ToRectI(lyricX, lyricY, lyricW, lyricH);

        var (accentR, accentG, accentB) = ResolveAccentColor();
        DrawButtons(g, prevX, smallY, smallBtn, playX, playY, mainBtn, nextX, smallY, lyricX, lyricY, lyricW, lyricH, accentR, accentG, accentB, s);

        // 7. 中间曲目信息区
        float infoX = covX + covSize + 11f * s;
        float infoW = Math.Max(40f, prevX - infoX - 8f * s);
        DrawTrackInfo(g, infoX, cy, infoW, ch, accentR, accentG, accentB, s);
    }

    private (byte R, byte G, byte B) ResolveAccentColor()
    {
        if (_snapshot is { HasDominantColor: true })
            return (_snapshot.DominantR, _snapshot.DominantG, _snapshot.DominantB);
        if (_themeAccent.R + _themeAccent.G + _themeAccent.B > 30)
            return _themeAccent;
        return _isDarkTheme ? ((byte)59, (byte)130, (byte)246) : ((byte)37, (byte)99, (byte)235);
    }

    private void DrawAmbientGlow(IntPtr g, float cx, float cy, float cw, float ch, byte r, byte gCol, byte b, float s)
    {
        float glowW = cw * 0.72f;
        float glowH = ch * 1.45f;
        float gx = cx - 28f * s;
        float gy = cy - 28f * s;

        if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr ellipsePath) != 0 || ellipsePath == IntPtr.Zero)
            return;

        try
        {
            GdipAddPathEllipse(ellipsePath, gx, gy, glowW, glowH);
            if (GdipCreatePathGradientFromPath(ellipsePath, out IntPtr gradBrush) == 0 && gradBrush != IntPtr.Zero)
            {
                try
                {
                    byte centerAlpha = _isDarkTheme ? (byte)46 : (byte)31; // ~18% / ~12%
                    uint centerCol = BookmarkGdiPlus.ToArgb(centerAlpha, r, gCol, b);
                    uint surroundCol = BookmarkGdiPlus.ToArgb(0, r, gCol, b);
                    int count = 1;
                    var centerPt = new BookmarkGdiPlus.PointF { X = gx + glowW * 0.38f, Y = gy + glowH * 0.42f };

                    GdipSetPathGradientCenterColor(gradBrush, centerCol);
                    GdipSetPathGradientSurroundColorsWithCount(gradBrush, [surroundCol], ref count);
                    GdipSetPathGradientCenterPoint(gradBrush, ref centerPt);

                    BookmarkGdiPlus.GdipFillPath(g, gradBrush, ellipsePath);
                }
                finally
                {
                    BookmarkGdiPlus.GdipDeleteBrush(gradBrush);
                }
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(ellipsePath);
        }
    }

    private void DrawAlbumArtwork(IntPtr g, float x, float y, float size, float radius)
    {
        int covX = (int)MathF.Round(x);
        int covY = (int)MathF.Round(y);
        int covSize = Math.Max(1, (int)MathF.Round(size));

        IntPtr covPath = CreateRoundedRectPath(covX, covY, covSize, covSize, radius);
        if (covPath == IntPtr.Zero) return;

        try
        {
            uint fallbackBg = _isDarkTheme ? BookmarkGdiPlus.ToArgb(32, 255, 255, 255) : BookmarkGdiPlus.ToArgb(20, 15, 23, 42);
            if (BookmarkGdiPlus.GdipCreateSolidFill(fallbackBg, out IntPtr fbBrush) == 0 && fbBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, fbBrush, covPath);
                BookmarkGdiPlus.GdipDeleteBrush(fbBrush);
            }

            if (_snapshot is { CoverBgra: { Length: > 0 } bgra, CoverWidth: > 0, CoverHeight: > 0 })
            {
                DrawRoundedCoverWithTextureBrush(g, covPath, bgra, _snapshot.CoverWidth, _snapshot.CoverHeight, covX, covY, covSize);
            }
            else
            {
                var visual = !string.IsNullOrWhiteSpace(_fallbackExePath)
                    ? AppIconColorExtractor.GetVisual(IntPtr.Zero, 0, null, _fallbackExePath)
                    : null;
                if (visual != null)
                {
                    int iconSz = (int)Math.Round(covSize * 0.56f);
                    int ix = covX + (covSize - iconSz) / 2;
                    int iy = covY + (covSize - iconSz) / 2;
                    BookmarkGdiPlus.DrawIconPixels(g, visual, ix, iy, iconSz, iconSz, 1f);
                }
                else
                {
                    uint noteCol = _isDarkTheme ? BookmarkGdiPlus.ToArgb(180, 244, 246, 248) : BookmarkGdiPlus.ToArgb(160, 24, 28, 34);
                    DrawCrispSingleLineText(g, "♫", covX, covY, covSize, covSize, covSize * 0.42f, noteCol, centerAlign: true, bold: true);
                }
            }

            uint covRim = _isDarkTheme ? BookmarkGdiPlus.ToArgb(42, 255, 255, 255) : BookmarkGdiPlus.ToArgb(26, 15, 23, 42);
            IntPtr rimPath = CreateRoundedRectPath(covX + 0.5f, covY + 0.5f, covSize - 1f, covSize - 1f, MathF.Max(1f, radius - 0.5f));
            if (rimPath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreatePen1(covRim, 1f, 2, out IntPtr rimPen) == 0 && rimPen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, rimPen, rimPath);
                    BookmarkGdiPlus.GdipDeletePen(rimPen);
                }
                BookmarkGdiPlus.GdipDeletePath(rimPath);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(covPath);
        }
    }

    private void DrawTrackInfo(IntPtr g, float x, float cy, float w, float ch, byte accentR, byte accentG, byte accentB, float s)
    {
        string title = _snapshot != null && !string.IsNullOrWhiteSpace(_snapshot.Title)
            ? _snapshot.Title
            : LocalizationService.Tr("暂无活跃媒体", "No Active Media");
        string artist = _snapshot?.Artist ?? "";

        uint primaryText = _isDarkTheme ? BookmarkGdiPlus.ToArgb(255, 244, 246, 248) : BookmarkGdiPlus.ToArgb(255, 24, 28, 34);
        uint secondaryText = _isDarkTheme ? BookmarkGdiPlus.ToArgb(166, 244, 246, 248) : BookmarkGdiPlus.ToArgb(158, 24, 28, 34);

        DrawCrispSingleLineText(g, title, x, cy + 13.5f * s, w, 20f * s, 14f * s, primaryText, centerAlign: false, bold: true);
        if (!string.IsNullOrWhiteSpace(artist))
        {
            DrawCrispSingleLineText(g, artist, x, cy + 35.5f * s, w, 17f * s, 12f * s, secondaryText, centerAlign: false, bold: false);
        }

        // 第 3 行：音量 HUD > 实时歌词 > 3px 细圆角进度条
        float row3Y = cy + 56.5f * s;
        if (_volumeHudUntilTick > Environment.TickCount64)
        {
            DrawVolumeHud(g, x, row3Y, w, accentR, accentG, accentB, s);
            return;
        }

        if (_snapshot is { IsPlaying: true } && !string.IsNullOrWhiteSpace(_lyricText))
        {
            uint lyricColor = _isDarkTheme ? BookmarkGdiPlus.ToArgb(224, 244, 246, 248) : BookmarkGdiPlus.ToArgb(218, 24, 28, 34);
            DrawCrispSingleLineText(g, _lyricText, x, row3Y, w, 17f * s, 11.5f * s, lyricColor, centerAlign: false, bold: false);
            return;
        }

        // 3px 细圆角进度条
        float barH = 3.2f * s;
        float barY = row3Y + 5.5f * s;
        uint trackBg = _isDarkTheme ? BookmarkGdiPlus.ToArgb(36, 255, 255, 255) : BookmarkGdiPlus.ToArgb(26, 15, 23, 42);
        uint trackFill = BookmarkGdiPlus.ToArgb(245, accentR, accentG, accentB);

        DrawProgressBar(g, x, barY, w, barH, _progressRatio, trackBg, trackFill);
    }

    private void DrawVolumeHud(IntPtr g, float x, float rowY, float w, byte accentR, byte accentG, byte accentB, float s)
    {
        uint fg = _isDarkTheme ? BookmarkGdiPlus.ToArgb(235, 244, 246, 248) : BookmarkGdiPlus.ToArgb(230, 24, 28, 34);
        // 左侧小喇叭矢量图标
        float spX = x;
        float spY = rowY + 2f * s;
        var speakerPts = new[]
        {
            new BookmarkGdiPlus.PointF { X = spX, Y = spY + 3f * s },
            new BookmarkGdiPlus.PointF { X = spX + 3f * s, Y = spY + 3f * s },
            new BookmarkGdiPlus.PointF { X = spX + 6.5f * s, Y = spY },
            new BookmarkGdiPlus.PointF { X = spX + 6.5f * s, Y = spY + 10f * s },
            new BookmarkGdiPlus.PointF { X = spX + 3f * s, Y = spY + 7f * s },
            new BookmarkGdiPlus.PointF { X = spX, Y = spY + 7f * s }
        };
        if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr spPath) == 0 && spPath != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipAddPathPolygon(spPath, speakerPts, speakerPts.Length);
            BookmarkGdiPlus.GdipClosePathFigure(spPath);
            if (BookmarkGdiPlus.GdipCreateSolidFill(fg, out IntPtr spBrush) == 0 && spBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, spBrush, spPath);
                BookmarkGdiPlus.GdipDeleteBrush(spBrush);
            }
            BookmarkGdiPlus.GdipDeletePath(spPath);
        }

        string pctText = _volumeHudMuted ? LocalizationService.Tr("静音", "Mute") : $"{_volumeHudPercent}%";
        float pctW = 34f * s;
        float barX = x + 12f * s;
        float barW = Math.Max(20f, w - 12f * s - pctW - 4f * s);
        float barH = 3.5f * s;
        float barY = rowY + 5.5f * s;

        uint trackBg = _isDarkTheme ? BookmarkGdiPlus.ToArgb(36, 255, 255, 255) : BookmarkGdiPlus.ToArgb(26, 15, 23, 42);
        uint trackFill = _volumeHudMuted ? BookmarkGdiPlus.ToArgb(140, 156, 163, 175) : BookmarkGdiPlus.ToArgb(255, accentR, accentG, accentB);
        DrawProgressBar(g, barX, barY, barW, barH, _volumeHudMuted ? 0.0 : _volumeHudPercent / 100.0, trackBg, trackFill);

        DrawCrispSingleLineText(g, pctText, x + w - pctW, rowY, pctW, 16f * s, 10.5f * s, fg, centerAlign: false, bold: true);
    }

    private static void DrawProgressBar(IntPtr g, float x, float y, float w, float h, double ratio, uint bgColor, uint fillColor)
    {
        float r = h * 0.5f;
        IntPtr bgPath = CreateRoundedRectPath(x, y, w, h, r);
        if (bgPath != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(bgColor, out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, bgPath);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }
            BookmarkGdiPlus.GdipDeletePath(bgPath);
        }

        float fillW = (float)(w * Math.Clamp(ratio, 0.0, 1.0));
        if (fillW >= h * 0.8f)
        {
            IntPtr fillPath = CreateRoundedRectPath(x, y, fillW, h, r);
            if (fillPath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(fillColor, out IntPtr fBrush) == 0 && fBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, fBrush, fillPath);
                    BookmarkGdiPlus.GdipDeleteBrush(fBrush);
                }
                BookmarkGdiPlus.GdipDeletePath(fillPath);
            }
        }
    }

    private void DrawButtons(
        IntPtr g,
        float prevX, float smallY, float smallSize,
        float playX, float playY, float mainSize,
        float nextX, float nextY,
        float lyricX, float lyricY, float lyricW, float lyricH,
        byte accentR, byte accentG, byte accentB,
        float s)
    {
        uint hoverCircle = _isDarkTheme ? BookmarkGdiPlus.ToArgb(31, 255, 255, 255) : BookmarkGdiPlus.ToArgb(20, 15, 23, 42);
        uint pressCircle = _isDarkTheme ? BookmarkGdiPlus.ToArgb(48, 255, 255, 255) : BookmarkGdiPlus.ToArgb(34, 15, 23, 42);
        uint iconNorm = _isDarkTheme ? BookmarkGdiPlus.ToArgb(220, 244, 246, 248) : BookmarkGdiPlus.ToArgb(215, 24, 28, 34);

        // 上一首
        DrawSmallCircleBtnBg(g, prevX, smallY, smallSize, BtnPrev, hoverCircle, pressCircle);
        DrawPrevGlyph(g, prevX + smallSize * 0.5f, smallY + smallSize * 0.5f, s, iconNorm);

        // 播放 / 暂停 主锚点圆按钮（带 80ms 悬停平滑提亮 + 按压 0.94 微缩反馈）
        float playHoverP = _btnHoverProgress[BtnPlayPause];
        float playPressP = _playPressProgress;
        float playScale = 1f - 0.06f * playPressP;
        float playCx = playX + mainSize * 0.5f;
        float playCy = playY + mainSize * 0.5f;
        float scaledMainSize = mainSize * playScale;
        float scaledPlayX = playCx - scaledMainSize * 0.5f;
        float scaledPlayY = playCy - scaledMainSize * 0.5f;

        uint mainBg;
        if (_isDarkTheme)
        {
            byte a = (byte)Math.Clamp(Math.Round(235 + 13 * playHoverP + 7 * playPressP), 235, 255);
            mainBg = BookmarkGdiPlus.ToArgb(a, 255, 255, 255);
        }
        else
        {
            byte r = (byte)Math.Clamp(Math.Round(30 + 8 * playHoverP + 10 * playPressP), 0, 255);
            byte gCh = (byte)Math.Clamp(Math.Round(36 + 10 * playHoverP + 10 * playPressP), 0, 255);
            byte b = (byte)Math.Clamp(Math.Round(43 + 13 * playHoverP + 10 * playPressP), 0, 255);
            mainBg = BookmarkGdiPlus.ToArgb(255, r, gCh, b);
        }
        uint mainIcon = _isDarkTheme ? BookmarkGdiPlus.ToArgb(255, 20, 23, 26) : BookmarkGdiPlus.ToArgb(255, 255, 255, 255);

        if (BookmarkGdiPlus.GdipCreateSolidFill(mainBg, out IntPtr mainBrush) == 0 && mainBrush != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipFillEllipse(g, mainBrush, scaledPlayX, scaledPlayY, scaledMainSize, scaledMainSize);
            BookmarkGdiPlus.GdipDeleteBrush(mainBrush);
        }

        if (_snapshot is { IsPlaying: true })
        {
            DrawPauseGlyph(g, playCx, playCy, s * playScale, mainIcon);
        }
        else
        {
            DrawPlayGlyph(g, playCx, playCy, s * playScale, mainIcon);
        }

        // 下一首
        DrawSmallCircleBtnBg(g, nextX, nextY, smallSize, BtnNext, hoverCircle, pressCircle);
        DrawNextGlyph(g, nextX + smallSize * 0.5f, nextY + smallSize * 0.5f, s, iconNorm);

        // 「词 / LRC」微徽章（左键开关桌面歌词，右键/中键直呼双语/偏移/锁定菜单）
        string lyricBadgeLabel = LocalizationService.Tr("词", "LRC");
        float lyricBadgeFont = LocalizationService.IsEnglish ? 8.8f * s : 11f * s;
        float lyricHoverP = _btnHoverProgress[BtnLyric];
        IntPtr lyrPath = CreateRoundedRectPath(lyricX, lyricY, lyricW, lyricH, 6f * s);
        if (lyrPath != IntPtr.Zero)
        {
            if (_desktopLyricsEnabled)
            {
                byte lyrA = (byte)Math.Clamp(Math.Round(235 + 20 * lyricHoverP), 235, 255);
                uint fill = BookmarkGdiPlus.ToArgb(lyrA, accentR, accentG, accentB);
                if (BookmarkGdiPlus.GdipCreateSolidFill(fill, out IntPtr lBrush) == 0 && lBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, lBrush, lyrPath);
                    BookmarkGdiPlus.GdipDeleteBrush(lBrush);
                }
                var (tr, tg, tb) = AppIconColorExtractor.ResolveReadableTextColor(accentR, accentG, accentB);
                DrawCrispSingleLineText(g, lyricBadgeLabel, lyricX, lyricY, lyricW, lyricH, lyricBadgeFont, BookmarkGdiPlus.ToArgb(255, tr, tg, tb), centerAlign: true, bold: true);
            }
            else
            {
                if (lyricHoverP > 0.01f)
                {
                    byte baseA = (byte)((hoverCircle >> 24) & 0xFF);
                    byte effA = (byte)Math.Clamp(Math.Round(baseA * lyricHoverP), 0, 255);
                    uint blendedHover = (uint)(effA << 24) | (hoverCircle & 0x00FFFFFF);
                    if (BookmarkGdiPlus.GdipCreateSolidFill(blendedHover, out IntPtr lHover) == 0 && lHover != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipFillPath(g, lHover, lyrPath);
                        BookmarkGdiPlus.GdipDeleteBrush(lHover);
                    }
                }
                uint rimCol = _isDarkTheme ? BookmarkGdiPlus.ToArgb(75, 255, 255, 255) : BookmarkGdiPlus.ToArgb(55, 15, 23, 42);
                if (BookmarkGdiPlus.GdipCreatePen1(rimCol, 1f, 2, out IntPtr lPen) == 0 && lPen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, lPen, lyrPath);
                    BookmarkGdiPlus.GdipDeletePen(lPen);
                }
                DrawCrispSingleLineText(g, lyricBadgeLabel, lyricX, lyricY, lyricW, lyricH, lyricBadgeFont, iconNorm, centerAlign: true, bold: true);
            }
            BookmarkGdiPlus.GdipDeletePath(lyrPath);
        }

        if (_desktopLyricsEnabled && !_desktopLyricsLocked)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(255, 16, 185, 129), out IntPtr dotBrush) == 0 && dotBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillEllipse(g, dotBrush, lyricX + lyricW - 4.5f * s, lyricY - 1.5f * s, 5f * s, 5f * s);
                BookmarkGdiPlus.GdipDeleteBrush(dotBrush);
            }
        }
    }

    private void DrawSmallCircleBtnBg(IntPtr g, float x, float y, float size, int btnId, uint hoverCol, uint pressCol)
    {
        float p = _btnHoverProgress[btnId];
        if (p <= 0.01f && _pressedBtn != btnId) return;

        uint baseCol = _pressedBtn == btnId ? pressCol : hoverCol;
        byte baseA = (byte)((baseCol >> 24) & 0xFF);
        byte effA = (byte)Math.Clamp(Math.Round(baseA * Math.Max(p, _pressedBtn == btnId ? 1f : 0f)), 0, 255);
        uint col = (uint)(effA << 24) | (baseCol & 0x00FFFFFF);

        if (BookmarkGdiPlus.GdipCreateSolidFill(col, out IntPtr brush) == 0 && brush != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipFillEllipse(g, brush, x, y, size, size);
            BookmarkGdiPlus.GdipDeleteBrush(brush);
        }
    }

    private static void DrawPrevGlyph(IntPtr g, float cx, float cy, float s, uint col)
    {
        if (BookmarkGdiPlus.GdipCreateSolidFill(col, out IntPtr brush) != 0 || brush == IntPtr.Zero) return;
        try
        {
            BookmarkGdiPlus.GdipFillRectangle(g, brush, cx - 5f * s, cy - 4.5f * s, 1.8f * s, 9f * s);
            var tri = new[]
            {
                new BookmarkGdiPlus.PointF { X = cx - 2.2f * s, Y = cy },
                new BookmarkGdiPlus.PointF { X = cx + 4.8f * s, Y = cy - 4.5f * s },
                new BookmarkGdiPlus.PointF { X = cx + 4.8f * s, Y = cy + 4.5f * s }
            };
            FillPolygon(g, brush, tri);
        }
        finally { BookmarkGdiPlus.GdipDeleteBrush(brush); }
    }

    private static void DrawNextGlyph(IntPtr g, float cx, float cy, float s, uint col)
    {
        if (BookmarkGdiPlus.GdipCreateSolidFill(col, out IntPtr brush) != 0 || brush == IntPtr.Zero) return;
        try
        {
            BookmarkGdiPlus.GdipFillRectangle(g, brush, cx + 3.2f * s, cy - 4.5f * s, 1.8f * s, 9f * s);
            var tri = new[]
            {
                new BookmarkGdiPlus.PointF { X = cx + 2.2f * s, Y = cy },
                new BookmarkGdiPlus.PointF { X = cx - 4.8f * s, Y = cy - 4.5f * s },
                new BookmarkGdiPlus.PointF { X = cx - 4.8f * s, Y = cy + 4.5f * s }
            };
            FillPolygon(g, brush, tri);
        }
        finally { BookmarkGdiPlus.GdipDeleteBrush(brush); }
    }

    private static void DrawPlayGlyph(IntPtr g, float cx, float cy, float s, uint col)
    {
        if (BookmarkGdiPlus.GdipCreateSolidFill(col, out IntPtr brush) != 0 || brush == IntPtr.Zero) return;
        try
        {
            var tri = new[]
            {
                new BookmarkGdiPlus.PointF { X = cx - 3.5f * s, Y = cy - 5.5f * s },
                new BookmarkGdiPlus.PointF { X = cx + 5.5f * s, Y = cy },
                new BookmarkGdiPlus.PointF { X = cx - 3.5f * s, Y = cy + 5.5f * s }
            };
            FillPolygon(g, brush, tri);
        }
        finally { BookmarkGdiPlus.GdipDeleteBrush(brush); }
    }

    private static void DrawPauseGlyph(IntPtr g, float cx, float cy, float s, uint col)
    {
        if (BookmarkGdiPlus.GdipCreateSolidFill(col, out IntPtr brush) != 0 || brush == IntPtr.Zero) return;
        try
        {
            BookmarkGdiPlus.GdipFillRectangle(g, brush, cx - 4.2f * s, cy - 5f * s, 2.8f * s, 10f * s);
            BookmarkGdiPlus.GdipFillRectangle(g, brush, cx + 1.4f * s, cy - 5f * s, 2.8f * s, 10f * s);
        }
        finally { BookmarkGdiPlus.GdipDeleteBrush(brush); }
    }

    private static void FillPolygon(IntPtr g, IntPtr brush, BookmarkGdiPlus.PointF[] pts)
    {
        if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr p) == 0 && p != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipAddPathPolygon(p, pts, pts.Length);
            BookmarkGdiPlus.GdipClosePathFigure(p);
            BookmarkGdiPlus.GdipFillPath(g, brush, p);
            BookmarkGdiPlus.GdipDeletePath(p);
        }
    }

    private static void DrawRoundedCoverWithTextureBrush(
        IntPtr g,
        IntPtr roundedPath,
        byte[] bgra,
        int srcW,
        int srcH,
        int covX,
        int covY,
        int covSize)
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
            {
                return;
            }

            if (GdipCreateBitmapFromScan0(covSize, covSize, 0, PixelFormat32bppPARGB, IntPtr.Zero, out scaledBmp) != 0 ||
                scaledBmp == IntPtr.Zero)
            {
                return;
            }

            if (GdipGetImageGraphicsContext(scaledBmp, out sg) != 0 || sg == IntPtr.Zero)
            {
                return;
            }

            GdipGraphicsClear(sg, 0x00000000);
            BookmarkGdiPlus.GdipSetInterpolationMode(sg, 7); // HighQualityBicubic
            GdipSetPixelOffsetMode(sg, 2); // HighQuality
            BookmarkGdiPlus.GdipSetSmoothingMode(sg, 2); // HighQuality
            BookmarkGdiPlus.GdipDrawImageRectI(sg, srcBmp, 0, 0, covSize, covSize);

            BookmarkGdiPlus.GdipDeleteGraphics(sg);
            sg = IntPtr.Zero;

            if (GdipCreateTexture(scaledBmp, 4 /* WrapModeClamp */, out texBrush) != 0 || texBrush == IntPtr.Zero)
            {
                return;
            }

            GdipTranslateTextureTransform(texBrush, covX, covY, 0 /* MatrixOrderPrepend */);
            BookmarkGdiPlus.GdipSetSmoothingMode(g, 2); // HighQuality
            GdipSetPixelOffsetMode(g, 2); // HighQuality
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

    private void DrawCrispSingleLineText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        bool centerAlign,
        bool bold)
    {
        if (string.IsNullOrEmpty(text) || w < 6f) return;

        GdiFontProvider.DrawText(
            g,
            text,
            x,
            y,
            w,
            h,
            fontSizePx,
            argbColor,
            weight: bold ? GdiFontWeight.Medium : GdiFontWeight.Regular,
            singleLine: true,
            horizontalAlign: centerAlign ? 1 : 0,
            typographic: true,
            dpiScale: (float)_scale,
            restoreGraphicsState: true);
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

    private static RectI ToRectI(float x, float y, float w, float h) => new()
    {
        Left = (int)Math.Floor(x),
        Top = (int)Math.Floor(y),
        Right = (int)Math.Ceiling(x + w),
        Bottom = (int)Math.Ceiling(y + h)
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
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
        _isShown = false;
    }
}
