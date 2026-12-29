using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SteamEdgeHide.UIEffects;
using Windows.UI;

namespace SteamEdgeHide;

public static class UpdateDialog
{
    private enum DialogPhase
    {
        Checking,
        UpToDate,
        UpdateAvailable,
        Downloading,
        DevStagedDone,
        Error
    }

    public static async Task ShowAsync(XamlRoot xamlRoot, UpdateCheckResult? initialResult = null)
    {
        var cfg = App.Current.Config;
        var font = SettingsUiKit.FontRegular;
        var mediumFont = SettingsUiKit.FontMedium;

        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot, primaryText: "检查更新");
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 580, minWidth: 500, maxWidth: 620, maxHeight: 620, xamlRoot: xamlRoot);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 540, 400);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 180, minHeight: 200, maxHeight: 430, maxDialogHeight: 620);

        var statusPillText = new TextBlock
        {
            Text = UpdateService.CurrentVersionDisplay,
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = 11,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42)),
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusPill = new Border
        {
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Padding = new Thickness(10, 4, 10, 4),
            Child = statusPillText
        };

        var root = new StackPanel
        {
            Width = contentW,
            Spacing = 12,
            Language = "zh-CN"
        };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "软件更新与版本检测",
            $"当前版本 {UpdateService.CurrentVersionDisplay} · GitHub 官方开源发布源",
            rightControl: statusPill));

        // ── Main Content Panels (toggled by phase) ──
        var mainCardBody = new StackPanel { Spacing = 10 };

        // 1. Checking Panel
        var checkingPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Padding = new Thickness(0, 12, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        checkingPanel.Children.Add(new ProgressRing
        {
            Width = 22,
            Height = 22,
            IsActive = true,
            VerticalAlignment = VerticalAlignment.Center
        });
        checkingPanel.Children.Add(new TextBlock
        {
            Text = "正在连接 GitHub 获取最新版本信息...",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11)),
            VerticalAlignment = VerticalAlignment.Center
        });

        // 2. UpToDate Panel
        var upToDatePanel = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        var upToDateRow = new Grid { ColumnSpacing = 12 };
        upToDateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        upToDateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        upToDateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var okBadge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Background = ThemeManager.GetBrush("SectionBadgeBgBrush", Color.FromArgb(28, 16, 185, 129)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 15,
                Foreground = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 16, 185, 129)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(okBadge, 0);
        upToDateRow.Children.Add(okBadge);

        var okTexts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var okTitle = new TextBlock
        {
            Text = $"当前已是最新版本 ({UpdateService.CurrentVersionDisplay})",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.GroupTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        };
        var okSubtitle = new TextBlock
        {
            Text = "无需手动更新，所有功能均处于最新状态。",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        };
        okTexts.Children.Add(okTitle);
        okTexts.Children.Add(okSubtitle);
        Grid.SetColumn(okTexts, 1);
        upToDateRow.Children.Add(okTexts);

        var btnOpenReleasesOk = CreateLinkButton("GitHub Releases", UpdateService.ReleasesPageUrl);
        Grid.SetColumn(btnOpenReleasesOk, 2);
        upToDateRow.Children.Add(btnOpenReleasesOk);
        upToDatePanel.Children.Add(upToDateRow);

        // 3. UpdateAvailable / Downloading Panel
        var updatePanel = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };

        var verBanner = new Grid { ColumnSpacing = 10 };
        verBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        verBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var verTitleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var txtNewVerTitle = new TextBlock
        {
            Text = "发现新版本",
            FontFamily = mediumFont,
            Language = "zh-CN",
            FontSize = SettingsUiKit.GroupTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        };
        var txtNewVerMeta = new TextBlock
        {
            Text = "",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        };
        verTitleStack.Children.Add(txtNewVerTitle);
        verTitleStack.Children.Add(txtNewVerMeta);
        Grid.SetColumn(verTitleStack, 0);
        verBanner.Children.Add(verTitleStack);

        var btnOpenReleasePage = CreateLinkButton("查看发布页", UpdateService.ReleasesPageUrl);
        Grid.SetColumn(btnOpenReleasePage, 1);
        verBanner.Children.Add(btnOpenReleasePage);
        updatePanel.Children.Add(verBanner);

        var txtReleaseNotes = new TextBlock
        {
            Text = "",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            LineHeight = 19,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
        };
        var notesBox = new Border
        {
            Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new ScrollViewer
            {
                MaxHeight = 150,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = txtReleaseNotes
            }
        };
        updatePanel.Children.Add(notesBox);

        // Download channel selector
        var channelRow = new Grid { ColumnSpacing = 12 };
        channelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        channelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var channelTexts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        channelTexts.Children.Add(new TextBlock
        {
            Text = "下载线路",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        });
        channelTexts.Children.Add(new TextBlock
        {
            Text = "下载完成后将自动校验 SHA-256 完整性，安全无篡改",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        });
        Grid.SetColumn(channelTexts, 0);
        channelRow.Children.Add(channelTexts);

        var channelSeg = new SegmentedControlHost(
            [
                new SegmentedOption("GitHub 直连", Tooltip: "优先直连 GitHub 官方节点（自动适配系统代理）"),
                new SegmentedOption("国内加速镜像", Tooltip: "通过国内加速镜像下载，失败自动回退官方直连")
            ],
            initialIndex: cfg.Update.UseMirrorAccelerator ? 1 : 0,
            compact: true,
            fixedWidth: 224);
        var customMirrorRow = new Grid
        {
            ColumnSpacing = 10,
            Visibility = cfg.Update.UseMirrorAccelerator ? Visibility.Visible : Visibility.Collapsed
        };
        customMirrorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        customMirrorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lblCustomMirror = new TextBlock
        {
            Text = "自定义镜像前缀",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
        };
        var txtCustomMirror = new TextBox
        {
            Text = cfg.Update.CustomMirrorPrefix,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "可选：留空使用内置加速源，或填 https://your-gh-proxy.com/"
        };
        txtCustomMirror.TextChanged += (_, _) =>
        {
            cfg.Update.CustomMirrorPrefix = txtCustomMirror.Text;
            cfg.Update.Normalize();
            App.Current.SaveConfigInternal();
        };
        Grid.SetColumn(lblCustomMirror, 0);
        Grid.SetColumn(txtCustomMirror, 1);
        customMirrorRow.Children.Add(lblCustomMirror);
        customMirrorRow.Children.Add(txtCustomMirror);

        // 备用通道无官方 SHA-256 摘要时的显式风险确认栏
        bool unverifiedConfirmed = false;
        var unverifiedWarnPanel = new Border
        {
            Visibility = Visibility.Collapsed,
            CornerRadius = new CornerRadius(10),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 254, 243, 199)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(180, 217, 119, 6)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9)
        };
        var chkAcceptUnverified = new CheckBox
        {
            Content = "已知晓本次备用通道未提供官方 SHA-256 摘要，确认继续下载并覆盖更新（也可点右上角前往 GitHub Releases 手动核对）",
            FontSize = 11.5,
            IsChecked = false
        };
        chkAcceptUnverified.Checked += (_, _) => unverifiedConfirmed = true;
        chkAcceptUnverified.Unchecked += (_, _) => unverifiedConfirmed = false;
        unverifiedWarnPanel.Child = chkAcceptUnverified;

        channelSeg.SelectionChanged += idx =>
        {
            cfg.Update.UseMirrorAccelerator = idx == 1;
            customMirrorRow.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            App.Current.SaveConfigInternal();
        };
        Grid.SetColumn(channelSeg.Root, 1);
        channelRow.Children.Add(channelSeg.Root);
        updatePanel.Children.Add(channelRow);
        updatePanel.Children.Add(customMirrorRow);
        updatePanel.Children.Add(unverifiedWarnPanel);

        // Progress section (visible while downloading/extracting)
        var progressPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Height = 6
        };
        progressPanel.Children.Add(progressBar);

        var progressMetaGrid = new Grid { ColumnSpacing = 8 };
        progressMetaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressMetaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var txtProgressStage = new TextBlock
        {
            Text = LocalizationService.Tr("准备下载...", "Preparing download..."),
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
        };
        var txtProgressBytes = new TextBlock
        {
            Text = "",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        };
        Grid.SetColumn(txtProgressStage, 0);
        Grid.SetColumn(txtProgressBytes, 1);
        progressMetaGrid.Children.Add(txtProgressStage);
        progressMetaGrid.Children.Add(txtProgressBytes);
        progressPanel.Children.Add(progressMetaGrid);
        updatePanel.Children.Add(progressPanel);

        // Dev workspace staged banner
        var devStagedBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252)),
            BorderBrush = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var devStagedGrid = new Grid { ColumnSpacing = 10 };
        devStagedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        devStagedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var txtDevStaged = new TextBlock
        {
            Text = "已完成下载、SHA-256 校验与解压校验；检测到当前运行于源码开发目录，已自动跳过原地覆盖以保护源码。",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(txtDevStaged, 0);
        devStagedGrid.Children.Add(txtDevStaged);

        var btnOpenUpdatesFolder = new Button
        {
            Content = "打开下载目录",
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            FontFamily = font,
            Language = "zh-CN",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (Application.Current.Resources["RowActionButtonStyle"] is Style rowBtnStyle)
            btnOpenUpdatesFolder.Style = rowBtnStyle;
        string stagedDirToOpen = UpdateService.UpdatesRootDir;
        btnOpenUpdatesFolder.Click += (_, _) =>
        {
            try
            {
                if (Directory.Exists(stagedDirToOpen))
                    Process.Start(new ProcessStartInfo("explorer.exe", stagedDirToOpen) { UseShellExecute = true });
            }
            catch { }
        };
        Grid.SetColumn(btnOpenUpdatesFolder, 1);
        devStagedGrid.Children.Add(btnOpenUpdatesFolder);
        devStagedBanner.Child = devStagedGrid;
        updatePanel.Children.Add(devStagedBanner);

        // 4. Error Panel
        var errorPanel = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        var errBanner = new Border
        {
            Background = ThemeManager.GetBrush("DangerSurfaceBrush", Color.FromArgb(255, 254, 242, 242)),
            BorderBrush = ThemeManager.GetBrush("DangerBorderBrush", Color.FromArgb(255, 248, 180, 180)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var errRow = new Grid { ColumnSpacing = 8 };
        errRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        errRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var errIcon = new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 15,
            Foreground = ThemeManager.GetBrush("DangerTitleBrush", Color.FromArgb(255, 185, 28, 28)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0)
        };
        Grid.SetColumn(errIcon, 0);
        errRow.Children.Add(errIcon);

        var txtErrorDetail = new TextBlock
        {
            Text = "检查更新失败。",
            FontFamily = font,
            Language = "zh-CN",
            FontSize = SettingsUiKit.SubtextFontSize,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("DangerBodyBrush", Color.FromArgb(255, 127, 29, 29))
        };
        Grid.SetColumn(txtErrorDetail, 1);
        errRow.Children.Add(txtErrorDetail);
        errBanner.Child = errRow;
        errorPanel.Children.Add(errBanner);

        var errActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var btnErrUseMirror = new Button
        {
            Content = "切换国内加速并重试",
            Language = "zh-CN"
        };
        SettingsUiKit.ApplyButtonStyle(btnErrUseMirror, "TonalSoftButtonStyle");
        btnErrUseMirror.Height = 32;
        btnErrUseMirror.Padding = new Thickness(12, 0, 12, 0);
        btnErrUseMirror.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btnErrUseMirror.FontFamily = mediumFont;
        btnErrUseMirror.FontSize = 12;
        InteractionMotionHelper.AttachTactilePressFeedback(btnErrUseMirror, hoverScale: 1.0f, pressScale: 0.96f);

        var btnErrOpenBrowser = CreateLinkButton("浏览器手动下载", UpdateService.ReleasesPageUrl, height: 32);
        errActions.Children.Add(btnErrUseMirror);
        errActions.Children.Add(btnErrOpenBrowser);
        errorPanel.Children.Add(errActions);

        mainCardBody.Children.Add(checkingPanel);
        mainCardBody.Children.Add(upToDatePanel);
        mainCardBody.Children.Add(updatePanel);
        mainCardBody.Children.Add(errorPanel);

        var bodyStack = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 2, 8) };
        bodyStack.Children.Add(SettingsUiKit.CreateCard(null, mainCardBody));

        // ── Auto-Check Preference Card ──
        var autoCheckRow = SettingsUiKit.CreateToggleRow(
            "启动时自动静默检查更新",
            "每 24 小时在后台检查一次，发现新版本时仅在顶部栏显示徽章，不弹窗打扰",
            cfg.Update.AutoCheckOnStartup,
            enabled =>
            {
                cfg.Update.AutoCheckOnStartup = enabled;
                App.Current.SaveConfigInternal();
            });
        bodyStack.Children.Add(SettingsUiKit.CreateCard(null, autoCheckRow.Row, padding: new Thickness(16, 10, 16, 10)));

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Content = bodyStack
        });

        dlg.Content = root;

        // ── Dialog State Machine ──
        DialogPhase phase = DialogPhase.Checking;
        UpdateCheckResult? currentResult = initialResult;
        CancellationTokenSource? cts = null;
        string currentOpenUrl = UpdateService.ReleasesPageUrl;

        void SetPhase(DialogPhase next, string? errMsg = null)
        {
            phase = next;
            checkingPanel.Visibility = next == DialogPhase.Checking ? Visibility.Visible : Visibility.Collapsed;
            upToDatePanel.Visibility = next == DialogPhase.UpToDate ? Visibility.Visible : Visibility.Collapsed;
            updatePanel.Visibility = next is DialogPhase.UpdateAvailable or DialogPhase.Downloading or DialogPhase.DevStagedDone
                ? Visibility.Visible
                : Visibility.Collapsed;
            progressPanel.Visibility = next == DialogPhase.Downloading ? Visibility.Visible : Visibility.Collapsed;
            devStagedBanner.Visibility = next == DialogPhase.DevStagedDone ? Visibility.Visible : Visibility.Collapsed;
            errorPanel.Visibility = next == DialogPhase.Error ? Visibility.Visible : Visibility.Collapsed;
            channelRow.Visibility = next is DialogPhase.UpdateAvailable or DialogPhase.Downloading
                ? Visibility.Visible
                : Visibility.Collapsed;
            channelSeg.Root.IsHitTestVisible = next != DialogPhase.Downloading;
            channelSeg.Root.Opacity = next == DialogPhase.Downloading ? 0.55 : 1.0;

            switch (next)
            {
                case DialogPhase.Checking:
                    statusPillText.Text = LocalizationService.Tr("检测中...", "Checking...");
                    dlg.PrimaryButtonText = LocalizationService.Tr("检测中...", "Checking...");
                    dlg.IsPrimaryButtonEnabled = false;
                    dlg.SecondaryButtonText = string.Empty;
                    dlg.CloseButtonText = LocalizationService.Tr("关闭", "Close");
                    break;

                case DialogPhase.UpToDate:
                    statusPillText.Text = LocalizationService.Tr("已是最新", "Up to Date");
                    if (currentResult?.CheckedAtUtc is DateTimeOffset checkedAt)
                        okSubtitle.Text = LocalizationService.Tr(
                            $"上次检查：{checkedAt.ToLocalTime():yyyy-MM-dd HH:mm} · 当前已是最新发布版本。",
                            $"Last checked: {checkedAt.ToLocalTime():yyyy-MM-dd HH:mm} · You are on the latest release.");
                    dlg.PrimaryButtonText = LocalizationService.Tr("重新检查", "Check Again");
                    dlg.IsPrimaryButtonEnabled = true;
                    dlg.SecondaryButtonText = string.Empty;
                    dlg.CloseButtonText = LocalizationService.Tr("关闭", "Close");
                    break;

                case DialogPhase.UpdateAvailable:
                    var rel = currentResult?.LatestRelease;
                    statusPillText.Text = rel != null
                        ? LocalizationService.Tr($"新版 {rel.TagName}", $"New {rel.TagName}")
                        : LocalizationService.Tr("发现新版本", "Update Available");
                    if (rel != null)
                    {
                        currentOpenUrl = rel.HtmlUrl;
                        btnOpenReleasePage.Tag = rel.HtmlUrl;
                        txtNewVerTitle.Text = $"{UpdateService.CurrentVersionDisplay}  →  {rel.TagName}";
                        string sizeText = rel.AssetSizeBytes > 0
                            ? $"{rel.AssetSizeBytes / 1024.0 / 1024.0:F1} MB"
                            : LocalizationService.Tr("便携自包含包", "Portable Package");
                        string dateText = rel.PublishedAtUtc.HasValue
                            ? rel.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd")
                            : LocalizationService.Tr("最新发布", "Latest");
                        bool hasSha = !string.IsNullOrWhiteSpace(rel.ExpectedSha256);
                        string shaBadge = hasSha
                            ? LocalizationService.Tr(" · 支持 SHA-256 强制校验", " · SHA-256 Verified")
                            : LocalizationService.Tr(" · ⚠ 备用通道（无官方 SHA-256 摘要）", " · ⚠ Fallback feed (no official SHA-256)");
                        txtNewVerMeta.Text = LocalizationService.Tr(
                            $"发布于 {dateText} · {sizeText}{shaBadge}",
                            $"Released {dateText} · {sizeText}{shaBadge}");
                        txtReleaseNotes.Text = rel.ReleaseNotesFormatted;
                        unverifiedWarnPanel.Visibility = hasSha ? Visibility.Collapsed : Visibility.Visible;
                    }
                    dlg.PrimaryButtonText = LocalizationService.Tr("立即下载并更新", "Download & Update Now");
                    dlg.IsPrimaryButtonEnabled = true;
                    dlg.SecondaryButtonText = LocalizationService.Tr("跳过此版本", "Skip This Version");
                    dlg.CloseButtonText = LocalizationService.Tr("稍后", "Later");
                    break;

                case DialogPhase.Downloading:
                    statusPillText.Text = LocalizationService.Tr("正在更新", "Updating");
                    progressBar.Value = 0;
                    txtProgressStage.Text = LocalizationService.Tr("正在连接下载节点...", "Connecting to download server...");
                    txtProgressBytes.Text = "";
                    dlg.PrimaryButtonText = LocalizationService.Tr("正在准备更新...", "Preparing update...");
                    dlg.IsPrimaryButtonEnabled = false;
                    dlg.SecondaryButtonText = string.Empty;
                    dlg.CloseButtonText = LocalizationService.Tr("取消下载", "Cancel Download");
                    break;

                case DialogPhase.DevStagedDone:
                    statusPillText.Text = LocalizationService.Tr("校验通过", "Verified");
                    dlg.PrimaryButtonText = LocalizationService.Tr("重新检查", "Check Again");
                    dlg.IsPrimaryButtonEnabled = true;
                    dlg.SecondaryButtonText = string.Empty;
                    dlg.CloseButtonText = LocalizationService.Tr("关闭", "Close");
                    break;

                case DialogPhase.Error:
                    statusPillText.Text = LocalizationService.Tr("操作受阻", "Update Error");
                    txtErrorDetail.Text = string.IsNullOrWhiteSpace(errMsg)
                        ? LocalizationService.Tr("无法完成检查更新，请稍后重试。", "Could not check for updates. Please try again later.")
                        : errMsg;
                    btnErrUseMirror.Visibility = currentResult?.LatestRelease != null ? Visibility.Visible : Visibility.Collapsed;
                    dlg.PrimaryButtonText = LocalizationService.Tr("重试", "Retry");
                    dlg.IsPrimaryButtonEnabled = true;
                    dlg.SecondaryButtonText = string.Empty;
                    dlg.CloseButtonText = LocalizationService.Tr("关闭", "Close");
                    break;
            }

            // 每次动态切换按钮显隐后必须重刷 CommandSpace 列宽比例，否则 Checking 态被设为 0px 的「跳过此版本」按钮将不可见
            ThemeManager.RefreshDialogButtonsTheme(dlg);
        }

        async Task RunCheckAsync()
        {
            cts?.Cancel();
            cts?.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;

            SetPhase(DialogPhase.Checking);
            try
            {
                var res = await App.Current.Updater.CheckForUpdateAsync(token);
                if (token.IsCancellationRequested) return;

                currentResult = res;
                App.Current.PublishUpdateCheckResult(res);

                if (!res.Success)
                {
                    SetPhase(DialogPhase.Error, res.ErrorMessage);
                    return;
                }

                if (res.HasUpdate && res.LatestRelease != null)
                {
                    // 仅当远端发布了比已忽略版本更新的版本时才清除忽略标记，避免用户手动打开查看同一版本后红点重新亮起
                    if (!string.IsNullOrWhiteSpace(cfg.Update.IgnoredVersion) &&
                        !string.Equals(cfg.Update.IgnoredVersion, res.LatestRelease.TagName, StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.Update.IgnoredVersion = "";
                        App.Current.SaveConfigInternal();
                    }
                    SetPhase(DialogPhase.UpdateAvailable);
                }
                else
                {
                    SetPhase(DialogPhase.UpToDate);
                }
            }
            catch (OperationCanceledException)
            {
                // Dialog closed or re-triggered
            }
            catch (Exception ex)
            {
                SetPhase(DialogPhase.Error, ex.Message);
            }
        }

        async Task RunDownloadAndApplyAsync()
        {
            if (currentResult?.LatestRelease is not { } rel)
                return;

            cts?.Cancel();
            cts?.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;

            SetPhase(DialogPhase.Downloading);
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                progressBar.IsIndeterminate = p.Stage != UpdateProgressStage.Downloading && p.Percent <= 0;
                progressBar.Value = p.Percent;
                txtProgressStage.Text = p.Stage == UpdateProgressStage.Downloading && p.BytesPerSecond > 0
                    ? $"{p.StatusText} ({FormatSpeed(p.BytesPerSecond)})"
                    : p.StatusText;
                if (p.Stage == UpdateProgressStage.Downloading && p.BytesReceived > 0)
                {
                    string recv = $"{p.BytesReceived / 1024.0 / 1024.0:F1} MB";
                    string total = p.TotalBytes > 0 ? $" / {p.TotalBytes / 1024.0 / 1024.0:F1} MB" : "";
                    txtProgressBytes.Text = recv + total;
                }
                else
                {
                    txtProgressBytes.Text = "";
                }
            });

            try
            {
                cfg.Update.CustomMirrorPrefix = txtCustomMirror.Text;
                cfg.Update.Normalize();
                App.Current.SaveConfigInternal();

                var staged = await App.Current.Updater.DownloadAndStageAsync(
                    rel,
                    cfg.Update.UseMirrorAccelerator,
                    progress,
                    token,
                    cfg.Update.CustomMirrorPrefix);

                if (token.IsCancellationRequested) return;

                if (UpdateService.IsDevelopmentWorkspace)
                {
                    stagedDirToOpen = staged.StageRootDir;
                    SetPhase(DialogPhase.DevStagedDone);
                    return;
                }

                txtProgressStage.Text = LocalizationService.Tr("校验通过，正在重启完成更新...", "Verified, restarting to apply update...");
                await Task.Delay(250, token);

                if (!App.Current.Updater.LaunchUpdaterAndExit(staged, relaunchSilent: false, out string? launchErr))
                {
                    SetPhase(DialogPhase.Error, launchErr ?? LocalizationService.Tr("未能启动更新安装程序。", "Failed to launch the update installer."));
                }
            }
            catch (OperationCanceledException)
            {
                SetPhase(DialogPhase.UpdateAvailable);
            }
            catch (Exception ex)
            {
                SetPhase(DialogPhase.Error, ex.Message);
            }
        }

        btnErrUseMirror.Click += async (_, _) =>
        {
            cfg.Update.UseMirrorAccelerator = true;
            channelSeg.SetSelectedIndex(1);
            App.Current.SaveConfigInternal();
            if (currentResult?.LatestRelease != null)
                await RunDownloadAndApplyAsync();
            else
                await RunCheckAsync();
        };

        dlg.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (phase is DialogPhase.UpToDate or DialogPhase.Error or DialogPhase.DevStagedDone)
            {
                await RunCheckAsync();
            }
            else if (phase == DialogPhase.UpdateAvailable)
            {
                var relCheck = currentResult?.LatestRelease;
                if (relCheck != null && string.IsNullOrWhiteSpace(relCheck.ExpectedSha256) && !unverifiedConfirmed)
                {
                    unverifiedWarnPanel.Visibility = Visibility.Visible;
                    chkAcceptUnverified.Focus(FocusState.Programmatic);
                    return;
                }
                await RunDownloadAndApplyAsync();
            }
        };

        dlg.SecondaryButtonClick += (_, _) =>
        {
            if (phase == DialogPhase.UpdateAvailable && currentResult?.LatestRelease != null)
            {
                cfg.Update.IgnoredVersion = currentResult.LatestRelease.TagName;
                App.Current.SaveConfigInternal();
                App.Current.PublishUpdateCheckResult(currentResult);
            }
        };

        dlg.CloseButtonClick += (_, args) =>
        {
            if (phase == DialogPhase.Downloading)
            {
                args.Cancel = true;
                cts?.Cancel();
            }
        };

        dlg.Opened += async (_, _) =>
        {
            LocalizationService.ApplyToDialog(dlg);
            if (initialResult is { Success: true, HasUpdate: true, LatestRelease: not null })
            {
                SetPhase(DialogPhase.UpdateAvailable);
            }
            else
            {
                await RunCheckAsync();
            }
        };

        dlg.Closed += (_, _) =>
        {
            cts?.Cancel();
            cts?.Dispose();
            cts = null;
        };

        await dlg.ShowAsync();
    }

    private static Button CreateLinkButton(string label, string url, double height = 28)
    {
        var btn = new Button
        {
            Tag = url,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(btn, label);
        SettingsUiKit.ApplyButtonStyle(btn, "RowActionButtonStyle");
        btn.Height = height;
        btn.Padding = new Thickness(10, 0, 10, 0);
        btn.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
        btn.FontFamily = SettingsUiKit.FontRegular;
        btn.Language = "zh-CN";
        btn.FontSize = height >= 32 ? 12 : 11.5;
        InteractionMotionHelper.AttachTactilePressFeedback(btn, hoverScale: 1.0f, pressScale: 0.96f);

        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, IsHitTestVisible = false };
        content.Children.Add(new TextBlock { Text = label, FontSize = height >= 32 ? 12 : 11.5 });
        content.Children.Add(new FontIcon { Glyph = "\uE8A7", FontSize = 10 });
        btn.Content = content;

        btn.Click += (_, _) =>
        {
            if (btn.Tag is string targetUrl && !string.IsNullOrWhiteSpace(targetUrl))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true });
                }
                catch { }
            }
        };
        return btn;
    }

    private static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec >= 1024 * 1024)
            return $"{bytesPerSec / 1024.0 / 1024.0:F1} MB/s";
        if (bytesPerSec >= 1024)
            return $"{bytesPerSec / 1024.0:F0} KB/s";
        return $"{bytesPerSec:F0} B/s";
    }
}
