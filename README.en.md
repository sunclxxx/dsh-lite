# DSH Desk

[简体中文](./README.md) · [Measurements and design notes (Chinese)](./docs/desktop-review.md) · [MIT](./LICENSE)

Run DeepSeek Harness Web in a Windows desktop window. Launch from the Start menu to keep the terminal hidden. Closing the window releases WebView2 by default while dsh continues running tasks and sending notifications.

## Installation and upgrade

Use Windows 10 or 11 x64, the WebView2 Runtime, the 64-bit .NET Framework compiler, Node.js 20 or later, and a global installation of `@deepseek-ai/dsh`. The first build verifies the WebView2 SDK files and downloads a pinned version from NuGet if needed.

The repository retains its original URL. The package and CLI are now called `dsh-desk`.

```powershell
dsh plugin --profile web add github:sunclxxx/dsh-lite
```

For a 1.x upgrade, finish pending tasks, quit the old tray and stop the old web service. Run `dsh plugin --profile web remove dsh-lite` before the installation command above. Keep only one version in each profile. Desk inherits the previous settings and custom icon if their new counterparts are absent. The default web profile can reuse the original browser folder. Save important drafts from custom profiles first, since the old release could share browser storage between profiles.

## Using Desk

1. Run `dsh web` once. Under **Settings → DSH Desk**, enable **Start Menu Shortcut** and optionally **Launch at login**.
2. To work without a terminal, finish pending tasks, stop this manual session and launch **DSH Desk** from the Start menu. The log terminal opens only on request.
3. To keep using an active local server, choose **Open in DSH Desk** in the browser settings. The terminal still owns the service, so keep it running. Save unsent input before closing the browser tab. Browsers and WebView2 use separate local storage.

| Action | Result |
| --- | --- |
| Double-click the tray or launch Desk again | Restore the existing instance |
| Close the window with **Release the WebView on close** enabled | Release browser processes and retain dsh |
| Turn that option off | Hide the window and try to suspend the page for a quicker return |
| Select **休眠界面** | Release the window immediately |
| Select **重新加载界面** | Rebuild the window without restarting tasks |
| Allow or reject a supported request in a notification | Wait for a matching acknowledgment. Check the conversation if the result is uncertain |
| Select **退出** or **断开并退出托盘** | Stop only a backend started by Desk. A terminal-owned service stays online |

Silent start can apply only at login, always, or never. In always-silent mode, double-click the tray icon after startup to show the window. The native menu is in Chinese. The settings page and some notifications follow the DSH language preference. External pages open in the default browser.

Desk connects to a local loopback service running the plugin via a Windows named pipe. Start menu launches look for the configured port, profile and `DSH_HOME`. Use **Open in DSH Desk** from the relevant web session when the port differs. A tray already running for this profile will be activated. Check the port if Desk cannot confirm that the current session was attached. An independent launch can use another port when an unrelated program occupies the configured port.

## CLI and data

Run these commands in the source directory. For an installed profile, use `.\node_modules\.bin\dsh-desk.cmd` in the web profile directory.

```powershell
node bin/dsh-desk.js build
node bin/dsh-desk.js install-shortcuts
node bin/dsh-desk.js --no-open
node bin/dsh-desk.js status
node bin/dsh-desk.js release
node bin/dsh-desk.js stop
```

- `install-shortcuts` creates the Start menu and login shortcuts. Add `--desktop` for a desktop shortcut. `remove-shortcuts` removes shortcuts targeting this plugin.
- Use `--profile <name>` to target one launch or signal. Tray actions prompt before interrupting detected tasks. The `stop` command stops the managed service directly.
- Find settings, logs, and the executable under `%USERPROFILE%\.dsh\dsh-desk\` or `%DSH_HOME%\dsh-desk\`. The default browser profile lives under `%LOCALAPPDATA%\DshDesk\WebView2\` or the legacy `DshLite\WebView2\`. It contains login state and local storage. Preserve this data when clearing caches.
- Run `npm test` after building. Set `DSH_DESK_TEST_CLI` to the absolute path of the installed dsh `lib/bin.js` to include local service and real page tests. Keep launch URLs, bridge descriptors and private logs local.
