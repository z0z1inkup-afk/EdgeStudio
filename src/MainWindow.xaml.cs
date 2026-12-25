using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SteamEdgeHide.UIEffects;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace SteamEdgeHide;

public enum WorkspaceRunState
{
    Offline = 0,
    Visible = 1,
    DockedHidden = 2,
    Minimized = 3,
    TrayBackground = 4
}

public sealed class WorkspaceAppRowViewModel : INotifyPropertyChanged
{
    private string _displayName = "";
    private string _summary = "";
    private bool _isRunning;
    private bool _canPin;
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
    private double _deleteGhostOpacity = 0.42;
    private double _pinGhostOpacity = 0.42;
    private double _hideGhostOpacity = 0.42;

    public required string RowKey { get; init; }
    public string ProcessName { get; set; } = "";
    public BindTargetRule? Rule { get; set; }
    public DesktopWindowCandidate? PrimaryWindow { get; set; }

    internal IntPtr LastWindowHwnd { get; set; }
    internal string LastWindowTitle { get; set; } = "";
    internal int LastWindowWidth { get; set; }
    internal int LastWindowHeight { get; set; }
    internal bool LastIsPinned { get; set; }
    internal bool LastTaskHidden { get; set; }
    internal bool LastTrayHidden { get; set; }
    internal bool LastIsElevatedBlocked { get; set; }
    internal string LastRuleFilterSignature { get; set; } = "";
    internal WorkspaceRunState LastRunState { get; set; } = WorkspaceRunState.Offline;
    internal bool LastCanPin { get; set; }
    internal int LastThemeEpoch { get; set; } = -1;
    internal bool IsInitialized { get; set; }

    public string DisplayName { get => _displayName; set => SetField(ref _displayName, value); }
    public string Summary { get => _summary; set => SetField(ref _summary, value); }
    public bool IsRunning { get => _isRunning; set => SetField(ref _isRunning, value); }
    public bool CanPin { get => _canPin; set => SetField(ref _canPin, value); }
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
    public double DeleteGhostOpacity { get => _deleteGhostOpacity; set => SetField(ref _deleteGhostOpacity, value); }
    public double PinGhostOpacity { get => _pinGhostOpacity; set => SetField(ref _pinGhostOpacity, value); }
    public double HideGhostOpacity { get => _hideGhostOpacity; set => SetField(ref _hideGhostOpacity, value); }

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
    private string _workspaceSearchQuery = "";
    private int _workspaceFilterMode; // 0: 全部, 1: 已贴边, 2: 运行中
    private SegmentedControlHost? _workspaceFilterSeg;

    private bool _allowRealClose;
    private bool _suppressUiEvents;
    private bool _onboardingPromptPending;
    private bool _hasLoadedHeroIllustration;
    private bool _hasPlayedInitialListStagger;

    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(2);
    private readonly DispatcherQueueTimer _autoRefreshTimer;
    private readonly DispatcherQueueTimer _idleTrimTimer;
    private bool _isWorkspaceRefreshInFlight;
    private bool _pendingForceRefresh;
    private bool _pendingForceRefreshGlobals;
    private int _themeEpoch;
    private List<DesktopWindowCandidate>? _lastCandidates;

    private bool ShouldRunAutoRefresh =>
        !_allowRealClose &&
        !App.Current.IsExiting &&
        _appWindow.IsVisible &&
        !NativeMethods.IsIconic(_hwnd) &&
        (_appWindow.Presenter is not OverlappedPresenter presenter ||
         presenter.State != OverlappedPresenterState.Minimized);

    private static SolidColorBrush s_textInkBrush => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static readonly SolidColorBrush s_dotActiveBrush = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_dotInactiveBrush = new(Color.FromArgb(255, 203, 213, 225));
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

        // Attach MD3 Squircle & Dual-Layer Elevation Shadows (Win10 compatible, subtle 1px border + major panel elevation)
        Md3SurfaceHelper.AttachToGrid(
            BrandHeroCard,
            cornerRadius: 20,
            fillBrush: ThemeManager.GetBrush("GlassCardBrush", Color.FromArgb(240, 249, 250, 252)),
            strokeBrush: ThemeManager.GetBrush("PanelBorderBrush", Color.FromArgb(255, 201, 211, 223)),
            strokeThickness: 1.0,
            isMajorPanel: false);
        Md3SurfaceHelper.AttachToGrid(
            LeftControlCard,
            cornerRadius: 20,
            fillBrush: ThemeManager.GetBrush("GlassCardBrush", Color.FromArgb(240, 249, 250, 252)),
            strokeBrush: ThemeManager.GetBrush("PanelBorderBrush", Color.FromArgb(255, 201, 211, 223)),
            strokeThickness: 1.0,
            isMajorPanel: true);
        Md3SurfaceHelper.AttachToGrid(
            WorkspaceCard,
            cornerRadius: 20,
            fillBrush: ThemeManager.GetBrush("WorkspaceCardBrush", Color.FromArgb(255, 249, 250, 252)),
            strokeBrush: ThemeManager.GetBrush("PanelBorderBrush", Color.FromArgb(255, 201, 211, 223)),
            strokeThickness: 1.0,
            isMajorPanel: true);

        // Attach tactile center-scale micro-interactions (no Translation shift, zero hit-test oscillation)
        InteractionMotionHelper.AttachTactilePressFeedback(BtnBrowseExe, hoverScale: 1.0f, pressScale: 0.975f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnPickWindow, hoverScale: 1.0f, pressScale: 0.975f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnRefreshWindows, hoverScale: 1.0f, pressScale: 0.975f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnToggleSlide, hoverScale: 1.0f, pressScale: 0.975f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnOpenHotkeys, hoverScale: 1.0f, pressScale: 0.975f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnExitApp, hoverScale: 1.0f, pressScale: 0.975f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnCheckUpdate, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnOpenBackupPortable, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnOpenPersonalization, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);
        InteractionMotionHelper.AttachTactilePressFeedback(BtnOpenGuide, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        _workspaceFilterSeg = new SegmentedControlHost(
            [
                new SegmentedOption("全部"),
                new SegmentedOption("已贴边"),
                new SegmentedOption("运行中")
            ],
            initialIndex: 0,
            compact: true,
            fixedWidth: 186);
        _workspaceFilterSeg.SelectionChanged += idx =>
        {
            _workspaceFilterMode = idx;
            RefreshWorkspaceList(_lastCandidates);
        };
        WorkspaceFilterSegHost.Child = _workspaceFilterSeg.Root;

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
        _appWindow.Changed += OnAppWindowChanged;
        VisibilityChanged += OnWindowVisibilityChanged;
        App.Current.UiStateChanged += OnAppStateChanged;
        App.Current.UpdateStatusChanged += OnUpdateStatusChanged;

        _autoRefreshTimer = DispatcherQueue.CreateTimer();
        _autoRefreshTimer.Interval = AutoRefreshInterval;
        _autoRefreshTimer.IsRepeating = true;
        _autoRefreshTimer.Tick += OnAutoRefreshTimerTick;

        _idleTrimTimer = DispatcherQueue.CreateTimer();
        _idleTrimTimer.Interval = TimeSpan.FromSeconds(4);
        _idleTrimTimer.IsRepeating = false;
        _idleTrimTimer.Tick += OnIdleTrimTimerTick;

        WorkspaceItemsControl.ItemsSource = _workspaceRows;
        OfflineRulesItemsControl.ItemsSource = _offlineRuleRows;

        RefreshUpdateButtonBadge();
        if (!startHidden)
        {
            LoadBrandHeroIllustration();
            RefreshAllViews();
        }
        UpdateAutoRefreshTimerState(triggerImmediateRefresh: false);
    }

    private void LoadBrandHeroIllustration()
    {
        if (_hasLoadedHeroIllustration) return;
        _hasLoadedHeroIllustration = true;
        try
        {
            string imgPath = Path.Combine(AppContext.BaseDirectory, "Assets", "brand_hero_3d.png");
            if (!File.Exists(imgPath))
            {
                imgPath = Path.Combine(AppConfig.BaseDir, "Assets", "brand_hero_3d.png");
            }
            if (File.Exists(imgPath))
            {
                BrandHero3dImage.Source = new BitmapImage(new Uri(imgPath, UriKind.Absolute));
            }
        }
        catch
        {
            // Keep clean tinted frame fallback when asset is missing
        }
    }

    public void ApplyCurrentTheme(PersonalizationSettings? overrideSettings = null)
    {
        _themeEpoch++;
        var p = overrideSettings ?? App.Current.Config.Personalization;
        ThemeManager.ApplyToWindow(this, _hwnd, _appWindow, p, customizeTitleBar: true);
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
        else if (msg is NativeMethods.WM_SIZE or NativeMethods.WM_SHOWWINDOW)
        {
            DispatcherQueue.TryEnqueue(() => UpdateAutoRefreshTimerState(triggerImmediateRefresh: true));
        }
        return NativeMethods.CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam);
    }

    public void ShowAndActivate()
    {
        LoadBrandHeroIllustration();
        RefreshAllViews();
        LocalizationService.ApplyToVisualTree(RootCanvasGrid);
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
        UpdateAutoRefreshTimerState(triggerImmediateRefresh: false);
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
        UpdateAutoRefreshTimerState(triggerImmediateRefresh: false);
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

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e) =>
        await OpenUpdateDialogAsync();

    public async Task OpenUpdateDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            await UpdateDialog.ShowAsync(root, App.Current.LatestUpdateResult);
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
            RefreshUpdateButtonBadge();
        }
    }

    private void OnUpdateStatusChanged(UpdateCheckResult? _)
    {
        DispatcherQueue.TryEnqueue(RefreshUpdateButtonBadge);
    }

    private void RefreshUpdateButtonBadge()
    {
        var res = App.Current.LatestUpdateResult;
        string ignored = App.Current.Config.Update.IgnoredVersion;
        if (res is { Success: true, HasUpdate: true, LatestRelease: not null } &&
            !string.Equals(ignored, res.LatestRelease.TagName, StringComparison.OrdinalIgnoreCase))
        {
            SettingsUiKit.ApplyButtonStyle(BtnCheckUpdate, "TonalSoftButtonStyle");
            BtnCheckUpdate.Height = 28;
            BtnCheckUpdate.Padding = new Thickness(10, 0, 10, 0);
            BtnCheckUpdate.CornerRadius = new CornerRadius(8);
            UpdateBadgeDot.Visibility = Visibility.Visible;
            TxtUpdateBtnLabel.Text = $"发现 {res.LatestRelease.TagName}";
            ToolTipService.SetToolTip(BtnCheckUpdate, $"发现新版本 {res.LatestRelease.TagName}，点击查看更新日志并一键在线更新");
        }
        else
        {
            SettingsUiKit.ApplyButtonStyle(BtnCheckUpdate, "SubtleGhostButtonStyle");
            BtnCheckUpdate.Height = 28;
            BtnCheckUpdate.Padding = new Thickness(10, 0, 10, 0);
            BtnCheckUpdate.CornerRadius = new CornerRadius(8);
            UpdateBadgeDot.Visibility = Visibility.Collapsed;
            TxtUpdateBtnLabel.Text = UpdateService.CurrentVersionDisplay;
            ToolTipService.SetToolTip(BtnCheckUpdate, $"当前版本 {UpdateService.CurrentVersionDisplay} · 点击检查更新");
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
        _autoRefreshTimer.Stop();
        _idleTrimTimer.Stop();
        _autoRefreshTimer.Tick -= OnAutoRefreshTimerTick;
        _idleTrimTimer.Tick -= OnIdleTrimTimerTick;
        _appWindow.Changed -= OnAppWindowChanged;
        VisibilityChanged -= OnWindowVisibilityChanged;
        App.Current.UiStateChanged -= OnAppStateChanged;
        App.Current.UpdateStatusChanged -= OnUpdateStatusChanged;
        if (_hIconBig != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_hIconBig);
            _hIconBig = IntPtr.Zero;
        }
        if (_hIconSmall != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_hIconSmall);
            _hIconSmall = IntPtr.Zero;
        }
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
            UpdateAutoRefreshTimerState(triggerImmediateRefresh: false);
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

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidVisibilityChange || args.DidPresenterChange)
        {
            UpdateAutoRefreshTimerState(triggerImmediateRefresh: true);
        }
    }

    private void OnWindowVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args)
    {
        UpdateAutoRefreshTimerState(triggerImmediateRefresh: true);
    }

    private void UpdateAutoRefreshTimerState(bool triggerImmediateRefresh = false)
    {
        bool active = ShouldRunAutoRefresh;

        if (active)
        {
            _idleTrimTimer.Stop();
            if (!_autoRefreshTimer.IsRunning)
            {
                _autoRefreshTimer.Start();
                if (triggerImmediateRefresh)
                {
                    _ = RefreshWorkspaceListAsync(force: false, refreshGlobalSwitches: false);
                }
            }
        }
        else
        {
            if (_autoRefreshTimer.IsRunning)
            {
                _autoRefreshTimer.Stop();
            }
            if (!_allowRealClose && !App.Current.IsExiting && !_appWindow.IsVisible)
            {
                _idleTrimTimer.Stop();
                _idleTrimTimer.Start();
            }
        }
    }

    private void OnIdleTrimTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_allowRealClose || App.Current.IsExiting || _appWindow.IsVisible || App.Current.IsModalDialogOpen)
            return;

        _lastCandidates = null;
        App.Current.TrimIdleMemory();
    }

    private void OnAutoRefreshTimerTick(DispatcherQueueTimer sender, object args)
    {
        _ = RefreshWorkspaceListAsync(force: false, refreshGlobalSwitches: false);
    }

    public void RefreshAllViews()
    {
        var candidates = NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true);
        var runningProcs = NativeMethods.GetRunningProcessNamesSnapshot();
        ApplyWorkspaceRefreshOnUiThread(candidates, runningProcs, refreshGlobalSwitches: true);
    }

    private async Task RefreshWorkspaceListAsync(bool force, bool refreshGlobalSwitches)
    {
        if (_allowRealClose || App.Current.IsExiting)
            return;

        if (!force && (!ShouldRunAutoRefresh || App.Current.IsModalDialogOpen))
            return;

        if (_isWorkspaceRefreshInFlight)
        {
            if (force)
            {
                _pendingForceRefresh = true;
                _pendingForceRefreshGlobals |= refreshGlobalSwitches;
            }
            return;
        }

        _isWorkspaceRefreshInFlight = true;
        try
        {
            var (candidates, runningProcs) = await Task.Run(() => (
                NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true),
                NativeMethods.GetRunningProcessNamesSnapshot()));
            if (_allowRealClose || App.Current.IsExiting)
                return;

            if (!force && (!ShouldRunAutoRefresh || App.Current.IsModalDialogOpen))
                return;

            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyWorkspaceRefreshOnUiThread(candidates, runningProcs, refreshGlobalSwitches);
            }
            else
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_allowRealClose || App.Current.IsExiting)
                        return;
                    if (!force && (!ShouldRunAutoRefresh || App.Current.IsModalDialogOpen))
                        return;
                    ApplyWorkspaceRefreshOnUiThread(candidates, runningProcs, refreshGlobalSwitches);
                });
            }
        }
        finally
        {
            _isWorkspaceRefreshInFlight = false;
            if (_pendingForceRefresh && !_allowRealClose && !App.Current.IsExiting)
            {
                bool pendingGlobals = _pendingForceRefreshGlobals;
                _pendingForceRefresh = false;
                _pendingForceRefreshGlobals = false;
                _ = RefreshWorkspaceListAsync(force: true, refreshGlobalSwitches: pendingGlobals);
            }
        }
    }

    private void ApplyWorkspaceRefreshOnUiThread(
        List<DesktopWindowCandidate> candidates,
        HashSet<string> runningProcs,
        bool refreshGlobalSwitches)
    {
        _lastCandidates = candidates;
        if (refreshGlobalSwitches)
        {
            RefreshGlobalSwitches();
        }
        RefreshWorkspaceList(candidates, runningProcs);
    }

    private void OnWorkspaceRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Grid rowGrid)
        {
            Md3SurfaceHelper.AttachToGrid(
                rowGrid,
                cornerRadius: 16,
                fillBrush: ThemeManager.GetBrush("HoverSurfaceBrush", Color.FromArgb(255, 240, 243, 247)),
                enableHoverElevation: true,
                enableSpring: true,
                hoverLiftY: -2.0f,
                strokeBrush: ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238)),
                strokeThickness: 1.0,
                isMajorPanel: false);
        }
    }

    private void OnGhostButtonLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            InteractionMotionHelper.AttachTactilePressFeedback(btn, hoverScale: 1.0f, pressScale: 0.94f, ownerWindow: this);
        }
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
            if (TxtAutoStartHint != null)
            {
                TxtAutoStartHint.Text = !autoStart
                    ? "登录系统后静默接管窗口"
                    : (app.IsElevatedTaskAutoStartActive()
                        ? "最高权限计划任务自启（免 UAC 接管提权软件）"
                        : "标准注册表静默自启");
            }
            if (TxtPresetsBtnLabel != null)
            {
                var activePreset = cfg.Presets.FirstOrDefault(p => string.Equals(p.Id, cfg.ActivePresetId, StringComparison.Ordinal));
                TxtPresetsBtnLabel.Text = activePreset != null ? $"预设: {activePreset.Name}" : "场景预设";
            }
            _workspaceFilterSeg?.RefreshTheme();
            if (TglFullscreen.IsOn != cfg.BlockOnFullscreen) TglFullscreen.IsOn = cfg.BlockOnFullscreen;

            string shapeLabel = cfg.Bookmark.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread
                ? (cfg.Bookmark.LuminousDisplayMode == LuminousDisplayMode.ExpandedList ? "常驻罗列" : "极简光丝")
                : "紧凑底座";

            bool engineRunning = !app.Controller.IsPaused;
            if (TglEdgeBookmark.IsOn != engineRunning)
                TglEdgeBookmark.IsOn = engineRunning;

            if (TglDesktopDbl.IsOn != cfg.DesktopDoubleClick.Enabled)
                TglDesktopDbl.IsOn = cfg.DesktopDoubleClick.Enabled;

            if (TglTrayDeepHide.IsOn != cfg.TrayDeepHide.Enabled)
                TglTrayDeepHide.IsOn = cfg.TrayDeepHide.Enabled;

            string bmModeHint = cfg.Bookmark.TriggerMode switch
            {
                BookmarkTriggerMode.EdgeBump => "极速甩边 · 高速撞击中段唤出",
                BookmarkTriggerMode.HoverClassic => $"传统悬停 {cfg.Bookmark.HoverDelayMs}ms 唤出",
                _ => "点击直出 · 失焦自动藏回"
            };
            string baseBookmarkHint = $"{shapeLabel} · {bmModeHint}";
            TxtEdgeBookmarkHint.Text = cfg.Bookmark.IsBookmarkTopmost ? baseBookmarkHint : $"{baseBookmarkHint} · 允许遮挡";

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
            ToolTipService.SetToolTip(BtnOpenPersonalization, $"个性化与主题 · {modeLabel} · {matLabel}");

            TxtDesktopDblHint.Text = cfg.DesktopDoubleClick.Mode switch
            {
                DesktopDoubleClickMode.ToggleSelectedRules => cfg.DesktopDoubleClick.SelectedRuleIds.Count > 0
                    ? $"指定 {cfg.DesktopDoubleClick.SelectedRuleIds.Count} 项软件贴边/唤出"
                    : "切换全部绑定软件贴边/唤出",
                DesktopDoubleClickMode.DockLastActiveWindow => "将刚选中的活动窗口贴边隐藏",
                _ => "双击空白处唤出/收起全部"
            };

            if (TglPinBorder.IsOn != cfg.PinBorder.Enabled)
                TglPinBorder.IsOn = cfg.PinBorder.Enabled;
            TxtPinBorderHint.Text = $"粗细 {cfg.PinBorder.Thickness}px · 圆角 {cfg.PinBorder.CornerRadius}px · {cfg.PinBorder.OpacityPercent}%";

            bool nhOn = cfg.NotificationHub.Enabled;
            if (TglNotificationHub.IsOn != nhOn)
                TglNotificationHub.IsOn = nhOn;
            if (nhOn)
            {
                string srcLabel = (cfg.NotificationHub.EnableWeChat, cfg.NotificationHub.EnableQQ) switch
                {
                    (true, true) => "微信 · QQ",
                    (true, false) => "仅微信",
                    (false, true) => "仅 QQ",
                    _ => "未选来源"
                };
                string cornerLabel = cfg.NotificationHub.AnchorCorner switch
                {
                    NotificationAnchorCorner.TopLeft => "左上",
                    NotificationAnchorCorner.BottomRight => "右下",
                    NotificationAnchorCorner.BottomLeft => "左下",
                    _ => "右上"
                };
                TxtNotificationHubHint.Text = $"{srcLabel} · {cornerLabel} ({cfg.NotificationHub.MarginRight}, {cfg.NotificationHub.MarginTop})";
            }
            else
            {
                TxtNotificationHubHint.Text = "在桌面角落推送微信/QQ新消息";
            }

            TxtToggleSlideBtn.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleSlide)
                ? "立即呼出 / 收起贴边窗口"
                : $"立即呼出 / 收起 ({cfg.Hotkeys.ToggleSlide})";

            TxtWorkspaceSubtitle.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.TogglePinWindow)
                ? "打开右侧开关即可自动贴边收纳，点「配置」可微调边缘与尺寸"
                : $"打开右侧开关即可自动贴边 · 按 {cfg.Hotkeys.TogglePinWindow} 可快速置顶窗口";
        }
        finally
        {
            _suppressUiEvents = false;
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
        WorkspaceRunState RunState,
        bool IsPinned,
        int Priority,
        string SortTitle);

    private void RefreshWorkspaceList(
        List<DesktopWindowCandidate>? candidates = null,
        HashSet<string>? runningProcs = null)
    {
        _suppressUiEvents = true;
        try
        {
            var cfg = App.Current.Config;
            var ctrl = App.Current.Controller;
            candidates ??= NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true);
            runningProcs ??= NativeMethods.GetRunningProcessNamesSnapshot();

            var existingRowMap = new Dictionary<string, WorkspaceAppRowViewModel>(
                _workspaceRows.Count + _offlineRuleRows.Count,
                StringComparer.Ordinal);
            foreach (var row in _workspaceRows)
            {
                existingRowMap[row.RowKey] = row;
            }
            foreach (var row in _offlineRuleRows)
            {
                existingRowMap.TryAdd(row.RowKey, row);
            }

            var claimedProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeEntries = new List<WorkspaceEntrySpec>();
            var offlineEntries = new List<WorkspaceEntrySpec>();

            // 1. 归并已存规则与当前活动进程/窗口（含贴边隐藏、最小化、后台托盘常驻）
            foreach (var r in cfg.Targets)
            {
                var matchedWin = PickBestCandidateForRule(r, candidates, ctrl);
                bool hasManaged = ctrl.TryGetManagedRuleStatus(r, out var managedWin, out var managedSlot);
                if (matchedWin == null && managedWin != null)
                {
                    matchedWin = managedWin;
                }

                WorkspaceRunState runState;
                if (hasManaged && managedSlot == BookmarkSlotState.Hidden)
                {
                    runState = WorkspaceRunState.DockedHidden;
                }
                else if ((hasManaged && managedSlot == BookmarkSlotState.Minimized) ||
                         (matchedWin != null && NativeMethods.IsIconic(matchedWin.Hwnd)))
                {
                    runState = WorkspaceRunState.Minimized;
                }
                else if (matchedWin != null)
                {
                    runState = WorkspaceRunState.Visible;
                }
                else if ((hasManaged && managedSlot == BookmarkSlotState.TrayResident) ||
                         runningProcs.Contains(r.ProcessName))
                {
                    runState = WorkspaceRunState.TrayBackground;
                }
                else
                {
                    runState = WorkspaceRunState.Offline;
                }

                bool isRunning = runState != WorkspaceRunState.Offline;
                bool isPinned = matchedWin != null && ctrl.IsWindowPinned(matchedWin.Hwnd);
                claimedProcs.Add(r.ProcessName);

                string rowKey = $"rule:{r.Id}";
                string title;
                if (existingRowMap.TryGetValue(rowKey, out var cachedRow) &&
                    cachedRow.IsInitialized &&
                    ReferenceEquals(cachedRow.Rule, r) &&
                    cachedRow.LastWindowHwnd == (matchedWin?.Hwnd ?? IntPtr.Zero) &&
                    !string.IsNullOrEmpty(cachedRow.DisplayName))
                {
                    title = cachedRow.DisplayName;
                }
                else
                {
                    title = ResolveRulePrimaryAppTitle(r, matchedWin);
                }

                if (isRunning)
                {
                    int priority = (r.Enabled || isPinned) ? 0 : 1;
                    activeEntries.Add(new WorkspaceEntrySpec(
                        rowKey, r.ProcessName, r, matchedWin, runState, isPinned, priority, title));
                }
                else if (r.Enabled)
                {
                    offlineEntries.Add(new WorkspaceEntrySpec(
                        rowKey, r.ProcessName, r, null, WorkspaceRunState.Offline, false, 2, title));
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
                WorkspaceRunState runState = NativeMethods.IsIconic(bestWin.Hwnd)
                    ? WorkspaceRunState.Minimized
                    : WorkspaceRunState.Visible;
                string rowKey = $"proc:{bestWin.ProcessName.ToLowerInvariant()}";
                string title;
                if (existingRowMap.TryGetValue(rowKey, out var cachedRow) &&
                    cachedRow.IsInitialized &&
                    cachedRow.Rule == null &&
                    cachedRow.LastWindowHwnd == bestWin.Hwnd &&
                    !string.IsNullOrEmpty(cachedRow.DisplayName))
                {
                    title = cachedRow.DisplayName;
                }
                else
                {
                    title = NativeMethods.ResolveAppFriendlyName(bestWin.ProcessName, bestWin.ExecutablePath, bestWin.Title);
                }

                int priority = isPinned ? 0 : 1;
                activeEntries.Add(new WorkspaceEntrySpec(
                    rowKey, bestWin.ProcessName, null, bestWin, runState, isPinned, priority, title));
            }

            int CompareEntries(WorkspaceEntrySpec a, WorkspaceEntrySpec b)
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                if (cmp != 0) return cmp;
                cmp = s_zhAlphaComparer.Compare(a.SortTitle, b.SortTitle);
                if (cmp != 0) return cmp;
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            }

            // 应用实时搜索词与状态筛选标签
            string q = (_workspaceSearchQuery ?? "").Trim();
            bool MatchesFilter(WorkspaceEntrySpec spec, bool isOffline)
            {
                if (_workspaceFilterMode == 1 && !(spec.Rule?.Enabled == true))
                    return false;
                if (_workspaceFilterMode == 2 && isOffline)
                    return false;
                if (q.Length > 0)
                {
                    bool hitName = spec.SortTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   spec.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   (spec.Win?.Title?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                                   (spec.Rule?.TitleFilter?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
                    if (!hitName) return false;
                }
                return true;
            }

            activeEntries = activeEntries.Where(e => MatchesFilter(e, isOffline: false)).ToList();
            offlineEntries = offlineEntries.Where(e => MatchesFilter(e, isOffline: true)).ToList();
            if (q.Length > 0 && offlineEntries.Count > 0)
            {
                _offlineExpanded = true;
            }

            activeEntries.Sort(CompareEntries);
            offlineEntries.Sort(CompareEntries);

            // 两阶段增量 Diff：严禁 Clear()，先逆序移除已退出/转移项，再原位更新或插入新项
            RemoveStaleRows(_workspaceRows, activeEntries);
            RemoveStaleRows(_offlineRuleRows, offlineEntries);

            UpsertAndOrderRows(_workspaceRows, activeEntries, cfg, _themeEpoch);
            UpsertAndOrderRows(_offlineRuleRows, offlineEntries, cfg, _themeEpoch);

            SyncOfflineSectionUi();

            bool isCompletelyEmpty = _workspaceRows.Count == 0 && _offlineRuleRows.Count == 0;
            EmptyWorkspaceState.Visibility = isCompletelyEmpty ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceScrollViewer.Visibility = isCompletelyEmpty ? Visibility.Collapsed : Visibility.Visible;
            if (LocalizationService.IsEnglish)
            {
                LocalizationService.ApplyToVisualTree(RootCanvasGrid);
            }

            if (!_hasPlayedInitialListStagger && _workspaceRows.Count > 0 && _appWindow.IsVisible)
            {
                _hasPlayedInitialListStagger = true;
                DispatcherQueue.TryEnqueue(() =>
                {
                    var containers = new List<UIElement>(8);
                    int n = Math.Min(8, _workspaceRows.Count);
                    for (int i = 0; i < n; i++)
                    {
                        if (WorkspaceItemsControl.ContainerFromIndex(i) is UIElement elem)
                            containers.Add(elem);
                    }
                    if (containers.Count > 0)
                    {
                        InteractionMotionHelper.AnimateStaggeredItems(containers, maxItems: 8, stepMs: 22);
                    }
                });
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private static void RemoveStaleRows(
        ObservableCollection<WorkspaceAppRowViewModel> target,
        List<WorkspaceEntrySpec> entries)
    {
        var validKeys = entries.Select(e => e.RowKey).ToHashSet(StringComparer.Ordinal);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!validKeys.Contains(target[i].RowKey))
            {
                target.RemoveAt(i);
            }
        }
    }

    private static void UpsertAndOrderRows(
        ObservableCollection<WorkspaceAppRowViewModel> target,
        List<WorkspaceEntrySpec> entries,
        AppConfig cfg,
        int themeEpoch)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            WorkspaceAppRowViewModel? existing = null;
            int curIdx = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(target[j].RowKey, e.RowKey, StringComparison.Ordinal))
                {
                    existing = target[j];
                    curIdx = j;
                    break;
                }
            }

            if (existing != null)
            {
                ApplyWorkspaceRow(existing, e.ProcessName, e.Rule, e.Win, e.RunState, e.IsPinned, cfg, themeEpoch, e.SortTitle);
                if (curIdx != i && i < target.Count)
                {
                    target.Move(curIdx, i);
                }
            }
            else
            {
                var vm = new WorkspaceAppRowViewModel { RowKey = e.RowKey };
                ApplyWorkspaceRow(vm, e.ProcessName, e.Rule, e.Win, e.RunState, e.IsPinned, cfg, themeEpoch, e.SortTitle);
                if (i <= target.Count)
                    target.Insert(i, vm);
                else
                    target.Add(vm);
            }
        }
    }

    private void SyncOfflineSectionUi(bool animate = false)
    {
        int count = _offlineRuleRows.Count;
        OfflineRulesSection.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtOfflineSectionHeader.Text = $"未运行的已配置软件 ({count})";
        bool showList = _offlineExpanded && count > 0;
        OfflineRulesItemsControl.Visibility = showList ? Visibility.Visible : Visibility.Collapsed;
        InteractionMotionHelper.AnimateChevronRotation(IconOfflineChevron, showList, immediate: !animate);
        if (animate && showList)
        {
            InteractionMotionHelper.AnimateSectionReveal(OfflineRulesItemsControl);
        }
    }

    private void OnToggleOfflineRulesClick(object sender, RoutedEventArgs e)
    {
        _offlineExpanded = !_offlineExpanded;
        SyncOfflineSectionUi(animate: true);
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
        WorkspaceRunState runState,
        bool isPinned,
        AppConfig cfg,
        int themeEpoch,
        string? cachedPrimaryTitle = null)
    {
        bool isRunning = runState != WorkspaceRunState.Offline;
        bool canPinWindow = win != null && win.Hwnd != IntPtr.Zero && NativeMethods.IsWindow(win.Hwnd);
        bool isEdgeEnabled = rule is { Enabled: true };
        bool taskHidden = rule is { HideFromTaskbar: true };
        bool trayHidden = cfg.TrayDeepHide.Enabled &&
                          cfg.TrayDeepHide.ProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase);
        bool elevatedBlocked = canPinWindow && NativeMethods.IsTargetWindowElevatedBlocked(win!.Hwnd);

        IntPtr winHwnd = win?.Hwnd ?? IntPtr.Zero;
        string winTitle = win?.Title ?? "";
        int winWidth = win?.Width ?? 0;
        int winHeight = win?.Height ?? 0;
        string filterSummary = rule != null
            ? rule.DescribeFilter(cfg.PeekPixels, cfg.GlobalEdgeGap)
            : string.Empty;

        // 全状态指纹短路：已存在行且所有状态、窗口句柄、标题、尺寸与主题均未变化时直接复用，零重算、零 UI 通知
        if (vm.IsInitialized &&
            vm.LastThemeEpoch == themeEpoch &&
            vm.LastWindowHwnd == winHwnd &&
            string.Equals(vm.ProcessName, processName, StringComparison.OrdinalIgnoreCase) &&
            ReferenceEquals(vm.Rule, rule) &&
            vm.IsRunning == isRunning &&
            vm.LastRunState == runState &&
            vm.LastCanPin == canPinWindow &&
            vm.IsEdgeEnabled == isEdgeEnabled &&
            vm.LastIsPinned == isPinned &&
            vm.LastTaskHidden == taskHidden &&
            vm.LastTrayHidden == trayHidden &&
            vm.LastIsElevatedBlocked == elevatedBlocked &&
            vm.LastWindowWidth == winWidth &&
            vm.LastWindowHeight == winHeight &&
            string.Equals(vm.LastWindowTitle, winTitle, StringComparison.Ordinal) &&
            string.Equals(vm.LastRuleFilterSignature, filterSummary, StringComparison.Ordinal))
        {
            vm.PrimaryWindow = win;
            return;
        }

        string primaryTitle = !string.IsNullOrEmpty(cachedPrimaryTitle)
            ? cachedPrimaryTitle
            : (rule != null
                ? ResolveRulePrimaryAppTitle(rule, win)
                : NativeMethods.ResolveAppFriendlyName(processName, win?.ExecutablePath, win?.Title));

        bool anyIconHidden = taskHidden || trayHidden;

        string summary;
        if (rule != null)
        {
            string suffix = string.IsNullOrWhiteSpace(filterSummary) ? $"{processName}.exe" : filterSummary;
            summary = runState switch
            {
                WorkspaceRunState.DockedHidden => $"贴边隐藏中  ·  {suffix}",
                WorkspaceRunState.Minimized => $"已最小化  ·  {suffix}",
                WorkspaceRunState.TrayBackground => $"后台运行中  ·  {suffix}",
                WorkspaceRunState.Offline => $"未运行  ·  {suffix}",
                _ => (win != null && !IsWindowTitleRedundantWithAppTitle(win.Title, primaryTitle, processName))
                    ? $"{win.Title}  ·  {suffix}"
                    : $"{processName}.exe  ·  {suffix}"
            };
        }
        else if (win != null)
        {
            summary = runState == WorkspaceRunState.Minimized
                ? $"已最小化  ·  {processName}.exe · {win.Width}×{win.Height}"
                : (IsWindowTitleRedundantWithAppTitle(win.Title, primaryTitle, processName)
                    ? $"{processName}.exe  ·  {win.Width}×{win.Height}"
                    : $"{win.Title}  ·  {processName}.exe · {win.Width}×{win.Height}");
        }
        else
        {
            summary = $"{processName}.exe";
        }

        if (elevatedBlocked)
        {
            summary = $"管理员权限窗口（需以管理员运行 EdgeStudio 控制） · {summary}";
        }

        bool isActive = (isEdgeEnabled && isRunning) || isPinned;
        string dotTip = elevatedBlocked
            ? "目标软件以管理员权限运行（UIPI 隔离），请以管理员身份启动 EdgeStudio 后再贴边或隐藏"
            : (runState, isEdgeEnabled, isPinned) switch
            {
                (WorkspaceRunState.Offline, true, _) => "未运行 · 已启用贴边规则，启动后自动接管",
                (WorkspaceRunState.Offline, false, _) => "未运行 · 规则开关已关闭",
                (_, true, true) => "运行中 · 已启用贴边隐藏且钉在最前端",
                (WorkspaceRunState.DockedHidden, true, false) => "运行中 · 当前正贴边隐藏在屏幕边缘",
                (WorkspaceRunState.Minimized, true, false) => "运行中 · 窗口已最小化并保持书签常驻",
                (WorkspaceRunState.TrayBackground, true, false) => "运行中 · 当前在后台或系统托盘运行",
                (_, true, false) => "运行中 · 已启用贴边隐藏",
                (_, false, true) => "运行中 · 已钉在最前端",
                _ => "运行中 · 未启用贴边或置顶"
            };

        vm.ProcessName = processName;
        vm.Rule = rule;
        vm.PrimaryWindow = win;
        vm.DisplayName = primaryTitle;
        vm.Summary = summary;
        vm.IsRunning = isRunning;
        vm.CanPin = canPinWindow;
        vm.LastIsElevatedBlocked = elevatedBlocked;
        vm.RowOpacity = isRunning ? 1.0 : 0.78;
        vm.HasRule = rule != null;
        vm.DeleteIconForeground = rule != null
            ? ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38))
            : ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122));
        vm.DeleteTooltip = rule != null
            ? "移除此软件的贴边规则（不会关闭软件，窗口自动还原）"
            : "此软件还没开启贴边规则，打开右侧开关或点「配置」即可添加";
        vm.IsEdgeEnabled = isEdgeEnabled;
        vm.StatusDotBrush = isActive ? s_dotActiveBrush : s_dotInactiveBrush;
        vm.StatusDotTooltip = dotTip;

        var accentBrush = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
        vm.PinGlyph = isPinned ? "\uE77A" : "\uE718";
        vm.PinBtnBackground = new SolidColorBrush(Colors.Transparent);
        vm.PinBtnForeground = isPinned
            ? accentBrush
            : (canPinWindow ? s_textInkBrush : ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122)));
        vm.PinBtnBorder = new SolidColorBrush(Colors.Transparent);
        vm.PinTooltip = !isRunning
            ? "软件还没启动，打开窗口后才能置顶"
            : (!canPinWindow
                ? "软件在后台运行，先打开主窗口再置顶"
                : (isPinned ? "已置顶在最前面，点击取消" : "点击让此窗口保持在最前面"));

        vm.HideIconBtnBackground = new SolidColorBrush(Colors.Transparent);
        vm.HideIconBtnForeground = anyIconHidden ? accentBrush : s_textInkBrush;
        vm.HideIconBtnBorder = new SolidColorBrush(Colors.Transparent);
        vm.EyeOpenVisibility = anyIconHidden ? Visibility.Collapsed : Visibility.Visible;
        vm.EyeClosedVisibility = anyIconHidden ? Visibility.Visible : Visibility.Collapsed;
        vm.HideIconTooltip = (taskHidden, trayHidden) switch
        {
            (true, true) => "已隐藏任务栏和托盘图标，点击立即恢复显示",
            (true, false) => "已隐藏任务栏图标，点击切换隐身/恢复",
            (false, true) => "已隐藏托盘图标，点击切换隐身/恢复",
            _ => "点击一键隐藏该软件的任务栏与托盘图标"
        };

        vm.DeleteGhostOpacity = rule != null ? 0.95 : 0.58;
        vm.PinGhostOpacity = isPinned ? 1.0 : (canPinWindow ? 0.92 : 0.62);
        vm.HideGhostOpacity = anyIconHidden ? 1.0 : 0.88;

        vm.LastWindowHwnd = winHwnd;
        vm.LastWindowTitle = winTitle;
        vm.LastWindowWidth = winWidth;
        vm.LastWindowHeight = winHeight;
        vm.LastIsPinned = isPinned;
        vm.LastTaskHidden = taskHidden;
        vm.LastTrayHidden = trayHidden;
        vm.LastRuleFilterSignature = filterSummary;
        vm.LastRunState = runState;
        vm.LastCanPin = canPinWindow;
        vm.LastThemeEpoch = themeEpoch;
        vm.IsInitialized = true;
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

    private async void OnTrayDeepHideToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        await App.Current.SetTrayDeepHideAsync(TglTrayDeepHide.IsOn);
    }

    private void OnEdgeBookmarkToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.Controller.SetPaused(!TglEdgeBookmark.IsOn);
    }

    private void OnDesktopDblToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetDesktopDoubleClickEnabled(TglDesktopDbl.IsOn);
    }

    private void OnPinBorderToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetPinBorderEnabled(TglPinBorder.IsOn);
    }

    private void OnNotificationHubToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        App.Current.SetNotificationHubEnabled(TglNotificationHub.IsOn);
    }

    private async void OnOpenEdgeBookmarkSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenBookmarkSettingsDialogAsync();

    private async void OnOpenPersonalizationClick(object sender, RoutedEventArgs e) =>
        await OpenPersonalizationDialogAsync();

    private async void OnOpenDesktopDblSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenDesktopDblDialogAsync();

    private async void OnOpenPinBorderSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenPinBorderDialogAsync();

    private async void OnOpenNotificationHubSettingsClick(object sender, RoutedEventArgs e) =>
        await OpenNotificationHubDialogAsync();

    private async void OnOpenAutoStartSettingsClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;
        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PreferenceDialogs.ShowAutoStartModeDialogAsync(root, App.Current.Config))
            {
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    public async Task OpenNotificationHistoryDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;
        App.Current.IsModalDialogOpen = true;
        try
        {
            await NotificationHistoryDialog.ShowAsync(root);
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private void OnWorkspaceSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _workspaceSearchQuery = TxtWorkspaceSearch?.Text ?? "";
        RefreshWorkspaceList(_lastCandidates);
    }

    private async void OnPickWindowClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        var picked = await WindowPickerOverlay.PickWindowAsync(_hwnd);
        if (picked == null) return;

        if (NativeMethods.IsTargetWindowElevatedBlocked(picked.Hwnd))
        {
            await ShowElevatedWarningDialogAsync(picked.FriendlyName);
            return;
        }

        var cfg = App.Current.Config;
        var liveCandidates = NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true);
        int sameProcCount = liveCandidates.Count(w => string.Equals(w.ProcessName, picked.ProcessName, StringComparison.OrdinalIgnoreCase));

        var draft = new BindTargetRule
        {
            DisplayName = sameProcCount > 1 && !string.IsNullOrWhiteSpace(picked.Title)
                ? $"{picked.FriendlyName} - {picked.Title}"
                : picked.FriendlyName,
            ProcessName = picked.ProcessName,
            ExePath = picked.ExePath,
            ClassName = picked.ClassName,
            // 同进程存在多个窗口时默认填入该窗口标题关键字，实现单窗口精准贴边
            TitleFilter = sameProcCount > 1 ? picked.Title : "",
            RememberSize = true,
            EnableMultiFormMemory = true,
            AutoRedock = true,
            LastEdge = DockEdge.Right,
            Enabled = true
        };
        if (picked.Width > 0 && picked.Height > 0)
            draft.SeedInitialWindowForm(picked.Hwnd, picked.Width, picked.Height);

        await OpenPickedRuleDialogWithRepickSupportAsync(draft, isExisting: false);
    }

    private async Task OpenPickedRuleDialogWithRepickSupportAsync(BindTargetRule rule, bool isExisting)
    {
        while (true)
        {
            var root = await EnsureXamlRootReadyAsync();
            if (root == null) return;

            bool repickRequested = false;
            bool trayHidden = App.Current.Config.TrayDeepHide.ProcessNames.Any(p =>
                string.Equals(p, rule.ProcessName, StringComparison.OrdinalIgnoreCase));

            App.Current.IsModalDialogOpen = true;
            ContentDialogResult res;
            RuleEditDialog dlg;
            try
            {
                dlg = new RuleEditDialog(rule, trayHidden, isExistingRule: isExisting)
                {
                    XamlRoot = root,
                    RequestPickTargetWindow = () => repickRequested = true
                };
                res = await dlg.ShowAsync();
            }
            finally
            {
                App.Current.IsModalDialogOpen = false;
            }

            if (repickRequested)
            {
                var repicked = await WindowPickerOverlay.PickWindowAsync(_hwnd);
                if (repicked != null)
                {
                    rule.ProcessName = repicked.ProcessName;
                    rule.ExePath = repicked.ExePath;
                    rule.DisplayName = repicked.FriendlyName;
                    rule.ClassName = repicked.ClassName;
                    rule.TitleFilter = repicked.Title;
                }
                continue;
            }

            if (dlg.DeleteRequested && isExisting)
            {
                App.Current.Config.Targets.Remove(rule);
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
                return;
            }

            if (res == ContentDialogResult.Primary)
            {
                if (!isExisting)
                    App.Current.Config.Targets.Add(rule);

                var trayList = App.Current.Config.TrayDeepHide.ProcessNames;
                if (dlg.HideTrayIconSelected)
                {
                    if (!trayList.Any(p => string.Equals(p, rule.ProcessName, StringComparison.OrdinalIgnoreCase)))
                        trayList.Add(rule.ProcessName);
                }
                else
                {
                    trayList.RemoveAll(p => string.Equals(p, rule.ProcessName, StringComparison.OrdinalIgnoreCase));
                }

                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
            return;
        }
    }

    private async void OnCleanStaleOfflineRulesClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        var cfg = App.Current.Config;
        var running = NativeMethods.GetRunningProcessNamesSnapshot();
        var staleRules = cfg.Targets
            .Where(r => !running.Contains(r.ProcessName) &&
                        !string.IsNullOrWhiteSpace(r.ExePath) &&
                        !File.Exists(r.ExePath))
            .ToList();

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (staleRules.Count == 0)
            {
                var infoDlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: string.Empty);
                infoDlg.PrimaryButtonText = string.Empty;
                infoDlg.CloseButtonText = "知道了";
                infoDlg.DefaultButton = ContentDialogButton.Close;
                SettingsUiKit.ConfigureDialog(infoDlg, targetWidth: 420, minWidth: 360, maxWidth: 460, maxHeight: 280, xamlRoot: root);
                var infoBody = new StackPanel { Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 380, 300), Spacing = 10 };
                infoBody.Children.Add(SettingsUiKit.CreateDialogHeader("未发现失效规则", "当前所有离线规则对应的可执行文件路径均有效或为按进程名动态匹配。"));
                infoDlg.Content = infoBody;
                LocalizationService.ApplyToDialog(infoDlg);
                await infoDlg.ShowAsync();
                return;
            }

            var confirmDlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: $"确认清理 ({staleRules.Count})");
            confirmDlg.CloseButtonText = "取消";
            SettingsUiKit.ConfigureDialog(confirmDlg, targetWidth: 460, minWidth: 380, maxWidth: 500, maxHeight: 380, xamlRoot: root);
            var body = new StackPanel { Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 420, 320), Spacing = 10 };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                "清理失效离线规则",
                $"检测到 {staleRules.Count} 条离线软件的本地 .exe 文件已不存在（可能已卸载或移动）："));
            body.Children.Add(new TextBlock
            {
                Text = string.Join("、", staleRules.Take(10).Select(r => r.DisplayName)) + (staleRules.Count > 10 ? " ..." : ""),
                FontFamily = SettingsUiKit.EditorialFont,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
            });
            confirmDlg.Content = body;
            LocalizationService.ApplyToDialog(confirmDlg);
            if (await confirmDlg.ShowAsync() == ContentDialogResult.Primary)
            {
                foreach (var sr in staleRules)
                    cfg.Targets.Remove(sr);
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private async void OnOpenPresetsDialogClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            var cfg = App.Current.Config;
            var dlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: string.Empty);
            dlg.PrimaryButtonText = string.Empty;
            dlg.CloseButtonText = "关闭";
            dlg.DefaultButton = ContentDialogButton.Close;
            SettingsUiKit.ConfigureDialog(dlg, targetWidth: 540, minWidth: 460, maxWidth: 580, maxHeight: 580, xamlRoot: root);

            var body = new StackPanel { Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 500, 360), Spacing = 12 };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                "场景预设切换",
                "将当前开启贴边的软件组合保存为预设（如“办公模式”、“游戏模式”），随时一键批量切换"));

            var saveRow = new Grid { ColumnSpacing = 8 };
            saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var txtPresetName = new TextBox
            {
                PlaceholderText = "输入新场景名称（例如：工作模式 / 摸鱼模式）",
                Height = 34,
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5
            };
            var btnSaveCurrent = new Button
            {
                Content = "保存当前方案",
                Height = 34,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5
            };
            SettingsUiKit.ApplyButtonStyle(btnSaveCurrent, "PrimaryInkButtonStyle");
            Grid.SetColumn(txtPresetName, 0);
            Grid.SetColumn(btnSaveCurrent, 1);
            saveRow.Children.Add(txtPresetName);
            saveRow.Children.Add(btnSaveCurrent);
            body.Children.Add(SettingsUiKit.CreateCard("新建或更新预设", saveRow, new Thickness(12, 10, 12, 10)));

            var listHost = new StackPanel { Spacing = 8 };
            void RebuildPresetsList()
            {
                listHost.Children.Clear();
                if (cfg.Presets.Count == 0)
                {
                    listHost.Children.Add(new TextBlock
                    {
                        Text = LocalizationService.Tr("暂未保存任何场景预设。在上方输入名称即可保存当前各软件的贴边开关组合。", "No saved presets yet. Enter a name above to snapshot current active docked apps."),
                        FontFamily = SettingsUiKit.EditorialFont,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                    });
                    return;
                }

                foreach (var p in cfg.Presets.ToList())
                {
                    bool isActive = string.Equals(cfg.ActivePresetId, p.Id, StringComparison.Ordinal);
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    info.Children.Add(new TextBlock
                    {
                        Text = isActive ? $"✓ {p.Name}" : p.Name,
                        FontFamily = SettingsUiKit.FontMedium,
                        FontSize = 13,
                        Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
                    });
                    info.Children.Add(new TextBlock
                    {
                        Text = p.EnabledProcessNames.Count > 0
                            ? $"开启 {p.EnabledProcessNames.Count} 项：{string.Join("、", p.EnabledProcessNames.Take(5))}"
                            : "全部暂停贴边（纯净桌面）",
                        FontFamily = SettingsUiKit.EditorialFont,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                    });

                    var btnApply = new Button
                    {
                        Content = isActive ? "已启用" : "切换",
                        Height = 28,
                        Padding = new Thickness(12, 0, 12, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 12
                    };
                    SettingsUiKit.ApplyButtonStyle(btnApply, "RowActionButtonStyle");
                    var capturedPreset = p;
                    btnApply.Click += (_, _) =>
                    {
                        var enabledSet = capturedPreset.EnabledProcessNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
                        foreach (var r in cfg.Targets)
                            r.Enabled = enabledSet.Contains(r.ProcessName);
                        cfg.ActivePresetId = capturedPreset.Id;
                        App.Current.NotifyRulesMutated();
                        RefreshAllViews();
                        RebuildPresetsList();
                    };

                    var btnDel = new Button
                    {
                        Content = "删除",
                        Height = 28,
                        Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 12
                    };
                    SettingsUiKit.ApplyButtonStyle(btnDel, "DangerGhostButtonStyle");
                    btnDel.Click += (_, _) =>
                    {
                        cfg.Presets.Remove(capturedPreset);
                        if (string.Equals(cfg.ActivePresetId, capturedPreset.Id, StringComparison.Ordinal))
                            cfg.ActivePresetId = "";
                        App.Current.SaveConfigInternal();
                        RefreshGlobalSwitches();
                        RebuildPresetsList();
                    };

                    Grid.SetColumn(info, 0);
                    Grid.SetColumn(btnApply, 1);
                    Grid.SetColumn(btnDel, 2);
                    row.Children.Add(info);
                    row.Children.Add(btnApply);
                    row.Children.Add(btnDel);
                    listHost.Children.Add(row);
                }
            }

            btnSaveCurrent.Click += (_, _) =>
            {
                string name = (txtPresetName.Text ?? "").Trim();
                if (string.IsNullOrEmpty(name))
                    name = $"场景 {cfg.Presets.Count + 1}";

                var activeProcs = cfg.Targets
                    .Where(r => r.Enabled)
                    .Select(r => r.ProcessName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var existing = cfg.Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.EnabledProcessNames = activeProcs;
                    cfg.ActivePresetId = existing.Id;
                }
                else
                {
                    var created = new WorkspacePreset
                    {
                        Id = Guid.NewGuid().ToString("N")[..8],
                        Name = name,
                        EnabledProcessNames = activeProcs
                    };
                    cfg.Presets.Add(created);
                    cfg.ActivePresetId = created.Id;
                }

                txtPresetName.Text = "";
                App.Current.SaveConfigInternal();
                RefreshGlobalSwitches();
                RebuildPresetsList();
            };

            RebuildPresetsList();
            body.Children.Add(SettingsUiKit.CreateCard("已保存的场景方案", new ScrollViewer { MaxHeight = 240, Content = listHost }, new Thickness(12, 10, 12, 10)));
            dlg.Content = body;
            LocalizationService.ApplyToDialog(dlg);
            await dlg.ShowAsync();
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private async void OnOpenBackupPortableClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            var cfg = App.Current.Config;
            var dlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: string.Empty);
            dlg.PrimaryButtonText = string.Empty;
            dlg.CloseButtonText = "关闭";
            dlg.DefaultButton = ContentDialogButton.Close;
            SettingsUiKit.ConfigureDialog(dlg, targetWidth: 580, minWidth: 480, maxWidth: 620, maxHeight: 580, xamlRoot: root);

            var body = new StackPanel { Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 540, 380), Spacing = 12 };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                "配置备份迁移与真便携模式",
                "支持导入/导出脱敏 JSON 配置文件，或启用软件目录随 U 盘/同步盘漫游的真便携模式"));

            var txtPathInfo = new TextBlock
            {
                FontFamily = SettingsUiKit.EditorialFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            };
            void UpdatePathText()
            {
                txtPathInfo.Text = LocalizationService.Tr(
                    $"当前激活配置文件：{AppConfig.ConfigFilePath}",
                    $"Active config path: {AppConfig.ConfigFilePath}");
            }
            UpdatePathText();

            var statusMsg = new TextBlock
            {
                Visibility = Visibility.Collapsed,
                FontFamily = SettingsUiKit.EditorialFont,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 16, 185, 129))
            };

            // 1. 真便携模式开关
            var portableStack = new StackPanel { Spacing = 8 };
            var (portableRow, tglPortable, _) = SettingsUiKit.CreateToggleRow(
                "启用真便携模式（根目录 portable.flag）",
                "开启后所有规则直接保存在软件目录 config.json 中，换电脑或放 U 盘漫游不再清空规则",
                AppConfig.IsPortableModeEnabled);
            bool suppressPortableEvent = false;
            tglPortable.Toggled += (_, _) =>
            {
                if (suppressPortableEvent) return;
                if (!AppConfig.SetPortableMode(tglPortable.IsOn, cfg, out string? err))
                {
                    suppressPortableEvent = true;
                    tglPortable.IsOn = !tglPortable.IsOn;
                    suppressPortableEvent = false;
                    statusMsg.Text = $"切换便携模式失败（请检查目录写入权限）：{err}";
                    statusMsg.Visibility = Visibility.Visible;
                    return;
                }
                App.Current.RefreshConfigWatcherPath();
                UpdatePathText();
                statusMsg.Text = tglPortable.IsOn
                    ? "已开启真便携模式，配置已同步至软件根目录 config.json。"
                    : "已切回系统本地模式（%LocalAppData%\\EdgeStudio\\config.json）。";
                statusMsg.Visibility = Visibility.Visible;
            };
            portableStack.Children.Add(portableRow);
            portableStack.Children.Add(txtPathInfo);
            body.Children.Add(SettingsUiKit.CreateCard("存储模式", portableStack, new Thickness(14, 10, 14, 10)));

            // 2. 导出与导入
            var backupStack = new StackPanel { Spacing = 10 };
            var chkIncludePaths = new CheckBox
            {
                Content = "导出时保留本机软件完整路径 (.exe)（跨不同电脑迁移建议取消勾选，按进程名自动匹配）",
                IsChecked = false,
                FontSize = 12
            };
            backupStack.Children.Add(chkIncludePaths);

            var btnRow = new Grid { ColumnSpacing = 10 };
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var btnExport = new Button
            {
                Content = "导出配置备份 (.json)",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5
            };
            SettingsUiKit.ApplyButtonStyle(btnExport, "SecondarySoftButtonStyle");

            var btnImport = new Button
            {
                Content = "导入配置备份 (.json)",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5
            };
            SettingsUiKit.ApplyButtonStyle(btnImport, "PrimaryInkButtonStyle");

            btnExport.Click += (_, _) =>
            {
                string defaultName = $"EdgeStudio_Backup_{DateTime.Now:yyyyMMdd}.json";
                string? savePath = NativeMethods.ShowSaveFileDialog(
                    _hwnd,
                    LocalizationService.Tr("导出 EdgeStudio 配置文件", "Export EdgeStudio Configuration"),
                    "JSON 配置文件 (*.json)\0*.json\0\0",
                    defaultName,
                    "json");
                if (string.IsNullOrWhiteSpace(savePath)) return;

                // 若托盘开启了密码锁，未验证状态下不导出受保护托盘名单以防绕过偷窥
                bool includeTray = !cfg.TrayDeepHide.IsProtected;
                if (cfg.ExportToFile(savePath, chkIncludePaths.IsChecked == true, includeTray, out string? err))
                {
                    statusMsg.Text = includeTray
                        ? $"配置已成功导出至：{savePath}（已自动剥离机器码与隐私哈希）"
                        : $"配置已成功导出至：{savePath}（因开启托盘隐私锁，已自动脱敏隐藏托盘名单）";
                    statusMsg.Visibility = Visibility.Visible;
                }
                else
                {
                    statusMsg.Text = $"导出失败：{err}";
                    statusMsg.Visibility = Visibility.Visible;
                }
            };

            btnImport.Click += (_, _) =>
            {
                string? openPath = NativeMethods.ShowOpenFileDialog(
                    _hwnd,
                    LocalizationService.Tr("选择要导入的 EdgeStudio 配置文件 (.json)", "Import EdgeStudio Configuration (.json)"),
                    "JSON 配置文件 (*.json)\0*.json\0所有文件 (*.*)\0*.*\0\0");
                if (string.IsNullOrWhiteSpace(openPath)) return;

                if (cfg.ImportFromFile(openPath, out string? err))
                {
                    App.Current.ApplyThemeSettings(cfg.Personalization);
                    App.Current.Hotkeys.ApplyHotkeys(cfg.Hotkeys, out _);
                    App.Current.NotifyRulesMutated();
                    RefreshAllViews();
                    statusMsg.Text = "配置导入成功并已立即生效！";
                    statusMsg.Visibility = Visibility.Visible;
                }
                else
                {
                    statusMsg.Text = $"导入失败：{err}";
                    statusMsg.Visibility = Visibility.Visible;
                }
            };

            Grid.SetColumn(btnExport, 0);
            Grid.SetColumn(btnImport, 1);
            btnRow.Children.Add(btnExport);
            btnRow.Children.Add(btnImport);
            backupStack.Children.Add(btnRow);
            body.Children.Add(SettingsUiKit.CreateCard("配置导入与导出", backupStack, new Thickness(14, 10, 14, 10)));
            body.Children.Add(statusMsg);

            dlg.Content = body;
            LocalizationService.ApplyToDialog(dlg);
            await dlg.ShowAsync();
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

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

    public async Task OpenNotificationHubDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PreferenceDialogs.ShowNotificationHubDialogAsync(
                    root,
                    App.Current.Config,
                    preview => App.Current.SendTestNotification(preview)))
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

    public async Task OpenBookmarkSettingsDialogAsync()
    {
        if (App.Current.IsModalDialogOpen) return;
        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        App.Current.IsModalDialogOpen = true;
        try
        {
            if (await PersonalizationDialogs.ShowBookmarkSettingsDialogAsync(
                root,
                App.Current.Config,
                isTopmost => App.Current.Controller.SetBookmarkTopmostPreview(isTopmost)))
            {
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }
        }
        finally
        {
            App.Current.Controller.SetBookmarkTopmostPreview(null);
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
            LocalizationService.ApplyToDialog(dlg);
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

        var liveCandidates = NativeMethods.EnumDesktopApplicationWindows(includeMinimized: true);
        var runningProcs = NativeMethods.GetRunningProcessNamesSnapshot();
        bool hasVisibleWindow = liveCandidates.Any(c =>
            string.Equals(c.ProcessName, procName, StringComparison.OrdinalIgnoreCase));
        bool isRunningInBg = runningProcs.Contains(procName);
        if (!hasVisibleWindow && !isRunningInBg)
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
        _ = RefreshWorkspaceListAsync(force: true, refreshGlobalSwitches: true);
    }

    private void OnPinRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is WorkspaceAppRowViewModel row &&
            row.PrimaryWindow != null &&
            row.PrimaryWindow.Hwnd != IntPtr.Zero &&
            NativeMethods.IsWindow(row.PrimaryWindow.Hwnd))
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
            SettingsUiKit.ConfigureDialog(dlg, targetWidth: 440, minWidth: 380, maxWidth: 480, maxHeight: 360, xamlRoot: root);
            dlg.Opened += (s, _) =>
            {
                // 破坏性确认操作主按钮使用警示红语义
                if (FindDialogPrimaryButton(s) is { } priBtn)
                {
                    SettingsUiKit.ApplyButtonStyle(priBtn, "DangerOutlineButtonStyle");
                    priBtn.Height = 36;
                    priBtn.CornerRadius = new CornerRadius(8);
                    priBtn.Padding = new Thickness(16, 0, 16, 0);
                    priBtn.FontFamily = SettingsUiKit.FontMedium;
                    priBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
                    priBtn.Background = ThemeManager.GetBrush("DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
                    priBtn.BorderBrush = ThemeManager.GetBrush("DangerBorderBrush", Color.FromArgb(255, 248, 180, 180));
                    priBtn.Foreground = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
                }
            };
            var content = new StackPanel
            {
                Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 400, 320),
                Spacing = 12,
                Padding = new Thickness(0, 4, 4, 4)
            };
            content.Children.Add(PreferenceDialogs.CreateDialogHeader(
                "确认移除软件规则？",
                $"即将删除「{row.DisplayName} ({targetRule.ProcessName}.exe)」的贴边记忆、独立配置与图标隐藏设置。"));
            content.Children.Add(new TextBlock
            {
                Text = "软件进程本身不会被关闭，当前贴边或隐藏中的窗口与图标将立即还原显示。",
                FontFamily = SettingsUiKit.FontRegular,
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
            if (row.PrimaryWindow != null && NativeMethods.IsTargetWindowElevatedBlocked(row.PrimaryWindow.Hwnd))
            {
                await ShowElevatedWarningDialogAsync(row.DisplayName);
                return;
            }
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

    public async Task OpenRuleEditDialogByRuleIdAsync(string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId) || App.Current.IsModalDialogOpen) return;
        var cfg = App.Current.Config;
        var targetRule = cfg.Targets.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
        if (targetRule == null) return;

        var root = await EnsureXamlRootReadyAsync();
        if (root == null) return;

        bool wasTrayHidden = cfg.TrayDeepHide.Enabled &&
                             cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase);
        bool saved = false;
        bool deleteRequested = false;
        bool newHideTray = wasTrayHidden;

        while (true)
        {
            bool repick = false;
            App.Current.IsModalDialogOpen = true;
            try
            {
                var dlg = new RuleEditDialog(
                    targetRule,
                    isTrayIconHidden: newHideTray,
                    isExistingRule: true)
                {
                    XamlRoot = root,
                    RequestPickTargetWindow = () => repick = true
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

            if (repick)
            {
                var picked = await WindowPickerOverlay.PickWindowAsync(_hwnd);
                if (picked != null)
                {
                    targetRule.ProcessName = picked.ProcessName;
                    targetRule.ExePath = picked.ExePath;
                    targetRule.DisplayName = picked.FriendlyName;
                    targetRule.ClassName = picked.ClassName;
                    targetRule.TitleFilter = picked.Title;
                }
                continue;
            }
            break;
        }

        if (deleteRequested)
        {
            cfg.Targets.Remove(targetRule);
            cfg.TrayDeepHide.ProcessNames.RemoveAll(n => string.Equals(n, targetRule.ProcessName, StringComparison.OrdinalIgnoreCase));
            App.Current.NotifyRulesMutated();
            RefreshAllViews();
        }
        else if (saved)
        {
            if (newHideTray != wasTrayHidden)
            {
                if (newHideTray)
                {
                    if (!cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase))
                        cfg.TrayDeepHide.ProcessNames.Add(targetRule.ProcessName);
                    cfg.TrayDeepHide.Enabled = true;
                }
                else
                {
                    cfg.TrayDeepHide.ProcessNames.RemoveAll(n => string.Equals(n, targetRule.ProcessName, StringComparison.OrdinalIgnoreCase));
                }
            }
            App.Current.NotifyRulesMutated();
            RefreshAllViews();
        }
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

        while (true)
        {
            bool repick = false;
            App.Current.IsModalDialogOpen = true;
            try
            {
                var dlg = new RuleEditDialog(
                    targetRule,
                    isTrayIconHidden: newHideTray,
                    isExistingRule: isExistingRule)
                {
                    XamlRoot = Content.XamlRoot,
                    RequestPickTargetWindow = () => repick = true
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

            if (repick)
            {
                var picked = await WindowPickerOverlay.PickWindowAsync(_hwnd);
                if (picked != null)
                {
                    targetRule.ProcessName = picked.ProcessName;
                    targetRule.ExePath = picked.ExePath;
                    targetRule.DisplayName = picked.FriendlyName;
                    targetRule.ClassName = picked.ClassName;
                    targetRule.TitleFilter = picked.Title;
                }
                continue;
            }
            break;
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

    private async void OnRowEdgeSwitchToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (sender is not ToggleSwitch ts || ts.Tag is not WorkspaceAppRowViewModel row)
            return;

        if (ts.IsOn)
        {
            if (row.PrimaryWindow != null && NativeMethods.IsTargetWindowElevatedBlocked(row.PrimaryWindow.Hwnd))
            {
                _suppressUiEvents = true;
                ts.IsOn = false;
                _suppressUiEvents = false;
                await ShowElevatedWarningDialogAsync(row.DisplayName);
                return;
            }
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

    private async Task ShowElevatedWarningDialogAsync(string appName)
    {
        if (App.Current.IsModalDialogOpen || Content.XamlRoot == null) return;
        App.Current.IsModalDialogOpen = true;
        try
        {
            var dlg = PreferenceDialogs.CreateStyledDialog(Content.XamlRoot, primaryText: "以管理员身份重启");
            dlg.CloseButtonText = "稍后";
            dlg.DefaultButton = ContentDialogButton.Primary;
            SettingsUiKit.ConfigureDialog(dlg, targetWidth: 460, minWidth: 380, maxWidth: 500, maxHeight: 380, xamlRoot: Content.XamlRoot);

            var body = new StackPanel
            {
                Width = SettingsUiKit.ComputeResponsiveContentWidth(Content.XamlRoot, 420, 320),
                Spacing = 12
            };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                "需要管理员权限",
                $"「{appName}」正以管理员身份运行（受 Windows UIPI 隔离限制）"));
            body.Children.Add(new TextBlock
            {
                Text = "普通权限下的 EdgeStudio 无法移动或隐藏管理员权限窗口。\n\n点击下方「以管理员身份重启」即可一键提权接管；若希望开机自动接管管理员软件且不弹 UAC，可在主界面点击「开机自动启动」开启任务计划高权限自启。",
                TextWrapping = TextWrapping.Wrap,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 13,
                LineHeight = 20,
                Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
            });
            dlg.Content = body;
            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary)
            {
                if (!App.Current.RestartAsAdministrator(out string? err) && !string.IsNullOrWhiteSpace(err))
                {
                    App.Current.ShowTrayToast("提权未完成", err, warning: true);
                }
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
    }

    private static Button? FindDialogPrimaryButton(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button btn && string.Equals(btn.Name, "PrimaryButton", StringComparison.Ordinal))
                return btn;
            var nested = FindDialogPrimaryButton(child);
            if (nested != null)
                return nested;
        }
        return null;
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

        var draft = new BindTargetRule
        {
            DisplayName = string.IsNullOrWhiteSpace(row.DisplayName) ? row.ProcessName : row.DisplayName,
            ProcessName = row.ProcessName,
            RememberSize = true,
            EnableMultiFormMemory = true,
            SavedWidth = 0,
            SavedHeight = 0,
            AutoRedock = true,
            LastEdge = edge,
            LastOffset = offset,
            Enabled = enabledByDefault
        };

        if (win != null && win.Hwnd != IntPtr.Zero && win.Width > 0 && win.Height > 0)
        {
            draft.SeedInitialWindowForm(win.Hwnd, win.Width, win.Height);
        }
        else if (win != null)
        {
            draft.SavedWidth = win.Width;
            draft.SavedHeight = win.Height;
        }

        return draft;
    }

    private void OnExitAppClick(object sender, RoutedEventArgs e)
    {
        SaveCurrentWindowSize();
        App.Current.ExitCleanly();
    }
}
