using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace SteamEdgeHide;

public enum AppLanguage
{
    ZhCn = 0,
    EnUs = 1
}

/// <summary>
/// 轻量零侵入中英双语本地化服务：支持保留控件原始中文快照并在简体中文 / English 间免重启实时切换。
/// </summary>
public static class LocalizationService
{
    public static AppLanguage CurrentLanguage { get; private set; } = AppLanguage.ZhCn;

    public static bool IsEnglish => CurrentLanguage == AppLanguage.EnUs;

    public static event Action<AppLanguage>? LanguageChanged;

    private static readonly DependencyProperty OriginalTextProperty =
        DependencyProperty.RegisterAttached("OriginalText", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));

    private static readonly DependencyProperty OriginalHeaderProperty =
        DependencyProperty.RegisterAttached("OriginalHeader", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));

    private static readonly DependencyProperty OriginalPlaceholderProperty =
        DependencyProperty.RegisterAttached("OriginalPlaceholder", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));

    private static readonly DependencyProperty OriginalToolTipProperty =
        DependencyProperty.RegisterAttached("OriginalToolTip", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));

    private static readonly Dictionary<string, string> s_zhToEn = new(StringComparer.Ordinal)
    {
        // 主窗口顶栏与左栏
        ["管理贴边绑定软件"] = "EdgeStudio Workspace",
        ["检查是否有新版本可用"] = "Check for updates",
        ["切换深浅色主题、强调色与窗口磨砂效果"] = "Customize theme, language, accent color, and backdrop",
        ["教程与关于"] = "Guide & About",
        ["查看新手使用教程、常见问题与关于信息"] = "View quick start guide, FAQ, and about info",
        ["配置与便携"] = "Backup & Portable",
        ["导入/导出配置文件，或开启真便携模式"] = "Import/export JSON config or toggle portable mode",
        ["全局偏好与控制"] = "Global Preferences",
        ["点左侧文字进详细设置 · 与托盘实时同步"] = "Click item text for details · Synced with tray",
        ["01 · 交互方式"] = "01 · Interactions",
        ["书签设置"] = "Edge Bookmarks",
        ["点击定制边缘书签形态、配色、内容与触发方式；右侧开关控制全局贴边引擎启停"] = "Customize bookmark shape, color, lyrics & trigger; right switch toggles engine",
        ["开启或暂停全局贴边隐藏引擎"] = "Enable or pause global edge-docking engine",
        ["桌面双击控制"] = "Desktop Double-Click",
        ["双击空白处唤出/收起全部"] = "Double-click empty desktop to toggle all",
        ["点击配置桌面双击触发动作与目标软件"] = "Configure desktop double-click action & targets (on-demand mouse hook)",
        ["开启或关闭双击桌面空白处控制贴边窗口"] = "Toggle desktop blank area double-click control (mounts low-level hook only when on)",
        ["02 · 显示与外观"] = "02 · Display & Visuals",
        ["置顶窗口高亮"] = "Topmost Window Border",
        ["点击自定义置顶高亮描边的颜色、粗细、圆角与透明度"] = "Customize topmost highlight border color, thickness, radius & opacity",
        ["开启或关闭置顶窗口的边框高亮提示"] = "Enable or disable colored highlight border on pinned topmost windows",
        ["桌面消息通知区"] = "Message Notification Hub",
        ["在桌面角落推送微信/QQ新消息"] = "Corner message toasts for WeChat / QQ / IMs",
        ["点击配置微信 / QQ 桌面消息通知卡片的来源、隐私与位置"] = "Configure IM sources, monitor placement, muted chats & history",
        ["开启或关闭微信 / QQ 桌面消息通知推送"] = "Enable or disable desktop message notification cards",
        ["03 · 系统与自动化"] = "03 · System & Automation",
        ["开机自动启动"] = "Launch at Startup",
        ["登录系统后静默接管窗口"] = "Start silently on Windows sign-in",
        ["点击切换标准注册表自启或管理员任务计划高权限自启"] = "Configure standard registry startup or elevated Task Scheduler startup",
        ["登录 Windows 后自动在后台启动 EdgeStudio"] = "Automatically start EdgeStudio silently when signing in to Windows",
        ["隐藏系统托盘"] = "System Tray Deep-Hide",
        ["点击管理要隐藏的系统托盘软件"] = "Click to manage hidden system tray apps & privacy lock",
        ["点击管理要隐藏的系统托盘软件与验证保护"] = "Manage hidden system tray icons, anti-flicker & privacy protection",
        ["开启或关闭系统托盘图标隐藏功能"] = "Enable or disable system tray icon hiding",
        ["全屏自动隐藏"] = "Hide on Fullscreen",
        ["全屏游戏或视频时彻底隐藏贴边软件与系统任务栏"] = "Auto-hide docked windows, bookmarks & taskbar in fullscreen games/videos",
        ["在全屏游戏或播放视频时自动隐藏贴边软件与书签"] = "Automatically hide docked apps and bookmarks during fullscreen games or videos",
        ["立即呼出 / 收起贴边窗口"] = "Slide Out / Hide Docked Windows",
        ["立即收起所有贴边窗口"] = "Hide All Docked Windows Now",
        ["立即呼出所有贴边窗口"] = "Slide Out All Docked Windows",
        ["一键展开或收起所有已开启贴边的窗口"] = "Expand or collapse all active edge-docked windows",
        ["快捷键设置"] = "Global Hotkeys",
        ["自定义呼出收起、窗口置顶等全局快捷键"] = "Customize global keyboard shortcuts",
        ["退出程序（还原所有窗口）"] = "Quit & Restore All Windows",
        ["退出 EdgeStudio 并自动还原所有被贴边或隐藏的窗口"] = "Quit EdgeStudio safely and restore all docked windows and hidden tray icons",

        // 主窗口右栏工作台
        ["打开右侧开关即可自动贴边收纳，点「配置」可微调边缘与尺寸"] = "Turn on the switch to dock an app; click Configure for rules & filters",
        ["刷新窗口"] = "Refresh",
        ["准星取窗"] = "Pick Window",
        ["按住或点击后将十字准星移至目标窗口，精准识别同进程多窗口的类名与标题"] = "Pick a specific window on screen to auto-fill process, class name, and title",
        ["浏览选择软件"] = "Browse App",
        ["搜索软件名、进程或标题..."] = "Search app, process, or title...",
        ["全部"] = "All",
        ["已贴边"] = "Docked",
        ["运行中"] = "Running",
        ["场景预设"] = "Presets",
        ["切换或保存一组贴边软件开关方案（如办公/游戏模式）"] = "Switch or save workspace docking presets (e.g. Work / Gaming)",
        ["清理失效"] = "Clean Stale",
        ["一键清理本地可执行文件路径已不存在的离线残留规则"] = "Remove offline rules whose executable path no longer exists on disk",
        ["配置"] = "Configure",
        ["微调该软件的贴边方向、多形态尺寸记忆、窗口过滤与书签外观"] = "Configure dock edge, multi-form size memory, window filters, and bookmark style",
        ["开启后自动贴边收纳此软件窗口，关闭则还原显示"] = "Enable auto edge-docking for this app; turn off to restore",
        ["暂未检测到活动软件或已存规则"] = "No matching active windows or saved rules",
        ["先打开需要贴边收纳的软件再点「刷新窗口」，或点右上角「浏览选择软件」手动添加"] = "Open an app and click Refresh, use Pick Window, or click Browse App to add manually",

        // 托盘右键面板 & 二级托盘浮窗
        ["主题外观"] = "Appearance",
        ["快捷操作"] = "Quick Actions",
        ["呼出/收起"] = "Slide All",
        ["暂停引擎"] = "Pause",
        ["恢复引擎"] = "Resume",
        ["一键还原"] = "Restore All",
        ["主工作台"] = "Workspace",
        ["展开全部"] = "Expand All",
        ["暂无已收纳托盘 · 点击管理"] = "No hidden tray icons · Click to manage",
        ["快捷偏好"] = "Quick Settings",
        ["书签外观与交互"] = "Bookmarks & Lyrics",
        ["通知消息记录"] = "Notification History",
        ["退出并还原"] = "Quit & Restore",
        ["已收纳托盘"] = "Hidden Tray",
        ["临时全放"] = "Release All",
        ["一键收回"] = "Reclaim All",
        ["左键唤窗 · 右键菜单"] = "Left-click: Open · Right-click: Menu",
        ["管理"] = "Manage",
        ["主界面"] = "Main UI",

        // 规则编辑与通用弹窗按钮
        ["保存并应用"] = "Save & Apply",
        ["保存并生效"] = "Save & Apply",
        ["保存设置"] = "Save",
        ["恢复默认"] = "Reset Defaults",
        ["取消"] = "Cancel",
        ["关闭"] = "Close",
        ["知道了"] = "Got It",
        ["稍后"] = "Later",
        ["以管理员身份重启"] = "Restart as Administrator",
        ["移除规则"] = "Delete Rule",
        ["软件配置"] = "App Rule Settings",
        ["配置独立贴边规则、窗口过滤与书签外观"] = "Configure edge docking, window filters, and custom bookmark appearance",
        ["常规与贴边"] = "General & Edge",
        ["书签外观"] = "Bookmark Style",
        ["基础信息与贴边"] = "Basic Info & Dock Edge",
        ["显示名称"] = "Display Name",
        ["进程名 (不含.exe)"] = "Process (no .exe)",
        ["贴边方向"] = "Dock Edge",
        ["自动吸附"] = "Auto Snap",
        ["屏幕右侧"] = "Right Edge",
        ["屏幕左侧"] = "Left Edge",
        ["屏幕顶部"] = "Top Edge",
        ["屏幕底部"] = "Bottom Edge",
        ["窗口行为与尺寸记忆"] = "Window Behavior & Size Memory",
        ["重启自动保持贴边"] = "Auto-Redock on Launch",
        ["重新打开该软件时自动贴边"] = "Automatically dock when the app launches again",
        ["隐藏任务栏图标"] = "Hide Taskbar Icon",
        ["不在 Windows 任务栏显示图标"] = "Hide app button from Windows taskbar while docked",
        ["深度隐藏托盘图标"] = "Deep-Hide Tray Icon",
        ["在系统托盘区隐身该软件图标"] = "Move this app's tray icon into Secondary Tray Hub",
        ["记忆贴边窗口大小"] = "Remember Docked Size",
        ["自动记录中"] = "Auto-recording",
        ["清零"] = "Reset",
        ["清除"] = "Clear",
        ["高级窗口过滤与手动尺寸"] = "Advanced Window Filters & Manual Size",
        ["吸管抓取目标窗口"] = "Pick Target Window",
        ["点击后用十字准星点选屏幕上的窗口，自动填入进程名、类名与标题"] = "Click a window on screen with crosshair to auto-fill process, class, and title",
        ["启用多形态窗口记忆 (适用于微信等含独立登录框的软件)"] = "Multi-form size memory (separates fixed login dialogs from main window)",
        ["兼容软件全局热键（隐藏时不休眠）"] = "Keep-alive offscreen hide (preserves app's own global hotkeys)",
        ["限定窗口类名"] = "Window Class Filter",
        ["标题关键字"] = "Window Title Filter",
        ["可留空"] = "Optional",
        ["最大宽度限制 (px)"] = "Max Width Limit (px)",
        ["手动记忆宽 (px)"] = "Saved Width (px)",
        ["手动记忆高 (px)"] = "Saved Height (px)",
        ["标题关键字启用精确匹配"] = "Require exact window title match",
        ["独立自定义书签外观"] = "Custom Bookmark Style for This App",
        ["边缘书签默认始终启用，开启右侧开关可为本软件单独配置形态与配色"] = "Enable to override global bookmark shape and colors for this app",

        // 快捷键弹窗
        ["点击任一录入框后直接按下组合键；按 Backspace / Delete 或点击清除可禁用"] = "Click a box and press shortcut keys; press Backspace/Delete or Clear to disable",
        ["窗口贴边与置顶"] = "Window Docking & Topmost",
        ["手动呼出 / 收起窗口"] = "Slide Out / Hide Windows",
        ["绑定 / 解绑指向窗口"] = "Bind / Unbind Window Under Cursor",
        ["钉在最前端 / 取消置顶"] = "Pin / Unpin Topmost Window",
        ["暂停 / 恢复贴边隐藏"] = "Pause / Resume Docking Engine",
        ["快捷选取槽位软件 (1~0)"] = "Quick Slot Switch (1~0)",
        ["全屏穿透唤出槽位 (1~0)"] = "Fullscreen Slot Override (1~0)",
        ["在全屏视频或无边框全屏游戏中穿透唤出窗口，需选择 2 个修饰键"] = "Summon slot window over fullscreen video/borderless games (2 modifiers required)",
        ["面板与隐私控制"] = "Panels & Privacy Control",
        ["唤出 / 隐藏 EdgeStudio"] = "Show / Hide EdgeStudio UI",
        ["隐藏 / 恢复选中托盘图标"] = "Toggle Selected Tray Deep-Hide",
        ["呼出 / 收起二级托盘区"] = "Toggle Secondary Tray Hub",

        // 个性化、通知与常见设置标题
        ["软件个性化与外观中心"] = "Personalization & Appearance",
        ["自定义工作台主题深浅、全局强调色、面板材质与透明度"] = "Customize theme mode, UI language, accent color, and backdrop material",
        ["界面语言 / Language"] = "UI Language / 界面语言",
        ["主题与色彩"] = "Theme & Accent Color",
        ["界面主题模式"] = "Theme Mode",
        ["跟随系统"] = "System",
        ["浅色"] = "Light",
        ["深色"] = "Dark",
        ["跟随 Windows 系统强调色"] = "Use Windows Accent Color",
        ["材质与透明度"] = "Backdrop & Opacity",
        ["窗口材质偏好"] = "Window Backdrop",
        ["亚克力"] = "Acrylic",
        ["云母"] = "Mica",
        ["磨砂"] = "Frosted",
        ["极简纯色"] = "Solid",
        ["纯色"] = "Solid",
        ["面板不透明度"] = "Panel Opacity",
        ["紧凑底座"] = "MiniDock",
        ["极简光丝"] = "Light Sliver",
        ["发送测试通知"] = "Send Test Toast",
        ["最近记录"] = "Recent History"
    };

    public static void SetLanguage(AppLanguage language, bool raiseEvent = true)
    {
        if (!Enum.IsDefined(typeof(AppLanguage), language))
            language = AppLanguage.ZhCn;

        bool changed = CurrentLanguage != language;
        CurrentLanguage = language;
        if (changed && raiseEvent)
        {
            LanguageChanged?.Invoke(language);
        }
    }

    public static string Tr(string zh, string en) =>
        CurrentLanguage == AppLanguage.EnUs ? en : zh;

    public static string TranslateText(string? rawZh)
    {
        if (string.IsNullOrEmpty(rawZh) || CurrentLanguage == AppLanguage.ZhCn)
            return rawZh ?? string.Empty;

        string trimmed = rawZh.Trim();
        if (s_zhToEn.TryGetValue(trimmed, out string? exact))
            return exact;

        // 动态带计数的状态词条自动翻译
        var mOffline = Regex.Match(trimmed, @"^未运行的已配置软件\s*\((\d+)\)$");
        if (mOffline.Success)
            return $"Offline Configured Apps ({mOffline.Groups[1].Value})";

        var mHiddenTray = Regex.Match(trimmed, @"^已收纳系统托盘\s*\((\d+)\)$");
        if (mHiddenTray.Success)
            return $"Hidden System Tray ({mHiddenTray.Groups[1].Value})";

        var mTrayRun = Regex.Match(trimmed, @"^运行中\s*·\s*(\d+)\s*贴边(.*)$");
        if (mTrayRun.Success)
            return $"Running · {mTrayRun.Groups[1].Value} docked{mTrayRun.Groups[2].Value}";

        var mTrayPause = Regex.Match(trimmed, @"^已暂停\s*·\s*(\d+)\s*贴边(.*)$");
        if (mTrayPause.Success)
            return $"Paused · {mTrayPause.Groups[1].Value} docked{mTrayPause.Groups[2].Value}";

        var mRuleTitle = Regex.Match(trimmed, @"^软件配置\s*—\s*(.+)$");
        if (mRuleTitle.Success)
            return $"App Rule — {mRuleTitle.Groups[1].Value}";

        return rawZh;
    }

    public static void ApplyToDialog(ContentDialog dialog)
    {
        if (dialog == null) return;

        if (dialog.Title is string titleStr && !string.IsNullOrEmpty(titleStr))
        {
            dialog.Title = TranslateDynamicControlString(dialog, OriginalHeaderProperty, titleStr);
        }

        if (!string.IsNullOrEmpty(dialog.PrimaryButtonText))
            dialog.PrimaryButtonText = CurrentLanguage == AppLanguage.EnUs ? TranslateText(dialog.PrimaryButtonText) : RestoreZhIfKnown(dialog.PrimaryButtonText);
        if (!string.IsNullOrEmpty(dialog.SecondaryButtonText))
            dialog.SecondaryButtonText = CurrentLanguage == AppLanguage.EnUs ? TranslateText(dialog.SecondaryButtonText) : RestoreZhIfKnown(dialog.SecondaryButtonText);
        if (!string.IsNullOrEmpty(dialog.CloseButtonText))
            dialog.CloseButtonText = CurrentLanguage == AppLanguage.EnUs ? TranslateText(dialog.CloseButtonText) : RestoreZhIfKnown(dialog.CloseButtonText);

        if (dialog.Content is DependencyObject contentRoot)
        {
            ApplyToVisualTree(contentRoot);
        }

        dialog.Opened -= OnDialogOpenedApplyLocalization;
        dialog.Opened += OnDialogOpenedApplyLocalization;
    }

    private static void OnDialogOpenedApplyLocalization(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (sender.Content is DependencyObject root)
            ApplyToVisualTree(root);
    }

    private static string RestoreZhIfKnown(string current)
    {
        foreach (var kv in s_zhToEn)
        {
            if (string.Equals(kv.Value, current, StringComparison.Ordinal))
                return kv.Key;
        }
        return current;
    }

    public static void ApplyToVisualTree(DependencyObject? root)
    {
        if (root == null) return;

        ApplySingleNode(root);

        if (root is Expander exp)
        {
            if (exp.Header is DependencyObject headerObj)
                ApplyToVisualTree(headerObj);
            if (exp.Content is DependencyObject expContent)
                ApplyToVisualTree(expContent);
        }
        else if (root is ContentControl cc && cc.Content is DependencyObject ccObj && VisualTreeHelper.GetChildrenCount(root) == 0)
        {
            ApplyToVisualTree(ccObj);
        }
        else if (root is Panel panel && VisualTreeHelper.GetChildrenCount(root) == 0)
        {
            foreach (var child in panel.Children)
                ApplyToVisualTree(child);
        }
        else if (root is Border border && border.Child is DependencyObject bChild && VisualTreeHelper.GetChildrenCount(root) == 0)
        {
            ApplyToVisualTree(bChild);
        }
        else if (root is ScrollViewer sv && sv.Content is DependencyObject svChild && VisualTreeHelper.GetChildrenCount(root) == 0)
        {
            ApplyToVisualTree(svChild);
        }
        else if (root is ComboBox cmb && VisualTreeHelper.GetChildrenCount(root) == 0)
        {
            foreach (var item in cmb.Items)
            {
                if (item is DependencyObject dItem)
                    ApplyToVisualTree(dItem);
            }
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            ApplyToVisualTree(child);
        }
    }

    private static void ApplySingleNode(DependencyObject node)
    {
        if (ToolTipService.GetToolTip(node) is string tip && !string.IsNullOrEmpty(tip))
        {
            string nextTip = TranslateDynamicControlString(node, OriginalToolTipProperty, tip);
            if (!string.Equals(tip, nextTip, StringComparison.Ordinal))
                ToolTipService.SetToolTip(node, nextTip);
        }

        switch (node)
        {
            case TextBlock tb when !string.IsNullOrEmpty(tb.Text):
            {
                string next = TranslateDynamicControlString(tb, OriginalTextProperty, tb.Text);
                if (!string.Equals(tb.Text, next, StringComparison.Ordinal))
                    tb.Text = next;
                break;
            }
            case TextBox box when !string.IsNullOrEmpty(box.PlaceholderText):
            {
                string next = TranslateDynamicControlString(box, OriginalPlaceholderProperty, box.PlaceholderText);
                if (!string.Equals(box.PlaceholderText, next, StringComparison.Ordinal))
                    box.PlaceholderText = next;
                break;
            }
            case Expander exp when exp.Header is string hStr && !string.IsNullOrEmpty(hStr):
            {
                string next = TranslateDynamicControlString(exp, OriginalHeaderProperty, hStr);
                if (!string.Equals(hStr, next, StringComparison.Ordinal))
                    exp.Header = next;
                break;
            }
            case ComboBoxItem cbi when cbi.Content is string cStr && !string.IsNullOrEmpty(cStr):
            {
                string next = TranslateDynamicControlString(cbi, OriginalTextProperty, cStr);
                if (!string.Equals(cStr, next, StringComparison.Ordinal))
                    cbi.Content = next;
                break;
            }
            case ButtonBase btn when btn.Content is string bStr && !string.IsNullOrEmpty(bStr):
            {
                string next = TranslateDynamicControlString(btn, OriginalTextProperty, bStr);
                if (!string.Equals(bStr, next, StringComparison.Ordinal))
                    btn.Content = next;
                break;
            }
        }
    }

    private static string TranslateDynamicControlString(DependencyObject obj, DependencyProperty prop, string currentVal)
    {
        string? savedZh = obj.GetValue(prop) as string;
        if (CurrentLanguage == AppLanguage.EnUs)
        {
            if (string.IsNullOrEmpty(savedZh))
            {
                savedZh = currentVal;
                obj.SetValue(prop, savedZh);
            }
            else
            {
                // 若业务代码用新中文刷新了控件文本，自动同步快照
                string prevTranslated = TranslateText(savedZh);
                if (!string.Equals(currentVal, prevTranslated, StringComparison.Ordinal) &&
                    !string.Equals(currentVal, savedZh, StringComparison.Ordinal))
                {
                    savedZh = currentVal;
                    obj.SetValue(prop, savedZh);
                }
            }
            return TranslateText(savedZh);
        }
        else
        {
            if (!string.IsNullOrEmpty(savedZh))
            {
                // 若切回中文前业务代码已写入新的中文值，以新中文为准
                if (currentVal.Any(c => c > 127))
                {
                    obj.SetValue(prop, currentVal);
                    return currentVal;
                }
                return savedZh;
            }
            return currentVal;
        }
    }
}
