<div align="center">

<img src="./src/Assets/brand_hero_3d.png" alt="EdgeStudio Hero" width="168" />

# EdgeStudio

**清爽、克制、低占用的 Windows 桌面窗口贴边隐藏、边缘书签与隐身托盘工作台**  
*A lightweight native WinUI 3 utility for 4-edge auto-hide docking, layered bookmarks, zero-injection tray hiding, crisp message toasts, and hover media controls on Windows 10 & 11.*

<p>
  <strong>简体中文</strong> · <a href="./README_EN.md">English</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Version-v3.8.0-2563EB?style=flat-square" alt="Version" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/Price-%E6%B0%B8%E4%B9%85%E5%85%8D%E8%B4%B9-10B981?style=flat-square" alt="Free" />
</p>

<p>
  <a href="https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest"><strong>📥 下载最新版 v3.8.0</strong></a>
  &nbsp;·&nbsp;
  <a href="./CHANGELOG.md"><strong>📋 更新日志 (CHANGELOG)</strong></a>
  &nbsp;·&nbsp;
  <a href="./README_EN.md"><strong>🌐 English Documentation</strong></a>
</p>

</div>

---

> [!IMPORTANT]
> **永久免费声明与防盗卖提示**：本软件由作者 **[1inkup](https://space.bilibili.com/482191845)** 独立开发并**永久完全免费开源分享**，未授权任何网店、个人或平台收费售卖、付费代装或捆绑引流。若你通过闲鱼、淘宝、拼多多等渠道付费购得本软件，请直接截取软件内置声明界面申请**全额仅退款**并举报卖家！

---

## 🖼️ 界面与核心效果

<table>
  <tr>
    <td width="50%" align="center">
      <img src="./docs/images/feature-edge-dock.png" alt="四边贴边、MiniDock 紧凑底座与置顶穿透描边" />
      <br />
      <sub><strong>四边丝滑贴边 · 双形态边缘书签 (MiniDock / 极简光丝) · 置顶穿透描边</strong></sub>
    </td>
    <td width="50%" align="center">
      <img src="./docs/images/feature-tray-hub.png" alt="二级托盘区收纳盒与零滚动托盘控制中心" />
      <br />
      <sub><strong>二级托盘区收纳盒 · 紧凑右键控制中心 · 后台运行状态灯</strong></sub>
    </td>
  </tr>
</table>

---

## 💡 为什么选择 EdgeStudio？

- **零注入、不报毒**：不向 `explorer.exe` 或目标进程注入 DLL、不写远程内存、**默认零全局钩子**（仅在主动开启「桌面双击控制」时按需挂载低级鼠标监听，关闭即彻底卸载），全部基于微软公开 API 与原生 `IUIAutomation` 实现。
- **开箱即用、真便携漫游**：内置精简 `.NET 10` + Windows App SDK 运行环境与 **HarmonyOS Sans SC** 字体；支持一键开启根目录 `portable.flag` **真便携模式**（U 盘/跨电脑漫游保留全部规则）以及脱敏 JSON **配置导入/导出**。
- **提权无忧、高权限静默自启**：支持管理员软件一键提权重启接管，并提供 **Windows 任务计划程序最高权限开机自启**（开机免 UAC 静默接管提权窗口）。
- **轻量化低占用**：经过深度后台退避、目标窗口缓存复用与保守 GC 调优，静默稳态工作集约 **`60 MB`**、后台 CPU 约 **`0.13%`**。
- **异常退出不丢窗**：内置外部阻塞看门狗 + 实时快照自愈，即使被强杀或意外崩溃，也会自动拉回全部贴边窗口与被隐藏的托盘图标。

---

## 📥 快速开始（免安装 · 3 步上手）

1. 前往 **[Releases 页面](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)** 下载 **`EdgeStudio_v3.8.0_win-x64_portable.zip`**；
2. 将压缩包**完整解压**到任意非临时文件夹（请勿直接在压缩软件预览窗口中双击运行）；
3. 双击 **`EdgeStudio.exe`** 打开主工作台，在右侧列表中打开任意软件的开关即可立即贴边隐藏（支持 64 位 Windows 10 `1809+` 及 Windows 11）。

---

## ✨ 功能全景

### 1. 四边丝滑贴边 & 双形态边缘书签
- **两种精简形态**：提供 **MiniDock 紧凑底座**（默认推荐，支持仅图标 / 图标+名 / 仅名称）与 **极简光丝**（贴边微露 / 常驻罗列），支持自动提取软件主色调、`25%–100%` 透明度调节与实时桌面预览舞台。
- **三种触发方式**：支持 **点击直出**（失焦自动藏回）、**传统悬停**（自定义防误触延迟）与 **极速甩边**，并支持 **`Ctrl+左键` 跨边拖拽**、**`Shift+左键` 组内换位**、底座滚轮切窗及 **`Alt+1~0` 槽位热键**。
- **多形态窗口尺寸独立记忆**：自动区分固定尺寸登录框/弹窗与可拉伸主窗（兼容微信 4.0 等同窗口类应用），交互弹窗与多级菜单自动随动置顶不被遮挡。
- **全屏游戏智能隐藏**：全屏游戏/视频期间自动隐藏贴边窗口、书签与系统任务栏，准确排除普通最大化浏览器窗口。

### 2. Win10 / Win11 零注入系统托盘深度隐藏 & 二级托盘收纳盒
- **跨系统原生兼容**：自动路由 Win10（`ToolbarWindow32`）与 **Win11 22H2+ 原生 `IUIAutomation`**，兼容 **MyDockFinder** 等第三方 Dock（零幽灵图标），完整支持 Win10 `NIF_GUID` 托盘图标识别。
- **自动反闪烁保护**：针对定时刷新温度/状态导致系统重置可见性的软件（如 ThrottleStop 等），自动检测并停止重复隐藏、清晰标注「防闪烁已跳过」。
- **1:1 锐利托盘图标与状态灯**：按任务栏真实 DPI 1:1 像素对齐重绘，响应 DPI 与 Explorer 重启动态重建；开启后台运行状态监控后以翠绿/琥珀圆点提示在线状态。
- **隐私保护与一键还原**：支持密码 / PIN 与 **3×3 九宫格手势**无痕保护；右键菜单 **「一键还原」** 可同时彻底还原全部贴边窗口、恢复任务栏图标、关闭托盘深度隐藏并保留规则配置。
- **直观交互**：左键单击打开二级托盘区（支持临时全放/一键收回与原生右键菜单代理），左键双击打开主工作台，右键单击打开紧凑分区控制中心。

### 3. 多平台桌面消息通知卡片 & 历史回看
- **多源零注入后台监听**：基于原生 VTable `IUIAutomation` 与未读跟踪监听 **微信 4.0、QQNT**，并可选扩展监听 **企业微信、钉钉、飞书、TIM、Telegram、Discord**；支持实时监听健康诊断、免打扰过滤、@我放行、可视化单条取消屏蔽与最近消息历史回看（点击卡片自动唤窗并尝试直达对应会话）。
- **多显示器自由定位 & 2x 超采样重绘**：支持固定在**主屏、指定副屏或跟随鼠标当前所在显示器**弹出；独立灰度抗锯齿与 `2×2` Premultiplied BGRA 降采样，锐利清晰无黑边。
- **尺寸与材质自由定制**：支持 **紧凑 / 标准 / 宽大** 三档尺寸预设，**亚克力毛玻璃 / 磨砂玻璃 / 极简纯色** 三种视觉样式与 `55%–100%` 不透明度调节，弹窗内点击「发送测试通知」即时预览。

### 4. 悬停迷你音乐控件 & 双语滚动桌面歌词
- **SMTC 通用媒体适配**：悬停已贴边的音乐软件书签（网易云等）即可弹出玻璃态迷你播放卡片（与名称气泡及 `HoverClassic` 自动互斥，不重叠穿帮），支持封面主色光晕与 **WASAPI 单应用滚轮调音**。
- **高度可定制双语桌面歌词**：支持 **双行双语翻译歌词**、多维时长精准匹配与候选词源切换、本地 `.lrc` 绑定与磁盘持久化缓存；开放自定义字号、宽度、文字/描边色、时间轴偏移（`±10s`），超长歌词自动平滑水平滚动，解锁态右键直达快捷菜单。

### 5. 高效工作台、准星取窗与中英双语个性化中心
- **主界面「全局偏好与控制」全面统一**：书签设置、桌面双击控制、置顶窗口高亮、桌面消息通知区、开机自动启动（可选注册表或任务计划最高权限）、隐藏系统托盘（DPAPI 加密保护 + 忘记密码安全重置 + 防闪烁手动重试）、全屏自动隐藏均采用「左点进详情 + 右统一开关」布局。
- **内置 HarmonyOS Sans SC 全栈字体 & 中英双语切换**：个性化中心支持 **简体中文 / English** 免重启实时切换，支持深色 / 浅色 / 跟随系统、自定义强调色与亚克力/云母/纯色材质。
- **可视化准星取窗 & 搜索/场景预设**：右侧工作台配备**十字准星取窗器**（自动识别同进程多窗口的类名与标题）、**实时搜索与筛选标签**、**工作/游戏多场景预设一键切换**及失效离线规则一键清理。

### 6. 置顶高亮、四层防丢失看门狗与在线自更新
- **32 位鼠标穿透置顶描边**：一键钉住任意窗口，自定义颜色、粗细、圆角与不透明度。
- **四层异常防护**：实时运行态快照（`RuntimeStateStore`）+ 双端纯 Win32 还原引擎（`WindowRestoreHelper`）+ 根目录外部阻塞看门狗（`EdgeStudio.exe`）+ 启动自愈。
- **应用内在线更新**：支持官方直连与国内加速镜像、强制 **SHA-256 校验**、原子替换与失败自动回滚。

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
├── docs/images/                         # README 功能视觉展示图
├── src/
│   ├── EdgeStudio.csproj                # .NET 10 + Windows App SDK 1.8 工程文件（唯一版本号源 SSOT）
│   ├── build.ps1                        # 本机一键编译生成 app\ 与根目录看门狗 EdgeStudio.exe
│   ├── package.ps1                      # 一键打包零依赖全自包含免安装 ZIP 并输出 SHA-256
│   ├── sync-version.ps1                 # 版本号同步与文档一致性自检脚本
│   ├── GdiFontProvider.cs               # 内置 HarmonyOS Sans SC 双管线字体加载与缓存
│   ├── EdgeHideController.cs            # 四向贴边状态机、弹窗随动置顶、自适应退避与全屏防误判
│   ├── EdgeBookmarkManager.cs           # 分层透明书签、MiniDock/光丝双形态引擎与跨边拖拽
│   ├── SystemTrayManager.cs             # Win10/Win11 零注入托盘枚举、GUID 识别与自动反闪烁保护
│   ├── Win11TrayEnumerator.cs           # Win11 22H2+ 原生 VTable IUIAutomation 枚举
│   ├── TrayIconActionService.cs         # 左键唤窗、跨系统原生右键菜单代理与越界钳位
│   ├── MessageNotificationWatcher.cs    # 微信 4.0 / QQNT 零注入后台消息监听与缓存退避
│   ├── NotificationToastOverlay.cs      # 2x 超采样抗锯齿桌面通知卡片与多材质渲染
│   ├── MediaControlService.cs           # SMTC 通用媒体会话监听与控制
│   ├── MediaMiniPlayerOverlay.cs        # 书签悬停迷你播放器与封面主色光晕
│   ├── DesktopLyricOverlay.cs           # 独立无焦点穿透桌面歌词条
│   ├── RuntimeStateStore.cs             # 实时运行态快照原子落盘
│   ├── WindowRestoreHelper.cs           # 双端纯 Win32/VTable 共享窗口与托盘还原引擎
│   ├── Launcher/Launcher.cs             # 外层轻量启动器兼内核阻塞看门狗
│   ├── MainWindow.xaml(.cs)             # 主工作台与统一外置开关偏好中心
│   ├── TrayFlyoutWindow.xaml(.cs)       # 紧凑分区托盘右键控制中心
│   ├── SecondaryTrayFlyout.xaml(.cs)    # 二级托盘区（隐身托盘收纳盒）浮窗
│   ├── NativeTrayIcon.cs                # 1:1 DPI 锐利托盘图标与后台状态指示灯
│   ├── ThemeManager.cs                  # 深浅双主题、强调色与弹窗按钮防闪烁管理
│   ├── UpdateService.cs / UpdateDialog  # GitHub Releases 检测、加速镜像与 SHA-256 校验更新
│   ├── UIEffects/                       # MD3 表面、交互动效、芯片布局采样与统一设置组件库
│   └── Assets/                          # 品牌 3D 磨砂玻璃插画与内置 HarmonyOS Sans SC 字体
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

# 2. 打包零依赖全自包含免安装发布版（自动输出至 .\release\EdgeStudio_v3.8.0_win-x64_portable.zip）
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
