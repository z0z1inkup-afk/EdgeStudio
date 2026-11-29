using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SteamEdgeHide;

public sealed partial class RuleEditDialog : ContentDialog
{
    private readonly BindTargetRule _target;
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
        if (App.Current?.Config?.Personalization != null)
            ThemeManager.ApplyToDialog(this, App.Current.Config.Personalization);

        TxtSubtitle.Text = $"正在配置：{rule.DisplayName} ({rule.ProcessName}.exe)";
        LblEdgeGap.Text = $"展开边缘间距 (0=全局{globalGap}px)";
        LblPeekPx.Text = $"收起露边宽度 (0=全局{globalPeek}px)";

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
        NumEdgeGap.Value = Math.Clamp(rule.EdgeGap, 0, 300);
        NumPeekPx.Value = Math.Clamp(rule.PeekPixels, 0, 60);
        ChkAutoRedock.IsChecked = rule.AutoRedock;
        ChkHideTaskbar.IsChecked = rule.HideFromTaskbar;
        ChkHideTrayIcon.IsChecked = isTrayIconHidden;
        DeleteRuleSection.Visibility = isExistingRule ? Visibility.Visible : Visibility.Collapsed;
        ChkRememberSize.IsChecked = rule.RememberSize;
        NumSavedW.Value = Math.Clamp(rule.SavedWidth, 0, 3840);
        NumSavedH.Value = Math.Clamp(rule.SavedHeight, 0, 2160);
        TxtClassName.Text = rule.ClassName;
        NumMaxWidth.Value = Math.Clamp(rule.MaxWidth, 0, 3840);
        TxtTitleFilter.Text = rule.TitleFilter;
        ChkExactTitle.IsChecked = rule.ExactTitle;

        rule.Bookmark ??= new BookmarkRuleOverride();
        CmbRuleBookmarkMode.SelectedIndex = rule.Bookmark.EnabledMode switch
        {
            BookmarkRuleEnabledMode.Enabled => 1,
            BookmarkRuleEnabledMode.Disabled => 2,
            _ => 0
        };
        ChkUseCustomBookmarkStyle.IsChecked = rule.Bookmark.UseCustomStyle;
        SyncBookmarkOverrideHostVisibility();
    }

    private void OnCustomBookmarkStyleToggled(object sender, RoutedEventArgs e)
    {
        SyncBookmarkOverrideHostVisibility();
    }

    private void SyncBookmarkOverrideHostVisibility()
    {
        bool useCustom = ChkUseCustomBookmarkStyle.IsChecked == true;
        if (useCustom && _bookmarkStyleEditor == null)
        {
            var cfg = App.Current?.Config;
            var baseStyle = _target.Bookmark.UseCustomStyle
                ? _target.Bookmark.Style
                : (cfg?.Bookmark.DefaultStyle ?? new BookmarkStyleSettings());
            var personalization = cfg?.Personalization ?? new PersonalizationSettings();
            var sampleColor = ThemeManager.ResolveAccentRgb(personalization);
            _bookmarkStyleEditor = new BookmarkStyleEditorControl(
                baseStyle,
                personalization,
                string.IsNullOrWhiteSpace(_target.DisplayName) ? _target.ProcessName : _target.DisplayName,
                sampleColor);
            BookmarkStyleOverrideHost.Children.Add(_bookmarkStyleEditor.RootElement);
        }
        BookmarkStyleOverrideHost.Visibility = useCustom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnClearSizeClick(object sender, RoutedEventArgs e)
    {
        NumSavedW.Value = 0;
        NumSavedH.Value = 0;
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
            TxtError.Text = "进程名不能为空。";
            TxtError.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

        int peek = double.IsNaN(NumPeekPx.Value) ? 0 : (int)Math.Round(NumPeekPx.Value);
        if (peek == 1)
        {
            TxtError.Text = "收起露边宽度请设为 0（跟随全局）或 2 ~ 60 像素。";
            TxtError.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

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
        _target.EdgeGap = double.IsNaN(NumEdgeGap.Value) ? 0 : Math.Clamp((int)Math.Round(NumEdgeGap.Value), 0, 300);
        _target.PeekPixels = Math.Clamp(peek, 0, 60);
        _target.AutoRedock = ChkAutoRedock.IsChecked == true;
        _target.HideFromTaskbar = ChkHideTaskbar.IsChecked == true;
        HideTrayIconSelected = ChkHideTrayIcon.IsChecked == true;
        _target.RememberSize = ChkRememberSize.IsChecked == true;
        _target.SavedWidth = double.IsNaN(NumSavedW.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedW.Value));
        _target.SavedHeight = double.IsNaN(NumSavedH.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedH.Value));
        _target.ClassName = TxtClassName.Text.Trim();
        _target.MaxWidth = double.IsNaN(NumMaxWidth.Value) ? 0 : Math.Max(0, (int)Math.Round(NumMaxWidth.Value));
        _target.TitleFilter = TxtTitleFilter.Text.Trim();
        _target.ExactTitle = ChkExactTitle.IsChecked == true;

        _target.Bookmark ??= new BookmarkRuleOverride();
        _target.Bookmark.EnabledMode = CmbRuleBookmarkMode.SelectedIndex switch
        {
            1 => BookmarkRuleEnabledMode.Enabled,
            2 => BookmarkRuleEnabledMode.Disabled,
            _ => BookmarkRuleEnabledMode.FollowGlobal
        };
        _target.Bookmark.UseCustomStyle = ChkUseCustomBookmarkStyle.IsChecked == true;
        if (_target.Bookmark.UseCustomStyle && _bookmarkStyleEditor != null)
        {
            _target.Bookmark.Style = _bookmarkStyleEditor.BuildStyle();
        }
        _target.Bookmark.Normalize();
    }
}
