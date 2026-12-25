using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SteamEdgeHide.UIEffects;
using Windows.UI;

namespace SteamEdgeHide;

public static class PreferenceDialogs
{
    private static SolidColorBrush s_inkPrimary => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_inkMuted => ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
    private static SolidColorBrush s_hairline => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
    private static SolidColorBrush s_white => ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));

    internal static ContentDialog CreateStyledDialog(XamlRoot xamlRoot, string primaryText = "保存并应用")
    {
        var res = Application.Current.Resources;
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            FontFamily = SettingsUiKit.EditorialFont,
            Background = res["ModalGlassBrush"] as Brush ?? s_white,
            BorderBrush = res["HairlineBorderBrush"] as Brush ?? s_hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(SettingsUiKit.DialogCornerRadius),
            PrimaryButtonText = primaryText,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Language = "zh-CN"
        };

        if (App.Current?.Config?.Personalization != null)
            ThemeManager.ApplyToDialog(dlg, App.Current.Config.Personalization);

        if (res["PrimaryInkButtonStyle"] is Style priStyle)
            dlg.PrimaryButtonStyle = priStyle;
        if (res["SecondarySoftButtonStyle"] is Style secStyle)
        {
            dlg.SecondaryButtonStyle = secStyle;
            dlg.CloseButtonStyle = secStyle;
        }

        LocalizationService.ApplyToDialog(dlg);
        return dlg;
    }

    public static async Task<bool> ShowAutoStartModeDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 560, minWidth: 480, maxWidth: 600, maxHeight: 520, xamlRoot: xamlRoot);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 520, 380);
        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "开机自动启动方式",
            "普通权限推荐标准注册表自启；若需开机无感接管管理员权限软件，可启用任务计划最高权限自启"));

        bool currentEnabled = App.Current.IsAutoStartEnabled();
        bool currentElevated = App.Current.IsElevatedTaskAutoStartActive(forceRefresh: true) || config.UseElevatedAutoStart;

        var (enableRow, tglEnable, _) = SettingsUiKit.CreateToggleRow(
            "登录 Windows 后自动静默启动",
            "在后台静默就绪（--silent），不弹出主界面干扰工作",
            currentEnabled);
        root.Children.Add(SettingsUiKit.CreateCard(null, enableRow, new Thickness(14, 10, 14, 10)));

        int selectedMode = currentElevated ? 1 : 0;
        var modeRadio = SettingsUiKit.CreateOptionCardRadioGroup(
            [
                ("标准注册表启动（默认 · 无需管理员授权）", "通过 HKCU\\...\\Run 启动，以普通用户权限运行，轻量无打扰"),
                ("任务计划最高权限启动（推荐接管管理员软件使用）", "通过 Windows 任务计划程序以最高权限静默自启，开机不弹 UAC，可自由贴边/隐身管理员权限窗口")
            ],
            selectedMode,
            idx => selectedMode = idx);

        var modeCard = SettingsUiKit.CreateCard("自启权限模式", modeRadio.Root, new Thickness(14, 10, 14, 10));
        modeCard.Opacity = currentEnabled ? 1.0 : 0.55;
        modeCard.IsHitTestVisible = currentEnabled;
        tglEnable.Toggled += (_, _) =>
        {
            modeCard.Opacity = tglEnable.IsOn ? 1.0 : 0.55;
            modeCard.IsHitTestVisible = tglEnable.IsOn;
        };
        root.Children.Add(modeCard);

        var errText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontFamily = SettingsUiKit.EditorialFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38))
        };
        root.Children.Add(errText);

        bool applied = false;
        dlg.PrimaryButtonClick += (_, args) =>
        {
            bool wantEnable = tglEnable.IsOn;
            bool wantElevated = selectedMode == 1;
            if (!App.Current.ConfigureAutoStartMode(wantEnable, wantElevated, out string? err))
            {
                args.Cancel = true;
                errText.Text = err ?? "配置开机自启失败。";
                errText.Visibility = Visibility.Visible;
                return;
            }
            applied = true;
        };

        dlg.Content = root;
        await dlg.ShowAsync();
        return applied;
    }

    internal static StackPanel CreateDialogHeader(string title, string subtitle) =>
        SettingsUiKit.CreateDialogHeader(title, subtitle);

    public static async Task<bool> ShowDesktopDoubleClickDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 600, minWidth: 520, maxWidth: 640, maxHeight: 640, xamlRoot: xamlRoot);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 560, 420);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 180, minHeight: 240, maxHeight: 470);
        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "桌面空白处双击设置",
            "双击桌面空白壁纸时触发快捷操作，自动避让桌面图标"));

        var bodyStack = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 2, 4) };

        int initModeIdx = config.DesktopDoubleClick.Mode switch
        {
            DesktopDoubleClickMode.ToggleSelectedRules => 1,
            DesktopDoubleClickMode.DockLastActiveWindow => 2,
            _ => 0
        };

        Border? rulesCard = null;
        var radioGroup = SettingsUiKit.CreateOptionCardRadioGroup(
            [
                ("唤出 / 收起所有隐藏的贴边软件", "一键切换当前已贴边隐藏的全部窗口（推荐）"),
                ("仅控制以下勾选的指定软件", "批量贴边或唤出下方选中的目标软件规则"),
                ("快速贴边当前上一个活动窗口", "立即将桌面切换前刚使用的窗口贴靠至屏幕边缘")
            ],
            initModeIdx,
            idx =>
            {
                if (rulesCard != null)
                {
                    rulesCard.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
                    if (idx == 1)
                        InteractionMotionHelper.AnimateSectionReveal(rulesCard);
                }
            });

        var actionCard = SettingsUiKit.CreateCard("双击触发动作", radioGroup.Root, new Thickness(14, 11, 14, 11));
        bodyStack.Children.Add(actionCard);

        bodyStack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 11, 8),
            Child = new TextBlock
            {
                Text = "透明机制说明：EdgeStudio 默认零全局钩子；仅当开启「桌面双击控制」时按需挂载系统低级鼠标监听（WH_MOUSE_LL），关闭开关即刻彻底卸载。游玩高帧率竞技 FPS 游戏或使用 4K/8K 高回报率鼠标时，若追求极致零输入延迟可按需关闭。",
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = 11.5,
                LineHeight = 17,
                TextWrapping = TextWrapping.Wrap,
                Foreground = s_inkMuted
            }
        });

        var rulesBody = new StackPanel { Spacing = 8 };
        rulesBody.Children.Add(SettingsUiKit.CreateFieldLabel("目标软件", "不勾选时默认控制全部已绑定软件"));

        var checkBoxes = new List<(string RuleId, CheckBox Box)>();
        var selectedSet = config.DesktopDoubleClick.SelectedRuleIds.ToHashSet(StringComparer.Ordinal);

        if (config.Targets.Count == 0)
        {
            rulesBody.Children.Add(new TextBlock
            {
                Text = "当前尚未绑定任何软件规则，请先在主界面添加软件。",
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = SettingsUiKit.SubtextFontSize,
                Foreground = s_inkMuted
            });
        }
        else
        {
            var gridList = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
            gridList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            gridList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int rows = (config.Targets.Count + 1) / 2;
            for (int r = 0; r < rows; r++)
                gridList.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < config.Targets.Count; i++)
            {
                var rule = config.Targets[i];
                var cb = new CheckBox
                {
                    Content = $"{rule.DisplayName} ({rule.ProcessName})",
                    IsChecked = selectedSet.Contains(rule.Id),
                    FontFamily = SettingsUiKit.EditorialFont,
                    Language = "zh-CN",
                    FontSize = SettingsUiKit.SubtextFontSize,
                    MinWidth = 0
                };
                checkBoxes.Add((rule.Id, cb));
                Grid.SetRow(cb, i / 2);
                Grid.SetColumn(cb, i % 2);
                gridList.Children.Add(cb);
            }

            rulesBody.Children.Add(new ScrollViewer
            {
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = gridList
            });
        }

        rulesCard = SettingsUiKit.CreateCard("指定控制范围", rulesBody, new Thickness(14, 10, 14, 10));
        rulesCard.Visibility = initModeIdx == 1 ? Visibility.Visible : Visibility.Collapsed;
        bodyStack.Children.Add(rulesCard);

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Content = bodyStack
        });

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.DesktopDoubleClick.Mode = radioGroup.SelectedIndex switch
        {
            1 => DesktopDoubleClickMode.ToggleSelectedRules,
            2 => DesktopDoubleClickMode.DockLastActiveWindow,
            _ => DesktopDoubleClickMode.ToggleAllDocked
        };
        config.DesktopDoubleClick.SelectedRuleIds = checkBoxes
            .Where(x => x.Box.IsChecked == true)
            .Select(x => x.RuleId)
            .ToList();
        config.DesktopDoubleClick.Normalize();
        return true;
    }

    public static async Task<bool> ShowPinBorderStyleDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 720, minWidth: 640, maxWidth: 780, maxHeight: 640, xamlRoot: xamlRoot);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 680, 480);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 180, minHeight: 240, maxHeight: 480);
        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "置顶窗口高亮描边",
            "自定义置顶窗口鼠标穿透外框的色彩、粗细与圆角"));

        var bodyGrid = new Grid { ColumnSpacing = 20 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });

        // ── 左侧控制区 ──
        var leftStack = new StackPanel { Spacing = 10 };

        var colorBody = new StackPanel { Spacing = 10 };
        colorBody.Children.Add(SettingsUiKit.CreateFieldLabel("预设色卡"));

        var txtHex = new TextBox
        {
            Text = config.PinBorder.ColorHex,
            Width = 118,
            Height = 32,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "#F59E0B",
            HorizontalAlignment = HorizontalAlignment.Left
        };

        // 3×2 等宽网格色卡，彻底杜绝高 DPI 与新字体右侧裁切
        var presetsGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 3; c++)
            presetsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 2; r++)
            presetsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        (string Name, string Hex)[] presets =
        [
            ("琥珀", "#F59E0B"),
            ("钴蓝", "#3B82F6"),
            ("翡翠", "#10B981"),
            ("珊瑚", "#EF4444"),
            ("极紫", "#8B5CF6"),
            ("曜石", "#09090B")
        ];

        var swatchButtons = new List<(string Hex, Button Btn)>();
        for (int i = 0; i < presets.Length; i++)
        {
            var (name, hex) = presets[i];
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var swatchBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 0, 8, 0),
                Height = 28,
                CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
                BorderThickness = new Thickness(1)
            };
            SettingsUiKit.ApplyButtonStyle(swatchBtn, "RowActionButtonStyle");
            swatchBtn.Height = 28;
            swatchBtn.Padding = new Thickness(8, 0, 8, 0);
            swatchBtn.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
            InteractionMotionHelper.AttachTactilePressFeedback(swatchBtn, hoverScale: 1.0f, pressScale: 0.96f);

            var swRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
            swRow.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(255, r, g, b)),
                VerticalAlignment = VerticalAlignment.Center
            });
            swRow.Children.Add(new TextBlock
            {
                Text = name,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = s_inkPrimary
            });
            swatchBtn.Content = swRow;
            swatchBtn.Click += (_, _) => txtHex.Text = hex;
            Grid.SetRow(swatchBtn, i / 3);
            Grid.SetColumn(swatchBtn, i % 3);
            presetsGrid.Children.Add(swatchBtn);
            swatchButtons.Add((hex, swatchBtn));
        }

        colorBody.Children.Add(presetsGrid);

        var hexRow = new Grid { ColumnSpacing = 10 };
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hexLbl = SettingsUiKit.CreateFieldLabel("自定义色值");
        Grid.SetColumn(hexLbl, 0);
        Grid.SetColumn(txtHex, 1);
        hexRow.Children.Add(hexLbl);
        hexRow.Children.Add(txtHex);
        colorBody.Children.Add(hexRow);

        var colorCard = SettingsUiKit.CreateCard("描边色彩", colorBody, new Thickness(14, 10, 14, 10));
        leftStack.Children.Add(colorCard);

        // 卡片 2：几何与通透度（3 个 Slider）
        var geoBody = new StackPanel { Spacing = 6 };
        var (thRow, sldThickness, _, _) = SettingsUiKit.CreateSliderRow(
            "描边粗细", null, 1, 8, 1, config.PinBorder.Thickness, v => $"{Math.Round(v):0}px");
        var (radRow, sldRadius, _, _) = SettingsUiKit.CreateSliderRow(
            "圆角弧度", null, 0, 20, 1, config.PinBorder.CornerRadius, v => $"{Math.Round(v):0}px");
        var (opRow, sldOpacity, _, _) = SettingsUiKit.CreateSliderRow(
            "不透明度", null, 20, 100, 1, config.PinBorder.OpacityPercent, v => $"{Math.Round(v):0}%");

        geoBody.Children.Add(thRow);
        geoBody.Children.Add(radRow);
        geoBody.Children.Add(opRow);
        var geoCard = SettingsUiKit.CreateCard("几何与通透度", geoBody, new Thickness(14, 10, 14, 10));
        leftStack.Children.Add(geoCard);

        Grid.SetColumn(leftStack, 0);
        bodyGrid.Children.Add(leftStack);

        // ── 右侧 248px 实时预览舞台 ──
        var previewMockWindow = new Border
        {
            Background = s_white,
            Height = 136,
            Margin = new Thickness(14, 30, 14, 30),
            Padding = new Thickness(14, 12, 14, 12)
        };
        var previewContent = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        previewContent.Children.Add(new TextBlock
        {
            Text = "置顶窗口模拟边框",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        previewContent.Children.Add(new TextBlock
        {
            Text = "鼠标穿透跟随，不影响窗口内任何操作",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        previewMockWindow.Child = previewContent;

        var pillColor = SettingsUiKit.CreateMetaPill("#F59E0B", out var txtPillColor);
        var pillSpec = SettingsUiKit.CreateMetaPill("3px · 90%", out var txtPillSpec);
        var previewStage = SettingsUiKit.CreateDesktopPreviewStage(
            248,
            previewMockWindow,
            [pillColor, pillSpec],
            "拖动滑块或点选色卡即时查看外框效果",
            out _);
        Grid.SetColumn(previewStage, 1);
        bodyGrid.Children.Add(previewStage);

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Content = bodyGrid
        });

        void RefreshPreview()
        {
            string normHex = PinBorderSettings.NormalizeHexColor(txtHex.Text, config.PinBorder.ColorHex);
            var accentBrush = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
            foreach (var (hex, btn) in swatchButtons)
            {
                bool active = string.Equals(normHex, hex, StringComparison.OrdinalIgnoreCase);
                btn.Background = s_white;
                btn.BorderBrush = active ? accentBrush : s_hairline;
                btn.BorderThickness = new Thickness(active ? 1.5 : 1);
            }
            var (r, g, b) = PinBorderSettings.ParseRgb(normHex);
            int th = Math.Clamp((int)Math.Round(sldThickness.Value), 1, 8);
            int rad = Math.Clamp((int)Math.Round(sldRadius.Value), 0, 20);
            int op = Math.Clamp((int)Math.Round(sldOpacity.Value), 20, 100);
            byte a = (byte)Math.Round(op / 100.0 * 255.0);

            previewMockWindow.CornerRadius = new CornerRadius(rad);
            txtPillColor.Text = normHex;
            previewMockWindow.BorderBrush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            previewMockWindow.BorderThickness = new Thickness(th);
            txtPillSpec.Text = $"{th}px · {op}%";
        }

        txtHex.TextChanged += (_, _) => RefreshPreview();
        sldThickness.ValueChanged += (_, _) => RefreshPreview();
        sldRadius.ValueChanged += (_, _) => RefreshPreview();
        sldOpacity.ValueChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.PinBorder.ColorHex = PinBorderSettings.NormalizeHexColor(txtHex.Text, config.PinBorder.ColorHex);
        config.PinBorder.Thickness = Math.Clamp((int)Math.Round(sldThickness.Value), 1, 8);
        config.PinBorder.CornerRadius = Math.Clamp((int)Math.Round(sldRadius.Value), 0, 20);
        config.PinBorder.OpacityPercent = Math.Clamp((int)Math.Round(sldOpacity.Value), 20, 100);
        config.PinBorder.Normalize();
        return true;
    }

    public static async Task<bool> ShowNotificationHubDialogAsync(
        XamlRoot xamlRoot,
        AppConfig config,
        Action<NotificationHubSettings>? onTestNotification)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        double scrollMaxHeight = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 182, minHeight: 240, maxHeight: 490);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 680, minWidth: 600, maxWidth: 740, maxHeight: 680, xamlRoot: xamlRoot);

        var outerGrid = new Grid
        {
            Width = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 640, 460),
            RowSpacing = 10,
            Language = "zh-CN"
        };
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bodyStack = new StackPanel
        {
            Spacing = 10,
            Padding = new Thickness(0, 2, 4, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Language = "zh-CN"
        };

        var btnHistory = new Button
        {
            Content = "最近记录",
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnHistory, "SubtleGhostButtonStyle");
        btnHistory.Height = 32;
        btnHistory.Padding = new Thickness(10, 0, 10, 0);
        btnHistory.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnHistory.FontSize = 12;
        ToolTipService.SetToolTip(btnHistory, "查看本次运行收到的最近通知记录，支持一键回跳会话");
        InteractionMotionHelper.AttachTactilePressFeedback(btnHistory, hoverScale: 1.0f, pressScale: 0.96f);

        var btnTest = new Button
        {
            Content = "发送测试通知",
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnTest, "SecondarySoftButtonStyle");
        btnTest.Height = 32;
        btnTest.Padding = new Thickness(12, 0, 12, 0);
        btnTest.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnTest.FontSize = 12;
        ToolTipService.SetToolTip(btnTest, "按当前页面调节好的大小、样式和位置立即弹出一条预览卡片");
        InteractionMotionHelper.AttachTactilePressFeedback(btnTest, hoverScale: 1.0f, pressScale: 0.96f);

        var headerRightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        headerRightActions.Children.Add(btnHistory);
        headerRightActions.Children.Add(btnTest);

        bool openHistoryAfterClose = false;
        btnHistory.Click += (_, _) =>
        {
            openHistoryAfterClose = true;
            dlg.Hide();
        };

        var header = SettingsUiKit.CreateDialogHeader(
            "桌面消息通知区",
            "在指定显示器角落实时提醒微信 / QQ / 办公 IM 新消息，点击卡片自动直达会话",
            rightControl: headerRightActions);
        Grid.SetRow(header, 0);
        outerGrid.Children.Add(header);

        var nh = config.NotificationHub;

        // 实时监听健康状态条（解决 UIA 树变化或未开启时无感知的痛点）
        var diagItems = App.Current.GetNotificationDiagnostics().Where(d => d.Enabled).ToList();
        var diagText = new TextBlock
        {
            FontFamily = SettingsUiKit.EditorialFont,
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = diagItems.Any(d => !d.Healthy)
                ? new SolidColorBrush(Color.FromArgb(255, 217, 119, 6))
                : s_inkMuted
        };
        if (!nh.Enabled)
        {
            diagText.Text = LocalizationService.Tr(
                "监听状态：总开关当前已关闭（打开主界面「桌面消息通知区」右侧开关后生效）",
                "Status: Notification Hub master switch is currently OFF");
        }
        else if (diagItems.Count == 0)
        {
            diagText.Text = LocalizationService.Tr(
                "监听状态：尚未勾选任何监听软件来源",
                "Status: No IM sources enabled yet");
        }
        else
        {
            diagText.Text = LocalizationService.Tr("实时监听诊断：", "Live Watcher Health: ") +
                            string.Join("  ·  ", diagItems.Select(d => $"{d.AppLabel}：{d.StatusText}"));
        }
        bodyStack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Child = diagText
        });

        // 卡片 1：监听来源与隐私（2x2 紧凑开关 + 扩展 IM 折叠区 + 可视化单条屏蔽管理）
        var (wxRow, tglWx, _) = SettingsUiKit.CreateToggleRow("监听微信消息", "支持新版 Weixin 4.0 与旧版 WeChat", nh.EnableWeChat);
        var (qqRow, tglQq, _) = SettingsUiKit.CreateToggleRow("监听 QQ 消息", "支持 QQNT 与经典 QQ", nh.EnableQQ);
        var (wxTransRow, tglWxTrans, _) = SettingsUiKit.CreateToggleRow(
            "微信透明驻留（防漏消息）",
            "推荐开启；若个别显卡出现卡顿或点击无响应，可关闭改用常规隐藏",
            nh.UseTransparentUiaHideForWeChat);
        var (privRow, tglPrivacy, _) = SettingsUiKit.CreateToggleRow("隐私保护", "只显示“收到新消息”，隐藏联系人和内容", nh.PrivacyMode);
        var (fsRow, tglFullscreen, _) = SettingsUiKit.CreateToggleRow("全屏免打扰", "玩游戏或看全屏视频时自动静音不弹窗", nh.PauseInFullscreen);
        var (mentionRow, tglAllowMention, _) = SettingsUiKit.CreateToggleRow("群里 @我 仍提醒", "即使群聊设了免打扰，有人 @我 时依然弹出", nh.AllowAtMentionInMutedGroup);

        var draftMutedSenders = nh.MutedSenders?.ToList() ?? [];
        var txtMutedCount = new TextBlock
        {
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        };
        var txtMutedHint = new TextBlock
        {
            Text = "卡片上按 Shift+右键 或中键可快捷屏蔽；展开下方可单独恢复误屏蔽群聊",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        };
        var mutedTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        mutedTextStack.Children.Add(txtMutedCount);
        mutedTextStack.Children.Add(txtMutedHint);

        var mutedListHost = new StackPanel
        {
            Spacing = 6,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 2)
        };

        var btnToggleMutedList = new Button
        {
            Content = "管理列表",
            VerticalAlignment = VerticalAlignment.Center,
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnToggleMutedList, "RowActionButtonStyle");
        btnToggleMutedList.Height = 28;
        btnToggleMutedList.Padding = new Thickness(10, 0, 10, 0);
        btnToggleMutedList.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnToggleMutedList.FontSize = 12;

        var btnClearMuted = new Button
        {
            Content = "清空",
            VerticalAlignment = VerticalAlignment.Center,
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnClearMuted, "DangerGhostButtonStyle");
        btnClearMuted.Height = 28;
        btnClearMuted.Padding = new Thickness(10, 0, 10, 0);
        btnClearMuted.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnClearMuted.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnClearMuted, hoverScale: 1.0f, pressScale: 0.96f);

        void RebuildMutedItemsUi()
        {
            mutedListHost.Children.Clear();
            foreach (string rawKey in draftMutedSenders.ToList())
            {
                var (appLbl, senderLbl) = NotificationHubSettings.FormatMutedKeyForDisplay(rawKey);
                var itemRow = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = s_white,
                    BorderBrush = s_hairline,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 5, 8, 5)
                };
                var itemGrid = new Grid { ColumnSpacing = 8 };
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock
                {
                    Text = $"[{appLbl}] {senderLbl}",
                    FontFamily = SettingsUiKit.EditorialFont,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = s_inkPrimary
                };
                var btnUnmute = new Button
                {
                    Content = "取消屏蔽",
                    Height = 24,
                    Padding = new Thickness(8, 0, 8, 0),
                    CornerRadius = new CornerRadius(6),
                    FontSize = 11
                };
                SettingsUiKit.ApplyButtonStyle(btnUnmute, "SubtleGhostButtonStyle");
                string keyToRemove = rawKey;
                btnUnmute.Click += (_, _) =>
                {
                    draftMutedSenders.RemoveAll(k => string.Equals(k, keyToRemove, StringComparison.Ordinal));
                    RefreshMutedUi();
                };

                Grid.SetColumn(lbl, 0);
                Grid.SetColumn(btnUnmute, 1);
                itemGrid.Children.Add(lbl);
                itemGrid.Children.Add(btnUnmute);
                itemRow.Child = itemGrid;
                mutedListHost.Children.Add(itemRow);
            }
        }

        void RefreshMutedUi()
        {
            txtMutedCount.Text = $"已屏蔽会话（{draftMutedSenders.Count} 个）";
            btnClearMuted.IsEnabled = draftMutedSenders.Count > 0;
            btnToggleMutedList.IsEnabled = draftMutedSenders.Count > 0;
            if (draftMutedSenders.Count == 0)
                mutedListHost.Visibility = Visibility.Collapsed;
            RebuildMutedItemsUi();
        }
        RefreshMutedUi();

        btnToggleMutedList.Click += (_, _) =>
        {
            mutedListHost.Visibility = mutedListHost.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        };
        btnClearMuted.Click += (_, _) =>
        {
            draftMutedSenders.Clear();
            RefreshMutedUi();
        };

        var mutedBtnsStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        mutedBtnsStack.Children.Add(btnToggleMutedList);
        mutedBtnsStack.Children.Add(btnClearMuted);

        var mutedRow = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        mutedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mutedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(mutedTextStack, 0);
        Grid.SetColumn(mutedBtnsStack, 1);
        mutedRow.Children.Add(mutedTextStack);
        mutedRow.Children.Add(mutedBtnsStack);

        // 扩展办公与社交软件监听开关（企业微信 / 钉钉 / 飞书 / TIM / Telegram / Discord）
        var (wecomRow, tglWeCom, _) = SettingsUiKit.CreateToggleRow("企业微信 (WXWork)", "监听未读角标与会话提醒", nh.EnableWeCom);
        var (dingRow, tglDing, _) = SettingsUiKit.CreateToggleRow("钉钉 (DingTalk)", "监听未读消息变化", nh.EnableDingTalk);
        var (feishuRow, tglFeishu, _) = SettingsUiKit.CreateToggleRow("飞书 / Lark", "监听窗口标题与列表未读", nh.EnableFeishu);
        var (timRow, tglTim, _) = SettingsUiKit.CreateToggleRow("TIM 办公版", "监听未读会话变化", nh.EnableTIM);
        var (tgRow, tglTg, _) = SettingsUiKit.CreateToggleRow("Telegram Desktop", "监听标题未读计数提醒", nh.EnableTelegram);
        var (dcRow, tglDc, _) = SettingsUiKit.CreateToggleRow("Discord", "监听频道新消息与 @提及标识", nh.EnableDiscord);

        var extGrid = new Grid { ColumnSpacing = 18, RowSpacing = 6, Padding = new Thickness(0, 6, 0, 2) };
        extGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        extGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 3; r++)
            extGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(wecomRow, 0); Grid.SetColumn(wecomRow, 0);
        Grid.SetRow(dingRow, 0); Grid.SetColumn(dingRow, 1);
        Grid.SetRow(feishuRow, 1); Grid.SetColumn(feishuRow, 0);
        Grid.SetRow(timRow, 1); Grid.SetColumn(timRow, 1);
        Grid.SetRow(tgRow, 2); Grid.SetColumn(tgRow, 0);
        Grid.SetRow(dcRow, 2); Grid.SetColumn(dcRow, 1);
        extGrid.Children.Add(wecomRow);
        extGrid.Children.Add(dingRow);
        extGrid.Children.Add(feishuRow);
        extGrid.Children.Add(timRow);
        extGrid.Children.Add(tgRow);
        extGrid.Children.Add(dcRow);

        var extExpander = new Expander
        {
            Header = "更多办公与社交软件监听（企业微信 / 钉钉 / 飞书 / TIM / Telegram / Discord）",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(10),
            IsExpanded = nh.EnableWeCom || nh.EnableDingTalk || nh.EnableFeishu || nh.EnableTIM || nh.EnableTelegram || nh.EnableDiscord,
            Content = extGrid
        };

        var sourceGrid = new Grid { ColumnSpacing = 18, RowSpacing = 6 };
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 6; r++)
            sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(wxRow, 0); Grid.SetColumn(wxRow, 0);
        Grid.SetRow(qqRow, 0); Grid.SetColumn(qqRow, 1);
        Grid.SetRow(privRow, 1); Grid.SetColumn(privRow, 0);
        Grid.SetRow(fsRow, 1); Grid.SetColumn(fsRow, 1);
        Grid.SetRow(mentionRow, 2); Grid.SetColumn(mentionRow, 0);
        Grid.SetRow(mutedRow, 2); Grid.SetColumn(mutedRow, 1);
        Grid.SetRow(mutedListHost, 3); Grid.SetColumn(mutedListHost, 0); Grid.SetColumnSpan(mutedListHost, 2);
        Grid.SetRow(wxTransRow, 4); Grid.SetColumn(wxTransRow, 0); Grid.SetColumnSpan(wxTransRow, 2);
        Grid.SetRow(extExpander, 5); Grid.SetColumn(extExpander, 0); Grid.SetColumnSpan(extExpander, 2);
        sourceGrid.Children.Add(wxRow);
        sourceGrid.Children.Add(qqRow);
        sourceGrid.Children.Add(privRow);
        sourceGrid.Children.Add(fsRow);
        sourceGrid.Children.Add(mentionRow);
        sourceGrid.Children.Add(mutedRow);
        sourceGrid.Children.Add(mutedListHost);
        sourceGrid.Children.Add(wxTransRow);
        sourceGrid.Children.Add(extExpander);

        var sourceCard = SettingsUiKit.CreateCard("监听来源与隐私", sourceGrid, new Thickness(14, 10, 14, 10));
        bodyStack.Children.Add(sourceCard);

        // 卡片 2：卡片外观与材质（尺寸预设 / 视觉材质 / 不透明度）
        var styleBody = new StackPanel { Spacing = 10 };

        NotificationCardSizePreset selectedSize = nh.CardSize;
        NotificationCardSizePreset[] sizeOrder =
        [
            NotificationCardSizePreset.Compact,
            NotificationCardSizePreset.Standard,
            NotificationCardSizePreset.Large
        ];
        int initSizeIdx = Array.IndexOf(sizeOrder, selectedSize);
        if (initSizeIdx < 0) initSizeIdx = 1;

        var segSize = new SegmentedControlHost(
            [
                new SegmentedOption("紧凑"),
                new SegmentedOption("标准"),
                new SegmentedOption("宽大")
            ],
            initialIndex: initSizeIdx,
            compact: true,
            fixedWidth: 216);
        segSize.SelectionChanged += idx =>
        {
            if (idx >= 0 && idx < sizeOrder.Length)
                selectedSize = sizeOrder[idx];
        };
        segSize.Root.VerticalAlignment = VerticalAlignment.Center;

        var sizeRow = new Grid { ColumnSpacing = 12 };
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sizeTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        sizeTextStack.Children.Add(new TextBlock
        {
            Text = "卡片大小",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        sizeTextStack.Children.Add(new TextBlock
        {
            Text = "调节弹窗宽度、字号与图标比例，改完可点右上角「发送测试通知」预览",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(sizeTextStack, 0);
        Grid.SetColumn(segSize.Root, 1);
        sizeRow.Children.Add(sizeTextStack);
        sizeRow.Children.Add(segSize.Root);
        styleBody.Children.Add(sizeRow);

        NotificationCardStyle selectedStyle = nh.CardStyle;
        NotificationCardStyle[] styleOrder =
        [
            NotificationCardStyle.Acrylic,
            NotificationCardStyle.Frosted,
            NotificationCardStyle.Solid
        ];
        int initStyleIdx = Array.IndexOf(styleOrder, selectedStyle);
        if (initStyleIdx < 0) initStyleIdx = 0;

        var segStyle = new SegmentedControlHost(
            [
                new SegmentedOption("亚克力"),
                new SegmentedOption("磨砂"),
                new SegmentedOption("纯色")
            ],
            initialIndex: initStyleIdx,
            compact: true,
            fixedWidth: 216);
        segStyle.SelectionChanged += idx =>
        {
            if (idx >= 0 && idx < styleOrder.Length)
                selectedStyle = styleOrder[idx];
        };
        segStyle.Root.VerticalAlignment = VerticalAlignment.Center;

        var styleRow = new Grid { ColumnSpacing = 12 };
        styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var styleTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        styleTextStack.Children.Add(new TextBlock
        {
            Text = "卡片样式",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        styleTextStack.Children.Add(new TextBlock
        {
            Text = "亚克力通透带细腻纹理，磨砂柔润耐看，纯色背景对比最清晰",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(styleTextStack, 0);
        Grid.SetColumn(segStyle.Root, 1);
        styleRow.Children.Add(styleTextStack);
        styleRow.Children.Add(segStyle.Root);
        styleBody.Children.Add(styleRow);

        var (opacityRow, sldOpacity, _, _) = SettingsUiKit.CreateSliderRow(
            "卡片不透明度", "调低更通透，调高文字更醒目（建议 85% ~ 95%）", 55, 100, 1, nh.OpacityPercent, v => $"{Math.Round(v):0}%");
        styleBody.Children.Add(opacityRow);

        var appearanceCard = SettingsUiKit.CreateCard("卡片外观与材质", styleBody, new Thickness(14, 10, 14, 10));
        bodyStack.Children.Add(appearanceCard);

        // 卡片 3：显示位置与行为（支持多显示器定位）
        var posBody = new StackPanel { Spacing = 8 };

        var monitors = NativeMethods.GetAllMonitorsInfo();
        var cmbMonitor = new ComboBox
        {
            Width = 268,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            VerticalAlignment = VerticalAlignment.Center
        };
        cmbMonitor.Items.Add(new ComboBoxItem { Content = "主显示器（默认）" });
        cmbMonitor.Items.Add(new ComboBoxItem { Content = "跟随当前鼠标所在显示器" });
        for (int mIdx = 0; mIdx < monitors.Count; mIdx++)
        {
            var m = monitors[mIdx];
            string tag = m.IsPrimary ? "主屏" : "副屏";
            cmbMonitor.Items.Add(new ComboBoxItem
            {
                Content = $"指定屏幕 {mIdx + 1}（{tag} · {m.MonitorArea.Width}×{m.MonitorArea.Height}）"
            });
        }
        cmbMonitor.SelectedIndex = nh.MonitorMode switch
        {
            NotificationMonitorMode.CursorMonitor => 1,
            NotificationMonitorMode.SpecificIndex when nh.MonitorIndex >= 0 && nh.MonitorIndex < monitors.Count => 2 + nh.MonitorIndex,
            _ => 0
        };

        var monitorRow = new Grid { ColumnSpacing = 12 };
        monitorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        monitorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var monitorTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        monitorTextStack.Children.Add(new TextBlock
        {
            Text = "弹出目标显示器",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        monitorTextStack.Children.Add(new TextBlock
        {
            Text = "双屏或多屏办公时，可固定在副屏弹出或自动跟随鼠标活动屏幕",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(monitorTextStack, 0);
        Grid.SetColumn(cmbMonitor, 1);
        monitorRow.Children.Add(monitorTextStack);
        monitorRow.Children.Add(cmbMonitor);
        posBody.Children.Add(monitorRow);

        NotificationAnchorCorner selectedCorner = nh.AnchorCorner;
        NotificationAnchorCorner[] cornerOrder =
        [
            NotificationAnchorCorner.TopRight,
            NotificationAnchorCorner.TopLeft,
            NotificationAnchorCorner.BottomRight,
            NotificationAnchorCorner.BottomLeft
        ];
        int initCornerIdx = Array.IndexOf(cornerOrder, selectedCorner);
        if (initCornerIdx < 0) initCornerIdx = 0;

        var segCorner = new SegmentedControlHost(
            [
                new SegmentedOption("右上角"),
                new SegmentedOption("左上角"),
                new SegmentedOption("右下角"),
                new SegmentedOption("左下角")
            ],
            initialIndex: initCornerIdx,
            compact: true,
            fixedWidth: 268);
        segCorner.SelectionChanged += idx =>
        {
            if (idx >= 0 && idx < cornerOrder.Length)
                selectedCorner = cornerOrder[idx];
        };
        segCorner.Root.VerticalAlignment = VerticalAlignment.Center;

        var cornerHeader = new Grid { ColumnSpacing = 12 };
        cornerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cornerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cornerTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        cornerTextStack.Children.Add(new TextBlock
        {
            Text = "屏幕锚点位置",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        cornerTextStack.Children.Add(new TextBlock
        {
            Text = "默认右上角，顶部边距 140px 自动避开桌面时钟",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });

        Grid.SetColumn(cornerTextStack, 0);
        Grid.SetColumn(segCorner.Root, 1);
        cornerHeader.Children.Add(cornerTextStack);
        cornerHeader.Children.Add(segCorner.Root);
        posBody.Children.Add(cornerHeader);

        var (durRow, sldDuration, _, _) = SettingsUiKit.CreateSliderRow(
            "单条停留时长", "鼠标悬停卡片时自动暂停全部倒计时", 3, 15, 1, nh.DisplayDurationSeconds, v => $"{Math.Round(v):0}秒");
        var (maxRow, sldMaxCards, _, _) = SettingsUiKit.CreateSliderRow(
            "同时显示条数", "超出后自动淡出最早收到的通知", 1, 5, 1, nh.MaxVisibleCards, v => $"{Math.Round(v):0}条");
        var (mxRow, sldMarginX, _, _) = SettingsUiKit.CreateSliderRow(
            "水平边缘距离", "距屏幕左/右工作区边缘像素", 0, 400, 2, nh.MarginRight, v => $"{Math.Round(v):0}px");
        var (myRow, sldMarginY, _, _) = SettingsUiKit.CreateSliderRow(
            "垂直边缘距离", "距屏幕顶/底工作区边缘像素", 0, 600, 2, nh.MarginTop, v => $"{Math.Round(v):0}px");

        var slidersGrid = new Grid { ColumnSpacing = 18, RowSpacing = 8 };
        slidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        slidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        slidersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        slidersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(durRow, 0); Grid.SetColumn(durRow, 0);
        Grid.SetRow(maxRow, 0); Grid.SetColumn(maxRow, 1);
        Grid.SetRow(mxRow, 1); Grid.SetColumn(mxRow, 0);
        Grid.SetRow(myRow, 1); Grid.SetColumn(myRow, 1);
        slidersGrid.Children.Add(durRow);
        slidersGrid.Children.Add(maxRow);
        slidersGrid.Children.Add(mxRow);
        slidersGrid.Children.Add(myRow);

        posBody.Children.Add(slidersGrid);

        var posCard = SettingsUiKit.CreateCard("显示位置与行为", posBody, new Thickness(14, 10, 14, 10));
        bodyStack.Children.Add(posCard);

        var scroll = new ScrollViewer
        {
            MaxHeight = scrollMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Content = bodyStack
        };
        Grid.SetRow(scroll, 1);
        outerGrid.Children.Add(scroll);

        NotificationHubSettings CollectDraft()
        {
            NotificationMonitorMode monMode = NotificationMonitorMode.Primary;
            int monIdx = 0;
            if (cmbMonitor.SelectedIndex == 1)
            {
                monMode = NotificationMonitorMode.CursorMonitor;
            }
            else if (cmbMonitor.SelectedIndex >= 2)
            {
                monMode = NotificationMonitorMode.SpecificIndex;
                monIdx = cmbMonitor.SelectedIndex - 2;
            }

            var draft = new NotificationHubSettings
            {
                Enabled = nh.Enabled,
                EnableWeChat = tglWx.IsOn,
                UseTransparentUiaHideForWeChat = tglWxTrans.IsOn,
                EnableQQ = tglQq.IsOn,
                EnableWeCom = tglWeCom.IsOn,
                EnableDingTalk = tglDing.IsOn,
                EnableFeishu = tglFeishu.IsOn,
                EnableTIM = tglTim.IsOn,
                EnableTelegram = tglTg.IsOn,
                EnableDiscord = tglDc.IsOn,
                PrivacyMode = tglPrivacy.IsOn,
                PauseInFullscreen = tglFullscreen.IsOn,
                AllowAtMentionInMutedGroup = tglAllowMention.IsOn,
                MutedSenders = [.. draftMutedSenders],
                DisplayDurationSeconds = (int)Math.Round(sldDuration.Value),
                MaxVisibleCards = (int)Math.Round(sldMaxCards.Value),
                MonitorMode = monMode,
                MonitorIndex = monIdx,
                AnchorCorner = selectedCorner,
                CardSize = selectedSize,
                CardStyle = selectedStyle,
                OpacityPercent = (int)Math.Round(sldOpacity.Value),
                MarginRight = (int)Math.Round(sldMarginX.Value),
                MarginTop = (int)Math.Round(sldMarginY.Value)
            };
            draft.Normalize();
            return draft;
        }

        btnTest.Click += (_, _) => onTestNotification?.Invoke(CollectDraft());

        void SyncEnabledUi()
        {
            bool wxOn = tglWx.IsOn;
            wxTransRow.IsHitTestVisible = wxOn;
            wxTransRow.Opacity = wxOn ? 1.0 : 0.5;
        }
        tglWx.Toggled += (_, _) => SyncEnabledUi();
        SyncEnabledUi();

        dlg.Content = outerGrid;
        LocalizationService.ApplyToDialog(dlg);

        var res = await dlg.ShowAsync();
        if (openHistoryAfterClose)
        {
            await NotificationHistoryDialog.ShowAsync(xamlRoot);
            return false;
        }
        if (res != ContentDialogResult.Primary)
            return false;

        var finalCfg = CollectDraft();
        nh.EnableWeChat = finalCfg.EnableWeChat;
        nh.UseTransparentUiaHideForWeChat = finalCfg.UseTransparentUiaHideForWeChat;
        nh.EnableQQ = finalCfg.EnableQQ;
        nh.EnableWeCom = finalCfg.EnableWeCom;
        nh.EnableDingTalk = finalCfg.EnableDingTalk;
        nh.EnableFeishu = finalCfg.EnableFeishu;
        nh.EnableTIM = finalCfg.EnableTIM;
        nh.EnableTelegram = finalCfg.EnableTelegram;
        nh.EnableDiscord = finalCfg.EnableDiscord;
        nh.PrivacyMode = finalCfg.PrivacyMode;
        nh.PauseInFullscreen = finalCfg.PauseInFullscreen;
        nh.AllowAtMentionInMutedGroup = finalCfg.AllowAtMentionInMutedGroup;
        nh.MutedSenders = finalCfg.MutedSenders;
        nh.DisplayDurationSeconds = finalCfg.DisplayDurationSeconds;
        nh.MaxVisibleCards = finalCfg.MaxVisibleCards;
        nh.MonitorMode = finalCfg.MonitorMode;
        nh.MonitorIndex = finalCfg.MonitorIndex;
        nh.AnchorCorner = finalCfg.AnchorCorner;
        nh.CardSize = finalCfg.CardSize;
        nh.CardStyle = finalCfg.CardStyle;
        nh.OpacityPercent = finalCfg.OpacityPercent;
        nh.MarginRight = finalCfg.MarginRight;
        nh.MarginTop = finalCfg.MarginTop;
        nh.Normalize();
        return true;
    }
}
