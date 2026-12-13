using System.IO;
using System.Runtime.InteropServices;

namespace SteamEdgeHide;

/// <summary>
/// 纯 Flat GDI+ 字体字重语义。
/// </summary>
internal enum GdiFontWeight
{
    Regular = 0,
    Medium = 1,
    Bold = 2
}

/// <summary>
/// 纯 Flat GDI+ (gdiplus.dll) 统一字体与文本渲染提供器（零 System.Drawing 依赖）。
/// - 独立双 PrivateFontCollection 隔离 Regular / Medium 静态 TTF，传 FontStyleRegular(0) 彻底规避伪粗体；
/// - 支持后台 WarmupAsync 异步预热，预热前及资产缺失时自动无感降级至 Microsoft YaHei UI -> Microsoft YaHei -> Segoe UI；
/// - 线程安全缓存 (Weight, QuarterPx) 字体句柄与常用 StringFormat，退出时按严格顺序统一释放。
/// </summary>
internal static class GdiFontProvider
{
    private const int FontStyleRegular = 0;
    private const int FontStyleBold = 1;
    private const int UnitPixel = 2;
    private const int StringFormatFlagsNoWrap = 0x1000;
    private const int StringTrimmingEllipsisCharacter = 3;
    private const int TextRenderingHintAntiAliasGridFit = 3;
    private const int TextRenderingHintAntiAlias = 4;
    private const int PixelOffsetModeDefault = 0;
    private const int PixelOffsetModeHighQuality = 2;
    private const int MaxCachedFonts = 128;

    private static readonly object s_lock = new();
    private static bool s_shutdown;
    private static int s_warmupStarted;
    private static bool s_privateFontsLoaded;

    private static IntPtr s_regularCollection;
    private static IntPtr s_mediumCollection;
    // 下列两个 Family 指针归属于对应的 PrivateFontCollection，释放时严禁单独调用 GdipDeleteFontFamily
    private static IntPtr s_regularPrivateFamily;
    private static IntPtr s_mediumPrivateFamily;
    // 独立创建的系统回退 Family，退出时需显式调用 GdipDeleteFontFamily
    private static IntPtr s_fallbackFamily;

    private static readonly Dictionary<(GdiFontWeight Weight, int QuarterPx), IntPtr> s_fontCache = new();
    // 预热切换前已分发的旧回退字体延后至 Shutdown 统一释放，彻底杜绝并发绘制 Use-After-Free
    private static readonly List<IntPtr> s_retiredFonts = [];
    private static readonly Dictionary<(bool SingleLine, int HorizontalAlign, bool Typographic), IntPtr> s_formatCache = new();

    /// <summary>
    /// 指示内置静态 HarmonyOS Sans SC 私有字体是否已成功加载生效。
    /// </summary>
    public static bool IsPrivateFontActive
    {
        get
        {
            lock (s_lock)
            {
                return s_privateFontsLoaded && !s_shutdown;
            }
        }
    }

    /// <summary>
    /// 后台异步加载内置 HarmonyOS_Sans_SC_Regular.ttf 与 HarmonyOS_Sans_SC_Medium.ttf。
    /// 预热完成前调用绘制会自动使用系统回退字体；加载完成后原子切换并触发可选重绘回调。
    /// </summary>
    public static Task WarmupAsync(Action? onLoaded = null)
    {
        // 先在调用方线程确保 GDI+ 已初始化，避免与 UI 线程并发调用 GdiplusStartup
        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized)
            return Task.CompletedTask;

        if (Interlocked.CompareExchange(ref s_warmupStarted, 1, 0) != 0)
        {
            if (IsPrivateFontActive && onLoaded != null)
            {
                try { onLoaded(); } catch { }
            }
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            IntPtr regCol = IntPtr.Zero;
            IntPtr regFam = IntPtr.Zero;
            IntPtr medCol = IntPtr.Zero;
            IntPtr medFam = IntPtr.Zero;

            try
            {
                string? regularPath = ResolveFontAssetPath("HarmonyOS_Sans_SC_Regular.ttf");
                string? mediumPath = ResolveFontAssetPath("HarmonyOS_Sans_SC_Medium.ttf");

                if (!string.IsNullOrEmpty(regularPath))
                    TryLoadPrivateCollection(regularPath, out regCol, out regFam);

                if (!string.IsNullOrEmpty(mediumPath))
                    TryLoadPrivateCollection(mediumPath, out medCol, out medFam);

                bool anyLoaded = regFam != IntPtr.Zero || medFam != IntPtr.Zero;
                bool notify = false;

                lock (s_lock)
                {
                    if (s_shutdown || !anyLoaded)
                    {
                        DeletePrivateCollectionSafe(ref regCol);
                        DeletePrivateCollectionSafe(ref medCol);
                        return;
                    }

                    // 移交私有集合所有权；把预热前生成的回退字体迁入待释放列表，后续新请求全量命中私有字体
                    s_regularCollection = regCol;
                    s_regularPrivateFamily = regFam;
                    s_mediumCollection = medCol;
                    s_mediumPrivateFamily = medFam;
                    regCol = IntPtr.Zero;
                    medCol = IntPtr.Zero;

                    if (s_fontCache.Count > 0)
                    {
                        foreach (IntPtr oldFont in s_fontCache.Values)
                        {
                            if (oldFont != IntPtr.Zero)
                                s_retiredFonts.Add(oldFont);
                        }
                        s_fontCache.Clear();
                    }

                    s_privateFontsLoaded = true;
                    notify = true;
                }

                if (notify && onLoaded != null)
                {
                    try { onLoaded(); } catch { }
                }
            }
            catch
            {
                DeletePrivateCollectionSafe(ref regCol);
                DeletePrivateCollectionSafe(ref medCol);
            }
        });
    }

    /// <summary>
    /// 获取目标字重对应的 GpFontFamily 句柄与实际应传入的 GDI+ FontStyle。
    /// 专供 DesktopLyricOverlay 的 GdipAddPathString 等直接接收 FontFamily 的接口使用。
    /// 返回的句柄由 GdiFontProvider 托管生命周期，调用方严禁调用 GdipDeleteFontFamily。
    /// </summary>
    public static IntPtr GetFontFamily(GdiFontWeight weight, out int effectiveStyle)
    {
        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized)
        {
            effectiveStyle = FontStyleRegular;
            return IntPtr.Zero;
        }

        lock (s_lock)
        {
            if (s_shutdown)
            {
                effectiveStyle = FontStyleRegular;
                return IntPtr.Zero;
            }

            return ResolveFamilyLocked(weight, out effectiveStyle);
        }
    }

    /// <summary>
    /// 获取线程安全缓存的 GpFont 句柄（像素单位，0.25px 量化）。
    /// 返回的句柄由 GdiFontProvider 托管生命周期，调用方严禁调用 GdipDeleteFont。
    /// </summary>
    public static IntPtr GetFont(GdiFontWeight weight, float sizePx)
    {
        BookmarkGdiPlus.EnsureInitialized();
        if (!BookmarkGdiPlus.IsInitialized)
            return IntPtr.Zero;

        int quarterPx = QuantizeQuarterPx(sizePx);
        var key = (weight, quarterPx);

        lock (s_lock)
        {
            if (s_shutdown)
                return IntPtr.Zero;

            if (s_fontCache.TryGetValue(key, out IntPtr cached) && cached != IntPtr.Zero)
                return cached;

            IntPtr family = ResolveFamilyLocked(weight, out int style);
            if (family == IntPtr.Zero)
                return IntPtr.Zero;

            float quantSize = quarterPx * 0.25f;
            if (BookmarkGdiPlus.GdipCreateFont(family, quantSize, style, UnitPixel, out IntPtr font) != 0 || font == IntPtr.Zero)
                return IntPtr.Zero;

            if (s_fontCache.Count < MaxCachedFonts)
            {
                s_fontCache[key] = font;
            }
            else
            {
                // 超出缓存硬上限时将最早一批句柄迁入退休队列，维持热表有界且不引发悬空指针
                if (s_retiredFonts.Count < MaxCachedFonts * 4)
                {
                    foreach (IntPtr old in s_fontCache.Values)
                    {
                        if (old != IntPtr.Zero)
                            s_retiredFonts.Add(old);
                    }
                    s_fontCache.Clear();
                    s_fontCache[key] = font;
                }
                else
                {
                    s_retiredFonts.Add(font);
                }
            }

            return font;
        }
    }

    /// <summary>
    /// 统一高清 GDI+ 文本绘制入口（复用缓存字体与 StringFormat，自动按 DPI 配置抗锯齿与像素对齐）。
    /// </summary>
    /// <param name="horizontalAlign">0=左对齐(Near)，1=居中(Center)，2=右对齐(Far)。</param>
    public static void DrawText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        GdiFontWeight weight = GdiFontWeight.Regular,
        bool singleLine = true,
        int horizontalAlign = 0,
        bool typographic = true,
        float dpiScale = 1f,
        bool restoreGraphicsState = false)
    {
        if (g == IntPtr.Zero || string.IsNullOrEmpty(text) || w < 4f || h < 4f)
            return;

        IntPtr font = GetFont(weight, fontSizePx);
        if (font == IntPtr.Zero)
            return;

        int clampedAlign = Math.Clamp(horizontalAlign, 0, 2);
        IntPtr fmt = GetStringFormat(singleLine, clampedAlign, typographic);
        if (fmt == IntPtr.Zero)
            return;

        if (BookmarkGdiPlus.GdipCreateSolidFill(argbColor, out IntPtr brush) != 0 || brush == IntPtr.Zero)
            return;

        try
        {
            int renderHint = dpiScale <= 1.25f
                ? TextRenderingHintAntiAliasGridFit
                : TextRenderingHintAntiAlias;

            BookmarkGdiPlus.GdipSetPixelOffsetMode(g, PixelOffsetModeDefault);
            BookmarkGdiPlus.GdipSetTextRenderingHint(g, renderHint);
            BookmarkGdiPlus.GdipSetTextContrast(g, 0);

            var rect = typographic
                ? new BookmarkGdiPlus.RectF
                {
                    X = MathF.Round(x),
                    Y = MathF.Round(y),
                    Width = MathF.Round(w),
                    Height = MathF.Round(h)
                }
                : new BookmarkGdiPlus.RectF { X = x, Y = y, Width = w, Height = h };

            BookmarkGdiPlus.GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);

            if (restoreGraphicsState)
            {
                BookmarkGdiPlus.GdipSetPixelOffsetMode(g, PixelOffsetModeHighQuality);
                BookmarkGdiPlus.GdipSetTextRenderingHint(g, TextRenderingHintAntiAlias);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeleteBrush(brush);
        }
    }

    /// <summary>
    /// 统一竖排逐字绘制入口（供侧边竖排书签复用缓存字体与居中格式）。
    /// </summary>
    public static void DrawVerticalText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        GdiFontWeight weight = GdiFontWeight.Medium,
        float stepFactor = 1.18f,
        float dpiScale = 1f,
        bool restoreGraphicsState = false)
    {
        if (g == IntPtr.Zero || string.IsNullOrEmpty(text) || w < 4f || h < fontSizePx)
            return;

        IntPtr font = GetFont(weight, fontSizePx);
        if (font == IntPtr.Zero)
            return;

        IntPtr fmt = GetStringFormat(singleLine: true, horizontalAlign: 1, typographic: false);
        if (fmt == IntPtr.Zero)
            return;

        if (BookmarkGdiPlus.GdipCreateSolidFill(argbColor, out IntPtr brush) != 0 || brush == IntPtr.Zero)
            return;

        try
        {
            BookmarkGdiPlus.GdipSetPixelOffsetMode(g, PixelOffsetModeDefault);
            BookmarkGdiPlus.GdipSetTextRenderingHint(g, TextRenderingHintAntiAliasGridFit);
            BookmarkGdiPlus.GdipSetTextContrast(g, 0);

            float step = fontSizePx * Math.Clamp(stepFactor, 1.0f, 1.6f);
            int maxChars = Math.Max(1, (int)Math.Floor(h / step));
            bool truncated = text.Length > maxChars;
            int drawCount = truncated ? Math.Max(1, maxChars - 1) : text.Length;

            float totalH = (truncated ? maxChars : drawCount) * step;
            float startY = y + Math.Max(0f, (h - totalH) * 0.5f);

            for (int i = 0; i < drawCount; i++)
            {
                string ch = text[i].ToString();
                var rect = new BookmarkGdiPlus.RectF { X = x, Y = startY + i * step, Width = w, Height = step };
                BookmarkGdiPlus.GdipDrawString(g, ch, ch.Length, font, ref rect, fmt, brush);
            }

            if (truncated && maxChars >= 2)
            {
                var rect = new BookmarkGdiPlus.RectF { X = x, Y = startY + drawCount * step, Width = w, Height = step };
                BookmarkGdiPlus.GdipDrawString(g, "…", 1, font, ref rect, fmt, brush);
            }

            if (restoreGraphicsState)
            {
                BookmarkGdiPlus.GdipSetPixelOffsetMode(g, PixelOffsetModeHighQuality);
                BookmarkGdiPlus.GdipSetTextRenderingHint(g, TextRenderingHintAntiAlias);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeleteBrush(brush);
        }
    }

    /// <summary>
    /// 进程退出时统一清理全部 GDI+ 字体资源。
    /// 必须晚于所有悬浮窗 Overlay 的 Dispose() 调用，释放顺序严格为：
    /// GdipDeleteFont -> GdipDeleteStringFormat -> 回退 GdipDeleteFontFamily -> GdipDeletePrivateFontCollection(ref)。
    /// </summary>
    public static void Shutdown()
    {
        lock (s_lock)
        {
            if (s_shutdown)
                return;
            s_shutdown = true;
            s_privateFontsLoaded = false;

            // 1. 先释放全部 GpFont*
            foreach (IntPtr font in s_fontCache.Values)
            {
                if (font != IntPtr.Zero)
                {
                    try { BookmarkGdiPlus.GdipDeleteFont(font); } catch { }
                }
            }
            s_fontCache.Clear();

            foreach (IntPtr font in s_retiredFonts)
            {
                if (font != IntPtr.Zero)
                {
                    try { BookmarkGdiPlus.GdipDeleteFont(font); } catch { }
                }
            }
            s_retiredFonts.Clear();

            // 2. 释放全部缓存的 GpStringFormat*
            foreach (IntPtr fmt in s_formatCache.Values)
            {
                if (fmt != IntPtr.Zero)
                {
                    try { BookmarkGdiPlus.GdipDeleteStringFormat(fmt); } catch { }
                }
            }
            s_formatCache.Clear();

            // 3. 仅释放独立创建的系统回退 Family（私有集合内的 Family 随集合释放）
            if (s_fallbackFamily != IntPtr.Zero)
            {
                try { BookmarkGdiPlus.GdipDeleteFontFamily(s_fallbackFamily); } catch { }
                s_fallbackFamily = IntPtr.Zero;
            }

            // 4. 释放两个独立 PrivateFontCollection（必须传 ref IntPtr）
            s_regularPrivateFamily = IntPtr.Zero;
            s_mediumPrivateFamily = IntPtr.Zero;
            DeletePrivateCollectionSafe(ref s_regularCollection);
            DeletePrivateCollectionSafe(ref s_mediumCollection);
        }
    }

    private static IntPtr ResolveFamilyLocked(GdiFontWeight weight, out int effectiveStyle)
    {
        switch (weight)
        {
            case GdiFontWeight.Medium:
                if (s_mediumPrivateFamily != IntPtr.Zero)
                {
                    // 原生 Medium 静态 TTF 搭配 FontStyleRegular(0)，100% 根除 GDI+ 伪粗体
                    effectiveStyle = FontStyleRegular;
                    return s_mediumPrivateFamily;
                }
                if (s_regularPrivateFamily != IntPtr.Zero)
                {
                    effectiveStyle = FontStyleBold;
                    return s_regularPrivateFamily;
                }
                effectiveStyle = FontStyleBold;
                return EnsureFallbackFamilyLocked();

            case GdiFontWeight.Bold:
                if (s_mediumPrivateFamily != IntPtr.Zero)
                {
                    effectiveStyle = FontStyleBold;
                    return s_mediumPrivateFamily;
                }
                if (s_regularPrivateFamily != IntPtr.Zero)
                {
                    effectiveStyle = FontStyleBold;
                    return s_regularPrivateFamily;
                }
                effectiveStyle = FontStyleBold;
                return EnsureFallbackFamilyLocked();

            default:
                effectiveStyle = FontStyleRegular;
                if (s_regularPrivateFamily != IntPtr.Zero)
                    return s_regularPrivateFamily;
                return EnsureFallbackFamilyLocked();
        }
    }

    private static IntPtr EnsureFallbackFamilyLocked()
    {
        if (s_fallbackFamily != IntPtr.Zero)
            return s_fallbackFamily;

        string[] candidates = ["Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI"];
        foreach (string name in candidates)
        {
            if (BookmarkGdiPlus.GdipCreateFontFamilyFromName(name, IntPtr.Zero, out IntPtr fam) == 0 && fam != IntPtr.Zero)
            {
                s_fallbackFamily = fam;
                return fam;
            }
        }

        return IntPtr.Zero;
    }

    private static IntPtr GetStringFormat(bool singleLine, int horizontalAlign, bool typographic)
    {
        var key = (singleLine, horizontalAlign, typographic);

        lock (s_lock)
        {
            if (s_shutdown)
                return IntPtr.Zero;

            if (s_formatCache.TryGetValue(key, out IntPtr cached) && cached != IntPtr.Zero)
                return cached;

            IntPtr fmt = IntPtr.Zero;
            IntPtr genericTypo = IntPtr.Zero;

            try
            {
                if (typographic)
                {
                    if (BookmarkGdiPlus.GdipStringFormatGetGenericTypographic(out genericTypo) == 0 && genericTypo != IntPtr.Zero)
                    {
                        _ = BookmarkGdiPlus.GdipCloneStringFormat(genericTypo, out fmt);
                    }
                }

                if (fmt == IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreateStringFormat(0, 0x0804, out fmt) != 0 || fmt == IntPtr.Zero)
                        return IntPtr.Zero;
                }

                _ = BookmarkGdiPlus.GdipGetStringFormatFlags(fmt, out int baseFlags);
                if (singleLine)
                {
                    BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, baseFlags | StringFormatFlagsNoWrap);
                    BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 1 /* Center */);
                }
                else
                {
                    BookmarkGdiPlus.GdipSetStringFormatFlags(fmt, baseFlags & ~StringFormatFlagsNoWrap);
                    BookmarkGdiPlus.GdipSetStringFormatLineAlign(fmt, 0 /* Near */);
                }

                BookmarkGdiPlus.GdipSetStringFormatTrimming(fmt, StringTrimmingEllipsisCharacter);
                BookmarkGdiPlus.GdipSetStringFormatAlign(fmt, horizontalAlign);

                s_formatCache[key] = fmt;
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
    }

    private static int QuantizeQuarterPx(float sizePx)
    {
        float clamped = Math.Clamp(sizePx, 6f, 128f);
        return Math.Clamp((int)MathF.Round(clamped * 4f), 24, 512);
    }

    private static string? ResolveFontAssetPath(string fileName)
    {
        try
        {
            string primary = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", fileName);
            if (File.Exists(primary))
                return primary;

            string secondary = Path.Combine(AppConfig.BaseDir, "Assets", "Fonts", fileName);
            if (File.Exists(secondary))
                return secondary;
        }
        catch
        {
            // Ignore IO/path lookup failures and fall back cleanly
        }
        return null;
    }

    private static bool TryLoadPrivateCollection(string ttfPath, out IntPtr collection, out IntPtr family)
    {
        collection = IntPtr.Zero;
        family = IntPtr.Zero;

        try
        {
            if (GdipNewPrivateFontCollection(out collection) != 0 || collection == IntPtr.Zero)
            {
                collection = IntPtr.Zero;
                return false;
            }

            if (GdipPrivateAddFontFile(collection, ttfPath) != 0)
            {
                DeletePrivateCollectionSafe(ref collection);
                return false;
            }

            if (GdipGetFontCollectionFamilyCount(collection, out int count) != 0 || count <= 0)
            {
                DeletePrivateCollectionSafe(ref collection);
                return false;
            }

            var families = new IntPtr[count];
            if (GdipGetFontCollectionFamilyList(collection, count, families, out int found) != 0 || found <= 0 || families[0] == IntPtr.Zero)
            {
                DeletePrivateCollectionSafe(ref collection);
                return false;
            }

            family = families[0];
            return true;
        }
        catch
        {
            DeletePrivateCollectionSafe(ref collection);
            family = IntPtr.Zero;
            return false;
        }
    }

    private static void DeletePrivateCollectionSafe(ref IntPtr collection)
    {
        if (collection == IntPtr.Zero)
            return;

        try
        {
            GdipDeletePrivateFontCollection(ref collection);
        }
        catch
        {
            // Ignore native cleanup errors on process teardown
        }
        finally
        {
            collection = IntPtr.Zero;
        }
    }

    #region Flat GDI+ PrivateFontCollection P/Invoke

    [DllImport("gdiplus.dll")]
    private static extern int GdipNewPrivateFontCollection(out IntPtr fontCollection);

    // ⚠️ 原生签名为 GpStatus GdipDeletePrivateFontCollection(GpFontCollection **fontCollection)，必须使用 ref IntPtr
    [DllImport("gdiplus.dll")]
    private static extern int GdipDeletePrivateFontCollection(ref IntPtr fontCollection);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    private static extern int GdipPrivateAddFontFile(IntPtr fontCollection, [MarshalAs(UnmanagedType.LPWStr)] string filename);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetFontCollectionFamilyCount(IntPtr fontCollection, out int numFound);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetFontCollectionFamilyList(IntPtr fontCollection, int numSought, [Out] IntPtr[] gpfamilies, out int numFound);

    #endregion
}
