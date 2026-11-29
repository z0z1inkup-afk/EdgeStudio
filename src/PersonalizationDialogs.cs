using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
        ThemeManager.ApplyToDialog(dlg, draft);

        var root = new StackPanel { Width = 476, Spacing = 16, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(PreferenceDialogs.CreateDialogHeader(
            "软件个性化与外观中心",
            "自定义工作台与托盘面板的浅色/深色主题、全局强调色、背景材质与通透度（兼容 Win10 与 Win11）"));
        root.Children.Add(new Border { Height = 1, Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 241, 242, 244)) });

        // Live Preview Card
        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 14)
        };
        var previewRow = new Grid { ColumnSpacing = 12 };
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var previewTexts = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var txtPreviewTitle = new TextBlock { Text = "EdgeStudio 实时外观预览", FontSize = 14, FontWeight = FontWeights.Bold };
        var txtPreviewSub = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        previewTexts.Children.Add(txtPreviewTitle);
        previewTexts.Children.Add(txtPreviewSub);
        Grid.SetColumn(previewTexts, 0);

        var previewBtn = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 7, 12, 7),
            VerticalAlignment = VerticalAlignment.Center
        };
        var txtPreviewBtn = new TextBlock { Text = "主按钮示例", FontSize = 12, FontWeight = FontWeights.Bold };
        previewBtn.Child = txtPreviewBtn;
        Grid.SetColumn(previewBtn, 1);

        previewRow.Children.Add(previewTexts);
        previewRow.Children.Add(previewBtn);
        previewCard.Child = previewRow;
        root.Children.Add(previewCard);

        // Theme Mode
        var themeSection = new StackPanel { Spacing = 8 };
        themeSection.Children.Add(CreateFieldLabel("界面主题模式"));
        var cmbTheme = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        cmbTheme.Items.Add(new ComboBoxItem { Content = "跟随 Windows 系统深浅色（推荐）" });
        cmbTheme.Items.Add(new ComboBoxItem { Content = "始终浅色模式 (Light)" });
        cmbTheme.Items.Add(new ComboBoxItem { Content = "始终深色模式 (Dark)" });
        cmbTheme.SelectedIndex = draft.ThemeMode switch
        {
            AppThemeMode.Light => 1,
            AppThemeMode.Dark => 2,
            _ => 0
        };
        themeSection.Children.Add(cmbTheme);
        root.Children.Add(themeSection);

        // Global Accent Color
        var accentSection = new StackPanel { Spacing = 8 };
        accentSection.Children.Add(CreateFieldLabel("全局强调色（作用于按钮、开关及主题色书签）"));
        var chkSysAccent = new CheckBox
        {
            Content = "自动跟随 Windows 系统主题强调色",
            IsChecked = draft.UseSystemAccent,
            FontSize = 13
        };
        accentSection.Children.Add(chkSysAccent);

        var txtAccentHex = new TextBox
        {
            Text = draft.AccentColorHex,
            Width = 120,
            CornerRadius = new CornerRadius(8),
            PlaceholderText = "#2563EB"
        };

        var swatchesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        (string Name, string Hex)[] accentPresets =
        [
            ("曜石", "#09090B"),
            ("钴蓝", "#2563EB"),
            ("翡翠", "#10B981"),
            ("琥珀", "#F59E0B"),
            ("紫罗兰", "#8B5CF6"),
            ("珊瑚", "#EF4444")
        ];

        foreach (var (name, hex) in accentPresets)
        {
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var btn = new Button
            {
                Height = 30,
                Padding = new Thickness(8, 0, 10, 0),
                CornerRadius = new CornerRadius(8),
                Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
                BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231)),
                BorderThickness = new Thickness(1)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            row.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(255, r, g, b)),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock { Text = name, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            btn.Content = row;
            btn.Click += (_, _) =>
            {
                chkSysAccent.IsChecked = false;
                txtAccentHex.Text = hex;
            };
            swatchesPanel.Children.Add(btn);
        }
        accentSection.Children.Add(swatchesPanel);

        var customAccentRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        customAccentRow.Children.Add(new TextBlock
        {
            Text = "自定义色值：",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122))
        });
        customAccentRow.Children.Add(txtAccentHex);
        accentSection.Children.Add(customAccentRow);
        root.Children.Add(accentSection);

        // Backdrop & Opacity
        var matGrid = new Grid { ColumnSpacing = 14 };
        matGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        matGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colBackdrop = new StackPanel { Spacing = 6 };
        colBackdrop.Children.Add(CreateFieldLabel("窗口材质偏好"));
        var cmbBackdrop = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        cmbBackdrop.Items.Add(new ComboBoxItem { Content = "亚克力磨砂 (Acrylic)" });
        cmbBackdrop.Items.Add(new ComboBoxItem
        {
            Content = ThemeManager.IsMicaSupported
                ? "云母材质 (Mica · Win11)"
                : "云母材质 (Win10 自动降级亚克力)"
        });
        cmbBackdrop.Items.Add(new ComboBoxItem { Content = "极简纯色 (无透明)" });
        cmbBackdrop.SelectedIndex = draft.BackdropMode switch
        {
            AppBackdropMode.Mica => 1,
            AppBackdropMode.Solid => 2,
            _ => 0
        };
        colBackdrop.Children.Add(cmbBackdrop);
        Grid.SetColumn(colBackdrop, 0);
        matGrid.Children.Add(colBackdrop);

        var colOpacity = new StackPanel { Spacing = 6 };
        colOpacity.Children.Add(CreateFieldLabel("面板不透明度 (60~100%)"));
        var numOpacity = new NumberBox
        {
            Value = draft.PanelOpacityPercent,
            Minimum = 60,
            Maximum = 100,
            SmallChange = 4,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            CornerRadius = new CornerRadius(8)
        };
        colOpacity.Children.Add(numOpacity);
        Grid.SetColumn(colOpacity, 1);
        matGrid.Children.Add(colOpacity);
        root.Children.Add(matGrid);

        void SyncDraftAndPreview()
        {
            draft.ThemeMode = cmbTheme.SelectedIndex switch
            {
                1 => AppThemeMode.Light,
                2 => AppThemeMode.Dark,
                _ => AppThemeMode.System
            };
            draft.UseSystemAccent = chkSysAccent.IsChecked == true;
            draft.AccentColorHex = PinBorderSettings.NormalizeHexColor(txtAccentHex.Text, draft.AccentColorHex);
            draft.BackdropMode = cmbBackdrop.SelectedIndex switch
            {
                1 => AppBackdropMode.Mica,
                2 => AppBackdropMode.Solid,
                _ => AppBackdropMode.Acrylic
            };
            draft.PanelOpacityPercent = double.IsNaN(numOpacity.Value)
                ? 88
                : Math.Clamp((int)Math.Round(numOpacity.Value), 60, 100);

            txtAccentHex.IsEnabled = !draft.UseSystemAccent;
            numOpacity.IsEnabled = draft.BackdropMode != AppBackdropMode.Solid;

            bool dark = ThemeManager.ResolveIsDark(draft);
            var (ar, ag, ab) = ThemeManager.ResolveAccentRgb(draft);
            var (tr, tg, tb) = AppIconColorExtractor.ResolveReadableTextColor(ar, ag, ab);

            previewCard.Background = new SolidColorBrush(dark
                ? Color.FromArgb(255, 29, 29, 34)
                : Color.FromArgb(255, 250, 250, 252));
            previewCard.BorderBrush = new SolidColorBrush(dark
                ? Color.FromArgb(255, 63, 63, 70)
                : Color.FromArgb(255, 228, 228, 231));
            txtPreviewTitle.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 244, 244, 245)
                : Color.FromArgb(255, 9, 9, 11));
            txtPreviewSub.Foreground = new SolidColorBrush(dark
                ? Color.FromArgb(255, 161, 161, 170)
                : Color.FromArgb(255, 113, 113, 122));

            string themeLabel = dark ? "深色" : "浅色";
            string matLabel = draft.BackdropMode switch
            {
                AppBackdropMode.Mica => ThemeManager.IsMicaSupported ? "Mica 云母" : "Acrylic 降级",
                AppBackdropMode.Solid => "纯色",
                _ => $"Acrylic {draft.PanelOpacityPercent}%"
            };
            txtPreviewSub.Text = $"当前效果：{themeLabel}主题  ·  {matLabel}  ·  强调色 #{ar:X2}{ag:X2}{ab:X2}";

            previewBtn.Background = new SolidColorBrush(Color.FromArgb(255, ar, ag, ab));
            txtPreviewBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, tr, tg, tb));

            ThemeManager.ApplyToDialog(dlg, draft);
            applyLivePreview(draft);
        }

        cmbTheme.SelectionChanged += (_, _) => SyncDraftAndPreview();
        chkSysAccent.Checked += (_, _) => SyncDraftAndPreview();
        chkSysAccent.Unchecked += (_, _) => SyncDraftAndPreview();
        txtAccentHex.TextChanged += (_, _) => SyncDraftAndPreview();
        cmbBackdrop.SelectionChanged += (_, _) => SyncDraftAndPreview();
        numOpacity.ValueChanged += (_, _) => SyncDraftAndPreview();
        SyncDraftAndPreview();

        dlg.Content = new ScrollViewer
        {
            MaxHeight = 540,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };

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

    public static async Task<bool> ShowBookmarkSettingsDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot);
        ThemeManager.ApplyToDialog(dlg, config.Personalization);

        var root = new StackPanel { Width = 492, Spacing = 16, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(PreferenceDialogs.CreateDialogHeader(
            "贴边边缘书签设置与外观定制",
            "管理隐藏窗口的书签标签触发交互、自动防误触延迟及全局默认视觉样式（支持单软件独立覆盖）"));
        root.Children.Add(new Border { Height = 1, Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 241, 242, 244)) });

        // Behavior Section
        var behaviorCard = new Border
        {
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12)
        };
        var behaviorStack = new StackPanel { Spacing = 10 };

        var trigGrid = new Grid { ColumnSpacing = 12 };
        trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colTrig = new StackPanel { Spacing = 6 };
        colTrig.Children.Add(CreateFieldLabel("书签唤出方式"));
        var cmbTrig = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        cmbTrig.Items.Add(new ComboBoxItem { Content = "悬停或左键点击均可（推荐）" });
        cmbTrig.Items.Add(new ComboBoxItem { Content = "仅鼠标悬停书签唤出" });
        cmbTrig.Items.Add(new ComboBoxItem { Content = "仅左键点击书签唤出（零误触）" });
        cmbTrig.SelectedIndex = config.Bookmark.TriggerMode switch
        {
            BookmarkTriggerMode.Hover => 1,
            BookmarkTriggerMode.Click => 2,
            _ => 0
        };
        colTrig.Children.Add(cmbTrig);
        Grid.SetColumn(colTrig, 0);
        trigGrid.Children.Add(colTrig);

        var colDelay = new StackPanel { Spacing = 6 };
        colDelay.Children.Add(CreateFieldLabel("悬停防误触延迟 (ms)"));
        var numDelay = new NumberBox
        {
            Value = config.Bookmark.HoverDelayMs,
            Minimum = 0,
            Maximum = 800,
            SmallChange = 20,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            CornerRadius = new CornerRadius(8),
            IsEnabled = cmbTrig.SelectedIndex != 2
        };
        colDelay.Children.Add(numDelay);
        Grid.SetColumn(colDelay, 1);
        trigGrid.Children.Add(colDelay);
        behaviorStack.Children.Add(trigGrid);

        cmbTrig.SelectionChanged += (_, _) =>
        {
            numDelay.IsEnabled = cmbTrig.SelectedIndex != 2;
        };

        var chkZeroPeek = new CheckBox
        {
            Content = "启用书签时自动收拢原窗口自身露边至 0px（仅显示整洁书签）",
            IsChecked = config.Bookmark.HideWindowPeekWhenActive,
            FontSize = 13
        };
        behaviorStack.Children.Add(chkZeroPeek);
        behaviorCard.Child = behaviorStack;
        root.Children.Add(behaviorCard);

        // Shared Style Editor + Live Preview
        var styleEditor = new BookmarkStyleEditorControl(
            config.Bookmark.DefaultStyle,
            config.Personalization,
            previewAppName: "微信 (Weixin)",
            sampleAppColor: (7, 193, 96));
        root.Children.Add(styleEditor.RootElement);

        dlg.Content = new ScrollViewer
        {
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        config.Bookmark.TriggerMode = cmbTrig.SelectedIndex switch
        {
            1 => BookmarkTriggerMode.Hover,
            2 => BookmarkTriggerMode.Click,
            _ => BookmarkTriggerMode.HoverOrClick
        };
        config.Bookmark.HoverDelayMs = double.IsNaN(numDelay.Value)
            ? 140
            : Math.Clamp((int)Math.Round(numDelay.Value), 0, 800);
        config.Bookmark.HideWindowPeekWhenActive = chkZeroPeek.IsChecked == true;
        config.Bookmark.DefaultStyle = styleEditor.BuildStyle();
        config.Bookmark.Normalize();
        return true;
    }

    internal static TextBlock CreateFieldLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.Bold,
        Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
    };
}

/// <summary>
/// 可复用的书签外观编辑器与实时双态预览控件（支持全局默认与单软件规则独立覆盖）。
/// </summary>
public sealed class BookmarkStyleEditorControl
{
    public StackPanel RootElement { get; }

    private readonly BookmarkStyleSettings _draft;
    private readonly PersonalizationSettings _personalization;
    private readonly string _previewAppName;
    private readonly (byte R, byte G, byte B) _sampleAppColor;

    private readonly ComboBox _cmbColorMode;
    private readonly ComboBox _cmbColorScope;
    private readonly TextBox _txtCustomHex;
    private readonly StackPanel _customColorRow;
    private readonly ComboBox _cmbSizePreset;
    private readonly Grid _customSizeRow;
    private readonly NumberBox _numCustomW;
    private readonly NumberBox _numCustomH;
    private readonly NumberBox _numRadius;
    private readonly NumberBox _numFontSize;
    private readonly NumberBox _numIdleOpacity;
    private readonly NumberBox _numHoverOpacity;
    private readonly CheckBox _chkShowIcon;
    private readonly CheckBox _chkShowName;
    private readonly ComboBox _cmbOrientation;
    private readonly ComboBox _cmbAlignment;

    private readonly Border _previewIdleBox;
    private readonly Border _previewIdleBar;
    private readonly Border _previewIdleIcon;
    private readonly TextBlock _previewIdleText;
    private readonly Border _previewHoverBox;
    private readonly Border _previewHoverBar;
    private readonly Border _previewHoverIcon;
    private readonly TextBlock _previewHoverText;
    private readonly Border _alignPreviewTag;
    private readonly TextBlock _previewMeta;

    public BookmarkStyleEditorControl(
        BookmarkStyleSettings initialStyle,
        PersonalizationSettings personalization,
        string previewAppName,
        (byte R, byte G, byte B) sampleAppColor)
    {
        _draft = initialStyle.Clone();
        _personalization = personalization;
        _previewAppName = previewAppName;
        _sampleAppColor = sampleAppColor;

        RootElement = new StackPanel { Spacing = 14 };

        // 1. Live Dual-State Preview Card
        var previewOuter = new Border
        {
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12)
        };
        var previewStack = new StackPanel { Spacing = 10 };
        var previewHeader = new Grid();
        previewHeader.Children.Add(new TextBlock
        {
            Text = "书签实时外观预览（闲置态 vs 悬停态）",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
        });
        previewStack.Children.Add(previewHeader);

        var statesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center };

        (_previewIdleBox, _previewIdleBar, _previewIdleIcon, _previewIdleText) = BuildPreviewChip(previewAppName);
        (_previewHoverBox, _previewHoverBar, _previewHoverIcon, _previewHoverText) = BuildPreviewChip(previewAppName);

        var idleWrap = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        idleWrap.Children.Add(new TextBlock { Text = "闲置态", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122)) });
        idleWrap.Children.Add(_previewIdleBox);

        var hoverWrap = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        hoverWrap.Children.Add(new TextBlock { Text = "悬停态", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122)) });
        hoverWrap.Children.Add(_previewHoverBox);

        // 对齐位置示意框（模拟贴边窗口左缘与书签相对位置）
        var alignWrap = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        alignWrap.Children.Add(new TextBlock { Text = "窗口对齐", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122)) });
        var alignFrame = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(6),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231)),
            BorderThickness = new Thickness(1),
            Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 255, 255, 255))
        };
        _alignPreviewTag = new Border
        {
            Width = 34,
            Height = 14,
            Margin = new Thickness(0, 3, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(0, 4, 4, 0)
        };
        alignFrame.Child = _alignPreviewTag;
        alignWrap.Children.Add(alignFrame);

        statesRow.Children.Add(idleWrap);
        statesRow.Children.Add(hoverWrap);
        statesRow.Children.Add(alignWrap);
        previewStack.Children.Add(statesRow);

        _previewMeta = new TextBlock
        {
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122))
        };
        previewStack.Children.Add(_previewMeta);
        previewOuter.Child = previewStack;
        RootElement.Children.Add(previewOuter);

        // 2. Color Mode & Scope
        var colorGrid = new Grid { ColumnSpacing = 12 };
        colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colColorMode = new StackPanel { Spacing = 6 };
        colColorMode.Children.Add(PersonalizationDialogs.CreateFieldLabel("配色来源"));
        _cmbColorMode = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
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

        var colScope = new StackPanel { Spacing = 6 };
        colScope.Children.Add(PersonalizationDialogs.CreateFieldLabel("色彩应用风格"));
        _cmbColorScope = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        _cmbColorScope.Items.Add(new ComboBoxItem { Content = "柔和全底色填充" });
        _cmbColorScope.Items.Add(new ComboBoxItem { Content = "主题底色 + 主色边条" });
        _cmbColorScope.SelectedIndex = _draft.ColorScope == BookmarkColorScope.AccentBarOnly ? 1 : 0;
        colScope.Children.Add(_cmbColorScope);
        Grid.SetColumn(colScope, 1);
        colorGrid.Children.Add(colScope);
        RootElement.Children.Add(colorGrid);

        // Custom color swatches + Hex
        _customColorRow = new StackPanel { Spacing = 8 };
        var swatchBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _txtCustomHex = new TextBox
        {
            Text = _draft.CustomColorHex,
            Width = 104,
            CornerRadius = new CornerRadius(8),
            PlaceholderText = "#3B82F6"
        };
        foreach (string hex in new[] { "#3B82F6", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#09090B" })
        {
            var (r, g, b) = PinBorderSettings.ParseRgb(hex);
            var sb = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(255, r, g, b)),
                BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231)),
                BorderThickness = new Thickness(1)
            };
            sb.Click += (_, _) => _txtCustomHex.Text = hex;
            swatchBar.Children.Add(sb);
        }
        swatchBar.Children.Add(_txtCustomHex);
        _customColorRow.Children.Add(swatchBar);
        RootElement.Children.Add(_customColorRow);

        // 3. Size Preset & Orientation
        var sizeGrid = new Grid { ColumnSpacing = 12 };
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colPreset = new StackPanel { Spacing = 6 };
        colPreset.Children.Add(PersonalizationDialogs.CreateFieldLabel("书签尺寸预设"));
        _cmbSizePreset = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "紧凑 (104×28)" });
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "标准 (126×32)" });
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "宽松 (152×38)" });
        _cmbSizePreset.Items.Add(new ComboBoxItem { Content = "自定义宽高..." });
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

        var colOrient = new StackPanel { Spacing = 6 };
        colOrient.Children.Add(PersonalizationDialogs.CreateFieldLabel("左右贴边排版方向"));
        _cmbOrientation = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        _cmbOrientation.Items.Add(new ComboBoxItem { Content = "横向紧凑胶囊" });
        _cmbOrientation.Items.Add(new ComboBoxItem { Content = "纵向竖排标签" });
        _cmbOrientation.SelectedIndex = _draft.SideOrientation == BookmarkSideOrientation.Vertical ? 1 : 0;
        colOrient.Children.Add(_cmbOrientation);
        Grid.SetColumn(colOrient, 1);
        sizeGrid.Children.Add(colOrient);
        RootElement.Children.Add(sizeGrid);

        _customSizeRow = new Grid { ColumnSpacing = 12 };
        _customSizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _customSizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _numCustomW = CreateNumBox(_draft.CustomWidth, 36, 320, 4);
        _numCustomH = CreateNumBox(_draft.CustomHeight, 24, 240, 2);
        AddCol(_customSizeRow, 0, "自定义宽度 (px)", _numCustomW);
        AddCol(_customSizeRow, 1, "自定义高度 (px)", _numCustomH);
        RootElement.Children.Add(_customSizeRow);

        // 4. Radius, FontSize, Opacity Grid
        var numsGrid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        numsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        numsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _numRadius = CreateNumBox(_draft.CornerRadius, 0, 20, 1);
        _numFontSize = CreateNumBox(_draft.FontSize, 10, 18, 1);
        _numIdleOpacity = CreateNumBox(_draft.IdleOpacityPercent, 25, 100, 5);
        _numHoverOpacity = CreateNumBox(_draft.HoverOpacityPercent, 45, 100, 5);

        AddGridCell(numsGrid, 0, 0, "圆角弧度 (0~20px)", _numRadius);
        AddGridCell(numsGrid, 0, 1, "文字字号 (10~18px)", _numFontSize);
        AddGridCell(numsGrid, 1, 0, "闲置透明度 (25~100%)", _numIdleOpacity);
        AddGridCell(numsGrid, 1, 1, "悬停透明度 (45~100%)", _numHoverOpacity);
        RootElement.Children.Add(numsGrid);

        // 5. Alignment & Display Elements
        var alignSection = new StackPanel { Spacing = 6 };
        alignSection.Children.Add(PersonalizationDialogs.CreateFieldLabel("书签相对窗口对齐位置"));
        _cmbAlignment = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        _cmbAlignment.Items.Add(new ComboBoxItem { Content = "顶端对齐（默认 · 上下贴边为左端对齐）" });
        _cmbAlignment.Items.Add(new ComboBoxItem { Content = "居中对齐" });
        _cmbAlignment.Items.Add(new ComboBoxItem { Content = "底端对齐（上下贴边为右端对齐）" });
        _cmbAlignment.SelectedIndex = _draft.Alignment switch
        {
            BookmarkAlignment.Center => 1,
            BookmarkAlignment.End => 2,
            _ => 0
        };
        alignSection.Children.Add(_cmbAlignment);
        RootElement.Children.Add(alignSection);

        var elemRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        _chkShowIcon = new CheckBox { Content = "显示软件图标", IsChecked = _draft.ShowIcon, FontSize = 13 };
        _chkShowName = new CheckBox { Content = "显示软件名称", IsChecked = _draft.ShowName, FontSize = 13 };
        elemRow.Children.Add(_chkShowIcon);
        elemRow.Children.Add(_chkShowName);
        RootElement.Children.Add(elemRow);

        // Bind events
        _cmbColorMode.SelectionChanged += (_, _) => UpdatePreview();
        _cmbColorScope.SelectionChanged += (_, _) => UpdatePreview();
        _txtCustomHex.TextChanged += (_, _) => UpdatePreview();
        _cmbSizePreset.SelectionChanged += (_, _) => UpdatePreview();
        _cmbOrientation.SelectionChanged += (_, _) => UpdatePreview();
        _cmbAlignment.SelectionChanged += (_, _) => UpdatePreview();
        _numCustomW.ValueChanged += (_, _) => UpdatePreview();
        _numCustomH.ValueChanged += (_, _) => UpdatePreview();
        _numRadius.ValueChanged += (_, _) => UpdatePreview();
        _numFontSize.ValueChanged += (_, _) => UpdatePreview();
        _numIdleOpacity.ValueChanged += (_, _) => UpdatePreview();
        _numHoverOpacity.ValueChanged += (_, _) => UpdatePreview();

        _chkShowIcon.Checked += (_, _) => UpdatePreview();
        _chkShowIcon.Unchecked += (_, _) =>
        {
            if (_chkShowName.IsChecked != true) _chkShowName.IsChecked = true;
            UpdatePreview();
        };
        _chkShowName.Checked += (_, _) => UpdatePreview();
        _chkShowName.Unchecked += (_, _) =>
        {
            if (_chkShowIcon.IsChecked != true) _chkShowIcon.IsChecked = true;
            UpdatePreview();
        };

        UpdatePreview();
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
        _draft.Alignment = _cmbAlignment.SelectedIndex switch
        {
            1 => BookmarkAlignment.Center,
            2 => BookmarkAlignment.End,
            _ => BookmarkAlignment.Start
        };
        _draft.CustomWidth = ReadNum(_numCustomW, 128, 36, 320);
        _draft.CustomHeight = ReadNum(_numCustomH, 32, 24, 240);
        _draft.CornerRadius = ReadNum(_numRadius, 10, 0, 20);
        _draft.FontSize = ReadNum(_numFontSize, 12, 10, 18);
        _draft.IdleOpacityPercent = ReadNum(_numIdleOpacity, 84, 25, 100);
        _draft.HoverOpacityPercent = ReadNum(_numHoverOpacity, 98, 45, 100);
        _draft.ShowIcon = _chkShowIcon.IsChecked == true;
        _draft.ShowName = _chkShowName.IsChecked == true;
        _draft.Normalize();
        return _draft.Clone();
    }

    private void UpdatePreview()
    {
        var style = BuildStyle();
        _customColorRow.Visibility = style.ColorMode == BookmarkColorMode.CustomColor ? Visibility.Visible : Visibility.Collapsed;
        _customSizeRow.Visibility = style.SizePreset == BookmarkSizePreset.Custom ? Visibility.Visible : Visibility.Collapsed;

        bool isDark = ThemeManager.ResolveIsDark(_personalization);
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
        ApplyChipPreview(_previewIdleBox, _previewIdleBar, _previewIdleIcon, _previewIdleText,
            style, w, h, bgR, bgG, bgB, txtR, txtG, txtB, barR, barG, barB, style.IdleOpacityPercent, isHovered: false);
        ApplyChipPreview(_previewHoverBox, _previewHoverBar, _previewHoverIcon, _previewHoverText,
            style, w, h, bgR, bgG, bgB, txtR, txtG, txtB, barR, barG, barB, style.HoverOpacityPercent, isHovered: true);

        _alignPreviewTag.VerticalAlignment = style.Alignment switch
        {
            BookmarkAlignment.Center => VerticalAlignment.Center,
            BookmarkAlignment.End => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Top
        };
        _alignPreviewTag.Background = new SolidColorBrush(Color.FromArgb(255, bgR, bgG, bgB));
        _alignPreviewTag.BorderBrush = new SolidColorBrush(Color.FromArgb(220, barR, barG, barB));
        _alignPreviewTag.BorderThickness = new Thickness(2, 0, 0, 0);

        string alignLabel = style.Alignment switch
        {
            BookmarkAlignment.Center => "居中",
            BookmarkAlignment.End => "底端/右端",
            _ => "顶端/左端"
        };
        _previewMeta.Text = $"{alignLabel}对齐  ·  尺寸 {w}×{h}px  ·  圆角 {style.CornerRadius}px  ·  透明度 {style.IdleOpacityPercent}%→{style.HoverOpacityPercent}%";
    }

    private void ApplyChipPreview(
        Border box, Border bar, Border icon, TextBlock label,
        BookmarkStyleSettings style,
        int w, int h,
        byte bgR, byte bgG, byte bgB,
        byte txtR, byte txtG, byte txtB,
        byte barR, byte barG, byte barB,
        int opacityPct,
        bool isHovered)
    {
        bool verticalSide = style.SideOrientation == BookmarkSideOrientation.Vertical && style.ShowName;
        box.Width = verticalSide ? Math.Clamp(w, 28, 48) : Math.Clamp(w, 30, 190);
        box.Height = verticalSide ? Math.Clamp(h, 64, 118) : Math.Clamp(h, 24, 48);
        box.CornerRadius = new CornerRadius(0, style.CornerRadius, style.CornerRadius, 0);
        box.Background = new SolidColorBrush(Color.FromArgb(255, bgR, bgG, bgB));
        box.Opacity = opacityPct / 100.0;
        box.BorderBrush = new SolidColorBrush(isHovered
            ? Color.FromArgb(220, barR, barG, barB)
            : Color.FromArgb(90, txtR, txtG, txtB));
        box.BorderThickness = new Thickness(1);

        bar.Background = new SolidColorBrush(Color.FromArgb(255, barR, barG, barB));
        icon.Background = new SolidColorBrush(Color.FromArgb(255, _sampleAppColor.R, _sampleAppColor.G, _sampleAppColor.B));
        icon.Visibility = style.ShowIcon ? Visibility.Visible : Visibility.Collapsed;

        label.Visibility = style.ShowName ? Visibility.Visible : Visibility.Collapsed;
        label.Text = verticalSide ? string.Join("\n", _previewAppName.Take(4)) : _previewAppName;
        label.FontSize = style.FontSize;
        label.Foreground = new SolidColorBrush(Color.FromArgb(255, txtR, txtG, txtB));
    }

    private static (Border Box, Border Bar, Border Icon, TextBlock Text) BuildPreviewChip(string appName)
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

    private static NumberBox CreateNumBox(int val, double min, double max, double step) => new()
    {
        Value = val,
        Minimum = min,
        Maximum = max,
        SmallChange = step,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        CornerRadius = new CornerRadius(8)
    };

    private static void AddCol(Grid grid, int col, string label, FrameworkElement ctrl)
    {
        var sp = new StackPanel { Spacing = 6 };
        sp.Children.Add(PersonalizationDialogs.CreateFieldLabel(label));
        sp.Children.Add(ctrl);
        Grid.SetColumn(sp, col);
        grid.Children.Add(sp);
    }

    private static void AddGridCell(Grid grid, int row, int col, string label, FrameworkElement ctrl)
    {
        var sp = new StackPanel { Spacing = 6 };
        sp.Children.Add(PersonalizationDialogs.CreateFieldLabel(label));
        sp.Children.Add(ctrl);
        Grid.SetRow(sp, row);
        Grid.SetColumn(sp, col);
        grid.Children.Add(sp);
    }

    private static int ReadNum(NumberBox box, int fallback, int min, int max) =>
        double.IsNaN(box.Value) ? fallback : Math.Clamp((int)Math.Round(box.Value), min, max);
}
