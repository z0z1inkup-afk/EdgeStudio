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
        if (res["SubtleGhostButtonStyle"] is Style subtleStyle)
            dlg.SecondaryButtonStyle = subtleStyle;
        if (res["SecondarySoftButtonStyle"] is Style secStyle)
            dlg.CloseButtonStyle = secStyle;

        return dlg;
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
        var (enableRow, tglEnabled, _) = SettingsUiKit.CreateToggleRow(
            "启用桌面双击控制",
            "开启后双击桌面空白处自动执行下方预设动作",
            config.DesktopDoubleClick.Enabled);
        bodyStack.Children.Add(SettingsUiKit.CreateCard(null, enableRow, new Thickness(14, 10, 14, 10)));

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
            Padding = new Thickness(0, 0, 4, 0),
            Content = bodyStack
        });

        void SyncEnabledUi()
        {
            bool on = tglEnabled.IsOn;
            actionCard.IsHitTestVisible = on;
            actionCard.Opacity = on ? 1.0 : 0.48;
            rulesCard.IsHitTestVisible = on;
            rulesCard.Opacity = on ? 1.0 : 0.48;
        }
        tglEnabled.Toggled += (_, _) => SyncEnabledUi();
        SyncEnabledUi();

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.DesktopDoubleClick.Enabled = tglEnabled.IsOn;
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

        var (pinEnableRow, tglPinEnabled, _) = SettingsUiKit.CreateToggleRow(
            "开启置顶高亮描边",
            "为手动置顶的窗口绘制鼠标穿透高亮边框",
            config.PinBorder.Enabled);
        leftStack.Children.Add(SettingsUiKit.CreateCard(null, pinEnableRow, new Thickness(14, 10, 14, 10)));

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
            Padding = new Thickness(0, 0, 4, 0),
            Content = bodyGrid
        });

        void RefreshPreview()
        {
            bool on = tglPinEnabled.IsOn;
            colorCard.IsHitTestVisible = on;
            colorCard.Opacity = on ? 1.0 : 0.48;
            geoCard.IsHitTestVisible = on;
            geoCard.Opacity = on ? 1.0 : 0.48;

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
            if (on)
            {
                previewMockWindow.BorderBrush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
                previewMockWindow.BorderThickness = new Thickness(th);
                txtPillSpec.Text = $"{th}px · {op}%";
            }
            else
            {
                previewMockWindow.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 148, 163, 184));
                previewMockWindow.BorderThickness = new Thickness(1);
                txtPillSpec.Text = "已关闭";
            }
        }

        tglPinEnabled.Toggled += (_, _) => RefreshPreview();
        txtHex.TextChanged += (_, _) => RefreshPreview();
        sldThickness.ValueChanged += (_, _) => RefreshPreview();
        sldRadius.ValueChanged += (_, _) => RefreshPreview();
        sldOpacity.ValueChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.PinBorder.Enabled = tglPinEnabled.IsOn;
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
            Padding = new Thickness(0, 2, 2, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Language = "zh-CN"
        };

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
        InteractionMotionHelper.AttachTactilePressFeedback(btnTest, hoverScale: 1.0f, pressScale: 0.96f);

        var header = SettingsUiKit.CreateDialogHeader(
            "桌面消息通知区",
            "在桌面角落以毛玻璃卡片实时推送微信 / QQ 新消息，不抢焦点，点击卡片直接唤出主窗",
            rightControl: btnTest);
        Grid.SetRow(header, 0);
        outerGrid.Children.Add(header);

        var nh = config.NotificationHub;

        var (enableRow, tglEnabled, _) = SettingsUiKit.CreateToggleRow(
            "开启桌面消息通知区",
            "仅在微信或 QQ 处于后台或贴边隐藏时低频监听并弹出卡片",
            nh.Enabled);
        bodyStack.Children.Add(SettingsUiKit.CreateCard(null, enableRow, new Thickness(14, 9, 14, 9)));

        // 卡片 1：监听来源与隐私（2x2 紧凑开关 + 免打扰特例 + 屏蔽列表管理）
        var (wxRow, tglWx, _) = SettingsUiKit.CreateToggleRow("监听微信消息", "支持 Weixin 4.0 / WeChat", nh.EnableWeChat);
        var (qqRow, tglQq, _) = SettingsUiKit.CreateToggleRow("监听 QQ 消息", "支持 QQNT / QQ", nh.EnableQQ);
        var (wxTransRow, tglWxTrans, _) = SettingsUiKit.CreateToggleRow(
            "微信原地透明隐藏（防后台漏收消息）",
            "若特定显卡出现画面卡顿或点击无响应，可关闭此项切回常规隐藏",
            nh.UseTransparentUiaHideForWeChat);
        var (privRow, tglPrivacy, _) = SettingsUiKit.CreateToggleRow("隐私保护模式", "隐藏发信人与正文，仅提示收到新消息", nh.PrivacyMode);
        var (fsRow, tglFullscreen, _) = SettingsUiKit.CreateToggleRow("全屏自动免打扰", "全屏游戏或视频期间静默隐藏通知", nh.PauseInFullscreen);
        var (mentionRow, tglAllowMention, _) = SettingsUiKit.CreateToggleRow("免打扰群 @我 仍提醒", "命中 [有人@我] / [@所有人] 时破例弹窗", nh.AllowAtMentionInMutedGroup);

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
            Text = "卡片上按 Shift+右键 或中键可快捷屏蔽",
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

        var btnClearMuted = new Button
        {
            Content = "清空已屏蔽",
            VerticalAlignment = VerticalAlignment.Center,
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnClearMuted, "DangerGhostButtonStyle");
        btnClearMuted.Height = 28;
        btnClearMuted.Padding = new Thickness(10, 0, 10, 0);
        btnClearMuted.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnClearMuted.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnClearMuted, hoverScale: 1.0f, pressScale: 0.96f);

        void RefreshMutedUi()
        {
            txtMutedCount.Text = $"已屏蔽会话（{draftMutedSenders.Count} 个）";
            btnClearMuted.IsEnabled = draftMutedSenders.Count > 0;
        }
        RefreshMutedUi();
        btnClearMuted.Click += (_, _) =>
        {
            draftMutedSenders.Clear();
            RefreshMutedUi();
        };

        var mutedRow = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        mutedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mutedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(mutedTextStack, 0);
        Grid.SetColumn(btnClearMuted, 1);
        mutedRow.Children.Add(mutedTextStack);
        mutedRow.Children.Add(btnClearMuted);

        var sourceGrid = new Grid { ColumnSpacing = 18, RowSpacing = 6 };
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(wxRow, 0); Grid.SetColumn(wxRow, 0);
        Grid.SetRow(qqRow, 0); Grid.SetColumn(qqRow, 1);
        Grid.SetRow(privRow, 1); Grid.SetColumn(privRow, 0);
        Grid.SetRow(fsRow, 1); Grid.SetColumn(fsRow, 1);
        Grid.SetRow(mentionRow, 2); Grid.SetColumn(mentionRow, 0);
        Grid.SetRow(mutedRow, 2); Grid.SetColumn(mutedRow, 1);
        Grid.SetRow(wxTransRow, 3); Grid.SetColumn(wxTransRow, 0); Grid.SetColumnSpan(wxTransRow, 2);
        sourceGrid.Children.Add(wxRow);
        sourceGrid.Children.Add(qqRow);
        sourceGrid.Children.Add(privRow);
        sourceGrid.Children.Add(fsRow);
        sourceGrid.Children.Add(mentionRow);
        sourceGrid.Children.Add(mutedRow);
        sourceGrid.Children.Add(wxTransRow);

        var sourceCard = SettingsUiKit.CreateCard("监听来源与隐私", sourceGrid, new Thickness(14, 10, 14, 10));
        bodyStack.Children.Add(sourceCard);

        // 卡片 2：显示位置与行为
        var posBody = new StackPanel { Spacing = 8 };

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
            Padding = new Thickness(0, 0, 10, 0),
            Content = bodyStack
        };
        Grid.SetRow(scroll, 1);
        outerGrid.Children.Add(scroll);

        NotificationHubSettings CollectDraft()
        {
            var draft = new NotificationHubSettings
            {
                Enabled = tglEnabled.IsOn,
                EnableWeChat = tglWx.IsOn,
                UseTransparentUiaHideForWeChat = tglWxTrans.IsOn,
                EnableQQ = tglQq.IsOn,
                PrivacyMode = tglPrivacy.IsOn,
                PauseInFullscreen = tglFullscreen.IsOn,
                AllowAtMentionInMutedGroup = tglAllowMention.IsOn,
                MutedSenders = [.. draftMutedSenders],
                DisplayDurationSeconds = (int)Math.Round(sldDuration.Value),
                MaxVisibleCards = (int)Math.Round(sldMaxCards.Value),
                AnchorCorner = selectedCorner,
                MarginRight = (int)Math.Round(sldMarginX.Value),
                MarginTop = (int)Math.Round(sldMarginY.Value)
            };
            draft.Normalize();
            return draft;
        }

        btnTest.Click += (_, _) => onTestNotification?.Invoke(CollectDraft());

        void SyncEnabledUi()
        {
            bool on = tglEnabled.IsOn;
            sourceCard.IsHitTestVisible = on;
            sourceCard.Opacity = on ? 1.0 : 0.48;
            posCard.IsHitTestVisible = on;
            posCard.Opacity = on ? 1.0 : 0.48;
            bool wxOn = on && tglWx.IsOn;
            wxTransRow.IsHitTestVisible = wxOn;
            wxTransRow.Opacity = wxOn ? 1.0 : 0.5;
        }
        tglEnabled.Toggled += (_, _) => SyncEnabledUi();
        tglWx.Toggled += (_, _) => SyncEnabledUi();
        SyncEnabledUi();

        dlg.Content = outerGrid;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        var finalCfg = CollectDraft();
        nh.Enabled = finalCfg.Enabled;
        nh.EnableWeChat = finalCfg.EnableWeChat;
        nh.UseTransparentUiaHideForWeChat = finalCfg.UseTransparentUiaHideForWeChat;
        nh.EnableQQ = finalCfg.EnableQQ;
        nh.PrivacyMode = finalCfg.PrivacyMode;
        nh.PauseInFullscreen = finalCfg.PauseInFullscreen;
        nh.AllowAtMentionInMutedGroup = finalCfg.AllowAtMentionInMutedGroup;
        nh.MutedSenders = finalCfg.MutedSenders;
        nh.DisplayDurationSeconds = finalCfg.DisplayDurationSeconds;
        nh.MaxVisibleCards = finalCfg.MaxVisibleCards;
        nh.AnchorCorner = finalCfg.AnchorCorner;
        nh.MarginRight = finalCfg.MarginRight;
        nh.MarginTop = finalCfg.MarginTop;
        nh.Normalize();
        return true;
    }
}
