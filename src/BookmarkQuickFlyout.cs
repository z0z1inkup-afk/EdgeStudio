using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SteamEdgeHide.UIEffects;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace SteamEdgeHide;

/// <summary>
/// 书签组顶部快调顶帽弹出的轻量实时快调小卡片：
/// - 紧贴书签组侧边弹出，无边框置顶工具窗，点击外部或按 Esc 立即收起；
/// - 调节项实时生效（拖动滑块不重建子树，停手 300ms 自动防抖落盘）；
/// - 可在「书签设置 → 触发与交互」中自主勾选要显示的模块。
/// </summary>
public sealed class BookmarkQuickFlyout : Window
{
    private static readonly bool s_isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    private const int FlyoutDipWidth = 248;

    private readonly IntPtr _hwnd;
    internal IntPtr WindowHandle => _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Border _rootBorder;
    private readonly StackPanel _headerStack;
    private readonly ScrollViewer _modulesScroll;
    private readonly Border _footerBar;
    private readonly StackPanel _modulesHost;
    private readonly TextBlock _txtCountBadge;
    private readonly TextBlock _txtTitle;
    private readonly Button _btnCustomize;
    private readonly Button _btnWorkspace;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _saveDebounceTimer;

    private bool _allowRealClose;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private bool _suppressEvents;
    private bool _pendingSave;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.RECT _lastAnchorRect;
    private DockEdge _lastEdge = DockEdge.Right;
    private string _lastModuleSignature = string.Empty;

    private SegmentedControlHost? _triggerSeg;
    private SegmentedControlHost? _shapeSeg;
    private Slider? _opacitySlider;
    private TextBlock? _opacityValueText;
    private ToggleSwitch? _topmostToggle;
    private ToggleSwitch? _pauseToggle;

    public bool IsVisible => _appWindow.IsVisible;

    public BookmarkQuickFlyout()
    {
        Title = "EdgeStudioBookmarkQuickFlyout";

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

        var headerIcon = new XamlPath
        {
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.45,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                typeof(Geometry),
                "M2,4.5 L14,4.5 M5.5,2.5 L5.5,6.5 M2,11.5 L14,11.5 M10.5,9.5 L10.5,13.5") as Geometry,
            VerticalAlignment = VerticalAlignment.Center
        };

        _txtTitle = new TextBlock
        {
            Text = LocalizationService.Tr("书签快调", "Quick Tune"),
            FontFamily = SettingsUiKit.FontMedium,
            FontSize = 12.5,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };

        _txtCountBadge = new TextBlock
        {
            Text = "0",
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badgeBorder = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _txtCountBadge
        };

        var headerGrid = new Grid { ColumnSpacing = 6, Margin = new Thickness(12, 10, 12, 8) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(headerIcon, 0);
        Grid.SetColumn(_txtTitle, 1);
        Grid.SetColumn(badgeBorder, 2);
        headerGrid.Children.Add(headerIcon);
        headerGrid.Children.Add(_txtTitle);
        headerGrid.Children.Add(badgeBorder);

        var headerDivider = new Border { Height = 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        _headerStack = new StackPanel();
        _headerStack.Children.Add(headerGrid);
        _headerStack.Children.Add(headerDivider);

        _modulesHost = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(12, 10, 12, 10),
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled
        };
        _modulesScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _modulesHost
        };

        _btnCustomize = new Button
        {
            Content = LocalizationService.Tr("自定义...", "Customize..."),
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 11.5,
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        SettingsUiKit.ApplyButtonStyle(_btnCustomize, "RowActionButtonStyle");
        _btnCustomize.Height = 28;
        _btnCustomize.Padding = new Thickness(10, 0, 10, 0);
        _btnCustomize.CornerRadius = new CornerRadius(7);
        _btnCustomize.FontSize = 11.5;
        _btnCustomize.Click += OnCustomizeClick;
        InteractionMotionHelper.AttachTactilePressFeedback(_btnCustomize, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        _btnWorkspace = new Button
        {
            Content = LocalizationService.Tr("主工作台", "Workspace"),
            FontFamily = SettingsUiKit.FontMedium,
            FontSize = 11.5,
            Height = 28,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        SettingsUiKit.ApplyButtonStyle(_btnWorkspace, "RowActionButtonStyle");
        _btnWorkspace.Height = 28;
        _btnWorkspace.Padding = new Thickness(11, 0, 11, 0);
        _btnWorkspace.CornerRadius = new CornerRadius(7);
        _btnWorkspace.FontSize = 11.5;
        _btnWorkspace.Click += OnWorkspaceClick;
        InteractionMotionHelper.AttachTactilePressFeedback(_btnWorkspace, hoverScale: 1.0f, pressScale: 0.96f, ownerWindow: this);

        var footerGrid = new Grid { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_btnCustomize, 0);
        Grid.SetColumn(_btnWorkspace, 1);
        footerGrid.Children.Add(_btnCustomize);
        footerGrid.Children.Add(_btnWorkspace);

        _footerBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 7, 10, 7),
            Child = footerGrid
        };

        var mainGrid = new Grid { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_headerStack, 0);
        Grid.SetRow(_modulesScroll, 1);
        Grid.SetRow(_footerBar, 2);
        mainGrid.Children.Add(_headerStack);
        mainGrid.Children.Add(_modulesScroll);
        mainGrid.Children.Add(_footerBar);

        _rootBorder = new Border
        {
            Width = FlyoutDipWidth,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(1),
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
            Child = mainGrid
        };
        _rootBorder.PreviewKeyDown += OnRootPreviewKeyDown;
        _rootBorder.Tag = (headerIcon, headerDivider, badgeBorder);
        _rootBorder.Loaded += (_, _) =>
        {
            if (_appWindow.IsVisible)
            {
                PositionNearAnchor(_lastAnchorRect, _lastEdge);
            }
        };
        _modulesHost.SizeChanged += (_, _) =>
        {
            if (_appWindow.IsVisible)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_appWindow.IsVisible)
                        PositionNearAnchor(_lastAnchorRect, _lastEdge);
                });
            }
        };

        Content = _rootBorder;

        ApplyWindowChromeAdaptation();
        ApplyCurrentTheme();

        _outsideClickTimer = DispatcherQueue.CreateTimer();
        _outsideClickTimer.Interval = TimeSpan.FromMilliseconds(40);
        _outsideClickTimer.Tick += OnOutsideClickWatchTick;

        _saveDebounceTimer = DispatcherQueue.CreateTimer();
        _saveDebounceTimer.Interval = TimeSpan.FromMilliseconds(300);
        _saveDebounceTimer.IsRepeating = false;
        _saveDebounceTimer.Tick += (_, _) => FlushPendingSave();

        _appWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
        App.Current.UiStateChanged += OnAppUiStateChanged;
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

        bool isHighContrast = ThemeManager.IsHighContrast();
        bool isDark = ThemeManager.ResolveIsDark(overrideSettings ?? App.Current.Config.Personalization);
        var bg = isHighContrast
            ? ThemeManager.GetBrush("CanvasTintBrush", Color.FromArgb(255, 245, 247, 250))
            : ThemeManager.GetBrush("SecondaryTraySurfaceBrush", Color.FromArgb(245, 228, 233, 240));
        var border = isHighContrast
            ? ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226))
            : ThemeManager.GetBrush("SecondaryTrayOuterBorderBrush", Color.FromArgb(40, 15, 23, 42));
        var divider = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238));
        var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 15, 23, 42));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
        var subtleBg = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var accent = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
        var cardSurface = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));
        var inkSecondary = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));

        _rootBorder.Background = bg;
        _rootBorder.BorderBrush = border;
        _footerBar.Background = isHighContrast ? bg : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _footerBar.BorderBrush = divider;
        _txtTitle.Foreground = inkPrimary;
        _txtCountBadge.Foreground = inkMuted;
        _btnCustomize.Foreground = isHighContrast || isDark ? inkPrimary : inkSecondary;
        _btnCustomize.Background = isHighContrast
            ? cardSurface
            : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _btnCustomize.BorderBrush = isHighContrast
            ? border
            : ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
        _btnWorkspace.Foreground = inkPrimary;
        _btnWorkspace.Background = isHighContrast
            ? cardSurface
            : ThemeManager.GetBrush("SecondaryTraySlotIdleBgBrush", Color.FromArgb(22, 255, 255, 255));
        _btnWorkspace.BorderBrush = isHighContrast
            ? border
            : ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));

        if (_rootBorder.Tag is ValueTuple<XamlPath, Border, Border> chrome)
        {
            chrome.Item1.Stroke = accent;
            chrome.Item2.Background = divider;
            chrome.Item3.Background = subtleBg;
        }

        _lastModuleSignature = string.Empty;
        if (_appWindow.IsVisible)
        {
            EnsureModulesBuilt();
            SyncControlValues();
            PositionNearAnchor(_lastAnchorRect, _lastEdge);
        }
    }

    private void ApplyWindowChromeAdaptation()
    {
        if (s_isWin11)
        {
            NativeMethods.SetWindowCornerPreference(_hwnd, NativeMethods.DWMWCP_ROUND);
            _rootBorder.CornerRadius = new CornerRadius(12);
            _footerBar.CornerRadius = new CornerRadius(0, 0, 11, 11);
        }
        else
        {
            _rootBorder.CornerRadius = new CornerRadius(0);
            _footerBar.CornerRadius = new CornerRadius(0);
        }
    }

    internal void ShowAnchored(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        if (App.Current.IsExiting) return;
        if (Environment.TickCount64 - _lastDeactivatedTick < 220) return;

        _lastAnchorRect = anchorRect;
        _lastEdge = edge;
        _hasAcquiredFocus = false;
        _shownAtTick = Environment.TickCount64;

        _txtTitle.Text = LocalizationService.Tr("书签快调", "Quick Tune");
        string customizeLabel = LocalizationService.Tr("自定义...", "Customize...");
        string workspaceLabel = LocalizationService.Tr("主工作台", "Workspace");
        _btnCustomize.Content = customizeLabel;
        _btnWorkspace.Content = workspaceLabel;
        AutomationProperties.SetName(_btnCustomize, customizeLabel);
        AutomationProperties.SetName(_btnWorkspace, workspaceLabel);

        EnsureModulesBuilt();
        SyncControlValues();

        if (!_firstActivatedDone)
        {
            _firstActivatedDone = true;
            Activate();
        }

        bool fromBottom = edge == DockEdge.Bottom;
        PositionNearAnchor(_lastAnchorRect, _lastEdge);
        _appWindow.Show();
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(_hwnd);
        _outsideClickTimer.Start();

        InteractionMotionHelper.AnimateFlyoutEntrance(_rootBorder, fromBottom: fromBottom);
        FocusInitialControl();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                try { _rootBorder.UpdateLayout(); } catch { }
                PositionNearAnchor(_lastAnchorRect, _lastEdge);
                if (_rootBorder.XamlRoot != null && FocusManager.GetFocusedElement(_rootBorder.XamlRoot) == null)
                {
                    FocusInitialControl();
                }
            }
        });
    }

    private void FocusInitialControl()
    {
        if (!_appWindow.IsVisible) return;
        Control? target = FindFirstFocusableControl(_modulesHost) ?? (_btnWorkspace.IsEnabled ? _btnWorkspace : null);
        target?.Focus(FocusState.Programmatic);
    }

    private static Control? FindFirstFocusableControl(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Control ctrl && ctrl.IsEnabled && ctrl.IsTabStop && ctrl.Visibility == Visibility.Visible)
                return ctrl;
            var nested = FindFirstFocusableControl(child);
            if (nested != null)
                return nested;
        }
        return null;
    }

    public void HideFlyout()
    {
        _outsideClickTimer.Stop();
        FlushPendingSave();
        InteractionMotionHelper.ResetTactileState(_btnCustomize);
        InteractionMotionHelper.ResetTactileState(_btnWorkspace);
        if (_appWindow.IsVisible)
        {
            _appWindow.Hide();
        }
    }

    public void CloseForReal()
    {
        _outsideClickTimer.Stop();
        FlushPendingSave();
        _allowRealClose = true;
        App.Current.UiStateChanged -= OnAppUiStateChanged;
        Close();
    }

    private void FlushPendingSave()
    {
        _saveDebounceTimer.Stop();
        if (_pendingSave)
        {
            _pendingSave = false;
            App.Current.SaveConfigInternal();
        }
    }

    private void ScheduleDebouncedSave()
    {
        _pendingSave = true;
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void OnAppUiStateChanged()
    {
        if (!_appWindow.IsVisible) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                SyncControlValues();
            }
        });
    }

    private void EnsureModulesBuilt()
    {
        var q = App.Current.Config.Bookmark.QuickPanel ?? new BookmarkQuickPanelSettings();
        string sig = $"{LocalizationService.CurrentLanguage}|{ThemeManager.IsHighContrast()}|{App.Current.Config.Personalization.ThemeMode}|{App.Current.Config.Personalization.AccentColorHex}|{q.ShowTriggerMode}|{q.ShowOpacitySlider}|{q.ShowShapeStyle}|{q.ShowBookmarkTopmost}|{q.ShowPauseToggle}";
        if (_lastModuleSignature == sig)
            return;

        _lastModuleSignature = sig;
        _modulesHost.Children.Clear();
        _triggerSeg = null;
        _shapeSeg = null;
        _opacitySlider = null;
        _opacityValueText = null;
        _topmostToggle = null;
        _pauseToggle = null;

        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
        var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 15, 23, 42));

        bool anyModule = false;

        if (q.ShowTriggerMode)
        {
            anyModule = true;
            var stack = new StackPanel { Spacing = 5 };
            stack.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("触发方式", "Trigger Mode"),
                FontFamily = SettingsUiKit.FontMedium,
                FontSize = 11.5,
                Foreground = inkMuted
            });
            _triggerSeg = new SegmentedControlHost(
                [
                    new SegmentedOption(LocalizationService.Tr("点击", "Click")),
                    new SegmentedOption(LocalizationService.Tr("悬停", "Hover"))
                ],
                initialIndex: App.Current.Config.Bookmark.TriggerMode == BookmarkTriggerMode.HoverClassic ? 1 : 0,
                compact: true);
            _triggerSeg.SelectionChanged += idx =>
            {
                if (_suppressEvents) return;
                var mode = idx == 1
                    ? BookmarkTriggerMode.HoverClassic
                    : BookmarkTriggerMode.ClickAutoHide;
                App.Current.Config.Bookmark.TriggerMode = mode;
                App.Current.Controller.UpdateConfig(App.Current.Config);
                App.Current.SaveConfigInternal();
                App.Current.NotifyUiStateOnly();
            };
            stack.Children.Add(_triggerSeg.Root);
            _modulesHost.Children.Add(stack);
        }

        if (q.ShowOpacitySlider)
        {
            anyModule = true;
            var stack = new StackPanel { Spacing = 4 };
            var labelRow = new Grid();
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = LocalizationService.Tr("闲置透明度", "Idle Opacity"),
                FontFamily = SettingsUiKit.FontMedium,
                FontSize = 11.5,
                Foreground = inkMuted,
                VerticalAlignment = VerticalAlignment.Center
            };
            _opacityValueText = new TextBlock
            {
                Text = $"{App.Current.Config.Bookmark.DefaultStyle.IdleOpacityPercent}%",
                FontFamily = SettingsUiKit.FontMedium,
                FontSize = 11.5,
                Foreground = inkPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(_opacityValueText, 1);
            labelRow.Children.Add(lbl);
            labelRow.Children.Add(_opacityValueText);

            _opacitySlider = new Slider
            {
                Minimum = 25,
                Maximum = 100,
                StepFrequency = 1,
                Value = App.Current.Config.Bookmark.DefaultStyle.IdleOpacityPercent,
                IsThumbToolTipEnabled = false,
                Margin = new Thickness(0, -2, 0, -2)
            };
            AutomationProperties.SetName(_opacitySlider, LocalizationService.Tr("闲置透明度", "Idle Opacity"));
            _opacitySlider.ValueChanged += (_, e) =>
            {
                if (_suppressEvents) return;
                int val = Math.Clamp((int)Math.Round(e.NewValue), 25, 100);
                if (_opacityValueText != null)
                    _opacityValueText.Text = $"{val}%";
                var style = App.Current.Config.Bookmark.DefaultStyle;
                style.IdleOpacityPercent = val;
                style.HoverOpacityPercent = Math.Max(style.HoverOpacityPercent, Math.Max(45, val));
                App.Current.Controller.UpdateConfig(App.Current.Config);
                ScheduleDebouncedSave();
            };

            stack.Children.Add(labelRow);
            stack.Children.Add(_opacitySlider);
            _modulesHost.Children.Add(stack);
        }

        if (q.ShowShapeStyle)
        {
            anyModule = true;
            var stack = new StackPanel { Spacing = 5 };
            stack.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("书签形态", "Bookmark Style"),
                FontFamily = SettingsUiKit.FontMedium,
                FontSize = 11.5,
                Foreground = inkMuted
            });
            int curShape = App.Current.Config.Bookmark.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread ? 1 : 0;
            _shapeSeg = new SegmentedControlHost(
                [
                    new SegmentedOption(LocalizationService.Tr("多窗底座", "Dock")),
                    new SegmentedOption(LocalizationService.Tr("独立书签", "Individual"))
                ],
                initialIndex: curShape,
                compact: true);
            _shapeSeg.SelectionChanged += idx =>
            {
                if (_suppressEvents) return;
                App.Current.Config.Bookmark.DefaultStyle.ShapeStyle =
                    idx == 1 ? BookmarkShapeStyle.LuminousThread : BookmarkShapeStyle.MiniDock;
                App.Current.Controller.UpdateConfig(App.Current.Config);
                App.Current.SaveConfigInternal();
                App.Current.NotifyUiStateOnly();
            };
            stack.Children.Add(_shapeSeg.Root);
            _modulesHost.Children.Add(stack);
        }

        if (q.ShowBookmarkTopmost)
        {
            anyModule = true;
            var row = CreateCompactToggleRow(
                LocalizationService.Tr("书签保持置顶", "Keep Bookmarks Top"),
                App.Current.Config.Bookmark.IsBookmarkTopmost,
                inkPrimary,
                out _topmostToggle);
            _topmostToggle.Toggled += (_, _) =>
            {
                if (_suppressEvents) return;
                App.Current.Config.Bookmark.IsBookmarkTopmost = _topmostToggle.IsOn;
                App.Current.Controller.UpdateConfig(App.Current.Config);
                App.Current.SaveConfigInternal();
                App.Current.NotifyUiStateOnly();
            };
            _modulesHost.Children.Add(row);
        }

        if (q.ShowPauseToggle)
        {
            anyModule = true;
            var row = CreateCompactToggleRow(
                LocalizationService.Tr("暂停贴边引擎", "Pause Docking Engine"),
                App.Current.Controller.IsPaused,
                inkPrimary,
                out _pauseToggle);
            _pauseToggle.Toggled += (_, _) =>
            {
                if (_suppressEvents) return;
                App.Current.Controller.SetPaused(_pauseToggle.IsOn);
            };
            _modulesHost.Children.Add(row);
        }

        if (!anyModule)
        {
            _modulesHost.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("未启用快调模块，点下方「自定义...」勾选", "No quick modules enabled. Click Customize below."),
                FontFamily = SettingsUiKit.FontRegular,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = inkMuted,
                Margin = new Thickness(0, 4, 0, 4)
            });
        }
    }

    private static Grid CreateCompactToggleRow(string label, bool isOn, Brush fg, out ToggleSwitch toggle)
    {
        var row = new Grid { ColumnSpacing = 8, MinHeight = 28 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tb = new TextBlock
        {
            Text = label,
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 12,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetName(toggle, label);
        Grid.SetColumn(tb, 0);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(tb);
        row.Children.Add(toggle);
        return row;
    }

    private void SyncControlValues()
    {
        _suppressEvents = true;
        try
        {
            int count = App.Current.Controller.DockedCount;
            _txtCountBadge.Text = LocalizationService.Tr($"{count} 贴边", $"{count} docked");

            var bm = App.Current.Config.Bookmark;
            if (_triggerSeg != null)
            {
                int idx = bm.TriggerMode == BookmarkTriggerMode.HoverClassic ? 1 : 0;
                _triggerSeg.SetSelectedIndex(idx, silent: true);
            }

            if (_opacitySlider != null)
            {
                int op = bm.DefaultStyle.IdleOpacityPercent;
                if (Math.Abs(_opacitySlider.Value - op) >= 0.5)
                    _opacitySlider.Value = op;
                if (_opacityValueText != null)
                    _opacityValueText.Text = $"{op}%";
            }

            if (_shapeSeg != null)
            {
                int shapeIdx = bm.DefaultStyle.ShapeStyle == BookmarkShapeStyle.LuminousThread ? 1 : 0;
                _shapeSeg.SetSelectedIndex(shapeIdx, silent: true);
            }

            if (_topmostToggle != null && _topmostToggle.IsOn != bm.IsBookmarkTopmost)
                _topmostToggle.IsOn = bm.IsBookmarkTopmost;

            if (_pauseToggle != null && _pauseToggle.IsOn != App.Current.Controller.IsPaused)
                _pauseToggle.IsOn = App.Current.Controller.IsPaused;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void PositionNearAnchor(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        double measuredDipH = 0;
        try
        {
            _rootBorder.UpdateLayout();
            double innerW = Math.Max(120, FlyoutDipWidth - 2);
            _headerStack.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            _modulesHost.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            _footerBar.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            double headerH = _headerStack.DesiredSize.Height;
            double modulesH = _modulesHost.DesiredSize.Height;
            double footerH = _footerBar.DesiredSize.Height;
            measuredDipH = headerH + modulesH + footerH + 4;
            if (headerH <= 0 || footerH <= 0)
                measuredDipH = Math.Max(measuredDipH, 240);
        }
        catch { }
        if (measuredDipH < 140) measuredDipH = 260;

        int physW = (int)Math.Round(FlyoutDipWidth * scale);
        int physH = (int)Math.Ceiling(measuredDipH * scale);
        int gap = (int)Math.Round(8 * scale);

        var refPt = new NativeMethods.POINT
        {
            X = (anchorRect.Left + anchorRect.Right) / 2,
            Y = (anchorRect.Top + anchorRect.Bottom) / 2
        };

        var areaInfo = NativeMethods.GetWorkAreaFromPoint(refPt);
        if (areaInfo == null)
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
            return;
        }

        var (work, mon) = areaInfo.Value;
        physW = Math.Min(physW, Math.Max(180, work.Width - gap * 2));
        physH = Math.Min(physH, Math.Max(140, work.Height - gap * 2));

        int x;
        int y;
        switch (edge)
        {
            case DockEdge.Right:
                x = anchorRect.Left - physW - gap;
                y = anchorRect.Top;
                break;
            case DockEdge.Left:
                x = anchorRect.Right + gap;
                y = anchorRect.Top;
                break;
            case DockEdge.Top:
                x = anchorRect.Left;
                y = anchorRect.Bottom + gap;
                break;
            case DockEdge.Bottom:
                x = anchorRect.Left;
                y = anchorRect.Top - physH - gap;
                break;
            default:
                bool onRightHalf = refPt.X >= mon.Left + mon.Width / 2;
                x = onRightHalf ? anchorRect.Left - physW - gap : anchorRect.Right + gap;
                y = anchorRect.Top;
                break;
        }

        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - physW - gap));
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - physH - gap));

        var curPos = _appWindow.Position;
        var curSize = _appWindow.Size;
        if (curPos.X != x || curPos.Y != y || Math.Abs(curSize.Width - physW) > 1 || Math.Abs(curSize.Height - physH) > 1)
        {
            _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
        }
    }

    private void OnOutsideClickWatchTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_appWindow.IsVisible)
        {
            _outsideClickTimer.Stop();
            return;
        }
        if (Environment.TickCount64 - _shownAtTick < 200)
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
                _hasAcquiredFocus = true;
            return;
        }

        if (!_hasAcquiredFocus || Environment.TickCount64 - _shownAtTick < 220)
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

    private async void OnCustomizeClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        await App.Current.OpenBookmarkQuickCustomizeAsync();
    }

    private void OnWorkspaceClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.ShowMainWindow();
    }
}
