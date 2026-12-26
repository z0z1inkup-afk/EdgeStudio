using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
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
                Tag = i
            };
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
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 245, 240, 242)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 226, 208, 212)),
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
        double bodyMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 184, minHeight: 260, maxHeight: 450);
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

        // ═══════════════ Tab 1：托盘图标管理（左列表 + 右 276px 泊松空间，左右等高对齐）═══════════════
        var tabManage = new Grid { ColumnSpacing = 16, MaxHeight = bodyMaxH };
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

        var listPanel = new StackPanel { Spacing = 4 };
        var listScroll = new ScrollViewer
        {
            MaxHeight = Math.Max(150, bodyMaxH - 180),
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
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = listBody
        };
        Grid.SetRow(listCard, 1);
        leftCol.Children.Add(listCard);

        Grid.SetColumn(leftCol, 0);
        tabManage.Children.Add(leftCol);

        // 右栏（276px 泊松圆盘已隐藏空间，底缘与左栏严格对齐）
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

        var poissonChipCanvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 250
        };
        var poissonScroll = new ScrollViewer
        {
            MaxHeight = Math.Max(190, bodyMaxH - 92),
            Padding = new Thickness(0, 0, 12, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = poissonChipCanvas
        };
        var stageBox = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = poissonScroll
        };
        SettingsUiKit.RefreshWallpaperBrush(stageBox, ThemeManager.ResolveIsDark(config.Personalization));
        Grid.SetRow(stageBox, 1);
        rightBody.Children.Add(stageBox);

        var rightHintTb = new TextBlock
        {
            Text = "点击任意悬浮胶囊可立即恢复该图标",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = s_inkMuted
        };
        Grid.SetRow(rightHintTb, 2);
        rightBody.Children.Add(rightHintTb);

        var rightCard = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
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

        void UpdateCount()
        {
            bool currentlyEnabled = settings.Enabled;
            txtCount.Text = currentlyEnabled ? $"已隐藏 ({selected.Count})" : $"待隐藏名单 ({selected.Count})";
            rightHintTb.Text = currentlyEnabled
                ? "点击任意悬浮胶囊可立即恢复该图标"
                : "当前未启用 · 保存后自动开启隐藏，点击胶囊可移出";
            btnRestoreAll.IsEnabled = selected.Count > 0 || SystemTrayManager.HiddenProcessCount > 0;
        }

        void RebuildPoissonChips()
        {
            poissonChipCanvas.Children.Clear();
            if (selected.Count == 0)
            {
                poissonChipCanvas.Height = 250;
                var emptyText = new TextBlock
                {
                    Text = "尚未选择任何软件\n在左侧勾选即可加入隐身空间",
                    FontFamily = SettingsUiKit.EditorialFont,
                    Language = "zh-CN",
                    FontSize = SettingsUiKit.SubtextFontSize,
                    Foreground = s_inkMuted,
                    Width = 224,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center
                };
                Canvas.SetLeft(emptyText, 6);
                Canvas.SetTop(emptyText, 102);
                poissonChipCanvas.Children.Add(emptyText);
                return;
            }

            var ordered = selected.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var chipSizes = new List<(float Width, float Height)>(ordered.Count);
            foreach (string proc in ordered)
            {
                string label = titleLookup.TryGetValue(proc, out var t) && !string.IsNullOrWhiteSpace(t) ? t : proc;
                string clipped = label.Length > 9 ? label[..9] + "…" : label;
                float estW = Math.Clamp(78f + clipped.Length * 11f, 112f, 212f);
                chipSizes.Add((estW, 42f));
            }

            const float canvasW = 224f;
            var (placements, totalH) = BridsonPoissonDiskSampler.GenerateChipLayout(
                canvasW,
                chipSizes,
                minGap: 10f,
                padding: 8f,
                seed: 7331);
            poissonChipCanvas.Height = Math.Max(250f, totalH);

            var accent = ThemeManager.ResolveAccentRgb(config.Personalization);
            for (int i = 0; i < ordered.Count; i++)
            {
                string proc = ordered[i];
                string display = titleLookup.TryGetValue(proc, out var t) && !string.IsNullOrWhiteSpace(t) ? t : proc;
                iconLookup.TryGetValue(proc, out var iconInfo);
                var (cr, cg, cb) = ExtractDominantColorFromBgra(iconInfo?.IconBgra, accent);
                var glowBrush = new SolidColorBrush(Color.FromArgb(150, cr, cg, cb));

                var chipContent = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    VerticalAlignment = VerticalAlignment.Center
                };

                if (iconInfo?.IconBgra != null)
                {
                    var img = new Image { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                    _ = AssignIconAsync(img, iconInfo);
                    chipContent.Children.Add(img);
                }
                else
                {
                    var badge = new Border
                    {
                        Width = 16,
                        Height = 16,
                        CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(Color.FromArgb(46, cr, cg, cb)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = proc[..1].ToUpperInvariant(),
                            FontFamily = SettingsUiKit.FontMedium,
                            Language = "zh-CN",
                            FontSize = 10,
                            FontWeight = FontWeights.Normal,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, cr, cg, cb))
                        }
                    };
                    chipContent.Children.Add(badge);
                }

                var chipTexts = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                chipTexts.Children.Add(new TextBlock
                {
                    Text = display,
                    FontFamily = SettingsUiKit.FontMedium,
                    Language = "zh-CN",
                    FontSize = 12,
                    FontWeight = FontWeights.Normal,
                    MaxWidth = chipSizes[i].Width - 44,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = s_inkPrimary
                });
                bool applying = settings.Enabled;
                bool antiFlicker = applying && SystemTrayManager.IsProcessAntiFlickerSuppressed(proc);
                string normalHint;
                SolidColorBrush normalHintBrush;
                string hoverHint;
                string chipTooltip;

                if (!applying)
                {
                    normalHint = "保存后自动隐藏";
                    normalHintBrush = s_inkMuted;
                    hoverHint = "移出名单";
                    chipTooltip = $"当前深度隐藏处于关闭状态，图标仍在系统托盘显示\n点击「保存并应用」后将自动开启隐藏，或点击胶囊移出名单";
                }
                else if (antiFlicker)
                {
                    normalHint = "防闪烁已跳过";
                    normalHintBrush = new SolidColorBrush(Color.FromArgb(255, 217, 119, 6));
                    hoverHint = "点击重试隐藏";
                    chipTooltip = $"{SystemTrayManager.GetAntiFlickerReason(proc)}\n左键点击：重置防闪烁保护并立即重试隐藏\n在下方列表取消勾选可移出名单";
                }
                else if (iconInfo?.IsHidden == true)
                {
                    normalHint = "已深度隐藏";
                    normalHintBrush = s_inkMuted;
                    hoverHint = "点击恢复";
                    chipTooltip = $"点击立即恢复「{display}」的托盘图标";
                }
                else if (iconInfo != null)
                {
                    normalHint = "保存后隐藏";
                    normalHintBrush = s_inkMuted;
                    hoverHint = "移出名单";
                    chipTooltip = $"点击「保存并应用」后隐藏「{display}」的托盘图标\n点击胶囊可移出名单";
                }
                else
                {
                    normalHint = "未运行 · 待隐藏";
                    normalHintBrush = s_inkMuted;
                    hoverHint = "移出名单";
                    chipTooltip = $"「{display}」当前未在托盘中，启动后将自动隐藏\n点击胶囊可移出名单";
                }

                var txtHint = new TextBlock
                {
                    Text = normalHint,
                    FontFamily = SettingsUiKit.EditorialFont,
                    Language = "zh-CN",
                    FontSize = 10,
                    Foreground = normalHintBrush
                };
                chipTexts.Children.Add(txtHint);
                chipContent.Children.Add(chipTexts);

                var chipBtn = new Button
                {
                    Width = chipSizes[i].Width,
                    Height = chipSizes[i].Height,
                    Padding = new Thickness(10, 0, 10, 0),
                    CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
                    Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252)),
                    BorderBrush = glowBrush,
                    BorderThickness = new Thickness(1.5),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = chipContent
                };
                ToolTipService.SetToolTip(chipBtn, chipTooltip);
                InteractionMotionHelper.AttachTactilePressFeedback(chipBtn, hoverScale: 1.0f, pressScale: 0.96f);

                chipBtn.PointerEntered += (_, _) =>
                {
                    txtHint.Text = hoverHint;
                    txtHint.Foreground = new SolidColorBrush(Color.FromArgb(255, cr, cg, cb));
                };
                chipBtn.PointerExited += (_, _) =>
                {
                    txtHint.Text = normalHint;
                    txtHint.Foreground = normalHintBrush;
                };
                chipBtn.Click += (_, _) =>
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
                    RebuildPoissonChips();
                };

                Canvas.SetLeft(chipBtn, placements[i].X);
                Canvas.SetTop(chipBtn, placements[i].Y);
                poissonChipCanvas.Children.Add(chipBtn);
            }
        }

        int rebuildVersion = 0;
        bool dialogClosed = false;

        async Task RebuildListAsync()
        {
            int myVersion = ++rebuildVersion;
            var icons = await Task.Run(() => SystemTrayManager.EnumerateIcons(withIcons: true));
            if (dialogClosed || myVersion != rebuildVersion)
                return;

            listPanel.Children.Clear();
            rowCheckBoxes.Clear();
            iconLookup.Clear();
            titleLookup.Clear();

            var groups = icons
                .GroupBy(i => i.ProcessName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Any(i => i.InOverflow) ? 1 : 0)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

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
                    ? "防闪烁已跳过（点上方胶囊或右侧按钮可重试）"
                    : (g.Any(i => i.IsHidden)
                        ? "已深度隐藏"
                        : (g.Any(i => !i.InOverflow) ? "任务栏外显区" : "折叠隐藏区"));
                string extra = g.Count() > 1 ? $" · {g.Count()} 个图标" : string.Empty;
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
                        Content = "重试隐藏",
                        Height = 26,
                        Padding = new Thickness(10, 0, 10, 0),
                        CornerRadius = new CornerRadius(6),
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    SettingsUiKit.ApplyButtonStyle(btnRetryHide, "RowActionButtonStyle");
                    ToolTipService.SetToolTip(btnRetryHide, "解除本次防闪烁跳过状态，重新尝试隐藏该托盘图标");
                    btnRetryHide.Click += (_, _) =>
                    {
                        SystemTrayManager.ResetAntiFlickerForProcess(procKey);
                        _ = RebuildListAsync();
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
                var rowCb = CreateRow(name, name, $"{name}.exe · 当前未在托盘中", null);
                rowCheckBoxes[name] = rowCb;
                listPanel.Children.Add(rowCb);
            }

            if (listPanel.Children.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = "未读取到第三方托盘图标（Win11 折叠区图标可先展开一次右下角「^」后点击刷新）",
                    FontFamily = SettingsUiKit.EditorialFont,
                    Language = "zh-CN",
                    FontSize = SettingsUiKit.SubtextFontSize,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4),
                    Foreground = s_inkMuted
                });
            }
            UpdateCount();
            RebuildPoissonChips();
            if (LocalizationService.IsEnglish)
                LocalizationService.ApplyToVisualTree(listPanel);
        }

        CheckBox CreateRow(string procName, string title, string meta, TrayIconInfo? iconSource)
        {
            var img = new Image { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            if (iconSource?.IconBgra != null)
            {
                _ = AssignIconAsync(img, iconSource);
            }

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
            Grid.SetColumn(img, 0);
            Grid.SetColumn(texts, 1);
            content.Children.Add(img);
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
            cb.Checked += (_, _) =>
            {
                if (selected.Add(procName))
                {
                    UpdateCount();
                    RebuildPoissonChips();
                }
            };
            cb.Unchecked += (_, _) =>
            {
                if (selected.Remove(procName))
                {
                    UpdateCount();
                    RebuildPoissonChips();
                }
            };
            return cb;
        }

        btnRefresh.Click += (_, _) => _ = RebuildListAsync();
        btnRestoreAll.Click += (_, _) =>
        {
            // 仅清空当前对话框草稿选择（不直接清空 settings 落盘，以便用户误点后仍可通过「取消」安全放弃）
            selected.Clear();
            foreach (var cb in rowCheckBoxes.Values)
                cb.IsChecked = false;
            UpdateCount();
            RebuildPoissonChips();
        };
        _ = RebuildListAsync();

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
                ? (settings.IsProtected && settings.ProtectMode == TrayProtectMode.Gesture ? "当前状态：未重录（保存时保持原手势）" : "当前状态：尚未录入")
                : $"当前状态：已录入 {pad.Count} 个点";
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

        var bodyHost = new Grid();
        bodyHost.Children.Add(tabManage);
        bodyHost.Children.Add(tabProtectScroll);
        root.Children.Add(bodyHost);

        tabBar.SelectionChanged += idx =>
        {
            tabManage.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            tabProtectScroll.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            InteractionMotionHelper.AnimateSectionReveal(idx == 0 ? tabManage : tabProtectScroll);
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
                tabManage.Visibility = Visibility.Collapsed;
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
                    Fail("密码至少需要 4 位字符。");
                    return;
                }
                if (pwd1.Password != pwd2.Password)
                {
                    Fail("两次输入的密码不一致。");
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
                    Fail($"九宫格手势至少需要连接 {MinGestureNodes} 个点。");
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

    private static (byte R, byte G, byte B) ExtractDominantColorFromBgra(byte[]? bgra, (byte R, byte G, byte B) fallback)
    {
        if (bgra == null || bgra.Length < 4)
            return fallback;

        long sumR = 0, sumG = 0, sumB = 0, totalW = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a < 100) continue;
            byte b = bgra[i];
            byte g = bgra[i + 1];
            byte r = bgra[i + 2];
            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            int sat = max - min;
            int w = 1 + sat / 12;
            sumR += r * w;
            sumG += g * w;
            sumB += b * w;
            totalW += w;
        }

        if (totalW == 0)
            return fallback;

        return (
            (byte)Math.Clamp(sumR / totalW, 0, 255),
            (byte)Math.Clamp(sumG / totalW, 0, 255),
            (byte)Math.Clamp(sumB / totalW, 0, 255));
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
