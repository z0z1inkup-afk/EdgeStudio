using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SteamEdgeHide.UIEffects;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.UI;

namespace SteamEdgeHide;

/// <summary>3×3 九宫格手势板：支持按住鼠标滑动连线或依次点击圆点录入顺序（至少 4 个点），顺序以序号显示。</summary>
internal sealed class GesturePad : Grid
{
    private static SolidColorBrush s_idleBg => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
    private static SolidColorBrush s_idleBorder => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
    private static SolidColorBrush s_activeBg => ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_activeFg => ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255));

    private readonly List<int> _sequence = [];
    private readonly Button[] _nodes = new Button[9];
    private bool _isDragging;

    public event Action? Changed;

    public string Secret => string.Join("-", _sequence);
    public int Count => _sequence.Count;

    public GesturePad()
    {
        Width = 172;
        Height = 172;
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        PointerReleased += (_, _) => _isDragging = false;
        PointerExited += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                _isDragging = false;
        };

        for (int i = 0; i < 3; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < 9; i++)
        {
            var btn = new Button
            {
                Width = 44,
                Height = 44,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(22),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = s_idleBg,
                BorderBrush = s_idleBorder,
                BorderThickness = new Thickness(1),
                UseSystemFocusVisuals = true,
                Tag = i
            };
            AutomationProperties.SetName(btn, LocalizationService.Tr($"手势圆点 {i + 1}", $"Pattern dot {i + 1}"));
            btn.Click += OnNodeClick;
            btn.PointerPressed += OnNodePointerPressed;
            btn.PointerEntered += OnNodePointerEntered;
            SetRow(btn, i / 3);
            SetColumn(btn, i % 3);
            _nodes[i] = btn;
            Children.Add(btn);
        }
    }

    private void SelectNode(Button btn, int idx)
    {
        if (_sequence.Contains(idx)) return;

        _sequence.Add(idx);
        btn.Background = s_activeBg;
        btn.BorderBrush = s_activeBg;
        btn.Content = new TextBlock
        {
            Text = _sequence.Count.ToString(),
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = 14,
            FontWeight = FontWeights.Normal,
            Foreground = s_activeFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Changed?.Invoke();
    }

    private void OnNodePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx)
        {
            _isDragging = true;
            SelectNode(btn, idx);
        }
    }

    private void OnNodePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx &&
            (_isDragging || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
        {
            SelectNode(btn, idx);
        }
    }

    private void OnNodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx)
        {
            SelectNode(btn, idx);
        }
    }

    public void Reset()
    {
        _sequence.Clear();
        foreach (var n in _nodes)
        {
            n.Background = s_idleBg;
            n.BorderBrush = s_idleBorder;
            n.Content = null;
        }
        Changed?.Invoke();
    }
}

public static class TrayPrivacyDialogs
{
    private static SolidColorBrush s_inkPrimary => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_inkMuted => ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
    private static SolidColorBrush s_danger => ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
    private const int MinGestureNodes = 4;
    private const int MaxVerifyAttempts = 5;

    /// <summary>主界面 / 托盘面板上的状态摘要；开启验证保护时只显示数量，不暴露被隐藏软件名称。</summary>
    public static string DescribeHint(AppConfig cfg)
    {
        var s = cfg.TrayDeepHide;
        string hk = cfg.Hotkeys.ToggleDeepHideTray;
        if (s.ProcessNames.Count == 0)
            return LocalizationService.Tr("未选择软件 · 点击配置隐藏列表", "No apps selected · Click to configure");

        if (s.Enabled)
        {
            int suppressedCount = s.ProcessNames.Count(SystemTrayManager.IsProcessAntiFlickerSuppressed);
            int activeCount = Math.Max(0, s.ProcessNames.Count - suppressedCount);
            string tail = s.IsProtected
                ? LocalizationService.Tr(" · 已启用验证保护", " · Privacy Locked")
                : string.Empty;
            if (suppressedCount > 0)
            {
                return LocalizationService.Tr(
                    $"已隐藏 {activeCount} 项（防闪烁跳过 {suppressedCount} 项）{tail}",
                    $"{activeCount} hidden ({suppressedCount} anti-flicker skipped){tail}");
            }
            return LocalizationService.Tr(
                $"已深度隐藏 {s.ProcessNames.Count} 个软件图标{tail}",
                $"Deep-hiding {s.ProcessNames.Count} app tray icon(s){tail}");
        }

        return string.IsNullOrWhiteSpace(hk)
            ? LocalizationService.Tr($"已关闭 · 保留 {s.ProcessNames.Count} 项规则", $"Off · {s.ProcessNames.Count} rule(s) saved")
            : LocalizationService.Tr($"已关闭 · 按 {hk} 一键隐藏 ({s.ProcessNames.Count} 项)", $"Off · Press {hk} to hide ({s.ProcessNames.Count})");
    }

    // ───────────────────────── 验证对话框 ─────────────────────────

    public static async Task<bool> ShowVerifyDialogAsync(XamlRoot xamlRoot, TrayDeepHideSettings settings)
    {
        if (!settings.IsProtected) return true;

        bool gesture = settings.ProtectMode == TrayProtectMode.Gesture;
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot, "验证");
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 400, minWidth: 360, maxWidth: 440, maxHeight: 460, xamlRoot: xamlRoot);

        var root = new StackPanel
        {
            Width = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 360, 300),
            Spacing = 12
        };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "验证身份",
            gesture ? "请依次点击或滑动圆点还原九宫格手势" : "请输入无痕恢复密码以继续"));

        PasswordBox? pwd = null;
        GesturePad? pad = null;
        if (gesture)
        {
            pad = new GesturePad { HorizontalAlignment = HorizontalAlignment.Center };
            root.Children.Add(SettingsUiKit.CreateCard("九宫格验证", pad));
        }
        else
        {
            var pwdStack = new StackPanel { Spacing = 6 };
            pwdStack.Children.Add(SettingsUiKit.CreateFieldLabel("无痕恢复密码"));
            pwd = new PasswordBox
            {
                CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
                PlaceholderText = "输入密码"
            };
            AutomationProperties.SetName(pwd, LocalizationService.Tr("无痕恢复密码", "Privacy Password"));
            pwdStack.Children.Add(pwd);
            root.Children.Add(SettingsUiKit.CreateCard("密码验证", pwdStack));
            dlg.Opened += (_, _) => pwd.Focus(FocusState.Programmatic);
        }

        var err = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_danger
        };
        root.Children.Add(err);

        // 忘记密码 / 手势自救折叠面板（二次确认后强制还原全部隐藏图标并解除密码锁）
        var forgotConfirmPanel = new Border
        {
            Visibility = Visibility.Collapsed,
            CornerRadius = new CornerRadius(10),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 245, 240, 242)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var forgotConfirmStack = new StackPanel { Spacing = 8 };
        forgotConfirmStack.Children.Add(new TextBlock
        {
            Text = "安全重置说明：为防止他人在无感知下篡改名单，重置将立即清除密码锁，并把所有已隐藏的托盘图标全部恢复显示到系统任务栏。",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkPrimary
        });
        var btnConfirmForgotReset = new Button
        {
            Content = "确认清除密码并还原全部托盘图标",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnConfirmForgotReset, "DangerOutlineButtonStyle");
        btnConfirmForgotReset.Height = 30;
        btnConfirmForgotReset.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnConfirmForgotReset.FontSize = 12;
        forgotConfirmStack.Children.Add(btnConfirmForgotReset);
        forgotConfirmPanel.Child = forgotConfirmStack;

        var btnForgotToggle = new Button
        {
            Content = "忘记密码或手势？点击安全重置",
            HorizontalAlignment = HorizontalAlignment.Left,
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnForgotToggle, "SubtleGhostButtonStyle");
        btnForgotToggle.Height = 26;
        btnForgotToggle.Padding = new Thickness(6, 0, 6, 0);
        btnForgotToggle.FontSize = 11.5;
        btnForgotToggle.Click += (_, _) =>
        {
            forgotConfirmPanel.Visibility = forgotConfirmPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        };
        root.Children.Add(btnForgotToggle);
        root.Children.Add(forgotConfirmPanel);

        bool verified = false;
        btnConfirmForgotReset.Click += (_, _) =>
        {
            App.Current.ResetForgottenTrayProtectionAndRestoreAll();
            // 安全重置已将全部托盘图标恢复至任务栏并关闭深度隐藏，此处必须返回 false 中止调用方继续弹出空白二级托盘
            verified = false;
            dlg.Hide();
        };

        int fails = 0;
        dlg.PrimaryButtonClick += (_, args) =>
        {
            string secret = gesture ? pad!.Secret : pwd!.Password;
            if (settings.VerifySecret(secret))
            {
                verified = true;
                return;
            }

            fails++;
            if (fails >= MaxVerifyAttempts)
            {
                args.Cancel = true;
                err.Text = LocalizationService.Tr(
                    "连续验证失败次数已达上限，若遗忘密码可点击下方「忘记密码或手势」安全重置。",
                    "Maximum attempts reached. Use Safe Reset below if you forgot your password or pattern.");
                err.Visibility = Visibility.Visible;
                forgotConfirmPanel.Visibility = Visibility.Visible;
                return;
            }

            args.Cancel = true;
            err.Text = LocalizationService.Tr(
                $"验证未通过，还可尝试 {MaxVerifyAttempts - fails} 次",
                $"Verification failed ({MaxVerifyAttempts - fails} attempt(s) left)");
            err.Visibility = Visibility.Visible;
            if (pad != null) pad.Reset();
            else pwd!.Password = string.Empty;
        };

        dlg.Content = root;
        LocalizationService.ApplyToDialog(dlg);
        await dlg.ShowAsync();
        return verified;
    }

    // ───────────────────────── 管理对话框 ─────────────────────────

    public static async Task<bool> ShowManagerDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var settings = config.TrayDeepHide;
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot, "保存并应用");
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 760, minWidth: 680, maxWidth: 820, maxHeight: 650, xamlRoot: xamlRoot);

        var selected = new HashSet<string>(settings.ProcessNames, StringComparer.OrdinalIgnoreCase);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 720, 500);
        double bodyMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 188, minHeight: 260, maxHeight: 460, maxDialogHeight: 650);
        var root = new StackPanel { Width = contentW, Spacing = 12 };

        var tabBar = new SegmentedControlHost(
            [
                new SegmentedOption("托盘图标管理"),
                new SegmentedOption("隐私验证保护")
            ],
            initialIndex: 0,
            compact: true,
            fixedWidth: 236);

        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "隐藏系统托盘",
            "将指定软件的托盘图标从任务栏与折叠区隐身，软件后台照常运行",
            rightControl: tabBar.Root));

        // ═══════════════ Tab 1：托盘图标管理（左列表 + 右 276px 规整卡片列表，左右等高对齐）═══════════════
        var tabManage = new Grid { ColumnSpacing = 16 };
        tabManage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabManage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(276) });

        // 左栏：顶部总开关 + 第三方托盘列表（用 Grid Auto + * 保证底缘与右栏齐平）
        var leftCol = new Grid { RowSpacing = 10 };
        leftCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var (residentRow, tglResidentMonitor, _) = SettingsUiKit.CreateToggleRow(
            "后台运行状态监控",
            "图标右下角显示小圆点提示运行状态，未启动的软件可点击一键补启",
            settings.EnableResidentMonitor);
        AutomationProperties.SetName(tglResidentMonitor, LocalizationService.Tr("后台运行状态监控", "Background Readiness Monitor"));
        var topSwitchesCard = SettingsUiKit.CreateCard(null, residentRow, padding: new Thickness(14, 10, 14, 10));
        Grid.SetRow(topSwitchesCard, 0);
        leftCol.Children.Add(topSwitchesCard);

        var listBody = new Grid { RowSpacing = 8 };
        listBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var listHeader = new Grid { ColumnSpacing = 8 };
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var listTitle = new TextBlock
        {
            Text = "托盘中的第三方软件",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = SettingsUiKit.GroupTitleFontSize,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = s_inkPrimary
        };
        var btnRefresh = new Button
        {
            Content = "刷新列表"
        };
        AutomationProperties.SetName(btnRefresh, LocalizationService.Tr("刷新列表", "Refresh"));
        SettingsUiKit.ApplyButtonStyle(btnRefresh, "RowActionButtonStyle");
        btnRefresh.Height = 28;
        btnRefresh.Padding = new Thickness(10, 0, 10, 0);
        btnRefresh.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnRefresh.FontSize = 11.5;
        InteractionMotionHelper.AttachTactilePressFeedback(btnRefresh, hoverScale: 1.0f, pressScale: 0.96f);

        Grid.SetColumn(listTitle, 0);
        Grid.SetColumn(btnRefresh, 1);
        listHeader.Children.Add(listTitle);
        listHeader.Children.Add(btnRefresh);
        Grid.SetRow(listHeader, 0);
        listBody.Children.Add(listHeader);

        var listPanel = new StackPanel { Spacing = 4, Padding = new Thickness(0, 2, 4, 6) };
        var listScroll = new ScrollViewer
        {
            MaxHeight = Math.Max(90, bodyMaxH - 188),
            Padding = new Thickness(0, 0, 12, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listPanel
        };
        Grid.SetRow(listScroll, 1);
        listBody.Children.Add(listScroll);

        var listCard = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = listBody
        };
        Grid.SetRow(listCard, 1);
        leftCol.Children.Add(listCard);

        Grid.SetColumn(leftCol, 0);
        tabManage.Children.Add(leftCol);

        // 右栏（276px 规整单列卡片列表，底缘与左栏严格对齐）
        var rightBody = new Grid { RowSpacing = 8 };
        rightBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var rightHeader = new Grid { ColumnSpacing = 8 };
        rightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var txtCount = new TextBlock
        {
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = SettingsUiKit.GroupTitleFontSize,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = s_inkPrimary
        };
        var btnRestoreAll = new Button
        {
            Content = "一键恢复"
        };
        AutomationProperties.SetName(btnRestoreAll, LocalizationService.Tr("一键恢复", "Restore All"));
        ToolTipService.SetToolTip(btnRestoreAll, "立即恢复全部被深度隐藏的托盘图标，并清空当前勾选");
        SettingsUiKit.ApplyButtonStyle(btnRestoreAll, "DangerOutlineButtonStyle");
        btnRestoreAll.Height = 28;
        btnRestoreAll.Padding = new Thickness(10, 0, 10, 0);
        btnRestoreAll.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnRestoreAll.FontSize = 11.5;
        InteractionMotionHelper.AttachTactilePressFeedback(btnRestoreAll, hoverScale: 1.0f, pressScale: 0.96f);

        Grid.SetColumn(txtCount, 0);
        Grid.SetColumn(btnRestoreAll, 1);
        rightHeader.Children.Add(txtCount);
        rightHeader.Children.Add(btnRestoreAll);
        Grid.SetRow(rightHeader, 0);
        rightBody.Children.Add(rightHeader);

        var rightListPanel = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(0, 2, 4, 8)
        };
        var rightScroll = new ScrollViewer
        {
            MaxHeight = Math.Max(110, bodyMaxH - 112),
            Padding = new Thickness(0, 0, 12, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = rightListPanel
        };
        var emptyStateText = new TextBlock
        {
            Text = LocalizationService.Tr(
                "尚未选择任何软件\n在左侧勾选即可加入隐身空间",
                "No apps selected yet\nCheck items on the left to hide them"),
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            Foreground = s_inkMuted,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8),
            Visibility = Visibility.Collapsed
        };
        var rightContentHost = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
        rightContentHost.Children.Add(rightScroll);
        rightContentHost.Children.Add(emptyStateText);
        Grid.SetRow(rightContentHost, 1);
        rightBody.Children.Add(rightContentHost);

        var rightHintTb = new TextBlock
        {
            Text = "点击右侧卡片可立即恢复该托盘图标",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Foreground = s_inkMuted
        };
        Grid.SetRow(rightHintTb, 2);
        rightBody.Children.Add(rightHintTb);

        var rightCard = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = rightBody
        };
        Grid.SetColumn(rightCard, 1);
        tabManage.Children.Add(rightCard);

        var iconLookup = new Dictionary<string, TrayIconInfo>(StringComparer.OrdinalIgnoreCase);
        var titleLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rowCheckBoxes = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        bool isDark = ThemeManager.ResolveIsDark(config.Personalization);
        bool isHighContrast = ThemeManager.IsHighContrast();

        Border CreateTrayIconWell(TrayIconInfo? iconInfo, string fallbackLetter, int boxSize, int iconSize, double cornerRadius = 6)
        {
            var well = new Border
            {
                Width = boxSize,
                Height = boxSize,
                CornerRadius = new CornerRadius(cornerRadius),
                Background = isHighContrast
                    ? ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245))
                    : (isDark
                        ? new SolidColorBrush(Color.FromArgb(26, 255, 255, 255))
                        : new SolidColorBrush(Color.FromArgb(255, 229, 235, 243))),
                BorderBrush = isHighContrast
                    ? ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226))
                    : (isDark
                        ? new SolidColorBrush(Color.FromArgb(22, 255, 255, 255))
                        : new SolidColorBrush(Color.FromArgb(46, 15, 23, 42))),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            if (iconInfo?.IconBgra != null)
            {
                var img = new Image
                {
                    Width = iconSize,
                    Height = iconSize,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                _ = AssignIconAsync(img, iconInfo);
                well.Child = img;
            }
            else
            {
                well.Child = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(fallbackLetter) ? "?" : fallbackLetter,
                    FontFamily = SettingsUiKit.FontMedium,
                    FontSize = Math.Max(10, iconSize - 6),
                    FontWeight = FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = s_inkPrimary,
                    IsHitTestVisible = false
                };
            }
            return well;
        }

        void UpdateCount()
        {
            bool currentlyEnabled = settings.Enabled;
            txtCount.Text = currentlyEnabled
                ? LocalizationService.Tr($"已隐藏 ({selected.Count})", $"Hidden ({selected.Count})")
                : LocalizationService.Tr($"待隐藏名单 ({selected.Count})", $"To Hide ({selected.Count})");
            rightHintTb.Text = currentlyEnabled
                ? LocalizationService.Tr("点击卡片可立即恢复该托盘图标", "Click any card above to restore its tray icon")
                : LocalizationService.Tr("当前未启用 · 保存后自动开启隐藏，点击可移出", "Currently off · Saves & enables hiding; click to remove");
            btnRestoreAll.IsEnabled = selected.Count > 0 || SystemTrayManager.HiddenProcessCount > 0;
        }

        void RebuildHiddenCards()
        {
            rightListPanel.Children.Clear();
            if (selected.Count == 0)
            {
                rightScroll.Visibility = Visibility.Collapsed;
                emptyStateText.Visibility = Visibility.Visible;
                return;
            }

            emptyStateText.Visibility = Visibility.Collapsed;
            rightScroll.Visibility = Visibility.Visible;

            var ordered = selected.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var cardBg = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
            var cardHoverBg = ThemeManager.GetBrush("TileHoverBgBrush", Color.FromArgb(255, 238, 243, 248));
            var cardBorder = isHighContrast
                ? ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            var cardHoverBorder = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
            var accentBrush = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
            var amberBrush = new SolidColorBrush(Color.FromArgb(255, 217, 119, 6));
            var restoreGlyphBrush = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));

            foreach (string proc in ordered)
            {
                string display = titleLookup.TryGetValue(proc, out var t) && !string.IsNullOrWhiteSpace(t) ? t : proc;
                iconLookup.TryGetValue(proc, out var iconInfo);

                bool applying = settings.Enabled;
                bool antiFlicker = applying && SystemTrayManager.IsProcessAntiFlickerSuppressed(proc);
                string normalHint;
                SolidColorBrush normalHintBrush;
                string hoverHint;
                string chipTooltip;

                if (!applying)
                {
                    normalHint = LocalizationService.Tr("保存后自动隐藏", "Hides on save");
                    normalHintBrush = s_inkMuted;
                    hoverHint = LocalizationService.Tr("点击移出名单", "Click to remove");
                    chipTooltip = LocalizationService.Tr(
                        "当前深度隐藏处于关闭状态，图标仍在系统托盘显示\n点击「保存并应用」后将自动开启隐藏，或点击移出名单",
                        "Deep-hide is currently off; icon stays in taskbar.\nClick Save & Apply to enable, or click to remove.");
                }
                else if (antiFlicker)
                {
                    normalHint = LocalizationService.Tr("防闪烁已跳过", "Anti-flicker skip");
                    normalHintBrush = amberBrush;
                    hoverHint = LocalizationService.Tr("点击重试隐藏", "Click to retry");
                    chipTooltip = LocalizationService.Tr(
                        $"{SystemTrayManager.GetAntiFlickerReason(proc)}\n左键点击：重置防闪烁保护并立即重试隐藏\n在左侧列表取消勾选可移出名单",
                        $"{SystemTrayManager.GetAntiFlickerReason(proc)}\nLeft-click to reset anti-flicker and retry hiding.\nUncheck on the left to remove.");
                }
                else if (iconInfo?.IsHidden == true)
                {
                    normalHint = LocalizationService.Tr("已深度隐藏", "Hidden");
                    normalHintBrush = s_inkMuted;
                    hoverHint = LocalizationService.Tr("点击恢复显示", "Click to restore");
                    chipTooltip = LocalizationService.Tr(
                        $"点击立即恢复「{display}」的托盘图标",
                        $"Click to restore '{display}' tray icon");
                }
                else if (iconInfo != null)
                {
                    normalHint = LocalizationService.Tr("保存后隐藏", "Hides on save");
                    normalHintBrush = s_inkMuted;
                    hoverHint = LocalizationService.Tr("点击移出名单", "Click to remove");
                    chipTooltip = LocalizationService.Tr(
                        $"点击「保存并应用」后隐藏「{display}」的托盘图标\n点击可移出名单",
                        $"Save & Apply to hide '{display}' tray icon.\nClick to remove from list.");
                }
                else
                {
                    normalHint = LocalizationService.Tr("未运行 · 待隐藏", "Offline · Pending");
                    normalHintBrush = s_inkMuted;
                    hoverHint = LocalizationService.Tr("点击移出名单", "Click to remove");
                    chipTooltip = LocalizationService.Tr(
                        $"「{display}」当前未在托盘中，启动后将自动隐藏\n点击可移出名单",
                        $"'{display}' is not running; it will hide on launch.\nClick to remove from list.");
                }

                var iconWell = CreateTrayIconWell(iconInfo, proc[..1].ToUpperInvariant(), boxSize: 28, iconSize: 18, cornerRadius: 7);

                var chipTexts = new StackPanel
                {
                    Spacing = 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                chipTexts.Children.Add(new TextBlock
                {
                    Text = display,
                    FontFamily = SettingsUiKit.FontMedium,
                    Language = "zh-CN",
                    FontSize = 12.5,
                    FontWeight = FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = s_inkPrimary,
                    IsHitTestVisible = false
                });
                var txtHint = new TextBlock
                {
                    Text = normalHint,
                    FontFamily = SettingsUiKit.EditorialFont,
                    Language = "zh-CN",
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = normalHintBrush,
                    IsHitTestVisible = false
                };
                chipTexts.Children.Add(txtHint);

                var restoreIndicator = new Border
                {
                    Width = 22,
                    Height = 22,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Opacity = 0.55,
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) },
                    IsHitTestVisible = false,
                    Child = new Microsoft.UI.Xaml.Shapes.Path
                    {
                        Width = 11,
                        Height = 11,
                        Stretch = Stretch.Uniform,
                        Fill = restoreGlyphBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false,
                        Data = Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                            typeof(Geometry),
                            "M8,2.5 C11.04,2.5 13.5,4.96 13.5,8 C13.5,11.04 11.04,13.5 8,13.5 C5.73,13.5 3.78,12.12 2.95,10.15 L4.55,9.48 C5.13,10.85 6.46,11.8 8,11.8 C10.1,11.8 11.8,10.1 11.8,8 C11.8,5.9 10.1,4.2 8,4.2 C6.64,4.2 5.45,4.91 4.78,5.98 L6.6,7.1 L2.5,7.9 L2.7,3.7 L4.1,4.6 C5.08,3.32 6.46,2.5 8,2.5 Z") as Geometry
                    }
                };

                var cardGrid = new Grid
                {
                    ColumnSpacing = 9,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(iconWell, 0);
                Grid.SetColumn(chipTexts, 1);
                Grid.SetColumn(restoreIndicator, 2);
                cardGrid.Children.Add(iconWell);
                cardGrid.Children.Add(chipTexts);
                cardGrid.Children.Add(restoreIndicator);

                void TriggerChipAction()
                {
                    if (applying && SystemTrayManager.IsProcessAntiFlickerSuppressed(proc))
                    {
                        SystemTrayManager.ResetAntiFlickerForProcess(proc);
                        _ = RebuildListAsync();
                        return;
                    }

                    // 严格遵守模态对话框“取消不落盘”契约：仅从当前草稿集合移出，点击「保存并应用」时再统一持久化
                    selected.Remove(proc);
                    if (rowCheckBoxes.TryGetValue(proc, out var cb))
                        cb.IsChecked = false;
                    UpdateCount();
                    RebuildHiddenCards();
                }

                var cardBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Height = 46,
                    CornerRadius = new CornerRadius(10),
                    Background = cardBg,
                    BorderBrush = cardBorder,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 0, 8, 0),
                    UseSystemFocusVisuals = true,
                    Content = cardGrid
                };
                cardBtn.Resources["ButtonBackground"] = cardBg;
                cardBtn.Resources["ButtonBackgroundPointerOver"] = cardHoverBg;
                cardBtn.Resources["ButtonBackgroundPressed"] = cardHoverBg;
                cardBtn.Resources["ButtonBorderBrush"] = cardBorder;
                cardBtn.Resources["ButtonBorderBrushPointerOver"] = cardHoverBorder;
                cardBtn.Resources["ButtonBorderBrushPressed"] = cardHoverBorder;

                AutomationProperties.SetName(
                    cardBtn,
                    antiFlicker
                        ? LocalizationService.Tr($"重试隐藏 {display}", $"Retry hiding {display}")
                        : LocalizationService.Tr($"还原 {display}", $"Restore {display}"));
                ToolTipService.SetToolTip(cardBtn, chipTooltip);
                ToolTipService.SetPlacement(cardBtn, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
                InteractionMotionHelper.AttachTactilePressFeedback(cardBtn, hoverScale: 1.0f, pressScale: 0.98f);

                void SetCardActiveVisual(bool active)
                {
                    restoreIndicator.Opacity = active ? 1.0 : 0.55;
                    txtHint.Text = active ? hoverHint : normalHint;
                    txtHint.Foreground = active ? (antiFlicker ? amberBrush : accentBrush) : normalHintBrush;
                }

                cardBtn.PointerEntered += (_, _) => SetCardActiveVisual(true);
                cardBtn.PointerExited += (_, _) => SetCardActiveVisual(cardBtn.FocusState != FocusState.Unfocused);
                cardBtn.PointerCanceled += (_, _) => SetCardActiveVisual(cardBtn.FocusState != FocusState.Unfocused);
                cardBtn.GotFocus += (_, _) => SetCardActiveVisual(true);
                cardBtn.LostFocus += (_, _) => SetCardActiveVisual(false);
                cardBtn.Click += (_, _) => TriggerChipAction();

                rightListPanel.Children.Add(cardBtn);
            }
        }

        int rebuildVersion = 0;
        bool dialogClosed = false;
        string lastRenderSignature = string.Empty;

        void RenderIconsSnapshot(List<TrayIconInfo> icons, bool forceRender)
        {
            var groups = icons
                .GroupBy(i => i.ProcessName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Any(i => i.InOverflow) ? 1 : 0)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string signature = string.Join(";", groups.Select(g =>
            {
                var first = g.First();
                bool af = SystemTrayManager.IsProcessAntiFlickerSuppressed(g.Key);
                bool hasPx = g.Any(i => i.IconBgra != null);
                return $"{g.Key}|{first.DisplayText}|{g.Any(i => !i.InOverflow)}|{g.Any(i => i.IsHidden)}|{af}|{g.Count()}|{hasPx}";
            })) + $"|sel={string.Join(",", selected.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))}";

            if (!forceRender && signature == lastRenderSignature)
                return;
            lastRenderSignature = signature;

            listPanel.Children.Clear();
            rowCheckBoxes.Clear();
            iconLookup.Clear();
            titleLookup.Clear();

            var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                shown.Add(g.Key);
                var first = g.First();
                var withPixels = g.FirstOrDefault(i => i.IconBgra != null) ?? first;
                iconLookup[g.Key] = withPixels;
                titleLookup[g.Key] = first.DisplayText;

                bool antiFlicker = SystemTrayManager.IsProcessAntiFlickerSuppressed(g.Key);
                string place = antiFlicker
                    ? LocalizationService.Tr("防闪烁已跳过（点上方胶囊或右侧按钮可重试）", "Anti-flicker skipped (click card or Retry)")
                    : (g.Any(i => i.IsHidden)
                        ? LocalizationService.Tr("已深度隐藏", "Hidden")
                        : (g.Any(i => !i.InOverflow)
                            ? LocalizationService.Tr("任务栏外显区", "Taskbar visible")
                            : LocalizationService.Tr("折叠隐藏区", "Overflow area")));
                string extra = g.Count() > 1
                    ? LocalizationService.Tr($" · {g.Count()} 个图标", $" · {g.Count()} icons")
                    : string.Empty;
                var rowCb = CreateRow(g.Key, first.DisplayText, $"{g.Key}.exe · {place}{extra}", withPixels);
                rowCheckBoxes[g.Key] = rowCb;
                if (antiFlicker)
                {
                    ToolTipService.SetToolTip(rowCb, SystemTrayManager.GetAntiFlickerReason(g.Key));
                    var retryGrid = new Grid { ColumnSpacing = 8 };
                    retryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    retryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(rowCb, 0);
                    retryGrid.Children.Add(rowCb);

                    string procKey = g.Key;
                    var btnRetryHide = new Button
                    {
                        Content = LocalizationService.Tr("重试隐藏", "Retry Hide"),
                        Height = 26,
                        Padding = new Thickness(10, 0, 10, 0),
                        CornerRadius = new CornerRadius(6),
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    SettingsUiKit.ApplyButtonStyle(btnRetryHide, "RowActionButtonStyle");
                    ToolTipService.SetToolTip(btnRetryHide, LocalizationService.Tr("解除本次防闪烁跳过状态，重新尝试隐藏该托盘图标", "Reset anti-flicker skip and retry hiding this tray icon"));
                    btnRetryHide.Click += (_, _) =>
                    {
                        SystemTrayManager.ResetAntiFlickerForProcess(procKey);
                        _ = RebuildListAsync(forceRender: true);
                    };
                    Grid.SetColumn(btnRetryHide, 1);
                    retryGrid.Children.Add(btnRetryHide);
                    listPanel.Children.Add(retryGrid);
                }
                else
                {
                    listPanel.Children.Add(rowCb);
                }
            }

            foreach (string name in selected.Where(n => !shown.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                titleLookup[name] = name;
                var rowCb = CreateRow(name, name, LocalizationService.Tr($"{name}.exe · 当前未在托盘中", $"{name}.exe · Not in tray right now"), null);
                rowCheckBoxes[name] = rowCb;
                listPanel.Children.Add(rowCb);
            }

            if (listPanel.Children.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Tr(
                        "未读取到第三方托盘图标（Win11 折叠区图标可先展开一次右下角「^」后点击刷新）",
                        "No third-party tray icons detected (on Win11, open the '^' overflow menu once and click Refresh)"),
                    FontFamily = SettingsUiKit.EditorialFont,
                    Language = "zh-CN",
                    FontSize = SettingsUiKit.SubtextFontSize,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4),
                    Foreground = s_inkMuted
                });
            }
            UpdateCount();
            RebuildHiddenCards();
            if (LocalizationService.IsEnglish)
                LocalizationService.ApplyToVisualTree(listPanel);
        }

        async Task RebuildListAsync(bool forceRender = true)
        {
            int myVersion = ++rebuildVersion;
            var icons = await Task.Run(() => SystemTrayManager.EnumerateIcons(withIcons: true));
            if (dialogClosed || myVersion != rebuildVersion)
                return;

            RenderIconsSnapshot(icons, forceRender);
        }

        CheckBox CreateRow(string procName, string title, string meta, TrayIconInfo? iconSource)
        {
            var iconWell = CreateTrayIconWell(iconSource, procName[..1].ToUpperInvariant(), boxSize: 26, iconSize: 18);

            var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = SettingsUiKit.ItemTitleFontSize,
                FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = s_inkPrimary
            });
            texts.Children.Add(new TextBlock
            {
                Text = meta,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = s_inkMuted
            });

            var content = new Grid { ColumnSpacing = 10 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(iconWell, 0);
            Grid.SetColumn(texts, 1);
            content.Children.Add(iconWell);
            content.Children.Add(texts);

            var cb = new CheckBox
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0,
                Tag = procName,
                IsChecked = selected.Contains(procName)
            };
            AutomationProperties.SetName(cb, $"{title} ({meta})");
            cb.Checked += (_, _) =>
            {
                if (selected.Add(procName))
                {
                    UpdateCount();
                    RebuildHiddenCards();
                }
            };
            cb.Unchecked += (_, _) =>
            {
                if (selected.Remove(procName))
                {
                    UpdateCount();
                    RebuildHiddenCards();
                }
            };
            return cb;
        }

        btnRefresh.Click += (_, _) => _ = RebuildListAsync(forceRender: true);
        btnRestoreAll.Click += (_, _) =>
        {
            // 仅清空当前对话框草稿选择（不直接清空 settings 落盘，以便用户误点后仍可通过「取消」安全放弃）
            selected.Clear();
            foreach (var cb in rowCheckBoxes.Values)
                cb.IsChecked = false;
            UpdateCount();
            RebuildHiddenCards();
        };
        if (SystemTrayManager.TryGetCachedIconsSnapshot(out var cachedIcons, out _))
        {
            RenderIconsSnapshot(cachedIcons, forceRender: true);
            _ = RebuildListAsync(forceRender: false);
        }
        else
        {
            UpdateCount();
            RebuildHiddenCards();
            _ = RebuildListAsync(forceRender: true);
        }

        // ═══════════════ Tab 2：隐私验证保护（单栏零滚动）═══════════════
        var tabProtect = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };

        var protectConfigBody = new StackPanel { Spacing = 12 };
        var (protectRow, tglProtect, _) = SettingsUiKit.CreateToggleRow(
            "启用无痕恢复保护",
            "管理本列表或恢复被深度隐藏的托盘图标前需先验证身份",
            settings.IsProtected);
        protectConfigBody.Children.Add(protectRow);

        var modeSection = new StackPanel { Spacing = 6 };
        modeSection.Children.Add(SettingsUiKit.CreateFieldLabel("验证方式"));
        var segMode = new SegmentedControlHost(
            [
                new SegmentedOption("简单密码 / PIN"),
                new SegmentedOption("九宫格手势")
            ],
            initialIndex: settings.ProtectMode == TrayProtectMode.Gesture ? 1 : 0,
            compact: true);
        modeSection.Children.Add(segMode.Root);
        protectConfigBody.Children.Add(modeSection);

        tabProtect.Children.Add(SettingsUiKit.CreateCard("无痕恢复保护", protectConfigBody));

        // 密码双列卡片
        var pwdGrid = new Grid { ColumnSpacing = 12 };
        pwdGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pwdGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pwd1Wrap = new StackPanel { Spacing = 5 };
        pwd1Wrap.Children.Add(SettingsUiKit.CreateFieldLabel(
            settings.IsProtected && settings.ProtectMode == TrayProtectMode.Password
                ? "新密码（留空保持原密码）"
                : "设置密码（至少 4 位）"));
        var pwd1 = new PasswordBox
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "输入密码"
        };
        pwd1Wrap.Children.Add(pwd1);
        Grid.SetColumn(pwd1Wrap, 0);
        pwdGrid.Children.Add(pwd1Wrap);

        var pwd2Wrap = new StackPanel { Spacing = 5 };
        pwd2Wrap.Children.Add(SettingsUiKit.CreateFieldLabel("确认密码"));
        var pwd2 = new PasswordBox
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "再次输入密码"
        };
        pwd2Wrap.Children.Add(pwd2);
        Grid.SetColumn(pwd2Wrap, 1);
        pwdGrid.Children.Add(pwd2Wrap);

        var pwdCard = SettingsUiKit.CreateCard("密码凭据", pwdGrid);

        // 九宫格手势横向卡片（左板 + 右指引与重置）
        var gestureGrid = new Grid { ColumnSpacing = 20 };
        gestureGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gestureGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pad = new GesturePad();
        Grid.SetColumn(pad, 0);
        gestureGrid.Children.Add(pad);

        var gestureInfo = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        gestureInfo.Children.Add(SettingsUiKit.CreateFieldLabel("九宫格手势图案"));
        var txtGesture = new TextBlock
        {
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        };
        gestureInfo.Children.Add(txtGesture);
        gestureInfo.Children.Add(new TextBlock
        {
            Text = "按住鼠标滑动或依次点击圆点连接至少 4 个节点",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        var btnResetPad = new Button
        {
            Content = "重新录入",
            HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(btnResetPad, LocalizationService.Tr("重新录入", "Redraw"));
        SettingsUiKit.ApplyButtonStyle(btnResetPad, "RowActionButtonStyle");
        btnResetPad.Height = 32;
        btnResetPad.Padding = new Thickness(12, 0, 12, 0);
        btnResetPad.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnResetPad.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnResetPad, hoverScale: 1.0f, pressScale: 0.96f);
        btnResetPad.Click += (_, _) => pad.Reset();
        gestureInfo.Children.Add(btnResetPad);
        Grid.SetColumn(gestureInfo, 1);
        gestureGrid.Children.Add(gestureInfo);

        var gestureCard = SettingsUiKit.CreateCard("手势图案", gestureGrid);

        tabProtect.Children.Add(pwdCard);
        tabProtect.Children.Add(gestureCard);

        void UpdateGestureText()
        {
            txtGesture.Text = pad.Count == 0
                ? (settings.IsProtected && settings.ProtectMode == TrayProtectMode.Gesture
                    ? LocalizationService.Tr("当前状态：未重录（保存时保持原手势）", "Status: Unchanged (keeps existing pattern)")
                    : LocalizationService.Tr("当前状态：尚未录入", "Status: Not set"))
                : LocalizationService.Tr($"当前状态：已录入 {pad.Count} 个点", $"Status: {pad.Count} dots recorded");
        }
        pad.Changed += UpdateGestureText;
        UpdateGestureText();

        void UpdateProtectUi()
        {
            bool on = tglProtect.IsOn;
            modeSection.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            pwdCard.Visibility = on && segMode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            gestureCard.Visibility = on && segMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        tglProtect.Toggled += (_, _) => UpdateProtectUi();
        segMode.SelectionChanged += _ => UpdateProtectUi();
        UpdateProtectUi();

        var tabProtectScroll = new ScrollViewer
        {
            MaxHeight = bodyMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Visibility = Visibility.Collapsed,
            Content = tabProtect
        };
        tabProtect.Visibility = Visibility.Visible;

        var tabManageScroll = new ScrollViewer
        {
            MaxHeight = bodyMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = tabManage
        };

        var bodyHost = new Grid();
        bodyHost.Children.Add(tabManageScroll);
        bodyHost.Children.Add(tabProtectScroll);
        root.Children.Add(bodyHost);

        tabBar.SelectionChanged += idx =>
        {
            tabManageScroll.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            tabProtectScroll.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            InteractionMotionHelper.AnimateSectionReveal(idx == 0 ? tabManageScroll : tabProtectScroll);
        };

        var err = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_danger
        };
        root.Children.Add(err);

        TrayProtectMode newMode = TrayProtectMode.None;
        string? newSecret = null;

        dlg.PrimaryButtonClick += (_, args) =>
        {
            newMode = TrayProtectMode.None;
            newSecret = null;

            void Fail(string msg)
            {
                tabBar.SetSelectedIndex(1, silent: true);
                tabManageScroll.Visibility = Visibility.Collapsed;
                tabProtectScroll.Visibility = Visibility.Visible;
                err.Text = msg;
                err.Visibility = Visibility.Visible;
                args.Cancel = true;
            }

            if (!tglProtect.IsOn)
                return;

            if (segMode.SelectedIndex == 0)
            {
                newMode = TrayProtectMode.Password;
                bool keepExisting = settings.IsProtected && settings.ProtectMode == TrayProtectMode.Password;
                if (pwd1.Password.Length == 0 && pwd2.Password.Length == 0 && keepExisting)
                    return;
                if (pwd1.Password.Length < 4)
                {
                    Fail(LocalizationService.Tr("密码至少需要 4 位字符。", "Password must be at least 4 characters."));
                    return;
                }
                if (pwd1.Password != pwd2.Password)
                {
                    Fail(LocalizationService.Tr("两次输入的密码不一致。", "Passwords do not match."));
                    return;
                }
                newSecret = pwd1.Password;
            }
            else
            {
                newMode = TrayProtectMode.Gesture;
                bool keepExisting = settings.IsProtected && settings.ProtectMode == TrayProtectMode.Gesture;
                if (pad.Count == 0 && keepExisting)
                    return;
                if (pad.Count < MinGestureNodes)
                {
                    Fail(LocalizationService.Tr($"九宫格手势至少需要连接 {MinGestureNodes} 个点。", $"Pattern must connect at least {MinGestureNodes} dots."));
                    return;
                }
                newSecret = pad.Secret;
            }
        };

        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        void OnHiddenStateChangedInDialog()
        {
            if (!dialogClosed)
                dq?.TryEnqueue(() => { if (!dialogClosed) _ = RebuildListAsync(); });
        }

        SystemTrayManager.HiddenStateChanged += OnHiddenStateChangedInDialog;
        dlg.Closed += (_, _) =>
        {
            dialogClosed = true;
            SystemTrayManager.HiddenStateChanged -= OnHiddenStateChangedInDialog;
        };

        dlg.Content = root;
        LocalizationService.ApplyToDialog(dlg);

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        settings.ProcessNames = selected.ToList();
        settings.EnableResidentMonitor = tglResidentMonitor.IsOn;
        foreach (string proc in selected)
        {
            if (iconLookup.TryGetValue(proc, out var info))
            {
                string exe = !string.IsNullOrWhiteSpace(info.ExePath)
                    ? info.ExePath
                    : (NativeMethods.GetProcessFullPath(info.Pid) ?? "");
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    settings.KnownExePaths[proc] = exe;
                }
            }
        }
        if (newMode == TrayProtectMode.None)
        {
            settings.ProtectMode = TrayProtectMode.None;
            settings.Salt = string.Empty;
            settings.SecretHash = string.Empty;
        }
        else
        {
            if (newSecret != null)
            {
                settings.SetSecret(newSecret);
            }
            settings.ProtectMode = newMode;
        }

        if (selected.Count > 0)
        {
            settings.Enabled = true;
        }
        settings.Normalize();
        return true;
    }

    private static async Task AssignIconAsync(Image img, TrayIconInfo icon)
    {
        try
        {
            if (icon.IconBgra == null || icon.IconWidth <= 0 || icon.IconHeight <= 0) return;

            var buffer = CryptographicBuffer.CreateFromByteArray(icon.IconBgra);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                icon.IconWidth,
                icon.IconHeight,
                BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            img.Source = source;
        }
        catch
        {
            // 图标渲染失败时仅显示文字
        }
    }
}
