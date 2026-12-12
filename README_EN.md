<div align="center">

<img src="./src/Assets/brand_hero_3d.png" alt="EdgeStudio Hero" width="168" />

# EdgeStudio

**A minimalist native WinUI 3 desktop utility for 4-edge auto-hide window docking, floating bookmarks, always-on-top highlights, and zero-injection system tray management on Windows 10 & 11.**

<p>
  <a href="./README.md">简体中文</a> · <strong>English</strong>
</p>

<p>
  <img src="https://img.shields.io/badge/Version-v3.5.1-2563EB?style=flat-square" alt="Version" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/License-MIT%20(100%25%20Free)-10B981?style=flat-square" alt="Free" />
</p>

<p>
  <a href="https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest"><strong>📥 Download Latest v3.5.1</strong></a>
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
      <img src="./docs/images/feature-edge-dock.png" alt="4-Edge Docking, MiniDock Capsules & Always-on-Top Highlight" />
      <br />
      <sub><strong>4-Edge Auto-Hide Docking · MiniDock & Luminous Thread Bookmarks · Click-Through Pin Border</strong></sub>
    </td>
    <td width="50%" align="center">
      <img src="./docs/images/feature-tray-hub.png" alt="Secondary Tray Vault & Compact Zero-Scroll Control Center" />
      <br />
      <sub><strong>Secondary Tray Vault · Zero-Scroll Tray Control Center · Resident Status Indicator</strong></sub>
    </td>
  </tr>
</table>

---

## 📥 Quick Start (Portable · Zero Dependencies)

No compilation or external `.NET` / Windows App SDK runtime installation is required:

1. Download **`EdgeStudio_v3.5.1_win-x64_portable.zip`** from the **[Releases page](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)**;
2. **Extract the entire archive** to a non-temporary folder;
3. Double-click **`EdgeStudio.exe`** to launch (supports 64-bit Windows 10 `1809+` and Windows 11).

---

## ✨ Key Features

### 1. 4-Edge Auto-Hide Docking & Dual-Form Edge Bookmarks
- **Flicker-Free Atomic Hide & Cold-Start Edge Anchoring**: Combines single atomic `SetWindowPos`, hide-before-attribute-sync `SW_HIDE`, DWM transition suppression, and a `200ms` cooldown lock to eliminate focus-loss flicker; intercepts `EVENT_OBJECT_SHOW` on the very first frame with on-demand `3s` launch anchoring (preserving Splash dimensions and releasing immediately on drag).
- **Dual-Form GDI+ Layered Renderer**: Choose between **MiniDock** (compact stacked icon/label capsule cluster, default) and **Luminous Thread** (`3px` sleek edge indicator with `14px` invisible hit target). Supports automatic app accent color extraction with WCAG 2.1 contrast adjustment, `25%–100%` opacity, and a live `260px` interactive preview stage.
- **Persistent Slots & Frictionless Interaction**: Minimizing, maximizing, or closing an app to the tray keeps its slot intact in MiniDock. Supports click-to-lock + auto-hide on focus loss, middle/right-click pin-to-compare, custom 32bpp rounded context menus, **`Ctrl + Drag`** cross-edge magnetic snapping, **`Shift + Drag`** slot reordering, mouse-wheel switching, side-button peek, and customizable **`Alt + 1~0`** slot hotkeys.
- **Multi-Process Deduplication & Auxiliary Popup Guard**: Prevents duplicate slots for multi-process apps, elevates same-process secondary windows/popups (image viewers, emoji pickers, nested menus) above pinned main windows, and enforces `HWND_TOPMOST` Z-Order across focus changes and browser maximizations.
- **Multi-Form Window Size Memory**: Automatically distinguishes fixed-size login/dialog windows from resizable main windows even when they share the same window class (such as WeChat 4.0), keeping fixed dialogs unstretched while independently saving and restoring main window dimensions.
- **Smart Fullscreen Detection**: Automatically hides docked windows, bookmarks, and system taskbars during borderless fullscreen games/videos while accurately excluding normal maximized browsers (e.g., Chrome, even with auto-hide taskbar enabled).

### 2. Secondary Tray Vault & Zero-Injection Tray Deep Hide (Win10 & Win11)
- **Zero-Injection Architecture**: No DLL injection into `explorer.exe` and no remote memory writes. Automatically routes between Windows 10 (`ToolbarWindow32`) and **Windows 11 22H2+ native VTable `IUIAutomation`**, using **100% read-only `Shell_NotifyIconGetRect`** probing (compatible with **MyDockFinder** and third-party docks with zero ghost icons) and toggling visibility strictly via `Shell_NotifyIconW(NIM_MODIFY, NIS_HIDDEN)` (supporting dynamic-HWND `uID` / MFC / elevated apps such as `MSIAfterburner` / `RTSS`, real `UID` passthrough for `NIF_GUID`, and `TaskbarCreated` auto-rehide on shell restart).
- **Zero-Latency Tray Trigger State Machine**:
  - **Left-Click** EdgeStudio tray icon: instantly toggles the **Secondary Tray Vault** (automatically falls back to opening the main workspace when 0 icons are hidden);
  - **Double-Click**: immediately closes the vault and brings the main workspace to front;
  - **Right-Click**: opens the compact zero-scroll **Tray Control Center**.
- **Cross-OS Native Context Menu Proxy**:
  - **Left-Click hidden icon**: directly restores and focuses the app window with zero taskbar flicker;
  - **Right-Click hidden icon**: on Windows 10, forwards native `TRAYDATA` callback messages in-place; on Windows 11 22H2+, briefly unhides the single icon, locates it via VTable `IUIAutomation`, triggers the native context menu via `SendInput`, and quietly rehides it `300ms` after the menu closes; automatically falls back to temporary single-icon release (auto-rehiding 5s after leaving the taskbar) for overflow or elevated apps;
  - **Middle-Click / `Shift + Right-Click`**: opens a quick management menu (Open / Temporary Release / Permanently Unhide / Terminate), plus a one-click **Release All / Rehide All** toggle.
- **Privacy Lock & Resident Health Badge**: Protect hidden icons with a **Password / PIN** or **3×3 Gesture Pattern** (zero icon leakage before verification). Optional **Resident Monitor** overlays a green dot when all configured apps are running, or an amber dot with dimmed one-click relaunch slots when any app exits.

### 3. Compact Zero-Scroll Tray Control Center
- A crisp `344px` zero-scroll flyout matching the main workspace design tokens: brand status header + theme shortcut, 4-tile quick action bar (Toggle Slide, Pause/Resume Engine, Restore All, Workspace), embedded 6-slot hidden tray micro-dock (privacy-masked when locked), 3 single-control settings rows, and bottom Hotkeys / Exit & Restore actions.

### 4. Always-on-Top Click-Through Highlight, Watchdog & In-App Self-Update
- **32-bit Premultiplied ARGB Pin Border**: Pin any window on top with a 100% click-through customizable highlight border (color, thickness, corner radius, opacity).
- **4-Layer Crash-Proof Watchdog**: Atomic runtime snapshots (`RuntimeStateStore`), shared Win32/VTable restoration engine (`WindowRestoreHelper`), external kernel-wait watchdog (`EdgeStudio.exe`), and startup self-healing ensure all hidden windows and tray icons are restored in milliseconds even after a force-kill or crash.
- **In-App Self-Updater**: Silent 24h GitHub Releases check, direct/mirror download switch, mandatory **SHA-256 verification**, atomic replacement, and automatic rollback on error.
- **Fullscreen Passthrough Slot Hotkeys & Smart Multi-Pin Placement**: Dedicated dual-modifier `1~0` hotkeys pop a single target window over borderless fullscreen apps (tap-to-lock / hold-to-peek), while multi-pin comparison automatically arranges windows without overlap.

### 5. WeChat / QQ Desktop Notification Hub & Dynamic Island Media Widget
- **WeChat / QQ Desktop Notification Hub**: Zero-injection native VTable `IUIAutomation` background watcher for WeChat 4.0 and QQNT, rendering crisp 32bpp glassmorphic toast cards at any screen corner (`WS_EX_NOACTIVATE` zero focus steal, custom margins to avoid desktop clocks, privacy mode, fullscreen DND, click-to-summon & right-click dismiss).
- **Bookmark-Hover Media Mini-Player & Desktop Lyrics**: Hovering docked music bookmarks reveals a 32bpp mini-player with SMTC album-art ambient glow, per-app WASAPI wheel volume HUD, and click-through dual-source desktop lyrics.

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
| **Quick Slot Switch (1–0)** | `Alt + 1~0` *(optional)* | Tap to toggle top 10 docked apps; hold `220ms` to peek |
| **Toggle Secondary Tray Vault** | *Unbound* | Optional hotkey to summon the hidden tray vault anywhere |
| **Pause / Resume Engine** | *Unbound* | Optional hotkey to pause or resume edge docking |

---

## 🛠️ Build from Source

- **Requirements**: Windows 10 (`1809+`) or Windows 11 (x64), [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# 1. Local build to .\app and root watchdog EdgeStudio.exe
powershell -ExecutionPolicy Bypass -File .\src\build.ps1

# 2. Build zero-dependency portable release ZIP (.\release\EdgeStudio_v3.4.8_win-x64_portable.zip)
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
