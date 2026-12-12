using System.Runtime.InteropServices;

namespace SteamEdgeHide;

/// <summary>
/// 纯 GDI+ 32bpp 预乘 ARGB 鼠标穿透桌面歌词悬浮条（Win10 / Win11 通用，PerMonitorV2 高 DPI 自适应）。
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

    private IntPtr _hwnd;
    private bool _isShown;
    private bool _enabled;
    private bool _locked = true;
    private bool _suppressed;
    private bool _isDarkTheme;
    private int? _savedX;
    private int? _savedY;
    private string _lyricText = "";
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

    public event Action<int, int>? PositionCommitted;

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
                    PositionCommitted?.Invoke(_currentX, _currentY);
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

    public void ApplySettings(BookmarkGlobalSettings bookmark, PersonalizationSettings personalization)
    {
        if (_disposed) return;

        _enabled = bookmark.EnableDesktopLyrics;
        bool lockChanged = _locked != bookmark.DesktopLyricsLocked;
        _locked = bookmark.DesktopLyricsLocked;
        _isDarkTheme = ThemeManager.ResolveIsDark(personalization);
        _savedX = bookmark.DesktopLyricsX;
        _savedY = bookmark.DesktopLyricsY;

        if (lockChanged && _hwnd != IntPtr.Zero)
        {
            ApplyLockExStyle();
        }

        SyncVisibilityAndRender();
    }

    public void UpdateLyric(string lyricText, MediaTrackSnapshot? snapshot)
    {
        if (_disposed) return;

        _lyricText = (lyricText ?? "").Trim();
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

        string display = ResolveDisplayText();
        if (string.IsNullOrWhiteSpace(display))
        {
            HideWindow();
            return;
        }

        EnsureWindowCreated();
        if (_hwnd == IntPtr.Zero) return;

        double scale = ResolveTargetScale(out var workArea);
        int targetW = Math.Clamp((int)Math.Round(Math.Min(760 * scale, workArea.Width - 32 * scale)), 260, 1200);
        int targetH = Math.Clamp((int)Math.Round(56 * scale), 42, 120);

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

        string renderKey = $"{display}|{_locked}|{_isDarkTheme}|{targetW}x{targetH}|{scale:F2}|{_currentX},{_currentY}";
        if (!string.Equals(renderKey, _lastRenderKey, StringComparison.Ordinal))
        {
            RenderLayeredText(display, _currentX, _currentY, _currentW, _currentH, scale);
            _lastRenderKey = renderKey;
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

    private string ResolveDisplayText()
    {
        if (!string.IsNullOrWhiteSpace(_lyricText))
            return _lyricText;
        if (_isPlaying && !string.IsNullOrWhiteSpace(_fallbackTrackText))
            return _fallbackTrackText;
        if (!_locked)
            return string.IsNullOrWhiteSpace(_fallbackTrackText) ? "桌面歌词已解锁 · 可拖拽调整位置" : _fallbackTrackText;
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

    private void RenderLayeredText(string text, int x, int y, int width, int height, double scale)
    {
        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized) return;

        var bih = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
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
        IntPtr gdipBmp = IntPtr.Zero;
        IntPtr graphics = IntPtr.Zero;

        try
        {
            if (memDc == IntPtr.Zero) return;
            hDib = CreateDIBSection(memDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bits == IntPtr.Zero) return;

            if (GdipCreateBitmapFromScan0(width, height, width * 4, PixelFormat32bppPARGB, bits, out gdipBmp) != 0 || gdipBmp == IntPtr.Zero)
                return;
            if (GdipGetImageGraphicsContext(gdipBmp, out graphics) != 0 || graphics == IntPtr.Zero)
                return;

            GdipGraphicsClear(graphics, 0x00000000);
            BookmarkGdiPlus.GdipSetSmoothingMode(graphics, 4); // AntiAlias
            BookmarkGdiPlus.GdipSetTextRenderingHint(graphics, 4); // AntiAliasGridFit

            if (!_locked)
            {
                uint pillBg = _isDarkTheme ? BookmarkGdiPlus.ToArgb(140, 20, 24, 22) : BookmarkGdiPlus.ToArgb(150, 245, 248, 252);
                uint pillBorder = BookmarkGdiPlus.ToArgb(180, 16, 185, 129);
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

            DrawOutlinedLyricText(graphics, text, width, height, (float)scale);

            oldBmp = NativeMethods.SelectObject(memDc, hDib);
            var dstPt = new NativeMethods.POINT { X = x, Y = y };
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
                _hwnd,
                screenDc,
                ref dstPt,
                ref size,
                memDc,
                ref srcPt,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA);
        }
        finally
        {
            if (graphics != IntPtr.Zero) BookmarkGdiPlus.GdipDeleteGraphics(graphics);
            if (gdipBmp != IntPtr.Zero) BookmarkGdiPlus.GdipDisposeImage(gdipBmp);
            if (oldBmp != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBmp);
            if (hDib != IntPtr.Zero) DeleteObject(hDib);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void DrawOutlinedLyricText(IntPtr g, string text, int width, int height, float scale)
    {
        if (BookmarkGdiPlus.GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        try
        {
            if (BookmarkGdiPlus.GdipCreateStringFormat(0, 0x0804, out IntPtr fmt) != 0 || fmt == IntPtr.Zero)
                return;

            try
            {
                BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, 0x1000); // NoWrap
                BookmarkGdiPlus.GdipSetStringFormatTrimming(fmt, 3);  // EllipsisCharacter
                BookmarkGdiPlus.GdipSetStringFormatAlign(fmt, 1);    // Center
                BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 1); // Center

                float fontSize = 23f * scale;
                float padX = 14f * scale;
                var shadowRect = new BookmarkGdiPlus.RectF { X = padX, Y = 1.8f * scale, Width = Math.Max(40f, width - padX * 2f), Height = height };
                var mainRect = new BookmarkGdiPlus.RectF { X = padX, Y = 0f, Width = Math.Max(40f, width - padX * 2f), Height = height };

                if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr shadowPath) == 0 && shadowPath != IntPtr.Zero)
                {
                    GdipAddPathString(shadowPath, text, text.Length, family, 1, fontSize, ref shadowRect, fmt);
                    if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(115, 0, 0, 0), 5.0f * scale, 2, out IntPtr shPen) == 0 && shPen != IntPtr.Zero)
                    {
                        GdipSetPenLineJoin(shPen, 2);
                        BookmarkGdiPlus.GdipDrawPath(g, shPen, shadowPath);
                        BookmarkGdiPlus.GdipDeletePen(shPen);
                    }
                    BookmarkGdiPlus.GdipDeletePath(shadowPath);
                }

                if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr textPath) == 0 && textPath != IntPtr.Zero)
                {
                    GdipAddPathString(textPath, text, text.Length, family, 1, fontSize, ref mainRect, fmt);
                    if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(215, 12, 16, 20), 3.4f * scale, 2, out IntPtr strokePen) == 0 && strokePen != IntPtr.Zero)
                    {
                        GdipSetPenLineJoin(strokePen, 2);
                        BookmarkGdiPlus.GdipDrawPath(g, strokePen, textPath);
                        BookmarkGdiPlus.GdipDeletePen(strokePen);
                    }
                    if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(255, 252, 253, 255), out IntPtr fillBrush) == 0 && fillBrush != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipFillPath(g, fillBrush, textPath);
                        BookmarkGdiPlus.GdipDeleteBrush(fillBrush);
                    }
                    BookmarkGdiPlus.GdipDeletePath(textPath);
                }
            }
            finally
            {
                BookmarkGdiPlus.GdipDeleteStringFormat(fmt);
            }
        }
        finally
        {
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

    private void HideWindow()
    {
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
