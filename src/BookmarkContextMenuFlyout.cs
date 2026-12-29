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
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace SteamEdgeHide;

/// <summary>
/// 书签右键高清原生菜单窗口（WinUI 3 + DirectWrite HarmonyOS Sans SC 零锯齿）：
/// - 替代原 GDI+ 离屏菜单，与主界面/快调卡视觉与字体 100% 统一；
/// - 清晰的分组小标题消除「Ctrl+拖 / Shift+拖」按键提示误导；
/// - 内置「隐藏/显示任务栏图标」与「隐藏/显示托盘图标」双向切换。
/// </summary>
internal sealed class BookmarkContextMenuFlyout : Window
{
    private static readonly bool s_isWin11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    private const int MenuDipWidth = 236;

    private readonly IntPtr _hwnd;
    internal IntPtr WindowHandle => _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Border _rootBorder;
    private readonly StackPanel _headerStack;
    private readonly ScrollViewer _itemsScroll;
    private readonly StackPanel _itemsHost;
    private readonly Image _appIconImage;
    private readonly TextBlock _txtAppTitle;
    private readonly Border _statusPill;
    private readonly TextBlock _txtStatus;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;

    private bool _allowRealClose;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;
    private Action<BookmarkInteractionEvent>? _onActionInvoked;

    public bool IsVisible => _appWindow.IsVisible;

    public BookmarkContextMenuFlyout()
    {
        Title = "EdgeStudioBookmarkContextMenu";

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

        _appIconImage = new Image
        {
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center
        };
        _txtAppTitle = new TextBlock
        {
            FontFamily = SettingsUiKit.FontMedium,
            FontSize = 12.5,
            FontWeight = FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _txtStatus = new TextBlock
        {
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusPill = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _txtStatus
        };

        var headerGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(12, 10, 12, 9) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_appIconImage, 0);
        Grid.SetColumn(_txtAppTitle, 1);
        Grid.SetColumn(_statusPill, 2);
        headerGrid.Children.Add(_appIconImage);
        headerGrid.Children.Add(_txtAppTitle);
        headerGrid.Children.Add(_statusPill);

        var headerDivider = new Border { Height = 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        _headerStack = new StackPanel();
        _headerStack.Children.Add(headerGrid);
        _headerStack.Children.Add(headerDivider);

        _itemsHost = new StackPanel
        {
            Spacing = 2,
            Padding = new Thickness(6, 6, 6, 6),
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled
        };
        _itemsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _itemsHost
        };

        var mainGrid = new Grid { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_headerStack, 0);
        Grid.SetRow(_itemsScroll, 1);
        mainGrid.Children.Add(_headerStack);
        mainGrid.Children.Add(_itemsScroll);

        _rootBorder = new Border
        {
            Width = MenuDipWidth,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(1),
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
            Child = mainGrid
        };
        _rootBorder.PreviewKeyDown += OnRootPreviewKeyDown;
        _rootBorder.Tag = headerDivider;
        _rootBorder.Loaded += (_, _) =>
        {
            if (_appWindow.IsVisible)
                PositionNearCursor(_lastAnchorPt);
        };
        _itemsHost.SizeChanged += (_, _) =>
        {
            if (_appWindow.IsVisible)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_appWindow.IsVisible)
                        PositionNearCursor(_lastAnchorPt);
                });
            }
        };

        Content = _rootBorder;

        ApplyWindowChromeAdaptation();
        ApplyCurrentTheme();

        _outsideClickTimer = DispatcherQueue.CreateTimer();
        _outsideClickTimer.Interval = TimeSpan.FromMilliseconds(40);
        _outsideClickTimer.Tick += OnOutsideClickWatchTick;

        _appWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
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
        var bg = isHighContrast
            ? ThemeManager.GetBrush("CanvasTintBrush", Color.FromArgb(255, 245, 247, 250))
            : ThemeManager.GetBrush("SecondaryTraySurfaceBrush", Color.FromArgb(245, 228, 233, 240));
        var border = isHighContrast
            ? ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226))
            : ThemeManager.GetBrush("SecondaryTrayOuterBorderBrush", Color.FromArgb(40, 15, 23, 42));
        var divider = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238));
        var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 15, 23, 42));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
        var subtleBg = ThemeManager.GetBrush("SecondaryTrayBadgeBgBrush", Color.FromArgb(24, 15, 23, 42));

        _rootBorder.Background = bg;
        _rootBorder.BorderBrush = border;
        _txtAppTitle.Foreground = inkPrimary;
        _txtStatus.Foreground = inkMuted;
        _statusPill.Background = subtleBg;

        if (_rootBorder.Tag is Border headerDivider)
            headerDivider.Background = divider;
    }

    private void ApplyWindowChromeAdaptation()
    {
        if (s_isWin11)
        {
            NativeMethods.SetWindowCornerPreference(_hwnd, NativeMethods.DWMWCP_ROUND);
            _rootBorder.CornerRadius = new CornerRadius(12);
        }
        else
        {
            _rootBorder.CornerRadius = new CornerRadius(0);
        }
    }

    public void ShowForRequest(BookmarkContextMenuRequest req, Action<BookmarkInteractionEvent> onActionInvoked)
    {
        if (App.Current.IsExiting) return;

        _lastAnchorPt = req.ScreenPt;
        _onActionInvoked = onActionInvoked;
        _hasAcquiredFocus = false;
        _shownAtTick = Environment.TickCount64;

        ApplyCurrentTheme();

        _txtAppTitle.Text = string.IsNullOrWhiteSpace(req.AppName) ? req.ProcessName : req.AppName;
        _txtStatus.Text = req.SlotState switch
        {
            BookmarkSlotState.Visible when req.IsPinnedCompare => LocalizationService.Tr("钉住对照", "Pinned"),
            BookmarkSlotState.Visible => LocalizationService.Tr("已展开", "Expanded"),
            BookmarkSlotState.Minimized => LocalizationService.Tr("已最小化", "Minimized"),
            BookmarkSlotState.TrayResident => LocalizationService.Tr("后台驻留", "In Tray"),
            _ => LocalizationService.Tr("已隐藏", "Hidden")
        };

        _appIconImage.Source = null;
        var visual = AppIconColorExtractor.GetVisual(
            req.TargetHwnd,
            req.Pid,
            req.ProcessName,
            string.IsNullOrWhiteSpace(req.ExePath) ? null : req.ExePath);
        if (visual != null)
        {
            _ = AssignIconAsync(_appIconImage, visual);
        }

        BuildMenuItems(req);

        if (!_firstActivatedDone)
        {
            _firstActivatedDone = true;
            Activate();
        }

        PositionNearCursor(req.ScreenPt);
        _appWindow.Show();
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(_hwnd);
        _outsideClickTimer.Start();

        InteractionMotionHelper.AnimateFlyoutEntrance(_rootBorder, fromBottom: false);
        FocusFirstMenuItem();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                try { _rootBorder.UpdateLayout(); } catch { }
                PositionNearCursor(_lastAnchorPt);
                if (_rootBorder.XamlRoot != null && FocusManager.GetFocusedElement(_rootBorder.XamlRoot) == null)
                {
                    FocusFirstMenuItem();
                }
            }
        });
    }

    private void FocusFirstMenuItem()
    {
        if (!_appWindow.IsVisible) return;
        foreach (var child in _itemsHost.Children)
        {
            if (child is Button btn && btn.IsEnabled && btn.Visibility == Visibility.Visible)
            {
                btn.Focus(FocusState.Programmatic);
                break;
            }
        }
    }

    private void BuildMenuItems(BookmarkContextMenuRequest req)
    {
        _itemsHost.Children.Clear();

        bool highContrast = ThemeManager.IsHighContrast();
        var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 15, 23, 42));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
        var accent = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
        var dividerBrush = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238));
        var dangerBrush = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 68, 78));

        void AddDivider()
        {
            _itemsHost.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(8, 4, 8, 4),
                Background = dividerBrush
            });
        }

        void AddSectionLabel(string text)
        {
            _itemsHost.Children.Add(new TextBlock
            {
                Text = text,
                FontFamily = SettingsUiKit.FontRegular,
                FontSize = 10.5,
                Foreground = inkMuted,
                Margin = new Thickness(10, 2, 10, 2)
            });
        }

        void AddMenuItem(
            string label,
            string pathData,
            BookmarkInteractionEvent ev,
            bool isChecked = false,
            bool isDisabled = false,
            bool isDanger = false,
            string? trailingHint = null)
        {
            var fg = isDisabled
                ? (highContrast ? inkMuted : new SolidColorBrush(Color.FromArgb(120, 148, 163, 184)))
                : (isDanger ? dangerBrush : (isChecked ? accent : inkPrimary));

            var grid = new Grid { ColumnSpacing = 9, IsHitTestVisible = false };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new XamlPath
            {
                Width = 13,
                Height = 13,
                Stretch = Stretch.Uniform,
                Stroke = fg,
                StrokeThickness = 1.35,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Data = Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), pathData) as Geometry
            };
            var text = new TextBlock
            {
                Text = label,
                FontFamily = SettingsUiKit.FontRegular,
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(icon, 0);
            Grid.SetColumn(text, 1);
            grid.Children.Add(icon);
            grid.Children.Add(text);

            if (isChecked)
            {
                var check = new XamlPath
                {
                    Width = 11,
                    Height = 11,
                    Stretch = Stretch.Uniform,
                    Stroke = accent,
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    VerticalAlignment = VerticalAlignment.Center,
                    Data = Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "M2,8 L6,12 L14,4") as Geometry
                };
                Grid.SetColumn(check, 2);
                grid.Children.Add(check);
            }
            else if (!string.IsNullOrEmpty(trailingHint))
            {
                var hint = new TextBlock
                {
                    Text = trailingHint,
                    FontFamily = SettingsUiKit.FontRegular,
                    FontSize = 10.5,
                    Foreground = inkMuted,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(hint, 2);
                grid.Children.Add(hint);
            }

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinHeight = 30,
                Height = 30,
                Padding = new Thickness(9, 0, 9, 0),
                CornerRadius = new CornerRadius(7),
                BorderThickness = highContrast && isChecked ? new Thickness(1) : new Thickness(0),
                BorderBrush = highContrast && isChecked ? accent : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                Background = isChecked
                    ? ThemeManager.GetBrush("TonalBgBrush", Color.FromArgb(26, 37, 99, 235))
                    : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                IsEnabled = !isDisabled,
                UseSystemFocusVisuals = true,
                Content = grid
            };
            AutomationProperties.SetName(btn, string.IsNullOrEmpty(trailingHint) ? label : $"{label} ({trailingHint})");
            if (!isDisabled)
            {
                btn.Click += (_, _) =>
                {
                    var cb = _onActionInvoked;
                    HideFlyout();
                    cb?.Invoke(ev);
                };
            }
            _itemsHost.Children.Add(btn);
        }

        const string IconBell = "M8,2 C5.5,2 4,3.8 4,6.2 L4,9.5 L2.5,11.5 L13.5,11.5 L12,9.5 L12,6.2 C12,3.8 10.5,2 8,2 Z M6.5,13 C6.9,13.8 7.4,14.2 8,14.2 C8.6,14.2 9.1,13.8 9.5,13";
        const string IconPin = "M5.5,2.5 L10.5,2.5 L10,6.5 L12.5,9 L3.5,9 L6,6.5 Z M8,9 L8,13.5";
        const string IconTopmost = "M3,3.5 L13,3.5 M8,13.5 L8,6 M5,8.8 L8,5.8 L11,8.8";
        const string IconTaskbar = "M2,4 C2,3.4 2.4,3 3,3 L13,3 C13.6,3 14,3.4 14,4 L14,12 C14,12.6 13.6,13 13,13 L3,13 C2.4,13 2,12.6 2,12 Z M4,10 L12,10";
        const string IconTray = "M2,4 C2,3.4 2.4,3 3,3 L13,3 C13.6,3 14,3.4 14,4 L14,12 C14,12.6 13.6,13 13,13 L3,13 C2.4,13 2,12.6 2,12 Z M9.5,9.5 A1.2,1.2 0 1 1 9.5,9.49";
        const string IconArrowRight = "M3,8 L13,8 M9.5,4.5 L13,8 L9.5,11.5";
        const string IconArrowUp = "M8,13 L8,3 M4.5,6.5 L8,3 L11.5,6.5";
        const string IconArrowDown = "M8,3 L8,13 M4.5,9.5 L8,13 L11.5,9.5";
        const string IconSliders = "M2,4.5 L14,4.5 M5.5,2.5 L5.5,6.5 M2,11.5 L14,11.5 M10.5,9.5 L10.5,13.5";
        const string IconUndock = "M6,2.5 L3.5,2.5 C2.9,2.5 2.5,2.9 2.5,3.5 L2.5,12.5 C2.5,13.1 2.9,13.5 3.5,13.5 L6,13.5 M6.5,8 L13.5,8 M10.5,5 L13.5,8 L10.5,11";

        if (req.HasUnread)
        {
            AddMenuItem(
                LocalizationService.Tr("清除未读消息角标", "Clear Unread Badge"),
                IconBell,
                new BookmarkInteractionEvent(BookmarkInteractionKind.ContextClearUnread, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId));
            AddMenuItem(
                LocalizationService.Tr("查看最近通知记录...", "Recent Notification History..."),
                IconBell,
                new BookmarkInteractionEvent(BookmarkInteractionKind.ContextOpenNotificationHistory, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId));
            AddDivider();
        }

        // 第 1 组：快捷控制 + 任务栏/托盘双向切换
        AddMenuItem(
            req.IsPinnedCompare
                ? LocalizationService.Tr("取消临时钉住", "Unpin Compare")
                : LocalizationService.Tr("临时钉住对照", "Pin for Compare"),
            IconPin,
            new BookmarkInteractionEvent(BookmarkInteractionKind.ContextPinCompare, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId),
            isChecked: req.IsPinnedCompare,
            trailingHint: LocalizationService.Tr("中键", "Middle"));

        AddMenuItem(
            LocalizationService.Tr("切换窗口置顶", "Toggle Always-on-Top"),
            IconTopmost,
            new BookmarkInteractionEvent(BookmarkInteractionKind.ContextToggleTopmost, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId),
            isChecked: req.IsWindowPinned,
            isDisabled: req.SlotState == BookmarkSlotState.TrayResident && !NativeMethods.IsWindow(req.TargetHwnd));

        AddMenuItem(
            req.IsTaskbarHidden
                ? LocalizationService.Tr("显示任务栏图标", "Show Taskbar Icon")
                : LocalizationService.Tr("隐藏任务栏图标", "Hide Taskbar Icon"),
            IconTaskbar,
            new BookmarkInteractionEvent(BookmarkInteractionKind.ContextToggleTaskbarIcon, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId),
            isChecked: req.IsTaskbarHidden);

        AddMenuItem(
            req.IsTrayHidden
                ? LocalizationService.Tr("显示托盘图标", "Show Tray Icon")
                : LocalizationService.Tr("隐藏托盘图标", "Hide Tray Icon"),
            IconTray,
            new BookmarkInteractionEvent(BookmarkInteractionKind.ContextToggleTrayIcon, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId),
            isChecked: req.IsTrayHidden);

        // 第 2 组：贴边方向（说明置于分组标题，消除按键误导）
        AddDivider();
        AddSectionLabel(LocalizationService.Tr("贴边方向 · Ctrl+拖自由移边", "Move Edge · Ctrl+Drag"));
        (DockEdge Edge, BookmarkInteractionKind Kind, string Zh, string En)[] edgeOptions =
        [
            (DockEdge.Left, BookmarkInteractionKind.ContextMoveToLeft, "移至屏幕左侧", "Move to Left Edge"),
            (DockEdge.Right, BookmarkInteractionKind.ContextMoveToRight, "移至屏幕右侧", "Move to Right Edge"),
            (DockEdge.Top, BookmarkInteractionKind.ContextMoveToTop, "移至屏幕顶部", "Move to Top Edge"),
            (DockEdge.Bottom, BookmarkInteractionKind.ContextMoveToBottom, "移至屏幕底部", "Move to Bottom Edge")
        ];
        foreach (var opt in edgeOptions)
        {
            if (opt.Edge == req.CurrentEdge) continue;
            AddMenuItem(
                LocalizationService.Tr(opt.Zh, opt.En),
                IconArrowRight,
                new BookmarkInteractionEvent(opt.Kind, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId));
        }

        // 第 3 组：组内排序
        if (req.GroupSlotCount >= 2)
        {
            AddDivider();
            AddSectionLabel(LocalizationService.Tr("组内排序 · Shift+拖自由换位", "Reorder · Shift+Drag"));
            AddMenuItem(
                LocalizationService.Tr("组内前移一位", "Move Earlier"),
                IconArrowUp,
                new BookmarkInteractionEvent(BookmarkInteractionKind.ContextReorderPrev, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId));
            AddMenuItem(
                LocalizationService.Tr("组内后移一位", "Move Later"),
                IconArrowDown,
                new BookmarkInteractionEvent(BookmarkInteractionKind.ContextReorderNext, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId));
        }

        // 第 4 组：设置与解除
        AddDivider();
        AddMenuItem(
            LocalizationService.Tr("书签快捷调节...", "Bookmark Quick Tune..."),
            IconSliders,
            new BookmarkInteractionEvent(
                BookmarkInteractionKind.ContextOpenQuickPanel,
                TargetHwnd: req.TargetHwnd,
                RuleId: req.RuleId,
                Edge: req.CurrentEdge,
                AnchorRect: new NativeMethods.RECT
                {
                    Left = req.ScreenPt.X,
                    Top = req.ScreenPt.Y,
                    Right = req.ScreenPt.X + 1,
                    Bottom = req.ScreenPt.Y + 1
                }));

        if (!string.IsNullOrEmpty(req.RuleId))
        {
            AddMenuItem(
                LocalizationService.Tr("独立规则设置...", "App Rule Settings..."),
                IconSliders,
                new BookmarkInteractionEvent(BookmarkInteractionKind.ContextOpenRuleSettings, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId));
        }

        AddMenuItem(
            LocalizationService.Tr("取消贴边隐藏", "Undock & Restore"),
            IconUndock,
            new BookmarkInteractionEvent(BookmarkInteractionKind.ContextUndock, TargetHwnd: req.TargetHwnd, RuleId: req.RuleId),
            isDanger: true);
    }

    private static async Task AssignIconAsync(Image img, AppIconColorExtractor.CachedAppVisual visual)
    {
        try
        {
            if (visual.IconBgraPixels.Length == 0 || visual.IconWidth <= 0 || visual.IconHeight <= 0) return;
            var buffer = CryptographicBuffer.CreateFromByteArray(visual.IconBgraPixels);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                visual.IconWidth,
                visual.IconHeight,
                BitmapAlphaMode.Straight);
            var converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(converted);
            converted.Dispose();
            img.Source = source;
        }
        catch { }
    }

    public void HideFlyout()
    {
        _outsideClickTimer.Stop();
        if (_appWindow.IsVisible)
            _appWindow.Hide();
    }

    public void CloseForReal()
    {
        _outsideClickTimer.Stop();
        _allowRealClose = true;
        Close();
    }

    private void PositionNearCursor(NativeMethods.POINT pt)
    {
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        double measuredDipH = 0;
        try
        {
            _rootBorder.UpdateLayout();
            double innerW = Math.Max(120, MenuDipWidth - 2);
            _headerStack.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            _itemsHost.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            measuredDipH = _headerStack.DesiredSize.Height + _itemsHost.DesiredSize.Height + 4;
        }
        catch { }
        if (measuredDipH < 120) measuredDipH = 340;

        int physW = (int)Math.Round(MenuDipWidth * scale);
        int physH = (int)Math.Ceiling(measuredDipH * scale);
        int gap = (int)Math.Round(4 * scale);

        var areaInfo = NativeMethods.GetWorkAreaFromPoint(pt);
        if (areaInfo == null)
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
            return;
        }

        var work = areaInfo.Value.WorkArea;
        physW = Math.Min(physW, Math.Max(180, work.Width - gap * 2));
        physH = Math.Min(physH, Math.Max(140, work.Height - gap * 2));

        int x = pt.X;
        if (x + physW > work.Right - gap)
            x = pt.X - physW;
        int y = pt.Y;
        if (y + physH > work.Bottom - gap)
            y = pt.Y - physH;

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
        if (Environment.TickCount64 - _shownAtTick < 180)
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

        if (!_hasAcquiredFocus || Environment.TickCount64 - _shownAtTick < 200)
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
}
