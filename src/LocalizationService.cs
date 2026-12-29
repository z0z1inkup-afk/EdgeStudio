using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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

    private static readonly DependencyProperty OriginalAutomationNameProperty =
        DependencyProperty.RegisterAttached("OriginalAutomationName", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));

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
        ["退出程序"] = "Quit App",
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
        ["呼出 / 收起贴边窗口"] = "Slide Out / Hide Windows",
        ["暂停引擎"] = "Pause",
        ["暂停自动贴边"] = "Pause Auto-Dock",
        ["恢复引擎"] = "Resume",
        ["恢复自动贴边"] = "Resume Auto-Dock",
        ["已暂停"] = "Paused",
        ["一键还原"] = "Restore All",
        ["一键还原全部隐藏"] = "Restore All Hidden",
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
        ["左键唤出 · 右键菜单 · 中键贴边"] = "Left: Open · Right: Menu · Mid: Dock",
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
        ["多窗底座"] = "Multi-App Dock",
        ["多个软件合并收纳 · 滚轮快速切窗"] = "Merge docked apps · Scroll to switch",
        ["独立书签"] = "Individual Tabs",
        ["独立书签 · 细条"] = "Individual · Strip",
        ["各软件独立贴边 · 可常驻或缩成细条"] = "Separate edge tabs · Always visible or thin strip",
        ["常驻标签"] = "Always Visible",
        ["贴边细条"] = "Edge Strip",
        ["调整贴边书签的形态（多窗底座/独立书签）与触发方式"] = "Adjust bookmark style (Multi-App Dock / Individual Tabs) and trigger mode",
        ["书签形态"] = "Bookmark Style",
        ["多窗底座与展开态同步"] = "Synced with dock & expanded states",
        ["悬停多窗底座上下滚动快速轮换"] = "Scroll over dock to switch apps",
        ["打开右侧开关自动贴边"] = "Toggle switch to auto-dock",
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
        ["自定义色值"] = "Custom Hex",
        ["曜石"] = "Obsidian",
        ["钴蓝"] = "Cobalt",
        ["翡翠"] = "Emerald",
        ["琥珀"] = "Amber",
        ["紫罗兰"] = "Violet",
        ["珊瑚"] = "Coral",
        ["EdgeStudio 工作台"] = "EdgeStudio Workspace",
        ["实时预览当前主题与强调色搭配"] = "Live preview of theme & accent pairing",
        ["贴边窗口示例 · 已启用"] = "Docked Window Sample · Active",
        ["主按钮示例"] = "Primary Button",
        ["修改参数时主工作台同步实时预览，取消将完整还原"] = "Live preview updates as you edit; Cancel restores all changes",
        ["浅色主题"] = "Light Theme",
        ["深色主题"] = "Dark Theme",
        ["置顶窗口高亮描边"] = "Topmost Window Highlight Border",
        ["自定义置顶窗口鼠标穿透外框的色彩、粗细与圆角"] = "Customize color, thickness & radius of click-through topmost border",
        ["描边色彩"] = "Border Color",
        ["几何与通透度"] = "Geometry & Opacity",
        ["描边粗细"] = "Thickness",
        ["圆角弧度"] = "Corner Radius",
        ["置顶窗口模拟边框"] = "Topmost Window Border Preview",
        ["鼠标穿透跟随，不影响窗口内任何操作"] = "Click-through overlay, never blocks window interactions",
        ["边缘书签设置"] = "Edge Bookmark Settings",
        ["定制书签视觉形态、零摩擦触发方式与多窗 MiniDock 底座"] = "Customize bookmark shape, trigger mode & Multi-App Dock",
        ["重置默认"] = "Reset Defaults",
        ["推荐"] = "Best",
        ["配色质感"] = "Color Style",
        ["应用主色智能取色"] = "Auto-extracted app icon color",
        ["磨砂点缀"] = "Frosted Accent",
        ["纯色醒目"] = "Solid Fill",
        ["静默形态"] = "Idle Mode",
        ["显示内容"] = "Content",
        ["仅图标"] = "Icon Only",
        ["图标+名"] = "Icon + Text",
        ["仅名称"] = "Text Only",
        ["透明度与位置"] = "Opacity & Position",
        ["静默透明度"] = "Idle Opacity",
        ["悬停书签时自动提亮至清晰状态"] = "Brightens automatically when hovered",
        ["书签悬停位置"] = "Bookmark Anchor",
        ["Ctrl+左键可拖至边缘任意位置"] = "Ctrl+drag to move anywhere along edge",
        ["自由定位"] = "Free",
        ["左·顶端"] = "Start",
        ["居中"] = "Center",
        ["右·底端"] = "End",
        ["窗口展开对齐"] = "Expand Alignment",
        ["窗口相对书签的展开方向"] = "Window alignment relative to bookmark",
        ["左 / 顶端"] = "Start",
        ["右 / 底端"] = "End",
        ["视觉风格"] = "Visual Style",
        ["浅色办公背景"] = "Light workspace backdrop",
        ["深色夜间背景"] = "Dark night backdrop",
        ["高饱和壁纸背景"] = "Vibrant wallpaper backdrop",
        ["点击左上圆点切换壁纸底色，悬停书签预览效果"] = "Click top-left dots to switch backdrop; hover bookmark to preview",
        ["当前沿用全局书签外观"] = "Using global bookmark style",
        ["开启上方开关可单独定制"] = "Turn on switch above to customize",
        ["触发方式"] = "Trigger Mode",
        ["点击"] = "Click",
        ["悬停"] = "Hover",
        ["点击书签唤出窗口\n切到其他窗口自动藏回"] = "Click tab to open window\nAuto-hides on focus loss",
        ["鼠标悬停自动唤出\n移开后自动藏回"] = "Hover to peek window\nAuto-hides when pointer leaves",
        ["悬停防误触延迟"] = "Hover Delay",
        ["底座滚轮切窗"] = "Dock Wheel Switch",
        ["快捷操控"] = "Quick Controls",
        ["槽位前置修饰键"] = "Slot Modifier Keys",
        ["仅改修饰键，数字 1~0 固定"] = "Modifiers only; digits 1–0 are fixed",
        ["允许书签被其他窗口遮挡"] = "Allow Bookmarks Behind Windows",
        ["开启后取消强制置顶，鼠标贴边 <=2px 仍可保底唤出"] = "Unpins topmost bookmark; <=2px edge touch still reveals it",
        ["书签组顶部快调按钮"] = "Quick-Adjust Button on Dock",
        ["在书签组顶部显示快调按钮"] = "Show quick-adjust button atop dock",
        ["左键弹出就地快调卡 · 右键打开主工作台 · 悬停滚轮微调透明度"] = "Left-click quick card · Right-click workspace · Wheel adjusts opacity",
        ["快调面板显示模块（自主勾选，右键书签菜单也可打开）"] = "Quick panel modules (also reachable from bookmark context menu)",
        ["触发方式切换"] = "Trigger mode toggle",
        ["书签透明度滑块"] = "Opacity slider",
        ["书签形态切换"] = "Shape switcher",
        ["书签置顶开关"] = "Topmost toggle",
        ["暂停贴边引擎"] = "Pause engine toggle",
        ["媒体控件与桌面歌词"] = "Media Widget & Desktop Lyrics",
        ["隐藏态悬停显示迷你音乐控件"] = "Hover Mini Music Player",
        ["悬停网易云等隐藏态音乐书签 280ms 弹出无焦点播放控件"] = "Hover hidden music bookmark for 280ms to show mini player",
        ["启用独立桌面歌词"] = "Enable Desktop Lyrics",
        ["基于系统媒体信息实时显示穿透桌面歌词（全屏自动隐藏）"] = "Click-through synced desktop lyrics (auto-hides in fullscreen)",
        ["锁定桌面歌词穿透"] = "Lock Lyrics Click-Through",
        ["关闭后可鼠标拖拽调整位置，并可右键打开歌词快捷菜单（锁定/偏移/切换词源/加载本地 LRC）"] = "Unlock to drag position or right-click for offset, source & local LRC",
        ["显示双语翻译歌词"] = "Show Bilingual Translation",
        ["外语歌曲存在中文翻译时自动双行展示，超长句自动平滑滚动"] = "Show translated second line when available with smooth marquee scroll",
        ["歌词字号大小"] = "Lyrics Font Size",
        ["歌词条最大宽度"] = "Lyrics Max Width",
        ["文字描边粗细"] = "Stroke Width",
        ["时间轴偏移微调"] = "Timeline Offset",
        ["正值提前显示，负值延后显示"] = "Positive shows earlier, negative delays",
        ["文字与描边色"] = "Text & Stroke Color",
        ["左侧为文字色，右侧为描边色"] = "Left: text color · Right: stroke color",
        ["左键单击锁定 · 失焦自动藏回 · 中键/右键钉住对照 · 悬停侧键窥视\nCtrl+左键拖拽跨边移动 · Shift+左键组内换位 · 底座滚轮快速切窗"] = "Left-click: Open · Blur: Auto-hide · Mid/Right: Pin · Side buttons: Peek\nCtrl+drag: Move edge · Shift+drag: Reorder · Wheel: Switch apps",
        ["监听与过滤"] = "Monitoring & Filters",
        ["外观与位置"] = "Appearance & Position",
        ["监听来源与隐私"] = "Sources & Privacy",
        ["卡片外观与材质"] = "Card Appearance & Material",
        ["显示位置与行为"] = "Placement & Behavior",
        ["监听微信消息"] = "Monitor WeChat",
        ["支持新版 Weixin 4.2 视觉离线监听、Weixin 4.0 与旧版 WeChat"] = "Supports Weixin 4.2 visual OCR, 4.0 & classic WeChat",
        ["监听 QQ 消息"] = "Monitor QQ",
        ["支持 QQNT 与经典 QQ"] = "Supports QQNT & classic QQ",
        ["微信透明驻留（防漏消息）"] = "WeChat Transparent Keep-Alive",
        ["推荐开启；若个别显卡出现卡顿或点击无响应，可关闭改用常规隐藏"] = "Recommended to avoid missed messages; turn off if GPU glitches occur",
        ["只显示“收到新消息”，隐藏联系人和内容"] = "Show generic alert without sender or content",
        ["群里 @我 仍提醒"] = "Allow @Mentions in Muted Groups",
        ["即使群聊设了免打扰，有人 @我 时依然弹出"] = "Still notify when someone @mentions you in a muted group",
        ["卡片上按 Shift+右键 或中键可快捷屏蔽；展开下方可单独恢复误屏蔽群聊"] = "Shift+Right or Middle-click toast to mute; expand below to unmute",
        ["管理列表"] = "Manage",
        ["清空"] = "Clear",
        ["取消屏蔽"] = "Unmute",
        ["企业微信 (WXWork)"] = "WeCom (WXWork)",
        ["监听未读角标与会话提醒"] = "Watch unread badges & alerts",
        ["钉钉 (DingTalk)"] = "DingTalk",
        ["监听未读消息变化"] = "Watch unread message changes",
        ["飞书 / Lark"] = "Feishu / Lark",
        ["监听窗口标题与列表未读"] = "Watch window title & unread list",
        ["TIM 办公版"] = "TIM",
        ["监听未读会话变化"] = "Watch unread conversations",
        ["Telegram Desktop"] = "Telegram Desktop",
        ["监听标题未读计数提醒"] = "Watch title unread count",
        ["Discord"] = "Discord",
        ["监听频道新消息与 @提及标识"] = "Watch new messages & @mentions",
        ["更多办公与社交软件监听（企业微信 / 钉钉 / 飞书 / TIM / Telegram / Discord）"] = "More IM & Workplace Apps (WeCom / DingTalk / Feishu / TIM / Telegram / Discord)",
        ["主显示器（默认）"] = "Primary Monitor (Default)",
        ["跟随当前鼠标所在显示器"] = "Follow Cursor Monitor",
        ["单条停留时长"] = "Display Duration",
        ["鼠标悬停卡片时自动暂停全部倒计时"] = "Hovering pauses all toast timers",
        ["同时显示条数"] = "Max Visible Cards",
        ["超出后自动淡出最早收到的通知"] = "Oldest toast fades out when exceeded",
        ["水平边缘距离"] = "Horizontal Margin",
        ["距屏幕左/右工作区边缘像素"] = "Pixels from left/right work-area edge",
        ["垂直边缘距离"] = "Vertical Margin",
        ["距屏幕顶/底工作区边缘像素"] = "Pixels from top/bottom work-area edge",
        ["在指定显示器角落实时提醒微信 / QQ / 办公 IM 新消息，点击卡片自动直达会话"] = "Real-time corner alerts for WeChat / QQ / IMs; click card to jump to chat",
        ["查看本次运行收到的最近通知记录，支持一键回跳会话"] = "View session notification history and jump to chats",
        ["按当前页面调节好的大小、样式和位置立即弹出一条预览卡片"] = "Preview a sample toast with current size, style & position",
        ["普通权限推荐标准注册表自启；若需开机无感接管管理员权限软件，可启用任务计划最高权限自启"] = "Use Registry for normal apps, or Task Scheduler to manage elevated apps without UAC",
        ["登录 Windows 后自动静默启动"] = "Start silently after Windows sign-in",
        ["在后台静默就绪（--silent），不弹出主界面干扰工作"] = "Launch silently in background (--silent) without opening main window",
        ["自启权限模式"] = "Startup Privilege Mode",
        ["标准注册表启动（默认 · 无需管理员授权）"] = "Standard Registry (Default · No Admin Needed)",
        ["通过 HKCU\\...\\Run 启动，以普通用户权限运行，轻量无打扰"] = "Uses HKCU Run key with standard user privileges",
        ["任务计划最高权限启动（推荐接管管理员软件使用）"] = "Elevated Task Scheduler (For Admin Apps)",
        ["通过 Windows 任务计划程序以最高权限静默自启，开机不弹 UAC，可自由贴边/隐身管理员权限窗口"] = "Starts elevated silently without UAC prompt on sign-in",
        ["桌面空白处双击设置"] = "Desktop Double-Click Settings",
        ["双击桌面空白壁纸时触发快捷操作，自动避让桌面图标"] = "Trigger quick action on empty desktop double-click (skips icons)",
        ["双击触发动作"] = "Double-Click Action",
        ["唤出 / 收起所有隐藏的贴边软件"] = "Toggle All Docked Windows",
        ["一键切换当前已贴边隐藏的全部窗口（推荐）"] = "Show or hide all docked windows at once (Recommended)",
        ["仅控制以下勾选的指定软件"] = "Control Selected Apps Only",
        ["批量贴边或唤出下方选中的目标软件规则"] = "Dock or summon only the rules checked below",
        ["快速贴边当前上一个活动窗口"] = "Dock Last Active Window",
        ["立即将桌面切换前刚使用的窗口贴靠至屏幕边缘"] = "Snap the previously active window to screen edge",
        ["指定控制范围"] = "Target Scope",
        ["目标软件"] = "Target Apps",
        ["不勾选时默认控制全部已绑定软件"] = "Defaults to all bound apps when none checked",
        ["当前尚未绑定任何软件规则，请先在主界面添加软件。"] = "No app rules yet. Add apps from the main workspace first.",
        ["一键恢复"] = "Restore All",
        ["立即恢复全部被深度隐藏的托盘图标，并清空当前勾选"] = "Unhide all system tray icons and clear selection",
        ["重新录入"] = "Redraw",
        ["手势图案"] = "Pattern",
        ["切换主题、强调色与材质"] = "Switch theme, accent & material",
        ["呼出或收起全部贴边窗口"] = "Toggle all docked windows",
        ["暂停或恢复自动贴边"] = "Pause or resume auto-docking",
        ["还原全部窗口与托盘图标"] = "Restore all windows & tray icons",
        ["打开主工作台"] = "Open main workspace",
        ["展开全部已收纳托盘图标"] = "Expand all hidden tray icons",
        ["管理隐藏的系统托盘图标"] = "Manage hidden system tray icons",
        ["调整书签形态与触发方式"] = "Adjust bookmark shape & triggers",
        ["自定义置顶窗口高亮边框"] = "Customize topmost highlight border",
        ["查看最近桌面消息通知记录"] = "View recent notification history",
        ["全屏时自动收起书签防误触"] = "Auto-hide bookmarks in fullscreen",
        ["自定义全局快捷键"] = "Customize global hotkeys",
        ["退出并还原全部窗口与托盘"] = "Quit and restore all windows & tray",
        ["临时放回系统托盘，可随时收回"] = "Temporarily show in taskbar; reclaim anytime",
        ["管理隐藏托盘列表与隐私锁"] = "Manage hidden tray list & privacy lock",
        ["打开 EdgeStudio 主界面"] = "Open EdgeStudio main window",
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
        ["重试"] = "Retry",

        // M2A-M5 全量弹窗/浮窗双语闭环补全
        ["多窗底座 · 点击 · 失焦自动藏回"] = "Multi-App Dock · Click · Auto-hide on blur",
        ["粗细 3px · 圆角 4px"] = "Thickness 3px · Radius 4px",
        ["在桌面角落推送微信/QQ/飞书/TG 等新消息并同步书签角标"] = "Corner alerts for WeChat / QQ / Feishu / TG & bookmark badges",
        ["隐私保护"] = "Privacy Mode",
        ["监听状态：总开关当前已关闭（打开主界面「桌面消息通知区」右侧开关后生效）"] = "Status: Notification Hub master switch is currently OFF",
        ["监听状态：尚未勾选任何监听软件来源"] = "Status: No IM sources enabled yet",
        ["暂无已收纳图标"] = "No hidden tray icons",
        ["前往管理"] = "Manage",
        ["点击右侧卡片可立即恢复该托盘图标"] = "Click any card on the right to restore its tray icon",
        ["尚未选择任何软件\n在左侧勾选即可加入隐身空间"] = "No apps selected yet\nCheck items on the left to hide them",
        ["当前深度隐藏处于关闭状态，图标仍在系统托盘显示\n点击「保存并应用」后将自动开启隐藏，或点击移出名单"] = "Deep-hide is currently off; icon stays in taskbar.\nClick Save & Apply to enable, or click to remove.",
        ["连续验证失败次数已达上限，若遗忘密码可点击下方「忘记密码或手势」安全重置。"] = "Maximum attempts reached. Use Safe Reset below if you forgot your password or pattern.",
        ["未读取到第三方托盘图标（Win11 折叠区图标可先展开一次右下角「^」后点击刷新）"] = "No third-party tray icons detected (on Win11, open the '^' overflow menu once and click Refresh)",
        ["自动区分固定尺寸登录框与可拉伸主窗口"] = "Automatically separates fixed login dialogs from resizable main windows",
        ["QQ 默认自动开启（支持 Ctrl+Alt+Z/A）；若热键全失效请检查管理员权限与快捷键冲突"] = "Enabled by default for QQ (Ctrl+Alt+Z/A); check admin rights & conflicts if hotkeys fail",
        ["确认删除"] = "Delete",
        ["软件进程本身不会被关闭，当前贴边或隐藏中的窗口与图标将立即还原显示。"] = "The application itself will not be closed; any docked windows or hidden icons will be restored immediately.",
        ["目标软件以管理员权限运行（UIPI 隔离），请以管理员身份启动 EdgeStudio 后再贴边或隐藏"] = "Target app runs as Administrator (UIPI isolated). Restart EdgeStudio as Administrator to dock or hide it.",
        ["普通权限下的 EdgeStudio 无法移动或隐藏管理员权限窗口。\n\n点击下方「以管理员身份重启」即可一键提权接管；若希望开机自动接管管理员软件且不弹 UAC，可在主界面点击「开机自动启动」开启任务计划高权限自启。"] = "Standard EdgeStudio cannot move or hide elevated windows.\n\nClick \"Restart as Administrator\" below to take over immediately. To manage elevated apps automatically at sign-in without UAC prompts, enable Elevated Task Scheduler mode under Auto-Start.",
        ["暂未保存任何场景预设。可点击上方「一键模板」快速初始化，或输入名称保存当前工作台组合。"] = "No saved presets yet. Click a Quick Template above or enter a name to snapshot your current workspace.",
        ["同时联动全局环境（消息灵动岛、隐私脱敏、桌面歌词、托盘隐藏、全屏免打扰）"] = "Sync global environment (Notifications, Privacy Mode, Desktop Lyrics, Tray Hide, Fullscreen DND)",
        ["高效办公"] = "Focus Work",
        ["投屏演示"] = "Screen Share",
        ["沉浸游戏"] = "Immersive Gaming",
        ["保存后立即全站生效，无需重启软件"] = "Applies immediately across the app without restarting",
        ["关闭后可选择下方预设或输入色值"] = "Turn off to pick a preset or enter a custom hex color",
        ["Windows 10/11 通用半透明磨砂材质"] = "Translucent frosted glass for Windows 10/11",
        ["Windows 11 专属云母材质 (Mica)"] = "Native Windows 11 Mica material",
        ["当前为 Windows 10，将自动降级为亚克力材质"] = "Windows 10 detected; falls back to Acrylic",
        ["完全不透明纯色背景"] = "Opaque solid background",
        ["按住窥视 · 短按锁定切换前 10 个软件"] = "Hold to peek · Tap to lock-switch top 10 apps",
        ["歌词文字主色 (#RRGGBB)"] = "Lyrics text color (#RRGGBB)",
        ["歌词外描边颜色 (#RRGGBB)"] = "Lyrics stroke color (#RRGGBB)",
        ["微信 (Weixin)"] = "WeChat (Weixin)",
        ["微信"] = "WeChat",
        ["Edge 浏览器"] = "Microsoft Edge",
        ["网易云音乐"] = "NetEase Music",
        ["备忘录与日程清单"] = "Notes & Schedule",
        ["笔记"] = "Notes",
        ["移至屏幕左侧"] = "Move to Left Edge",
        ["移至屏幕右侧"] = "Move to Right Edge",
        ["移至屏幕顶部"] = "Move to Top Edge",
        ["移至屏幕底部"] = "Move to Bottom Edge",

        // OnboardingDialog 完整双语
        ["切换选项即可实时预览并同步应用到整个软件"] = "Select an option to preview and apply across the app immediately",
        ["随 Windows 系统浅/深色自动切换"] = "Follow Windows light/dark theme automatically",
        ["雾凇浅灰护眼浅色模式"] = "Crisp frost-gray eye-friendly light mode",
        ["沉稳低眩光深色模式"] = "Calm low-glare dark mode",
        ["重要声明：本软件永久完全免费 · 严禁任何形式盗卖！"] = "Notice: EdgeStudio is 100% Free & Open Source · Never Pay for It!",
        ["本软件由作者 1inkup 独立开发并永久免费开源分享，未授权任何个人、网店或平台收费售卖、付费代装或捆绑引流。"] = "Independently developed by 1inkup and shared free forever. No third party is authorized to sell, charge for setup, or bundle this app.",
        ["【受骗维权提示】若你是通过闲鱼、淘宝、拼多多等渠道花钱购买获得本软件，说明你已遭遇无良商家盗卖！请直接截取当前窗口画面作为凭证，向交易平台申请全额退款并举报卖家！"] = "[Anti-Scam Alert] If you paid for this software on Xianyu, Taobao, Pinduoduo, or any marketplace, you were scammed! Screenshot this window to request a full refund and report the seller.",
        ["3 步快速上手"] = "Quick Start in 3 Steps",
        ["打开开关"] = "Enable Switch",
        ["在主界面右侧找到软件并开启开关，或鼠标指向窗口按 Ctrl+Alt+B。"] = "Find an app on the right and turn on its switch, or point at a window and press Ctrl+Alt+B.",
        ["拖到边缘"] = "Drag to Edge",
        ["把窗口拖向屏幕任意边缘松手，它会自动藏起来变成小书签。"] = "Drag any bound window to a screen edge and release to collapse it into a bookmark tab.",
        ["随点随用"] = "Click to Peek",
        ["点击书签（或按 Alt+S）呼出窗口，点其他地方自动收起。"] = "Click the bookmark (or press Alt+S) to reveal the window; click elsewhere to auto-hide.",
        ["核心功能速览"] = "Core Features",
        ["边缘书签"] = "Edge Bookmarks",
        ["Ctrl+左键 拖动换边，Shift+左键 调整顺序，滚轮切换窗口，中键或右键可临时钉住。"] = "Ctrl+Drag to move edge, Shift+Drag to reorder, wheel to switch apps, middle/right-click to pin.",
        ["托盘隐身收纳"] = "Tray Deep-Hide",
        ["勾选「隐藏系统托盘」后可将图标收到二级收纳盒；单击本软件托盘展开，双击打开主界面。"] = "Move selected tray icons into the Secondary Tray Hub. Left-click EdgeStudio tray icon to expand; double-click for main UI.",
        ["置顶与防丢失"] = "Topmost & Safety",
        ["点击图钉或按 Ctrl+Alt+T 置顶窗口并高亮描边；全屏自动隐藏，异常退出自动还原全部窗口。"] = "Click the pin or press Ctrl+Alt+T to pin with a highlight border. Auto-hides in fullscreen and restores all windows on exit.",
        ["常用快捷键"] = "Common Shortcuts",
        ["Alt+S 呼出/收起 · Ctrl+Alt+E 显隐主界面 · Ctrl+Alt+B 绑定窗口 · Ctrl+Alt+T 置顶窗口。"] = "Alt+S Toggle · Ctrl+Alt+E Main UI · Ctrl+Alt+B Bind Window · Ctrl+Alt+T Pin Topmost.",
        ["复制链接"] = "Copy Link",
        ["已复制"] = "Copied",
        ["B 站主页"] = "Bilibili",

        // UpdateDialog 完整双语
        ["检查更新"] = "Check for Updates",
        ["软件更新与版本检测"] = "Software Update & Version Check",
        ["正在连接 GitHub 获取最新版本信息..."] = "Connecting to GitHub to check for the latest release...",
        ["无需手动更新，所有功能均处于最新状态。"] = "No manual update needed. Everything is up to date.",
        ["查看发布页"] = "Release Page",
        ["下载线路"] = "Download Channel",
        ["下载完成后将自动校验 SHA-256 完整性，安全无篡改"] = "SHA-256 integrity will be verified automatically after download",
        ["GitHub 直连"] = "GitHub Direct",
        ["优先直连 GitHub 官方节点（自动适配系统代理）"] = "Connect directly to GitHub official CDN (respects system proxy)",
        ["国内加速镜像"] = "Mirror Accelerator",
        ["通过国内加速镜像下载，失败自动回退官方直连"] = "Download via accelerator mirror with automatic direct fallback",
        ["自定义镜像前缀"] = "Custom Mirror Prefix",
        ["可选：留空使用内置加速源，或填 https://your-gh-proxy.com/"] = "Optional: leave blank for built-in mirror, or enter https://your-gh-proxy.com/",
        ["已知晓本次备用通道未提供官方 SHA-256 摘要，确认继续下载并覆盖更新（也可点右上角前往 GitHub Releases 手动核对）"] = "I understand this fallback feed has no official SHA-256 checksum and confirm continuing the update",
        ["已完成下载、SHA-256 校验与解压校验；检测到当前运行于源码开发目录，已自动跳过原地覆盖以保护源码。"] = "Download, SHA-256, and archive checks passed. Development workspace detected; in-place overwrite skipped.",
        ["打开下载目录"] = "Open Folder",
        ["检查更新失败。"] = "Failed to check for updates.",
        ["切换国内加速并重试"] = "Switch to Mirror & Retry",
        ["浏览器手动下载"] = "Download in Browser",
        ["启动时自动静默检查更新"] = "Auto-Check for Updates on Startup",
        ["每 24 小时在后台检查一次，发现新版本时仅在顶部栏显示徽章，不弹窗打扰"] = "Checks silently every 24h in background and shows only a subtle header badge",
        ["仅保存在本次运行内存中（不落盘留痕），点击条目即可唤出窗口并尝试直达会话"] = "Stored in memory only for this session (never written to disk). Click Open Chat to jump directly to the conversation.",
        ["暂无最近通知记录（收到新桌面消息卡片后会自动暂存于此）"] = "No recent notifications yet (incoming message toasts will appear here during this session)",

        // HotkeyDialog & RuleEditDialog 无障碍名称双语
        ["最多只能选择 2 个修饰键，请先取消其中一个"] = "Select at most 2 modifier keys; deselect one first.",
        ["「全屏穿透唤出槽位 (1~0)」必须选择且仅选择 2 个不同的修饰键"] = "Fullscreen Slot Override (1~0) requires exactly 2 distinct modifier keys.",
        ["进程名"] = "Process name",
        ["清零记忆尺寸"] = "Reset saved size",
        ["启用多形态窗口记忆"] = "Enable multi-form size memory",
        ["兼容软件全局热键"] = "Keep-alive offscreen hide",
        ["最大宽度限制"] = "Max width limit",
        ["手动记忆宽"] = "Saved width",
        ["手动记忆高"] = "Saved height",
        ["手动呼出/收起窗口快捷键"] = "Slide out or hide windows shortcut",
        ["清除手动呼出快捷键"] = "Clear slide shortcut",
        ["绑定/解绑指向窗口快捷键"] = "Bind or unbind window under cursor shortcut",
        ["清除绑定窗口快捷键"] = "Clear bind shortcut",
        ["钉在最前端/取消置顶快捷键"] = "Pin or unpin topmost window shortcut",
        ["清除置顶窗口快捷键"] = "Clear pin shortcut",
        ["暂停/恢复贴边隐藏快捷键"] = "Pause or resume docking engine shortcut",
        ["清除暂停引擎快捷键"] = "Clear pause shortcut",
        ["快捷选取槽位修饰键"] = "Quick slot switch modifiers",
        ["清除槽位修饰键"] = "Clear slot modifiers",
        ["全屏穿透唤出槽位"] = "Fullscreen slot override",
        ["全屏槽位修饰键 Ctrl"] = "Fullscreen slot modifier Ctrl",
        ["全屏槽位修饰键 Alt"] = "Fullscreen slot modifier Alt",
        ["全屏槽位修饰键 Shift"] = "Fullscreen slot modifier Shift",
        ["全屏槽位修饰键 Win"] = "Fullscreen slot modifier Win",
        ["唤出/隐藏 EdgeStudio 快捷键"] = "Show or hide EdgeStudio UI shortcut",
        ["清除主界面快捷键"] = "Clear main UI shortcut",
        ["隐藏/恢复选中托盘图标快捷键"] = "Toggle selected tray deep-hide shortcut",
        ["清除托盘深隐快捷键"] = "Clear tray deep-hide shortcut",
        ["呼出/收起二级托盘区快捷键"] = "Toggle Secondary Tray Hub shortcut",
        ["清除二级托盘快捷键"] = "Clear secondary tray shortcut"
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

        var mIdlePct = Regex.Match(trimmed, @"^静默\s*(\d+)%$");
        if (mIdlePct.Success)
            return $"Idle {mIdlePct.Groups[1].Value}%";

        var mHoverPct = Regex.Match(trimmed, @"^悬停\s*(\d+)%$");
        if (mHoverPct.Success)
            return $"Hover {mHoverPct.Groups[1].Value}%";

        var mAcrylicFb = Regex.Match(trimmed, @"^Acrylic\s*降级\s*(\d+)%$");
        if (mAcrylicFb.Success)
            return $"Acrylic Fallback {mAcrylicFb.Groups[1].Value}%";

        var mCurrentVerSource = Regex.Match(trimmed, @"^当前版本\s+(.+?)\s*·\s*GitHub 官方开源发布源$");
        if (mCurrentVerSource.Success)
            return $"Current version {mCurrentVerSource.Groups[1].Value} · Official GitHub Releases";

        var mUpToDateVer = Regex.Match(trimmed, @"^当前已是最新版本\s*\((.+?)\)$");
        if (mUpToDateVer.Success)
            return $"You are on the latest version ({mUpToDateVer.Groups[1].Value})";

        var mAuthorVer = Regex.Match(trimmed, @"^软件作者：(.+?)\s*·\s*(.+)$");
        if (mAuthorVer.Success)
            return $"Author: {mAuthorVer.Groups[1].Value}  ·  {mAuthorVer.Groups[2].Value}";

        var mBiliUrl = Regex.Match(trimmed, @"^B 站主页：(.+)$");
        if (mBiliUrl.Success)
            return $"Bilibili: {mBiliUrl.Groups[1].Value}";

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

        string a11yName = AutomationProperties.GetName(node);
        if (!string.IsNullOrEmpty(a11yName) &&
            (a11yName.Any(c => c > 127) || node.GetValue(OriginalAutomationNameProperty) is string))
        {
            string nextA11y = TranslateDynamicControlString(node, OriginalAutomationNameProperty, a11yName);
            if (!string.Equals(a11yName, nextA11y, StringComparison.Ordinal))
                AutomationProperties.SetName(node, nextA11y);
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
