using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

public sealed partial class HotkeyDialog : ContentDialog
{
    private readonly AppConfig _config;
    private readonly HotkeyManager _hotkeyManager;
    private readonly Dictionary<TextBox, string> _values = [];
    private bool _slotEnabled;
    private string _slotModifiers;

    public HotkeyDialog(AppConfig config, HotkeyManager hotkeyManager)
    {
        InitializeComponent();
        SettingsUiKit.ConfigureDialog(this, targetWidth: 680, minWidth: 640, maxWidth: 720, maxHeight: 650);
        ThemeManager.ApplyToDialog(this, config.Personalization);
        _config = config;
        _hotkeyManager = hotkeyManager;

        // Suspend active global hotkeys while recording combinations
        _hotkeyManager.UnregisterAll();
        _hotkeyManager.UnregisterSlotHotkeys();

        SetBoxValue(BoxSlide, config.Hotkeys.ToggleSlide);
        SetBoxValue(BoxBind, config.Hotkeys.ToggleBindWindow);
        SetBoxValue(BoxPin, config.Hotkeys.TogglePinWindow);
        SetBoxValue(BoxPause, config.Hotkeys.TogglePause);
        SetBoxValue(BoxDeepHide, config.Hotkeys.ToggleDeepHideTray);
        SetBoxValue(BoxMainWindow, config.Hotkeys.ToggleMainWindow);
        SetBoxValue(BoxSecondaryTray, config.Hotkeys.ToggleSecondaryTray);

        _slotEnabled = config.Bookmark.EnableSlotHotkeys;
        _slotModifiers = HotkeyManager.NormalizeModifiersString(config.Bookmark.SlotHotkeyModifiers);
        RefreshSlotBoxDisplay(focused: false);
    }

    private void SetBoxValue(TextBox box, string raw)
    {
        string normalized = HotkeyManager.NormalizeString(raw);
        _values[box] = normalized;
        RefreshBoxDisplay(box, focused: false);
    }

    private void RefreshBoxDisplay(TextBox box, bool focused)
    {
        string val = _values.GetValueOrDefault(box, "");
        if (string.IsNullOrEmpty(val))
        {
            box.Text = focused ? "请按下组合键..." : "未设置 (点击录入)";
            box.Opacity = focused ? 0.9 : 0.55;
        }
        else
        {
            box.Text = val;
            box.Opacity = 1.0;
        }
    }

    private void OnCaptureGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            RefreshBoxDisplay(box, focused: true);
        }
    }

    private void OnCaptureLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            RefreshBoxDisplay(box, focused: false);
        }
    }

    private void OnCapturePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        e.Handled = true;

        uint vk = (uint)e.Key;
        uint mods = ReadCurrentModifiers();

        // Single Backspace or Delete clears hotkey
        if (mods == 0 && vk is 0x08 or 0x2E)
        {
            SetBoxValue(box, "");
            return;
        }

        if (HotkeyManager.IsModifierOnlyVk(vk))
        {
            box.Text = HotkeyManager.FormatModifierPreview(mods);
            box.Opacity = 0.85;
            return;
        }

        SetBoxValue(box, HotkeyManager.Format(mods, vk));
    }

    private void OnCapturePreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        e.Handled = true;
        RefreshBoxDisplay(box, focused: box.FocusState != FocusState.Unfocused);
    }

    private static uint ReadCurrentModifiers()
    {
        uint mods = 0;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL)) mods |= NativeMethods.MOD_CONTROL;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_MENU)) mods |= NativeMethods.MOD_ALT;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)) mods |= NativeMethods.MOD_SHIFT;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_LWIN) || NativeMethods.IsKeyDown(NativeMethods.VK_RWIN))
            mods |= NativeMethods.MOD_WIN;
        return mods;
    }

    private void RefreshSlotBoxDisplay(bool focused)
    {
        if (_slotEnabled)
        {
            BoxSlotModifiers.Text = $"{_slotModifiers} + 1~0";
            BoxSlotModifiers.Opacity = 1.0;
        }
        else
        {
            BoxSlotModifiers.Text = focused ? "请按修饰键 (如 Ctrl+Alt)..." : "未启用 (点击按修饰键录入)";
            BoxSlotModifiers.Opacity = focused ? 0.9 : 0.55;
        }
    }

    private void OnSlotModifierGotFocus(object sender, RoutedEventArgs e) =>
        RefreshSlotBoxDisplay(focused: true);

    private void OnSlotModifierLostFocus(object sender, RoutedEventArgs e) =>
        RefreshSlotBoxDisplay(focused: false);

    private void OnSlotModifierPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = true;
        uint vk = (uint)e.Key;
        uint mods = ReadCurrentModifiers();

        if (mods == 0 && vk is 0x08 or 0x2E)
        {
            _slotEnabled = false;
            RefreshSlotBoxDisplay(focused: true);
            return;
        }

        if (mods != 0)
        {
            _slotModifiers = HotkeyManager.FormatModifiers(mods);
            _slotEnabled = true;
            RefreshSlotBoxDisplay(focused: true);
        }
    }

    private void OnSlotModifierPreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = true;
        RefreshSlotBoxDisplay(focused: BoxSlotModifiers.FocusState != FocusState.Unfocused);
    }

    private void OnClearHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            if (tag == "SlotModifiers")
            {
                _slotEnabled = false;
                RefreshSlotBoxDisplay(focused: false);
                return;
            }
            TextBox? target = tag switch
            {
                "Slide" => BoxSlide,
                "Bind" => BoxBind,
                "Pin" => BoxPin,
                "Pause" => BoxPause,
                "DeepHide" => BoxDeepHide,
                "MainWindow" => BoxMainWindow,
                "SecondaryTray" => BoxSecondaryTray,
                _ => null
            };
            if (target != null)
            {
                SetBoxValue(target, "");
            }
        }
    }

    private void OnSecondaryResetClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // Keep dialog open after resetting defaults so user can review before saving
        SetBoxValue(BoxSlide, "Alt+S");
        SetBoxValue(BoxBind, "Ctrl+Alt+B");
        SetBoxValue(BoxPin, "Ctrl+Alt+T");
        SetBoxValue(BoxPause, "");
        SetBoxValue(BoxDeepHide, "Ctrl+Alt+H");
        SetBoxValue(BoxMainWindow, "Ctrl+Alt+E");
        SetBoxValue(BoxSecondaryTray, "");
        _slotModifiers = "Alt";
        _slotEnabled = false;
        RefreshSlotBoxDisplay(focused: false);
        TxtConflictError.Visibility = Visibility.Collapsed;
    }

    private void OnPrimarySaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var candidate = new HotkeySettings
        {
            ToggleTray = "",
            ToggleSlide = _values.GetValueOrDefault(BoxSlide, ""),
            ToggleBindWindow = _values.GetValueOrDefault(BoxBind, ""),
            TogglePinWindow = _values.GetValueOrDefault(BoxPin, ""),
            TogglePause = _values.GetValueOrDefault(BoxPause, ""),
            ToggleDeepHideTray = _values.GetValueOrDefault(BoxDeepHide, ""),
            ToggleMainWindow = _values.GetValueOrDefault(BoxMainWindow, ""),
            ToggleSecondaryTray = _values.GetValueOrDefault(BoxSecondaryTray, "")
        };

        var allErrors = new List<string>();
        if (!_hotkeyManager.ApplyHotkeys(candidate, out var errors))
            allErrors.AddRange(errors);

        if (!_hotkeyManager.ApplySlotHotkeys(_slotEnabled, _slotModifiers, DispatcherQueue, out var slotErrors))
            allErrors.AddRange(slotErrors);

        if (allErrors.Count > 0)
        {
            TxtConflictError.Text = "快捷键冲突：\n• " + string.Join("\n• ", allErrors);
            TxtConflictError.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

        _config.Hotkeys = candidate;
        _config.Bookmark.EnableSlotHotkeys = _slotEnabled;
        _config.Bookmark.SlotHotkeyModifiers = _slotModifiers;
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        // Re-apply active config hotkeys if user cancelled
        _hotkeyManager.ApplyHotkeys(_config.Hotkeys, out _);
        _hotkeyManager.ApplySlotHotkeys(_config.Bookmark.EnableSlotHotkeys, _config.Bookmark.SlotHotkeyModifiers, DispatcherQueue, out _);
    }
}
