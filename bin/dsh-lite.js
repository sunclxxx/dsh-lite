#!/usr/bin/env node
import fs from "node:fs";
import { spawnSync } from "node:child_process";
import { loadSettings, saveSettings } from "../lib/defaults.js";
import {
  ensureTrayExecutable,
  getRuntimeStatus,
  getShortcutStatus,
  getTrayExePath,
  launchTrayProcess,
  setShortcut
} from "../lib/runtime-builder.js";

const VALID_SUBCOMMANDS = new Set([
  "start",
  "build",
  "install-shortcuts",
  "remove-shortcuts",
  "status",
  "stop"
]);

const PROFILE_RE = /^[a-zA-Z0-9._-]+$/;

function printHelp() {
  console.log(`dsh-lite - Lightweight Windows WebView2 tray shell for DeepSeek Harness

Usage:
  dsh-lite [start] [options]  Build (if needed) and launch the tray shell
  dsh-lite build              Build or rebuild ~/.dsh/dsh-lite/DshLite.exe
  dsh-lite install-shortcuts  Create Start Menu & Windows Startup shortcuts
  dsh-lite remove-shortcuts   Remove Start Menu, Startup, and Desktop shortcuts
  dsh-lite status             Print runtime, shortcut, and settings status
  dsh-lite stop               Stop the running tray shell cleanly

Options:
  --no-open, --silent         Force silent start in system tray (zero WebView2 RAM)
  --startup                   Mark launch as Windows login startup (follows silentStart)
  --profile <name>            Override DSH profile (default: from settings.json)
  --desktop                   Also create Desktop shortcut with install-shortcuts
  -h, --help                  Show this help
`);
}

function fail(message) {
  console.error(`[dsh-lite] ${message}`);
  process.exit(1);
}

function signalRunningTray(signalFlag, profileArgs = []) {
  const exePath = getTrayExePath();
  const actionWord = signalFlag === "--release" ? "release" : "stop";
  if (!fs.existsSync(exePath)) {
    console.log(`dsh-lite executable not found; nothing to ${actionWord}.`);
    return;
  }
  const res = spawnSync(exePath, [...profileArgs, signalFlag], {
    windowsHide: true,
    timeout: 10000,
    encoding: "utf8"
  });
  if (res.error) {
    fail(`Failed to ${actionWord} dsh-lite: ${res.error.message}`);
  }
  if (res.status !== 0) {
    const detail = (res.stderr || res.stdout || "").trim();
    fail(
      detail
        ? `dsh-lite ${signalFlag} exited with code ${res.status}: ${detail}`
        : `dsh-lite ${signalFlag} exited with code ${res.status}`
    );
  }
  console.log(`Sent ${actionWord} signal to running dsh-lite.`);
}

async function main() {
  const args = process.argv.slice(2);
  if (args.includes("-h") || args.includes("--help")) {
    printHelp();
    return;
  }

  let cmd = "start";
  let restArgs = args;
  if (args[0] && !args[0].startsWith("-")) {
    cmd = args[0];
    if (!VALID_SUBCOMMANDS.has(cmd)) {
      fail(`Unknown command: "${cmd}". Run "dsh-lite --help" for usage.`);
    }
    restArgs = args.slice(1);
  }

  if (cmd === "status") {
    if (restArgs.length > 0) {
      fail(`Unknown argument for "status": ${restArgs[0]}`);
    }
    const [shortcuts] = await Promise.all([getShortcutStatus()]);
    console.log(
      JSON.stringify(
        {
          runtime: getRuntimeStatus(),
          shortcuts,
          settings: loadSettings()
        },
        null,
        2
      )
    );
    return;
  }

  if (cmd === "build") {
    if (restArgs.length > 0) {
      fail(`Unknown argument for "build": ${restArgs[0]}`);
    }
    const res = await ensureTrayExecutable({ force: true });
    if (res.pendingRestart) {
      console.warn(`Compiled update staged (DshLite.exe is currently running). Stop it first, then rebuild: ${res.exePath}`);
      process.exitCode = 2;
    } else {
      console.log(`Built tray shell: ${res.exePath}`);
    }
    return;
  }

  if (cmd === "install-shortcuts") {
    let includeDesktop = false;
    for (const a of restArgs) {
      if (a === "--desktop") {
        includeDesktop = true;
      } else {
        fail(`Unknown option for "install-shortcuts": ${a}`);
      }
    }
    await ensureTrayExecutable();
    await setShortcut("startMenu", true);
    await setShortcut("startup", true);
    if (includeDesktop) {
      await setShortcut("desktop", true);
    }
    const shortcuts = await getShortcutStatus();
    console.log("Shortcuts updated:", shortcuts);
    return;
  }

  if (cmd === "remove-shortcuts") {
    if (restArgs.length > 0) {
      fail(`Unknown argument for "remove-shortcuts": ${restArgs[0]}`);
    }
    await setShortcut("startMenu", false);
    await setShortcut("startup", false);
    await setShortcut("desktop", false);
    console.log("All shortcuts removed.");
    return;
  }

  if (cmd === "stop") {
    if (restArgs.length > 0) {
      fail(`Unknown argument for "stop": ${restArgs[0]}`);
    }
    signalRunningTray("--stop");
    return;
  }

  // Default ("start"): validate flags, build if needed, and launch tray shell
  const passArgs = [];
  let pendingProfile = null;
  let signalFlag = null;
  for (let i = 0; i < restArgs.length; i++) {
    const a = restArgs[i];
    if (a === "--no-open" || a === "--silent" || a === "--startup") {
      passArgs.push(a);
    } else if (a === "--stop" || a === "--release") {
      if (signalFlag && signalFlag !== a) {
        fail(`Cannot combine ${signalFlag} and ${a}.`);
      }
      signalFlag = a;
    } else if (a === "--profile" || a.startsWith("--profile=")) {
      const val = a === "--profile" ? restArgs[++i] : a.slice("--profile=".length);
      if (typeof val !== "string" || !val.trim() || val.startsWith("-") || !PROFILE_RE.test(val.trim())) {
        fail('Invalid or missing value for "--profile". Expected alphanumeric, ".", "_", or "-".');
      }
      pendingProfile = val.trim();
      passArgs.push("--profile", pendingProfile);
    } else {
      fail(`Unknown option or argument: ${a}. Run "dsh-lite --help" for usage.`);
    }
  }

  if (signalFlag) {
    if (passArgs.some((a) => a === "--no-open" || a === "--silent" || a === "--startup")) {
      fail(`Cannot combine ${signalFlag} with --no-open, --silent, or --startup.`);
    }
    signalRunningTray(signalFlag, pendingProfile !== null ? ["--profile", pendingProfile] : []);
    return;
  }

  if (pendingProfile !== null) {
    saveSettings({ profile: pendingProfile });
  }

  const res = await launchTrayProcess(passArgs);
  console.log(`Launched dsh-lite (PID ${res.pid}): ${res.exePath}`);
}

main().catch((err) => {
  console.error("[dsh-lite]", err instanceof Error ? err.message : String(err));
  process.exit(1);
});
