using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SteamEdgeHide.UIEffects;
using Windows.UI;

namespace SteamEdgeHide;

/// <summary>
/// 最近桌面消息通知历史回看抽屉弹窗：支持查看错过消息、一键唤出并定位聊天会话、单条加入屏蔽及清空记录。
/// </summary>
public static class NotificationHistoryDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        var dlg = PreferenceDialogs.CreateStyledDialog(xamlRoot, primaryText: string.Empty);
        dlg.PrimaryButtonText = string.Empty;
        dlg.CloseButtonText = LocalizationService.Tr("关闭", "Close");
        dlg.DefaultButton = ContentDialogButton.Close;
        SettingsUiKit.ConfigureDialog(dlg, targetWidth: 620, minWidth: 520, maxWidth: 680, maxHeight: 640, xamlRoot: xamlRoot);

        double contentW = SettingsUiKit.ComputeResponsiveContentWidth(xamlRoot, 580, 420);
        double scrollMaxH = SettingsUiKit.ComputeResponsiveScrollMaxHeight(xamlRoot, chromeOverhead: 204, minHeight: 180, maxHeight: 450, maxDialogHeight: 640);

        var btnClearAll = new Button
        {
            Content = LocalizationService.Tr("清空记录", "Clear All"),
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(SettingsUiKit.ControlCornerRadius),
            FontSize = 12,
            Language = LocalizationService.IsEnglish ? "en-US" : "zh-CN"
        };
        AutomationProperties.SetName(btnClearAll, LocalizationService.Tr("清空记录", "Clear All"));
        SettingsUiKit.ApplyButtonStyle(btnClearAll, "DangerGhostButtonStyle");
        InteractionMotionHelper.AttachTactilePressFeedback(btnClearAll, hoverScale: 1.0f, pressScale: 0.96f);

        var root = new StackPanel { Width = contentW, Spacing = 12 };
        root.Children.Add(SettingsUiKit.CreateDialogHeader(
            LocalizationService.Tr("最近消息通知记录", "Recent Notification History"),
            LocalizationService.Tr(
                "仅保存在本次运行内存中（不落盘留痕），点击条目即可唤出窗口并尝试直达会话",
                "Stored in memory only for this session (never written to disk). Click Open Chat to jump directly to the conversation."),
            rightControl: btnClearAll));

        var listStack = new StackPanel { Spacing = 8, Padding = new Thickness(0, 2, 4, 8) };
        var scroll = new ScrollViewer
        {
            MaxHeight = scrollMaxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 12, 0),
            Content = listStack
        };
        root.Children.Add(scroll);

        void RebuildHistoryRows()
        {
            listStack.Children.Clear();
            var items = App.Current.GetRecentNotificationsSnapshot();
            btnClearAll.IsEnabled = items.Count > 0;

            if (items.Count == 0)
            {
                listStack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
                    BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(20, 28, 20, 28),
                    Child = new TextBlock
                    {
                        Text = LocalizationService.Tr(
                            "暂无最近通知记录（收到新桌面消息卡片后会自动暂存于此）",
                            "No recent notifications yet (incoming message toasts will appear here during this session)"),
                        FontFamily = SettingsUiKit.EditorialFont,
                        FontSize = 12.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                    }
                });
                return;
            }

            bool privacy = App.Current.Config.NotificationHub.PrivacyMode;
            foreach (var msg in items)
            {
                var (appLabel, _) = NotificationHubSettings.FormatMutedKeyForDisplay($"{msg.AppKey}::{msg.SenderName}");
                string senderDisplay = privacy
                    ? LocalizationService.Tr("新消息提醒（隐私保护开启中）", "New Message (Privacy Mode)")
                    : (string.IsNullOrWhiteSpace(msg.SenderName) ? appLabel : msg.SenderName);
                string previewDisplay = privacy
                    ? LocalizationService.Tr("内容已隐藏，点击右侧「定位会话」唤出软件查看", "Content hidden; click Open Chat to view")
                    : (string.IsNullOrWhiteSpace(msg.MessagePreview) ? LocalizationService.Tr("[新消息]", "[New message]") : msg.MessagePreview);

                var rowBorder = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = ThemeManager.GetBrush("ElevatedCardSurfaceBrush", Color.FromArgb(255, 255, 255, 255)),
                    BorderBrush = ThemeManager.GetBrush("ContainerSubtleBorderBrush", Color.FromArgb(24, 15, 23, 42)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 10, 12, 10)
                };

                var rowGrid = new Grid { ColumnSpacing = 10 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftInfo = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                titleLine.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 1, 6, 1),
                    Background = ThemeManager.GetBrush("SectionBadgeBgBrush", Color.FromArgb(255, 224, 231, 255)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = appLabel,
                        FontFamily = SettingsUiKit.FontMedium,
                        FontSize = 10.5,
                        Foreground = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235))
                    }
                });
                titleLine.Children.Add(new TextBlock
                {
                    Text = senderDisplay,
                    FontFamily = SettingsUiKit.FontMedium,
                    FontSize = 13,
                    FontWeight = FontWeights.Normal,
                    MaxWidth = 260,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.GetBrush("InkPrimaryBrush", Color.FromArgb(255, 9, 9, 11))
                });
                titleLine.Children.Add(new TextBlock
                {
                    Text = msg.ReceivedAt.ToString("HH:mm:ss"),
                    FontFamily = SettingsUiKit.EditorialFont,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                });

                leftInfo.Children.Add(titleLine);
                leftInfo.Children.Add(new TextBlock
                {
                    Text = previewDisplay,
                    FontFamily = SettingsUiKit.EditorialFont,
                    FontSize = 12,
                    MaxLines = 2,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
                });

                var actionStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center
                };

                bool isMuted = App.Current.Config.NotificationHub.IsSenderMuted(msg.AppKey, msg.SenderName);
                if (!privacy && !string.IsNullOrWhiteSpace(msg.SenderName))
                {
                    var btnMute = new Button
                    {
                        Content = isMuted
                            ? LocalizationService.Tr("已屏蔽", "Muted")
                            : LocalizationService.Tr("屏蔽", "Mute"),
                        IsEnabled = !isMuted,
                        Height = 28,
                        Padding = new Thickness(9, 0, 9, 0),
                        CornerRadius = new CornerRadius(7),
                        FontSize = 11.5
                    };
                    SettingsUiKit.ApplyButtonStyle(btnMute, "SubtleGhostButtonStyle");
                    AutomationProperties.SetName(
                        btnMute,
                        isMuted
                            ? LocalizationService.Tr($"已屏蔽 {senderDisplay}", $"Muted {senderDisplay}")
                            : LocalizationService.Tr($"屏蔽 {senderDisplay}", $"Mute {senderDisplay}"));
                    var captured = msg;
                    btnMute.Click += (_, _) =>
                    {
                        App.Current.MuteNotificationSender(captured.AppKey, captured.SenderName);
                        RebuildHistoryRows();
                    };
                    actionStack.Children.Add(btnMute);
                }

                var btnOpen = new Button
                {
                    Content = LocalizationService.Tr("定位会话", "Open Chat"),
                    Height = 28,
                    Padding = new Thickness(10, 0, 10, 0),
                    CornerRadius = new CornerRadius(7),
                    FontSize = 11.5
                };
                SettingsUiKit.ApplyButtonStyle(btnOpen, "RowActionButtonStyle");
                AutomationProperties.SetName(
                    btnOpen,
                    LocalizationService.Tr($"定位 {appLabel} 会话: {senderDisplay}", $"Open {appLabel} chat: {senderDisplay}"));
                var capturedOpen = msg;
                btnOpen.Click += (_, _) =>
                {
                    dlg.Hide();
                    App.Current.Controller.TryActivateNotificationTarget(
                        capturedOpen.SourceHwnd,
                        capturedOpen.ProcessName,
                        capturedOpen.AppKey,
                        capturedOpen.SenderName);
                };
                actionStack.Children.Add(btnOpen);

                Grid.SetColumn(leftInfo, 0);
                Grid.SetColumn(actionStack, 1);
                rowGrid.Children.Add(leftInfo);
                rowGrid.Children.Add(actionStack);
                rowBorder.Child = rowGrid;
                listStack.Children.Add(rowBorder);
            }
        }

        btnClearAll.Click += (_, _) =>
        {
            App.Current.ClearRecentNotifications();
            RebuildHistoryRows();
        };

        RebuildHistoryRows();
        dlg.Content = root;
        LocalizationService.ApplyToDialog(dlg);
        await dlg.ShowAsync();
    }
}
