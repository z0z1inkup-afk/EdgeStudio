<div align="center">

<img src="./src/Assets/brand_hero_3d.png" alt="EdgeStudio Logo" width="144" />

# EdgeStudio

**清爽、克制、低占用的 Windows 桌面窗口贴边隐藏、边缘书签与隐身托盘工作台**  
*A clean, lightweight native WinUI 3 utility for 4-edge auto-hide docking, dual-form bookmarks, zero-injection tray hiding, 8-source message notifications, and hover media controls on Windows 10 & 11.*

<p>
  <strong>简体中文</strong> · <a href="./README_EN.md">English</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Version-v3.10.1-2563EB?style=flat-square" alt="Version" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/Price-%E6%B0%B8%E4%B9%85%E5%85%8D%E8%B4%B9-10B981?style=flat-square" alt="Free" />
</p>

<p>
  <a href="https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest"><strong>📥 下载最新版 v3.10.1</strong></a>
  &nbsp;·&nbsp;
  <a href="./CHANGELOG.md"><strong>📋 更新日志</strong></a>
  &nbsp;·&nbsp;
  <a href="./README_EN.md"><strong>🌐 English Documentation</strong></a>
</p>

</div>

<p align="center">
  <img src="./docs/images/01-main-workspace.png" alt="EdgeStudio v3.9.0 主工作台实机截图" width="100%" />
  <br />
  <sub><strong>EdgeStudio v3.9.0 主工作台实图</strong> · 左右对称双栏 · 实时搜索与筛选 · 十字准星取窗 · 全栈场景预设</sub>
</p>

---

> [!IMPORTANT]
> **永久免费声明与防盗卖提示**：本软件由作者 **[1inkup](https://space.bilibili.com/482191845)** 独立开发并**永久完全免费开源分享**，未授权任何网店、个人或平台收费售卖、付费代装或捆绑引流。若你通过闲鱼、淘宝、拼多多等渠道付费购得本软件，请直接截取软件内置声明界面申请**全额仅退款**并举报卖家！

---

## 🔗 v3.9.0 五大跨模块功能联动

告别各自为战的小工具，**EdgeStudio v3.9.0** 将贴边书签、消息灵动岛、全屏免打扰、媒体歌词、系统托盘与场景预设彻底打通：

| 联动链路 | 核心体验 |
| :--- | :--- |
| **消息灵动岛 ↔ 边缘书签** | 全 8 类 IM 新消息实时在对应软件书签上点亮珊瑚红**未读数字角标**（`1`..`99+`），悬停预览摘要（隐私模式自动脱敏）；点击卡片唤窗自动进入 `ActiveLocked` 速回暂驻并清零角标，切回工作窗口自动滑回边缘。 |
| **全屏免打扰 ↔ 退场智能汇总** | 游戏/观影全屏期间静默统计错过的消息数与发送方，**退出全屏瞬间**推送一张汇总卡片，一键直达最近消息历史抽屉。 |
| **媒体播放/歌词 ↔ 书签律动/速控** | 正在播放音频的贴边书签自动点亮翡翠绿三柱迷你均衡器；即使桌面歌词已锁定鼠标穿透，在悬停迷你播放器的「词 / LRC」徽章上右键/中键即可直接调控双语、偏移、词源与解锁。 |
| **二级托盘 ↔ 边缘贴边一键互转** | 在二级托盘面板或右键微舱中对任意图标**中键 / `Shift+右键`**，即可直接「加入 / 移出边缘贴边隐藏」。 |
| **全栈场景预设 2.0** | 规则级精度快照（`EnabledRuleIds`），可选联动通知开关、隐私脱敏、桌面歌词、托盘深度隐藏与全屏免打扰；内置「高效办公」「投屏演示」「沉浸游戏」三大一键模板。 |

---

## ✨ 核心功能全景（全部为软件内实图）

### 1. 四边丝滑贴边 & 双形态边缘书签（多窗底座 / 彩色细条）

- **两种精简形态**：提供 **多窗底座**（默认推荐，紧凑堆叠支持仅图标 / 图标+名 / 仅名称）与 **彩色细条**（贴边微露 / 常驻罗列），支持自动提取软件主色调、`25%–100%` 透明度调节与实时桌面预览舞台。
- **三种零摩擦触发**：支持 **点击直出**（失焦自动藏回）、**传统悬停**（自定义防误触延迟）与 **极速甩边**，并支持 **`Ctrl+左键` 跨边拖拽**、**`Shift+左键` 组内换位**、底座滚轮切窗与 **`Alt+1~0` 槽位热键**。
- **异构多屏与多形态窗口记忆**：独立记忆不同显示器上的底座偏移与登录框/主窗口尺寸（兼容微信 4.0 等同窗口类应用），弹窗与菜单自动随动置顶不被遮挡。

<p align="center">
  <img src="./docs/images/02-bookmark-studio.png" alt="边缘书签设置实机截图" width="92%" />
  <br />
  <sub><strong>边缘书签设置</strong> · 多窗底座 / 彩色细条双形态 · 配色质感与透明度实时桌面预览</sub>
</p>

---

### 2. 全栈场景预设 2.0（规则级精度 + 全局环境同步）

- **三大一键模板**：开箱内置 **「高效办公」**、**「投屏演示 (隐私脱敏)」**、**「沉浸游戏」**，一键同步启用对应窗口规则与全局环境开关。
- **精细控制与状态感知**：支持按 `EnabledRuleIds` 规则级保存（解决同进程多窗口相互覆盖），支持状态变更脏标记 `*`、行内覆盖更新、重命名与删除。

<p align="center">
  <img src="./docs/images/05-presets-hub.png" alt="全栈场景预设 2.0 实机截图" width="92%" />
  <br />
  <sub><strong>全栈场景预设 2.0</strong> · 规则级精度快照 · 可选联动通知/隐私脱敏/桌面歌词/托盘隐藏/全屏免打扰</sub>
</p>

---

### 3. 8 平台桌面消息通知灵动岛 & 全屏退场汇总

- **全平台零注入监听**：基于原生 VTable `IUIAutomation` 监听 **微信 4.0、QQNT**，并可选扩展 **企业微信、钉钉、飞书 / Lark、TIM、Telegram、Discord**；支持免打扰过滤、`@我` 放行、已屏蔽会话逐条管理、最近 50 条历史抽屉与点击卡片定位聊天会话。
- **2x 超采样抗锯齿 & 多屏定位**：支持固定主屏、指定副屏或跟随鼠标当前显示器弹出；三档尺寸（紧凑 / 标准 / 宽大）、三类材质（亚克力 / 磨砂 / 纯色）与 `55%–100%` 透明度自由定制。
- **书签角标与退场汇总联动**：新消息实时点亮书签未读数字，全屏结束后自动汇总错过的通知。

<p align="center">
  <img src="./docs/images/04-notification-hub.png" alt="桌面消息通知区设置实机截图" width="92%" />
  <br />
  <sub><strong>桌面消息通知区</strong> · 8 类 IM 监听源 · 统一等宽控件 · 书签未读角标与全屏退场汇总联动</sub>
</p>

---

### 4. Win10 / Win11 零注入系统托盘深度隐藏 & 跨设备隐私保护锁

- **跨系统原生兼容**：自动路由 Win10（`ToolbarWindow32`，完整支持 `NIF_GUID` 图标识别）与 **Win11 22H2+ 原生 `IUIAutomation`**，后台异步巡检不卡 UI 线程；兼容 **MyDockFinder** 等第三方 Dock。
- **v2 跨设备认证加密隐私锁**：支持密码 / PIN 与 **3×3 九宫格手势**保护，受保护名单升级为 **`PBKDF2-SHA256 + AES-GCM`** 认证加密（支持 U 盘真便携跨电脑漫游解锁，防篡改绕过），并提供「忘记密码」安全重置（自动强制还原全部隐藏图标）。
- **自动反闪烁保护与一键还原**：自动识别高频刷新托盘软件（如 ThrottleStop）并标记「防闪烁已跳过」，支持一键重置重试；托盘右键 **「一键还原」** 彻底还原所有窗口与图标并保留规则。

<p align="center">
  <img src="./docs/images/06-tray-privacy.png" alt="隐藏系统托盘与隐私保护锁实机截图" width="92%" />
  <br />
  <sub><strong>隐藏系统托盘与隐私验证保护</strong> · v2 PBKDF2 + AES-GCM 认证加密 · 无痕恢复保护</sub>
</p>

---

### 5. 置顶窗口高亮描边（全幅对称 HSV 取色）& 媒体/双语歌词

- **全幅对称 HSV 取色器**：自定义 **2D 饱和度/明度渐变面板 + 7 段彩虹色相条 + RGB/HEX 底栏**，无多余颜色名称悬浮弹窗；右侧模拟预览下方居中排布 3×2 快捷预设色板，100% DPI 零滚动条直达。
- **鼠标穿透置顶描边**：32 位分层外框精确跟随置顶窗口，不拦截任何鼠标点击；支持调节粗细、圆角与不透明度，修复多置顶窗重叠 Z-Order 与句柄复用校验。
- **悬停迷你播放器 & 双语桌面歌词**：SMTC 通用媒体适配（封面主色光晕 + WASAPI 单应用滚轮调音），支持双行双语翻译歌词、本地 `.lrc` 绑定、自定义字号/描边色/时间轴偏移与超长句平滑滚动。

<p align="center">
  <img src="./docs/images/03-pin-border-hsv.png" alt="置顶窗口高亮描边与全幅对称 HSV 取色器实机截图" width="92%" />
  <br />
  <sub><strong>置顶窗口高亮描边</strong> · 全幅对称 HSV 取色盘 + 彩虹色相条 · 右侧实时模拟预览与居中 3×2 预设色板</sub>
</p>

---

### 6. 个性化外观、中英实时双语 & 全局/槽位快捷键

- 内置 **HarmonyOS Sans SC** 全栈字体，支持 **简体中文 / English** 免重启实时切换；
- 支持深色 / 浅色 / 跟随系统、自定义强调色与云母 / 亚克力 / 纯色材质调节；
- 全局快捷键与 `Alt+1~0` 槽位热键自由录制，自带跨组冲突检测与一键还原默认。

<table>
  <tr>
    <td width="50%" align="center">
      <img src="./docs/images/07-personalization.png" alt="个性化与外观中心实机截图" width="100%" />
      <br />
      <sub><strong>个性化与外观中心</strong> · 深浅主题 / 实时中英双语 / 材质与强调色</sub>
    </td>
    <td width="50%" align="center">
      <img src="./docs/images/08-hotkeys-center.png" alt="全局与槽位快捷键设置实机截图" width="100%" />
      <br />
      <sub><strong>快捷键设置</strong> · 全局快捷键 / 槽位窥视 / 跨组冲突检测</sub>
    </td>
  </tr>
</table>

---

## 💡 工程品质与隐私安全

- **零注入、不报毒**：不向 `explorer.exe` 或目标进程注入 DLL、不写远程内存、**默认零全局钩子**（仅主动开启「桌面双击控制」时按需挂载 `WH_MOUSE_LL`，关闭即彻底卸载）。
- **轻量化低占用**：深度退避轮询、目标窗口缓存复用与保守 Workstation GC 调优，静默稳态工作集约 **`60 MB`**、后台 CPU 约 **`0.13%`**。
- **开箱即用、真便携漫游**：内置精简 `.NET 10` + Windows App SDK 1.8 运行环境，支持一键开启 `portable.flag` **真便携模式** 与脱敏 JSON 导入/导出；支持 **Windows 任务计划程序最高权限静默自启**（免 UAC 接管管理员软件）。
- **四层防丢失看门狗**：实时运行态快照（`RuntimeStateStore`）+ 双端纯 Win32 还原引擎（`WindowRestoreHelper`）+ 外部阻塞看门狗（`EdgeStudio.exe`）+ 启动自愈，即使异常强杀也能拉回所有窗口与托盘图标。

---

## 📥 快速开始（免安装 · 3 步上手）

1. 前往 **[Releases 页面](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)** 下载 **`EdgeStudio_v3.10.1_win-x64_portable.zip`**；
2. 将压缩包**完整解压**到任意非临时文件夹（请勿直接在压缩软件预览窗口中双击运行）；
3. 双击 **`EdgeStudio.exe`** 打开主工作台，打开右侧任意软件的开关即可立即贴边隐藏（支持 64 位 Windows 10 `1809+` 及 Windows 11）。

---

## ⌨️ 默认全局快捷键

所有快捷键均可在软件内 **「快捷键设置」** 中自由录制、修改或清除：

| 功能动作 | 默认快捷键 | 说明 |
| :--- | :---: | :--- |
| **手动呼出 / 收起贴边窗口** | `Alt + S` | 一键呼出或收起全部已贴边窗口 |
| **绑定 / 解绑鼠标指向窗口** | `Ctrl + Alt + B` | 将当前鼠标下方的软件加入或移出贴边规则 |
| **钉在最前端 / 取消置顶** | `Ctrl + Alt + T` | 切换当前鼠标下方窗口的全局置顶状态 |
| **隐藏 / 恢复选中托盘图标** | `Ctrl + Alt + H` | 一键切换已勾选第三方托盘软件的深度隐藏状态 |
| **唤出 / 隐藏 EdgeStudio 主界面** | `Ctrl + Alt + E` | 双向切换主界面（同步控制自身托盘图标显隐） |
| **快捷选取槽位软件 (1~0)** | `Alt + 1~0` *(可选启用)* | 短按锁定切换前 10 个托管软件，长按窥视（修饰键可自定义） |
| **呼出 / 收起二级托盘区** | *未默认绑定* | 可按需录制，随时呼出隐身托盘收纳盒 |
| **暂停 / 恢复贴边隐藏引擎** | *未默认绑定* | 可按需自行录制组合键 |

---

## 🛠️ 仓库结构与源码构建

```text
EdgeStudio/
├── docs/images/                         # v3.9.0 无标尺 1:1 实机截图（01~08）
├── src/
│   ├── EdgeStudio.csproj                # .NET 10 + Windows App SDK 1.8 工程文件（唯一版本号源 SSOT）
│   ├── build.ps1                        # 本机一键编译生成 app\ 与根目录看门狗 EdgeStudio.exe
│   ├── package.ps1                      # 一键打包零依赖全自包含免安装 ZIP 并输出 SHA-256
│   ├── sync-version.ps1                 # 版本号、徽章、文档与 CHANGELOG 一致性自检脚本
│   ├── EdgeHideController.cs            # 四向贴边状态机、异构多屏保活与全屏防误判
│   ├── EdgeBookmarkManager.cs           # 分层透明书签、多窗底座/彩色细条引擎与跨边拖拽
│   ├── BookmarkRenderers.cs             # 书签未读角标、均衡器指示标与 GDI+ 抗锯齿渲染
│   ├── SystemTrayManager.cs             # Win10/Win11 异步零注入托盘枚举与自动反闪烁保护
│   ├── Win11TrayEnumerator.cs           # Win11 22H2+ 原生 VTable IUIAutomation 枚举
│   ├── MessageNotificationWatcher.cs    # 8 平台零注入后台消息监听与精确角标跟踪
│   ├── NotificationToastOverlay.cs      # 2x 超采样抗锯齿通知卡片与全屏退场汇总
│   ├── MediaControlService.cs           # SMTC 通用媒体会话监听与活跃音频流匹配
│   ├── MediaMiniPlayerOverlay.cs        # 书签悬停迷你播放器与「词」徽章速控菜单
│   ├── DesktopLyricOverlay.cs           # 双语平滑滚动桌面歌词条
│   ├── RuntimeStateStore.cs             # 按配置作用域隔离的实时运行态快照
│   ├── WindowRestoreHelper.cs           # 双端纯 Win32/VTable 共享窗口与托盘还原引擎
│   ├── Launcher/Launcher.cs             # 外层轻量启动器兼内核阻塞看门狗
│   ├── MainWindow.xaml(.cs)             # 主工作台、场景预设 2.0 与统一外置开关偏好中心
│   ├── PreferenceDialogs.cs             # 通知区、全幅对称 HSV 置顶描边、桌面双击等配置弹窗
│   ├── PersonalizationDialogs.cs        # 边缘书签设置与个性化/外观/双语中心
│   ├── TrayPrivacyDialogs.cs            # 托盘管理与 v2 PBKDF2 + AES-GCM 隐私保护锁
│   ├── LocalizationService.cs           # 简体中文 / English 实时双语引擎
│   ├── ThemeManager.cs                  # 深浅主题、强调色与弹窗居中/防闪烁管理
│   └── UpdateService.cs / UpdateDialog  # GitHub Releases 检测、加速镜像与 SHA-256 校验更新
├── CHANGELOG.md                         # 完整版本更新日志
├── LICENSE                              # MIT 开源许可与免费防盗卖声明
├── README.md                            # 简体中文主页文档
└── README_EN.md                         # English Documentation
```

### 环境要求与编译命令
- Windows 10 (`1809+`) 或 Windows 11 (x64) · [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# 1. 本地编译并输出到 .\app 与根目录看门狗 EdgeStudio.exe
powershell -ExecutionPolicy Bypass -File .\src\build.ps1

# 2. 打包零依赖全自包含免安装发布版（自动输出至 .\release\EdgeStudio_v3.10.1_win-x64_portable.zip）
powershell -ExecutionPolicy Bypass -File .\src\package.ps1

# 3. 校验全仓库版本号与文档一致性（升版只需修改 src\EdgeStudio.csproj 中的 <Version>）
powershell -ExecutionPolicy Bypass -File .\src\sync-version.ps1 -CheckOnly
```

> **隐私安全设计**：个人规则、路径记录与加密数据默认仅保存在 `%LocalAppData%\EdgeStudio\config.json`（开启真便携模式时位于软件根目录），工程目录、仓库截图与打包产物内绝不包含任何个人配置。

---

## 👤 作者与反馈

- **作者**：`1inkup`
- **哔哩哔哩主页**：[https://space.bilibili.com/482191845](https://space.bilibili.com/482191845)
- 如果 EdgeStudio 让你的 Windows 桌面更清爽高效，欢迎点亮右上角 **⭐ Star**，也欢迎前往 B 站关注支持！
