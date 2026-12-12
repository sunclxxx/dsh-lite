import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { execFile, execFileSync } from "node:child_process";
import http from "node:http";
import { promisify } from "node:util";
import { fileURLToPath } from "node:url";
import * as runtimeBuilder from "../lib/runtime-builder.js";
import { ensurePixelIcons } from "../lib/harness-icon.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = path.resolve(__dirname, "..");
const NATIVE_DIR = path.join(REPO_ROOT, "native");
const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);

describe("Runtime builder exports & source fingerprint", () => {
  it("exposes all public runtime-builder functions and a deterministic source fingerprint", () => {
    for (const fnName of [
      "getTrayExePath",
      "flushWindowsIconCache",
      "getSourceFingerprint",
      "getRuntimeStatus",
      "ensureTrayExecutable",
      "getShortcutStatus",
      "setShortcut",
      "launchTrayProcess"
    ]) {
      assert.equal(typeof runtimeBuilder[fnName], "function", `Missing export: ${fnName}`);
    }

    const fp1 = runtimeBuilder.getSourceFingerprint();
    const fp2 = runtimeBuilder.getSourceFingerprint();
    assert.match(fp1, /^[0-9a-f]{16}$/);
    assert.equal(fp1, fp2);
  });
});

describe("Windows shortcut ownership", { skip: process.platform !== "win32" }, () => {
  it("recognizes legacy tray links and preserves links owned by another application", () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-webdesk-links-"));
    try {
      const script = [
        "$ErrorActionPreference = 'Stop'",
        "$ProgressPreference = 'SilentlyContinue'",
        ". $env:DSH_WEBDESK_LINK_HELPER",
        "$folder = $env:DSH_WEBDESK_LINK_TEST",
        "$exe = Join-Path $folder 'dsh-webdesk/DshWebDesk.exe'",
        "$shell = New-Object -ComObject WScript.Shell",
        "$other = Join-Path $folder 'DeepSeek Harness.lnk'",
        "$link = $shell.CreateShortcut($other)",
        "$link.TargetPath = $env:ComSpec",
        "$link.Save()",
        "$links = Get-DshWebDeskLinks $folder $exe $shell $true",
        "if ($links.Owned.Count) { throw 'Foreign link was claimed' }",
        "$blocked = $false",
        "try { Get-DshWebDeskWritableLink $links } catch { $blocked = $true }",
        "if (!$blocked) { throw 'Foreign link was not protected' }",
        "Rename-Item -LiteralPath $other -NewName 'DeepSeek Harness Lite.lnk'",
        "$other = Join-Path $folder 'DeepSeek Harness Lite.lnk'",
        "$legacy = Join-Path $folder 'DeepSeek Harness (托盘自启).lnk'",
        "$link = $shell.CreateShortcut($legacy)",
        "$link.TargetPath = Join-Path $folder 'dsh-lite/DshLite.exe'",
        "$link.Save()",
        "$links = Get-DshWebDeskLinks $folder $exe $shell $true",
        "if ($links.Owned -notcontains $legacy -or (Get-DshWebDeskWritableLink $links) -ne (Join-Path $folder 'DeepSeek Harness.lnk')) { throw 'Legacy link migration failed' }",
        "$desk = Join-Path $folder 'DSH Desk.lnk'",
        "$link = $shell.CreateShortcut($desk)",
        "$link.TargetPath = Join-Path $folder 'dsh-desk/DshDesk.exe'",
        "$link.Save()",
        "$links = Get-DshWebDeskLinks $folder $exe $shell $true",
        "if ($links.Owned -notcontains $desk -or $links.Owned.Count -ne 2) { throw 'Previous Desk link was missed' }",
        "Remove-DshWebDeskOwnedLinks $links $null",
        "if (Test-Path -LiteralPath $desk) { throw 'Previous Desk shortcut was not retired' }",
        "if ((Test-Path -LiteralPath $legacy) -or !(Test-Path -LiteralPath $other)) { throw 'Wrong link removed' }"
      ].join("\n");
      execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
        "-EncodedCommand", Buffer.from(script, "utf16le").toString("base64")], {
        env: { ...process.env, DSH_WEBDESK_LINK_HELPER: path.join(REPO_ROOT, "lib", "shortcut-paths.ps1"), DSH_WEBDESK_LINK_TEST: folder },
        windowsHide: true, timeout: 15000
      });
    } finally {
      fs.rmSync(folder, { recursive: true, force: true });
    }
  });
});

describe("Native C# build and Windows lifecycle", { skip: process.platform !== "win32" }, () => {
  it("compiles native/*.cs with 64-bit csc.exe /warn:4 /warnaserror and renders light/dark menu & splash PNGs", async (t) => {
    const fw64 = "C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319";
    const cscPath = path.join(fw64, "csc.exe");
    const winMetaDir = "C:\\Windows\\System32\\WinMetadata";
    assert.equal(fs.existsSync(cscPath), true, `Expected 64-bit csc.exe at ${cscPath}`);

    const csFiles = fs
      .readdirSync(NATIVE_DIR, { withFileTypes: true })
      .filter((e) => e.isFile() && e.name.toLowerCase().endsWith(".cs"))
      .map((e) => e.name)
      .sort((a, b) => a.localeCompare(b, "en"))
      .map((name) => path.join(NATIVE_DIR, name));
    assert.ok(csFiles.length >= 8, `Expected modular native/*.cs files, found ${csFiles.length}`);

    const defaultRuntimeDir = runtimeBuilder.getRuntimeStatus().runtimeDir;
    const requiredDlls = [
      "Microsoft.Web.WebView2.Core.dll",
      "Microsoft.Web.WebView2.WinForms.dll",
      "WebView2Loader.dll"
    ];
    const missingDll = requiredDlls.find((dll) => !fs.existsSync(path.join(defaultRuntimeDir, dll)));
    if (missingDll) {
      t.skip(`Missing ${missingDll} in ${defaultRuntimeDir} — run "node bin/dsh-webdesk.js build" first`);
      return;
    }

    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-webdesk-native-test-"));
    try {
      const tmpExe = path.join(tmpDir, "DshWebDesk.exe");
      const previewDir = path.join(tmpDir, "previews");
      const tmpDshHome = path.join(tmpDir, "dsh-home");
      const tmpRuntimeDir = path.join(tmpDshHome, "dsh-webdesk");
      fs.mkdirSync(tmpRuntimeDir, { recursive: true });

      for (const dll of requiredDlls) {
        fs.copyFileSync(path.join(defaultRuntimeDir, dll), path.join(tmpDir, dll));
      }
      const icon = ensurePixelIcons(tmpRuntimeDir);

      const cscArgs = [
        "/nologo",
        "/target:winexe",
        "/platform:x64",
        "/optimize+",
        "/warn:4",
        "/warnaserror",
        "/utf8output",
        `/out:${tmpExe}`,
        `/win32icon:${icon}`,
        "/r:System.dll",
        "/r:System.Drawing.dll",
        "/r:System.Windows.Forms.dll",
        "/r:System.Web.Extensions.dll",
        `/r:${path.join(fw64, "System.Runtime.dll")}`,
        `/r:${path.join(fw64, "System.Runtime.WindowsRuntime.dll")}`,
        `/r:${path.join(fw64, "System.Runtime.InteropServices.WindowsRuntime.dll")}`,
        `/r:${path.join(winMetaDir, "Windows.UI.winmd")}`,
        `/r:${path.join(winMetaDir, "Windows.Data.winmd")}`,
        `/r:${path.join(winMetaDir, "Windows.Foundation.winmd")}`,
        `/r:${path.join(tmpDir, "Microsoft.Web.WebView2.Core.dll")}`,
        `/r:${path.join(tmpDir, "Microsoft.Web.WebView2.WinForms.dll")}`,
        ...csFiles
      ];

      const compileOut = execFileSync(cscPath, cscArgs, { encoding: "utf8" });
      assert.equal(compileOut.trim(), "", `Unexpected csc.exe output: ${compileOut}`);
      assert.equal(fs.existsSync(tmpExe), true);

      execFileSync(tmpExe, ["--render-preview", previewDir], {
        env: { ...process.env, DSH_HOME: tmpDshHome },
        windowsHide: true,
        timeout: 30000
      });

      for (const fileName of [
        "preview_plugins_dark.png",
        "preview_plugins_light.png",
        "preview_idle_dark.png",
        "preview_idle_light.png",
        "preview_menu_dark.png",
        "preview_menu_light.png",
        "preview_splash_dark.png",
        "preview_splash_light.png"
      ]) {
        const pngPath = path.join(previewDir, fileName);
        assert.equal(fs.existsSync(pngPath), true, `Missing preview PNG: ${fileName}`);
        const buf = fs.readFileSync(pngPath);
        assert.ok(buf.length > 500, `Preview PNG unexpectedly small (${buf.length} bytes): ${fileName}`);
        assert.deepEqual(buf.subarray(0, 8), PNG_SIGNATURE, `Invalid PNG header for ${fileName}`);
      }

      const relay = path.join(tmpDir, "DshMcpRelay.exe");
      execFileSync(cscPath, ["/nologo", "/target:exe", "/platform:x64", "/optimize+", "/warn:4", "/warnaserror",
        "/win32icon:" + icon, "/r:System.Web.Extensions.dll", "/out:" + relay, path.join(NATIVE_DIR, "relay", "McpRelay.cs")], { windowsHide: true });
      if (process.env.DSH_WEBDESK_TEST_MCP) {
        await t.test("discovers, releases and lazily reuses Windows MCP", async t => {
          const { exerciseRelay } = await import("./mcp-relay.mjs");
          await exerciseRelay(relay,process.env.DSH_WEBDESK_TEST_MCP,message => t.diagnostic(message));
        });
      }

      const probeExe = path.join(tmpDir, "WindowProbe.exe");
      const probeArgs = cscArgs.filter(arg => !arg.startsWith("/out:"));
      execFileSync(cscPath, ["/main:DshWebDesk.NativeWindowProbe", "/out:" + probeExe, ...probeArgs,
        path.join(__dirname, "NativeWindowProbe.cs")], { windowsHide: true, encoding: "utf8" });

      const runProbe = async (url, dataFolder, extraArgs = []) => {
        const { stdout } = await promisify(execFile)(probeExe, [path.join(tmpDir, dataFolder), ...extraArgs], {
          env: { ...process.env, DSH_WEBDESK_PROBE_URL: url, DSH_WEBDESK_PROBE_ICON: icon }, windowsHide: true, timeout: 90000
        });
        t.diagnostic(stdout.trim());
      };

      const notificationMode = process.env.DSH_WEBDESK_TEST_NOTIFICATIONS;
      if (notificationMode) {
        await t.test("routes two real Windows notifications to separate fixture approvals", async t => {
          const { testWindowsNotifications } = await import("./windows-notifications.mjs");
          const exe = path.join(tmpDir, "ToastProbe.exe");
          try {
            execFileSync(cscPath, ["/main:DshWebDesk.ToastProbe", "/out:" + exe, ...probeArgs,
              path.join(__dirname, "ToastProbe.cs")], { windowsHide: true, encoding: "utf8" });
          } catch (err) { throw new Error(err.stdout || err.message); }
          await testWindowsNotifications(t, { home: tmpDshHome, exe, mode: notificationMode });
        });
      }

      if (process.env.DSH_WEBDESK_TEST_CLI) {
        await t.test("reuses a terminal server and stops only the backend it owns", async (t) => {
          const { testServices } = await import("./real-service.mjs");
          // Keep test COM registration out of the user's Windows profile.
          const toastPath = path.join(NATIVE_DIR, "NativeToastManager.cs");
          const stub = path.join(tmpDir, "TestToast.cs");
          const source = fs.readFileSync(toastPath, "utf8");
          assert.match(source, /InitializeRegistration\(\);/);
          fs.writeFileSync(stub, source.replace("InitializeRegistration();", ""));
          // Assert against the production sampler while this test actually owns a DSH job.
          const metricsPath = path.join(NATIVE_DIR, "TrayMetrics.cs");
          const metricsStub = path.join(tmpDir, "TestMetrics.cs");
          const metrics = fs.readFileSync(metricsPath, "utf8");
          assert.match(metrics, /_memory = result;/);
          const observed = metrics.replace("_hasActivity = true;",
            '_hasActivity = true; WriteLog("[PROBE] jobs=" + _activeJobs);');
          fs.writeFileSync(metricsStub, observed.replace("_memory = result;", `_memory = result;
                if (_isReady && _bridge == null && _hasActivity && !_partialActivity &&
                    _activeTurns == 0 && _activeJobs == 0 && WaitingCount == 0 &&
                    !result.Incomplete && result.Shell > 0 && result.Service > 0 && result.Browser == 0 &&
                    Array.IndexOf(job, service) >= 0) {
                    WriteLog("[PROBE] scoped metrics ready");
                    ProbeTrayPlugins();
                }`));
          const substitutions = new Map([[toastPath, stub], [metricsPath, metricsStub]]);
          execFileSync(cscPath, [...cscArgs.map(a => substitutions.get(a) ?? a),
            path.join(__dirname, "TrayPluginProbe.cs")], { windowsHide: true });
          await testServices(t, { root: REPO_ROOT, home: tmpDshHome, exe: tmpExe,
            cli: process.env.DSH_WEBDESK_TEST_CLI,
            measure: address => runProbe(address, "real-user-data", ["measure"]) });
        });
      }

      await t.test("suspends a hidden WebView, restores the session and releases its process group twice", async (t) => {
        const server = http.createServer((req, res) => {
          res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
          res.end(`<!doctype html><title>Session fixture</title><textarea></textarea><script>
            chrome.webview.addEventListener("message", ({data}) => {
              window.webdeskTestSelected = data.id;
              chrome.webview.postMessage("webdesk.opened:" + data.serial);
            });
            chrome.webview.postMessage("webdesk.ready");
          </script>`);
        });
        await new Promise((resolve, reject) => server.once("error", reject).listen(0, "127.0.0.1", resolve));
        try {
          await runProbe("http://127.0.0.1:" + server.address().port, "fixture-user-data");
          if (process.env.DSH_WEBDESK_MEASURE_URL)
            await runProbe(process.env.DSH_WEBDESK_MEASURE_URL, "measurement-user-data", ["measure"]);
        } finally {
          await new Promise(resolve => server.close(resolve));
        }
      });
    } finally {
      fs.rmSync(tmpDir, { recursive: true, force: true, maxRetries: 8, retryDelay: 150 });
    }
  });
});
