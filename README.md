# EdgeStudio · 现代极简桌面窗口贴边隐藏与托盘管理工作台

<p align="left">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/Price-%E6%B0%B8%E4%B9%85%E5%85%8D%E8%B4%B9-10B981?style=flat-square" alt="Free" />
</p>

**EdgeStudio**（内部代号 `SteamEdgeHide`）是一款基于原生 **WinUI 3** 与 **Win32 底层互操作** 构建的现代极简桌面效率工具。支持将任意应用程序（如微信、Steam 好友/游戏列表、音乐播放器、浏览器参考窗等）收纳至屏幕 **左 / 右 / 上边缘** 丝滑呼出与自动隐藏，同时提供 **单窗口穿透高亮置顶**、**全屏游戏沉浸全隐** 以及 **零注入防误报的系统托盘图标深度隐藏** 功能。

> [!IMPORTANT]
> **免费声明与防盗卖提示**：本软件由作者 **[1inkup](https://space.bilibili.com/482191845)** 独立开发并**永久完全免费开源分享**，未授权任何网店、个人或平台收费售卖、付费代装或捆绑引流。若你通过闲鱼、淘宝、拼多多等渠道付费购得本软件，请直接截取软件内置声明界面申请**全额仅退款**并举报卖家！

---

## 📥 快速下载与运行（免安装 · 开箱即用）

普通用户**无需编译源码，也无需安装任何 `.NET` 运行库**：

1. 前往本仓库右侧 **[Releases 页面](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)** 下载最新免安装压缩包 **`EdgeStudio_v3.0.0_win-x64_portable.zip`**；
2. 将压缩包**完整解压**到任意文件夹（请勿直接在压缩软件预览窗口内双击）；
3. 双击运行 **`SteamEdgeHide.exe`** 即可打开主工作台（支持 64 位 Windows 10 `1809+` 及 Windows 11）。

---

## ✨ 核心功能亮点

### 1. 任意窗口左 / 右 / 上三边丝滑自动隐藏
- **即点即藏**：在主界面点击「浏览选择软件」（支持 `.exe` 与 `.lnk` 快捷方式），或在「活动桌面窗口」列表一键点击 **`+ 贴边`** 即可立即收纳窗口；也支持将已绑定窗口直接拖拽吸附至屏幕左/右/上边缘。
- **位置与尺寸记忆**：自动记忆每个软件的贴边方向、侧向偏移与窗口宽高，软件重启或电脑开机后自动归位待命。
- **子弹层 Z-Order 智能守护**：针对微信 4.0（`Weixin.exe`）、Qt、DirectUI、Chromium 等软件内部弹出的表情面板与多级右键菜单，自动保持浮层位于贴边主窗口最前方，绝不出现子窗口被主窗口反向遮挡的问题。
- **全局与单软件间距控制**：支持统一调节展开边缘留白间距（`0~300px`）与收起露边触发条宽度（`2~60px`），也支持为单个软件独立定制参数或隐藏任务栏图标。

### 2. 单窗口「钉在最前端」与 32 位抗锯齿穿透描边
- 一键将任意活动窗口固定钉在屏幕最前层（支持按钮或全局热键切换）。
- 基于原生 `UpdateLayeredWindow` 预乘 ARGB 渲染**100% 鼠标点击穿透**的实时跟随高亮边框，支持 6 款预设色卡 / `#RRGGBB` 自定义色值、粗细（`1~8px`）、圆角（`0~20px`）与不透明度调节，兼容 Windows 10 与 Windows 11。

### 3. 第三方系统托盘图标接管与「深度隐藏」
- **视觉彻底抹除**：自动扫描右下角任务栏外显区与「显示隐藏图标」折叠框中的第三方软件列表；勾选开启深度隐藏后，目标软件图标从任务栏与折叠框中**同时彻底消失且自动紧缩排版**，软件后台进程照常运行（本程序退出时自动无损还原）。
- **无痕恢复保护**：可选开启 **简单密码 / PIN** 或 **3×3 九宫格滑动连线手势** 验证（本地仅存储加盐 `PBKDF2-SHA256` 哈希，隐藏期间界面不暴露被隐藏软件名称）。
- **零注入低敏架构**：不向 `explorer.exe` 注入 DLL、不写入远程进程内存、不安装全局消息钩子，完全通过微软公开接口 `Shell_NotifyIconW(NIM_MODIFY, NIS_HIDDEN)` 切换状态，最大限度规避杀毒软件误报。

### 4. 全屏游戏沉浸全隐 & 桌面双击快捷操控
- **全屏游戏零干扰**：开启「全屏游戏/视频时全部隐藏」后，检测到无边框全屏游戏或全屏视频时自动彻底隐藏同屏贴边窗口露边与系统任务栏（`0px` 零露边），切出全屏瞬时恢复。
- **桌面空白处双击**：支持双击桌面壁纸空白处一键唤出/收起贴边软件（基于桌面 `SysListView32` 选中态检测，双击桌面图标绝不误触）。
- **毛玻璃托盘 Bento 面板 & 常用收藏**：右键任务栏托盘图标呼出无边框毛玻璃快捷控制中心，支持将常用设置点击 `★` 收藏置顶，主界面与托盘面板实时双向同步。

---

## ⌨️ 默认全局快捷键

所有快捷键均可在软件内 **「快捷键设置...」** 面板中自由按键录制修改，或按 `Backspace / Delete` 清除禁用：

| 功能动作 | 默认快捷键 | 说明 |
| :--- | :---: | :--- |
| **手动呼出 / 收起贴边窗口** | `Alt + S` | 一键呼出或收起鼠标指向/全部已贴边窗口 |
| **绑定 / 解绑鼠标指向窗口** | `Ctrl + Alt + B` | 将当前鼠标下方的软件快速加入或移出贴边规则 |
| **钉在最前端 / 取消置顶** | `Ctrl + Alt + T` | 切换当前鼠标下方窗口的全局置顶状态 |
| **隐藏 / 恢复选中托盘图标** | `Ctrl + Alt + H` | 一键切换已勾选第三方托盘软件的深度隐藏状态 |
| **显示 / 隐藏本程序托盘图标** | `Ctrl + Alt + S` | 隐藏自身托盘图标（隐藏后再次运行程序亦可唤起主界面） |
| **暂停 / 恢复贴边隐藏引擎** | *未默认绑定* | 可按需自行录制组合键 |

---

## 🛠️ 仓库结构与源码构建

```text
EdgeStudio/
├── src/
│   ├── SteamEdgeHide.csproj         # .NET 10 + Windows App SDK 1.8 工程配置
│   ├── build.ps1                    # 本地快速编译脚本
│   ├── package.ps1                  # 一键生成全自包含免安装发布 ZIP 脚本
│   ├── Launcher/Launcher.cs         # 外层轻量原生启动器
│   ├── EdgeHideController.cs        # 贴边状态机、全屏全隐、置顶守护与子弹层 Z-Order 引擎
│   ├── SystemTrayManager.cs         # 第三方系统托盘图标枚举与 NIS_HIDDEN 深度隐藏引擎
│   ├── PinnedBorderOverlayManager.cs# 32 位预乘 ARGB 穿透描边覆盖窗渲染
│   ├── DesktopDoubleClickWatcher.cs # 桌面空白双击检测与桌面图标防误触
│   ├── MainWindow.xaml(.cs)         # 主工作台界面
│   ├── TrayFlyoutWindow.xaml(.cs)   # 任务栏托盘右键毛玻璃 Bento 控制面板
│   └── ...                          # 偏好弹窗、无痕验证、全局热键与原生 Win32 互操作
├── LICENSE                          # MIT 开源许可与附加诚信声明
└── README.md                        # 项目说明文档
```

### 环境要求
- Windows 10 (1809+) 或 Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### 编译命令
```powershell
# 1. 本地编译并输出到 .\app 与根目录启动器
powershell -ExecutionPolicy Bypass -File .\src\build.ps1

# 2. 打包零依赖全自包含免安装发布版（输出至 .\release\EdgeStudio_v3.0.0_win-x64_portable.zip）
powershell -ExecutionPolicy Bypass -File .\src\package.ps1
```

> **隐私安全设计**：个人规则、收藏顺序与密码哈希仅保存在系统本地 `%LocalAppData%\EdgeStudio\config.json` 并绑定本机硬件 `MachineGuid`，工程目录与打包产物内绝不残留任何个人配置。

---

## 👤 作者与反馈

- **作者**：`1inkup`
- **哔哩哔哩主页**：[https://space.bilibili.com/482191845](https://space.bilibili.com/482191845)
- 如果这个小工具帮你的桌面变得更清爽高效，欢迎点亮右上角 **⭐ Star**，也欢迎前往 B 站关注支持！
