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
            dlg.CloseButtonStyle = secStyle;

        return dlg;
    }

    internal static StackPanel CreateDialogHeader(string title, string subtitle) =>
        SettingsUiKit.CreateDialogHeader(title, subtitle);

    public static async Task<bool> ShowDesktopDoubleClickDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 600, minWidth: 560, maxWidth: 640, maxHeight: 620);

        var root = new StackPanel { Width = 560, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "桌面空白处双击设置",
            "双击桌面空白壁纸时触发快捷操作，自动避让桌面图标"));

        var (enableRow, tglEnabled, _) = SettingsUiKit.CreateToggleRow(
            "启用桌面双击控制",
            "开启后双击桌面空白处自动执行下方预设动作",
            config.DesktopDoubleClick.Enabled);
        root.Children.Add(SettingsUiKit.CreateCard(null, enableRow, new Thickness(14, 10, 14, 10)));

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
                    rulesCard.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            });

        var actionCard = SettingsUiKit.CreateCard("双击触发动作", radioGroup.Root, new Thickness(14, 11, 14, 11));
        root.Children.Add(actionCard);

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
        root.Children.Add(rulesCard);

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
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 720, minWidth: 680, maxWidth: 780, maxHeight: 620);

        var root = new StackPanel { Width = 680, Spacing = 12 };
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

        var presetsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        (string Name, string Hex)[] presets =
        [
            ("琥珀", "#F59E0B"),
            ("钴蓝", "#3B82F6"),
            ("翡翠", "#10B981"),
            ("珊瑚", "#EF4444"),
            ("极紫", "#8B5CF6"),
            ("曜石", "#09090B")
        ];

        foreach (var (name, hex) in presets)
        {
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var swatchBtn = new Button
            {
                Padding = new Thickness(7, 0, 9, 0),
                Height = 28,
                CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
                Background = s_white,
                BorderBrush = s_hairline,
                BorderThickness = new Thickness(1)
            };
            var swRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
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
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = s_inkPrimary
            });
            swatchBtn.Content = swRow;
            swatchBtn.Click += (_, _) => txtHex.Text = hex;
            presetsRow.Children.Add(swatchBtn);
        }

        colorBody.Children.Add(presetsRow);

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
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 13,
            FontWeight = FontWeights.Bold,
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

        root.Children.Add(bodyGrid);

        void RefreshPreview()
        {
            bool on = tglPinEnabled.IsOn;
            colorCard.IsHitTestVisible = on;
            colorCard.Opacity = on ? 1.0 : 0.48;
            geoCard.IsHitTestVisible = on;
            geoCard.Opacity = on ? 1.0 : 0.48;

            string normHex = PinBorderSettings.NormalizeHexColor(txtHex.Text, config.PinBorder.ColorHex);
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
}
