using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SteamEdgeHide.UIEffects;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace SteamEdgeHide;

public static class OnboardingDialog
{
    public const string AuthorName = "1inkup";
    public const string BilibiliSpaceUrl = "https://space.bilibili.com/482191845";
    private const int MandatoryReadSeconds = 5;

    private static SolidColorBrush s_inkPrimary => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_inkSecondary => ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
    private static SolidColorBrush s_inkMuted => ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
    private static SolidColorBrush s_white => ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
    private static SolidColorBrush s_subtleBg => ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));
    private static SolidColorBrush s_hoverCardBg => ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));
    private static SolidColorBrush s_cardSubtleBorder => ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
    private static SolidColorBrush s_hairline => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
    private static SolidColorBrush s_accent => ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
    private static SolidColorBrush s_tonalBg => ThemeManager.GetBrush("TonalBgBrush", Color.FromArgb(24, 37, 99, 235));

    private static SolidColorBrush s_alertBg => ThemeManager.GetBrush("DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
    private static SolidColorBrush s_alertBorder => ThemeManager.GetBrush("DangerBorderBrush", Color.FromArgb(255, 248, 180, 180));
    private static SolidColorBrush s_alertTitle => ThemeManager.GetBrush("DangerTitleBrush", Color.FromArgb(255, 185, 28, 28));
    private static SolidColorBrush s_alertBody => ThemeManager.GetBrush("DangerBodyBrush", Color.FromArgb(255, 127, 29, 29));

    /// <summary>
    /// 展示首次启动使用教程、实时外观选择、作者信息与防盗卖维权提示窗口。
    /// 返回 true 表示用户点击了「已知晓，之后不再显示」。
    /// </summary>
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, bool enforceCountdown)
    {
        var res = Application.Current.Resources;
        var font = SettingsUiKit.FontRegular;
        var mediumFont = SettingsUiKit.FontMedium;
        var personalization = App.Current.Config.Personalization;

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            FontFamily = font,
            Background = res["ModalGlassBrush"] as Brush ?? s_white,
            BorderBrush = res["HairlineBorderBrush"] as Brush ?? s_hairline,
            BorderThickness = new Thickness(1),
            DefaultButton = ContentDialogButton.Primary,
            Language = "zh-CN"
        };
        double scrollMaxHeight = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 196, minHeight: 180, maxHeight: 496, maxDialogHeight: 680);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 720, minWidth: 620, maxWidth: 760, maxHeight: 680, xamlRoot: xamlRoot);
        ThemeManager.ApplyToDialog(dlg, personalization);

        if (res["PrimaryInkButtonStyle"] is Style priStyle)
            dlg.PrimaryButtonStyle = priStyle;
        if (res["SecondarySoftButtonStyle"] is Style secStyle)
        {
            dlg.SecondaryButtonStyle = secStyle;
            dlg.CloseButtonStyle = secStyle;
        }

        var outerGrid = new Grid
        {
            Width = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 668, 460),
            RowSpacing = 10,
            Language = "zh-CN"
        };
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bodyStack = new StackPanel
        {
            Spacing = 10,
            Padding = new Thickness(0, 2, 2, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Language = "zh-CN"
        };

        // ── 1. 顶部欢迎标题（固定不随内容滚动） ──
        var headerStack = new StackPanel { Spacing = 3 };
        headerStack.Children.Add(new TextBlock
        {
            Text = "欢迎使用 EdgeStudio",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = 20,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        headerStack.Children.Add(new TextBlock
        {
            Text = "轻量级 Windows 窗口贴边隐藏、单窗口置顶与系统托盘隐身收纳工作台",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 12,
            LineHeight = 18,
            Foreground = s_inkMuted
        });
        Grid.SetRow(headerStack, 0);
        outerGrid.Children.Add(headerStack);

        // ── 2. 实时界面外观切换条（跟随设备 / 浅色 / 深色）──
        var themeGrid = new Grid { ColumnSpacing = 12 };
        themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var themeTexts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        themeTexts.Children.Add(new TextBlock
        {
            Text = "选择界面外观",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        themeTexts.Children.Add(new TextBlock
        {
            Text = "切换选项即可实时预览并同步应用到整个软件",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11.5,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(themeTexts, 0);
        themeGrid.Children.Add(themeTexts);

        var segTheme = new SegmentedControlHost(
            [
                new SegmentedOption("跟随设备", Tooltip: "随 Windows 系统浅/深色自动切换"),
                new SegmentedOption("浅色", Tooltip: "雾凇浅灰护眼浅色模式"),
                new SegmentedOption("深色", Tooltip: "沉稳低眩光深色模式")
            ],
            initialIndex: personalization.ThemeMode switch
            {
                AppThemeMode.Light => 1,
                AppThemeMode.Dark => 2,
                _ => 0
            },
            compact: true,
            fixedWidth: 236);
        segTheme.Root.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(segTheme.Root, 1);
        themeGrid.Children.Add(segTheme.Root);

        var themeCard = new Border
        {
            Background = s_subtleBg,
            BorderBrush = s_cardSubtleBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Child = themeGrid
        };
        bodyStack.Children.Add(themeCard);

        // ── 3. 防盗卖与免费维权声明框（保留醒目红框，便于买家同屏截图退款） ──
        var alertCard = new Border
        {
            Background = s_alertBg,
            BorderBrush = s_alertBorder,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 11)
        };
        var alertStack = new StackPanel { Spacing = 5 };
        var alertTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        alertTitleRow.Children.Add(new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 14,
            Foreground = s_alertTitle,
            VerticalAlignment = VerticalAlignment.Center
        });
        alertTitleRow.Children.Add(new TextBlock
        {
            Text = "重要声明：本软件永久完全免费 · 严禁任何形式盗卖！",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = s_alertTitle,
            VerticalAlignment = VerticalAlignment.Center
        });
        alertStack.Children.Add(alertTitleRow);
        alertStack.Children.Add(new TextBlock
        {
            Text = $"本软件由作者 {AuthorName} 独立开发并永久免费开源分享，未授权任何个人、网店或平台收费售卖、付费代装或捆绑引流。",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_alertBody
        });
        alertStack.Children.Add(new TextBlock
        {
            Text = "【受骗维权提示】若你是通过闲鱼、淘宝、拼多多等渠道花钱购买获得本软件，说明你已遭遇无良商家盗卖！请直接截取当前窗口画面作为凭证，向交易平台申请全额退款并举报卖家！",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_alertTitle
        });
        alertCard.Child = alertStack;
        bodyStack.Children.Add(alertCard);

        // ── 4. 三步快速上手 ──
        var stepsSection = new StackPanel { Spacing = 8 };
        stepsSection.Children.Add(new TextBlock
        {
            Text = "3 步快速上手",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });

        var stepsGrid = new Grid { ColumnSpacing = 10 };
        stepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stepsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var step1 = CreateStepCard(font, "01", "打开开关", "在主界面右侧找到软件并开启开关，或鼠标指向窗口按 Ctrl+Alt+B。");
        var step2 = CreateStepCard(font, "02", "拖到边缘", "把窗口拖向屏幕任意边缘松手，它会自动藏起来变成小书签。");
        var step3 = CreateStepCard(font, "03", "随点随用", "点击书签（或按 Alt+S）呼出窗口，点其他地方自动收起。");
        Grid.SetColumn(step1, 0);
        Grid.SetColumn(step2, 1);
        Grid.SetColumn(step3, 2);
        stepsGrid.Children.Add(step1);
        stepsGrid.Children.Add(step2);
        stepsGrid.Children.Add(step3);
        stepsSection.Children.Add(stepsGrid);
        bodyStack.Children.Add(stepsSection);

        // ── 5. 核心功能速览（2×2 结构化卡片） ──
        var featureSection = new StackPanel { Spacing = 8 };
        featureSection.Children.Add(new TextBlock
        {
            Text = "核心功能速览",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });

        var featureGrid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        featureGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        featureGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        featureGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        featureGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var f1 = CreateFeatureItem(
            font,
            "\uE8AB",
            "边缘书签",
            "Ctrl+左键 拖动换边，Shift+左键 调整顺序，滚轮切换窗口，中键或右键可临时钉住。");
        var f2 = CreateFeatureItem(
            font,
            "\uE890",
            "托盘隐身收纳",
            "勾选「隐藏系统托盘」后可将图标收到二级收纳盒；单击本软件托盘展开，双击打开主界面。");
        var f3 = CreateFeatureItem(
            font,
            "\uE718",
            "置顶与防丢失",
            "点击图钉或按 Ctrl+Alt+T 置顶窗口并高亮描边；全屏自动隐藏，异常退出自动还原全部窗口。");
        var f4 = CreateFeatureItem(
            font,
            "\uE765",
            "常用快捷键",
            "Alt+S 呼出/收起 · Ctrl+Alt+E 显隐主界面 · Ctrl+Alt+B 绑定窗口 · Ctrl+Alt+T 置顶窗口。");

        Grid.SetRow(f1, 0);
        Grid.SetColumn(f1, 0);
        Grid.SetRow(f2, 0);
        Grid.SetColumn(f2, 1);
        Grid.SetRow(f3, 1);
        Grid.SetColumn(f3, 0);
        Grid.SetRow(f4, 1);
        Grid.SetColumn(f4, 1);
        featureGrid.Children.Add(f1);
        featureGrid.Children.Add(f2);
        featureGrid.Children.Add(f3);
        featureGrid.Children.Add(f4);
        featureSection.Children.Add(featureGrid);
        bodyStack.Children.Add(featureSection);

        // ── 6. 作者信息与官方主页卡 ──
        var authorCard = new Border
        {
            Background = s_subtleBg,
            BorderBrush = s_cardSubtleBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 11)
        };
        var authorGrid = new Grid { ColumnSpacing = 8 };
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var authorInfoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        authorInfoStack.Children.Add(new TextBlock
        {
            Text = $"软件作者：{AuthorName}  ·  {UpdateService.CurrentVersionDisplay}",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        authorInfoStack.Children.Add(new TextBlock
        {
            Text = $"B 站主页：{BilibiliSpaceUrl}",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
            Foreground = s_inkSecondary
        });
        Grid.SetColumn(authorInfoStack, 0);
        authorGrid.Children.Add(authorInfoStack);

        var btnCopyLink = new Button
        {
            Content = "复制链接",
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(btnCopyLink, LocalizationService.Tr("复制 B 站主页链接", "Copy Bilibili Link"));
        SettingsUiKit.ApplyButtonStyle(btnCopyLink, "RowActionButtonStyle");
        btnCopyLink.Height = 32;
        btnCopyLink.Padding = new Thickness(10, 0, 10, 0);
        btnCopyLink.CornerRadius = new CornerRadius(8);
        btnCopyLink.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnCopyLink, hoverScale: 1.0f, pressScale: 0.96f);
        btnCopyLink.Click += (_, _) =>
        {
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(BilibiliSpaceUrl);
                Clipboard.SetContent(pkg);
                btnCopyLink.Content = "已复制";
            }
            catch
            {
                // Ignore clipboard errors
            }
        };
        Grid.SetColumn(btnCopyLink, 1);
        authorGrid.Children.Add(btnCopyLink);

        var btnOpenGitHub = new Button
        {
            Content = "GitHub",
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(btnOpenGitHub, "GitHub");
        SettingsUiKit.ApplyButtonStyle(btnOpenGitHub, "RowActionButtonStyle");
        btnOpenGitHub.Height = 32;
        btnOpenGitHub.Padding = new Thickness(10, 0, 10, 0);
        btnOpenGitHub.CornerRadius = new CornerRadius(8);
        btnOpenGitHub.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnOpenGitHub, hoverScale: 1.0f, pressScale: 0.96f);
        btnOpenGitHub.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(UpdateService.RepoUrl) { UseShellExecute = true });
            }
            catch
            {
                // Ignore shell launch errors
            }
        };
        Grid.SetColumn(btnOpenGitHub, 2);
        authorGrid.Children.Add(btnOpenGitHub);

        var btnOpenBili = new Button
        {
            Content = "B 站主页",
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(btnOpenBili, LocalizationService.Tr("打开 B 站主页", "Open Bilibili Page"));
        SettingsUiKit.ApplyButtonStyle(btnOpenBili, "TonalSoftButtonStyle");
        btnOpenBili.Height = 32;
        btnOpenBili.Padding = new Thickness(12, 0, 12, 0);
        btnOpenBili.CornerRadius = new CornerRadius(8);
        btnOpenBili.FontFamily = mediumFont;
        btnOpenBili.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnOpenBili, hoverScale: 1.0f, pressScale: 0.96f);
        btnOpenBili.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(BilibiliSpaceUrl) { UseShellExecute = true });
            }
            catch
            {
                // Ignore shell launch errors
            }
        };
        Grid.SetColumn(btnOpenBili, 3);
        authorGrid.Children.Add(btnOpenBili);

        authorCard.Child = authorGrid;
        bodyStack.Children.Add(authorCard);

        // 实时外观切换逻辑：立即同步本弹窗、主工作台与托盘浮窗，并自动保存
        segTheme.SelectionChanged += idx =>
        {
            var p = App.Current.Config.Personalization;
            p.ThemeMode = idx switch
            {
                1 => AppThemeMode.Light,
                2 => AppThemeMode.Dark,
                _ => AppThemeMode.System
            };

            App.Current.ApplyThemeSettings(p);
            ThemeManager.ApplyToDialog(dlg, p);
            ThemeManager.RefreshDialogButtonsTheme(dlg);
            dlg.Background = res["ModalGlassBrush"] as Brush ?? s_white;
            dlg.BorderBrush = s_hairline;
            segTheme.RefreshTheme();
            App.Current.SaveConfigInternal();
        };

        var bodyScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            Padding = new Thickness(0, 0, SettingsUiKit.DialogScrollRightPadding, 0),
            Content = bodyStack
        };
        Grid.SetRow(bodyScroll, 1);
        outerGrid.Children.Add(bodyScroll);

        dlg.Content = outerGrid;

        // ── 7. 5 秒强制阅读倒计时与「之后不再显示」控制 ──
        DispatcherQueueTimer? countdownTimer = null;
        bool canClose = !enforceCountdown;
        int remaining = MandatoryReadSeconds;

        if (enforceCountdown)
        {
            dlg.PrimaryButtonText = LocalizationService.Tr($"请仔细阅读声明 ({remaining}s)", $"Please Read Notice ({remaining}s)");
            dlg.IsPrimaryButtonEnabled = false;
            dlg.CloseButtonText = string.Empty;

            var dq = DispatcherQueue.GetForCurrentThread();
            countdownTimer = dq.CreateTimer();
            countdownTimer.Interval = TimeSpan.FromSeconds(1);
            countdownTimer.Tick += (_, _) =>
            {
                remaining--;
                if (remaining > 0)
                {
                    dlg.PrimaryButtonText = LocalizationService.Tr($"请仔细阅读声明 ({remaining}s)", $"Please Read Notice ({remaining}s)");
                }
                else
                {
                    countdownTimer.Stop();
                    canClose = true;
                    dlg.PrimaryButtonText = LocalizationService.Tr("已知晓，之后不再显示", "Got It, Don't Show Again");
                    dlg.CloseButtonText = LocalizationService.Tr("仅本次关闭", "Close for Now");
                    dlg.IsPrimaryButtonEnabled = true;
                    ThemeManager.RefreshDialogButtonsTheme(dlg);
                }
            };

            dlg.Opened += (_, _) => countdownTimer.Start();
            dlg.Closing += (_, args) =>
            {
                if (!canClose && App.Current?.IsExiting != true)
                {
                    args.Cancel = true;
                }
            };
            dlg.Closed += (_, _) => countdownTimer.Stop();
        }
        else
        {
            dlg.PrimaryButtonText = LocalizationService.Tr("已知晓，关闭教程", "Close Guide");
            dlg.IsPrimaryButtonEnabled = true;
        }

        LocalizationService.ApplyToDialog(dlg);
        var result = await dlg.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    private static Border CreateStepCard(FontFamily font, string stepNumber, string title, string description)
    {
        var stack = new StackPanel { Spacing = 5 };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        topRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1, 6, 1),
            Background = s_tonalBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = stepNumber,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 11,
                FontWeight = FontWeights.Normal,
                Foreground = s_accent
            }
        });
        topRow.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = 12.5,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(topRow);
        stack.Children.Add(new TextBlock
        {
            Text = description,
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });

        return new Border
        {
            Background = s_hoverCardBg,
            BorderBrush = s_cardSubtleBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack
        };
    }

    private static Border CreateFeatureItem(
        FontFamily font,
        string glyph,
        string title,
        string description)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBadge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 13,
                Foreground = s_inkPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconBadge, 0);
        grid.Children.Add(iconBadge);

        var textStack = new StackPanel { Spacing = 3 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = 12.5,
            FontWeight = FontWeights.Normal,
            Foreground = s_inkPrimary
        });
        textStack.Children.Add(new TextBlock
        {
            Text = description,
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        return new Border
        {
            Background = s_hoverCardBg,
            BorderBrush = s_cardSubtleBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Child = grid
        };
    }
}
