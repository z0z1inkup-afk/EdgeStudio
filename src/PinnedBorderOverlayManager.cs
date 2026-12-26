using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using SteamEdgeHide.UIEffects;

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

    [DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    private const uint GW_HWNDNEXT = 2;

    private sealed class OverlayEntry
    {
        public IntPtr OverlayHwnd;
        public int LastX = int.MinValue;
        public int LastY = int.MinValue;
        public int LastW;
        public int LastH;
        public string LastStyleKey = "";
        public bool IsShown;

        // 复用实例级 32bpp 离屏 DIB 缓冲
        public IntPtr MemDc;
        public IntPtr HDib;
        public IntPtr OldBmp;
        public IntPtr DibBits;
        public int DibW;
        public int DibH;

        // 初次置顶 110ms Alpha 淡入状态
        public bool IsFadingIn;
        public long FadeStartTick;
        public byte CurrentAlpha = 255;
    }

    private const int FadeInDurationMs = 110;
    private readonly Dictionary<IntPtr, OverlayEntry> _overlays = [];
    private DispatcherQueueTimer? _fadeTimer;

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
        var visibleTargets = new List<IntPtr>(pinnedTargets.Count);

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
            int maxW = 4096;
            int maxH = 2560;
            IntPtr hMon = NativeMethods.MonitorFromWindow(target, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero && NativeMethods.GetMonitorAreas(hMon) is { } monAreas)
            {
                maxW = Math.Max(4096, monAreas.MonitorArea.Width + outerPad * 2 + 64);
                maxH = Math.Max(2560, monAreas.MonitorArea.Height + outerPad * 2 + 64);
            }
            int w = Math.Clamp(frameBounds.Width + outerPad * 2, 16, maxW);
            int h = Math.Clamp(frameBounds.Height + outerPad * 2, 16, maxH);

            bool newlyCreated = false;
            if (!_overlays.TryGetValue(target, out var entry))
            {
                IntPtr hwnd = CreateOverlayWindow();
                if (hwnd == IntPtr.Zero) continue;
                entry = new OverlayEntry { OverlayHwnd = hwnd };
                _overlays[target] = entry;
                newlyCreated = true;
            }

            bool needRedraw = entry.LastW != w || entry.LastH != h || entry.LastStyleKey != styleKey;
            bool needMove = entry.LastX != x || entry.LastY != y;
            bool shouldStartFade = (newlyCreated || !entry.IsShown) && InteractionMotionHelper.AnimationsEnabled && EnsureFadeTimer();

            if (shouldStartFade)
            {
                entry.IsFadingIn = true;
                entry.FadeStartTick = Environment.TickCount64;
                entry.CurrentAlpha = 0;
            }
            else if (!entry.IsFadingIn)
            {
                entry.CurrentAlpha = 255;
            }

            if (needRedraw)
            {
                RenderLayeredBorder(entry, x, y, w, h, settings, entry.CurrentAlpha);
                entry.LastX = x;
                entry.LastY = y;
                entry.LastW = w;
                entry.LastH = h;
                entry.LastStyleKey = styleKey;
            }
            else if (needMove || shouldStartFade)
            {
                entry.LastX = x;
                entry.LastY = y;
                if (entry.IsFadingIn)
                {
                    PresentOverlayDib(entry, entry.CurrentAlpha);
                }
                else
                {
                    NativeMethods.SetWindowPos(
                        entry.OverlayHwnd,
                        NativeMethods.HWND_TOPMOST,
                        x, y, 0, 0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
                }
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

            if (entry.IsFadingIn && _fadeTimer != null && !_fadeTimer.IsRunning)
            {
                _fadeTimer.Start();
            }

            visibleTargets.Add(target);
        }

        if (visibleTargets.Count >= 2)
        {
            AlignOverlaysWithTargetZOrder(visibleTargets);
        }
    }

    private void AlignOverlaysWithTargetZOrder(List<IntPtr> visibleTargets)
    {
        var remaining = new HashSet<IntPtr>(visibleTargets);
        var zOrderedTargets = new List<IntPtr>(visibleTargets.Count);

        IntPtr cur = GetTopWindow(IntPtr.Zero);
        int guard = 0;
        while (cur != IntPtr.Zero && remaining.Count > 0 && guard++ < 1024)
        {
            if (remaining.Remove(cur))
            {
                zOrderedTargets.Add(cur);
            }
            cur = GetWindow(cur, GW_HWNDNEXT);
        }

        if (zOrderedTargets.Count < 2)
            return;

        uint zFlags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING;
        for (int i = 0; i < zOrderedTargets.Count; i++)
        {
            IntPtr target = zOrderedTargets[i];
            if (!_overlays.TryGetValue(target, out var entry) || !entry.IsShown || entry.OverlayHwnd == IntPtr.Zero)
                continue;

            IntPtr insertAfter = i == 0 ? NativeMethods.HWND_TOPMOST : zOrderedTargets[i - 1];
            NativeMethods.SetWindowPos(entry.OverlayHwnd, insertAfter, 0, 0, 0, 0, zFlags);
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
            entry.IsFadingIn = false;
            NativeMethods.ShowWindow(entry.OverlayHwnd, NativeMethods.SW_HIDE);
            entry.IsShown = false;
        }
    }

    private void RemoveOverlay(IntPtr target)
    {
        if (_overlays.Remove(target, out var entry))
        {
            ReleaseEntryDib(entry);
            if (entry.OverlayHwnd != IntPtr.Zero)
            {
                NativeMethods.DestroyWindow(entry.OverlayHwnd);
            }
        }
    }

    public void DestroyAll()
    {
        StopFadeTimer();
        if (_overlays.Count == 0) return;
        foreach (var entry in _overlays.Values)
        {
            ReleaseEntryDib(entry);
            if (entry.OverlayHwnd != IntPtr.Zero)
            {
                NativeMethods.DestroyWindow(entry.OverlayHwnd);
            }
        }
        _overlays.Clear();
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
        if (_fadeTimer != null && _fadeTimer.IsRunning)
        {
            _fadeTimer.Stop();
        }
    }

    private void OnFadeTick()
    {
        long now = Environment.TickCount64;
        bool anyActive = false;

        foreach (var entry in _overlays.Values)
        {
            if (!entry.IsFadingIn || !entry.IsShown) continue;

            double t = Math.Clamp((now - entry.FadeStartTick) / (double)FadeInDurationMs, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
            byte nextAlpha = (byte)Math.Clamp(Math.Round(ease * 255.0), 0, 255);
            if (nextAlpha != entry.CurrentAlpha || t >= 1.0)
            {
                entry.CurrentAlpha = t >= 1.0 ? (byte)255 : nextAlpha;
                PresentOverlayDib(entry, entry.CurrentAlpha);
            }

            if (t >= 1.0)
            {
                entry.IsFadingIn = false;
            }
            else
            {
                anyActive = true;
            }
        }

        if (!anyActive)
        {
            StopFadeTimer();
        }
    }

    private static void EnsureEntryDib(OverlayEntry entry, int width, int height)
    {
        if (entry.MemDc != IntPtr.Zero && entry.HDib != IntPtr.Zero && entry.DibW == width && entry.DibH == height)
            return;

        ReleaseEntryDib(entry);

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            entry.MemDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (entry.MemDc == IntPtr.Zero) return;

            var bih = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            entry.HDib = CreateDIBSection(entry.MemDc, ref bih, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (entry.HDib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                ReleaseEntryDib(entry);
                return;
            }
            entry.OldBmp = NativeMethods.SelectObject(entry.MemDc, entry.HDib);
            entry.DibBits = bits;
            entry.DibW = width;
            entry.DibH = height;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void ReleaseEntryDib(OverlayEntry entry)
    {
        if (entry.MemDc != IntPtr.Zero)
        {
            if (entry.OldBmp != IntPtr.Zero)
            {
                NativeMethods.SelectObject(entry.MemDc, entry.OldBmp);
                entry.OldBmp = IntPtr.Zero;
            }
            if (entry.HDib != IntPtr.Zero)
            {
                DeleteObject(entry.HDib);
                entry.HDib = IntPtr.Zero;
            }
            NativeMethods.DeleteDC(entry.MemDc);
            entry.MemDc = IntPtr.Zero;
        }
        entry.DibBits = IntPtr.Zero;
        entry.DibW = 0;
        entry.DibH = 0;
    }

    private static void PresentOverlayDib(OverlayEntry entry, byte windowAlpha)
    {
        if (entry.OverlayHwnd == IntPtr.Zero || entry.MemDc == IntPtr.Zero || entry.DibW <= 0 || entry.DibH <= 0)
            return;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            var dstPt = new NativeMethods.POINT { X = entry.LastX, Y = entry.LastY };
            var size = new NativeMethods.SIZE { cx = entry.DibW, cy = entry.DibH };
            var srcPt = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = windowAlpha,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                entry.OverlayHwnd,
                screenDc,
                ref dstPt,
                ref size,
                entry.MemDc,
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

    private static void RenderLayeredBorder(
        OverlayEntry entry,
        int screenX,
        int screenY,
        int width,
        int height,
        PinBorderSettings settings,
        byte windowAlpha)
    {
        EnsureEntryDib(entry, width, height);
        if (entry.MemDc == IntPtr.Zero || entry.DibBits == IntPtr.Zero) return;

        // 仅按单行宽租用小缓冲（避免 4K 整帧 32MB LOH 分配），逐行写入复用 DIB
        int[] rowBuffer = ArrayPool<int>.Shared.Rent(width);
        try
        {
            var (rCol, gCol, bCol) = PinBorderSettings.ParseRgb(settings.ColorHex);
            float baseOpacity = Math.Clamp(settings.OpacityPercent, 20, 100) / 100f;
            float stroke = Math.Clamp(settings.Thickness, 1, 8);
            float outerInset = 0.5f;
            float innerInset = outerInset + stroke;
            float maxRadius = MathF.Min(width, height) * 0.45f;
            float outerRadius = Math.Clamp(settings.CornerRadius + stroke * 0.5f, 0f, maxRadius);
            float innerRadius = MathF.Max(0f, outerRadius - stroke);

            int band = (int)MathF.Ceiling(innerInset + outerRadius + 3f);
            int rowStrideBytes = width * 4;

            for (int y = 0; y < height; y++)
            {
                bool inVerticalMiddle = y >= band && y < height - band;
                IntPtr dstRow = IntPtr.Add(entry.DibBits, y * rowStrideBytes);

                if (!inVerticalMiddle)
                {
                    for (int x = 0; x < width; x++)
                    {
                        rowBuffer[x] = ComputeBorderPixel(
                            x + 0.5f, y + 0.5f, width, height,
                            outerInset, innerInset, outerRadius, innerRadius,
                            rCol, gCol, bCol, baseOpacity);
                    }
                }
                else
                {
                    Array.Clear(rowBuffer, 0, width);
                    int leftLimit = Math.Min(band, width);
                    for (int x = 0; x < leftLimit; x++)
                    {
                        rowBuffer[x] = ComputeBorderPixel(
                            x + 0.5f, y + 0.5f, width, height,
                            outerInset, innerInset, outerRadius, innerRadius,
                            rCol, gCol, bCol, baseOpacity);
                    }

                    int rightStart = Math.Max(leftLimit, width - band);
                    for (int x = rightStart; x < width; x++)
                    {
                        rowBuffer[x] = ComputeBorderPixel(
                            x + 0.5f, y + 0.5f, width, height,
                            outerInset, innerInset, outerRadius, innerRadius,
                            rCol, gCol, bCol, baseOpacity);
                    }
                }

                Marshal.Copy(rowBuffer, 0, dstRow, width);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rowBuffer);
        }

        entry.LastX = screenX;
        entry.LastY = screenY;
        PresentOverlayDib(entry, windowAlpha);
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
