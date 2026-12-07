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
/// EdgeStudio 设置弹窗统一 UI/UX 设计系统组件库（100% 兼容 Windows 10 19045+）。
/// 规范令牌：外圆角 16px、卡片圆角 12px、控件圆角 8px、纯 Microsoft YaHei（零 SemiBold）。
/// </summary>
public static class SettingsUiKit
{
    public const double DialogCornerRadius = 16.0;
    public const double CardCornerRadius = 12.0;
    public const double ControlCornerRadius = 8.0;

    public const double TitleFontSize = 18.0;
    public const double GroupTitleFontSize = 14.0;
    public const double ItemTitleFontSize = 13.0;
    public const double SubtextFontSize = 12.0;
    public const double SliderValueWidth = 44.0;

    public static FontFamily EditorialFont =>
        Application.Current?.Resources?["EditorialFontFamily"] as FontFamily
        ?? new FontFamily("Microsoft YaHei");

    /// <summary>
    /// 配置宽屏零滚动 ContentDialog 的容器尺寸、圆角与字体语义。
    /// </summary>
    public static void ConfigureDialog(
        ContentDialog dlg,
        double targetWidth,
        double minWidth,
        double maxWidth,
        double maxHeight = 620)
    {
        dlg.CornerRadius = new CornerRadius(DialogCornerRadius);
        dlg.FontFamily = EditorialFont;
        dlg.Language = "zh-CN";
        dlg.Resources["ContentDialogMaxWidth"] = maxWidth;
        dlg.Resources["ContentDialogMinWidth"] = minWidth;
        dlg.Resources["ContentDialogMaxHeight"] = maxHeight;
        dlg.Resources["ContentDialogPadding"] = new Thickness(20, 16, 20, 12);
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
            FontFamily = EditorialFont,
            Language = "zh-CN",
            FontSize = TitleFontSize,
            FontWeight = FontWeights.Bold,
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
        var stack = new StackPanel { Spacing = 10 };
        if (!string.IsNullOrWhiteSpace(groupTitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = groupTitle,
                FontFamily = EditorialFont,
                Language = "zh-CN",
                FontSize = GroupTitleFontSize,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
            });
        }
        stack.Children.Add(body);

        return new Border
        {
            CornerRadius = new CornerRadius(CardCornerRadius),
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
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

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = EditorialFont,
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
            FontSize = SubtextFontSize,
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
        var outer = new StackPanel { Spacing = 4 };

        var titleStack = new StackPanel { Spacing = 1 };
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = EditorialFont,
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
                FontSize = SubtextFontSize,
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
            Background = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var stack = new StackPanel { Spacing = 10 };

        wallpaperBox = new Border
        {
            CornerRadius = new CornerRadius(ControlCornerRadius),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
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
            Background = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252)),
            BorderBrush = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226)),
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
/// 统一分段按钮组（Segmented Control），支持纯文本或矢量图标+文本，兼容浅/深色热更新。
/// </summary>
public sealed class SegmentedControlHost
{
    public Border Root { get; }
    public int SelectedIndex { get; private set; }

    public void SetSelectedIndex(int index)
    {
        if (index < 0 || index >= _buttons.Count) return;
        SelectedIndex = index;
        RefreshTheme();
    }
    public event Action<int>? SelectionChanged;

    private readonly IReadOnlyList<SegmentedOption> _options;
    private readonly List<Button> _buttons = [];
    private readonly List<TextBlock> _labels = [];
    private readonly List<ContentPresenter?> _iconSlots = [];
    private readonly bool _compact;

    public SegmentedControlHost(
        IReadOnlyList<SegmentedOption> options,
        int initialIndex = 0,
        bool compact = false,
        double? fixedWidth = null)
    {
        _options = options;
        _compact = compact;
        SelectedIndex = Math.Clamp(initialIndex, 0, Math.Max(0, options.Count - 1));

        var grid = new Grid { ColumnSpacing = 3 };
        for (int i = 0; i < options.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var opt = options[i];
            var inner = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            ContentPresenter? iconSlot = null;
            if (opt.IconFactory != null)
            {
                iconSlot = new ContentPresenter
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Content = opt.IconFactory(i == SelectedIndex)
                };
                inner.Children.Add(iconSlot);
            }
            _iconSlots.Add(iconSlot);

            var tb = new TextBlock
            {
                Text = opt.Label,
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = compact ? 12 : SettingsUiKit.ItemTitleFontSize,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _labels.Add(tb);
            inner.Children.Add(tb);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Height = compact ? 28 : 32,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(compact ? 10 : 12, 0, compact ? 10 : 12, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Content = inner
            };
            if (!string.IsNullOrWhiteSpace(opt.Tooltip))
                ToolTipService.SetToolTip(btn, opt.Tooltip);

            int idx = i;
            btn.Click += (_, _) =>
            {
                if (SelectedIndex == idx) return;
                SelectedIndex = idx;
                RefreshTheme();
                SelectionChanged?.Invoke(idx);
            };

            Grid.SetColumn(btn, i);
            grid.Children.Add(btn);
            _buttons.Add(btn);
        }

        Root = new Border
        {
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            Padding = new Thickness(3),
            BorderThickness = new Thickness(1),
            Child = grid
        };
        if (fixedWidth.HasValue)
            Root.Width = fixedWidth.Value;

        RefreshTheme();
    }

    public void SetSelectedIndex(int index, bool silent = false)
    {
        int clamped = Math.Clamp(index, 0, Math.Max(0, _options.Count - 1));
        if (SelectedIndex == clamped) return;
        SelectedIndex = clamped;
        RefreshTheme();
        if (!silent)
            SelectionChanged?.Invoke(clamped);
    }

    public void RefreshTheme()
    {
        var trackBg = ThemeManager.GetBrush("HeroCanvasBgBrush", Color.FromArgb(255, 232, 237, 243));
        var trackBorder = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var cardBg = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
        var hoverBg = ThemeManager.GetBrush("HoverSurfaceBrush", Color.FromArgb(255, 240, 243, 247));
        var inkPrimary = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));
        var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        Root.Background = trackBg;
        Root.BorderBrush = trackBorder;

        for (int i = 0; i < _buttons.Count; i++)
        {
            bool selected = i == SelectedIndex;
            var btn = _buttons[i];
            btn.Background = selected ? cardBg : transparent;
            btn.BorderBrush = selected ? trackBorder : transparent;
            btn.Resources["ButtonBackgroundPointerOver"] = selected ? cardBg : hoverBg;
            btn.Resources["ButtonBackgroundPressed"] = cardBg;
            btn.Resources["ButtonBorderBrushPointerOver"] = selected ? trackBorder : transparent;
            btn.Resources["ButtonBorderBrushPressed"] = trackBorder;

            var lbl = _labels[i];
            lbl.Foreground = selected ? inkPrimary : inkMuted;
            lbl.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;

            if (_iconSlots[i] is { } slot && _options[i].IconFactory is { } factory)
            {
                slot.Content = factory(selected);
            }
        }
    }
}

/// <summary>
/// 可视化卡片单选组（带左侧单选圆环与主副标题）。
/// </summary>
public sealed class OptionCardRadioGroup
{
    public StackPanel Root { get; }
    public int SelectedIndex { get; private set; }
    public event Action<int>? SelectionChanged;

    private readonly List<Border> _cards = [];
    private readonly List<Border> _outerRings = [];
    private readonly List<Border> _innerDots = [];
    private readonly List<TextBlock> _titles = [];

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
                VerticalAlignment = VerticalAlignment.Center
            };
            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ring.Child = dot;

            var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var tbTitle = new TextBlock
            {
                Text = title,
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = SettingsUiKit.ItemTitleFontSize,
                Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
            };
            var tbSub = new TextBlock
            {
                Text = subtitle,
                FontFamily = SettingsUiKit.EditorialFont,
                Language = "zh-CN",
                FontSize = SettingsUiKit.SubtextFontSize,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            };
            texts.Children.Add(tbTitle);
            texts.Children.Add(tbSub);

            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(ring, 0);
            Grid.SetColumn(texts, 1);
            row.Children.Add(ring);
            row.Children.Add(texts);

            var card = new Border
            {
                CornerRadius = new CornerRadius(SettingsUiKit.CardCornerRadius),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 11),
                Child = row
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
        var cardSurface = ThemeManager.GetBrush("CardSurfaceBrush", Color.FromArgb(255, 249, 250, 252));
        var subtleSurface = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var hairline = ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 208, 216, 226));
        var inkMuted = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112));

        for (int i = 0; i < _cards.Count; i++)
        {
            bool sel = i == SelectedIndex;
            _cards[i].Background = sel ? cardSurface : subtleSurface;
            _cards[i].BorderBrush = sel ? accent : hairline;
            _cards[i].BorderThickness = new Thickness(sel ? 1.5 : 1);
            _outerRings[i].BorderBrush = sel ? accent : inkMuted;
            _innerDots[i].Background = accent;
            _innerDots[i].Visibility = sel ? Visibility.Visible : Visibility.Collapsed;
            _titles[i].FontWeight = sel ? FontWeights.Bold : FontWeights.Normal;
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
            var glow = new Border
            {
                Width = 11,
                Height = 28,
                CornerRadius = new CornerRadius(5.5),
                Background = accent,
                Opacity = 0.24
            };
            Canvas.SetLeft(glow, 11);
            Canvas.SetTop(glow, 10);
            canvas.Children.Add(glow);

            var thread = new Border
            {
                Width = 3.5,
                Height = 24,
                CornerRadius = new CornerRadius(1.75),
                Background = accent
            };
            Canvas.SetLeft(thread, 12);
            Canvas.SetTop(thread, 12);
            canvas.Children.Add(thread);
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
/// 整行可点设置导航行按钮：支持手型光标、浅/深色圆角悬停高亮与零边框直达体验。
/// </summary>
public sealed class InteractiveNavRowButton : Button
{
    public InteractiveNavRowButton()
    {
        DefaultStyleKey = typeof(Button);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);

        var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        Resources["ButtonBackgroundPointerOver"] = ThemeManager.GetBrush("HoverSurfaceBrush", Color.FromArgb(255, 240, 243, 247));
        Resources["ButtonBackgroundPressed"] = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        Resources["ButtonBorderBrushPointerOver"] = transparent;
        Resources["ButtonBorderBrushPressed"] = transparent;
        Resources["ButtonForegroundPointerOver"] = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
        Resources["ButtonForegroundPressed"] = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    }
}
