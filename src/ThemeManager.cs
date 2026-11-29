using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI;

namespace SteamEdgeHide;

/// <summary>
/// 全局主题、强调色与面板材质管理器（支持 Windows 10 19045+ 与 Windows 11）。
/// </summary>
public static class ThemeManager
{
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

        byte canvasAlpha = p.BackdropMode switch
        {
            AppBackdropMode.Solid => 255,
            AppBackdropMode.Mica when IsMicaSupported => (byte)Math.Clamp((int)Math.Round(p.PanelOpacityPercent * 1.9), 90, 225),
            _ => (byte)Math.Clamp((int)Math.Round(p.PanelOpacityPercent * 2.48), 130, 255)
        };

        if (dark)
        {
            SetResourceBrushColor(res, "CanvasTintBrush", Color.FromArgb(canvasAlpha, 20, 20, 24));
            SetResourceBrushColor(res, "CardSurfaceBrush", Color.FromArgb(255, 29, 29, 34));
            SetResourceBrushColor(res, "GlassCardBrush", Color.FromArgb(228, 28, 28, 33));
            SetResourceBrushColor(res, "SubtleSurfaceBrush", Color.FromArgb(255, 42, 42, 49));
            SetResourceBrushColor(res, "HoverSurfaceBrush", Color.FromArgb(255, 50, 50, 58));
            SetResourceBrushColor(res, "HairlineBorderBrush", Color.FromArgb(255, 63, 63, 70));
            SetResourceBrushColor(res, "SoftDividerBrush", Color.FromArgb(255, 46, 46, 54));

            SetResourceBrushColor(res, "InkPrimaryBrush", Color.FromArgb(255, 244, 244, 245));
            SetResourceBrushColor(res, "InkSecondaryBrush", Color.FromArgb(255, 212, 212, 216));
            SetResourceBrushColor(res, "InkMutedBrush", Color.FromArgb(255, 161, 161, 170));
            SetResourceBrushColor(res, "InkSubtleBrush", Color.FromArgb(255, 113, 113, 122));
            SetResourceBrushColor(res, "OnInkPrimaryBrush", onAccent);

            SetResourceBrushColor(res, "DangerTextBrush", Color.FromArgb(255, 248, 113, 113));
            SetResourceBrushColor(res, "DangerBorderBrush", Color.FromArgb(255, 127, 29, 29));
            SetResourceBrushColor(res, "DangerSurfaceBrush", Color.FromArgb(255, 69, 10, 10));
            SetResourceBrushColor(res, "DangerTitleBrush", Color.FromArgb(255, 252, 165, 165));
            SetResourceBrushColor(res, "DangerBodyBrush", Color.FromArgb(255, 254, 202, 202));

            if (res.TryGetValue("ModalGlassBrush", out object? modalObj) && modalObj is AcrylicBrush modalBrush)
            {
                modalBrush.TintColor = Color.FromArgb(255, 28, 28, 33);
                modalBrush.TintOpacity = p.BackdropMode == AppBackdropMode.Solid ? 1.0 : Math.Clamp(p.PanelOpacityPercent / 100.0, 0.72, 0.98);
                modalBrush.FallbackColor = Color.FromArgb(255, 28, 28, 33);
            }
        }
        else
        {
            SetResourceBrushColor(res, "CanvasTintBrush", Color.FromArgb(canvasAlpha, 250, 250, 252));
            SetResourceBrushColor(res, "CardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));
            SetResourceBrushColor(res, "GlassCardBrush", Color.FromArgb(217, 255, 255, 255));
            SetResourceBrushColor(res, "SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
            SetResourceBrushColor(res, "HoverSurfaceBrush", Color.FromArgb(255, 250, 250, 250));
            SetResourceBrushColor(res, "HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231));
            SetResourceBrushColor(res, "SoftDividerBrush", Color.FromArgb(255, 241, 242, 244));

            SetResourceBrushColor(res, "InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
            SetResourceBrushColor(res, "InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
            SetResourceBrushColor(res, "InkMutedBrush", Color.FromArgb(255, 113, 113, 122));
            SetResourceBrushColor(res, "InkSubtleBrush", Color.FromArgb(255, 161, 161, 170));
            SetResourceBrushColor(res, "OnInkPrimaryBrush", onAccent);

            SetResourceBrushColor(res, "DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
            SetResourceBrushColor(res, "DangerBorderBrush", Color.FromArgb(255, 254, 202, 202));
            SetResourceBrushColor(res, "DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
            SetResourceBrushColor(res, "DangerTitleBrush", Color.FromArgb(255, 185, 28, 28));
            SetResourceBrushColor(res, "DangerBodyBrush", Color.FromArgb(255, 127, 29, 29));

            if (res.TryGetValue("ModalGlassBrush", out object? modalObj) && modalObj is AcrylicBrush modalBrush)
            {
                modalBrush.TintColor = Color.FromArgb(255, 255, 255, 255);
                modalBrush.TintOpacity = p.BackdropMode == AppBackdropMode.Solid ? 1.0 : Math.Clamp(p.PanelOpacityPercent / 100.0, 0.72, 0.98);
                modalBrush.FallbackColor = Color.FromArgb(255, 255, 255, 255);
            }
        }

        // Accent & Primary Action Tokens
        Color hoverAccent = dark ? ShiftColor(accent, 1.12) : ShiftColor(accent, 0.88);
        Color pressAccent = dark ? ShiftColor(accent, 0.90) : ShiftColor(accent, 0.76);

        SetResourceBrushColor(res, "AccentBrush", accent);
        SetResourceBrushColor(res, "OnAccentBrush", onAccent);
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
                if (window.SystemBackdrop is not MicaBackdrop)
                    window.SystemBackdrop = new MicaBackdrop();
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
    }
}
