using System.Runtime.InteropServices;

namespace SteamEdgeHide;

/// <summary>
/// 无外部依赖的软件图标提取与主色调智能取色缓存服务。
/// 负责提取 32bpp BGRA 图标像素、色相聚类取色、以及 WCAG 2.1 对比度兜底计算。
/// </summary>
public static class AppIconColorExtractor
{
    public sealed class CachedAppVisual
    {
        public required int IconWidth { get; init; }
        public required int IconHeight { get; init; }
        /// <summary>32bpp BGRA（非预乘直通 Alpha），供 GDI+ 缩放绘制。</summary>
        public required byte[] IconBgraPixels { get; init; }
        public required bool HasDominantColor { get; init; }
        public required byte DominantR { get; init; }
        public required byte DominantG { get; init; }
        public required byte DominantB { get; init; }
    }

    private sealed class CacheEntry
    {
        public required string Key { get; init; }
        public CachedAppVisual? Visual { get; set; }
        public long NegativeExpiresTick { get; set; }
    }

    private const int MaxCacheEntries = 128;
    private const long NegativeCacheTtlMs = 20_000;
    private static readonly object s_cacheGate = new();
    private static readonly Dictionary<string, LinkedListNode<CacheEntry>> s_cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<CacheEntry> s_lruOrder = new();

    public static void ClearCache()
    {
        lock (s_cacheGate)
        {
            s_cache.Clear();
            s_lruOrder.Clear();
        }
    }

    public static bool TryPeekCachedVisual(
        IntPtr hwnd,
        string? processName,
        string? explicitExePath,
        out CachedAppVisual? visual,
        out bool isNegativeCached)
    {
        visual = null;
        isNegativeCached = false;

        bool isUwpHost = string.Equals(processName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
        string cacheKey = isUwpHost && hwnd != IntPtr.Zero
            ? $"hwnd:{hwnd.ToInt64()}"
            : (!string.IsNullOrWhiteSpace(explicitExePath) ? explicitExePath : $"proc:{processName ?? string.Empty}");

        if (string.IsNullOrWhiteSpace(cacheKey))
            return false;

        long now = Environment.TickCount64;
        lock (s_cacheGate)
        {
            if (s_cache.TryGetValue(cacheKey, out var node))
            {
                if (node.Value.Visual != null)
                {
                    visual = node.Value.Visual;
                    return true;
                }
                if (now < node.Value.NegativeExpiresTick)
                {
                    isNegativeCached = true;
                }
            }
        }
        return false;
    }

    public static CachedAppVisual? GetVisual(IntPtr hwnd, uint pid, string? processName, string? explicitExePath = null)
    {
        string? exePath = !string.IsNullOrWhiteSpace(explicitExePath)
            ? explicitExePath
            : (pid != 0 ? NativeMethods.GetProcessFullPath(pid) : null);

        bool isUwpHost = string.Equals(processName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
        string cacheKey = isUwpHost && hwnd != IntPtr.Zero
            ? $"hwnd:{hwnd.ToInt64()}"
            : (!string.IsNullOrWhiteSpace(exePath) ? exePath : $"proc:{processName ?? string.Empty}");

        if (string.IsNullOrWhiteSpace(cacheKey))
            return null;

        long now = Environment.TickCount64;
        lock (s_cacheGate)
        {
            if (s_cache.TryGetValue(cacheKey, out var node))
            {
                if (node.Value.Visual != null)
                {
                    s_lruOrder.Remove(node);
                    s_lruOrder.AddFirst(node);
                    return node.Value.Visual;
                }

                if (now < node.Value.NegativeExpiresTick)
                {
                    s_lruOrder.Remove(node);
                    s_lruOrder.AddFirst(node);
                    return null;
                }

                // 负缓存已过期：移除后允许重新尝试提取
                s_lruOrder.Remove(node);
                s_cache.Remove(cacheKey);
            }
        }

        CachedAppVisual? extracted = ExtractVisualCore(hwnd, exePath);
        long writeNow = Environment.TickCount64;

        lock (s_cacheGate)
        {
            if (s_cache.TryGetValue(cacheKey, out var existing))
            {
                existing.Value.Visual = extracted;
                existing.Value.NegativeExpiresTick = extracted == null ? writeNow + NegativeCacheTtlMs : 0;
                s_lruOrder.Remove(existing);
                s_lruOrder.AddFirst(existing);
            }
            else
            {
                var entry = new CacheEntry
                {
                    Key = cacheKey,
                    Visual = extracted,
                    NegativeExpiresTick = extracted == null ? writeNow + NegativeCacheTtlMs : 0
                };
                var newNode = s_lruOrder.AddFirst(entry);
                s_cache[cacheKey] = newNode;

                while (s_cache.Count > MaxCacheEntries && s_lruOrder.Last is { } oldest)
                {
                    s_lruOrder.RemoveLast();
                    s_cache.Remove(oldest.Value.Key);
                }
            }
        }

        return extracted;
    }

    public static (byte R, byte G, byte B) ResolveReadableTextColor(byte bgR, byte bgG, byte bgB)
    {
        double bgLum = ComputeRelativeLuminance(bgR, bgG, bgB);
        double whiteContrast = ComputeContrastRatio(1.0, bgLum);
        double darkLum = ComputeRelativeLuminance(9, 9, 11);
        double darkContrast = ComputeContrastRatio(bgLum, darkLum);
        return whiteContrast >= darkContrast ? ((byte)255, (byte)255, (byte)255) : ((byte)9, (byte)9, (byte)11);
    }

    /// <summary>
    /// 柔化原主色调用于书签背景填充，并确保文字在底色上满足 WCAG 2.1 可读对比度 (>= 4.5:1)。
    /// </summary>
    public static (byte BgR, byte BgG, byte BgB, byte TextR, byte TextG, byte TextB) BuildSoftBookmarkPalette(
        byte rawR,
        byte rawG,
        byte rawB,
        bool isDarkTheme)
    {
        RgbToHsl(rawR, rawG, rawB, out float h, out float s, out float l);
        float targetS = s < 0.08f ? s : Math.Clamp(s, 0.28f, 0.72f);
        float targetL = isDarkTheme
            ? Math.Clamp(l, 0.24f, 0.56f)
            : Math.Clamp(l, 0.34f, 0.74f);

        HslToRgb(h, targetS, targetL, out byte r, out byte g, out byte b);
        var (tr, tg, tb) = EnsureContrastWithAdjustment(ref r, ref g, ref b, minRatio: 4.5);
        return (r, g, b, tr, tg, tb);
    }

    /// <summary>
    /// 提炼用于「侧边高亮色条 / 边框」的高辨识度主色调。
    /// </summary>
    public static (byte R, byte G, byte B) BuildAccentBarColor(byte rawR, byte rawG, byte rawB)
    {
        RgbToHsl(rawR, rawG, rawB, out float h, out float s, out float l);
        float targetS = s < 0.08f ? s : Math.Clamp(s, 0.45f, 0.88f);
        float targetL = Math.Clamp(l, 0.38f, 0.66f);
        HslToRgb(h, targetS, targetL, out byte r, out byte g, out byte b);
        return (r, g, b);
    }

    /// <summary>
    /// 构建「常驻标签罗列 · 纯色醒目」模式的高饱和主色填充与 WCAG >= 4.5:1 自动深黑/纯白文字色。
    /// </summary>
    public static (byte BgR, byte BgG, byte BgB, byte TextR, byte TextG, byte TextB) BuildVibrantBookmarkPalette(
        byte rawR,
        byte rawG,
        byte rawB)
    {
        var (r, g, b) = BuildAccentBarColor(rawR, rawG, rawB);
        var (tr, tg, tb) = EnsureContrastWithAdjustment(ref r, ref g, ref b, minRatio: 4.5);
        return (r, g, b, tr, tg, tb);
    }

    private static (byte TextR, byte TextG, byte TextB) EnsureContrastWithAdjustment(
        ref byte bgR,
        ref byte bgG,
        ref byte bgB,
        double minRatio)
    {
        double darkLum = ComputeRelativeLuminance(9, 9, 11);
        var (tr, tg, tb) = ResolveReadableTextColor(bgR, bgG, bgB);
        double targetLum = tr == 255 ? 1.0 : darkLum;

        double ratio = ComputeContrastRatio(ComputeRelativeLuminance(bgR, bgG, bgB), targetLum);
        if (ratio >= minRatio)
            return (tr, tg, tb);

        RgbToHsl(bgR, bgG, bgB, out float h, out float s, out float l);
        float step = tr == 255 ? -0.045f : +0.045f;

        for (int i = 0; i < 18; i++)
        {
            l = Math.Clamp(l + step, 0.06f, 0.94f);
            HslToRgb(h, s, l, out bgR, out bgG, out bgB);
            ratio = ComputeContrastRatio(ComputeRelativeLuminance(bgR, bgG, bgB), targetLum);
            if (ratio >= minRatio)
                break;
        }

        return (tr, tg, tb);
    }

    public static double ComputeRelativeLuminance(byte r, byte g, byte b)
    {
        static double Linearize(byte c)
        {
            double s = c / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(r) + 0.7152 * Linearize(g) + 0.0722 * Linearize(b);
    }

    public static double ComputeContrastRatio(double l1, double l2)
    {
        double hi = Math.Max(l1, l2);
        double lo = Math.Min(l1, l2);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static CachedAppVisual? ExtractVisualCore(IntPtr hwnd, string? exePath)
    {
        IntPtr hIcon = IntPtr.Zero;
        bool ownsIcon = false;

        if (hwnd != IntPtr.Zero && hwnd.ToInt64() > 0 && NativeMethods.IsWindow(hwnd))
        {
            const uint smtoFlags = NativeMethods.SMTO_ABORTIFHUNG;
            if (NativeMethods.SendMessageTimeoutW(hwnd, NativeMethods.WM_GETICON, new IntPtr(1), IntPtr.Zero, smtoFlags, 80, out IntPtr bigIcon) != IntPtr.Zero &&
                bigIcon != IntPtr.Zero)
            {
                hIcon = bigIcon;
            }
            else if (NativeMethods.SendMessageTimeoutW(hwnd, NativeMethods.WM_GETICON, new IntPtr(2), IntPtr.Zero, smtoFlags, 80, out IntPtr small2) != IntPtr.Zero &&
                     small2 != IntPtr.Zero)
            {
                hIcon = small2;
            }
            else if (NativeMethods.SendMessageTimeoutW(hwnd, NativeMethods.WM_GETICON, IntPtr.Zero, IntPtr.Zero, smtoFlags, 80, out IntPtr smallIcon) != IntPtr.Zero &&
                     smallIcon != IntPtr.Zero)
            {
                hIcon = smallIcon;
            }
            else
            {
                IntPtr clsIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
                if (clsIcon == IntPtr.Zero)
                    clsIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICONSM);
                if (clsIcon != IntPtr.Zero)
                    hIcon = clsIcon;
            }
        }

        if (hIcon == IntPtr.Zero && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            var shfi = new NativeMethods.SHFILEINFOW();
            const uint SHGFI_ICON = 0x000000100;
            const uint SHGFI_LARGEICON = 0x000000000;
            if (NativeMethods.SHGetFileInfoW(exePath, 0, ref shfi, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(), SHGFI_ICON | SHGFI_LARGEICON) != IntPtr.Zero &&
                shfi.hIcon != IntPtr.Zero)
            {
                hIcon = shfi.hIcon;
                ownsIcon = true;
            }
            else
            {
                var large = new IntPtr[1];
                if (NativeMethods.ExtractIconExW(exePath, 0, large, null, 1) > 0 && large[0] != IntPtr.Zero)
                {
                    hIcon = large[0];
                    ownsIcon = true;
                }
                else
                {
                    var iconPathSb = new System.Text.StringBuilder(exePath, 260);
                    ushort iconIdx = 0;
                    IntPtr assocIcon = NativeMethods.ExtractAssociatedIconW(IntPtr.Zero, iconPathSb, ref iconIdx);
                    if (assocIcon != IntPtr.Zero)
                    {
                        hIcon = assocIcon;
                        ownsIcon = true;
                    }
                }
            }
        }

        if (hIcon == IntPtr.Zero)
            return null;

        try
        {
            if (!TryExtractIconBgra(hIcon, out int w, out int h, out byte[] pixels))
                return null;

            bool hasDom = TryExtractDominantColor(w, h, pixels, out byte dr, out byte dg, out byte db);
            return new CachedAppVisual
            {
                IconWidth = w,
                IconHeight = h,
                IconBgraPixels = pixels,
                HasDominantColor = hasDom,
                DominantR = dr,
                DominantG = dg,
                DominantB = db
            };
        }
        finally
        {
            if (ownsIcon && hIcon != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(hIcon);
            }
        }
    }

    private static bool TryExtractIconBgra(IntPtr hIcon, out int width, out int height, out byte[] pixels)
    {
        width = 0;
        height = 0;
        pixels = [];

        if (!NativeMethods.GetIconInfo(hIcon, out var iconInfo))
            return false;

        try
        {
            if (iconInfo.hbmColor == IntPtr.Zero)
                return false;

            if (NativeMethods.GetObjectW(iconInfo.hbmColor, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bmp) == 0 ||
                bmp.bmWidth <= 0 || bmp.bmHeight <= 0 || bmp.bmWidth > 512 || bmp.bmHeight > 512)
            {
                return false;
            }

            width = bmp.bmWidth;
            height = bmp.bmHeight;
            pixels = new byte[width * height * 4];

            var bih = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
                return false;

            try
            {
                int lines = NativeMethods.GetDIBits(screenDc, iconInfo.hbmColor, 0, (uint)height, pixels, ref bih, 0);
                if (lines <= 0)
                    return false;

                bool hasAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0)
                    {
                        hasAlpha = true;
                        break;
                    }
                }

                // 兼容不含 32 位 Alpha 通道的传统图标：从 1bpp Mask 补全透明度
                if (!hasAlpha && iconInfo.hbmMask != IntPtr.Zero)
                {
                    byte[] maskBytes = new byte[width * height * 4];
                    var maskBih = bih;
                    if (NativeMethods.GetDIBits(screenDc, iconInfo.hbmMask, 0, (uint)height, maskBytes, ref maskBih, 0) > 0)
                    {
                        for (int i = 0; i < pixels.Length; i += 4)
                        {
                            bool isTransparent = maskBytes[i] > 127;
                            pixels[i + 3] = isTransparent ? (byte)0 : (byte)255;
                        }
                    }
                }

                return true;
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        finally
        {
            if (iconInfo.hbmColor != IntPtr.Zero)
                NativeMethods.DeleteObject(iconInfo.hbmColor);
            if (iconInfo.hbmMask != IntPtr.Zero)
                NativeMethods.DeleteObject(iconInfo.hbmMask);
        }
    }

    public static bool TryExtractDominantColor(int width, int height, byte[] bgra, out byte r, out byte g, out byte b)
    {
        r = 0;
        g = 0;
        b = 0;

        const int bucketCount = 24;
        Span<double> bucketWeight = stackalloc double[bucketCount];
        Span<double> bucketR = stackalloc double[bucketCount];
        Span<double> bucketG = stackalloc double[bucketCount];
        Span<double> bucketB = stackalloc double[bucketCount];

        float cx = (width - 1) * 0.5f;
        float cy = (height - 1) * 0.5f;
        float maxDist = MathF.Max(1f, MathF.Sqrt(cx * cx + cy * cy));
        double totalWeight = 0;

        int stride = width * 4;
        for (int y = 0; y < height; y++)
        {
            int rowOff = y * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = rowOff + x * 4;
                byte pb = bgra[idx];
                byte pg = bgra[idx + 1];
                byte pr = bgra[idx + 2];
                byte pa = bgra[idx + 3];

                if (pa < 110) continue;

                RgbToHsl(pr, pg, pb, out float h, out float s, out float l);
                if (l < 0.09f || l > 0.91f || s < 0.16f)
                    continue;

                float dx = x - cx;
                float dy = y - cy;
                float centerBias = 0.65f + 0.35f * (1f - MathF.Min(1f, MathF.Sqrt(dx * dx + dy * dy) / maxDist));
                double w = (pa / 255.0) * (0.30 + 0.70 * s) * centerBias;

                int bucket = Math.Clamp((int)(h / (360f / bucketCount)), 0, bucketCount - 1);
                bucketWeight[bucket] += w;
                bucketR[bucket] += pr * w;
                bucketG[bucket] += pg * w;
                bucketB[bucket] += pb * w;
                totalWeight += w;
            }
        }

        if (totalWeight < 1.5)
            return false;

        int bestIdx = 0;
        double bestWeight = -1;
        for (int i = 0; i < bucketCount; i++)
        {
            if (bucketWeight[i] > bestWeight)
            {
                bestWeight = bucketWeight[i];
                bestIdx = i;
            }
        }

        if (bestWeight <= 0)
            return false;

        r = (byte)Math.Clamp(Math.Round(bucketR[bestIdx] / bestWeight), 0, 255);
        g = (byte)Math.Clamp(Math.Round(bucketG[bestIdx] / bestWeight), 0, 255);
        b = (byte)Math.Clamp(Math.Round(bucketB[bestIdx] / bestWeight), 0, 255);
        return true;
    }

    public static void RgbToHsl(byte rByte, byte gByte, byte bByte, out float h, out float s, out float l)
    {
        float r = rByte / 255f;
        float g = gByte / 255f;
        float b = bByte / 255f;

        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;

        l = (max + min) * 0.5f;
        if (delta < 1e-5f)
        {
            h = 0f;
            s = 0f;
            return;
        }

        s = l > 0.5f ? delta / (2f - max - min) : delta / (max + min);

        if (max == r)
            h = ((g - b) / delta + (g < b ? 6f : 0f)) * 60f;
        else if (max == g)
            h = ((b - r) / delta + 2f) * 60f;
        else
            h = ((r - g) / delta + 4f) * 60f;
    }

    public static void HslToRgb(float h, float s, float l, out byte r, out byte g, out byte b)
    {
        if (s <= 1e-4f)
        {
            byte v = (byte)Math.Clamp(MathF.Round(l * 255f), 0, 255);
            r = g = b = v;
            return;
        }

        float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        float p = 2f * l - q;
        float hk = h / 360f;

        static float HueToChannel(float p, float q, float t)
        {
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 0.5f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }

        r = (byte)Math.Clamp(MathF.Round(HueToChannel(p, q, hk + 1f / 3f) * 255f), 0, 255);
        g = (byte)Math.Clamp(MathF.Round(HueToChannel(p, q, hk) * 255f), 0, 255);
        b = (byte)Math.Clamp(MathF.Round(HueToChannel(p, q, hk - 1f / 3f) * 255f), 0, 255);
    }
}
