using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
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
    private double _deleteGhostOpacity = 0.68;
    private double _pinGhostOpacity = 0.42;
    private double _hideGhostOpacity = 0.42;
    private ImageSource? _appIconSource;
    private Visibility _appIconVisibility = Visibility.Collapsed;
    private Visibility _fallbackMonogramVisibility = Visibility.Visible;
    private string _fallbackMonogram = "";
    private bool _isRowHovered;

    public required string RowKey { get; init; }
    public string ProcessName { get; set; } = "";
    public BindTargetRule? Rule { get; set; }
    public DesktopWindowCandidate? PrimaryWindow { get; set; }

    internal string AppIconKey { get; set; } = "";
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
    internal AppLanguage LastLanguage { get; set; } = (AppLanguage)(-1);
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
    public ImageSource? AppIconSource { get => _appIconSource; set => SetField(ref _appIconSource, value); }
    public Visibility AppIconVisibility { get => _appIconVisibility; set => SetField(ref _appIconVisibility, value); }
    public Visibility FallbackMonogramVisibility { get => _fallbackMonogramVisibility; set => SetField(ref _fallbackMonogramVisibility, value); }
    public string FallbackMonogram { get => _fallbackMonogram; set => SetField(ref _fallbackMonogram, value); }

    public bool IsRowHovered
    {
        get => _isRowHovered;
        set
        {
            if (_isRowHovered == value) return;
            _isRowHovered = value;
            RefreshDeleteIconVisual();
        }
    }

    public void SetAppIcon(ImageSource? source)
    {
        AppIconSource = source;
        AppIconVisibility = source != null ? Visibility.Visible : Visibility.Collapsed;
        FallbackMonogramVisibility = source != null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void RefreshDeleteIconVisual()
    {
        if (!_hasRule)
        {
            DeleteIconForeground = ThemeManager.GetBrush("InkSubtleBrush", Color.FromArgb(255, 161, 161, 170));
            DeleteGhostOpacity = 0.36;
            return;
        }

        if (_isRowHovered)
        {
            DeleteIconForeground = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
            DeleteGhostOpacity = 0.94;
        }
        else
        {
            DeleteIconForeground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122));
            DeleteGhostOpacity = 0.68;
        }
    }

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
    private bool _lastHighContrast = ThemeManager.IsHighContrast();
    private List<DesktopWindowCandidate>? _lastCandidates;
    private readonly Dictionary<string, ImageSource> _appIconImageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _appIconMissUntilTick = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inFlightIconKeys = new(StringComparer.OrdinalIgnoreCase);

    private bool ShouldRunAutoRefresh =>
        !_allowRealClose &&
        !App.Current.IsExiting &&
        _appWindow.IsVisible &&
        !NativeMethods.IsIconic(_hwnd) &&
        (_appWindow.Presenter is not OverlappedPresenter presenter ||
         presenter.State != OverlappedPresenterState.Minimized);

    private static SolidColorBrush s_textInkBrush => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static readonly SolidColorBrush s_dotActiveBrush = new(Color.FromArgb(255, 16, 185, 129));
    private static readonly SolidColorBrush s_dotInactiveBrush = new(Color.FromArgb(255, 148, 163, 184));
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
        SyncTitleBarRightPadding();

        // Attach MD3 Squircle & Dual-Layer Elevation Shadows (Surface Elevation hierarchy + <=0.06 subtle container border)
        Md3SurfaceHelper.AttachToGrid(
            BrandHeroCard,
            cornerRadius: 20,
            fillBrush: ThemeManager.GetBrush("GlassCardBrush", Color.FromArgb(240, 244, 247, 251)),
            strokeBrush: ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            strokeThickness: 1.0,
            isMajorPanel: false);
        Md3SurfaceHelper.AttachToGrid(
            LeftControlCard,
            cornerRadius: 20,
            fillBrush: ThemeManager.GetBrush("GlassCardBrush", Color.FromArgb(240, 244, 247, 251)),
            strokeBrush: ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            strokeThickness: 1.0,
            isMajorPanel: true);
        Md3SurfaceHelper.AttachToGrid(
            WorkspaceCard,
            cornerRadius: 20,
            fillBrush: ThemeManager.GetBrush("WorkspaceCardBrush", Color.FromArgb(255, 244, 247, 251)),
            strokeBrush: ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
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
        SyncBrandHeroThemeVisual(ThemeManager.ResolveIsDark(p));
        SyncTitleBarRightPadding();
    }

    private void SyncTitleBarRightPadding()
    {
        if (TitleBarHostGrid == null) return;
        double rightDip = 138.0;
        try
        {
            if (AppWindowTitleBar.IsCustomizationSupported() && _appWindow.TitleBar.RightInset > 0)
            {
                uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
                double scale = dpi > 0 ? dpi / 96.0 : 1.0;
                rightDip = Math.Clamp(Math.Ceiling(_appWindow.TitleBar.RightInset / scale) + 6.0, 128.0, 184.0);
            }
        }
        catch
        {
            // Keep safe 138 DIP fallback on older Win10 builds
        }
        TitleBarHostGrid.Padding = new Thickness(36, 0, rightDip, 0);
    }

    private void SyncBrandHeroThemeVisual(bool isDark)
    {
        if (BrandHero3dImage == null || BrandHeroDarkVector == null)
            return;

        BrandHero3dImage.Visibility = isDark ? Visibility.Collapsed : Visibility.Visible;
        BrandHeroDarkVector.Visibility = isDark ? Visibility.Visible : Visibility.Collapsed;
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

        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;

        int bigSize;
        int smallSize;
        try
        {
            bigSize = NativeMethods.GetSystemMetricsForDpi(NativeMethods.SM_CXICON, dpi);
            smallSize = NativeMethods.GetSystemMetricsForDpi(NativeMethods.SM_CXSMICON, dpi);
        }
        catch
        {
            bigSize = 0;
            smallSize = 0;
        }
        if (bigSize <= 0) bigSize = (int)Math.Round(32 * dpi / 96.0);
        if (smallSize <= 0) smallSize = (int)Math.Round(16 * dpi / 96.0);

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

        _hIconBig = NativeMethods.LoadImageW(IntPtr.Zero, icoPath, NativeMethods.IMAGE_ICON, bigSize, bigSize, NativeMethods.LR_LOADFROMFILE);
        _hIconSmall = NativeMethods.LoadImageW(IntPtr.Zero, icoPath, NativeMethods.IMAGE_ICON, smallSize, smallSize, NativeMethods.LR_LOADFROMFILE);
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
            bool hc = ThemeManager.IsHighContrast();
            bool hcChanged = hc != _lastHighContrast;
            if (hcChanged)
                _lastHighContrast = hc;

            var p = App.Current.Config.Personalization;
            if (hcChanged || p.ThemeMode == AppThemeMode.System || p.UseSystemAccent)
            {
                DispatcherQueue.TryEnqueue(() => App.Current.ApplyThemeSettings(App.Current.Config.Personalization));
            }
        }
        else if (msg is NativeMethods.WM_SIZE or NativeMethods.WM_SHOWWINDOW)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncTitleBarRightPadding();
                UpdateAutoRefreshTimerState(triggerImmediateRefresh: true);
            });
        }
        return NativeMethods.CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam);
    }

    public void ShowAndActivate()
    {
        LoadBrandHeroIllustration();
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
        _ = RefreshWorkspaceListAsync(force: true, refreshGlobalSwitches: true);
        _ = Task.Delay(2500).ContinueWith(_ =>
        {
            if (!_allowRealClose && !App.Current.IsExiting)
                SystemTrayManager.TriggerBackgroundIconCacheWarmup(minIntervalMs: 8000);
        });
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
            TxtUpdateBtnLabel.Text = LocalizationService.IsEnglish
                ? $"New {res.LatestRelease.TagName}"
                : $"发现 {res.LatestRelease.TagName}";
            ToolTipService.SetToolTip(
                BtnCheckUpdate,
                LocalizationService.IsEnglish
                    ? $"New version {res.LatestRelease.TagName} available. Click to view release notes and update."
                    : $"发现新版本 {res.LatestRelease.TagName}，点击查看更新日志并一键在线更新");
        }
        else
        {
            SettingsUiKit.ApplyButtonStyle(BtnCheckUpdate, "SubtleGhostButtonStyle");
            BtnCheckUpdate.Height = 28;
            BtnCheckUpdate.Padding = new Thickness(10, 0, 10, 0);
            BtnCheckUpdate.CornerRadius = new CornerRadius(8);
            UpdateBadgeDot.Visibility = Visibility.Collapsed;
            TxtUpdateBtnLabel.Text = UpdateService.CurrentVersionDisplay;
            ToolTipService.SetToolTip(
                BtnCheckUpdate,
                LocalizationService.IsEnglish
                    ? $"Current version {UpdateService.CurrentVersionDisplay} · Click to check for updates"
                    : $"当前版本 {UpdateService.CurrentVersionDisplay} · 点击检查更新");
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
                fillBrush: ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
                enableHoverElevation: true,
                enableSpring: true,
                hoverLiftY: -2.0f,
                strokeBrush: ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
                strokeThickness: 1.0,
                isMajorPanel: false,
                hoverFillBrush: ThemeManager.GetBrush("ElevatedCardHoverBrush", Color.FromArgb(255, 248, 250, 253)),
                hoverStrokeBrush: ThemeManager.GetBrush("RowHoverBorderBrush", Color.FromArgb(52, 15, 23, 42)));
        }
    }

    private void OnWorkspaceRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WorkspaceAppRowViewModel vm })
        {
            vm.IsRowHovered = true;
        }
    }

    private void OnWorkspaceRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WorkspaceAppRowViewModel vm })
        {
            vm.IsRowHovered = false;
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
            bool en = LocalizationService.IsEnglish;

            _appWindow.Title = LocalizationService.Tr("EdgeStudio · 边缘贴边工作台", "EdgeStudio · Edge Dock Workspace");

            bool autoStart = app.IsAutoStartEnabled();
            if (TglAutoStart.IsOn != autoStart) TglAutoStart.IsOn = autoStart;
            if (TxtAutoStartHint != null)
            {
                TxtAutoStartHint.Text = !autoStart
                    ? LocalizationService.Tr("登录系统后静默接管窗口", "Silently manage windows after sign-in")
                    : (app.IsElevatedTaskAutoStartActive()
                        ? LocalizationService.Tr("最高权限计划任务自启（免 UAC 接管提权软件）", "Elevated Task Scheduler auto-start (UAC-free)")
                        : LocalizationService.Tr("标准注册表静默自启", "Standard Registry silent auto-start"));
            }
            if (TxtPresetsBtnLabel != null)
            {
                var activePreset = cfg.Presets.FirstOrDefault(p => string.Equals(p.Id, cfg.ActivePresetId, StringComparison.Ordinal));
                if (activePreset != null)
                {
                    bool isDirty = !activePreset.MatchesCurrentState(cfg, app.Controller.IsPaused);
                    string dirtySuffix = isDirty ? " *" : "";
                    TxtPresetsBtnLabel.Text = en
                        ? $"Preset: {activePreset.Name}{dirtySuffix}"
                        : $"预设: {activePreset.Name}{dirtySuffix}";
                }
                else
                {
                    TxtPresetsBtnLabel.Text = LocalizationService.Tr("场景预设", "Presets");
                }
            }
            _workspaceFilterSeg?.RefreshTheme();
            if (TglFullscreen.IsOn != cfg.BlockOnFullscreen) TglFullscreen.IsOn = cfg.BlockOnFullscreen;

            string shapeLabel = cfg.Bookmark.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread
                ? (cfg.Bookmark.LuminousDisplayMode == LuminousDisplayMode.EdgeSliver
                    ? LocalizationService.Tr("独立书签 · 细条", "Individual · Strip")
                    : LocalizationService.Tr("独立书签", "Individual Tabs"))
                : LocalizationService.Tr("多窗底座", "Multi-App Dock");

            bool engineRunning = !app.Controller.IsPaused;
            if (TglEdgeBookmark.IsOn != engineRunning)
                TglEdgeBookmark.IsOn = engineRunning;

            if (TglDesktopDbl.IsOn != cfg.DesktopDoubleClick.Enabled)
                TglDesktopDbl.IsOn = cfg.DesktopDoubleClick.Enabled;

            if (TglTrayDeepHide.IsOn != cfg.TrayDeepHide.Enabled)
                TglTrayDeepHide.IsOn = cfg.TrayDeepHide.Enabled;
            if (TxtTrayDeepHideHint != null)
                TxtTrayDeepHideHint.Text = TrayPrivacyDialogs.DescribeHint(cfg);

            string bmModeHint = cfg.Bookmark.TriggerMode switch
            {
                BookmarkTriggerMode.HoverClassic => en
                    ? $"Hover ({cfg.Bookmark.HoverDelayMs}ms)"
                    : $"悬停 {cfg.Bookmark.HoverDelayMs}ms 唤出",
                _ => LocalizationService.Tr("点击 · 失焦自动藏回", "Click · Auto-hide on blur")
            };
            string baseBookmarkHint = $"{shapeLabel} · {bmModeHint}";
            TxtEdgeBookmarkHint.Text = cfg.Bookmark.IsBookmarkTopmost
                ? baseBookmarkHint
                : $"{baseBookmarkHint} · {LocalizationService.Tr("允许遮挡", "Non-topmost")}";

            var (accR, accG, accB) = ThemeManager.ResolveAccentRgb(cfg.Personalization);
            PersonalizationAccentDot.Background = new SolidColorBrush(Color.FromArgb(255, accR, accG, accB));
            string modeLabel = cfg.Personalization.ThemeMode switch
            {
                AppThemeMode.Dark => LocalizationService.Tr("深色模式", "Dark"),
                AppThemeMode.Light => LocalizationService.Tr("浅色模式", "Light"),
                _ => ThemeManager.IsSystemDarkMode()
                    ? LocalizationService.Tr("跟随系统(深色)", "System (Dark)")
                    : LocalizationService.Tr("跟随系统(浅色)", "System (Light)")
            };
            string matLabel = cfg.Personalization.BackdropMode switch
            {
                AppBackdropMode.Mica => ThemeManager.IsMicaSupported
                    ? LocalizationService.Tr("云母材质", "Mica")
                    : LocalizationService.Tr("亚克力材质", "Acrylic"),
                AppBackdropMode.Solid => LocalizationService.Tr("极简纯色", "Solid"),
                _ => en ? $"Acrylic {cfg.Personalization.PanelOpacityPercent}%" : $"亚克力 {cfg.Personalization.PanelOpacityPercent}%"
            };
            ToolTipService.SetToolTip(
                BtnOpenPersonalization,
                $"{LocalizationService.Tr("个性化与主题", "Personalization & Theme")} · {modeLabel} · {matLabel}");

            TxtDesktopDblHint.Text = cfg.DesktopDoubleClick.Mode switch
            {
                DesktopDoubleClickMode.ToggleSelectedRules => cfg.DesktopDoubleClick.SelectedRuleIds.Count > 0
                    ? (en ? $"Toggle {cfg.DesktopDoubleClick.SelectedRuleIds.Count} selected app(s)" : $"指定 {cfg.DesktopDoubleClick.SelectedRuleIds.Count} 项软件贴边/唤出")
                    : LocalizationService.Tr("切换全部绑定软件贴边/唤出", "Toggle all bound apps"),
                DesktopDoubleClickMode.DockLastActiveWindow => LocalizationService.Tr("将刚选中的活动窗口贴边隐藏", "Dock last active window"),
                _ => LocalizationService.Tr("双击空白处唤出/收起全部", "Double-click empty desktop to toggle all")
            };

            if (TglPinBorder.IsOn != cfg.PinBorder.Enabled)
                TglPinBorder.IsOn = cfg.PinBorder.Enabled;
            TxtPinBorderHint.Text = en
                ? $"Width {cfg.PinBorder.Thickness}px · Radius {cfg.PinBorder.CornerRadius}px · {cfg.PinBorder.OpacityPercent}%"
                : $"粗细 {cfg.PinBorder.Thickness}px · 圆角 {cfg.PinBorder.CornerRadius}px · {cfg.PinBorder.OpacityPercent}%";

            bool nhOn = cfg.NotificationHub.Enabled;
            if (TglNotificationHub.IsOn != nhOn)
                TglNotificationHub.IsOn = nhOn;
            if (nhOn)
            {
                var nh = cfg.NotificationHub;
                var enabledSources = new List<string>(8);
                if (nh.EnableWeChat) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("wechat"));
                if (nh.EnableQQ) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("qq"));
                if (nh.EnableWeCom) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("wecom"));
                if (nh.EnableDingTalk) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("dingtalk"));
                if (nh.EnableFeishu) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("feishu"));
                if (nh.EnableTIM) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("tim"));
                if (nh.EnableTelegram) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("telegram"));
                if (nh.EnableDiscord) enabledSources.Add(NotificationHubSettings.GetAppDisplayName("discord"));

                string srcLabel = enabledSources.Count switch
                {
                    0 => LocalizationService.Tr("未选来源", "No sources selected"),
                    8 => LocalizationService.Tr("全部 8 项通讯源", "All 8 IM sources"),
                    <= 3 => string.Join(" · ", enabledSources),
                    _ => $"{string.Join(" · ", enabledSources.Take(2))} +{enabledSources.Count - 2}"
                };
                string cornerLabel = nh.AnchorCorner switch
                {
                    NotificationAnchorCorner.TopLeft => LocalizationService.Tr("左上", "Top-Left"),
                    NotificationAnchorCorner.BottomRight => LocalizationService.Tr("右下", "Bottom-Right"),
                    NotificationAnchorCorner.BottomLeft => LocalizationService.Tr("左下", "Bottom-Left"),
                    _ => LocalizationService.Tr("右上", "Top-Right")
                };
                string privacyTag = nh.PrivacyMode ? $" · {LocalizationService.Tr("隐私脱敏", "Privacy")}" : "";
                TxtNotificationHubHint.Text = $"{srcLabel} · {cornerLabel} ({nh.MarginRight}, {nh.MarginTop}){privacyTag}";
            }
            else
            {
                TxtNotificationHubHint.Text = LocalizationService.Tr(
                    "在桌面角落推送微信/QQ/飞书/TG 等新消息并同步书签角标",
                    "Push IM notifications to screen corner & sync bookmark badges");
            }

            TxtToggleSlideBtn.Text = string.IsNullOrWhiteSpace(cfg.Hotkeys.ToggleSlide)
                ? LocalizationService.Tr("立即呼出 / 收起贴边窗口", "Slide In / Out Docked Windows")
                : (en ? $"Slide In / Out ({cfg.Hotkeys.ToggleSlide})" : $"立即呼出 / 收起 ({cfg.Hotkeys.ToggleSlide})");

            TxtWorkspaceSubtitle.Text = LocalizationService.Tr("打开右侧开关自动贴边", "Toggle switch to auto-dock");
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
                    cachedRow.LastLanguage == LocalizationService.CurrentLanguage &&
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
                else
                {
                    offlineEntries.Add(new WorkspaceEntrySpec(
                        rowKey, r.ProcessName, r, null, WorkspaceRunState.Offline, false, r.Enabled ? 2 : 3, title));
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

    private void UpsertAndOrderRows(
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
        TxtOfflineSectionHeader.Text = LocalizationService.IsEnglish
            ? $"Offline Configured Apps ({count})"
            : $"未运行的已配置软件 ({count})";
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

    private void ApplyWorkspaceRow(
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
        uint winPid = win?.Pid ?? 0;
        string winTitle = win?.Title ?? "";
        int winWidth = win?.Width ?? 0;
        int winHeight = win?.Height ?? 0;
        string filterSummary = rule != null
            ? $"{rule.LastEdge}|{rule.AutoRedock}|{rule.HideFromTaskbar}"
            : string.Empty;

        AppLanguage curLang = LocalizationService.CurrentLanguage;
        bool en = curLang == AppLanguage.EnUs;

        // 全状态指纹短路：已存在行且所有状态、窗口句柄、标题、尺寸、语言与主题均未变化时直接复用，零重算、零 UI 通知
        if (vm.IsInitialized &&
            vm.LastThemeEpoch == themeEpoch &&
            vm.LastLanguage == curLang &&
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
            if (vm.AppIconSource == null)
            {
                ResolveOrQueueRowAppIcon(vm, processName, winHwnd, winPid, win?.ExecutablePath, cfg);
            }
            return;
        }

        string primaryTitle = !string.IsNullOrEmpty(cachedPrimaryTitle)
            ? cachedPrimaryTitle
            : (rule != null
                ? ResolveRulePrimaryAppTitle(rule, win)
                : NativeMethods.ResolveAppFriendlyName(processName, win?.ExecutablePath, win?.Title));

        bool anyIconHidden = taskHidden || trayHidden;
        string summary = BuildCompactRowSummary(
            processName,
            primaryTitle,
            rule,
            runState,
            isEdgeEnabled,
            isPinned,
            taskHidden,
            trayHidden,
            elevatedBlocked,
            en);

        bool isActive = (isEdgeEnabled && isRunning) || isPinned;
        string dotTip = elevatedBlocked
            ? LocalizationService.Tr(
                "目标软件以管理员权限运行（UIPI 隔离），请以管理员身份启动 EdgeStudio 后再贴边或隐藏",
                "Target app runs as Administrator (UIPI isolated). Restart EdgeStudio as Administrator to dock or hide it.")
            : (runState, isEdgeEnabled, isPinned) switch
            {
                (WorkspaceRunState.Offline, true, _) => LocalizationService.Tr("未运行 · 已启用贴边规则，启动后自动接管", "Not running · Auto-dock enabled when launched"),
                (WorkspaceRunState.Offline, false, _) => LocalizationService.Tr("未运行 · 规则开关已关闭", "Not running · Rule disabled"),
                (_, true, true) => LocalizationService.Tr("运行中 · 已启用贴边隐藏且钉在最前端", "Running · Auto-dock enabled & pinned on top"),
                (WorkspaceRunState.DockedHidden, true, false) => LocalizationService.Tr("运行中 · 当前正贴边隐藏在屏幕边缘", "Running · Currently docked & hidden at screen edge"),
                (WorkspaceRunState.Minimized, true, false) => LocalizationService.Tr("运行中 · 窗口已最小化并保持书签常驻", "Running · Minimized with bookmark kept active"),
                (WorkspaceRunState.TrayBackground, true, false) => LocalizationService.Tr("运行中 · 当前在后台或系统托盘运行", "Running · Active in background or system tray"),
                (_, true, false) => LocalizationService.Tr("运行中 · 已启用贴边隐藏", "Running · Auto-dock enabled"),
                (_, false, true) => LocalizationService.Tr("运行中 · 已钉在最前端", "Running · Pinned on top"),
                _ => LocalizationService.Tr("运行中 · 未启用贴边或置顶", "Running · Not docked or pinned")
            };

        vm.ProcessName = processName;
        vm.Rule = rule;
        vm.PrimaryWindow = win;
        vm.DisplayName = primaryTitle;
        vm.FallbackMonogram = ResolveMonogram(primaryTitle, processName);
        vm.Summary = summary;
        vm.IsRunning = isRunning;
        vm.CanPin = canPinWindow;
        vm.LastIsElevatedBlocked = elevatedBlocked;
        vm.RowOpacity = isRunning ? 1.0 : 0.78;
        vm.HasRule = rule != null;
        vm.RefreshDeleteIconVisual();
        vm.DeleteTooltip = rule != null
            ? LocalizationService.Tr("移除此软件的贴边规则（不会关闭软件，窗口自动还原）", "Remove dock rule for this app (app stays open and restores cleanly)")
            : LocalizationService.Tr("此软件还没开启贴边规则，打开右侧开关或点「配置」即可添加", "No dock rule yet. Toggle the switch or click Configure to add one.");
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
            ? LocalizationService.Tr("置顶窗口（软件未运行，打开窗口后可置顶）", "Pin Window (App is not running; open its window first)")
            : (!canPinWindow
                ? LocalizationService.Tr("置顶窗口（当前仅在后台驻留，打开主窗口后可置顶）", "Pin Window (App is in background; open its main window first)")
                : (isPinned
                    ? LocalizationService.Tr("取消置顶窗口（当前已固定在屏幕最前端）", "Unpin Window (Currently pinned always on top)")
                    : LocalizationService.Tr("置顶窗口（将此窗口固定在屏幕最前端）", "Pin Window (Keep this window always on top)")));

        vm.HideIconBtnBackground = new SolidColorBrush(Colors.Transparent);
        vm.HideIconBtnForeground = anyIconHidden ? accentBrush : s_textInkBrush;
        vm.HideIconBtnBorder = new SolidColorBrush(Colors.Transparent);
        vm.EyeOpenVisibility = anyIconHidden ? Visibility.Collapsed : Visibility.Visible;
        vm.EyeClosedVisibility = anyIconHidden ? Visibility.Visible : Visibility.Collapsed;
        vm.HideIconTooltip = (taskHidden, trayHidden) switch
        {
            (true, true) => LocalizationService.Tr("显示任务栏图标（当前任务栏与系统托盘图标均已隐藏，点击恢复显示）", "Show Taskbar & Tray Icons (Currently hidden; click to restore)"),
            (true, false) => LocalizationService.Tr("显示任务栏图标（当前任务栏图标已隐藏，点击恢复显示）", "Show Taskbar Icon (Currently hidden; click to restore)"),
            (false, true) => LocalizationService.Tr("显示系统托盘图标 / 隐藏任务栏图标（当前托盘图标已隐，点击恢复显示）", "Show Tray Icon (Currently hidden; click to restore)"),
            _ => LocalizationService.Tr("隐藏任务栏图标（一键隐藏该软件的任务栏与系统托盘图标）", "Hide Taskbar Icon (Hide taskbar & system tray icons for this app)")
        };

        vm.PinGhostOpacity = isPinned ? 1.0 : (canPinWindow ? 0.92 : 0.62);
        vm.HideGhostOpacity = anyIconHidden ? 1.0 : 0.88;

        ResolveOrQueueRowAppIcon(vm, processName, winHwnd, winPid, win?.ExecutablePath, cfg);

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
        vm.LastLanguage = curLang;
        vm.IsInitialized = true;
    }

    private static string ResolveMonogram(string displayName, string processName)
    {
        string src = !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : processName.Trim();
        return string.IsNullOrEmpty(src) ? "•" : src[..1].ToUpperInvariant();
    }

    private static string BuildCompactRowSummary(
        string processName,
        string primaryTitle,
        BindTargetRule? rule,
        WorkspaceRunState runState,
        bool isEdgeEnabled,
        bool isPinned,
        bool taskHidden,
        bool trayHidden,
        bool elevatedBlocked,
        bool en)
    {
        var tags = new List<string>(3);

        string edgeShort = (rule?.LastEdge ?? DockEdge.None) switch
        {
            DockEdge.Right => en ? "Right" : "右侧",
            DockEdge.Left => en ? "Left" : "左侧",
            DockEdge.Top => en ? "Top" : "顶部",
            DockEdge.Bottom => en ? "Bottom" : "底部",
            _ => ""
        };

        switch (runState)
        {
            case WorkspaceRunState.DockedHidden:
                tags.Add(en ? "Docked" : "贴边隐藏中");
                if (edgeShort.Length > 0) tags.Add(edgeShort);
                break;
            case WorkspaceRunState.Minimized:
                tags.Add(en ? "Minimized" : "已最小化");
                if (isEdgeEnabled && edgeShort.Length > 0) tags.Add(edgeShort);
                break;
            case WorkspaceRunState.TrayBackground:
                tags.Add(en ? "In tray" : "后台驻留");
                if (isEdgeEnabled && edgeShort.Length > 0) tags.Add(edgeShort);
                break;
            case WorkspaceRunState.Offline:
                tags.Add(en ? "Offline" : "未运行");
                if (isEdgeEnabled && edgeShort.Length > 0) tags.Add(edgeShort);
                break;
            default:
                if (isEdgeEnabled)
                {
                    tags.Add(en ? "Expanded" : "已展开");
                    if (edgeShort.Length > 0) tags.Add(edgeShort);
                }
                else
                {
                    tags.Add(en ? "Running" : "运行中");
                }
                break;
        }

        void TryAddTag(string tag)
        {
            if (tags.Count < 3 && !string.IsNullOrWhiteSpace(tag))
                tags.Add(tag);
        }

        if (elevatedBlocked)
            TryAddTag(en ? "Admin required" : "需管理员权限");
        if (isPinned)
            TryAddTag(en ? "Pinned" : "已置顶");

        if (taskHidden && trayHidden)
            TryAddTag(en ? "Icons hidden" : "双图标已隐");
        else if (taskHidden)
            TryAddTag(en ? "Taskbar hidden" : "任务栏已隐");
        else if (trayHidden)
            TryAddTag(en ? "Tray hidden" : "托盘已隐");

        if (tags.Count < 2 &&
            !string.IsNullOrWhiteSpace(processName) &&
            processName.Length <= 18 &&
            !string.Equals(primaryTitle, processName, StringComparison.OrdinalIgnoreCase))
        {
            TryAddTag($"{processName}.exe");
        }

        return string.Join(" · ", tags);
    }

    private void ResolveOrQueueRowAppIcon(
        WorkspaceAppRowViewModel vm,
        string processName,
        IntPtr winHwnd,
        uint winPid,
        string? candidateExePath,
        AppConfig cfg)
    {
        string? effectiveExePath = !string.IsNullOrWhiteSpace(candidateExePath)
            ? candidateExePath
            : (!string.IsNullOrWhiteSpace(vm.Rule?.ExePath)
                ? vm.Rule!.ExePath
                : (cfg.TrayDeepHide.KnownExePaths.TryGetValue(processName, out var knownTrayExe) && !string.IsNullOrWhiteSpace(knownTrayExe)
                    ? knownTrayExe
                    : null));

        bool isUwpHost = string.Equals(processName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
        string iconKey = isUwpHost && winHwnd != IntPtr.Zero
            ? $"hwnd:{winHwnd.ToInt64()}"
            : (!string.IsNullOrWhiteSpace(effectiveExePath)
                ? $"exe:{effectiveExePath.Trim().ToLowerInvariant()}"
                : $"proc:{processName.Trim().ToLowerInvariant()}");

        vm.AppIconKey = iconKey;

        if (_appIconImageCache.TryGetValue(iconKey, out var cachedImg))
        {
            vm.SetAppIcon(cachedImg);
            return;
        }

        // 1. 优先零 I/O 复用书签缓存与托盘缓存中已提取的图标像素
        if (AppIconColorExtractor.TryPeekCachedVisual(winHwnd, processName, effectiveExePath, out var cachedVis, out bool negCached) &&
            cachedVis != null &&
            cachedVis.IconBgraPixels.Length > 0)
        {
            if (_inFlightIconKeys.Add(iconKey))
            {
                BuildAndCacheIconSourceOnUi(iconKey, processName, cachedVis.IconBgraPixels, cachedVis.IconWidth, cachedVis.IconHeight, isPremultiplied: false);
            }
            return;
        }

        if (SystemTrayManager.TryPeekCachedProcessIcon(processName, out int tw, out int th, out byte[]? tBgra, out string? trayExe))
        {
            if (tBgra != null && tw > 0 && th > 0)
            {
                if (_inFlightIconKeys.Add(iconKey))
                {
                    BuildAndCacheIconSourceOnUi(iconKey, processName, tBgra, tw, th, isPremultiplied: true);
                }
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(effectiveExePath) && !string.IsNullOrWhiteSpace(trayExe))
        {
            effectiveExePath = trayExe;
        }

        long now = Environment.TickCount64;
        if (negCached || (_appIconMissUntilTick.TryGetValue(iconKey, out long missUntil) && now < missUntil))
        {
            if (vm.AppIconSource == null)
                vm.SetAppIcon(null);
            return;
        }

        if (!_inFlightIconKeys.Add(iconKey))
            return;

        string? capturedExe = effectiveExePath;
        _ = Task.Run(() =>
        {
            byte[]? pixels = null;
            int w = 0, h = 0;
            bool premul = false;

            var vis = AppIconColorExtractor.GetVisual(winHwnd, winPid, processName, capturedExe);
            if (vis != null && vis.IconBgraPixels.Length > 0 && vis.IconWidth > 0 && vis.IconHeight > 0)
            {
                pixels = vis.IconBgraPixels;
                w = vis.IconWidth;
                h = vis.IconHeight;
                premul = false;
            }
            else if (!string.IsNullOrWhiteSpace(capturedExe) &&
                     SystemTrayManager.TryGetExeIconPixels(capturedExe, out int ew, out int eh, out byte[]? eBgra) &&
                     eBgra != null && ew > 0 && eh > 0)
            {
                pixels = eBgra;
                w = ew;
                h = eh;
                premul = true;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (_allowRealClose || App.Current.IsExiting)
                {
                    _inFlightIconKeys.Remove(iconKey);
                    return;
                }
                if (pixels != null && w > 0 && h > 0)
                {
                    BuildAndCacheIconSourceOnUi(iconKey, processName, pixels, w, h, premul);
                }
                else
                {
                    _appIconMissUntilTick[iconKey] = Environment.TickCount64 + 20_000;
                    _inFlightIconKeys.Remove(iconKey);
                }
            });
        });
    }

    private void BuildAndCacheIconSourceOnUi(
        string iconKey,
        string processName,
        byte[] bgraPixels,
        int width,
        int height,
        bool isPremultiplied)
    {
        try
        {
            int expectedBytes = width * height * 4;
            if (width <= 0 || height <= 0 || bgraPixels.Length < expectedBytes)
            {
                _appIconMissUntilTick[iconKey] = Environment.TickCount64 + 20_000;
                return;
            }

            // Use WriteableBitmap directly instead of SoftwareBitmap + SoftwareBitmapSource:
            // disposing SoftwareBitmap after SetBitmapAsync leaves collapsed/offscreen Image controls
            // holding a closed WinRT bitmap, which crashes WinUI's render worker with RO_E_CLOSED (0x80000013).
            byte[] premulPixels;
            if (isPremultiplied)
            {
                premulPixels = bgraPixels;
            }
            else
            {
                premulPixels = new byte[expectedBytes];
                for (int i = 0; i < expectedBytes; i += 4)
                {
                    byte a = bgraPixels[i + 3];
                    if (a == 255)
                    {
                        premulPixels[i] = bgraPixels[i];
                        premulPixels[i + 1] = bgraPixels[i + 1];
                        premulPixels[i + 2] = bgraPixels[i + 2];
                        premulPixels[i + 3] = 255;
                    }
                    else if (a != 0)
                    {
                        premulPixels[i] = (byte)((bgraPixels[i] * a + 127) / 255);
                        premulPixels[i + 1] = (byte)((bgraPixels[i + 1] * a + 127) / 255);
                        premulPixels[i + 2] = (byte)((bgraPixels[i + 2] * a + 127) / 255);
                        premulPixels[i + 3] = a;
                    }
                }
            }

            var source = new WriteableBitmap(width, height);
            using (var stream = source.PixelBuffer.AsStream())
            {
                stream.Write(premulPixels, 0, expectedBytes);
            }
            source.Invalidate();

            if (_appIconImageCache.Count >= 192)
            {
                string? firstKey = _appIconImageCache.Keys.FirstOrDefault();
                if (firstKey != null) _appIconImageCache.Remove(firstKey);
            }
            _appIconImageCache[iconKey] = source;
            _appIconMissUntilTick.Remove(iconKey);

            foreach (var row in _workspaceRows)
            {
                if (string.Equals(row.AppIconKey, iconKey, StringComparison.OrdinalIgnoreCase) ||
                    (row.AppIconSource == null && string.Equals(row.ProcessName, processName, StringComparison.OrdinalIgnoreCase)))
                {
                    row.SetAppIcon(source);
                }
            }
            foreach (var row in _offlineRuleRows)
            {
                if (string.Equals(row.AppIconKey, iconKey, StringComparison.OrdinalIgnoreCase) ||
                    (row.AppIconSource == null && string.Equals(row.ProcessName, processName, StringComparison.OrdinalIgnoreCase)))
                {
                    row.SetAppIcon(source);
                }
            }
        }
        catch
        {
            _appIconMissUntilTick[iconKey] = Environment.TickCount64 + 20_000;
        }
        finally
        {
            _inFlightIconKeys.Remove(iconKey);
        }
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

    private Task OpenPickedRuleDialogWithRepickSupportAsync(BindTargetRule rule, bool isExisting) =>
        RunUnifiedRuleEditWorkflowAsync(rule, isExisting);

    private async Task RunUnifiedRuleEditWorkflowAsync(BindTargetRule targetRule, bool isExistingRule)
    {
        var cfg = App.Current.Config;
        string originalProc = targetRule.ProcessName;
        bool wasTrayHidden = cfg.TrayDeepHide.ProcessNames.Contains(originalProc, StringComparer.OrdinalIgnoreCase);
        bool saved = false;
        bool deleteRequested = false;
        bool newHideTray = cfg.TrayDeepHide.Enabled && wasTrayHidden;

        while (true)
        {
            var root = await EnsureXamlRootReadyAsync();
            if (root == null) return;

            bool repick = false;
            App.Current.IsModalDialogOpen = true;
            try
            {
                var dlg = new RuleEditDialog(
                    targetRule,
                    isTrayIconHidden: newHideTray,
                    isExistingRule: isExistingRule)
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
                    if (picked.IsElevatedBlocked || NativeMethods.IsTargetWindowElevatedBlocked(picked.Hwnd))
                    {
                        await ShowElevatedWarningDialogAsync(picked.FriendlyName);
                        continue;
                    }
                    targetRule.ProcessName = picked.ProcessName;
                    targetRule.ExePath = picked.ExePath;
                    targetRule.DisplayName = picked.FriendlyName;
                    targetRule.ClassName = picked.ClassName;
                    targetRule.TitleFilter = picked.Title;
                    if (picked.Width > 0 && picked.Height > 0)
                        targetRule.SeedInitialWindowForm(picked.Hwnd, picked.Width, picked.Height);
                    newHideTray = cfg.TrayDeepHide.Enabled &&
                                  cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase);
                }
                continue;
            }
            break;
        }

        bool curProcInTrayList = cfg.TrayDeepHide.ProcessNames.Contains(targetRule.ProcessName, StringComparer.OrdinalIgnoreCase);
        if (deleteRequested && isExistingRule)
        {
            if ((wasTrayHidden || curProcInTrayList) && cfg.TrayDeepHide.IsProtected && !await VerifyTrayProtectionAsync())
                return;

            cfg.Targets.Remove(targetRule);
            cfg.TrayDeepHide.ProcessNames.RemoveAll(n =>
                string.Equals(n, originalProc, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, targetRule.ProcessName, StringComparison.OrdinalIgnoreCase));
            App.Current.NotifyRulesMutated();
            RefreshAllViews();
            return;
        }

        if (!saved) return;

        if (!isExistingRule)
        {
            cfg.Targets.Add(targetRule);
        }

        if (newHideTray)
        {
            if (!curProcInTrayList)
            {
                cfg.TrayDeepHide.ProcessNames.Add(targetRule.ProcessName);
            }
            cfg.TrayDeepHide.Enabled = true;
        }
        else if (curProcInTrayList)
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

            var confirmDlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: LocalizationService.Tr($"确认清理 ({staleRules.Count})", $"Clean ({staleRules.Count})"));
            confirmDlg.CloseButtonText = LocalizationService.Tr("取消", "Cancel");
            SettingsUiKit.ConfigureDialog(confirmDlg, targetWidth: 460, minWidth: 380, maxWidth: 500, maxHeight: 380, xamlRoot: root);
            var body = new StackPanel { Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 420, 320), Spacing = 10 };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                LocalizationService.Tr("清理失效离线规则", "Clean Stale Offline Rules"),
                LocalizationService.Tr(
                    $"检测到 {staleRules.Count} 条离线软件的本地 .exe 文件已不存在（可能已卸载或移动）：",
                    $"Found {staleRules.Count} offline rule(s) whose local .exe file no longer exists (uninstalled or moved):")));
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
            bool en = LocalizationService.IsEnglish;
            var dlg = PreferenceDialogs.CreateStyledDialog(root, primaryText: string.Empty);
            dlg.PrimaryButtonText = string.Empty;
            dlg.CloseButtonText = LocalizationService.Tr("关闭", "Close");
            dlg.DefaultButton = ContentDialogButton.Close;
            SettingsUiKit.ConfigureDialog(dlg, targetWidth: 590, minWidth: 480, maxWidth: 630, maxHeight: 650, xamlRoot: root);

            double presetsOuterScrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(root, chromeOverhead: 148, minHeight: 220, maxHeight: 500, maxDialogHeight: 650);
            var body = new StackPanel
            {
                Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 548, 380),
                Spacing = 12,
                Padding = new Thickness(0, 2, 4, 6)
            };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                LocalizationService.Tr("全栈场景预设 2.0", "Full-Stack Workspace Presets 2.0"),
                LocalizationService.Tr(
                    "按规则级精度保存软件贴边组合，并支持一键联动切换消息灵动岛、投屏隐私脱敏、桌面歌词、托盘深隐与全屏免打扰。",
                    "Save rule-level dock combinations and optionally sync Notification Hub, Screen-Share Privacy, Desktop Lyrics, Tray Deep-Hide, and Fullscreen DND.")));

            string? editingRenamePresetId = null;
            var saveCardStack = new StackPanel { Spacing = 8 };
            var saveRow = new Grid { ColumnSpacing = 8 };
            saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var txtPresetName = new TextBox
            {
                PlaceholderText = LocalizationService.Tr("输入场景名称（如：深度办公 / 投屏汇报 / 沉浸游戏）", "Enter preset name (e.g., Focus Work / Screen Share / Gaming)"),
                Height = 34,
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5
            };
            var btnSaveCurrent = new Button
            {
                Content = LocalizationService.Tr("保存当前方案", "Save Current"),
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
            saveCardStack.Children.Add(saveRow);

            var chkSyncEnv = new CheckBox
            {
                Content = LocalizationService.Tr(
                    "同时联动全局环境（消息灵动岛、隐私脱敏、桌面歌词、托盘隐藏、全屏免打扰）",
                    "Sync global environment (Notifications, Privacy Mode, Desktop Lyrics, Tray Hide, Fullscreen DND)"),
                IsChecked = true,
                FontSize = 12
            };
            saveCardStack.Children.Add(chkSyncEnv);

            var tplRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            tplRow.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("一键模板：", "Quick Templates:"),
                FontFamily = SettingsUiKit.EditorialFont,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            });

            var listHost = new StackPanel { Spacing = 8 };

            async Task ApplyPresetAsync(WorkspacePreset targetPreset)
            {
                var knownIds = cfg.Targets.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var r in cfg.Targets)
                    r.Enabled = targetPreset.IsRuleEnabledInPreset(r, knownIds);

                if (targetPreset.SyncEnvironment)
                {
                    if (cfg.TrayDeepHide.Enabled != targetPreset.EnvTrayDeepHideEnabled)
                    {
                        await App.Current.SetTrayDeepHideAsync(targetPreset.EnvTrayDeepHideEnabled);
                    }
                    App.Current.Controller.SetPaused(targetPreset.EnvEnginePaused);
                    cfg.NotificationHub.PrivacyMode = targetPreset.EnvNotificationPrivacyMode;
                    App.Current.SetNotificationHubEnabled(targetPreset.EnvNotificationEnabled);
                    cfg.Bookmark.EnableDesktopLyrics = targetPreset.EnvDesktopLyricsEnabled;
                    App.Current.SetFullscreenBlock(targetPreset.EnvBlockOnFullscreen);
                }

                cfg.ActivePresetId = targetPreset.Id;
                App.Current.NotifyRulesMutated();
                RefreshAllViews();
            }

            void UpsertQuickTemplate(string zhName, string enName, Action<WorkspacePreset> configureEnv, bool enableAllRules)
            {
                string tplName = en ? enName : zhName;
                var target = cfg.Presets.FirstOrDefault(p =>
                    string.Equals(p.Name, zhName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, enName, StringComparison.OrdinalIgnoreCase));
                if (target == null)
                {
                    target = new WorkspacePreset { Id = Guid.NewGuid().ToString("N")[..8], Name = tplName };
                    cfg.Presets.Add(target);
                }
                else
                {
                    target.Name = tplName;
                }

                if (enableAllRules)
                {
                    target.EnabledRuleIds = cfg.Targets.Where(r => !string.IsNullOrWhiteSpace(r.Id)).Select(r => r.Id).Distinct(StringComparer.Ordinal).ToList();
                    target.EnabledProcessNames = cfg.Targets.Select(r => r.ProcessName).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
                else
                {
                    target.CaptureFrom(cfg, App.Current.Controller.IsPaused, syncEnvironment: true);
                }

                target.SyncEnvironment = true;
                configureEnv(target);
                target.Normalize();
                _ = ApplyPresetAndRefreshUiAsync(target);
            }

            async Task ApplyPresetAndRefreshUiAsync(WorkspacePreset p)
            {
                await ApplyPresetAsync(p);
                RebuildPresetsList();
            }

            Button CreateTemplatePill(string label, Action onClick)
            {
                var b = new Button
                {
                    Content = label,
                    Height = 26,
                    Padding = new Thickness(9, 0, 9, 0),
                    CornerRadius = new CornerRadius(6),
                    FontSize = 11.5
                };
                SettingsUiKit.ApplyButtonStyle(b, "SubtleGhostButtonStyle");
                b.Click += (_, _) => onClick();
                return b;
            }

            tplRow.Children.Add(CreateTemplatePill(
                LocalizationService.Tr("高效办公", "Focus Work"),
                () => UpsertQuickTemplate("高效办公", "Focus Work", p =>
                {
                    p.EnvEnginePaused = false;
                    p.EnvNotificationEnabled = true;
                    p.EnvNotificationPrivacyMode = false;
                    p.EnvDesktopLyricsEnabled = cfg.Bookmark.EnableDesktopLyrics;
                    p.EnvTrayDeepHideEnabled = cfg.TrayDeepHide.ProcessNames.Count > 0 || cfg.TrayDeepHide.Enabled;
                    p.EnvBlockOnFullscreen = true;
                }, enableAllRules: true)));

            tplRow.Children.Add(CreateTemplatePill(
                LocalizationService.Tr("投屏演示 (隐私脱敏)", "Screen Share (Privacy)"),
                () => UpsertQuickTemplate("投屏演示", "Screen Share", p =>
                {
                    p.EnvEnginePaused = false;
                    p.EnvNotificationEnabled = cfg.NotificationHub.Enabled;
                    p.EnvNotificationPrivacyMode = true;
                    p.EnvDesktopLyricsEnabled = false;
                    p.EnvTrayDeepHideEnabled = cfg.TrayDeepHide.ProcessNames.Count > 0 || cfg.TrayDeepHide.Enabled;
                    p.EnvBlockOnFullscreen = true;
                }, enableAllRules: true)));

            tplRow.Children.Add(CreateTemplatePill(
                LocalizationService.Tr("沉浸游戏", "Immersive Gaming"),
                () => UpsertQuickTemplate("沉浸游戏", "Immersive Gaming", p =>
                {
                    p.EnvEnginePaused = false;
                    p.EnvNotificationEnabled = false;
                    p.EnvNotificationPrivacyMode = true;
                    p.EnvDesktopLyricsEnabled = false;
                    p.EnvTrayDeepHideEnabled = cfg.TrayDeepHide.ProcessNames.Count > 0 || cfg.TrayDeepHide.Enabled;
                    p.EnvBlockOnFullscreen = true;
                }, enableAllRules: false)));

            saveCardStack.Children.Add(tplRow);
            body.Children.Add(SettingsUiKit.CreateCard(
                LocalizationService.Tr("新建、重命名或套用场景模板", "Create, Rename, or Apply Quick Templates"),
                saveCardStack,
                new Thickness(12, 10, 12, 10)));

            void RebuildPresetsList()
            {
                listHost.Children.Clear();
                if (cfg.Presets.Count == 0)
                {
                    listHost.Children.Add(new TextBlock
                    {
                        Text = LocalizationService.Tr(
                            "暂未保存任何场景预设。可点击上方「一键模板」快速初始化，或输入名称保存当前工作台组合。",
                            "No saved presets yet. Click a Quick Template above or enter a name to snapshot your current workspace."),
                        FontFamily = SettingsUiKit.EditorialFont,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                    });
                    return;
                }

                bool enginePaused = App.Current.Controller.IsPaused;
                foreach (var p in cfg.Presets.ToList())
                {
                    bool isActive = string.Equals(cfg.ActivePresetId, p.Id, StringComparison.Ordinal);
                    bool isDirty = isActive && !p.MatchesCurrentState(cfg, enginePaused);
                    var row = new Grid { ColumnSpacing = 6 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    string headerTitle = isActive
                        ? (isDirty
                            ? $"✓ {p.Name} ({LocalizationService.Tr("已修改 *", "Modified *")})"
                            : $"✓ {p.Name}")
                        : p.Name;

                    int ruleCount = p.EnabledRuleIds.Count > 0 ? p.EnabledRuleIds.Count : p.EnabledProcessNames.Count;
                    string rulesDesc = ruleCount > 0
                        ? (en
                            ? $"{ruleCount} rule(s): {string.Join(", ", p.EnabledProcessNames.Take(4))}"
                            : $"开启 {ruleCount} 项：{string.Join("、", p.EnabledProcessNames.Take(4))}")
                        : LocalizationService.Tr("全部暂停贴边（纯净桌面）", "All dock rules disabled (Clean desktop)");

                    if (p.SyncEnvironment)
                    {
                        var envTags = new List<string>(4);
                        envTags.Add(p.EnvNotificationEnabled
                            ? (p.EnvNotificationPrivacyMode
                                ? LocalizationService.Tr("通知:脱敏", "Notify:Privacy")
                                : LocalizationService.Tr("通知:开", "Notify:On"))
                            : LocalizationService.Tr("通知:关", "Notify:Off"));
                        envTags.Add(p.EnvDesktopLyricsEnabled
                            ? LocalizationService.Tr("歌词:开", "Lyrics:On")
                            : LocalizationService.Tr("歌词:关", "Lyrics:Off"));
                        if (p.EnvTrayDeepHideEnabled)
                            envTags.Add(LocalizationService.Tr("托盘深隐", "TrayHide"));
                        rulesDesc = $"{rulesDesc}  ·  [{string.Join(" / ", envTags)}]";
                    }

                    var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    info.Children.Add(new TextBlock
                    {
                        Text = headerTitle,
                        FontFamily = SettingsUiKit.FontMedium,
                        FontSize = 13,
                        Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
                    });
                    info.Children.Add(new TextBlock
                    {
                        Text = rulesDesc,
                        FontFamily = SettingsUiKit.EditorialFont,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                    });

                    var capturedPreset = p;
                    var btnApply = new Button
                    {
                        Content = (isActive && !isDirty)
                            ? LocalizationService.Tr("已启用", "Active")
                            : (isActive ? LocalizationService.Tr("还原", "Revert") : LocalizationService.Tr("切换", "Apply")),
                        Height = 28,
                        Padding = new Thickness(10, 0, 10, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 12
                    };
                    SettingsUiKit.ApplyButtonStyle(btnApply, "RowActionButtonStyle");
                    btnApply.Click += async (_, _) => await ApplyPresetAndRefreshUiAsync(capturedPreset);

                    var btnUpdate = new Button
                    {
                        Content = LocalizationService.Tr("更新", "Update"),
                        Height = 28,
                        Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 12
                    };
                    SettingsUiKit.ApplyButtonStyle(btnUpdate, "SubtleGhostButtonStyle");
                    ToolTipService.SetToolTip(
                        btnUpdate,
                        LocalizationService.Tr("用当前工作台的实时开关状态覆盖更新此预设", "Overwrite this preset with your current live workspace state"));
                    btnUpdate.Click += (_, _) =>
                    {
                        capturedPreset.CaptureFrom(cfg, App.Current.Controller.IsPaused, chkSyncEnv.IsChecked == true);
                        cfg.ActivePresetId = capturedPreset.Id;
                        App.Current.SaveConfigInternal();
                        RefreshGlobalSwitches();
                        RebuildPresetsList();
                    };

                    var btnRename = new Button
                    {
                        Content = LocalizationService.Tr("改名", "Rename"),
                        Height = 28,
                        Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 12
                    };
                    SettingsUiKit.ApplyButtonStyle(btnRename, "SubtleGhostButtonStyle");
                    btnRename.Click += (_, _) =>
                    {
                        editingRenamePresetId = capturedPreset.Id;
                        txtPresetName.Text = capturedPreset.Name;
                        chkSyncEnv.IsChecked = capturedPreset.SyncEnvironment;
                        btnSaveCurrent.Content = LocalizationService.Tr("确认改名", "Confirm Rename");
                        txtPresetName.Focus(FocusState.Programmatic);
                        txtPresetName.SelectAll();
                    };

                    var btnDel = new Button
                    {
                        Content = LocalizationService.Tr("删除", "Delete"),
                        Height = 28,
                        Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 12
                    };
                    SettingsUiKit.ApplyButtonStyle(btnDel, "DangerGhostButtonStyle");
                    btnDel.Click += (_, _) =>
                    {
                        if (string.Equals(editingRenamePresetId, capturedPreset.Id, StringComparison.Ordinal))
                        {
                            editingRenamePresetId = null;
                            txtPresetName.Text = "";
                            btnSaveCurrent.Content = LocalizationService.Tr("保存当前方案", "Save Current");
                        }
                        cfg.Presets.Remove(capturedPreset);
                        if (string.Equals(cfg.ActivePresetId, capturedPreset.Id, StringComparison.Ordinal))
                            cfg.ActivePresetId = "";
                        App.Current.SaveConfigInternal();
                        RefreshGlobalSwitches();
                        RebuildPresetsList();
                    };

                    Grid.SetColumn(info, 0);
                    Grid.SetColumn(btnApply, 1);
                    Grid.SetColumn(btnUpdate, 2);
                    Grid.SetColumn(btnRename, 3);
                    Grid.SetColumn(btnDel, 4);
                    row.Children.Add(info);
                    row.Children.Add(btnApply);
                    row.Children.Add(btnUpdate);
                    row.Children.Add(btnRename);
                    row.Children.Add(btnDel);

                    var presetItemCard = new Border
                    {
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(10, 8, 8, 8),
                        Background = isActive
                            ? ThemeManager.GetBrush("TonalBgBrush", Color.FromArgb(26, 37, 99, 235))
                            : ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
                        BorderBrush = isActive
                            ? ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235))
                            : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                        BorderThickness = new Thickness(1),
                        Child = row
                    };
                    listHost.Children.Add(presetItemCard);
                }
            }

            btnSaveCurrent.Click += (_, _) =>
            {
                string name = (txtPresetName.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(editingRenamePresetId))
                {
                    var targetToRename = cfg.Presets.FirstOrDefault(p => string.Equals(p.Id, editingRenamePresetId, StringComparison.Ordinal));
                    editingRenamePresetId = null;
                    btnSaveCurrent.Content = LocalizationService.Tr("保存当前方案", "Save Current");
                    if (targetToRename != null)
                    {
                        if (!string.IsNullOrEmpty(name))
                            targetToRename.Name = name;
                        targetToRename.SyncEnvironment = chkSyncEnv.IsChecked == true;
                        if (targetToRename.SyncEnvironment)
                        {
                            targetToRename.CaptureFrom(cfg, App.Current.Controller.IsPaused, syncEnvironment: true);
                        }
                        targetToRename.Normalize();
                        txtPresetName.Text = "";
                        App.Current.SaveConfigInternal();
                        RefreshGlobalSwitches();
                        RebuildPresetsList();
                        return;
                    }
                }

                if (string.IsNullOrEmpty(name))
                    name = en ? $"Preset {cfg.Presets.Count + 1}" : $"场景 {cfg.Presets.Count + 1}";

                bool syncEnv = chkSyncEnv.IsChecked == true;
                var existing = cfg.Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.CaptureFrom(cfg, App.Current.Controller.IsPaused, syncEnv);
                    existing.Name = name;
                    cfg.ActivePresetId = existing.Id;
                }
                else
                {
                    var created = new WorkspacePreset
                    {
                        Id = Guid.NewGuid().ToString("N")[..8],
                        Name = name
                    };
                    created.CaptureFrom(cfg, App.Current.Controller.IsPaused, syncEnv);
                    cfg.Presets.Add(created);
                    cfg.ActivePresetId = created.Id;
                }

                txtPresetName.Text = "";
                App.Current.SaveConfigInternal();
                RefreshGlobalSwitches();
                RebuildPresetsList();
            };

            RebuildPresetsList();
            body.Children.Add(SettingsUiKit.CreateCard(
                LocalizationService.Tr("已保存的场景方案", "Saved Workspace Presets"),
                new ScrollViewer
                {
                    MaxHeight = Math.Clamp(presetsOuterScrollMaxH - 220, 140, 240),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Padding = new Thickness(0, 0, 8, 0),
                    Content = listHost
                },
                new Thickness(12, 10, 12, 10)));
            dlg.Content = new ScrollViewer
            {
                MaxHeight = presetsOuterScrollMaxH,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 12, 0),
                Content = body
            };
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

            double backupScrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(root, chromeOverhead: 148, minHeight: 200, maxHeight: 430, maxDialogHeight: 580);
            var body = new StackPanel
            {
                Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 540, 380),
                Spacing = 12,
                Padding = new Thickness(0, 2, 4, 6)
            };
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
                    statusMsg.Text = LocalizationService.IsEnglish
                        ? $"Failed to switch portable mode (check directory write permission): {err}"
                        : $"切换便携模式失败（请检查目录写入权限）：{err}";
                    statusMsg.Visibility = Visibility.Visible;
                    return;
                }
                App.Current.SaveConfigInternal();
                App.Current.RefreshConfigWatcherPath();
                UpdatePathText();
                statusMsg.Text = tglPortable.IsOn
                    ? LocalizationService.Tr("已开启真便携模式，配置已同步至软件根目录 config.json。", "Portable mode enabled. Config synced to root config.json.")
                    : LocalizationService.Tr("已切回系统本地模式（%LocalAppData%\\EdgeStudio\\config.json）。", "Switched back to local mode (%LocalAppData%\\EdgeStudio\\config.json).");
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
                        ? LocalizationService.Tr(
                            $"配置已成功导出至：{savePath}（已自动剥离机器码与隐私哈希）",
                            $"Configuration exported to: {savePath} (machine ID and privacy hashes stripped)")
                        : LocalizationService.Tr(
                            $"配置已成功导出至：{savePath}（因开启托盘隐私锁，已自动脱敏隐藏托盘名单）",
                            $"Configuration exported to: {savePath} (protected tray list omitted)");
                    statusMsg.Visibility = Visibility.Visible;
                }
                else
                {
                    statusMsg.Text = LocalizationService.Tr($"导出失败：{err}", $"Export failed: {err}");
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
                    cfg.UseElevatedAutoStart = App.Current.IsElevatedTaskAutoStartActive();
                    LocalizationService.SetLanguage(cfg.Personalization.Language);
                    App.Current.ApplyThemeSettings(cfg.Personalization);
                    var allHkErrs = new List<string>();
                    App.Current.Hotkeys.ApplyHotkeys(cfg.Hotkeys, out var hkErrs);
                    App.Current.Hotkeys.ApplySlotHotkeys(cfg.Bookmark, DispatcherQueue, out var slotErrs);
                    if (hkErrs.Count > 0) allHkErrs.AddRange(hkErrs);
                    if (slotErrs.Count > 0) allHkErrs.AddRange(slotErrs);
                    App.Current.NotifyRulesMutated();
                    RefreshAllViews();
                    if (allHkErrs.Count > 0)
                    {
                        string conflictDetail = string.Join(" / ", allHkErrs);
                        statusMsg.Text = LocalizationService.IsEnglish
                            ? $"Configuration imported, with hotkey conflict(s): {conflictDetail}"
                            : $"配置已导入生效（部分热键存在占用：{conflictDetail}）";
                        App.Current.ShowTrayToast(
                            LocalizationService.Tr("部分热键冲突", "Hotkey Conflict"),
                            conflictDetail,
                            warning: true);
                    }
                    else
                    {
                        statusMsg.Text = LocalizationService.Tr("配置导入成功并已立即生效！", "Configuration imported and applied!");
                    }
                    statusMsg.Visibility = Visibility.Visible;
                }
                else
                {
                    statusMsg.Text = LocalizationService.IsEnglish ? $"Import failed: {err}" : $"导入失败：{err}";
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

            dlg.Content = new ScrollViewer
            {
                MaxHeight = backupScrollMaxH,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 12, 0),
                Content = body
            };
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

    public async Task OpenBookmarkSettingsDialogAsync(int initialTabIndex = 0, bool scrollToQuickPanel = false)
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
                isTopmost => App.Current.Controller.SetBookmarkTopmostPreview(isTopmost),
                initialTabIndex,
                scrollToQuickPanel))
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

        string fullExePath = File.Exists(resolved) ? Path.GetFullPath(resolved) : "";
        var cfg = App.Current.Config;
        var existing = cfg.Targets.FirstOrDefault(r =>
            string.Equals(r.ProcessName, procName, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(r.ClassName) &&
            string.IsNullOrEmpty(r.TitleFilter));

        if (existing != null)
        {
            existing.Enabled = true;
            if (string.IsNullOrWhiteSpace(existing.ExePath) && !string.IsNullOrEmpty(fullExePath))
                existing.ExePath = fullExePath;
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
                ExePath = fullExePath,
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
            ThemeManager.MarkPrimaryButtonDestructive(dlg);
            var content = new StackPanel
            {
                Width = SettingsUiKit.ComputeResponsiveContentWidth(root, 400, 320),
                Spacing = 12,
                Padding = new Thickness(0, 4, 4, 4)
            };
            content.Children.Add(PreferenceDialogs.CreateDialogHeader(
                LocalizationService.Tr("确认移除软件规则？", "Remove App Rule?"),
                LocalizationService.IsEnglish
                    ? $"Remove dock memory, custom profile, and icon hiding settings for \"{row.DisplayName} ({targetRule.ProcessName}.exe)\"?"
                    : $"即将删除「{row.DisplayName} ({targetRule.ProcessName}.exe)」的贴边记忆、独立配置与图标隐藏设置。"));
            content.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr(
                    "软件进程本身不会被关闭，当前贴边或隐藏中的窗口与图标将立即还原显示。",
                    "The application itself will not be closed; any docked windows or hidden icons will be restored immediately."),
                FontFamily = SettingsUiKit.FontRegular,
                FontSize = 12,
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122))
            });
            dlg.Content = content;
            LocalizationService.ApplyToDialog(dlg);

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
        var targetRule = App.Current.Config.Targets.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
        if (targetRule == null) return;

        await RunUnifiedRuleEditWorkflowAsync(targetRule, isExistingRule: true);
    }

    private async void OnConfigureRowClick(object sender, RoutedEventArgs e)
    {
        if (App.Current.IsModalDialogOpen || Content.XamlRoot == null) return;
        if (sender is not Button btn || btn.Tag is not WorkspaceAppRowViewModel row) return;

        bool isExistingRule = row.Rule != null;
        BindTargetRule targetRule = row.Rule ?? CreateRuleDraftForRow(row, enabledByDefault: false);
        await RunUnifiedRuleEditWorkflowAsync(targetRule, isExistingRule);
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

            double warnScrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(Content.XamlRoot, chromeOverhead: 148, minHeight: 140, maxHeight: 240, maxDialogHeight: 380);
            var body = new StackPanel
            {
                Width = SettingsUiKit.ComputeResponsiveContentWidth(Content.XamlRoot, 420, 320),
                Spacing = 12,
                Padding = new Thickness(0, 2, 4, 4)
            };
            body.Children.Add(SettingsUiKit.CreateDialogHeader(
                LocalizationService.Tr("需要管理员权限", "Administrator Privileges Required"),
                LocalizationService.IsEnglish
                    ? $"\"{appName}\" is running as Administrator (isolated by Windows UIPI)"
                    : $"「{appName}」正以管理员身份运行（受 Windows UIPI 隔离限制）"));
            body.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr(
                    "普通权限下的 EdgeStudio 无法移动或隐藏管理员权限窗口。\n\n点击下方「以管理员身份重启」即可一键提权接管；若希望开机自动接管管理员软件且不弹 UAC，可在主界面点击「开机自动启动」开启任务计划高权限自启。",
                    "Standard EdgeStudio cannot move or hide elevated windows.\n\nClick \"Restart as Administrator\" below to take over immediately. To manage elevated apps automatically at sign-in without UAC prompts, enable Elevated Task Scheduler mode under Auto-Start."),
                TextWrapping = TextWrapping.Wrap,
                FontFamily = SettingsUiKit.FontRegular,
                Language = LocalizationService.IsEnglish ? "en-US" : "zh-CN",
                FontSize = 13,
                LineHeight = 20,
                Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
            });
            dlg.Content = new ScrollViewer
            {
                MaxHeight = warnScrollMaxH,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 12, 0),
                Content = body
            };
            LocalizationService.ApplyToDialog(dlg);
            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary)
            {
                if (!App.Current.RestartAsAdministrator(out string? err) && !string.IsNullOrWhiteSpace(err))
                {
                    App.Current.ShowTrayToast(
                        LocalizationService.Tr("提权未完成", "Elevation Cancelled"),
                        err,
                        warning: true);
                }
            }
        }
        finally
        {
            App.Current.IsModalDialogOpen = false;
        }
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
            ExePath = win?.ExecutablePath ?? "",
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
