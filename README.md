# EdgeStudio · 现代极简桌面窗口贴边隐藏与托盘管理工作台

<p align="left">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/Price-%E6%B0%B8%E4%B9%85%E5%85%8D%E8%B4%B9-10B981?style=flat-square" alt="Free" />
</p>

**EdgeStudio** 是一款基于原生 **WinUI 3** 与 **Win32 底层互操作** 构建的现代极简桌面效率工具。支持将任意应用程序（如微信、Steam 好友/游戏列表、音乐播放器、浏览器参考窗等）收纳至屏幕 **左 / 右 / 上 / 下边缘** 丝滑呼出与自动隐藏（支持边缘书签、主色智能取色与浅/深色主题个性化），同时提供 **单窗口穿透高亮置顶**、**全屏游戏沉浸全隐** 以及 **零注入防误报的系统托盘图标深度隐藏** 功能。

> [!IMPORTANT]
> **免费声明与防盗卖提示**：本软件由作者 **[1inkup](https://space.bilibili.com/482191845)** 独立开发并**永久完全免费开源分享**，未授权任何网店、个人或平台收费售卖、付费代装或捆绑引流。若你通过闲鱼、淘宝、拼多多等渠道付费购得本软件，请直接截取软件内置声明界面申请**全额仅退款**并举报卖家！

- **[下载最新版 v3.3.0](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)**  |  **[查看完整更新日志 (CHANGELOG)](./CHANGELOG.md)**

---

## 📥 快速下载与运行（免安装 · 开箱即用）

普通用户**无需编译源码，也无需安装任何 `.NET` 运行库**：

1. 前往本仓库右侧 **[Releases 页面](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)** 下载最新免安装压缩包 **`EdgeStudio_v3.3.0_win-x64_portable.zip`**；
2. 将压缩包**完整解压**到任意文件夹（请勿直接在压缩软件预览窗口内双击）；
3. 双击运行 **`EdgeStudio.exe`** 即可打开主工作台（支持 64 位 Windows 10 `1809+` 及 Windows 11）。

---

## ✨ 核心功能亮点

### 1. 任意窗口左 / 右 / 上 / 下四边丝滑贴边 & 边缘书签
- **扁平化一站式管理列表**：主界面右侧统一展示当前运行窗口（并自动收折未运行的已开启规则），每行提供「删除规则（带确认）」「置顶」「任务栏+托盘一键隐身」「独立配置」「贴边总开关」5 列对齐控制。
- **贴边隐藏边缘书签**：窗口收纳后自动在屏幕边缘生成抗锯齿分层书签（默认**与窗口顶端/左端对齐**，同边多窗自动顺延防重叠），支持悬停防误触延迟、仅左键点击唤出或混合模式。
- **智能主色提取与对比度兜底**：自动提取软件图标主色调柔和着色于书签，并按 WCAG 2.1 自动匹配深浅高对比文字；支持「柔和全底色 / 主题底色+主色边条」、尺寸预设、圆角、透明度与竖排定制（支持全局默认 + 单软件独立覆盖）。
- **位置与尺寸记忆 & 子弹层守护**：自动记忆贴边方向、偏移与宽高；针对微信 4.0（`Weixin.exe`）、Qt 等弹出表情面板/多级右键菜单保持 Z-Order 最前端不遮挡。

### 2. 软件及书签个性化中心（Win10 & Win11 双系统适配）
- 支持 **跟随系统 / 浅色 / 深色主题**、跟随系统或自定义 **全局强调色**、以及 **亚克力 (Acrylic) / 云母 (Mica · Win11 专属，Win10 自动降级) / 纯色** 与面板不透明度实时热切换。
- 主界面左侧与托盘右键 Bento 面板同步支持任意设置项 `★` 星标收藏置顶。

### 3. 单窗口「钉在最前端」与 32 位抗锯齿穿透描边
- 一键将任意活动窗口固定钉在屏幕最前层（支持按钮或全局热键切换）。
- 基于原生 `UpdateLayeredWindow` 预乘 ARGB 渲染**100% 鼠标点击穿透**的实时跟随高亮边框，支持 6 款预设色卡 / `#RRGGBB` 自定义色值、粗细（`1~8px`）、圆角（`0~20px`）与不透明度调节，兼容 Windows 10 与 Windows 11。

### 4. 任务栏 + 托盘图标一键隐身与「深度隐藏」（支持 Win10 & Win11）
- **全面适配 Windows 10 与 Windows 11**：运行时自动路由底层枚举引擎，在 Win10（`ToolbarWindow32`）与 **Win11 22H2+ 新版 XAML 任务栏/折叠区**下均可稳定识别并隐藏第三方托盘图标（不向 `explorer.exe` 注入 DLL、不写远程内存）。
- **多维度图标隐身**：列表行内一键同步隐藏/恢复目标软件的 **Windows 任务栏图标** 与 **系统托盘图标**，也可在单软件「配置」或托盘管理面板微调；托盘管理弹窗内置 **「一键恢复全部」**。
- **视觉彻底抹除 & 无痕保护**：自动扫描右下角任务栏外显区与「显示隐藏图标」折叠框；支持 **简单密码 / PIN** 或 **3×3 九宫格手势** 保护，退出程序自动无损还原。
- **零注入低敏架构**：不向 `explorer.exe` 注入 DLL、不写入远程进程内存、不安装全局消息钩子，通过微软公开接口 `Shell_NotifyIconW(NIM_MODIFY, NIS_HIDDEN)` 切换状态。

### 5. 全屏游戏沉浸全隐 & 桌面空白双击快捷操控
- **全屏游戏零干扰**：开启「全屏游戏/视频时全部隐藏」后，检测到无边框全屏游戏或全屏视频时自动彻底隐藏同屏贴边窗口、边缘书签与系统任务栏，切出瞬时恢复。
- **桌面空白处双击**：支持双击桌面壁纸空白处一键唤出/收起贴边软件（基于桌面 `SysListView32` 选中态检测，双击桌面图标绝不误触）。

### 6. 应用内自动检测更新与一键在线升级
- **静默感知 & 一键更新**：启动后每 24 小时后台静默检查一次 GitHub Releases 新版（也可点击主界面顶部版本徽章手动检测），弹窗内直接展示更新日志、下载进度与实时网速。
- **镜像加速 & 安全回滚**：支持 **GitHub 直连** 与 **国内加速镜像** 切换，强制校验 **SHA-256** 完整性；升级前自动无损还原贴边窗口与托盘图标，替换失败自动回滚旧版且个人配置（`%LocalAppData%\EdgeStudio\config.json`）零丢失。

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
| **唤出 / 隐藏 EdgeStudio 主界面** | `Ctrl + Alt + E` | 双向切换主界面显示：隐藏/非前台时唤醒置前，已在前台时隐藏回后台 |
| **暂停 / 恢复贴边隐藏引擎** | *未默认绑定* | 可按需自行录制组合键 |

---

## 🛠️ 仓库结构与源码构建

```text
EdgeStudio/
├── src/
│   ├── EdgeStudio.csproj            # .NET 10 + Windows App SDK 1.8 工程配置
│   ├── build.ps1                    # 本地快速编译脚本
│   ├── package.ps1                  # 一键生成全自包含免安装发布 ZIP 脚本
│   ├── sync-version.ps1             # 单一版本号源（SSOT）联动与文档一致性自检脚本
│   ├── RuntimeStateStore.cs         # 实时运行态快照原子落盘（C# 5 双端共享）
│   ├── WindowRestoreHelper.cs       # 纯 Win32/VTable 共享窗口、任务栏与托盘还原引擎
│   ├── Launcher/Launcher.cs         # 外层轻量原生启动器与外部防丢失看门狗
│   ├── EdgeHideController.cs        # 贴边状态机、四向全隐、置顶守护、独立任务栏隐藏与 Z-Order 引擎
│   ├── EdgeBookmarkManager.cs       # 原生分层透明书签窗体、GDI+ 抗锯齿绘制与多窗防重叠排布
│   ├── AppIconColorExtractor.cs     # 软件图标像素提取、主色调聚类与 WCAG 对比度兜底
│   ├── ThemeManager.cs              # 跟随系统/浅/深色主题、全局强调色与 Acrylic/Mica 适配
│   ├── SystemTrayManager.cs         # 零注入第三方系统托盘图标枚举与 NIS_HIDDEN 深度隐藏引擎
│   ├── PinnedBorderOverlayManager.cs# 32 位预乘 ARGB 穿透描边覆盖窗渲染
│   ├── DesktopDoubleClickWatcher.cs # 桌面空白双击检测与桌面图标防误触
│   ├── MainWindow.xaml(.cs)         # 单列表工作台界面与个性化控制中心
│   ├── TrayFlyoutWindow.xaml(.cs)   # 任务栏托盘右键毛玻璃 Bento 控制面板
│   ├── UpdateService.cs             # GitHub Releases 检测、SHA-256 校验与原地自更新引擎
│   ├── UpdateDialog.cs              # 软件内检查更新与下载安装弹窗
│   ├── UIEffects/                   # MD3 超椭圆表面、泊松圆盘粒子场与统一设置组件库
│   ├── Assets/                      # 品牌 3D 磨砂玻璃插画资源
│   └── ...                          # 个性化弹窗、无痕验证、全局热键与原生 Win32 互操作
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

# 2. 打包零依赖全自包含免安装发布版（自动联动版本号并输出至 .\release\EdgeStudio_v3.3.0_win-x64_portable.zip）
powershell -ExecutionPolicy Bypass -File .\src\package.ps1

# 3. 校验全仓库版本号与文档一致性（发版升版只需修改 src\EdgeStudio.csproj 中的 <Version>）
powershell -ExecutionPolicy Bypass -File .\src\sync-version.ps1 -CheckOnly
```

> **隐私安全设计**：个人规则、收藏顺序与密码哈希仅保存在系统本地 `%LocalAppData%\EdgeStudio\config.json` 并绑定本机硬件 `MachineGuid`，工程目录与打包产物内绝不残留任何个人配置。

---

## 👤 作者与反馈

- **作者**：`1inkup`
- **哔哩哔哩主页**：[https://space.bilibili.com/482191845](https://space.bilibili.com/482191845)
- 如果这个小工具帮你的桌面变得更清爽高效，欢迎点亮右上角 **⭐ Star**，也欢迎前往 B 站关注支持！
