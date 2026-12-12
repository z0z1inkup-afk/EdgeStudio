<div align="center">

<img src="./src/Assets/brand_hero_3d.png" alt="EdgeStudio Hero" width="168" />

# EdgeStudio

**现代极简 Windows 桌面窗口贴边隐藏、边缘书签与隐身托盘收纳工作台**  
*A minimalist native WinUI 3 desktop utility for 4-edge window docking, floating bookmarks, always-on-top highlights, and zero-injection system tray management on Windows 10 & 11.*

<p>
  <strong>简体中文</strong> · <a href="./README_EN.md">English</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Version-v3.5.1-2563EB?style=flat-square" alt="Version" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/Price-%E6%B0%B8%E4%B9%85%E5%85%8D%E8%B4%B9-10B981?style=flat-square" alt="Free" />
</p>

<p>
  <a href="https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest"><strong>📥 下载最新版 v3.5.1</strong></a>
  &nbsp;·&nbsp;
  <a href="./CHANGELOG.md"><strong>📋 完整更新日志 (CHANGELOG)</strong></a>
  &nbsp;·&nbsp;
  <a href="./README_EN.md"><strong>🌐 English Documentation</strong></a>
</p>

</div>

---

> [!IMPORTANT]
> **永久免费声明与防盗卖提示**：本软件由作者 **[1inkup](https://space.bilibili.com/482191845)** 独立开发并**永久完全免费开源分享**，未授权任何网店、个人或平台收费售卖、付费代装或捆绑引流。若你通过闲鱼、淘宝、拼多多等渠道付费购得本软件，请直接截取软件内置声明界面申请**全额仅退款**并举报卖家！

---

## 🖼️ 视觉与功能一览

<table>
  <tr>
    <td width="50%" align="center">
      <img src="./docs/images/feature-edge-dock.png" alt="四边贴边、MiniDock 胶囊簇与置顶穿透描边" />
      <br />
      <sub><strong>四边贴边隐藏 · 双形态边缘书签 (MiniDock / 极简光丝) · 置顶穿透描边</strong></sub>
    </td>
    <td width="50%" align="center">
      <img src="./docs/images/feature-tray-hub.png" alt="二级托盘区收纳盒与方案 C 零滚动控制中心" />
      <br />
      <sub><strong>二级托盘区收纳盒 · 方案 C 零滚动托盘控制中心 · 常驻就绪状态灯</strong></sub>
    </td>
  </tr>
</table>

---

## 📥 快速下载与运行（免安装 · 开箱即用）

普通用户**无需编译源码，也无需安装任何 `.NET` 或 Windows App SDK 运行库**：

1. 前往 **[Releases 页面](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)** 下载最新免安装压缩包 **`EdgeStudio_v3.5.1_win-x64_portable.zip`**；
2. 将压缩包**完整解压**到任意非临时文件夹（请勿直接在压缩软件预览窗口内双击）；
3. 双击运行 **`EdgeStudio.exe`** 即可使用（支持 64 位 Windows 10 `1809+` 及 Windows 11）。

---

## ✨ 核心功能全景

### 1. 四边丝滑贴边隐藏 & 双形态边缘书签（MiniDock / 极简光丝）
- **失焦零闪烁原子收起 & 冷启动锁贴边**：单次原子 `SetWindowPos`、`SW_HIDE` 先藏后改属性、DWM 系统过渡抑制与 `200ms` 冷却锁彻底消除失焦隐藏闪烁；支持 `EVENT_OBJECT_SHOW` 首帧零延迟拦截与按需 `3s` 启动期贴边锚定守护（Splash 小窗防拉伸 + 左键拖窗即放行）。
- **双形态精简渲染引擎**：纯 GDI+ 抗锯齿分层透明渲染，提供 **MiniDock 紧凑堆叠胶囊簇**（默认推荐，支持仅图标 / 图标+名 / 仅名称）与 **极简光丝磁针**（`3px` 光丝 + `14px` 透明热区）两套形态；支持磨砂点缀 / 纯色醒目、`25%~100%` 整窗透明度与 `260px` 桌面实时预览舞台全联动。
- **常驻书签槽位与零摩擦交互**：点击窗口最小化（`_`）、最大化（`□`）或关入托盘（`×`）均不移出托管队列；支持左键直出锁定 + 失焦自动藏回、中键/右键钉住对照、32bpp 自绘圆角右键菜单、**`Ctrl+左键` 四向跨边磁吸拖拽**、**`Shift+左键` 组内换位**、底座滚轮切窗、鼠标侧键窥视与自定义修饰键 **`1~0` 槽位热键**。
- **多进程防分身 & 同进程副窗守护**：自动复用重建窗口槽位（如 Gemini/微信）；展开主窗时自动将微信图片查看器、表情面板、多级右键菜单及同进程独立副窗随动置顶，绝不遮挡或误收。
- **多形态窗口尺寸独立记忆**：自动识别并隔离同一软件内「固定尺寸登录框 / 弹窗」与「可拉伸主工作窗」（兼容微信 4.0 等同窗口类应用），固定弹窗绝不被强行拉伸，主窗尺寸独立记忆精准还原，并支持在单软件高级配置中按需开关或清零。
- **严守置顶与全屏防误判**：严格保持 `HWND_TOPMOST`（前台切换与原地最大化实时保活 Z-Order）；全屏自动隐藏智能排除普通最大化浏览器窗口（如 Chrome），即便开启任务栏自动隐藏也不会误藏顶部 MiniDock。

### 2. 二级托盘区（隐身托盘收纳盒）& Win10 / Win11 零注入深度隐藏
- **零注入、零误报底层架构**：绝不向 `explorer.exe` 注入 DLL，不写远程内存，运行时按系统 Build 自动路由 Win10（`ToolbarWindow32`）与 **Win11 22H2+ 原生 VTable `IUIAutomation`** 引擎，探测阶段 **100% 纯只读 `Shell_NotifyIconGetRect`** 零副作用（兼容 **MyDockFinder** 等第三方 Dock 零幽灵图标），统一走微软公开接口 `Shell_NotifyIconW(NIM_MODIFY, NIS_HIDDEN)`（支持 `MSIAfterburner` / `RTSS` 等动态句柄 `uID` / MFC / 提权软件、`NIF_GUID` 真实 `UID` 透传，以及 `TaskbarCreated` 重启自动补隐）。
- **高频零延迟托盘触发状态机**：
  - **左键单击** EdgeStudio 托盘图标：存在隐藏项时零延迟弹出「二级托盘区」（再次单击收起）；0 隐藏项时自动降级直开主界面；
  - **左键双击**：秒关二级托盘区并置前主工作台；
  - **右键单击**：互斥打开方案 C 零滚动控制中心。
- **跨系统原版右键菜单代理 & 快捷操控**：
  - **左键点击收纳图标**：零闪烁直接唤出受管或隐藏主窗；
  - **右键点击收纳图标**：Win10 原地零延迟消息转发；Win11 22H2+ 单图标瞬时放出 → UIA 自动定位代点 → 菜单关闭 `300ms` 后无感收回；溢出区或管理员提权软件自动降级为单图标临时放出，离开任务栏 5 秒后自动收回；
  - **中键 / `Shift+右键`**：弹出快捷管理菜单（打开主窗口 / 临时放回托盘 / 移出隐藏列表 / 结束进程）；顶栏支持一键「临时全放 / 一键收回」。
- **隐私保护与常驻就绪状态灯**：支持 **密码 / PIN** 与 **3×3 九宫格滑动手势**无痕保护（验证前绝不泄露任何图标）；开启「常驻就绪监控」后，全员在线时托盘图标叠加**翠绿圆点**，存在未运行软件时切**琥珀圆点**并在二级托盘区灰显支持左键一键补启。

### 3. 托盘右键面板（方案 C 零滚动控制中心）
- `344px` 紧凑宽幅、100% 零滚动：顶部品牌状态栏 +「主题外观」直达、4 格快捷动作胶囊（呼出/收起、暂停/恢复引擎、一键还原、主工作台）、6 格「已收纳系统托盘微舱」（支持隐私锁安全遮罩）、极简 3 行单控件设置卡（书签外观、置顶高亮、全屏自动隐藏严格右缘对齐）及底部「快捷键设置 / 退出并还原」双动作栏。

### 4. 单窗口穿透高亮置顶、全屏全隐与异常退出四层防护看门狗
- **32 位预乘 ARGB 穿透置顶描边**：一键钉住任意窗口，100% 鼠标穿透跟随高亮边框，支持颜色/粗细/圆角/透明度自定义。
- **全屏沉浸全隐 & 桌面空白双击**：全屏游戏/视频时自动隐藏同屏贴边窗口、书签与系统任务栏；双击桌面空白处一键呼出/收起（自动检测图标选中态，绝不误触桌面图标）。
- **异常退出防丢失四层防护**：实时运行态快照（`RuntimeStateStore`）+ 双端纯 Win32 还原引擎（`WindowRestoreHelper`）+ 根目录外部阻塞看门狗（`EdgeStudio.exe`）+ 启动自愈，即使进程被任务管理器强杀或闪退，也能毫秒级自动拉回全部隐藏窗口与托盘图标。
- **应用内检测与一键在线自更新**：每 24 小时后台静默检测 GitHub Releases，支持 **GitHub 官方直连 / 国内加速镜像**、强制 **SHA-256 校验**、原子替换与失败自动回滚。
- **全屏穿透与多窗智能避让**：新增全屏穿透槽位热键（双修饰键 + `1~0`，仅放行目标单窗浮于全屏应用上方，支持短按锁定/长按窥视）；支持多窗并发临时钉住对照与 4 级原尺寸智能避让排布。

### 5. 微信 / QQ 桌面消息通知区 & 灵动岛音乐控件
- **微信 / QQ 桌面消息通知区 (`NotificationHub`)**：零注入原生 VTable `IUIAutomation` 后台监听微信 4.0 与 QQNT 新消息（支持免打扰过滤与去重防循环），在桌面角落弹出纯 GDI+ 32bpp 玻璃态卡片（`WS_EX_NOACTIVATE` 零焦点抢占、四角锚定避开桌面时钟、隐私模式、全屏免打扰、左键秒唤主窗/右键关闭）。
- **书签悬停灵动岛音乐控件 & 独立桌面歌词**：悬停音乐软件书签弹出 32bpp 玻璃态迷你播放器（SMTC 封面主色光晕 + WASAPI 单应用滚轮调音 HUD），支持双源实时桌面歌词与外部桌面歌词窗口豁免。

---

## ⌨️ 默认全局快捷键

所有快捷键均可在软件内 **「快捷键设置」** 中自由录制、修改或清除：

| 功能动作 | 默认快捷键 | 说明 |
| :--- | :---: | :--- |
| **手动呼出 / 收起贴边窗口** | `Alt + S` | 一键呼出或收起全部已贴边窗口 |
| **绑定 / 解绑鼠标指向窗口** | `Ctrl + Alt + B` | 将当前鼠标下方的软件加入或移出贴边规则 |
| **钉在最前端 / 取消置顶** | `Ctrl + Alt + T` | 切换当前鼠标下方窗口的全局置顶状态 |
| **隐藏 / 恢复选中托盘图标** | `Ctrl + Alt + H` | 一键切换已勾选第三方托盘软件的深度隐藏状态 |
| **唤出 / 隐藏 EdgeStudio 主界面** | `Ctrl + Alt + E` | 双向切换主界面（隐藏时同步隐藏自身托盘图标，唤出时恢复） |
| **快捷选取槽位软件 (1~0)** | `Alt + 1~0` *(可选启用)* | 短按锁定切换前 10 个托管软件，长按 `220ms` 临时窥视（前置修饰键可自定义） |
| **呼出 / 收起二级托盘区** | *未默认绑定* | 可按需录制，随时在托盘区上方一键呼出隐身托盘收纳盒 |
| **暂停 / 恢复贴边隐藏引擎** | *未默认绑定* | 可按需自行录制组合键 |

---

## 🛠️ 仓库结构与源码构建

```text
EdgeStudio/
├── docs/images/                     # README 双语功能视觉展示图
├── src/
│   ├── EdgeStudio.csproj            # .NET 10 + Windows App SDK 1.8 工程文件（唯一版本号源 SSOT）
│   ├── build.ps1                    # 本机一键编译并生成 app\ 与根目录看门狗 EdgeStudio.exe
│   ├── package.ps1                  # 一键打包零依赖全自包含免安装 ZIP 并输出 SHA-256
│   ├── sync-version.ps1             # 单一版本号源（SSOT）自动同步与文档一致性自检脚本
│   ├── RuntimeStateStore.cs         # 双端 C# 5 实时运行态快照原子落盘
│   ├── WindowRestoreHelper.cs       # 双端纯 Win32/VTable 共享窗口、任务栏与托盘还原引擎
│   ├── Launcher/Launcher.cs         # 外层轻量启动器兼内核阻塞外部看门狗
│   ├── EdgeHideController.cs        # 四向贴边状态机、常驻槽位、同进程副窗守护与全屏防误判
│   ├── EdgeBookmarkManager.cs       # 分层透明书签、MiniDock/光丝双形态引擎、跨边拖拽与自绘菜单
│   ├── SystemTrayManager.cs         # Win10/Win11 零注入托盘枚举、缓存快照与单图标/全局临时放出
│   ├── Win11TrayEnumerator.cs       # Win11 22H2+ 原生 VTable IUIAutomation 枚举与坐标定位
│   ├── TrayIconActionService.cs     # 统一左键唤窗、Win10/Win11 原版右键菜单代理与智能收回
│   ├── SecondaryTrayFlyout.xaml(.cs)# 二级托盘区（隐身托盘收纳盒）无边框毛玻璃浮窗
│   ├── TrayFlyoutWindow.xaml(.cs)   # 方案 C 零滚动托盘右键控制中心
│   ├── NativeTrayIcon.cs            # 托盘图标宿主、左键/双击/右键状态机与翠绿/琥珀状态灯
│   ├── MainWindow.xaml(.cs)         # 主工作台与单控件对齐设置中心
│   ├── UpdateService.cs / Dialog    # GitHub Releases 检测、镜像加速、SHA-256 校验与原子自更新
│   ├── UIEffects/                   # MD3 超椭圆表面、泊松圆盘粒子场与统一设置组件库
│   └── Assets/                      # 品牌 3D 磨砂玻璃插画资源
├── CHANGELOG.md                     # 完整版本更新日志
├── LICENSE                          # MIT 开源许可与免费防盗卖声明
├── README.md                        # 简体中文主页文档
└── README_EN.md                     # English Documentation
```

### 环境要求与编译命令
- Windows 10 (1809+) 或 Windows 11 (x64) · [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# 1. 本地编译并输出到 .\app 与根目录看门狗 EdgeStudio.exe
powershell -ExecutionPolicy Bypass -File .\src\build.ps1

# 2. 打包零依赖全自包含免安装发布版（自动联动版本号并输出至 .\release\EdgeStudio_v3.5.1_win-x64_portable.zip）
powershell -ExecutionPolicy Bypass -File .\src\package.ps1

# 3. 校验全仓库版本号与文档一致性（升版只需修改 src\EdgeStudio.csproj 中的 <Version>）
powershell -ExecutionPolicy Bypass -File .\src\sync-version.ps1 -CheckOnly
```

> **隐私安全设计**：个人规则、路径记录与密码哈希仅保存在系统本地 `%LocalAppData%\EdgeStudio\config.json` 并绑定本机硬件 `MachineGuid`，工程目录与打包产物内绝不残留任何个人配置。

---

## 👤 作者与反馈

- **作者**：`1inkup`
- **哔哩哔哩主页**：[https://space.bilibili.com/482191845](https://space.bilibili.com/482191845)
- 如果 EdgeStudio 让你的 Windows 桌面更清爽高效，欢迎点亮右上角 **⭐ Star**，也欢迎前往 B 站关注支持！
