using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace SteamEdgeHide;

public sealed class WorkspaceAppRowViewModel : INotifyPropertyChanged
{
    private string _displayName = "";
    private string _summary = "";
    private bool _isRunning;
    private bool _isEdgeEnabled;
    private Brush _statusDotBrush = null!;
    private string _statusDotTooltip = "";
    private string _pinGlyph = "\uE718";
    private Brush _pinBtnBackground = null!;
    private Brush _pinBtnForeground = null!;
    private Brush _pinBtnBorder = null!;
    private string _pinTooltip = "";
    private Brush _hideIconBtnBackground = null!;
    private Brush _hideIconBtnForeground = null!;
    private Brush _hideIconBtnBorder = null!;
    private string _hideIconTooltip = "";
    private Visibility _eyeOpenVisibility = Visibility.Visible;
    private Visibility _eyeClosedVisibility = Visibility.Collapsed;
    private double _rowOpacity = 1.0;
    private bool _hasRule;
    private Brush _deleteIconForeground = null!;
    private string _deleteTooltip = "";

    public required string RowKey { get; init; }
    public string ProcessName { get; set; } = "";
    public BindTargetRule? Rule { get; set; }
    public DesktopWindowCandidate? PrimaryWindow { get; set; }

    public string DisplayName { get => _displayName; set => SetField(ref _displayName, value); }
    public string Summary { get => _summary; set => SetField(ref _summary, value); }
    public bool IsRunning { get => _isRunning; set => SetField(ref _isRunning, value); }
    public bool IsEdgeEnabled { get => _isEdgeEnabled; set => SetField(ref _isEdgeEnabled, value); }
    public Brush StatusDotBrush { get => _statusDotBrush; set => SetField(ref _statusDotBrush, value); }
    public string StatusDotTooltip { get => _statusDotTooltip; set => SetField(ref _statusDotTooltip, value); }
    public string PinGlyph { get => _pinGlyph; set => SetField(ref _pinGlyph, value); }
    public Brush PinBtnBackground { get => _pinBtnBackground; set => SetField(ref _pinBtnBackground, value); }
    public Brush PinBtnForeground { get => _pinBtnForeground; set => SetField(ref _pinBtnForeground, value); }
    public Brush PinBtnBorder { get => _pinBtnBorder; set => SetField(ref _pinBtnBorder, value); }
    public string PinTooltip { get => _pinTooltip; set => SetField(ref _pinTooltip, value); }
    public Brush HideIconBtnBackground { get => _hideIconBtnBackground; set => SetField(ref _hideIconBtnBackground, value); }
    public Brush HideIconBtnForeground { get => _hideIconBtnForeground; set => SetField(ref _hideIconBtnForeground, value); }
    public Brush HideIconBtnBorder { get => _hideIconBtnBorder; set => SetField(ref _hideIconBtnBorder, value); }
    public string HideIconTooltip { get => _hideIconTooltip; set => SetField(ref _hideIconTooltip, value); }
    public Visibility EyeOpenVisibility { get => _eyeOpenVisibility; set => SetField(ref _eyeOpenVisibility, value); }
    public Visibility EyeClosedVisibility { get => _eyeClosedVisibility; set => SetField(ref _eyeClosedVisibility, value); }
    public double RowOpacity { get => _rowOpacity; set => SetField(ref _rowOpacity, value); }
    public bool HasRule { get => _hasRule; set => SetField(ref _hasRule, value); }
    public Brush DeleteIconForeground { get => _deleteIconForeground; set => SetField(ref _deleteIconForeground, value); }
    public string DeleteTooltip { get => _deleteTooltip; set => SetField(ref _deleteTooltip, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }
}

public sealed partial class MainWindow : Window
{
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly NativeMethods.WndProcDelegate _subclassProc;
    private readonly IntPtr _prevWndProc;
    private IntPtr _hIconBig;
    private IntPtr _hIconSmall;

    private readonly ObservableCollection<WorkspaceAppRowViewModel> _workspaceRows = [];
    private readonly ObservableCollection<WorkspaceAppRowViewModel> _offlineRuleRows = [];
    private bool _offlineExpanded;

    private bool _allowRealClose;
    private bool _suppressUiEvents;
    private bool _onboardingPromptPending;

    private static readonly SolidColorBrush s_activeBlueBrush = new(Color.FromArgb(255, 37, 99, 235));
    private static readonly SolidColorBrush s_pureWhiteBrush = new(Color.FromArgb(255, 255, 255, 255));
    private static SolidColorBrush s_textInkBrush => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_softBgBrush => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
    private static SolidColorBrush s_borderBrush => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231));
    private static readonly SolidColorBrush s_dotActiveBrush = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_dotInactiveBrush = new(Color.FromArgb(255, 203, 213, 225));
    private static readonly SolidColorBrush s_starActiveBrush = new(Color.FromArgb(255, 245, 158, 11));
    private static SolidColorBrush s_starIdleBrush => ThemeManager.GetBrush("InkSubtleBrush", Color.FromArgb(255, 161, 161, 170));
    private readonly Dictionary<string, (FrameworkElement Row, Button Btn, FontIcon Icon)> _prefMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly StringComparer s_zhAlphaComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), CompareOptions.IgnoreCase);

    public MainWindow(bool startHidden = false)
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        WindowId wndId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(wndId);

        if (startHidden)
        {
            _appWindow.Hide();
        }

        // Custom Modern Minimalist TitleBar
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ApplyCurrentTheme();

        // Connect shared ThemeShadow receiver for soft diffuse multi-layered shadows (shadow-sm)
        var cardShadow = new ThemeShadow();
        cardShadow.Receivers.Add(ShadowReceiverCanvas);
        LeftControlCard.Shadow = cardShadow;
        WorkspaceCard.Shadow = cardShadow;

        // Apply custom taskbar & window icon (both WinUI AppWindow and Win32 WM_SETICON for instant taskbar refresh)
        ApplyWindowTaskbarIcon();

        // Set window icon, remembered size, and center on screen
        ApplyInitialSizeAndCenter();

        // Enforce 920x640 minimum window size smoothly via Win32 WM_GETMINMAXINFO
        _subclassProc = WindowSubclassProc;
        _prevWndProc = NativeMethods.SetWindowLongPtr(
            _hwnd,
            NativeMethods.GWLP_WNDPROC,
            Marshal.GetFunctionPointerForDelegate(_subclassProc));

        _appWindow.Closing += OnAppWindowClosing;
        App.Current.UiStateChanged += OnAppStateChanged;

        WorkspaceItemsControl.ItemsSource = _workspaceRows;
        OfflineRulesItemsControl.ItemsSource = _offlineRuleRows;

        _prefMap[PreferenceKeys.AutoStart] = (PrefRowAutoStart, StarBtnAutoStart, StarIconAutoStart);
        _prefMap[PreferenceKeys.Fullscreen] = (PrefRowFullscreen, StarBtnFullscreen, StarIconFullscreen);
        _prefMap[PreferenceKeys.HideTray] = (PrefRowHideTray, StarBtnHideTray, StarIconHideTray);
        _prefMap[PreferenceKeys.DesktopDbl] = (PrefRowDesktopDbl, StarBtnDesktopDbl, StarIconDesktopDbl);
        _prefMap[PreferenceKeys.PinBorder] = (PrefRowPinBorder, StarBtnPinBorder, StarIconPinBorder);
        _prefMap[PreferenceKeys.EdgeBookmark] = (PrefRowEdgeBookmark, StarBtnEdgeBookmark, StarIconEdgeBookmark);
        _prefMap[PreferenceKeys.Personalization] = (PrefRowPersonalization, StarBtnPersonalization, StarIconPersonalization);
        _prefMap[PreferenceKeys.TrayDeepHide] = (PrefRowTrayDeepHide, StarBtnTrayDeepHide, StarIconTrayDeepHide);
        _prefMap[PreferenceKeys.GlobalSpacing] = (PrefRowGlobalSpacing, StarBtnGlobalSpacing, StarIconGlobalSpacing);

        RefreshAllViews();
    }

    public void ApplyCurrentTheme()
    {
        ThemeManager.ApplyToWindow(this, _hwnd, _appWindow, App.Current.Config.Personalization, customizeTitleBar: true);
    }

    private void ApplyWindowTaskbarIcon()
    {
        string icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (!File.Exists(icoPath))
        {
            icoPath = Path.Combine(AppConfig.BaseDir, "app.ico");
        }
        if (!File.Exists(icoPath)) return;

        try
        {
            _appWindow.SetIcon(icoPath);
        }
        catch { }

        _hIconBig = NativeMethods.LoadImageW(IntPtr.Zero, icoPath, NativeMethods.IMAGE_ICON, 48, 48, NativeMethods.LR_LOADFROMFILE);
        _hIconSmall = NativeMethods.LoadImageW(IntPtr.Zero, icoPath, NativeMethods.IMAGE_ICON, 16, 16, NativeMethods.LR_LOADFROMFILE);
        if (_hIconBig != IntPtr.Zero)
        {
            NativeMethods.SendMessageW(_hwnd, NativeMethods.WM_SETICON, new IntPtr(1), _hIconBig); // ICON_BIG
        }
        if (_hIconSmall != IntPtr.Zero)
        {
            NativeMethods.SendMessageW(_hwnd, NativeMethods.WM_SETICON, IntPtr.Zero, _hIconSmall); // ICON_SMALL
        }
    }

    private void ApplyInitialSizeAndCenter()
    {
        var cfg = App.Current.Config;
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        int physW = (int)Math.Round(cfg.Ui.ManagerWidth * scale);
        int physH = (int)Math.Round(cfg.Ui.ManagerHeight * scale);

        var mon = NativeMethods.GetMonitorBounds(_hwnd);
        if (mon != null)
        {
            var m = mon.Value;
            physW = Math.Min(physW, m.Width - 48);
            physH = Math.Min(physH, m.Height - 48);
            int x = m.Left + (m.Width - physW) / 2;
            int y = m.Top + (m.Height - physH) / 2;
            _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
        }
        else
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
        }
    }

    private IntPtr WindowSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == NativeMethods.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            uint dpi = NativeMethods.GetDpiForWindow(hWnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = (int)Math.Round(960 * scale);
            mmi.ptMinTrackSize.Y = (int)Math.Round(660 * scale);
            Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
            return IntPtr.Zero;
        }
        if (msg is NativeMethods.WM_SETTINGCHANGE or NativeMethods.WM_DWMCOLORIZATIONCOLORCHANGED)
        {
            var p = App.Current.Config.Personalization;
            if (p.ThemeMode == AppThemeMode.System || p.UseSystemAccent)
            {
                DispatcherQueue.TryEnqueue(() => App.Current.ApplyThemeSettings(App.Current.Config.Personalization));
            }
        }
        return NativeMethods.CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam);
    }

    public void ShowAndActivate()
    {
        RefreshAllViews();
        if (!_appWindow.IsVisible)
        {
            _appWindow.Show();
        }
        if (NativeMethods.IsIconic(_hwnd))
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_RESTORE);
        }
        Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
        _ = TryPresentFirstRunGuideAsync();
    }

    public bool IsVisibleAndForeground =>
        _appWindow.IsVisible &&
        !NativeMethods.IsIconic(_hwnd) &&
        NativeMethods.GetForegroundWindow() == _hwnd;

    public void HideToTray()
    {
        SaveCurrentWindowSize();
        if (_appWindow.IsVisible)
        {
            _appWindow.Hide();
        }
    }

    private async Task TryPresentFirstRunGuideAsync()
    {
        if (_onboardingPromptPending || App.Current.Config.OnboardingCompleted)
            return;

        _onboardingPromptPending = true;
        try
        {
            for (int i = 0; i < 15 && (_appWindow.IsVisible && Content.XamlRoot == null); i++)
            {
                await Task.Delay(40);
            }

            if (!_appWindow.IsVisible || App.Current.IsModalDialogOpen || App.Current.Config.OnboardingCompleted)
                return;

            var root = Content.XamlRoot;
            if (root == null) return;

            App.Current.IsModalDialogOpen = true;
            try
            {
                bool dontShowAgain = await OnboardingDialog.ShowAsync(root, enforceCountdown: true);
                if (dontShowAgain)
                {
                    App.Current.Config.OnboardingCompleted = true;
                    App.Current.SaveConfigInternal();
                }
            }
            finally
            {
                App.Current.IsModalDialogOpen = false;
            }
        }
        finally
        {
            _onboardingPromptPending = false;
        }
    }

    private async void OnOpenGuideClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await OnboardingDialog.ShowAsync(root, enforceCountdown: false) &&
                !App.Current.Config.OnboardingCompleted)
            {
                App.Current.Config.OnboardingCompleted = true;
                App.Current.SaveConfigInternal();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public void CloseForReal()
    {
        _allowRealClose = true;
        App.Current.UiStateChanged -= OnAppStateChanged;
        Close();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveCurrentWindowSize();
        if (!_allowRealClose && !App.Current.IsExiting)
        {
            // Keep background edge-hide engine running when closing management window
            args.Cancel = true;
            _appWindow.Hide();
        }
    }

    private void SaveCurrentWindowSize()
    {
        if (NativeMethods.IsIconic(_hwnd)) return;
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var size = _appWindow.Size;
        int dipW = (int)Math.Round(size.Width / scale);
        int dipH = (int)Math.Round(size.Height / scale);

        var cfg = App.Current.Config;
        if (dipW >= 900 && dipH >= 620 && (cfg.Ui.ManagerWidth != dipW || cfg.Ui.ManagerHeight != dipH))
        {
            cfg.Ui.ManagerWidth = dipW;
            cfg.Ui.ManagerHeight = dipH;
            App.Current.SaveConfigInternal();
        }
    }

    private void OnAppStateChanged()
    {
        if (!_appWindow.IsVisible) return;
        DispatcherQueue.TryEnqueue(RefreshAllViews);
    }

    public void RefreshAllViews()
    {
        var candidates = NativeMethods.EnumDesktopApplicationWindows();
        var runningProcs = CollectRunningProcessNames(candidates);
        RefreshGlobalSwitches();
        RefreshWorkspaceList(runningProcs, candidates);
    }

    private static HashSet<string> CollectRunningProcessNames(List<DesktopWindowCandidate> candidates)
    {
        var running = NativeMethods.GetRunningWindowProcessNames();
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c.ProcessName))
                running.Add(c.ProcessName);
        }
        foreach (var sProc in App.Current.Controller.GetActiveSessionProcessNames())
        {
            running.Add(sProc);
        }
        return running;
    }

    private void RefreshGlobalSwitches()
    {
        _suppressUiEvents = true;
        try
        {
            var app = App.Current;
            var cfg = app.Config;

            bool autoStart = app.IsAutoStartEnabled();
            if (TglAutoStart.IsOn != autoStart) TglAutoStart.IsOn = autoStart;
            if (TglFullscreen.IsOn != cfg.BlockOnFullscreen) TglFullscreen.IsOn = cfg.BlockOnFullscreen;
            if (TglHideTray.IsOn != cfg.HideTrayIcon) TglHideTray.IsOn = cfg.HideTrayIcon;
            if (TglDesktopDblClick.IsOn != cfg.DesktopDoubleClick.Enabled) TglDesktopDblClick.IsOn = cfg.DesktopDoubleClick.Enabled;
            if (TglPinBorder.IsOn != cfg.PinBorder.Enabled) TglPinBorder.IsOn = cfg.PinBorder.Enabled;
            if (TglEdgeBookmark.IsOn != cfg.Bookmark.Enabled) TglEdgeBookmark.IsOn = cfg.Bookmark.Enabled;
            if (TglTrayDeepHide.IsOn != cfg.TrayDeepHide.Enabled) TglTrayDeepHide.IsOn = cfg.TrayDeepHide.Enabled;
            TxtTrayDeepHideHint.Text = TrayPrivacyDialogs.DescribeHint(cfg);

            TxtEdgeBookmarkHint.Text = cfg.Bookmark.Enabled
                ? cfg.Bookmark.TriggerMode switch
                {
                    BookmarkTriggerMode.Click => "仅左键点击书签唤出 · 零误触",
                    BookmarkTriggerMode.Hover => $"悬停 {cfg.Bookmark.HoverDelayMs}ms 唤出 · 自动取色",
                    _ => $"悬停 {cfg.Bookmark.HoverDelayMs}ms 或点击唤出"
                }
                : "已关闭 · 使用传统屏幕边缘热区唤出";

            var (accR, accG, accB) = ThemeManager.ResolveAccentRgb(cfg.Personalization);
            PersonalizationAccentDot.Background = new SolidColorBrush(Color.FromArgb(255, accR, accG, accB));
            string modeLabel = cfg.Personalization.ThemeMode switch
            {
                AppThemeMode.Dark => "深色模式",
                AppThemeMode.Light => "浅色模式",
                _ => ThemeManager.IsSystemDarkMode() ? "跟随系统(深色)" : "跟随系统(浅色)"
            };
            string matLabel = cfg.Personalization.BackdropMode switch
            {
                AppBackdropMode.Mica => ThemeManager.IsMicaSupported ? "云母材质" : "亚克力材质",
                AppBackdropMode.Solid => "极简纯色",
                _ => $"亚克力 {cfg.Personalization.PanelOpacityPercent}%"
            };
            TxtPersonalizationHint.Text = $"{modeLabel} · {matLabel}";

            TxtTrayWakeHint.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleTray)
                ? "再次运行程序即可唤起主界面"
                : $"按 {cfg.Hotkeys.ToggleTray} 或重开程序恢复";

            TxtDesktopDblHint.Text = cfg.DesktopDoubleClick.Mode switch
            {
                DesktopDoubleClickMode.ToggleSelectedRules => cfg.DesktopDoubleClick.SelectedRuleIds.Count > 0
                    ? $"指定 {cfg.DesktopDoubleClick.SelectedRuleIds.Count} 项软件贴边/唤出"
                    : "切换全部绑定软件贴边/唤出",
                DesktopDoubleClickMode.DockLastActiveWindow => "将刚选中的活动窗口贴边隐藏",
                _ => "双击空白处唤出/收起全部"
            };

            var (pr, pg, pb) = PinBorderSettings.ParseRgb(cfg.PinBorder.ColorHex);
            PinBorderColorDot.Background = new SolidColorBrush(Color.FromArgb(255, pr, pg, pb));
            TxtPinBorderHint.Text = $"粗细 {cfg.PinBorder.Thickness}px · 圆角 {cfg.PinBorder.CornerRadius}px · {cfg.PinBorder.OpacityPercent}%";

            TxtGlobalGapHint.Text = $"展开边距 {cfg.GlobalEdgeGap}px · 收起露边 {cfg.PeekPixels}px";

            TxtToggleSlideBtn.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleSlide)
                ? "立即呼出 / 收起贴边窗口"
                : $"立即呼出 / 收起 ({cfg.Hotkeys.ToggleSlide})";

            TxtWorkspaceSubtitle.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.TogglePinWindow)
                ? "开启右侧开关即收纳贴边，或一键置顶、隐藏图标与单软件定制"
                : $"开启开关即收纳贴边，置顶快捷键 {cfg.Hotkeys.TogglePinWindow}，支持单软件图标隐身与书签定制";

            ApplyFavoriteOrderAndStars(cfg);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void ApplyFavoriteOrderAndStars(AppConfig cfg)
    {
        if (_prefMap.Count == 0) return;

        var favSet = new HashSet<string>(cfg.FavoritePreferences, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in _prefMap)
        {
            bool fav = favSet.Contains(key);
            entry.Icon.Glyph = fav ? "\uE735" : "\uE734";
            entry.Icon.Foreground = fav ? s_starActiveBrush : s_starIdleBrush;
            ToolTipService.SetToolTip(entry.Btn, fav ? "取消收藏" : "收藏并置顶到首位");
        }

        var sortedKeys = PreferenceKeys.BuildSortedOrder(cfg.FavoritePreferences, PreferenceKeys.DefaultMainOrder);
        int favCount = sortedKeys.Count(k => favSet.Contains(k));
        bool showDivider = favCount > 0 && favCount < sortedKeys.Count;
        FavoritePrefDivider.Visibility = showDivider ? Visibility.Visible : Visibility.Collapsed;

        var desired = new List<UIElement>(sortedKeys.Count + 1);
        for (int i = 0; i < sortedKeys.Count; i++)
        {
            if (showDivider && i == favCount)
            {
                desired.Add(FavoritePrefDivider);
            }
            if (_prefMap.TryGetValue(sortedKeys[i], out var item))
            {
                desired.Add(item.Row);
            }
        }
        if (!showDivider)
        {
            desired.Add(FavoritePrefDivider);
        }

        bool sameOrder = PreferencesStack.Children.Count == desired.Count;
        if (sameOrder)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(PreferencesStack.Children[i], desired[i]))
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (!sameOrder)
        {
            PreferencesStack.Children.Clear();
            foreach (var el in desired)
            {
                PreferencesStack.Children.Add(el);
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

    private static bool LooksLikeLegacyAutoWindowTitleName(string displayName, string procName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return true;

        string suffix = $"({procName})";
        bool endsWithProc = displayName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        if (!endsWithProc)
            return false;

        string prefix = displayName[..^suffix.Length].Trim();
        return prefix.Contains("...") || prefix.Contains(" - ") || prefix.Contains(" — ") || prefix.Length > 18;
    }

    private static string ResolveRulePrimaryAppTitle(BindTargetRule r, DesktopWindowCandidate? liveWin)
    {
        if (!LooksLikeLegacyAutoWindowTitleName(r.DisplayName, r.ProcessName))
        {
            return r.DisplayName;
        }

        string cleanAppName = NativeMethods.ResolveAppFriendlyName(
            r.ProcessName,
            liveWin?.ExecutablePath,
            liveWin?.Title);

        // Migrate legacy truncated window-title rule names cleanly in memory & on next save
        if (!string.IsNullOrWhiteSpace(cleanAppName) &&
            !string.Equals(r.DisplayName, cleanAppName, StringComparison.Ordinal))
        {
            r.DisplayName = cleanAppName;
            App.Current.SaveConfigInternal();
        }

        return cleanAppName;
    }

    private static bool IsWindowTitleRedundantWithAppTitle(string? winTitle, string appTitle, string procName)
    {
        if (string.IsNullOrWhiteSpace(winTitle))
            return true;
        string t = winTitle.Trim();
        return string.Equals(t, appTitle, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(t, procName, StringComparison.OrdinalIgnoreCase) ||
               appTitle.StartsWith(t + " (", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record WorkspaceEntrySpec(
        string RowKey,
        string ProcessName,
        BindTargetRule? Rule,
        DesktopWindowCandidate? Win,
        bool IsRunning,
        bool IsPinned,
        int Priority,
        string SortTitle);

    private void RefreshWorkspaceList(HashSet<string>? runningProcs = null, List<DesktopWindowCandidate>? candidates = null)
    {
        _suppressUiEvents = true;
        try
        {
            var cfg = App.Current.Config;
            var ctrl = App.Current.Controller;
            candidates ??= NativeMethods.EnumDesktopApplicationWindows();
            _ = runningProcs ?? CollectRunningProcessNames(candidates);

            var claimedProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeEntries = new List<WorkspaceEntrySpec>();
            var offlineEntries = new List<WorkspaceEntrySpec>();

            // 1. 归并已存规则与当前活动桌面窗口：仅存在桌面窗口的留在主列表，离线但开启的规则进入底部折叠条，离线关闭的静默保留
            foreach (var r in cfg.Targets)
            {
                var matchedWin = PickBestCandidateForRule(r, candidates, ctrl);
                bool hasVisibleWindow = matchedWin != null;
                bool isPinned = matchedWin != null && ctrl.IsWindowPinned(matchedWin.Hwnd);
                claimedProcs.Add(r.ProcessName);

                string title = ResolveRulePrimaryAppTitle(r, matchedWin);
                if (hasVisibleWindow)
                {
                    int priority = (r.Enabled || isPinned) ? 0 : 1;
                    activeEntries.Add(new WorkspaceEntrySpec(
                        $"rule:{r.Id}", r.ProcessName, r, matchedWin, true, isPinned, priority, title));
                }
                else if (r.Enabled)
                {
                    offlineEntries.Add(new WorkspaceEntrySpec(
                        $"rule:{r.Id}", r.ProcessName, r, null, false, false, 2, title));
                }
            }

            // 2. 合并尚未入库的运行中软件（按进程名合并去重，每个软件仅保留一行）
            var extraGroups = candidates
                .Where(c => !claimedProcs.Contains(c.ProcessName))
                .GroupBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase);

            foreach (var grp in extraGroups)
            {
                var bestWin = grp
                    .OrderByDescending(w => ctrl.IsWindowPinned(w.Hwnd))
                    .ThenByDescending(w => (long)w.Width * w.Height)
                    .First();

                bool isPinned = ctrl.IsWindowPinned(bestWin.Hwnd);
                string title = NativeMethods.ResolveAppFriendlyName(bestWin.ProcessName, bestWin.ExecutablePath, bestWin.Title);
                int priority = isPinned ? 0 : 1;
                activeEntries.Add(new WorkspaceEntrySpec(
                    $"proc:{bestWin.ProcessName.ToLowerInvariant()}", bestWin.ProcessName, null, bestWin, true, isPinned, priority, title));
            }

            int CompareEntries(WorkspaceEntrySpec a, WorkspaceEntrySpec b)
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                if (cmp != 0) return cmp;
                cmp = s_zhAlphaComparer.Compare(a.SortTitle, b.SortTitle);
                if (cmp != 0) return cmp;
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            }

            activeEntries.Sort(CompareEntries);
            offlineEntries.Sort(CompareEntries);

            SyncWorkspaceCollection(_workspaceRows, activeEntries, cfg);
            SyncWorkspaceCollection(_offlineRuleRows, offlineEntries, cfg);

            SyncOfflineSectionUi();

            bool isCompletelyEmpty = _workspaceRows.Count == 0 && _offlineRuleRows.Count == 0;
            EmptyWorkspaceState.Visibility = isCompletelyEmpty ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceScrollViewer.Visibility = isCompletelyEmpty ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private static void SyncWorkspaceCollection(
        ObservableCollection<WorkspaceAppRowViewModel> target,
        List<WorkspaceEntrySpec> entries,
        AppConfig cfg)
    {
        var validKeys = entries.Select(e => e.RowKey).ToHashSet(StringComparer.Ordinal);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!validKeys.Contains(target[i].RowKey))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var existing = target.FirstOrDefault(vm => vm.RowKey == e.RowKey);
            if (existing != null)
            {
                ApplyWorkspaceRow(existing, e.ProcessName, e.Rule, e.Win, e.IsRunning, e.IsPinned, cfg);
                int curIdx = target.IndexOf(existing);
                if (curIdx != i && i < target.Count)
                {
                    target.Move(curIdx, i);
                }
            }
            else
            {
                var vm = new WorkspaceAppRowViewModel { RowKey = e.RowKey };
                ApplyWorkspaceRow(vm, e.ProcessName, e.Rule, e.Win, e.IsRunning, e.IsPinned, cfg);
                if (i <= target.Count)
                    target.Insert(i, vm);
                else
                    target.Add(vm);
            }
        }
    }

    private void SyncOfflineSectionUi()
    {
        int count = _offlineRuleRows.Count;
        OfflineRulesSection.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtOfflineSectionHeader.Text = $"未运行的已配置软件 ({count})";
        OfflineRulesItemsControl.Visibility = _offlineExpanded && count > 0 ? Visibility.Visible : Visibility.Collapsed;
        IconOfflineChevron.Glyph = _offlineExpanded ? "\uE70E" : "\uE70D";
    }

    private void OnToggleOfflineRulesClick(object sender, RoutedEventArgs e)
    {
        _offlineExpanded = !_offlineExpanded;
        SyncOfflineSectionUi();
    }

    private static DesktopWindowCandidate? PickBestCandidateForRule(
        BindTargetRule rule,
        List<DesktopWindowCandidate> candidates,
        EdgeHideController ctrl)
    {
        var strict = candidates
            .Where(w => rule.MatchesWindow(w.ProcessName, w.ClassName, w.Title, w.Width, requireEnabled: false))
            .OrderByDescending(w => ctrl.IsWindowPinned(w.Hwnd))
            .ThenByDescending(w => (long)w.Width * w.Height)
            .FirstOrDefault();

        if (strict != null) return strict;

        return candidates
            .Where(w => string.Equals(w.ProcessName, rule.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrEmpty(rule.ClassName) || string.Equals(w.ClassName, rule.ClassName, StringComparison.Ordinal)))
            .OrderByDescending(w => ctrl.IsWindowPinned(w.Hwnd))
            .ThenByDescending(w => (long)w.Width * w.Height)
            .FirstOrDefault();
    }

    private static void ApplyWorkspaceRow(
        WorkspaceAppRowViewModel vm,
        string processName,
        BindTargetRule? rule,
        DesktopWindowCandidate? win,
        bool isRunning,
        bool isPinned,
        AppConfig cfg)
    {
        string primaryTitle = rule != null
            ? ResolveRulePrimaryAppTitle(rule, win)
            : NativeMethods.ResolveAppFriendlyName(processName, win?.ExecutablePath, win?.Title);

        bool isEdgeEnabled = rule is { Enabled: true };
        bool taskHidden = rule is { HideFromTaskbar: true };
        bool trayHidden = cfg.TrayDeepHide.Enabled &&
                          cfg.TrayDeepHide.ProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase);
        bool anyIconHidden = taskHidden || trayHidden;

        string summary;
        if (rule != null)
        {
            string filterSummary = rule.DescribeFilter(cfg.PeekPixels, cfg.GlobalEdgeGap);
            bool hasDistinctTitle = win != null &&
                                    !IsWindowTitleRedundantWithAppTitle(win.Title, primaryTitle, processName);
            summary = hasDistinctTitle
                ? $"{win!.Title}  ·  {filterSummary}"
                : (isRunning ? $"{processName}.exe  ·  {filterSummary}" : $"未运行  ·  {filterSummary}");
        }
        else if (win != null)
        {
            summary = IsWindowTitleRedundantWithAppTitle(win.Title, primaryTitle, processName)
                ? $"{processName}.exe  ·  {win.Width}×{win.Height}"
                : $"{win.Title}  ·  {processName}.exe · {win.Width}×{win.Height}";
        }
        else
        {
            summary = $"{processName}.exe";
        }

        bool isActive = (isEdgeEnabled && isRunning) || isPinned;
        string dotTip = (isEdgeEnabled, isPinned, isRunning) switch
        {
            (true, true, _) => "运行中 · 已启用贴边隐藏且钉在最前端",
            (true, false, true) => "运行中 · 已启用贴边隐藏",
            (true, false, false) => "未运行 · 已启用贴边规则，启动后自动接管",
            (false, true, _) => "运行中 · 已钉在最前端",
            (false, false, true) => "运行中 · 未启用贴边或置顶",
            _ => "未运行 · 规则开关已关闭"
        };

        vm.ProcessName = processName;
        vm.Rule = rule;
        vm.PrimaryWindow = win;
        vm.DisplayName = primaryTitle;
        vm.Summary = summary;
        vm.IsRunning = isRunning && win != null;
        vm.RowOpacity = vm.IsRunning ? 1.0 : 0.65;
        vm.HasRule = rule != null;
        vm.DeleteIconForeground = rule != null
            ? ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122))
            : s_starIdleBrush;
        vm.DeleteTooltip = rule != null ? "删除此软件规则并还原窗口" : "尚未保存贴边规则";
        vm.IsEdgeEnabled = isEdgeEnabled;
        vm.StatusDotBrush = isActive ? s_dotActiveBrush : s_dotInactiveBrush;
        vm.StatusDotTooltip = dotTip;

        vm.PinGlyph = isPinned ? "\uE77A" : "\uE718";
        vm.PinBtnBackground = isPinned ? s_activeBlueBrush : s_softBgBrush;
        vm.PinBtnForeground = isPinned
            ? s_pureWhiteBrush
            : (vm.IsRunning ? s_textInkBrush : s_starIdleBrush);
        vm.PinBtnBorder = isPinned ? s_activeBlueBrush : s_borderBrush;
        vm.PinTooltip = !vm.IsRunning
            ? "软件未运行（启动后可置顶）"
            : (isPinned ? "已钉在最前端，点击取消置顶" : "点击将窗口钉在最前端");

        vm.HideIconBtnBackground = anyIconHidden ? s_activeBlueBrush : s_softBgBrush;
        vm.HideIconBtnForeground = anyIconHidden ? s_pureWhiteBrush : s_textInkBrush;
        vm.HideIconBtnBorder = anyIconHidden ? s_activeBlueBrush : s_borderBrush;
        vm.EyeOpenVisibility = anyIconHidden ? Visibility.Collapsed : Visibility.Visible;
        vm.EyeClosedVisibility = anyIconHidden ? Visibility.Visible : Visibility.Collapsed;
        vm.HideIconTooltip = (taskHidden, trayHidden) switch
        {
            (true, true) => "已隐藏：任务栏 + 系统托盘图标（点击一键恢复）",
            (true, false) => "已隐藏：仅任务栏图标（点击一键隐身/恢复，或在配置中微调）",
            (false, true) => "已隐藏：仅系统托盘图标（点击一键隐身/恢复，或在配置中微调）",
            _ => "点击一键隐藏该软件的任务栏与系统托盘图标"
        };
    }

    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetAutoStart(TglAutoStart.IsOn);
    }

    private void OnFullscreenToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetFullscreenBlock(TglFullscreen.IsOn);
    }

    private void OnHideTrayToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetTrayHidden(TglHideTray.IsOn, notify: false);
    }

    private void OnDesktopDblToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetDesktopDoubleClickEnabled(TglDesktopDblClick.IsOn);
    }

    private void OnPinBorderToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetPinBorderEnabled(TglPinBorder.IsOn);
    }

    private void OnEdgeBookmarkToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetEdgeBookmarkEnabled(TglEdgeBookmark.IsOn);
    }

    private async void OnOpenEdgeBookmarkSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenBookmarkSettingsDialogAsync();

    private async void OnOpenPersonalizationClick(object sender, RoutedEventArgs e) =>
        await OpenPersonalizationDialogAsync();

    private async void OnOpenDesktopDblSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenDesktopDblDialogAsync();

    private async void OnOpenPinBorderSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenPinBorderDialogAsync();

    private async void OnOpenGlobalSpacingClick(object sender, RoutedEventArgs e) =>
        await OpenGlobalSpacingDialogAsync();

    private async Task<XamlRoot?> EnsureXamlRootReadyAsync()
    {
        for (int i = 0; i < 8 && Content.XamlRoot == null; i++)
        {
            await Task.Delay(35);
        }
        return Content.XamlRoot;
    }

    public async Task OpenDesktopDblDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PreferenceDialogs.ShowDesktopDoubleClickDialogAsync(root, App.Current.Config))
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public async Task OpenPinBorderDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PreferenceDialogs.ShowPinBorderStyleDialogAsync(root, App.Current.Config))
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private async void OnTrayDeepHideToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        await App.Current.SetTrayDeepHideAsync(TglTrayDeepHide.IsOn);
        RefreshGlobalSwitches();
    }

    private async void OnOpenTrayManagerClick(object sender, RoutedEventArgs e) =>
        await OpenTrayManagerDialogAsync();

    /// <summary>弹出密码 / 手势验证；未启用保护时直接通过。</summary>
    public async Task<bool> VerifyTrayProtectionAsync()
    {
        var settings = App.Current.Config.TrayDeepHide;
        if (!settings.IsProtected) return true;
        if (App.Current.IsModalDialogOpen) return false;

        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return false;

        App.Current.IsModalDialogOpen = true;
        try
        {
            return await TrayPrivacyDialogs.ShowVerifyDialogAsync(root, settings);
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public async Task OpenTrayManagerDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;

        // 管理面板会展示被隐藏软件名称，已启用保护时必须先验证
        if (!await VerifyTrayProtectionAsync()) return;

        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await TrayPrivacyDialogs.ShowManagerDialogAsync(root, App.Current.Config))
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public async Task OpenGlobalSpacingDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PreferenceDialogs.ShowGlobalEdgeSpacingDialogAsync(root, App.Current.Config))
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public async Task OpenBookmarkSettingsDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PersonalizationDialogs.ShowBookmarkSettingsDialogAsync(root, App.Current.Config))
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public async Task OpenPersonalizationDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            bool saved = await PersonalizationDialogs.ShowPersonalizationDialogAsync(
                root,
                App.Current.Config,
                p =>
                {
                    App.Current.Config.Personalization = p;
                    App.Current.ApplyThemeSettings(p);
                });
            if (saved)
            {
                App.Current.SaveConfigInternal();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private void OnToggleSlideClick(object sender, RoutedEventArgs e)
    {
        App.Current.Controller.ToggleSlideManual();
    }

    private async void OnOpenHotkeysClick(object sender, RoutedEventArgs e)
    {
        await OpenHotkeysDialogAsync();
    }

    public async Task OpenHotkeysDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            var dlg = new HotkeyDialog(App.Current.Config, App.Current.Hotkeys)
            {
                XamlRoot = root
            };
            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary)
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private void OnBrowseExeClick(object sender, RoutedEventArgs e)
    {
        string? selected = NativeMethods.ShowOpenExeOrShortcutDialog(_hwnd);
        if (string.IsNullOrWhiteSpace(selected))
            return;

        string resolved = NativeMethods.ResolveShortcutTarget(selected) ?? selected;
        string procName = BindTargetRule.CleanProcessName(resolved);

        if (string.IsNullOrWhiteSpace(procName) ||
            string.Equals(procName, "EdgeStudio", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(procName, "SteamEdgeHide", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cfg = App.Current.Config;
        var existing = cfg.Targets.FirstOrDefault(r =>
            string.Equals(r.ProcessName, procName, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(r.ClassName) &&
            string.IsNullOrEmpty(r.TitleFilter));

        if (existing != null)
        {
            existing.Enabled = true;
            if (existing.LastEdge == DockEdge.None)
                existing.LastEdge = DockEdge.Right;
        }
        else
        {
            string friendly = Path.GetFileNameWithoutExtension(selected);
            cfg.Targets.Add(new BindTargetRule
            {
                DisplayName = string.Equals(friendly, procName, StringComparison.OrdinalIgnoreCase)
                    ? procName
                    : $"{friendly} ({procName})",
                ProcessName = procName,
                RememberSize = true,
                AutoRedock = true,
                LastEdge = DockEdge.Right,
                Enabled = true
            });
        }

        var liveCandidates = NativeMethods.EnumDesktopApplicationWindows();
        bool hasVisibleWindow = liveCandidates.Any(c =>
            string.Equals(c.ProcessName, procName, StringComparison.OrdinalIgnoreCase));
        if (!hasVisibleWindow)
        {
            _offlineExpanded = true;
        }

        App.Current.NotifyRulesMutated();
        RefreshAllViews();
    }

    private void OnRuleSwitchLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts)
        {
            // Snap directly to initial On/Off visual state without playing mount slide animation
            VisualStateManager.GoToState(ts, ts.IsOn ? "On" : "Off", useTransitions: false);
        }
    }

    private void OnRefreshWindowsClick(object sender, RoutedEventArgs e)
    {
        RefreshAllViews();
    }

    private void OnPinRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is WorkspaceAppRowViewModel row && row.PrimaryWindow != null)
        {
            App.Current.Controller.TogglePinWindow(row.PrimaryWindow.Hwnd);
            RefreshAllViews();
        }
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        if (sender is not Button btn || btn.Tag is not WorkspaceAppRowViewModel row || row.Rule == null)
            return;

        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        var cfg = App.Current.Config;
        var targetRule = row.Rule;
        bool wasTrayHidden = cfg.TrayDeepHide.Enabled &&
                             cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase);

        bool confirmed = false;
        App.Current.IsModalDialogOpen = true;
        try
        {
            var dlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: "确认删除");
            var content = new StackPanel { Width = 400, Spacing = 12, Padding = new Thickness(0, 4, 4, 4) };
            content.Children.Add(PreferenceDialogs.CreateDialogHeader(
                "确认移除软件规则？",
                $"即将删除「{row.DisplayName} ({targetRule.ProcessName}.exe)」的贴边记忆、独立配置与图标隐藏设置。"));
            content.Children.Add(new TextBlock
            {
                Text = "软件进程本身不会被关闭，当前贴边或隐藏中的窗口与图标将立即还原显示。",
                FontSize = 12,
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122))
            });
            dlg.Content = content;

            var res = await dlg.ShowAsync();
            confirmed = res == ContentDialogResult.Primary;
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }

        if (!confirmed) return;

        if (wasTrayHidden && cfg.TrayDeepHide.IsProtected && !await VerifyTrayProtectionAsync())
            return;

        cfg.Targets.Remove(targetRule);
        cfg.TrayDeepHide.ProcessNames.RemoveAll(n =>
            string.Equals(n, targetRule.ProcessName, StringComparison.OrdinalIgnoreCase));
        App.Current.NotifyRulesMutated();
        RefreshAllViews();
    }

    private async void OnToggleHideIconsRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not WorkspaceAppRowViewModel row)
            return;

        var cfg = App.Current.Config;
        string proc = row.ProcessName;
        bool taskHidden = row.Rule is { HideFromTaskbar: true };
        bool trayHidden = cfg.TrayDeepHide.Enabled &&
                          cfg.TrayDeepHide.ProcessNames.Contains(proc, StringComparer.OrdinalIgnoreCase);
        bool anyHidden = taskHidden || trayHidden;

        if (anyHidden)
        {
            if (trayHidden && cfg.TrayDeepHide.IsProtected && !await VerifyTrayProtectionAsync())
                return;

            if (row.Rule != null)
                row.Rule.HideFromTaskbar = false;

            cfg.TrayDeepHide.ProcessNames.RemoveAll(n => string.Equals(n, proc, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            var rule = row.Rule;
            if (rule == null)
            {
                rule = CreateRuleDraftForRow(row, enabledByDefault: false);
                cfg.Targets.Add(rule);
            }
            rule.HideFromTaskbar = true;

            if (!cfg.TrayDeepHide.ProcessNames.Contains(proc, StringComparer.OrdinalIgnoreCase))
            {
                cfg.TrayDeepHide.ProcessNames.Add(proc);
            }
            cfg.TrayDeepHide.Enabled = true;
        }

        App.Current.NotifyRulesMutated();
        RefreshAllViews();
    }

    private async void OnConfigureRowClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen || Content.XamlRoot == null) return;
        if (sender is not Button btn || btn.Tag is not WorkspaceAppRowViewModel row) return;

        var cfg = App.Current.Config;
        bool isExistingRule = row.Rule != null;
        BindTargetRule targetRule = row.Rule ?? CreateRuleDraftForRow(row, enabledByDefault: false);
        bool wasTrayHidden = cfg.TrayDeepHide.Enabled &&
                             cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase);

        bool saved = false;
        bool deleteRequested = false;
        bool newHideTray = wasTrayHidden;

        App.Current.IsModalDialogOpen = true;
        try
        {
            var dlg = new RuleEditDialog(
                targetRule,
                cfg.PeekPixels,
                cfg.GlobalEdgeGap,
                isTrayIconHidden: wasTrayHidden,
                isExistingRule: isExistingRule)
            {
                XamlRoot = Content.XamlRoot
            };
            var res = await dlg.ShowAsync();
            deleteRequested = dlg.DeleteRequested;
            if (res == ContentDialogResult.Primary)
            {
                saved = true;
                newHideTray = dlg.HideTrayIconSelected;
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }

        if (deleteRequested && isExistingRule && row.Rule != null)
        {
            if (wasTrayHidden && cfg.TrayDeepHide.IsProtected && !await VerifyTrayProtectionAsync())
                return;

            cfg.Targets.Remove(row.Rule);
            cfg.TrayDeepHide.ProcessNames.RemoveAll(n =>
                string.Equals(n, row.Rule.ProcessName, StringComparison.OrdinalIgnoreCase));
            App.Current.NotifyRulesMutated();
            RefreshAllViews();
            return;
        }

        if (!saved) return;

        if (!isExistingRule)
        {
            cfg.Targets.Add(targetRule);
        }

        if (newHideTray && !wasTrayHidden)
        {
            if (!cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase))
            {
                cfg.TrayDeepHide.ProcessNames.Add(targetRule.ProcessName);
            }
            cfg.TrayDeepHide.Enabled = true;
        }
        else if (!newHideTray && wasTrayHidden)
        {
            if (!cfg.TrayDeepHide.IsProtected || await VerifyTrayProtectionAsync())
            {
                cfg.TrayDeepHide.ProcessNames.RemoveAll(n =>
                    string.Equals(n, targetRule.ProcessName, StringComparison.OrdinalIgnoreCase));
            }
        }

        App.Current.NotifyRulesMutated();
        RefreshAllViews();
    }

    private void OnRowEdgeSwitchToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (sender is not ToggleSwitch ts || ts.Tag is not WorkspaceAppRowViewModel row)
            return;

        if (ts.IsOn)
        {
            if (row.Rule != null)
            {
                if (row.Rule.Enabled) return;
                row.Rule.Enabled = true;
                if (row.PrimaryWindow != null)
                {
                    App.Current.Controller.BindAndHideWindowImmediately(row.PrimaryWindow);
                }
                else
                {
                    App.Current.NotifyRulesMutated();
                }
            }
            else if (row.PrimaryWindow != null)
            {
                App.Current.Controller.BindAndHideWindowImmediately(row.PrimaryWindow);
            }
        }
        else
        {
            if (row.Rule != null && row.Rule.Enabled)
            {
                row.Rule.Enabled = false;
                App.Current.NotifyRulesMutated();
            }
        }

        RefreshAllViews();
    }

    private static BindTargetRule CreateRuleDraftForRow(WorkspaceAppRowViewModel row, bool enabledByDefault)
    {
        var win = row.PrimaryWindow;
        DockEdge edge = DockEdge.Right;
        int? offset = null;
        if (win != null && NativeMethods.GetWindowRect(win.Hwnd, out var rect))
        {
            var work = NativeMethods.GetMonitorWorkArea(win.Hwnd);
            edge = work != null ? EdgeHideController.ChooseNearestEdge(rect, work.Value) : DockEdge.Right;
            offset = edge is DockEdge.Top or DockEdge.Bottom ? rect.Left : rect.Top;
        }

        return new BindTargetRule
        {
            DisplayName = string.IsNullOrWhiteSpace(row.DisplayName) ? row.ProcessName : row.DisplayName,
            ProcessName = row.ProcessName,
            RememberSize = true,
            SavedWidth = win?.Width ?? 0,
            SavedHeight = win?.Height ?? 0,
            AutoRedock = true,
            LastEdge = edge,
            LastOffset = offset,
            Enabled = enabledByDefault
        };
    }

    private void OnExitAppClick(object sender, RoutedEventArgs e)
    {
        SaveCurrentWindowSize();
        App.Current.ExitCleanly();
    }
}
