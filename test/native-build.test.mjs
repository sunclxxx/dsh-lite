import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import * as runtimeBuilder from "../lib/runtime-builder.js";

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

describe("Native C# zero-warning build & headless visual preview", { skip: process.platform !== "win32" }, () => {
  it("compiles native/*.cs with 64-bit csc.exe /warn:4 /warnaserror and renders light/dark menu & splash PNGs", (t) => {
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
      t.skip(`Missing ${missingDll} in ${defaultRuntimeDir} — run "node bin/dsh-lite.js build" first`);
      return;
    }

    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-lite-native-test-"));
    try {
      const tmpExe = path.join(tmpDir, "DshLite.exe");
      const previewDir = path.join(tmpDir, "previews");
      const tmpDshHome = path.join(tmpDir, "dsh-home");
      const tmpRuntimeDir = path.join(tmpDshHome, "dsh-lite");
      fs.mkdirSync(tmpRuntimeDir, { recursive: true });

      for (const dll of requiredDlls) {
        fs.copyFileSync(path.join(defaultRuntimeDir, dll), path.join(tmpDir, dll));
      }
      for (const asset of ["app.ico", "app-256.png", "logo-light.png", "logo-dark.png", "tray.ico"]) {
        const srcAsset = path.join(defaultRuntimeDir, asset);
        if (fs.existsSync(srcAsset)) {
          fs.copyFileSync(srcAsset, path.join(tmpRuntimeDir, asset));
        }
      }

      const cscArgs = [
        "/nologo",
        "/target:winexe",
        "/platform:x64",
        "/optimize+",
        "/warn:4",
        "/warnaserror",
        "/utf8output",
        `/out:${tmpExe}`,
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
    } finally {
      fs.rmSync(tmpDir, { recursive: true, force: true });
    }
  });
});
