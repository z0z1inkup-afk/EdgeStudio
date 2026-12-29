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
using Windows.UI.ViewManagement;

namespace SteamEdgeHide;

/// <summary>
/// 全局主题、强调色与面板材质管理器（支持 Windows 10 19045+ 与 Windows 11）。
/// </summary>
public static class ThemeManager
{
    private static readonly ConditionalWeakTable<ContentDialog, object> s_fixedDialogs = new();
    private static readonly ConditionalWeakTable<ContentDialog, object> s_destructiveSecondaryDialogs = new();
    private static readonly ConditionalWeakTable<ContentDialog, object> s_destructivePrimaryDialogs = new();
    private static readonly ConditionalWeakTable<Button, object> s_guardedDialogButtons = new();

    /// <summary>
    /// 标记指定弹窗的 SecondaryButton 为弱化危险操作（显示在底栏最左侧，默认低饱和灰红，Hover 时显红并带微弱红色底色与描边）。
    /// </summary>
    public static void MarkSecondaryButtonDestructive(ContentDialog dlg)
    {
        if (!s_destructiveSecondaryDialogs.TryGetValue(dlg, out _))
            s_destructiveSecondaryDialogs.Add(dlg, new object());
    }

    /// <summary>
    /// 标记指定弹窗的 PrimaryButton 为危险操作（保持 DangerOutlineButtonStyle 红色描边视觉，不被焦点守卫回退为主色）。
    /// </summary>
    public static void MarkPrimaryButtonDestructive(ContentDialog dlg)
    {
        if (!s_destructivePrimaryDialogs.TryGetValue(dlg, out _))
            s_destructivePrimaryDialogs.Add(dlg, new object());

        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue("DangerOutlineButtonStyle", out object? obj) &&
            obj is Style dangerStyle)
        {
            dlg.PrimaryButtonStyle = dangerStyle;
        }

        if (dlg.IsLoaded)
            RefreshDialogButtonsTheme(dlg);
    }

    public static bool IsHighContrast()
    {
        try
        {
            return new AccessibilitySettings().HighContrast;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDarkColor(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) < 128.0;

    private static (Color Window, Color WindowText, Color Highlight, Color HighlightText, Color ButtonFace, Color ButtonText, Color GrayText, Color Hotlight) GetHighContrastPalette()
    {
        try
        {
            var ui = new UISettings();
            return (
                ui.UIElementColor(UIElementType.Window),
                ui.UIElementColor(UIElementType.WindowText),
                ui.UIElementColor(UIElementType.Highlight),
                ui.UIElementColor(UIElementType.HighlightText),
                ui.UIElementColor(UIElementType.ButtonFace),
                ui.UIElementColor(UIElementType.ButtonText),
                ui.UIElementColor(UIElementType.GrayText),
                ui.UIElementColor(UIElementType.Hotlight)
            );
        }
        catch
        {
            return (
                Color.FromArgb(255, 0, 0, 0),
                Color.FromArgb(255, 255, 255, 255),
                Color.FromArgb(255, 26, 235, 255),
                Color.FromArgb(255, 0, 0, 0),
                Color.FromArgb(255, 0, 0, 0),
                Color.FromArgb(255, 255, 255, 255),
                Color.FromArgb(255, 63, 242, 63),
                Color.FromArgb(255, 255, 255, 0)
            );
        }
    }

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

    private static void SetThemeDictionaryBrushColor(ResourceDictionary res, string dictKey, string key, Color color)
    {
        if (res.ThemeDictionaries != null &&
            res.ThemeDictionaries.TryGetValue(dictKey, out object? dictObj) &&
            dictObj is ResourceDictionary dict)
        {
            SetResourceBrushColor(dict, key, color);
        }
    }

    /// <summary>
    /// 同步根字典与 ThemeDictionaries（Default/Light）中的 AccentButton* 画刷，
    /// 防止 WinUI 3 ContentDialog 默认 DefaultButton="Primary" 触发系统浅蓝直角 AccentButtonStyle。
    /// </summary>
    private static void SyncAccentButtonThemeBrushes(ResourceDictionary res, Color accent, Color hoverAccent, Color pressAccent, Color onAccent)
    {
        var accentDisabled = Color.FromArgb(102, accent.R, accent.G, accent.B);
        var onAccentDisabled = Color.FromArgb(153, onAccent.R, onAccent.G, onAccent.B);
        var borderDisabled = Color.FromArgb(68, accent.R, accent.G, accent.B);

        void ApplyTo(Action<string, Color> setter)
        {
            setter("AccentButtonBackground", accent);
            setter("AccentButtonBackgroundPointerOver", hoverAccent);
            setter("AccentButtonBackgroundPressed", pressAccent);
            setter("AccentButtonBackgroundDisabled", accentDisabled);
            setter("AccentButtonForeground", onAccent);
            setter("AccentButtonForegroundPointerOver", onAccent);
            setter("AccentButtonForegroundPressed", onAccent);
            setter("AccentButtonForegroundDisabled", onAccentDisabled);
            setter("AccentButtonBorderBrush", accent);
            setter("AccentButtonBorderBrushPointerOver", hoverAccent);
            setter("AccentButtonBorderBrushPressed", pressAccent);
            setter("AccentButtonBorderBrushDisabled", borderDisabled);
        }

        ApplyTo((k, c) => SetResourceBrushColor(res, k, c));
        ApplyTo((k, c) => SetThemeDictionaryBrushColor(res, "Default", k, c));
        ApplyTo((k, c) => SetThemeDictionaryBrushColor(res, "Light", k, c));
    }

    private static void SyncTextControlThemeBrushes(ResourceDictionary res, bool dark, Color accent, bool highContrast = false, Color? hcWindow = null, Color? hcWindowText = null)
    {
        var borderCol = highContrast
            ? (hcWindowText ?? Color.FromArgb(255, 255, 255, 255))
            : (dark ? Color.FromArgb(255, 52, 60, 55) : Color.FromArgb(255, 208, 216, 226));
        var hoverBorderCol = highContrast
            ? accent
            : (dark ? Color.FromArgb(255, 72, 83, 76) : Color.FromArgb(255, 184, 198, 214));
        var bgCol = highContrast
            ? (hcWindow ?? Color.FromArgb(255, 0, 0, 0))
            : (dark ? Color.FromArgb(255, 23, 28, 25) : Color.FromArgb(255, 255, 255, 255));
        var bgHoverCol = highContrast
            ? (hcWindow ?? Color.FromArgb(255, 0, 0, 0))
            : (dark ? Color.FromArgb(255, 27, 32, 29) : Color.FromArgb(255, 249, 250, 252));

        void ApplyTo(Action<string, Color> setter)
        {
            setter("TextControlBorderBrush", borderCol);
            setter("TextControlBorderBrushPointerOver", hoverBorderCol);
            setter("TextControlBorderBrushFocused", accent);
            setter("TextControlElevationBorderBrush", borderCol);
            setter("TextControlElevationBorderFocusedBrush", accent);
            setter("TextControlBackground", bgCol);
            setter("TextControlBackgroundPointerOver", bgHoverCol);
            setter("TextControlBackgroundFocused", bgHoverCol);
        }

        ApplyTo((k, c) => SetResourceBrushColor(res, k, c));
        ApplyTo((k, c) => SetThemeDictionaryBrushColor(res, "Default", k, c));
        ApplyTo((k, c) => SetThemeDictionaryBrushColor(res, "Light", k, c));
    }

    public static void ApplyApplicationTheme(PersonalizationSettings p)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;

        if (IsHighContrast())
        {
            var (hcWindow, hcWindowText, hcHighlight, hcHighlightText, hcButtonFace, hcButtonText, hcGrayText, hcHotlight) = GetHighContrastPalette();
            bool hcDark = IsDarkColor(hcWindow);

            SetResourceBrushColor(res, "CanvasTintBrush", hcWindow);
            SetResourceBrushColor(res, "CardSurfaceBrush", hcWindow);
            SetResourceBrushColor(res, "GlassCardBrush", hcWindow);
            SetResourceBrushColor(res, "WorkspaceCardBrush", hcWindow);
            SetResourceBrushColor(res, "ElevatedCardSurfaceBrush", hcWindow);
            SetResourceBrushColor(res, "ElevatedCardHoverBrush", hcButtonFace);
            SetResourceBrushColor(res, "SubtleSurfaceBrush", hcButtonFace);
            SetResourceBrushColor(res, "HoverSurfaceBrush", hcButtonFace);
            SetResourceBrushColor(res, "HeroCanvasBgBrush", hcWindow);
            SetResourceBrushColor(res, "PanelBorderBrush", hcWindowText);
            SetResourceBrushColor(res, "ContainerSubtleBorderBrush", hcWindowText);
            SetResourceBrushColor(res, "RowHoverBorderBrush", hcHighlight);
            SetResourceBrushColor(res, "HairlineBorderBrush", hcButtonText);
            SetResourceBrushColor(res, "SoftDividerBrush", hcWindowText);
            SetResourceBrushColor(res, "SubtleHoverBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "SubtlePressedBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "SubtleHoverBorderBrush", hcHighlight);
            SetResourceBrushColor(res, "GhostHoverBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "GhostPressedBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "TileHoverBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "TilePressedBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "TileHoverBorderBrush", hcHighlight);

            SetResourceBrushColor(res, "InkPrimaryBrush", hcWindowText);
            SetResourceBrushColor(res, "InkSecondaryBrush", hcWindowText);
            SetResourceBrushColor(res, "InkMutedBrush", hcGrayText);
            SetResourceBrushColor(res, "InkSubtleBrush", hcGrayText);

            SetResourceBrushColor(res, "DangerTextBrush", hcHotlight);
            SetResourceBrushColor(res, "MutedDangerTextBrush", hcWindowText);
            SetResourceBrushColor(res, "DangerBorderBrush", hcHotlight);
            SetResourceBrushColor(res, "DangerSurfaceBrush", hcButtonFace);
            SetResourceBrushColor(res, "DangerHoverBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "DangerPressedBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "DangerHoverBorderBrush", hcHighlight);
            SetResourceBrushColor(res, "DangerTitleBrush", hcWindowText);
            SetResourceBrushColor(res, "DangerBodyBrush", hcWindowText);

            SetResourceBrushColor(res, "SectionBadgeBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "ExitButtonBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "ExitHoverBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "ExitPressedBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "ExitButtonBorderBrush", hcButtonText);
            SetResourceBrushColor(res, "ExitButtonHoverBorderBrush", hcHighlight);
            SetResourceBrushColor(res, "ExitButtonForegroundBrush", hcButtonText);
            SetResourceBrushColor(res, "ExitButtonHoverForegroundBrush", hcHighlight);

            if (res.TryGetValue("ModalGlassBrush", out object? hcModalObj) && hcModalObj is AcrylicBrush hcModalBrush)
            {
                hcModalBrush.TintColor = hcWindow;
                hcModalBrush.TintOpacity = 1.0;
                hcModalBrush.FallbackColor = hcWindow;
            }

            SetResourceBrushColor(res, "SecondaryTraySurfaceBrush", hcWindow);
            SetResourceBrushColor(res, "SecondaryTrayOuterBorderBrush", hcWindowText);
            SetResourceBrushColor(res, "SecondaryTrayInnerHighlightBrush", Color.FromArgb(0, 0, 0, 0));
            SetResourceBrushColor(res, "SecondaryTrayTextPrimaryBrush", hcWindowText);
            SetResourceBrushColor(res, "SecondaryTrayTextSecondaryBrush", hcWindowText);
            SetResourceBrushColor(res, "SecondaryTrayTextHoverBrush", hcHighlightText);
            SetResourceBrushColor(res, "SecondaryTrayHintBrush", hcGrayText);
            SetResourceBrushColor(res, "SecondaryTrayBadgeBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "SecondaryTrayBadgeTextBrush", hcButtonText);
            SetResourceBrushColor(res, "SecondaryTraySlotIdleBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "SecondaryTraySlotHoverBgBrush", hcHighlight);
            SetResourceBrushColor(res, "SecondaryTraySlotHoverBorderBrush", hcHighlightText);
            SetResourceBrushColor(res, "SecondaryTraySlotPressedBgBrush", hcHighlight);
            SetResourceBrushColor(res, "SecondaryTrayFooterBgBrush", hcWindow);
            SetResourceBrushColor(res, "SecondaryTrayFooterBorderBrush", hcWindowText);
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveBgBrush", hcHighlight);
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveHoverBgBrush", hcHotlight);
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveBorderBrush", hcHighlightText);
            SetResourceBrushColor(res, "SecondaryTrayReleaseActiveFgBrush", hcHighlightText);

            SetResourceBrushColor(res, "AccentBrush", hcHighlight);
            SetResourceBrushColor(res, "OnAccentBrush", hcHighlightText);
            SetResourceBrushColor(res, "AccentHoverBrush", hcHotlight);
            SetResourceBrushColor(res, "AccentPressedBrush", hcHighlight);
            SetResourceBrushColor(res, "TonalBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "TonalHoverBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "TonalPressedBgBrush", hcButtonFace);
            SetResourceBrushColor(res, "TonalForegroundBrush", hcButtonText);
            SetResourceBrushColor(res, "ToggleSwitchFillOn", hcHighlight);
            SetResourceBrushColor(res, "ToggleSwitchFillOnPointerOver", hcHotlight);
            SetResourceBrushColor(res, "ToggleSwitchFillOnPressed", hcHighlight);
            SetResourceBrushColor(res, "ToggleSwitchStrokeOn", hcHighlightText);
            SetResourceBrushColor(res, "ToggleSwitchStrokeOnPointerOver", hcHighlightText);
            SetResourceBrushColor(res, "ToggleSwitchStrokeOnPressed", hcHighlightText);

            SyncAccentButtonThemeBrushes(res, hcHighlight, hcHotlight, hcHighlight, hcHighlightText);
            SyncTextControlThemeBrushes(res, hcDark, hcHighlight, highContrast: true, hcWindow: hcWindow, hcWindowText: hcWindowText);
            return;
        }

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
            // 三级明度分层：主画布 (14,17,15) -> 左右大面板 (23,27,25) -> 内部提升卡片 (33,39,36)，非交互描边 <= rgba(255,255,255,0.055)
            SetResourceBrushColor(res, "CanvasTintBrush", Color.FromArgb(canvasAlpha, 14, 17, 15));
            SetResourceBrushColor(res, "CardSurfaceBrush", Color.FromArgb(255, 25, 30, 27));
            SetResourceBrushColor(res, "GlassCardBrush", Color.FromArgb(glassCardAlpha, 23, 27, 25));
            SetResourceBrushColor(res, "WorkspaceCardBrush", Color.FromArgb(workspaceCardAlpha, 23, 27, 25));
            SetResourceBrushColor(res, "ElevatedCardSurfaceBrush", Color.FromArgb(255, 33, 39, 36));
            SetResourceBrushColor(res, "ElevatedCardHoverBrush", Color.FromArgb(255, 41, 49, 45));
            SetResourceBrushColor(res, "SubtleSurfaceBrush", Color.FromArgb(255, 35, 41, 37));
            SetResourceBrushColor(res, "HoverSurfaceBrush", Color.FromArgb(255, 40, 48, 43));
            SetResourceBrushColor(res, "HeroCanvasBgBrush", Color.FromArgb(255, 21, 26, 23));
            SetResourceBrushColor(res, "PanelBorderBrush", Color.FromArgb(255, 61, 71, 66));
            SetResourceBrushColor(res, "ContainerSubtleBorderBrush", Color.FromArgb(14, 255, 255, 255));
            SetResourceBrushColor(res, "RowHoverBorderBrush", Color.FromArgb(46, 255, 255, 255));
            SetResourceBrushColor(res, "HairlineBorderBrush", Color.FromArgb(255, 52, 60, 55));
            SetResourceBrushColor(res, "SoftDividerBrush", Color.FromArgb(255, 41, 48, 44));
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

            SetResourceBrushColor(res, "DangerTextBrush", Color.FromArgb(255, 248, 113, 113));
            SetResourceBrushColor(res, "MutedDangerTextBrush", Color.FromArgb(255, 194, 134, 138));
            SetResourceBrushColor(res, "DangerBorderBrush", Color.FromArgb(255, 127, 29, 29));
            SetResourceBrushColor(res, "DangerSurfaceBrush", Color.FromArgb(255, 69, 10, 10));
            SetResourceBrushColor(res, "DangerHoverBgBrush", Color.FromArgb(255, 84, 20, 20));
            SetResourceBrushColor(res, "DangerPressedBgBrush", Color.FromArgb(255, 102, 24, 24));
            SetResourceBrushColor(res, "DangerHoverBorderBrush", Color.FromArgb(255, 185, 28, 28));
            SetResourceBrushColor(res, "DangerTitleBrush", Color.FromArgb(255, 252, 165, 165));
            SetResourceBrushColor(res, "DangerBodyBrush", Color.FromArgb(255, 254, 202, 202));

            SetResourceBrushColor(res, "SectionBadgeBgBrush", Color.FromArgb(44, ar, ag, ab));
            SetResourceBrushColor(res, "ExitButtonBgBrush", Color.FromArgb(255, 41, 33, 35));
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

            SetResourceBrushColor(res, "SecondaryTraySurfaceBrush", Color.FromArgb(secondarySurfaceAlpha, 14, 17, 15));
            SetResourceBrushColor(res, "SecondaryTrayOuterBorderBrush", Color.FromArgb((byte)(isWin11 ? 0x1C : 0x24), 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayInnerHighlightBrush", Color.FromArgb((byte)(isWin11 ? 0x14 : 0), 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayTextPrimaryBrush", Color.FromArgb(255, 241, 245, 243));
            SetResourceBrushColor(res, "SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 181, 192, 186));
            SetResourceBrushColor(res, "SecondaryTrayTextHoverBrush", Color.FromArgb(255, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayHintBrush", Color.FromArgb(255, 124, 135, 129));
            SetResourceBrushColor(res, "SecondaryTrayBadgeBgBrush", Color.FromArgb(0x14, 255, 255, 255));
            SetResourceBrushColor(res, "SecondaryTrayBadgeTextBrush", Color.FromArgb(255, 183, 194, 188));
            SetResourceBrushColor(res, "SecondaryTraySlotIdleBgBrush", Color.FromArgb(0x0D, 255, 255, 255));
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
            // 三级明度分层：主画布 (228,233,240) -> 左右大面板 (244,247,251) -> 内部纯白卡片 (255,255,255)
            SetResourceBrushColor(res, "CanvasTintBrush", Color.FromArgb(canvasAlpha, 228, 233, 240));
            SetResourceBrushColor(res, "CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
            SetResourceBrushColor(res, "GlassCardBrush", Color.FromArgb(glassCardAlpha, 244, 247, 251));
            SetResourceBrushColor(res, "WorkspaceCardBrush", Color.FromArgb(workspaceCardAlpha, 244, 247, 251));
            SetResourceBrushColor(res, "ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));
            SetResourceBrushColor(res, "ElevatedCardHoverBrush", Color.FromArgb(255, 248, 250, 253));
            SetResourceBrushColor(res, "SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
            SetResourceBrushColor(res, "HoverSurfaceBrush", Color.FromArgb(255, 240, 243, 247));
            SetResourceBrushColor(res, "HeroCanvasBgBrush", Color.FromArgb(255, 232, 237, 243));
            SetResourceBrushColor(res, "PanelBorderBrush", Color.FromArgb(255, 201, 211, 223));
            SetResourceBrushColor(res, "ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
            SetResourceBrushColor(res, "RowHoverBorderBrush", Color.FromArgb(52, 15, 23, 42));
            SetResourceBrushColor(res, "HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
            SetResourceBrushColor(res, "SoftDividerBrush", Color.FromArgb(255, 223, 229, 238));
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

            SetResourceBrushColor(res, "DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
            SetResourceBrushColor(res, "MutedDangerTextBrush", Color.FromArgb(255, 158, 92, 98));
            SetResourceBrushColor(res, "DangerBorderBrush", Color.FromArgb(255, 248, 180, 180));
            SetResourceBrushColor(res, "DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
            SetResourceBrushColor(res, "DangerHoverBgBrush", Color.FromArgb(255, 254, 226, 226));
            SetResourceBrushColor(res, "DangerPressedBgBrush", Color.FromArgb(255, 254, 202, 202));
            SetResourceBrushColor(res, "DangerHoverBorderBrush", Color.FromArgb(255, 248, 113, 113));
            SetResourceBrushColor(res, "DangerTitleBrush", Color.FromArgb(255, 185, 28, 28));
            SetResourceBrushColor(res, "DangerBodyBrush", Color.FromArgb(255, 127, 29, 29));

            SetResourceBrushColor(res, "SectionBadgeBgBrush", Color.FromArgb(28, ar, ag, ab));
            SetResourceBrushColor(res, "ExitButtonBgBrush", Color.FromArgb(255, 242, 236, 238));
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

            SetResourceBrushColor(res, "SecondaryTraySurfaceBrush", Color.FromArgb(secondarySurfaceAlpha, 228, 233, 240));
            SetResourceBrushColor(res, "SecondaryTrayOuterBorderBrush", Color.FromArgb((byte)(isWin11 ? 0x1A : 0x29), 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayInnerHighlightBrush", isWin11 ? Color.FromArgb(0x66, 255, 255, 255) : Color.FromArgb(0, 0, 0, 0));
            SetResourceBrushColor(res, "SecondaryTrayTextPrimaryBrush", Color.FromArgb(255, 22, 29, 36));
            SetResourceBrushColor(res, "SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 71, 85, 105));
            SetResourceBrushColor(res, "SecondaryTrayTextHoverBrush", Color.FromArgb(255, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayHintBrush", Color.FromArgb(255, 100, 116, 139));
            SetResourceBrushColor(res, "SecondaryTrayBadgeBgBrush", Color.FromArgb(0x14, 15, 23, 42));
            SetResourceBrushColor(res, "SecondaryTrayBadgeTextBrush", Color.FromArgb(255, 71, 85, 105));
            SetResourceBrushColor(res, "SecondaryTraySlotIdleBgBrush", Color.FromArgb(0x0B, 15, 23, 42));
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

        // 同步 WinUI 3 内置 AccentButton* 与 TextControl* 主题键（根字典 + Default/Light ThemeDictionaries）
        SyncAccentButtonThemeBrushes(res, accent, hoverAccent, pressAccent, onAccent);
        SyncTextControlThemeBrushes(res, dark, accent);
    }

    public static void ApplyToWindow(
        Window window,
        IntPtr hwnd,
        AppWindow? appWindow,
        PersonalizationSettings p,
        bool customizeTitleBar = true)
    {
        bool highContrast = IsHighContrast();
        Color hcWindow = default;
        Color hcWindowText = default;
        Color hcHighlight = default;
        Color hcHighlightText = default;
        Color hcButtonFace = default;
        Color hcGrayText = default;
        if (highContrast)
        {
            (hcWindow, hcWindowText, hcHighlight, hcHighlightText, hcButtonFace, _, hcGrayText, _) = GetHighContrastPalette();
        }

        bool dark = highContrast ? IsDarkColor(hcWindow) : ResolveIsDark(p);
        if (window.Content is FrameworkElement root)
        {
            root.RequestedTheme = highContrast ? ElementTheme.Default : (dark ? ElementTheme.Dark : ElementTheme.Light);
        }

        NativeMethods.SetWindowImmersiveDarkMode(hwnd, dark);

        try
        {
            if (highContrast || p.BackdropMode == AppBackdropMode.Solid)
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
            if (highContrast)
            {
                tb.ButtonForegroundColor = hcWindowText;
                tb.ButtonInactiveForegroundColor = hcGrayText;
                tb.ButtonHoverBackgroundColor = hcHighlight;
                tb.ButtonHoverForegroundColor = hcHighlightText;
                tb.ButtonPressedBackgroundColor = hcButtonFace;
                tb.ButtonPressedForegroundColor = hcWindowText;
            }
            else if (dark)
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
        element.RequestedTheme = IsHighContrast()
            ? ElementTheme.Default
            : (ResolveIsDark(p) ? ElementTheme.Dark : ElementTheme.Light);
        if (element is ContentDialog dlg)
        {
            // 在 Opened 之前先注入资源覆写与默认样式，消除首次打开瞬间的浅蓝直角闪烁
            InjectDialogAccentOverrides(dlg);
            if (Application.Current?.Resources is { } res)
            {
                string priKey = s_destructivePrimaryDialogs.TryGetValue(dlg, out _)
                    ? "DangerOutlineButtonStyle"
                    : "PrimaryInkButtonStyle";
                if (dlg.PrimaryButtonStyle == null && res.TryGetValue(priKey, out object? priObj) && priObj is Style priStyle)
                    dlg.PrimaryButtonStyle = priStyle;
                if (res.TryGetValue("SecondarySoftButtonStyle", out object? softObj) && softObj is Style softStyle)
                {
                    dlg.SecondaryButtonStyle = softStyle;
                    if (dlg.CloseButtonStyle == null)
                        dlg.CloseButtonStyle = softStyle;
                }
            }

            if (!s_fixedDialogs.TryGetValue(dlg, out _))
            {
                s_fixedDialogs.Add(dlg, new object());
                dlg.Loaded += OnContentDialogLoaded;
                dlg.Opened += OnContentDialogOpened;
                dlg.RegisterPropertyChangedCallback(ContentDialog.PrimaryButtonTextProperty, OnDialogButtonTextChanged);
                dlg.RegisterPropertyChangedCallback(ContentDialog.SecondaryButtonTextProperty, OnDialogButtonTextChanged);
                dlg.RegisterPropertyChangedCallback(ContentDialog.CloseButtonTextProperty, OnDialogButtonTextChanged);
            }
        }
    }

    private static void OnDialogButtonTextChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (sender is ContentDialog dlg && dlg.IsLoaded)
            RefreshDialogButtonsTheme(dlg);
    }

    private static void InjectDialogAccentOverrides(ContentDialog dlg)
    {
        var accent = GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
        var onAccent = GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255));
        var hoverBg = GetBrush("AccentHoverBrush", Color.FromArgb(255, 39, 39, 42));
        var pressBg = GetBrush("AccentPressedBrush", Color.FromArgb(255, 63, 63, 70));
        var accentDisabled = new SolidColorBrush(Color.FromArgb(102, accent.Color.R, accent.Color.G, accent.Color.B));
        var onAccentDisabled = new SolidColorBrush(Color.FromArgb(153, onAccent.Color.R, onAccent.Color.G, onAccent.Color.B));
        var borderDisabled = new SolidColorBrush(Color.FromArgb(68, accent.Color.R, accent.Color.G, accent.Color.B));

        var r = dlg.Resources;
        r["ContentDialogButtonCornerRadius"] = new CornerRadius(8);
        r["AccentButtonBackground"] = accent;
        r["AccentButtonBackgroundPointerOver"] = hoverBg;
        r["AccentButtonBackgroundPressed"] = pressBg;
        r["AccentButtonBackgroundDisabled"] = accentDisabled;
        r["AccentButtonForeground"] = onAccent;
        r["AccentButtonForegroundPointerOver"] = onAccent;
        r["AccentButtonForegroundPressed"] = onAccent;
        r["AccentButtonForegroundDisabled"] = onAccentDisabled;
        r["AccentButtonBorderBrush"] = accent;
        r["AccentButtonBorderBrushPointerOver"] = hoverBg;
        r["AccentButtonBorderBrushPressed"] = pressBg;
        r["AccentButtonBorderBrushDisabled"] = borderDisabled;

        var hairline = GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var hoverBorder = GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));
        var inputBg = GetBrush("HeroCanvasBgBrush", Color.FromArgb(255, 232, 237, 243));
        var inputHoverBg = GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
        r["TextControlBorderBrush"] = hairline;
        r["TextControlBorderBrushPointerOver"] = hoverBorder;
        r["TextControlBorderBrushFocused"] = accent;
        r["TextControlElevationBorderBrush"] = hairline;
        r["TextControlElevationBorderFocusedBrush"] = accent;
        r["TextControlBackground"] = inputBg;
        r["TextControlBackgroundPointerOver"] = inputHoverBg;
        r["TextControlBackgroundFocused"] = inputHoverBg;
        r["TextControlBorderThemeThickness"] = new Thickness(1);
        r["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
    }

    private static void OnContentDialogLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ContentDialog dlg)
            RefreshDialogButtonsTheme(dlg);
    }

    private static void OnContentDialogOpened(ContentDialog dlg, ContentDialogOpenedEventArgs args)
    {
        RefreshDialogButtonsTheme(dlg);
    }

    public static void RefreshDialogButtonsTheme(ContentDialog dlg)
    {
        // 统一弹窗底部按钮视觉规范与比例：
        // PrimaryButton（主操作：强调色填充 + AppFontMedium，主视觉宽度）
        // SecondaryButton（重置默认等次操作：柔和底色描边 SecondarySoftButtonStyle）
        // CloseButton（取消等次操作：柔和底色描边 SecondarySoftButtonStyle）
        try
        {
            InjectDialogAccentOverrides(dlg);
            var regularFont = GetFontFamily("AppFontRegular");
            var mediumFont = GetFontFamily("AppFontMedium");

            var primaryBtn = FindDescendant<Button>(dlg, "PrimaryButton");
            var secondaryBtn = FindDescendant<Button>(dlg, "SecondaryButton");
            var closeBtn = FindDescendant<Button>(dlg, "CloseButton");

            if (primaryBtn != null)
            {
                bool isPrimaryDestructive = s_destructivePrimaryDialogs.TryGetValue(dlg, out _);
                SyncPrimaryDialogButtonMetrics(primaryBtn, mediumFont, isPrimaryDestructive);
                AttachPrimaryButtonGuard(dlg, primaryBtn);
            }
            if (secondaryBtn != null)
            {
                bool isDestructive = s_destructiveSecondaryDialogs.TryGetValue(dlg, out _);
                SyncGhostSecondaryDialogButtonMetrics(secondaryBtn, regularFont, isDestructive);
            }
            if (closeBtn != null)
            {
                SyncSoftSecondaryDialogButtonMetrics(closeBtn, regularFont);
            }

            ApplyDialogCommandSpaceProportions(dlg, primaryBtn, secondaryBtn, closeBtn);
        }
        catch
        {
            // Ignore visual tree sync errors on non-standard dialogs
        }
    }

    private static void SyncPrimaryDialogButtonMetrics(Button primaryBtn, FontFamily mediumFont, bool isDestructive = false)
    {
        primaryBtn.Height = 34;
        primaryBtn.MinWidth = 104;
        primaryBtn.Width = double.NaN;
        primaryBtn.CornerRadius = new CornerRadius(8);
        primaryBtn.Padding = new Thickness(18, 0, 18, 0);
        primaryBtn.FontFamily = mediumFont;
        primaryBtn.FontSize = 13;
        primaryBtn.FontWeight = FontWeights.Normal;
        primaryBtn.BorderThickness = new Thickness(1);
        primaryBtn.HorizontalAlignment = HorizontalAlignment.Right;
        primaryBtn.VerticalAlignment = VerticalAlignment.Center;
        primaryBtn.UseSystemFocusVisuals = false;

        if (isDestructive)
        {
            var dangerBg = GetBrush("DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
            var dangerHoverBg = GetBrush("DangerHoverBgBrush", Color.FromArgb(255, 254, 226, 226));
            var dangerPressedBg = GetBrush("DangerPressedBgBrush", Color.FromArgb(255, 254, 202, 202));
            var dangerBorder = GetBrush("DangerBorderBrush", Color.FromArgb(255, 248, 180, 180));
            var dangerHoverBorder = GetBrush("DangerHoverBorderBrush", Color.FromArgb(255, 248, 113, 113));
            var dangerText = GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38));

            ApplyButtonStyleIfAvailable(primaryBtn, "DangerOutlineButtonStyle");
            primaryBtn.Background = dangerBg;
            primaryBtn.Foreground = dangerText;
            primaryBtn.BorderBrush = dangerBorder;

            primaryBtn.Resources["ButtonBackgroundPointerOver"] = dangerHoverBg;
            primaryBtn.Resources["ButtonBackgroundPressed"] = dangerPressedBg;
            primaryBtn.Resources["ButtonForegroundPointerOver"] = dangerText;
            primaryBtn.Resources["ButtonForegroundPressed"] = dangerText;
            primaryBtn.Resources["ButtonBorderBrushPointerOver"] = dangerHoverBorder;
            primaryBtn.Resources["ButtonBorderBrushPressed"] = dangerHoverBorder;
            primaryBtn.Resources["AccentButtonBackground"] = dangerBg;
            primaryBtn.Resources["AccentButtonBackgroundPointerOver"] = dangerHoverBg;
            primaryBtn.Resources["AccentButtonBackgroundPressed"] = dangerPressedBg;
            primaryBtn.Resources["AccentButtonForeground"] = dangerText;
            primaryBtn.Resources["AccentButtonForegroundPointerOver"] = dangerText;
            primaryBtn.Resources["AccentButtonForegroundPressed"] = dangerText;
            primaryBtn.Resources["AccentButtonBorderBrush"] = dangerBorder;
            primaryBtn.Resources["AccentButtonBorderBrushPointerOver"] = dangerHoverBorder;
            primaryBtn.Resources["AccentButtonBorderBrushPressed"] = dangerHoverBorder;
            return;
        }

        var accent = GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
        var onAccent = GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255));
        var hoverBg = GetBrush("AccentHoverBrush", Color.FromArgb(255, 39, 39, 42));
        var pressBg = GetBrush("AccentPressedBrush", Color.FromArgb(255, 63, 63, 70));

        ApplyButtonStyleIfAvailable(primaryBtn, "PrimaryInkButtonStyle");
        primaryBtn.Background = accent;
        primaryBtn.Foreground = onAccent;
        primaryBtn.BorderBrush = accent;

        primaryBtn.Resources["ButtonBackgroundPointerOver"] = hoverBg;
        primaryBtn.Resources["ButtonBackgroundPressed"] = pressBg;
        primaryBtn.Resources["ButtonForegroundPointerOver"] = onAccent;
        primaryBtn.Resources["ButtonForegroundPressed"] = onAccent;
        primaryBtn.Resources["ButtonBorderBrushPointerOver"] = hoverBg;
        primaryBtn.Resources["ButtonBorderBrushPressed"] = pressBg;
        primaryBtn.Resources["AccentButtonBackground"] = accent;
        primaryBtn.Resources["AccentButtonBackgroundPointerOver"] = hoverBg;
        primaryBtn.Resources["AccentButtonBackgroundPressed"] = pressBg;
        primaryBtn.Resources["AccentButtonForeground"] = onAccent;
        primaryBtn.Resources["AccentButtonForegroundPointerOver"] = onAccent;
        primaryBtn.Resources["AccentButtonForegroundPressed"] = onAccent;
        primaryBtn.Resources["AccentButtonBorderBrush"] = accent;
        primaryBtn.Resources["AccentButtonBorderBrushPointerOver"] = hoverBg;
        primaryBtn.Resources["AccentButtonBorderBrushPressed"] = pressBg;
    }

    private static void AttachPrimaryButtonGuard(ContentDialog dlg, Button primaryBtn)
    {
        if (s_guardedDialogButtons.TryGetValue(primaryBtn, out _))
            return;

        s_guardedDialogButtons.Add(primaryBtn, new object());

        void EnsureConsistent()
        {
            bool isDestructive = s_destructivePrimaryDialogs.TryGetValue(dlg, out _);
            string styleKey = isDestructive ? "DangerOutlineButtonStyle" : "PrimaryInkButtonStyle";
            if (Application.Current?.Resources != null &&
                Application.Current.Resources.TryGetValue(styleKey, out object? obj) &&
                obj is Style style &&
                !ReferenceEquals(primaryBtn.Style, style))
            {
                SyncPrimaryDialogButtonMetrics(primaryBtn, GetFontFamily("AppFontMedium"), isDestructive);
            }
            else if (primaryBtn.CornerRadius.TopLeft < 7)
            {
                primaryBtn.CornerRadius = new CornerRadius(8);
            }
        }

        primaryBtn.GotFocus += (_, _) => EnsureConsistent();
        primaryBtn.LostFocus += (_, _) => EnsureConsistent();
    }

    private static void SyncSoftSecondaryDialogButtonMetrics(Button btn, FontFamily regularFont)
    {
        var subtleBg = GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var subtleHover = GetBrush("SubtleHoverBgBrush", Color.FromArgb(255, 223, 230, 239));
        var subtlePressed = GetBrush("SubtlePressedBgBrush", Color.FromArgb(255, 210, 220, 232));
        var hairline = GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var hoverBorder = GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));
        var inkPrimary = GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));

        ApplyButtonStyleIfAvailable(btn, "SecondarySoftButtonStyle");
        btn.Height = 34;
        btn.MinWidth = 80;
        btn.Width = double.NaN;
        btn.CornerRadius = new CornerRadius(8);
        btn.Padding = new Thickness(16, 0, 16, 0);
        btn.FontFamily = regularFont;
        btn.FontSize = 13;
        btn.FontWeight = FontWeights.Normal;
        btn.HorizontalAlignment = HorizontalAlignment.Right;
        btn.VerticalAlignment = VerticalAlignment.Center;
        btn.UseSystemFocusVisuals = false;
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

    private static void SyncGhostSecondaryDialogButtonMetrics(Button btn, FontFamily regularFont, bool isDestructive)
    {
        var transparent = new SolidColorBrush(Colors.Transparent);
        btn.Height = 34;
        btn.MinWidth = 0;
        btn.Width = double.NaN;
        btn.CornerRadius = new CornerRadius(8);
        btn.Padding = new Thickness(12, 0, 12, 0);
        btn.FontFamily = regularFont;
        btn.FontSize = 12.5;
        btn.FontWeight = FontWeights.Normal;
        btn.HorizontalAlignment = HorizontalAlignment.Left;
        btn.VerticalAlignment = VerticalAlignment.Center;
        btn.UseSystemFocusVisuals = false;

        if (isDestructive)
        {
            var mutedDanger = GetBrush("MutedDangerTextBrush", Color.FromArgb(255, 158, 92, 98));
            var dangerText = GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
            var dangerBg = GetBrush("DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
            var dangerHoverBg = GetBrush("DangerHoverBgBrush", Color.FromArgb(255, 254, 226, 226));
            var dangerBorder = GetBrush("DangerBorderBrush", Color.FromArgb(255, 248, 180, 180));
            var dangerHoverBorder = GetBrush("DangerHoverBorderBrush", Color.FromArgb(255, 248, 113, 113));

            ApplyButtonStyleIfAvailable(btn, "MutedDangerGhostButtonStyle");
            btn.Background = transparent;
            btn.BorderBrush = transparent;
            btn.BorderThickness = new Thickness(1);
            btn.Foreground = mutedDanger;

            btn.Resources["ButtonBackgroundPointerOver"] = dangerBg;
            btn.Resources["ButtonBackgroundPressed"] = dangerHoverBg;
            btn.Resources["ButtonForegroundPointerOver"] = dangerText;
            btn.Resources["ButtonForegroundPressed"] = dangerText;
            btn.Resources["ButtonBorderBrushPointerOver"] = dangerBorder;
            btn.Resources["ButtonBorderBrushPressed"] = dangerHoverBorder;
        }
        else
        {
            var inkMuted = GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
            var inkPrimary = GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
            var ghostHover = GetBrush("GhostHoverBgBrush", Color.FromArgb(20, 9, 9, 11));
            var ghostPressed = GetBrush("GhostPressedBgBrush", Color.FromArgb(36, 9, 9, 11));

            ApplyButtonStyleIfAvailable(btn, "SubtleGhostButtonStyle");
            btn.Background = transparent;
            btn.BorderBrush = transparent;
            btn.BorderThickness = new Thickness(0);
            btn.Foreground = inkMuted;

            btn.Resources["ButtonBackgroundPointerOver"] = ghostHover;
            btn.Resources["ButtonBackgroundPressed"] = ghostPressed;
            btn.Resources["ButtonForegroundPointerOver"] = inkPrimary;
            btn.Resources["ButtonForegroundPressed"] = inkPrimary;
            btn.Resources["ButtonBorderBrushPointerOver"] = transparent;
            btn.Resources["ButtonBorderBrushPressed"] = transparent;
        }
    }

    /// <summary>
    /// 统一为 4 列 WinUI 3 标准底部操作栏：
    /// Col 0 (*): SecondaryButton（左对齐 Ghost 样式，按需显示）；
    /// Col 1 (Auto): PrimaryButton（右对齐紧凑宽，MinWidth=104）；
    /// Col 2 (0/8px): PrimaryCloseSpacer（仅 Primary 与 Close 同时存在时为 8px）；
    /// Col 3 (Auto): CloseButton（右对齐紧凑宽，MinWidth=80/96）。
    /// 不修改按钮 Visibility，也不与 ButtonsVisibilityStates 冲突。
    /// </summary>
    private static void ApplyDialogCommandSpaceProportions(
        ContentDialog dlg,
        Button? primaryBtn,
        Button? secondaryBtn,
        Button? closeBtn)
    {
        if (FindDescendant<Grid>(dlg, "CommandSpace") is not { } commandSpace)
            return;

        commandSpace.ColumnSpacing = 0;

        bool hasPrimary = primaryBtn != null && !string.IsNullOrEmpty(dlg.PrimaryButtonText);
        bool hasClose = closeBtn != null && !string.IsNullOrEmpty(dlg.CloseButtonText);

        while (commandSpace.ColumnDefinitions.Count < 4)
        {
            commandSpace.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        // 与 App.xaml 4 列模板保持一致，仅同步间距列宽，不强行覆盖 Col 1 / Col 3 为 0
        commandSpace.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        commandSpace.ColumnDefinitions[1].Width = GridLength.Auto;
        commandSpace.ColumnDefinitions[2].Width = (hasPrimary && hasClose) ? new GridLength(8) : new GridLength(0);
        commandSpace.ColumnDefinitions[3].Width = GridLength.Auto;

        if (secondaryBtn != null)
        {
            Grid.SetColumn(secondaryBtn, 0);
            secondaryBtn.HorizontalAlignment = HorizontalAlignment.Left;
            secondaryBtn.MinWidth = 0;
            secondaryBtn.Width = double.NaN;
            secondaryBtn.Margin = new Thickness(0, 0, 12, 0);
        }

        if (primaryBtn != null)
        {
            Grid.SetColumn(primaryBtn, 1);
            primaryBtn.HorizontalAlignment = HorizontalAlignment.Right;
            primaryBtn.MinWidth = 104;
            primaryBtn.Width = double.NaN;
            primaryBtn.Margin = new Thickness(0);
        }

        if (closeBtn != null)
        {
            Grid.SetColumn(closeBtn, 3);
            closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
            closeBtn.MinWidth = hasPrimary ? 80 : 96;
            closeBtn.Width = double.NaN;
            closeBtn.Margin = new Thickness(0);
        }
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
