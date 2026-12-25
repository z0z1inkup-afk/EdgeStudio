using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SteamEdgeHide.UIEffects;

namespace SteamEdgeHide;

public sealed partial class RuleEditDialog : ContentDialog
{
    private readonly BindTargetRule _target;
    private readonly SegmentedControlHost _tabBar;
    private BookmarkStyleEditorControl? _bookmarkStyleEditor;
    private readonly int _initialSavedWidth;
    private readonly int _initialSavedHeight;
    private bool _clearFormProfilesRequested;

    public bool HideTrayIconSelected { get; private set; }
    public bool DeleteRequested { get; private set; }
    public Action? RequestPickTargetWindow { get; set; }

    public RuleEditDialog(
        BindTargetRule rule,
        bool isTrayIconHidden = false,
        bool isExistingRule = true)
    {
        InitializeComponent();
        _target = rule;
        HideTrayIconSelected = isTrayIconHidden;

        SettingsUiKit.ConfigureDialog(this, targetWidth: 760, minWidth: 680, maxWidth: 820, maxHeight: 690);
        Loading += (_, _) =>
        {
            DialogRootPanel.Width = SettingsUiKit.ComputeResponsiveContentWidth(XamlRoot, 720, 480);
            double scrollH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(XamlRoot, chromeOverhead: 184, minHeight: 240, maxHeight: 486);
            TabGeneral.MaxHeight = scrollH;
            TabBookmarkScroll.MaxHeight = scrollH;
            LocalizationService.ApplyToDialog(this);
        };
        if (App.Current?.Config?.Personalization != null)
            ThemeManager.ApplyToDialog(this, App.Current.Config.Personalization);

        string displayTitle = string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ProcessName : rule.DisplayName;
        TxtTitle.Text = $"软件配置 — {displayTitle}";
        TxtSubtitle.Text = $"{rule.ProcessName}.exe · 独立贴边规则与书签外观";
        BtnDeleteRule.Visibility = isExistingRule ? Visibility.Visible : Visibility.Collapsed;
        InteractionMotionHelper.AttachTactilePressFeedback(BtnDeleteRule, hoverScale: 1.0f, pressScale: 0.96f);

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
            TabBookmarkScroll.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (idx == 1)
            {
                EnsureBookmarkStyleEditor();
                InteractionMotionHelper.AnimateSectionReveal(TabBookmarkScroll);
            }
            else
            {
                InteractionMotionHelper.AnimateSectionReveal(TabGeneral);
            }
        };
        HeaderTabHost.Child = _tabBar.Root;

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

        TglAutoRedock.IsOn = rule.AutoRedock;
        TglHideTaskbar.IsOn = rule.HideFromTaskbar;
        TglHideTrayIcon.IsOn = isTrayIconHidden;
        _initialSavedWidth = Math.Clamp(rule.SavedWidth, 0, 3840);
        _initialSavedHeight = Math.Clamp(rule.SavedHeight, 0, 2160);
        TglRememberSize.IsOn = rule.RememberSize;
        TglMultiFormMemory.IsOn = rule.EnableMultiFormMemory;
        TglKeepAliveHide.IsOn = rule.KeepAliveHideForHotkeys;

        NumSavedW.Value = _initialSavedWidth;
        NumSavedH.Value = _initialSavedHeight;
        UpdateSavedSizeSubtitle();
        SyncMultiFormUiState();

        TxtClassName.Text = rule.ClassName;
        NumMaxWidth.Value = Math.Clamp(rule.MaxWidth, 0, 3840);
        TxtTitleFilter.Text = rule.TitleFilter;
        ChkExactTitle.IsChecked = rule.ExactTitle;

        rule.Bookmark ??= new BookmarkRuleOverride();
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
            initialIsTopmost: isTopmost,
            initialLuminousDisplayMode: cfg?.Bookmark.LuminousDisplayMode ?? LuminousDisplayMode.ExpandedList,
            initialAnchorMode: cfg?.Bookmark.BookmarkAnchorMode ?? BookmarkAnchorMode.FreeFollow,
            isGlobalMode: false);
        BookmarkStyleEditorHost.Children.Add(_bookmarkStyleEditor.RootElement);
    }

    private void OnCustomBookmarkStyleToggled(object sender, RoutedEventArgs e)
    {
        SyncBookmarkOverrideState();
    }

    private void SyncBookmarkOverrideState()
    {
        if (_bookmarkStyleEditor == null) return;
        TglUseCustomBookmarkStyle.IsEnabled = true;
        _bookmarkStyleEditor.SetIsEditable(TglUseCustomBookmarkStyle.IsOn);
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

    private void OnRememberSizeToggled(object sender, RoutedEventArgs e)
    {
        SyncMultiFormUiState();
    }

    private void OnMultiFormMemoryToggled(object sender, RoutedEventArgs e)
    {
        SyncMultiFormUiState();
    }

    private void SyncMultiFormUiState()
    {
        if (TglRememberSize == null || TglMultiFormMemory == null || TxtMultiFormSub == null) return;
        TglMultiFormMemory.IsEnabled = TglRememberSize.IsOn;

        if (!TglRememberSize.IsOn)
        {
            TxtMultiFormSub.Text = "需先开启「记忆贴边窗口大小」";
            return;
        }

        if (!TglMultiFormMemory.IsOn)
        {
            TxtMultiFormSub.Text = "已关闭，所有窗口形态共用单一尺寸";
            return;
        }

        if (_clearFormProfilesRequested)
        {
            TxtMultiFormSub.Text = "已清零，将在下次贴边时自动识别不同窗口形态";
            return;
        }

        var profiles = _target.FormProfiles?.Where(p => p != null && p.HasValidSize()).ToList() ?? [];
        if (profiles.Count == 0)
        {
            TxtMultiFormSub.Text = "将在下次贴边时自动区分固定登录框与可拉伸主窗口";
            return;
        }

        var summaryParts = profiles
            .Take(3)
            .Select(p => $"{(p.IsResizable ? "可拉伸" : "固定")} {p.Width}×{p.Height}");
        string extra = profiles.Count > 3 ? $" 等 {profiles.Count} 项" : "";
        TxtMultiFormSub.Text = $"已记忆 {profiles.Count} 种形态：{string.Join(" / ", summaryParts)}{extra}";
    }

    private void OnClearSizeClick(object sender, RoutedEventArgs e)
    {
        _clearFormProfilesRequested = true;
        NumSavedW.Value = 0;
        NumSavedH.Value = 0;
        UpdateSavedSizeSubtitle();
        SyncMultiFormUiState();
    }

    private async void OnAdvancedExpanderExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        // 等待 Expander 展开测量更新后平滑滚到底部，确保全部子选项立即可见
        await Task.Delay(120);
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (TabGeneral.ScrollableHeight > 0)
            {
                TabGeneral.ChangeView(null, TabGeneral.ScrollableHeight, null, disableAnimation: false);
            }
        });
    }

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        DeleteRequested = true;
        Hide();
    }

    private void OnPickWindowInDialogClick(object sender, RoutedEventArgs e)
    {
        if (RequestPickTargetWindow != null)
        {
            RequestPickTargetWindow.Invoke();
            Hide();
        }
    }

    private void OnPrimarySaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        string proc = BindTargetRule.CleanProcessName(TxtProcessName.Text);
        if (string.IsNullOrWhiteSpace(proc))
        {
            _tabBar.SetSelectedIndex(0, silent: true);
            TabGeneral.Visibility = Visibility.Visible;
            TabBookmarkScroll.Visibility = Visibility.Collapsed;
            TxtError.Text = "进程名不能为空。";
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
        _target.EdgeGap = 0;
        _target.PeekPixels = 0;
        _target.AutoRedock = TglAutoRedock.IsOn;
        _target.HideFromTaskbar = TglHideTaskbar.IsOn;
        HideTrayIconSelected = TglHideTrayIcon.IsOn;
        _target.RememberSize = TglRememberSize.IsOn;
        _target.EnableMultiFormMemory = TglMultiFormMemory.IsOn;
        _target.KeepAliveHideForHotkeys = TglKeepAliveHide.IsOn;
        _target.FormProfiles ??= [];
        if (_clearFormProfilesRequested)
        {
            _target.FormProfiles.Clear();
        }

        int newSavedW = double.IsNaN(NumSavedW.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedW.Value));
        int newSavedH = double.IsNaN(NumSavedH.Value) ? 0 : Math.Max(0, (int)Math.Round(NumSavedH.Value));
        _target.SavedWidth = newSavedW;
        _target.SavedHeight = newSavedH;

        if (_target.EnableMultiFormMemory &&
            (newSavedW != _initialSavedWidth || newSavedH != _initialSavedHeight || _clearFormProfilesRequested))
        {
            if (WindowFormProfile.IsValidSize(newSavedW, newSavedH))
            {
                var primary = _target.GetPrimaryResizableProfile();
                if (primary != null)
                {
                    primary.Width = newSavedW;
                    primary.Height = newSavedH;
                }
                else
                {
                    _target.FormProfiles.Add(new WindowFormProfile
                    {
                        ProfileId = WindowFormProfile.BuildDefaultProfileId(true, TxtClassName.Text.Trim()),
                        Width = newSavedW,
                        Height = newSavedH,
                        IsResizable = true,
                        ClassName = TxtClassName.Text.Trim()
                    });
                }
            }
        }
        _target.NormalizeFormProfiles();
        _target.ClassName = TxtClassName.Text.Trim();
        _target.MaxWidth = double.IsNaN(NumMaxWidth.Value) ? 0 : Math.Max(0, (int)Math.Round(NumMaxWidth.Value));
        _target.TitleFilter = TxtTitleFilter.Text.Trim();
        _target.ExactTitle = ChkExactTitle.IsChecked == true;

        _target.Bookmark ??= new BookmarkRuleOverride();
        _target.Bookmark.EnabledMode = BookmarkRuleEnabledMode.FollowGlobal;
        _target.Bookmark.UseCustomStyle = TglUseCustomBookmarkStyle.IsOn;
        if (_target.Bookmark.UseCustomStyle && _bookmarkStyleEditor != null)
        {
            _target.Bookmark.Style = _bookmarkStyleEditor.BuildStyle();
        }
        _target.Bookmark.Normalize();
    }
}
