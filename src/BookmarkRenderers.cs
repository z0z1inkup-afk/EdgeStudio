using System.Runtime.InteropServices;

namespace SteamEdgeHide;

internal sealed class BookmarkSlotInfo
{
    public required IntPtr TargetHwnd { get; init; }
    public required string RuleId { get; init; }
    public required string Title { get; init; }
    public AppIconColorExtractor.CachedAppVisual? Visual { get; init; }
    public (byte R, byte G, byte B) AccentRgb { get; init; }
    public bool IsHovered { get; set; }
    public bool IsActiveLocked { get; set; }
    public bool IsPinnedCompare { get; set; }
    public BookmarkSlotState SlotState { get; set; } = BookmarkSlotState.Hidden;
    public bool HasUnreadPulse { get; set; }
    public float UnreadPulseIntensity { get; set; }
}

internal sealed class BookmarkRenderContext
{
    public DockEdge DockEdge { get; set; }
    public double Scale { get; set; } = 1.0;
    public BookmarkStyleSettings Style { get; set; } = new();
    public LuminousDisplayMode LuminousDisplayMode { get; set; } = LuminousDisplayMode.ExpandedList;
    public string Title { get; set; } = "";
    public AppIconColorExtractor.CachedAppVisual? Visual { get; set; }
    public (byte R, byte G, byte B) ThemeAccent { get; set; }
    public bool IsDarkTheme { get; set; }
    public bool IsActiveLocked { get; set; }
    public bool IsPinnedCompare { get; set; }
    public BookmarkSlotState SlotState { get; set; } = BookmarkSlotState.Hidden;
    public bool HasUnreadPulse { get; set; }
    public float UnreadPulseIntensity { get; set; }
    public int OpacityPercent { get; set; } = 65;
    public List<BookmarkSlotInfo> Slots { get; set; } = [];
    public int HoveredSlotIndex { get; set; } = -1;
    public int DragSourceSlotIndex { get; set; } = -1;
    public int DragInsertSlotIndex { get; set; } = -1;
    public bool IsDraggingPosition { get; set; }
}

internal interface IBookmarkRenderer
{
    (int Width, int Height) MeasureIdleSize(BookmarkRenderContext ctx);
    (int Width, int Height) MeasureExpandedSize(BookmarkRenderContext ctx);
    void Render(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow);
}

internal static class BookmarkRendererFactory
{
    private static readonly LuminousThreadRenderer s_luminousThread = new();
    private static readonly MiniDockRenderer s_miniDock = new();

    public static IBookmarkRenderer Get(BookmarkShapeStyle shape) => shape switch
    {
        BookmarkShapeStyle.LuminousThread => s_luminousThread,
        _ => s_miniDock
    };
}

internal static class BookmarkGdiPlus
{
    [StructLayout(LayoutKind.Sequential)]
    public struct GdiPlusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PointF
    {
        public float X;
        public float Y;
    }

    private static IntPtr s_gdiplusToken;
    public static bool IsInitialized { get; private set; }

    public static void EnsureInitialized()
    {
        if (IsInitialized) return;
        var input = new GdiPlusStartupInput { GdiplusVersion = 1 };
        if (GdiplusStartup(out s_gdiplusToken, ref input, IntPtr.Zero) == 0)
        {
            IsInitialized = true;
        }
    }

    public static uint ToArgb(byte a, byte r, byte g, byte b) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    public static (byte BgR, byte BgG, byte BgB, byte BgAlpha, byte TextR, byte TextG, byte TextB, byte BarR, byte BarG, byte BarB)
        ResolveSurfacePalette(
            BookmarkStyleSettings style,
            AppIconColorExtractor.CachedAppVisual? visual,
            bool isDark,
            (byte R, byte G, byte B) themeAccent,
            int opacityPercent)
    {
        byte rawR, rawG, rawB;
        switch (style.ColorMode)
        {
            case BookmarkColorMode.CustomColor:
                (rawR, rawG, rawB) = PinBorderSettings.ParseRgb(style.CustomColorHex);
                break;
            case BookmarkColorMode.FollowTheme:
                (rawR, rawG, rawB) = themeAccent;
                break;
            default:
                if (visual is { HasDominantColor: true })
                    (rawR, rawG, rawB) = (visual.DominantR, visual.DominantG, visual.DominantB);
                else
                    (rawR, rawG, rawB) = themeAccent;
                break;
        }

        var (barR, barG, barB) = AppIconColorExtractor.BuildAccentBarColor(rawR, rawG, rawB);

        if (style.ColorAccentMode == BookmarkColorAccentMode.FrostedAccent)
        {
            byte bgR = isDark ? (byte)24 : (byte)249;
            byte bgG = isDark ? (byte)28 : (byte)250;
            byte bgB = isDark ? (byte)32 : (byte)252;
            byte bgAlpha = isDark ? (byte)224 : (byte)230;
            byte textR = isDark ? (byte)244 : (byte)24;
            byte textG = isDark ? (byte)247 : (byte)28;
            byte textB = isDark ? (byte)250 : (byte)32;
            return (bgR, bgG, bgB, bgAlpha, textR, textG, textB, barR, barG, barB);
        }

        var (softBgR, softBgG, softBgB, txtR, txtG, txtB) =
            AppIconColorExtractor.BuildSoftBookmarkPalette(rawR, rawG, rawB, isDark);
        return (softBgR, softBgG, softBgB, 246, txtR, txtG, txtB, barR, barG, barB);
    }

    public static (byte BgR, byte BgG, byte BgB, byte BgAlpha, byte TextR, byte TextG, byte TextB, byte BarR, byte BarG, byte BarB)
        ResolveExpandedTagPalette(
            BookmarkStyleSettings style,
            AppIconColorExtractor.CachedAppVisual? visual,
            bool isDark,
            (byte R, byte G, byte B) themeAccent)
    {
        byte rawR, rawG, rawB;
        switch (style.ColorMode)
        {
            case BookmarkColorMode.CustomColor:
                (rawR, rawG, rawB) = PinBorderSettings.ParseRgb(style.CustomColorHex);
                break;
            case BookmarkColorMode.FollowTheme:
                (rawR, rawG, rawB) = themeAccent;
                break;
            default:
                if (visual is { HasDominantColor: true })
                    (rawR, rawG, rawB) = (visual.DominantR, visual.DominantG, visual.DominantB);
                else
                    (rawR, rawG, rawB) = themeAccent;
                break;
        }

        var (barR, barG, barB) = AppIconColorExtractor.BuildAccentBarColor(rawR, rawG, rawB);

        if (style.ColorAccentMode == BookmarkColorAccentMode.SolidFill)
        {
            var (bgR, bgG, bgB, txtR, txtG, txtB) = AppIconColorExtractor.BuildVibrantBookmarkPalette(rawR, rawG, rawB);
            return (bgR, bgG, bgB, 248, txtR, txtG, txtB, barR, barG, barB);
        }

        byte glassBgR = isDark ? (byte)24 : (byte)249;
        byte glassBgG = isDark ? (byte)28 : (byte)250;
        byte glassBgB = isDark ? (byte)32 : (byte)252;
        byte glassBgAlpha = isDark ? (byte)228 : (byte)236;
        byte glassTxtR = isDark ? (byte)244 : (byte)24;
        byte glassTxtG = isDark ? (byte)247 : (byte)28;
        byte glassTxtB = isDark ? (byte)250 : (byte)32;
        return (glassBgR, glassBgG, glassBgB, glassBgAlpha, glassTxtR, glassTxtG, glassTxtB, barR, barG, barB);
    }

    public static void DrawDualStrokePath(IntPtr g, IntPtr outerPath, IntPtr? innerPath, float strokePx, float opacityMul = 1f)
    {
        byte outerA = (byte)Math.Clamp(Math.Round(46 * opacityMul), 10, 90);  // ~18%
        byte innerA = (byte)Math.Clamp(Math.Round(72 * opacityMul), 14, 120); // ~28%

        if (GdipCreatePen1(ToArgb(outerA, 0, 0, 0), strokePx, 2, out IntPtr outerPen) == 0 && outerPen != IntPtr.Zero)
        {
            GdipDrawPath(g, outerPen, outerPath);
            GdipDeletePen(outerPen);
        }

        IntPtr targetInner = innerPath ?? outerPath;
        if (GdipCreatePen1(ToArgb(innerA, 255, 255, 255), strokePx, 2, out IntPtr innerPen) == 0 && innerPen != IntPtr.Zero)
        {
            GdipDrawPath(g, innerPen, targetInner);
            GdipDeletePen(innerPen);
        }
    }

    public static float GetSlotIconAlpha(BookmarkSlotState state) => state switch
    {
        BookmarkSlotState.Minimized => 0.65f,
        BookmarkSlotState.TrayResident => 0.55f,
        _ => 1.0f
    };

    public static string FormatSlotTooltip(string appName, BookmarkSlotState state, bool isPinnedCompare = false)
    {
        string baseName = isPinnedCompare ? $"[钉住] {appName}" : appName;
        return state switch
        {
            BookmarkSlotState.Visible => $"{baseName}（已展开）",
            BookmarkSlotState.Minimized => $"{baseName}（已最小化 · 点击恢复）",
            BookmarkSlotState.TrayResident => $"{baseName}（后台驻留 · 点击唤回）",
            _ => baseName
        };
    }

    public static void DrawSlotStateIndicator(
        IntPtr g,
        float sx,
        float sy,
        float sw,
        float sh,
        float sc,
        BookmarkSlotState state,
        bool isDark)
    {
        if (state == BookmarkSlotState.Minimized)
        {
            float lw = Math.Max(6f, 6f * sc);
            float lh = Math.Max(1.5f, 1.5f * sc);
            float lx = sx + (sw - lw) * 0.5f;
            float ly = sy + sh - 3.6f * sc;
            uint color = isDark ? ToArgb(215, 203, 213, 225) : ToArgb(200, 71, 85, 105);
            IntPtr path = CreateDockedRoundedPath(lx, ly, lw, lh, lh * 0.5f, lh * 0.5f, lh * 0.5f, lh * 0.5f);
            if (path != IntPtr.Zero)
            {
                if (GdipCreateSolidFill(color, out IntPtr brush) == 0 && brush != IntPtr.Zero)
                {
                    GdipFillPath(g, brush, path);
                    GdipDeleteBrush(brush);
                }
                GdipDeletePath(path);
            }
        }
        else if (state == BookmarkSlotState.TrayResident)
        {
            float d = Math.Max(4f, 4f * sc);
            float cx = sx + sw * 0.5f - d * 0.5f;
            float cy = sy + sh - 4.2f * sc - d * 0.5f;
            uint color = isDark ? ToArgb(230, 148, 163, 184) : ToArgb(220, 100, 116, 139);
            if (GdipCreateSolidFill(color, out IntPtr brush) == 0 && brush != IntPtr.Zero)
            {
                GdipFillEllipse(g, brush, cx, cy, d, d);
                GdipDeleteBrush(brush);
            }
        }
    }

    public static void DrawIconPixels(IntPtr g, AppIconColorExtractor.CachedAppVisual visual, int x, int y, int w, int h, float alphaMultiplier = 1f)
    {
        if (visual.IconBgraPixels.Length == 0 || visual.IconWidth <= 0 || visual.IconHeight <= 0)
            return;

        byte[] sourcePixels = visual.IconBgraPixels;
        if (alphaMultiplier < 0.99f)
        {
            float clampedAlpha = Math.Clamp(alphaMultiplier, 0.05f, 1f);
            sourcePixels = new byte[visual.IconBgraPixels.Length];
            Buffer.BlockCopy(visual.IconBgraPixels, 0, sourcePixels, 0, sourcePixels.Length);
            for (int i = 3; i < sourcePixels.Length; i += 4)
            {
                sourcePixels[i] = (byte)Math.Clamp(Math.Round(sourcePixels[i] * clampedAlpha), 0, 255);
            }
        }

        GCHandle handle = GCHandle.Alloc(sourcePixels, GCHandleType.Pinned);
        try
        {
            if (GdipCreateBitmapFromScan0(
                    visual.IconWidth,
                    visual.IconHeight,
                    visual.IconWidth * 4,
                    0x26200A, // PixelFormat32bppARGB
                    handle.AddrOfPinnedObject(),
                    out IntPtr iconBmp) == 0 && iconBmp != IntPtr.Zero)
            {
                try
                {
                    GdipDrawImageRectI(g, iconBmp, x, y, w, h);
                }
                finally
                {
                    GdipDisposeImage(iconBmp);
                }
            }
        }
        finally
        {
            handle.Free();
        }
    }

    public static void DrawSingleLineText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        bool centerAlign,
        bool bold = true)
    {
        if (string.IsNullOrEmpty(text) || w < 6f) return;
        if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        try
        {
            if (GdipCreateFont(family, fontSizePx, bold ? 1 : 0, 2, out IntPtr font) != 0 || font == IntPtr.Zero)
                return;

            try
            {
                if (GdipCreateStringFormat(0, 0x0804, out IntPtr fmt) != 0 || fmt == IntPtr.Zero)
                    return;

                try
                {
                    GdipSetStringFormatFlags(fmt, 0x1000);
                    GdipSetStringFormatTrimming(fmt, 3);
                    GdipSetStringFormatAlign(fmt, centerAlign ? 1 : 0);
                    GdipSetStringFormatLineAlign(fmt, 1);

                    if (GdipCreateSolidFill(argbColor, out IntPtr brush) == 0 && brush != IntPtr.Zero)
                    {
                        try
                        {
                            var rect = new RectF { X = x, Y = y, Width = w, Height = h };
                            GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
                        }
                        finally
                        {
                            GdipDeleteBrush(brush);
                        }
                    }
                }
                finally
                {
                    GdipDeleteStringFormat(fmt);
                }
            }
            finally
            {
                GdipDeleteFont(font);
            }
        }
        finally
        {
            GdipDeleteFontFamily(family);
        }
    }

    public static void DrawCrispSingleLineText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor,
        bool centerAlign,
        bool bold = true)
    {
        if (string.IsNullOrEmpty(text) || w < 6f) return;
        if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        IntPtr font = IntPtr.Zero;
        IntPtr genericTypo = IntPtr.Zero;
        IntPtr fmt = IntPtr.Zero;
        IntPtr brush = IntPtr.Zero;

        try
        {
            if (GdipCreateFont(family, fontSizePx, bold ? 1 : 0, 2 /* UnitPixel */, out font) != 0 || font == IntPtr.Zero)
                return;

            if (GdipStringFormatGetGenericTypographic(out genericTypo) != 0 || genericTypo == IntPtr.Zero ||
                GdipCloneStringFormat(genericTypo, out fmt) != 0 || fmt == IntPtr.Zero)
            {
                if (GdipCreateStringFormat(0, 0x0804, out fmt) != 0 || fmt == IntPtr.Zero)
                    return;
            }

            _ = GdipGetStringFormatFlags(fmt, out int baseFlags);
            GdipSetStringFormatFlags(fmt, baseFlags | 0x1000 /* NoWrap */);
            GdipSetStringFormatTrimming(fmt, 3 /* EllipsisCharacter */);
            GdipSetStringFormatAlign(fmt, centerAlign ? 1 : 0);
            GdipSetStringFormatLineAlign(fmt, 1 /* Center */);

            if (GdipCreateSolidFill(argbColor, out brush) == 0 && brush != IntPtr.Zero)
            {
                GdipSetPixelOffsetMode(g, 0 /* Default */);
                GdipSetTextRenderingHint(g, 3 /* AntiAliasGridFit */);
                GdipSetTextContrast(g, 0);
                var rect = new RectF
                {
                    X = MathF.Round(x),
                    Y = MathF.Round(y),
                    Width = MathF.Round(w),
                    Height = MathF.Round(h)
                };
                GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
                GdipSetPixelOffsetMode(g, 2);
                GdipSetTextRenderingHint(g, 4);
            }
        }
        finally
        {
            if (brush != IntPtr.Zero) GdipDeleteBrush(brush);
            if (fmt != IntPtr.Zero) GdipDeleteStringFormat(fmt);
            if (genericTypo != IntPtr.Zero) GdipDeleteStringFormat(genericTypo);
            if (font != IntPtr.Zero) GdipDeleteFont(font);
            GdipDeleteFontFamily(family);
        }
    }

    public static void DrawVerticalText(
        IntPtr g,
        string text,
        float x,
        float y,
        float w,
        float h,
        float fontSizePx,
        uint argbColor)
    {
        if (string.IsNullOrEmpty(text) || h < fontSizePx) return;
        if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr family) != 0 || family == IntPtr.Zero)
            return;

        try
        {
            if (GdipCreateFont(family, fontSizePx, 1, 2, out IntPtr font) != 0 || font == IntPtr.Zero)
                return;

            try
            {
                if (GdipCreateStringFormat(0, 0x0804, out IntPtr fmt) != 0 || fmt == IntPtr.Zero)
                    return;

                try
                {
                    GdipSetStringFormatFlags(fmt, 0x1000);
                    GdipSetStringFormatAlign(fmt, 1);
                    GdipSetStringFormatLineAlign(fmt, 1);

                    if (GdipCreateSolidFill(argbColor, out IntPtr brush) == 0 && brush != IntPtr.Zero)
                    {
                        try
                        {
                            float step = fontSizePx * 1.18f;
                            int maxChars = Math.Max(1, (int)Math.Floor(h / step));
                            bool truncated = text.Length > maxChars;
                            int drawCount = truncated ? Math.Max(1, maxChars - 1) : text.Length;

                            float totalH = (truncated ? maxChars : drawCount) * step;
                            float startY = y + Math.Max(0f, (h - totalH) * 0.5f);

                            for (int i = 0; i < drawCount; i++)
                            {
                                string ch = text[i].ToString();
                                var rect = new RectF { X = x, Y = startY + i * step, Width = w, Height = step };
                                GdipDrawString(g, ch, ch.Length, font, ref rect, fmt, brush);
                            }

                            if (truncated && maxChars >= 2)
                            {
                                var rect = new RectF { X = x, Y = startY + drawCount * step, Width = w, Height = step };
                                GdipDrawString(g, "…", 1, font, ref rect, fmt, brush);
                            }
                        }
                        finally
                        {
                            GdipDeleteBrush(brush);
                        }
                    }
                }
                finally
                {
                    GdipDeleteStringFormat(fmt);
                }
            }
            finally
            {
                GdipDeleteFont(font);
            }
        }
        finally
        {
            GdipDeleteFontFamily(family);
        }
    }

    public static void DrawPinBadge(IntPtr g, float cx, float cy, float scale, byte r, byte gCol, byte b)
    {
        float rad = 4.5f * scale;
        if (GdipCreateSolidFill(ToArgb(230, r, gCol, b), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
        {
            GdipFillEllipse(g, bgBrush, cx - rad, cy - rad, rad * 2f, rad * 2f);
            GdipDeleteBrush(bgBrush);
        }

        if (GdipCreatePen1(ToArgb(255, 255, 255, 255), Math.Max(1.1f, 1.2f * scale), 2, out IntPtr pen) == 0 && pen != IntPtr.Zero)
        {
            GdipDrawEllipse(g, pen, cx - rad, cy - rad, rad * 2f, rad * 2f);
            GdipDrawLine(g, pen, cx - 1.5f * scale, cy - 1.5f * scale, cx + 1.5f * scale, cy + 1.5f * scale);
            GdipDeletePen(pen);
        }
    }

    public static void DrawUnreadDot(IntPtr g, float cx, float cy, float scale, byte r, byte gCol, byte b, float intensity)
    {
        float haloR = (4.2f + 1.6f * intensity) * scale;
        byte haloA = (byte)Math.Clamp(Math.Round(55 + 90 * intensity), 20, 160);
        if (GdipCreateSolidFill(ToArgb(haloA, r, gCol, b), out IntPtr haloBrush) == 0 && haloBrush != IntPtr.Zero)
        {
            GdipFillEllipse(g, haloBrush, cx - haloR, cy - haloR, haloR * 2f, haloR * 2f);
            GdipDeleteBrush(haloBrush);
        }

        float coreR = 2.6f * scale;
        byte coreA = (byte)Math.Clamp(Math.Round(210 + 45 * intensity), 180, 255);
        if (GdipCreateSolidFill(ToArgb(coreA, r, gCol, b), out IntPtr coreBrush) == 0 && coreBrush != IntPtr.Zero)
        {
            GdipFillEllipse(g, coreBrush, cx - coreR, cy - coreR, coreR * 2f, coreR * 2f);
            GdipDeleteBrush(coreBrush);
        }
    }

    public static void DrawDragHighlightBorder(IntPtr g, int widthPx, int heightPx, double scale)
    {
        float stroke = (float)Math.Max(1.5, 1.5 * scale);
        float inset = stroke * 0.5f + 0.5f;
        float rad = (float)(8.0 * scale);
        IntPtr path = CreateDockedRoundedPath(inset, inset, Math.Max(4f, widthPx - inset * 2f), Math.Max(4f, heightPx - inset * 2f), rad, rad, rad, rad);
        if (path == IntPtr.Zero) return;
        try
        {
            if (GdipCreatePen1(ToArgb(240, 37, 99, 235), stroke, 2, out IntPtr pen) == 0 && pen != IntPtr.Zero)
            {
                GdipDrawPath(g, pen, path);
                GdipDeletePen(pen);
            }
        }
        finally
        {
            GdipDeletePath(path);
        }
    }

    public static IntPtr CreateDockedRoundedPath(
        float x, float y, float w, float h,
        float rTL, float rTR, float rBR, float rBL)
    {
        if (GdipCreatePath(0, out IntPtr path) != 0 || path == IntPtr.Zero)
            return IntPtr.Zero;

        float maxR = MathF.Min(w, h) * 0.48f;
        rTL = Math.Clamp(rTL, 0f, maxR);
        rTR = Math.Clamp(rTR, 0f, maxR);
        rBR = Math.Clamp(rBR, 0f, maxR);
        rBL = Math.Clamp(rBL, 0f, maxR);

        if (rTL > 0.5f)
            GdipAddPathArc(path, x, y, rTL * 2f, rTL * 2f, 180f, 90f);
        else
            GdipAddPathLine(path, x, y, x, y);

        if (rTR > 0.5f)
            GdipAddPathArc(path, x + w - rTR * 2f, y, rTR * 2f, rTR * 2f, 270f, 90f);
        else
            GdipAddPathLine(path, x + w, y, x + w, y);

        if (rBR > 0.5f)
            GdipAddPathArc(path, x + w - rBR * 2f, y + h - rBR * 2f, rBR * 2f, rBR * 2f, 0f, 90f);
        else
            GdipAddPathLine(path, x + w, y + h, x + w, y + h);

        if (rBL > 0.5f)
            GdipAddPathArc(path, x, y + h - rBL * 2f, rBL * 2f, rBL * 2f, 90f, 90f);
        else
            GdipAddPathLine(path, x, y + h, x, y + h);

        GdipClosePathFigure(path);
        return path;
    }

    #region GDI+ Flat API P/Invoke

    [DllImport("gdiplus.dll")]
    public static extern int GdiplusStartup(out IntPtr token, ref GdiPlusStartupInput input, IntPtr output);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);

    [DllImport("gdiplus.dll")]
    public static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDisposeImage(IntPtr image);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteGraphics(IntPtr graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetSmoothingMode(IntPtr graphics, int smoothingMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetInterpolationMode(IntPtr graphics, int interpolationMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetTextRenderingHint(IntPtr graphics, int mode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetTextContrast(IntPtr graphics, uint contrast);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetPixelOffsetMode(IntPtr graphics, int pixelOffsetMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreatePath(int brushMode, out IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathArc(IntPtr path, float x, float y, float width, float height, float startAngle, float sweepAngle);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathLine(IntPtr path, float x1, float y1, float x2, float y2);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathBezier(IntPtr path, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathPolygon(IntPtr path, PointF[] points, int count);

    [DllImport("gdiplus.dll")]
    public static extern int GdipClosePathFigure(IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeletePath(IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetClipPath(IntPtr graphics, IntPtr path, int combineMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipResetClip(IntPtr graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateSolidFill(uint color, out IntPtr brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillPath(IntPtr graphics, IntPtr brush, IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillRectangle(IntPtr graphics, IntPtr brush, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillEllipse(IntPtr graphics, IntPtr brush, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteBrush(IntPtr brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreatePen1(uint color, float width, int unit, out IntPtr pen);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawPath(IntPtr graphics, IntPtr pen, IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawLine(IntPtr graphics, IntPtr pen, float x1, float y1, float x2, float y2);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawEllipse(IntPtr graphics, IntPtr pen, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeletePen(IntPtr pen);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    public static extern int GdipCreateFontFamilyFromName(string name, IntPtr fontCollection, out IntPtr fontFamily);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteFontFamily(IntPtr fontFamily);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateFont(IntPtr fontFamily, float emSize, int style, int unit, out IntPtr font);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteFont(IntPtr font);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateStringFormat(int formatAttributes, ushort language, out IntPtr format);

    [DllImport("gdiplus.dll")]
    public static extern int GdipStringFormatGetGenericTypographic(out IntPtr format);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCloneStringFormat(IntPtr format, out IntPtr newFormat);

    [DllImport("gdiplus.dll")]
    public static extern int GdipGetStringFormatFlags(IntPtr format, out int flags);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatAlign(IntPtr format, int align);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatLineAlign(IntPtr format, int align);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatTrimming(IntPtr format, int trimming);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetStringFormatFlags(IntPtr format, int flags);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteStringFormat(IntPtr format);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    public static extern int GdipDrawString(IntPtr graphics, string text, int length, IntPtr font, ref RectF layoutRect, IntPtr stringFormat, IntPtr brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawImageRectI(IntPtr graphics, IntPtr image, int x, int y, int width, int height);

    #endregion
}

/// <summary>
/// 1. 液态边缘耳翼（默认推荐）：贴边内凹贝塞尔倒角 + 3px 主色微光脊。
/// </summary>
internal sealed class LiquidEarRenderer : IBookmarkRenderer
{
    public (int Width, int Height) MeasureIdleSize(BookmarkRenderContext ctx)
    {
        bool iconOnly = ctx.Style.ShowIcon && !ctx.Style.ShowName;
        int w = iconOnly ? 22 : 12;
        int h = 56;
        return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? (h, w) : (w, h);
    }

    public (int Width, int Height) MeasureExpandedSize(BookmarkRenderContext ctx)
    {
        bool iconOnly = ctx.Style.ShowIcon && !ctx.Style.ShowName;
        int w = iconOnly ? 44 : 148;
        int h = 44;
        return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom
            ? (iconOnly ? 44 : 148, 44)
            : (w, h);
    }

    public void Render(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow)
    {
        float sc = (float)ctx.Scale;
        var (bgR, bgG, bgB, bgA, txtR, txtG, txtB, barR, barG, barB) =
            BookmarkGdiPlus.ResolveSurfacePalette(ctx.Style, ctx.Visual, ctx.IsDarkTheme, ctx.ThemeAccent, ctx.OpacityPercent);

        IntPtr outerPath = CreateLiquidEarPath(ctx.DockEdge, widthPx, heightPx, sc, inset: 0.6f, expandProgress);
        IntPtr innerPath = CreateLiquidEarPath(ctx.DockEdge, widthPx, heightPx, sc, inset: 1.6f, expandProgress);
        if (outerPath == IntPtr.Zero) return;

        try
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(bgA, bgR, bgG, bgB), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, outerPath);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }

            // 3px 主色微光脊
            BookmarkGdiPlus.GdipSetClipPath(g, outerPath, 0);
            float spine = Math.Max(2.5f, 3.0f * sc);
            byte spineA = (byte)Math.Clamp(Math.Round(175 + 80 * Math.Max(hoverGlow, expandProgress)), 170, 255);
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(spineA, barR, barG, barB), out IntPtr spineBrush) == 0 && spineBrush != IntPtr.Zero)
            {
                switch (ctx.DockEdge)
                {
                    case DockEdge.Left:
                        BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, 0, 4 * sc, spine, heightPx - 8 * sc);
                        break;
                    case DockEdge.Right:
                        BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, widthPx - spine, 4 * sc, spine, heightPx - 8 * sc);
                        break;
                    case DockEdge.Top:
                        BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, 4 * sc, 0, widthPx - 8 * sc, spine);
                        break;
                    case DockEdge.Bottom:
                        BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, 4 * sc, heightPx - spine, widthPx - 8 * sc, spine);
                        break;
                }
                BookmarkGdiPlus.GdipDeleteBrush(spineBrush);
            }
            BookmarkGdiPlus.GdipResetClip(g);

            BookmarkGdiPlus.DrawDualStrokePath(g, outerPath, innerPath, Math.Max(1f, sc));
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(outerPath);
            if (innerPath != IntPtr.Zero) BookmarkGdiPlus.GdipDeletePath(innerPath);
        }

        // 展开或仅图标时绘制内容
        bool iconOnly = ctx.Style.ShowIcon && !ctx.Style.ShowName;
        if (expandProgress > 0.28f || iconOnly)
        {
            float contentAlphaFactor = iconOnly ? 1f : Math.Clamp((expandProgress - 0.25f) / 0.75f, 0f, 1f);
            byte txtA = (byte)Math.Clamp(Math.Round(255 * contentAlphaFactor), 0, 255);
            int iconSize = (int)Math.Round(18 * sc);
            int pad = (int)Math.Round(10 * sc);

            if (iconOnly && expandProgress < 0.25f && ctx.Visual != null)
            {
                int ix = (widthPx - iconSize) / 2;
                int iy = (heightPx - iconSize) / 2;
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, iy, iconSize, iconSize, BookmarkGdiPlus.GetSlotIconAlpha(ctx.SlotState));
            }
            else
            {
                bool drawIcon = ctx.Style.ShowIcon && ctx.Visual != null;
                bool drawName = ctx.Style.ShowName && !string.IsNullOrWhiteSpace(ctx.Title);
                float leftOffset = ctx.DockEdge == DockEdge.Left ? pad + 2 * sc : pad;
                float rightOffset = ctx.DockEdge == DockEdge.Right ? pad + 2 * sc : pad;
                float textLeft = leftOffset;

                if (drawIcon && ctx.Visual != null)
                {
                    int ix = iconOnly ? (widthPx - iconSize) / 2 : (int)Math.Round(leftOffset);
                    int iy = (heightPx - iconSize) / 2;
                    BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, iy, iconSize, iconSize, BookmarkGdiPlus.GetSlotIconAlpha(ctx.SlotState));
                    textLeft = ix + iconSize + 7 * sc;
                }

                if (drawName)
                {
                    float tw = Math.Max(10f, widthPx - textLeft - rightOffset);
                    BookmarkGdiPlus.DrawSingleLineText(
                        g, ctx.Title,
                        textLeft, 0, tw, heightPx,
                        (float)(ctx.Style.FontSize * sc),
                        BookmarkGdiPlus.ToArgb(txtA, txtR, txtG, txtB),
                        centerAlign: !drawIcon);
                }
            }
        }

        if (ctx.IsPinnedCompare)
        {
            float px = ctx.DockEdge == DockEdge.Right ? 8 * sc : widthPx - 8 * sc;
            BookmarkGdiPlus.DrawPinBadge(g, px, 8 * sc, sc, barR, barG, barB);
        }
        else if (ctx.HasUnreadPulse)
        {
            float ux = ctx.DockEdge == DockEdge.Right ? 7 * sc : widthPx - 7 * sc;
            BookmarkGdiPlus.DrawUnreadDot(g, ux, heightPx * 0.5f, sc, barR, barG, barB, ctx.UnreadPulseIntensity);
        }

        if (ctx.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
        {
            BookmarkGdiPlus.DrawSlotStateIndicator(g, 0, 0, widthPx, heightPx, sc, ctx.SlotState, ctx.IsDarkTheme);
        }
    }

    private static IntPtr CreateLiquidEarPath(DockEdge edge, int w, int h, float sc, float inset, float expandProgress)
    {
        if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr path) != 0 || path == IntPtr.Zero)
            return IntPtr.Zero;

        float x = inset;
        float y = inset;
        float bw = Math.Max(4f, w - inset * 2f);
        float bh = Math.Max(4f, h - inset * 2f);
        float flare = Math.Clamp(6f * sc * (1f - 0.5f * expandProgress), 2f, 8f * sc);
        float r = Math.Min(12f * sc, Math.Min(bw, bh) * 0.45f);

        switch (edge)
        {
            case DockEdge.Left:
                BookmarkGdiPlus.GdipAddPathBezier(path, x, y, x, y + flare, x + bw * 0.4f, y + flare * 0.4f, x + bw - r, y + flare * 0.35f);
                BookmarkGdiPlus.GdipAddPathArc(path, x + bw - r * 2f, y + flare * 0.35f, r * 2f, r * 2f, 270f, 90f);
                BookmarkGdiPlus.GdipAddPathArc(path, x + bw - r * 2f, y + bh - flare * 0.35f - r * 2f, r * 2f, r * 2f, 0f, 90f);
                BookmarkGdiPlus.GdipAddPathBezier(path, x + bw - r, y + bh - flare * 0.35f, x + bw * 0.4f, y + bh - flare * 0.4f, x, y + bh - flare, x, y + bh);
                BookmarkGdiPlus.GdipClosePathFigure(path);
                break;

            case DockEdge.Right:
                float rx = x + bw;
                BookmarkGdiPlus.GdipAddPathBezier(path, rx, y, rx, y + flare, x + bw * 0.6f, y + flare * 0.4f, x + r, y + flare * 0.35f);
                BookmarkGdiPlus.GdipAddPathArc(path, x, y + flare * 0.35f, r * 2f, r * 2f, 270f, -90f);
                BookmarkGdiPlus.GdipAddPathArc(path, x, y + bh - flare * 0.35f - r * 2f, r * 2f, r * 2f, 180f, -90f);
                BookmarkGdiPlus.GdipAddPathBezier(path, x + r, y + bh - flare * 0.35f, x + bw * 0.6f, y + bh - flare * 0.4f, rx, y + bh - flare, rx, y + bh);
                BookmarkGdiPlus.GdipClosePathFigure(path);
                break;

            case DockEdge.Top:
                BookmarkGdiPlus.GdipAddPathBezier(path, x, y, x + flare, y, x + flare * 0.4f, y + bh * 0.4f, x + flare * 0.35f, y + bh - r);
                BookmarkGdiPlus.GdipAddPathArc(path, x + flare * 0.35f, y + bh - r * 2f, r * 2f, r * 2f, 180f, -90f);
                BookmarkGdiPlus.GdipAddPathArc(path, x + bw - flare * 0.35f - r * 2f, y + bh - r * 2f, r * 2f, r * 2f, 90f, -90f);
                BookmarkGdiPlus.GdipAddPathBezier(path, x + bw - flare * 0.35f, y + bh - r, x + bw - flare * 0.4f, y + bh * 0.4f, x + bw - flare, y, x + bw, y);
                BookmarkGdiPlus.GdipClosePathFigure(path);
                break;

            case DockEdge.Bottom:
                float by = y + bh;
                BookmarkGdiPlus.GdipAddPathBezier(path, x, by, x + flare, by, x + flare * 0.4f, y + bh * 0.6f, x + flare * 0.35f, y + r);
                BookmarkGdiPlus.GdipAddPathArc(path, x + flare * 0.35f, y, r * 2f, r * 2f, 180f, 90f);
                BookmarkGdiPlus.GdipAddPathArc(path, x + bw - flare * 0.35f - r * 2f, y, r * 2f, r * 2f, 270f, 90f);
                BookmarkGdiPlus.GdipAddPathBezier(path, x + bw - flare * 0.35f, y + r, x + bw - flare * 0.4f, y + bh * 0.6f, x + bw - flare, by, x + bw, by);
                BookmarkGdiPlus.GdipClosePathFigure(path);
                break;
        }

        return path;
    }
}

/// <summary>
/// 2. 极简光丝磁针：静默态视觉 3×40px，画布预留 14px 透明热区与羽化外发光，双层描边在纯白/纯黑下均清晰。
/// </summary>
internal sealed class LuminousThreadRenderer : IBookmarkRenderer
{
    public (int Width, int Height) MeasureIdleSize(BookmarkRenderContext ctx)
    {
        if (ctx.LuminousDisplayMode == LuminousDisplayMode.EdgeSliver)
            return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? (40, 17) : (17, 40);

        bool iconOnly = ctx.Style.ShowIcon && !ctx.Style.ShowName;
        if (iconOnly)
            return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? (38, 30) : (40, 32);

        return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? (132, 28) : (144, 30);
    }

    public (int Width, int Height) MeasureExpandedSize(BookmarkRenderContext ctx)
    {
        if (ctx.LuminousDisplayMode == LuminousDisplayMode.EdgeSliver)
        {
            bool showIcon = ctx.Style.ShowIcon;
            bool showName = ctx.Style.ShowName;
            int w = (showIcon, showName) switch
            {
                (true, false) => 40,
                (false, true) => 116,
                _ => 144
            };
            return (w, 36);
        }

        var (iw, ih) = MeasureIdleSize(ctx);
        return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? (iw, ih + 4) : (iw + 4, ih);
    }

    public void Render(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow)
    {
        if (ctx.LuminousDisplayMode == LuminousDisplayMode.ExpandedList)
        {
            RenderExpandedTag(g, widthPx, heightPx, ctx, expandProgress, hoverGlow);
            return;
        }

        float sc = (float)ctx.Scale;
        var (bgR, bgG, bgB, bgA, txtR, txtG, txtB, barR, barG, barB) =
            BookmarkGdiPlus.ResolveSurfacePalette(ctx.Style, ctx.Visual, ctx.IsDarkTheme, ctx.ThemeAccent, ctx.OpacityPercent);

        if (expandProgress < 0.25f)
        {
            // 静默光丝态：3.2px 主体（纯色醒目为 4.0px）+ 14px 透明热区外发光 + 双层描边
            bool solid = ctx.Style.ColorAccentMode == BookmarkColorAccentMode.SolidFill;
            float threadThick = (solid ? 4.0f : 3.2f) * sc;
            float margin = 3f * sc;
            float rx, ry, rw, rh;
            switch (ctx.DockEdge)
            {
                case DockEdge.Right:
                    rx = widthPx - threadThick - 1.5f * sc;
                    ry = margin;
                    rw = threadThick;
                    rh = Math.Max(8f, heightPx - margin * 2f);
                    break;
                case DockEdge.Top:
                    rx = margin;
                    ry = 1.5f * sc;
                    rw = Math.Max(8f, widthPx - margin * 2f);
                    rh = threadThick;
                    break;
                case DockEdge.Bottom:
                    rx = margin;
                    ry = heightPx - threadThick - 1.5f * sc;
                    rw = Math.Max(8f, widthPx - margin * 2f);
                    rh = threadThick;
                    break;
                default: // Left
                    rx = 1.5f * sc;
                    ry = margin;
                    rw = threadThick;
                    rh = Math.Max(8f, heightPx - margin * 2f);
                    break;
            }

            // 羽化外发光（多层递减透明外扩）
            int glowBase = solid ? 32 : 22;
            for (int layer = 3; layer >= 1; layer--)
            {
                float pad = layer * 2.2f * sc;
                byte glowA = (byte)Math.Clamp(Math.Round((glowBase + 30 * hoverGlow) / layer), 10, 95);
                IntPtr glowPath = BookmarkGdiPlus.CreateDockedRoundedPath(
                    Math.Max(0.5f, rx - pad), Math.Max(0.5f, ry - pad),
                    Math.Min(widthPx - 1f, rw + pad * 2f), Math.Min(heightPx - 1f, rh + pad * 2f),
                    4f * sc, 4f * sc, 4f * sc, 4f * sc);
                if (glowPath != IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(glowA, barR, barG, barB), out IntPtr gb) == 0 && gb != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipFillPath(g, gb, glowPath);
                        BookmarkGdiPlus.GdipDeleteBrush(gb);
                    }
                    BookmarkGdiPlus.GdipDeletePath(glowPath);
                }
            }

            IntPtr corePath = BookmarkGdiPlus.CreateDockedRoundedPath(rx, ry, rw, rh, 2f * sc, 2f * sc, 2f * sc, 2f * sc);
            if (corePath != IntPtr.Zero)
            {
                byte coreA = (byte)Math.Clamp(Math.Round((solid ? 245 : 225) + 25 * hoverGlow), 200, 255);
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(coreA, barR, barG, barB), out IntPtr cb) == 0 && cb != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, cb, corePath);
                    BookmarkGdiPlus.GdipDeleteBrush(cb);
                }
                BookmarkGdiPlus.DrawDualStrokePath(g, corePath, null, Math.Max(1f, sc), 1.15f);
                BookmarkGdiPlus.GdipDeletePath(corePath);
            }

            if (ctx.HasUnreadPulse)
            {
                float cx = ctx.DockEdge == DockEdge.Right ? rx - 3.5f * sc : (ctx.DockEdge == DockEdge.Left ? rx + rw + 3.5f * sc : widthPx * 0.5f);
                float cy = ctx.DockEdge == DockEdge.Top ? ry + rh + 3.5f * sc : (ctx.DockEdge == DockEdge.Bottom ? ry - 3.5f * sc : heightPx * 0.5f);
                BookmarkGdiPlus.DrawUnreadDot(g, cx, cy, sc, barR, barG, barB, ctx.UnreadPulseIntensity);
            }
            return;
        }

        // 展开态胶囊
        float rad = 10f * sc;
        float rTL = ctx.DockEdge is DockEdge.Left or DockEdge.Top ? 0f : rad;
        float rTR = ctx.DockEdge is DockEdge.Right or DockEdge.Top ? 0f : rad;
        float rBR = ctx.DockEdge is DockEdge.Right or DockEdge.Bottom ? 0f : rad;
        float rBL = ctx.DockEdge is DockEdge.Left or DockEdge.Bottom ? 0f : rad;

        IntPtr outer = BookmarkGdiPlus.CreateDockedRoundedPath(0.6f, 0.6f, widthPx - 1.2f, heightPx - 1.2f, rTL, rTR, rBR, rBL);
        IntPtr inner = BookmarkGdiPlus.CreateDockedRoundedPath(1.6f, 1.6f, widthPx - 3.2f, heightPx - 3.2f, Math.Max(0, rTL - 1f), Math.Max(0, rTR - 1f), Math.Max(0, rBR - 1f), Math.Max(0, rBL - 1f));
        if (outer != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(bgA, bgR, bgG, bgB), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, outer);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }

            // 贴边 3px 主色微光脊
            BookmarkGdiPlus.GdipSetClipPath(g, outer, 0);
            float spine = Math.Max(2.5f, 3.0f * sc);
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(235, barR, barG, barB), out IntPtr spineBrush) == 0 && spineBrush != IntPtr.Zero)
            {
                switch (ctx.DockEdge)
                {
                    case DockEdge.Right: BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, widthPx - spine, 3 * sc, spine, heightPx - 6 * sc); break;
                    case DockEdge.Top: BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, 3 * sc, 0, widthPx - 6 * sc, spine); break;
                    case DockEdge.Bottom: BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, 3 * sc, heightPx - spine, widthPx - 6 * sc, spine); break;
                    default: BookmarkGdiPlus.GdipFillRectangle(g, spineBrush, 0, 3 * sc, spine, heightPx - 6 * sc); break;
                }
                BookmarkGdiPlus.GdipDeleteBrush(spineBrush);
            }
            BookmarkGdiPlus.GdipResetClip(g);

            BookmarkGdiPlus.DrawDualStrokePath(g, outer, inner, Math.Max(1f, sc));
            BookmarkGdiPlus.GdipDeletePath(outer);
        }
        if (inner != IntPtr.Zero) BookmarkGdiPlus.GdipDeletePath(inner);

        int iconSize = (int)Math.Round(16 * sc);
        int padMain = (int)Math.Round(10 * sc);
        bool drawIcon = ctx.Style.ShowIcon && ctx.Visual != null;
        bool drawName = ctx.Style.ShowName && !string.IsNullOrWhiteSpace(ctx.Title);
        float leftOff = ctx.DockEdge == DockEdge.Left ? padMain + 2 * sc : padMain;
        float rightOff = ctx.DockEdge == DockEdge.Right ? padMain + 2 * sc : padMain;
        float textLeft = leftOff;
        if (drawIcon && ctx.Visual != null)
        {
            int ix = !drawName ? (widthPx - iconSize) / 2 : (int)Math.Round(leftOff);
            BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, (heightPx - iconSize) / 2, iconSize, iconSize, BookmarkGdiPlus.GetSlotIconAlpha(ctx.SlotState));
            textLeft = ix + iconSize + 6 * sc;
        }
        if (drawName)
        {
            BookmarkGdiPlus.DrawSingleLineText(
                g, ctx.Title, textLeft, 0, Math.Max(8f, widthPx - textLeft - rightOff), heightPx,
                (float)(ctx.Style.FontSize * sc), BookmarkGdiPlus.ToArgb(255, txtR, txtG, txtB), !drawIcon);
        }
        if (ctx.IsPinnedCompare)
        {
            float px = ctx.DockEdge == DockEdge.Right ? 8 * sc : widthPx - 8 * sc;
            BookmarkGdiPlus.DrawPinBadge(g, px, 7 * sc, sc, barR, barG, barB);
        }
        if (ctx.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
        {
            BookmarkGdiPlus.DrawSlotStateIndicator(g, 0, 0, widthPx, heightPx, sc, ctx.SlotState, ctx.IsDarkTheme);
        }
    }

    private static void RenderExpandedTag(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow)
    {
        float sc = (float)ctx.Scale;
        var (bgR, bgG, bgB, bgA, txtR, txtG, txtB, barR, barG, barB) =
            BookmarkGdiPlus.ResolveExpandedTagPalette(ctx.Style, ctx.Visual, ctx.IsDarkTheme, ctx.ThemeAccent);

        bool solid = ctx.Style.ColorAccentMode == BookmarkColorAccentMode.SolidFill;
        float rad = Math.Min(8f * sc, Math.Min(widthPx, heightPx) * 0.45f);
        float rTL = ctx.DockEdge is DockEdge.Left or DockEdge.Top ? 0f : rad;
        float rTR = ctx.DockEdge is DockEdge.Right or DockEdge.Top ? 0f : rad;
        float rBR = ctx.DockEdge is DockEdge.Right or DockEdge.Bottom ? 0f : rad;
        float rBL = ctx.DockEdge is DockEdge.Left or DockEdge.Bottom ? 0f : rad;

        float ox = ctx.DockEdge == DockEdge.Left ? 0f : 0.6f;
        float oy = ctx.DockEdge == DockEdge.Top ? 0f : 0.6f;
        float ow = Math.Max(4f, widthPx - (ctx.DockEdge is DockEdge.Left or DockEdge.Right ? 0.6f : 1.2f));
        float oh = Math.Max(4f, heightPx - (ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? 0.6f : 1.2f));

        IntPtr outer = BookmarkGdiPlus.CreateDockedRoundedPath(ox, oy, ow, oh, rTL, rTR, rBR, rBL);
        IntPtr inner = BookmarkGdiPlus.CreateDockedRoundedPath(
            ox + 1f, oy + 1f, Math.Max(2f, ow - 2f), Math.Max(2f, oh - 2f),
            Math.Max(0f, rTL - 1f), Math.Max(0f, rTR - 1f), Math.Max(0f, rBR - 1f), Math.Max(0f, rBL - 1f));

        if (outer != IntPtr.Zero)
        {
            byte effectiveBgA = (byte)Math.Clamp(Math.Round(bgA + (255 - bgA) * Math.Max(expandProgress, hoverGlow) * 0.5f), 180, 255);
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(effectiveBgA, bgR, bgG, bgB), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, outer);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }

            if (!solid)
            {
                BookmarkGdiPlus.GdipSetClipPath(g, outer, 0);
                float barT = Math.Max(2.5f, 3.0f * sc);
                byte barA = (byte)Math.Clamp(Math.Round(235 + 20 * Math.Max(expandProgress, hoverGlow)), 220, 255);
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(barA, barR, barG, barB), out IntPtr barBrush) == 0 && barBrush != IntPtr.Zero)
                {
                    switch (ctx.DockEdge)
                    {
                        case DockEdge.Right:
                            BookmarkGdiPlus.GdipFillRectangle(g, barBrush, widthPx - barT, 0f, barT, heightPx);
                            break;
                        case DockEdge.Top:
                            BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0f, 0f, widthPx, barT);
                            break;
                        case DockEdge.Bottom:
                            BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0f, heightPx - barT, widthPx, barT);
                            break;
                        default:
                            BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0f, 0f, barT, heightPx);
                            break;
                    }
                    BookmarkGdiPlus.GdipDeleteBrush(barBrush);
                }
                BookmarkGdiPlus.GdipResetClip(g);
            }

            BookmarkGdiPlus.DrawDualStrokePath(g, outer, inner, Math.Max(1f, sc), 1f + 0.25f * Math.Max(expandProgress, hoverGlow));
            BookmarkGdiPlus.GdipDeletePath(outer);
        }
        if (inner != IntPtr.Zero) BookmarkGdiPlus.GdipDeletePath(inner);

        bool showIcon = ctx.Style.ShowIcon && ctx.Visual != null;
        bool showName = ctx.Style.ShowName && !string.IsNullOrWhiteSpace(ctx.Title);
        bool iconOnly = ctx.Style.ShowIcon && !ctx.Style.ShowName;
        float iconAlpha = BookmarkGdiPlus.GetSlotIconAlpha(ctx.SlotState);
        int iconSize = (int)Math.Clamp(Math.Round((iconOnly ? 18 : 16) * sc), 12, Math.Max(12, heightPx - 6));
        float barReserve = solid ? 0f : 3.0f * sc;

        if (iconOnly)
        {
            if (showIcon && ctx.Visual != null)
            {
                int ix = (int)Math.Round(ctx.DockEdge switch
                {
                    DockEdge.Left => barReserve + (widthPx - barReserve - iconSize) * 0.5f,
                    DockEdge.Right => (widthPx - barReserve - iconSize) * 0.5f,
                    _ => (widthPx - iconSize) * 0.5f
                });
                int iy = (int)Math.Round(ctx.DockEdge switch
                {
                    DockEdge.Top => barReserve + (heightPx - barReserve - iconSize) * 0.5f,
                    DockEdge.Bottom => (heightPx - barReserve - iconSize) * 0.5f,
                    _ => (heightPx - iconSize) * 0.5f
                });
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, iy, iconSize, iconSize, iconAlpha);
            }
            else if (!string.IsNullOrWhiteSpace(ctx.Title))
            {
                string initial = ctx.Title.Trim()[0].ToString();
                float fontPx = Math.Clamp(12.5f * sc, 10f, Math.Max(10f, heightPx - 6f));
                BookmarkGdiPlus.DrawCrispSingleLineText(
                    g, initial, 2f * sc, 0f, Math.Max(8f, widthPx - 4f * sc), heightPx,
                    fontPx, BookmarkGdiPlus.ToArgb(255, txtR, txtG, txtB), centerAlign: true, bold: true);
            }
        }
        else
        {
            float padSide = 9f * sc;
            float leftPad = padSide + (ctx.DockEdge == DockEdge.Left ? barReserve : 0f);
            float rightPad = padSide + (ctx.DockEdge == DockEdge.Right ? barReserve : 0f);
            float topOff = ctx.DockEdge == DockEdge.Top ? barReserve * 0.5f : 0f;
            float botOff = ctx.DockEdge == DockEdge.Bottom ? barReserve * 0.5f : 0f;
            float contentY = topOff;
            float contentH = Math.Max(12f, heightPx - topOff - botOff);
            float textLeft = leftPad;

            if (showIcon && ctx.Visual != null && widthPx >= iconSize + leftPad + rightPad + 6f)
            {
                int ix = (int)Math.Round(leftPad);
                int iy = (int)Math.Round(contentY + (contentH - iconSize) * 0.5f);
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, iy, iconSize, iconSize, iconAlpha);
                textLeft = ix + iconSize + 6f * sc;
            }

            if (showName)
            {
                float textW = Math.Max(8f, widthPx - textLeft - rightPad);
                float fontPx = Math.Clamp(Math.Min(ctx.Style.FontSize, 12.5f) * sc, 10f, Math.Max(10f, contentH - 4f));
                BookmarkGdiPlus.DrawCrispSingleLineText(
                    g, ctx.Title, textLeft, contentY, textW, contentH,
                    fontPx, BookmarkGdiPlus.ToArgb(255, txtR, txtG, txtB),
                    centerAlign: !showIcon, bold: true);
            }
        }

        if (ctx.IsPinnedCompare)
        {
            float px = ctx.DockEdge == DockEdge.Right ? 8f * sc : widthPx - 8f * sc;
            BookmarkGdiPlus.DrawPinBadge(g, px, 7f * sc, sc, barR, barG, barB);
        }
        else if (ctx.HasUnreadPulse)
        {
            float ux = ctx.DockEdge == DockEdge.Right ? 7f * sc : widthPx - 7f * sc;
            BookmarkGdiPlus.DrawUnreadDot(g, ux, heightPx * 0.5f, sc, barR, barG, barB, ctx.UnreadPulseIntensity);
        }

        if (ctx.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
        {
            BookmarkGdiPlus.DrawSlotStateIndicator(g, 0f, 0f, widthPx, heightPx, sc, ctx.SlotState, ctx.IsDarkTheme);
        }
    }
}

/// <summary>
/// 3. 实体折页索引签：贴边平直、外侧微斜切角轮廓 + 1px 顶边亮倒角；悬停时叠加 6px 抽出位移。
/// </summary>
internal sealed class IndexTabRenderer : IBookmarkRenderer
{
    public (int Width, int Height) MeasureIdleSize(BookmarkRenderContext ctx)
    {
        return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom ? (64, 28) : (28, 64);
    }

    public (int Width, int Height) MeasureExpandedSize(BookmarkRenderContext ctx)
    {
        bool iconOnly = ctx.Style.ShowIcon && !ctx.Style.ShowName;
        return (iconOnly ? 48 : 156, 44);
    }

    public void Render(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow)
    {
        float sc = (float)ctx.Scale;
        var (bgR, bgG, bgB, bgA, txtR, txtG, txtB, barR, barG, barB) =
            BookmarkGdiPlus.ResolveSurfacePalette(ctx.Style, ctx.Visual, ctx.IsDarkTheme, ctx.ThemeAccent, ctx.OpacityPercent);

        float pull = 6f * sc * Math.Max(expandProgress, hoverGlow * 0.45f);
        float bevel = 7f * sc;
        float x0 = 0.6f, y0 = 0.6f, x1 = widthPx - 0.6f, y1 = heightPx - 0.6f;

        if (BookmarkGdiPlus.GdipCreatePath(0, out IntPtr path) != 0 || path == IntPtr.Zero)
            return;

        try
        {
            switch (ctx.DockEdge)
            {
                case DockEdge.Right:
                    float rxLeft = Math.Max(x0, (1f - expandProgress) * 2f * sc + (6f * sc - pull) * 0.4f);
                    BookmarkGdiPlus.GdipAddPathPolygon(path,
                    [
                        new() { X = x1, Y = y0 },
                        new() { X = rxLeft + bevel, Y = y0 },
                        new() { X = rxLeft, Y = y0 + bevel },
                        new() { X = rxLeft, Y = y1 - bevel },
                        new() { X = rxLeft + bevel, Y = y1 },
                        new() { X = x1, Y = y1 }
                    ], 6);
                    break;
                case DockEdge.Top:
                    float tyBot = Math.Min(y1, heightPx - (6f * sc - pull) * 0.4f);
                    BookmarkGdiPlus.GdipAddPathPolygon(path,
                    [
                        new() { X = x0, Y = y0 },
                        new() { X = x1, Y = y0 },
                        new() { X = x1, Y = tyBot - bevel },
                        new() { X = x1 - bevel, Y = tyBot },
                        new() { X = x0 + bevel, Y = tyBot },
                        new() { X = x0, Y = tyBot - bevel }
                    ], 6);
                    break;
                case DockEdge.Bottom:
                    float byTop = Math.Max(y0, (6f * sc - pull) * 0.4f);
                    BookmarkGdiPlus.GdipAddPathPolygon(path,
                    [
                        new() { X = x0, Y = y1 },
                        new() { X = x0, Y = byTop + bevel },
                        new() { X = x0 + bevel, Y = byTop },
                        new() { X = x1 - bevel, Y = byTop },
                        new() { X = x1, Y = byTop + bevel },
                        new() { X = x1, Y = y1 }
                    ], 6);
                    break;
                default: // Left
                    float lxRight = Math.Min(x1, widthPx - (6f * sc - pull) * 0.4f);
                    BookmarkGdiPlus.GdipAddPathPolygon(path,
                    [
                        new() { X = x0, Y = y0 },
                        new() { X = lxRight - bevel, Y = y0 },
                        new() { X = lxRight, Y = y0 + bevel },
                        new() { X = lxRight, Y = y1 - bevel },
                        new() { X = lxRight - bevel, Y = y1 },
                        new() { X = x0, Y = y1 }
                    ], 6);
                    break;
            }
            BookmarkGdiPlus.GdipClosePathFigure(path);

            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(bgA, bgR, bgG, bgB), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, path);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }

            // 1px 顶边亮倒角 + 主色边条
            BookmarkGdiPlus.GdipSetClipPath(g, path, 0);
            float barT = 3f * sc;
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(230, barR, barG, barB), out IntPtr barBrush) == 0 && barBrush != IntPtr.Zero)
            {
                switch (ctx.DockEdge)
                {
                    case DockEdge.Right: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, widthPx - barT, 0, barT, heightPx); break;
                    case DockEdge.Top: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0, 0, widthPx, barT); break;
                    case DockEdge.Bottom: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0, heightPx - barT, widthPx, barT); break;
                    default: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0, 0, barT, heightPx); break;
                }
                BookmarkGdiPlus.GdipDeleteBrush(barBrush);
            }
            BookmarkGdiPlus.GdipResetClip(g);

            BookmarkGdiPlus.DrawDualStrokePath(g, path, null, Math.Max(1f, sc));
            if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(115, 255, 255, 255), Math.Max(1f, sc), 2, out IntPtr hiPen) == 0 && hiPen != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipDrawLine(g, hiPen, x0 + 2 * sc, y0 + 1 * sc, x1 - bevel, y0 + 1 * sc);
                BookmarkGdiPlus.GdipDeletePen(hiPen);
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePath(path);
        }

        int iconSize = (int)Math.Round(16 * sc);
        float iconAlpha = BookmarkGdiPlus.GetSlotIconAlpha(ctx.SlotState);
        if (expandProgress < 0.35f)
        {
            if (ctx.Visual != null)
            {
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, (widthPx - iconSize) / 2, (heightPx - iconSize) / 2, iconSize, iconSize, iconAlpha);
            }
        }
        else
        {
            float pad = 10 * sc;
            float textLeft = ctx.DockEdge == DockEdge.Left ? pad + 3 * sc : pad;
            if (ctx.Style.ShowIcon && ctx.Visual != null)
            {
                int ix = (int)Math.Round(textLeft);
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, (heightPx - iconSize) / 2, iconSize, iconSize, iconAlpha);
                textLeft = ix + iconSize + 6 * sc;
            }
            if (ctx.Style.ShowName && !string.IsNullOrWhiteSpace(ctx.Title))
            {
                BookmarkGdiPlus.DrawSingleLineText(
                    g, ctx.Title, textLeft, 0, Math.Max(8f, widthPx - textLeft - pad), heightPx,
                    (float)(ctx.Style.FontSize * sc), BookmarkGdiPlus.ToArgb(255, txtR, txtG, txtB), !(ctx.Style.ShowIcon && ctx.Visual != null));
            }
        }

        if (ctx.IsPinnedCompare)
        {
            float px = ctx.DockEdge == DockEdge.Right ? 8 * sc : widthPx - 8 * sc;
            BookmarkGdiPlus.DrawPinBadge(g, px, 8 * sc, sc, barR, barG, barB);
        }
        else if (ctx.HasUnreadPulse)
        {
            float ux = ctx.DockEdge == DockEdge.Right ? 7 * sc : widthPx - 7 * sc;
            BookmarkGdiPlus.DrawUnreadDot(g, ux, heightPx - 8 * sc, sc, barR, barG, barB, ctx.UnreadPulseIntensity);
        }

        if (ctx.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
        {
            BookmarkGdiPlus.DrawSlotStateIndicator(g, 0, 0, widthPx, heightPx, sc, ctx.SlotState, ctx.IsDarkTheme);
        }
    }
}

/// <summary>
/// 4. MiniDock 紧凑堆叠胶囊簇：同侧多应用统一 34px 底座，固定槽位排布 + 2px 分隔线 + 活动高亮 + 侧边标题气泡。
/// </summary>
internal sealed class MiniDockRenderer : IBookmarkRenderer
{
    public const int DockThicknessDip = 34;
    public const int SlotExtentDip = 36;
    public const int SlotDividerDip = 2;
    public const int DockPaddingDip = 4;

    public static (int ThicknessDip, int SlotExtentDip) ResolveSlotMetrics(BookmarkStyleSettings style, DockEdge edge)
    {
        if (!style.ShowName)
            return (34, 36);

        bool horizontal = edge is DockEdge.Top or DockEdge.Bottom;
        if (style.ShowIcon)
            return horizontal ? (34, 106) : (118, 34);

        return horizontal ? (32, 82) : (90, 32);
    }

    public (int Width, int Height) MeasureIdleSize(BookmarkRenderContext ctx) => MeasureDock(ctx);
    public (int Width, int Height) MeasureExpandedSize(BookmarkRenderContext ctx) => MeasureDock(ctx);

    private static (int Width, int Height) MeasureDock(BookmarkRenderContext ctx)
    {
        int count = Math.Max(1, ctx.Slots.Count);
        var (thick, slotExt) = ResolveSlotMetrics(ctx.Style, ctx.DockEdge);
        int length = DockPaddingDip * 2 + count * slotExt + Math.Max(0, count - 1) * SlotDividerDip;
        return ctx.DockEdge is DockEdge.Top or DockEdge.Bottom
            ? (length, thick)
            : (thick, length);
    }

    public void Render(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow)
    {
        float sc = (float)ctx.Scale;
        var (bgR, bgG, bgB, bgA, txtR, txtG, txtB, themeBarR, themeBarG, themeBarB) =
            BookmarkGdiPlus.ResolveSurfacePalette(ctx.Style, ctx.Visual, ctx.IsDarkTheme, ctx.ThemeAccent, ctx.OpacityPercent);

        float rad = 12f * sc;
        float rTL = ctx.DockEdge is DockEdge.Left or DockEdge.Top ? 0f : rad;
        float rTR = ctx.DockEdge is DockEdge.Right or DockEdge.Top ? 0f : rad;
        float rBR = ctx.DockEdge is DockEdge.Right or DockEdge.Bottom ? 0f : rad;
        float rBL = ctx.DockEdge is DockEdge.Left or DockEdge.Bottom ? 0f : rad;

        IntPtr outer = BookmarkGdiPlus.CreateDockedRoundedPath(0.6f, 0.6f, widthPx - 1.2f, heightPx - 1.2f, rTL, rTR, rBR, rBL);
        IntPtr inner = BookmarkGdiPlus.CreateDockedRoundedPath(1.6f, 1.6f, widthPx - 3.2f, heightPx - 3.2f, Math.Max(0, rTL - 1f), Math.Max(0, rTR - 1f), Math.Max(0, rBR - 1f), Math.Max(0, rBL - 1f));
        if (outer != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(bgA, bgR, bgG, bgB), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, outer);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }
            BookmarkGdiPlus.DrawDualStrokePath(g, outer, inner, Math.Max(1f, sc));
            BookmarkGdiPlus.GdipDeletePath(outer);
        }
        if (inner != IntPtr.Zero) BookmarkGdiPlus.GdipDeletePath(inner);

        bool horizontal = ctx.DockEdge is DockEdge.Top or DockEdge.Bottom;
        var (_, slotExtDip) = ResolveSlotMetrics(ctx.Style, ctx.DockEdge);
        bool showIcon = ctx.Style.ShowIcon;
        bool showName = ctx.Style.ShowName;
        bool solidFill = ctx.Style.ColorAccentMode == BookmarkColorAccentMode.SolidFill;

        int iconSize = (int)Math.Round((showName ? 17 : 20) * sc);
        float slotExtPx = slotExtDip * sc;
        float divPx = SlotDividerDip * sc;
        float padPx = DockPaddingDip * sc;

        for (int i = 0; i < ctx.Slots.Count; i++)
        {
            var slot = ctx.Slots[i];
            float offset = padPx + i * (slotExtPx + divPx);
            float sx = horizontal ? offset : 2f * sc;
            float sy = horizontal ? 2f * sc : offset;
            float sw = horizontal ? slotExtPx : widthPx - 4f * sc;
            float sh = horizontal ? heightPx - 4f * sc : slotExtPx;

            bool isVisibleState = slot.SlotState == BookmarkSlotState.Visible;
            bool highlighted = i == ctx.HoveredSlotIndex || isVisibleState || slot.IsActiveLocked || slot.IsPinnedCompare;
            var (ar, ag, ab) = slot.AccentRgb == (0, 0, 0) ? (themeBarR, themeBarG, themeBarB) : slot.AccentRgb;

            if (highlighted || solidFill)
            {
                byte hiA = highlighted
                    ? (solidFill ? (byte)96 : ((isVisibleState || slot.IsActiveLocked || slot.IsPinnedCompare) ? (byte)64 : (byte)44))
                    : (byte)36;
                IntPtr hiPath = BookmarkGdiPlus.CreateDockedRoundedPath(sx + 1 * sc, sy + 1 * sc, sw - 2 * sc, sh - 2 * sc, 7 * sc, 7 * sc, 7 * sc, 7 * sc);
                if (hiPath != IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(hiA, ar, ag, ab), out IntPtr hb) == 0 && hb != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipFillPath(g, hb, hiPath);
                        BookmarkGdiPlus.GdipDeleteBrush(hb);
                    }
                    BookmarkGdiPlus.GdipDeletePath(hiPath);
                }

                if (highlighted && BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(238, ar, ag, ab), out IntPtr indBrush) == 0 && indBrush != IntPtr.Zero)
                {
                    float barT = 3f * sc;
                    switch (ctx.DockEdge)
                    {
                        case DockEdge.Right: BookmarkGdiPlus.GdipFillRectangle(g, indBrush, widthPx - barT - 1 * sc, sy + 7 * sc, barT, sh - 14 * sc); break;
                        case DockEdge.Top: BookmarkGdiPlus.GdipFillRectangle(g, indBrush, sx + 7 * sc, 1 * sc, sw - 14 * sc, barT); break;
                        case DockEdge.Bottom: BookmarkGdiPlus.GdipFillRectangle(g, indBrush, sx + 7 * sc, heightPx - barT - 1 * sc, sw - 14 * sc, barT); break;
                        default: BookmarkGdiPlus.GdipFillRectangle(g, indBrush, 1 * sc, sy + 7 * sc, barT, sh - 14 * sc); break;
                    }
                    BookmarkGdiPlus.GdipDeleteBrush(indBrush);
                }
            }

            float iconAlpha = BookmarkGdiPlus.GetSlotIconAlpha(slot.SlotState);
            bool hasIcon = showIcon && slot.Visual != null;
            if (hasIcon && !showName && slot.Visual != null)
            {
                int ix = (int)Math.Round(sx + (sw - iconSize) * 0.5f);
                int iy = (int)Math.Round(sy + (sh - iconSize) * 0.5f);
                BookmarkGdiPlus.DrawIconPixels(g, slot.Visual, ix, iy, iconSize, iconSize, iconAlpha);
            }
            else if (showName)
            {
                float leftPad = (ctx.DockEdge == DockEdge.Left ? 9f : 7f) * sc;
                float rightPad = (ctx.DockEdge == DockEdge.Right ? 9f : 7f) * sc;
                float textLeft = sx + leftPad;
                if (hasIcon && slot.Visual != null)
                {
                    int ix = (int)Math.Round(sx + leftPad);
                    int iy = (int)Math.Round(sy + (sh - iconSize) * 0.5f);
                    BookmarkGdiPlus.DrawIconPixels(g, slot.Visual, ix, iy, iconSize, iconSize, iconAlpha);
                    textLeft = ix + iconSize + 5f * sc;
                }

                if (!string.IsNullOrWhiteSpace(slot.Title))
                {
                    float tw = Math.Max(8f, (sx + sw - rightPad) - textLeft);
                    BookmarkGdiPlus.DrawSingleLineText(
                        g,
                        slot.Title,
                        textLeft,
                        sy,
                        tw,
                        sh,
                        12f * sc,
                        BookmarkGdiPlus.ToArgb(255, txtR, txtG, txtB),
                        centerAlign: !hasIcon);
                }
            }
            else if (slot.Visual != null)
            {
                int ix = (int)Math.Round(sx + (sw - iconSize) * 0.5f);
                int iy = (int)Math.Round(sy + (sh - iconSize) * 0.5f);
                BookmarkGdiPlus.DrawIconPixels(g, slot.Visual, ix, iy, iconSize, iconSize, iconAlpha);
            }

            if (slot.IsPinnedCompare)
            {
                BookmarkGdiPlus.DrawPinBadge(g, sx + sw - 6 * sc, sy + 6 * sc, sc * 0.85f, ar, ag, ab);
            }
            else if (slot.HasUnreadPulse)
            {
                float dx = ctx.DockEdge == DockEdge.Right ? sx + 5 * sc : sx + sw - 5 * sc;
                BookmarkGdiPlus.DrawUnreadDot(g, dx, sy + sh - 6 * sc, sc * 0.85f, ar, ag, ab, slot.UnreadPulseIntensity);
            }

            if (slot.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
            {
                BookmarkGdiPlus.DrawSlotStateIndicator(g, sx, sy, sw, sh, sc, slot.SlotState, ctx.IsDarkTheme);
            }

            if (i < ctx.Slots.Count - 1)
            {
                byte divA = ctx.IsDarkTheme ? (byte)36 : (byte)30;
                byte divC = ctx.IsDarkTheme ? (byte)255 : (byte)0;
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(divA, divC, divC, divC), out IntPtr divBrush) == 0 && divBrush != IntPtr.Zero)
                {
                    if (horizontal)
                        BookmarkGdiPlus.GdipFillRectangle(g, divBrush, offset + slotExtPx, 7 * sc, divPx, heightPx - 14 * sc);
                    else
                        BookmarkGdiPlus.GdipFillRectangle(g, divBrush, 7 * sc, offset + slotExtPx, widthPx - 14 * sc, divPx);
                    BookmarkGdiPlus.GdipDeleteBrush(divBrush);
                }
            }
        }

        // 拖拽重排插槽线
        if (ctx.DragInsertSlotIndex >= 0 && ctx.DragInsertSlotIndex <= ctx.Slots.Count)
        {
            float linePos = padPx + ctx.DragInsertSlotIndex * (slotExtPx + divPx) - divPx * 0.5f;
            if (BookmarkGdiPlus.GdipCreatePen1(BookmarkGdiPlus.ToArgb(245, themeBarR, themeBarG, themeBarB), 2.5f * sc, 2, out IntPtr dragPen) == 0 && dragPen != IntPtr.Zero)
            {
                if (horizontal)
                    BookmarkGdiPlus.GdipDrawLine(g, dragPen, linePos, 4 * sc, linePos, heightPx - 4 * sc);
                else
                    BookmarkGdiPlus.GdipDrawLine(g, dragPen, 4 * sc, linePos, widthPx - 4 * sc, linePos);
                BookmarkGdiPlus.GdipDeletePen(dragPen);
            }
        }
    }

    public static void RenderSlotTitleBubble(
        IntPtr g,
        int widthPx,
        int heightPx,
        double scale,
        string title,
        bool isDark,
        (byte R, byte G, byte B) accentRgb,
        bool isPinnedCompare,
        BookmarkSlotState slotState = BookmarkSlotState.Hidden)
    {
        float sc = (float)scale;
        byte bgR = isDark ? (byte)24 : (byte)249;
        byte bgG = isDark ? (byte)28 : (byte)250;
        byte bgB = isDark ? (byte)32 : (byte)252;
        byte txtR = isDark ? (byte)244 : (byte)24;
        byte txtG = isDark ? (byte)247 : (byte)28;
        byte txtB = isDark ? (byte)250 : (byte)32;

        float rad = 8f * sc;
        IntPtr outer = BookmarkGdiPlus.CreateDockedRoundedPath(0.6f, 0.6f, widthPx - 1.2f, heightPx - 1.2f, rad, rad, rad, rad);
        IntPtr inner = BookmarkGdiPlus.CreateDockedRoundedPath(1.6f, 1.6f, widthPx - 3.2f, heightPx - 3.2f, rad - 1f, rad - 1f, rad - 1f, rad - 1f);
        if (outer != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(236, bgR, bgG, bgB), out IntPtr bgBrush) == 0 && bgBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, bgBrush, outer);
                BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
            }
            BookmarkGdiPlus.DrawDualStrokePath(g, outer, inner, Math.Max(1f, sc));
            BookmarkGdiPlus.GdipDeletePath(outer);
        }
        if (inner != IntPtr.Zero) BookmarkGdiPlus.GdipDeletePath(inner);

        string label = BookmarkGdiPlus.FormatSlotTooltip(title, slotState, isPinnedCompare);
        BookmarkGdiPlus.DrawSingleLineText(
            g, label,
            8f * sc, 0f, Math.Max(8f, widthPx - 16f * sc), heightPx,
            12f * sc, BookmarkGdiPlus.ToArgb(255, txtR, txtG, txtB), centerAlign: true);
    }
}

/// <summary>
/// 5. 经典胶囊（兼容保留）：完整延续旧版圆角矩形与横/竖排预设。
/// </summary>
internal sealed class ClassicCapsuleRenderer : IBookmarkRenderer
{
    public (int Width, int Height) MeasureIdleSize(BookmarkRenderContext ctx) =>
        ctx.Style.ResolveDimensions(ctx.DockEdge);

    public (int Width, int Height) MeasureExpandedSize(BookmarkRenderContext ctx) =>
        ctx.Style.ResolveDimensions(ctx.DockEdge);

    public void Render(IntPtr g, int widthPx, int heightPx, BookmarkRenderContext ctx, float expandProgress, float hoverGlow)
    {
        float sc = (float)ctx.Scale;
        var (bgR, bgG, bgB, bgA, textR, textG, textB, barR, barG, barB) =
            BookmarkGdiPlus.ResolveSurfacePalette(ctx.Style, ctx.Visual, ctx.IsDarkTheme, ctx.ThemeAccent, ctx.OpacityPercent);

        float rad = (float)(ctx.Style.CornerRadius * sc);
        float rTL = ctx.DockEdge is DockEdge.Left or DockEdge.Top ? 0f : rad;
        float rTR = ctx.DockEdge is DockEdge.Right or DockEdge.Top ? 0f : rad;
        float rBR = ctx.DockEdge is DockEdge.Right or DockEdge.Bottom ? 0f : rad;
        float rBL = ctx.DockEdge is DockEdge.Left or DockEdge.Bottom ? 0f : rad;

        IntPtr bgPath = BookmarkGdiPlus.CreateDockedRoundedPath(0.5f, 0.5f, widthPx - 1f, heightPx - 1f, rTL, rTR, rBR, rBL);
        if (bgPath != IntPtr.Zero)
        {
            try
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(bgA, bgR, bgG, bgB), out IntPtr bgBrush) == 0)
                {
                    BookmarkGdiPlus.GdipFillPath(g, bgBrush, bgPath);
                    BookmarkGdiPlus.GdipDeleteBrush(bgBrush);
                }

                BookmarkGdiPlus.GdipSetClipPath(g, bgPath, 0);
                float barThick = (float)Math.Max(2.0, Math.Round((ctx.Style.ColorScope == BookmarkColorScope.AccentBarOnly ? 3.5 : 2.5) * sc));
                byte barAlpha = ctx.Style.ColorScope == BookmarkColorScope.AccentBarOnly
                    ? (byte)255
                    : (byte)(hoverGlow > 0.3f ? 235 : 185);
                if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(barAlpha, barR, barG, barB), out IntPtr barBrush) == 0)
                {
                    switch (ctx.DockEdge)
                    {
                        case DockEdge.Left: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0, 0, barThick, heightPx); break;
                        case DockEdge.Right: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, widthPx - barThick, 0, barThick, heightPx); break;
                        case DockEdge.Top: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0, 0, widthPx, barThick); break;
                        case DockEdge.Bottom: BookmarkGdiPlus.GdipFillRectangle(g, barBrush, 0, heightPx - barThick, widthPx, barThick); break;
                    }
                    BookmarkGdiPlus.GdipDeleteBrush(barBrush);
                }
                BookmarkGdiPlus.GdipResetClip(g);

                BookmarkGdiPlus.DrawDualStrokePath(g, bgPath, null, (float)Math.Max(1.0, sc));
            }
            finally
            {
                BookmarkGdiPlus.GdipDeletePath(bgPath);
            }
        }

        bool isVerticalSide = ctx.DockEdge is DockEdge.Left or DockEdge.Right &&
                              ctx.Style.SideOrientation == BookmarkSideOrientation.Vertical &&
                              ctx.Style.ShowName;
        bool drawIcon = ctx.Style.ShowIcon && ctx.Visual != null;
        bool drawName = ctx.Style.ShowName && !string.IsNullOrWhiteSpace(ctx.Title);
        int padMain = (int)Math.Round(8 * sc);
        int iconSize = (int)Math.Round(Math.Clamp(ctx.Style.FontSize + 4, 14, 22) * sc);
        int gap = (int)Math.Round(6 * sc);

        float iconAlpha = BookmarkGdiPlus.GetSlotIconAlpha(ctx.SlotState);
        if (isVerticalSide)
        {
            int curY = padMain;
            if (drawIcon && ctx.Visual != null)
            {
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, (widthPx - iconSize) / 2, curY, iconSize, iconSize, iconAlpha);
                curY += iconSize + gap;
            }
            if (drawName)
            {
                BookmarkGdiPlus.DrawVerticalText(
                    g, ctx.Title, 0, curY, widthPx, Math.Max(10, heightPx - curY - padMain / 2),
                    (float)(ctx.Style.FontSize * sc), BookmarkGdiPlus.ToArgb(255, textR, textG, textB));
            }
        }
        else if (drawIcon && !drawName && ctx.Visual != null)
        {
            BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, (widthPx - iconSize) / 2, (heightPx - iconSize) / 2, iconSize, iconSize, iconAlpha);
        }
        else
        {
            float barOffset = 3f * sc;
            float leftPad = ctx.DockEdge == DockEdge.Left ? padMain + barOffset : padMain;
            float rightPad = ctx.DockEdge == DockEdge.Right ? padMain + barOffset : padMain;
            float textLeft = leftPad;
            if (drawIcon && ctx.Visual != null)
            {
                int ix = (int)Math.Round(leftPad);
                BookmarkGdiPlus.DrawIconPixels(g, ctx.Visual, ix, (heightPx - iconSize) / 2, iconSize, iconSize, iconAlpha);
                textLeft = ix + iconSize + gap;
            }
            if (drawName)
            {
                BookmarkGdiPlus.DrawSingleLineText(
                    g, ctx.Title, textLeft, 0f, Math.Max(8f, widthPx - textLeft - rightPad), heightPx,
                    (float)(ctx.Style.FontSize * sc), BookmarkGdiPlus.ToArgb(255, textR, textG, textB), !drawIcon);
            }
        }

        if (ctx.IsPinnedCompare)
        {
            float px = ctx.DockEdge == DockEdge.Right ? 8 * sc : widthPx - 8 * sc;
            BookmarkGdiPlus.DrawPinBadge(g, px, 8 * sc, sc, barR, barG, barB);
        }
        if (ctx.SlotState is BookmarkSlotState.Minimized or BookmarkSlotState.TrayResident)
        {
            BookmarkGdiPlus.DrawSlotStateIndicator(g, 0, 0, widthPx, heightPx, sc, ctx.SlotState, ctx.IsDarkTheme);
        }
    }
}

internal enum ContextMenuIconKind
{
    Pin,
    Topmost,
    Settings,
    Undock
}

internal sealed class BookmarkContextMenuItem
{
    public required BookmarkInteractionKind Action { get; init; }
    public required string Label { get; init; }
    public required ContextMenuIconKind Icon { get; init; }
    public bool IsChecked { get; init; }
    public bool IsDanger { get; init; }
    public bool IsDisabled { get; init; }
    public bool SeparatorBefore { get; init; }
}

internal sealed class BookmarkContextMenuModel
{
    public required string AppTitle { get; init; }
    public required BookmarkSlotState SlotState { get; init; }
    public AppIconColorExtractor.CachedAppVisual? Visual { get; init; }
    public bool IsDarkTheme { get; init; }
    public (byte R, byte G, byte B) ThemeAccent { get; init; }
    public double Scale { get; init; } = 1.0;
    public int HoveredIndex { get; set; } = -1;
    public required List<BookmarkContextMenuItem> Items { get; init; }
}

internal static class BookmarkContextMenuRenderer
{
    public const int ShadowPadDip = 8;
    public const int CardWidthDip = 224;
    public const int HeaderHeightDip = 38;
    public const int ItemHeightDip = 34;
    public const int ItemInsetDip = 6;
    public const int DividerBlockDip = 9;
    public const int FooterPadDip = 6;

    public static (int WidthPx, int HeightPx) MeasureSizePx(BookmarkContextMenuModel model)
    {
        double sc = Math.Max(1.0, model.Scale);
        double totalDipH = ShadowPadDip * 2 + HeaderHeightDip + FooterPadDip;
        foreach (var item in model.Items)
        {
            if (item.SeparatorBefore) totalDipH += DividerBlockDip;
            totalDipH += ItemHeightDip;
        }
        int w = (int)Math.Round((CardWidthDip + ShadowPadDip * 2) * sc);
        int h = (int)Math.Round(totalDipH * sc);
        return (Math.Max(120, w), Math.Max(80, h));
    }

    public static int HitTestItemIndex(BookmarkContextMenuModel model, int clientX, int clientY)
    {
        float sc = (float)Math.Max(1.0, model.Scale);
        float pad = ShadowPadDip * sc;
        float cardW = CardWidthDip * sc;
        float inset = ItemInsetDip * sc;
        if (clientX < pad + inset || clientX > pad + cardW - inset)
            return -1;

        float curY = pad + HeaderHeightDip * sc;
        float rowH = ItemHeightDip * sc;
        float divH = DividerBlockDip * sc;

        for (int i = 0; i < model.Items.Count; i++)
        {
            var item = model.Items[i];
            if (item.SeparatorBefore)
                curY += divH;

            if (clientY >= curY && clientY < curY + rowH)
                return item.IsDisabled ? -1 : i;

            curY += rowH;
        }
        return -1;
    }

    public static void Render(IntPtr g, int widthPx, int heightPx, BookmarkContextMenuModel model)
    {
        float sc = (float)Math.Max(1.0, model.Scale);
        float pad = ShadowPadDip * sc;
        float cardX = pad;
        float cardY = pad;
        float cardW = Math.Max(40f, widthPx - pad * 2f);
        float cardH = Math.Max(40f, heightPx - pad * 2f);
        float rad = 12f * sc;
        bool dark = model.IsDarkTheme;
        var (accR, accG, accB) = model.ThemeAccent;

        // 1. 三层冷灰柔和投影
        for (int layer = 3; layer >= 1; layer--)
        {
            float spread = (layer * 1.8f) * sc;
            float yOff = (1.5f + layer * 0.6f) * sc;
            byte a = dark
                ? (layer == 1 ? (byte)55 : (layer == 2 ? (byte)32 : (byte)16))
                : (layer == 1 ? (byte)20 : (layer == 2 ? (byte)12 : (byte)6));
            uint shColor = dark ? BookmarkGdiPlus.ToArgb(a, 0, 0, 0) : BookmarkGdiPlus.ToArgb(a, 15, 23, 42);
            IntPtr shPath = BookmarkGdiPlus.CreateDockedRoundedPath(
                cardX - spread, cardY + yOff - spread * 0.4f,
                cardW + spread * 2f, cardH + spread * 1.4f,
                rad + spread * 0.5f, rad + spread * 0.5f, rad + spread * 0.5f, rad + spread * 0.5f);
            if (shPath != IntPtr.Zero)
            {
                if (BookmarkGdiPlus.GdipCreateSolidFill(shColor, out IntPtr shBrush) == 0 && shBrush != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipFillPath(g, shBrush, shPath);
                    BookmarkGdiPlus.GdipDeleteBrush(shBrush);
                }
                BookmarkGdiPlus.GdipDeletePath(shPath);
            }
        }

        // 2. 12px 圆角主卡片与双层描边
        IntPtr cardPath = BookmarkGdiPlus.CreateDockedRoundedPath(cardX, cardY, cardW, cardH, rad, rad, rad, rad);
        IntPtr innerCardPath = BookmarkGdiPlus.CreateDockedRoundedPath(cardX + 1f, cardY + 1f, cardW - 2f, cardH - 2f, Math.Max(1f, rad - 1f), Math.Max(1f, rad - 1f), Math.Max(1f, rad - 1f), Math.Max(1f, rad - 1f));
        if (cardPath != IntPtr.Zero)
        {
            uint cardBg = dark ? BookmarkGdiPlus.ToArgb(246, 27, 32, 29) : BookmarkGdiPlus.ToArgb(246, 249, 250, 252);
            if (BookmarkGdiPlus.GdipCreateSolidFill(cardBg, out IntPtr cardBrush) == 0 && cardBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, cardBrush, cardPath);
                BookmarkGdiPlus.GdipDeleteBrush(cardBrush);
            }

            uint outerBorder = dark ? BookmarkGdiPlus.ToArgb(255, 61, 71, 66) : BookmarkGdiPlus.ToArgb(255, 201, 211, 223);
            if (BookmarkGdiPlus.GdipCreatePen1(outerBorder, Math.Max(1f, sc), 2, out IntPtr borderPen) == 0 && borderPen != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipDrawPath(g, borderPen, cardPath);
                BookmarkGdiPlus.GdipDeletePen(borderPen);
            }
            if (innerCardPath != IntPtr.Zero)
            {
                uint innerHi = dark ? BookmarkGdiPlus.ToArgb(26, 255, 255, 255) : BookmarkGdiPlus.ToArgb(165, 255, 255, 255);
                if (BookmarkGdiPlus.GdipCreatePen1(innerHi, Math.Max(1f, sc), 2, out IntPtr hiPen) == 0 && hiPen != IntPtr.Zero)
                {
                    BookmarkGdiPlus.GdipDrawPath(g, hiPen, innerCardPath);
                    BookmarkGdiPlus.GdipDeletePen(hiPen);
                }
            }
            BookmarkGdiPlus.GdipDeletePath(cardPath);
        }
        if (innerCardPath != IntPtr.Zero) BookmarkGdiPlus.GdipDeletePath(innerCardPath);

        // 3. 顶部应用 Header
        float headerH = HeaderHeightDip * sc;
        float hPad = 12f * sc;
        int iconSize = (int)Math.Round(16 * sc);
        float titleLeft = cardX + hPad;

        if (model.Visual != null)
        {
            int ix = (int)Math.Round(cardX + hPad);
            int iy = (int)Math.Round(cardY + (headerH - iconSize) * 0.5f);
            BookmarkGdiPlus.DrawIconPixels(g, model.Visual, ix, iy, iconSize, iconSize);
            titleLeft = ix + iconSize + 7f * sc;
        }
        else
        {
            float dotD = 8f * sc;
            if (BookmarkGdiPlus.GdipCreateSolidFill(BookmarkGdiPlus.ToArgb(255, accR, accG, accB), out IntPtr dotBrush) == 0 && dotBrush != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillEllipse(g, dotBrush, cardX + hPad, cardY + (headerH - dotD) * 0.5f, dotD, dotD);
                BookmarkGdiPlus.GdipDeleteBrush(dotBrush);
            }
            titleLeft = cardX + hPad + dotD + 7f * sc;
        }

        string statusText = model.SlotState switch
        {
            BookmarkSlotState.Visible => "已展开",
            BookmarkSlotState.Minimized => "最小化",
            BookmarkSlotState.TrayResident => "后台驻留",
            _ => "贴边"
        };
        float pillW = (statusText.Length >= 4 ? 50f : 40f) * sc;
        float pillH = 18f * sc;
        float pillX = cardX + cardW - hPad - pillW;
        float pillY = cardY + (headerH - pillH) * 0.5f;

        uint pillBg = dark ? BookmarkGdiPlus.ToArgb(255, 35, 41, 37) : BookmarkGdiPlus.ToArgb(255, 235, 240, 245);
        uint pillText = dark ? BookmarkGdiPlus.ToArgb(255, 161, 161, 170) : BookmarkGdiPlus.ToArgb(255, 90, 99, 112);
        IntPtr pillPath = BookmarkGdiPlus.CreateDockedRoundedPath(pillX, pillY, pillW, pillH, 9f * sc, 9f * sc, 9f * sc, 9f * sc);
        if (pillPath != IntPtr.Zero)
        {
            if (BookmarkGdiPlus.GdipCreateSolidFill(pillBg, out IntPtr pb) == 0 && pb != IntPtr.Zero)
            {
                BookmarkGdiPlus.GdipFillPath(g, pb, pillPath);
                BookmarkGdiPlus.GdipDeleteBrush(pb);
            }
            BookmarkGdiPlus.GdipDeletePath(pillPath);
        }
        BookmarkGdiPlus.DrawSingleLineText(g, statusText, pillX, pillY, pillW, pillH, 10f * sc, pillText, centerAlign: true, bold: false);

        uint inkPrimary = dark ? BookmarkGdiPlus.ToArgb(255, 244, 244, 245) : BookmarkGdiPlus.ToArgb(255, 9, 9, 11);
        float titleMaxW = Math.Max(20f, pillX - 6f * sc - titleLeft);
        BookmarkGdiPlus.DrawSingleLineText(g, model.AppTitle, titleLeft, cardY, titleMaxW, headerH, 12f * sc, inkPrimary, centerAlign: false, bold: true);

        uint divColor = dark ? BookmarkGdiPlus.ToArgb(255, 41, 48, 44) : BookmarkGdiPlus.ToArgb(255, 223, 229, 238);
        DrawHorizontalLine(g, cardX + hPad * 0.7f, cardY + headerH - 0.5f, cardX + cardW - hPad * 0.7f, divColor, Math.Max(1f, sc * 0.9f));

        // 4. 菜单行
        float curY = cardY + headerH;
        float inset = ItemInsetDip * sc;
        float rowW = cardW - inset * 2f;
        float rowH = ItemHeightDip * sc;
        float divH = DividerBlockDip * sc;
        float itemRad = 8f * sc;

        for (int i = 0; i < model.Items.Count; i++)
        {
            var item = model.Items[i];
            if (item.SeparatorBefore)
            {
                float lineY = curY + divH * 0.5f;
                DrawHorizontalLine(g, cardX + hPad, lineY, cardX + cardW - hPad, divColor, Math.Max(1f, sc * 0.9f));
                curY += divH;
            }

            float rx = cardX + inset;
            float ry = curY + 1f * sc;
            float rh = rowH - 2f * sc;
            bool hovered = i == model.HoveredIndex && !item.IsDisabled;

            if (hovered || item.IsChecked)
            {
                uint bgCol;
                if (hovered)
                {
                    bgCol = item.IsDanger
                        ? (dark ? BookmarkGdiPlus.ToArgb(255, 52, 39, 42) : BookmarkGdiPlus.ToArgb(255, 242, 236, 238))
                        : (dark ? BookmarkGdiPlus.ToArgb(255, 40, 48, 43) : BookmarkGdiPlus.ToArgb(255, 235, 240, 245));
                }
                else
                {
                    bgCol = BookmarkGdiPlus.ToArgb(dark ? (byte)34 : (byte)20, accR, accG, accB);
                }

                IntPtr rowPath = BookmarkGdiPlus.CreateDockedRoundedPath(rx, ry, rowW, rh, itemRad, itemRad, itemRad, itemRad);
                if (rowPath != IntPtr.Zero)
                {
                    if (BookmarkGdiPlus.GdipCreateSolidFill(bgCol, out IntPtr rb) == 0 && rb != IntPtr.Zero)
                    {
                        BookmarkGdiPlus.GdipFillPath(g, rb, rowPath);
                        BookmarkGdiPlus.GdipDeleteBrush(rb);
                    }
                    BookmarkGdiPlus.GdipDeletePath(rowPath);
                }
            }

            uint fgCol;
            if (item.IsDisabled)
            {
                fgCol = dark ? BookmarkGdiPlus.ToArgb(255, 113, 113, 122) : BookmarkGdiPlus.ToArgb(255, 161, 161, 170);
            }
            else if (item.IsDanger && hovered)
            {
                fgCol = dark ? BookmarkGdiPlus.ToArgb(255, 237, 170, 177) : BookmarkGdiPlus.ToArgb(255, 154, 59, 70);
            }
            else if (item.IsChecked)
            {
                fgCol = BookmarkGdiPlus.ToArgb(255, accR, accG, accB);
            }
            else
            {
                fgCol = inkPrimary;
            }

            float iconCx = rx + 16f * sc;
            float iconCy = ry + rh * 0.5f;
            DrawMenuIcon(g, item.Icon, iconCx, iconCy, sc, fgCol);

            float textX = rx + 30f * sc;
            float textW = Math.Max(20f, rowW - 30f * sc - (item.IsChecked ? 24f * sc : 8f * sc));
            BookmarkGdiPlus.DrawSingleLineText(g, item.Label, textX, ry, textW, rh, 12f * sc, fgCol, centerAlign: false, bold: false);

            if (item.IsChecked)
            {
                DrawCheckMark(g, rx + rowW - 15f * sc, iconCy, sc, BookmarkGdiPlus.ToArgb(255, accR, accG, accB));
            }

            curY += rowH;
        }
    }

    private static void DrawHorizontalLine(IntPtr g, float x1, float y, float x2, uint argb, float stroke)
    {
        if (BookmarkGdiPlus.GdipCreatePen1(argb, stroke, 2, out IntPtr pen) == 0 && pen != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipDrawLine(g, pen, x1, y, x2, y);
            BookmarkGdiPlus.GdipDeletePen(pen);
        }
    }

    private static void DrawCheckMark(IntPtr g, float cx, float cy, float sc, uint argb)
    {
        if (BookmarkGdiPlus.GdipCreatePen1(argb, Math.Max(1.4f, 1.6f * sc), 2, out IntPtr pen) == 0 && pen != IntPtr.Zero)
        {
            BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 3.5f * sc, cy + 0.2f * sc, cx - 1.0f * sc, cy + 2.8f * sc);
            BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 1.0f * sc, cy + 2.8f * sc, cx + 4.0f * sc, cy - 2.6f * sc);
            BookmarkGdiPlus.GdipDeletePen(pen);
        }
    }

    private static void DrawMenuIcon(IntPtr g, ContextMenuIconKind kind, float cx, float cy, float sc, uint argb)
    {
        if (BookmarkGdiPlus.GdipCreatePen1(argb, Math.Max(1.2f, 1.35f * sc), 2, out IntPtr pen) != 0 || pen == IntPtr.Zero)
            return;

        try
        {
            switch (kind)
            {
                case ContextMenuIconKind.Pin:
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 3.5f * sc, cy - 4.2f * sc, cx + 3.5f * sc, cy - 4.2f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 2.2f * sc, cy - 4.2f * sc, cx - 2.6f * sc, cy + 0.5f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx + 2.2f * sc, cy - 4.2f * sc, cx + 2.6f * sc, cy + 0.5f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.2f * sc, cy + 0.5f * sc, cx + 4.2f * sc, cy + 0.5f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx, cy + 0.5f * sc, cx, cy + 4.8f * sc);
                    break;

                case ContextMenuIconKind.Topmost:
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.2f * sc, cy - 4.2f * sc, cx + 4.2f * sc, cy - 4.2f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx, cy - 1.6f * sc, cx, cy + 4.6f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 3.0f * sc, cy + 1.2f * sc, cx, cy - 1.8f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx + 3.0f * sc, cy + 1.2f * sc, cx, cy - 1.8f * sc);
                    break;

                case ContextMenuIconKind.Settings:
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.5f * sc, cy - 2.4f * sc, cx + 4.5f * sc, cy - 2.4f * sc);
                    BookmarkGdiPlus.GdipDrawEllipse(g, pen, cx - 2.4f * sc, cy - 4.0f * sc, 3.2f * sc, 3.2f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.5f * sc, cy + 2.4f * sc, cx + 4.5f * sc, cy + 2.4f * sc);
                    BookmarkGdiPlus.GdipDrawEllipse(g, pen, cx + 0.2f * sc, cy + 0.8f * sc, 3.2f * sc, 3.2f * sc);
                    break;

                case ContextMenuIconKind.Undock:
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 0.5f * sc, cy - 4.2f * sc, cx + 3.8f * sc, cy - 4.2f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx + 3.8f * sc, cy - 4.2f * sc, cx + 3.8f * sc, cy + 4.2f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx + 3.8f * sc, cy + 4.2f * sc, cx - 0.5f * sc, cy + 4.2f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.2f * sc, cy, cx + 1.6f * sc, cy);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.2f * sc, cy, cx - 1.6f * sc, cy - 2.4f * sc);
                    BookmarkGdiPlus.GdipDrawLine(g, pen, cx - 4.2f * sc, cy, cx - 1.6f * sc, cy + 2.4f * sc);
                    break;
            }
        }
        finally
        {
            BookmarkGdiPlus.GdipDeletePen(pen);
        }
    }
}
