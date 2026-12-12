#!/usr/bin/env node
import fs from "node:fs";
import { spawnSync } from "node:child_process";
import { isValidProfile, loadSettings } from "../lib/defaults.js";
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
  "stop",
  "release"
]);

function printHelp() {
  console.log(`dsh-webdesk - Lightweight Windows WebView2 tray shell for DeepSeek Harness

Usage:
  dsh-webdesk [start] [options]  Build (if needed) and launch the tray shell
  dsh-webdesk build              Build or rebuild ~/.dsh/dsh-webdesk/DshWebDesk.exe
  dsh-webdesk install-shortcuts  Create Start Menu & Windows Startup shortcuts
  dsh-webdesk remove-shortcuts   Remove Start Menu, Startup, and Desktop shortcuts
  dsh-webdesk status             Print runtime, shortcut, and settings status
  dsh-webdesk release            Release the window and keep dsh running
  dsh-webdesk stop               Stop the tray and only the service it started

Options:
  --no-open, --silent         Start in the tray without opening a WebView
  --startup                   Mark launch as Windows login startup (follows silentStart)
  --profile <name>            Override DSH profile (default: from settings.json)
  --desktop                   Also create Desktop shortcut with install-shortcuts
  -h, --help                  Show this help
`);
}

function fail(message) {
  console.error(`[dsh-webdesk] ${message}`);
  process.exit(1);
}

function signalRunningTray(signalFlag, profileArgs = []) {
  const exePath = getTrayExePath();
  const actionWord = signalFlag === "--release" ? "release" : "stop";
  if (!fs.existsSync(exePath)) {
    console.log(`dsh-webdesk executable not found; nothing to ${actionWord}.`);
    return;
  }
  const res = spawnSync(exePath, [...profileArgs, signalFlag], {
    windowsHide: true,
    timeout: 10000,
    encoding: "utf8"
  });
  if (res.error) {
    fail(`Failed to ${actionWord} dsh-webdesk: ${res.error.message}`);
  }
  if (res.status !== 0) {
    const detail = (res.stderr || res.stdout || "").trim();
    fail(
      detail
        ? `dsh-webdesk ${signalFlag} exited with code ${res.status}: ${detail}`
        : `dsh-webdesk ${signalFlag} exited with code ${res.status}`
    );
  }
  console.log(`Sent ${actionWord} signal to running dsh-webdesk.`);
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
      fail(`Unknown command: "${cmd}". Run "dsh-webdesk --help" for usage.`);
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
      console.warn(`Compiled update staged (DshWebDesk.exe is currently running). Stop it first, then rebuild: ${res.exePath}`);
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

  if (cmd === "stop" || cmd === "release") restArgs = ["--" + cmd, ...restArgs];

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
      if (!isValidProfile(val) || val.trim().startsWith("-")) {
        fail('Invalid or missing value for "--profile". Expected alphanumeric, ".", "_", or "-".');
      }
      pendingProfile = val.trim();
      passArgs.push("--profile", pendingProfile);
    } else {
      fail(`Unknown option or argument: ${a}. Run "dsh-webdesk --help" for usage.`);
    }
  }

  if (signalFlag) {
    if (passArgs.some((a) => a === "--no-open" || a === "--silent" || a === "--startup")) {
      fail(`Cannot combine ${signalFlag} with --no-open, --silent, or --startup.`);
    }
    signalRunningTray(signalFlag, pendingProfile !== null ? ["--profile", pendingProfile] : []);
    return;
  }

  const res = await launchTrayProcess(passArgs);
  console.log(`Launched dsh-webdesk (PID ${res.pid}): ${res.exePath}`);
}

main().catch((err) => {
  console.error("[dsh-webdesk]", err instanceof Error ? err.message : String(err));
  process.exit(1);
});
