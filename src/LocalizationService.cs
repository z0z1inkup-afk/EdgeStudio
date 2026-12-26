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
        ["界面语言 / UI Language"] = "UI Language / 界面语言",
        ["主题与色彩"] = "Theme & Accent Color",
        ["界面主题模式"] = "Theme Mode",
        ["跟随系统"] = "System",
        ["跟随设备"] = "System",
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
        ["多窗底座"] = "Multi-App Dock",
        ["多个软件合并收纳 · 滚轮快速切窗"] = "Merge docked apps · Scroll to switch",
        ["极简光丝"] = "Light Sliver",
        ["彩色细条"] = "Color Strip",
        ["贴边彩色细条 · 悬停展开标签"] = "Slim edge strip · Hover to expand",
        ["书签形态"] = "Bookmark Style",
        ["多窗底座与展开态同步"] = "Synced with dock & expanded states",
        ["悬停多窗底座上下滚动快速轮换"] = "Scroll over dock to switch apps",
        ["打开右侧开关自动贴边"] = "Toggle switch to auto-dock",
        ["常驻罗列"] = "Always Listed",
        ["快捷预设色板"] = "Quick Preset Swatches",
        ["拖动取色盘或点选下方色板实时预览"] = "Pick a color or click a preset below to preview",
        ["性能说明：仅在开启此开关时检测桌面双击，关闭后不占用后台资源。玩高帧率竞技游戏或使用 4K/8K 高回报率鼠标时，可随时按需关闭。"] = "Performance: Desktop double-click detection only runs while enabled and uses zero background resources when off. Turn it off anytime for competitive FPS games or 4K/8K high-polling mice.",
        ["卡片大小"] = "Card Size",
        ["卡片样式"] = "Card Style",
        ["卡片不透明度"] = "Card Opacity",
        ["弹出目标显示器"] = "Target Monitor",
        ["屏幕锚点位置"] = "Screen Anchor",
        ["调节弹窗宽高与字号比例，改完可点右上角测试预览"] = "Adjust toast width & font scale; test via top-right button",
        ["切换亚克力通透、柔和磨砂或高对比纯色背景"] = "Choose translucent acrylic, soft frosted, or crisp solid",
        ["调低更通透，调高文字更清晰（建议 85% ~ 95%）"] = "Lower for glass feel, higher for sharper text (85%~95% recommended)",
        ["多屏办公时可固定副屏或跟随鼠标所在屏幕"] = "Pin to a specific monitor or follow your cursor screen",
        ["默认右上角，顶部预留间距自动避开桌面时钟"] = "Top-right by default with safe top margin for desktop widgets",
        ["发送测试通知"] = "Send Test Toast",
        ["最近记录"] = "Recent History",

        // 托盘隐私与管理弹窗
        ["验证"] = "Verify",
        ["验证身份"] = "Identity Verification",
        ["请依次点击或滑动圆点还原九宫格手势"] = "Draw your 3×3 gesture pattern to continue",
        ["请输入无痕恢复密码以继续"] = "Enter your privacy password to continue",
        ["九宫格验证"] = "Pattern Verification",
        ["无痕恢复密码"] = "Privacy Password",
        ["密码验证"] = "Password Verification",
        ["输入密码"] = "Enter password",
        ["再次输入密码"] = "Re-enter password",
        ["忘记密码或手势？点击安全重置"] = "Forgot password or pattern? Safe Reset",
        ["安全重置说明：为防止他人在无感知下篡改名单，重置将立即清除密码锁，并把所有已隐藏的托盘图标全部恢复显示到系统任务栏。"] = "Safe Reset: Clears the forgotten lock and immediately restores all hidden tray icons back to the Windows taskbar.",
        ["确认清除密码并还原全部托盘图标"] = "Confirm Clear Lock & Restore All Icons",
        ["托盘图标管理"] = "Tray Icons",
        ["隐私验证保护"] = "Privacy Lock",
        ["将指定软件的托盘图标从任务栏与折叠区隐身，软件后台照常运行"] = "Hide selected tray icons from taskbar & overflow while apps keep running",
        ["后台运行状态监控"] = "Background Readiness Monitor",
        ["图标右下角显示小圆点提示运行状态，未启动的软件可点击一键补启"] = "Show green/amber status dot on tray icon and allow one-click relaunch",
        ["托盘中的第三方软件"] = "Third-Party Tray Apps",
        ["刷新列表"] = "Refresh",
        ["重试隐藏"] = "Retry Hide",
        ["启用无痕恢复保护"] = "Enable Privacy Lock",
        ["管理本列表或恢复被深度隐藏的托盘图标前需先验证身份"] = "Require verification before viewing or restoring protected hidden tray icons",
        ["验证方式"] = "Protection Method",
        ["简单密码 / PIN"] = "Password / PIN",
        ["九宫格手势"] = "3×3 Pattern",
        ["无痕恢复保护"] = "Privacy Lock Settings",
        ["新密码（留空保持原密码）"] = "New Password (leave blank to keep current)",
        ["设置密码（至少 4 位）"] = "Set Password (at least 4 characters)",
        ["确认密码"] = "Confirm Password",
        ["密码凭据"] = "Password Credentials",
        ["九宫格手势图案"] = "3×3 Pattern",
        ["按住鼠标滑动或依次点击圆点连接至少 4 个节点"] = "Drag or click to connect at least 4 dots",
        ["重新绘制"] = "Redraw",

        // 偏好设置弹窗（自启 / 双击 / 置顶描边 / 消息通知区 / 书签歌词）
        ["开机自动启动方式"] = "Startup Mode",
        ["配置登录 Windows 后的后台静默自启策略"] = "Configure silent auto-start behavior after Windows sign-in",
        ["启用开机自动启动"] = "Enable Launch at Startup",
        ["登录 Windows 后自动在后台静默运行 EdgeStudio"] = "Run EdgeStudio silently in the background after signing in",
        ["标准注册表启动（推荐日常使用）"] = "Standard Registry Startup (Recommended)",
        ["任务计划最高权限启动（免 UAC 接管管理员软件）"] = "Elevated Task Scheduler Startup (Bypasses UAC for admin apps)",
        ["触发动作"] = "Trigger Action",
        ["双击桌面空白处时执行的操作"] = "Action performed when double-clicking empty desktop area",
        ["唤出 / 收起全部贴边窗口"] = "Toggle All Docked Windows",
        ["仅切换勾选的指定软件"] = "Toggle Selected Apps Only",
        ["将刚激活的活动窗口贴边隐藏"] = "Dock Last Active Window",
        ["描边颜色与样式"] = "Border Color & Geometry",
        ["线条粗细"] = "Border Thickness",
        ["圆角半径"] = "Corner Radius",
        ["不透明度"] = "Opacity",
        ["监听消息来源"] = "Monitored IM Sources",
        ["微信 (WeChat 4.0)"] = "WeChat 4.0",
        ["腾讯 QQ (QQNT)"] = "Tencent QQ (QQNT)",
        ["企业微信 (WeCom)"] = "WeCom",
        ["钉钉 (DingTalk)"] = "DingTalk",
        ["飞书 / Lark"] = "Feishu / Lark",
        ["免打扰与交互"] = "Do Not Disturb & Synergy",
        ["通知隐私脱敏模式"] = "Privacy Redaction Mode",
        ["隐藏发送者昵称与具体消息正文，仅提示收到新消息"] = "Hide sender name and message preview on desktop toast cards",
        ["隐私模式"] = "Privacy Mode",
        ["全屏免打扰"] = "Pause in Fullscreen",
        ["玩游戏或看全屏视频时自动静音不弹窗"] = "Suppress popup toast cards during fullscreen games or videos",
        ["联动边缘书签未读角标"] = "Sync Unread Badges to Edge Bookmarks",
        ["收到新消息时在对应贴边书签显示未读数字角标与悬停消息预览"] = "Show unread count badge and hover message preview on docked bookmarks",
        ["退出全屏时汇总提醒"] = "Show Missed Summary After Fullscreen",
        ["全屏游戏或观影结束后，自动合并提醒期间静默拦截的新消息"] = "Push a single summary toast after exiting fullscreen if messages arrived",
        ["群聊免打扰时放行 @我"] = "Allow @Mentions in Muted Groups",
        ["弹窗位置与外观"] = "Monitor Placement & Card Style",
        ["弹出显示器"] = "Target Monitor",
        ["主显示器"] = "Primary Monitor",
        ["跟随鼠标所在屏幕"] = "Follow Cursor Monitor",
        ["指定显示器"] = "Specific Monitor",
        ["停靠角落"] = "Screen Corner",
        ["右上角"] = "Top-Right",
        ["左上角"] = "Top-Left",
        ["右下角"] = "Bottom-Right",
        ["左下角"] = "Bottom-Left",
        ["卡片尺寸"] = "Card Size",
        ["紧凑"] = "Compact",
        ["标准"] = "Standard",
        ["宽大"] = "Large",
        ["卡片材质"] = "Card Material",
        ["停留时长"] = "Display Duration",
        ["最大并列数"] = "Max Visible Cards",
        ["已屏蔽的会话"] = "Muted Conversations",
        ["外观与形态"] = "Appearance & Shape",
        ["触发与交互"] = "Triggers & Shortcuts",
        ["媒体与桌面歌词"] = "Media & Desktop Lyrics",
        ["书签悬停迷你音乐卡片"] = "Hover Mini Media Player",
        ["独立双语桌面歌词"] = "Bilingual Desktop Lyrics",
        ["锁定桌面歌词（鼠标穿透）"] = "Lock Desktop Lyrics (Click-Through)",
        ["显示双行双语翻译歌词"] = "Show Bilingual Translation Line",

        // 备份便携与清理弹窗
        ["配置备份迁移与真便携模式"] = "Configuration Backup & Portable Mode",
        ["支持导入/导出脱敏 JSON 配置文件，或启用软件目录随 U 盘/同步盘漫游的真便携模式"] = "Import/export sanitized JSON backups or enable USB-roaming portable mode",
        ["启用真便携模式（根目录 portable.flag）"] = "Enable True Portable Mode (portable.flag in app root)",
        ["开启后所有规则直接保存在软件目录 config.json 中，换电脑或放 U 盘漫游不再清空规则"] = "Store config.json directly in app folder for seamless cross-PC roaming",
        ["存储模式"] = "Storage Mode",
        ["配置导入与导出"] = "Import & Export Backup",
        ["导出时保留本机软件完整路径 (.exe)（跨不同电脑迁移建议取消勾选，按进程名自动匹配）"] = "Include local .exe file paths in export (uncheck when migrating across PCs)",
        ["导出配置备份 (.json)"] = "Export Backup (.json)",
        ["导入配置备份 (.json)"] = "Import Backup (.json)",
        ["未发现失效规则"] = "No Stale Rules Found",
        ["当前所有离线规则对应的可执行文件路径均有效或为按进程名动态匹配。"] = "All offline rules either point to valid executables or match dynamically by process name.",
        ["清理失效离线规则"] = "Clean Stale Offline Rules",
        ["需要管理员权限"] = "Administrator Privileges Required",

        // 新手引导与在线更新弹窗
        ["欢迎使用 EdgeStudio"] = "Welcome to EdgeStudio",
        ["轻量级 Windows 窗口贴边隐藏、单窗口置顶与系统托盘隐身收纳工作台"] = "Lightweight Windows 4-edge auto-hide, layered bookmarks & zero-injection tray hub",
        ["选择界面外观"] = "Choose Theme Mode",
        ["已知晓，之后不再显示"] = "Got It, Don't Show Again",
        ["仅本次关闭"] = "Close for Now",
        ["已知晓，关闭教程"] = "Close Guide",
        ["检查版本更新"] = "Software Update",
        ["官方直连"] = "GitHub Direct",
        ["加速镜像"] = "Mirror Proxy",
        ["检测中..."] = "Checking...",
        ["已是最新"] = "Up to Date",
        ["重新检查"] = "Check Again",
        ["发现新版本"] = "Update Available",
        ["立即下载并更新"] = "Download & Update Now",
        ["跳过此版本"] = "Skip This Version",
        ["正在更新"] = "Updating...",
        ["取消下载"] = "Cancel Download",
        ["校验通过"] = "Verified",
        ["操作受阻"] = "Update Error",
        ["重试"] = "Retry"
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
        if (string.Equals(trimmed, "已暂停 · 窗口停泊保护", StringComparison.Ordinal))
            return "Paused · Window Dock Protection";

        var mOffline = Regex.Match(trimmed, @"^未运行的已配置软件\s*\((\d+)\)$");
        if (mOffline.Success)
            return $"Configured Offline Apps ({mOffline.Groups[1].Value})";

        var mHiddenTray = Regex.Match(trimmed, @"^已收纳系统托盘\s*\((\d+)\)$");
        if (mHiddenTray.Success)
            return $"Hidden System Tray ({mHiddenTray.Groups[1].Value})";

        var mTrayRun = Regex.Match(trimmed, @"^运行中\s*·\s*(\d+)\s*贴边(.*)$");
        if (mTrayRun.Success)
        {
            string tail = Regex.Replace(mTrayRun.Groups[2].Value, @"(\d+)\s*未启动", "$1 offline");
            return $"Running · {mTrayRun.Groups[1].Value} docked{tail}";
        }

        var mTrayPause = Regex.Match(trimmed, @"^已暂停\s*·\s*(\d+)\s*贴边(.*)$");
        if (mTrayPause.Success)
        {
            string tail = Regex.Replace(mTrayPause.Groups[2].Value, @"(\d+)\s*未启动", "$1 offline");
            return $"Paused · {mTrayPause.Groups[1].Value} docked{tail}";
        }

        var mRuleTitle = Regex.Match(trimmed, @"^软件配置\s*—\s*(.+)$");
        if (mRuleTitle.Success)
            return $"App Rule — {mRuleTitle.Groups[1].Value}";

        var mCountdown = Regex.Match(trimmed, @"^请仔细阅读声明\s*\((\d+)s\)$");
        if (mCountdown.Success)
            return $"Please Read Notice ({mCountdown.Groups[1].Value}s)";

        var mCleanBtn = Regex.Match(trimmed, @"^确认清理\s*\((\d+)\)$");
        if (mCleanBtn.Success)
            return $"Clean ({mCleanBtn.Groups[1].Value})";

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

        // ComboBox 下拉项在未展开 Popup 时不在视觉树子级中，必须始终显式遍历 Items
        if (root is ComboBox cmb)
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
                if (tb.ReadLocalValue(TextBlock.TextProperty) is Microsoft.UI.Xaml.Data.BindingExpressionBase)
                    break;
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
            case PasswordBox pbox when !string.IsNullOrEmpty(pbox.PlaceholderText):
            {
                string next = TranslateDynamicControlString(pbox, OriginalPlaceholderProperty, pbox.PlaceholderText);
                if (!string.Equals(pbox.PlaceholderText, next, StringComparison.Ordinal))
                    pbox.PlaceholderText = next;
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
            case MenuFlyoutItem mfi when !string.IsNullOrEmpty(mfi.Text):
            {
                string next = TranslateDynamicControlString(mfi, OriginalTextProperty, mfi.Text);
                if (!string.Equals(mfi.Text, next, StringComparison.Ordinal))
                    mfi.Text = next;
                break;
            }
            case MenuFlyoutSubItem mfsi when !string.IsNullOrEmpty(mfsi.Text):
            {
                string next = TranslateDynamicControlString(mfsi, OriginalTextProperty, mfsi.Text);
                if (!string.Equals(mfsi.Text, next, StringComparison.Ordinal))
                    mfsi.Text = next;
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
