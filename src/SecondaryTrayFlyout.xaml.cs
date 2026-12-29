using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private const int FlyoutDipWidth = 302;
    private const int GridColumns = 5;
    private const int SlotSizeDip = 48;

    private sealed class GhostButtonState
    {
        public required Button Button { get; init; }
        public required XamlPath[] Icons { get; init; }
        public required TextBlock Label { get; init; }
        public bool IsReleaseToggle { get; init; }
        public bool IsHovered { get; set; }
        public bool IsPressed { get; set; }
    }

    private enum TaskbarEdge
    {
        Bottom,
        Top,
        Left,
        Right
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
    private bool _isPositioning;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;
    private NativeMethods.RECT? _lastAnchorRect;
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
        WireGhostButton(BtnManage, [IconManagePath], TxtManage, isReleaseToggle: false);
        WireGhostButton(BtnMain, [IconMainPath], TxtMain, isReleaseToggle: false);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnReleaseAll, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnEmptyManage, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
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
            if (_appWindow.IsVisible && !_isPositioning)
            {
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        };
        RootBorder.SizeChanged += (_, _) =>
        {
            if (_appWindow.IsVisible && !_isPositioning)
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
        ApplyHighContrastControlBorders();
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
        }
        else
        {
            RootBorder.CornerRadius = new CornerRadius(0);
        }
    }

    private void ApplyHighContrastControlBorders()
    {
        if (ThemeManager.IsHighContrast())
        {
            var hcBorder = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255));
            BtnEmptyManage.BorderBrush = hcBorder;
            CountBadge.BorderBrush = hcBorder;
            CountBadge.BorderThickness = new Thickness(1);
            EmptyIconWell.BorderBrush = hcBorder;
            EmptyIconWell.BorderThickness = new Thickness(1);
        }
        else
        {
            BtnEmptyManage.ClearValue(Control.BorderBrushProperty);
            CountBadge.ClearValue(Border.BorderBrushProperty);
            CountBadge.BorderThickness = new Thickness(0);
            EmptyIconWell.ClearValue(Border.BorderBrushProperty);
            EmptyIconWell.BorderThickness = new Thickness(0);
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
        button.IsEnabledChanged += (_, _) =>
        {
            if (!button.IsEnabled)
            {
                state.IsHovered = false;
                state.IsPressed = false;
            }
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
        bool highContrast = ThemeManager.IsHighContrast();
        bool activeRelease = state.IsReleaseToggle && SystemTrayManager.IsTemporaryReleaseAllActive;

        SolidColorBrush bg;
        SolidColorBrush border;
        SolidColorBrush fg;
        Thickness borderThickness;

        if (!state.Button.IsEnabled && highContrast)
        {
            bg = state.IsReleaseToggle
                ? ThemeManager.GetBrush("SecondaryTrayBadgeBgBrush", Color.FromArgb(255, 45, 45, 45))
                : s_transparentBrush;
            border = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 160, 160, 160));
            fg = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 160, 160, 160));
            borderThickness = new Thickness(1);
        }
        else if (activeRelease)
        {
            if (highContrast)
            {
                bool hoveredOrPressed = state.IsPressed || state.IsHovered;
                bg = hoveredOrPressed
                    ? ThemeManager.GetBrush("TileHoverBgBrush", Color.FromArgb(255, 45, 45, 45))
                    : ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 26, 235, 255));
                border = hoveredOrPressed
                    ? ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 26, 235, 255))
                    : ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255));
                fg = hoveredOrPressed
                    ? ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 255, 255, 255))
                    : ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 0, 0, 0));
            }
            else
            {
                bg = state.IsPressed || state.IsHovered
                    ? ThemeManager.GetBrush("SecondaryTrayReleaseActiveHoverBgBrush", Color.FromArgb(0x33, 16, 185, 129))
                    : ThemeManager.GetBrush("SecondaryTrayReleaseActiveBgBrush", Color.FromArgb(0x24, 16, 185, 129));
                border = ThemeManager.GetBrush("SecondaryTrayReleaseActiveBorderBrush", Color.FromArgb(0x59, 16, 185, 129));
                fg = ThemeManager.GetBrush("SecondaryTrayReleaseActiveFgBrush", Color.FromArgb(255, 4, 120, 87));
            }
            borderThickness = new Thickness(1);
        }
        else if (state.IsReleaseToggle)
        {
            bg = state.IsPressed
                ? ThemeManager.GetBrush("TilePressedBgBrush", Color.FromArgb(255, 226, 234, 242))
                : (state.IsHovered
                    ? ThemeManager.GetBrush("TileHoverBgBrush", Color.FromArgb(255, 238, 243, 248))
                    : ThemeManager.GetBrush("SecondaryTrayBadgeBgBrush", Color.FromArgb(0x14, 15, 23, 42)));
            border = highContrast
                ? (state.IsHovered || state.IsPressed
                    ? ThemeManager.GetBrush("TileHoverBorderBrush", Color.FromArgb(255, 26, 235, 255))
                    : ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255)))
                : (state.IsHovered || state.IsPressed
                    ? ThemeManager.GetBrush("TileHoverBorderBrush", Color.FromArgb(255, 186, 200, 216))
                    : s_transparentBrush);
            fg = state.IsHovered || state.IsPressed
                ? ThemeManager.GetBrush("SecondaryTrayTextPrimaryBrush", Color.FromArgb(255, 22, 29, 36))
                : ThemeManager.GetBrush("SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 71, 85, 105));
            borderThickness = new Thickness(1);
        }
        else
        {
            bg = state.IsPressed
                ? ThemeManager.GetBrush("SecondaryTraySlotPressedBgBrush", Color.FromArgb(0x1E, 15, 23, 42))
                : (state.IsHovered
                    ? ThemeManager.GetBrush("SecondaryTraySlotHoverBgBrush", Color.FromArgb(0x12, 15, 23, 42))
                    : s_transparentBrush);
            border = highContrast
                ? (state.IsHovered || state.IsPressed
                    ? ThemeManager.GetBrush("SecondaryTraySlotHoverBorderBrush", Color.FromArgb(255, 0, 0, 0))
                    : ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255)))
                : s_transparentBrush;
            fg = state.IsHovered || state.IsPressed
                ? ThemeManager.GetBrush("SecondaryTrayTextHoverBrush", Color.FromArgb(255, 15, 23, 42))
                : ThemeManager.GetBrush("SecondaryTrayTextSecondaryBrush", Color.FromArgb(255, 71, 85, 105));
            borderThickness = new Thickness(highContrast ? 1 : 0);
        }

        state.Button.Background = bg;
        state.Button.BorderBrush = border;
        state.Button.BorderThickness = borderThickness;
        state.Label.Foreground = fg;
        state.Label.FontFamily = activeRelease ? SettingsUiKit.FontMedium : SettingsUiKit.FontRegular;
        state.Label.FontWeight = FontWeights.Normal;
        foreach (var icon in state.Icons)
        {
            icon.Stroke = fg;
        }
        state.Button.ClearValue(UIElement.OpacityProperty);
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
            InteractionMotionHelper.AnimateStaggeredItems(IconGrid.Children, maxItems: 10, stepMs: 16);
        }

        FocusInitialControl();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_appWindow.IsVisible) return;
            PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            if (RootBorder.XamlRoot != null && FocusManager.GetFocusedElement(RootBorder.XamlRoot) == null)
            {
                FocusInitialControl();
            }
        });
    }

    private void FocusInitialControl()
    {
        if (!_appWindow.IsVisible) return;

        Control? target = null;
        if (IconGrid.Children.Count > 0 && IconGrid.Children[0] is Control firstSlot && firstSlot.IsEnabled)
        {
            target = firstSlot;
        }
        else if (EmptyStatePanel.Visibility == Visibility.Visible && BtnEmptyManage.IsEnabled)
        {
            target = BtnEmptyManage;
        }
        else if (BtnReleaseAll.IsEnabled)
        {
            target = BtnReleaseAll;
        }
        else if (BtnManage.IsEnabled)
        {
            target = BtnManage;
        }

        target?.Focus(FocusState.Programmatic);
    }

    public void HideFlyout()
    {
        _outsideClickTimer.Stop();
        InteractionMotionHelper.ResetTactileState(BtnReleaseAll);
        InteractionMotionHelper.ResetTactileState(BtnEmptyManage);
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

        bool highContrast = ThemeManager.IsHighContrast();
        TxtHeaderTitle.Text = LocalizationService.Tr("已收纳托盘", "Hidden Tray");
        TxtCount.Text = items.Count.ToString();
        StatusDot.Fill = highContrast
            ? (missingCount > 0
                ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0))
                : ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 26, 235, 255)))
            : (missingCount > 0 ? s_amberDot : s_emeraldDot);

        string footerHint = resident.Enabled && missingCount > 0
            ? LocalizationService.Tr($"{missingCount} 项未运行 · 点击补启", $"{missingCount} offline · Click to launch")
            : LocalizationService.Tr("左键唤出 · 右键菜单 · 中键贴边", "Left: Open · Right: Menu · Mid: Dock");
        TxtFooterHint.Text = footerHint;
        ToolTipService.SetToolTip(TxtFooterHint, footerHint);

        bool released = SystemTrayManager.IsTemporaryReleaseAllActive;
        string releaseText = released
            ? LocalizationService.Tr("一键收回", "Reclaim All")
            : LocalizationService.Tr("临时全放", "Release All");
        TxtReleaseAll.Text = releaseText;
        AutomationProperties.SetName(BtnReleaseAll, releaseText);
        ToolTipService.SetToolTip(BtnReleaseAll, released
            ? LocalizationService.Tr("将刚才临时放出的图标重新收回到此处", "Re-hide temporarily released icons back into Secondary Tray")
            : LocalizationService.Tr("临时把所有已收纳图标放回 Windows 系统托盘，方便查看", "Temporarily show all hidden icons on Windows taskbar"));
        IconReleasePath.Visibility = released ? Visibility.Collapsed : Visibility.Visible;
        IconReclaimPath.Visibility = released ? Visibility.Visible : Visibility.Collapsed;
        BtnReleaseAll.IsEnabled = items.Any(i => i.IsRunning);

        string emptyTitle = LocalizationService.Tr("暂无已收纳图标", "No hidden tray icons");
        string emptyAction = LocalizationService.Tr("前往管理", "Manage");
        TxtEmptyTitle.Text = emptyTitle;
        BtnEmptyManage.Content = emptyAction;
        AutomationProperties.SetName(BtnEmptyManage, emptyAction);
        AutomationProperties.SetHelpText(
            BtnEmptyManage,
            LocalizationService.Tr("打开隐藏系统托盘管理面板", "Open hidden system tray manager"));

        string manageText = LocalizationService.Tr("管理", "Manage");
        string mainText = LocalizationService.Tr("主界面", "Main UI");
        TxtManage.Text = manageText;
        TxtMain.Text = mainText;
        AutomationProperties.SetName(BtnManage, manageText);
        AutomationProperties.SetName(BtnMain, mainText);
        ToolTipService.SetToolTip(BtnManage, LocalizationService.Tr("管理隐藏托盘列表与隐私锁", "Manage hidden tray list & privacy lock"));
        ToolTipService.SetToolTip(BtnMain, LocalizationService.Tr("打开 EdgeStudio 主界面", "Open EdgeStudio main window"));

        RefreshAllGhostButtonsVisual();

        RootBorder.Width = FlyoutDipWidth;

        bool isEmpty = items.Count == 0;
        GridScroll.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;

        string signature = BuildIconGridSignature(items);
        if (string.Equals(_lastIconGridSignature, signature, StringComparison.Ordinal) &&
            (isEmpty || IconGrid.Children.Count > 0))
        {
            return;
        }
        _lastIconGridSignature = signature;

        IconGrid.Children.Clear();
        IconGrid.ColumnDefinitions.Clear();
        IconGrid.RowDefinitions.Clear();

        if (isEmpty)
        {
            return;
        }

        for (int c = 0; c < GridColumns; c++)
        {
            IconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SlotSizeDip) });
        }

        int rows = Math.Max(1, (int)Math.Ceiling(items.Count / (double)GridColumns));
        for (int r = 0; r < rows; r++)
        {
            IconGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(SlotSizeDip) });
        }

        for (int i = 0; i < items.Count; i++)
        {
            var slot = BuildIconSlot(items[i]);
            Grid.SetRow(slot, i / GridColumns);
            Grid.SetColumn(slot, i % GridColumns);
            IconGrid.Children.Add(slot);
        }
    }

    private static string BuildIconGridSignature(IReadOnlyList<SecondaryTrayItem> items)
    {
        var sb = new System.Text.StringBuilder(160);
        sb.Append((int)LocalizationService.CurrentLanguage)
          .Append('|')
          .Append(ThemeManager.IsHighContrast() ? 'H' : 'N')
          .Append('|')
          .Append(items.Count)
          .Append('|');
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

    private Button BuildIconSlot(SecondaryTrayItem item)
    {
        bool highContrast = ThemeManager.IsHighContrast();
        var slotBtn = new Button
        {
            Width = SlotSizeDip,
            Height = SlotSizeDip,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            IsTabStop = true,
            UseSystemFocusVisuals = false
        };

        if (RootBorder.Resources.TryGetValue("SecondaryTraySlotButtonStyle", out object? styleObj) &&
            styleObj is Style slotStyle)
        {
            slotBtn.Style = slotStyle;
        }

        if (highContrast)
        {
            slotBtn.BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255));
        }

        var contentGrid = new Grid
        {
            Width = SlotSizeDip - 2,
            Height = SlotSizeDip - 2,
            IsHitTestVisible = false
        };

        FrameworkElement iconVisual;
        if (item.IconBgra != null && item.IconWidth > 0 && item.IconHeight > 0)
        {
            var img = new Image
            {
                Width = 22,
                Height = 22,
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
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = letter,
                    FontFamily = SettingsUiKit.FontMedium,
                    Language = "zh-CN",
                    FontSize = 11.5,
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
        contentGrid.Children.Add(iconVisual);

        if (!item.IsRunning || item.IsTemporarilyReleased)
        {
            Brush dotBrush = highContrast
                ? (!item.IsRunning
                    ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0))
                    : ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 26, 235, 255)))
                : (!item.IsRunning ? s_amberDot : s_emeraldDot);
            contentGrid.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = dotBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5, 5),
                IsHitTestVisible = false
            });
        }

        slotBtn.Content = contentGrid;
        InteractionMotionHelper.AttachTactilePressFeedback(slotBtn, hoverScale: 1.0f, pressScale: 0.95f, ownerWindow: this);

        string tip;
        string a11yName;
        if (!item.IsRunning)
        {
            a11yName = LocalizationService.Tr(
                $"{item.DisplayName}（未运行，点击启动）",
                $"{item.DisplayName} (Offline, click to launch)");
            tip = LocalizationService.Tr(
                $"{item.DisplayName}（未运行 · 点击启动）",
                $"{item.DisplayName} (Offline · Click to launch)");
        }
        else
        {
            a11yName = item.IsTemporarilyReleased
                ? LocalizationService.Tr($"{item.DisplayName}（已临时放回）", $"{item.DisplayName} (Temporarily shown)")
                : item.DisplayName;
            string baseTip = LocalizationService.Tr(
                $"{item.DisplayName} · 左键唤出 / 右键菜单 / 中键贴边",
                $"{item.DisplayName} · Left: Open / Right: Menu / Mid: Dock");
            if (!string.IsNullOrWhiteSpace(item.Tooltip) &&
                !string.Equals(item.Tooltip, item.DisplayName, StringComparison.OrdinalIgnoreCase))
            {
                string trimmedSub = item.Tooltip.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (trimmedSub.Length > 36)
                    trimmedSub = trimmedSub[..36] + "…";
                baseTip += $"\n{trimmedSub}";
            }
            if (item.IsTemporarilyReleased)
            {
                baseTip += LocalizationService.Tr("（已临时放回）", " (Temporarily shown)");
            }
            tip = baseTip;
        }

        AutomationProperties.SetName(slotBtn, a11yName);
        AutomationProperties.SetHelpText(slotBtn, tip);
        ToolTipService.SetToolTip(slotBtn, tip);
        ToolTipService.SetPlacement(slotBtn, PlacementMode.Bottom);

        if (!item.IsRunning)
        {
            bool pointerInside = false;
            bool keyboardFocused = false;
            void SyncOfflineOpacity() => iconVisual.Opacity = (pointerInside || keyboardFocused) ? 0.85 : 0.42;

            slotBtn.PointerEntered += (_, _) =>
            {
                pointerInside = true;
                SyncOfflineOpacity();
            };
            slotBtn.PointerExited += (_, _) =>
            {
                pointerInside = false;
                SyncOfflineOpacity();
            };
            slotBtn.PointerCanceled += (_, _) =>
            {
                pointerInside = false;
                SyncOfflineOpacity();
            };
            slotBtn.GotFocus += (_, _) =>
            {
                keyboardFocused = true;
                SyncOfflineOpacity();
            };
            slotBtn.LostFocus += (_, _) =>
            {
                keyboardFocused = false;
                SyncOfflineOpacity();
            };
        }

        slotBtn.GotFocus += (_, _) => slotBtn.StartBringIntoView();

        // Left-click, Enter, and Space all invoke Button.Click cleanly
        slotBtn.Click += (_, _) => App.Current.TrayActionService.ExecuteLeftClick(item, HideFlyout);

        // Keyboard Shift+F10 or Application (Menu) key opens middle-click quick action menu
        slotBtn.PreviewKeyDown += (_, e) =>
        {
            bool isShiftF10 = e.Key == VirtualKey.F10 && NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT);
            if (e.Key == VirtualKey.Application || isShiftF10)
            {
                e.Handled = true;
                App.Current.TrayActionService.ShowMiddleClickMenu(
                    item,
                    slotBtn,
                    open => _contextMenuOpen = open,
                    HideFlyout);
            }
        };

        // Right-click & Middle-click mouse handling
        slotBtn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var props = e.GetCurrentPoint(slotBtn).Properties;
            if (props.IsMiddleButtonPressed ||
                (props.IsRightButtonPressed && NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)))
            {
                e.Handled = true;
                App.Current.TrayActionService.ShowMiddleClickMenu(
                    item,
                    slotBtn,
                    open => _contextMenuOpen = open,
                    HideFlyout);
                return;
            }

            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                NativeMethods.GetCursorPos(out var curPt);
                _ = App.Current.TrayActionService.ExecuteRightClickAsync(item, curPt, HideFlyout);
            }
        }), handledEventsToo: true);

        return slotBtn;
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

    private static TaskbarEdge DetectTaskbarEdge(
        NativeMethods.RECT work,
        NativeMethods.RECT mon,
        NativeMethods.POINT refPt,
        double scale)
    {
        int leftInset = Math.Max(0, work.Left - mon.Left);
        int rightInset = Math.Max(0, mon.Right - work.Right);
        int topInset = Math.Max(0, work.Top - mon.Top);
        int bottomInset = Math.Max(0, mon.Bottom - work.Bottom);

        int maxH = Math.Max(leftInset, rightInset);
        int maxV = Math.Max(topInset, bottomInset);
        int minTaskbarInset = (int)Math.Round(16 * scale);

        if (maxH > maxV && maxH >= minTaskbarInset)
        {
            return leftInset >= rightInset ? TaskbarEdge.Left : TaskbarEdge.Right;
        }

        if (maxV >= minTaskbarInset)
        {
            if (topInset != bottomInset)
                return topInset > bottomInset ? TaskbarEdge.Top : TaskbarEdge.Bottom;
            return refPt.Y < mon.Top + mon.Height / 2 ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        }

        // Auto-hide taskbar fallback: pick nearest monitor edge to anchor point
        int distLeft = Math.Abs(refPt.X - mon.Left);
        int distRight = Math.Abs(mon.Right - refPt.X);
        int distTop = Math.Abs(refPt.Y - mon.Top);
        int distBottom = Math.Abs(mon.Bottom - refPt.Y);

        int minDistH = Math.Min(distLeft, distRight);
        int minDistV = Math.Min(distTop, distBottom);

        if (minDistH < minDistV)
        {
            return distLeft <= distRight ? TaskbarEdge.Left : TaskbarEdge.Right;
        }

        return distTop < distBottom ? TaskbarEdge.Top : TaskbarEdge.Bottom;
    }

    private bool PositionNearAnchor(NativeMethods.POINT pt, NativeMethods.RECT? anchorRect)
    {
        if (_isPositioning) return true;
        _isPositioning = true;
        try
        {
            uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;

            double measuredDipH = 0;
            try
            {
                RootBorder.Measure(new Windows.Foundation.Size(FlyoutDipWidth, 800));
                measuredDipH = RootBorder.DesiredSize.Height;
            }
            catch { }
            if (measuredDipH < 100) measuredDipH = 160;

            int physW = (int)Math.Round(FlyoutDipWidth * scale);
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
            physW = Math.Min(physW, Math.Max(220, work.Width - gap * 2));
            physH = Math.Min(physH, Math.Max(140, work.Height - gap * 2));

            TaskbarEdge edge = DetectTaskbarEdge(work, mon, refPt, scale);
            int maxX = Math.Max(work.Left + gap, work.Right - physW - gap);
            int maxY = Math.Max(work.Top + gap, work.Bottom - physH - gap);

            int x;
            int y;
            bool fromBottom;

            switch (edge)
            {
                case TaskbarEdge.Left:
                    x = work.Left + gap;
                    y = Math.Clamp(refPt.Y - physH / 2, work.Top + gap, maxY);
                    fromBottom = false;
                    break;
                case TaskbarEdge.Right:
                    x = work.Right - physW - gap;
                    y = Math.Clamp(refPt.Y - physH / 2, work.Top + gap, maxY);
                    fromBottom = false;
                    break;
                case TaskbarEdge.Top:
                    x = Math.Clamp(refPt.X - physW / 2, work.Left + gap, maxX);
                    y = work.Top + gap;
                    fromBottom = false;
                    break;
                default:
                    x = Math.Clamp(refPt.X - physW / 2, work.Left + gap, maxX);
                    y = work.Bottom - physH - gap;
                    fromBottom = true;
                    break;
            }

            x = Math.Clamp(x, work.Left + gap, maxX);
            y = Math.Clamp(y, work.Top + gap, maxY);

            var curPos = _appWindow.Position;
            var curSize = _appWindow.Size;
            if (curPos.X != x || curPos.Y != y || curSize.Width != physW || curSize.Height != physH)
            {
                _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
            }

            return fromBottom;
        }
        finally
        {
            _isPositioning = false;
        }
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
