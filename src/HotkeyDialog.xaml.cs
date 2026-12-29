using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

public sealed partial class HotkeyDialog : ContentDialog
{
    private readonly AppConfig _config;
    private readonly HotkeyManager _hotkeyManager;
    private readonly Dictionary<TextBox, string> _values = [];
    private readonly Dictionary<TextBox, Button> _clearButtons = [];
    private bool _slotEnabled;
    private string _slotModifiers;
    private bool _fsSlotEnabled;
    private uint _fsSlotModBits;
    private bool _syncingFsUi;

    public HotkeyDialog(AppConfig config, HotkeyManager hotkeyManager)
    {
        InitializeComponent();
        SettingsUiKit.ConfigureDialog(this, targetWidth: 680, minWidth: 600, maxWidth: 720, maxHeight: 650);
        Loading += (_, _) =>
        {
            DialogRootPanel.Width = SettingsUiKit.ComputeResponsiveContentWidth(XamlRoot, 640, 440);
            BodyScrollViewer.MaxHeight = SettingsUiKit.ComputeResponsiveScrollMaxHeight(XamlRoot, chromeOverhead: 216, minHeight: 180, maxHeight: 450, maxDialogHeight: 650);
        };
        ThemeManager.ApplyToDialog(this, config.Personalization);
        _config = config;
        _hotkeyManager = hotkeyManager;

        _clearButtons[BoxSlide] = BtnClearSlide;
        _clearButtons[BoxBind] = BtnClearBind;
        _clearButtons[BoxPin] = BtnClearPin;
        _clearButtons[BoxPause] = BtnClearPause;
        _clearButtons[BoxDeepHide] = BtnClearDeepHide;
        _clearButtons[BoxMainWindow] = BtnClearMainWindow;
        _clearButtons[BoxSecondaryTray] = BtnClearSecondaryTray;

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

        _fsSlotEnabled = config.Bookmark.EnableFullscreenSlotHotkeys;
        uint parsedFs = HotkeyManager.ParseModifiersExact(config.Bookmark.FullscreenSlotHotkeyModifiers);
        _fsSlotModBits = HotkeyManager.CountModifiers(parsedFs) == 2
            ? parsedFs
            : (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT);
        SyncFullscreenSlotUi();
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
            box.Text = focused
                ? LocalizationService.Tr("请按下组合键...", "Press shortcut keys...")
                : LocalizationService.Tr("未设置 (点击录入)", "Not set (click to record)");
            box.Opacity = focused ? 0.9 : 0.55;
        }
        else
        {
            box.Text = val;
            box.Opacity = 1.0;
        }
        if (_clearButtons.TryGetValue(box, out var clearBtn))
        {
            clearBtn.IsEnabled = !string.IsNullOrEmpty(val);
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
            BoxSlotModifiers.Text = focused
                ? LocalizationService.Tr("请按修饰键 (如 Ctrl+Alt)...", "Hold modifier keys (e.g. Ctrl+Alt)...")
                : LocalizationService.Tr("未启用 (点击按修饰键录入)", "Disabled (click & press modifiers)");
            BoxSlotModifiers.Opacity = focused ? 0.9 : 0.55;
        }
        BtnClearSlotModifiers.IsEnabled = _slotEnabled;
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
        _fsSlotEnabled = false;
        _fsSlotModBits = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        SyncFullscreenSlotUi();
        TxtConflictError.Visibility = Visibility.Collapsed;
    }

    private void SyncFullscreenSlotUi()
    {
        _syncingFsUi = true;
        try
        {
            TglFullscreenSlot.IsOn = _fsSlotEnabled;
            BtnFsCtrl.IsChecked = (_fsSlotModBits & NativeMethods.MOD_CONTROL) != 0;
            BtnFsAlt.IsChecked = (_fsSlotModBits & NativeMethods.MOD_ALT) != 0;
            BtnFsShift.IsChecked = (_fsSlotModBits & NativeMethods.MOD_SHIFT) != 0;
            BtnFsWin.IsChecked = (_fsSlotModBits & NativeMethods.MOD_WIN) != 0;

            BtnFsCtrl.IsEnabled = _fsSlotEnabled;
            BtnFsAlt.IsEnabled = _fsSlotEnabled;
            BtnFsShift.IsEnabled = _fsSlotEnabled;
            BtnFsWin.IsEnabled = _fsSlotEnabled;
            PanelFullscreenSlotMods.Opacity = _fsSlotEnabled ? 1.0 : 0.55;

            UpdateFullscreenPreviewAndHint();
        }
        finally
        {
            _syncingFsUi = false;
        }
    }

    private void UpdateFullscreenPreviewAndHint(string? overrideHint = null)
    {
        int cnt = HotkeyManager.CountModifiers(_fsSlotModBits);
        if (cnt == 0)
        {
            TxtFullscreenSlotPreview.Text = LocalizationService.Tr("未选择修饰键", "No modifiers selected");
        }
        else
        {
            string modStr = HotkeyManager.FormatModifiers(_fsSlotModBits).Replace("+", " + ");
            TxtFullscreenSlotPreview.Text = $"{modStr} + 1~0";
        }

        string? hint = overrideHint;
        if (hint == null && _fsSlotEnabled)
        {
            if (cnt != 2)
            {
                hint = LocalizationService.Tr("必须选择 2 个不同的修饰键", "Select exactly 2 modifier keys");
            }
            else if (_slotEnabled &&
                     HotkeyManager.ParseModifiersExact(_slotModifiers) == _fsSlotModBits)
            {
                hint = LocalizationService.Tr("不能与常规槽位热键使用相同的修饰键组合", "Cannot use the same modifiers as Quick Slot Switch");
            }
        }

        if (!string.IsNullOrEmpty(hint))
        {
            TxtFullscreenModHint.Text = hint;
            TxtFullscreenModHint.Visibility = Visibility.Visible;
        }
        else
        {
            TxtFullscreenModHint.Visibility = Visibility.Collapsed;
        }
    }

    private void OnFullscreenSlotToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingFsUi) return;
        _fsSlotEnabled = TglFullscreenSlot.IsOn;
        SyncFullscreenSlotUi();
    }

    private void OnFullscreenModToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFsUi || sender is not ToggleButton clicked) return;

        uint newBits = 0;
        if (BtnFsCtrl.IsChecked == true) newBits |= NativeMethods.MOD_CONTROL;
        if (BtnFsAlt.IsChecked == true) newBits |= NativeMethods.MOD_ALT;
        if (BtnFsShift.IsChecked == true) newBits |= NativeMethods.MOD_SHIFT;
        if (BtnFsWin.IsChecked == true) newBits |= NativeMethods.MOD_WIN;

        int cnt = HotkeyManager.CountModifiers(newBits);
        if (cnt > 2)
        {
            _syncingFsUi = true;
            try
            {
                clicked.IsChecked = false;
            }
            finally
            {
                _syncingFsUi = false;
            }
            UpdateFullscreenPreviewAndHint(LocalizationService.Tr(
                "最多只能选择 2 个修饰键，请先取消其中一个",
                "Select at most 2 modifier keys; deselect one first."));
            return;
        }

        _fsSlotModBits = newBits;
        UpdateFullscreenPreviewAndHint();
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
        string fsModsStr = HotkeyManager.CountModifiers(_fsSlotModBits) == 2
            ? HotkeyManager.FormatModifiers(_fsSlotModBits)
            : _config.Bookmark.FullscreenSlotHotkeyModifiers;

        if (_fsSlotEnabled)
        {
            if (HotkeyManager.CountModifiers(_fsSlotModBits) != 2)
            {
                allErrors.Add(LocalizationService.Tr(
                    "「全屏穿透唤出槽位 (1~0)」必须选择且仅选择 2 个不同的修饰键",
                    "Fullscreen Slot Override (1~0) requires exactly 2 distinct modifier keys."));
            }
            else if (_slotEnabled && HotkeyManager.ParseModifiersExact(_slotModifiers) == _fsSlotModBits)
            {
                allErrors.Add(LocalizationService.Tr(
                    $"「全屏穿透唤出槽位」与「快捷选取槽位软件」不能使用相同的修饰键 ({fsModsStr})",
                    $"Fullscreen Slot Override cannot share modifiers with Quick Slot Switch ({fsModsStr})."));
            }
            else
            {
                string[] globalRaws =
                [
                    candidate.ToggleSlide,
                    candidate.ToggleBindWindow,
                    candidate.TogglePinWindow,
                    candidate.TogglePause,
                    candidate.ToggleDeepHideTray,
                    candidate.ToggleMainWindow,
                    candidate.ToggleSecondaryTray
                ];
                foreach (string raw in globalRaws)
                {
                    if (string.IsNullOrWhiteSpace(raw) || !HotkeyManager.TryParse(raw, out var gSpec) || gSpec.IsEmpty)
                        continue;
                    if (gSpec.Modifiers == _fsSlotModBits && gSpec.VirtualKey is >= '0' and <= '9')
                    {
                        allErrors.Add(LocalizationService.Tr(
                            $"「全屏穿透唤出槽位 ({fsModsStr} + 1~0)」与全局快捷键「{gSpec}」冲突",
                            $"Fullscreen Slot Override ({fsModsStr} + 1~0) conflicts with global hotkey '{gSpec}'."));
                        break;
                    }
                }
            }
        }

        if (!_hotkeyManager.ApplyHotkeys(candidate, out var errors))
            allErrors.AddRange(errors);

        if (allErrors.Count == 0 &&
            !_hotkeyManager.ApplySlotHotkeys(
                _slotEnabled,
                _slotModifiers,
                _fsSlotEnabled,
                fsModsStr,
                DispatcherQueue,
                out var slotErrors))
        {
            allErrors.AddRange(slotErrors);
        }

        if (allErrors.Count > 0)
        {
            TxtConflictError.Text = LocalizationService.Tr("快捷键冲突：\n• ", "Shortcut conflict:\n• ") + string.Join("\n• ", allErrors);
            TxtConflictError.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

        _config.Hotkeys = candidate;
        _config.Bookmark.EnableSlotHotkeys = _slotEnabled;
        _config.Bookmark.SlotHotkeyModifiers = _slotModifiers;
        _config.Bookmark.EnableFullscreenSlotHotkeys = _fsSlotEnabled;
        _config.Bookmark.FullscreenSlotHotkeyModifiers = fsModsStr;
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        // Re-apply active config hotkeys if user cancelled
        _hotkeyManager.ApplyHotkeys(_config.Hotkeys, out _);
        _hotkeyManager.ApplySlotHotkeys(
            _config.Bookmark.EnableSlotHotkeys,
            _config.Bookmark.SlotHotkeyModifiers,
            _config.Bookmark.EnableFullscreenSlotHotkeys,
            _config.Bookmark.FullscreenSlotHotkeyModifiers,
            DispatcherQueue,
            out _);
    }
}
