using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SteamEdgeHide.UIEffects;
using Windows.UI;

namespace SteamEdgeHide;

public static class PersonalizationDialogs
{
    public static async Task<bool> ShowPersonalizationDialogAsync(
        XamlRoot xamlRoot,
        AppConfig config,
        Action<PersonalizationSettings> applyLivePreview)
    {
        var snapshot = config.Personalization.Clone();
        var draft = config.Personalization.Clone();

        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 720, minWidth: 640, maxWidth: 780, maxHeight: 660, xamlRoot: xamlRoot);
        ThemeManager.ApplyToDialog(dlg, draft);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 680, 480);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 196, minHeight: 220, maxHeight: 464, maxDialogHeight: 660);
        var root = new StackPanel { Width = contentW, Spacing = 12, Padding = new Thickness(0, 0, 0, 2) };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "软件个性化与外观中心",
            "自定义工作台主题深浅、全局强调色、面板材质与透明度"));

        var bodyGrid = new Grid { ColumnSpacing = 20 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });

        // ── 左侧控制区 ──
        var leftStack = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 0, 8) };

        // 卡片 0：界面语言 / UI Language
        var langBody = new StackPanel { Spacing = 6 };
        langBody.Children.Add(SettingsUiKit.CreateFieldLabel("界面语言 / UI Language", "保存后立即全站生效，无需重启软件"));
        var segLang = new SegmentedControlHost(
            [
                new SegmentedOption("简体中文"),
                new SegmentedOption("English")
            ],
            initialIndex: draft.Language == AppLanguage.EnUs ? 1 : 0,
            compact: true);
        langBody.Children.Add(segLang.Root);
        leftStack.Children.Add(SettingsUiKit.CreateCard(null, langBody, padding: new Thickness(14, 10, 14, 10)));

        // 卡片 1：主题与色彩
        var themeColorBody = new StackPanel { Spacing = 10 };

        var themeModeGroup = new StackPanel { Spacing = 6 };
        themeModeGroup.Children.Add(SettingsUiKit.CreateFieldLabel("界面主题模式"));
        var segTheme = new SegmentedControlHost(
            [
                new SegmentedOption("跟随系统"),
                new SegmentedOption("浅色"),
                new SegmentedOption("深色")
            ],
            initialIndex: draft.ThemeMode switch
            {
                AppThemeMode.Light => 1,
                AppThemeMode.Dark => 2,
                _ => 0
            },
            compact: true);
        themeModeGroup.Children.Add(segTheme.Root);
        themeColorBody.Children.Add(themeModeGroup);

        ToggleSwitch? tglSysAccent = null;
        var (sysAccentRow, swSysAccent, _) = SettingsUiKit.CreateToggleRow(
            "跟随 Windows 系统强调色",
            "关闭后可选择下方预设或输入色值",
            draft.UseSystemAccent);
        tglSysAccent = swSysAccent;
        themeColorBody.Children.Add(sysAccentRow);

        var customAccentStack = new StackPanel { Spacing = 8 };
        // 3×2 等宽网格色卡，杜绝高 DPI 与 HarmonyOS Sans SC 下右侧裁切
        var swatchesGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 3; c++)
            swatchesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 2; r++)
            swatchesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var accentPresets = SettingsUiKit.AccentColorPresets;

        var txtAccentHex = new TextBox
        {
            Text = draft.AccentColorHex,
            Width = 112,
            Height = 32,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "#2563EB",
            VerticalAlignment = VerticalAlignment.Center
        };

        var swatchButtons = new List<(string Hex, Button Btn)>();
        for (int i = 0; i < accentPresets.Length; i++)
        {
            var (nameZh, nameEn, hex) = accentPresets[i];
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
                BorderThickness = new Thickness(1)
            };
            SettingsUiKit.ApplyButtonStyle(btn, "RowActionButtonStyle");
            btn.Height = 28;
            btn.Padding = new Thickness(8, 0, 8, 0);
            btn.CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius);
            AutomationProperties.SetName(btn, $"{LocalizationService.Tr(nameZh, nameEn)} {hex}");
            ToolTipService.SetToolTip(btn, hex);
            ToolTipService.SetPlacement(btn, PlacementMode.Bottom);
            InteractionMotionHelper.AttachTactilePressFeedback(btn, hoverScale: 1.0f, pressScale: 0.96f);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
            row.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(255, r, g, b)),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr(nameZh, nameEn),
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            btn.Content = row;
            btn.Click += (_, _) =>
            {
                tglSysAccent.IsOn = false;
                txtAccentHex.Text = hex;
            };
            Grid.SetRow(btn, i / 3);
            Grid.SetColumn(btn, i % 3);
            swatchesGrid.Children.Add(btn);
            swatchButtons.Add((hex, btn));
        }

        var hexRow = new Grid { ColumnSpacing = 10 };
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hexLbl = SettingsUiKit.CreateFieldLabel("自定义色值");
        Grid.SetColumn(hexLbl, 0);
        Grid.SetColumn(txtAccentHex, 1);
        txtAccentHex.HorizontalAlignment = HorizontalAlignment.Left;
        hexRow.Children.Add(hexLbl);
        hexRow.Children.Add(txtAccentHex);

        customAccentStack.Children.Add(swatchesGrid);
        customAccentStack.Children.Add(hexRow);
        themeColorBody.Children.Add(customAccentStack);
        leftStack.Children.Add(SettingsUiKit.CreateCard("主题与色彩", themeColorBody, padding: new Thickness(14, 11, 14, 11)));

        // 卡片 2：材质与透明度
        var matBody = new StackPanel { Spacing = 10 };
        var backdropGroup = new StackPanel { Spacing = 6 };
        backdropGroup.Children.Add(SettingsUiKit.CreateFieldLabel("窗口材质偏好"));
        var segBackdrop = new SegmentedControlHost(
            [
                new SegmentedOption("亚克力", Tooltip: "Windows 10/11 通用半透明磨砂材质"),
                new SegmentedOption("云母", Tooltip: ThemeManager.IsMicaSupported
                    ? "Windows 11 专属云母材质 (Mica)"
                    : "当前为 Windows 10，将自动降级为亚克力材质"),
                new SegmentedOption("极简纯色", Tooltip: "完全不透明纯色背景")
            ],
            initialIndex: draft.BackdropMode switch
            {
                AppBackdropMode.Mica => 1,
                AppBackdropMode.Solid => 2,
                _ => 0
            },
            compact: true);
        backdropGroup.Children.Add(segBackdrop.Root);
        matBody.Children.Add(backdropGroup);

        var (opacityRow, sldOpacity, _, _) = SettingsUiKit.CreateSliderRow(
            "面板不透明度",
            null,
            60,
            100,
            1,
            draft.PanelOpacityPercent,
            v => $"{Math.Round(v):0}%");
        matBody.Children.Add(opacityRow);

        leftStack.Children.Add(SettingsUiKit.CreateCard("材质与透明度", matBody, padding: new Thickness(14, 11, 14, 11)));
        Grid.SetColumn(leftStack, 0);
        bodyGrid.Children.Add(leftStack);

        // ── 右侧固定 248px 实时预览舞台（含桌面色斑层以区分亚克力/云母/纯色） ──
        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 14, 14, 14),
            Margin = new Thickness(8, 20, 8, 20)
        };
        var previewStack = new StackPanel { Spacing = 12 };

        var previewHeader = new StackPanel { Spacing = 2 };
        var txtPreviewTitle = new TextBlock
        {
            Text = "EdgeStudio 工作台",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = 14,
            FontWeight = FontWeights.Normal
        };
        var txtPreviewSub = new TextBlock
        {
            Text = "实时预览当前主题与强调色搭配",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        previewHeader.Children.Add(txtPreviewTitle);
        previewHeader.Children.Add(txtPreviewSub);
        previewStack.Children.Add(previewHeader);

        var previewMockBar = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 0, 10, 0)
        };
        var txtMockItem = new TextBlock
        {
            Text = "贴边窗口示例 · 已启用",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        previewMockBar.Child = txtMockItem;
        previewStack.Children.Add(previewMockBar);

        var previewBtn = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var txtPreviewBtn = new TextBlock
        {
            Text = "主按钮示例",
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        previewBtn.Child = txtPreviewBtn;
        previewStack.Children.Add(previewBtn);
        previewCard.Child = previewStack;

        // 模拟彩色桌面壁纸光斑层，让预览台直观区分亚克力透底、云母色温融合与纯色遮挡
        var wallpaperOrbsCanvas = new Canvas
        {
            Width = 222,
            Height = 180,
            IsHitTestVisible = false
        };
        var orbPrimary = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 110, Height = 110 };
        Canvas.SetLeft(orbPrimary, -16);
        Canvas.SetTop(orbPrimary, -12);
        var orbSecondary = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 96, Height = 96 };
        Canvas.SetLeft(orbSecondary, 132);
        Canvas.SetTop(orbSecondary, 88);
        wallpaperOrbsCanvas.Children.Add(orbPrimary);
        wallpaperOrbsCanvas.Children.Add(orbSecondary);

        var stageHost = new Grid();
        stageHost.Children.Add(wallpaperOrbsCanvas);
        stageHost.Children.Add(previewCard);

        var pillTheme = SettingsUiKit.CreateMetaPill("浅色主题", out var txtPillTheme);
        var pillMaterial = SettingsUiKit.CreateMetaPill("Acrylic 88%", out var txtPillMaterial);
        var previewStage = SettingsUiKit.CreateDesktopPreviewStage(
            248,
            stageHost,
            [pillTheme, pillMaterial],
            "修改参数时主工作台同步实时预览，取消将完整还原",
            out var wallpaperBox);
        previewStage.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetColumn(previewStage, 1);
        bodyGrid.Children.Add(previewStage);

        var bodyScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Content = bodyGrid
        };
        root.Children.Add(bodyScroll);

        void SyncDraftAndPreview()
        {
            draft.Language = segLang.SelectedIndex == 1 ? AppLanguage.EnUs : AppLanguage.ZhCn;
            draft.ThemeMode = segTheme.SelectedIndex switch
            {
                1 => AppThemeMode.Light,
                2 => AppThemeMode.Dark,
                _ => AppThemeMode.System
            };
            draft.UseSystemAccent = tglSysAccent.IsOn;
            draft.AccentColorHex = PinBorderSettings.NormalizeHexColor(txtAccentHex.Text, draft.AccentColorHex);
            draft.BackdropMode = segBackdrop.SelectedIndex switch
            {
                1 => AppBackdropMode.Mica,
                2 => AppBackdropMode.Solid,
                _ => AppBackdropMode.Acrylic
            };
            draft.PanelOpacityPercent = Math.Clamp((int)Math.Round(sldOpacity.Value), 60, 100);

            txtAccentHex.IsEnabled = !draft.UseSystemAccent;
            swatchesGrid.Opacity = draft.UseSystemAccent ? 0.65 : 1.0;
            sldOpacity.IsEnabled = draft.BackdropMode != AppBackdropMode.Solid;

            ThemeManager.ApplyToDialog(dlg, draft);
            applyLivePreview(draft);
            ThemeManager.RefreshDialogButtonsTheme(dlg);

            var accentBrush = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
            var hairlineBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
            var cardSurfBrush = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
            foreach (var (hex, btn) in swatchButtons)
            {
                bool active = !draft.UseSystemAccent &&
                              string.Equals(draft.AccentColorHex, hex, StringComparison.OrdinalIgnoreCase);
                btn.Background = cardSurfBrush;
                btn.BorderBrush = active ? accentBrush : hairlineBrush;
                btn.BorderThickness = new Thickness(active ? 1.5 : 1);
            }

            bool dark = ThemeManager.ResolveIsDark(draft);
            var (ar, ag, ab) = ThemeManager.ResolveAccentRgb(draft);
            var (tr, tg, tb) = AppIconColorExtractor.ResolveReadableTextColor(ar, ag, ab);

            SettingsUiKit.RefreshWallpaperBrush(wallpaperBox, dark);
            segLang.RefreshTheme();
            segTheme.RefreshTheme();
            segBackdrop.RefreshTheme();

            // 更新壁纸色斑层，确保亚克力透底与云母漫反射在预览台肉眼清晰可辨
            orbPrimary.Fill = new SolidColorBrush(Color.FromArgb(dark ? (byte)130 : (byte)115, ar, ag, ab));
            orbSecondary.Fill = new SolidColorBrush(dark
                ? Color.FromArgb(110, 56, 189, 248)
                : Color.FromArgb(100, 99, 102, 241));

            double matT = Math.Clamp((draft.PanelOpacityPercent - 60) / 40.0, 0.0, 1.0);
            if (draft.BackdropMode == AppBackdropMode.Solid)
            {
                previewCard.Background = new SolidColorBrush(dark
                    ? Color.FromArgb(255, 27, 32, 29)
                    : Color.FromArgb(255, 249, 250, 252));
                previewCard.BorderBrush = new SolidColorBrush(dark
                    ? Color.FromArgb(255, 61, 71, 66)
                    : Color.FromArgb(255, 201, 211, 223));
            }
            else if (draft.BackdropMode == AppBackdropMode.Mica && ThemeManager.IsMicaSupported)
            {
                byte micaAlpha = (byte)Math.Round(186 + matT * 44);
                byte rBase = dark ? (byte)26 : (byte)238;
                byte gBase = dark ? (byte)32 : (byte)242;
                byte bBase = dark ? (byte)36 : (byte)248;
                byte rMix = (byte)Math.Clamp((int)Math.Round(rBase * 0.86 + ar * 0.14), 0, 255);
                byte gMix = (byte)Math.Clamp((int)Math.Round(gBase * 0.86 + ag * 0.14), 0, 255);
                byte bMix = (byte)Math.Clamp((int)Math.Round(bBase * 0.86 + ab * 0.14), 0, 255);
                previewCard.Background = new SolidColorBrush(Color.FromArgb(micaAlpha, rMix, gMix, bMix));
                previewCard.BorderBrush = new SolidColorBrush(dark
                    ? Color.FromArgb(200, 74, 85, 80)
                    : Color.FromArgb(200, 196, 206, 220));
            }
            else
            {
                byte acrylicAlpha = (byte)Math.Round(100 + matT * 95);
                previewCard.Background = new SolidColorBrush(dark
                    ? Color.FromArgb(acrylicAlpha, 27, 32, 29)
                    : Color.FromArgb(acrylicAlpha, 249, 250, 252));
                previewCard.BorderBrush = new SolidColorBrush(dark
                    ? Color.FromArgb(165, 255, 255, 255)
                    : Color.FromArgb(215, 255, 255, 255));
            }

            txtPreviewTitle.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 244, 244, 245)
                : Color.FromArgb(255, 9, 9, 11));
            txtPreviewSub.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 161, 161, 170)
                : Color.FromArgb(255, 90, 99, 112));
            previewMockBar.Background = new SolidColorBrush(dark
                ? Color.FromArgb(215, 35, 41, 37)
                : Color.FromArgb(215, 235, 240, 245));
            txtMockItem.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 212, 212, 216)
                : Color.FromArgb(255, 39, 39, 42));

            txtPillTheme.Text = dark
                ? LocalizationService.Tr("深色主题", "Dark Theme")
                : LocalizationService.Tr("浅色主题", "Light Theme");
            txtPillMaterial.Text = draft.BackdropMode switch
            {
                AppBackdropMode.Mica => ThemeManager.IsMicaSupported
                    ? $"Mica {draft.PanelOpacityPercent}%"
                    : LocalizationService.Tr($"Acrylic 降级 {draft.PanelOpacityPercent}%", $"Acrylic Fallback {draft.PanelOpacityPercent}%"),
                AppBackdropMode.Solid => LocalizationService.Tr("极简纯色", "Solid"),
                _ => $"Acrylic {draft.PanelOpacityPercent}%"
            };

            previewBtn.Background = new SolidColorBrush(Color.FromArgb(255, ar, ag, ab));
            txtPreviewBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, tr, tg, tb));
        }

        segLang.SelectionChanged += _ =>
        {
            draft.Language = segLang.SelectedIndex == 1 ? AppLanguage.EnUs : AppLanguage.ZhCn;
            LocalizationService.SetLanguage(draft.Language, raiseEvent: true);
            SyncDraftAndPreview();
            LocalizationService.ApplyToDialog(dlg);
        };
        segTheme.SelectionChanged += _ => SyncDraftAndPreview();
        tglSysAccent.Toggled += (_, _) => SyncDraftAndPreview();
        txtAccentHex.TextChanged += (_, _) => SyncDraftAndPreview();
        segBackdrop.SelectionChanged += _ => SyncDraftAndPreview();
        sldOpacity.ValueChanged += (_, _) => SyncDraftAndPreview();
        SyncDraftAndPreview();

        dlg.Content = root;
        LocalizationService.ApplyToDialog(dlg);

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
        {
            config.Personalization = snapshot;
            LocalizationService.SetLanguage(snapshot.Language, raiseEvent: true);
            applyLivePreview(snapshot);
            return false;
        }

        draft.Normalize();
        config.Personalization = draft;
        LocalizationService.SetLanguage(draft.Language, raiseEvent: true);
        applyLivePreview(draft);
        return true;
    }

    public static async Task<bool> ShowBookmarkSettingsDialogAsync(
        XamlRoot xamlRoot,
        AppConfig config,
        Action<bool>? onTopmostPreviewChanged = null,
        int initialTabIndex = 0,
        bool scrollToQuickPanel = false)
    {
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot);
        dlg.PrimaryButtonText = "保存并应用";
        dlg.SecondaryButtonText = "重置默认";
        dlg.CloseButtonText = "取消";
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 772, minWidth: 680, maxWidth: 820, maxHeight: 680, xamlRoot: xamlRoot);
        ThemeManager.ApplyToDialog(dlg, config.Personalization);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 732, 500);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 196, minHeight: 220, maxHeight: 484, maxDialogHeight: 680);
        var root = new StackPanel { Width = contentW, Spacing = 12 };

        var tabBar = new SegmentedControlHost(
            [
                new SegmentedOption("书签外观"),
                new SegmentedOption("触发与交互")
            ],
            initialIndex: Math.Clamp(initialTabIndex, 0, 1),
            compact: true,
            fixedWidth: 216);

        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "边缘书签设置",
            "定制书签视觉形态、零摩擦触发方式与多窗 MiniDock 底座",
            rightControl: tabBar.Root));

        bool initialTopmost = config.Bookmark.IsBookmarkTopmost;
        bool resetClicked = false;
        var styleEditor = new BookmarkStyleEditorControl(
            config.Bookmark.DefaultStyle,
            config.Personalization,
            previewAppName: "微信 (Weixin)",
            sampleAppColor: (7, 193, 96),
            initialIsTopmost: initialTopmost,
            detachPanelsForHost: true,
            initialLuminousDisplayMode: config.Bookmark.LuminousDisplayMode,
            initialAnchorMode: config.Bookmark.BookmarkAnchorMode);

        // ── Tab 1：书签外观（左侧控制区补足右侧 16px 滚动安全边距，确保与滚动条清晰分隔）──
        var tabAppearanceScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Visibility = initialTabIndex == 1 ? Visibility.Collapsed : Visibility.Visible,
            Content = styleEditor.LeftPanel
        };

        // ── Tab 2：触发与交互（左侧布局）──
        var tabTriggerLeft = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 2, 10) };

        BookmarkTriggerMode selectedTrigger = config.Bookmark.TriggerMode;
        BookmarkTriggerMode? hoveredTrigger = null;
        var triggerCards = new List<(BookmarkTriggerMode Mode, InteractiveBorder Card, TextBlock Title)>();
        var triggerGrid = new Grid { ColumnSpacing = 8 };
        triggerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        triggerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var triggerDefs = new (BookmarkTriggerMode Mode, string Name, string Desc)[]
        {
            (BookmarkTriggerMode.ClickAutoHide, "点击", "点击书签唤出窗口\n切到其他窗口自动藏回"),
            (BookmarkTriggerMode.HoverClassic, "悬停", "鼠标悬停自动唤出\n移开后自动藏回")
        };

        var (delayRow, sldDelay, _, _) = SettingsUiKit.CreateSliderRow(
            "悬停防误触延迟",
            null,
            0, 800, 10,
            config.Bookmark.HoverDelayMs,
            v => $"{Math.Round(v):0}ms",
            valueWidth: 44);
        delayRow.Visibility = selectedTrigger == BookmarkTriggerMode.HoverClassic ? Visibility.Visible : Visibility.Collapsed;

        void RefreshTriggerCards()
        {
            var accent = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
            var subtleBorder = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
            var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            var subtle = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
            var hoverBg = ThemeManager.GetBrush("TileHoverBgBrush", Color.FromArgb(255, 238, 243, 248));
            var accentTint = ThemeManager.GetBrush("TonalBgBrush", Color.FromArgb(26, 37, 99, 235));

            foreach (var (mode, card, titleTb) in triggerCards)
            {
                bool sel = mode == selectedTrigger;
                bool hov = hoveredTrigger == mode;
                card.BorderBrush = sel ? accent : (hov ? subtleBorder : transparent);
                card.BorderThickness = new Thickness(sel ? 1.5 : 1);
                card.Background = sel ? accentTint : (hov ? hoverBg : subtle);
                titleTb.FontFamily = sel ? SettingsUiKit.FontMedium : SettingsUiKit.FontRegular;
                titleTb.FontWeight = FontWeights.Normal;
            }
            delayRow.Visibility = selectedTrigger == BookmarkTriggerMode.HoverClassic ? Visibility.Visible : Visibility.Collapsed;
        }

        for (int i = 0; i < triggerDefs.Length; i++)
        {
            var (mode, name, desc) = triggerDefs[i];
            var tbName = new TextBlock
            {
                Text = name,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11)),
                IsHitTestVisible = false
            };
            var tbDesc = new TextBlock
            {
                Text = desc,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112)),
                IsHitTestVisible = false
            };
            var card = new InteractiveBorder
            {
                CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
                Padding = new Thickness(10, 9, 10, 9),
                BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) },
                Child = new StackPanel { Spacing = 4, IsHitTestVisible = false, Children = { tbName, tbDesc } }
            };
            InteractionMotionHelper.AttachTactilePressFeedback(card, hoverScale: 1.0f, pressScale: 0.975f);
            card.PointerEntered += (_, _) => { hoveredTrigger = mode; RefreshTriggerCards(); };
            card.PointerExited += (_, _) => { if (hoveredTrigger == mode) hoveredTrigger = null; RefreshTriggerCards(); };
            card.PointerCanceled += (_, _) => { if (hoveredTrigger == mode) hoveredTrigger = null; RefreshTriggerCards(); };
            card.PointerPressed += (_, _) =>
            {
                selectedTrigger = mode;
                RefreshTriggerCards();
            };
            Grid.SetColumn(card, i);
            triggerGrid.Children.Add(card);
            triggerCards.Add((mode, card, tbName));
        }
        RefreshTriggerCards();

        var trigWrap = new StackPanel { Spacing = 8 };
        trigWrap.Children.Add(SettingsUiKit.CreateFieldLabel("触发方式"));
        trigWrap.Children.Add(triggerGrid);
        trigWrap.Children.Add(delayRow);
        tabTriggerLeft.Children.Add(trigWrap);

        string slotMods = HotkeyManager.NormalizeModifiersString(config.Bookmark.SlotHotkeyModifiers);

        var (wheelRow, tglWheelSwitch, _) = SettingsUiKit.CreateToggleRow(
            "底座滚轮切窗", "悬停多窗底座上下滚动快速轮换", config.Bookmark.EnableEdgeWheelSwitch);
        var (slotRow, tglSlotHotkeys, _) = SettingsUiKit.CreateToggleRow(
            LocalizationService.Tr($"{slotMods}+1~0 槽位热键", $"{slotMods}+1~0 Slot Hotkeys"),
            "按住窥视 · 短按锁定切换前 10 个软件",
            config.Bookmark.EnableSlotHotkeys);
        var slotTitleTb = ((slotRow.Children[0] as StackPanel)?.Children[0] as TextBlock);

        // 槽位热键前置修饰键自定义条（仅修改前置修饰键，数字 1~0 固定）
        var txtSlotMod = new TextBox
        {
            IsReadOnly = true,
            TextAlignment = TextAlignment.Center,
            Text = $"{slotMods} + 1~0",
            Width = 148,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Language = "zh-CN"
        };
        txtSlotMod.GotFocus += (_, _) => txtSlotMod.Text = LocalizationService.Tr("请按修饰键 (如 Ctrl+Alt)...", "Hold modifiers (e.g. Ctrl+Alt)...");
        txtSlotMod.LostFocus += (_, _) => txtSlotMod.Text = $"{slotMods} + 1~0";
        txtSlotMod.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            uint mods = 0;
            if (NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL)) mods |= NativeMethods.MOD_CONTROL;
            if (NativeMethods.IsKeyDown(NativeMethods.VK_MENU)) mods |= NativeMethods.MOD_ALT;
            if (NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)) mods |= NativeMethods.MOD_SHIFT;
            if (NativeMethods.IsKeyDown(NativeMethods.VK_LWIN) || NativeMethods.IsKeyDown(NativeMethods.VK_RWIN)) mods |= NativeMethods.MOD_WIN;
            if (mods != 0)
            {
                slotMods = HotkeyManager.FormatModifiers(mods);
                txtSlotMod.Text = $"{slotMods} + 1~0";
                if (slotTitleTb != null)
                    slotTitleTb.Text = LocalizationService.Tr($"{slotMods}+1~0 槽位热键", $"{slotMods}+1~0 Slot Hotkeys");
            }
        };
        txtSlotMod.PreviewKeyUp += (_, e) =>
        {
            e.Handled = true;
            txtSlotMod.Text = $"{slotMods} + 1~0";
        };

        var slotModRow = new Grid { ColumnSpacing = 10 };
        slotModRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        slotModRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var slotModLbl = SettingsUiKit.CreateFieldLabel("槽位前置修饰键", "仅改修饰键，数字 1~0 固定");
        Grid.SetColumn(slotModLbl, 0);
        Grid.SetColumn(txtSlotMod, 1);
        slotModRow.Children.Add(slotModLbl);
        slotModRow.Children.Add(txtSlotMod);
        slotModRow.Visibility = tglSlotHotkeys.IsOn ? Visibility.Visible : Visibility.Collapsed;
        tglSlotHotkeys.Toggled += (_, _) =>
        {
            slotModRow.Visibility = tglSlotHotkeys.IsOn ? Visibility.Visible : Visibility.Collapsed;
        };

        var slotConflictWarn = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontFamily = SettingsUiKit.EditorialFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38))
        };

        var quickCtrlBody = new StackPanel { Spacing = 10 };
        quickCtrlBody.Children.Add(wheelRow);
        quickCtrlBody.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        });
        quickCtrlBody.Children.Add(slotRow);
        quickCtrlBody.Children.Add(slotModRow);
        quickCtrlBody.Children.Add(slotConflictWarn);
        tabTriggerLeft.Children.Add(SettingsUiKit.CreateCard("快捷操控", quickCtrlBody, new Thickness(14, 11, 14, 11)));

        var compatBody = new StackPanel { Spacing = 6 };
        var (occludeRow, tglAllowOcclude, _) = SettingsUiKit.CreateToggleRow(
            "允许书签被其他窗口遮挡",
            "开启后取消强制置顶，鼠标贴边 <=2px 仍可保底唤出",
            !initialTopmost,
            allowOcclude =>
            {
                bool topmost = !allowOcclude;
                styleEditor.SetTopmostPreview(topmost);
                onTopmostPreviewChanged?.Invoke(topmost);
            });
        compatBody.Children.Add(occludeRow);
        tabTriggerLeft.Children.Add(SettingsUiKit.CreateCard(null, compatBody, new Thickness(14, 10, 14, 10)));

        // 书签组顶部快调按钮与自定义模块
        var qp = config.Bookmark.QuickPanel ?? new BookmarkQuickPanelSettings();
        var quickPanelBody = new StackPanel { Spacing = 8 };
        var (qpEnableRow, tglShowDockQuickBtn, _) = SettingsUiKit.CreateToggleRow(
            "在书签组顶部显示快调按钮",
            "左键弹出就地快调卡 · 右键打开主工作台 · 悬停滚轮微调透明度",
            qp.ShowDockQuickButton);

        var qpChecksGrid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        qpChecksGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qpChecksGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qpChecksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        qpChecksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        qpChecksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var chkQpTrigger = new CheckBox { Content = "触发方式切换", IsChecked = qp.ShowTriggerMode, FontSize = 12 };
        var chkQpOpacity = new CheckBox { Content = "书签透明度滑块", IsChecked = qp.ShowOpacitySlider, FontSize = 12 };
        var chkQpShape = new CheckBox { Content = "书签形态切换", IsChecked = qp.ShowShapeStyle, FontSize = 12 };
        var chkQpTopmost = new CheckBox { Content = "书签置顶开关", IsChecked = qp.ShowBookmarkTopmost, FontSize = 12 };
        var chkQpPause = new CheckBox { Content = "暂停贴边引擎", IsChecked = qp.ShowPauseToggle, FontSize = 12 };

        Grid.SetRow(chkQpTrigger, 0); Grid.SetColumn(chkQpTrigger, 0);
        Grid.SetRow(chkQpOpacity, 0); Grid.SetColumn(chkQpOpacity, 1);
        Grid.SetRow(chkQpShape, 1); Grid.SetColumn(chkQpShape, 0);
        Grid.SetRow(chkQpTopmost, 1); Grid.SetColumn(chkQpTopmost, 1);
        Grid.SetRow(chkQpPause, 2); Grid.SetColumn(chkQpPause, 0);
        qpChecksGrid.Children.Add(chkQpTrigger);
        qpChecksGrid.Children.Add(chkQpOpacity);
        qpChecksGrid.Children.Add(chkQpShape);
        qpChecksGrid.Children.Add(chkQpTopmost);
        qpChecksGrid.Children.Add(chkQpPause);

        var qpModulesWrap = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 2, 0, 0),
            Opacity = tglShowDockQuickBtn.IsOn ? 1.0 : 0.65
        };
        qpModulesWrap.Children.Add(new TextBlock
        {
            Text = "快调面板显示模块（自主勾选，右键书签菜单也可打开）",
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 11.5,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        });
        qpModulesWrap.Children.Add(qpChecksGrid);
        tglShowDockQuickBtn.Toggled += (_, _) =>
        {
            qpModulesWrap.Opacity = tglShowDockQuickBtn.IsOn ? 1.0 : 0.65;
        };

        quickPanelBody.Children.Add(qpEnableRow);
        quickPanelBody.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        });
        quickPanelBody.Children.Add(qpModulesWrap);
        var quickPanelCard = SettingsUiKit.CreateCard("书签组顶部快调按钮", quickPanelBody, new Thickness(14, 11, 14, 11));
        tabTriggerLeft.Children.Add(quickPanelCard);

        var mediaBody = new StackPanel { Spacing = 10 };
        var (hoverMediaRow, tglHoverMedia, _) = SettingsUiKit.CreateToggleRow(
            "隐藏态悬停显示迷你音乐控件",
            "悬停网易云等隐藏态音乐书签 280ms 弹出无焦点播放控件",
            config.Bookmark.EnableHoverMediaWidget);
        var (desktopLyricRow, tglDesktopLyric, _) = SettingsUiKit.CreateToggleRow(
            "启用独立桌面歌词",
            "基于系统媒体信息实时显示穿透桌面歌词（全屏自动隐藏）",
            config.Bookmark.EnableDesktopLyrics);
        var (lyricLockRow, tglLyricLock, _) = SettingsUiKit.CreateToggleRow(
            "锁定桌面歌词穿透",
            "关闭后可鼠标拖拽调整位置，并可右键打开歌词快捷菜单（锁定/偏移/切换词源/加载本地 LRC）",
            config.Bookmark.DesktopLyricsLocked);

        var lyricCustomStack = new StackPanel
        {
            Spacing = 8,
            Visibility = tglDesktopLyric.IsOn ? Visibility.Visible : Visibility.Collapsed
        };
        lyricCustomStack.Children.Add(lyricLockRow);

        var (lyricTransRow, tglLyricTrans, _) = SettingsUiKit.CreateToggleRow(
            "显示双语翻译歌词",
            "外语歌曲存在中文翻译时自动双行展示，超长句自动平滑滚动",
            config.Bookmark.LyricShowTranslation);
        lyricCustomStack.Children.Add(lyricTransRow);

        var (lyricFontRow, sldLyricFont, _, _) = SettingsUiKit.CreateSliderRow(
            "歌词字号大小", null, 14, 42, 1, config.Bookmark.LyricFontSizeDip, v => $"{Math.Round(v):0}px");
        var (lyricWidthRow, sldLyricWidth, _, _) = SettingsUiKit.CreateSliderRow(
            "歌词条最大宽度", null, 360, 1600, 20, config.Bookmark.LyricMaxWidthDip, v => $"{Math.Round(v):0}px");
        var (lyricStrokeRow, sldLyricStroke, _, _) = SettingsUiKit.CreateSliderRow(
            "文字描边粗细", null, 50, 180, 5, config.Bookmark.LyricStrokeWidthPercent, v => $"{Math.Round(v):0}%");
        var (lyricOffsetRow, sldLyricOffset, _, _) = SettingsUiKit.CreateSliderRow(
            "时间轴偏移微调", "正值提前显示，负值延后显示", -5.0, 5.0, 0.5, Math.Clamp(config.Bookmark.LyricOffsetSeconds, -5.0, 5.0), v => v >= 0 ? $"+{v:0.0}s" : $"{v:0.0}s");

        lyricCustomStack.Children.Add(lyricFontRow);
        lyricCustomStack.Children.Add(lyricWidthRow);
        lyricCustomStack.Children.Add(lyricStrokeRow);
        lyricCustomStack.Children.Add(lyricOffsetRow);

        // 歌词配色快捷预设与色值
        var lyricColorRow = new Grid { ColumnSpacing = 8 };
        lyricColorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lyricColorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lyricColorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var txtLyricFgHex = new TextBox
        {
            Text = config.Bookmark.LyricTextColorHex,
            Width = 96,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "#FCFDFF"
        };
        ToolTipService.SetToolTip(txtLyricFgHex, "歌词文字主色 (#RRGGBB)");
        var txtLyricStrokeHex = new TextBox
        {
            Text = config.Bookmark.LyricStrokeColorHex,
            Width = 96,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "#0C1014"
        };
        ToolTipService.SetToolTip(txtLyricStrokeHex, "歌词外描边颜色 (#RRGGBB)");
        var lblLyricColors = SettingsUiKit.CreateFieldLabel("文字与描边色", "左侧为文字色，右侧为描边色");
        Grid.SetColumn(lblLyricColors, 0);
        Grid.SetColumn(txtLyricFgHex, 1);
        Grid.SetColumn(txtLyricStrokeHex, 2);
        lyricColorRow.Children.Add(lblLyricColors);
        lyricColorRow.Children.Add(txtLyricFgHex);
        lyricColorRow.Children.Add(txtLyricStrokeHex);
        lyricCustomStack.Children.Add(lyricColorRow);

        tglDesktopLyric.Toggled += (_, _) =>
        {
            lyricCustomStack.Visibility = tglDesktopLyric.IsOn ? Visibility.Visible : Visibility.Collapsed;
        };

        mediaBody.Children.Add(hoverMediaRow);
        mediaBody.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        });
        mediaBody.Children.Add(desktopLyricRow);
        mediaBody.Children.Add(lyricCustomStack);
        tabTriggerLeft.Children.Add(SettingsUiKit.CreateCard("媒体控件与桌面歌词", mediaBody, new Thickness(14, 11, 14, 11)));

        // 底部交互速查提示条（覆盖全部书签与底座操作）
        tabTriggerLeft.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Child = new TextBlock
            {
                Text = "左键单击锁定 · 失焦自动藏回 · 中键/右键钉住对照 · 悬停侧键窥视\nCtrl+左键拖拽跨边移动 · Shift+左键组内换位 · 底座滚轮快速切窗",
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = 11.5,
                LineHeight = 17,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            }
        });

        var tabTriggerScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Visibility = initialTabIndex == 1 ? Visibility.Visible : Visibility.Collapsed,
            Content = tabTriggerLeft
        };

        if (scrollToQuickPanel && initialTabIndex == 1)
        {
            bool scrolledToQuickPanel = false;
            quickPanelCard.Loaded += (_, _) =>
            {
                if (scrolledToQuickPanel) return;
                scrolledToQuickPanel = true;
                quickPanelCard.DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        tabTriggerScroll.UpdateLayout();
                        quickPanelCard.UpdateLayout();
                        var pt = quickPanelCard.TransformToVisual(tabTriggerLeft)
                            .TransformPoint(new Windows.Foundation.Point(0, 0));
                        tabTriggerScroll.ChangeView(null, Math.Max(0, pt.Y - 8), null, disableAnimation: false);
                    }
                    catch { }

                    var origBrush = quickPanelCard.BorderBrush;
                    var origThickness = quickPanelCard.BorderThickness;
                    quickPanelCard.BorderBrush = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
                    quickPanelCard.BorderThickness = new Thickness(1.5);
                    var flashTimer = quickPanelCard.DispatcherQueue.CreateTimer();
                    flashTimer.Interval = TimeSpan.FromMilliseconds(1300);
                    flashTimer.IsRepeating = false;
                    flashTimer.Tick += (_, _) =>
                    {
                        quickPanelCard.BorderBrush = origBrush;
                        quickPanelCard.BorderThickness = origThickness;
                    };
                    flashTimer.Start();
                });
            };
        }

        // ── 常驻双栏主区：左侧 Tab 内容 + 右侧 260px 实时预览舞台（含 12px 滚动条安全边距，防止 200% DPI 溢出与水平裁切）──
        var mainColumns = new Grid { ColumnSpacing = 20 };
        mainColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mainColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(272) });

        var leftHost = new Grid();
        leftHost.Children.Add(tabAppearanceScroll);
        leftHost.Children.Add(tabTriggerScroll);
        Grid.SetColumn(leftHost, 0);
        mainColumns.Children.Add(leftHost);

        var previewScroll = new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Content = styleEditor.PreviewStage
        };
        Grid.SetColumn(previewScroll, 1);
        mainColumns.Children.Add(previewScroll);

        root.Children.Add(mainColumns);

        tabBar.SelectionChanged += idx =>
        {
            var activeScroll = idx == 0 ? tabAppearanceScroll : tabTriggerScroll;
            tabAppearanceScroll.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            tabTriggerScroll.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            InteractionMotionHelper.AnimateSectionReveal(activeScroll);
            if (LocalizationService.IsEnglish)
                LocalizationService.ApplyToVisualTree(activeScroll);
        };

        dlg.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            resetClicked = true;
            var defGlobal = new BookmarkGlobalSettings();
            selectedTrigger = defGlobal.TriggerMode;
            RefreshTriggerCards();
            sldDelay.Value = defGlobal.HoverDelayMs;
            tglWheelSwitch.IsOn = defGlobal.EnableEdgeWheelSwitch;
            tglSlotHotkeys.IsOn = defGlobal.EnableSlotHotkeys;
            slotMods = defGlobal.SlotHotkeyModifiers;
            txtSlotMod.Text = $"{slotMods} + 1~0";
            if (slotTitleTb != null) slotTitleTb.Text = LocalizationService.Tr($"{slotMods}+1~0 槽位热键", $"{slotMods}+1~0 Slot Hotkeys");
            tglAllowOcclude.IsOn = !defGlobal.IsBookmarkTopmost;
            tglShowDockQuickBtn.IsOn = defGlobal.QuickPanel.ShowDockQuickButton;
            chkQpTrigger.IsChecked = defGlobal.QuickPanel.ShowTriggerMode;
            chkQpOpacity.IsChecked = defGlobal.QuickPanel.ShowOpacitySlider;
            chkQpShape.IsChecked = defGlobal.QuickPanel.ShowShapeStyle;
            chkQpTopmost.IsChecked = defGlobal.QuickPanel.ShowBookmarkTopmost;
            chkQpPause.IsChecked = defGlobal.QuickPanel.ShowPauseToggle;
            tglHoverMedia.IsOn = defGlobal.EnableHoverMediaWidget;
            tglDesktopLyric.IsOn = defGlobal.EnableDesktopLyrics;
            tglLyricLock.IsOn = defGlobal.DesktopLyricsLocked;
            tglLyricTrans.IsOn = defGlobal.LyricShowTranslation;
            sldLyricFont.Value = defGlobal.LyricFontSizeDip;
            sldLyricWidth.Value = defGlobal.LyricMaxWidthDip;
            sldLyricStroke.Value = defGlobal.LyricStrokeWidthPercent;
            sldLyricOffset.Value = defGlobal.LyricOffsetSeconds;
            txtLyricFgHex.Text = defGlobal.LyricTextColorHex;
            txtLyricStrokeHex.Text = defGlobal.LyricStrokeColorHex;
            styleEditor.ApplyStyle(defGlobal.DefaultStyle, defGlobal.LuminousDisplayMode, defGlobal.BookmarkAnchorMode);
            styleEditor.SetTopmostPreview(defGlobal.IsBookmarkTopmost);
            onTopmostPreviewChanged?.Invoke(defGlobal.IsBookmarkTopmost);
        };

        dlg.PrimaryButtonClick += (_, args) =>
        {
            slotConflictWarn.Visibility = Visibility.Collapsed;
            if (!tglSlotHotkeys.IsOn)
                return;

            string normMods = HotkeyManager.NormalizeModifiersString(slotMods);
            if (config.Bookmark.EnableFullscreenSlotHotkeys &&
                string.Equals(normMods, config.Bookmark.FullscreenSlotHotkeyModifiers, StringComparison.OrdinalIgnoreCase))
            {
                args.Cancel = true;
                tabBar.SetSelectedIndex(1);
                slotConflictWarn.Text = LocalizationService.Tr(
                    $"当前槽位修饰键 ({normMods}) 与已启用的「全屏穿透唤出槽位」相同，请更换修饰键或前往快捷键设置调整。",
                    $"Slot modifier ({normMods}) conflicts with Fullscreen Slot Override. Choose a different modifier.");
                slotConflictWarn.Visibility = Visibility.Visible;
                return;
            }

            uint slotBits = HotkeyManager.ParseModifiersExact(normMods);
            string[] globalRaws =
            [
                config.Hotkeys.ToggleSlide,
                config.Hotkeys.ToggleBindWindow,
                config.Hotkeys.TogglePinWindow,
                config.Hotkeys.TogglePause,
                config.Hotkeys.ToggleDeepHideTray,
                config.Hotkeys.ToggleMainWindow,
                config.Hotkeys.ToggleSecondaryTray
            ];
            foreach (string raw in globalRaws)
            {
                if (!string.IsNullOrWhiteSpace(raw) &&
                    HotkeyManager.TryParse(raw, out var gSpec) &&
                    !gSpec.IsEmpty &&
                    gSpec.Modifiers == slotBits &&
                    gSpec.VirtualKey is >= '0' and <= '9')
                {
                    args.Cancel = true;
                    tabBar.SetSelectedIndex(1);
                    slotConflictWarn.Text = LocalizationService.Tr(
                        $"槽位热键 ({normMods} + 1~0) 与现有全局快捷键「{gSpec}」冲突。",
                        $"Slot hotkeys ({normMods} + 1~0) conflict with global shortcut '{gSpec}'.");
                    slotConflictWarn.Visibility = Visibility.Visible;
                    return;
                }
            }
        };

        dlg.Content = root;
        LocalizationService.ApplyToDialog(dlg);

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        var builtStyle = styleEditor.BuildStyle();
        if (resetClicked)
        {
            config.Bookmark.MiniDockEdgeOffsets.Clear();
            foreach (var r in config.Targets)
            {
                if (!r.Bookmark.UseCustomStyle)
                    r.EdgeOffsetPercent = null;
            }
        }

        config.Bookmark.Enabled = true;
        config.Bookmark.TriggerMode = selectedTrigger;
        config.Bookmark.HoverDelayMs = Math.Clamp((int)Math.Round(sldDelay.Value), 0, 800);
        config.Bookmark.EnableAutoMiniDock = false;
        config.Bookmark.EnableIdleShrink = false;
        config.Bookmark.EnableEdgeWheelSwitch = tglWheelSwitch.IsOn;
        config.Bookmark.EnableSlotHotkeys = tglSlotHotkeys.IsOn;
        config.Bookmark.SlotHotkeyModifiers = slotMods;
        config.Bookmark.HideWindowPeekWhenActive = true;
        config.Bookmark.IsBookmarkTopmost = !tglAllowOcclude.IsOn;
        config.Bookmark.QuickPanel = new BookmarkQuickPanelSettings
        {
            ShowDockQuickButton = tglShowDockQuickBtn.IsOn,
            ShowTriggerMode = chkQpTrigger.IsChecked == true,
            ShowOpacitySlider = chkQpOpacity.IsChecked == true,
            ShowShapeStyle = chkQpShape.IsChecked == true,
            ShowBookmarkTopmost = chkQpTopmost.IsChecked == true,
            ShowPauseToggle = chkQpPause.IsChecked == true
        };
        config.Bookmark.EnableHoverMediaWidget = tglHoverMedia.IsOn;
        config.Bookmark.EnableDesktopLyrics = tglDesktopLyric.IsOn;
        config.Bookmark.DesktopLyricsLocked = tglLyricLock.IsOn;
        config.Bookmark.LyricShowTranslation = tglLyricTrans.IsOn;
        config.Bookmark.LyricFontSizeDip = (int)Math.Round(sldLyricFont.Value);
        config.Bookmark.LyricMaxWidthDip = (int)Math.Round(sldLyricWidth.Value);
        config.Bookmark.LyricStrokeWidthPercent = (int)Math.Round(sldLyricStroke.Value);
        config.Bookmark.LyricOffsetSeconds = Math.Round(sldLyricOffset.Value, 2);
        config.Bookmark.LyricTextColorHex = PinBorderSettings.NormalizeHexColor(txtLyricFgHex.Text, "#FCFDFF");
        config.Bookmark.LyricStrokeColorHex = PinBorderSettings.NormalizeHexColor(txtLyricStrokeHex.Text, "#0C1014");
        if (resetClicked)
        {
            config.Bookmark.DesktopLyricsX = null;
            config.Bookmark.DesktopLyricsY = null;
        }
        config.Bookmark.DefaultStyle = builtStyle;
        config.Bookmark.LuminousDisplayMode = styleEditor.SelectedLuminousDisplayMode;
        config.Bookmark.BookmarkAnchorMode = styleEditor.SelectedAnchorMode;
        config.Bookmark.Normalize();
        return true;
    }

    internal static FrameworkElement CreateFieldLabel(string text, string? hint = null) =>
        SettingsUiKit.CreateFieldLabel(text, hint);
}

/// <summary>
/// 可复用的书签外观编辑器与右栏 260px 交互式实时预览舞台（支持全局默认与单软件规则独立覆盖）。
/// </summary>
public sealed class BookmarkStyleEditorControl
{
    public Grid RootElement { get; }
    public FrameworkElement LeftPanel { get; }
    public Grid PreviewStage { get; }

    private readonly BookmarkStyleSettings _draft;
    private readonly PersonalizationSettings _personalization;
    private readonly string _previewAppName;
    private readonly (byte R, byte G, byte B) _sampleAppColor;
    private readonly bool _isGlobalMode;

    private readonly StackPanel _leftControlsRoot;
    private readonly List<(BookmarkShapeStyle Shape, InteractiveBorder Card, Border ThumbHost, TextBlock Title)> _shapeCards = [];
    private readonly List<Button> _wallpaperDotButtons = [];
    private BookmarkShapeStyle? _hoveredShape;
    private readonly Grid _accentAndModeRow;
    private readonly ColumnDefinition _luminousModeCol;
    private readonly FrameworkElement _accentHeader;
    private readonly FrameworkElement _accentHeaderCompact;
    private readonly StackPanel _luminousModeGroup;
    private readonly SegmentedControlHost _segAccentMode;
    private readonly SegmentedControlHost _segLuminousMode;
    private readonly SegmentedControlHost _segContent;
    private readonly SegmentedControlHost _segAnchorMode;
    private readonly SegmentedControlHost _segAlignment;
    private readonly Slider _sldIdleOpacity;

    private readonly Border _wallpaperBox;
    private readonly Border _mockWindowBox;
    private readonly Border _previewChipBox;
    private readonly Border _previewChipBar;
    private readonly Border _previewChipIcon;
    private readonly TextBlock _previewChipText;
    private readonly Border _previewMiniDockBorder;
    private readonly StackPanel _previewMiniDockSlotsPanel;
    private readonly List<(Border Row, Border Bar, Border Icon, TextBlock Label, Color AppColor, string AppName)> _previewMiniDockSlots = [];
    private readonly StackPanel _previewExpandedListPanel;
    private readonly List<(Border Tag, Border Bar, Border Icon, TextBlock Label, Color AppColor, string AppName)> _previewExpandedTags = [];
    private readonly TextBlock _pillSizeText;
    private readonly TextBlock _pillStateText;
    private readonly Grid _previewInnerStage;
    private readonly Border _previewDisabledOverlay;
    private readonly TextBlock _previewDisabledTitle;
    private readonly TextBlock _previewDisabledSub;

    private bool _isTopmostPreview;
    private bool _isPreviewHovered;
    private int _hoveredExpandedTagIndex = -1;
    private int _wallpaperPresetIndex;
    private bool _hasManualWallpaperChoice;

    public LuminousDisplayMode SelectedLuminousDisplayMode { get; private set; }
    public BookmarkAnchorMode SelectedAnchorMode { get; private set; }

    public BookmarkStyleEditorControl(
        BookmarkStyleSettings initialStyle,
        PersonalizationSettings personalization,
        string previewAppName,
        (byte R, byte G, byte B) sampleAppColor,
        bool initialIsTopmost = true,
        bool detachPanelsForHost = false,
        LuminousDisplayMode initialLuminousDisplayMode = LuminousDisplayMode.ExpandedList,
        BookmarkAnchorMode initialAnchorMode = BookmarkAnchorMode.FreeFollow,
        bool isGlobalMode = true)
    {
        _draft = initialStyle.Clone();
        _draft.Normalize();
        _isGlobalMode = isGlobalMode;
        SelectedLuminousDisplayMode = Enum.IsDefined(typeof(LuminousDisplayMode), initialLuminousDisplayMode)
            ? initialLuminousDisplayMode
            : LuminousDisplayMode.ExpandedList;
        SelectedAnchorMode = Enum.IsDefined(typeof(BookmarkAnchorMode), initialAnchorMode)
            ? initialAnchorMode
            : BookmarkAnchorMode.FreeFollow;
        _personalization = personalization;
        _previewAppName = previewAppName;
        _sampleAppColor = sampleAppColor;
        _isTopmostPreview = initialIsTopmost;
        _wallpaperPresetIndex = ThemeManager.ResolveIsDark(personalization) ? 1 : 0;

        RootElement = new Grid { ColumnSpacing = 20 };
        RootElement.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        RootElement.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });

        // ── 左侧控制区（3 组统一外框卡片，严丝合缝左右对齐）──
        _leftControlsRoot = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 0, 10) };

        // 1. 2 列双形态大卡片（多窗底座 [推荐] | 彩色细条）
        var shapeGrid = new Grid { ColumnSpacing = 10 };
        shapeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        shapeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var shapeDefs = new (BookmarkShapeStyle Shape, string Name, string Desc, bool Recommended)[]
        {
            (BookmarkShapeStyle.MiniDock, "多窗底座", "多个软件合并收纳 · 滚轮快速切窗", true),
            (BookmarkShapeStyle.LuminousThread, "独立书签", "各软件独立贴边 · 可常驻或缩成细条", false)
        };

        for (int i = 0; i < shapeDefs.Length; i++)
        {
            var (shape, name, desc, recommended) = shapeDefs[i];
            var thumb = BookmarkThumbnailFactory.CreateShapeThumbnail(shape, _draft.ShapeStyle == shape, ThemeManager.ResolveIsDark(_personalization));
            thumb.IsHitTestVisible = false;

            var tbTitle = new TextBlock
            {
                Text = name,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 12.5,
                FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11)),
                IsHitTestVisible = false
            };

            var tbDesc = new TextBlock
            {
                Text = desc,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112)),
                IsHitTestVisible = false
            };

            var row = new Grid { ColumnSpacing = 10, IsHitTestVisible = false };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(thumb, 0);
            var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Children = { tbTitle, tbDesc } };
            Grid.SetColumn(textStack, 1);
            row.Children.Add(thumb);
            row.Children.Add(textStack);

            var cardInner = new Grid { IsHitTestVisible = false };
            cardInner.Children.Add(row);
            if (recommended)
            {
                cardInner.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Background = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "推荐",
                        FontFamily = SettingsUiKit.FontMedium,
                        Language = "zh-CN",
                        FontSize = 10,
                        FontWeight = FontWeights.Normal,
                        Foreground = ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255))
                    }
                });
            }

            var card = new InteractiveBorder
            {
                CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
                Padding = new Thickness(10, 8, 10, 8),
                BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) },
                Child = cardInner
            };
            InteractionMotionHelper.AttachTactilePressFeedback(card, hoverScale: 1.0f, pressScale: 0.975f);
            card.PointerEntered += (_, _) => { _hoveredShape = shape; UpdateShapeCardStates(); };
            card.PointerExited += (_, _) => { if (_hoveredShape == shape) _hoveredShape = null; UpdateShapeCardStates(); };
            card.PointerCanceled += (_, _) => { if (_hoveredShape == shape) _hoveredShape = null; UpdateShapeCardStates(); };
            card.PointerPressed += (_, _) =>
            {
                _draft.ShapeStyle = shape;
                UpdateShapeCardStates();
                UpdateVisualModeVisibility();
                UpdatePreview();
            };

            Grid.SetColumn(card, i);
            shapeGrid.Children.Add(card);
            _shapeCards.Add((shape, card, thumb, tbTitle));
        }
        _leftControlsRoot.Children.Add(SettingsUiKit.CreateCard("书签形态", shapeGrid, new Thickness(14, 10, 14, 10)));

        // 2. 视觉风格卡片：配色质感 (+ 静默形态并排零增高) + 显示内容
        var visualBody = new StackPanel { Spacing = 12 };

        _accentAndModeRow = new Grid { ColumnSpacing = 0 };
        _accentAndModeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _luminousModeCol = new ColumnDefinition { Width = new GridLength(0) };
        _accentAndModeRow.ColumnDefinitions.Add(_luminousModeCol);

        var accentGroup = new StackPanel { Spacing = 5 };
        _accentHeader = SettingsUiKit.CreateFieldLabel("配色质感", "应用主色智能取色");
        _accentHeaderCompact = SettingsUiKit.CreateFieldLabel("配色质感");
        var accentHeaderHost = new Grid();
        accentHeaderHost.Children.Add(_accentHeader);
        accentHeaderHost.Children.Add(_accentHeaderCompact);
        accentGroup.Children.Add(accentHeaderHost);
        _segAccentMode = new SegmentedControlHost(
            [new SegmentedOption("磨砂点缀"), new SegmentedOption("纯色醒目")],
            initialIndex: _draft.ColorAccentMode == BookmarkColorAccentMode.SolidFill ? 1 : 0,
            compact: true);
        accentGroup.Children.Add(_segAccentMode.Root);
        Grid.SetColumn(accentGroup, 0);
        _accentAndModeRow.Children.Add(accentGroup);

        _luminousModeGroup = new StackPanel { Spacing = 5, Visibility = Visibility.Collapsed };
        _luminousModeGroup.Children.Add(SettingsUiKit.CreateFieldLabel("静默形态"));
        _segLuminousMode = new SegmentedControlHost(
            [new SegmentedOption("常驻标签"), new SegmentedOption("贴边细条")],
            initialIndex: SelectedLuminousDisplayMode == LuminousDisplayMode.EdgeSliver ? 1 : 0,
            compact: true);
        _luminousModeGroup.Children.Add(_segLuminousMode.Root);
        Grid.SetColumn(_luminousModeGroup, 1);
        _accentAndModeRow.Children.Add(_luminousModeGroup);

        visualBody.Children.Add(_accentAndModeRow);

        var contentGroup = new StackPanel { Spacing = 6 };
        contentGroup.Children.Add(SettingsUiKit.CreateFieldLabel("显示内容", "多窗底座与展开态同步"));
        int initContentIdx = (_draft.ShowIcon, _draft.ShowName) switch
        {
            (true, false) => 0,
            (true, true) => 1,
            _ => 2
        };
        _segContent = new SegmentedControlHost(
            [new SegmentedOption("仅图标"), new SegmentedOption("图标+名"), new SegmentedOption("仅名称")],
            initialIndex: initContentIdx,
            compact: true);
        contentGroup.Children.Add(_segContent.Root);
        visualBody.Children.Add(contentGroup);

        _leftControlsRoot.Children.Add(SettingsUiKit.CreateCard("视觉风格", visualBody, new Thickness(14, 10, 14, 10)));

        // 3. 透明度与位置卡片：静默透明度 + 书签悬停位置 + 窗口展开对齐
        var paramCardBody = new StackPanel { Spacing = 12 };
        var (idleRow, sldIdle, _, _) = SettingsUiKit.CreateSliderRow(
            "静默透明度", "悬停书签时自动提亮至清晰状态", 25, 100, 1,
            Math.Clamp(_draft.IdleOpacityPercent, 25, 100),
            v => $"{Math.Round(v):0}%");
        _sldIdleOpacity = sldIdle;
        paramCardBody.Children.Add(idleRow);

        var anchorStack = new StackPanel { Spacing = 4 };
        anchorStack.Children.Add(SettingsUiKit.CreateFieldLabel("书签悬停位置", "Ctrl+左键可拖至边缘任意位置"));
        _segAnchorMode = new SegmentedControlHost(
            [
                new SegmentedOption("自由定位"),
                new SegmentedOption("左·顶端"),
                new SegmentedOption("居中"),
                new SegmentedOption("右·底端")
            ],
            initialIndex: SelectedAnchorMode switch
            {
                BookmarkAnchorMode.Start => 1,
                BookmarkAnchorMode.Center => 2,
                BookmarkAnchorMode.End => 3,
                _ => 0
            },
            compact: true);
        anchorStack.Children.Add(_segAnchorMode.Root);
        if (_isGlobalMode)
        {
            paramCardBody.Children.Add(anchorStack);
        }

        var alignStack = new StackPanel { Spacing = 4 };
        alignStack.Children.Add(SettingsUiKit.CreateFieldLabel("窗口展开对齐", "窗口相对书签的展开方向"));
        _segAlignment = new SegmentedControlHost(
            [
                new SegmentedOption("左 / 顶端", sel => SettingsUiKit.CreateAlignmentIcon(BookmarkAlignment.Start, sel)),
                new SegmentedOption("居中", sel => SettingsUiKit.CreateAlignmentIcon(BookmarkAlignment.Center, sel)),
                new SegmentedOption("右 / 底端", sel => SettingsUiKit.CreateAlignmentIcon(BookmarkAlignment.End, sel))
            ],
            initialIndex: _draft.Alignment switch { BookmarkAlignment.Center => 1, BookmarkAlignment.End => 2, _ => 0 },
            compact: true);
        alignStack.Children.Add(_segAlignment.Root);
        paramCardBody.Children.Add(alignStack);

        _leftControlsRoot.Children.Add(SettingsUiKit.CreateCard("透明度与位置", paramCardBody, new Thickness(14, 10, 14, 10)));

        LeftPanel = _leftControlsRoot;

        // ── 右侧 260px「实时桌面边缘模拟舞台」──
        var stageCanvas = new Grid { Height = 264 };

        // 顶部 3 枚壁纸底色切换圆点（浅色办公 / 深色夜间 / 高饱和壁纸）
        var wallpaperDots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0)
        };
        var wpColors = new[]
        {
            Color.FromArgb(255, 229, 234, 240), // 浅色办公
            Color.FromArgb(255, 20, 24, 28),    // 深色夜间
            Color.FromArgb(255, 59, 130, 246)   // 高饱和壁纸
        };
        for (int i = 0; i < wpColors.Length; i++)
        {
            int idx = i;
            var dotBtn = new Button
            {
                Width = 16,
                Height = 16,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(wpColors[i]),
                BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                BorderThickness = new Thickness(1)
            };
            string wpTip = idx switch { 0 => "浅色办公背景", 1 => "深色夜间背景", _ => "高饱和壁纸背景" };
            string wpA11y = idx switch
            {
                0 => LocalizationService.Tr("浅色办公背景", "Light workspace backdrop"),
                1 => LocalizationService.Tr("深色夜间背景", "Dark night backdrop"),
                _ => LocalizationService.Tr("高饱和壁纸背景", "Vibrant wallpaper backdrop")
            };
            AutomationProperties.SetName(dotBtn, wpA11y);
            ToolTipService.SetToolTip(dotBtn, wpTip);
            ToolTipService.SetPlacement(dotBtn, PlacementMode.Bottom);
            dotBtn.Click += (_, _) =>
            {
                _hasManualWallpaperChoice = true;
                _wallpaperPresetIndex = idx;
                UpdatePreviewVisualsOnly();
            };
            _wallpaperDotButtons.Add(dotBtn);
            wallpaperDots.Children.Add(dotBtn);
        }

        var edgeGuide = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 10, 0, 10),
            CornerRadius = new CornerRadius(1),
            Background = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
            Opacity = 0.55
        };

        _mockWindowBox = new Border
        {
            Width = 140,
            Height = 92,
            Margin = new Thickness(12, 48, 24, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new Border
                    {
                        Width = 52, Height = 6, CornerRadius = new CornerRadius(3),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Background = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(140, 90, 99, 112)),
                        Opacity = 0.45
                    },
                    new Border
                    {
                        Width = 88, Height = 5, CornerRadius = new CornerRadius(2.5),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Background = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(110, 90, 99, 112)),
                        Opacity = 0.28
                    }
                }
            }
        };

        (_previewChipBox, _previewChipBar, _previewChipIcon, _previewChipText) = BuildInteractivePreviewChip(previewAppName);
        _previewChipBox.HorizontalAlignment = HorizontalAlignment.Right;
        _previewChipBox.VerticalAlignment = VerticalAlignment.Top;
        _previewChipBox.Margin = new Thickness(0, 48, 2, 0);
        _previewChipBox.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };
        _previewChipBox.PointerEntered += (_, _) => { _isPreviewHovered = true; UpdatePreviewVisualsOnly(); };
        _previewChipBox.PointerExited += (_, _) => { _isPreviewHovered = false; UpdatePreviewVisualsOnly(); };

        (_previewMiniDockBorder, _previewMiniDockSlotsPanel, _previewMiniDockSlots) = BuildMiniDockPreviewControl(previewAppName, sampleAppColor);
        _previewMiniDockBorder.HorizontalAlignment = HorizontalAlignment.Right;
        _previewMiniDockBorder.VerticalAlignment = VerticalAlignment.Top;
        _previewMiniDockBorder.Margin = new Thickness(0, 48, 2, 0);
        _previewMiniDockBorder.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };
        _previewMiniDockBorder.PointerEntered += (_, _) => { _isPreviewHovered = true; UpdatePreviewVisualsOnly(); };
        _previewMiniDockBorder.PointerExited += (_, _) => { _isPreviewHovered = false; UpdatePreviewVisualsOnly(); };

        (_previewExpandedListPanel, _previewExpandedTags) = BuildExpandedListPreviewControl(previewAppName, sampleAppColor);
        _previewExpandedListPanel.HorizontalAlignment = HorizontalAlignment.Right;
        _previewExpandedListPanel.VerticalAlignment = VerticalAlignment.Top;
        _previewExpandedListPanel.Margin = new Thickness(0, 48, 2, 0);
        for (int i = 0; i < _previewExpandedTags.Count; i++)
        {
            int tagIdx = i;
            var tagBorder = _previewExpandedTags[i].Tag;
            tagBorder.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
            tagBorder.PointerEntered += (_, _) =>
            {
                _hoveredExpandedTagIndex = tagIdx;
                _isPreviewHovered = true;
                UpdatePreviewVisualsOnly();
            };
            tagBorder.PointerExited += (_, _) =>
            {
                if (_hoveredExpandedTagIndex == tagIdx)
                {
                    _hoveredExpandedTagIndex = -1;
                    _isPreviewHovered = false;
                    UpdatePreviewVisualsOnly();
                }
            };
        }

        stageCanvas.Children.Add(wallpaperDots);
        stageCanvas.Children.Add(edgeGuide);
        stageCanvas.Children.Add(_mockWindowBox);
        stageCanvas.Children.Add(_previewChipBox);
        stageCanvas.Children.Add(_previewMiniDockBorder);
        stageCanvas.Children.Add(_previewExpandedListPanel);

        var pillSize = SettingsUiKit.CreateMetaPill(LocalizationService.Tr("多窗底座", "Multi-App Dock"), out _pillSizeText);
        var pillState = SettingsUiKit.CreateMetaPill(LocalizationService.Tr("静默 75%", "Idle 75%"), out _pillStateText);
        _previewInnerStage = SettingsUiKit.CreateDesktopPreviewStage(
            260,
            stageCanvas,
            [pillSize, pillState],
            "点击左上圆点切换壁纸底色，悬停书签预览效果",
            out _wallpaperBox);
        _previewInnerStage.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };

        _previewDisabledTitle = new TextBlock
        {
            Text = LocalizationService.Tr("当前沿用全局书签外观", "Using global bookmark style"),
            FontFamily = SettingsUiKit.FontMedium,
            FontSize = 12.5,
            FontWeight = FontWeights.Normal,
            TextAlignment = TextAlignment.Center,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        };
        _previewDisabledSub = new TextBlock
        {
            Text = LocalizationService.Tr("开启上方开关可单独定制", "Turn on switch above to customize"),
            FontFamily = SettingsUiKit.FontRegular,
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        };
        _previewDisabledOverlay = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 3,
                Children = { _previewDisabledTitle, _previewDisabledSub }
            }
        };

        PreviewStage = new Grid();
        PreviewStage.Children.Add(_previewInnerStage);
        PreviewStage.Children.Add(_previewDisabledOverlay);

        if (!detachPanelsForHost)
        {
            Grid.SetColumn(LeftPanel, 0);
            RootElement.Children.Add(LeftPanel);
            Grid.SetColumn(PreviewStage, 1);
            RootElement.Children.Add(PreviewStage);
        }

        // 事件绑定
        _segAccentMode.SelectionChanged += _ => UpdatePreview();
        _segLuminousMode.SelectionChanged += idx =>
        {
            SelectedLuminousDisplayMode = idx == 1 ? LuminousDisplayMode.EdgeSliver : LuminousDisplayMode.ExpandedList;
            UpdatePreview();
        };
        _segContent.SelectionChanged += _ => UpdatePreview();
        _segAnchorMode.SelectionChanged += idx =>
        {
            SelectedAnchorMode = idx switch
            {
                1 => BookmarkAnchorMode.Start,
                2 => BookmarkAnchorMode.Center,
                3 => BookmarkAnchorMode.End,
                _ => BookmarkAnchorMode.FreeFollow
            };
            UpdatePreview();
        };
        _segAlignment.SelectionChanged += _ => UpdatePreview();
        _sldIdleOpacity.ValueChanged += (_, _) => UpdatePreview();

        UpdateShapeCardStates();
        UpdateVisualModeVisibility();
        UpdatePreview();
    }

    public void ApplyStyle(BookmarkStyleSettings style, LuminousDisplayMode? luminousDisplayMode = null, BookmarkAnchorMode? anchorMode = null)
    {
        var s = style.Clone();
        s.Normalize();
        _draft.ShapeStyle = s.ShapeStyle;
        if (luminousDisplayMode.HasValue)
        {
            SelectedLuminousDisplayMode = Enum.IsDefined(typeof(LuminousDisplayMode), luminousDisplayMode.Value)
                ? luminousDisplayMode.Value
                : LuminousDisplayMode.ExpandedList;
        }
        if (anchorMode.HasValue)
        {
            SelectedAnchorMode = Enum.IsDefined(typeof(BookmarkAnchorMode), anchorMode.Value)
                ? anchorMode.Value
                : BookmarkAnchorMode.FreeFollow;
        }
        _segAccentMode.SetSelectedIndex(s.ColorAccentMode == BookmarkColorAccentMode.SolidFill ? 1 : 0);
        _segLuminousMode.SetSelectedIndex(SelectedLuminousDisplayMode == LuminousDisplayMode.EdgeSliver ? 1 : 0);
        _segContent.SetSelectedIndex((s.ShowIcon, s.ShowName) switch { (true, false) => 0, (true, true) => 1, _ => 2 });
        _segAnchorMode.SetSelectedIndex(SelectedAnchorMode switch
        {
            BookmarkAnchorMode.Start => 1,
            BookmarkAnchorMode.Center => 2,
            BookmarkAnchorMode.End => 3,
            _ => 0
        });
        _segAlignment.SetSelectedIndex(s.Alignment switch { BookmarkAlignment.Center => 1, BookmarkAlignment.End => 2, _ => 0 });
        _sldIdleOpacity.Value = Math.Clamp(s.IdleOpacityPercent, 25, 100);

        _segAccentMode.RefreshTheme();
        _segLuminousMode.RefreshTheme();
        _segContent.RefreshTheme();
        _segAnchorMode.RefreshTheme();
        _segAlignment.RefreshTheme();
        UpdateShapeCardStates();
        UpdateVisualModeVisibility();
        UpdatePreview();
    }

    private void UpdateVisualModeVisibility()
    {
        bool isLuminous = _isGlobalMode && _draft.ShapeStyle == BookmarkShapeStyle.LuminousThread;
        _accentAndModeRow.ColumnSpacing = isLuminous ? 10 : 0;
        _luminousModeCol.Width = isLuminous ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _luminousModeGroup.Visibility = isLuminous ? Visibility.Visible : Visibility.Collapsed;
        _accentHeader.Visibility = isLuminous ? Visibility.Collapsed : Visibility.Visible;
        _accentHeaderCompact.Visibility = isLuminous ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetIsEditable(bool editable)
    {
        _leftControlsRoot.IsHitTestVisible = editable;
        _leftControlsRoot.Opacity = editable ? 1.0 : 0.48;

        _previewInnerStage.IsHitTestVisible = editable;
        _previewInnerStage.Opacity = editable ? 1.0 : 0.45;
        _previewDisabledOverlay.Visibility = editable ? Visibility.Collapsed : Visibility.Visible;

        if (!editable)
        {
            _isPreviewHovered = false;
            _hoveredExpandedTagIndex = -1;
            UpdatePreviewVisualsOnly();
        }
    }

    public void SetTopmostPreview(bool isTopmost)
    {
        if (_isTopmostPreview == isTopmost) return;
        _isTopmostPreview = isTopmost;
        UpdatePreviewVisualsOnly();
    }

    public void RefreshTheme()
    {
        if (!_hasManualWallpaperChoice)
        {
            _wallpaperPresetIndex = ThemeManager.ResolveIsDark(_personalization) ? 1 : 0;
        }
        _segAccentMode.RefreshTheme();
        _segLuminousMode.RefreshTheme();
        _segContent.RefreshTheme();
        _segAnchorMode.RefreshTheme();
        _segAlignment.RefreshTheme();
        _previewDisabledTitle.Text = LocalizationService.Tr("当前沿用全局书签外观", "Using global bookmark style");
        _previewDisabledSub.Text = LocalizationService.Tr("开启上方开关可单独定制", "Turn on switch above to customize");
        _previewDisabledOverlay.Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
        _previewDisabledOverlay.BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
        _previewDisabledTitle.Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
        _previewDisabledSub.Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
        UpdateShapeCardStates();
        UpdateVisualModeVisibility();
        UpdatePreviewVisualsOnly();
    }

    public BookmarkStyleSettings BuildStyle()
    {
        _draft.ColorAccentMode = _segAccentMode.SelectedIndex == 1
            ? BookmarkColorAccentMode.SolidFill
            : BookmarkColorAccentMode.FrostedAccent;
        _draft.ColorMode = BookmarkColorMode.AutoAppColor;
        _draft.ColorScope = BookmarkColorScope.SoftFill;
        _draft.Alignment = _segAlignment.SelectedIndex switch
        {
            1 => BookmarkAlignment.Center,
            2 => BookmarkAlignment.End,
            _ => BookmarkAlignment.Start
        };

        (_draft.ShowIcon, _draft.ShowName) = _segContent.SelectedIndex switch
        {
            0 => (true, false),
            1 => (true, true),
            _ => (false, true)
        };

        int idle = Math.Clamp((int)Math.Round(_sldIdleOpacity.Value), 25, 100);
        _draft.IdleOpacityPercent = idle;
        _draft.HoverOpacityPercent = Math.Max(98, idle);
        _draft.Normalize();
        return _draft.Clone();
    }

    private void UpdateShapeCardStates()
    {
        var accent = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
        var subtleBorder = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
        var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        var subtle = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var hoverBg = ThemeManager.GetBrush("TileHoverBgBrush", Color.FromArgb(255, 238, 243, 248));
        var accentTint = ThemeManager.GetBrush("TonalBgBrush", Color.FromArgb(26, 37, 99, 235));

        foreach (var (shape, card, thumb, _) in _shapeCards)
        {
            bool sel = _draft.ShapeStyle == shape;
            bool hov = _hoveredShape == shape;
            card.BorderBrush = sel ? accent : (hov ? subtleBorder : transparent);
            card.BorderThickness = new Thickness(sel ? 1.5 : 1);
            card.Background = sel ? accentTint : (hov ? hoverBg : subtle);
            thumb.BorderBrush = sel ? accent : subtleBorder;
            thumb.BorderThickness = new Thickness(sel ? 1.5 : 1);
        }
    }

    private void UpdatePreview()
    {
        var style = BuildStyle();
        UpdatePreviewVisualsOnly(style);
    }

    private void UpdatePreviewVisualsOnly(BookmarkStyleSettings? prebuilt = null)
    {
        var style = prebuilt ?? BuildStyle();
        bool isDark = ThemeManager.ResolveIsDark(_personalization);

        var accentRing = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
        var normalRing = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
        for (int i = 0; i < _wallpaperDotButtons.Count; i++)
        {
            bool active = i == _wallpaperPresetIndex;
            _wallpaperDotButtons[i].BorderBrush = active ? accentRing : normalRing;
            _wallpaperDotButtons[i].BorderThickness = new Thickness(active ? 2 : 1);
        }

        if (_wallpaperPresetIndex == 0)
            _wallpaperBox.Background = new SolidColorBrush(Color.FromArgb(255, 229, 234, 240));
        else if (_wallpaperPresetIndex == 1)
            _wallpaperBox.Background = new SolidColorBrush(Color.FromArgb(255, 22, 26, 31));
        else
            _wallpaperBox.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 37, 99, 235), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, 16, 185, 129), Offset = 1 }
                }
            };

        _mockWindowBox.Background = new SolidColorBrush(isDark ? Color.FromArgb(200, 32, 38, 35) : Color.FromArgb(210, 255, 255, 255));
        _mockWindowBox.BorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(160, 68, 78, 72) : Color.FromArgb(180, 198, 209, 222));

        var themeAccent = ThemeManager.ResolveAccentRgb(_personalization);
        var mockVisual = new AppIconColorExtractor.CachedAppVisual
        {
            IconWidth = 16,
            IconHeight = 16,
            IconBgraPixels = [],
            HasDominantColor = true,
            DominantR = _sampleAppColor.R,
            DominantG = _sampleAppColor.G,
            DominantB = _sampleAppColor.B
        };

        var (bgR, bgG, bgB, txtR, txtG, txtB, barR, barG, barB) =
            EdgeBookmarkManager.ResolveColors(style, mockVisual, isDark, themeAccent);

        bool showMiniDock = style.ShapeStyle != BookmarkShapeStyle.LuminousThread;
        bool showExpandedList = !showMiniDock && SelectedLuminousDisplayMode == LuminousDisplayMode.ExpandedList;
        _previewMiniDockBorder.Visibility = showMiniDock ? Visibility.Visible : Visibility.Collapsed;
        _previewExpandedListPanel.Visibility = showExpandedList ? Visibility.Visible : Visibility.Collapsed;
        _previewChipBox.Visibility = (!showMiniDock && !showExpandedList) ? Visibility.Visible : Visibility.Collapsed;

        int activeOpacity = _isPreviewHovered ? style.HoverOpacityPercent : style.IdleOpacityPercent;
        const double stageH = 264.0;
        const double topSafe = 32.0;
        const double botSafe = 12.0;
        const double availH = stageH - topSafe - botSafe;
        const double mockH = 92.0;

        bool iconOnlyPreview = style.ShowIcon && !style.ShowName;
        double bmHeight = showMiniDock
            ? 104.0
            : (showExpandedList
                ? (iconOnlyPreview ? 138.0 : 130.0)
                : (_isPreviewHovered ? 36.0 : 40.0));

        double bmTop = SelectedAnchorMode switch
        {
            BookmarkAnchorMode.Start => topSafe,
            BookmarkAnchorMode.Center => topSafe + Math.Max(0.0, (availH - bmHeight) * 0.5),
            BookmarkAnchorMode.End => topSafe + Math.Max(0.0, availH - bmHeight),
            _ => topSafe + 16.0 // FreeFollow: 偏上自由悬停点，不锁死在正中央
        };

        double rawMockTop = style.Alignment switch
        {
            BookmarkAlignment.Start => bmTop,
            BookmarkAlignment.End => bmTop + bmHeight - mockH,
            _ => bmTop + (bmHeight - mockH) * 0.5
        };
        double mockTop = Math.Clamp(rawMockTop, topSafe, stageH - botSafe - mockH);
        _mockWindowBox.Margin = new Thickness(12, mockTop, 24, 0);

        if (showMiniDock)
        {
            bool solid = style.ColorAccentMode == BookmarkColorAccentMode.SolidFill;
            _previewMiniDockBorder.Margin = new Thickness(0, bmTop, 2, 0);
            _previewMiniDockBorder.Opacity = activeOpacity / 100.0;
            _previewMiniDockBorder.Width = (style.ShowIcon, style.ShowName) switch
            {
                (true, true) => 112,
                (false, true) => 86,
                _ => 34
            };
            _previewMiniDockBorder.Background = new SolidColorBrush(Color.FromArgb(242, bgR, bgG, bgB));
            _previewMiniDockBorder.BorderBrush = new SolidColorBrush(_isPreviewHovered
                ? Color.FromArgb(210, barR, barG, barB)
                : (isDark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(70, 15, 23, 42)));

            for (int i = 0; i < _previewMiniDockSlots.Count; i++)
            {
                var (row, bar, icon, label, appCol, _) = _previewMiniDockSlots[i];
                bool hi = (_isPreviewHovered && i == 0) || solid;
                row.Background = hi
                    ? new SolidColorBrush(Color.FromArgb((byte)(_isPreviewHovered && i == 0 ? 78 : 42), appCol.R, appCol.G, appCol.B))
                    : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
                bar.Visibility = (_isPreviewHovered && i == 0) ? Visibility.Visible : Visibility.Collapsed;
                icon.Visibility = style.ShowIcon ? Visibility.Visible : Visibility.Collapsed;
                label.Visibility = style.ShowName ? Visibility.Visible : Visibility.Collapsed;
                label.Foreground = new SolidColorBrush(Color.FromArgb(255, txtR, txtG, txtB));
                row.HorizontalAlignment = style.ShowName ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            }
            Canvas.SetZIndex(_previewMiniDockBorder, _isTopmostPreview ? 2 : 0);
        }
        else if (showExpandedList)
        {
            bool solid = style.ColorAccentMode == BookmarkColorAccentMode.SolidFill;
            bool iconOnly = style.ShowIcon && !style.ShowName;
            _previewExpandedListPanel.Margin = new Thickness(0, bmTop, 2, 0);
            double baseTagW = iconOnly ? 38 : (style.ShowIcon ? 128 : 106);

            for (int i = 0; i < _previewExpandedTags.Count; i++)
            {
                var (tag, bar, icon, label, appCol, _) = _previewExpandedTags[i];
                bool itemHovered = _hoveredExpandedTagIndex == i;
                tag.Width = itemHovered ? baseTagW + 4 : baseTagW;
                tag.Height = iconOnly ? 30 : 28;
                tag.Opacity = itemHovered ? 1.0 : style.IdleOpacityPercent / 100.0;

                if (solid)
                {
                    var (bgR2, bgG2, bgB2, txR2, txG2, txB2) =
                        AppIconColorExtractor.BuildVibrantBookmarkPalette(appCol.R, appCol.G, appCol.B);
                    tag.Background = new SolidColorBrush(Color.FromArgb(248, bgR2, bgG2, bgB2));
                    tag.BorderBrush = new SolidColorBrush(itemHovered
                        ? Color.FromArgb(220, 255, 255, 255)
                        : Color.FromArgb(72, 255, 255, 255));
                    bar.Visibility = Visibility.Collapsed;
                    icon.Background = new SolidColorBrush(Color.FromArgb(56, txR2, txG2, txB2));
                    icon.BorderBrush = new SolidColorBrush(Color.FromArgb(150, txR2, txG2, txB2));
                    icon.BorderThickness = new Thickness(1);
                    label.Foreground = new SolidColorBrush(Color.FromArgb(255, txR2, txG2, txB2));
                }
                else
                {
                    tag.Background = new SolidColorBrush(isDark
                        ? Color.FromArgb(228, 24, 28, 32)
                        : Color.FromArgb(236, 249, 250, 252));
                    tag.BorderBrush = new SolidColorBrush(itemHovered
                        ? Color.FromArgb(215, appCol.R, appCol.G, appCol.B)
                        : (isDark ? Color.FromArgb(88, 255, 255, 255) : Color.FromArgb(72, 15, 23, 42)));
                    bar.Background = new SolidColorBrush(Color.FromArgb(255, appCol.R, appCol.G, appCol.B));
                    bar.Visibility = Visibility.Visible;
                    icon.Background = new SolidColorBrush(Color.FromArgb(255, appCol.R, appCol.G, appCol.B));
                    icon.BorderBrush = null;
                    icon.BorderThickness = new Thickness(0);
                    label.Foreground = new SolidColorBrush(isDark
                        ? Color.FromArgb(255, 244, 247, 250)
                        : Color.FromArgb(255, 24, 28, 32));
                }

                icon.Visibility = style.ShowIcon ? Visibility.Visible : Visibility.Collapsed;
                label.Visibility = style.ShowName ? Visibility.Visible : Visibility.Collapsed;
            }
            Canvas.SetZIndex(_previewExpandedListPanel, _isTopmostPreview ? 2 : 0);
        }
        else
        {
            bool expanded = _isPreviewHovered;
            bool solid = style.ColorAccentMode == BookmarkColorAccentMode.SolidFill;
            var (pw, ph) = expanded
                ? ((style.ShowIcon, style.ShowName) switch
                {
                    (true, false) => (40, 36),
                    (false, true) => (116, 36),
                    _ => (144, 36)
                })
                : (solid ? (6, 40) : (5, 40));

            _previewChipBox.Width = Math.Clamp(pw, 5, 178);
            _previewChipBox.Height = Math.Clamp(ph, 24, 96);
            _previewChipBox.CornerRadius = !expanded
                ? new CornerRadius(3)
                : new CornerRadius(10, 0, 0, 10);
            _previewChipBox.Background = !expanded
                ? new SolidColorBrush(Color.FromArgb(255, barR, barG, barB))
                : new SolidColorBrush(Color.FromArgb(255, bgR, bgG, bgB));
            _previewChipBox.Opacity = activeOpacity / 100.0;
            _previewChipBox.BorderBrush = new SolidColorBrush(_isPreviewHovered
                ? Color.FromArgb(220, barR, barG, barB)
                : Color.FromArgb(80, 255, 255, 255));
            _previewChipBox.BorderThickness = new Thickness(1);
            _previewChipBox.Margin = new Thickness(0, bmTop, 2, 0);

            _previewChipBar.Background = new SolidColorBrush(Color.FromArgb(255, barR, barG, barB));
            _previewChipBar.Visibility = !expanded ? Visibility.Collapsed : Visibility.Visible;
            _previewChipIcon.Background = new SolidColorBrush(Color.FromArgb(255, _sampleAppColor.R, _sampleAppColor.G, _sampleAppColor.B));
            _previewChipIcon.Visibility = expanded && style.ShowIcon ? Visibility.Visible : Visibility.Collapsed;
            _previewChipText.Visibility = expanded && style.ShowName ? Visibility.Visible : Visibility.Collapsed;
            _previewChipText.Text = _previewAppName;
            _previewChipText.FontSize = 12;
            _previewChipText.Foreground = new SolidColorBrush(Color.FromArgb(255, txtR, txtG, txtB));
            Canvas.SetZIndex(_previewChipBox, _isTopmostPreview ? 2 : 0);
        }

        Canvas.SetZIndex(_mockWindowBox, _isTopmostPreview ? 0 : 2);

        _pillSizeText.Text = style.ShapeStyle == BookmarkShapeStyle.LuminousThread
            ? (SelectedLuminousDisplayMode == LuminousDisplayMode.EdgeSliver
                ? LocalizationService.Tr("独立书签 · 细条", "Individual · Strip")
                : LocalizationService.Tr("独立书签", "Individual Tabs"))
            : LocalizationService.Tr("多窗底座", "Multi-App Dock");
        _pillStateText.Text = _isPreviewHovered
            ? (showExpandedList
                ? LocalizationService.Tr("悬停 100%", "Hover 100%")
                : LocalizationService.Tr($"悬停 {style.HoverOpacityPercent}%", $"Hover {style.HoverOpacityPercent}%"))
            : LocalizationService.Tr($"静默 {style.IdleOpacityPercent}%", $"Idle {style.IdleOpacityPercent}%");
    }

    private static (
        StackPanel Panel,
        List<(Border Tag, Border Bar, Border Icon, TextBlock Label, Color AppColor, string AppName)> Tags)
        BuildExpandedListPreviewControl(string firstAppName, (byte R, byte G, byte B) firstColor)
    {
        var panel = new StackPanel { Spacing = 6 };
        var list = new List<(Border, Border, Border, TextBlock, Color, string)>();

        string shortFirst = firstAppName.Split(' ', '(')[0];
        if (string.IsNullOrWhiteSpace(shortFirst)) shortFirst = "微信";

        var samples = new (Color Col, string Name)[]
        {
            (Color.FromArgb(255, firstColor.R, firstColor.G, firstColor.B), shortFirst),
            (Color.FromArgb(255, 37, 99, 235), "Edge 浏览器"),
            (Color.FromArgb(255, 220, 38, 38), "网易云音乐"),
            (Color.FromArgb(255, 245, 158, 11), "备忘录与日程清单")
        };

        foreach (var (col, name) in samples)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(9, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var icon = new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(col),
                VerticalAlignment = VerticalAlignment.Center
            };
            var label = new TextBlock
            {
                Text = name,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 86,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(icon);
            content.Children.Add(label);
            Grid.SetColumn(content, 0);
            grid.Children.Add(content);

            var bar = new Border
            {
                Width = 3,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(bar, 1);
            grid.Children.Add(bar);

            var tag = new Border
            {
                Width = 128,
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Right,
                CornerRadius = new CornerRadius(8, 0, 0, 8),
                BorderThickness = new Thickness(1),
                Child = grid
            };
            panel.Children.Add(tag);
            list.Add((tag, bar, icon, label, col, name));
        }

        return (panel, list);
    }

    private static (
        Border Dock,
        StackPanel SlotsPanel,
        List<(Border Row, Border Bar, Border Icon, TextBlock Label, Color AppColor, string AppName)> Slots)
        BuildMiniDockPreviewControl(string firstAppName, (byte R, byte G, byte B) firstColor)
    {
        var dock = new Border
        {
            Width = 34,
            CornerRadius = new CornerRadius(12, 0, 0, 12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3, 5, 3, 5)
        };
        var slotsPanel = new StackPanel { Spacing = 4 };
        var slotsList = new List<(Border, Border, Border, TextBlock, Color, string)>();

        string shortFirst = firstAppName.Split(' ', '(')[0];
        if (string.IsNullOrWhiteSpace(shortFirst)) shortFirst = "微信";

        var samples = new (Color Col, string Name)[]
        {
            (Color.FromArgb(255, firstColor.R, firstColor.G, firstColor.B), shortFirst),
            (Color.FromArgb(255, 37, 99, 235), "Edge"),
            (Color.FromArgb(255, 236, 72, 153), "笔记")
        };

        foreach (var (col, name) in samples)
        {
            var rowGrid = new Grid { Height = 28 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(5, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var icon = new Border
            {
                Width = 17,
                Height = 17,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(col),
                VerticalAlignment = VerticalAlignment.Center
            };
            var label = new TextBlock
            {
                Text = name,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = 11.5,
                FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            content.Children.Add(icon);
            content.Children.Add(label);
            Grid.SetColumn(content, 0);
            rowGrid.Children.Add(content);

            var bar = new Border
            {
                Width = 3,
                Height = 14,
                CornerRadius = new CornerRadius(1.5),
                Background = new SolidColorBrush(col),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(bar, 1);
            rowGrid.Children.Add(bar);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                Child = rowGrid
            };
            slotsPanel.Children.Add(rowBorder);
            slotsList.Add((rowBorder, bar, icon, label, col, name));
        }

        dock.Child = slotsPanel;
        return (dock, slotsPanel, slotsList);
    }

    private static (Border Box, Border Bar, Border Icon, TextBlock Text) BuildInteractivePreviewChip(string appName)
    {
        var box = new Border { Clip = null };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(8, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var icon = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock
        {
            Text = appName,
            FontFamily = SettingsUiKit.FontMedium,
            Language = "zh-CN",
            FontWeight = FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = 14
        };
        content.Children.Add(icon);
        content.Children.Add(text);
        Grid.SetColumn(content, 0);
        grid.Children.Add(content);

        var bar = new Border { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        Grid.SetColumn(bar, 1);
        grid.Children.Add(bar);

        box.Child = grid;
        return (box, bar, icon, text);
    }
}
