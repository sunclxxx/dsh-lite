import fs from "node:fs";
import { trayPlugins } from "./tray-plugins.js";
import os from "node:os";
import path from "node:path";

export const PLUGIN_ID = "dsh-webdesk";
export const PLUGIN_NAME = "dsh-webdesk";
export const API_PREFIX = "/dsh-webdesk/api";
export const NOTIFY_PREFIX = "__DSH_WEBDESK_NOTIFY__ ";
export const CONFIG_PREFIX = "__DSH_WEBDESK_CONFIG__ ";
export const CMD_PREFIX = "__DSH_WEBDESK_CMD__ ";
export const DISMISS_PREFIX = "__DSH_WEBDESK_DISMISS__ ";

export const SILENT_START_MODES = Object.freeze(["startup", "always", "off"]);

export const DEFAULT_SETTINGS = Object.freeze({
  profile: "web",
  host: "127.0.0.1",
  port: 3080,
  // Scenario-based silent launch mode ("startup" | "always" | "off")
  silentStart: "startup",
  releaseOnClose: true,
  recoverBackend: true,
  trayPlugins: Object.freeze([]),
  allowTraySwitches: false,
  // Follows DSH General Appearance setting automatically ("system" | "dark" | "light")
  dshThemeMode: "system",
  notifyEnabled: true,
  notifyOnApproval: true,
  notifyOnQuestion: true,
  notifyOnComplete: true,
  notifyOnError: true,
  notifySound: true,
  notifyWhenFocused: false,
  toastDurationSec: 8,
  extraArgs: ""
});

export function getDshHomeDir() {
  return process.env.DSH_HOME && process.env.DSH_HOME.trim()
    ? path.resolve(process.env.DSH_HOME.trim())
    : path.join(os.homedir(), ".dsh");
}

export function getRuntimeDir() {
  return path.join(getDshHomeDir(), "dsh-webdesk");
}

// Prefer the most recent local settings when upgrading a previous installation.
export function legacyRuntimeDirs() {
  return ["dsh-desk", "dsh-lite"].map(name => path.join(getDshHomeDir(), name));
}

export function getSettingsFilePath() {
  return path.join(getRuntimeDir(), "settings.json");
}

export function isValidProfile(value) {
  if (typeof value !== "string") return false;
  const name = value.trim();
  return /^[a-zA-Z0-9._-]+$/.test(name) && name !== "." && name !== ".." && name.toLowerCase() !== "node_modules";
}

export function sanitizeSettings(input, base = DEFAULT_SETTINGS) {
  const src = input && typeof input === "object" && !Array.isArray(input) ? input : {};
  const merged = { ...DEFAULT_SETTINGS, ...base };
  delete merged.autoOpen;
  if (!SILENT_START_MODES.includes(merged.silentStart)) {
    merged.silentStart = DEFAULT_SETTINGS.silentStart;
  }

  // Legacy bare names were automatic shortcuts, never consent to control another module.
  merged.allowTraySwitches = typeof src.allowTraySwitches === "boolean" ? src.allowTraySwitches : base.allowTraySwitches === true;
  merged.trayPlugins = trayPlugins(Array.isArray(src.trayPlugins) ? src.trayPlugins : base.trayPlugins, merged.allowTraySwitches);
  if (isValidProfile(src.profile)) {
    merged.profile = src.profile.trim();
  }
  if (typeof src.host === "string" && /^[a-zA-Z0-9._:\[\]-]+$/.test(src.host.trim())) {
    merged.host = src.host.trim();
  }
  if (src.port !== undefined) {
    const p = Number(src.port);
    if (Number.isInteger(p) && p >= 1024 && p <= 65535) {
      merged.port = p;
    }
  }
  if (typeof src.silentStart === "string") {
    const mode = src.silentStart.trim().toLowerCase();
    if (SILENT_START_MODES.includes(mode)) {
      merged.silentStart = mode;
    }
  } else if (!Object.prototype.hasOwnProperty.call(src, "silentStart") && src.autoOpen === false) {
    // Migrate legacy settings.json that had autoOpen: false before silentStart existed
    merged.silentStart = "always";
  }
  for (const key of [
    "releaseOnClose",
    "recoverBackend",
    "notifyEnabled",
    "notifyOnApproval",
    "notifyOnQuestion",
    "notifyOnComplete",
    "notifyOnError",
    "notifySound",
    "notifyWhenFocused"
  ]) {
    if (typeof src[key] === "boolean") {
      merged[key] = src[key];
    }
  }
  if (src.dshThemeMode === "system" || src.dshThemeMode === "dark" || src.dshThemeMode === "light") {
    merged.dshThemeMode = src.dshThemeMode;
  }
  if (src.toastDurationSec !== undefined && src.toastDurationSec !== null && src.toastDurationSec !== "") {
    const sec = Number(src.toastDurationSec);
    if (Number.isFinite(sec)) {
      const rounded = Math.round(sec);
      if (rounded >= 3 && rounded <= 30) {
        merged.toastDurationSec = rounded;
      }
    }
  }
  if (typeof src.extraArgs === "string") {
    merged.extraArgs = src.extraArgs.replace(/[\r\n\0]+/g, " ").slice(0, 500).trim();
  }

  return merged;
}

export function loadSettings() {
  const filePath = [getSettingsFilePath(), ...legacyRuntimeDirs().map(dir => path.join(dir, "settings.json"))]
    .find(file => fs.existsSync(file));
  try {
    if (filePath) {
      const raw = JSON.parse(fs.readFileSync(filePath, "utf8"));
      return sanitizeSettings(raw);
    }
  } catch {
    // fall back to defaults on corrupted file
  }
  return { ...DEFAULT_SETTINGS };
}

export function saveSettings(nextInput, current = loadSettings()) {
  const next = sanitizeSettings(nextInput, current);
  const dir = getRuntimeDir();
  fs.mkdirSync(dir, { recursive: true });
  const filePath = getSettingsFilePath();
  const tmpPath = `${filePath}.${process.pid}.${Date.now()}.tmp`;
  try {
    fs.writeFileSync(tmpPath, JSON.stringify(next, null, 2) + "\n", "utf8");
    fs.renameSync(tmpPath, filePath);
  } catch (err) {
    try {
      fs.rmSync(tmpPath, { force: true });
    } catch {
      // ignore cleanup failure
    }
    throw err;
  }
  return next;
}
