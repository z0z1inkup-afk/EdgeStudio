using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 720, minWidth: 680, maxWidth: 780, maxHeight: 600);
        ThemeManager.ApplyToDialog(dlg, draft);

        var root = new StackPanel { Width = 680, Spacing = 14 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "软件个性化与外观中心",
            "自定义工作台主题深浅、全局强调色、面板材质与通透度"));

        var bodyGrid = new Grid { ColumnSpacing = 20 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });

        // ── 左侧控制区 ──
        var leftStack = new StackPanel { Spacing = 12 };

        // 卡片 1：主题与色彩
        var themeColorBody = new StackPanel { Spacing = 12 };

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
        var swatchesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        (string Name, string Hex)[] accentPresets =
        [
            ("曜石", "#09090B"),
            ("钴蓝", "#2563EB"),
            ("翡翠", "#10B981"),
            ("琥珀", "#F59E0B"),
            ("紫罗兰", "#8B5CF6"),
            ("珊瑚", "#EF4444")
        ];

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

        foreach (var (name, hex) in accentPresets)
        {
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var btn = new Button
            {
                Height = 28,
                Padding = new Thickness(7, 0, 9, 0),
                CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
                Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252)),
                BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
                BorderThickness = new Thickness(1)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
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
                Text = name,
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });
            btn.Content = row;
            btn.Click += (_, _) =>
            {
                tglSysAccent.IsOn = false;
                txtAccentHex.Text = hex;
            };
            swatchesPanel.Children.Add(btn);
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

        customAccentStack.Children.Add(swatchesPanel);
        customAccentStack.Children.Add(hexRow);
        themeColorBody.Children.Add(customAccentStack);
        leftStack.Children.Add(SettingsUiKit.CreateCard("主题与色彩", themeColorBody));

        // 卡片 2：材质与通透度
        var matBody = new StackPanel { Spacing = 12 };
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

        leftStack.Children.Add(SettingsUiKit.CreateCard("材质与通透度", matBody));
        Grid.SetColumn(leftStack, 0);
        bodyGrid.Children.Add(leftStack);

        // ── 右侧固定 248px 实时预览舞台 ──
        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 14, 14, 14),
            Margin = new Thickness(8, 22, 8, 22)
        };
        var previewStack = new StackPanel { Spacing = 12 };

        var previewHeader = new StackPanel { Spacing = 2 };
        var txtPreviewTitle = new TextBlock
        {
            Text = "EdgeStudio 工作台",
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 14,
            FontWeight = FontWeights.Bold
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
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        previewBtn.Child = txtPreviewBtn;
        previewStack.Children.Add(previewBtn);
        previewCard.Child = previewStack;

        var pillTheme = SettingsUiKit.CreateMetaPill("浅色主题", out var txtPillTheme);
        var pillMaterial = SettingsUiKit.CreateMetaPill("Acrylic 88%", out var txtPillMaterial);
        var previewStage = SettingsUiKit.CreateDesktopPreviewStage(
            248,
            previewCard,
            [pillTheme, pillMaterial],
            "修改参数时主工作台同步实时预览，取消将完整还原",
            out var wallpaperBox);
        Grid.SetColumn(previewStage, 1);
        bodyGrid.Children.Add(previewStage);

        root.Children.Add(bodyGrid);

        void SyncDraftAndPreview()
        {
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
            swatchesPanel.Opacity = draft.UseSystemAccent ? 0.65 : 1.0;
            sldOpacity.IsEnabled = draft.BackdropMode != AppBackdropMode.Solid;

            ThemeManager.ApplyToDialog(dlg, draft);
            applyLivePreview(draft);

            bool dark = ThemeManager.ResolveIsDark(draft);
            var (ar, ag, ab) = ThemeManager.ResolveAccentRgb(draft);
            var (tr, tg, tb) = AppIconColorExtractor.ResolveReadableTextColor(ar, ag, ab);

            SettingsUiKit.RefreshWallpaperBrush(wallpaperBox, dark);
            segTheme.RefreshTheme();
            segBackdrop.RefreshTheme();

            byte cardAlpha = draft.BackdropMode == AppBackdropMode.Solid
                ? (byte)255
                : (byte)Math.Clamp((int)Math.Round(draft.PanelOpacityPercent * 2.55), 150, 255);
            previewCard.Background = new SolidColorBrush(dark
                ? Color.FromArgb(cardAlpha, 27, 32, 29)
                : Color.FromArgb(cardAlpha, 249, 250, 252));
            previewCard.BorderBrush = new SolidColorBrush(dark
                ? Color.FromArgb(255, 61, 71, 66)
                : Color.FromArgb(255, 201, 211, 223));
            txtPreviewTitle.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 244, 244, 245)
                : Color.FromArgb(255, 9, 9, 11));
            txtPreviewSub.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 161, 161, 170)
                : Color.FromArgb(255, 90, 99, 112));
            previewMockBar.Background = new SolidColorBrush(dark
                ? Color.FromArgb(255, 35, 41, 37)
                : Color.FromArgb(255, 235, 240, 245));
            txtMockItem.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 212, 212, 216)
                : Color.FromArgb(255, 39, 39, 42));

            txtPillTheme.Text = dark ? "深色主题" : "浅色主题";
            txtPillMaterial.Text = draft.BackdropMode switch
            {
                AppBackdropMode.Mica => ThemeManager.IsMicaSupported ? "Mica 云母" : "Acrylic 降级",
                AppBackdropMode.Solid => "极简纯色",
                _ => $"Acrylic {draft.PanelOpacityPercent}%"
            };

            previewBtn.Background = new SolidColorBrush(Color.FromArgb(255, ar, ag, ab));
            txtPreviewBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, tr, tg, tb));
        }

        segTheme.SelectionChanged += _ => SyncDraftAndPreview();
        tglSysAccent.Toggled += (_, _) => SyncDraftAndPreview();
        txtAccentHex.TextChanged += (_, _) => SyncDraftAndPreview();
        segBackdrop.SelectionChanged += _ => SyncDraftAndPreview();
        sldOpacity.ValueChanged += (_, _) => SyncDraftAndPreview();
        SyncDraftAndPreview();

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
        {
            config.Personalization = snapshot;
            applyLivePreview(snapshot);
            return false;
        }

        draft.Normalize();
        config.Personalization = draft;
        applyLivePreview(draft);
        return true;
    }

    public static async Task<bool> ShowBookmarkSettingsDialogAsync(
        XamlRoot xamlRoot,
        AppConfig config,
        Action<bool>? onTopmostPreviewChanged = null)
    {
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot);
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 760, minWidth: 720, maxWidth: 820, maxHeight: 620);
        ThemeManager.ApplyToDialog(dlg, config.Personalization);

        var root = new StackPanel { Width = 720, Spacing = 14 };

        var tabBar = new SegmentedControlHost(
            [
                new SegmentedOption("常规与交互"),
                new SegmentedOption("书签外观")
            ],
            initialIndex: 0,
            compact: true,
            fixedWidth: 216);

        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            "边缘书签设置",
            "配置贴边书签的唤出方式、遮挡层级与全局默认外观",
            rightControl: tabBar.Root));

        bool initialTopmost = config.Bookmark.IsBookmarkTopmost;
        var styleEditor = new BookmarkStyleEditorControl(
            config.Bookmark.DefaultStyle,
            config.Personalization,
            previewAppName: "微信 (Weixin)",
            sampleAppColor: (7, 193, 96),
            initialIsTopmost: initialTopmost);

        // ── Tab 1：常规与交互（零滚动舒适卡片）──
        var tabGeneral = new StackPanel { Spacing = 12 };

        var trigBody = new StackPanel { Spacing = 12 };
        var trigModeRow = new StackPanel { Spacing = 6 };
        trigModeRow.Children.Add(SettingsUiKit.CreateFieldLabel("书签唤出方式"));
        var segTrigger = new SegmentedControlHost(
            [
                new SegmentedOption("悬停或点击"),
                new SegmentedOption("仅鼠标悬停"),
                new SegmentedOption("仅左键点击")
            ],
            initialIndex: config.Bookmark.TriggerMode switch
            {
                BookmarkTriggerMode.Hover => 1,
                BookmarkTriggerMode.Click => 2,
                _ => 0
            },
            compact: true);
        trigModeRow.Children.Add(segTrigger.Root);
        trigBody.Children.Add(trigModeRow);

        var (delayRow, sldDelay, _, _) = SettingsUiKit.CreateSliderRow(
            "悬停防误触延迟",
            "鼠标停留在书签上超过该时长后自动展开对应窗口",
            0,
            800,
            10,
            config.Bookmark.HoverDelayMs,
            v => $"{Math.Round(v):0}ms",
            valueWidth: 48);
        sldDelay.IsEnabled = segTrigger.SelectedIndex != 2;
        trigBody.Children.Add(delayRow);

        segTrigger.SelectionChanged += idx =>
        {
            sldDelay.IsEnabled = idx != 2;
        };

        tabGeneral.Children.Add(SettingsUiKit.CreateCard("唤出与防误触", trigBody));

        var behaviorBody = new StackPanel { Spacing = 12 };
        var (zeroPeekRow, tglZeroPeek, _) = SettingsUiKit.CreateToggleRow(
            "启用书签时自动隐藏原窗口露边",
            "收拢露边至 0px，仅保留整洁书签",
            config.Bookmark.HideWindowPeekWhenActive);
        behaviorBody.Children.Add(zeroPeekRow);

        behaviorBody.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        });

        var (occludeRow, tglAllowOcclude, _) = SettingsUiKit.CreateToggleRow(
            "允许书签被其他窗口遮挡",
            "关闭时书签将始终保持置顶显示",
            !initialTopmost,
            allowOcclude =>
            {
                bool topmost = !allowOcclude;
                styleEditor.SetTopmostPreview(topmost);
                onTopmostPreviewChanged?.Invoke(topmost);
            });
        behaviorBody.Children.Add(occludeRow);

        tabGeneral.Children.Add(SettingsUiKit.CreateCard("贴边与显示策略", behaviorBody));

        // ── Tab 2：书签外观（双栏左控右览）──
        var tabAppearance = styleEditor.RootElement;
        tabAppearance.Visibility = Visibility.Collapsed;

        var bodyHost = new Grid();
        bodyHost.Children.Add(tabGeneral);
        bodyHost.Children.Add(tabAppearance);
        root.Children.Add(bodyHost);

        tabBar.SelectionChanged += idx =>
        {
            tabGeneral.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            tabAppearance.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        };

        dlg.Content = root;

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.Bookmark.TriggerMode = segTrigger.SelectedIndex switch
        {
            1 => BookmarkTriggerMode.Hover,
            2 => BookmarkTriggerMode.Click,
            _ => BookmarkTriggerMode.HoverOrClick
        };
        config.Bookmark.HoverDelayMs = Math.Clamp((int)Math.Round(sldDelay.Value), 0, 800);
        config.Bookmark.HideWindowPeekWhenActive = tglZeroPeek.IsOn;
        config.Bookmark.IsBookmarkTopmost = !tglAllowOcclude.IsOn;
        config.Bookmark.DefaultStyle = styleEditor.BuildStyle();
        config.Bookmark.Normalize();
        return true;
    }

    internal static FrameworkElement CreateFieldLabel(string text, string? hint = null) =>
        SettingsUiKit.CreateFieldLabel(text, hint);
}

/// <summary>
/// 可复用的书签外观编辑器与右栏交互式实时预览控件（支持全局默认与单软件规则独立覆盖）。
/// </summary>
public sealed class BookmarkStyleEditorControl
{
    public Grid RootElement { get; }

    private readonly BookmarkStyleSettings _draft;
    private readonly PersonalizationSettings _personalization;
    private readonly string _previewAppName;
    private readonly (byte R, byte G, byte B) _sampleAppColor;

    private readonly StackPanel _leftControlsRoot;
    private readonly ComboBox _cmbColorMode;
    private readonly ComboBox _cmbColorScope;
    private readonly TextBox _txtCustomHex;
    private readonly StackPanel _customColorRow;
    private readonly ComboBox _cmbSizePreset;
    private readonly ComboBox _cmbOrientation;
    private readonly SegmentedControlHost _segContent;
    private readonly SegmentedControlHost _segAlignment;
    private readonly Expander _advancedExpander;
    private readonly StackPanel _customSizeHost;
    private readonly Slider _sldCustomW;
    private readonly Slider _sldCustomH;
    private readonly Slider _sldRadius;
    private readonly Slider _sldFontSize;
    private readonly Slider _sldIdleOpacity;
    private readonly Slider _sldHoverOpacity;

    private readonly Border _wallpaperBox;
    private readonly Border _mockWindowBox;
    private readonly Border _previewChipBox;
    private readonly Border _previewChipBar;
    private readonly Border _previewChipIcon;
    private readonly TextBlock _previewChipText;
    private readonly TextBlock _pillSizeText;
    private readonly TextBlock _pillStateText;

    private bool _isTopmostPreview;
    private bool _isPreviewHovered;
    private bool _syncingSliders;

    public BookmarkStyleEditorControl(
        BookmarkStyleSettings initialStyle,
        PersonalizationSettings personalization,
        string previewAppName,
        (byte R, byte G, byte B) sampleAppColor,
        bool initialIsTopmost = true)
    {
        _draft = initialStyle.Clone();
        _personalization = personalization;
        _previewAppName = previewAppName;
        _sampleAppColor = sampleAppColor;
        _isTopmostPreview = initialIsTopmost;

        RootElement = new Grid { ColumnSpacing = 20 };
        RootElement.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        RootElement.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });

        // ── 左侧控制区 ──
        _leftControlsRoot = new StackPanel { Spacing = 10 };

        // 1. 配色设置（2 列等宽）
        var colorGrid = new Grid { ColumnSpacing = 12 };
        colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colColorMode = new StackPanel { Spacing = 5 };
        colColorMode.Children.Add(SettingsUiKit.CreateFieldLabel("配色来源"));
        _cmbColorMode = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius)
        };
        _cmbColorMode.Items.Add(new ComboBoxItem { Content = "自动提取软件主色调" });
        _cmbColorMode.Items.Add(new ComboBoxItem { Content = "跟随全局主题强调色" });
        _cmbColorMode.Items.Add(new ComboBoxItem { Content = "自定义纯色" });
        _cmbColorMode.SelectedIndex = _draft.ColorMode switch
        {
            BookmarkColorMode.FollowTheme => 1,
            BookmarkColorMode.CustomColor => 2,
            _ => 0
        };
        colColorMode.Children.Add(_cmbColorMode);
        Grid.SetColumn(colColorMode, 0);
        colorGrid.Children.Add(colColorMode);

        var colScope = new StackPanel { Spacing = 5 };
        colScope.Children.Add(SettingsUiKit.CreateFieldLabel("色彩应用风格"));
        _cmbColorScope = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius)
        };
        _cmbColorScope.Items.Add(new ComboBoxItem { Content = "柔和全底色填充" });
        _cmbColorScope.Items.Add(new ComboBoxItem { Content = "主题底色 + 主色边条" });
        _cmbColorScope.SelectedIndex = _draft.ColorScope == BookmarkColorScope.AccentBarOnly ? 1 : 0;
        colScope.Children.Add(_cmbColorScope);
        Grid.SetColumn(colScope, 1);
        colorGrid.Children.Add(colScope);
        _leftControlsRoot.Children.Add(colorGrid);

        // 自定义书签纯色条
        _customColorRow = new StackPanel { Spacing = 5 };
        var swatchBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _txtCustomHex = new TextBox
        {
            Text = _draft.CustomColorHex,
            Width = 104,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            PlaceholderText = "#3B82F6"
        };
        foreach (string hex in new[] { "#3B82F6", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#09090B" })
        {
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var sb = new Button
            {
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.FromArgb(255, r, g, b)),
                BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
                BorderThickness = new Thickness(1)
            };
            sb.Click += (_, _) => _txtCustomHex.Text = hex;
            swatchBar.Children.Add(sb);
        }
        swatchBar.Children.Add(_txtCustomHex);
        _customColorRow.Children.Add(SettingsUiKit.CreateFieldLabel("自定义书签色值"));
        _customColorRow.Children.Add(swatchBar);
        _leftControlsRoot.Children.Add(_customColorRow);

        // 2. 尺寸与方向（2 列等宽）
        var sizeGrid = new Grid { ColumnSpacing = 12 };
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colPreset = new StackPanel { Spacing = 5 };
        colPreset.Children.Add(SettingsUiKit.CreateFieldLabel("书签尺寸预设"));
        _cmbSizePreset = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius)
        };
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "紧凑 (104×28)" });
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "标准 (126×32)" });
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "宽松 (152×38)" });
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "自定义宽高" });
        _cmbSizePreset.SelectedIndex = _draft.SizePreset switch
        {
            BookmarkSizePreset.Compact => 0,
            BookmarkSizePreset.Relaxed => 2,
            BookmarkSizePreset.Custom => 3,
            _ => 1
        };
        colPreset.Children.Add(_cmbSizePreset);
        Grid.SetColumn(colPreset, 0);
        sizeGrid.Children.Add(colPreset);

        var colOrient = new StackPanel { Spacing = 5 };
        colOrient.Children.Add(SettingsUiKit.CreateFieldLabel("左右贴边排版方向"));
        _cmbOrientation = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius)
        };
        _cmbOrientation.Items.Add(new ComboBoxItem { Content = "横向紧凑胶囊" });
        _cmbOrientation.Items.Add(new ComboBoxItem { Content = "纵向竖排标签" });
        _cmbOrientation.SelectedIndex = _draft.SideOrientation == BookmarkSideOrientation.Vertical ? 1 : 0;
        colOrient.Children.Add(_cmbOrientation);
        Grid.SetColumn(colOrient, 1);
        sizeGrid.Children.Add(colOrient);
        _leftControlsRoot.Children.Add(sizeGrid);

        // 3. 显示内容（防呆 3 选 1 分段控制）
        var contentGroup = new StackPanel { Spacing = 5 };
        contentGroup.Children.Add(SettingsUiKit.CreateFieldLabel("显示内容"));
        int initContentIdx = (_draft.ShowIcon, _draft.ShowName) switch
        {
            (true, false) => 1,
            (false, true) => 2,
            _ => 0
        };
        _segContent = new SegmentedControlHost(
            [
                new SegmentedOption("图标 + 名称"),
                new SegmentedOption("仅图标"),
                new SegmentedOption("仅名称")
            ],
            initialIndex: initContentIdx,
            compact: true);
        contentGroup.Children.Add(_segContent.Root);
        _leftControlsRoot.Children.Add(contentGroup);

        // 4. 书签相对窗口对齐位置（3 格矢量图标按钮组）
        var alignGroup = new StackPanel { Spacing = 5 };
        var alignLbl = SettingsUiKit.CreateFieldLabel("相对窗口对齐位置", "左右对应上/中/下，上下对应左/中/右");
        ToolTipService.SetToolTip(alignLbl, "左右贴边对应上/中/下，上下贴边对应左/中/右");
        alignGroup.Children.Add(alignLbl);

        _segAlignment = new SegmentedControlHost(
            [
                new SegmentedOption("左 / 顶端", sel => SettingsUiKit.CreateAlignmentIcon(BookmarkAlignment.Start, sel), "左右贴边为顶端对齐，上下贴边为左端对齐"),
                new SegmentedOption("居中", sel => SettingsUiKit.CreateAlignmentIcon(BookmarkAlignment.Center, sel), "相对窗口中心对齐"),
                new SegmentedOption("右 / 底端", sel => SettingsUiKit.CreateAlignmentIcon(BookmarkAlignment.End, sel), "左右贴边为底端对齐，上下贴边为右端对齐")
            ],
            initialIndex: _draft.Alignment switch
            {
                BookmarkAlignment.Center => 1,
                BookmarkAlignment.End => 2,
                _ => 0
            },
            compact: true);
        alignGroup.Children.Add(_segAlignment.Root);
        _leftControlsRoot.Children.Add(alignGroup);

        // 5. 高级视觉微调（默认折叠 Expander，Slider + 44px 右对齐数值）
        var advBody = new StackPanel { Spacing = 8, Padding = new Thickness(0, 4, 0, 0) };

        _customSizeHost = new StackPanel { Spacing = 8 };
        var (cwRow, sldCw, _, _) = SettingsUiKit.CreateSliderRow("自定义宽度", null, 36, 320, 2, _draft.CustomWidth, v => $"{Math.Round(v):0}px");
        var (chRow, sldCh, _, _) = SettingsUiKit.CreateSliderRow("自定义高度", null, 24, 240, 2, _draft.CustomHeight, v => $"{Math.Round(v):0}px");
        _sldCustomW = sldCw;
        _sldCustomH = sldCh;
        _customSizeHost.Children.Add(cwRow);
        _customSizeHost.Children.Add(chRow);
        advBody.Children.Add(_customSizeHost);

        var (radRow, sldRad, _, _) = SettingsUiKit.CreateSliderRow("圆角弧度", null, 0, 20, 1, _draft.CornerRadius, v => $"{Math.Round(v):0}px");
        var (fontRow, sldFont, _, _) = SettingsUiKit.CreateSliderRow("文字字号", null, 10, 18, 1, _draft.FontSize, v => $"{Math.Round(v):0}px");
        var (idleRow, sldIdle, _, _) = SettingsUiKit.CreateSliderRow("闲置透明度", null, 25, 100, 1, _draft.IdleOpacityPercent, v => $"{Math.Round(v):0}%");
        var (hoverRow, sldHover, _, _) = SettingsUiKit.CreateSliderRow("悬停透明度", null, 45, 100, 1, _draft.HoverOpacityPercent, v => $"{Math.Round(v):0}%");

        _sldRadius = sldRad;
        _sldFontSize = sldFont;
        _sldIdleOpacity = sldIdle;
        _sldHoverOpacity = sldHover;

        advBody.Children.Add(radRow);
        advBody.Children.Add(fontRow);
        advBody.Children.Add(idleRow);
        advBody.Children.Add(hoverRow);

        _advancedExpander = new Expander
        {
            Header = "高级视觉微调",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
            IsExpanded = _draft.SizePreset == BookmarkSizePreset.Custom,
            Content = advBody
        };
        _leftControlsRoot.Children.Add(_advancedExpander);

        var leftScroll = new ScrollViewer
        {
            MaxHeight = 430,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 4, 0),
            Content = _leftControlsRoot
        };
        Grid.SetColumn(leftScroll, 0);
        RootElement.Children.Add(leftScroll);

        // ── 右侧实时交互预览舞台（固定 Width=248）──
        var stageCanvas = new Grid { Height = 236 };

        // 模拟屏幕贴边边缘线
        var edgeGuide = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 10, 0, 10),
            CornerRadius = new CornerRadius(1),
            Background = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
            Opacity = 0.55
        };

        // 模拟贴边软件窗口轮廓（展示相对对齐与置顶/遮挡关系）
        _mockWindowBox = new Border
        {
            Width = 144,
            Height = 176,
            Margin = new Thickness(24, 30, 12, 30),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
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
                        Width = 52,
                        Height = 6,
                        CornerRadius = new CornerRadius(3),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Background = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(140, 90, 99, 112)),
                        Opacity = 0.45
                    },
                    new Border
                    {
                        Width = 88,
                        Height = 5,
                        CornerRadius = new CornerRadius(2.5),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Background = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(110, 90, 99, 112)),
                        Opacity = 0.28
                    }
                }
            }
        };

        (_previewChipBox, _previewChipBar, _previewChipIcon, _previewChipText) = BuildInteractivePreviewChip(previewAppName);
        _previewChipBox.HorizontalAlignment = HorizontalAlignment.Left;
        _previewChipBox.Margin = new Thickness(2, 30, 0, 30);
        _previewChipBox.OpacityTransition = new ScalarTransition
        {
            Duration = TimeSpan.FromMilliseconds(160)
        };
        _previewChipBox.PointerEntered += (_, _) =>
        {
            _isPreviewHovered = true;
            UpdatePreviewVisualsOnly();
        };
        _previewChipBox.PointerExited += (_, _) =>
        {
            _isPreviewHovered = false;
            UpdatePreviewVisualsOnly();
        };

        stageCanvas.Children.Add(edgeGuide);
        stageCanvas.Children.Add(_mockWindowBox);
        stageCanvas.Children.Add(_previewChipBox);

        var pillSize = SettingsUiKit.CreateMetaPill("126×32px", out _pillSizeText);
        var pillState = SettingsUiKit.CreateMetaPill("闲置 84%", out _pillStateText);
        var previewStage = SettingsUiKit.CreateDesktopPreviewStage(
            248,
            stageCanvas,
            [pillSize, pillState],
            "将鼠标悬停在书签上可预览透明过渡效果",
            out _wallpaperBox);
        Grid.SetColumn(previewStage, 1);
        RootElement.Children.Add(previewStage);

        // 事件绑定
        _cmbColorMode.SelectionChanged += (_, _) => UpdatePreview();
        _cmbColorScope.SelectionChanged += (_, _) => UpdatePreview();
        _txtCustomHex.TextChanged += (_, _) => UpdatePreview();
        _cmbSizePreset.SelectionChanged += (_, _) =>
        {
            if (_cmbSizePreset.SelectedIndex == 3)
                _advancedExpander.IsExpanded = true;
            UpdatePreview();
        };
        _cmbOrientation.SelectionChanged += (_, _) => UpdatePreview();
        _segContent.SelectionChanged += _ => UpdatePreview();
        _segAlignment.SelectionChanged += _ => UpdatePreview();
        _sldCustomW.ValueChanged += (_, _) => UpdatePreview();
        _sldCustomH.ValueChanged += (_, _) => UpdatePreview();
        _sldRadius.ValueChanged += (_, _) => UpdatePreview();
        _sldFontSize.ValueChanged += (_, _) => UpdatePreview();

        _sldIdleOpacity.ValueChanged += (_, e) =>
        {
            if (_syncingSliders) return;
            _syncingSliders = true;
            try
            {
                if (e.NewValue > _sldHoverOpacity.Value)
                    _sldHoverOpacity.Value = Math.Clamp(e.NewValue, 45, 100);
            }
            finally { _syncingSliders = false; }
            UpdatePreview();
        };

        _sldHoverOpacity.ValueChanged += (_, e) =>
        {
            if (_syncingSliders) return;
            _syncingSliders = true;
            try
            {
                if (e.NewValue < _sldIdleOpacity.Value)
                    _sldIdleOpacity.Value = Math.Clamp(e.NewValue, 25, 100);
            }
            finally { _syncingSliders = false; }
            UpdatePreview();
        };

        UpdatePreview();
    }

    public void SetIsEditable(bool editable)
    {
        _leftControlsRoot.IsHitTestVisible = editable;
        _leftControlsRoot.Opacity = editable ? 1.0 : 0.48;
    }

    public void SetTopmostPreview(bool isTopmost)
    {
        if (_isTopmostPreview == isTopmost) return;
        _isTopmostPreview = isTopmost;
        UpdatePreviewVisualsOnly();
    }

    public void RefreshTheme()
    {
        _segContent.RefreshTheme();
        _segAlignment.RefreshTheme();
        UpdatePreviewVisualsOnly();
    }

    public BookmarkStyleSettings BuildStyle()
    {
        _draft.ColorMode = _cmbColorMode.SelectedIndex switch
        {
            1 => BookmarkColorMode.FollowTheme,
            2 => BookmarkColorMode.CustomColor,
            _ => BookmarkColorMode.AutoAppColor
        };
        _draft.ColorScope = _cmbColorScope.SelectedIndex == 1
            ? BookmarkColorScope.AccentBarOnly
            : BookmarkColorScope.SoftFill;
        _draft.CustomColorHex = PinBorderSettings.NormalizeHexColor(_txtCustomHex.Text, _draft.CustomColorHex);
        _draft.SizePreset = _cmbSizePreset.SelectedIndex switch
        {
            0 => BookmarkSizePreset.Compact,
            2 => BookmarkSizePreset.Relaxed,
            3 => BookmarkSizePreset.Custom,
            _ => BookmarkSizePreset.Standard
        };
        _draft.SideOrientation = _cmbOrientation.SelectedIndex == 1
            ? BookmarkSideOrientation.Vertical
            : BookmarkSideOrientation.Horizontal;
        _draft.Alignment = _segAlignment.SelectedIndex switch
        {
            1 => BookmarkAlignment.Center,
            2 => BookmarkAlignment.End,
            _ => BookmarkAlignment.Start
        };

        (_draft.ShowIcon, _draft.ShowName) = _segContent.SelectedIndex switch
        {
            1 => (true, false),
            2 => (false, true),
            _ => (true, true)
        };

        _draft.CustomWidth = Math.Clamp((int)Math.Round(_sldCustomW.Value), 36, 320);
        _draft.CustomHeight = Math.Clamp((int)Math.Round(_sldCustomH.Value), 24, 240);
        _draft.CornerRadius = Math.Clamp((int)Math.Round(_sldRadius.Value), 0, 20);
        _draft.FontSize = Math.Clamp((int)Math.Round(_sldFontSize.Value), 10, 18);
        _draft.IdleOpacityPercent = Math.Clamp((int)Math.Round(_sldIdleOpacity.Value), 25, 100);
        _draft.HoverOpacityPercent = Math.Clamp((int)Math.Round(_sldHoverOpacity.Value), 45, 100);
        _draft.Normalize();
        return _draft.Clone();
    }

    private void UpdatePreview()
    {
        var style = BuildStyle();
        _customColorRow.Visibility = style.ColorMode == BookmarkColorMode.CustomColor ? Visibility.Visible : Visibility.Collapsed;
        _customSizeHost.Visibility = style.SizePreset == BookmarkSizePreset.Custom ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreviewVisualsOnly(style);
    }

    private void UpdatePreviewVisualsOnly(BookmarkStyleSettings? prebuilt = null)
    {
        var style = prebuilt ?? BuildStyle();
        bool isDark = ThemeManager.ResolveIsDark(_personalization);
        SettingsUiKit.RefreshWallpaperBrush(_wallpaperBox, isDark);

        _mockWindowBox.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(200, 32, 38, 35)
            : Color.FromArgb(210, 255, 255, 255));
        _mockWindowBox.BorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(160, 68, 78, 72)
            : Color.FromArgb(180, 198, 209, 222));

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

        var (w, h) = style.ResolveDimensions(DockEdge.Left);
        bool verticalSide = style.SideOrientation == BookmarkSideOrientation.Vertical && style.ShowName;

        _previewChipBox.Width = verticalSide ? Math.Clamp(w, 28, 48) : Math.Clamp(w, 30, 190);
        _previewChipBox.Height = verticalSide ? Math.Clamp(h, 64, 128) : Math.Clamp(h, 24, 48);
        _previewChipBox.CornerRadius = new CornerRadius(0, style.CornerRadius, style.CornerRadius, 0);
        _previewChipBox.Background = new SolidColorBrush(Color.FromArgb(255, bgR, bgG, bgB));
        int activeOpacity = _isPreviewHovered ? style.HoverOpacityPercent : style.IdleOpacityPercent;
        _previewChipBox.Opacity = activeOpacity / 100.0;
        _previewChipBox.BorderBrush = new SolidColorBrush(_isPreviewHovered
            ? Color.FromArgb(230, barR, barG, barB)
            : Color.FromArgb(95, txtR, txtG, txtB));
        _previewChipBox.BorderThickness = new Thickness(1);
        _previewChipBox.VerticalAlignment = style.Alignment switch
        {
            BookmarkAlignment.Center => VerticalAlignment.Center,
            BookmarkAlignment.End => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Top
        };

        _previewChipBar.Background = new SolidColorBrush(Color.FromArgb(255, barR, barG, barB));
        _previewChipIcon.Background = new SolidColorBrush(Color.FromArgb(255, _sampleAppColor.R, _sampleAppColor.G, _sampleAppColor.B));
        _previewChipIcon.Visibility = style.ShowIcon ? Visibility.Visible : Visibility.Collapsed;

        _previewChipText.Visibility = style.ShowName ? Visibility.Visible : Visibility.Collapsed;
        _previewChipText.Text = verticalSide ? string.Join("\n", _previewAppName.Take(4)) : _previewAppName;
        _previewChipText.FontSize = style.FontSize;
        _previewChipText.Foreground = new SolidColorBrush(Color.FromArgb(255, txtR, txtG, txtB));

        Canvas.SetZIndex(_previewChipBox, _isTopmostPreview ? 2 : 0);
        Canvas.SetZIndex(_mockWindowBox, _isTopmostPreview ? 0 : 2);

        _pillSizeText.Text = $"{w}×{h}px";
        _pillStateText.Text = _isPreviewHovered
            ? $"悬停 {style.HoverOpacityPercent}%"
            : $"闲置 {style.IdleOpacityPercent}%";
    }

    private static (Border Box, Border Bar, Border Icon, TextBlock Text) BuildInteractivePreviewChip(string appName)
    {
        var box = new Border { Clip = null };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        Grid.SetColumn(bar, 0);
        grid.Children.Add(bar);

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(7, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var icon = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock
        {
            Text = appName,
            FontFamily = SettingsUiKit.EditorialFont,
            Language = "zh-CN",
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = 14
        };
        content.Children.Add(icon);
        content.Children.Add(text);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        box.Child = grid;
        return (box, bar, icon, text);
    }
}
