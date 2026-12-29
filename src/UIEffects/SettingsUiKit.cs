using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace SteamEdgeHide.UIEffects;

/// <summary>
/// EdgeStudio 设置弹窗统一 UI/UX 设计系统组件库（100% 兼容 Windows 10 19045+ 与 Windows 11）。
/// 规范令牌：外圆角 16px、卡片圆角 12px、控件圆角 8px、4px/8px 空间栅格、HarmonyOS Sans SC 双静态字重。
/// </summary>
public static class SettingsUiKit
{
    public const double DialogCornerRadius = 16.0;
    public const double CardCornerRadius = 12.0;
    public const double ControlCornerRadius = 8.0;
    /// <summary>弹窗滚动容器右侧统一安全边距，防止滚动条展开压到内容或开关。</summary>
    public const double DialogScrollRightPadding = 18.0;

    public const double TitleFontSize = 18.0;
    public const double GroupTitleFontSize = 14.0;
    public const double ItemTitleFontSize = 13.0;
    public const double SubtextFontSize = 12.0;
    public const double SliderValueWidth = 44.0;

    /// <summary>
    /// 全局统一 6 色预设色板单一数据源（供「软件个性化与外观中心」与「置顶窗口高亮描边」共同引用）。
    /// </summary>
    public static readonly (string NameZh, string NameEn, string Hex)[] AccentColorPresets =
    [
        ("曜石", "Obsidian", "#09090B"),
        ("钴蓝", "Cobalt", "#2563EB"),
        ("翡翠", "Emerald", "#10B981"),
        ("琥珀", "Amber", "#F59E0B"),
        ("紫罗兰", "Violet", "#8B5CF6"),
        ("珊瑚", "Coral", "#EF4444")
    ];

    public static FontFamily FontRegular => ThemeManager.GetFontFamily("AppFontRegular");
    public static FontFamily FontMedium => ThemeManager.GetFontFamily("AppFontMedium");
    public static FontFamily EditorialFont => FontRegular;

    /// <summary>
    /// 根据当前窗口 XamlRoot 视口尺寸计算弹窗内部滚动区推荐最大高度，杜绝 125%~200% DPI 底部裁切。
    /// </summary>
    public static double ComputeResponsiveScrollMaxHeight(
        XamlRoot? xamlRoot,
        double chromeOverhead = 188,
        double minHeight = 220,
        double maxHeight = 480,
        double maxDialogHeight = 680)
    {
        double hostH = xamlRoot?.Size.Height > 0 ? xamlRoot.Size.Height : 760;
        double dlgMaxH = Math.Clamp(hostH - 48, 380, maxDialogHeight);
        double available = dlgMaxH - chromeOverhead;
        double effectiveMin = Math.Min(minHeight, Math.Max(120, available));
        double effectiveMax = Math.Max(effectiveMin, maxHeight);
        return Math.Clamp(available, effectiveMin, effectiveMax);
    }

    /// <summary>
    /// 配置响应式 ContentDialog 的容器尺寸、圆角与字体语义；自动结合 XamlRoot 视口动态钳制宽高防跨 DPI 裁切。
    /// </summary>
    public static void ConfigureDialog(
        ContentDialog dlg,
        double targetWidth,
        double minWidth,
        double maxWidth,
        double maxHeight = 620,
        XamlRoot? xamlRoot = null)
    {
        dlg.CornerRadius = new CornerRadius(DialogCornerRadius);
        dlg.FontFamily = FontRegular;
        dlg.Language = "zh-CN";
        dlg.Resources["ContentDialogPadding"] = new Thickness(20, 16, 20, 12);
        dlg.Resources["ContentDialogButtonCornerRadius"] = new CornerRadius(ControlCornerRadius);

        void ApplyViewportBounds(XamlRoot? root)
        {
            double effMaxW = maxWidth;
            double effMinW = minWidth;
            double effMaxH = maxHeight;

            if (root != null && root.Size.Width > 0 && root.Size.Height > 0)
            {
                double safeW = Math.Max(360, root.Size.Width - 40);
                double safeH = Math.Max(380, root.Size.Height - 48);
                effMaxW = Math.Min(maxWidth, safeW);
                effMinW = Math.Min(minWidth, effMaxW);
                effMaxH = Math.Min(maxHeight, safeH);
            }

            dlg.Resources["ContentDialogMaxWidth"] = effMaxW;
            dlg.Resources["ContentDialogMinWidth"] = effMinW;
            dlg.Resources["ContentDialogMaxHeight"] = effMaxH;
        }

        ApplyViewportBounds(xamlRoot ?? dlg.XamlRoot);
        dlg.Loading += (sender, _) => ApplyViewportBounds(sender.XamlRoot);
    }

    /// <summary>
    /// 计算弹窗内容根容器在当前视口下不会发生水平裁切的自适应宽度（兼顾 100%~200% DPI）。
    /// </summary>
    public static double ComputeResponsiveContentWidth(XamlRoot? xamlRoot, double desiredWidth, double minWidth = 340)
    {
        if (xamlRoot != null && xamlRoot.Size.Width > 0)
        {
            double safeContentW = Math.Max(minWidth, xamlRoot.Size.Width - 88);
            return Math.Min(desiredWidth, safeContentW);
        }
        return desiredWidth;
    }

    /// <summary>
    /// 标记弹窗 SecondaryButton 为弱化危险操作（置于底部栏最左侧，低饱和暗红默认态、Hover 显红带弱红底描边）。
    /// </summary>
    public static void MarkSecondaryButtonDestructive(ContentDialog dlg) =>
        ThemeManager.MarkSecondaryButtonDestructive(dlg);

    /// <summary>
    /// 应用 App.xaml 中冻结的命名按钮样式。
    /// </summary>
    public static void ApplyButtonStyle(Button btn, string styleKey)
    {
        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(styleKey, out object? obj) &&
            obj is Style style)
        {
            btn.Style = style;
        }
    }

    /// <summary>
    /// 创建紧凑的弹窗顶部 Header（左标题/副标题 + 可选右侧分段切换栏或底部附加区 + 细分割线）。
    /// </summary>
    public static StackPanel CreateDialogHeader(
        string title,
        string? subtitle = null,
        UIElement? rightControl = null,
        UIElement? bottomControl = null)
    {
        var outer = new StackPanel { Spacing = 10 };

        var topGrid = new Grid { ColumnSpacing = 12 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (rightControl != null)
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = FontMedium,
            Language = "zh-CN",
            FontSize = TitleFontSize,
            FontWeight = FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        });

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontFamily = EditorialFont,
                Language = "zh-CN",
                FontSize = SubtextFontSize,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            });
        }

        Grid.SetColumn(titleStack, 0);
        topGrid.Children.Add(titleStack);

        if (rightControl is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(fe, 1);
            topGrid.Children.Add(fe);
        }

        outer.Children.Add(topGrid);

        if (bottomControl != null)
            outer.Children.Add(bottomControl);

        outer.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 223, 229, 238))
        });

        return outer;
    }

    /// <summary>
    /// 创建圆角 12px 的标准设置分组卡片（可选 14px Bold 分组标题）。
    /// </summary>
    public static Border CreateCard(string? groupTitle, UIElement body, Thickness? padding = null)
    {
        var stack = new StackPanel { Spacing = 12 };
        if (!string.IsNullOrWhiteSpace(groupTitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = groupTitle,
                FontFamily = FontMedium,
                Language = "zh-CN",
                FontSize = GroupTitleFontSize,
                FontWeight = FontWeights.Normal,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
            });
        }
        stack.Children.Add(body);

        return new Border
        {
            CornerRadius = new CornerRadius(CardCornerRadius),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(16, 14, 16, 14),
            Child = stack
        };
    }

    /// <summary>
    /// 创建设置项字段标签（13px Normal，可选右侧 12px 次要提示）。
    /// </summary>
    public static FrameworkElement CreateFieldLabel(string text, string? hint = null)
    {
        var lbl = new TextBlock
        {
            Text = text,
            FontFamily = EditorialFont,
            Language = "zh-CN",
            FontSize = ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11)),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (string.IsNullOrWhiteSpace(hint))
            return lbl;

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Grid.SetColumn(lbl, 0);
        row.Children.Add(lbl);

        var hintTb = new TextBlock
        {
            Text = hint,
            FontFamily = EditorialFont,
            Language = "zh-CN",
            FontSize = SubtextFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(hintTb, 1);
        row.Children.Add(hintTb);
        return row;
    }

    /// <summary>
    /// 创建标准 WinUI 3「左文右控」开关行（主标题 13px Normal + 副标题 12px 次要文字 + 右侧 ToggleSwitch）。
    /// </summary>
    public static (Grid Row, ToggleSwitch Switch, TextBlock SubtitleBlock) CreateToggleRow(
        string title,
        string subtitle,
        bool initialValue,
        Action<bool>? onChanged = null)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var texts = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = FontMedium,
            Language = "zh-CN",
            FontSize = ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        });

        var subTb = new TextBlock
        {
            Text = subtitle,
            FontFamily = EditorialFont,
            Language = "zh-CN",
            FontSize = 11.5,
            LineHeight = 18,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        };
        texts.Children.Add(subTb);
        Grid.SetColumn(texts, 0);

        var sw = new ToggleSwitch
        {
            IsOn = initialValue,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        if (onChanged != null)
        {
            sw.Toggled += (_, _) => onChanged(sw.IsOn);
        }
        Grid.SetColumn(sw, 1);

        row.Children.Add(texts);
        row.Children.Add(sw);
        return (row, sw, subTb);
    }

    /// <summary>
    /// 创建「标题 + Slider + 固定宽度右对齐数值读数」组合行。
    /// </summary>
    public static (StackPanel Row, Slider Slider, TextBlock ValueText, TextBlock? SubtitleBlock) CreateSliderRow(
        string title,
        string? subtitle,
        double min,
        double max,
        double step,
        double initialValue,
        Func<double, string> formatter,
        Action<double>? onChanged = null,
        double valueWidth = SliderValueWidth)
    {
        var outer = new StackPanel { Spacing = 6 };

        var titleStack = new StackPanel { Spacing = 4 };
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = FontMedium,
            Language = "zh-CN",
            FontSize = ItemTitleFontSize,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
        });

        TextBlock? subTb = null;
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            subTb = new TextBlock
            {
                Text = subtitle,
                FontFamily = EditorialFont,
                Language = "zh-CN",
                FontSize = 11.5,
                LineHeight = 18,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            };
            titleStack.Children.Add(subTb);
        }
        outer.Children.Add(titleStack);

        var ctrlGrid = new Grid { ColumnSpacing = 10 };
        ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        double clamped = Math.Clamp(initialValue, min, max);
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            StepFrequency = step,
            SnapsTo = SliderSnapsTo.StepValues,
            Value = clamped,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center
        };

        var valTb = new TextBlock
        {
            Text = formatter(clamped),
            Width = valueWidth,
            TextAlignment = TextAlignment.Right,
            FontFamily = EditorialFont,
            Language = "zh-CN",
            FontSize = SubtextFontSize,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42))
        };

        slider.ValueChanged += (_, e) =>
        {
            valTb.Text = formatter(e.NewValue);
            onChanged?.Invoke(e.NewValue);
        };

        Grid.SetColumn(slider, 0);
        Grid.SetColumn(valTb, 1);
        ctrlGrid.Children.Add(slider);
        ctrlGrid.Children.Add(valTb);
        outer.Children.Add(ctrlGrid);

        return (outer, slider, valTb, subTb);
    }

    /// <summary>
    /// 纯 WinUI 3 矢量绘制对齐示意图标（兼容 Windows 10，无字体缺字风险）。
    /// </summary>
    public static FrameworkElement CreateAlignmentIcon(BookmarkAlignment alignment, bool isSelected)
    {
        var box = new Grid
        {
            Width = 18,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center
        };

        var edgeLine = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(1),
            Background = isSelected
                ? ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11))
                : ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112)),
            Opacity = isSelected ? 0.95 : 0.65
        };

        var pill = new Border
        {
            Width = 11,
            Height = 4,
            Margin = new Thickness(4, 1, 0, 1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = alignment switch
            {
                BookmarkAlignment.Center => VerticalAlignment.Center,
                BookmarkAlignment.End => VerticalAlignment.Bottom,
                _ => VerticalAlignment.Top
            },
            CornerRadius = new CornerRadius(2),
            Background = isSelected
                ? ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11))
                : ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
        };

        box.Children.Add(edgeLine);
        box.Children.Add(pill);
        return box;
    }

    /// <summary>
    /// 创建固定宽度的右侧模拟桌面预览舞台卡片（带浅/深色渐变壁纸底图与底部极简提示语）。
    /// </summary>
    public static Grid CreateDesktopPreviewStage(
        double width,
        UIElement stageContent,
        IReadOnlyList<FrameworkElement>? metaPills,
        string hintText,
        out Border wallpaperBox)
    {
        var container = new Grid { Width = width };
        var card = new Border
        {
            CornerRadius = new CornerRadius(CardCornerRadius),
            Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var stack = new StackPanel { Spacing = 10 };

        wallpaperBox = new Border
        {
            CornerRadius = new CornerRadius(ControlCornerRadius),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            Clip = null,
            Child = stageContent
        };
        RefreshWallpaperBrush(wallpaperBox, ThemeManager.ResolveIsDark(App.Current?.Config?.Personalization));
        stack.Children.Add(wallpaperBox);

        if (metaPills is { Count: > 0 })
        {
            var pillsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            foreach (var p in metaPills)
                pillsRow.Children.Add(p);
            stack.Children.Add(pillsRow);
        }

        if (!string.IsNullOrWhiteSpace(hintText))
        {
            stack.Children.Add(new TextBlock
            {
                Text = hintText,
                FontFamily = EditorialFont,
                Language = "zh-CN",
                FontSize = SubtextFontSize,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            });
        }

        card.Child = stack;
        container.Children.Add(card);
        return container;
    }

    public static void RefreshWallpaperBrush(Border wallpaperBox, bool isDark)
    {
        var grad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        if (isDark)
        {
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 24, 31, 37), Offset = 0.0 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 20, 25, 28), Offset = 0.55 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 26, 33, 30), Offset = 1.0 });
        }
        else
        {
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 216, 226, 239), Offset = 0.0 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 234, 240, 247), Offset = 0.55 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 224, 232, 241), Offset = 1.0 });
        }
        wallpaperBox.Background = grad;
    }

    /// <summary>
    /// 创建用于微缩预览下方的状态参数微胶囊。
    /// </summary>
    public static Border CreateMetaPill(string initialText, out TextBlock textBlock)
    {
        textBlock = new TextBlock
        {
            Text = initialText,
            FontFamily = EditorialFont,
            Language = "zh-CN",
            FontSize = 11,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112)),
            VerticalAlignment = VerticalAlignment.Center
        };

        return new Border
        {
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(ControlCornerRadius),
            Padding = new Thickness(9, 3, 9, 3),
            Child = textBlock
        };
    }

    /// <summary>
    /// 创建 3 选 1 可视化卡片单选组（用于桌面双击触发动作等长说明选项）。
    /// </summary>
    public static OptionCardRadioGroup CreateOptionCardRadioGroup(
        IReadOnlyList<(string Title, string Subtitle)> options,
        int initialIndex,
        Action<int> onChanged) =>
        new(options, initialIndex, onChanged);
}

public sealed record SegmentedOption(
    string Label,
    Func<bool, UIElement>? IconFactory = null,
    string? Tooltip = null);

/// <summary>
/// 统一分段按钮组（Segmented Control），采用独立底层物理滑块 + 无闪烁透明按钮，兼容浅/深色热更新。
/// </summary>
public sealed class SegmentedControlHost
{
    public Border Root { get; }
    public int SelectedIndex { get; private set; }
    public event Action<int>? SelectionChanged;

    private readonly IReadOnlyList<SegmentedOption> _options;
    private readonly Grid _itemsGrid;
    private readonly Border _activeIndicator;
    private readonly List<Button> _buttons = [];
    private readonly List<TextBlock> _labels = [];
    private readonly List<ContentPresenter?> _iconSlots = [];
    private readonly bool _compact;
    private const double SegmentSpacing = 4.0;

    public SegmentedControlHost(
        IReadOnlyList<SegmentedOption> options,
        int initialIndex = 0,
        bool compact = false,
        double? fixedWidth = null)
    {
        _options = options;
        _compact = compact;
        SelectedIndex = Math.Clamp(initialIndex, 0, Math.Max(0, options.Count - 1));

        double itemHeight = compact ? 26 : 30;
        double horizPad = options.Count >= 4 ? 6 : (compact ? 8 : 12);

        _activeIndicator = new Border
        {
            Height = itemHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false
        };

        _itemsGrid = new Grid { ColumnSpacing = SegmentSpacing };
        for (int i = 0; i < options.Count; i++)
        {
            _itemsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var opt = options[i];
            var inner = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            ContentPresenter? iconSlot = null;
            if (opt.IconFactory != null)
            {
                iconSlot = new ContentPresenter
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Content = opt.IconFactory(i == SelectedIndex)
                };
                inner.Children.Add(iconSlot);
            }
            _iconSlots.Add(iconSlot);

            var tb = new TextBlock
            {
                Text = opt.Label,
                FontFamily = i == SelectedIndex ? SettingsUiKit.FontMedium : SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = compact ? 12 : SettingsUiKit.ItemTitleFontSize,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            _labels.Add(tb);
            inner.Children.Add(tb);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Height = itemHeight,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(horizPad, 0, horizPad, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = false,
                Content = inner
            };
            SettingsUiKit.ApplyButtonStyle(btn, "SubtleGhostButtonStyle");
            btn.CornerRadius = new CornerRadius(6);
            btn.Height = itemHeight;
            btn.Padding = new Thickness(horizPad, 0, horizPad, 0);
            btn.MinWidth = 0;
            btn.MinHeight = 0;
            btn.UseSystemFocusVisuals = false;
            InteractionMotionHelper.AttachTactilePressFeedback(btn, hoverScale: 1.0f, pressScale: 0.975f);

            if (!string.IsNullOrWhiteSpace(opt.Tooltip))
                ToolTipService.SetToolTip(btn, opt.Tooltip);

            int idx = i;
            btn.Click += (_, _) =>
            {
                if (SelectedIndex == idx) return;
                SelectedIndex = idx;
                RefreshTheme();
                UpdateIndicatorPosition(immediate: false);
                SelectionChanged?.Invoke(idx);
            };

            Grid.SetColumn(btn, i);
            _itemsGrid.Children.Add(btn);
            _buttons.Add(btn);
        }

        var hostLayer = new Grid();
        hostLayer.Children.Add(_activeIndicator);
        hostLayer.Children.Add(_itemsGrid);
        hostLayer.SizeChanged += (_, _) => UpdateIndicatorPosition(immediate: true);
        hostLayer.Loaded += (_, _) => UpdateIndicatorPosition(immediate: true);

        Root = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Padding = new Thickness(3),
            BorderThickness = new Thickness(1),
            Child = hostLayer
        };
        if (fixedWidth.HasValue)
            Root.Width = fixedWidth.Value;

        RefreshTheme();
    }

    public void SetSelectedIndex(int index, bool silent = true)
    {
        int clamped = Math.Clamp(index, 0, Math.Max(0, _options.Count - 1));
        if (SelectedIndex == clamped)
        {
            RefreshTheme();
            UpdateIndicatorPosition(immediate: true);
            return;
        }
        SelectedIndex = clamped;
        RefreshTheme();
        UpdateIndicatorPosition(immediate: silent);
        if (!silent)
            SelectionChanged?.Invoke(clamped);
    }

    private void UpdateIndicatorPosition(bool immediate)
    {
        int count = _buttons.Count;
        if (count <= 0) return;
        double totalW = _itemsGrid.ActualWidth;
        if (totalW <= 1) return;

        double segW = Math.Max(0, (totalW - SegmentSpacing * (count - 1)) / count);
        _activeIndicator.Width = segW;
        float targetX = (float)(SelectedIndex * (segW + SegmentSpacing));
        InteractionMotionHelper.AnimateSlideIndicator(_activeIndicator, targetX, immediate: immediate);
    }

    public void RefreshTheme()
    {
        bool isDark = ThemeManager.ResolveIsDark(App.Current?.Config?.Personalization);
        var trackBg = ThemeManager.GetBrush("HeroCanvasBgBrush", Color.FromArgb(255, 232, 237, 243));
        var trackBorder = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
        var activeBg = isDark
            ? ThemeManager.GetBrush("SubtleHoverBgBrush", Color.FromArgb(255, 44, 52, 47))
            : ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
        var activeBorder = isDark
            ? ThemeManager.GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 72, 83, 76))
            : ThemeManager.GetBrush("SubtleHoverBorderBrush", Color.FromArgb(255, 184, 198, 214));
        var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));

        Root.Background = trackBg;
        Root.BorderBrush = trackBorder;
        _activeIndicator.Background = activeBg;
        _activeIndicator.BorderBrush = activeBorder;

        for (int i = 0; i < _buttons.Count; i++)
        {
            bool selected = i == SelectedIndex;
            var lbl = _labels[i];
            lbl.Foreground = selected ? inkPrimary : inkMuted;
            lbl.FontFamily = selected ? SettingsUiKit.FontMedium : SettingsUiKit.FontRegular;
            lbl.FontWeight = FontWeights.Normal;

            if (_iconSlots[i] is { } slot && _options[i].IconFactory is { } factory)
            {
                slot.Content = factory(selected);
            }
        }
    }
}

/// <summary>
/// 可视化卡片单选组（带左侧单选圆环、主副标题、平滑悬停底色与中心缩放触感）。
/// </summary>
public sealed class OptionCardRadioGroup
{
    public StackPanel Root { get; }
    public int SelectedIndex { get; private set; }
    public event Action<int>? SelectionChanged;

    private readonly List<InteractiveBorder> _cards = [];
    private readonly List<Border> _outerRings = [];
    private readonly List<Border> _innerDots = [];
    private readonly List<TextBlock> _titles = [];
    private int _hoveredIndex = -1;

    public OptionCardRadioGroup(
        IReadOnlyList<(string Title, string Subtitle)> options,
        int initialIndex,
        Action<int> onChanged)
    {
        SelectedIndex = Math.Clamp(initialIndex, 0, Math.Max(0, options.Count - 1));
        SelectionChanged += onChanged;
        Root = new StackPanel { Spacing = 8 };

        for (int i = 0; i < options.Count; i++)
        {
            int idx = i;
            var (title, subtitle) = options[i];

            var ring = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1.5),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            ring.Child = dot;

            var texts = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var tbTitle = new TextBlock
            {
                Text = title,
                FontFamily = SettingsUiKit.FontMedium,
                Language = "zh-CN",
                FontSize = SettingsUiKit.ItemTitleFontSize,
                FontWeight = FontWeights.Normal,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
            };
            var tbSub = new TextBlock
            {
                Text = subtitle,
                FontFamily = SettingsUiKit.FontRegular,
                Language = "zh-CN",
                FontSize = 11.5,
                LineHeight = 18,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            };
            texts.Children.Add(tbTitle);
            texts.Children.Add(tbSub);

            var row = new Grid { ColumnSpacing = 12, IsHitTestVisible = false };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(ring, 0);
            Grid.SetColumn(texts, 1);
            row.Children.Add(ring);
            row.Children.Add(texts);

            var card = new InteractiveBorder
            {
                CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) },
                Child = row
            };
            InteractionMotionHelper.AttachTactilePressFeedback(card, hoverScale: 1.0f, pressScale: 0.985f);

            card.PointerEntered += (_, _) =>
            {
                _hoveredIndex = idx;
                RefreshTheme();
            };
            card.PointerExited += (_, _) =>
            {
                if (_hoveredIndex == idx) _hoveredIndex = -1;
                RefreshTheme();
            };
            card.PointerCanceled += (_, _) =>
            {
                if (_hoveredIndex == idx) _hoveredIndex = -1;
                RefreshTheme();
            };
            card.PointerCaptureLost += (_, _) =>
            {
                if (_hoveredIndex == idx) _hoveredIndex = -1;
                RefreshTheme();
            };
            card.PointerPressed += (_, _) =>
            {
                if (SelectedIndex == idx) return;
                SelectedIndex = idx;
                RefreshTheme();
                SelectionChanged?.Invoke(idx);
            };

            _cards.Add(card);
            _outerRings.Add(ring);
            _innerDots.Add(dot);
            _titles.Add(tbTitle);
            Root.Children.Add(card);
        }

        RefreshTheme();
    }

    public void RefreshTheme()
    {
        var accent = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
        var tonalBg = ThemeManager.GetBrush("TonalBgBrush", Color.FromArgb(26, 37, 99, 235));
        var subtleSurface = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var hoverSurface = ThemeManager.GetBrush("TileHoverBgBrush", Color.FromArgb(255, 238, 243, 248));
        var subtleBorder = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42));
        var transparentBorder = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));

        for (int i = 0; i < _cards.Count; i++)
        {
            bool sel = i == SelectedIndex;
            bool hov = i == _hoveredIndex;
            _cards[i].Background = sel ? tonalBg : (hov ? hoverSurface : subtleSurface);
            _cards[i].BorderBrush = sel ? accent : (hov ? subtleBorder : transparentBorder);
            _cards[i].BorderThickness = new Thickness(sel ? 1.5 : 1);
            _outerRings[i].BorderBrush = sel ? accent : inkMuted;
            _innerDots[i].Background = accent;
            _innerDots[i].Visibility = sel ? Visibility.Visible : Visibility.Collapsed;
            _titles[i].FontFamily = sel ? SettingsUiKit.FontMedium : SettingsUiKit.FontRegular;
            _titles[i].FontWeight = FontWeights.Normal;
        }
    }
}

public static class BookmarkThumbnailFactory
{
    /// <summary>
    /// 纯 WinUI 3 矢量绘制 48×48 书签形态缩略图（零字体字形、零 LayoutCycleException 风险）。
    /// </summary>
    public static Border CreateShapeThumbnail(BookmarkShapeStyle shape, bool isSelected, bool isDark)
    {
        var accent = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235));
        var surface = new SolidColorBrush(isDark ? Color.FromArgb(255, 38, 44, 48) : Color.FromArgb(255, 240, 244, 249));
        var shapeFill = new SolidColorBrush(isDark ? Color.FromArgb(255, 58, 66, 74) : Color.FromArgb(255, 255, 255, 255));
        var stroke = new SolidColorBrush(isDark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(90, 15, 23, 42));

        var canvas = new Canvas { Width = 48, Height = 48 };

        // 左侧模拟屏幕边缘竖线
        var edgeLine = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 2,
            Height = 36,
            RadiusX = 1,
            RadiusY = 1,
            Fill = isSelected ? accent : stroke
        };
        Canvas.SetLeft(edgeLine, 9);
        Canvas.SetTop(edgeLine, 6);
        canvas.Children.Add(edgeLine);

        if (shape == BookmarkShapeStyle.LuminousThread)
        {
            // 独立书签：上下分开的两个独立贴边小标签，左侧带彩色边缘条
            double[] tops = [8, 27];
            foreach (double top in tops)
            {
                var tab = new Border
                {
                    Width = 18,
                    Height = 13,
                    CornerRadius = new CornerRadius(0, 5, 5, 0),
                    Background = shapeFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1)
                };
                Canvas.SetLeft(tab, 11);
                Canvas.SetTop(tab, top);
                canvas.Children.Add(tab);

                var strip = new Border
                {
                    Width = 2.5,
                    Height = 9,
                    CornerRadius = new CornerRadius(1.25),
                    Background = isSelected ? accent : stroke
                };
                Canvas.SetLeft(strip, 12.5);
                Canvas.SetTop(strip, top + 2);
                canvas.Children.Add(strip);
            }
        }
        else
        {
            var dock = new Border
            {
                Width = 18,
                Height = 34,
                CornerRadius = new CornerRadius(0, 8, 8, 0),
                Background = shapeFill,
                BorderBrush = stroke,
                BorderThickness = new Thickness(1)
            };
            Canvas.SetLeft(dock, 11);
            Canvas.SetTop(dock, 7);
            canvas.Children.Add(dock);

            var activeBar = new Border
            {
                Width = 2.5,
                Height = 7,
                CornerRadius = new CornerRadius(1.25),
                Background = accent
            };
            Canvas.SetLeft(activeBar, 12);
            Canvas.SetTop(activeBar, 11);
            canvas.Children.Add(activeBar);

            for (int i = 0; i < 3; i++)
            {
                var dot = new Border
                {
                    Width = 8,
                    Height = 6,
                    CornerRadius = new CornerRadius(2),
                    Background = i == 0 ? accent : stroke
                };
                Canvas.SetLeft(dot, 17);
                Canvas.SetTop(dot, 11 + i * 9);
                canvas.Children.Add(dot);
            }
        }

        return new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(10),
            Background = surface,
            BorderBrush = isSelected ? accent : stroke,
            BorderThickness = new Thickness(isSelected ? 1.5 : 1),
            Child = canvas
        };
    }
}

/// <summary>
/// 整行可点设置导航行按钮：支持手型光标，悬停/按压视觉完全交由 PrefNavRowButtonStyle 模板单一驱动。
/// </summary>
public sealed class InteractiveNavRowButton : Button
{
    public InteractiveNavRowButton()
    {
        DefaultStyleKey = typeof(Button);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
    }
}

/// <summary>
/// 带手型光标的可交互卡片/槽位容器（基于非密封 Grid，原生支持 BorderBrush/CornerRadius/Padding/BackgroundTransition）。
/// </summary>
public sealed class InteractiveBorder : Grid
{
    public InteractiveBorder()
    {
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
    }

    public UIElement? Child
    {
        get => Children.Count > 0 ? Children[0] : null;
        set
        {
            Children.Clear();
            if (value != null)
            {
                Children.Add(value);
            }
        }
    }
}
