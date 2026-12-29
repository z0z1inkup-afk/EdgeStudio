using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 184, minHeight: 180, maxHeight: 356, maxDialogHeight: 520);
        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "开机自动启动方式",
            "普通权限推荐标准注册表自启；若需开机无感接管管理员权限软件，可启用任务计划最高权限自启"));

        var bodyStack = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 2, 8) };

        bool currentEnabled = App.Current.IsAutoStartEnabled();
        bool currentElevated = App.Current.IsElevatedTaskAutoStartActive(forceRefresh: true) || config.UseElevatedAutoStart;

        var (enableRow, tglEnable, _) = SettingsUiKit.CreateToggleRow(
            "登录 Windows 后自动静默启动",
            "在后台静默就绪（--silent），不弹出主界面干扰工作",
            currentEnabled);
        bodyStack.Children.Add(SettingsUiKit.CreateCard(null, enableRow, new Thickness(14, 10, 14, 10)));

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
        bodyStack.Children.Add(modeCard);

        var errText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontFamily = SettingsUiKit.EditorialFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38))
        };
        bodyStack.Children.Add(errText);

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Content = bodyStack
        });

        bool applied = false;
        dlg.PrimaryButtonClick += (_, args) =>
        {
            bool wantEnable = tglEnable.IsOn;
            bool wantElevated = selectedMode == 1;
            if (!App.Current.ConfigureAutoStartMode(wantEnable, wantElevated, out string? err))
            {
                args.Cancel = true;
                errText.Text = err ?? LocalizationService.Tr("配置开机自启失败。", "Failed to configure startup mode.");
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
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 196, minHeight: 200, maxHeight: 444, maxDialogHeight: 640);
        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "桌面空白处双击设置",
            "双击桌面空白壁纸时触发快捷操作，自动避让桌面图标"));

        var bodyStack = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 2, 10) };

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
            CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11, 14, 11),
            Child = new TextBlock
            {
                Text = "性能说明：仅在开启此开关时检测桌面双击，关闭后不占用后台资源。玩高帧率竞技游戏或使用 4K/8K 高回报率鼠标时，可随时按需关闭。",
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = 11.5,
                LineHeight = 19,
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
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 740, minWidth: 660, maxWidth: 800, maxHeight: 700, xamlRoot: xamlRoot);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 700, 500);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 190, minHeight: 220, maxHeight: 510, maxDialogHeight: 700);
        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "置顶窗口高亮描边",
            "自定义置顶窗口鼠标穿透外框的色彩、粗细与圆角"));

        var bodyGrid = new Grid { ColumnSpacing = 18, Padding = new Thickness(0, 0, 0, 8) };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(256) });

        // ── 左侧控制区 ──
        var leftStack = new StackPanel { Spacing = 10 };

        var (initR, initG, initB) = PinBorderSettings.ParseRgb(config.PinBorder.ColorHex);
        var (curH, curS, curV) = RgbToHsv(initR, initG, initB, fallbackHue: 38.0);
        bool syncingColor = false;

        var colorBody = new StackPanel { Spacing = 12 };

        // 1. 全幅对称 2D 饱和度/明度取色面板（零颜色名称悬浮小字提示）
        var svHueLayer = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(HsvToColor(curH, 1.0, 1.0))
        };

        var satGrad = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0)
        };
        satGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 255, 255, 255), Offset = 0.0 });
        satGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 1.0 });

        var valGrad = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1)
        };
        valGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.0 });
        valGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0, 0, 0), Offset = 1.0 });

        var svSurface = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            Child = new Grid
            {
                Children =
                {
                    svHueLayer,
                    new Border { CornerRadius = new CornerRadius(7), Background = satGrad },
                    new Border { CornerRadius = new CornerRadius(7), Background = valGrad }
                }
            }
        };

        var svThumbFill = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(255, initR, initG, initB))
        };
        var svThumb = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            BorderThickness = new Thickness(2),
            Child = svThumbFill,
            IsHitTestVisible = false
        };
        var svThumbOuter = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            BorderBrush = new SolidColorBrush(Color.FromArgb(145, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            Child = svThumb,
            IsHitTestVisible = false
        };
        var svThumbCanvas = new Canvas { IsHitTestVisible = false };
        svThumbCanvas.Children.Add(svThumbOuter);

        var svHitArea = new Grid
        {
            Height = 104,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { svSurface, svThumbCanvas }
        };
        colorBody.Children.Add(svHitArea);

        // 2. 与上方严格等宽的全幅彩虹色相条（无悬浮小字）
        var hueGrad = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0)
        };
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 255, 0, 0), Offset = 0.0 });
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 255, 255, 0), Offset = 1.0 / 6.0 });
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0, 255, 0), Offset = 2.0 / 6.0 });
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0, 255, 255), Offset = 3.0 / 6.0 });
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0, 0, 255), Offset = 4.0 / 6.0 });
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 255, 0, 255), Offset = 5.0 / 6.0 });
        hueGrad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 255, 0, 0), Offset = 1.0 });

        var hueTrack = new Border
        {
            Height = 12,
            CornerRadius = new CornerRadius(6),
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = hueGrad
        };

        var hueThumbFill = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(HsvToColor(curH, 1.0, 1.0))
        };
        var hueThumb = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            BorderThickness = new Thickness(2),
            Child = hueThumbFill,
            IsHitTestVisible = false
        };
        var hueThumbOuter = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(Color.FromArgb(145, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            Child = hueThumb,
            IsHitTestVisible = false
        };
        var hueThumbCanvas = new Canvas { IsHitTestVisible = false };
        hueThumbCanvas.Children.Add(hueThumbOuter);

        var hueHitArea = new Grid
        {
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { hueTrack, hueThumbCanvas }
        };
        colorBody.Children.Add(hueHitArea);

        // 3. 对称底栏：左侧实时色块 + RGB 数值，右侧 HEX 标签与输入框
        var hexPreviewDot = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(255, initR, initG, initB)),
            VerticalAlignment = VerticalAlignment.Center
        };

        var txtRgbReadout = new TextBlock
        {
            Text = $"RGB {initR}, {initG}, {initB}",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = s_inkMuted
        };

        var leftColorMeta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { hexPreviewDot, txtRgbReadout }
        };

        var txtHexLabel = new TextBlock
        {
            Text = "HEX",
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = s_inkMuted
        };

        var txtHex = new TextBox
        {
            Text = config.PinBorder.ColorHex,
            Width = 104,
            Height = 32,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "#F59E0B",
            VerticalAlignment = VerticalAlignment.Center
        };

        var rightHexGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { txtHexLabel, txtHex }
        };

        var hexRow = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(leftColorMeta, 0);
        Grid.SetColumn(rightHexGroup, 1);
        hexRow.Children.Add(leftColorMeta);
        hexRow.Children.Add(rightHexGroup);
        colorBody.Children.Add(hexRow);

        var colorCard = SettingsUiKit.CreateCard("描边色彩", colorBody, new Thickness(14, 12, 14, 12));
        leftStack.Children.Add(colorCard);

        // 卡片 2：几何与通透度（紧凑均匀间距）
        var geoBody = new StackPanel { Spacing = 8 };
        var (thRow, sldThickness, _, _) = SettingsUiKit.CreateSliderRow(
            "描边粗细", null, 1, 8, 1, config.PinBorder.Thickness, v => $"{Math.Round(v):0}px");
        var (radRow, sldRadius, _, _) = SettingsUiKit.CreateSliderRow(
            "圆角弧度", null, 0, 20, 1, config.PinBorder.CornerRadius, v => $"{Math.Round(v):0}px");
        var (opRow, sldOpacity, _, _) = SettingsUiKit.CreateSliderRow(
            "不透明度", null, 20, 100, 1, config.PinBorder.OpacityPercent, v => $"{Math.Round(v):0}%");

        geoBody.Children.Add(thRow);
        geoBody.Children.Add(radRow);
        geoBody.Children.Add(opRow);
        var geoCard = SettingsUiKit.CreateCard("几何与通透度", geoBody, new Thickness(14, 12, 14, 12));
        leftStack.Children.Add(geoCard);

        Grid.SetColumn(leftStack, 0);
        bodyGrid.Children.Add(leftStack);

        // ── 右侧 256px 实时预览舞台 + 下方快捷预设色板 ──
        var previewMockWindow = new Border
        {
            Background = s_white,
            Height = 126,
            Margin = new Thickness(14, 18, 14, 18),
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
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        previewMockWindow.Child = previewContent;

        var wallpaperBox = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Child = previewMockWindow
        };
        SettingsUiKit.RefreshWallpaperBrush(wallpaperBox, ThemeManager.ResolveIsDark(App.Current?.Config?.Personalization));

        var pillColor = SettingsUiKit.CreateMetaPill("#F59E0B", out var txtPillColor);
        var pillSpec = SettingsUiKit.CreateMetaPill("3px · 90%", out var txtPillSpec);
        var pillsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { pillColor, pillSpec }
        };

        var hintText = new TextBlock
        {
            Text = "拖动取色盘或点选下方色板实时预览",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = s_inkMuted
        };

        // 3×2 快捷预设色板（移至右侧预览区下方）
        var presetsGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 3; c++)
            presetsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 2; r++)
            presetsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var presets = SettingsUiKit.AccentColorPresets;

        var swatchButtons = new List<(string Hex, Button Btn)>();
        void UpdatePickerVisuals()
        {
            var pureHue = HsvToColor(curH, 1.0, 1.0);
            var curCol = HsvToColor(curH, curS, curV);
            svHueLayer.Background = new SolidColorBrush(pureHue);
            hueThumbFill.Background = new SolidColorBrush(pureHue);
            svThumbFill.Background = new SolidColorBrush(curCol);

            double svW = svHitArea.ActualWidth;
            double svH = svHitArea.ActualHeight;
            if (svW > 1 && svH > 1)
            {
                Canvas.SetLeft(svThumbOuter, Math.Clamp(curS * svW - 9, -2, svW - 16));
                Canvas.SetTop(svThumbOuter, Math.Clamp((1.0 - curV) * svH - 9, -2, svH - 16));
            }

            double hueW = hueHitArea.ActualWidth;
            double hueH = hueHitArea.ActualHeight;
            if (hueW > 1 && hueH > 1)
            {
                double t = Math.Clamp(curH / 359.99, 0.0, 1.0);
                Canvas.SetLeft(hueThumbOuter, Math.Clamp(t * hueW - 10, -2, hueW - 18));
                Canvas.SetTop(hueThumbOuter, (hueH - 20) * 0.5);
            }
        }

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

            hexPreviewDot.Background = new SolidColorBrush(Color.FromArgb(255, r, g, b));
            txtRgbReadout.Text = $"RGB {r}, {g}, {b}";
            previewMockWindow.CornerRadius = new CornerRadius(rad);
            txtPillColor.Text = normHex;
            previewMockWindow.BorderBrush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            previewMockWindow.BorderThickness = new Thickness(th);
            txtPillSpec.Text = $"{th}px · {op}%";
            UpdatePickerVisuals();
        }

        void ApplyHsvSelection()
        {
            var c = HsvToColor(curH, curS, curV);
            syncingColor = true;
            try
            {
                txtHex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            finally
            {
                syncingColor = false;
            }
            RefreshPreview();
        }

        bool draggingSv = false;
        void UpdateSvFromPoint(Windows.Foundation.Point pt)
        {
            if (svHitArea.ActualWidth <= 1 || svHitArea.ActualHeight <= 1) return;
            curS = Math.Clamp(pt.X / svHitArea.ActualWidth, 0.0, 1.0);
            curV = Math.Clamp(1.0 - (pt.Y / svHitArea.ActualHeight), 0.0, 1.0);
            ApplyHsvSelection();
        }
        svHitArea.PointerPressed += (_, e) =>
        {
            draggingSv = true;
            svHitArea.CapturePointer(e.Pointer);
            UpdateSvFromPoint(e.GetCurrentPoint(svHitArea).Position);
            e.Handled = true;
        };
        svHitArea.PointerMoved += (_, e) =>
        {
            if (!draggingSv) return;
            UpdateSvFromPoint(e.GetCurrentPoint(svHitArea).Position);
            e.Handled = true;
        };
        svHitArea.PointerReleased += (_, e) =>
        {
            if (!draggingSv) return;
            draggingSv = false;
            svHitArea.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        };
        svHitArea.PointerCanceled += (_, _) => draggingSv = false;
        svHitArea.PointerCaptureLost += (_, _) => draggingSv = false;
        svHitArea.SizeChanged += (_, _) => UpdatePickerVisuals();

        bool draggingHue = false;
        void UpdateHueFromPoint(Windows.Foundation.Point pt)
        {
            if (hueHitArea.ActualWidth <= 1) return;
            double t = Math.Clamp(pt.X / hueHitArea.ActualWidth, 0.0, 1.0);
            curH = t * 359.99;
            ApplyHsvSelection();
        }
        hueHitArea.PointerPressed += (_, e) =>
        {
            draggingHue = true;
            hueHitArea.CapturePointer(e.Pointer);
            UpdateHueFromPoint(e.GetCurrentPoint(hueHitArea).Position);
            e.Handled = true;
        };
        hueHitArea.PointerMoved += (_, e) =>
        {
            if (!draggingHue) return;
            UpdateHueFromPoint(e.GetCurrentPoint(hueHitArea).Position);
            e.Handled = true;
        };
        hueHitArea.PointerReleased += (_, e) =>
        {
            if (!draggingHue) return;
            draggingHue = false;
            hueHitArea.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        };
        hueHitArea.PointerCanceled += (_, _) => draggingHue = false;
        hueHitArea.PointerCaptureLost += (_, _) => draggingHue = false;
        hueHitArea.SizeChanged += (_, _) => UpdatePickerVisuals();

        for (int i = 0; i < presets.Length; i++)
        {
            var (nameZh, nameEn, hex) = presets[i];
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var swatchBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 0, 6, 0),
                Height = 30,
                CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
                BorderThickness = new Thickness(1)
            };
            SettingsUiKit.ApplyButtonStyle(swatchBtn, "RowActionButtonStyle");
            swatchBtn.Height = 30;
            swatchBtn.Padding = new Thickness(6, 0, 6, 0);
            swatchBtn.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
            AutomationProperties.SetName(swatchBtn, $"{LocalizationService.Tr(nameZh, nameEn)} {hex}");
            ToolTipService.SetToolTip(swatchBtn, hex);
            ToolTipService.SetPlacement(swatchBtn, PlacementMode.Bottom);
            InteractionMotionHelper.AttachTactilePressFeedback(swatchBtn, hoverScale: 1.0f, pressScale: 0.96f);

            var swRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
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
                Text = LocalizationService.Tr(nameZh, nameEn),
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = s_inkPrimary
            });
            swatchBtn.Content = swRow;
            swatchBtn.Click += (_, _) =>
            {
                syncingColor = true;
                try
                {
                    (curH, curS, curV) = RgbToHsv(r, g, b, fallbackHue: curH);
                    txtHex.Text = hex;
                }
                finally
                {
                    syncingColor = false;
                }
                RefreshPreview();
            };
            Grid.SetRow(swatchBtn, i / 3);
            Grid.SetColumn(swatchBtn, i % 3);
            presetsGrid.Children.Add(swatchBtn);
            swatchButtons.Add((hex, swatchBtn));
        }

        var rightCardStack = new StackPanel { Spacing = 10 };
        rightCardStack.Children.Add(wallpaperBox);
        rightCardStack.Children.Add(pillsRow);
        rightCardStack.Children.Add(hintText);
        rightCardStack.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 6, 0, 2),
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        });
        rightCardStack.Children.Add(SettingsUiKit.CreateFieldLabel("快捷预设色板"));
        rightCardStack.Children.Add(presetsGrid);

        var previewStage = new Border
        {
            Width = 256,
            CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = rightCardStack
        };
        Grid.SetColumn(previewStage, 1);
        bodyGrid.Children.Add(previewStage);

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Content = bodyGrid
        });

        txtHex.TextChanged += (_, _) =>
        {
            if (syncingColor) return;
            string raw = (txtHex.Text ?? "").Trim();
            string cleaned = raw.StartsWith('#') ? raw[1..] : raw;
            if (cleaned.Length == 6 && int.TryParse(cleaned, System.Globalization.NumberStyles.HexNumber, null, out _))
            {
                var (r, g, b) = PinBorderSettings.ParseRgb(raw);
                syncingColor = true;
                try
                {
                    (curH, curS, curV) = RgbToHsv(r, g, b, fallbackHue: curH);
                }
                finally
                {
                    syncingColor = false;
                }
            }
            RefreshPreview();
        };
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

    private static (double H, double S, double V) RgbToHsv(byte r, byte g, byte b, double fallbackHue)
    {
        double rf = r / 255.0;
        double gf = g / 255.0;
        double bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;

        double h = fallbackHue;
        if (delta > 0.0001)
        {
            if (Math.Abs(max - rf) < 0.0001)
                h = 60.0 * (((gf - bf) / delta) % 6.0);
            else if (Math.Abs(max - gf) < 0.0001)
                h = 60.0 * (((bf - rf) / delta) + 2.0);
            else
                h = 60.0 * (((rf - gf) / delta) + 4.0);
            if (h < 0) h += 360.0;
        }

        double s = max <= 0.0001 ? 0.0 : delta / max;
        return (h, s, max);
    }

    private static Color HsvToColor(double h, double s, double v)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        v = Math.Clamp(v, 0.0, 1.0);

        double c = v * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = v - c;

        (double rp, double gp, double bp) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromArgb(
            255,
            (byte)Math.Clamp((int)Math.Round((rp + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((gp + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((bp + m) * 255.0), 0, 255));
    }

    public static async Task<bool> ShowNotificationHubDialogAsync(
        XamlRoot xamlRoot,
        AppConfig config,
        Action<NotificationHubSettings>? onTestNotification)
    {
        var dlg = CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 696, minWidth: 600, maxWidth: 750, maxHeight: 720, xamlRoot: xamlRoot);
        double scrollMaxHeight = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 244, minHeight: 220, maxHeight: 476, maxDialogHeight: 720);

        var outerGrid = new Grid
        {
            Width = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 656, 460),
            RowSpacing = 10,
            Language = "zh-CN"
        };
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var tabMonitorBody = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(0, 2, 4, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Language = "zh-CN"
        };
        var tabAppearanceBody = new StackPanel
        {
            Spacing = 10,
            Padding = new Thickness(0, 2, 4, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Language = "zh-CN"
        };

        var tabBar = new SegmentedControlHost(
            [
                new SegmentedOption("监听与过滤"),
                new SegmentedOption("外观与位置")
            ],
            initialIndex: 0,
            compact: true,
            fixedWidth: 256);
        tabBar.Root.HorizontalAlignment = HorizontalAlignment.Left;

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
        AutomationProperties.SetName(btnHistory, LocalizationService.Tr("最近记录", "Recent History"));
        ToolTipService.SetToolTip(btnHistory, "查看本次运行收到的最近通知记录，支持一键回跳会话");
        ToolTipService.SetPlacement(btnHistory, PlacementMode.Bottom);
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
        AutomationProperties.SetName(btnTest, LocalizationService.Tr("发送测试通知", "Send Test Toast"));
        ToolTipService.SetToolTip(btnTest, "按当前页面调节好的大小、样式和位置立即弹出一条预览卡片");
        ToolTipService.SetPlacement(btnTest, PlacementMode.Bottom);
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
            rightControl: headerRightActions,
            bottomControl: tabBar.Root);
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
        tabMonitorBody.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 7, 12, 7),
            Child = diagText
        });

        // 卡片 1：监听来源与隐私（2x2 紧凑开关 + 扩展 IM 折叠区 + 可视化单条屏蔽管理）
        var (wxRow, tglWx, _) = SettingsUiKit.CreateToggleRow("监听微信消息", "支持新版 Weixin 4.2 视觉离线监听、Weixin 4.0 与旧版 WeChat", nh.EnableWeChat);
        var (qqRow, tglQq, _) = SettingsUiKit.CreateToggleRow("监听 QQ 消息", "支持 QQNT 与经典 QQ", nh.EnableQQ);
        var (wxTransRow, tglWxTrans, _) = SettingsUiKit.CreateToggleRow(
            "微信透明驻留（防漏消息）",
            "推荐开启；若个别显卡出现卡顿或点击无响应，可关闭改用常规隐藏",
            nh.UseTransparentUiaHideForWeChat);
        var (privRow, tglPrivacy, _) = SettingsUiKit.CreateToggleRow("隐私保护", "只显示“收到新消息”，隐藏联系人和内容", nh.PrivacyMode);
        var (fsRow, tglFullscreen, _) = SettingsUiKit.CreateToggleRow("全屏免打扰", "玩游戏或看全屏视频时自动静音不弹窗", nh.PauseInFullscreen);
        var (badgeSyncRow, tglSyncBadge, _) = SettingsUiKit.CreateToggleRow("联动边缘书签未读角标", "收到新消息时在对应贴边书签显示未读数字角标与悬停消息预览", nh.SyncBookmarkUnreadBadge);
        var (fsSumRow, tglFsSummary, _) = SettingsUiKit.CreateToggleRow("退出全屏时汇总提醒", "全屏游戏或观影结束后，自动合并提醒期间静默拦截的新消息", nh.ShowFullscreenSummaryOnExit);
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
                    Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
                    BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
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
                    Content = LocalizationService.Tr("取消屏蔽", "Unmute"),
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
            txtMutedCount.Text = LocalizationService.Tr(
                $"已屏蔽会话（{draftMutedSenders.Count} 个）",
                $"Muted Conversations ({draftMutedSenders.Count})");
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

        var extGrid = new Grid { ColumnSpacing = 18, RowSpacing = 10, Padding = new Thickness(0, 8, 0, 4) };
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

        var sourceGrid = new Grid { ColumnSpacing = 18, RowSpacing = 10 };
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 7; r++)
            sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(wxRow, 0); Grid.SetColumn(wxRow, 0);
        Grid.SetRow(qqRow, 0); Grid.SetColumn(qqRow, 1);
        Grid.SetRow(privRow, 1); Grid.SetColumn(privRow, 0);
        Grid.SetRow(fsRow, 1); Grid.SetColumn(fsRow, 1);
        Grid.SetRow(badgeSyncRow, 2); Grid.SetColumn(badgeSyncRow, 0);
        Grid.SetRow(fsSumRow, 2); Grid.SetColumn(fsSumRow, 1);
        Grid.SetRow(mentionRow, 3); Grid.SetColumn(mentionRow, 0);
        Grid.SetRow(mutedRow, 3); Grid.SetColumn(mutedRow, 1);
        Grid.SetRow(mutedListHost, 4); Grid.SetColumn(mutedListHost, 0); Grid.SetColumnSpan(mutedListHost, 2);
        Grid.SetRow(wxTransRow, 5); Grid.SetColumn(wxTransRow, 0); Grid.SetColumnSpan(wxTransRow, 2);
        Grid.SetRow(extExpander, 6); Grid.SetColumn(extExpander, 0); Grid.SetColumnSpan(extExpander, 2);
        sourceGrid.Children.Add(wxRow);
        sourceGrid.Children.Add(qqRow);
        sourceGrid.Children.Add(privRow);
        sourceGrid.Children.Add(fsRow);
        sourceGrid.Children.Add(badgeSyncRow);
        sourceGrid.Children.Add(fsSumRow);
        sourceGrid.Children.Add(mentionRow);
        sourceGrid.Children.Add(mutedRow);
        sourceGrid.Children.Add(mutedListHost);
        sourceGrid.Children.Add(wxTransRow);
        sourceGrid.Children.Add(extExpander);

        var sourceCard = SettingsUiKit.CreateCard("监听来源与隐私", sourceGrid, new Thickness(14, 12, 14, 12));
        tabMonitorBody.Children.Add(sourceCard);

        static Border CreateRowDivider() => new()
        {
            Height = 1,
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        };

        // 卡片 2：卡片外观与材质（右侧控件统一 296px 宽与 34px 高，行间增设细分隔与呼吸留白）
        var styleBody = new StackPanel { Spacing = 14 };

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
            fixedWidth: 296);
        segSize.SelectionChanged += idx =>
        {
            if (idx >= 0 && idx < sizeOrder.Length)
                selectedSize = sizeOrder[idx];
        };
        segSize.Root.VerticalAlignment = VerticalAlignment.Center;

        var sizeRow = new Grid { ColumnSpacing = 16 };
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sizeTextStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        sizeTextStack.Children.Add(new TextBlock
        {
            Text = "卡片大小",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        sizeTextStack.Children.Add(new TextBlock
        {
            Text = "调节弹窗宽高与字号比例，改完可点右上角测试预览",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 18,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(sizeTextStack, 0);
        Grid.SetColumn(segSize.Root, 1);
        sizeRow.Children.Add(sizeTextStack);
        sizeRow.Children.Add(segSize.Root);
        styleBody.Children.Add(sizeRow);
        styleBody.Children.Add(CreateRowDivider());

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
            fixedWidth: 296);
        segStyle.SelectionChanged += idx =>
        {
            if (idx >= 0 && idx < styleOrder.Length)
                selectedStyle = styleOrder[idx];
        };
        segStyle.Root.VerticalAlignment = VerticalAlignment.Center;

        var styleRow = new Grid { ColumnSpacing = 16 };
        styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var styleTextStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        styleTextStack.Children.Add(new TextBlock
        {
            Text = "卡片样式",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        styleTextStack.Children.Add(new TextBlock
        {
            Text = "切换亚克力通透、柔和磨砂或高对比纯色背景",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 18,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(styleTextStack, 0);
        Grid.SetColumn(segStyle.Root, 1);
        styleRow.Children.Add(styleTextStack);
        styleRow.Children.Add(segStyle.Root);
        styleBody.Children.Add(styleRow);
        styleBody.Children.Add(CreateRowDivider());

        var (opacityRow, sldOpacity, _, _) = SettingsUiKit.CreateSliderRow(
            "卡片不透明度", "调低更通透，调高文字更清晰（建议 85% ~ 95%）", 55, 100, 1, nh.OpacityPercent, v => $"{Math.Round(v):0}%");
        styleBody.Children.Add(opacityRow);

        var appearanceCard = SettingsUiKit.CreateCard("卡片外观与材质", styleBody, new Thickness(14, 12, 14, 12));
        tabAppearanceBody.Children.Add(appearanceCard);

        // 卡片 3：显示位置与行为（支持多显示器定位）
        var posBody = new StackPanel { Spacing = 14 };

        var monitors = NativeMethods.GetAllMonitorsInfo();
        var cmbMonitor = new ComboBox
        {
            Width = 296,
            Height = 34,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(cmbMonitor, LocalizationService.Tr("弹出目标显示器", "Target Monitor"));
        cmbMonitor.Items.Add(new ComboBoxItem { Content = "主显示器（默认）" });
        cmbMonitor.Items.Add(new ComboBoxItem { Content = "跟随当前鼠标所在显示器" });
        for (int mIdx = 0; mIdx < monitors.Count; mIdx++)
        {
            var m = monitors[mIdx];
            cmbMonitor.Items.Add(new ComboBoxItem
            {
                Content = LocalizationService.Tr(
                    $"指定屏幕 {mIdx + 1}（{(m.IsPrimary ? "主屏" : "副屏")} · {m.MonitorArea.Width}×{m.MonitorArea.Height}）",
                    $"Monitor {mIdx + 1} ({(m.IsPrimary ? "Primary" : "Secondary")} · {m.MonitorArea.Width}×{m.MonitorArea.Height})")
            });
        }
        cmbMonitor.SelectedIndex = nh.MonitorMode switch
        {
            NotificationMonitorMode.CursorMonitor => 1,
            NotificationMonitorMode.SpecificIndex when nh.MonitorIndex >= 0 && nh.MonitorIndex < monitors.Count => 2 + nh.MonitorIndex,
            _ => 0
        };

        var monitorRow = new Grid { ColumnSpacing = 16 };
        monitorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        monitorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var monitorTextStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        monitorTextStack.Children.Add(new TextBlock
        {
            Text = "弹出目标显示器",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        monitorTextStack.Children.Add(new TextBlock
        {
            Text = "多屏办公时可固定副屏或跟随鼠标所在屏幕",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 18,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(monitorTextStack, 0);
        Grid.SetColumn(cmbMonitor, 1);
        monitorRow.Children.Add(monitorTextStack);
        monitorRow.Children.Add(cmbMonitor);
        posBody.Children.Add(monitorRow);
        posBody.Children.Add(CreateRowDivider());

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
            fixedWidth: 296);
        segCorner.SelectionChanged += idx =>
        {
            if (idx >= 0 && idx < cornerOrder.Length)
                selectedCorner = cornerOrder[idx];
        };
        segCorner.Root.VerticalAlignment = VerticalAlignment.Center;

        var cornerHeader = new Grid { ColumnSpacing = 16 };
        cornerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cornerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cornerTextStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        cornerTextStack.Children.Add(new TextBlock
        {
            Text = "屏幕锚点位置",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        cornerTextStack.Children.Add(new TextBlock
        {
            Text = "默认右上角，顶部预留间距自动避开桌面时钟",
            FontFamily = SettingsUiKit.FontRegular,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 18,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });

        Grid.SetColumn(cornerTextStack, 0);
        Grid.SetColumn(segCorner.Root, 1);
        cornerHeader.Children.Add(cornerTextStack);
        cornerHeader.Children.Add(segCorner.Root);
        posBody.Children.Add(cornerHeader);
        posBody.Children.Add(CreateRowDivider());

        var (durRow, sldDuration, _, _) = SettingsUiKit.CreateSliderRow(
            "单条停留时长", "鼠标悬停卡片时自动暂停全部倒计时", 3, 15, 1, nh.DisplayDurationSeconds, v => LocalizationService.Tr($"{Math.Round(v):0}秒", $"{Math.Round(v):0}s"));
        var (maxRow, sldMaxCards, _, _) = SettingsUiKit.CreateSliderRow(
            "同时显示条数", "超出后自动淡出最早收到的通知", 1, 5, 1, nh.MaxVisibleCards, v => LocalizationService.Tr($"{Math.Round(v):0}条", $"{Math.Round(v):0}"));
        var (mxRow, sldMarginX, _, _) = SettingsUiKit.CreateSliderRow(
            "水平边缘距离", "距屏幕左/右工作区边缘像素", 0, 400, 2, nh.MarginRight, v => $"{Math.Round(v):0}px");
        var (myRow, sldMarginY, _, _) = SettingsUiKit.CreateSliderRow(
            "垂直边缘距离", "距屏幕顶/底工作区边缘像素", 0, 600, 2, nh.MarginTop, v => $"{Math.Round(v):0}px");

        var slidersGrid = new Grid { ColumnSpacing = 18, RowSpacing = 14 };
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

        var posCard = SettingsUiKit.CreateCard("显示位置与行为", posBody, new Thickness(14, 12, 14, 12));
        tabAppearanceBody.Children.Add(posCard);

        var tabMonitorScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Visibility = Visibility.Visible,
            Content = tabMonitorBody
        };
        var tabAppearanceScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Visibility = Visibility.Collapsed,
            Content = tabAppearanceBody
        };

        extExpander.Expanding += (_, _) =>
        {
            tabMonitorScroll.DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    tabMonitorScroll.UpdateLayout();
                    tabMonitorScroll.ChangeView(null, tabMonitorScroll.ScrollableHeight, null, disableAnimation: false);
                }
                catch { }
            });
        };

        var bodyHost = new Grid();
        bodyHost.Children.Add(tabMonitorScroll);
        bodyHost.Children.Add(tabAppearanceScroll);
        Grid.SetRow(bodyHost, 1);
        outerGrid.Children.Add(bodyHost);

        tabBar.SelectionChanged += idx =>
        {
            var activeScroll = idx == 0 ? tabMonitorScroll : tabAppearanceScroll;
            tabMonitorScroll.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            tabAppearanceScroll.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            InteractionMotionHelper.AnimateSectionReveal(activeScroll);
            if (LocalizationService.IsEnglish)
                LocalizationService.ApplyToVisualTree(activeScroll);
        };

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
                SyncBookmarkUnreadBadge = tglSyncBadge.IsOn,
                ShowFullscreenSummaryOnExit = tglFsSummary.IsOn,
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
        nh.SyncBookmarkUnreadBadge = finalCfg.SyncBookmarkUnreadBadge;
        nh.ShowFullscreenSummaryOnExit = finalCfg.ShowFullscreenSummaryOnExit;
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
