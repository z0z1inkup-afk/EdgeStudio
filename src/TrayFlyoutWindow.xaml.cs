using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace SteamEdgeHide;

public sealed partial class TrayFlyoutWindow : Window
{
    private const int FlyoutDipWidth = 356;

    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;

    private bool _allowRealClose;
    private bool _suppressEvents;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;

    private static SolidColorBrush s_inkBrush => ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_textInkBrush => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_whiteBrush => ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255));
    private static SolidColorBrush s_softBgBrush => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
    private static SolidColorBrush s_borderBrush => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231));
    private static readonly SolidColorBrush s_activeGreenDot = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_pausedAmberDot = new(Color.FromArgb(255, 245, 158, 11));
    private static readonly SolidColorBrush s_starActiveBrush = new(Color.FromArgb(255, 245, 158, 11));
    private static SolidColorBrush s_starIdleBrush => ThemeManager.GetBrush("InkSubtleBrush", Color.FromArgb(255, 161, 161, 170));
    private static SolidColorBrush s_softDividerBrush => ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 241, 242, 244));
    private readonly Dictionary<string, (FrameworkElement Row, Button Btn, FontIcon Icon)> _trayPrefMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Border[] _trayDividers = Enumerable.Range(0, 8)
        .Select(_ => new Border { Height = 1, Background = s_softDividerBrush })
        .ToArray();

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

        ApplyCurrentTheme();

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

        _trayPrefMap[PreferenceKeys.AutoStart] = (TrayRowAutoStart, TrayStarBtnAutoStart, TrayStarIconAutoStart);
        _trayPrefMap[PreferenceKeys.Fullscreen] = (TrayRowFullscreen, TrayStarBtnFullscreen, TrayStarIconFullscreen);
        _trayPrefMap[PreferenceKeys.DesktopDbl] = (TrayRowDesktopDbl, TrayStarBtnDesktopDbl, TrayStarIconDesktopDbl);
        _trayPrefMap[PreferenceKeys.PinBorder] = (TrayRowPinBorder, TrayStarBtnPinBorder, TrayStarIconPinBorder);
        _trayPrefMap[PreferenceKeys.EdgeBookmark] = (TrayRowEdgeBookmark, TrayStarBtnEdgeBookmark, TrayStarIconEdgeBookmark);
        _trayPrefMap[PreferenceKeys.Personalization] = (TrayRowPersonalization, TrayStarBtnPersonalization, TrayStarIconPersonalization);
        _trayPrefMap[PreferenceKeys.GlobalSpacing] = (TrayRowGlobalSpacing, TrayStarBtnGlobalSpacing, TrayStarIconGlobalSpacing);
        _trayPrefMap[PreferenceKeys.TrayDeepHide] = (TrayRowTrayDeepHide, TrayStarBtnTrayDeepHide, TrayStarIconTrayDeepHide);
        _trayPrefMap[PreferenceKeys.HideTray] = (TrayRowHideTray, TrayStarBtnHideTray, TrayStarIconHideTray);

        App.Current.UiStateChanged += OnGlobalStateChanged;
        RefreshView();
    }

    public void ApplyCurrentTheme()
    {
        ThemeManager.ApplyToWindow(this, _hwnd, _appWindow, App.Current.Config.Personalization, customizeTitleBar: false);
    }

    public void ToggleOrShowAt(int screenX, int screenY)
    {
        if (App.Current.IsExiting)
            return;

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

        if (!_firstActivatedDone)
        {
            _firstActivatedDone = true;
            Activate();
        }

        PositionNearAnchor(anchorPt);
        _appWindow.Show();
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(_hwnd);
        _outsideClickTimer.Start();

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
        Close();
    }

    private void OnOutsideClickWatchTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_appWindow.IsVisible)
        {
            _outsideClickTimer.Stop();
            return;
        }

        if (Environment.TickCount64 - _shownAtTick < 220)
            return;

        bool mousePressed = NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) ||
                            NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON);
        if (!mousePressed)
            return;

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

        if (!_hasAcquiredFocus || Environment.TickCount64 - _shownAtTick < 300)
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

    private void PositionNearAnchor(NativeMethods.POINT pt)
    {
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        double measuredDipH = 0;
        try
        {
            RootLayout.Measure(new Size(FlyoutDipWidth, 1200));
            measuredDipH = RootLayout.DesiredSize.Height;
        }
        catch
        {
            // Fallback before initial visual tree pass
        }
        if (measuredDipH < 200)
            measuredDipH = 524;

        int physW = (int)Math.Round(FlyoutDipWidth * scale);
        int physH = (int)Math.Round((measuredDipH + 2) * scale);
        int margin = (int)Math.Round(10 * scale);

        var areaInfo = NativeMethods.GetWorkAreaFromPoint(pt);
        if (areaInfo == null)
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
            return;
        }

        var (work, mon) = areaInfo.Value;
        physH = Math.Min(physH, Math.Max(260, work.Height - margin * 2));

        int x = pt.X - physW / 2;
        x = Math.Clamp(x, work.Left + margin, Math.Max(work.Left + margin, work.Right - physW - margin));

        int y;
        int midY = mon.Top + mon.Height / 2;
        if (pt.Y >= midY)
        {
            // Bottom taskbar: float cleanly above work area bottom
            y = work.Bottom - physH - margin;
        }
        else
        {
            // Top taskbar: float cleanly below work area top
            y = work.Top + margin;
        }
        y = Math.Clamp(y, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - physH - margin));

        _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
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

            TxtTrayStatus.Text = ctrl.GetStatusDescription();
            bool paused = ctrl.IsPaused;
            StatusIndicatorDot.Background = paused ? s_pausedAmberDot : s_activeGreenDot;
            IconPauseToggle.Glyph = paused ? "\uE768" : "\uE769";
            TxtPauseToggle.Text = paused ? "恢复运行" : "暂停引擎";
            BtnPauseToggle.Background = paused ? s_inkBrush : s_softBgBrush;
            BtnPauseToggle.Foreground = paused ? s_whiteBrush : s_textInkBrush;
            BtnPauseToggle.BorderBrush = paused ? s_inkBrush : s_borderBrush;

            TxtQuickSlideLabel.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleSlide)
                ? "呼出 / 收起"
                : $"呼出/收起 ({cfg.Hotkeys.ToggleSlide})";

            bool autoStart = app.IsAutoStartEnabled();
            if (TglTrayAutoStart.IsOn != autoStart) TglTrayAutoStart.IsOn = autoStart;
            if (TglTrayFullscreen.IsOn != cfg.BlockOnFullscreen) TglTrayFullscreen.IsOn = cfg.BlockOnFullscreen;
            if (TglTrayDesktopDbl.IsOn != cfg.DesktopDoubleClick.Enabled) TglTrayDesktopDbl.IsOn = cfg.DesktopDoubleClick.Enabled;
            if (TglTrayPinBorder.IsOn != cfg.PinBorder.Enabled) TglTrayPinBorder.IsOn = cfg.PinBorder.Enabled;
            if (TglTrayEdgeBookmark.IsOn != cfg.Bookmark.Enabled) TglTrayEdgeBookmark.IsOn = cfg.Bookmark.Enabled;
            if (TglTrayDeepHideFlyout.IsOn != cfg.TrayDeepHide.Enabled) TglTrayDeepHideFlyout.IsOn = cfg.TrayDeepHide.Enabled;
            TxtTrayDeepHideSummary.Text = TrayPrivacyDialogs.DescribeHint(cfg);

            TxtTrayBookmarkSummary.Text = cfg.Bookmark.Enabled
                ? cfg.Bookmark.TriggerMode switch
                {
                    BookmarkTriggerMode.Click => "仅左键点击书签唤出",
                    BookmarkTriggerMode.Hover => $"悬停 {cfg.Bookmark.HoverDelayMs}ms 唤出",
                    _ => $"悬停 {cfg.Bookmark.HoverDelayMs}ms 或点击唤出"
                }
                : "已关闭 · 传统屏幕边缘唤出";

            var (accR, accG, accB) = ThemeManager.ResolveAccentRgb(cfg.Personalization);
            TrayPersonalizationAccentDot.Background = new SolidColorBrush(Color.FromArgb(255, accR, accG, accB));
            string themeTxt = cfg.Personalization.ThemeMode switch
            {
                AppThemeMode.Dark => "深色",
                AppThemeMode.Light => "浅色",
                _ => ThemeManager.IsSystemDarkMode() ? "系统深色" : "系统浅色"
            };
            string matTxt = cfg.Personalization.BackdropMode switch
            {
                AppBackdropMode.Mica => ThemeManager.IsMicaSupported ? "云母" : "亚克力",
                AppBackdropMode.Solid => "纯色",
                _ => $"亚克力 {cfg.Personalization.PanelOpacityPercent}%"
            };
            TxtTrayPersonalizationSummary.Text = $"{themeTxt} · {matTxt}";

            TxtTrayDblSummary.Text = cfg.DesktopDoubleClick.Mode switch
            {
                DesktopDoubleClickMode.ToggleSelectedRules => cfg.DesktopDoubleClick.SelectedRuleIds.Count > 0
                    ? $"指定 {cfg.DesktopDoubleClick.SelectedRuleIds.Count} 项软件贴边/唤出"
                    : "切换全部绑定软件贴边/唤出",
                DesktopDoubleClickMode.DockLastActiveWindow => "将刚选中的活动窗口贴边隐藏",
                _ => "双击空白处唤出/收起全部"
            };

            var (pr, pg, pb) = PinBorderSettings.ParseRgb(cfg.PinBorder.ColorHex);
            TrayPinColorDot.Background = new SolidColorBrush(Color.FromArgb(255, pr, pg, pb));
            TxtTrayBorderSummary.Text = $"粗细 {cfg.PinBorder.Thickness}px · 圆角 {cfg.PinBorder.CornerRadius}px · {cfg.PinBorder.OpacityPercent}%";

            TxtInlineGap.Text = $"{cfg.GlobalEdgeGap}px";
            TxtInlinePeek.Text = $"{cfg.PeekPixels}px";

            TxtTrayHideWakeHint.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleTray)
                ? "再次双击程序图标即可恢复显示"
                : $"按 {cfg.Hotkeys.ToggleTray} 或重开程序恢复";

            ApplyTrayFavoriteOrder(cfg);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ApplyTrayFavoriteOrder(AppConfig cfg)
    {
        if (_trayPrefMap.Count == 0) return;

        var favSet = new HashSet<string>(cfg.FavoritePreferences, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in _trayPrefMap)
        {
            bool fav = favSet.Contains(key);
            entry.Icon.Glyph = fav ? "\uE735" : "\uE734";
            entry.Icon.Foreground = fav ? s_starActiveBrush : s_starIdleBrush;
            ToolTipService.SetToolTip(entry.Btn, fav ? "取消收藏" : "收藏并置顶到首位");
        }

        var sortedKeys = PreferenceKeys.BuildSortedOrder(cfg.FavoritePreferences, PreferenceKeys.DefaultTrayOrder);
        var desired = new List<UIElement>(sortedKeys.Count * 2 - 1);
        int divIdx = 0;
        for (int i = 0; i < sortedKeys.Count; i++)
        {
            if (!_trayPrefMap.TryGetValue(sortedKeys[i], out var item)) continue;
            if (desired.Count > 0 && divIdx < _trayDividers.Length)
            {
                desired.Add(_trayDividers[divIdx++]);
            }
            desired.Add(item.Row);
        }

        bool sameOrder = TrayPrefsStack.Children.Count == desired.Count;
        if (sameOrder)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(TrayPrefsStack.Children[i], desired[i]))
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (!sameOrder)
        {
            TrayPrefsStack.Children.Clear();
            foreach (var el in desired)
            {
                TrayPrefsStack.Children.Add(el);
            }
            if (_appWindow.IsVisible)
            {
                DispatcherQueue.TryEnqueue(() => PositionNearAnchor(_lastAnchorPt));
            }
        }
    }

    private void OnToggleFavoritePrefClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
        {
            App.Current.ToggleFavoritePreference(key);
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

    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        App.Current.SetAutoStart(TglTrayAutoStart.IsOn);
    }

    private void OnFullscreenToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        App.Current.SetFullscreenBlock(TglTrayFullscreen.IsOn);
    }

    private void OnDesktopDblToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        App.Current.SetDesktopDoubleClickEnabled(TglTrayDesktopDbl.IsOn);
    }

    private void OnPinBorderToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        App.Current.SetPinBorderEnabled(TglTrayPinBorder.IsOn);
    }

    private void OnEdgeBookmarkToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        App.Current.SetEdgeBookmarkEnabled(TglTrayEdgeBookmark.IsOn);
    }

    private void OnOpenEdgeBookmarkSettingsClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenBookmarkSettingsDialogFromTray();
    }

    private void OnOpenPersonalizationClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenPersonalizationDialogFromTray();
    }

    private async void OnTrayDeepHideToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool on = TglTrayDeepHideFlyout.IsOn;
        var cfg = App.Current.Config;
        // 关闭时可能弹出验证框，开启但尚未选择软件时会打开管理面板：均需先收起托盘面板
        if (!on || cfg.TrayDeepHide.ProcessNames.Count == 0)
        {
            HideFlyout();
        }
        await App.Current.SetTrayDeepHideAsync(on);
    }

    private async void OnOpenTrayManagerClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        await App.Current.OpenTrayManagerAsync();
    }

    private void OnGapMinusClick(object sender, RoutedEventArgs e) => AdjustGlobalGap(-2);
    private void OnGapPlusClick(object sender, RoutedEventArgs e) => AdjustGlobalGap(+2);

    private void AdjustGlobalGap(int delta)
    {
        var cfg = App.Current.Config;
        int next = Math.Clamp(cfg.GlobalEdgeGap + delta, 0, 300);
        if (next == cfg.GlobalEdgeGap) return;
        cfg.GlobalEdgeGap = next;
        App.Current.NotifyRulesMutated();
        RefreshView();
    }

    private void OnPeekMinusClick(object sender, RoutedEventArgs e) => AdjustGlobalPeek(-2);
    private void OnPeekPlusClick(object sender, RoutedEventArgs e) => AdjustGlobalPeek(+2);

    private void AdjustGlobalPeek(int delta)
    {
        var cfg = App.Current.Config;
        int next = Math.Clamp(cfg.PeekPixels + delta, 2, 60);
        if (next == cfg.PeekPixels) return;
        cfg.PeekPixels = next;
        App.Current.NotifyRulesMutated();
        RefreshView();
    }

    private void OnOpenDesktopDblSettingsClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenDesktopDblDialogFromTray();
    }

    private void OnOpenPinBorderSettingsClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenPinBorderDialogFromTray();
    }

    private void OnOpenGlobalSpacingDialogClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenGlobalSpacingDialogFromTray();
    }

    private void OnHideTrayNowClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.SetTrayHidden(true, notify: false);
    }

    private void OnOpenHotkeysClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.OpenHotkeysDialogFromTray();
    }

    private void OnExitAppClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.ExitCleanly();
    }
}
