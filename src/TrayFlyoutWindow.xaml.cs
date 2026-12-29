using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SteamEdgeHide.UIEffects;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace SteamEdgeHide;

public sealed partial class TrayFlyoutWindow : Window
{
    private const int FlyoutDipWidth = 312;
    private static readonly bool s_isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;

    private bool _allowRealClose;
    private bool _suppressEvents;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private bool _contextMenuOpen;
    private bool _isPositioning;
    private bool _isExpandAllHovered;
    private bool _isExpandAllPressed;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;
    private string _lastMicroTraySignature = string.Empty;

    private static readonly SolidColorBrush s_activeGreenDot = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_pausedAmberDot = new(Color.FromArgb(255, 245, 158, 11));
    private static readonly SolidColorBrush s_amberFg = new(Color.FromArgb(255, 217, 119, 6));
    private static readonly SolidColorBrush s_disabledDot = new(Color.FromArgb(255, 156, 163, 175));
    private static readonly SolidColorBrush s_transparentBrush = new(Color.FromArgb(0, 0, 0, 0));

    private static readonly Geometry s_pauseGeometry = CreatePauseOrPlayGeometry(paused: false);
    private static readonly Geometry s_playGeometry = CreatePauseOrPlayGeometry(paused: true);

    public TrayFlyoutWindow()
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

        ApplyWindowChromeAdaptation();
        ApplyCurrentTheme();

        InteractionMotionHelper.AttachTactilePressFeedback(BtnQuickSlide, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnPauseToggle, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnQuickRestore, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnQuickWorkspace, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnTrayTheme, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnExpandAllTray, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        WireExpandAllTrayButtonVisual();
        InteractionMotionHelper.AttachTactilePressFeedback(BtnTrayHotkeys, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnTrayExit, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);

        _outsideClickTimer = DispatcherQueue.CreateTimer();
        _outsideClickTimer.Interval = TimeSpan.FromMilliseconds(40);
        _outsideClickTimer.Tick += OnOutsideClickWatchTick;

        _appWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
        RootLayout.Loaded += (_, _) =>
        {
            if (_appWindow.IsVisible && !_isPositioning)
            {
                PositionNearAnchor(_lastAnchorPt);
            }
        };
        RootLayout.SizeChanged += (_, _) =>
        {
            if (_appWindow.IsVisible && !_isPositioning)
            {
                PositionNearAnchor(_lastAnchorPt);
            }
        };

        App.Current.UiStateChanged += OnGlobalStateChanged;
        SystemTrayManager.HiddenStateChanged += OnGlobalStateChanged;
        RefreshView();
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
        UpdateExpandAllTrayArrowBrush();
        _lastMicroTraySignature = string.Empty;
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
            RootLayout.CornerRadius = new CornerRadius(12);
        }
        else
        {
            RootLayout.CornerRadius = new CornerRadius(0);
        }
    }

    private void ApplyHighContrastControlBorders()
    {
        if (ThemeManager.IsHighContrast())
        {
            var hcBorder = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255));
            BtnTrayTheme.BorderBrush = hcBorder;
            BtnQuickWorkspace.BorderBrush = hcBorder;
            BtnExpandAllTray.BorderBrush = hcBorder;
            BtnTrayHotkeys.BorderBrush = hcBorder;
        }
        else
        {
            BtnTrayTheme.ClearValue(Control.BorderBrushProperty);
            BtnQuickWorkspace.ClearValue(Control.BorderBrushProperty);
            BtnExpandAllTray.ClearValue(Control.BorderBrushProperty);
            BtnTrayHotkeys.ClearValue(Control.BorderBrushProperty);
        }
    }

    private void WireExpandAllTrayButtonVisual()
    {
        BtnExpandAllTray.PointerEntered += (_, _) =>
        {
            _isExpandAllHovered = true;
            UpdateExpandAllTrayArrowBrush();
        };
        BtnExpandAllTray.PointerExited += (_, _) =>
        {
            _isExpandAllHovered = false;
            _isExpandAllPressed = false;
            UpdateExpandAllTrayArrowBrush();
        };
        BtnExpandAllTray.PointerPressed += (_, _) =>
        {
            _isExpandAllPressed = true;
            UpdateExpandAllTrayArrowBrush();
        };
        BtnExpandAllTray.PointerReleased += (_, _) =>
        {
            _isExpandAllPressed = false;
            UpdateExpandAllTrayArrowBrush();
        };
        BtnExpandAllTray.PointerCanceled += (_, _) =>
        {
            _isExpandAllHovered = false;
            _isExpandAllPressed = false;
            UpdateExpandAllTrayArrowBrush();
        };
        BtnExpandAllTray.PointerCaptureLost += (_, _) =>
        {
            _isExpandAllPressed = false;
            UpdateExpandAllTrayArrowBrush();
        };
        UpdateExpandAllTrayArrowBrush();
    }

    private void UpdateExpandAllTrayArrowBrush()
    {
        IconExpandAllTrayPath.Stroke = (_isExpandAllHovered || _isExpandAllPressed)
            ? ThemeManager.GetBrush("SecondaryTrayTextHoverBrush", Color.FromArgb(255, 15, 23, 42))
            : ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
    }

    public void ToggleOrShowAt(int screenX, int screenY)
    {
        if (App.Current.IsExiting) return;

        if (_appWindow.IsVisible)
        {
            HideFlyout();
            return;
        }

        if (Environment.TickCount64 - _lastDeactivatedTick < 160)
            return;

        var anchorPt = new NativeMethods.POINT { X = screenX, Y = screenY };
        _lastAnchorPt = anchorPt;
        _hasAcquiredFocus = false;
        _shownAtTick = Environment.TickCount64;
        RefreshView();
        LocalizationService.ApplyToVisualTree(RootLayout);

        if (!_firstActivatedDone)
        {
            _firstActivatedDone = true;
            Activate();
        }

        bool fromBottom = PositionNearAnchor(anchorPt);
        _appWindow.Show();
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(_hwnd);
        _outsideClickTimer.Start();

        InteractionMotionHelper.AnimateFlyoutEntrance(RootLayout, fromBottom: fromBottom);
        if (TrayMicroActivePanel.Visibility == Visibility.Visible && TrayMicroSlotsGrid.Children.Count > 0)
        {
            InteractionMotionHelper.AnimateStaggeredItems(TrayMicroSlotsGrid.Children, maxItems: 6, stepMs: 20);
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                PositionNearAnchor(_lastAnchorPt);
                BtnQuickSlide.Focus(FocusState.Programmatic);
            }
        });
    }

    public void HideFlyout()
    {
        _outsideClickTimer.Stop();
        InteractionMotionHelper.ResetTactileState(BtnQuickSlide);
        InteractionMotionHelper.ResetTactileState(BtnPauseToggle);
        InteractionMotionHelper.ResetTactileState(BtnQuickRestore);
        InteractionMotionHelper.ResetTactileState(BtnQuickWorkspace);
        InteractionMotionHelper.ResetTactileState(BtnTrayTheme);
        InteractionMotionHelper.ResetTactileState(BtnExpandAllTray);
        _isExpandAllHovered = false;
        _isExpandAllPressed = false;
        UpdateExpandAllTrayArrowBrush();
        InteractionMotionHelper.ResetTactileState(BtnTrayHotkeys);
        InteractionMotionHelper.ResetTactileState(BtnTrayExit);
        if (_appWindow.IsVisible)
        {
            _appWindow.Hide();
        }
    }

    public void CloseForReal()
    {
        _outsideClickTimer.Stop();
        _allowRealClose = true;
        App.Current.UiStateChanged -= OnGlobalStateChanged;
        SystemTrayManager.HiddenStateChanged -= OnGlobalStateChanged;
        Close();
    }

    private void OnOutsideClickWatchTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_appWindow.IsVisible)
        {
            _outsideClickTimer.Stop();
            return;
        }
        if (_contextMenuOpen || Environment.TickCount64 - _shownAtTick < 220)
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

        if (_contextMenuOpen || !_hasAcquiredFocus || Environment.TickCount64 - _shownAtTick < 300)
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

    private void OnGlobalStateChanged()
    {
        if (!_appWindow.IsVisible) return;
        DispatcherQueue.TryEnqueue(RefreshView);
    }

    private bool PositionNearAnchor(NativeMethods.POINT pt)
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
                RootLayout.Measure(new Size(FlyoutDipWidth, 800));
                measuredDipH = RootLayout.DesiredSize.Height;
            }
            catch { }
            if (measuredDipH < 200)
                measuredDipH = 390;

            int physW = (int)Math.Round(FlyoutDipWidth * scale);
            int physH = (int)Math.Round((measuredDipH + 2) * scale);
            int gap = (int)Math.Round(10 * scale);

            var areaInfo = NativeMethods.GetWorkAreaFromPoint(pt);
            if (areaInfo == null)
            {
                _appWindow.Resize(new SizeInt32(physW, physH));
                return true;
            }

            var (work, mon) = areaInfo.Value;
            physW = Math.Min(physW, Math.Max(220, work.Width - gap * 2));
            physH = Math.Min(physH, Math.Max(220, work.Height - gap * 2));

            int leftInset = Math.Max(0, work.Left - mon.Left);
            int rightInset = Math.Max(0, mon.Right - work.Right);
            int topInset = Math.Max(0, work.Top - mon.Top);
            int bottomInset = Math.Max(0, mon.Bottom - work.Bottom);
            int maxInset = Math.Max(Math.Max(leftInset, rightInset), Math.Max(topInset, bottomInset));

            int x;
            int y;
            bool fromBottom;

            if (maxInset >= 8)
            {
                if (leftInset == maxInset)
                {
                    x = work.Left + gap;
                    y = pt.Y - physH / 2;
                    fromBottom = false;
                }
                else if (rightInset == maxInset)
                {
                    x = work.Right - physW - gap;
                    y = pt.Y - physH / 2;
                    fromBottom = false;
                }
                else if (topInset == maxInset)
                {
                    x = pt.X - physW / 2;
                    y = work.Top + gap;
                    fromBottom = false;
                }
                else
                {
                    x = pt.X - physW / 2;
                    y = work.Bottom - physH - gap;
                    fromBottom = true;
                }
            }
            else
            {
                int dLeft = Math.Abs(pt.X - mon.Left);
                int dRight = Math.Abs(mon.Right - pt.X);
                int dTop = Math.Abs(pt.Y - mon.Top);
                int dBottom = Math.Abs(mon.Bottom - pt.Y);
                int minEdge = Math.Min(Math.Min(dLeft, dRight), Math.Min(dTop, dBottom));

                if (minEdge == dLeft && dLeft < dTop && dLeft < dBottom)
                {
                    x = work.Left + gap;
                    y = pt.Y - physH / 2;
                    fromBottom = false;
                }
                else if (minEdge == dRight && dRight < dTop && dRight < dBottom)
                {
                    x = work.Right - physW - gap;
                    y = pt.Y - physH / 2;
                    fromBottom = false;
                }
                else if (pt.Y < mon.Top + mon.Height / 2)
                {
                    x = pt.X - physW / 2;
                    y = work.Top + gap;
                    fromBottom = false;
                }
                else
                {
                    x = pt.X - physW / 2;
                    y = work.Bottom - physH - gap;
                    fromBottom = true;
                }
            }

            x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - physW - gap));
            y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - physH - gap));

            _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
            return fromBottom;
        }
        finally
        {
            _isPositioning = false;
        }
    }

    private void OnSwitchLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts)
        {
            VisualStateManager.GoToState(ts, ts.IsOn ? "On" : "Off", useTransitions: false);
        }
    }

    public void RefreshView()
    {
        _suppressEvents = true;
        try
        {
            var app = App.Current;
            var cfg = app.Config;
            var ctrl = app.Controller;

            bool highContrast = ThemeManager.IsHighContrast();
            bool paused = ctrl.IsPaused;
            var resident = SystemTrayManager.GetResidentMonitorSummary(cfg.TrayDeepHide);
            bool hasMissingResident = resident.Enabled && resident.MissingDisplayNames.Count > 0;

            if (paused)
            {
                StatusIndicatorDot.Background = highContrast
                    ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0))
                    : s_pausedAmberDot;
                TxtTrayStatus.Text = LocalizationService.Tr("已暂停 · 窗口停泊保护", "Paused · Window Dock Protection");
            }
            else if (hasMissingResident)
            {
                StatusIndicatorDot.Background = highContrast
                    ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0))
                    : s_pausedAmberDot;
                TxtTrayStatus.Text = LocalizationService.Tr(
                    $"运行中 · {ctrl.DockedCount} 贴边 · {resident.MissingDisplayNames.Count} 未启动",
                    $"Running · {ctrl.DockedCount} docked · {resident.MissingDisplayNames.Count} offline");
            }
            else
            {
                StatusIndicatorDot.Background = highContrast
                    ? ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 26, 235, 255))
                    : s_activeGreenDot;
                TxtTrayStatus.Text = LocalizationService.Tr(
                    $"运行中 · {ctrl.DockedCount} 贴边",
                    $"Running · {ctrl.DockedCount} docked");
            }

            var inkSecondary = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
            BtnPauseToggle.ClearValue(Control.BackgroundProperty);
            BtnPauseToggle.ClearValue(Control.BorderBrushProperty);
            BtnPauseToggle.ClearValue(Control.ForegroundProperty);
            if (paused)
            {
                if (RootLayout.Resources.TryGetValue("TrayPausedMenuRowButtonStyle", out object? amberObj) &&
                    amberObj is Style amberStyle)
                {
                    BtnPauseToggle.Style = amberStyle;
                }
                if (highContrast)
                {
                    BtnPauseToggle.BorderBrush = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0));
                }
                IconPausePath.Fill = highContrast
                    ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0))
                    : s_amberFg;
                TxtPauseToggle.FontFamily = SettingsUiKit.FontMedium;
                TxtPauseBadge.Text = LocalizationService.Tr("已暂停", "Paused");
                TxtPauseBadge.Visibility = Visibility.Visible;
            }
            else
            {
                if (RootLayout.Resources.TryGetValue("TrayMenuRowButtonStyle", out object? menuObj) &&
                    menuObj is Style menuStyle)
                {
                    BtnPauseToggle.Style = menuStyle;
                }
                IconPausePath.Fill = inkSecondary;
                TxtPauseToggle.FontFamily = SettingsUiKit.FontRegular;
                TxtPauseBadge.Visibility = Visibility.Collapsed;
            }
            IconPausePath.Data = paused ? s_playGeometry : s_pauseGeometry;
            string pauseText = paused
                ? LocalizationService.Tr("恢复自动贴边", "Resume Auto-Dock")
                : LocalizationService.Tr("暂停自动贴边", "Pause Auto-Dock");
            TxtPauseToggle.Text = pauseText;

            string slideHotkey = (cfg.Hotkeys.ToggleSlide ?? string.Empty).Trim();
            TxtQuickSlideHotkey.Text = slideHotkey;
            TxtQuickSlideHotkey.Visibility = string.IsNullOrEmpty(slideHotkey)
                ? Visibility.Collapsed
                : Visibility.Visible;

            AutomationProperties.SetName(BtnTrayTheme, LocalizationService.Tr("主题外观", "Appearance"));
            AutomationProperties.SetName(BtnQuickSlide, LocalizationService.Tr("呼出 / 收起贴边窗口", "Slide Out / Hide Windows"));
            AutomationProperties.SetName(BtnPauseToggle, pauseText);
            AutomationProperties.SetName(BtnQuickRestore, LocalizationService.Tr("一键还原全部隐藏", "Restore All Hidden"));
            AutomationProperties.SetName(BtnQuickWorkspace, LocalizationService.Tr("主工作台", "Workspace"));
            AutomationProperties.SetName(BtnExpandAllTray, LocalizationService.Tr("展开全部", "Expand All"));
            AutomationProperties.SetName(BtnPrefBookmark, LocalizationService.Tr("书签外观与交互", "Bookmarks & Lyrics"));
            AutomationProperties.SetName(BtnPrefPinBorder, LocalizationService.Tr("置顶窗口高亮", "Topmost Window Border"));
            AutomationProperties.SetName(BtnPrefNotifyHistory, LocalizationService.Tr("通知消息记录", "Notification History"));
            AutomationProperties.SetName(TglTrayFullscreen, LocalizationService.Tr("全屏自动隐藏", "Hide on Fullscreen"));
            AutomationProperties.SetName(BtnTrayHotkeys, LocalizationService.Tr("快捷键设置", "Global Hotkeys"));
            AutomationProperties.SetName(BtnTrayExit, LocalizationService.Tr("退出并还原", "Quit & Restore"));

            ToolTipService.SetToolTip(BtnPauseToggle, paused
                ? LocalizationService.Tr("当前已暂停自动贴边保护，点击恢复运行", "Edge docking is paused · Click to resume")
                : LocalizationService.Tr("暂停自动贴边隐藏与唤醒（不会关闭任何窗口）", "Temporarily pause edge auto-hide (windows stay open)"));
            ToolTipService.SetToolTip(BtnQuickSlide, string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleSlide)
                ? LocalizationService.Tr("呼出或收起所有已贴边的窗口", "Slide out or hide all docked windows")
                : LocalizationService.Tr(
                    $"呼出或收起所有已贴边的窗口 ({cfg.Hotkeys.ToggleSlide})",
                    $"Slide out or hide all docked windows ({cfg.Hotkeys.ToggleSlide})"));

            RefreshMicroTraySection(cfg);

            TxtTrayBookmarkSummary.Text = cfg.Bookmark.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread
                ? (cfg.Bookmark.LuminousDisplayMode == LuminousDisplayMode.EdgeSliver
                    ? LocalizationService.Tr("独立书签 · 细条", "Individual · Strip")
                    : LocalizationService.Tr("独立书签", "Individual Tabs"))
                : LocalizationService.Tr("多窗底座", "Multi-App Dock");

            if (cfg.PinBorder.Enabled)
            {
                var (pr, pg, pb) = PinBorderSettings.ParseRgb(cfg.PinBorder.ColorHex);
                TrayPinColorDot.Background = new SolidColorBrush(Color.FromArgb(255, pr, pg, pb));
                TxtTrayBorderSummary.Text = $"{cfg.PinBorder.Thickness}px";
            }
            else
            {
                TrayPinColorDot.Background = s_disabledDot;
                TxtTrayBorderSummary.Text = LocalizationService.Tr("已关闭", "Off");
            }

            if (TglTrayFullscreen.IsOn != cfg.BlockOnFullscreen)
                TglTrayFullscreen.IsOn = cfg.BlockOnFullscreen;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RefreshMicroTraySection(AppConfig cfg)
    {
        var items = SystemTrayManager.GetSecondaryTrayItemsStatic(cfg.TrayDeepHide);
        bool locked = cfg.TrayDeepHide.IsProtected && !App.Current.IsSecondaryTraySessionUnlocked;

        if (items.Count == 0)
        {
            _lastMicroTraySignature = string.Empty;
            TrayMicroActivePanel.Visibility = Visibility.Collapsed;
            BtnMicroFallbackRow.Visibility = Visibility.Visible;
            string emptyLabel = LocalizationService.Tr("暂无已收纳托盘 · 点击管理", "No hidden tray icons · Click to manage");
            TxtMicroFallbackLabel.Text = emptyLabel;
            AutomationProperties.SetName(BtnMicroFallbackRow, emptyLabel);
            return;
        }

        if (locked)
        {
            _lastMicroTraySignature = string.Empty;
            TrayMicroActivePanel.Visibility = Visibility.Collapsed;
            BtnMicroFallbackRow.Visibility = Visibility.Visible;
            string lockedLabel = LocalizationService.Tr(
                $"已加密收纳 {items.Count} 个托盘图标 · 点击解锁展开",
                $"{items.Count} tray icon(s) locked · Click to unlock");
            TxtMicroFallbackLabel.Text = lockedLabel;
            AutomationProperties.SetName(BtnMicroFallbackRow, lockedLabel);
            return;
        }

        BtnMicroFallbackRow.Visibility = Visibility.Collapsed;
        TrayMicroActivePanel.Visibility = Visibility.Visible;
        TxtMicroTrayHeader.Text = LocalizationService.Tr($"已收纳系统托盘 ({items.Count})", $"Hidden System Tray ({items.Count})");

        int showCount = items.Count > 6 ? 5 : items.Count;
        string signature = BuildMicroTraySignature(items, showCount);
        if (string.Equals(_lastMicroTraySignature, signature, StringComparison.Ordinal) &&
            TrayMicroSlotsGrid.Children.Count > 0)
        {
            return;
        }
        _lastMicroTraySignature = signature;

        TrayMicroSlotsGrid.Children.Clear();
        TrayMicroSlotsGrid.ColumnDefinitions.Clear();
        for (int c = 0; c < 6; c++)
        {
            TrayMicroSlotsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < showCount; i++)
        {
            var slot = BuildMicroSlot(items[i]);
            Grid.SetColumn(slot, i);
            TrayMicroSlotsGrid.Children.Add(slot);
        }

        if (items.Count > 6)
        {
            var moreBtn = BuildMoreOverflowSlot(items.Count - 5);
            Grid.SetColumn(moreBtn, 5);
            TrayMicroSlotsGrid.Children.Add(moreBtn);
        }
    }

    private static string BuildMicroTraySignature(IReadOnlyList<SecondaryTrayItem> items, int showCount)
    {
        var sb = new System.Text.StringBuilder(128);
        sb.Append((int)LocalizationService.CurrentLanguage)
          .Append('|')
          .Append(ThemeManager.IsHighContrast() ? 'H' : 'N')
          .Append('|')
          .Append(items.Count)
          .Append('|');
        for (int i = 0; i < showCount; i++)
        {
            var it = items[i];
            sb.Append(it.ProcessName)
              .Append(':')
              .Append(it.DisplayName)
              .Append(':')
              .Append(it.IsRunning ? '1' : '0')
              .Append(it.IsTemporarilyReleased ? 'R' : 'H')
              .Append(it.IconBgra?.Length ?? 0)
              .Append(';');
        }
        return sb.ToString();
    }

    private Button BuildMicroSlot(SecondaryTrayItem item)
    {
        var style = RootLayout.Resources.TryGetValue("TrayMicroSlotButtonStyle", out object? styleObj) && styleObj is Style slotStyle
            ? slotStyle
            : null;

        var slotBtn = new Button
        {
            Style = style,
            BorderBrush = ThemeManager.IsHighContrast()
                ? ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255))
                : s_transparentBrush,
            Opacity = item.IsRunning ? 1.0 : 0.48
        };

        var root = new Grid { IsHitTestVisible = false };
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
            root.Children.Add(img);
        }
        else
        {
            string letter = string.IsNullOrWhiteSpace(item.DisplayName) ? "?" : item.DisplayName[..1].ToUpperInvariant();
            root.Children.Add(new TextBlock
            {
                Text = letter,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            });
        }

        if (!item.IsRunning || item.IsTemporarilyReleased)
        {
            root.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = ThemeManager.IsHighContrast()
                    ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 255, 255, 0))
                    : s_pausedAmberDot,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 4, 4),
                IsHitTestVisible = false
            });
        }

        slotBtn.Content = root;

        string accessibleName = item.IsRunning
            ? (item.IsTemporarilyReleased
                ? LocalizationService.Tr($"{item.DisplayName}（已临时放回）", $"{item.DisplayName} (Temporarily shown)")
                : item.DisplayName)
            : LocalizationService.Tr($"{item.DisplayName}（未运行，点击启动）", $"{item.DisplayName} (Offline, click to launch)");
        AutomationProperties.SetName(slotBtn, accessibleName);

        ToolTipService.SetToolTip(slotBtn, item.IsRunning
            ? LocalizationService.Tr($"{item.DisplayName} · 左键唤窗 / 右键菜单 / 中键更多", $"{item.DisplayName} · Left: Open / Right: Menu / Middle: More")
            : LocalizationService.Tr($"{item.DisplayName}（未运行 · 点击启动）", $"{item.DisplayName} (Offline · Click to launch)"));
        ToolTipService.SetPlacement(slotBtn, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
        InteractionMotionHelper.AttachTactilePressFeedback(slotBtn, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        slotBtn.Click += (_, _) =>
        {
            App.Current.TrayActionService.ExecuteLeftClick(item, HideFlyout);
        };

        slotBtn.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Application ||
                (e.Key == VirtualKey.F10 && NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)))
            {
                e.Handled = true;
                App.Current.TrayActionService.ShowMiddleClickMenu(
                    item,
                    slotBtn,
                    open => _contextMenuOpen = open,
                    HideFlyout);
            }
        };

        slotBtn.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler((_, e) =>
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
            }),
            handledEventsToo: true);

        return slotBtn;
    }

    private Button BuildMoreOverflowSlot(int remainCount)
    {
        var style = RootLayout.Resources.TryGetValue("TrayMicroSlotButtonStyle", out object? styleObj) && styleObj is Style slotStyle
            ? slotStyle
            : null;

        var moreBtn = new Button
        {
            Style = style,
            BorderBrush = ThemeManager.IsHighContrast()
                ? ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255))
                : s_transparentBrush,
            Content = new TextBlock
            {
                Text = $"+{remainCount}",
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            }
        };

        string tip = LocalizationService.Tr($"展开全部已收纳图标（还有 {remainCount} 项）", $"Expand all hidden tray icons (+{remainCount} more)");
        AutomationProperties.SetName(moreBtn, tip);
        ToolTipService.SetToolTip(moreBtn, LocalizationService.Tr("展开全部已收纳图标", "Expand all hidden tray icons"));
        ToolTipService.SetPlacement(moreBtn, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
        InteractionMotionHelper.AttachTactilePressFeedback(moreBtn, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        moreBtn.Click += OnExpandAllTrayClick;
        return moreBtn;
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

    private static Geometry CreatePauseOrPlayGeometry(bool paused)
    {
        var pathData = paused
            ? "M4.5,3 L12.5,8 L4.5,13 Z"
            : "M4.5,3 L6.5,3 L6.5,13 L4.5,13 Z M9.5,3 L11.5,3 L11.5,13 L9.5,13 Z";
        return (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), pathData);
    }

    private async void OnExpandAllTrayClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        await App.Current.OpenSecondaryTrayAtCursorOrIconAsync(_lastAnchorPt.X, _lastAnchorPt.Y);
    }

    private async void OnMicroFallbackRowClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        var items = SystemTrayManager.GetSecondaryTrayItemsStatic(App.Current.Config.TrayDeepHide);
        if (items.Count == 0)
        {
            await App.Current.OpenTrayManagerAsync();
        }
        else
        {
            await App.Current.OpenSecondaryTrayAtCursorOrIconAsync(_lastAnchorPt.X, _lastAnchorPt.Y);
        }
    }

    private void OnPauseToggleClick(object sender, RoutedEventArgs e)
    {
        App.Current.Controller.TogglePause();
        RefreshView();
    }

    private void OnQuickSlideClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.Controller.ToggleSlideManual();
    }

    private void OnOpenWorkspaceClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.ShowMainWindow();
    }

    private async void OnRestoreAllHiddenClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        await App.Current.RestoreAllHiddenItemsAsync();
    }

    private void OnFullscreenToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        App.Current.SetFullscreenBlock(TglTrayFullscreen.IsOn);
    }

    private void OnOpenEdgeBookmarkSettingsClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenBookmarkSettingsDialogFromTray();
    }

    private void OnOpenPinBorderSettingsClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenPinBorderDialogFromTray();
    }

    private void OnOpenNotificationHistoryClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenNotificationHistoryFromTray();
    }

    private void OnOpenPersonalizationClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenPersonalizationDialogFromTray();
    }

    private void OnOpenHotkeysClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenHotkeysDialogFromTray();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.ExitCleanly();
    }
}
