using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

public sealed partial class RuleEditDialog : ContentDialog
{
    private readonly BindTargetRule _target;
    private readonly SegmentedControlHost _tabBar;
    private readonly SegmentedControlHost _segBookmarkMode;
    private BookmarkStyleEditorControl? _bookmarkStyleEditor;

    public bool HideTrayIconSelected { get; private set; }
    public bool DeleteRequested { get; private set; }

    public RuleEditDialog(
        BindTargetRule rule,
        int globalPeek,
        int globalGap = 0,
        bool isTrayIconHidden = false,
        bool isExistingRule = true)
    {
        InitializeComponent();
        _target = rule;
        HideTrayIconSelected = isTrayIconHidden;

        SettingsUiKit.ConfigureDialog(this, targetWidth: 760, minWidth: 720, maxWidth: 820, maxHeight: 620);
        if (App.Current?.Config?.Personalization != null)
            ThemeManager.ApplyToDialog(this, App.Current.Config.Personalization);

        string displayTitle = string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ProcessName : rule.DisplayName;
        TxtTitle.Text = $"软件配置 — {displayTitle}";
        TxtSubtitle.Text = $"{rule.ProcessName}.exe · 独立贴边规则与书签外观";
        BtnDeleteRule.Visibility = isExistingRule ? Visibility.Visible : Visibility.Collapsed;

        _tabBar = new SegmentedControlHost(
            [
                new SegmentedOption("常规与贴边"),
                new SegmentedOption("书签外观")
            ],
            initialIndex: 0,
            compact: true,
            fixedWidth: 216);
        _tabBar.SelectionChanged += idx =>
        {
            TabGeneral.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            TabBookmark.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (idx == 1)
                EnsureBookmarkStyleEditor();
        };
        HeaderTabHost.Child = _tabBar.Root;

        LblEdgeGapSub.Text = $"0 为跟随全局 ({globalGap}px)";
        LblPeekPxSub.Text = $"0 为跟随全局 ({globalPeek}px)";

        TxtDisplayName.Text = rule.DisplayName;
        TxtProcessName.Text = rule.ProcessName;
        CmbEdge.SelectedIndex = rule.LastEdge switch
        {
            DockEdge.Right => 1,
            DockEdge.Left => 2,
            DockEdge.Top => 3,
            DockEdge.Bottom => 4,
            _ => 0
        };

        SldEdgeGap.Value = Math.Clamp(rule.EdgeGap, 0, 300);
        TxtEdgeGapVal.Text = FormatGapValue(SldEdgeGap.Value);

        int peekSliderVal = rule.PeekPixels >= 2 ? Math.Clamp(rule.PeekPixels - 1, 1, 59) : 0;
        SldPeekPx.Value = peekSliderVal;
        TxtPeekPxVal.Text = FormatPeekSliderValue(peekSliderVal);

        TglAutoRedock.IsOn = rule.AutoRedock;
        TglHideTaskbar.IsOn = rule.HideFromTaskbar;
        TglHideTrayIcon.IsOn = isTrayIconHidden;
        TglRememberSize.IsOn = rule.RememberSize;

        NumSavedW.Value = Math.Clamp(rule.SavedWidth, 0, 3840);
        NumSavedH.Value = Math.Clamp(rule.SavedHeight, 0, 2160);
        UpdateSavedSizeSubtitle();

        TxtClassName.Text = rule.ClassName;
        NumMaxWidth.Value = Math.Clamp(rule.MaxWidth, 0, 3840);
        TxtTitleFilter.Text = rule.TitleFilter;
        ChkExactTitle.IsChecked = rule.ExactTitle;

        rule.Bookmark ??= new BookmarkRuleOverride();
        int modeIdx = rule.Bookmark.EnabledMode switch
        {
            BookmarkRuleEnabledMode.Enabled => 1,
            BookmarkRuleEnabledMode.Disabled => 2,
            _ => 0
        };
        _segBookmarkMode = new SegmentedControlHost(
            [
                new SegmentedOption("跟随全局"),
                new SegmentedOption("始终启用"),
                new SegmentedOption("禁用书签")
            ],
            initialIndex: modeIdx,
            compact: true,
            fixedWidth: 252);
        _segBookmarkMode.SelectionChanged += _ => SyncBookmarkOverrideState();
        RuleBookmarkModeHost.Child = _segBookmarkMode.Root;

        TglUseCustomBookmarkStyle.IsOn = rule.Bookmark.UseCustomStyle;
        EnsureBookmarkStyleEditor();
        SyncBookmarkOverrideState();
    }

    private void EnsureBookmarkStyleEditor()
    {
        if (_bookmarkStyleEditor != null) return;
        var cfg = App.Current?.Config;
        var baseStyle = _target.Bookmark.UseCustomStyle
            ? _target.Bookmark.Style
            : (cfg?.Bookmark.DefaultStyle ?? new BookmarkStyleSettings());
        var personalization = cfg?.Personalization ?? new PersonalizationSettings();
        var sampleColor = ThemeManager.ResolveAccentRgb(personalization);
        bool isTopmost = cfg?.Bookmark.IsBookmarkTopmost ?? true;

        _bookmarkStyleEditor = new BookmarkStyleEditorControl(
            baseStyle,
            personalization,
            string.IsNullOrWhiteSpace(_target.DisplayName) ? _target.ProcessName : _target.DisplayName,
            sampleColor,
            initialIsTopmost: isTopmost);
        BookmarkStyleEditorHost.Children.Add(_bookmarkStyleEditor.RootElement);
    }

    private void OnCustomBookmarkStyleToggled(object sender, RoutedEventArgs e)
    {
        SyncBookmarkOverrideState();
    }

    private void SyncBookmarkOverrideState()
    {
        if (_bookmarkStyleEditor == null) return;
        bool disabledByRule = _segBookmarkMode.SelectedIndex == 2;
        bool useCustom = TglUseCustomBookmarkStyle.IsOn;
        TglUseCustomBookmarkStyle.IsEnabled = !disabledByRule;
        _bookmarkStyleEditor.SetIsEditable(!disabledByRule && useCustom);
    }

    private void OnEdgeGapSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (TxtEdgeGapVal != null)
            TxtEdgeGapVal.Text = FormatGapValue(e.NewValue);
    }

    private void OnPeekPxSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (TxtPeekPxVal != null)
            TxtPeekPxVal.Text = FormatPeekSliderValue(e.NewValue);
    }

    private static string FormatGapValue(double v)
    {
        int n = (int)Math.Round(v);
        return n <= 0 ? "全局" : $"{n}px";
    }

    private static string FormatPeekSliderValue(double v)
    {
        int idx = (int)Math.Round(v);
        return idx <= 0 ? "全局" : $"{idx + 1}px";
    }

    private void OnSavedSizeNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        UpdateSavedSizeSubtitle();
    }

    private void UpdateSavedSizeSubtitle()
    {
        if (TxtSavedSizeSub == null || NumSavedW == null || NumSavedH == null) return;
        int w = double.IsNaN(NumSavedW.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedW.Value));
        int h = double.IsNaN(NumSavedH.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedH.Value));
        TxtSavedSizeSub.Text = (w > 0 && h > 0) ? $"已记忆 {w}×{h}px" : "自动记录贴边尺寸";
    }

    private void OnClearSizeClick(object sender, RoutedEventArgs e)
    {
        NumSavedW.Value = 0;
        NumSavedH.Value = 0;
        UpdateSavedSizeSubtitle();
    }

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        DeleteRequested = true;
        Hide();
    }

    private void OnPrimarySaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        string proc = BindTargetRule.CleanProcessName(TxtProcessName.Text);
        if (string.IsNullOrWhiteSpace(proc))
        {
            _tabBar.SetSelectedIndex(0, silent: true);
            TabGeneral.Visibility = Visibility.Visible;
            TabBookmark.Visibility = Visibility.Collapsed;
            TxtError.Text = "进程名不能为空。";
            TxtError.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

        int gap = Math.Clamp((int)Math.Round(SldEdgeGap.Value), 0, 300);
        int peekSliderIdx = Math.Clamp((int)Math.Round(SldPeekPx.Value), 0, 59);
        int peek = peekSliderIdx == 0 ? 0 : peekSliderIdx + 1;

        _target.ProcessName = proc;
        _target.DisplayName = string.IsNullOrWhiteSpace(TxtDisplayName.Text) ? proc : TxtDisplayName.Text.Trim();
        _target.LastEdge = CmbEdge.SelectedIndex switch
        {
            1 => DockEdge.Right,
            2 => DockEdge.Left,
            3 => DockEdge.Top,
            4 => DockEdge.Bottom,
            _ => DockEdge.None
        };
        _target.EdgeGap = gap;
        _target.PeekPixels = peek;
        _target.AutoRedock = TglAutoRedock.IsOn;
        _target.HideFromTaskbar = TglHideTaskbar.IsOn;
        HideTrayIconSelected = TglHideTrayIcon.IsOn;
        _target.RememberSize = TglRememberSize.IsOn;
        _target.SavedWidth = double.IsNaN(NumSavedW.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedW.Value));
        _target.SavedHeight = double.IsNaN(NumSavedH.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedH.Value));
        _target.ClassName = TxtClassName.Text.Trim();
        _target.MaxWidth = double.IsNaN(NumMaxWidth.Value) ? 0 : Math.Max(0, (int)Math.Round(NumMaxWidth.Value));
        _target.TitleFilter = TxtTitleFilter.Text.Trim();
        _target.ExactTitle = ChkExactTitle.IsChecked == true;

        _target.Bookmark ??= new BookmarkRuleOverride();
        _target.Bookmark.EnabledMode = _segBookmarkMode.SelectedIndex switch
        {
            1 => BookmarkRuleEnabledMode.Enabled,
            2 => BookmarkRuleEnabledMode.Disabled,
            _ => BookmarkRuleEnabledMode.FollowGlobal
        };
        _target.Bookmark.UseCustomStyle = TglUseCustomBookmarkStyle.IsOn;
        if (_target.Bookmark.UseCustomStyle && _bookmarkStyleEditor != null)
        {
            _target.Bookmark.Style = _bookmarkStyleEditor.BuildStyle();
        }
        _target.Bookmark.Normalize();
    }
}
