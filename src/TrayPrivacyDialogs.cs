using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.UI;

namespace SteamEdgeHide;

/// <summary>3×3 九宫格手势板：支持按住鼠标滑动连线或依次点击圆点录入顺序（至少 4 个点），顺序以序号显示。</summary>
internal sealed class GesturePad : Grid
{
    private static SolidColorBrush s_idleBg => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
    private static SolidColorBrush s_idleBorder => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 212, 212, 216));
    private static SolidColorBrush s_activeBg => ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_activeFg => ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255));

    private readonly List<int> _sequence = [];
    private readonly Button[] _nodes = new Button[9];
    private bool _isDragging;

    public event Action? Changed;

    public string Secret => string.Join("-", _sequence);
    public int Count => _sequence.Count;

    public GesturePad()
    {
        Width = 176;
        Height = 176;
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        PointerReleased += (_, _) => _isDragging = false;
        PointerExited += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                _isDragging = false;
        };

        for (int i = 0; i < 3; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < 9; i++)
        {
            var btn = new Button
            {
                Width = 46,
                Height = 46,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(23),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = s_idleBg,
                BorderBrush = s_idleBorder,
                BorderThickness = new Thickness(1),
                Tag = i
            };
            btn.Click += OnNodeClick;
            btn.PointerPressed += OnNodePointerPressed;
            btn.PointerEntered += OnNodePointerEntered;
            SetRow(btn, i / 3);
            SetColumn(btn, i % 3);
            _nodes[i] = btn;
            Children.Add(btn);
        }
    }

    private void SelectNode(Button btn, int idx)
    {
        if (_sequence.Contains(idx)) return;

        _sequence.Add(idx);
        btn.Background = s_activeBg;
        btn.BorderBrush = s_activeBg;
        btn.Content = new TextBlock
        {
            Text = _sequence.Count.ToString(),
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = s_activeFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Changed?.Invoke();
    }

    private void OnNodePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx)
        {
            _isDragging = true;
            SelectNode(btn, idx);
        }
    }

    private void OnNodePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx &&
            (_isDragging || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
        {
            SelectNode(btn, idx);
        }
    }

    private void OnNodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx)
        {
            SelectNode(btn, idx);
        }
    }

    public void Reset()
    {
        _sequence.Clear();
        foreach (var n in _nodes)
        {
            n.Background = s_idleBg;
            n.BorderBrush = s_idleBorder;
            n.Content = null;
        }
        Changed?.Invoke();
    }
}

public static class TrayPrivacyDialogs
{
    private static SolidColorBrush s_inkPrimary => ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11));
    private static SolidColorBrush s_inkSecondary => ThemeManager.GetBrush("InkSecondaryBrush", Color.FromArgb(255, 39, 39, 42));
    private static SolidColorBrush s_inkMuted => ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 113, 113, 122));
    private static SolidColorBrush s_divider => ThemeManager.GetBrush("SoftDividerBrush", Color.FromArgb(255, 241, 242, 244));
    private static SolidColorBrush s_hairline => ThemeManager.GetBrush("HairlineBorderBrush", Color.FromArgb(255, 228, 228, 231));
    private static SolidColorBrush s_subtleBg => ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 244, 244, 245));
    private static SolidColorBrush s_danger => ThemeManager.GetBrush("DangerTextBrush", Color.FromArgb(255, 220, 38, 38));
    private const int MinGestureNodes = 4;
    private const int MaxVerifyAttempts = 5;

    /// <summary>主界面 / 托盘面板上的状态摘要；开启验证保护时只显示数量，不暴露被隐藏软件名称。</summary>
    public static string DescribeHint(AppConfig cfg)
    {
        var s = cfg.TrayDeepHide;
        string hk = cfg.Hotkeys.ToggleDeepHideTray;
        if (s.ProcessNames.Count == 0)
            return "未选择软件 · 点击「管理」添加";

        if (s.Enabled)
        {
            string tail = s.IsProtected ? " · 已启用验证保护" : string.Empty;
            return $"已深度隐藏 {s.ProcessNames.Count} 个软件图标{tail}";
        }

        return string.IsNullOrWhiteSpace(hk)
            ? $"已选 {s.ProcessNames.Count} 个软件 · 开启后生效"
            : $"已选 {s.ProcessNames.Count} 个软件 · {hk} 一键隐藏";
    }

    // ───────────────────────── 验证对话框 ─────────────────────────

    public static async Task<bool> ShowVerifyDialogAsync(XamlRoot xamlRoot, TrayDeepHideSettings settings)
    {
        if (!settings.IsProtected) return true;

        bool gesture = settings.ProtectMode == TrayProtectMode.Gesture;
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot, "验证");

        var root = new StackPanel { Width = 360, Spacing = 14, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(PreferenceDialogs.CreateDialogHeader(
            "验证身份",
            gesture ? "请依次点击圆点，还原你设置的九宫格手势" : "请输入无痕恢复密码"));
        root.Children.Add(new Border { Height = 1, Background = s_divider });

        PasswordBox? pwd = null;
        GesturePad? pad = null;
        if (gesture)
        {
            pad = new GesturePad { HorizontalAlignment = HorizontalAlignment.Center };
            root.Children.Add(pad);
        }
        else
        {
            pwd = new PasswordBox { CornerRadius = new CornerRadius(8), PlaceholderText = "输入密码" };
            root.Children.Add(pwd);
            dlg.Opened += (_, _) => pwd.Focus(FocusState.Programmatic);
        }

        var err = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_danger
        };
        root.Children.Add(err);

        bool verified = false;
        int fails = 0;
        dlg.PrimaryButtonClick += (_, args) =>
        {
            string secret = gesture ? pad!.Secret : pwd!.Password;
            if (settings.VerifySecret(secret))
            {
                verified = true;
                return;
            }

            fails++;
            if (fails >= MaxVerifyAttempts)
                return; // 连续失败达到上限，直接关闭对话框并判定失败

            args.Cancel = true;
            err.Text = $"验证未通过，还可尝试 {MaxVerifyAttempts - fails} 次";
            err.Visibility = Visibility.Visible;
            if (pad != null) pad.Reset();
            else pwd!.Password = string.Empty;
        };

        dlg.Content = root;
        await dlg.ShowAsync();
        return verified;
    }

    // ───────────────────────── 管理对话框 ─────────────────────────

    public static async Task<bool> ShowManagerDialogAsync(XamlRoot xamlRoot, AppConfig config)
    {
        var settings = config.TrayDeepHide;
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot, "保存并应用");

        var selected = new HashSet<string>(settings.ProcessNames, StringComparer.OrdinalIgnoreCase);

        var root = new StackPanel { Width = 480, Spacing = 14, Padding = new Thickness(0, 4, 4, 4) };
        root.Children.Add(PreferenceDialogs.CreateDialogHeader(
            "系统托盘图标管理与深度隐藏",
            "勾选后，该软件的托盘图标将同时从任务栏和「显示隐藏图标」折叠框中消失，软件后台照常运行"));
        root.Children.Add(new Border { Height = 1, Background = s_divider });

        // ── 列表区 ──
        var listHeader = new Grid { ColumnSpacing = 8 };
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var txtCount = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = s_inkSecondary
        };
        var btnRestoreAll = new Button
        {
            Content = "一键恢复全部",
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            FontSize = 11
        };
        ToolTipService.SetToolTip(btnRestoreAll, "立即恢复全部被深度隐藏的托盘图标，并清空当前勾选");
        var btnRefresh = new Button
        {
            Content = "刷新列表",
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            FontSize = 11
        };
        if (Application.Current.Resources["RowActionButtonStyle"] is Style rowStyle)
        {
            btnRestoreAll.Style = rowStyle;
            btnRefresh.Style = rowStyle;
        }
        Grid.SetColumn(btnRestoreAll, 1);
        Grid.SetColumn(btnRefresh, 2);
        listHeader.Children.Add(txtCount);
        listHeader.Children.Add(btnRestoreAll);
        listHeader.Children.Add(btnRefresh);
        root.Children.Add(listHeader);

        var listPanel = new StackPanel { Spacing = 2 };
        root.Children.Add(new Border
        {
            Background = s_subtleBg,
            BorderBrush = s_hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8),
            Child = new ScrollViewer
            {
                MaxHeight = 230,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listPanel
            }
        });

        void UpdateCount()
        {
            txtCount.Text = $"托盘中的第三方软件（已勾选 {selected.Count} 个）";
            btnRestoreAll.IsEnabled = selected.Count > 0 || settings.Enabled || SystemTrayManager.HiddenProcessCount > 0;
        }

        void RebuildList()
        {
            listPanel.Children.Clear();
            var icons = SystemTrayManager.EnumerateIcons(withIcons: true);
            var groups = icons
                .GroupBy(i => i.ProcessName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Any(i => i.InOverflow) ? 1 : 0)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                shown.Add(g.Key);
                var first = g.First();
                var withPixels = g.FirstOrDefault(i => i.IconBgra != null) ?? first;
                string place = g.Any(i => i.IsHidden)
                    ? "已深度隐藏"
                    : (g.Any(i => !i.InOverflow) ? "任务栏外显区" : "折叠隐藏区");
                string extra = g.Count() > 1 ? $" · {g.Count()} 个图标" : string.Empty;
                listPanel.Children.Add(CreateRow(g.Key, first.DisplayText, $"{g.Key}.exe · {place}{extra}", withPixels));
            }

            foreach (string name in selected.Where(n => !shown.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                listPanel.Children.Add(CreateRow(name, name, $"{name}.exe · 当前未在托盘中", null));
            }

            if (listPanel.Children.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = "未读取到第三方托盘图标（Win11 折叠区图标可先展开一次右下角「^」后点击刷新；若目标软件以管理员权限运行，请同步以管理员权限运行本程序）",
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6),
                    Foreground = s_inkMuted
                });
            }
            UpdateCount();
        }

        CheckBox CreateRow(string procName, string title, string meta, TrayIconInfo? iconSource)
        {
            var img = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            if (iconSource?.IconBgra != null)
            {
                _ = AssignIconAsync(img, iconSource);
            }

            var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 340,
                Foreground = s_inkPrimary
            });
            texts.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 340,
                Foreground = s_inkMuted
            });

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            content.Children.Add(img);
            content.Children.Add(texts);

            var cb = new CheckBox
            {
                Content = content,
                MinWidth = 0,
                Tag = procName,
                IsChecked = selected.Contains(procName)
            };
            cb.Checked += (_, _) => { selected.Add(procName); UpdateCount(); };
            cb.Unchecked += (_, _) => { selected.Remove(procName); UpdateCount(); };
            return cb;
        }

        btnRefresh.Click += (_, _) => RebuildList();
        RebuildList();

        root.Children.Add(new Border { Height = 1, Background = s_divider });

        // ── 无痕恢复保护 ──
        var chkProtect = new CheckBox
        {
            Content = "启用无痕恢复保护（管理本列表 / 重新显示图标前需验证）",
            FontSize = 13,
            IsChecked = settings.IsProtected
        };
        root.Children.Add(chkProtect);

        var protectPanel = new StackPanel { Spacing = 10, Padding = new Thickness(28, 0, 0, 0) };
        var cmbMode = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
        cmbMode.Items.Add(new ComboBoxItem { Content = "简单密码 / PIN" });
        cmbMode.Items.Add(new ComboBoxItem { Content = "九宫格手势（依次点击圆点，至少 4 个）" });
        cmbMode.SelectedIndex = settings.ProtectMode == TrayProtectMode.Gesture ? 1 : 0;
        protectPanel.Children.Add(cmbMode);

        var pwdPanel = new StackPanel { Spacing = 8 };
        var pwd1 = new PasswordBox
        {
            CornerRadius = new CornerRadius(8),
            PlaceholderText = settings.IsProtected && settings.ProtectMode == TrayProtectMode.Password
                ? "新密码（留空 = 保持原密码）"
                : "设置密码（至少 4 位）"
        };
        var pwd2 = new PasswordBox { CornerRadius = new CornerRadius(8), PlaceholderText = "再次输入密码" };
        pwdPanel.Children.Add(pwd1);
        pwdPanel.Children.Add(pwd2);
        protectPanel.Children.Add(pwdPanel);

        var gesturePanel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        var pad = new GesturePad();
        var gestureRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var txtGesture = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = s_inkMuted };
        var btnResetPad = new Button { Content = "重新录入", Height = 28, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(8), FontSize = 11 };
        if (Application.Current.Resources["RowActionButtonStyle"] is Style rowStyle2)
            btnResetPad.Style = rowStyle2;
        btnResetPad.Click += (_, _) => pad.Reset();
        gestureRow.Children.Add(btnResetPad);
        gestureRow.Children.Add(txtGesture);
        gesturePanel.Children.Add(pad);
        gesturePanel.Children.Add(gestureRow);
        protectPanel.Children.Add(gesturePanel);

        void UpdateGestureText()
        {
            txtGesture.Text = pad.Count == 0
                ? (settings.IsProtected && settings.ProtectMode == TrayProtectMode.Gesture ? "未录入 = 保持原手势" : "尚未录入")
                : $"已录入 {pad.Count} 个点";
        }
        pad.Changed += UpdateGestureText;
        UpdateGestureText();

        void UpdateProtectUi()
        {
            bool on = chkProtect.IsChecked == true;
            protectPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            pwdPanel.Visibility = cmbMode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            gesturePanel.Visibility = cmbMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        chkProtect.Checked += (_, _) => UpdateProtectUi();
        chkProtect.Unchecked += (_, _) => UpdateProtectUi();
        cmbMode.SelectionChanged += (_, _) => UpdateProtectUi();
        UpdateProtectUi();
        root.Children.Add(protectPanel);

        var chkApply = new CheckBox
        {
            Content = "保存后立即深度隐藏所选软件的托盘图标",
            FontSize = 13,
            IsChecked = settings.Enabled || selected.Count > 0
        };
        root.Children.Add(chkApply);

        btnRestoreAll.Click += (_, _) =>
        {
            selected.Clear();
            settings.Enabled = false;
            settings.ProcessNames.Clear();
            settings.Normalize();
            App.Current.TrayManager.RestoreAll();
            App.Current.NotifyRulesMutated();
            chkApply.IsChecked = false;
            RebuildList();
        };

        root.Children.Add(new TextBlock
        {
            Text = "实现方式：仅调用系统标准托盘接口切换图标显示状态，不向其他进程注入代码、不安装全局钩子；" +
                   "程序退出时会自动还原被隐藏的图标。个别杀毒软件可能提示读取任务栏信息，请选择信任本程序。",
            FontSize = 11,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_inkMuted
        });

        var err = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = s_danger
        };
        root.Children.Add(err);

        TrayProtectMode newMode = TrayProtectMode.None;
        string? newSecret = null;

        dlg.PrimaryButtonClick += (_, args) =>
        {
            newMode = TrayProtectMode.None;
            newSecret = null;

            void Fail(string msg)
            {
                err.Text = msg;
                err.Visibility = Visibility.Visible;
                args.Cancel = true;
            }

            if (chkProtect.IsChecked != true)
                return;

            if (cmbMode.SelectedIndex == 0)
            {
                newMode = TrayProtectMode.Password;
                bool keepExisting = settings.IsProtected && settings.ProtectMode == TrayProtectMode.Password;
                if (pwd1.Password.Length == 0 && pwd2.Password.Length == 0 && keepExisting)
                    return;
                if (pwd1.Password.Length < 4)
                {
                    Fail("密码至少需要 4 位字符。");
                    return;
                }
                if (pwd1.Password != pwd2.Password)
                {
                    Fail("两次输入的密码不一致。");
                    return;
                }
                newSecret = pwd1.Password;
            }
            else
            {
                newMode = TrayProtectMode.Gesture;
                bool keepExisting = settings.IsProtected && settings.ProtectMode == TrayProtectMode.Gesture;
                if (pad.Count == 0 && keepExisting)
                    return;
                if (pad.Count < MinGestureNodes)
                {
                    Fail($"九宫格手势至少需要连接 {MinGestureNodes} 个点。");
                    return;
                }
                newSecret = pad.Secret;
            }
        };

        dlg.Content = new ScrollViewer
        {
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };

        var res = await dlg.ShowAsync();
        if (res != ContentDialogResult.Primary)
            return false;

        settings.ProcessNames = selected.ToList();
        if (newMode == TrayProtectMode.None)
        {
            settings.ProtectMode = TrayProtectMode.None;
            settings.Salt = string.Empty;
            settings.SecretHash = string.Empty;
        }
        else
        {
            if (newSecret != null)
            {
                settings.SetSecret(newSecret);
            }
            settings.ProtectMode = newMode;
        }

        settings.Enabled = chkApply.IsChecked == true && selected.Count > 0;
        settings.Normalize();
        return true;
    }

    private static async Task AssignIconAsync(Image img, TrayIconInfo icon)
    {
        try
        {
            if (icon.IconBgra == null || icon.IconWidth <= 0 || icon.IconHeight <= 0) return;

            var buffer = CryptographicBuffer.CreateFromByteArray(icon.IconBgra);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                icon.IconWidth,
                icon.IconHeight,
                BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            img.Source = source;
        }
        catch
        {
            // 图标渲染失败时仅显示文字
        }
    }
}
