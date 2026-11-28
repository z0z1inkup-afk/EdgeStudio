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

public sealed class RuleRowViewModel : INotifyPropertyChanged
{
    private string _displayName = "";
    private string _summary = "";
    private bool _enabled;
    private Brush _statusDotBrush = null!;
    private string _statusDotTooltip = "";
    private string _taskbarGlyph = "";
    private string _taskbarButtonText = "";
    private Brush _taskbarBtnBackground = null!;
    private Brush _taskbarBtnForeground = null!;
    private Brush _taskbarBtnBorder = null!;
    private bool _isRunning;

    public required BindTargetRule Rule { get; init; }

    public string DisplayName { get => _displayName; set => SetField(ref _displayName, value); }
    public string Summary { get => _summary; set => SetField(ref _summary, value); }
    public bool Enabled { get => _enabled; set => SetField(ref _enabled, value); }
    public Brush StatusDotBrush { get => _statusDotBrush; set => SetField(ref _statusDotBrush, value); }
    public string StatusDotTooltip { get => _statusDotTooltip; set => SetField(ref _statusDotTooltip, value); }
    public string TaskbarGlyph { get => _taskbarGlyph; set => SetField(ref _taskbarGlyph, value); }
    public string TaskbarButtonText { get => _taskbarButtonText; set => SetField(ref _taskbarButtonText, value); }
    public Brush TaskbarBtnBackground { get => _taskbarBtnBackground; set => SetField(ref _taskbarBtnBackground, value); }
    public Brush TaskbarBtnForeground { get => _taskbarBtnForeground; set => SetField(ref _taskbarBtnForeground, value); }
    public Brush TaskbarBtnBorder { get => _taskbarBtnBorder; set => SetField(ref _taskbarBtnBorder, value); }
    public bool IsRunning { get => _isRunning; set => SetField(ref _isRunning, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }
}

public sealed class DesktopWindowRowViewModel : INotifyPropertyChanged
{
    private DesktopWindowCandidate _candidate = null!;
    private string _appTitle = "";
    private string _subtitle = "";
    private Brush _statusDotBrush = null!;
    private string _statusDotTooltip = "";
    private string _pinGlyph = "";
    private string _pinButtonText = "";
    private Brush _pinBtnBackground = null!;
    private Brush _pinBtnForeground = null!;
    private Brush _pinBtnBorder = null!;
    private string _bindGlyph = "";
    private string _bindButtonText = "";
    private Brush _bindBtnBackground = null!;
    private Brush _bindBtnForeground = null!;
    private Brush _bindBtnBorder = null!;

    public IntPtr Hwnd => _candidate.Hwnd;
    public DesktopWindowCandidate Candidate { get => _candidate; set => SetField(ref _candidate, value); }
    public string AppTitle { get => _appTitle; set => SetField(ref _appTitle, value); }
    public string Subtitle { get => _subtitle; set => SetField(ref _subtitle, value); }
    public Brush StatusDotBrush { get => _statusDotBrush; set => SetField(ref _statusDotBrush, value); }
    public string StatusDotTooltip { get => _statusDotTooltip; set => SetField(ref _statusDotTooltip, value); }
    public string PinGlyph { get => _pinGlyph; set => SetField(ref _pinGlyph, value); }
    public string PinButtonText { get => _pinButtonText; set => SetField(ref _pinButtonText, value); }
    public Brush PinBtnBackground { get => _pinBtnBackground; set => SetField(ref _pinBtnBackground, value); }
    public Brush PinBtnForeground { get => _pinBtnForeground; set => SetField(ref _pinBtnForeground, value); }
    public Brush PinBtnBorder { get => _pinBtnBorder; set => SetField(ref _pinBtnBorder, value); }
    public string BindGlyph { get => _bindGlyph; set => SetField(ref _bindGlyph, value); }
    public string BindButtonText { get => _bindButtonText; set => SetField(ref _bindButtonText, value); }
    public Brush BindBtnBackground { get => _bindBtnBackground; set => SetField(ref _bindBtnBackground, value); }
    public Brush BindBtnForeground { get => _bindBtnForeground; set => SetField(ref _bindBtnForeground, value); }
    public Brush BindBtnBorder { get => _bindBtnBorder; set => SetField(ref _bindBtnBorder, value); }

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

    private readonly ObservableCollection<RuleRowViewModel> _ruleRows = [];
    private readonly ObservableCollection<DesktopWindowRowViewModel> _windowRows = [];

    private bool _allowRealClose;
    private bool _suppressUiEvents;
    private bool _onboardingPromptPending;

    private static readonly SolidColorBrush s_inkBrush = new(Color.FromArgb(255, 9, 9, 11));
    private static readonly SolidColorBrush s_whiteBrush = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush s_softBgBrush = new(Color.FromArgb(255, 244, 244, 245));
    private static readonly SolidColorBrush s_borderBrush = new(Color.FromArgb(255, 228, 228, 231));
    private static readonly SolidColorBrush s_mutedBadgeBg = new(Color.FromArgb(255, 236, 253, 245));
    private static readonly SolidColorBrush s_mutedBadgeFg = new(Color.FromArgb(255, 21, 128, 61));
    private static readonly SolidColorBrush s_dotActiveBrush = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_dotInactiveBrush = new(Color.FromArgb(255, 203, 213, 225));
    private static readonly SolidColorBrush s_starActiveBrush = new(Color.FromArgb(255, 245, 158, 11));
    private static readonly SolidColorBrush s_starIdleBrush = new(Color.FromArgb(255, 161, 161, 170));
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

        // Glassmorphism / Acrylic Backdrop Blur
        try
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
        catch
        {
            // Graceful fallback to high-contrast light tint if GPU acrylic unavailable
        }

        // Custom Modern Minimalist TitleBar
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = _appWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = Color.FromArgb(255, 9, 9, 11);
            tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 161, 161, 170);
            tb.ButtonHoverBackgroundColor = Color.FromArgb(22, 9, 9, 11);
            tb.ButtonHoverForegroundColor = Color.FromArgb(255, 9, 9, 11);
            tb.ButtonPressedBackgroundColor = Color.FromArgb(38, 9, 9, 11);
        }

        // Connect shared ThemeShadow receiver for soft diffuse multi-layered shadows (shadow-sm)
        var cardShadow = new ThemeShadow();
        cardShadow.Receivers.Add(ShadowReceiverCanvas);
        LeftControlCard.Shadow = cardShadow;
        RulesCard.Shadow = cardShadow;
        WindowsCard.Shadow = cardShadow;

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

        RulesItemsControl.ItemsSource = _ruleRows;
        WindowsItemsControl.ItemsSource = _windowRows;

        _prefMap[PreferenceKeys.AutoStart] = (PrefRowAutoStart, StarBtnAutoStart, StarIconAutoStart);
        _prefMap[PreferenceKeys.Fullscreen] = (PrefRowFullscreen, StarBtnFullscreen, StarIconFullscreen);
        _prefMap[PreferenceKeys.HideTray] = (PrefRowHideTray, StarBtnHideTray, StarIconHideTray);
        _prefMap[PreferenceKeys.DesktopDbl] = (PrefRowDesktopDbl, StarBtnDesktopDbl, StarIconDesktopDbl);
        _prefMap[PreferenceKeys.PinBorder] = (PrefRowPinBorder, StarBtnPinBorder, StarIconPinBorder);
        _prefMap[PreferenceKeys.TrayDeepHide] = (PrefRowTrayDeepHide, StarBtnTrayDeepHide, StarIconTrayDeepHide);
        _prefMap[PreferenceKeys.GlobalSpacing] = (PrefRowGlobalSpacing, StarBtnGlobalSpacing, StarIconGlobalSpacing);

        RefreshAllViews();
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
        RefreshRulesList(runningProcs, candidates);
        RefreshWindowsList(candidates);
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
            if (TglTrayDeepHide.IsOn != cfg.TrayDeepHide.Enabled) TglTrayDeepHide.IsOn = cfg.TrayDeepHide.Enabled;
            TxtTrayDeepHideHint.Text = TrayPrivacyDialogs.DescribeHint(cfg);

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

            TxtWindowsSubtitle.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.TogglePinWindow)
                ? "一键钉住最前端，或点击右侧按钮立即贴边隐藏 / 取消隐藏"
                : $"一键钉住最前端 ({cfg.Hotkeys.TogglePinWindow})，或点击立即贴边隐藏 / 取消隐藏";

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

    private void RefreshRulesList(HashSet<string>? runningProcs = null, List<DesktopWindowCandidate>? candidates = null)
    {
        _suppressUiEvents = true;
        try
        {
            var cfg = App.Current.Config;
            candidates ??= NativeMethods.EnumDesktopApplicationWindows();
            runningProcs ??= CollectRunningProcessNames(candidates);

            // Sort display order: running apps first (alphabetical zh-CN / A-Z), non-running apps behind
            var orderedTargets = cfg.Targets
                .OrderByDescending(r => runningProcs.Contains(r.ProcessName))
                .ThenBy(r => r.DisplayName, s_zhAlphaComparer)
                .ThenBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Remove deleted rules without touching surviving row visual trees
            var validIds = orderedTargets.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            for (int i = _ruleRows.Count - 1; i >= 0; i--)
            {
                if (!validIds.Contains(_ruleRows[i].Rule.Id))
                {
                    _ruleRows.RemoveAt(i);
                }
            }

            // Update existing rows in-place or insert newly added ones in sorted order
            for (int i = 0; i < orderedTargets.Count; i++)
            {
                var r = orderedTargets[i];
                bool isRunning = runningProcs.Contains(r.ProcessName);
                var liveWin = candidates.FirstOrDefault(w =>
                    string.Equals(w.ProcessName, r.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(r.ClassName) || string.Equals(w.ClassName, r.ClassName, StringComparison.Ordinal)));

                var existing = _ruleRows.FirstOrDefault(vm => vm.Rule.Id == r.Id);
                if (existing != null)
                {
                    ApplyRuleToViewModel(existing, r, cfg.PeekPixels, cfg.GlobalEdgeGap, isRunning, liveWin);
                    int curIdx = _ruleRows.IndexOf(existing);
                    if (curIdx != i && i < _ruleRows.Count)
                    {
                        _ruleRows.Move(curIdx, i);
                    }
                }
                else
                {
                    var vm = new RuleRowViewModel { Rule = r };
                    ApplyRuleToViewModel(vm, r, cfg.PeekPixels, cfg.GlobalEdgeGap, isRunning, liveWin);
                    if (i <= _ruleRows.Count)
                        _ruleRows.Insert(i, vm);
                    else
                        _ruleRows.Add(vm);
                }
            }

            bool isEmpty = _ruleRows.Count == 0;
            EmptyRulesState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            RulesScrollViewer.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private static void ApplyRuleToViewModel(
        RuleRowViewModel vm,
        BindTargetRule r,
        int globalPeek,
        int globalGap,
        bool isRunning,
        DesktopWindowCandidate? liveWin)
    {
        string primaryAppTitle = ResolveRulePrimaryAppTitle(r, liveWin);
        string filterSummary = r.DescribeFilter(globalPeek, globalGap);
        bool hasDistinctWinTitle = liveWin != null &&
                                   !IsWindowTitleRedundantWithAppTitle(liveWin.Title, primaryAppTitle, r.ProcessName);

        bool isActive = r.Enabled && isRunning;
        string dotTip = (r.Enabled, isRunning) switch
        {
            (true, true) => "运行中（已启用贴边规则）",
            (false, true) => "未启用（软件运行中，规则开关已关闭）",
            (true, false) => "未运行（已启用规则，启动软件后自动接管）",
            _ => "未运行 · 未启用"
        };

        vm.DisplayName = primaryAppTitle;
        vm.Summary = hasDistinctWinTitle
            ? $"{liveWin!.Title}  ·  {filterSummary}"
            : $"{r.ProcessName}.exe  ·  {filterSummary}";
        vm.Enabled = r.Enabled;
        vm.IsRunning = isRunning;
        vm.StatusDotBrush = isActive ? s_dotActiveBrush : s_dotInactiveBrush;
        vm.StatusDotTooltip = dotTip;
        vm.TaskbarGlyph = r.HideFromTaskbar ? "\uE73E" : "\uE7B3";
        vm.TaskbarButtonText = r.HideFromTaskbar ? "任务栏已隐" : "隐藏任务栏";
        vm.TaskbarBtnBackground = r.HideFromTaskbar ? s_inkBrush : s_softBgBrush;
        vm.TaskbarBtnForeground = r.HideFromTaskbar ? s_whiteBrush : s_inkBrush;
        vm.TaskbarBtnBorder = r.HideFromTaskbar ? s_inkBrush : s_borderBrush;
    }

    private void RefreshWindowsList(List<DesktopWindowCandidate>? candidates = null)
    {
        var cfg = App.Current.Config;
        var ctrl = App.Current.Controller;
        candidates ??= NativeMethods.EnumDesktopApplicationWindows();

        var validHwnds = candidates.Select(c => c.Hwnd).ToHashSet();
        for (int i = _windowRows.Count - 1; i >= 0; i--)
        {
            if (!validHwnds.Contains(_windowRows[i].Hwnd))
            {
                _windowRows.RemoveAt(i);
            }
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            var win = candidates[i];
            var existing = _windowRows.FirstOrDefault(vm => vm.Hwnd == win.Hwnd);
            if (existing != null)
            {
                ApplyWindowToViewModel(existing, win, cfg, ctrl);
                int curIdx = _windowRows.IndexOf(existing);
                if (curIdx != i && i < _windowRows.Count)
                {
                    _windowRows.Move(curIdx, i);
                }
            }
            else
            {
                var vm = new DesktopWindowRowViewModel { Candidate = win };
                ApplyWindowToViewModel(vm, win, cfg, ctrl);
                if (i <= _windowRows.Count)
                    _windowRows.Insert(i, vm);
                else
                    _windowRows.Add(vm);
            }
        }
    }

    private static void ApplyWindowToViewModel(
        DesktopWindowRowViewModel vm,
        DesktopWindowCandidate win,
        AppConfig cfg,
        EdgeHideController ctrl)
    {
        bool pinned = ctrl.IsWindowPinned(win.Hwnd);
        bool matched = cfg.Targets.Any(r =>
            r.Enabled && r.MatchesWindow(win.ProcessName, win.ClassName, win.Title, win.Width));

        bool isActive = pinned || matched;
        string dotTip = (pinned, matched) switch
        {
            (true, true) => "已启用贴边隐藏 · 已钉在最前端",
            (true, false) => "已钉在最前端",
            (false, true) => "已启用贴边隐藏",
            _ => "未启用贴边或置顶"
        };

        string appTitle = NativeMethods.ResolveAppFriendlyName(win.ProcessName, win.ExecutablePath, win.Title);
        string subtitle = IsWindowTitleRedundantWithAppTitle(win.Title, appTitle, win.ProcessName)
            ? $"{win.ProcessName}.exe  ·  {win.Width}×{win.Height}"
            : $"{win.Title}  ·  {win.ProcessName}.exe · {win.Width}×{win.Height}";

        vm.Candidate = win;
        vm.AppTitle = appTitle;
        vm.Subtitle = subtitle;
        vm.StatusDotBrush = isActive ? s_dotActiveBrush : s_dotInactiveBrush;
        vm.StatusDotTooltip = dotTip;
        vm.PinGlyph = pinned ? "\uE77A" : "\uE718";
        vm.PinButtonText = pinned ? "取消置顶" : "钉在最前端";
        vm.PinBtnBackground = pinned ? s_inkBrush : s_softBgBrush;
        vm.PinBtnForeground = pinned ? s_whiteBrush : s_inkBrush;
        vm.PinBtnBorder = pinned ? s_inkBrush : s_borderBrush;
        vm.BindGlyph = matched ? "\uE73E" : "\uE710";
        vm.BindButtonText = matched ? "已绑定" : "贴边";
        vm.BindBtnBackground = matched ? s_inkBrush : s_softBgBrush;
        vm.BindBtnForeground = matched ? s_whiteBrush : s_inkBrush;
        vm.BindBtnBorder = matched ? s_inkBrush : s_borderBrush;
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

    private void OnRuleSwitchToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (sender is ToggleSwitch ts && ts.Tag is BindTargetRule rule)
        {
            if (rule.Enabled == ts.IsOn) return;
            rule.Enabled = ts.IsOn;
            App.Current.NotifyRulesMutated();
            RefreshWindowsList();
        }
    }

    private void OnToggleRuleTaskbarClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is BindTargetRule rule)
        {
            rule.HideFromTaskbar = !rule.HideFromTaskbar;
            App.Current.NotifyRulesMutated();
            RefreshAllViews();
        }
    }

    private async void OnEditRuleRowClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen || Content.XamlRoot == null) return;
        if (sender is not Button btn || btn.Tag is not BindTargetRule rule) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            var dlg = new RuleEditDialog(rule, App.Current.Config.PeekPixels, App.Current.Config.GlobalEdgeGap)
            {
                XamlRoot = Content.XamlRoot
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

    private void OnDeleteRuleRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is BindTargetRule rule)
        {
            App.Current.Config.Targets.Remove(rule);
            App.Current.NotifyRulesMutated();
            RefreshAllViews();
        }
    }

    private void OnRefreshWindowsClick(object sender, RoutedEventArgs e)
    {
        RefreshAllViews();
    }

    private void OnPinWindowRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DesktopWindowCandidate win)
        {
            App.Current.Controller.TogglePinWindow(win.Hwnd);
            RefreshWindowsList();
        }
    }

    private void OnBindWindowRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DesktopWindowCandidate win)
            return;

        App.Current.Controller.ToggleWindowBindAndHide(win);
        RefreshAllViews();
    }

    private void OnExitAppClick(object sender, RoutedEventArgs e)
    {
        SaveCurrentWindowSize();
        App.Current.ExitCleanly();
    }
}
