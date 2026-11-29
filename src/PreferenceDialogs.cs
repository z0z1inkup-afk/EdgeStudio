using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SteamEdgeHide;

public static class PreferenceDialogs
{
    private static SolidColorBrush s_inkPrimary => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_inkSecondary => ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
    private static SolidColorBrush s_inkMuted => ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122));
    private static SolidColorBrush s_divider => ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 241, 242, 244));
    private static SolidColorBrush s_hairline => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231));
    private static SolidColorBrush s_subtleBg => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
    private static SolidColorBrush s_white => ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));

    internal static ContentDialog CreateStyledDialog(XamlRoot xamlRoot, string primaryText = "保存并应用")
    {
        var res = Application.Current.Resources;
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            FontFamily = res["EditorialFontFamily"] as FontFamily ?? new FontFamily("Microsoft YaHei, 微软雅黑"),
            Background = res["ModalGlassBrush"] as Brush ?? s_white,
            BorderBrush = res["HairlineBorderBrush"] as Brush ?? s_hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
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

    internal static StackPanel CreateDialogHeader(string title, string subtitle)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = -15,
            Foreground = s_inkPrimary
        });
        panel.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        return panel;
    }

    public static async Task<bool> ShowDesktopDoubleClickDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        var root = new StackPanel { Width = 448, Spacing = 16, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(CreateDialogHeader(
            "桌面空白处双击设置",
            "双击桌面壁纸空白区域时触发快捷操作（双击桌面图标或文件不会误触）"));
        root.Children.Add(new Border { Height = 1, Background = s_divider });

        var modeSection = new StackPanel { Spacing = 8 };
        modeSection.Children.Add(new TextBlock
        {
            Text = "双击触发动作",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkSecondary
        });

        var cmbMode = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8)
        };
        cmbMode.Items.Add(new ComboBoxItem { Content = "唤出 / 收起所有隐藏的贴边软件（推荐）" });
        cmbMode.Items.Add(new ComboBoxItem { Content = "让以下勾选的软件进行贴边隐藏 / 唤出" });
        cmbMode.Items.Add(new ComboBoxItem { Content = "将刚刚选中的上一个活动窗口立即贴边隐藏" });
        cmbMode.SelectedIndex = config.DesktopDoubleClick.Mode switch
        {
            DesktopDoubleClickMode.ToggleSelectedRules => 1,
            DesktopDoubleClickMode.DockLastActiveWindow => 2,
            _ => 0
        };
        modeSection.Children.Add(cmbMode);
        root.Children.Add(modeSection);

        var rulesSelectionBox = new Border
        {
            Background = s_subtleBg,
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Visibility = cmbMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed
        };

        var rulesStack = new StackPanel { Spacing = 8 };
        rulesStack.Children.Add(new TextBlock
        {
            Text = "勾选由桌面双击控制的软件（若不勾选则默认控制全部绑定软件）：",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkSecondary
        });

        var checkBoxes = new List<(string RuleId, CheckBox Box)>();
        var selectedSet = config.DesktopDoubleClick.SelectedRuleIds.ToHashSet(StringComparer.Ordinal);

        if (config.Targets.Count == 0)
        {
            rulesStack.Children.Add(new TextBlock
            {
                Text = "当前尚未绑定任何软件规则，请先在主界面添加软件。",
                FontSize = 12,
                Foreground = s_inkMuted
            });
        }
        else
        {
            var listPanel = new StackPanel { Spacing = 4 };
            foreach (var r in config.Targets)
            {
                var cb = new CheckBox
                {
                    Content = $"{r.DisplayName} ({r.ProcessName}.exe)",
                    IsChecked = selectedSet.Contains(r.Id),
                    FontSize = 13
                };
                checkBoxes.Add((r.Id, cb));
                listPanel.Children.Add(cb);
            }
            rulesStack.Children.Add(new ScrollViewer
            {
                MaxHeight = 180,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listPanel
            });
        }

        rulesSelectionBox.Child = rulesStack;
        root.Children.Add(rulesSelectionBox);

        cmbMode.SelectionChanged += (_, _) =>
        {
            rulesSelectionBox.Visibility = cmbMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        };

        dlg.Content = new ScrollViewer
        {
            MaxHeight = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.DesktopDoubleClick.Mode = cmbMode.SelectedIndex switch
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
        var root = new StackPanel { Width = 456, Spacing = 16, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(CreateDialogHeader(
            "置顶窗口高亮描边自定义",
            "为所有「钉在最前端」的窗口添加实时跟随的鼠标穿透边框，清晰区分置顶状态"));
        root.Children.Add(new Border { Height = 1, Background = s_divider });

        // Live Preview Card
        var previewOuter = new Border
        {
            Background = s_subtleBg,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 16)
        };
        var previewMockWindow = new Border
        {
            Background = s_white,
            Height = 68,
            Padding = new Thickness(16, 12, 16, 12)
        };
        var previewContent = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        previewContent.Children.Add(new TextBlock
        {
            Text = "置顶窗口描边实时预览",
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkPrimary
        });
        var txtPreviewMeta = new TextBlock
        {
            FontSize = 11,
            Foreground = s_inkMuted
        };
        previewContent.Children.Add(txtPreviewMeta);
        previewMockWindow.Child = previewContent;
        previewOuter.Child = previewMockWindow;
        root.Children.Add(previewOuter);

        // Color Presets + Custom Hex
        var colorSection = new StackPanel { Spacing = 8 };
        colorSection.Children.Add(new TextBlock
        {
            Text = "描边颜色（点击预设色卡或输入 #RRGGBB 色值）",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkSecondary
        });

        var txtHex = new TextBox
        {
            Text = config.PinBorder.ColorHex,
            Width = 128,
            CornerRadius = new CornerRadius(8),
            PlaceholderText = "#F59E0B"
        };

        var presetsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        (string Name, string Hex)[] presets =
        [
            ("琥珀", "#F59E0B"),
            ("电光蓝", "#3B82F6"),
            ("翡翠绿", "#10B981"),
            ("珊瑚红", "#EF4444"),
            ("极光紫", "#8B5CF6"),
            ("曜石黑", "#09090B")
        ];

        foreach (var (name, hex) in presets)
        {
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var swatchBtn = new Button
            {
                Padding = new Thickness(8, 0, 10, 0),
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Background = s_white,
                BorderBrush = s_hairline,
                BorderThickness = new Thickness(1),
                Tag = hex
            };
            var swRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            swRow.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(255, r, g, b)),
                VerticalAlignment = VerticalAlignment.Center
            });
            swRow.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = s_inkPrimary
            });
            swatchBtn.Content = swRow;
            swatchBtn.Click += (_, _) => txtHex.Text = hex;
            presetsRow.Children.Add(swatchBtn);
        }

        colorSection.Children.Add(presetsRow);
        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        hexRow.Children.Add(new TextBlock
        {
            Text = "自定义十六进制色值：",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = s_inkMuted
        });
        hexRow.Children.Add(txtHex);
        colorSection.Children.Add(hexRow);
        root.Children.Add(colorSection);

        // Numeric Controls: Thickness, CornerRadius, Opacity
        var gridParams = new Grid { ColumnSpacing = 12 };
        gridParams.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gridParams.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gridParams.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var numThickness = new NumberBox
        {
            Value = config.PinBorder.Thickness,
            Minimum = 1,
            Maximum = 8,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            CornerRadius = new CornerRadius(8)
        };
        var numRadius = new NumberBox
        {
            Value = config.PinBorder.CornerRadius,
            Minimum = 0,
            Maximum = 20,
            SmallChange = 2,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            CornerRadius = new CornerRadius(8)
        };
        var numOpacity = new NumberBox
        {
            Value = config.PinBorder.OpacityPercent,
            Minimum = 20,
            Maximum = 100,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            CornerRadius = new CornerRadius(8)
        };

        void AddParamCol(int col, string label, NumberBox box)
        {
            var sp = new StackPanel { Spacing = 6 };
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = s_inkSecondary
            });
            sp.Children.Add(box);
            Grid.SetColumn(sp, col);
            gridParams.Children.Add(sp);
        }

        AddParamCol(0, "描边粗细 (1~8px)", numThickness);
        AddParamCol(1, "圆角弧度 (0~20px)", numRadius);
        AddParamCol(2, "不透明度 (20~100%)", numOpacity);
        root.Children.Add(gridParams);

        void RefreshPreview()
        {
            string normHex = PinBorderSettings.NormalizeHexColor(txtHex.Text, config.PinBorder.ColorHex);
            var (r, g, b) = PinBorderSettings.ParseRgb(normHex);
            int th = double.IsNaN(numThickness.Value) ? 3 : Math.Clamp((int)Math.Round(numThickness.Value), 1, 8);
            int rad = double.IsNaN(numRadius.Value) ? 4 : Math.Clamp((int)Math.Round(numRadius.Value), 0, 20);
            int op = double.IsNaN(numOpacity.Value) ? 90 : Math.Clamp((int)Math.Round(numOpacity.Value), 20, 100);
            byte a = (byte)Math.Round(op / 100.0 * 255.0);

            previewMockWindow.BorderBrush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            previewMockWindow.BorderThickness = new Thickness(th);
            previewMockWindow.CornerRadius = new CornerRadius(rad);
            txtPreviewMeta.Text = $"颜色 {normHex}  ·  粗细 {th}px  ·  圆角 {rad}px  ·  不透明度 {op}%";
        }

        txtHex.TextChanged += (_, _) => RefreshPreview();
        numThickness.ValueChanged += (_, _) => RefreshPreview();
        numRadius.ValueChanged += (_, _) => RefreshPreview();
        numOpacity.ValueChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        dlg.Content = new ScrollViewer
        {
            MaxHeight = 540,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.PinBorder.ColorHex = PinBorderSettings.NormalizeHexColor(txtHex.Text, config.PinBorder.ColorHex);
        config.PinBorder.Thickness = double.IsNaN(numThickness.Value) ? 3 : Math.Clamp((int)Math.Round(numThickness.Value), 1, 8);
        config.PinBorder.CornerRadius = double.IsNaN(numRadius.Value) ? 4 : Math.Clamp((int)Math.Round(numRadius.Value), 0, 20);
        config.PinBorder.OpacityPercent = double.IsNaN(numOpacity.Value) ? 90 : Math.Clamp((int)Math.Round(numOpacity.Value), 20, 100);
        config.PinBorder.Normalize();
        return true;
    }

    public static async Task<bool> ShowGlobalEdgeSpacingDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        var root = new StackPanel { Width = 448, Spacing = 16, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(CreateDialogHeader(
            "全局软件边缘间距管理",
            "统一管理所有贴边软件展开时距离屏幕边缘的间距与收起后的露边宽度，保存后立即对全部受管窗口生效"));
        root.Children.Add(new Border { Height = 1, Background = s_divider });

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var numGlobalGap = new NumberBox
        {
            Value = config.GlobalEdgeGap,
            Minimum = 0,
            Maximum = 300,
            SmallChange = 2,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            CornerRadius = new CornerRadius(8)
        };

        var numGlobalPeek = new NumberBox
        {
            Value = config.PeekPixels,
            Minimum = 2,
            Maximum = 60,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            CornerRadius = new CornerRadius(8)
        };

        var colGap = new StackPanel { Spacing = 6 };
        colGap.Children.Add(new TextBlock
        {
            Text = "展开时距离屏幕边缘间距 (px)",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkSecondary
        });
        colGap.Children.Add(numGlobalGap);
        colGap.Children.Add(new TextBlock
        {
            Text = "0 = 紧贴屏幕边缘；>0 = 悬浮留白间距",
            FontSize = 11,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(colGap, 0);
        grid.Children.Add(colGap);

        var colPeek = new StackPanel { Spacing = 6 };
        colPeek.Children.Add(new TextBlock
        {
            Text = "收起后屏幕边缘露边宽度 (px)",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkSecondary
        });
        colPeek.Children.Add(numGlobalPeek);
        colPeek.Children.Add(new TextBlock
        {
            Text = "推荐 4~16px，控制鼠标移入边缘的触发条宽度",
            FontSize = 11,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(colPeek, 1);
        grid.Children.Add(colPeek);

        root.Children.Add(grid);

        int customGapCount = config.Targets.Count(r => r.EdgeGap > 0 || r.PeekPixels >= 2);
        var chkApplyAll = new CheckBox
        {
            Content = customGapCount > 0
                ? $"同步覆盖全部已绑定软件（清除 {customGapCount} 个软件的单独边距/露边设置，统一跟随全局）"
                : "让全部已绑定软件统一跟随上述全局间距与露边宽度",
            IsChecked = true,
            FontSize = 13
        };
        root.Children.Add(chkApplyAll);

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.GlobalEdgeGap = double.IsNaN(numGlobalGap.Value) ? 0 : Math.Clamp((int)Math.Round(numGlobalGap.Value), 0, 300);
        config.PeekPixels = double.IsNaN(numGlobalPeek.Value) ? 4 : Math.Clamp((int)Math.Round(numGlobalPeek.Value), 2, 60);

        if (chkApplyAll.IsChecked == true)
        {
            foreach (var r in config.Targets)
            {
                r.EdgeGap = 0;
                r.PeekPixels = 0;
            }
        }

        return true;
    }
}
