using System.Runtime.InteropServices;

namespace SteamEdgeHide;

public sealed class PinnedBorderOverlayManager : IDisposable
{
    private const string OverlayClassName = "EdgeStudio_PinBorder_Wnd";

    private static bool s_classRegistered;
    private static NativeMethods.WndProcDelegate? s_defWndProc;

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

    private sealed class OverlayEntry
    {
        public IntPtr OverlayHwnd;
        public int LastX = int.MinValue;
        public int LastY = int.MinValue;
        public int LastW;
        public int LastH;
        public string LastStyleKey = "";
        public bool IsShown;
    }

    private readonly Dictionary<IntPtr, OverlayEntry> _overlays = [];

    public PinnedBorderOverlayManager()
    {
        EnsureClassRegistered();
    }

    private static void EnsureClassRegistered()
    {
        if (s_classRegistered) return;
        s_defWndProc = NativeMethods.DefWindowProcW;
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_defWndProc),
            hInstance = hInst,
            lpszClassName = OverlayClassName
        };
        NativeMethods.RegisterClassExW(ref wc);
        s_classRegistered = true;
    }

    public void SyncOverlays(
        IReadOnlyCollection<IntPtr> pinnedTargets,
        PinBorderSettings settings,
        IntPtr activeFullscreenMonitor,
        IntPtr activeFullscreenHwnd,
        bool isPaused)
    {
        if (!settings.Enabled || isPaused || pinnedTargets.Count == 0)
        {
            DestroyAll();
            return;
        }

        // Remove overlays for windows no longer pinned or closed
        var stale = new List<IntPtr>();
        foreach (var targetHwnd in _overlays.Keys)
        {
            if (!pinnedTargets.Contains(targetHwnd) || !NativeMethods.IsWindow(targetHwnd))
            {
                stale.Add(targetHwnd);
            }
        }
        foreach (var h in stale)
        {
            RemoveOverlay(h);
        }

        string styleKey = $"{settings.ColorHex}|{settings.Thickness}|{settings.CornerRadius}|{settings.OpacityPercent}";
        int outerPad = Math.Max(1, settings.Thickness / 2 + 1);

        foreach (IntPtr target in pinnedTargets)
        {
            if (!NativeMethods.TryGetVisibleWindowFrameBounds(target, out var frameBounds))
            {
                HideOverlayIfPresent(target);
                continue;
            }

            if (activeFullscreenMonitor != IntPtr.Zero &&
                target != activeFullscreenHwnd &&
                NativeMethods.MonitorFromWindow(target, NativeMethods.MONITOR_DEFAULTTONEAREST) == activeFullscreenMonitor)
            {
                HideOverlayIfPresent(target);
                continue;
            }

            int x = frameBounds.Left - outerPad;
            int y = frameBounds.Top - outerPad;
            int w = Math.Clamp(frameBounds.Width + outerPad * 2, 16, 4096);
            int h = Math.Clamp(frameBounds.Height + outerPad * 2, 16, 2560);

            if (!_overlays.TryGetValue(target, out var entry))
            {
                IntPtr hwnd = CreateOverlayWindow();
                if (hwnd == IntPtr.Zero) continue;
                entry = new OverlayEntry { OverlayHwnd = hwnd };
                _overlays[target] = entry;
            }

            bool needRedraw = entry.LastW != w || entry.LastH != h || entry.LastStyleKey != styleKey;
            bool needMove = entry.LastX != x || entry.LastY != y;

            if (needRedraw)
            {
                RenderLayeredBorder(entry.OverlayHwnd, x, y, w, h, settings);
                entry.LastX = x;
                entry.LastY = y;
                entry.LastW = w;
                entry.LastH = h;
                entry.LastStyleKey = styleKey;
            }
            else if (needMove)
            {
                NativeMethods.SetWindowPos(
                    entry.OverlayHwnd,
                    NativeMethods.HWND_TOPMOST,
                    x, y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                entry.LastX = x;
                entry.LastY = y;
            }

            if (!entry.IsShown)
            {
                NativeMethods.ShowWindow(entry.OverlayHwnd, NativeMethods.SW_SHOWNOACTIVATE);
                NativeMethods.SetWindowPos(
                    entry.OverlayHwnd,
                    NativeMethods.HWND_TOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                entry.IsShown = true;
            }
        }
    }

    private static IntPtr CreateOverlayWindow()
    {
        IntPtr hInst = NativeMethods.GetModuleHandleW(null);
        uint exStyle = (uint)(
            NativeMethods.WS_EX_LAYERED |
            NativeMethods.WS_EX_TRANSPARENT |
            NativeMethods.WS_EX_TOOLWINDOW |
            NativeMethods.WS_EX_NOACTIVATE |
            NativeMethods.WS_EX_TOPMOST);

        return NativeMethods.CreateWindowExW(
            exStyle,
            OverlayClassName,
            "EdgeStudioPinBorder",
            NativeMethods.WS_POPUP,
            0, 0, 1, 1,
            IntPtr.Zero,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);
    }

    private void HideOverlayIfPresent(IntPtr target)
    {
        if (_overlays.TryGetValue(target, out var entry) && entry.IsShown)
        {
            NativeMethods.ShowWindow(entry.OverlayHwnd, NativeMethods.SW_HIDE);
            entry.IsShown = false;
        }
    }

    private void RemoveOverlay(IntPtr target)
    {
        if (_overlays.Remove(target, out var entry) && entry.OverlayHwnd != IntPtr.Zero)
        {
            NativeMethods.DestroyWindow(entry.OverlayHwnd);
        }
    }

    public void DestroyAll()
    {
        if (_overlays.Count == 0) return;
        foreach (var entry in _overlays.Values)
        {
            if (entry.OverlayHwnd != IntPtr.Zero)
            {
                NativeMethods.DestroyWindow(entry.OverlayHwnd);
            }
        }
        _overlays.Clear();
    }

    private static void RenderLayeredBorder(
        IntPtr overlayHwnd,
        int screenX,
        int screenY,
        int width,
        int height,
        PinBorderSettings settings)
    {
        var bih = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down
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
            hDib = CreateDIBSection(memDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bits == IntPtr.Zero) return;

            int[] pixels = new int[width * height];
            var (rCol, gCol, bCol) = PinBorderSettings.ParseRgb(settings.ColorHex);
            float baseOpacity = Math.Clamp(settings.OpacityPercent, 20, 100) / 100f;
            float stroke = Math.Clamp(settings.Thickness, 1, 8);
            float outerInset = 0.5f;
            float innerInset = outerInset + stroke;
            float maxRadius = MathF.Min(width, height) * 0.45f;
            float outerRadius = Math.Clamp(settings.CornerRadius + stroke * 0.5f, 0f, maxRadius);
            float innerRadius = MathF.Max(0f, outerRadius - stroke);

            int band = (int)MathF.Ceiling(innerInset + outerRadius + 3f);

            for (int y = 0; y < height; y++)
            {
                bool inVerticalMiddle = y >= band && y < height - band;
                int rowOffset = y * width;

                if (!inVerticalMiddle)
                {
                    for (int x = 0; x < width; x++)
                    {
                        pixels[rowOffset + x] = ComputeBorderPixel(
                            x + 0.5f, y + 0.5f, width, height,
                            outerInset, innerInset, outerRadius, innerRadius,
                            rCol, gCol, bCol, baseOpacity);
                    }
                }
                else
                {
                    int leftLimit = Math.Min(band, width);
                    for (int x = 0; x < leftLimit; x++)
                    {
                        pixels[rowOffset + x] = ComputeBorderPixel(
                            x + 0.5f, y + 0.5f, width, height,
                            outerInset, innerInset, outerRadius, innerRadius,
                            rCol, gCol, bCol, baseOpacity);
                    }

                    int rightStart = Math.Max(leftLimit, width - band);
                    for (int x = rightStart; x < width; x++)
                    {
                        pixels[rowOffset + x] = ComputeBorderPixel(
                            x + 0.5f, y + 0.5f, width, height,
                            outerInset, innerInset, outerRadius, innerRadius,
                            rCol, gCol, bCol, baseOpacity);
                    }
                }
            }

            Marshal.Copy(pixels, 0, bits, pixels.Length);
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
                overlayHwnd,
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
            if (oldBmp != IntPtr.Zero && memDc != IntPtr.Zero)
                NativeMethods.SelectObject(memDc, oldBmp);
            if (hDib != IntPtr.Zero)
                DeleteObject(hDib);
            if (memDc != IntPtr.Zero)
                NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static int ComputeBorderPixel(
        float px, float py, int w, int h,
        float outerInset, float innerInset, float outerRadius, float innerRadius,
        byte r, byte g, byte b, float baseOpacity)
    {
        float outerCov = RoundedRectCoverage(px, py, outerInset, outerInset, w - outerInset * 2f, h - outerInset * 2f, outerRadius);
        if (outerCov <= 0.004f) return 0;

        float innerCov = RoundedRectCoverage(px, py, innerInset, innerInset, w - innerInset * 2f, h - innerInset * 2f, innerRadius);
        float ringAlpha = Math.Clamp(outerCov - innerCov, 0f, 1f) * baseOpacity;
        if (ringAlpha <= 0.004f) return 0;

        byte a = (byte)MathF.Round(ringAlpha * 255f);
        byte pr = (byte)(r * a / 255);
        byte pg = (byte)(g * a / 255);
        byte pb = (byte)(b * a / 255);
        return (a << 24) | (pr << 16) | (pg << 8) | pb;
    }

    private static float RoundedRectCoverage(float px, float py, float rx, float ry, float rw, float rh, float radius)
    {
        if (rw <= 0f || rh <= 0f) return 0f;
        float r = Math.Clamp(radius, 0f, MathF.Min(rw, rh) * 0.5f);
        float cx = rx + rw * 0.5f;
        float cy = ry + rh * 0.5f;
        float hx = rw * 0.5f - r;
        float hy = rh * 0.5f - r;
        float dx = MathF.Max(MathF.Abs(px - cx) - hx, 0f);
        float dy = MathF.Max(MathF.Abs(py - cy) - hy, 0f);
        float dist = MathF.Sqrt(dx * dx + dy * dy) - r;
        return Math.Clamp(0.5f - dist, 0f, 1f);
    }

    public void Dispose()
    {
        DestroyAll();
    }
}
