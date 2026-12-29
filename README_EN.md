<div align="center">

<img src="./src/Assets/brand_hero_3d.png" alt="EdgeStudio Logo" width="144" />

# EdgeStudio

**A clean, lightweight native WinUI 3 utility for 4-edge auto-hide docking, dual-form bookmarks, zero-injection tray hiding, 8-source message notifications, and hover media controls on Windows 10 & 11.**

<p>
  <a href="./README.md">简体中文</a> · <strong>English</strong>
</p>

<p>
  <img src="https://img.shields.io/badge/Version-v3.10.1-2563EB?style=flat-square" alt="Version" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-09090B?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-27272A?style=flat-square" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
  <a href="https://space.bilibili.com/482191845"><img src="https://img.shields.io/badge/Author-1inkup%20(Bilibili)-00AEEC?style=flat-square" alt="Bilibili" /></a>
  <img src="https://img.shields.io/badge/License-MIT%20(100%25%20Free)-10B981?style=flat-square" alt="Free" />
</p>

<p>
  <a href="https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest"><strong>📥 Download Latest v3.10.1</strong></a>
  &nbsp;·&nbsp;
  <a href="./CHANGELOG.md"><strong>📋 Changelog</strong></a>
  &nbsp;·&nbsp;
  <a href="./README.md"><strong>🇨🇳 简体中文文档</strong></a>
</p>

</div>

<p align="center">
  <img src="./docs/images/01-main-workspace.png" alt="EdgeStudio v3.9.0 Main Workspace Screenshot" width="100%" />
  <br />
  <sub><strong>EdgeStudio v3.9.0 Main Workspace</strong> · Symmetrical Dual Rails · Live Search & Filter · Crosshair Picker · Full-Stack Presets</sub>
</p>

---

> [!IMPORTANT]
> **100% Free & Open Source**: EdgeStudio is independently developed by **[1inkup](https://space.bilibili.com/482191845)** and shared permanently free of charge under the MIT License. Reselling or paid repackaging on third-party marketplaces is strictly unauthorized.

---

## 🔗 5 Cross-Feature Synergies in v3.9.0

Instead of disconnected mini-tools, **EdgeStudio v3.9.0** connects docking bookmarks, notification toasts, fullscreen DND, media/lyrics, tray hiding, and workspace presets into one cohesive workflow:

| Synergy | What You Get |
| :--- | :--- |
| **Notifications ↔ Bookmark Unread Badges** | Incoming messages across 8 IM apps light up a coral unread badge (`1`..`99+`) directly on the corresponding docked bookmark with hover summary (redacted in privacy mode). Clicking the toast summons the app into `ActiveLocked` quick-reply hold and clears the badge. |
| **Fullscreen DND ↔ Exit Digest Card** | Quietly counts missed messages and senders while you game or watch fullscreen video, then pushes a single summary card the moment you exit fullscreen to jump straight into notification history. |
| **Media / Lyrics ↔ Bookmark EQ & Quick Control** | Actively playing docked apps show a subtle emerald 3-bar equalizer badge. Right- or middle-clicking the `LRC` badge on the hover mini-player controls bilingual lyrics, `±0.5s` offset, sources, local `.lrc` binding, and lock state—even when lyrics are click-through locked. |
| **Secondary Tray Vault ↔ Edge Docking** | Middle-click or `Shift + Right-Click` any app icon in the Secondary Tray Vault or quick menu to add/remove it from edge docking in one action. |
| **Full-Stack Scene Presets 2.0** | Rule-level snapshots (`EnabledRuleIds`) that optionally sync notifications, privacy redaction, desktop lyrics, tray deep hide, and fullscreen DND—complete with 3 built-in one-click templates. |

---

## ✨ Key Features (Real In-App Screenshots)

### 1. 4-Edge Auto-Hide Docking & Dual-Form Bookmarks (MiniDock / Luminous Thread)

- **Two Clean Styles**: **MiniDock** (compact stacked capsule cluster, default; icon only / icon + label / label only) and **Luminous Thread** (edge sliver / expanded list), with automatic app accent color extraction, `25%–100%` opacity, and a live preview stage.
- **Zero-Friction Triggers**: **Click Auto-Hide**, **Hover Classic** (configurable delay), and **Edge Bump**, plus **`Ctrl + Drag`** cross-edge snapping, **`Shift + Drag`** slot reordering, wheel switching, and customizable **`Alt + 1~0`** slot hotkeys.
- **Multi-Monitor & Multi-Form Memory**: Remembers dock offsets per monitor work area and separates fixed-size dialogs from resizable main windows (e.g., WeChat 4.0), keeping popups elevated above pinned main windows.

<p align="center">
  <img src="./docs/images/02-bookmark-studio.png" alt="Edge Bookmark Settings Screenshot" width="92%" />
  <br />
  <sub><strong>Edge Bookmark Settings</strong> · Dual shapes (MiniDock / Luminous Thread) · Live desktop preview stage</sub>
</p>

---

### 2. Full-Stack Scene Presets 2.0

- **3 One-Click Templates**: Built-in **Work Mode**, **Presentation (Privacy Redacted)**, and **Gaming Mode** presets synchronize both docked app rules and global environment switches.
- **Rule-Level Precision**: Tracks `EnabledRuleIds` (never clobbering multi-window rules of the same process), displays dirty state `*`, and supports inline Update, Rename, and Delete.

<p align="center">
  <img src="./docs/images/05-presets-hub.png" alt="Full-Stack Scene Presets 2.0 Screenshot" width="92%" />
  <br />
  <sub><strong>Scene Presets 2.0</strong> · Rule-level snapshots · Optional global environment sync</sub>
</p>

---

### 3. 8-Source Desktop Notification Hub & Fullscreen Exit Digest

- **Zero-Injection Native Listener**: Monitors **WeChat 4.0** and **QQNT** via VTable `IUIAutomation`, plus optional **WeCom, DingTalk, Feishu / Lark, TIM, Telegram, and Discord**. Includes mute filtering, `@me` override, per-sender mute management, 50-item history drawer, and click-to-jump chat activation.
- **2× Supersampled Rendering & Multi-Monitor Anchors**: Pin to primary screen, specific display, or cursor monitor. Choose **Compact / Standard / Large** sizes, **Acrylic / Frosted / Solid** styles, and `55%–100%` opacity.

<p align="center">
  <img src="./docs/images/04-notification-hub.png" alt="Desktop Notification Hub Settings Screenshot" width="92%" />
  <br />
  <sub><strong>Desktop Notification Hub</strong> · 8 IM sources · Unified control sizing · Bookmark badge & fullscreen digest sync</sub>
</p>

---

### 4. Zero-Injection Tray Deep Hide & Cross-Device Privacy Lock

- **Win10 & Win11 Native Routing**: Automatically routes Windows 10 (`ToolbarWindow32`, including `NIF_GUID`) and **Windows 11 22H2+ native VTable `IUIAutomation`** asynchronously off the UI thread; compatible with **MyDockFinder**.
- **v2 Cross-Device Authenticated Encryption**: Password / PIN or **3×3 Gesture Pattern** locks now encrypt protected tray lists using **`PBKDF2-SHA256 + AES-GCM`**, roaming cleanly across PCs in portable mode with tamper resistance and safe forgot-password reset.
- **Anti-Flicker Protection & One-Click Restore**: Automatically detects apps that reset their own tray visibility (e.g., ThrottleStop) and pauses repeated hiding. Right-click **Restore All** restores every window and tray icon while preserving rules.

<p align="center">
  <img src="./docs/images/06-tray-privacy.png" alt="Hidden System Tray Privacy Lock Screenshot" width="92%" />
  <br />
  <sub><strong>Tray Deep Hide & Privacy Lock</strong> · v2 PBKDF2 + AES-GCM encrypted protection · Invisible restore guard</sub>
</p>

---

### 5. Click-Through Pin Borders (Full-Width HSV Picker) & Media / Lyrics

- **Custom Full-Width HSV Color Picker**: Features a symmetrical **2D Saturation/Value gradient panel + 7-stop rainbow hue bar + RGB/HEX bottom bar** with zero intrusive color-name popups, paired with a live mock frame preview and centered 3×2 preset swatches on the right—zero scrolling at 100% DPI.
- **Hover Mini-Player & Bilingual Desktop Lyrics**: Universal SMTC support with album-art ambient glow and per-app WASAPI wheel volume control, plus bilingual `.lrc` lyrics, offset tuning, custom typography/outline colors, and smooth horizontal scrolling.

<p align="center">
  <img src="./docs/images/03-pin-border-hsv.png" alt="Pinned Window Highlight Border HSV Picker Screenshot" width="92%" />
  <br />
  <sub><strong>Pinned Window Highlight Border</strong> · Full-width symmetrical HSV picker · Live preview & centered 3×2 preset swatches</sub>
</p>

---

### 6. Personalization, Live Bilingual UI & Global / Slot Hotkeys

- Embedded **HarmonyOS Sans SC** typography with instant **简体中文 / English** switching (zero restart required);
- Light / Dark / System theme modes, custom accent colors, and Mica / Acrylic / Solid window materials;
- Customizable global and `Alt + 1~0` slot hotkeys with cross-group conflict detection.

<table>
  <tr>
    <td width="50%" align="center">
      <img src="./docs/images/07-personalization.png" alt="Personalization & Appearance Center Screenshot" width="100%" />
      <br />
      <sub><strong>Personalization Center</strong> · Themes / Live Bilingual UI / Backdrop & Accent</sub>
    </td>
    <td width="50%" align="center">
      <img src="./docs/images/08-hotkeys-center.png" alt="Global & Slot Hotkeys Settings Screenshot" width="100%" />
      <br />
      <sub><strong>Hotkey Settings</strong> · Global Actions / Slot Peek / Conflict Detection</sub>
    </td>
  </tr>
</table>

---

## 💡 Engineering & Privacy Highlights

- **Zero-Injection & AV-Friendly**: No DLL injection into `explorer.exe` or target processes, no remote memory writes, and **zero global hooks by default** (`WH_MOUSE_LL` is mounted strictly on-demand when Desktop Double-Click is enabled).
- **Lightweight Footprint**: Adaptive polling backoff, cached target handles, and conservative Workstation GC keep idle usage around **`60 MB` working set** and **`~0.13%` CPU**.
- **Truly Portable & Elevated Auto-Start**: Self-contained `.NET 10` + Windows App SDK 1.8 build with optional `portable.flag` roaming mode, sanitized JSON import/export, and **Windows Task Scheduler elevated silent auto-start**.
- **4-Layer Crash-Proof Watchdog**: Atomic snapshots (`RuntimeStateStore`), dual-end pure Win32 restoration (`WindowRestoreHelper`), external kernel-wait watchdog (`EdgeStudio.exe`), and startup self-healing.

---

## 📥 Quick Start (Portable · 3 Steps)

1. Download **`EdgeStudio_v3.10.1_win-x64_portable.zip`** from the **[Releases page](https://github.com/z0z1inkup-afk/EdgeStudio/releases/latest)**;
2. **Extract the entire archive** to a non-temporary folder (do not launch directly inside an archive viewer);
3. Double-click **`EdgeStudio.exe`** and toggle on any app in the workspace list to dock it to the screen edge (64-bit Windows 10 `1809+` and Windows 11).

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

# 2. Build zero-dependency portable release ZIP (.\release\EdgeStudio_v3.10.1_win-x64_portable.zip)
powershell -ExecutionPolicy Bypass -File .\src\package.ps1

# 3. Verify Single Source of Truth (SSOT) version & docs consistency
powershell -ExecutionPolicy Bypass -File .\src\sync-version.ps1 -CheckOnly
```

> **Privacy by Design**: Personal rules, paths, and encrypted tray lists are stored strictly in `%LocalAppData%\EdgeStudio\config.json` (or the app root in portable mode). No user data is ever included in the repository, screenshots, or release packages.

---

## 👤 Author & Support

- **Author**: `1inkup`
- **Bilibili**: [https://space.bilibili.com/482191845](https://space.bilibili.com/482191845)
- If EdgeStudio helps keep your Windows desktop clean and focused, please consider giving it a **⭐ Star**!
