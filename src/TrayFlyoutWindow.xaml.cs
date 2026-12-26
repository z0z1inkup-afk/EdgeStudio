using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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
    private const int FlyoutDipWidth = 344;
    private static readonly bool s_isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;

    private bool _allowRealClose;
    private bool _suppressEvents;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private bool _contextMenuOpen;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;
    private string _lastMicroTraySignature = string.Empty;

    private static readonly SolidColorBrush s_activeGreenDot = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_pausedAmberDot = new(Color.FromArgb(255, 245, 158, 11));
    private static readonly SolidColorBrush s_amberBg = new(Color.FromArgb(30, 245, 158, 11));
    private static readonly SolidColorBrush s_amberBorder = new(Color.FromArgb(140, 245, 158, 11));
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
        InteractionMotionHelper.AttachTactilePressFeedback(BtnTrayHotkeys, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnTrayExit, hoverScale: 1.0f, pressScale: 0.97f, ownerWindow: this);

        _outsideClickTimer = DispatcherQueue.CreateTimer();
        _outsideClickTimer.Interval = TimeSpan.FromMilliseconds(40);
        _outsideClickTimer.Tick += OnOutsideClickWatchTick;

        _appWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
        RootLayout.Loaded += (_, _) =>
        {
            if (_appWindow.IsVisible)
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
        int margin = (int)Math.Round(10 * scale);

        var areaInfo = NativeMethods.GetWorkAreaFromPoint(pt);
        if (areaInfo == null)
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
            return true;
        }

        var (work, mon) = areaInfo.Value;
        physH = Math.Min(physH, Math.Max(260, work.Height - margin * 2));

        int x = pt.X - physW / 2;
        x = Math.Clamp(x, work.Left + margin, Math.Max(work.Left + margin, work.Right - physW - margin));

        bool fromBottom = pt.Y >= mon.Top + mon.Height / 2;
        int y = fromBottom
            ? work.Bottom - physH - margin
            : work.Top + margin;
        y = Math.Clamp(y, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - physH - margin));

        _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
        return fromBottom;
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

            bool paused = ctrl.IsPaused;
            var resident = SystemTrayManager.GetResidentMonitorSummary(cfg.TrayDeepHide);
            bool hasMissingResident = resident.Enabled && resident.MissingDisplayNames.Count > 0;

            if (paused)
            {
                StatusIndicatorDot.Background = s_pausedAmberDot;
                TxtTrayStatus.Text = LocalizationService.Tr("已暂停 · 窗口停泊保护", "Paused · Window Dock Protection");
            }
            else if (hasMissingResident)
            {
                StatusIndicatorDot.Background = s_pausedAmberDot;
                TxtTrayStatus.Text = LocalizationService.Tr(
                    $"运行中 · {ctrl.DockedCount} 贴边 · {resident.MissingDisplayNames.Count} 未启动",
                    $"Running · {ctrl.DockedCount} docked · {resident.MissingDisplayNames.Count} offline");
            }
            else
            {
                StatusIndicatorDot.Background = s_activeGreenDot;
                TxtTrayStatus.Text = LocalizationService.Tr(
                    $"运行中 · {ctrl.DockedCount} 贴边",
                    $"Running · {ctrl.DockedCount} docked");
            }

            // 暂停胶囊态联动：常规态释放本地值让 SecondarySoftButtonStyle 无闪烁模板 100% 接管
            var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
            if (paused)
            {
                BtnPauseToggle.Background = s_amberBg;
                BtnPauseToggle.BorderBrush = s_amberBorder;
                BtnPauseToggle.Foreground = s_amberFg;
                IconPausePath.Fill = s_amberFg;
                TxtPauseToggle.FontFamily = SettingsUiKit.FontMedium;
            }
            else
            {
                BtnPauseToggle.ClearValue(Control.BackgroundProperty);
                BtnPauseToggle.ClearValue(Control.BorderBrushProperty);
                BtnPauseToggle.ClearValue(Control.ForegroundProperty);
                IconPausePath.Fill = inkPrimary;
                TxtPauseToggle.FontFamily = SettingsUiKit.FontRegular;
            }
            IconPausePath.Data = paused ? s_playGeometry : s_pauseGeometry;
            TxtPauseToggle.Text = paused
                ? LocalizationService.Tr("恢复引擎", "Resume")
                : LocalizationService.Tr("暂停引擎", "Pause");

            ToolTipService.SetToolTip(BtnPauseToggle, paused
                ? LocalizationService.Tr("当前已暂停自动贴边保护，点击恢复运行", "Edge docking is paused · Click to resume")
                : LocalizationService.Tr("暂停自动贴边隐藏与唤醒（不会关闭任何窗口）", "Temporarily pause edge auto-hide (windows stay open)"));
            ToolTipService.SetToolTip(BtnQuickSlide, string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleSlide)
                ? LocalizationService.Tr("呼出或收起所有已贴边的窗口", "Slide out or hide all docked windows")
                : LocalizationService.Tr(
                    $"呼出或收起所有已贴边的窗口 ({cfg.Hotkeys.ToggleSlide})",
                    $"Slide out or hide all docked windows ({cfg.Hotkeys.ToggleSlide})"));

            // 已收纳系统托盘微舱
            RefreshMicroTraySection(cfg);

            // 3 行单控件设置卡
            TxtTrayBookmarkSummary.Text = cfg.Bookmark.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread
                ? (cfg.Bookmark.LuminousDisplayMode == LuminousDisplayMode.ExpandedList
                    ? LocalizationService.Tr("常驻罗列", "Always Listed")
                    : LocalizationService.Tr("彩色细条", "Color Strip"))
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
            TxtMicroFallbackLabel.Text = LocalizationService.Tr("暂无已收纳托盘 · 点击管理", "No hidden tray icons · Click to manage");
            return;
        }

        if (locked)
        {
            _lastMicroTraySignature = string.Empty;
            TrayMicroActivePanel.Visibility = Visibility.Collapsed;
            BtnMicroFallbackRow.Visibility = Visibility.Visible;
            TxtMicroFallbackLabel.Text = LocalizationService.Tr(
                $"已加密收纳 {items.Count} 个托盘图标 · 点击解锁展开",
                $"{items.Count} tray icon(s) locked · Click to unlock");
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
        sb.Append((int)LocalizationService.CurrentLanguage).Append('|').Append(items.Count).Append('|');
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

    private InteractiveBorder BuildMicroSlot(SecondaryTrayItem item)
    {
        var subtle = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var hover = ThemeManager.GetBrush("SubtleHoverBgBrush", Color.FromArgb(255, 223, 230, 239));
        var pressed = ThemeManager.GetBrush("SubtlePressedBgBrush", Color.FromArgb(255, 210, 220, 232));
        var border = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var hoverBorder = ThemeManager.GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));

        var cell = new InteractiveBorder
        {
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = subtle,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) },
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
                IsHitTestVisible = false,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
            });
        }

        if (!item.IsRunning || item.IsTemporarilyReleased)
        {
            root.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = s_pausedAmberDot,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 4, 4),
                IsHitTestVisible = false
            });
        }

        cell.Child = root;
        ToolTipService.SetToolTip(cell, item.IsRunning
            ? LocalizationService.Tr($"{item.DisplayName} · 左键唤窗 / 右键菜单 / 中键更多", $"{item.DisplayName} · Left: Open / Right: Menu / Middle: More")
            : LocalizationService.Tr($"{item.DisplayName}（未运行 · 点击一键启动）", $"{item.DisplayName} (Offline · Click to launch)"));
        InteractionMotionHelper.AttachTactilePressFeedback(cell, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        bool hovered = false;
        cell.PointerEntered += (_, _) =>
        {
            hovered = true;
            cell.Background = hover;
            cell.BorderBrush = hoverBorder;
        };
        cell.PointerExited += (_, _) =>
        {
            hovered = false;
            cell.Background = subtle;
            cell.BorderBrush = border;
        };
        cell.PointerCanceled += (_, _) =>
        {
            hovered = false;
            cell.Background = subtle;
            cell.BorderBrush = border;
        };
        cell.PointerCaptureLost += (_, _) =>
        {
            cell.Background = hovered ? hover : subtle;
            cell.BorderBrush = hovered ? hoverBorder : border;
        };
        cell.PointerReleased += (_, _) =>
        {
            cell.Background = hovered ? hover : subtle;
            cell.BorderBrush = hovered ? hoverBorder : border;
        };
        cell.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            cell.Background = pressed;
            var props = e.GetCurrentPoint(cell).Properties;
            if (props.IsMiddleButtonPressed ||
                (props.IsRightButtonPressed && NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)))
            {
                App.Current.TrayActionService.ShowMiddleClickMenu(
                    item,
                    cell,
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

        return cell;
    }

    private InteractiveBorder BuildMoreOverflowSlot(int remainCount)
    {
        var subtle = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var hover = ThemeManager.GetBrush("SubtleHoverBgBrush", Color.FromArgb(255, 223, 230, 239));
        var pressed = ThemeManager.GetBrush("SubtlePressedBgBrush", Color.FromArgb(255, 210, 220, 232));
        var border = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var hoverBorder = ThemeManager.GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));

        var cell = new InteractiveBorder
        {
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = subtle,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) },
            Child = new TextBlock
            {
                Text = $"+{remainCount}",
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            }
        };
        ToolTipService.SetToolTip(cell, "展开全部已收纳的系统托盘图标");
        InteractionMotionHelper.AttachTactilePressFeedback(cell, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        bool hovered = false;
        cell.PointerEntered += (_, _) => { hovered = true; cell.Background = hover; cell.BorderBrush = hoverBorder; };
        cell.PointerExited += (_, _) => { hovered = false; cell.Background = subtle; cell.BorderBrush = border; };
        cell.PointerCanceled += (_, _) => { hovered = false; cell.Background = subtle; cell.BorderBrush = border; };
        cell.PointerCaptureLost += (_, _) => { cell.Background = hovered ? hover : subtle; cell.BorderBrush = hovered ? hoverBorder : border; };
        cell.PointerReleased += (_, _) => { cell.Background = hovered ? hover : subtle; cell.BorderBrush = hovered ? hoverBorder : border; };
        cell.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            cell.Background = pressed;
            OnExpandAllTrayClick(cell, new RoutedEventArgs());
        };
        return cell;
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
