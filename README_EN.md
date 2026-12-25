<div align="center">

<img src="./src/Assets/brand_hero_3d.png" alt="EdgeStudio Hero" width="168" />

# EdgeStudio

**A clean, lightweight native WinUI 3 utility for 4-edge auto-hide docking, layered bookmarks, zero-injection tray hiding, crisp message toasts, and hover media controls on Windows 10 & 11.**

<p>
  <a href="./README.md">简体中文</a> · <strong>English</strong>
</p>

<p>
  <img src="https://img.shields.io/badge/Version-v3.8.0-2563EB?style=flat-square" alt="Version" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/License-MIT%20(100%25%20Free)-10B981?style=flat-square" alt="Free" />
</p>

<p>
  <a href="https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest"><strong>📥 Download Latest v3.8.0</strong></a>
  &nbsp;·&nbsp;
  <a href="./CHANGELOG.md"><strong>📋 Changelog</strong></a>
  &nbsp;·&nbsp;
  <a href="./README.md"><strong>🇨🇳 简体中文文档</strong></a>
</p>

</div>

---

> [!IMPORTANT]
> **100% Free & Open Source**: EdgeStudio is independently developed by **[1inkup](https://space.bilibili.com/482191845)** and shared permanently free of charge under the MIT License. Reselling or paid repackaging on third-party marketplaces is strictly unauthorized.

---

## 🖼️ Visual Overview

<table>
  <tr>
    <td width="50%" align="center">
      <img src="./docs/images/feature-edge-dock.png" alt="4-Edge Docking, MiniDock Capsules & Click-Through Pin Border" />
      <br />
      <sub><strong>4-Edge Auto-Hide Docking · MiniDock & Luminous Thread Bookmarks · Click-Through Pin Border</strong></sub>
    </td>
    <td width="50%" align="center">
      <img src="./docs/images/feature-tray-hub.png" alt="Secondary Tray Vault & Compact Tray Control Center" />
      <br />
      <sub><strong>Secondary Tray Vault · Compact Tray Control Center · Resident Status Indicator</strong></sub>
    </td>
  </tr>
</table>

---

## 💡 Why EdgeStudio?

- **Zero-Injection & AV-Friendly**: No DLL injection into `explorer.exe` or target processes, no remote memory writes, and **zero global hooks by default** (an optional low-level mouse hook `WH_MOUSE_LL` is mounted strictly on-demand when Desktop Double-Click is enabled and unloaded immediately when turned off).
- **Truly Portable & Backup-Ready**: Ships self-contained with `.NET 10`, Windows App SDK 1.8, and embedded **HarmonyOS Sans SC** fonts. Supports true roaming portable mode (`portable.flag` in root directory) plus sanitized JSON **Import / Export** without wiping rules across PCs.
- **Seamless Admin Takeover & Bilingual UI**: Built-in **简体中文 / English** live UI language switcher, one-click **Restart as Administrator**, and optional **Windows Task Scheduler elevated silent auto-start** (zero UAC prompts at sign-in).
- **Lightweight Background Footprint**: Tuned with adaptive polling backoff, target window caching, and conservative Workstation GC—steady idle usage around **`60 MB` working set** and **`~0.13%` CPU**.
- **Crash-Proof Watchdog**: Atomic snapshots plus an external kernel-wait watchdog automatically restore every hidden window and tray icon within milliseconds even after a force-kill or crash.

---

## 📥 Quick Start (Portable · 3 Steps)

1. Download **`EdgeStudio_v3.8.0_win-x64_portable.zip`** from the **[Releases page](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)**;
2. **Extract the entire archive** to a non-temporary folder (do not launch directly inside an archive viewer);
3. Double-click **`EdgeStudio.exe`** and toggle on any app in the workspace list to dock it to the screen edge (64-bit Windows 10 `1809+` and Windows 11).

---

## ✨ Key Features

### 1. 4-Edge Auto-Hide Docking & Dual-Form Bookmarks
- **Two Clean Styles**: **MiniDock** (compact stacked capsule cluster, default; icon only / icon + label / label only) and **Luminous Thread** (edge sliver / expanded list), with automatic app accent color extraction, `25%–100%` opacity, and a live preview stage.
- **Flexible Triggers**: **Click Auto-Hide**, **Hover Classic** (configurable delay), and **Edge Bump**, plus **`Ctrl + Drag`** cross-edge snapping, **`Shift + Drag`** slot reordering, wheel switching, and customizable **`Alt + 1~0`** slot hotkeys.
- **Multi-Form Size Memory & Popup Guard**: Separates fixed-size login dialogs from resizable main windows sharing the same class (e.g., WeChat 4.0), and keeps interactive popups/menus elevated above pinned main windows.
- **Smart Fullscreen Detection**: Auto-hides docked windows, bookmarks, and system taskbars during fullscreen games/videos while excluding normal maximized browsers.

### 2. Zero-Injection Tray Deep Hide & Secondary Tray Vault (Win10 & Win11)
- **Cross-OS Native Routing**: Supports Windows 10 (`ToolbarWindow32`, including `NIF_GUID` icon reading) and **Windows 11 22H2+ native VTable `IUIAutomation`**, compatible with **MyDockFinder** with zero ghost icons.
- **Automatic Anti-Flicker Protection**: Detects apps that periodically reset their own tray visibility (e.g., hardware monitors like ThrottleStop), automatically stops repeated hiding, and clearly labels them in the dialog.
- **1:1 DPI-Sharp Tray Icon & Health Badge**: Renders EdgeStudio's own tray icon at exact taskbar DPI pixel alignment (`16×16` at 100% DPI) with dynamic rebuild on DPI / Explorer restart, plus optional green/amber resident monitoring dots.
- **Privacy Lock & One-Click Restore**: Protect hidden icons with a **Password / PIN** or **3×3 Gesture Pattern**. The right-click **Restore All** action cleanly restores all docked windows, taskbar icons, and hidden tray icons while keeping your saved rules intact.

### 3. WeChat / QQ Desktop Notification Hub
- **Zero-Injection Background Watcher**: Native VTable `IUIAutomation` listener for WeChat 4.0 and QQNT with muted-group filtering, `@me` override, per-sender blacklist, and zero focus steal (`WS_EX_NOACTIVATE`).
- **2× Supersampled Anti-Aliased Rendering**: Grayscale AA with exact `2×2` premultiplied BGRA box filtering keeps CJK/English text, timestamps, and unread badges razor-sharp with no halos or dark fringes.
- **Customizable Size & Material**: Choose **Compact / Standard / Large** sizes, **Acrylic / Frosted / Solid** card styles, and `55%–100%` opacity with instant preview via **Send Test Notification**.

### 4. Hover Media Mini-Player & Desktop Lyrics
- **Universal SMTC Support**: Hovering docked music bookmarks reveals a glassmorphic mini-player (automatically suppressed against name bubbles and `HoverClassic` popups) with album-art ambient glow and per-app WASAPI wheel volume control.
- **Click-Through Desktop Lyrics**: Optional floating lyrics strip that auto-hides in fullscreen and can be repositioned when unlocked.

### 5. Unified Workspace & Clean Tray Control Center
- **Consistent First-Level Switches**: Edge Bookmark (linked to global engine pause/resume), Desktop Double-Click, Pin Border Highlight, Notification Hub, Auto-Start, Tray Deep Hide, and Fullscreen Auto-Hide share a unified "click label for details + right toggle switch" layout with grouped cards and generous scrollbar clearance.
- **Polished Typography & Dialogs**: Embedded **HarmonyOS Sans SC** across WinUI 3 and GDI+ surfaces, light/dark/system themes, unified `SecondarySoftButtonStyle` dialog actions, and zero focus-flicker primary buttons.
- **Clearer App List Controls**: Grouped action icons (delete / pin / hide taskbar) sit inside bordered subtle containers with improved contrast for offline apps and beginner-friendly Chinese tooltips.

### 6. Pin Borders, 4-Layer Watchdog & In-App Self-Update
- **Click-Through Highlight Border**: Pin any window on top with customizable color, thickness, corner radius, and opacity.
- **4-Layer Crash-Proof Watchdog**: Atomic snapshots (`RuntimeStateStore`), shared Win32/VTable restoration engine (`WindowRestoreHelper`), external kernel-wait watchdog (`EdgeStudio.exe`), and startup self-healing.
- **In-App Updater**: GitHub Releases check with direct/mirror switch, mandatory **SHA-256 verification**, atomic replacement, and automatic rollback.

---

## ⌨️ Default Global Hotkeys

All hotkeys can be customized or cleared in **Hotkey Settings**:

| Action | Default Hotkey | Description |
| :--- | :---: | :--- |
| **Toggle Docked Windows** | `Alt + S` | Slide all docked windows in or out |
| **Bind / Unbind Window Under Cursor** | `Ctrl + Alt + B` | Quickly add or remove the hovered app from docking rules |
| **Pin / Unpin Window Always-on-Top** | `Ctrl + Alt + T` | Toggle always-on-top + highlight border for the hovered window |
| **Toggle Tray Deep Hide** | `Ctrl + Alt + H` | Hide or restore all selected system tray icons |
| **Show / Hide EdgeStudio Workspace** | `Ctrl + Alt + E` | Toggle main window visibility (syncs EdgeStudio's own tray icon) |
| **Quick Slot Switch (1–0)** | `Alt + 1~0` *(optional)* | Tap to toggle top 10 docked apps; hold to peek |
| **Toggle Secondary Tray Vault** | *Unbound* | Optional hotkey to summon the hidden tray vault anywhere |
| **Pause / Resume Engine** | *Unbound* | Optional hotkey to pause or resume edge docking |

---

## 🛠️ Build from Source

- **Requirements**: Windows 10 (`1809+`) or Windows 11 (x64), [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# 1. Local build to .\app and root watchdog EdgeStudio.exe
powershell -ExecutionPolicy Bypass -File .\src\build.ps1

# 2. Build zero-dependency portable release ZIP (.\release\EdgeStudio_v3.8.0_win-x64_portable.zip)
powershell -ExecutionPolicy Bypass -File .\src\package.ps1

# 3. Verify Single Source of Truth (SSOT) version & docs consistency
powershell -ExecutionPolicy Bypass -File .\src\sync-version.ps1 -CheckOnly
```

> **Privacy by Design**: Personal rules, paths, and PBKDF2-SHA256 secret hashes are stored strictly in `%LocalAppData%\EdgeStudio\config.json` bound to the local `MachineGuid`. No user data is ever bundled into the repository or portable packages.

---

## 👤 Author & Support

- **Author**: `1inkup`
- **Bilibili**: [https://space.bilibili.com/482191845](https://space.bilibili.com/482191845)
- If EdgeStudio helps keep your Windows desktop clean and focused, please consider giving it a **⭐ Star**!
