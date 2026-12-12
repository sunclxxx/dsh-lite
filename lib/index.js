/**
 * dsh-webdesk Host Cordis Plugin
 *
 * - Syncs theme automatically from DSH General Appearance settings
 * - Extracts exact command / file / argument previews for approval & plan-review toasts
 * - Supports one-click Allow / Reject directly from the desktop toast card even while WebView2 is hibernated
 * - Bidirectionally dismisses toasts / gateway cards when decided from either side
 */

import crypto from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import { readActivity } from "./activity.js";
import { pixelPng } from "./harness-icon.js";
import { createTrayControls } from "./tray-plugins.js";
import { serveWebBridge } from "./web-bridge.js";
import {
  API_PREFIX,
  CMD_PREFIX,
  CONFIG_PREFIX,
  DISMISS_PREFIX,
  NOTIFY_PREFIX,
  PLUGIN_NAME,
  loadSettings,
  saveSettings
} from "./defaults.js";
import {
  getRuntimeStatus,
  getShortcutStatus,
  launchTrayProcess,
  setShortcut
} from "./runtime-builder.js";

export const name = PLUGIN_NAME;

const SECRET_KEY_RE = /(?:token|secret|password|passwd|api[_-]?key|auth(?:orization)?|credential|private[_-]?key)/i;

function maskSecrets(input) {
  if (!input || typeof input !== "string") return "";
  let out = input;
  // Mask user:pass@ in URLs
  out = out.replace(/(https?:\/\/[^:/@\s]+:)([^@\s]+)(@)/gi, "$1***$3");
  // Mask URL query / form secret params
  out = out.replace(
    /([?&](?:token|access_token|refresh_token|id_token|api_key|apikey|secret|client_secret|password|passwd|auth|key)=)([^&\s'"`]+)/gi,
    "$1***"
  );
  // Mask Authorization Bearer / Basic / Token credentials
  out = out.replace(/\b(Bearer|Basic|Token)\s+([A-Za-z0-9._~+/=-]{6,})/gi, "$1 ***");
  // Mask CLI flags carrying secrets (--api-key=..., --token ..., etc.)
  out = out.replace(
    /(--(?:api[-_]?key|access[-_]?token|refresh[-_]?token|token|secret|client[-_]?secret|password|passwd|auth[-_]?token)(?:=|\s+))(['"]?)([^\s'"]+)\2/gi,
    "$1$2***$2"
  );
  // Mask ENV-style secret assignments (including *_TOKEN=, *_SECRET=, *_PASSWORD=, etc.)
  out = out.replace(
    /\b([A-Z0-9_]*(?:API_KEY|ACCESS_TOKEN|AUTH_TOKEN|SECRET_KEY|CLIENT_SECRET|PRIVATE_KEY|PASSWORD|PASSWD|TOKEN|SECRET)=)(['"]?)([^\s'"]+)\2/g,
    "$1$2***$2"
  );
  // Mask JSON string key-value secret fields
  out = out.replace(
    /("[^"]*(?:token|secret|password|passwd|api[-_]?key|access[-_]?token|refresh[-_]?token|private[-_]?key|auth[-_]?token|authorization|credential)"\s*:\s*)"([^"]*)"/gi,
    '$1"***"'
  );
  // Mask common token prefixes
  out = out.replace(
    /\b(sk-[A-Za-z0-9_-]{8,}|gh[pousr]_[A-Za-z0-9]{10,}|github_pat_[A-Za-z0-9_]{12,}|xox[baprs]-[A-Za-z0-9-]{8,}|AKIA[0-9A-Z]{16})\b/g,
    "***"
  );
  return out;
}

function setBoundedMap(map, key, value, maxSize = 200) {
  if (map.has(key)) map.delete(key);
  map.set(key, value);
  while (map.size > maxSize) {
    const firstKey = map.keys().next().value;
    map.delete(firstKey);
  }
}

function redactObjectSecrets(value, depth = 0) {
  if (depth > 6) return "…";
  if (value === null || value === undefined) return value;
  if (typeof value === "string") {
    // Truncate huge file write payloads before running 7 masking regexes (previews are capped at <=280 chars)
    const sample = value.length > 2048 ? value.slice(0, 2048) : value;
    return maskSecrets(sample);
  }
  if (Array.isArray(value)) {
    const out = [];
    const limit = Math.min(value.length, 32);
    for (let i = 0; i < limit; i++) {
      out.push(redactObjectSecrets(value[i], depth + 1));
    }
    return out;
  }
  if (typeof value === "object") {
    const out = {};
    for (const [k, v] of Object.entries(value)) {
      if (SECRET_KEY_RE.test(k)) {
        out[k] = "***";
      } else {
        out[k] = redactObjectSecrets(v, depth + 1);
      }
    }
    return out;
  }
  return value;
}

function cleanText(input, maxLen = 140) {
  if (!input || typeof input !== "string") return "";
  const compact = input.replace(/\s+/g, " ").trim();
  if (compact.length <= maxLen) return compact;
  return compact.slice(0, maxLen - 1) + "…";
}

function cleanMultiline(input, maxLines = 4, maxLen = 260) {
  if (!input || typeof input !== "string") return "";
  const lines = input
    .replace(/\r\n/g, "\n")
    .split("\n")
    .map((l) => l.trimEnd())
    .filter((l) => l.trim().length > 0);
  const joined = lines.slice(0, maxLines).join("\n");
  if (joined.length <= maxLen) return joined;
  return joined.slice(0, maxLen - 1) + "…";
}

function extractMessagePreview(message) {
  if (!message) return "";
  if (typeof message.content === "string") {
    const sample = message.content.length > 600 ? message.content.slice(0, 600) : message.content;
    return cleanText(maskSecrets(sample), 90);
  }
  if (Array.isArray(message.content)) {
    const parts = [];
    let collected = 0;
    for (const part of message.content) {
      if (part && part.type === "text" && typeof part.text === "string" && part.text.length > 0) {
        const remaining = 600 - collected;
        if (remaining <= 0) break;
        const slice = part.text.length > remaining ? part.text.slice(0, remaining) : part.text;
        parts.push(slice);
        collected += slice.length;
      }
    }
    return cleanText(maskSecrets(parts.join(" ")), 90);
  }
  return "";
}

function formatToolArgsPreview(rawArgs, zh) {
  if (!rawArgs || typeof rawArgs !== "string") return "";
  // A toast displays at most 280 characters. Avoid parsing large file writes twice.
  if (rawArgs.length > 64 * 1024) {
    return zh ? "参数较长，请打开主窗口查看完整内容。" : "Open the main window to review the full arguments.";
  }
  let parsed;
  try {
    parsed = JSON.parse(rawArgs);
  } catch {
    return cleanMultiline(maskSecrets(rawArgs), 3, 220);
  }
  if (!parsed || typeof parsed !== "object") {
    return cleanText(maskSecrets(String(parsed ?? "")), 200);
  }
  const safeParsed = redactObjectSecrets(parsed);

  // Command / shell tools
  const cmd = safeParsed.command || safeParsed.cmd || safeParsed.CommandLine || safeParsed.script;
  if (typeof cmd === "string" && cmd.trim()) {
    const cwd = safeParsed.cwd || safeParsed.workdir || safeParsed.working_directory;
    const prefix = cwd ? `[${pathTail(cwd)}]\n` : "";
    return cleanMultiline(maskSecrets(`${prefix}$ ${cmd.trim()}`), 4, 260);
  }

  // File / patch / edits tools
  const filePath =
    safeParsed.path ||
    safeParsed.file_path ||
    safeParsed.filePath ||
    safeParsed.file ||
    safeParsed.target_path ||
    safeParsed.target ||
    safeParsed.Path;
  const editsSummary =
    Array.isArray(parsed.edits) && parsed.edits.length > 0
      ? `${parsed.edits.length} edit${parsed.edits.length === 1 ? "" : "s"}`
      : "";
  const detail =
    safeParsed.old_str ||
    safeParsed.new_str ||
    safeParsed.patch ||
    safeParsed.diff ||
    safeParsed.content ||
    safeParsed.pattern ||
    editsSummary;

  if (typeof filePath === "string" && filePath.trim()) {
    const lines = [filePath.trim()];
    if (typeof detail === "string" && detail.trim()) {
      lines.push(cleanText(maskSecrets(detail), 140));
    }
    return cleanMultiline(maskSecrets(lines.join("\n")), 4, 260);
  }

  if (typeof detail === "string" && detail.trim()) {
    return cleanMultiline(maskSecrets(detail.trim()), 4, 260);
  }

  // URL / web fetch / search
  const url = safeParsed.url || safeParsed.uri || safeParsed.query;
  if (typeof url === "string" && url.trim()) {
    return cleanMultiline(maskSecrets(url.trim()), 3, 220);
  }

  // Generic compact key=value preview
  const pairs = [];
  for (const [k, v] of Object.entries(safeParsed)) {
    if (v === undefined || v === null || v === "") continue;
    const valStr = typeof v === "string" ? v : JSON.stringify(v);
    pairs.push(`${k}: ${cleanText(maskSecrets(valStr), 90)}`);
    if (pairs.length >= 3) break;
  }
  return cleanMultiline(pairs.join("\n"), 3, 240);
}

function pathTail(p) {
  const norm = String(p).replace(/\\/g, "/").replace(/\/+$/, "");
  const parts = norm.split("/");
  return parts.slice(-2).join("/") || norm;
}

function formatDuration(ms) {
  if (!Number.isFinite(ms) || ms < 1000) return "";
  const totalSec = Math.round(ms / 1000);
  if (totalSec < 60) return `${totalSec}s`;
  const min = Math.floor(totalSec / 60);
  const sec = totalSec % 60;
  return sec > 0 ? `${min}m ${sec}s` : `${min}m`;
}

function pickLocalized(map, fallback = "", zh = true) {
  if (map && typeof map === "object") {
    if (zh) {
      return (
        map["zh-CN"] ||
        map["zh-Hans"] ||
        map.zh ||
        map.en ||
        Object.values(map).find((v) => typeof v === "string" && v.trim()) ||
        fallback
      );
    }
    return (
      map.en ||
      map["en-US"] ||
      map["zh-CN"] ||
      map.zh ||
      Object.values(map).find((v) => typeof v === "string" && v.trim()) ||
      fallback
    );
  }
  return fallback;
}

function writeJson(res, status, data) {
  const body = JSON.stringify(data);
  res.writeHead(status, {
    "Content-Type": "application/json; charset=utf-8",
    "Cache-Control": "private, no-store",
    "X-Content-Type-Options": "nosniff"
  });
  res.end(body);
}

function readJsonBody(req, maxBytes = 65536) {
  return new Promise((resolve, reject) => {
    let settled = false;
    let tooLarge = false;
    let size = 0;
    const chunks = [];
    const maxDrainBytes = maxBytes * 16;

    const finishResolve = (val) => {
      if (settled) return;
      settled = true;
      resolve(val);
    };
    const finishReject = (err) => {
      if (settled) return;
      settled = true;
      if (err && typeof err === "object" && !err.status) {
        err.status = 400;
      }
      reject(err);
    };

    req.on("data", (chunk) => {
      size += chunk.length;
      if (tooLarge) {
        if (size > maxDrainBytes) {
          req.destroy?.();
        }
        return;
      }
      if (size > maxBytes) {
        tooLarge = true;
        chunks.length = 0;
        finishReject(new Error("Request body too large"));
        return;
      }
      if (settled) return;
      chunks.push(chunk);
    });
    req.on("end", () => {
      if (settled || tooLarge) return;
      try {
        const raw = Buffer.concat(chunks).toString("utf8").trim();
        if (!raw) {
          finishResolve({});
          return;
        }
        const parsed = JSON.parse(raw);
        if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed)) {
          finishReject(new Error("Request body must be a JSON object"));
          return;
        }
        finishResolve(parsed);
      } catch {
        finishReject(new Error("Invalid JSON body"));
      }
    });
    req.on("error", (err) => finishReject(err));
  });
}

function normalizeHostname(hostname) {
  return String(hostname || "")
    .toLowerCase()
    .replace(/^\[|\]$/g, "");
}

function isLoopbackHost(hostname) {
  const h = normalizeHostname(hostname);
  return h === "127.0.0.1" || h === "localhost" || h === "::1";
}

function normalizePort(urlObj) {
  if (urlObj.port) return urlObj.port;
  return urlObj.protocol === "https:" ? "443" : "80";
}

function isValidSameOrigin(req) {
  if (req.method !== "POST") return true;
  const rawOrigin = req.headers?.origin;
  if (rawOrigin === undefined) return true;
  const originStr = Array.isArray(rawOrigin) ? rawOrigin[0] : rawOrigin;
  if (typeof originStr !== "string") return false;
  const trimmedOrigin = originStr.trim();
  if (!trimmedOrigin || trimmedOrigin.toLowerCase() === "null") return false;

  const rawHost = req.headers?.host;
  const hostStr = Array.isArray(rawHost) ? rawHost[0] : rawHost;
  if (typeof hostStr !== "string" || !hostStr.trim() || /[\/?#@\s]/.test(hostStr.trim())) {
    return false;
  }

  try {
    const originUrl = new URL(trimmedOrigin);
    if (
      (originUrl.protocol !== "http:" && originUrl.protocol !== "https:") ||
      originUrl.username ||
      originUrl.password ||
      originUrl.pathname !== "/" ||
      originUrl.search ||
      originUrl.hash
    ) {
      return false;
    }
    const hostUrl = new URL(`${originUrl.protocol}//${hostStr.trim()}`);
    if (
      hostUrl.username ||
      hostUrl.password ||
      hostUrl.pathname !== "/" ||
      hostUrl.search ||
      hostUrl.hash
    ) {
      return false;
    }
    if (normalizePort(originUrl) !== normalizePort(hostUrl)) {
      return false;
    }
    const originHost = normalizeHostname(originUrl.hostname);
    const reqHost = normalizeHostname(hostUrl.hostname);
    if (originHost === reqHost) return true;
    return isLoopbackHost(originHost) && isLoopbackHost(reqHost);
  } catch {
    return false;
  }
}

function safeSecretEqual(actual, expected) {
  if (!actual || !expected || typeof actual !== "string") return false;
  const a = Buffer.from(actual, "utf8");
  const b = Buffer.from(expected, "utf8");
  return a.length === b.length && crypto.timingSafeEqual(a, b);
}

export function apply(ctx) {
  const launchedByWebDesk = process.env.DSH_WEBDESK_LAUNCHER === "1";
  let trayStream = launchedByWebDesk ? process.stdout : null;
  let ipcSecret = launchedByWebDesk ? process.env.DSH_WEBDESK_IPC_SECRET || "" : "";
  const activeTurns = new Set();
  let gatewayRef = null;
  const pendingRequests = new Map();
  const sessionTitles = new Map();
  let previousActivity = "";
  let activityTimer;
  let currentSettings = loadSettings();
  const tray = createTrayControls(ctx);
  let previousRows = "";
  function settingsForClient() {
    const { trayPlugins, trayControls } = tray.snapshot(currentSettings.trayPlugins, true, currentSettings.allowTraySwitches);
    return { ...currentSettings, trayPlugins, trayControls };
  }
  let currentLocale = "zh";
  const isZhLocale = () => !currentLocale || String(currentLocale).toLowerCase().startsWith("zh");

  function sendToTray(prefix, payload) {
    if (!trayStream || trayStream.destroyed) return false;
    try {
      trayStream.write(`${prefix}${JSON.stringify(payload)}\n`);
      return true;
    } catch {
      return false;
    }
  }

  function syncActivity(config = false) {
    if (!trayStream) return;
    // Only send display labels, never tool arguments, request bodies or approval tokens.
    const tasks = [], rest = [], owners = new Set(), mirrored = new Map();
    function add(kind, id, badge = "") {
      if (tasks.length >= 100) return;
      const sessionId = typeof id === "string" && id.length <= 256 ? id : "";
      const title = sessionId ? getSessionTitle(sessionId) : "";
      tasks.push({ kind, sessionId, label: cleanText(maskSecrets(title), 48),
        badge: cleanText(maskSecrets(badge), 20) });
      if (sessionId) owners.add(sessionId);
    }
    for (const item of pendingRequests.values()) {
      add(item.kind, item.id, item.badge);
      const key = item.event + ":" + item.id;
      mirrored.set(key, (mirrored.get(key) || 0) + 1);
    }
    const activity = readActivity(ctx, activeTurns, pendingRequests.size, gatewayRef, (kind, id, badge) => {
      if (kind !== "remote") {
        if (rest.length < 200) rest.push({ kind, id, badge });
        return;
      }
      const key = badge + ":" + id;
      if (mirrored.get(key)) mirrored.set(key, mirrored.get(key) - 1);
      else add(badge === "approval/request" ? "approval" : "question", id);
    });
    activity.waitingRequests = Math.max(activity.waitingRequests, tasks.length);
    for (const { kind, id, badge } of rest) {
      if (kind === "running" && owners.has(id)) continue;
      add(kind, id, badge);
    }
    activity.tasks = tasks;
    const controlsActive = currentSettings.allowTraySwitches && currentSettings.trayPlugins.some(pin => typeof pin === "string");
    const rows = controlsActive ? tray.snapshot(currentSettings.trayPlugins, isZhLocale()).rows : currentSettings.trayPlugins;
    const rowSignature = controlsActive ? JSON.stringify(rows) : "";
    if (rowSignature !== previousRows) config = true;
    const signature = JSON.stringify(activity);
    if (!config && previousActivity === signature) return;
    if (sendToTray(CONFIG_PREFIX, config ? { ...currentSettings, trayPlugins: rows, ...activity } : activity)) {
      previousRows = rowSignature;
      previousActivity = signature;
    }
  }

  function pushConfigToTray() {
    syncActivity(true);
  }

  function startMonitoring() {
    if (activityTimer || !trayStream) return;
    activityTimer = setInterval(syncActivity, 3000);
    activityTimer.unref?.();
  }

  function stopMonitoring() {
    clearInterval(activityTimer);
    activityTimer = undefined;
    previousActivity = "";
  }

  // Count unresolved questions independently of notification settings and Windows focus.
  function trackRequest(event, handler) {
    return (req, next) => {
      const token = Symbol();
      const intent = req?.questions?.[0]?.intent;
      const kind = event === "approval/request" || intent?.kind === "approval" ? "approval" :
        intent?.kind === "plan-review" ? "plan" : "question";
      pendingRequests.set(token, { event, kind, id: String(req?.agent?.id || ""),
        badge: String(req?.toolName || intent?.subject?.name || "") });
      syncActivity();
      const done = () => { pendingRequests.delete(token); syncActivity(); };
      try {
        const result = handler(req, next);
        if (result?.then) return Promise.resolve(result).finally(done);
        done();
        return result;
      } catch (err) {
        done();
        throw err;
      }
    };
  }

  if (launchedByWebDesk) {
    process.stdout.write("[dsh-webdesk] active (lightweight tray shell & interactive approval ready)\n");
    pushConfigToTray();
    ctx.effect(() => {
      startMonitoring();
      return stopMonitoring;
    }, "dsh-webdesk: activity");
  }

  // The DSH job stream is scoped to the plugin lifetime. Ignore output and progress
  // events, which can be emitted many times per second without changing counts.
  ctx.inject(["jobs"], jctx => {
    jctx.jobs?.events?.subscribe?.({ owners: "all" }, event => {
      if (event.type === "registered" || event.type === "settled" || event.type === "removed") syncActivity();
    });
  });

  // Opt out of auto-generated raw schema form & read DSH's own General Appearance theme & locale.
  ctx.inject(["settings"], (sctx) => {
    try {
      if (typeof sctx.settings?.configure === "function") {
        ctx.effect(
          () => sctx.settings.configure({ auto: false }, ctx.fiber),
          "dsh-webdesk: opt out of auto settings form"
        );
      }

      const syncSettingsSnapshot = () => {
        if (typeof sctx.settings?.describe !== "function") return;
        const list = sctx.settings.describe({ redactSecrets: true });
        if (!Array.isArray(list)) return;

        const themeDesc = list.find(
          (d) => d.ns === "ui-theme" || String(d.ns || "").includes("theme")
        );
        const pref = themeDesc?.value?.theme ?? themeDesc?.value?.preference;
        if (pref === "dark" || pref === "light" || pref === "system") {
          if (currentSettings.dshThemeMode !== pref) {
            currentSettings = saveSettings({ dshThemeMode: pref }, currentSettings);
            pushConfigToTray();
          }
        }

        const localeDesc = list.find(
          (d) => d.ns === "locale" || String(d.ns || "").includes("locale")
        );
        const loc =
          localeDesc?.value?.locale ??
          localeDesc?.value?.language ??
          localeDesc?.value?.active ??
          localeDesc?.value?.lang ??
          (typeof localeDesc?.value === "string" ? localeDesc.value : null);
        if (typeof loc === "string" && loc.trim()) {
          currentLocale = loc.trim();
        }
      };

      syncSettingsSnapshot();

      if (typeof sctx.on === "function") {
        const subscribe = () =>
          sctx.on("settings/document-updated", (ns) => {
            try {
              if (
                !ns ||
                ns === "locale" ||
                ns === "ui-theme" ||
                String(ns).includes("locale") ||
                String(ns).includes("theme")
              ) {
                syncSettingsSnapshot();
              }
            } catch {
              // ignore observer errors
            }
          });
        if (typeof ctx.effect === "function") {
          ctx.effect(subscribe, "dsh-webdesk: watch locale and theme settings");
        } else {
          subscribe();
        }
      }
    } catch {
      // optional across versions
    }
  });

  // Optional reference to typertGateway so deciding from Toast cleans up any queued Web UI card.
  ctx.inject(["typertGateway"], (gctx) => {
    gatewayRef = gctx.typertGateway;
  });

  function cancelMatchingRemoteEvent(eventName, originalRequest, agentId, callId) {
    if (!agentId) return;
    try {
      const gw = gatewayRef;
      if (!gw || !gw.pendingRemoteEvents || typeof gw.cancelRemoteEvent !== "function") return;
      const candidates = [...gw.pendingRemoteEvents.values()].filter(pending =>
        pending?.frame?.event === eventName && String(pending.frame.agentId) === String(agentId));
      let match = candidates.find(pending => pending.source?.request === originalRequest);
      if (!match && callId) {
        const matches = candidates.filter(({ frame: { request } }) => {
          const id = request?.callId || request?.wait?.callId || request?.questions?.[0]?.intent?.callId;
          return id != null && String(id) === String(callId);
        });
        if (matches.length === 1) match = matches[0];
      }
      if (match) gw.cancelRemoteEvent(match, new Error("Resolved via DSH WebDesk notification"));
    } catch {
      // best-effort cleanup
    }
  }

  // ---- Pending Interactive Toast Decisions ----
  /** @type {Map<string, { resolveDecision: (decision: "allow" | "reject") => void, isPreview?: boolean }>} */
  const pendingToastDecisions = new Map();

  // ---- Session Metadata & Tool Call Preview Caches ----
  const turnStartTimes = new Map();
  const turnHadStep = new Map();
  const lastAssistantPreview = new Map();
  // Different conversations can receive the same provider call ID.
  const toolCallCache = new Map();
  const previewKey = (sid, callId) => JSON.stringify([sid, callId]);
  const recentApprovalNotify = new Map();

  function getSessionTitle(sessionId, sessionObj) {
    const sid = sessionId ? String(sessionId) : "";
    if (sid && sessionTitles.has(sid)) {
      return sessionTitles.get(sid);
    }
    try {
      const target = sessionObj || (sid && ctx.sessions?.get?.(sid));
      if (target && ctx.sessionTitle?.titleOf) {
        const snap = ctx.sessionTitle.titleOf(target);
        const t = typeof snap === "string" ? snap : snap?.title;
        if (t && t.trim()) {
          setBoundedMap(sessionTitles, sid, t.trim(), 200);
          return t.trim();
        }
      }
    } catch {
      // ignore optional lookup errors
    }
    return "";
  }

  function emitNotify(payload) {
    if (!trayStream) return false;
    if (!payload.force && !currentSettings.notifyEnabled) return false;
    const zh = isZhLocale();
    const safePayload = {
      requestId: payload.requestId ? String(payload.requestId) : "",
      kind: String(payload.kind || "info"),
      title: cleanText(maskSecrets(payload.title || "DSH WebDesk"), 64),
      badge: cleanText(maskSecrets(payload.badge || ""), 28),
      body: cleanText(maskSecrets(payload.body || ""), 160),
      preview: cleanMultiline(maskSecrets(payload.preview || ""), 4, 280),
      sessionId: payload.sessionId ? String(payload.sessionId) : "",
      allowLabel: cleanText(payload.allowLabel || (zh ? "允许" : "Allow"), 16),
      rejectLabel: cleanText(payload.rejectLabel || (zh ? "拒绝" : "Reject"), 16),
      canDecide: Boolean(payload.canDecide),
      urgent: Boolean(payload.urgent),
      force: Boolean(payload.force),
      ts: Date.now()
    };
    return sendToTray(NOTIFY_PREFIX, safePayload);
  }

  function dismissToast(requestId) {
    if (!requestId) return;
    sendToTray(DISMISS_PREFIX, { requestId: String(requestId) });
  }

  // 1. Interactive Approval Waterfall (supports inline Allow / Reject directly from Toast!)
  ctx.on(
    "approval/request",
    trackRequest("approval/request", (req, next) => {
      const zh = isZhLocale();
      const sid = req?.agent?.id ? String(req.agent.id) : "";
      const callId = req?.callId ? String(req.callId) : "";
      const toolName = req?.toolName || (zh ? "操作" : "action");

      if (!trayStream || !currentSettings.notifyEnabled || !currentSettings.notifyOnApproval) {
        return next();
      }
      if (req?.signal?.aborted) {
        return Promise.resolve("cancelled");
      }

      const requestId = crypto.randomUUID();
      const dedupeKey = `${sid}:${toolName}:${callId}`;
      setBoundedMap(recentApprovalNotify, dedupeKey, Date.now(), 200);

      const cachedCall = callId ? toolCallCache.get(previewKey(sid, callId)) : null;
      const preview = cachedCall?.preview || "";
      const reason = cleanText(pickLocalized(req?.displayReason, req?.reason || "", zh), 120);
      const sessionTitle = getSessionTitle(sid);

      const subtitleParts = [];
      if (sessionTitle) subtitleParts.push(sessionTitle);
      if (reason) subtitleParts.push(reason);
      const body =
        subtitleParts.join(" · ") ||
        (zh ? `请求执行 ${toolName}，请确认是否放行` : `Approval requested for ${toolName}`);

      emitNotify({
        requestId,
        kind: "approval",
        title: zh ? "需要审批" : "Approval Required",
        badge: toolName,
        body,
        preview,
        sessionId: sid,
        allowLabel: zh ? "允许" : "Allow",
        rejectLabel: zh ? "拒绝" : "Reject",
        canDecide: true,
        urgent: true
      });

      return new Promise((resolve, reject) => {
        let settled = false;

        const cleanup = () => {
          pendingToastDecisions.delete(requestId);
          if (req?.signal) {
            req.signal.removeEventListener("abort", onAbort);
          }
        };

        const onAbort = () => {
          if (settled) return;
          settled = true;
          cleanup();
          dismissToast(requestId);
          resolve("cancelled");
        };

        if (req?.signal) {
          if (req.signal.aborted) {
            cleanup();
            dismissToast(requestId);
            resolve("cancelled");
            return;
          }
          req.signal.addEventListener("abort", onAbort, { once: true });
        }

        pendingToastDecisions.set(requestId, {
          resolveDecision(decision) {
            if (settled) return;
            settled = true;
            cleanup();
            const outcome = decision === "allow" ? "allowed-once" : "rejected";
            cancelMatchingRemoteEvent("approval/request", req, sid, callId);
            resolve(outcome);
          }
        });

        Promise.resolve()
          .then(() => next())
          .then(
            (outcome) => {
              if (settled) return;
              settled = true;
              cleanup();
              dismissToast(requestId);
              resolve(outcome);
            },
            (err) => {
              if (settled) return;
              settled = true;
              cleanup();
              dismissToast(requestId);
              reject(err);
            }
          );
      });
    }),
    { prepend: true, global: true }
  );

  // 2. Interactive User Questions / Plan Review / Approval-Intent Waterfall
  ctx.on(
    "user-questions/request",
    trackRequest("user-questions/request", (req, next) => {
      const sid = req?.agent?.id ? String(req.agent.id) : "";
      const questions = Array.isArray(req?.questions) ? req.questions : [];
      const first = questions[0];
      const intent = first?.intent;
      const intentKind = intent?.kind;
      const isApprovalIntent = intentKind === "plan-review" || intentKind === "approval";

      const shouldNotify =
        trayStream &&
        currentSettings.notifyEnabled &&
        ((isApprovalIntent && currentSettings.notifyOnApproval) ||
          (!isApprovalIntent && currentSettings.notifyOnQuestion));

      if (!shouldNotify) {
        return next();
      }
      if (req?.signal?.aborted) {
        return Promise.reject(new Error("aborted"));
      }

      const zh = isZhLocale();
      const sessionTitle = getSessionTitle(sid);
      const requestId = crypto.randomUUID();

      let kind = "question";
      let title = zh ? "等待回复" : "Input Required";
      let badge = zh ? "提问" : "Question";
      let body = cleanText(
        first?.question || (zh ? "Agent 提出了问题，请查看回复" : "Agent asked a question"),
        140
      );
      let preview = cleanMultiline(first?.detail || "", 4, 280);
      let canDecide = false;
      let allowValue = "";
      let rejectValue = "";
      let allowLabel = zh ? "允许" : "Allow";
      let rejectLabel = zh ? "拒绝" : "Reject";

      if (intentKind === "plan-review" && questions.length === 1 && first?.id && intent.approve) {
        kind = "approval";
        title = zh ? "计划评审" : "Plan Review";
        badge = "plan";
        const declineOpt = Array.isArray(first.options)
          ? first.options.find((o) => o && o.label && o.label !== intent.approve)
          : null;
        const planFallback = zh ? "请审阅执行计划" : "Please review the execution plan";
        body = sessionTitle
          ? `${sessionTitle} · ${cleanText(first.question || planFallback, 100)}`
          : cleanText(first.question || planFallback, 120);
        preview = cleanMultiline(first.detail || first.question || "", 4, 280);
        if (declineOpt) {
          canDecide = true;
          allowValue = intent.approve;
          rejectValue = declineOpt.label;
          allowLabel = zh ? "批准计划" : "Approve";
          rejectLabel = zh ? "拒绝" : "Reject";
        }
      } else if (intentKind === "approval" && questions.length === 1 && first?.id && intent.approve && intent.reject) {
        kind = "approval";
        title = zh ? "需要授权" : "Authorization Required";
        badge = intent.subject?.name || "approval";
        const qText = pickLocalized(intent.display?.question, first.question || "", zh);
        const dText = pickLocalized(intent.display?.detail, first.detail || "", zh);
        body = sessionTitle ? `${sessionTitle} · ${cleanText(qText, 100)}` : cleanText(qText, 120);
        preview = cleanMultiline(dText, 4, 280);
        canDecide = true;
        allowValue = intent.approve;
        rejectValue = intent.reject;
        allowLabel = cleanText(pickLocalized(intent.display?.approve, zh ? "允许" : "Allow", zh), 12);
        rejectLabel = zh ? "拒绝" : "Reject";
      } else if (sessionTitle) {
        body = `${sessionTitle} · ${body}`;
      }

      emitNotify({
        requestId,
        kind,
        title,
        badge,
        body,
        preview,
        sessionId: sid,
        allowLabel,
        rejectLabel,
        canDecide,
        urgent: true
      });

      if (!canDecide) {
        let onAbortNonDecidable = null;
        if (req?.signal) {
          onAbortNonDecidable = () => dismissToast(requestId);
          req.signal.addEventListener("abort", onAbortNonDecidable, { once: true });
        }
        return Promise.resolve()
          .then(() => next())
          .finally(() => {
            if (req?.signal && onAbortNonDecidable) {
              req.signal.removeEventListener("abort", onAbortNonDecidable);
            }
            dismissToast(requestId);
          });
      }

      return new Promise((resolve, reject) => {
        let settled = false;
        const callId = req?.wait?.callId || intent?.callId;

        const cleanup = () => {
          pendingToastDecisions.delete(requestId);
          if (req?.signal) req.signal.removeEventListener("abort", onAbort);
        };

        const onAbort = () => {
          if (settled) return;
          settled = true;
          cleanup();
          dismissToast(requestId);
          const reason = req?.signal?.reason;
          reject(reason instanceof Error && /abort/i.test(reason.message) ? reason : new Error("aborted"));
        };

        if (req?.signal) {
          if (req.signal.aborted) {
            onAbort();
            return;
          }
          req.signal.addEventListener("abort", onAbort, { once: true });
        }

        pendingToastDecisions.set(requestId, {
          resolveDecision(decision) {
            if (settled) return;
            settled = true;
            cleanup();
            const chosen = decision === "allow" ? allowValue : rejectValue;
            cancelMatchingRemoteEvent("user-questions/request", req, sid, callId);
            resolve({
              answers: [{ id: first.id, selected: [chosen] }]
            });
          }
        });

        Promise.resolve()
          .then(() => next())
          .then(
            (ans) => {
              if (settled) return;
              settled = true;
              cleanup();
              dismissToast(requestId);
              resolve(ans);
            },
            (err) => {
              if (settled) return;
              settled = true;
              cleanup();
              dismissToast(requestId);
              reject(err);
            }
          );
      });
    }),
    { prepend: true, global: true }
  );

  // 3. Durable Session Events (Titles, Tool Call Previews, Turn Completions)
  ctx.on(
    "session/event",
    (session, event) => {
      try {
        if (!session || !event) return;
        const sid = String(session.id || "");
        const isSubagent = session.header?.origin === "subagent";
        if (sid && event.type === "turn/start") {
          activeTurns.add(sid);
          syncActivity();
        } else if (event.type === "turn/end" && activeTurns.delete(sid)) {
          syncActivity();
        }
        if (event.type === "session/title") {
          const t = event.data?.title;
          if (typeof t === "string" && t.trim()) {
            setBoundedMap(sessionTitles, sid, t.trim(), 200);
            syncActivity();
          }
          return;
        }
        if (!trayStream || !currentSettings.notifyEnabled) return;
        if (event.type === "turn/start") {
          setBoundedMap(turnStartTimes, sid, Date.now(), 200);
          setBoundedMap(turnHadStep, sid, false, 200);
          lastAssistantPreview.delete(sid);
          return;
        }
        if (event.type === "step/start") {
          setBoundedMap(turnHadStep, sid, true, 200);
          return;
        }
        if (event.type === "assistant/message") {
          const msg = event.data?.message;
          if (!isSubagent && currentSettings.notifyOnComplete) {
            const preview = extractMessagePreview(msg);
            if (preview) setBoundedMap(lastAssistantPreview, sid, preview, 200);
          }

          // Index compact tool-call previews by session and callId (never store raw multi-KB/MB arguments)
          if (currentSettings.notifyOnApproval && Array.isArray(msg?.content)) {
            for (const block of msg.content) {
              if (block && block.type === "tool-call" && block.id) {
                const cid = String(block.id);
                setBoundedMap(
                  toolCallCache,
                  previewKey(sid, cid),
                  {
                    name: block.name || "",
                    preview: formatToolArgsPreview(block.arguments, isZhLocale())
                  },
                  120
                );
              }
            }
          }
          return;
        }
        if (event.type === "approval/asked") {
          if (!currentSettings.notifyOnApproval) return;
          const zh = isZhLocale();
          const toolName = event.data?.toolName || (zh ? "操作" : "action");
          const cid = event.data?.callId ? String(event.data.callId) : "";
          const dedupeKey = `${sid}:${toolName}:${cid}`;
          const lastTs = recentApprovalNotify.get(dedupeKey) || 0;
          if (Date.now() - lastTs > 1500) {
            const sessionTitle = getSessionTitle(sid, session);
            const reason = cleanText(event.data?.reason || "", 120);
            const cached = cid ? toolCallCache.get(previewKey(sid, cid)) : null;
            emitNotify({
              kind: "approval",
              title: zh ? "需要审批" : "Approval Required",
              badge: toolName,
              body:
                [sessionTitle, reason].filter(Boolean).join(" · ") ||
                (zh ? `请求执行 ${toolName}` : `Requested ${toolName}`),
              preview: cached?.preview || "",
              sessionId: sid,
              canDecide: false,
              urgent: true
            });
          }
          return;
        }
        if (event.type === "turn/end") {
          const startedAt = turnStartTimes.get(sid);
          const hadStep = turnHadStep.get(sid) === true;
          const preview = lastAssistantPreview.get(sid) || "";
          turnStartTimes.delete(sid);
          turnHadStep.delete(sid);
          lastAssistantPreview.delete(sid);

          if (isSubagent) return;
          const reason = event.data?.reason;
          const reasonKind = reason?.kind;
          if (reasonKind === "aborted" || reasonKind === "interrupted" || reasonKind === "forked") {
            return;
          }

          const zh = isZhLocale();
          const sessionTitle = getSessionTitle(sid, session);
          const durationText = startedAt ? formatDuration(Date.now() - startedAt) : "";

          if (reasonKind === "completed") {
            if (!hadStep || !currentSettings.notifyOnComplete) return;
            emitNotify({
              kind: "completed",
              title: zh ? "任务完成" : "Task Completed",
              badge: durationText,
              body:
                [sessionTitle, preview].filter(Boolean).join(" · ") ||
                (zh ? "点击打开窗口查看结果" : "Click to view result"),
              sessionId: sid,
              urgent: false
            });
          } else if (reasonKind === "error") {
            if (!currentSettings.notifyOnError) return;
            const errMsg = cleanText(
              reason?.error?.message || (zh ? "执行发生异常" : "Execution error occurred"),
              140
            );
            emitNotify({
              kind: "error",
              title: zh ? "执行出错" : "Execution Error",
              badge: "error",
              body: [sessionTitle, errMsg].filter(Boolean).join(" · "),
              sessionId: sid,
              urgent: true
            });
          } else if (reasonKind === "max-tokens") {
            if (!currentSettings.notifyOnError) return;
            emitNotify({
              kind: "warning",
              title: zh ? "达到输出上限" : "Output Limit Reached",
              badge: "max-tokens",
              body: sessionTitle
                ? `${sessionTitle} · ${zh ? "回复已达到单次上限" : "Response reached single-turn output limit"}`
                : zh
                ? "回复已达到单次输出上限"
                : "Response reached single-turn output limit",
              sessionId: sid,
              urgent: false
            });
          }
        }
      } catch {
        // ignore observer errors
      }
    },
    { global: true }
  );

  ctx.on(
    "session/disposed",
    (session) => {
      const sid = session?.id ? String(session.id) : "";
      if (!sid) return;
      if (activeTurns.delete(sid)) syncActivity();
      sessionTitles.delete(sid);
      turnStartTimes.delete(sid);
      turnHadStep.delete(sid);
      lastAssistantPreview.delete(sid);
    },
    { global: true }
  );

  // ---- Fenced HTTP API for DSH Web Settings & Tray IPC ----
  ctx.inject(["webServer", "connection"], (wctx) => {
    const profileName = ctx.get?.("profileContext")?.name || currentSettings.profile;
    let bridge;
    if (!launchedByWebDesk && process.platform === "win32" && typeof wctx.webServer.getOrigin === "function") {
      wctx.effect(() => {
        let disposed = false;
        const onError = err => console.warn("[dsh-webdesk] Local tray connection unavailable:", err.message);
        // Wait for the listener to bind, including when dsh chooses an ephemeral port.
        Promise.resolve(wctx.get?.("loader")?.await?.()).then(() => {
          if (disposed || typeof wctx.connection.authenticatedUrl !== "function") return;
          const origin = wctx.webServer.getOrigin();
          bridge = serveWebBridge({
            profile: profileName,
            origin,
            authenticatedUrl: () => wctx.connection.authenticatedUrl(origin),
            onConnect(socket, secret) {
              trayStream = socket;
              ipcSecret = secret;
              pushConfigToTray();
              startMonitoring();
            },
            onDisconnect() {
              stopMonitoring();
              trayStream = null;
              ipcSecret = "";
            },
            onError
          });
        }).catch(onError);
        return () => { disposed = true; stopMonitoring(); bridge?.close(); };
      }, "dsh-webdesk: share the current local web service");
    }
    const admitted = (verdict) =>
      !(verdict !== null && typeof verdict === "object" && "rejection" in verdict);

    let admitThroughProvider;
    wctx.inject(["connection.authentication"], (providerCtx) => {
      const conn = providerCtx.connection;
      if (typeof conn?.admit === "function") {
        admitThroughProvider = (req) => admitted(conn.admit.call(conn, req));
      }
    });

    const fence = (req) => {
      const conn = wctx.connection;
      if (typeof conn?.requestRejection === "function") {
        return conn.requestRejection.call(conn, req) === undefined;
      }
      if (admitThroughProvider !== undefined) {
        return admitThroughProvider(req);
      }
      if (typeof conn?.admit === "function") {
        return admitted(conn.admit.call(conn, req));
      }
      return false;
    };

    const handleRoute = async (req, res) => {
      let url;
      try {
        url = new URL(req.url || "/", "http://dsh.internal");
      } catch {
        writeJson(res, 400, { ok: false, error: "Invalid request URL" });
        return;
      }
      const subPath = url.pathname.slice(API_PREFIX.length) || "/";

      if (req.method === "POST" && subPath === "/tray-plugin") {
        const supplied = req.headers?.["x-dsh-webdesk-secret"];
        if (!ipcSecret || typeof supplied !== "string" || !safeSecretEqual(supplied, ipcSecret)) {
          writeJson(res, 403, { ok: false });
          return;
        }
        try {
          const body = await readJsonBody(req);
          if (!currentSettings.allowTraySwitches || typeof body?.id !== "string" ||
              Object.keys(body).some(key => key !== "id" && key !== "enabled") ||
              (body.enabled !== undefined && typeof body.enabled !== "boolean")) {
            writeJson(res, 400, { ok: false });
            return;
          }
          const result = await tray.control(currentSettings.trayPlugins, body.id, body.enabled);
          writeJson(res, result.reason === "unsupported" ? 400 : 200, result);
        } catch {
          writeJson(res, 400, { ok: false });
        }
        return;
      }

      // Internal native-tray decision callback authenticated via per-launch IPC secret
      if (req.method === "POST" && subPath === "/decision") {
        const rawHdr = req.headers?.["x-dsh-webdesk-secret"];
        const suppliedSecret = Array.isArray(rawHdr) ? rawHdr[0] : rawHdr;
        if (suppliedSecret !== undefined && String(suppliedSecret).length > 0) {
          if (!ipcSecret || !safeSecretEqual(suppliedSecret, ipcSecret)) {
            writeJson(res, 403, { ok: false, error: "Forbidden" });
            return;
          }
        } else if (suppliedSecret !== undefined) {
          // Empty x-dsh-webdesk-secret header supplied: reject directly without falling through
          writeJson(res, 403, { ok: false, error: "Forbidden" });
          return;
        } else if (!fence(req) || !isValidSameOrigin(req)) {
          writeJson(res, 403, { ok: false, error: "Forbidden" });
          return;
        }
        try {
          const body = await readJsonBody(req);
          const requestId = String(body.requestId || "");
          const decision = body.decision;
          if (!requestId || (decision !== "allow" && decision !== "reject")) {
            writeJson(res, 400, { ok: false, error: "Expected a requestId and an allow or reject decision" });
            return;
          }
          const entry = pendingToastDecisions.get(requestId);
          if (!entry) {
            writeJson(res, 200, { ok: true, resolved: false, reason: "already-settled" });
            return;
          }
          entry.resolveDecision(decision);
          writeJson(res, 200, { ok: true, resolved: true, decision });
        } catch (err) {
          writeJson(res, 400, { ok: false, error: err instanceof Error ? err.message : String(err) });
        }
        return;
      }

      if (!fence(req) || !isValidSameOrigin(req)) {
        writeJson(res, 403, { ok: false, error: "Forbidden" });
        return;
      }

      try {
        if (req.method === "GET" && subPath === "/icon.png") {
          const png = pixelPng();
          res.writeHead(200, { "Content-Type": "image/png", "Content-Length": png.length, "Cache-Control": "private, max-age=3600" });
          res.end(png);
          return;
        }

        if (req.method === "GET" && (subPath === "/state" || subPath === "/")) {
          const shortcuts = await getShortcutStatus();
          const runtime = getRuntimeStatus();
          writeJson(res, 200, {
            ok: true,
            settings: settingsForClient(),
            runtime: {
              ...runtime,
              isManagedByTray: Boolean(trayStream),
              attached: Boolean(trayStream) && !launchedByWebDesk,
              canAttach: Boolean(bridge),
              activeProfile: profileName,
              shortcuts
            }
          });
          return;
        }

        if (req.method === "POST" && subPath === "/settings") {
          const patch = await readJsonBody(req);
          currentSettings = saveSettings(patch, currentSettings);
          pushConfigToTray();
          writeJson(res, 200, { ok: true, settings: settingsForClient() });
          return;
        }

        // Silent live sync of DSH General Appearance theme from client DOM/theme store
        if (req.method === "POST" && subPath === "/theme") {
          const body = await readJsonBody(req);
          let mode = null;
          if (body.mode === "dark" || body.mode === "light" || body.mode === "system") {
            mode = body.mode;
          } else if (currentSettings.dshThemeMode !== "system") {
            if (body.resolvedDark === true) mode = "dark";
            else if (body.resolvedDark === false) mode = "light";
          }
          if (mode && currentSettings.dshThemeMode !== mode) {
            currentSettings = saveSettings({ dshThemeMode: mode }, currentSettings);
            pushConfigToTray();
          }
          writeJson(res, 200, { ok: true, dshThemeMode: currentSettings.dshThemeMode });
          return;
        }

        if (req.method === "POST" && subPath === "/shortcut") {
          const body = await readJsonBody(req);
          const target = typeof body.target === "string" ? body.target : "";
          if (target !== "startMenu" && target !== "startup" && target !== "desktop") {
            writeJson(res, 400, { ok: false, error: `Invalid shortcut target: ${target}` });
            return;
          }
          if (typeof body.enabled !== "boolean") {
            writeJson(res, 400, { ok: false, error: "Expected a boolean enabled flag" });
            return;
          }
          const shortcuts = await setShortcut(target, body.enabled);
          const runtime = getRuntimeStatus();
          writeJson(res, 200, { ok: true, shortcuts, runtime });
          return;
        }

        if (req.method === "POST" && subPath === "/test-notify") {
          const body = await readJsonBody(req);
          const zh = isZhLocale();
          const rawKind = body.kind === undefined ? "approval" : body.kind;
          if (typeof rawKind !== "string") {
            writeJson(res, 400, { ok: false, error: "Invalid notification kind" });
            return;
          }
          const kind = rawKind === "complete" ? "completed" : rawKind;
          if (kind !== "approval" && kind !== "completed" && kind !== "question" && kind !== "error") {
            writeJson(res, 400, { ok: false, error: `Invalid notification kind: ${rawKind}` });
            return;
          }
          const requestId = `preview-${crypto.randomUUID()}`;

          if (kind === "approval") {
            pendingToastDecisions.set(requestId, {
              isPreview: true,
              resolveDecision(decision) {
                pendingToastDecisions.delete(requestId);
                emitNotify({
                  kind: decision === "allow" ? "completed" : "warning",
                  title:
                    decision === "allow"
                      ? zh ? "已允许（预览测试）" : "Allowed (Preview)"
                      : zh ? "已拒绝（预览测试）" : "Rejected (Preview)",
                  badge: "preview",
                  body:
                    decision === "allow"
                      ? zh
                        ? "实际任务中将立即放行工具并继续在后台执行"
                        : "In a live task, the tool would run immediately in the background"
                      : zh
                      ? "实际任务中将拒绝该操作并通知 Agent"
                      : "In a live task, the operation would be rejected and the agent notified",
                  force: true
                });
              }
            });
            setTimeout(() => pendingToastDecisions.delete(requestId), 60000).unref?.();
          }

          const samples = {
            approval: {
              requestId,
              kind: "approval",
              title: zh ? "需要审批" : "Approval Required",
              badge: "pwsh",
              body: zh
                ? "重构托盘启动器 · Agent 请求在工作区执行命令"
                : "Tray launcher refactor · Agent requested command execution",
              preview: "[dsh-webdesk]\n$ npm test && git status --short",
              allowLabel: zh ? "允许" : "Allow",
              rejectLabel: zh ? "拒绝" : "Reject",
              canDecide: true,
              urgent: true
            },
            completed: {
              kind: "completed",
              title: zh ? "任务完成" : "Task Completed",
              badge: "14s",
              body: zh
                ? "重构托盘启动器 · 已完成全部代码修改与单元测试验证。"
                : "Tray launcher refactor · All changes and unit tests completed.",
              urgent: false
            },
            question: {
              kind: "question",
              title: zh ? "等待回复" : "Input Required",
              badge: zh ? "提问" : "Question",
              body: zh
                ? "重构托盘启动器 · Agent 提出了问题，请查看回复"
                : "Tray launcher refactor · Agent asked a question",
              urgent: true
            },
            error: {
              kind: "error",
              title: zh ? "执行出错" : "Execution Error",
              badge: "error",
              body: zh
                ? "重构托盘启动器 · 模拟执行异常提醒"
                : "Tray launcher refactor · Sample execution error notification",
              urgent: true
            }
          };
          const chosen = samples[kind];
          const sent = emitNotify({ ...chosen, force: true });
          writeJson(res, 200, {
            ok: true,
            delivered: sent,
            message: sent
              ? zh
                ? "已发送 Windows 原生通知，请在系统右下角或通知中心查看"
                : "Windows notification sent — check the bottom-right corner or Action Center"
              : zh
              ? "当前处于普通浏览器模式，请通过托盘版启动后预览"
              : "Running in browser mode — launch via DSH WebDesk tray shell to preview"
          });
          return;
        }

        if (req.method === "POST" && subPath === "/action") {
          const body = await readJsonBody(req);
          const action = typeof body.action === "string" ? body.action : "";
          if (action === "show-log" || action === "release-window" || action === "restart-dsh") {
            const sent = sendToTray(CMD_PREFIX, { action });
            writeJson(res, 200, { ok: true, delivered: sent });
            return;
          }
          if (action === "launch-tray") {
            if (!bridge) {
              writeJson(res, 409, { ok: false, error: "Open DeepSeek Harness from the Start menu or a local dsh web session." });
              return;
            }
            const launched = await launchTrayProcess(["--profile", profileName, "--attach-port", String(bridge.port)]);
            // A running tray can belong to a different port of this profile.
            // Report the actual connection, never imply the current page attached on spawn alone.
            for (let i = 0; i < 30 && !trayStream; i++) await delay(100);
            writeJson(res, 200, { ok: true, launched, connected: Boolean(trayStream) });
            return;
          }
          writeJson(res, 400, { ok: false, error: `Unknown action: ${action}` });
          return;
        }

        writeJson(res, 404, { ok: false, error: "Not found" });
      } catch (err) {
        const status = err && typeof err === "object" && err.status === 400 ? 400 : 500;
        writeJson(res, status, {
          ok: false,
          error: err instanceof Error ? err.message : String(err)
        });
      }
    };

    wctx.effect(
      () =>
        wctx.webServer.register({
          kind: "prefix",
          path: API_PREFIX,
          handler: handleRoute
        }),
      "dsh-webdesk: api routes"
    );
  });
}
