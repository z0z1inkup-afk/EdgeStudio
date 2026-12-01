using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    private static SolidColorBrush s_inkMuted => ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122));
    private static SolidColorBrush s_white => ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 255, 255, 255));
    private static SolidColorBrush s_subtleBg => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
    private static SolidColorBrush s_hoverCardBg => ThemeManager.GetBrush("HoverSurfaceBrush", Color.FromArgb(255, 250, 250, 250));
    private static SolidColorBrush s_hairline => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231));
    private static SolidColorBrush s_divider => ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 241, 242, 244));

    private static SolidColorBrush s_alertBg => ThemeManager.GetBrush("DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242));
    private static SolidColorBrush s_alertBorder => ThemeManager.GetBrush("DangerBorderBrush", Color.FromArgb(255, 252, 165, 165));
    private static SolidColorBrush s_alertTitle => ThemeManager.GetBrush("DangerTitleBrush", Color.FromArgb(255, 185, 28, 28));
    private static SolidColorBrush s_alertBody => ThemeManager.GetBrush("DangerBodyBrush", Color.FromArgb(255, 127, 29, 29));

    /// <summary>
    /// 展示首次启动使用教程、作者信息与防盗卖维权提示窗口。
    /// 返回 true 表示用户点击了「已知晓，之后不再显示」。
    /// </summary>
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, bool enforceCountdown)
    {
        var res = Application.Current.Resources;
        var font = res["EditorialFontFamily"] as FontFamily ?? new FontFamily("Microsoft YaHei");

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            FontFamily = font,
            Background = res["ModalGlassBrush"] as Brush ?? s_white,
            BorderBrush = res["HairlineBorderBrush"] as Brush ?? s_hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            DefaultButton = ContentDialogButton.Primary,
            Language = "zh-CN"
        };
        if (App.Current?.Config?.Personalization != null)
            ThemeManager.ApplyToDialog(dlg, App.Current.Config.Personalization);
        dlg.Resources["ContentDialogMaxWidth"] = 620.0;

        if (res["PrimaryInkButtonStyle"] is Style priStyle)
            dlg.PrimaryButtonStyle = priStyle;
        if (res["SecondarySoftButtonStyle"] is Style secStyle)
            dlg.CloseButtonStyle = secStyle;

        var root = new StackPanel
        {
            Width = 544,
            Spacing = 18,
            Padding = new Thickness(0, 2, 4, 2),
            Language = "zh-CN"
        };

        // ── 1. 顶部欢迎标题 ──
        var headerStack = new StackPanel { Spacing = 4 };
        headerStack.Children.Add(new TextBlock
        {
            Text = "欢迎使用 EdgeStudio · 快速上手与防盗卖声明",
            FontFamily = font,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = -15,
            Foreground = s_inkPrimary
        });
        headerStack.Children.Add(new TextBlock
        {
            Text = "现代极简桌面窗口贴边隐藏、单窗口置顶与系统托盘图标深度隐藏工作台",
            FontFamily = font,
            FontSize = 12,
            LineHeight = 18,
            Foreground = s_inkMuted
        });
        root.Children.Add(headerStack);

        // ── 2. 防盗卖与免费维权声明框（醒目红框，便于买家同屏截图退款） ──
        var alertCard = new Border
        {
            Background = s_alertBg,
            BorderBrush = s_alertBorder,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 14, 18, 14)
        };
        var alertStack = new StackPanel { Spacing = 6 };
        var alertTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        alertTitleRow.Children.Add(new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 15,
            Foreground = s_alertTitle,
            VerticalAlignment = VerticalAlignment.Center
        });
        alertTitleRow.Children.Add(new TextBlock
        {
            Text = "重要声明：本软件永久完全免费 · 严禁任何形式盗卖！",
            FontFamily = font,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = s_alertTitle,
            VerticalAlignment = VerticalAlignment.Center
        });
        alertStack.Children.Add(alertTitleRow);
        alertStack.Children.Add(new TextBlock
        {
            Text = $"本软件由作者 {AuthorName} 独立开发并永久免费公开分享，未授权任何个人、网店或平台收费售卖、付费代装或捆绑引流。",
            FontFamily = font,
            FontSize = 12,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_alertBody
        });
        alertStack.Children.Add(new TextBlock
        {
            Text = "【受骗维权提示】若你是通过闲鱼、淘宝、拼多多等渠道花钱购买获得本软件，说明你已遭遇无良商家盗卖！请直接截取当前窗口画面作为凭证，向交易平台申请全额退款并举报卖家！",
            FontFamily = font,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_alertTitle
        });
        alertCard.Child = alertStack;
        root.Children.Add(alertCard);

        // ── 3. 作者信息与官方 B 站主页卡 ──
        var authorCard = new Border
        {
            Background = s_subtleBg,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 14, 18, 14)
        };
        var authorGrid = new Grid { ColumnSpacing = 8 };
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        authorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var authorInfoStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        authorInfoStack.Children.Add(new TextBlock
        {
            Text = $"软件作者：{AuthorName}  ·  {UpdateService.CurrentVersionDisplay}",
            FontFamily = font,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkPrimary
        });
        authorInfoStack.Children.Add(new TextBlock
        {
            Text = $"B 站：{BilibiliSpaceUrl}",
            FontFamily = font,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
            Foreground = s_inkSecondary
        });
        Grid.SetColumn(authorInfoStack, 0);
        authorGrid.Children.Add(authorInfoStack);

        var btnCopyLink = new Button
        {
            Content = "复制",
            Height = 30,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            FontFamily = font,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (res["RowActionButtonStyle"] is Style copyStyle)
            btnCopyLink.Style = copyStyle;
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
            Height = 30,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            FontFamily = font,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (res["RowActionButtonStyle"] is Style ghStyle)
            btnOpenGitHub.Style = ghStyle;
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
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(8),
            Background = s_inkPrimary,
            Foreground = s_white,
            BorderBrush = s_inkPrimary,
            BorderThickness = new Thickness(1),
            FontFamily = font,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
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
        root.Children.Add(authorCard);

        // ── 4. 软件核心功能与快速上手教程 ──
        var guideSection = new StackPanel { Spacing = 10 };
        guideSection.Children.Add(new TextBlock
        {
            Text = "快速上手指南与核心功能",
            FontFamily = font,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkPrimary
        });

        guideSection.Children.Add(CreateGuideItem(
            font,
            "\uE8AB",
            "1. 任意窗口贴边自动隐藏",
            "在右侧「已绑定的软件规则」点击「浏览选择软件」，或在下方「活动桌面窗口」直接点击「+ 贴边」（也可按 Ctrl+Alt+B 绑定鼠标指向窗口）。窗口移至屏幕左/右/上边缘后自动收纳仅留窄边，鼠标移入屏幕边缘或按 Alt+S 立即丝滑唤出。"));

        guideSection.Children.Add(CreateGuideItem(
            font,
            "\uE718",
            "2. 单窗口钉在最前端 & 高亮穿透描边",
            "点击窗口右侧「钉在最前端」或按 Ctrl+Alt+T 可将任意窗口稳固置顶；在左侧「置顶窗口高亮描边」点击「描边」可自由定制颜色、粗细与圆角穿透外框。"));

        guideSection.Children.Add(CreateGuideItem(
            font,
            "\uED1A",
            "3. 第三方系统托盘图标深度隐藏",
            "在左侧「托盘图标深度隐藏」点击「管理」，勾选后台挂机软件即可将其图标从右下角任务栏与「显示隐藏图标」折叠框中彻底抹除（默认按 Ctrl+Alt+H 一键切换隐藏/恢复，支持设置密码或九宫格手势无痕保护）。",
            fallbackGlyph: "\uE890"));

        guideSection.Children.Add(CreateGuideItem(
            font,
            "\uE735",
            "4. 全屏游戏沉浸全隐 · 桌面双击 · 常用收藏",
            "开启「全屏游戏/视频时全部隐藏」后进入全屏游戏自动彻底隐藏贴边露边与任务栏；支持双击桌面壁纸空白处快捷唤出/收起；点击左侧任意设置前的星标 ☆ 即可将其置顶放到首位。"));

        root.Children.Add(guideSection);

        dlg.Content = new ScrollViewer
        {
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };

        // ── 5. 5 秒强制阅读倒计时与「之后不再显示」控制 ──
        DispatcherQueueTimer? countdownTimer = null;
        bool canClose = !enforceCountdown;
        int remaining = MandatoryReadSeconds;

        if (enforceCountdown)
        {
            dlg.PrimaryButtonText = $"请仔细阅读声明 ({remaining}s)";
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
                    dlg.PrimaryButtonText = $"请仔细阅读声明 ({remaining}s)";
                }
                else
                {
                    countdownTimer.Stop();
                    canClose = true;
                    dlg.PrimaryButtonText = "已知晓，之后不再显示";
                    dlg.CloseButtonText = "仅本次关闭";
                    dlg.IsPrimaryButtonEnabled = true;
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
            dlg.PrimaryButtonText = "已知晓，关闭教程";
            dlg.IsPrimaryButtonEnabled = true;
        }

        var result = await dlg.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    private static Border CreateGuideItem(
        FontFamily font,
        string glyph,
        string title,
        string description,
        string? fallbackGlyph = null)
    {
        var card = new Border
        {
            Background = s_hoverCardBg,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12)
        };

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBadge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = s_subtleBg,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
            Child = new FontIcon
            {
                Glyph = fallbackGlyph ?? glyph,
                FontSize = 13,
                Foreground = s_inkPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconBadge, 0);
        grid.Children.Add(iconBadge);

        var textStack = new StackPanel { Spacing = 2 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = font,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = s_inkPrimary
        });
        textStack.Children.Add(new TextBlock
        {
            Text = description,
            FontFamily = font,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        card.Child = grid;
        return card;
    }
}
