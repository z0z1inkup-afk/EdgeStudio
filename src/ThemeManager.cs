using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI;

namespace SteamEdgeHide;

/// <summary>
/// 全局主题、强调色与面板材质管理器（支持 Windows 10 19045+ 与 Windows 11）。
/// </summary>
public static class ThemeManager
{
    private static readonly ConditionalWeakTable<ContentDialog, object> s_fixedDialogs = new();

    public static bool IsMicaSupported
    {
        get
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                return false;
            try
            {
                return MicaController.IsSupported();
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsAcrylicSupported
    {
        get
        {
            try
            {
                return DesktopAcrylicController.IsSupported();
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("AppsUseLightTheme");
            if (val is int intVal)
                return intVal == 0;
        }
        catch
        {
            // Ignore registry errors
        }
        return false;
    }

    public static (byte R, byte G, byte B) GetSystemAccentColor()
    {
        try
        {
            if (NativeMethods.DwmGetColorizationColor(out uint argb, out _) == 0)
            {
                byte r = (byte)((argb >> 16) & 0xFF);
                byte g = (byte)((argb >> 8) & 0xFF);
                byte b = (byte)(argb & 0xFF);
                if (r + g + b > 24)
                    return (r, g, b);
            }
        }
        catch
        {
            // Fallback below
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return (r, g, b);
            }
        }
        catch
        {
            // Fallback below
        }

        return (37, 99, 235); // #2563EB
    }

    public static bool ResolveIsDark(PersonalizationSettings? p)
    {
        if (p == null) return false;
        return p.ThemeMode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => IsSystemDarkMode()
        };
    }

    public static (byte R, byte G, byte B) ResolveAccentRgb(PersonalizationSettings? p)
    {
        if (p == null || p.UseSystemAccent)
            return GetSystemAccentColor();
        return PinBorderSettings.ParseRgb(p.AccentColorHex);
    }

    public static Color ShiftColor(Color c, double factor)
    {
        byte Scale(byte ch) => (byte)Math.Clamp(Math.Round(ch * factor), 0, 255);
        return Color.FromArgb(c.A, Scale(c.R), Scale(c.G), Scale(c.B));
    }

    private static (Color Hover, Color Pressed) ComputeAccentStateColors(Color accent, bool dark)
    {
        // 极深强调色（如极简黑 #09090B）若按比例乘 0.88 几乎无肉眼变化，改为柔和提亮反馈
        if (accent.R + accent.G + accent.B < 60)
        {
            return (
                Color.FromArgb(255, (byte)Math.Min(255, accent.R + 30), (byte)Math.Min(255, accent.G + 30), (byte)Math.Min(255, accent.B + 31)),
                Color.FromArgb(255, (byte)Math.Min(255, accent.R + 54), (byte)Math.Min(255, accent.G + 54), (byte)Math.Min(255, accent.B + 59))
            );
        }

        if (dark)
        {
            byte Lift(byte ch) => (byte)Math.Clamp(Math.Round(ch + (255 - ch) * 0.14), 0, 255);
            return (
                Color.FromArgb(255, Lift(accent.R), Lift(accent.G), Lift(accent.B)),
                ShiftColor(accent, 0.86)
            );
        }

        return (ShiftColor(accent, 0.88), ShiftColor(accent, 0.76));
    }

    public static FontFamily GetFontFamily(string key)
    {
        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(key, out object? obj) &&
            obj is FontFamily font)
        {
            return font;
        }
        return new FontFamily("Microsoft YaHei UI");
    }

    public static SolidColorBrush GetBrush(string key, Color fallback)
    {
        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(key, out object? obj) &&
            obj is SolidColorBrush brush)
        {
            return brush;
        }
        return new SolidColorBrush(fallback);
    }

    private static void SetResourceBrushColor(ResourceDictionary res, string key, Color color)
    {
        if (res.TryGetValue(key, out object? obj) && obj is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    public static void ApplyApplicationTheme(PersonalizationSettings p)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;

        bool dark = ResolveIsDark(p);
        var (ar, ag, ab) = ResolveAccentRgb(p);
        var accent = Color.FromArgb(255, ar, ag, ab);
        var (onAr, onAg, onAb) = AppIconColorExtractor.ResolveReadableTextColor(ar, ag, ab);
        var onAccent = Color.FromArgb(255, onAr, onAg, onAb);

        double t = Math.Clamp((p.PanelOpacityPercent - 60) / 40.0, 0.0, 1.0);
        bool useMica = p.BackdropMode == AppBackdropMode.Mica && IsMicaSupported;

        byte canvasAlpha;
        byte glassCardAlpha;
        byte workspaceCardAlpha;
        double modalTintOpacity;

        if (p.BackdropMode == AppBackdropMode.Solid)
        {
            canvasAlpha = 255;
            glassCardAlpha = 255;
            workspaceCardAlpha = 255;
            modalTintOpacity = 1.0;
        }
        else if (useMica)
        {
            // Win11 原生云母：极轻薄画布遮罩 + 半透明卡片，让系统壁纸色温漫反射清晰透出
            canvasAlpha = (byte)Math.Round(t * (dark ? 64 : 72));
            glassCardAlpha = (byte)Math.Round(132 + t * 66);
            workspaceCardAlpha = (byte)Math.Round(148 + t * 64);
            modalTintOpacity = 0.78 + t * 0.14;
        }
        else
        {
            // 亚克力磨砂：即使 100% 仍保留柔和透底光影，调低滑块时呈现更高通透感
            canvasAlpha = (byte)Math.Round((dark ? 36 : 48) + t * (dark ? 106 : 108));
            glassCardAlpha = (byte)Math.Round(148 + t * 66);
            workspaceCardAlpha = (byte)Math.Round(160 + t * 66);
            modalTintOpacity = 0.62 + t * 0.24;
        }

        bool isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        byte secondarySurfaceAlpha;
        if (p.BackdropMode == AppBackdropMode.Solid)
        {
            secondarySurfaceAlpha = 255;
        }
        else if (useMica)
        {
            secondarySurfaceAlpha = canvasAlpha;
        }
        else if (isWin11)
        {
            secondarySurfaceAlpha = (byte)Math.Round((dark ? 64 : 76) + t * (dark ? 110 : 112));
        }
        else
        {
            secondarySurfaceAlpha = (byte)Math.Round((dark ? 120 : 136) + t * (dark ? 98 : 92));
        }

        if (dark)
        {
            SetResourceBrushColor(res, "CanvasTintBrush", Color.FromArgb(canvasAlpha, 17, 20, 18));
            SetResourceBrushColor(res, "CardSurfaceBrush", Color.FromArgb(255, 27, 32, 29));
            SetResourceBrushColor(res, "GlassCardBrush", Color.FromArgb(glassCardAlpha, 27, 32, 29));
            SetResourceBrushColor(res, "WorkspaceCardBrush", Color.FromArgb(workspaceCardAlpha, 27, 32, 29));
            SetResourceBrushColor(res, "SubtleSurfaceBrush", Color.FromArgb(255, 35, 41, 37));
            SetResourceBrushColor(res, "HoverSurfaceBrush", Color.FromArgb(255, 40, 48, 43));
            SetResourceBrushColor(res, "HeroCanvasBgBrush", Color.FromArgb(255, 23, 28, 25));
            SetResourceBrushColor(res, "DotPatternBrush", Color.FromArgb(34, 244, 244, 245));
            SetResourceBrushColor(res, "PanelBorderBrush", Color.FromArgb(255, 61, 71, 66));
            SetResourceBrushColor(res, "HairlineBorderBrush", Color.FromArgb(255, 52, 60, 55));
            SetResourceBrushColor(res, "SoftDividerBrush", Color.FromArgb(255, 41, 48, 44));
            SetResourceBrushColor(res, "FavoriteStarBrush", Color.FromArgb(255, 199, 174, 118));
            SetResourceBrushColor(res, "SubtleHoverBgBrush", Color.FromArgb(255, 44, 52, 47));
            SetResourceBrushColor(res, "SubtlePressedBgBrush", Color.FromArgb(255, 53, 62, 56));
            SetResourceBrushColor(res, "SubtleHoverBorderBrush", Color.FromArgb(255, 72, 83, 76));
            SetResourceBrushColor(res, "GhostHoverBgBrush", Color.FromArgb(28, 255, 255, 255));
            SetResourceBrushColor(res, "GhostPressedBgBrush", Color.FromArgb(44, 255, 255, 255));
            SetResourceBrushColor(res, "TileHoverBgBrush", Color.FromArgb(255, 36, 43, 39));
            SetResourceBrushColor(res, "TilePressedBgBrush", Color.FromArgb(255, 45, 54, 49));
            SetResourceBrushColor(res, "TileHoverBorderBrush", Color.FromArgb(255, 74, 86, 79));

            SetResourceBrushColor(res, "InkPrimaryBrush", Color.FromArgb(255, 244, 244, 245));
            SetResourceBrushColor(res, "InkSecondaryBrush", Color.FromArgb(255, 212, 212, 216));
            SetResourceBrushColor(res, "InkMutedBrush", Color.FromArgb(255, 161, 161, 170));
            SetResourceBrushColor(res, "InkSubtleBrush", Color.FromArgb(255, 113, 113, 122));
            SetResourceBrushColor(res, "OnInkPrimaryBrush", onAccent);

            SetResourceBrushColor(res, "DangerTextBrush", Color.FromArgb(255, 248, 113, 113));
            SetResourceBrushColor(res, "DangerBorderBrush", Color.FromArgb(255, 127, 29, 29));
            SetResourceBrushColor(res, "DangerSurfaceBrush", Color.FromArgb(255, 69, 10, 10));
            SetResourceBrushColor(res, "DangerHoverBgBrush", Color.FromArgb(255, 84, 20, 20));
            SetResourceBrushColor(res, "DangerPressedBgBrush", Color.FromArgb(255, 102, 24, 24));
            SetResourceBrushColor(res, "DangerHoverBorderBrush", Color.FromArgb(255, 185, 28, 28));
            SetResourceBrushColor(res, "DangerTitleBrush", Color.FromArgb(255, 252, 165, 165));
            SetResourceBrushColor(res, "DangerBodyBrush", Color.FromArgb(255, 254, 202, 202));

            SetResourceBrushColor(res, "SectionBadgeBgBrush", Color.FromArgb(44, ar, ag, ab));
            SetResourceBrushColor(res, "ExitButtonBgBrush", Color.FromArgb(255, 41, 33, 35));
            SetResourceBrushColor(res, "ExitButtonHoverBgBrush", Color.FromArgb(255, 52, 39, 42));
            SetResourceBrushColor(res, "ExitButtonPressedBgBrush", Color.FromArgb(255, 62, 46, 50));
            SetResourceBrushColor(res, "ExitHoverBgBrush", Color.FromArgb(255, 52, 39, 42));
            SetResourceBrushColor(res, "ExitPressedBgBrush", Color.FromArgb(255, 62, 46, 50));
            SetResourceBrushColor(res, "ExitButtonBorderBrush", Color.FromArgb(255, 71, 53, 57));
            SetResourceBrushColor(res, "ExitButtonHoverBorderBrush", Color.FromArgb(255, 92, 65, 71));
            SetResourceBrushColor(res, "ExitButtonForegroundBrush", Color.FromArgb(255, 223, 154, 161));
            SetResourceBrushColor(res, "ExitButtonHoverForegroundBrush", Color.FromArgb(255, 237, 170, 177));

            if (res.TryGetValue("ModalGlassBrush", out object? modalObj) && modalObj is AcrylicBrush modalBrush)
            {
                modalBrush.TintColor = Color.FromArgb(255, 27, 32, 29);
                modalBrush.TintOpacity = modalTintOpacity;
                modalBrush.FallbackColor = Color.FromArgb(255, 27, 32, 29);
            }

            SetResourceBrushColor(res, "SecondaryTraySurfaceBrush", Color.FromArgb(secondarySurfaceAlpha, 17, 20, 18));
            SetResourceBrushColor(res, "SecondaryTrayOuterBorderBrush", Color.FromArgb((byte)(isWin11 ? 0x1C : 0x24), 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayInnerHighlightBrush", Color.FromArgb((byte)(isWin11 ? 0x14 : 0), 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayTextPrimaryBrush", Color.FromArgb(255, 241, 245, 243));
            SetResourceBrushColor(res, "SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 181, 192, 186));
            SetResourceBrushColor(res, "SecondaryTrayTextHoverBrush", Color.FromArgb(255, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayHintBrush", Color.FromArgb(255, 124, 135, 129));
            SetResourceBrushColor(res, "SecondaryTrayBadgeBgBrush", Color.FromArgb(0x14, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayBadgeTextBrush", Color.FromArgb(255, 183, 194, 188));
            SetResourceBrushColor(res, "SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x1A, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTraySlotHoverBorderBrush", Color.FromArgb(0x1A, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTraySlotPressedBgBrush", Color.FromArgb(0x26, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayFooterBgBrush", Color.FromArgb(0x08, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayFooterBorderBrush", Color.FromArgb(0x0F, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveBgBrush", Color.FromArgb(0x29, 16, 185, 129));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveHoverBgBrush", Color.FromArgb(0x38, 16, 185, 129));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveBorderBrush", Color.FromArgb(0x59, 16, 185, 129));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveFgBrush", Color.FromArgb(255, 110, 231, 183));
        }
        else
        {
            SetResourceBrushColor(res, "CanvasTintBrush", Color.FromArgb(canvasAlpha, 229, 234, 240));
            SetResourceBrushColor(res, "CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
            SetResourceBrushColor(res, "GlassCardBrush", Color.FromArgb(glassCardAlpha, 249, 250, 252));
            SetResourceBrushColor(res, "WorkspaceCardBrush", Color.FromArgb(workspaceCardAlpha, 249, 250, 252));
            SetResourceBrushColor(res, "SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
            SetResourceBrushColor(res, "HoverSurfaceBrush", Color.FromArgb(255, 240, 243, 247));
            SetResourceBrushColor(res, "HeroCanvasBgBrush", Color.FromArgb(255, 232, 237, 243));
            SetResourceBrushColor(res, "DotPatternBrush", Color.FromArgb(28, 17, 20, 18));
            SetResourceBrushColor(res, "PanelBorderBrush", Color.FromArgb(255, 201, 211, 223));
            SetResourceBrushColor(res, "HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
            SetResourceBrushColor(res, "SoftDividerBrush", Color.FromArgb(255, 223, 229, 238));
            SetResourceBrushColor(res, "FavoriteStarBrush", Color.FromArgb(255, 184, 155, 94));
            SetResourceBrushColor(res, "SubtleHoverBgBrush", Color.FromArgb(255, 223, 230, 239));
            SetResourceBrushColor(res, "SubtlePressedBgBrush", Color.FromArgb(255, 210, 220, 232));
            SetResourceBrushColor(res, "SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));
            SetResourceBrushColor(res, "GhostHoverBgBrush", Color.FromArgb(20, 9, 9, 11));
            SetResourceBrushColor(res, "GhostPressedBgBrush", Color.FromArgb(36, 9, 9, 11));
            SetResourceBrushColor(res, "TileHoverBgBrush", Color.FromArgb(255, 238, 243, 248));
            SetResourceBrushColor(res, "TilePressedBgBrush", Color.FromArgb(255, 226, 234, 242));
            SetResourceBrushColor(res, "TileHoverBorderBrush", Color.FromArgb(255, 186, 200, 216));

            SetResourceBrushColor(res, "InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
            SetResourceBrushColor(res, "InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
            SetResourceBrushColor(res, "InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
            SetResourceBrushColor(res, "InkSubtleBrush", Color.FromArgb(255, 161, 161, 170));
            SetResourceBrushColor(res, "OnInkPrimaryBrush", onAccent);

            SetResourceBrushColor(res, "DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
            SetResourceBrushColor(res, "DangerBorderBrush", Color.FromArgb(255, 248, 180, 180));
            SetResourceBrushColor(res, "DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
            SetResourceBrushColor(res, "DangerHoverBgBrush", Color.FromArgb(255, 254, 226, 226));
            SetResourceBrushColor(res, "DangerPressedBgBrush", Color.FromArgb(255, 254, 202, 202));
            SetResourceBrushColor(res, "DangerHoverBorderBrush", Color.FromArgb(255, 248, 113, 113));
            SetResourceBrushColor(res, "DangerTitleBrush", Color.FromArgb(255, 185, 28, 28));
            SetResourceBrushColor(res, "DangerBodyBrush", Color.FromArgb(255, 127, 29, 29));

            SetResourceBrushColor(res, "SectionBadgeBgBrush", Color.FromArgb(28, ar, ag, ab));
            SetResourceBrushColor(res, "ExitButtonBgBrush", Color.FromArgb(255, 242, 236, 238));
            SetResourceBrushColor(res, "ExitButtonHoverBgBrush", Color.FromArgb(255, 235, 221, 225));
            SetResourceBrushColor(res, "ExitButtonPressedBgBrush", Color.FromArgb(255, 227, 207, 213));
            SetResourceBrushColor(res, "ExitHoverBgBrush", Color.FromArgb(255, 235, 221, 225));
            SetResourceBrushColor(res, "ExitPressedBgBrush", Color.FromArgb(255, 227, 207, 213));
            SetResourceBrushColor(res, "ExitButtonBorderBrush", Color.FromArgb(255, 222, 206, 211));
            SetResourceBrushColor(res, "ExitButtonHoverBorderBrush", Color.FromArgb(255, 210, 185, 193));
            SetResourceBrushColor(res, "ExitButtonForegroundBrush", Color.FromArgb(255, 154, 59, 70));
            SetResourceBrushColor(res, "ExitButtonHoverForegroundBrush", Color.FromArgb(255, 130, 42, 53));

            if (res.TryGetValue("ModalGlassBrush", out object? modalObj) && modalObj is AcrylicBrush modalBrush)
            {
                modalBrush.TintColor = Color.FromArgb(255, 249, 250, 252);
                modalBrush.TintOpacity = modalTintOpacity;
                modalBrush.FallbackColor = Color.FromArgb(255, 249, 250, 252);
            }

            SetResourceBrushColor(res, "SecondaryTraySurfaceBrush", Color.FromArgb(secondarySurfaceAlpha, 229, 234, 240));
            SetResourceBrushColor(res, "SecondaryTrayOuterBorderBrush", Color.FromArgb((byte)(isWin11 ? 0x1A : 0x29), 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayInnerHighlightBrush", isWin11 ? Color.FromArgb(0x66, 255, 255, 255) : Color.FromArgb(0, 0, 0, 0));
            SetResourceBrushColor(res, "SecondaryTrayTextPrimaryBrush", Color.FromArgb(255, 22, 29, 36));
            SetResourceBrushColor(res, "SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 71, 85, 105));
            SetResourceBrushColor(res, "SecondaryTrayTextHoverBrush", Color.FromArgb(255, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayHintBrush", Color.FromArgb(255, 100, 116, 139));
            SetResourceBrushColor(res, "SecondaryTrayBadgeBgBrush", Color.FromArgb(0x14, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayBadgeTextBrush", Color.FromArgb(255, 71, 85, 105));
            SetResourceBrushColor(res, "SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTraySlotHoverBorderBrush", Color.FromArgb(0x14, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTraySlotPressedBgBrush", Color.FromArgb(0x1E, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayFooterBgBrush", Color.FromArgb(0x09, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayFooterBorderBrush", Color.FromArgb(0x0F, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveBgBrush", Color.FromArgb(0x24, 16, 185, 129));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveHoverBgBrush", Color.FromArgb(0x33, 16, 185, 129));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveBorderBrush", Color.FromArgb(0x59, 16, 185, 129));
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveFgBrush", Color.FromArgb(255, 4, 120, 87));
        }

        // Accent & Primary Action Tokens
        var (hoverAccent, pressAccent) = ComputeAccentStateColors(accent, dark);

        SetResourceBrushColor(res, "AccentBrush", accent);
        SetResourceBrushColor(res, "OnAccentBrush", onAccent);
        SetResourceBrushColor(res, "AccentHoverBrush", hoverAccent);
        SetResourceBrushColor(res, "AccentPressedBrush", pressAccent);
        SetResourceBrushColor(res, "TonalBgBrush", Color.FromArgb((byte)(dark ? 44 : 24), ar, ag, ab));
        SetResourceBrushColor(res, "TonalHoverBgBrush", Color.FromArgb((byte)(dark ? 64 : 38), ar, ag, ab));
        SetResourceBrushColor(res, "TonalPressedBgBrush", Color.FromArgb((byte)(dark ? 84 : 54), ar, ag, ab));
        SetResourceBrushColor(res, "TonalForegroundBrush", dark
            ? Color.FromArgb(255, 244, 244, 245)
            : (ar + ag + ab < 380 ? accent : Color.FromArgb(255, 9, 9, 11)));
        SetResourceBrushColor(res, "ToggleSwitchFillOn", accent);
        SetResourceBrushColor(res, "ToggleSwitchFillOnPointerOver", hoverAccent);
        SetResourceBrushColor(res, "ToggleSwitchFillOnPressed", pressAccent);
        SetResourceBrushColor(res, "ToggleSwitchStrokeOn", accent);
        SetResourceBrushColor(res, "ToggleSwitchStrokeOnPointerOver", hoverAccent);
        SetResourceBrushColor(res, "ToggleSwitchStrokeOnPressed", pressAccent);
    }

    public static void ApplyToWindow(
        Window window,
        IntPtr hwnd,
        AppWindow? appWindow,
        PersonalizationSettings p,
        bool customizeTitleBar = true)
    {
        bool dark = ResolveIsDark(p);
        if (window.Content is FrameworkElement root)
        {
            root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        }

        NativeMethods.SetWindowImmersiveDarkMode(hwnd, dark);

        try
        {
            if (p.BackdropMode == AppBackdropMode.Solid)
            {
                window.SystemBackdrop = null;
            }
            else if (p.BackdropMode == AppBackdropMode.Mica && IsMicaSupported)
            {
                if (window.SystemBackdrop is not MicaBackdrop mica || mica.Kind != MicaKind.BaseAlt)
                    window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            }
            else if (IsAcrylicSupported)
            {
                if (window.SystemBackdrop is not DesktopAcrylicBackdrop)
                    window.SystemBackdrop = new DesktopAcrylicBackdrop();
            }
            else
            {
                window.SystemBackdrop = null;
            }
        }
        catch
        {
            window.SystemBackdrop = null;
        }

        if (customizeTitleBar && appWindow != null && AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = appWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            if (dark)
            {
                tb.ButtonForegroundColor = Color.FromArgb(255, 244, 244, 245);
                tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 113, 113, 122);
                tb.ButtonHoverBackgroundColor = Color.FromArgb(26, 255, 255, 255);
                tb.ButtonHoverForegroundColor = Color.FromArgb(255, 255, 255, 255);
                tb.ButtonPressedBackgroundColor = Color.FromArgb(44, 255, 255, 255);
            }
            else
            {
                tb.ButtonForegroundColor = Color.FromArgb(255, 9, 9, 11);
                tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 161, 161, 170);
                tb.ButtonHoverBackgroundColor = Color.FromArgb(22, 9, 9, 11);
                tb.ButtonHoverForegroundColor = Color.FromArgb(255, 9, 9, 11);
                tb.ButtonPressedBackgroundColor = Color.FromArgb(38, 9, 9, 11);
            }
        }
    }

    public static void ApplyToDialog(FrameworkElement element, PersonalizationSettings p)
    {
        element.RequestedTheme = ResolveIsDark(p) ? ElementTheme.Dark : ElementTheme.Light;
        if (element is ContentDialog dlg && !s_fixedDialogs.TryGetValue(dlg, out _))
        {
            s_fixedDialogs.Add(dlg, new object());
            dlg.Opened += OnContentDialogOpened;
        }
    }

    private static void OnContentDialogOpened(ContentDialog dlg, ContentDialogOpenedEventArgs args)
    {
        RefreshDialogButtonsTheme(dlg);
    }

    public static void RefreshDialogButtonsTheme(ContentDialog dlg)
    {
        // 建立清晰的三级弹窗按钮权重：
        // PrimaryButton（主操作：强调色填充 + AppFontMedium）
        // CloseButton（标准次操作：柔和浅底描边 + AppFontRegular）
        // SecondaryButton（轻量辅助操作：透明幽灵悬停 + AppFontRegular）
        try
        {
            var regularFont = GetFontFamily("AppFontRegular");
            var mediumFont = GetFontFamily("AppFontMedium");

            if (FindDescendant<Button>(dlg, "PrimaryButton") is { } primaryBtn)
            {
                var accent = GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
                var onAccent = GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255));
                var hoverBg = GetBrush("AccentHoverBrush", Color.FromArgb(255, 39, 39, 42));
                var pressBg = GetBrush("AccentPressedBrush", Color.FromArgb(255, 63, 63, 70));

                ApplyButtonStyleIfAvailable(primaryBtn, "PrimaryInkButtonStyle");
                primaryBtn.Height = 36;
                primaryBtn.CornerRadius = new CornerRadius(8);
                primaryBtn.Padding = new Thickness(16, 0, 16, 0);
                primaryBtn.FontFamily = mediumFont;
                primaryBtn.FontSize = 13;
                primaryBtn.FontWeight = FontWeights.Normal;
                primaryBtn.BorderThickness = new Thickness(1);
                primaryBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
                primaryBtn.Background = accent;
                primaryBtn.Foreground = onAccent;
                primaryBtn.BorderBrush = accent;

                primaryBtn.Resources["ButtonBackgroundPointerOver"] = hoverBg;
                primaryBtn.Resources["ButtonBackgroundPressed"] = pressBg;
                primaryBtn.Resources["ButtonForegroundPointerOver"] = onAccent;
                primaryBtn.Resources["ButtonForegroundPressed"] = onAccent;
                primaryBtn.Resources["ButtonBorderBrushPointerOver"] = hoverBg;
                primaryBtn.Resources["ButtonBorderBrushPressed"] = pressBg;
            }

            if (FindDescendant<Button>(dlg, "SecondaryButton") is { } secondaryBtn)
            {
                SyncLightweightSecondaryButtonMetrics(secondaryBtn, regularFont);
            }
            if (FindDescendant<Button>(dlg, "CloseButton") is { } closeBtn)
            {
                SyncCloseDialogButtonMetrics(closeBtn, regularFont);
            }
        }
        catch
        {
            // Ignore visual tree sync errors on non-standard dialogs
        }
    }

    private static void SyncLightweightSecondaryButtonMetrics(Button btn, FontFamily regularFont)
    {
        var inkSecondary = GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
        var inkPrimary = GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
        var ghostHover = GetBrush("GhostHoverBgBrush", Color.FromArgb(20, 9, 9, 11));
        var ghostPressed = GetBrush("GhostPressedBgBrush", Color.FromArgb(36, 9, 9, 11));
        var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        ApplyButtonStyleIfAvailable(btn, "SubtleGhostButtonStyle");
        btn.Height = 36;
        btn.CornerRadius = new CornerRadius(8);
        btn.Padding = new Thickness(14, 0, 14, 0);
        btn.FontFamily = regularFont;
        btn.FontSize = 13;
        btn.FontWeight = FontWeights.Normal;
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.Background = transparent;
        btn.BorderBrush = transparent;
        btn.BorderThickness = new Thickness(0);
        btn.Foreground = inkSecondary;

        btn.Resources["ButtonBackgroundPointerOver"] = ghostHover;
        btn.Resources["ButtonBackgroundPressed"] = ghostPressed;
        btn.Resources["ButtonForegroundPointerOver"] = inkPrimary;
        btn.Resources["ButtonForegroundPressed"] = inkPrimary;
        btn.Resources["ButtonBorderBrushPointerOver"] = transparent;
        btn.Resources["ButtonBorderBrushPressed"] = transparent;
    }

    private static void SyncCloseDialogButtonMetrics(Button btn, FontFamily regularFont)
    {
        var subtleBg = GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var subtleHover = GetBrush("SubtleHoverBgBrush", Color.FromArgb(255, 223, 230, 239));
        var subtlePressed = GetBrush("SubtlePressedBgBrush", Color.FromArgb(255, 210, 220, 232));
        var hairline = GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var hoverBorder = GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));
        var inkPrimary = GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));

        ApplyButtonStyleIfAvailable(btn, "SecondarySoftButtonStyle");
        btn.Height = 36;
        btn.CornerRadius = new CornerRadius(8);
        btn.Padding = new Thickness(16, 0, 16, 0);
        btn.FontFamily = regularFont;
        btn.FontSize = 13;
        btn.FontWeight = FontWeights.Normal;
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.Background = subtleBg;
        btn.BorderBrush = hairline;
        btn.BorderThickness = new Thickness(1);
        btn.Foreground = inkPrimary;

        btn.Resources["ButtonBackgroundPointerOver"] = subtleHover;
        btn.Resources["ButtonBackgroundPressed"] = subtlePressed;
        btn.Resources["ButtonForegroundPointerOver"] = inkPrimary;
        btn.Resources["ButtonForegroundPressed"] = inkPrimary;
        btn.Resources["ButtonBorderBrushPointerOver"] = hoverBorder;
        btn.Resources["ButtonBorderBrushPressed"] = hoverBorder;
    }

    private static void ApplyButtonStyleIfAvailable(Button btn, string styleKey)
    {
        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(styleKey, out object? obj) &&
            obj is Style style &&
            !ReferenceEquals(btn.Style, style))
        {
            btn.Style = style;
        }
    }

    private static T? FindDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
                return match;
            var nested = FindDescendant<T>(child, name);
            if (nested != null)
                return nested;
        }
        return null;
    }
}
