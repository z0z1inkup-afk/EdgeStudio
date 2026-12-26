using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SteamEdgeHide.UIEffects;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace SteamEdgeHide;

public sealed partial class SecondaryTrayFlyout : Window
{
    private sealed class GhostButtonState
    {
        public required Button Button { get; init; }
        public required XamlPath[] Icons { get; init; }
        public required TextBlock Label { get; init; }
        public bool IsReleaseToggle { get; init; }
        public bool IsHovered { get; set; }
        public bool IsPressed { get; set; }
    }

    private static readonly bool s_isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;
    private readonly List<GhostButtonState> _ghostButtons = [];

    private bool _allowRealClose;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private bool _contextMenuOpen;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;
    private NativeMethods.RECT? _lastAnchorRect;
    private int _currentDipWidth = 264;
    private string _lastIconGridSignature = string.Empty;

    private static readonly SolidColorBrush s_emeraldDot = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_amberDot = new(Color.FromArgb(255, 245, 158, 11));
    private static readonly SolidColorBrush s_transparentBrush = new(Color.FromArgb(0, 0, 0, 0));

    public bool IsVisible => _appWindow.IsVisible;

    public SecondaryTrayFlyout()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        WindowId wndId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(wndId);
        _appWindow.Hide();

        int style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
        style &= ~(NativeMethods.WS_CAPTION |
                   NativeMethods.WS_THICKFRAME |
                   NativeMethods.WS_SYSMENU |
                   NativeMethods.WS_MINIMIZEBOX |
                   NativeMethods.WS_MAXIMIZEBOX);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, style);

        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        WireGhostButton(BtnReleaseAll, [IconReleasePath, IconReclaimPath], TxtReleaseAll, isReleaseToggle: true);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnReleaseAll, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnManage, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnMain, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        ApplyWindowChromeAdaptation();
        ApplyCurrentTheme();

        _outsideClickTimer = DispatcherQueue.CreateTimer();
        _outsideClickTimer.Interval = TimeSpan.FromMilliseconds(40);
        _outsideClickTimer.Tick += OnOutsideClickWatchTick;

        _appWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
        RootBorder.Loaded += (_, _) =>
        {
            if (_appWindow.IsVisible)
            {
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        };

        SystemTrayManager.HiddenStateChanged += OnTrayStateChanged;
        App.Current.UiStateChanged += OnTrayStateChanged;
    }

    public void ApplyCurrentTheme(PersonalizationSettings? overrideSettings = null)
    {
        ThemeManager.ApplyToWindow(
            this,
            _hwnd,
            _appWindow,
            overrideSettings ?? App.Current.Config.Personalization,
            customizeTitleBar: false);
        ApplyWindowChromeAdaptation();
        RefreshAllGhostButtonsVisual();
        _lastIconGridSignature = string.Empty;
        if (_appWindow.IsVisible)
        {
            RefreshView();
        }
    }

    private void ApplyWindowChromeAdaptation()
    {
        if (s_isWin11)
        {
            NativeMethods.SetWindowCornerPreference(_hwnd, NativeMethods.DWMWCP_ROUND);
            RootBorder.CornerRadius = new CornerRadius(12);
            FooterBar.CornerRadius = new CornerRadius(0, 0, 11, 11);
            TopInnerHighlight.Visibility = Visibility.Visible;
        }
        else
        {
            RootBorder.CornerRadius = new CornerRadius(0);
            FooterBar.CornerRadius = new CornerRadius(0);
            TopInnerHighlight.Visibility = Visibility.Collapsed;
        }
    }

    private void WireGhostButton(Button button, XamlPath[] icons, TextBlock label, bool isReleaseToggle)
    {
        var state = new GhostButtonState
        {
            Button = button,
            Icons = icons,
            Label = label,
            IsReleaseToggle = isReleaseToggle
        };
        _ghostButtons.Add(state);

        button.PointerEntered += (_, _) =>
        {
            state.IsHovered = true;
            UpdateGhostButtonVisual(state);
        };
        button.PointerExited += (_, _) =>
        {
            state.IsHovered = false;
            state.IsPressed = false;
            UpdateGhostButtonVisual(state);
        };
        button.PointerPressed += (_, _) =>
        {
            state.IsPressed = true;
            UpdateGhostButtonVisual(state);
        };
        button.PointerReleased += (_, _) =>
        {
            state.IsPressed = false;
            UpdateGhostButtonVisual(state);
        };
        button.PointerCanceled += (_, _) =>
        {
            state.IsHovered = false;
            state.IsPressed = false;
            UpdateGhostButtonVisual(state);
        };
        button.PointerCaptureLost += (_, _) =>
        {
            state.IsPressed = false;
            UpdateGhostButtonVisual(state);
        };

        UpdateGhostButtonVisual(state);
    }

    private void RefreshAllGhostButtonsVisual()
    {
        foreach (var state in _ghostButtons)
        {
            UpdateGhostButtonVisual(state);
        }
    }

    private static void UpdateGhostButtonVisual(GhostButtonState state)
    {
        bool activeRelease = state.IsReleaseToggle && SystemTrayManager.IsTemporaryReleaseAllActive;

        SolidColorBrush bg;
        SolidColorBrush border;
        SolidColorBrush fg;

        if (activeRelease)
        {
            bg = state.IsPressed || state.IsHovered
                ? ThemeManager.GetBrush("SecondaryTrayReleaseActiveHoverBgBrush", Color.FromArgb(0x33, 16, 185, 129))
                : ThemeManager.GetBrush("SecondaryTrayReleaseActiveBgBrush", Color.FromArgb(0x24, 16, 185, 129));
            border = ThemeManager.GetBrush("SecondaryTrayReleaseActiveBorderBrush", Color.FromArgb(0x59, 16, 185, 129));
            fg = ThemeManager.GetBrush("SecondaryTrayReleaseActiveFgBrush", Color.FromArgb(255, 4, 120, 87));
        }
        else
        {
            if (state.IsReleaseToggle)
            {
                bg = state.IsPressed
                    ? ThemeManager.GetBrush("SecondaryTraySlotPressedBgBrush", Color.FromArgb(0x1E, 15, 23, 42))
                    : (state.IsHovered
                        ? ThemeManager.GetBrush("SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42))
                        : ThemeManager.GetBrush("SecondaryTrayBadgeBgBrush", Color.FromArgb(0x14, 15, 23, 42)));
                border = ThemeManager.GetBrush("SecondaryTrayFooterBorderBrush", Color.FromArgb(0x14, 15, 23, 42));
            }
            else
            {
                bg = state.IsPressed
                    ? ThemeManager.GetBrush("SecondaryTraySlotPressedBgBrush", Color.FromArgb(0x1E, 15, 23, 42))
                    : (state.IsHovered
                        ? ThemeManager.GetBrush("SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42))
                        : s_transparentBrush);
                border = s_transparentBrush;
            }
            fg = state.IsHovered || state.IsPressed
                ? ThemeManager.GetBrush("SecondaryTrayTextHoverBrush", Color.FromArgb(255, 15, 23, 42))
                : ThemeManager.GetBrush("SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 71, 85, 105));
        }

        state.Button.Background = bg;
        state.Button.BorderBrush = border;
        state.Label.Foreground = fg;
        state.Label.FontFamily = activeRelease ? SettingsUiKit.FontMedium : SettingsUiKit.FontRegular;
        state.Label.FontWeight = FontWeights.Normal;
        foreach (var icon in state.Icons)
        {
            icon.Stroke = fg;
        }
        state.Button.Opacity = state.Button.IsEnabled ? 1.0 : 0.42;
    }

    internal void ShowAnchored(int fallbackScreenX, int fallbackScreenY, NativeMethods.RECT? trayIconRect)
    {
        if (App.Current.IsExiting) return;
        if (Environment.TickCount64 - _lastDeactivatedTick < 150) return;

        _lastAnchorPt = new NativeMethods.POINT { X = fallbackScreenX, Y = fallbackScreenY };
        _lastAnchorRect = trayIconRect;
        _hasAcquiredFocus = false;
        _shownAtTick = Environment.TickCount64;

        RefreshView();
        LocalizationService.ApplyToVisualTree(RootBorder);

        if (!_firstActivatedDone)
        {
            _firstActivatedDone = true;
            Activate();
        }

        bool fromBottom = PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
        _appWindow.Show();
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(_hwnd);
        _outsideClickTimer.Start();

        InteractionMotionHelper.AnimateFlyoutEntrance(RootBorder, fromBottom: fromBottom);
        if (IconGrid.Children.Count > 0)
        {
            InteractionMotionHelper.AnimateStaggeredItems(IconGrid.Children, maxItems: 8, stepMs: 18);
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        });
    }

    public void HideFlyout()
    {
        _outsideClickTimer.Stop();
        InteractionMotionHelper.ResetTactileState(BtnReleaseAll);
        InteractionMotionHelper.ResetTactileState(BtnManage);
        InteractionMotionHelper.ResetTactileState(BtnMain);
        foreach (var state in _ghostButtons)
        {
            state.IsHovered = false;
            state.IsPressed = false;
            UpdateGhostButtonVisual(state);
        }
        if (_appWindow.IsVisible)
        {
            _appWindow.Hide();
        }
    }

    public void CloseForReal()
    {
        _outsideClickTimer.Stop();
        _allowRealClose = true;
        SystemTrayManager.HiddenStateChanged -= OnTrayStateChanged;
        App.Current.UiStateChanged -= OnTrayStateChanged;
        Close();
    }

    private void OnTrayStateChanged()
    {
        if (!_appWindow.IsVisible) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                RefreshView();
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        });
    }

    private void OnOutsideClickWatchTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_appWindow.IsVisible)
        {
            _outsideClickTimer.Stop();
            return;
        }
        if (_contextMenuOpen || Environment.TickCount64 - _shownAtTick < 200)
            return;

        bool mousePressed = NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) ||
                            NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON);
        if (!mousePressed) return;

        NativeMethods.GetCursorPos(out var pt);
        if (NativeMethods.GetWindowRect(_hwnd, out var rect) && !rect.Contains(pt, inflate: 2))
        {
            _lastDeactivatedTick = Environment.TickCount64;
            HideFlyout();
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_allowRealClose && !App.Current.IsExiting)
        {
            args.Cancel = true;
            HideFlyout();
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            if (NativeMethods.GetForegroundWindow() == _hwnd)
            {
                _hasAcquiredFocus = true;
            }
            return;
        }

        if (_contextMenuOpen || !_hasAcquiredFocus || Environment.TickCount64 - _shownAtTick < 260)
            return;

        _lastDeactivatedTick = Environment.TickCount64;
        HideFlyout();
    }

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            HideFlyout();
        }
    }

    private void RefreshView()
    {
        var items = SystemTrayManager.GetSecondaryTrayItemsStatic(App.Current.Config.TrayDeepHide);
        var resident = SystemTrayManager.GetResidentMonitorSummary(App.Current.Config.TrayDeepHide);

        int offlineCount = items.Count(i => !i.IsRunning);
        int missingCount = resident.Enabled ? Math.Max(offlineCount, resident.MissingDisplayNames.Count) : offlineCount;

        TxtCount.Text = items.Count.ToString();
        StatusDot.Fill = missingCount > 0 ? s_amberDot : s_emeraldDot;
        TxtFooterHint.Text = resident.Enabled && missingCount > 0
            ? LocalizationService.Tr($"{missingCount} 项未运行 · 点击补启", $"{missingCount} offline · Click to launch")
            : LocalizationService.Tr("左键唤窗 · 右键菜单 · 中键贴边", "Left: Open · Right: Menu · Middle: Dock");

        bool released = SystemTrayManager.IsTemporaryReleaseAllActive;
        TxtReleaseAll.Text = released
            ? LocalizationService.Tr("一键收回", "Reclaim All")
            : LocalizationService.Tr("临时全放", "Release All");
        ToolTipService.SetToolTip(BtnReleaseAll, released
            ? LocalizationService.Tr("将刚才临时放出的图标重新收回到此处", "Re-hide temporarily released icons back into Secondary Tray")
            : LocalizationService.Tr("临时把所有已收纳图标放回 Windows 系统托盘，方便查看", "Temporarily show all hidden icons on Windows taskbar"));
        IconReleasePath.Visibility = released ? Visibility.Collapsed : Visibility.Visible;
        IconReclaimPath.Visibility = released ? Visibility.Visible : Visibility.Collapsed;
        BtnReleaseAll.IsEnabled = items.Any(i => i.IsRunning);
        RefreshAllGhostButtonsVisual();

        int cols = items.Count > 12 ? 5 : 4;
        _currentDipWidth = cols == 5 ? 284 : (missingCount > 0 ? 276 : 268);
        RootBorder.Width = _currentDipWidth;

        string signature = BuildIconGridSignature(items, cols);
        if (string.Equals(_lastIconGridSignature, signature, StringComparison.Ordinal) &&
            IconGrid.Children.Count > 0)
        {
            return;
        }
        _lastIconGridSignature = signature;

        IconGrid.Children.Clear();
        IconGrid.ColumnDefinitions.Clear();
        IconGrid.RowDefinitions.Clear();

        for (int c = 0; c < cols; c++)
        {
            IconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        }

        int rows = Math.Max(1, (int)Math.Ceiling(items.Count / (double)cols));
        for (int r = 0; r < rows; r++)
        {
            IconGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        }

        if (items.Count == 0)
        {
            var emptyTb = new TextBlock
            {
                Text = LocalizationService.Tr("暂无已收纳图标", "No hidden tray icons"),
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.GetBrush("SecondaryTrayHintBrush", Color.FromArgb(255, 100, 116, 139))
            };
            Grid.SetColumnSpan(emptyTb, cols);
            IconGrid.Children.Add(emptyTb);
            return;
        }

        for (int i = 0; i < items.Count; i++)
        {
            var slot = BuildIconSlot(items[i]);
            Grid.SetRow(slot, i / cols);
            Grid.SetColumn(slot, i % cols);
            IconGrid.Children.Add(slot);
        }
    }

    private static string BuildIconGridSignature(IReadOnlyList<SecondaryTrayItem> items, int cols)
    {
        var sb = new System.Text.StringBuilder(160);
        sb.Append((int)LocalizationService.CurrentLanguage).Append('|').Append(cols).Append('|').Append(items.Count).Append('|');
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            sb.Append(it.ProcessName)
              .Append(':')
              .Append(it.DisplayName)
              .Append(':')
              .Append(it.Tooltip)
              .Append(':')
              .Append(it.IsRunning ? '1' : '0')
              .Append(it.IsTemporarilyReleased ? 'R' : 'H')
              .Append(it.IconBgra?.Length ?? 0)
              .Append(';');
        }
        return sb.ToString();
    }

    private InteractiveBorder BuildIconSlot(SecondaryTrayItem item)
    {
        var slotIdleBg = ThemeManager.GetBrush("SecondaryTrayBadgeBgBrush", Color.FromArgb(0x0E, 15, 23, 42));
        var slotIdleBorder = ThemeManager.GetBrush("SecondaryTrayFooterBorderBrush", Color.FromArgb(0x14, 15, 23, 42));

        var card = new InteractiveBorder
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = slotIdleBg,
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) },
            BorderThickness = new Thickness(1),
            BorderBrush = slotIdleBorder
        };

        var root = new Grid { Width = 34, Height = 34, IsHitTestVisible = false };
        FrameworkElement iconVisual;

        if (item.IconBgra != null && item.IconWidth > 0 && item.IconHeight > 0)
        {
            var img = new Image
            {
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _ = AssignIconAsync(img, item);
            iconVisual = img;
        }
        else
        {
            string letter = string.IsNullOrWhiteSpace(item.DisplayName) ? "?" : item.DisplayName[..1].ToUpperInvariant();
            iconVisual = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(5),
                Background = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = letter,
                    FontFamily = SettingsUiKit.FontMedium,
                    Language = "zh-CN",
                    FontSize = 11,
                    FontWeight = FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Foreground = ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255))
                }
            };
        }

        if (!item.IsRunning)
        {
            iconVisual.Opacity = 0.42;
        }
        root.Children.Add(iconVisual);

        if (!item.IsRunning || item.IsTemporarilyReleased)
        {
            root.Children.Add(new Border
            {
                Width = 5,
                Height = 5,
                CornerRadius = new CornerRadius(3),
                Background = !item.IsRunning ? s_amberDot : s_emeraldDot,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 3, 3),
                IsHitTestVisible = false
            });
        }

        card.Child = root;
        InteractionMotionHelper.AttachTactilePressFeedback(card, hoverScale: 1.0f, pressScale: 0.95f, ownerWindow: this);

        string tip;
        if (!item.IsRunning)
        {
            tip = LocalizationService.Tr(
                $"{item.DisplayName}（未运行 · 左键一键补启）",
                $"{item.DisplayName} (Offline · Left-click to launch)");
        }
        else
        {
            string baseTip = LocalizationService.Tr(
                $"{item.DisplayName} · 左键唤窗 / 右键菜单 / 中键贴边",
                $"{item.DisplayName} · Left: Open / Right: Menu / Middle: Dock");
            if (!string.IsNullOrWhiteSpace(item.Tooltip) &&
                !string.Equals(item.Tooltip, item.DisplayName, StringComparison.OrdinalIgnoreCase))
            {
                baseTip += $"\n{item.Tooltip}";
            }
            if (item.IsTemporarilyReleased)
            {
                baseTip += LocalizationService.Tr("\n（已临时放回系统托盘）", "\n(Temporarily shown on taskbar)");
            }
            tip = baseTip;
        }
        ToolTipService.SetToolTip(card, tip);

        bool hovered = false;
        card.PointerEntered += (_, _) =>
        {
            hovered = true;
            card.Background = ThemeManager.GetBrush("SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42));
            card.BorderBrush = ThemeManager.GetBrush("SecondaryTraySlotHoverBorderBrush", Color.FromArgb(0x14, 15, 23, 42));
            if (!item.IsRunning)
            {
                iconVisual.Opacity = 0.85;
            }
        };
        card.PointerExited += (_, _) =>
        {
            hovered = false;
            card.Background = slotIdleBg;
            card.BorderBrush = slotIdleBorder;
            if (!item.IsRunning)
            {
                iconVisual.Opacity = 0.42;
            }
        };
        card.PointerReleased += (_, _) =>
        {
            if (hovered)
            {
                card.Background = ThemeManager.GetBrush("SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42));
                card.BorderBrush = ThemeManager.GetBrush("SecondaryTraySlotHoverBorderBrush", Color.FromArgb(0x14, 15, 23, 42));
            }
            else
            {
                card.Background = slotIdleBg;
                card.BorderBrush = slotIdleBorder;
            }
        };
        card.PointerCanceled += (_, _) =>
        {
            hovered = false;
            card.Background = slotIdleBg;
            card.BorderBrush = slotIdleBorder;
            if (!item.IsRunning)
            {
                iconVisual.Opacity = 0.42;
            }
        };
        card.PointerCaptureLost += (_, _) =>
        {
            if (hovered)
            {
                card.Background = ThemeManager.GetBrush("SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42));
                card.BorderBrush = ThemeManager.GetBrush("SecondaryTraySlotHoverBorderBrush", Color.FromArgb(0x14, 15, 23, 42));
            }
            else
            {
                card.Background = slotIdleBg;
                card.BorderBrush = slotIdleBorder;
            }
        };
        card.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            card.Background = ThemeManager.GetBrush("SecondaryTraySlotPressedBgBrush", Color.FromArgb(0x1E, 15, 23, 42));

            var props = e.GetCurrentPoint(card).Properties;
            if (props.IsMiddleButtonPressed ||
                (props.IsRightButtonPressed && NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)))
            {
                App.Current.TrayActionService.ShowMiddleClickMenu(
                    item,
                    card,
                    open => _contextMenuOpen = open,
                    HideFlyout);
                return;
            }

            if (props.IsRightButtonPressed)
            {
                NativeMethods.GetCursorPos(out var curPt);
                _ = App.Current.TrayActionService.ExecuteRightClickAsync(item, curPt, HideFlyout);
                return;
            }

            if (props.IsLeftButtonPressed)
            {
                App.Current.TrayActionService.ExecuteLeftClick(item, HideFlyout);
            }
        };

        return card;
    }

    private static async Task AssignIconAsync(Image img, SecondaryTrayItem item)
    {
        try
        {
            if (item.IconBgra == null || item.IconWidth <= 0 || item.IconHeight <= 0) return;
            var buffer = CryptographicBuffer.CreateFromByteArray(item.IconBgra);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                item.IconWidth,
                item.IconHeight,
                BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            img.Source = source;
        }
        catch { }
    }

    private bool PositionNearAnchor(NativeMethods.POINT pt, NativeMethods.RECT? anchorRect)
    {
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        double measuredDipH = 0;
        try
        {
            RootBorder.Measure(new Windows.Foundation.Size(_currentDipWidth, 600));
            measuredDipH = RootBorder.DesiredSize.Height;
        }
        catch { }
        if (measuredDipH < 100) measuredDipH = 150;

        int physW = (int)Math.Round(_currentDipWidth * scale);
        int physH = (int)Math.Round(measuredDipH * scale);
        int gap = (int)Math.Round(8 * scale);

        NativeMethods.POINT refPt = anchorRect.HasValue
            ? new NativeMethods.POINT
            {
                X = (anchorRect.Value.Left + anchorRect.Value.Right) / 2,
                Y = (anchorRect.Value.Top + anchorRect.Value.Bottom) / 2
            }
            : pt;

        var areaInfo = NativeMethods.GetWorkAreaFromPoint(refPt);
        if (areaInfo == null)
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
            return true;
        }

        var (work, mon) = areaInfo.Value;
        physH = Math.Min(physH, Math.Max(130, work.Height - gap * 2));

        int x = refPt.X - physW / 2;
        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - physW - gap));

        bool fromBottom = refPt.Y >= mon.Top + mon.Height / 2;
        int y = fromBottom
            ? work.Bottom - physH - gap
            : work.Top + gap;
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - physH - gap));

        _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
        return fromBottom;
    }

    private void OnReleaseAllClick(object sender, RoutedEventArgs e)
    {
        App.Current.TrayManager.ToggleTemporaryReleaseAll();
        RefreshView();
    }

    private async void OnOpenManageClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        await App.Current.OpenTrayManagerAsync();
    }

    private void OnOpenMainClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.ShowMainWindow();
    }
}
