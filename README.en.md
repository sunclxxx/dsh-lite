# DSH WebDesk

[简体中文](./README.md) · [Measurements and design notes (Chinese)](./docs/desktop-review.md) · [MIT](./LICENSE)

DSH WebDesk brings the DeepSeek Harness Web UI into a dedicated Windows desktop window. Launch from the Start menu to keep the terminal hidden. Closing the window releases WebView2 by default while dsh continues running tasks and sending notifications.

## Installation and upgrade

Use Windows 10 or 11 x64, the WebView2 Runtime, the 64-bit .NET Framework compiler, Node.js 20 or later, and a global installation of `@deepseek-ai/dsh`. The first build verifies the WebView2 SDK files and downloads a pinned version from NuGet if needed.

The [GitHub repository](https://github.com/sunclxxx/dsh-webdesk), package and CLI use the name `dsh-webdesk`.

```powershell
dsh plugin --profile web add github:sunclxxx/dsh-webdesk
```

### Upgrading from an earlier name

Finish pending tasks and quit the old tray and web service. Remove the installed package for your version, then run the installation command above.

| Installed version | Remove the old package |
| --- | --- |
| DSH Desk 2.0.0 | `dsh plugin --profile web remove dsh-desk` |
| DSH Lite 1.x | `dsh plugin --profile web remove dsh-lite` |

Starting with 2.1.0, all Start menu, desktop and sign-in shortcuts use **DeepSeek Harness** and its original web app icon from your local DSH installation. The plugin remains **DSH WebDesk**. WebDesk preserves same-name shortcuts belonging to other applications and reports a conflict.

To update both the Start menu and login shortcuts, run `.\node_modules\.bin\dsh-webdesk.cmd install-shortcuts` from the web profile directory. Append `--desktop` to create or update the desktop shortcut too. Use the settings page if you only want one shortcut.

WebDesk inherits the previous settings and custom icon if their new counterparts are absent. The default web profile can reuse the original browser folder. Save important drafts from custom profiles first, since the old release could share browser storage between profiles.

## Using WebDesk

1. Run `dsh web` once. Under **Settings → DSH WebDesk**, enable **Start Menu Shortcut** and optionally **Launch at login**.
2. To work without a terminal, finish pending tasks, stop this manual session and launch **DeepSeek Harness** from the Start menu. The log terminal opens only on request.
3. To keep using an active local server, choose **Open in DSH WebDesk** in the browser settings. The terminal still owns the service, so keep it running. Save unsent input before closing the browser tab. Browsers and WebView2 use separate local storage.

| Action | Result |
| --- | --- |
| Double-click the tray or launch WebDesk again | Restore the existing instance |
| Close the window with **Release the WebView on close** enabled | Release browser processes and retain dsh |
| Turn that option off | Hide the window and try to suspend the page for a quicker return |
| Select **休眠界面** | Release the window immediately |
| Select **重新加载界面** | Rebuild the window without restarting tasks |
| Allow or reject a supported request in a notification | Wait for a matching acknowledgment. Check the conversation if the result is uncertain |
| Select **退出** or **断开并退出托盘** | Stop only a backend started by WebDesk. A terminal-owned service stays online |

### Live tray readings

Hover for the task count, pending prompts and private bytes. Right-click for the session and job counts, plus memory used by the backend, its helpers, WebView2 and the tray. Tasks include running sessions and jobs that are running or stopping. Approvals and questions are shown separately. The backend stays online when idle.

Task events update the counts immediately, with a three-second reconciliation interval. Private bytes are sampled every six seconds, immediately on opening the menu and every two seconds while it stays open. A ≥ prefix indicates a lower bound, including when children of a terminal-owned service cannot be attributed. Private bytes measure committed private memory.

Silent start can apply only at login, always, or never. In always-silent mode, double-click the tray icon after startup to show the window. The native menu is in Chinese. The settings page and some notifications follow the DSH language preference. External pages open in the default browser.

WebDesk connects to a local loopback service running the plugin via a Windows named pipe. Start menu launches look for the configured port, profile and `DSH_HOME`. Use **Open in DSH WebDesk** from the relevant web session when the port differs. A tray already running for this profile will be activated. Check the port if WebDesk cannot confirm that the current session was attached. An independent launch can use another port when an unrelated program occupies the configured port.

## CLI and data

Run these commands in the source directory. For an installed profile, use `.\node_modules\.bin\dsh-webdesk.cmd` in the web profile directory.

```powershell
node bin/dsh-webdesk.js build
node bin/dsh-webdesk.js install-shortcuts
node bin/dsh-webdesk.js --no-open
node bin/dsh-webdesk.js status
node bin/dsh-webdesk.js release
node bin/dsh-webdesk.js stop
```

- `install-shortcuts` creates the Start menu and login shortcuts. Add `--desktop` for a desktop shortcut. `remove-shortcuts` removes shortcuts targeting this plugin.
- Use `--profile <name>` to target one launch or signal. Tray actions prompt before interrupting detected tasks. The `stop` command stops the managed service directly.
- Find settings, logs, and the executable under `%USERPROFILE%\.dsh\dsh-webdesk\` or `%DSH_HOME%\dsh-webdesk\`. The default browser profile lives under `%LOCALAPPDATA%\DshWebDesk\WebView2\` or an existing `DshDesk\WebView2` or `DshLite\WebView2` folder. It contains login state and local storage. Preserve this data when clearing caches.
- Run `npm test` after building. Set `DSH_WEBDESK_TEST_CLI` to the absolute path of the installed dsh `lib/bin.js` to include local service and real page tests. Keep launch URLs, bridge descriptors and private logs local.
