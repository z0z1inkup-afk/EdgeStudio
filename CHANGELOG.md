# EdgeStudio 更新日志 (Changelog)

本文档记录 **EdgeStudio** 各公开版本的重大功能更新、交互优化与问题修复。

---

## [v3.10.1] - 2026-12-29

### 🔔 双引擎零注入消息监听 2.0（修复微信 4.2 监听 + 接入 Windows Toast 通知库）
- **微信 `4.1.12+ / 4.2.x` 后台视觉离线 OCR 通道**（`src/WeChatVisualNotificationFallback.cs`、`src/MessageNotificationWatcher.cs`、`src/PreferenceDialogs.cs`、`src/LocalizationService.cs`）：针对微信 4.2 `MMUIRenderSubWindow` 默认隐藏 UIA 树且不发系统 Toast 的问题，新增零注入视觉兜底监听；仅对无边框子窗 `MMUIRenderSubWindow` 抓帧，常态以左侧栏红点连通簇（区分普通带数字红标与免打扰小红点）+ 右侧文本区粗灰阶 FNV-1a 哈希门控（`<2ms`、0 次 OCR），仅在红点新出现或文字变化时执行 2× 放大 + 暗色自动反色 + 离线 `Windows.Media.Ocr`（支持 `[有人@我]` 免打扰放行）。
- **Windows 系统通知数据库（`wpndatabase.db`）只读增量源**（`src/WindowsToastNotificationSource.cs`、`src/MessageNotificationWatcher.cs`）：直接复用系统自带 `winsqlite3.dll` 只读监听 `%LocalAppData%\Microsoft\Windows\Notifications\wpndatabase.db`（零第三方库、零提权、文件变化门控、首轮仅建水位基线），覆盖全 8 类 IM 平台并与 UIA / 视觉通道共享 4 秒跨通道防重（`EmitNotificationDeduplicated`）。

### 🐛 透明驻留 DWM 幽灵空框与 SMTC 切歌同步修复
- **彻底消除微信透明驻留态 Win11 DWM 幽灵空框与投影残影**（`src/NativeMethods.cs`、`src/EdgeHideController.cs`、`src/WindowRestoreHelper.cs`、`src/WeChatVisualNotificationFallback.cs`）：进入透明驻留隐藏（`ApplyTransparentUiaHide`）时同步静音 DWM 非客户区渲染（`DWMWA_NCRENDERING_POLICY = DWMNCRP_DISABLED`）与 Win11 边框色（`DWMWA_BORDER_COLOR = DWMWA_COLOR_NONE`），展开还原与看门狗崩溃兜底恢复时完整复原；严禁对处于 `Alpha=0` 的顶层窗口调用 `PrintWindow`。
- **修复迷你播放器与桌面歌词切歌后仍显示上一首歌**（`src/MediaControlService.cs`、`src/App.xaml.cs`）：移除 `RuntimeHelpers.GetHashCode(session)` 引发的 CsWinRT 会话键身份漂移，改用稳定 `TrackedSession` 闭包绑定与 WinRT COM 身份等价匹配；新增单调递增 `RefreshSeq` 杜绝异步并发乱序反写；禁止缓存 `null` 封面；补齐切歌延迟补拉（`220ms`/`650ms`）、悬停弹出主动刷新、播放态 3 秒轻量保鲜以及网易云 `OrpheusBrowserHost` 窗口标题交叉纠偏。

---

## [v3.10.0] - 2026-12-29

### ✨ 全新「深空液态玻璃」图标体系与开始菜单磁贴适配
- **10 帧零锯齿超椭圆桌面图标**（`src/Assets/generate_app_icons.py`、`src/app.ico`）：基于数学连续曲率超椭圆（`p = 4.6`）+ 4×~8× 超采样抗锯齿重塑品牌图标（深曜石渐变底座、冰青→天蓝→靛紫磁吸轨道、叠层磨砂液态玻璃浮窗与右上置顶星点），彻底消除旧图标边框锯齿；完整内嵌 10 个尺寸帧（`16/20/24/32/40/48/64` 为 32-bit BGRA DIB，`96/128/256` 为无损 PNG）。
- **按 DPI 精准加载任务栏图标 & 系统托盘视觉统一**（`src/MainWindow.xaml.cs`、`src/NativeMethods.cs`、`src/NativeTrayIcon.cs`）：`ApplyWindowTaskbarIcon` 通过 `GetSystemMetricsForDpi` 按当前窗口 DPI 动态加载对应图标帧（切换前释放旧句柄）；系统托盘 `CreateMinimalistHighContrastIcon` 同步升级为深空液态玻璃超椭圆贴边图标（保留 4×4 超采样、Straight BGRA 与右下角状态徽标）。
- **Win10 / Win11 开始菜单磁贴适配与自动刷新**（`src/Assets/Tile150x150.png`、`src/Assets/Tile70x70.png`、`src/EdgeStudio.VisualElementsManifest.root.xml`、`src/EdgeStudio.VisualElementsManifest.app.xml`、`src/build.ps1`、`src/package.ps1`、`src/UpdateService.cs`）：新增透明底高清磁贴 PNG 与双层 `EdgeStudio.VisualElementsManifest.xml`，构建/打包清理 `.xml` 时自动排除并校验存在性；在线更新自动同步根目录清单并轻触开始菜单快捷方式时间戳以触发缓存刷新。

### 🧭 原生 WinUI 3 书签右键菜单与实时快调小卡片
- **高清原生书签右键菜单**（`src/BookmarkContextMenuFlyout.cs`、`src/EdgeBookmarkManager.cs`）：使用 DirectWrite + HarmonyOS Sans SC 原生 WinUI 3 浮窗替代旧 GDI+ 离屏菜单，分组排版清晰直观，内置「隐藏/显示任务栏图标」「隐藏/显示托盘图标」双向切换。
- **书签顶帽实时快调小卡片**（`src/BookmarkQuickFlyout.cs`、`src/AppConfig.cs`）：紧贴书签组侧边弹出轻量置顶调节卡片，支持在「书签设置 → 触发与交互」自定义显示模块（`BookmarkQuickPanelSettings`），实时调节触发方式、透明度、形态、置顶与暂停自动贴边，拖动停手 300ms 自动防抖落盘。

### 🎨 边缘书签形态升级与全站 UI/托盘/主题/双语重构
- **书签双形态与配色质感升级**（`src/BookmarkRenderers.cs`、`src/AppIconColorExtractor.cs`、`src/PersonalizationDialogs.cs`）：升级「多窗底座 / 独立书签（常驻标签 · 贴边细条）」双形态与配色质感配置，优化应用图标主色提取与高 DPI 抗锯齿渲染。
- **主工作台、托盘面板与弹窗系统全面重构**（`src/MainWindow.xaml(.cs)`、`src/TrayFlyoutWindow.xaml(.cs)`、`src/SecondaryTrayFlyout.xaml(.cs)`、`src/TrayPrivacyDialogs.cs`、`src/ThemeManager.cs`、`src/Win11TrayEnumerator.cs`、`src/SystemTrayManager.cs`、`src/LocalizationService.cs`）：重构主界面、托盘右键快捷面板、二级托盘收纳仓及隐私锁弹窗布局与交互细节，优化 Win11 托盘枚举稳定性，补全无障碍自动化名称与全界面简体中文 / English 双语词条。

---

## [v3.9.1] - 2026-12-28

### ⚡ 切窗流畅性全链路性能优化
- **运行态快照异步合并落盘**（`src/RuntimeStateStore.cs`）：将 `UpdateWindows` / `UpdateTrayIcons` 改为内存更新 + 版本号递增 + 单个线程池 Worker 后台合并写入磁盘（消除切窗热路径上 UI 线程 `MOVEFILE_WRITE_THROUGH` 同步刷盘阻塞，复用静态 `DataContractJsonSerializer` 与 `s_currentPid`；退出 `Clear` 仍保持同步删盘）。
- **高刷无阻塞滑窗动画与预定位**（`src/EdgeHideController.cs`）：过渡帧步进周期从 `14ms` 提频至 **`8ms`**，过渡帧启用 `SWP_ASYNCWINDOWPOS | SWP_NOZORDER` 防止慢速 Chromium/Qt 客户端拖帧，并在同坐标时跳过冗余 `SetWindowPos`；透明隐藏与 `SW_HIDE` 窗口展开前先移至目标位置再恢复不透明度/可见性，消除旧位闪现与重复置顶调用。
- **动画期屏蔽全桌面枚举 & 事件合并**（`src/EdgeHideController.cs`、`src/App.xaml.cs`）：活动滑窗动画期间跳过常规 `MaintainAuxiliaryPopups`（`EnumWindows`）、`ScanMatchingWindows` 与 `DiscoverSilentPendingProcesses`；`CompleteHideWithSwHide` 改为异步 `RequestImmediateAuxiliaryPopupMaintenance()`；`HoverClassic` 同边切窗合并为单次 `StateChanged`；`RefreshTrayStatusAndBadge` 增加 `1500ms` 常驻进程扫描缓存节流（`HiddenStateChanged` 传 `force: true` 即时刷新）。

### 🎯 书签悬停条同步与快速切换低延迟优化
- **移出即时消隐与主定时器唤醒**（`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`）：`WM_MOUSELEAVE` 立即隐藏 MiniDock 气泡条并通过 `PointerActivityRequested` 把主定时器拉至 `14ms`；书签悬停或待自动隐藏倒计时期间不退避至 `220ms`；`SlidingToHidden` 期间书签高亮条同步熄灭。
- **解除误锁与加速切槽**（`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`）：修复 `SuspendHoverTrigger` 误调 `MarkSuppressHoverUntilLeave` 锁死回划槽位（仅保留左键点击已展开槽位收起时显式屏蔽）；`HideCooldownMs` 由 `200ms` 收紧至 **`80ms`**；MiniDock 悬停淡入/淡出收紧至 `75ms / 85ms`，槽位高亮切换收紧至 `60ms`；`hoverDelayMs == 0` 切槽不再空转一帧；`HoverClassic` 触发新槽位时立即收起同边兄弟窗口，并支持中断滑回（`>= 50ms`）反向唤出。

### 🐛 交互与渲染缺陷修复
- **修复 `HoverClassic` 置顶死锁**（`src/EdgeHideController.cs`）：放开 `HoverClassic` 下 `ActiveLocked` / `ManualPinHold` 窗口的失焦自动藏回（保留同进程弹窗/看图窗豁免），并在 `OnTick` 中对非焦点非图钉置顶的 `ActiveLocked` 窗口自动解锁，根治窗口卡死在最前端且划走不消失。
- **修复拖拽脱离边缘失效与残留强制置顶**（`src/EdgeHideController.cs`）：将四边共用阈值的 `IsFarFromAllEdges` 升级为单边阈值 `DetectSnapEdgeForSession` 与单边远离判据 `IsFarFromEdge`，补充稳态脱钩兜底，并统一经 `UnsnapSessionToUnmanaged` 撤销 `HWND_TOPMOST`、移出书签组并清除 `LastEdge` 记忆。
- **自绘无边框窗口偏移 `WindowRgn` 自愈**（`src/NativeMethods.cs`、`src/EdgeHideController.cs`）：新增 `HealOffsetWindowRgnIfNeeded`，在窗口落地、可见巡检与还原时检测宽高匹配但起点偏离 `(0, 0)` 的自定义窗口裁剪区域（如网易云音乐 `OrpheusBrowserHost` 贴边滑出后左偏 `33px` 导致右侧透明裁切），通过 `OffsetRgn` + `SetWindowRgn` 无损平移回 `(0, 0)`，完整保留原圆角。

---

## [v3.9.0] - 2026-12-27

### 🔗 五大跨模块功能深度联动（Cross-Feature Synergies）
- **联动一：消息灵动岛 ↔ 边缘书签未读数字角标 & 速回暂驻**（`src/EdgeHideController.cs`、`src/EdgeBookmarkManager.cs`、`src/BookmarkRenderers.cs`、`src/App.xaml.cs`）：全 8 类 IM 新消息实时在对应贴边软件的 MiniDock 槽位 / 极简光丝书签上点亮珊瑚红未读数字角标（`1`..`99+`），悬停气泡即时预览最新消息摘要（隐私脱敏模式下自动脱敏）；点击通知卡片唤出窗口后进入 `ActiveLocked` 快速回复暂驻态并自动清零角标，切回原工作窗口即自动滑回边缘；书签右键菜单新增「清除未读提醒角标」与「打开最近通知记录...」。
- **联动二：全屏免打扰 ↔ 退场智能汇总灵动岛**（`src/NotificationToastOverlay.cs`、`src/PreferenceDialogs.cs`、`src/App.xaml.cs`）：全屏游戏/观影抑制弹窗期间静默统计错过的消息总数与发送方摘要，退出全屏瞬间自动推送一张聚合汇总卡片，点击即可一键打开「最近消息通知记录」抽屉回看并直达会话。
- **联动三：媒体播放 & 双语桌面歌词 ↔ 边缘书签律动 & 迷你播放器快捷控词**（`src/MediaControlService.cs`、`src/MediaMiniPlayerOverlay.cs`、`src/DesktopLyricOverlay.cs`、`src/BookmarkRenderers.cs`）：正在播放音频的贴边软件书签自动渲染翡翠绿三柱迷你均衡器指示标；即使桌面歌词处于锁定鼠标穿透态，在悬停迷你播放器的「词 / LRC」徽章上点击右键或中键即可直接呼出完整桌面歌词快捷菜单（双语开关、`±0.5s` 轴偏移、切词源、绑定本地 `.lrc`、一键解锁/锁定）。
- **联动四：二级托盘收纳仓 ↔ 边缘自动贴边一键互转**（`src/TrayIconActionService.cs`、`src/App.xaml.cs`）：在二级托盘面板或右键微舱的任意应用图标上中键 / `Shift+右键`，可直接一键将其「加入边缘贴边隐藏」或「移出边缘贴边隐藏」，打通托盘深度收纳与边缘抽屉。
- **联动五：全栈场景预设 2.0（规则级精度 + 全局环境同步 + 一键模板）**（`src/AppConfig.cs`、`src/MainWindow.xaml.cs`）：预设升级为 `EnabledRuleIds` 规则级快照（彻底解决同进程多窗口规则互相覆盖），支持可选联动「消息灵动岛开关、投屏隐私脱敏、桌面歌词、托盘深度隐藏、全屏免打扰」，内置「高效办公」「投屏演示 (隐私脱敏)」「沉浸游戏」三大一键模板，并支持状态变更脏标记 `*`、行内覆盖更新与重命名。

### 🐛 全方位深度自查 Bug 修复与架构加固
- **贴边引擎、书签与置顶体验修复**（`src/EdgeHideController.cs`、`src/EdgeBookmarkManager.cs`、`src/HotkeyManager.cs`、`src/PinnedBorderOverlayManager.cs`、`src/WindowPickerOverlay.cs`）：
  - 修复异构多屏 DPI 下屏外保活隐藏固定推向 `vRight + 400` 触发跨屏 `WM_DPICHANGED` 导致窗口尺寸跳变的问题，改为优先投放到当前显示器非相邻外边界并支持四向新屏接入自愈；
  - 修复双屏独立拖动 MiniDock 底座互相覆盖偏移百分比的问题（升级为按显示器工作区作用域独立记忆）；
  - 修复 `IsBookmarkWindow` 误将 `_contextMenuHwnd == IntPtr.Zero` 识别为书签窗、点击外部窗口不自动收起自定义 GDI+ 书签右键菜单、鼠标侧键（XButton）移出书签后松开导致窗口卡在 `Peeking` 态的问题；
  - 修复按住槽位修饰键连续切换数字键时上一槽位未释放、槽位热键与全局热键跨组冲突漏检的问题；
  - 修复十字准星取窗器快速连点泄漏覆盖窗、顶部提示横幅遮挡屏幕上方目标窗口、选中瞬间鼠标释放穿透点击主界面以及管理员窗口缺少提权高亮预警的问题；
  - 修复多置顶窗口重叠时高亮描边覆盖层 Z-Order 穿透上层窗口，以及句柄快速复用时的 PID 归属校验问题。
- **Win11 托盘深度隐藏与跨设备便携隐私安全加固**（`src/Win11TrayEnumerator.cs`、`src/SystemTrayManager.cs`、`src/AppConfig.cs`、`src/TrayPrivacyDialogs.cs`）：
  - 修复 Win11 `NIF_GUID` 托盘图标因优先绑定主界面句柄导致用户关闭主窗退入后台后图标脱管、无法还原的顽疾；
  - 将 `SystemTrayManager.Reconcile()` 与托盘枚举彻底卸载出 WinUI 3 STA UI 线程，消除切换规则时的跨进程 `IUIAutomation` 卡顿；修复 `explorer.exe` 重启后临时放出标记残留导致不再自动重隐的问题；
  - 托盘隐私保护升级为 `v2:` 密码派生 `PBKDF2-SHA256 + AES-GCM` 认证加密（支持 U 盘真便携跨电脑漫游解锁，封堵手动篡改 `config.json` `"ProtectMode": "None"` 绕过密码锁的漏洞，且跨机无法解密旧版 DPAPI 时保留原始密文防覆写丢失）；
  - 修复忘记密码重置后仍继续弹出空二级托盘、取消托盘管理弹窗时气泡点选与「全部还原」修改提前落盘的问题。
- **消息灵动岛、双语歌词与音频控制修复**（`src/NotificationToastOverlay.cs`、`src/MessageNotificationWatcher.cs`、`src/LyricProviderService.cs`、`src/DesktopLyricOverlay.cs`、`src/MediaControlService.cs`、`src/PerAppVolumeService.cs`）：
  - 修复悬停消息卡片时点击或点 `×` 关闭卡片后动画计时器停摆、导致剩余通知卡片永久冻死在屏幕上的严重 Bug；补齐全 8 类 IM 品牌渐变图标色与显示器分辨率/DPI 热切换重排；
  - 收紧窗口标题角标正则（首尾锚定 1~3 位数字，防止飞书/Discord 文档标题中的 `(2026)` 年份误触发 2026 条未读通知），消除纯数字聊天消息（如 `"1"` / `"666"`）误报未读，优化多会话未读累加与点击通知定位左侧会话列表的精准度；
  - 修复本地双语 `.lrc` 因非稳定排序导致原文与译文上下颠倒、UTF-16 BOM 歌词乱码、切词源并发竞态清空 `_inFlightQueryKey`、4K 高分屏大字号双语歌词高度裁切及长句滚动左侧描边被削平的问题；
  - 修复同浏览器多标签页 SMTC 会话互相覆盖，以及多音频流进程滚轮调音优先选取活跃发声流（`AudioSessionStateActive`）作为基准。
- **自启动、在线更新、多实例隔离与全界面实时双语完善**（`src/App.xaml.cs`、`src/MainWindow.xaml.cs`、`src/RuleEditDialog.xaml.cs`、`src/LocalizationService.cs`、`src/UpdateService.cs`、`src/UpdateDialog.cs`、`src/RuntimeStateStore.cs`）：
  - 加固任务计划高权限自启动（带空格路径引号包裹、移动软件目录后自动校验 `<Command>` 路径、切换回注册表自启若取消 UAC 则中止防双自启）；
  - 修复盘符根目录（如 `E:\`）在线更新脚本参数引号转义错位及非管理员借 UAC 更新后提权残留问题；修复更新弹窗「跳过此版本」按钮宽度为 `0px` 的主题刷新时序问题；
  - 修复 `--config` 多实例共用同一 `runtime_state.json` 互相误删崩溃快照、关闭离线规则开关后条目直接从列表消失、浏览添加 `.exe` 缺少完整路径导致无法清理失效规则、三处规则编辑入口权限与密码锁校验不一致，以及切换英文界面时动态状态文本与打开窗口残留中文的问题。

### 🎨 界面视觉对齐、交互统一与全幅对称 HSV 取色器重设计
- **托盘右键 4 格快捷操作卡片等宽对齐**（`src/TrayFlyoutWindow.xaml`）：统一四枚快捷操作按钮的水平拉伸与列宽分配，消除视觉偏窄不齐。
- **主工作台对称双栏与输入框去白线**（`src/MainWindow.xaml`、`src/App.xaml`、`src/ThemeManager.cs`）：左右双栏采用外悬式滚动条对齐边距，筛选栏高度统一，顶部副标题精简为「打开右侧开关自动贴边」，并全局消除 WinUI 3 `TextBox` 亮白底部边框线。
- **单按钮弹窗真正水平居中**（`src/ThemeManager.cs`）：修复 `ApplyDialogCommandSpaceProportions` 仅按真实占位列计算并清空 `ColumnSpacing`，使单按钮（如「知道了」）居中呈现。
- **边缘书签设置对齐与通俗命名**（`src/PersonalizationDialogs.cs`）：优化右侧滚动条留白、统一形态卡片外沿对齐，并将书签形态名称简化为「**多窗底座** / **彩色细条**」。
- **桌面双击说明区视觉对齐与通俗重写**（`src/PreferenceDialogs.cs`）：对齐说明卡片边距与文字排版，使用更易理解的日常中文描述。
- **桌面消息通知区控件统一与阅读呼吸感**（`src/PreferenceDialogs.cs`、`src/UIEffects/SettingsUiKit.cs`）：右侧控件统一为 `268px × 34px` 等宽等高，拉宽卡片项间距与行高，并增强 `SegmentedControlHost` 分段开关选中态对比度。
- **置顶窗口高亮描边全幅对称 HSV 取色器**（`src/PreferenceDialogs.cs`）：移除原生正方形 `ColorPicker` 及悬浮颜色名提示字，重设计为全幅 2D 饱和度/明度色谱面板 + 全幅 7 段彩虹色相条 + RGB/HEX 底栏，右侧模拟预览下方居中排布 3×2 快捷预设色板，100% DPI 零滚动条呈现。
- **全新实机截图仓库主页**（`README.md`、`README_EN.md`、`docs/images/`）：全面重构中英文 GitHub 仓库主页，替换并扩展为 `v3.9.0` 隔离演示环境采集的真实高清软件内截图。

---

## [v3.8.0] - 2026-12-26

### ✨ 全方位用户体验与核心能力升级（10 项深度反馈落地）
- **真便携漫游与配置备份中心**（`src/AppConfig.cs`、`src/MainWindow.xaml.cs`）：支持一键开启根目录 `portable.flag` 真便携模式并移除跨设备静默清空规则的限制；新增脱敏 JSON 配置导入/导出面板。
- **管理员一键提权重启 & 任务计划最高权限自启**（`src/App.xaml.cs`、`src/Program.cs`、`src/PreferenceDialogs.cs`）：UIPI 提权提示弹窗新增「以管理员身份重启」平滑锁交接；开机自启支持切换「Windows 任务计划程序最高权限静默自启」，彻底解决提权软件开机被 UAC 拦截的问题。
- **桌面消息通知区全面进化**（`src/MessageNotificationWatcher.cs`、`src/NotificationToastOverlay.cs`、`src/NotificationHistoryDialog.cs`、`src/PreferenceDialogs.cs`）：
  - 支持**多显示器弹窗定位**（主显示器 / 跟随鼠标当前屏幕 / 指定副屏）；
  - 已屏蔽会话升级为可视化清单，支持**逐条取消屏蔽**；
  - 新增**最近通知历史抽屉**（内存暂存最近 50 条）与**点击通知自动定位聊天会话**；
  - 扩展可选监听 **企业微信、钉钉、飞书/Lark、TIM、Telegram、Discord**，并在设置页提供实时监听健康诊断条。
- **工作台高效检索、场景预设与十字准星取窗器**（`src/WindowPickerOverlay.cs`、`src/MainWindow.xaml(.cs)`、`src/RuleEditDialog.xaml(.cs)`）：新增可视化十字准星取窗器（自动提取进程名、窗口类名与标题，轻松配置同进程多窗口）、实时搜索框、状态筛选胶囊、多场景预设（如办公/游戏模式）一键切换及失效离线规则清理。
- **双语平滑滚动桌面歌词 & 词源升级**（`src/LyricProviderService.cs`、`src/DesktopLyricOverlay.cs`、`src/PersonalizationDialogs.cs`）：支持双行双语翻译歌词、歌名/歌手/时长多维打分与候选词源循环切换、本地 `.lrc` 绑定与磁盘持久化缓存；修复网络抖动导致空结果永久缓存的问题；支持自定义字号、最大宽度、文字/描边色、时间轴偏移（`±10s`）、超长歌词平滑水平滚动与解锁态原生右键快捷菜单。
- **托盘隐私保护加固与防闪烁可控重试**（`src/AppConfig.cs`、`src/SystemTrayManager.cs`、`src/TrayPrivacyDialogs.cs`）：受保护托盘名单采用本机用户级 DPAPI 加密落盘；验证弹窗新增「忘记密码/手势」安全重置（清空锁并强制还原全部隐藏图标）；防闪烁跳过项支持一键重置并重试隐藏。
- **显式书签右键菜单 & 界面中英双语切换**（`src/LocalizationService.cs`、`src/EdgeBookmarkManager.cs`、`src/BookmarkRenderers.cs`）：书签右键菜单新增显式四向跨边移动与组内前移/后移（附快捷键提示）；个性化中心支持 **简体中文 / English** 免重启实时切换。
- **安装包大幅瘦身、自定义加速镜像与校验透明化**（`src/EdgeStudio.csproj`、`src/build.ps1`、`src/package.ps1`、`src/UpdateService.cs`、`src/UpdateDialog.cs`）：裁剪多余多国语言卫星目录及未使用的 Windows AI NPU 推理二进制（缩减近 40 MB 未压缩体积），支持 `-IncludeLiteFrameworkDependent` 输出轻量包；支持自定义 GitHub 镜像加速前缀，并对无官方 SHA-256 摘要的备用更新通道增加显式风险确认提示。

---

## [v3.7.1] - 2026-12-25

### ⚡ 后台资源占用深度优化
- **移除主界面背景彩色粒子动效**（`src/MainWindow.xaml`、`src/MainWindow.xaml.cs`）：删除 `ParticleBackground` 动效实例及根容器 `PointerMoved`/`PointerExited` 监听，省去最多 68 个常驻 Composition `Visual`/`ShapeVisual`/`ColorBrush`/动画对象及高频鼠标命中计算（保留 `PoissonParticleCanvas.cs` 供托盘隐私弹窗复用布局采样器）。
- **削减后台轮询与全系统进程枚举**（`src/MessageNotificationWatcher.cs`、`src/EdgeHideController.cs`、`src/SystemTrayManager.cs`）：
  - `MessageNotificationWatcher` 优先复用已缓存的有效目标窗口，未命中回退扫描增加 `8000ms` 冷却退避，避免双线程每 `1.2s` 全量调用 `Process.GetProcesses()` + `EnumWindows`；二级退避放宽至 `12000ms`；
  - `EdgeHideController` 的 `ScanMatchingWindows` 周期从 `650ms` 放宽至 `1500ms`，`allIdle` 从 `160ms` 放宽至 `220ms`，非动画且鼠标静止 ≥350ms 时自动退避至 `120ms`（交互或事件触发立即恢复 `14–32ms`）；
  - `SystemTrayManager` 巡检周期从 `2000ms` 放宽至 `6000ms`（约减少 67% 跨进程 `explorer.exe` 读取开销），`ReadWideString` 复用单一缓冲区减少堆分配。
- **保守 GC 与隐藏态温和内存回收**（`src/EdgeStudio.csproj`、`src/NativeMethods.cs`、`src/App.xaml.cs`、`src/MainWindow.xaml.cs`）：启用保守 Workstation GC（`ServerGarbageCollection=false`、`RetainVMGarbageCollection=false`、`GarbageCollectionAdaptationMode=0`、`GarbageCollectionConserveMemory=5`）；主窗完全隐藏 4s 后清理可重建缓存并触发后台非阻塞优化 GC + 温和 `SetProcessWorkingSetSize` 修剪（20s 节流）。
- **实测稳态对比（静默启动预热 20s 后，24 核环境）**：工作集内存由 `116.5 MB`（长期运行 `280.2 MB`）降至约 **`60.3 MB`**（刚修剪完 `39.0 MB`），私有内存降至 `175.7 MB`，实时后台 CPU 由 `0.41%` 降至 **`0.13%`**，句柄数由 `1841–1847` 降至 **`1259`**。

### 📝 项目介绍与文档焕新
- 重写新版中英文 [README.md](./README.md) 与 [README_EN.md](./README_EN.md)，采用面向用户的功能全景结构，同步补充桌面通知抗锯齿重绘/材质定制、托盘反闪烁保护、统一外置开关面板与轻量化低占用特性，移除过时表述并更新仓库结构说明。
- 同步更新便携包内置说明文本（`src/package.ps1`），去除旧的「快捷键设置...」省略号并补齐最新功能指引。

---

## [v3.7.0] - 2026-12-25

### ✨ UI/UX 全面升级与交互统一
- **主界面「全局偏好与控制」栏全面统一与分组分层**（`src/MainWindow.xaml`、`src/MainWindow.xaml.cs`、`src/App.xaml.cs`、`src/PreferenceDialogs.cs`、`src/TrayPrivacyDialogs.cs`）
  - 将「隐藏系统托盘」「桌面双击控制」「置顶窗口高亮」「桌面消息通知区」「书签设置」全部统一为 **左点击进二级弹窗 + 右侧统一 `ToggleSwitch`** 布局（默认开启托盘深度隐藏），移除二级弹窗内重复总开关，开关与详情配置互不干扰；
  - 「书签设置」右侧开关联动全局贴边引擎启停（与托盘菜单实时双向同步），将形态名合并至副标题摘要；
  - 为「全局偏好与控制」一级标题栏增加独立衬底与徽标，为 `01 · 交互方式`、`02 · 显示与外观`、`03 · 系统与自动化` 增加分组卡片底色与柔和边框；
  - 统一左下三按钮（立即呼出 / 收起贴边窗口、快捷键设置、退出程序）为克制中性胶囊风格并删除「快捷键设置...」省略号；
  - 左右两栏 `ScrollViewer` 右侧均留足 `20px` 安全边距，滚动条 hover 展开不挤压开关；右侧软件行操作图标组（删除 | 置顶钉住 · 隐藏任务栏）加入独立底色与边框并提升未运行图标可见度，全面优化新手中文 ToolTip 与引导文案。
- **二级弹窗按钮系统修复与三按钮比例重构**（`src/App.xaml`、`src/ThemeManager.cs`、`src/HotkeyDialog.xaml`、`src/RuleEditDialog.xaml`、`src/OnboardingDialog.cs`、`src/UIEffects/SettingsUiKit.cs`）
  - 彻底根治 `ContentDialog` 默认 `Primary` 焦点机制引发的「保存并应用」浅蓝直角闪烁回退问题（双主题及根字典覆写 `AccentButton*` 与 `ContentDialogButtonCornerRadius=8`，移除闪烁过渡并补充圆角键盘焦点环）；
  - 将「重置默认」等次按钮统一升级为带底色与边框的 `SecondarySoftButtonStyle`，并按主次动态调整 `CommandSpace` 列宽比例（3 按钮 `1.65*:1.05*:0.95*`，2 按钮 `1.5*:1.0*`）；统一拉宽弹窗滚动条右侧间距至 `18px`。
- **桌面消息通知卡片抗锯齿重绘与外观自定义**（`src/AppConfig.cs`、`src/NotificationToastOverlay.cs`、`src/PreferenceDialogs.cs`）
  - 升级为 **2x 超采样离屏渲染** + `TextRenderingHintAntiAlias (4)` + 默认对比度 `GdipSetTextContrast(g, 4)` + 精确 `2×2` Premultiplied BGRA Box Filter 降采样，彻底消除中英文、时间戳与未读角标的锯齿与黑边；
  - 修复 `NotificationToastOverlay` 中 `gdiplus.dll` 导出函数名（`GdipCreateLineGradient` → `GdipCreateLineBrush`），并加固多尺寸切换槽位重烘焙一致性校验；
  - 新增 `CardSize`（紧凑 `274×64` / 标准 `318×78` / 宽大 `368×90`）、`CardStyle`（亚克力毛玻璃 / 磨砂玻璃 / 极简纯色）、`OpacityPercent`（`55%~100%`）配置（兼容旧配置自动回退默认值），在弹窗中支持点击「发送测试通知」即时预览。
- **右键托盘菜单、二级托盘浮窗与托盘隐私弹窗打磨**（`src/TrayFlyoutWindow.xaml(.cs)`、`src/SecondaryTrayFlyout.xaml(.cs)`、`src/TrayPrivacyDialogs.cs`）
  - 强化右键托盘菜单顶栏、4 格快捷操作、已收纳托盘区与快捷偏好区的卡片分区层级，将「主题外观」改为带图标与边框的胶囊按钮，统一底部按钮配色并优化「后台运行状态监控」等通俗文案与滚动条间距。

### 🐛 问题修复与体验优化
- **Win10 `NIF_GUID` 托盘图标漏读修复与自动反闪烁保护**（`src/SystemTrayManager.cs`、`src/TrayPrivacyDialogs.cs`）
  - 完整读取 Win10 `TRAYDATA` 并提取 `+0x444` 处 16 字节 `GuidItem`（兼容溢出区 `Shell_NotifyIconGetRect >= 0` 校验）；新增自动反闪烁保护（15s 窗口内重显 ≥2 次自动抑制并记入诊断日志，UI 清晰标注「防闪烁已跳过」），解决 ThrottleStop 等高频刷新托盘软件隐藏后反复闪烁问题。
- **EdgeStudio 自身任务栏托盘图标 1:1 锐利重绘**（`src/NativeTrayIcon.cs`）
  - 按任务栏真实 DPI（100% 为 `16×16`）1:1 像素对齐 + `4×4` 超采样 + Straight BGRA + 显式 1bpp `hbmMask` 绘制，响应 `TaskbarCreated` / `WM_DPICHANGED` / `WM_DISPLAYCHANGE` 动态重建，彻底告别图标发糊。
- **悬停迷你音乐控件与 `HoverClassic` 冲突修复**（`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`、`src/App.xaml.cs`）
  - 修复鼠标悬停 MiniDock 网易云等音乐槽位时主窗闪出又收回、名称气泡与迷你音乐卡片重叠穿帮的问题，优化悬停响应延迟（`280ms` → `160ms`）。
- **右键菜单「一键还原」语义与状态同步修复**（`src/EdgeHideController.cs`、`src/App.xaml.cs`、`src/TrayFlyoutWindow.xaml`、`src/TrayPrivacyDialogs.cs`）
  - 「一键还原」现同时彻底还原全部贴边窗口、恢复任务栏图标、关闭托盘深度隐藏并禁用已启用规则（保留配置与窗口记忆），同步修复弹窗内状态标签误显问题。

---

## [v3.6.1] - 2026-12-14

### 🐛 问题修复与体验优化
- **置顶 / 贴边主窗交互弹窗事件驱动零延迟随动置顶**（`src/EdgeHideController.cs`）
  - 拆分 `IsPureMessageHostWindow`（仅拦截纯后台消息宿主窗，不再误过滤 Qt 交互弹窗/浮层）与 `IsKnownMessageHostWindow`（防分身书签抓取/重绑/清理专用，补全 `QWindowToolDropShadowSaveBits`、`QWindowPopupSaveBits`、`QWindowPopupDropShadowSaveBits` 识别）；
  - 在 `MaintainAuxiliaryPopups` 中新增 `rootSeenHwnds` 与 `belowOwnerRoot` 精确属主 Z 序判定，并在 `TogglePinWindow`、展开完成及 `BringWindowToFrontReliably` 后即时维护随动置顶；
  - 新增 `HasVisibleTopMostRootForProcess` 与 `RequestImmediateAuxiliaryPopupMaintenance`（合并防重入并重置 `_lastPopupScanTick = 0` 兜底 Qt 先 `ShowWindow` 后调尺寸场景），接入 `EVENT_OBJECT_SHOW`（同时覆盖独立置顶窗 `_pinnedWindows`）与 `OnForegroundChanged`，解决微信 4.0 等软件交互菜单、下拉浮层或弹窗被置顶主窗遮挡的问题。
- **二级托盘区右键菜单防越界自动钳位**（`src/TrayIconActionService.cs`）
  - 新增按目标进程隔离的 WinEvent 菜单位置钳位守卫（`StartMenuPositionClamp` / `StopMenuPositionClamp` / `TryClampPopupWindow` 等），覆盖 Win10 原地消息转发与 Win11 单图标放出右键链路，并在回退及 `Dispose` 时安全回收 Hook；
  - 精准匹配 `#32768`、`Xaml_WindowedPopupClass`、`Windows.UI.Core.CoreWindow` 及 `Popup`/`DropShadow`/`Menu` 弹窗，过滤主窗与异常尺寸窗口，当菜单越出工作区或被任务栏遮挡时自动保留 `8px` 安全边距移回屏幕可视区，并附带 `35ms`/`90ms` 异步排版复检、300ms 关闭收尾与 10s 超时释放。

---

## [v3.6.0] - 2026-12-13

### ✨ 全栈字体与视觉体系升级
- **内置 `HarmonyOS Sans SC` 双管线字体系统**（新增 `src/GdiFontProvider.cs`、`src/Assets/Fonts/HarmonyOS_Sans_SC_Regular.ttf`、`HarmonyOS_Sans_SC_Medium.ttf`、`LICENSE_HarmonyOS_Sans.txt`；修改 `src/App.xaml`、`src/EdgeStudio.csproj`、`src/App.xaml.cs`）
  - WinUI 3 与纯 Flat GDI+ 浮窗统一采用静态 Regular/Medium 字重（零伪粗体、后台异步预热、128 项字体缓存、`Microsoft YaHei UI` 安全回退，完整保留 `SymbolThemeFontFamily` 与 `FontIcon` 图标字形）。
- **三层按钮层级、零悬停抖动与 4px/8px 跨 DPI 布局收口**（新增 `src/UIEffects/InteractionMotionHelper.cs`；修改 `src/App.xaml`、`src/ThemeManager.cs`、`src/UIEffects/Md3SurfaceHelper.cs`、`src/UIEffects/SettingsUiKit.cs` 及全部弹窗与托盘浮窗）
  - 落地 13 套显式 `ControlTemplate` + `100ms BrushTransition` 防闪烁按钮样式，移除按钮外层位移消除边缘悬停抖动；
  - 引入中心点弹簧按压反馈并遵循系统 `UISettings.AnimationsEnabled`（Win10 19041+ 安全守卫）；优化 `TrayFlyoutWindow`（Win11 `DWMWCP_ROUND`、344px 零滚动、增量微舱刷新）与全弹窗自适应高度滚动。

### 🐛 核心稳定性加固（7 项 P0 + 多项 P1/P2 修复）
- **修复 7 项 P0 窗口状态与并发隐患**（`src/EdgeHideController.cs`、`src/WindowRestoreHelper.cs`、`src/RuntimeStateStore.cs`、`src/Launcher/Launcher.cs`、`src/NativeMethods.cs`、`src/MessageNotificationWatcher.cs`）
  - 修复透明隐藏态点击穿透绕过、多屏移出屏外误覆盖 `LastMonitorHandle`、QQ 屏外活跃隐藏态拖拽误唤醒、`PinnedCompare` 屏外看门狗脏矩形、`OnTick` 跨线程/COM 重入 `Collection was modified`、`Win+D`/最小化状态撕裂及 `MessageNotificationWatcher.Dispose` 竞态 `ObjectDisposedException`。
- **加固托盘枚举、置前与还原链路**（`src/SystemTrayManager.cs`、`src/Win11TrayEnumerator.cs`、`src/NativeTrayIcon.cs`、`src/TrayIconActionService.cs`）
  - 修复 Win11 定时器委托泄漏与旧图标补隐、将 2s UIA 探测移出 UI 线程、优化窗口置前 `HWND_TOP` 与异步重绘及 `EdgeBump`/`PinBorder` 空闲退避，严格保持看门狗三文件 C# 5.0 零警告兼容。

### ⚡ 渲染性能与工程脚手架优化
- **GDI+ 浮窗渲染与空闲零开销重构**（`src/EdgeBookmarkManager.cs`、`src/BookmarkRenderers.cs`、`src/MediaMiniPlayerOverlay.cs`、`src/NotificationToastOverlay.cs`、`src/DesktopLyricOverlay.cs`、`src/PinnedBorderOverlayManager.cs`、`src/UIEffects/PoissonParticleCanvas.cs`）
  - 全部 5 类 GDI+ 浮窗接入 `GdiFontProvider`、可复用离屏 DIB 缓冲与 `ArrayPool<int>`（消除 4K 下 LOH 大对象分配）、临界阻尼弹簧显示坐标，并彻底消除通知/音量 HUD/书签/粒子画布的空闲 60Hz 空转定时器。
- **后台服务与工程脚本升级**（`src/LyricProviderService.cs`、`src/AppConfig.cs`、`src/AppIconColorExtractor.cs`、`src/build.ps1`、`src/package.ps1`、`src/sync-version.ps1`）
  - 修复歌词拉取短间隔取消/重试风暴，引入 `AppConfig` 原子 `.tmp` 替换写盘与 `--config` 隔离保护，为应用图标取色器增加 LRU 与 20s 负缓存；升级 `build.ps1`（支持 `-OutputRoot` / `-SkipStopRunning`）、`package.ps1`（自动校验内嵌字体与授权协议并剥离 `.xml`）及 `sync-version.ps1`。

---

## [v3.5.2] - 2026-12-13

### ✨ 核心特性与体验升级
- **极简光丝磁针常驻罗列 & 书签悬停/展开正交解耦**（`src/AppConfig.cs`、`src/BookmarkRenderers.cs`、`src/AppIconColorExtractor.cs`、`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`、`src/MainWindow.xaml.cs`、`src/TrayFlyoutWindow.xaml.cs`、`src/PersonalizationDialogs.cs`、`src/RuleEditDialog.xaml(.cs)`）
  - **新增 `LuminousDisplayMode` 常驻标签罗列**：默认启用 `ExpandedList` 贴边圆角索引标签（支持 WCAG 自动对比度配色、`6px` 堆叠间距、溢出防越界压缩及悬停微探），同时保留 `EdgeSliver` 贴边微露模式；
  - **书签悬停位置与窗口展开对齐正交解耦**：新增 `BookmarkAnchorMode`（默认 `FreeFollow` 自由跟随，`Alignment` 默认 `Center`），支持 `ComputeSafeVisibleRect` 正交对齐展开及 `Ctrl+左键` 跨边拖放自动回退 `FreeFollow`；
  - **单软件配置弹窗隔离与预览升级**：为 `BookmarkStyleEditorControl` 引入 `isGlobalMode` 隔离，单软件「书签外观」隐藏全局专属选项并微调顶部卡片间距，彻底解决底部裁切与语义串扰问题，同步升级 `260px` 实时预览舞台。

### 🐛 问题修复与稳定性加固
- **屏蔽微信 / QQ 消息宿主窗与防分身书签**（`src/EdgeHideController.cs`）
  - 新增 `IsKnownMessageHostWindow`（拦截 `WxTrayIconMessageWindow`、`TrayIconMessageWindow`、`MessageWindow` 及无主窗特征 `Qt51514QWindowToolSaveBits`）、`ShouldSkipDuplicateRuleSession` 与 `PurgeMessageHostSessions`，全入口统一拦截，杜绝微信 4.0 等产生双书签分身。
- **防透明点击穿透假死与跨进程防挂死**（`src/NativeMethods.cs`、`src/WindowRestoreHelper.cs`、`src/EdgeHideController.cs`、`src/AppConfig.cs`、`src/PreferenceDialogs.cs`）
  - 重构 C# 5.0 共享 `RestoreTransparentPassThrough` 还原链路（先剥离 `WS_EX_TRANSPARENT` → 恢复 `Alpha=255` → 移除多余 `WS_EX_LAYERED` → `RedrawWindow` 唤醒重绘），修复 `OnTick` 冷却后透明隐藏态被误清标志的缺口并新增 `HealTransparentResidueIfNeeded` 自愈守卫；
  - 在窗口置前/操作链路接入 `IsHungAppWindow` 与 `SWP_ASYNCWINDOWPOS` 防止跨进程挂死，并新增 `UseTransparentUiaHideForWeChat` 开关及通知区 UI 联动项。
- **修复 QQ 等软件隐藏后全局热键（如 `Ctrl+Alt+A/Z`）失效**（`src/AppConfig.cs`、`src/RuleEditDialog.xaml(.cs)`、`src/EdgeHideController.cs`）
  - 新增 `KeepAliveHideForHotkeys` 与高级区「兼容软件全局热键（隐藏时不休眠）」开关（`QQ.exe` 默认启用），采用屏外活跃沉底隐藏（保留 `WS_VISIBLE`）并挂载 `EVENT_OBJECT_FOCUS` 钩子与 `TryWakeHiddenSessionFromExternalSignal` 主动补全唤醒，避免热键唤起被冷却锁吞回。

---

## [v3.5.1] - 2026-12-12

### ✨ 核心优化与架构重构
- **微信 / QQ 桌面消息通知区 (`NotificationHub`) v2 架构重构**（`src/AppConfig.cs`、`src/MessageNotificationWatcher.cs`、`src/NotificationToastOverlay.cs`、`src/EdgeHideController.cs`、`src/WindowRestoreHelper.cs`、`src/NativeMethods.cs`、`src/PreferenceDialogs.cs`、`src/App.xaml.cs`）
  - **双源完全隔离监听**：将微信与 QQ 拆分为完全独立的 `AppWatcherContext`、独立后台线程（`WeChat` / `QQ`）、独立原生 COM VTable `IUIAutomation` 实例与独立指数退避边界（`1200ms → 3000ms → 5000ms`），彻底根治开启 QQ 后阻塞微信通知的问题。
  - **三层漏斗免打扰精准过滤**：落地「总未读数门控（`1200ms` 缓存单节点）→ 前 8 条局部定向扫描 + 免打扰标识/QQ 灰点自动学习 + `[有人@我]`/`[@所有人]` 高优先级特例放行 → `MutedSenders` 本地黑名单兜底」，支持通知卡片 `Shift+右键` / 中键快捷屏蔽与设置页「清空已屏蔽」管理。
  - **微信 4.0 原地透明穿透 UIA 友好隐藏 + 看门狗兜底**：针对微信 4.0（Qt 5.15）在 `SW_HIDE` 下 UIA 子树归零及移出屏外触发边界回弹的问题，改用原地叠加 `WS_EX_LAYERED | WS_EX_TRANSPARENT` + `Alpha=0` + `HWND_BOTTOM` 沉底 + 任务栏隐藏，并在 `WindowRestoreHelper.cs` 同步补充异常退出透明穿透样式还原。
  - **60fps 丝滑动画与渲染引擎**：重构为预创建分层窗口对象池（7 槽位）+ 全局 DPI 预缩放图标缓存 + 单次离屏 `HBITMAP`/`MemoryDC` 烘焙 + 动画帧零 GDI+ 纯 `UpdateLayeredWindow` 硬件合成 + 统一 `Stopwatch` 三段缓动曲线（`220ms` Cubic Ease-Out 浮出 / 指数平滑 `Reflow` 补位 / `180ms` Quad Ease-In 消散）。

---

## [v3.5.0] - 2026-12-12

### ✨ 核心新特性
- **微信 / QQ 桌面消息通知区 (`NotificationHub`)**（新增 `src/MessageNotificationWatcher.cs`、`src/NotificationToastOverlay.cs`；修改 `src/AppConfig.cs`、`src/EdgeHideController.cs`、`src/PreferenceDialogs.cs`、`src/MainWindow.xaml(.cs)`、`src/App.xaml.cs`）
  - **零注入原生 COM VTable `IUIAutomation` 后台监听**：后台独立线程 `1300ms` 增量轮询非前台微信（4.0 `session_list`/`mmui::ChatSessionCell`）与 QQ（QQNT `recent-contact-list`/`recent-contact-item`），支持免打扰过滤、同名聚合与独立 `(AppKey, Sender)` 已播报快照去重防循环，绝不补发历史未读或重复刷屏；
  - **32bpp 预乘 ARGB 玻璃态堆叠浮窗**：全程 `WS_EX_NOACTIVATE` + `MA_NOACTIVATE` 零焦点抢占；物理像素全量绘制（`Microsoft YaHei` + `UnitPixel` + `AntiAliasGridFit` + `GdipSetTextContrast(0)` + `TextureBrush` 圆角抗锯齿），支持四角锚定与 X/Y 自定义边距避开桌面时钟、1~5 张平滑堆叠、悬停暂停倒计时、左键秒唤主窗/右键关闭、隐私模式、全屏免打扰、浅/深色主题同步及弹窗「发送测试通知」实时预览与自适应滚动设置面板。
- **书签悬停灵动岛迷你音乐控件 & 独立桌面歌词 (`MediaHoverWidget`)**（新增 `src/MediaControlService.cs`、`src/PerAppVolumeService.cs`、`src/LyricProviderService.cs`、`src/MediaMiniPlayerOverlay.cs`、`src/DesktopLyricOverlay.cs`；修改 `src/AppConfig.cs`、`src/AppIconColorExtractor.cs`、`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`、`src/PersonalizationDialogs.cs`、`src/App.xaml.cs`）
  - 原生 WinRT SMTC 媒体会话监听 + 32bpp 专辑封面动态主色光晕 + 140ms Ease-Out 灵动岛浮窗 + 原生 WASAPI COM VTable 单应用滚轮独立调音 HUD；
  - 网易云 + LRCLIB 双源实时歌词与纯 GDI+ 鼠标穿透桌面歌词条（支持解锁拖拽持久化），并豁免第三方播放器自带桌面歌词窗口。
- **全屏穿透唤出槽位全局快捷键**（`src/AppConfig.cs`、`src/HotkeyManager.cs`、`src/EdgeHideController.cs`、`src/HotkeyDialog.xaml(.cs)`、`src/App.xaml.cs`）
  - 新增双自定义修饰键 + `1~0` 全屏穿透通道（默认 `Ctrl+Alt`），支持 `220ms` 短按锁定 / 长按窥视，仅放行目标单窗及同进程副窗浮于无边框全屏游戏/视频上方，切回后无闪烁回归沉浸全屏。
- **多窗口临时钉住智能避让排布（Keep-Size Smart Placement）**（`src/EdgeHideController.cs`、`src/EdgeBookmarkManager.cs`）
  - 支持多窗并发处于 `PinnedCompare` 临时钉住对照态，并采用 4 级原尺寸选位算法自动避让已有窗口与标题栏，且不污染默认贴边位置记忆。
- **二级托盘区方案 B · 极简悬停风格 UI 重构**（`src/NativeMethods.cs`、`src/App.xaml`、`src/ThemeManager.cs`、`src/SecondaryTrayFlyout.xaml(.cs)`）
  - 收口 18 个 `SecondaryTray*` 动态画刷 Token，Win11 自动启用 `DWMWCP_ROUND` 圆角与内高光、Win10 严格切 `0px` 直边零黑角，搭配 `36×36` 悬停底座与微色阶底栏。

---

## [v3.4.8] - 2026-12-10

### ✨ 核心功能升级
- **新增多形态窗口尺寸独立记忆引擎**（`src/AppConfig.cs`、`src/NativeMethods.cs`、`src/EdgeHideController.cs`、`src/MainWindow.xaml.cs`、`src/RuleEditDialog.xaml(.cs)`）
  - **多形态数据模型与旧配置无感迁移**：引入 `WindowFormProfile` 多形态尺寸快照模型与 `EnableMultiFormMemory` 规则开关（默认开启，单规则上限 8 条形态），反序列化旧版 `config.json` 时自动将既有单一尺寸平滑迁入首个可拉伸形态；
  - **四层真实可拉伸探测引擎 `ProbeWindowResizability`**：综合校验 `WS_THICKFRAME`、`WM_GETMINMAXINFO` 跟踪尺寸上下限、可见态 5 点边框 `WM_NCHITTEST` 命中探测与隐藏态缓存 / `WS_MAXIMIZEBOX`，精准区分微信 4.0（`Qt51514QWindowIcon`）等同窗口类软件的「固定尺寸登录框」与「可自由拉伸主窗口」；
  - **全链路形态隔离保存与精准还原**：适配贴边入槽、失焦隐藏、唤出展开、热更新、冷启动首帧锚定、最小化恢复、同槽位换绑（`RebindSessionHwnd` 清理旧形态缓存）与同 `HWND` 形态切换；固定弹窗一律走 `SWP_NOSIZE` 防拉伸且不污染主窗尺寸，可拉伸主窗独立记忆并精准还原（同时严格移除改变尺寸时的 `SWP_NOSENDCHANGING`，保障目标窗自身 `WM_GETMINMAXINFO` 锁与异构 DPI 重排）；
  - **配置弹窗开关与状态回显**：在单软件配置弹窗（`RuleEditDialog`）「高级窗口过滤与手动尺寸」折叠区新增「启用多形态窗口记忆」开关与已记忆形态计数/尺寸实时回显，支持与「记忆贴边窗口大小」联动及一键清零。

---

## [v3.4.7] - 2026-12-09

### ✨ 体验优化与稳定性加固
- **修复「教程与关于」弹窗内容显示不全且无法滚动的问题**（`src/OnboardingDialog.cs`）
  - 重构为「固定顶部标题 + 自适应高度垂直 `ScrollViewer`」布局，按当前主窗口可视高度动态计算滚动视口上限并预留滚动条边距，确保在 `1256×760` 及更小窗口下均可顺畅滚动查看全部功能卡片与作者/开源主页入口。
- **托盘隐藏保活（`TaskbarCreated`）与 `NIF_GUID` 真实 `UID` 透传**（`src/NativeTrayIcon.cs`、`src/SystemTrayManager.cs`、`src/Win11TrayEnumerator.cs`）
  - `NativeTrayIcon` 监听 `RegisterWindowMessageW("TaskbarCreated")` 广播：重建本软件自身图标并触发 `SystemTrayManager` 后台两段防抖延迟补隐（`1200ms` / `3000ms`），具备严格三重状态守卫（不误伤「临时全放 / 单图标临时放出」状态），解决重启 **MyDockFinder** 或 **`explorer.exe`** 后已隐藏托盘图标弹回显示的问题；
  - 在保留 `GuidItem` / `syntheticUid` 内部去重键不变的前提下，新增 `uint? RealUId` 辅助字段透传注册表 `NotifyIconSettings` 真实 `UID` 至 `Shell_NotifyIconW(NIM_MODIFY, NIF_STATE | NIF_GUID)` 及看门狗快照，提升第三方托盘 Hook 兼容性。
- **底层性能收口、异构 DPI 兼容与退出链路加固**（`src/EdgeHideController.cs`、`src/WindowRestoreHelper.cs`、`src/SystemTrayManager.cs`、`src/Program.cs`、`src/App.xaml.cs`、`src/HotkeyManager.cs`、`src/NativeMethods.cs`）
  - `EVENT_OBJECT_LOCATIONCHANGE`（`0x800B`）改为仅在 `3s` 启动锚定窗口期按需挂载、到期/拖窗/暂停/退出时立即卸载，消除桌面日常滚动与动画引发的无效跨进程回调；
  - 拆分 `SwpShowMoveFlags` / `SwpHideMoveFlags`，确保 `SWP_NOSENDCHANGING` 仅用于藏回阶段，展开回工作区正常触发 `WM_WINDOWPOSCHANGING` / Per-Monitor DPI 缩放重排；加固 `WindowRestoreHelper` 异常还原顺序（恢复 DWM 过渡 → 断屏工作区与尺寸钳位 → `SW_SHOW` → 幂等 `ITaskbarList::AddTab`）；
  - `tray_diag.log` 增加 `512 KB` 单份备份轮转（`.bak`）与同 `(ProcessName, ErrorCode)` `60s` 内存限频；
  - 修复 `--quit` 跨进程信号因 `--config`/`--state` 路径大小写/格式差异哈希不匹配及退出收口未卸载 Hook/等待句柄的问题（`--silent` + `--quit` 约 1 秒内干净退出）；
  - 同步更新中英文 `README`，去除功能章节标题旧版本号并补充近期特性亮点。

---

## [v3.4.6] - 2026-12-08

### 🐛 问题修复
- **修复 Windows 11 下同时运行 MyDockFinder 时刷新托盘列表产生大量重复 `MSIAfterburner` 幽灵图标的问题**（`src/SystemTrayManager.cs`、`src/Win11TrayEnumerator.cs`）
  - 彻底清除托盘探测阶段对 `Shell_NotifyIconW(NIM_MODIFY, ...)` 的回退调用：`SystemTrayManager.ProbeIconExists` 改为 100% 纯只读 `Shell_NotifyIconGetRect` 判定（仅校验 `HRESULT == 0 (S_OK)`，不校验矩形宽高，避免折叠溢出区或隐藏原生任务栏时误判），确保 `NIM_MODIFY` 仅用于已确认存在图标的实际隐藏与恢复；
  - 统一 `Win11TrayEnumerator.ProbeProcessIcons` 全链路走纯只读探测，并将子窗口定向回退上限（`CollectChildWindowsForGroup`）从 `256` 收紧至 `64`，降低跨进程同步查询耗时；
  - 完整保留 `MSIAfterburner` 动态句柄 `uID` / MFC 探测与隐藏恢复能力、`v3.4.2` `NIF_GUID` 防重复枚举与已隐藏快照合并机制，以及 Windows 10 `ToolbarWindow32` 链路。

---

## [v3.4.5] - 2026-12-08

### ✨ 体验优化与核心修复
- **消除贴边失焦自动隐藏时窗口闪烁 2 下的问题**（`src/NativeMethods.cs`、`src/WindowRestoreHelper.cs`、`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`）
  - 合并位移与 Z-Order 为单次原子 `SetWindowPos`，统一附带 `SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING | SWP_DEFERERASE`，阻止微信等 Qt/Chromium 框架窗口在移出瞬间触发 `WM_WINDOWPOSCHANGING` 坐标纠偏回弹；
  - 严格执行「先 `SW_HIDE` 隐藏，再同步任务栏图标与副窗状态」，移除藏回后多余的 `SetWindowPos` 调用与冗余 `WS_EX_TOOLWINDOW` 切换；
  - 纳入贴边托管及隐藏时禁用 `DWMWA_TRANSITIONS_FORCEDISABLED`，解绑、退出及异常看门狗（`WindowRestoreHelper.RestoreDwmTransitions`）还原时自动恢复为 `0`；
  - 新增 `SlidingToHidden`/`Hidden` 防重入锁、`200ms` 隐藏冷却期（屏蔽同 PID 幽灵焦点与伴生子窗抢焦，仅用户显式点击/热键可打破）以及隐藏动画/冷却期悬停热区冻结。
- **开机自启与冷启动软件加载全程锁定在贴边书签位**（`src/EdgeHideController.cs`）
  - 新增 `EVENT_OBJECT_SHOW`（`0x8002`）首帧零延迟拦截：点击书签冷启动（`5000ms` 窗口）首帧立即锚定在贴边展开位加载，开机自启/后台静默启动则首帧直接无感送入隐藏态；
  - 新增 `3000ms` 启动期贴边锚定守护（`LaunchAnchoringUntil` + `EVENT_OBJECT_LOCATIONCHANGE` `0x800B`），阻止软件加载期间自行跳回屏幕中央，且在检测到鼠标左键拖拽时立即放行不抢控制权；
  - 新增 Splash 启动页 / 无 `WS_THICKFRAME` 小窗 `SWP_NOSIZE` 防拉伸保护，待可调尺寸主窗出现或 `Rebind` 后再应用记忆尺寸，完整保留多进程防分身与同 PID 副窗随动守护。

---

## [v3.4.4] - 2026-12-07

### 🐛 问题修复
- **修复 Windows 11 (22H2+) 下微星小飞机（`MSIAfterburner.exe`）等传统 MFC / 动态句柄 `uID` / 管理员提权软件在「隐藏系统托盘」中无法扫描与隐藏的问题**（`src/NativeMethods.cs`、`src/SystemTrayManager.cs`、`src/Win11TrayEnumerator.cs`）
  - 升级 `ProbeIconExists` 优先使用纯只读、零副作用的 `Shell_NotifyIconGetRect`（拆分 `ProbeIconExistsReadOnly`），未命中时再由 `Shell_NotifyIconW` 兜底；为隐藏/恢复失败补充 `SetLastError` 与 High IL 提权拒绝诊断日志（`%LocalAppData%\EdgeStudio\tray_diag.log`）；
  - 针对 `MSIAfterburner.exe`、`RTSS.exe` 等将动态窗口句柄作为托盘 `uID`（`nid.uID == (uint)hwnd`）的经典 MFC 软件，在 `ProbeProcessIcons` 中新增 `(uint)hwnd` 探测，并将 `CommonProbeUIds` 扩展至 `0..32` 与经典 MFC 资源 ID（含 `IDR_MAINFRAME = 128` 及 `128..135, 1024..5000`）；
  - 新增第一轮未命中注册表项的 `EnumChildWindows` 子窗口定向回退、第二轮 UIA 反查合并注册表非 GUID `UID` 与去空格/符号规范化名称匹配（解决 `"MSI Afterburner"` 与 `"MSIAfterburner"` 空格差异），以及第三轮纯只读 `Shell_NotifyIconGetRect` 轻量化兜底扫描，同时完整保留 `v3.4.2` Google 云端硬盘等 `NIF_GUID` 软件防重复枚举逻辑与 Win10 枚举链路；
  - 加固 `GetProcessFullPath`（显式 `QueryFullProcessImageNameW` 与 `1024` 字符缓冲）、`ResolveProcessName` 进程句柄释放及空 `ExePath` 注册表回填。

---

## [v3.4.3] - 2026-12-07

### 🐛 问题修复
- **修复应用内在线自更新报「`app` 处的项正在使用中」导致自动回滚的问题**（`src/UpdateService.cs`）
  - 启动 `powershell.exe` 执行 `apply_update.ps1` 时显式指定 `WorkingDirectory = UpdatesRootDir`（`%LocalAppData%\EdgeStudio\updates`），不再继承 `...\EdgeStudio\app` 工作目录，根除更新脚本自身锁定 `app` 文件夹的问题；
  - 在 `apply_update.ps1` 顶部主动执行 `Set-Location -LiteralPath $env:TEMP` 双重保险释放句柄，并为 `Move-Item` 备份旧 `app` 目录增加最多 15 次（`300ms` 间隔）短暂占用重试机制；
  - **升级提示**：`v3.4.2` 及更早版本因运行旧版自更新器仍会触发目录占用回滚，本次请手动下载 `v3.4.3` 免安装压缩包解压覆盖升级（不影响 `%LocalAppData%\EdgeStudio\config.json` 个人配置）；升级至 `v3.4.3` 后，后续所有新版本均可正常使用应用内一键自更新。

---

## [v3.4.2] - 2026-12-07

### 🐛 问题修复
- **修复 Windows 11 系统托盘收纳重复图标与计数异常**（`src/Win11TrayEnumerator.cs`、`src/SystemTrayManager.cs`）
  - 针对使用 `NIF_GUID` 注册托盘图标的软件（如 Google 云端硬盘 `GoogleDriveFS.exe`），重构 `ProbeProcessIcons` 为以 `GuidItem` 外层循环探测并引入跨窗口/跨进程 `matchedGuids` 集合，单个 `GuidItem` 命中首个有效窗口即停止，彻底解决同一图标被进程内多个窗口重复匹配显示多个图标与错误计数的问题；
  - 在 `SystemTrayManager` 的隐藏写入、快照读取与二级托盘区输出层增加 `GuidItem` + `(OwnerHwnd, UId)` 双重去重与单图标临时放出/收回回退匹配。
- **修复「软件个性化与外观中心」材质切换无变化与底部圆角被截断的问题**（`src/ThemeManager.cs`、`src/PersonalizationDialogs.cs`、`src/UIEffects/SettingsUiKit.cs`、`src/App.xaml(.cs)`、`src/MainWindow.xaml.cs`、`src/TrayFlyoutWindow.xaml.cs`、`src/SecondaryTrayFlyout.xaml(.cs)`）
  - 将「材质与通透度」统一重命名为 **「材质与透明度」**；
  - 新增 `WorkspaceCardBrush` 并透传实时预览 `PersonalizationSettings`，重建亚克力（`DesktopAcrylicBackdrop`）、云母（Win11 `MicaKind.BaseAlt`）与极简纯色三档分层透明度曲线，使切换材质在主工作台、托盘浮窗与右侧预览台上均立竿见影；
  - 将外观中心弹窗 `maxHeight` 调整至 `660`、收紧内部间距并对右侧预览台做拉伸对齐，彻底修复左下「材质与透明度」卡片与右侧预览台底部圆角及底边框被裁切的问题。

### ✨ 体验优化
- **「启用托盘深度隐藏」设为默认开启**（`src/AppConfig.cs`、`src/TrayPrivacyDialogs.cs`、`src/MainWindow.xaml.cs`）
  - 全新安装默认开启「启用托盘深度隐藏」（旧配置仅在名单为空时一次性平滑升级为开启，空名单时保持 0 轮询零开销）；修正「一键恢复」空态禁用逻辑与主工作台左栏「未配置」状态显示。
- **全面重写「教程与关于」并新增实时外观主题切换**（`src/OnboardingDialog.cs`、`src/ThemeManager.cs`）
  - 弹窗顶部新增 **跟随设备 / 浅色 / 深色** 实时切换器，点选后即时同步刷新当前弹窗、底部按钮、主工作台与托盘浮窗并自动保存；
  - 按 `v3.4.x` 实际功能重写「3 步快速上手」与「核心功能速览」2×2 卡片，清除过时说明与 Win10 缺失字形 `\uED1A`，保留醒目永久免费防盗卖红框声明与 5 秒倒计时。

---

## [v3.4.1] - 2026-12-06

### 🐛 问题修复
- **修复运行中软件在主工作台被误显示为「未运行」的问题**（`src/NativeMethods.cs`、`src/EdgeHideController.cs`、`src/MainWindow.xaml.cs`、`src/MainWindow.xaml`）
  - 扩展 `EnumDesktopApplicationWindows(includeMinimized: true)`，结合 `GetWindowPlacement` 的 `rcNormalPosition` 准确识别处于最小化态的桌面窗口；
  - 新增 `EdgeHideController.TryGetManagedRuleStatus()` 与后台 `GetRunningProcessNamesSnapshot()` 校验，将正处于 **贴边隐藏中**（挂在 MiniDock 上）、**已最小化** 或 **后台 / 系统托盘运行中** 的已配置软件全部准确保留在主列表中；
  - 新增 `WorkspaceRunState` 五态细分与精准状态文案（「贴边隐藏中 / 已最小化 / 后台运行中 / 未运行」），并新增 `CanPin` 属性独立控制置顶按钮可用性，仅在真正拥有有效窗口句柄时允许置顶操作。

---

## [v3.4.0] - 2026-12-06

### ✨ 二级托盘区（隐身托盘收纳盒）完整上线
- **高频零延迟触发状态机与隐私锁联动**（`src/NativeTrayIcon.cs`、`src/App.xaml.cs`）
  - 左键单击 EdgeStudio 托盘图标零延迟弹出「二级托盘区」（再次单击收起，0 隐藏项时智能降级直接打开主界面）；左键双击秒关二级托盘区并置前主界面；右键互斥打开控制中心。
  - 开启密码或 3×3 九宫格手势保护时，唤出二级托盘区或右键微舱「展开全部」前强制走无痕验证，未通过绝不泄露任何隐藏图标。
- **无边框毛玻璃网格浮窗与智能定位**（`src/SecondaryTrayFlyout.xaml(.cs)`）
  - 通过 `Shell_NotifyIconGetRect` 智能锚定于系统托盘图标上方 `8px` 并按 `rcWork` 钳位，支持顶栏「临时全放 / 一键收回」、4 列（`>12` 项自动切 5 列）高清图标网格、失焦 / `Esc` 自动收起且隐藏后后台 `0% CPU`。
- **统一点击交互与 Win10 / Win11 跨系统原版右键菜单代理**（`src/TrayIconActionService.cs`、`src/SystemTrayManager.cs`、`src/Win11TrayEnumerator.cs`）
  - **左键**：优先唤出受管贴边窗口或按 PID 唤醒主窗（含 `SW_HIDE` 隐藏主窗），零闪烁直达。
  - **右键三分支智能分流**：Win10 解析 `TRAYDATA` 的 `uCallbackMessage` / `uVersion` 原地零延迟转发；Win11 22H2+ 单图标瞬时放出 → 原生 VTable `IUIAutomation` 定位坐标 → `SendInput` 无感代点 → `SetWinEventHook` 监听菜单关闭 `300ms` 后自动收回（零 DLL 注入）；溢出区或 UIPI 提权场景自动降级为单图标临时放出并在离开任务栏 5 秒后自动收回。
  - **中键 / `Shift+右键`**：弹出快捷管理菜单（打开主窗口 / 临时放回系统托盘 / 移出隐藏列表 / 结束进程）。
- **可选全局热键与常驻就绪状态灯**（`src/HotkeyManager.cs`、`src/HotkeyDialog.xaml(.cs)`、`src/TrayPrivacyDialogs.cs`、`src/AppConfig.cs`）
  - 新增「呼出 / 收起二级托盘区」可选全局热键（默认留空）；新增「常驻就绪监控」，全员在线时 EdgeStudio 托盘图标右下角叠加翠绿圆点，存在未运行软件时切琥珀黄圆点并在二级托盘区灰显支持左键一键补启。

### 🎨 托盘右键面板（方案 C）零滚动重设计
- **全面重构 `TrayFlyoutWindow.xaml(.cs)`**：收口至 `344px` 宽、100% 零滚动；包含顶部 `24×24` 品牌状态栏 +「主题外观」胶囊、4 格快捷动作胶囊栏（呼出/收起、暂停/恢复引擎、一键还原、主工作台）、6 格「已收纳系统托盘微舱」（支持空态与隐私锁加密遮罩）、极简 3 行单控件设置卡（书签外观、置顶高亮、全屏自动隐藏严格右对齐）与底部双动作栏。
- 彻底移除旧版星标列、中间滚动条与双控件混排；全栈采用 Win10 原生矢量 `Path`（零 `FontIcon`、零 `SemiBold`），并针对 Windows 10 去除外框圆角消除四角露底。

### 🛡️ 边缘书签置顶与全屏检测加固
- **严守 `HWND_TOPMOST` 与 Z-Order 保活**（`src/EdgeBookmarkManager.cs`、`src/EdgeHideController.cs`）：收口全部书签/MiniDock 定位与跨边拖拽 `SetWindowPos` 调用，禁止置顶态误传 `IntPtr.Zero`；在 `EVENT_SYSTEM_FOREGROUND` 前台切换及原地最大化时自动对非全屏置顶书签执行 Z-Order 保活，并补充 `WS_EX_TOPMOST` 缺失自检。
- **修复「全屏自动隐藏」误判最大化窗口**：结合 `IsZoomed` 与 `WS_CAPTION / WS_THICKFRAME / WS_SYSMENU / WS_MAXIMIZEBOX / WS_MINIMIZEBOX` 及 `DWMWA_EXTENDED_FRAME_BOUNDS` 严格排除 Chrome 等普通最大化浏览器窗口（即使开启任务栏自动隐藏也不再误藏顶部 MiniDock）。

### 📚 双语 GitHub 主页与视觉配图
- 全面升级 [README.md](./README.md) 至 `v3.4.0` 最新特性，新增完整英文版 [README_EN.md](./README_EN.md) 与可视化功能配图。

---

## [v3.3.0] - 2026-12-03

### ✨ 边缘书签视觉重塑与零摩擦交互升级
- **纯 GDI+ 五形态渲染引擎与休眠 0% CPU 动画**（`src/BookmarkRenderers.cs`、`src/EdgeBookmarkManager.cs`）
  - 新增双形态精简引擎：`MiniDock`（紧凑堆叠胶囊簇，设为默认推荐，支持仅图标 / 图标+名 / 仅名称三种内容布局）与 `LuminousThread`（极简光丝磁针，3px 光丝 + 14px 透明热区，悬停展开）；旧版 `LiquidEar` / `IndexTab` / `ClassicCapsule` 配置自动平滑迁移至 `MiniDock`。
  - 修复书签设置调节不生效全链路问题：补全 GDI+ 渲染缓存键、`UpdateLayeredWindow` 整窗 `SourceConstantAlpha` 统一控制静默透明度（`25%~100%`）、`MiniDock` 停靠对齐（左/顶端 · 居中 · 右/底端）与自动清除旧拖拽偏移、以及 `MiniDock` 下传统悬停与允许遮挡提层支持。
  - 统一双层描边（外层 `#000000 18%` + 内层 `#FFFFFF 28%`）与浅/深磨砂基底（`#F9FAFC 88%` / `#181C20 86%`）；引入三段按需启停插值动画（离开 >1.2s 回缩后停表 / 80ms 探头 / 160ms Ease-Out 展开）与新消息无声呼吸微光点（呼吸 3 周期后定格常亮）。
  - **书签/MiniDock 右键菜单视觉统一**：以 32bpp ARGB 原生分层自绘圆角菜单（`BookmarkContextMenuRenderer`）替换 Win32 系统菜单，统一浅/深色卡片配色、12px 圆角、三层冷灰柔光投影、应用图标与状态胶囊、无缺字矢量图标、强调色勾选与 `WS_EX_NOACTIVATE` 不抢焦点交互。
- **受管进程常驻书签槽位与防失踪修复**（`src/EdgeHideController.cs`、`src/EdgeBookmarkManager.cs`、`src/BookmarkRenderers.cs`、`src/SystemTrayManager.cs`、`src/NativeMethods.cs`、`src/App.xaml.cs`）
  - 新增 `BookmarkSlotState` 四态常驻模型（`Hidden` / `Visible` / `Minimized` / `TrayResident`），点击窗口自身最小化（`_`）、最大化（`□`）或关闭（`×` 缩入托盘）均不再移出托管队列；`MiniDock` 固定槽位不跳动，并针对最小化（65% 透明 + 底角短横线）与后台驻留（55% 透明 + 底角灰蓝圆点）提供轻量视觉状态提示与气泡/Tooltip 说明。
  - 修复多进程/重建窗口软件（如 Gemini）在 `MiniDock` 中出现「正常图标 + 后台驻留图标」重复分身问题：匹配新窗口时优先对同 `RuleId` / 同 `ExePath` / 同 `ProcessName` 且处于 `TrayResident` 或失效句柄的会话执行 `Rebind` 复用原槽位，并在巡检收尾阶段清理同规则下残留的 `TrayResident` 幽灵会话（保留多真实窗口多槽位能力）。
  - 修复托管软件内打开同进程第二独立窗口（如微信图片查看器、独立设置/预览窗）被已置顶主窗遮挡与误收问题：`MaintainAuxiliaryPopups` 同步将同 PID 独立第二窗口随动提升至主窗之上并在主窗收起/取消置顶/关闭时安全还原 `HWND_NOTOPMOST`，`ClickAutoHide` 失焦检测放行同 PID/已提升窗口，且主窗前台展开期间新开的第二窗口不立即强拉贴边。
- **零摩擦四态状态机与跨边自由拖拽换边**（`src/EdgeHideController.cs`、`src/EdgeBookmarkManager.cs`）
  - 默认 `ClickAutoHide` 点击直出锁定 + `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 失焦自动藏回（附属弹出浮层/右键菜单/表情面板防误收）；支持中键与原生右键菜单（临时钉住对照 / 切换置顶 / 取消贴边 / 打开独立规则设置）、底座滚轮切窗、悬停按住鼠标侧键窥视与高速甩边模式（`EdgeBump`）。
  - **唤出防遮挡与可靠置前**：展开坐标实时按目标显示器 `rcWork` 安全钳位（自动避让当前侧置顶书签/MiniDock 并留白 `6px`，绝不掉进任务栏），封装 `BringWindowToFrontReliably`（`AttachThreadInput` 突破后台前台锁）。
  - **四向跨边/跨副屏自由拖拽与磁吸换边**：`Ctrl + 左键` 自由拖动单书签或 MiniDock（`85%` 半透 + `1.5px` 蓝框 + 十字光标，距边界 `<= 64px` 竖/横排实时旋转预览，按 `Esc` 取消），松手永不悬空自动吸附最近边、静默迁移隐藏窗口坐标并自动合并同侧 MiniDock，百分比持久化至 `MiniDockEdgeOffsets` / `EdgeOffsetPercent`；`Shift + 左键` 支持 MiniDock 底座内图标换位。
- **自定义前置修饰键 `1~0` 槽位热键与主界面热键联动托盘隐身**（`src/HotkeyManager.cs`、`src/HotkeyDialog.xaml(.cs)`、`src/App.xaml.cs`）
  - 支持最多 10 个托管软件短按锁定切换 / 长按 `220ms` 窥视；在「快捷键设置」与「边缘书签设置」双入口同步支持自定义前置修饰键（默认 `Alt`，支持 `Ctrl+Alt` 等任意修饰键组合，数字 `1~0` 固定绑定）。
  - 按下「唤出 / 隐藏 EdgeStudio」（默认 `Ctrl+Alt+E`）隐藏主界面时同步隐藏 EdgeStudio 自身系统托盘图标，再次唤出或单实例唤醒时同步恢复。

### 🎨 设置界面升级与体验修复
- **边缘书签设置重排与预览联动**：移除对新版书签无效的「高级视觉微调」折叠区及废弃形态卡片，重排 Tab 1「书签外观」（2 列双形态大卡片 + 视觉风格卡片 + 透明度与位置卡片）与 Tab 2「触发与交互」（移除冲突的自动聚合与静默缩窄开关），并升级右侧 `260px` 预览舞台实现 `MiniDock` 与 `LuminousThread` 全部参数的实时联动。
- **左栏「全局偏好与控制」单控件对齐与整行直达重构**：移除“按钮 + 开关”双控件混排，4 个弹窗入口升级为整行可点悬停高亮行 + 右侧精简状态 + Win10 原生矢量 `›` 箭头，与 2 个纯开关项右边缘严格对齐于同一垂直基准线；被移除的 3 个外层总开关迁入「桌面双击控制」「置顶窗口高亮」「隐藏系统托盘」对应二级弹窗顶部并保持零滚动，且与托盘右键浮窗双向实时同步。
- **边缘书签常开收口与「全局边缘间距 / 露边」全链路清理**：边缘书签强制常开、原窗口隐藏收拢至 `0px`，全链路移除主界面 `01 · 边缘布局` 与书签总开关、托盘浮窗步进器、`ShowGlobalEdgeSpacingDialogAsync`、`RuleEditDialog` 独立边距/露边滑块与禁用策略、`PersonalizationDialogs` 露边开关及列表 `露边 Xpx` 文案，并保持旧版 `config.json` 静默向后兼容与自动规范化。
- 修复 `RuleEditDialog` 展开高级选项无法滚动、`PersonalizationDialogs` Expander 宽度塌缩，以及「边缘书签设置 -> 触发与交互」开启槽位热键时底部提示条被裁切问题。

### 🛡️ 稳定性与防丢失加固
- **异常退出窗口与托盘防丢失四层防护（P0 + P1 + P2）**
  - 新增实时运行态快照管理（`src/RuntimeStateStore.cs`）与零 WinUI 依赖纯 Win32/VTable 共享还原引擎（`src/WindowRestoreHelper.cs`），原子落盘受管窗口、独立隐藏任务栏、全屏隐藏系统任务栏与 Win10/Win11 托盘图标状态，内置 `SendMessageTimeoutW(300ms)` + `SWP_ASYNCWINDOWPOS` 防卡死及断屏坐标自动钳位主屏居中。
  - 升级根目录 `EdgeStudio.exe`（`src/Launcher/Launcher.cs`）为内核阻塞外部看门狗（`hostPid` 防双开误伤校验 + `--restore-all` 本地直通逃生），即使主程序被任务管理器强杀或闪退也能毫秒级自动拉回全部隐藏窗口与托盘图标。
  - 统一 `ExitApplicationCleanly` 收口正常退出、注销/关机与异常兜底（含 WinUI 3 `UnhandledException`），自更新脚本 `apply_update.ps1` 同步等待根目录看门狗释放文件句柄；新增 `StartupSelfHeal` 启动自愈、`--config`/`--state` 测试隔离、托盘右键「一键还原全部隐藏项」按钮与 UIPI 管理员权限窗口识别拦截提示。

### 🔧 工程与发版规范
- **单一版本号源（SSOT）自动联动**：以 `src/EdgeStudio.csproj` 中的 `<Version>` 作为全仓库唯一版本号修改源，新增 `src/sync-version.ps1` 自动同步 `src/app.manifest`、根目录 `EdgeStudio.exe` PE 版本属性、`README.md` 版本引用，并在构建/打包/交接前自动校验 `CHANGELOG.md` 与 `HANDOFF.md` 一致性。

---

## [v3.2.0] - 2026-12-02

### ✨ 新增功能
- **应用内检测更新与一键在线自更新**
  - 主界面顶部栏新增版本胶囊按钮（默认展示当前版本，检测到新版本时亮起提示圆点并切换为 `发现 vX.Y.Z`）；启动后自动清理旧更新缓存，支持每 24 小时后台静默检测并通过托盘温和提醒。
  - 新增「软件更新与版本检测」弹窗（`UpdateDialog`），支持实时查看精简排版后的 GitHub Release 更新日志、下载进度条/已下载体积/实时网速展示与随时取消。
  - **安全校验与线路加速**：支持 **GitHub 官方直连** 与 **国内加速镜像** 切换；下载完成后强制比对官方 Release 的 **SHA-256 完整性校验值** 并校验解压包核心文件，拒绝残包或篡改包。
  - **原子原地升级与异常自动回滚**：触发更新时先调用 `ExitCleanly()` 无损还原所有贴边窗口与隐藏托盘图标，由独立 PowerShell 更新脚本等待进程退出、原子备份旧版并跨卷部署新版后自动重启；若任意步骤失败则自动回滚旧版并通知用户。
- **边缘书签「允许被其他窗口遮挡」与悬停平滑过渡**
  - 在「边缘书签设置 -> 常规与交互」中新增 **「允许书签被其他窗口遮挡」** 开关，支持取消书签强制全局置顶（`WS_EX_TOPMOST`）；处于遮挡态时鼠标贴近屏幕边缘 `<= 2px` 仍可保底唤出窗口，并支持弹窗内实时预览。
  - 书签桌面预览舞台新增 `160ms` 真实悬停透明度平滑过渡动画（`OpacityTransition`）。
- **主工作台列表智能实时刷新与 Win11 幽灵窗口过滤**
  - 新增 `DWMWA_CLOAKED` 过滤，自动剔除 Windows 11 虚拟桌面/后台挂起 UWP 幽灵窗口；主界面可见时每 2 秒自动增量 Diff 刷新，隐藏或最小化后后台 0% CPU 占用。

### 🎨 视觉重塑与全量设置中心重构
- **雾凇浅灰护眼画布与 MD3 超椭圆质感**：浅色画布调优为 `#E5EAF0` 雾凇浅灰，搭配柔光瓷白卡片、分层冷灰双阴影与四色高对比泊松圆盘有机粒子背景；左栏顶部新增品牌徽标与无文字 3D 磨砂玻璃品牌插画（`Assets/brand_hero_3d.png`）。
- **信息架构精简与统一设计系统**：主工作台升级为 4 大分类 7 项规范设置与 `1256×760` 默认窗口尺寸；新建共享设置组件库 `SettingsUiKit.cs`，将全部 8 个设置弹窗统一为 `16/12/8px` 圆角、`Microsoft YaHei` 字阶规范与宽屏零滚动双栏/双 Tab 布局。

### 🐛 稳定性与跨系统加固
- 彻底修复 `Md3SurfaceHelper` 与 `PoissonParticleCanvas` 引起的启动 `LayoutCycleException` 闪退问题，以及边缘书签「定制」弹窗重复挂载崩溃（`0x800F1000`）。
- 全栈清除 `SemiBold` 字重并统一 `Language="zh-CN"` 与 Win10 原生矢量图标，确保 Windows 10 (19045+) 与 Windows 11 渲染零缺字。

---

## [v3.1.2] - 2026-11-29

### ✨ 新增功能
- **快捷唤出 / 隐藏 EdgeStudio 主界面（双向全局快捷键）**
  - 在「快捷键设置」中新增 **「唤出 / 隐藏 EdgeStudio」** 全局快捷键（默认 **`Ctrl+Alt+E`**，支持自定义录制、清除与冲突检测）。
  - 支持智能双向切换：主界面处于隐藏、最小化或被其它窗口遮挡时一键唤醒置前激活；已在前台显示时再次按下则保存窗口尺寸并隐藏回后台，不影响贴边引擎与托盘服务运行。

---

## [v3.1.1] - 2026-11-29

### ✨ 新增与适配
- **Windows 11 系统托盘图标隐藏全面支持（22H2+ / Build 22621+）**
  - 抽离 `ITrayIconEnumerator` 抽象层并将原有 `ToolbarWindow32` 逻辑独立封装为 `Win10TrayEnumerator`，运行时按系统 Build 自动路由，确保 Windows 10 老版本零破坏。
  - 新增 `Win11TrayEnumerator`：严格遵守 WinUI 3 / .NET 10 原生 COM VTable 规范调用 `IUIAutomation` 扫描 Win11 XAML 任务栏外显区（`Shell_TrayWnd`）与折叠区（`TopLevelWindowForOverflowXamlIsland`），结合 `NotifyIconSettings` 与进程窗口（含 `HWND_MESSAGE` 消息窗口）无损探测锁定底层 `(hWnd, uID)`，让任务栏+托盘一键隐身、托盘深度隐藏、密码/九宫格保护与退出兜底还原在 Win11 上均可正常使用。
- **Explorer 重启自恢复与界面引导优化**
  - 增加 `explorer.exe` 重启检测，重启后自动重置旧缓存并重新应用深度隐藏规则；更新托盘管理面板空态提示以贴合 Win11 使用说明。

---

## [v3.1.0] - 2026-11-29

### ✨ 新增功能
- **贴边隐藏「边缘书签」（Edge Tab / Bookmark Handle）**
  - 受管窗口进入贴边隐藏（`Hidden`）状态时，自动在贴靠边缘生成轻量分层透明书签，不抢焦点、不出现在任务栏与 `Alt+Tab` 切换器中；窗口展开后书签自动隐藏。
  - **精准触发与防误触**：支持「悬停或点击均可」「仅悬停（可调 `0~800ms` 延迟）」「仅左键点击」三种唤出模式，默认自动收拢原窗口自身露边至 `0px`，避免边缘白线干扰。
  - **四方向贴边与同边防重叠**：新增屏幕 **底端贴边（`Bottom`）** 支持并自动避让系统任务栏（`rcWork`）；书签默认**与窗口顶端 / 左端对齐**，同侧边缘存在多个隐藏窗口时自动顺延错开排列并支持长标题 Tooltip 完整展示。
- **软件主色调智能取色（对比度兜底）**
  - 无外部依赖提取目标软件窗口/可执行文件图标主色调（按路径/进程内存缓存），支持「柔和全底色填充」与「主题底色 + 主色高亮边条」两种应用风格。
  - 内置过暗/过亮/纯灰过滤与 WCAG 2.1 相对亮度计算，自动切换浅色/深色文字并微调底色亮度确保对比度 $\ge 4.5:1$；无彩色主色图标自动回退全局主题强调色。
- **软件及书签个性化设置中心（Win10 & Win11 双系统适配）**
  - 新增「个性化与主题」设置中心，支持 **跟随系统 / 浅色 / 深色主题**、**跟随系统或自定义强调色**、以及 **亚克力 (Acrylic) / 云母 (Mica · Win11 专属，Win10 自动降级) / 纯色** 与面板不透明度实时热切换。
  - 新增「边缘书签定制」面板与单软件规则独立覆写，支持调节对齐方式（顶端/居中/底端）、尺寸预设/自定义宽高、圆角、闲置/悬停不透明度、字号、图标/名称开关及左右贴边横/竖排模式，内置闲置/悬停双态实时预览。
- **任务栏 + 托盘图标一键隐身 & 托盘一键恢复全部**
  - 主列表行内支持一键切换同时隐藏或恢复软件的 **Windows 任务栏图标** 与 **系统托盘图标**（含独立未贴边窗口的隐藏跟踪与还原，并接入托盘隐私密码/手势保护）。
  - 「系统托盘图标管理与深度隐藏」弹窗顶栏新增 **「一键恢复全部」** 按钮，一键还原所有被隐藏的托盘图标并停止后台巡检。

### ⚡ 体验优化与重构
- **品牌与可执行命名统一**：将对外启动器、工程配置与构建产物全面从旧称 `SteamEdgeHide.exe` / `SteamEdgeHide.csproj` 统一更名为 **`EdgeStudio.exe`** / **`EdgeStudio.csproj`**，并自动平滑迁移旧版开机自启动注册表项。
- **右侧工作台扁平化单列表合并**：合并原「已绑定的软件规则」与「活动桌面窗口」双卡片为单一「EdgeStudio」列表，按进程去重并按「已贴边/已置顶 > 运行中窗口 > 离线规则」自然排序；每行右侧升级为严格对齐的 5 列控件（删除规则带确认弹窗 + 置顶 + 一键隐身 + 齿轮配置 + 贴边总开关）。
- **未运行软件轻量折叠收纳**：主列表仅保留当前正在运行的桌面窗口，将「未运行但贴边开关开启」的规则收纳进底部默认收起的「未运行的已配置软件 (N)」折叠条（离线且已关闭的规则静默保留配置）；通过「浏览选择软件」添加未运行程序时自动展开以便确认。
- **跨系统图标与字体加固**：隐藏图标按钮改用原生矢量 `Path` 绘制，彻底消除 Windows 10 缺失 Fluent 字形（如 `\uED1A`）导致的方框缺字；全界面与书签渲染统一使用 `Microsoft YaHei`（禁用 `SemiBold`），完整兼容 Windows 10 (19045+) 与 Windows 11。

### 🐛 问题修复
- **修复书签鼠标左键点击闪烁**：修复 `EdgeHideController` 在屏幕任意位置按下鼠标左键时误跳过 `Hidden` 会话收集导致书签被瞬间销毁再重建的闪烁问题。
- **修复全屏与任务栏遮挡边界**：完善四方向贴边工作区边界与多屏高 DPI 换算，确保底部贴边与全屏游戏/视频期间书签不遮挡系统任务栏或全屏画面。

---

## [v3.0.0] - 2026-11-28

### ✨ 核心发布特性
- 窗口左 / 右 / 上三边丝滑自动贴边与位置/尺寸记忆。
- 同进程弹出层 / 多级右键菜单 / 表情面板（如微信 4.0）Z-Order 智能守护。
- 单窗口「钉在最前端」与 32 位预乘 ARGB 抗锯齿穿透高亮描边。
- 零 DLL 注入第三方系统托盘图标深度隐藏（`NIS_HIDDEN`），支持简单密码与 3×3 九宫格滑动连线手势无痕验证。
- 全屏游戏/视频沉浸全隐、桌面空白双击快捷操控、毛玻璃托盘 Bento 面板与设置项 `★` 星标置顶。
- 首次启动功能教程与免费声明弹窗。
