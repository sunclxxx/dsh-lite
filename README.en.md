# dsh-lite

[![License: MIT](https://img.shields.io/badge/License-MIT-black.svg)](./LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-111114.svg)](#requirements)
[![DSH Plugin](https://img.shields.io/badge/DeepSeek%20Harness-Plugin-111114.svg)](#installation)

[中文文档](./README.md)

**A lightweight Windows WebView2 tray shell & inline approval notification plugin for DeepSeek Harness (`dsh`).**

Replaces heavy Electron wrappers with a native Windows 10/11 WebView2 tray shell. Closing the window **immediately frees all WebView2 RAM (~320–370 MB)** while background tasks keep running, and delivers **native Windows 10/11 system notifications** where you can **preview pending commands/files/plans and click Allow or Reject directly without reopening the window**.

---

## Features

- **Minimal Native Frame + Untouched `dsh web`**: Features bespoke hand-crafted slim ("Lite") pixel-art whale multi-size icons inside a stepped pixel-art rounded-square border; wraps the app in a native Win11 outer border and a dedicated 32px pure-native seamless top bar (no horizontal divider line, matching adaptive transparent slim pixel-art whale logo on the top-left with no title text, flush `─ □/❐ ×` on the top-right) with native Aero Snap drag, double-click maximize, top-edge resize, system menu, zero border jump, and `0px` restore drift. **Zero CSS or DOM injection inside WebView2 — the inner viewport stays 100% original `dsh web`** (with `IsWebMessageEnabled` disabled). Compact tray popover and native Windows Terminal (`wt.exe` / `powershell.exe`) log viewer **automatically mirror DSH General Appearance (Dark / Light / System) and locale**.
- **Native Windows Notifications & Direct Allow / Reject**:
  - Uses native Windows `ToastNotification` + COM `INotificationActivationCallback` with Action Center & Focus Assist support, extracting and secret-masking pending command, file path, or plan previews automatically;
  - Click **Allow** or **Reject** directly on the native Windows toast (authenticated via a per-launch cryptographic IPC secret) to unblock the background agent in milliseconds with 0 MB UI overhead;
  - Bidirectional sync clears pending gateway cards or retracts native Windows toasts whichever side you respond on.
- **Decoupled Startup & 16:9 Default Window**: **Launch at login** and **Silent start** are configured independently; **Silent start** offers three scenarios — **On startup (default) / Always / Off** — via a segmented selector (the Windows Startup shortcut passes `--startup` so setting changes apply immediately without recreating shortcuts). Fresh launches open centered in a balanced **16:9 windowed landscape rectangle** (`1280×720` visible frame at 100% DPI, proportionally scaled with margins on smaller or high-DPI screens).
- **Immediate Frontend Memory Release**: Clicking `×` saves window bounds, active session URL, and unsent draft, then destroys WebView2 processes immediately. Double-click the tray icon to restore.
- **Unified DSH Settings Page**: Manage memory release, notification toggles, sound, mute-when-focused, Launch at login, scenario-based Silent start, Start Menu / Desktop shortcuts, and live interactive approval previews right inside **DSH Settings → DSH Lite**.
- **Minimal Tray Menu**: Status indicator, Open Window, Hibernate UI, Logs, Restart Service, and Exit (Win32 Job Object guarantees zero orphan processes).
- **Zero External Build Dependencies**: Ships no large binaries; compiles `native/*.cs` on demand using system 64-bit `.NET Framework 4.x csc.exe` (`/warn:4 /warnaserror`) to `~/.dsh/dsh-lite/DshLite.exe`.

---

## Requirements

- **Windows 10 / 11 (x64)** (with Edge WebView2 Runtime & built-in .NET Framework 4.x)
- **Node.js** `>= 20`
- Official CLI installed globally: `npm install -g @deepseek-ai/dsh@latest`

---

## Installation

```bash
dsh plugin --profile web add github:sunclxxx/dsh-lite
```

Open **Settings → DSH Lite** in DSH (or run `npx dsh-lite install-shortcuts`) to enable Start Menu & Windows Startup shortcuts, then pick your **Silent start** scenario (`On startup` / `Always` / `Off`).

---

## CLI Commands

```bash
dsh-lite [start] [options]   # Build (if needed) and launch the tray shell
dsh-lite build               # Build or rebuild ~/.dsh/dsh-lite/DshLite.exe
dsh-lite install-shortcuts   # Create Start Menu & Windows Startup shortcuts
dsh-lite remove-shortcuts    # Remove Start Menu, Startup, and Desktop shortcuts
dsh-lite status              # Print runtime, shortcut, and settings status JSON
dsh-lite stop                # Stop the running tray shell cleanly
```

Options:
- `--no-open`, `--silent` — Force silent start in system tray (zero WebView2 RAM)
- `--startup` — Mark launch as Windows login startup (follows `silentStart` mode)
- `--profile <name>` — Override & persist DSH profile (`[a-zA-Z0-9._-]+`)
- `--desktop` — Also create Desktop shortcut with `install-shortcuts`
- `-h`, `--help` — Show help

---

## Architecture Overview

```text
dsh-lite/
├── bin/
│   └── dsh-lite.js               # CLI entry point (start / build / shortcuts / status / stop)
├── lib/
│   ├── defaults.js               # Settings schema, strict sanitization & atomic JSON persistence
│   ├── index.js                  # Host Cordis plugin (approvals, secret-masked previews, i18n toasts, CSRF-hardened API)
│   ├── client.js                 # DSH Web UI settings section (design tokens, live theme & locale sync)
│   └── runtime-builder.js        # Pixel-art icon generator, WebView2 DLLs, 64-bit csc.exe build & shortcuts
└── native/                       # Modular C# native tray shell (namespace DshLite)
    ├── Models.cs                 # Settings, IPC/toast payloads & palette definitions
    ├── NativeUi.cs               # Win32/DWM P/Invoke, Per-Monitor V2 DPI, icon handles & ProcessJob
    ├── LiteTrayPopup.cs          # Self-drawn compact tray popup menu
    ├── NativeToastManager.cs     # Windows 10/11 ToastNotification & COM INotificationActivationCallback
    ├── LiteTitleBar.cs           # Pure native 32px seamless top bar (no divider line, adaptive pixel logo, caption buttons)
    ├── LiteSplashPanel.cs        # Lightweight startup splash panel (disposed once WebView2 reveals)
    ├── MainWebWindow.cs          # Native-framed WebView2 window (zero page injection, draft save & memory release)
    ├── TrayAppContext.cs         # Tray icon, dsh child lifecycle, stdout IPC & local state coordinator
    └── Program.cs                # Single-instance coordinator, CLI dispatch & --render-preview harness
```

---

## Development

```bash
npm test                                    # Run automated test suite
node bin/dsh-lite.js build                  # Compile ~/.dsh/dsh-lite/DshLite.exe (/warn:4 /warnaserror)
node bin/dsh-lite.js status                 # Inspect runtime, shortcuts & settings
```

## License

[MIT](./LICENSE)
