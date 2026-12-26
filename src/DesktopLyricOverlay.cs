using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

public enum DesktopLyricMenuAction
{
    LockLyrics,
    ToggleLockLyrics,
    OffsetEarlierHalfSec,
    OffsetLaterHalfSec,
    OffsetReset,
    CycleNextCandidate,
    BindLocalLrcFile,
    ToggleTranslation,
    DisableDesktopLyrics
}

/// <summary>
/// 纯 GDI+ 32bpp 预乘 ARGB 桌面歌词悬浮条：
/// 支持自定义字号、最大宽度、文字/描边色与描边粗细、双行双语翻译显示、超长歌词平滑水平滚动以及解锁态原生右键菜单。
/// </summary>
public sealed class DesktopLyricOverlay : IDisposable
{
    private const string OverlayClassName = "EdgeStudio_DesktopLyric_Wnd";
    private const int PixelFormat32bppPARGB = 0xE200B;

    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_wndProcDelegate;
    private static readonly Dictionary<IntPtr, DesktopLyricOverlay> s_hwndMap = [];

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

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFOHEADER pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGraphicsClear(IntPtr graphics, uint color);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetPenLineJoin(IntPtr pen, int lineJoin);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    private static extern int GdipAddPathString(
        IntPtr path,
        string s,
        int length,
        IntPtr family,
        int style,
        float emSize,
        ref BookmarkGdiPlus.RectF layoutRect,
        IntPtr format);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetPathWorldBounds(IntPtr path, out BookmarkGdiPlus.RectF bounds, IntPtr matrix, IntPtr pen);

    [DllImport("gdiplus.dll")]
    private static extern int GdipSetClipRect(IntPtr graphics, float x, float y, float width, float height, int combineMode);

    [DllImport("gdiplus.dll")]
    private static extern int GdipResetClip(IntPtr graphics);

    private const uint MF_STRING = 0x0000;
    private const uint MF_CHECKED = 0x0008;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private IntPtr _hwnd;
    private bool _isShown;
    private bool _enabled;
    private bool _locked = true;
    private bool _suppressed;
    private bool _isDarkTheme;
    private int? _savedX;
    private int? _savedY;

    // 样式定制参数
    private int _fontSizeDip = 23;
    private int _maxWidthDip = 760;
    private (byte R, byte G, byte B) _textRgb = (252, 253, 255);
    private (byte R, byte G, byte B) _strokeRgb = (12, 16, 20);
    private float _strokeScale = 1.0f;
    private bool _showTranslation = true;
    private double _offsetSeconds;

    private string _lyricText = "";
    private string _translationText = "";
    private double _lineProgress;
    private string _fallbackTrackText = "";
    private bool _isPlaying;
    private string _lastRenderKey = "";
    private int _currentX;
    private int _currentY;
    private int _currentW;
    private int _currentH;
    private bool _isDragging;
    private NativeMethods.POINT _dragStartCursor;
    private int _dragStartWndX;
    private int _dragStartWndY;
    private bool _disposed;

    private IntPtr _memDc;
    private IntPtr _hDib;
    private IntPtr _oldBmp;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;

    private const int FadeDurationMs = 100;
    private DispatcherQueueTimer? _fadeTimer;
    private bool _isFading;
    private long _fadeStartTick;
    private byte _fadeStartAlpha = 255;
    private byte _currentAlpha = 255;
    private string _lastDisplayedPrimary = "";

    public event Action<int, int>? PositionCommitted;
    public event Action<DesktopLyricMenuAction>? MenuActionRequested;

    public DesktopLyricOverlay()
    {
        EnsureClassRegistered();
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
                if (!_locked)
                {
                    SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)NativeMethods.IDC_SIZEALL));
                    return (IntPtr)1;
                }
                break;

            case NativeMethods.WM_LBUTTONDOWN:
                if (!_locked)
                {
                    _isDragging = true;
                    NativeMethods.GetCursorPos(out _dragStartCursor);
                    _dragStartWndX = _currentX;
                    _dragStartWndY = _currentY;
                    SetCapture(hWnd);
                    return IntPtr.Zero;
                }
                break;

            case NativeMethods.WM_MOUSEMOVE:
                if (_isDragging)
                {
                    NativeMethods.GetCursorPos(out var cur);
                    int nx = _dragStartWndX + (cur.X - _dragStartCursor.X);
                    int ny = _dragStartWndY + (cur.Y - _dragStartCursor.Y);
                    var clamped = ClampToMonitorWorkArea(nx, ny, _currentW, _currentH);
                    _currentX = clamped.X;
                    _currentY = clamped.Y;
                    NativeMethods.SetWindowPos(
                        hWnd,
                        NativeMethods.HWND_TOPMOST,
                        _currentX,
                        _currentY,
                        0, 0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                    return IntPtr.Zero;
                }
                break;

            case NativeMethods.WM_LBUTTONUP:
                if (_isDragging)
                {
                    _isDragging = false;
                    ReleaseCapture();
                    _savedX = _currentX;
                    _savedY = _currentY;
                    SyncVisibilityAndRender();
                    PositionCommitted?.Invoke(_currentX, _currentY);
                    return IntPtr.Zero;
                }
                break;

            case NativeMethods.WM_RBUTTONUP:
                if (!_locked)
                {
                    NativeMethods.GetCursorPos(out var pt);
                    ShowNativeContextMenuAt(hWnd, pt.X, pt.Y);
                    return IntPtr.Zero;
                }
                break;

            case NativeMethods.WM_CAPTURECHANGED:
                if (_isDragging)
                {
                    _isDragging = false;
                }
                break;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void ShowQuickContextMenuAt(int screenX, int screenY)
    {
        if (_disposed) return;
        EnsureWindowCreated();
        if (_hwnd == IntPtr.Zero) return;
        ShowNativeContextMenuAt(_hwnd, screenX, screenY);
    }

    private void ShowNativeContextMenuAt(IntPtr hWnd, int screenX, int screenY)
    {
        IntPtr hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;
        try
        {
            string offsetTag = _offsetSeconds >= 0 ? $"+{_offsetSeconds:0.0}s" : $"{_offsetSeconds:0.0}s";
            string lockText = _locked
                ? LocalizationService.Tr("解锁桌面歌词（允许鼠标拖拽微调）", "Unlock Desktop Lyrics (Allow Drag)")
                : LocalizationService.Tr("锁定桌面歌词（恢复鼠标穿透）", "Lock Lyrics (Click-Through)");
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)1, lockText);
            AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(hMenu, MF_STRING | (_showTranslation ? MF_CHECKED : 0), (UIntPtr)2, LocalizationService.Tr("显示双语翻译歌词", "Show Bilingual Translation"));
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)3, LocalizationService.Tr("切换下一候选匹配歌词", "Switch Next Matched Lyric Source"));
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)4, LocalizationService.Tr("加载本地 .lrc 歌词文件...", "Bind Local .lrc File..."));
            AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)5, LocalizationService.Tr("歌词提前 0.5 秒 (+0.5s)", "Lyric Offset +0.5s (Earlier)"));
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)6, LocalizationService.Tr("歌词延后 0.5 秒 (-0.5s)", "Lyric Offset -0.5s (Later)"));
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)7, LocalizationService.Tr($"重置时间轴偏移 (当前 {offsetTag})", $"Reset Offset (Current {offsetTag})"));
            AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)8, LocalizationService.Tr("关闭桌面歌词", "Hide Desktop Lyrics"));

            NativeMethods.SetForegroundWindow(hWnd);
            int cmd = TrackPopupMenuEx(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, screenX, screenY, hWnd, IntPtr.Zero);
            DesktopLyricMenuAction? act = cmd switch
            {
                1 => DesktopLyricMenuAction.ToggleLockLyrics,
                2 => DesktopLyricMenuAction.ToggleTranslation,
                3 => DesktopLyricMenuAction.CycleNextCandidate,
                4 => DesktopLyricMenuAction.BindLocalLrcFile,
                5 => DesktopLyricMenuAction.OffsetEarlierHalfSec,
                6 => DesktopLyricMenuAction.OffsetLaterHalfSec,
                7 => DesktopLyricMenuAction.OffsetReset,
                8 => DesktopLyricMenuAction.DisableDesktopLyrics,
                _ => null
            };
            if (act.HasValue)
                MenuActionRequested?.Invoke(act.Value);
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    public void ApplySettings(BookmarkGlobalSettings bookmark, PersonalizationSettings personalization)
    {
        if (_disposed) return;

        _enabled = bookmark.EnableDesktopLyrics;
        bool lockChanged = _locked != bookmark.DesktopLyricsLocked;
        _locked = bookmark.DesktopLyricsLocked;
        _isDarkTheme = ThemeManager.ResolveIsDark(personalization);
        _savedX = bookmark.DesktopLyricsX;
        _savedY = bookmark.DesktopLyricsY;
        _fontSizeDip = Math.Clamp(bookmark.LyricFontSizeDip, 14, 42);
        _maxWidthDip = Math.Clamp(bookmark.LyricMaxWidthDip, 360, 1600);
        _textRgb = PinBorderSettings.ParseRgb(bookmark.LyricTextColorHex);
        _strokeRgb = PinBorderSettings.ParseRgb(bookmark.LyricStrokeColorHex);
        _strokeScale = Math.Clamp(bookmark.LyricStrokeWidthPercent, 50, 180) / 100f;
        _showTranslation = bookmark.LyricShowTranslation;
        _offsetSeconds = bookmark.LyricOffsetSeconds;

        if (lockChanged && _hwnd != IntPtr.Zero)
        {
            ApplyLockExStyle();
        }

        SyncVisibilityAndRender();
    }

    public void UpdateLyric(string lyricText, MediaTrackSnapshot? snapshot, string translationText = "", double lineProgress = 0.0)
    {
        if (_disposed) return;

        _lyricText = (lyricText ?? "").Trim();
        _translationText = (translationText ?? "").Trim();
        _lineProgress = Math.Clamp(lineProgress, 0.0, 1.0);
        _isPlaying = snapshot?.IsPlaying ?? false;
        _fallbackTrackText = snapshot != null && !string.IsNullOrWhiteSpace(snapshot.Title)
            ? (string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.Title : $"{snapshot.Title} - {snapshot.Artist}")
            : "";

        SyncVisibilityAndRender();
    }

    public void SetSuppressed(bool suppressed)
    {
        if (_disposed || _suppressed == suppressed) return;
        _suppressed = suppressed;
        SyncVisibilityAndRender();
    }

    private void SyncVisibilityAndRender()
    {
        if (_disposed) return;

        if (!_enabled || _suppressed)
        {
            HideWindow();
            return;
        }

        string primary = ResolvePrimaryDisplayText(out string secondary);
        if (string.IsNullOrWhiteSpace(primary))
        {
            HideWindow();
            return;
        }

        EnsureWindowCreated();
        if (_hwnd == IntPtr.Zero) return;

        double scale = ResolveTargetScale(out var workArea);
        bool hasTransLine = !string.IsNullOrWhiteSpace(secondary);
        double baseHeightDip = hasTransLine
            ? (_fontSizeDip * 2.38 + 20)
            : (_fontSizeDip * 1.65 + 18);

        int targetW = Math.Clamp((int)Math.Round(Math.Min(_maxWidthDip * scale, workArea.Width - 28 * scale)), 260, 2400);
        int maxH = Math.Max(220, (int)Math.Round(260 * scale));
        int targetH = Math.Clamp((int)Math.Round(baseHeightDip * scale), 42, maxH);

        if (!_isDragging)
        {
            int rawX = _savedX ?? (workArea.Left + (workArea.Width - targetW) / 2);
            int rawY = _savedY ?? (workArea.Bottom - targetH - (int)Math.Round(24 * scale));
            var clamped = ClampToMonitorWorkArea(rawX, rawY, targetW, targetH);
            _currentX = clamped.X;
            _currentY = clamped.Y;
        }
        _currentW = targetW;
        _currentH = targetH;

        int bucketedProg = (int)Math.Round(_lineProgress * 40); // 2.5% 步进防无效重绘，同时保持超长句滚动平滑
        string styleSig = $"{_fontSizeDip}|{_maxWidthDip}|{_textRgb}|{_strokeRgb}|{_strokeScale:F2}|{_showTranslation}";
        string renderKey = $"{primary}|{secondary}|{bucketedProg}|{_locked}|{_isDarkTheme}|{targetW}x{targetH}|{scale:F2}|{_currentX},{_currentY}|{styleSig}|{GdiFontProvider.IsPrivateFontActive}";
        bool textChanged = !string.Equals(primary, _lastDisplayedPrimary, StringComparison.Ordinal);

        if (!string.Equals(renderKey, _lastRenderKey, StringComparison.Ordinal))
        {
            bool shouldFade = textChanged && !_isDragging && InteractionMotionHelper.AnimationsEnabled;
            _lastDisplayedPrimary = primary;

            if (shouldFade && EnsureFadeTimer())
            {
                _fadeStartAlpha = _isShown ? (byte)85 : (byte)0;
                _currentAlpha = _fadeStartAlpha;
                _fadeStartTick = Environment.TickCount64;
                _isFading = true;
            }
            else if (textChanged)
            {
                StopFadeTimer();
                _currentAlpha = 255;
            }

            RenderLayeredText(primary, secondary, _lineProgress, _currentX, _currentY, _currentW, _currentH, scale, _currentAlpha);
            _lastRenderKey = renderKey;

            if (_isFading && _fadeTimer != null && !_fadeTimer.IsRunning)
            {
                _fadeTimer.Start();
            }
        }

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
    }

    private string ResolvePrimaryDisplayText(out string secondary)
    {
        secondary = "";
        if (!string.IsNullOrWhiteSpace(_lyricText))
        {
            if (_showTranslation && !string.IsNullOrWhiteSpace(_translationText))
                secondary = _translationText;
            return _lyricText;
        }
        if (_isPlaying && !string.IsNullOrWhiteSpace(_fallbackTrackText))
        {
            if (!_locked)
                secondary = LocalizationService.Tr("右键打开歌词快捷菜单（锁定 / 偏移 / 本地 LRC）", "Right-click for lyrics menu (Lock / Offset / Local LRC)");
            return _fallbackTrackText;
        }
        if (!_locked)
        {
            secondary = LocalizationService.Tr("拖拽可移动位置 · 右键可锁定、调时间偏移或加载本地 LRC", "Drag to move · Right-click to lock, adjust offset, or load .lrc");
            return string.IsNullOrWhiteSpace(_fallbackTrackText)
                ? LocalizationService.Tr("桌面歌词已解锁", "Desktop Lyrics Unlocked")
                : _fallbackTrackText;
        }
        return "";
    }

    private void EnsureWindowCreated()
    {
        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd)) return;

        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        uint exStyle = BuildExStyle();
        _hwnd = NativeMethods.CreateWindowExW(
            exStyle,
            OverlayClassName,
            "EdgeStudioDesktopLyric",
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

    private uint BuildExStyle()
    {
        uint ex = (uint)(NativeMethods.WS_EX_LAYERED |
                         NativeMethods.WS_EX_TOOLWINDOW |
                         NativeMethods.WS_EX_NOACTIVATE |
                         NativeMethods.WS_EX_TOPMOST);
        if (_locked)
            ex |= (uint)NativeMethods.WS_EX_TRANSPARENT;
        return ex;
    }

    private void ApplyLockExStyle()
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.IsWindow(_hwnd)) return;
        int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        if (_locked)
            ex |= NativeMethods.WS_EX_TRANSPARENT;
        else
            ex &= ~NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    private double ResolveTargetScale(out NativeMethods.RECT workArea)
    {
        NativeMethods.POINT refPt = _savedX.HasValue && _savedY.HasValue
            ? new NativeMethods.POINT { X = _savedX.Value + 40, Y = _savedY.Value + 20 }
            : new NativeMethods.POINT { X = 100, Y = 100 };

        var info = NativeMethods.GetWorkAreaFromPoint(refPt);
        if (info != null)
        {
            workArea = info.Value.WorkArea;
            IntPtr mon = NativeMethods.MonitorFromPoint(refPt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            uint dpi = NativeMethods.GetMonitorDpi(mon);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }

        workArea = new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        return 1.0;
    }

    private static (int X, int Y) ClampToMonitorWorkArea(int x, int y, int w, int h)
    {
        var refPt = new NativeMethods.POINT { X = x + w / 2, Y = y + h / 2 };
        var info = NativeMethods.GetWorkAreaFromPoint(refPt);
        if (info == null) return (x, y);

        var work = info.Value.WorkArea;
        int clampedX = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        int clampedY = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        return (clampedX, clampedY);
    }

    public void InvalidateRenderCache()
    {
        if (_disposed) return;
        _lastRenderKey = "";
        if (_isShown)
        {
            SyncVisibilityAndRender();
        }
    }

    private bool EnsureFadeTimer()
    {
        if (_fadeTimer != null) return true;
        var dq = DispatcherQueue.GetForCurrentThread();
        if (dq == null) return false;

        _fadeTimer = dq.CreateTimer();
        _fadeTimer.Interval = TimeSpan.FromMilliseconds(16);
        _fadeTimer.Tick += (_, _) => OnFadeTick();
        return true;
    }

    private void StopFadeTimer()
    {
        _isFading = false;
        if (_fadeTimer != null && _fadeTimer.IsRunning)
        {
            _fadeTimer.Stop();
        }
    }

    private void OnFadeTick()
    {
        if (_disposed || !_isShown || !_isFading)
        {
            StopFadeTimer();
            return;
        }

        double t = Math.Clamp((Environment.TickCount64 - _fadeStartTick) / (double)FadeDurationMs, 0.0, 1.0);
        double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
        _currentAlpha = (byte)Math.Clamp(Math.Round(_fadeStartAlpha + (255 - _fadeStartAlpha) * ease), 0, 255);
        PresentCurrentDib(_currentX, _currentY, _currentW, _currentH, _currentAlpha);

        if (t >= 1.0)
        {
            _currentAlpha = 255;
            StopFadeTimer();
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

    private void PresentCurrentDib(int x, int y, int width, int height, byte alpha)
    {
        if (_hwnd == IntPtr.Zero || _memDc == IntPtr.Zero || width <= 0 || height <= 0) return;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            var dstPt = new NativeMethods.POINT { X = x, Y = y };
            var size = new NativeMethods.SIZE { cx = width, cy = height };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = alpha,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                _hwnd,
                screenDc,
                ref dstPt,
                ref size,
                _memDc,
                ref srcPt,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void RenderLayeredText(
        string primaryText,
        string secondaryText,
        double lineProgress,
        int x,
        int y,
        int width,
        int height,
        double scale,
        byte windowAlpha)
    {
        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized || width <= 0 || height <= 0) return;

        EnsureDib(width, height);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return;

        IntPtr gdipBmp = IntPtr.Zero;
        IntPtr graphics = IntPtr.Zero;

        try
        {
            if (GdipCreateBitmapFromScan0(width, height, width * 4, PixelFormat32bppPARGB, _dibBits, out gdipBmp) != 0 || gdipBmp == IntPtr.Zero)
                return;
            if (GdipGetImageGraphicsContext(gdipBmp, out graphics) != 0 || graphics == IntPtr.Zero)
                return;

            GdipGraphicsClear(graphics, 0x00000000);
            BookmarkGdiPlus.GdipSetSmoothingMode(graphics, 4);
            BookmarkGdiPlus.GdipSetTextRenderingHint(graphics, scale <= 1.25 ? 3 : 4);

            if (!_locked)
            {
                uint pillBg = _isDarkTheme ? BookmarkGdiPlus.ToArgb(150, 20, 24, 22) : BookmarkGdiPlus.ToArgb(165, 245, 248, 252);
                uint pillBorder = BookmarkGdiPlus.ToArgb(190, 16, 185, 129);
                IntPtr pillPath = CreateRoundedRectPath(1f, 1f, width - 2f, height - 2f, 12f * (float)scale);
                if (pillPath != IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreateSolidFill(pillBg, out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipFillPath(graphics, bgBrush, pillPath);
                        BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
                    }
                    if (BookmarkGdiPlus.GdipCreatePen1(pillBorder, 1.5f * (float)scale, 2, out IntPtr borderPen) == 0 && borderPen != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipDrawPath(graphics, borderPen, pillPath);
                        BookmarkGdiPlus.GdipDeletePen(borderPen);
                    }
                    BookmarkGdiPlus.GdipDeletePath(pillPath);
                }
            }

            float sc = (float)scale;
            float primaryFontPx = _fontSizeDip * sc;
            bool dualLine = !string.IsNullOrWhiteSpace(secondaryText);
            if (dualLine)
            {
                float topH = height * 0.56f;
                float botH = height - topH;
                DrawSingleScrollableOutlinedLine(graphics, primaryText, 0f, topH, width, primaryFontPx, sc, lineProgress, alphaScale: 1.0f);
                DrawSingleScrollableOutlinedLine(graphics, secondaryText, topH - 2f * sc, botH, width, Math.Max(12f * sc, primaryFontPx * 0.68f), sc, lineProgress, alphaScale: 0.90f);
            }
            else
            {
                DrawSingleScrollableOutlinedLine(graphics, primaryText, 0f, height, width, primaryFontPx, sc, lineProgress, alphaScale: 1.0f);
            }
        }
        finally
        {
            if (graphics != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(graphics);
            if (gdipBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
        }

        PresentCurrentDib(x, y, width, height, windowAlpha);
    }

    private void DrawSingleScrollableOutlinedLine(
        IntPtr g,
        string text,
        float rowY,
        float rowH,
        int canvasW,
        float fontSizePx,
        float scale,
        double lineProgress,
        float alphaScale)
    {
        IntPtr family = GdiFontProvider.GetFontFamily(GdiFontWeight.Medium, out int effectiveStyle);
        if (family == IntPtr.Zero)
            return;

        if (BookmarkGdiPlus.GdipCreateStringFormat(0, 0x0804, out IntPtr fmt) != 0 || fmt == IntPtr.Zero)
            return;

        try
        {
            float padX = 14f * scale;
            float availW = Math.Max(40f, canvasW - padX * 2f);

            // 先用无限宽不换行测量整句像素总宽，超长时平滑水平平移滚动而非 ... 截断
            BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, 0x1000); // NoWrap
            BookmarkGdiPlus.GdipSetStringFormatTrimming(fmt, 0);  // None
            BookmarkGdiPlus.GdipSetStringFormatAlign(fmt, 0);     // Near (Left)
            BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 1); // Center

            var measureRect = new BookmarkGdiPlus.RectF { X = 0f, Y = rowY, Width = 8000f, Height = rowH };
            float measuredW = 0f;
            if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr mPath) == 0 && mPath != IntPtr.Zero)
            {
                GdipAddPathString(mPath, text, text.Length, family, effectiveStyle, fontSizePx, ref measureRect, fmt);
                if (GdipGetPathWorldBounds(mPath, out var bounds, IntPtr.Zero, IntPtr.Zero) == 0)
                {
                    measuredW = bounds.Width + bounds.X;
                }
                BookmarkGdiPlus.GdipDeletePath(mPath);
            }

            BookmarkGdiPlus.RectF drawRect;
            bool needClip = false;
            if (measuredW <= availW + 4f)
            {
                BookmarkGdiPlus.GdipSetStringFormatAlign(fmt, 1); // Center
                drawRect = new BookmarkGdiPlus.RectF { X = padX, Y = rowY, Width = availW, Height = rowH };
            }
            else
            {
                needClip = true;
                float overflow = measuredW - availW + 12f * scale;
                double scrollT = Math.Clamp((lineProgress - 0.14) / 0.72, 0.0, 1.0);
                float scrollOffset = (float)(overflow * scrollT);
                drawRect = new BookmarkGdiPlus.RectF { X = padX - scrollOffset, Y = rowY, Width = measuredW + 40f * scale, Height = rowH };
                float clipPad = MathF.Ceiling(3.5f * scale * _strokeScale);
                GdipSetClipRect(g, Math.Max(0f, padX - clipPad), rowY - clipPad, availW + clipPad * 2f, rowH + clipPad * 2f, 0);
            }

            var shadowRect = drawRect with { Y = drawRect.Y + 1.6f * scale };
            float shadowWidth = (GdiFontProvider.IsPrivateFontActive ? 4.4f : 5.0f) * scale * _strokeScale;
            float strokeWidth = (GdiFontProvider.IsPrivateFontActive ? 2.8f : 3.4f) * scale * _strokeScale;

            byte shAlpha = (byte)Math.Clamp(Math.Round(115 * alphaScale), 0, 255);
            byte stAlpha = (byte)Math.Clamp(Math.Round(220 * alphaScale), 0, 255);
            byte txAlpha = (byte)Math.Clamp(Math.Round(255 * alphaScale), 0, 255);

            if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr shadowPath) == 0 && shadowPath != IntPtr.Zero)
            {
                GdipAddPathString(shadowPath, text, text.Length, family, effectiveStyle, fontSizePx, ref shadowRect, fmt);
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(shAlpha, 0, 0, 0), shadowWidth, 2, out IntPtr shPen) == 0 && shPen != IntPtr.Zero)
                {
                    GdipSetPenLineJoin(shPen, 2);
                    BookmarkGdiPlus.GdipDrawPath(g, shPen, shadowPath);
                    BookmarkGdiPlus.GdipDeletePen(shPen);
                }
                BookmarkGdiPlus.GdipDeletePath(shadowPath);
            }

            if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr textPath) == 0 && textPath != IntPtr.Zero)
            {
                GdipAddPathString(textPath, text, text.Length, family, effectiveStyle, fontSizePx, ref drawRect, fmt);
                if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(stAlpha, _strokeRgb.R, _strokeRgb.G, _strokeRgb.B), strokeWidth, 2, out IntPtr strokePen) == 0 && strokePen != IntPtr.Zero)
                {
                    GdipSetPenLineJoin(strokePen, 2);
                    BookmarkGdiPlus.GdipDrawPath(g, strokePen, textPath);
                    BookmarkGdiPlus.GdipDeletePen(strokePen);
                }
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(txAlpha, _textRgb.R, _textRgb.G, _textRgb.B), out IntPtr fillBrush) == 0 && fillBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, fillBrush, textPath);
                    BookmarkGdiPlus.GdipDeleteBrush(fillBrush);
                }
                BookmarkGdiPlus.GdipDeletePath(textPath);
            }

            if (needClip)
            {
                GdipResetClip(g);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeleteStringFormat(fmt);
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

    private void HideWindow()
    {
        StopFadeTimer();
        if (_hwnd != IntPtr.Zero && _isShown)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            _isShown = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopFadeTimer();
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
