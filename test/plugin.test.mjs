import { after, afterEach, beforeEach, describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { EventEmitter } from "node:events";

const tmpHome = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-webdesk-plugin-test-"));
const prevEnv = {
  DSH_HOME: process.env.DSH_HOME,
  DSH_WEBDESK_LAUNCHER: process.env.DSH_WEBDESK_LAUNCHER,
  DSH_WEBDESK_IPC_SECRET: process.env.DSH_WEBDESK_IPC_SECRET
};

process.env.DSH_HOME = tmpHome;
process.env.DSH_WEBDESK_LAUNCHER = "1";
process.env.DSH_WEBDESK_IPC_SECRET = "test-secret-64-bytes-token";

const { apply } = await import("../lib/index.js");
const {
  DEFAULT_SETTINGS,
  getSettingsFilePath,
  loadSettings,
  sanitizeSettings,
  saveSettings
} = await import("../lib/defaults.js");

const disposers = [];
afterEach(() => { while (disposers.length) disposers.pop()(); });
const capturedNotify = [];
const capturedConfig = [];
const capturedDismiss = [];
const origWrite = process.stdout.write.bind(process.stdout);

process.stdout.write = (chunk, ...rest) => {
  const text = String(chunk);
  if (text.startsWith("__DSH_WEBDESK_NOTIFY__ ")) {
    capturedNotify.push(JSON.parse(text.slice("__DSH_WEBDESK_NOTIFY__ ".length).trim()));
    return true;
  }
  if (text.startsWith("__DSH_WEBDESK_CONFIG__ ")) {
    capturedConfig.push(JSON.parse(text.slice("__DSH_WEBDESK_CONFIG__ ".length).trim()));
    return true;
  }
  if (text.startsWith("__DSH_WEBDESK_DISMISS__ ")) {
    capturedDismiss.push(JSON.parse(text.slice("__DSH_WEBDESK_DISMISS__ ".length).trim()));
    return true;
  }
  if (text.startsWith("[dsh-webdesk]")) return true;
  return origWrite(chunk, ...rest);
};

after(() => {
  process.stdout.write = origWrite;
  for (const [k, v] of Object.entries(prevEnv)) {
    if (v === undefined) delete process.env[k];
    else process.env[k] = v;
  }
  fs.rmSync(tmpHome, { recursive: true, force: true });
});

function createMockPlugin({
  allowAuth = true,
  initialSettingsDocs = [],
  launcher = "1",
  ipcSecret = "test-secret-64-bytes-token"
} = {}) {
  process.env.DSH_WEBDESK_LAUNCHER = launcher;
  process.env.DSH_WEBDESK_IPC_SECRET = ipcSecret;

  const listeners = new Map();
  const settingsListeners = [];
  let settingsDocs = initialSettingsDocs;
  let registeredRoute = null;
  let authAllowed = allowAuth;
  const cancelledGatewayEvents = [];
  const pendingRemoteEvents = new Map();

  const mockCtx = {
    fiber: {},
    get: () => ({ name: "web" }),
    on(event, fn, options) {
      if (!listeners.has(event)) listeners.set(event, []);
      listeners.get(event).push({ fn, options });
      return () => true;
    },
    effect(fn) {
      const dispose = fn();
      if (typeof dispose === "function") disposers.push(dispose);
      return () => {};
    },
    inject(deps, cb) {
      if (deps.includes("settings")) {
        cb({
          settings: {
            configure() {},
            describe() {
              return settingsDocs;
            }
          },
          on(event, fn) {
            if (event === "settings/document-updated") {
              settingsListeners.push(fn);
            }
            return () => true;
          }
        });
      }
      if (deps.includes("typertGateway")) {
        cb({
          typertGateway: {
            pendingRemoteEvents,
            cancelRemoteEvent(pending) {
              pendingRemoteEvents.delete(pending.id);
              cancelledGatewayEvents.push(pending.id);
            }
          }
        });
      }
      if (deps.includes("webServer")) {
        cb({
          connection: {
            admit: () => (authAllowed ? {} : { rejection: "unauthorized" })
          },
          webServer: {
            register(route) {
              registeredRoute = route;
              return () => {};
            }
          },
          effect(fn) {
            fn();
            return () => {};
          },
          inject() {}
        });
      }
    }
  };

  apply(mockCtx);

  async function invokeApi(method, subPath, bodyObj, headers = {}) {
    const req = new EventEmitter();
    req.method = method;
    req.url = `/dsh-webdesk/api${subPath}`;
    req.headers = headers;
    let statusCode = 0;
    let responseHeaders = {};
    let rawOut = "";
    const res = {
      writeHead(code, hdrs = {}) {
        statusCode = code;
        responseHeaders = hdrs;
      },
      end(chunk) {
        rawOut += chunk || "";
      }
    };
    const promise = registeredRoute.handler(req, res);
    if (bodyObj !== undefined) {
      const payload = typeof bodyObj === "string" ? bodyObj : JSON.stringify(bodyObj);
      req.emit("data", Buffer.from(payload, "utf8"));
    }
    req.emit("end");
    await promise;
    return { status: statusCode, headers: responseHeaders, data: JSON.parse(rawOut) };
  }

  return {
    listeners,
    registeredRoute,
    pendingRemoteEvents,
    cancelledGatewayEvents,
    setAuthAllowed(v) {
      authAllowed = v;
    },
    setSettingsDocs(nextDocs, updatedNs = "locale") {
      settingsDocs = nextDocs;
      for (const fn of settingsListeners) fn(updatedNs);
    },
    invokeApi
  };
}

describe("Settings sanitization & atomic persistence", () => {
  beforeEach(() => {
    fs.rmSync(tmpHome, { recursive: true, force: true });
    fs.mkdirSync(tmpHome, { recursive: true });
  });

  it("enforces bounds, host/profile regexes, extraArgs stripping, and theme modes", () => {
    const cleaned = sanitizeSettings({
      port: 99999,
      host: "127.0.0.1 && calc.exe",
      profile: "bad profile /../",
      extraArgs: "--foo\r\n--bar\0",
      dshThemeMode: "light",
      toastDurationSec: 12,
      releaseOnClose: false
    });
    assert.equal(cleaned.port, DEFAULT_SETTINGS.port);
    assert.equal(cleaned.host, DEFAULT_SETTINGS.host);
    assert.equal(cleaned.profile, DEFAULT_SETTINGS.profile);
    assert.equal(cleaned.extraArgs, "--foo --bar");
    assert.equal(cleaned.dshThemeMode, "light");
    assert.equal(cleaned.toastDurationSec, 12);
    assert.equal(cleaned.releaseOnClose, false);

    // Port lower & upper boundaries + non-integer rejection
    assert.equal(sanitizeSettings({ port: 1023 }).port, DEFAULT_SETTINGS.port);
    assert.equal(sanitizeSettings({ port: 65536 }).port, DEFAULT_SETTINGS.port);
    assert.equal(sanitizeSettings({ port: 3080.5 }).port, DEFAULT_SETTINGS.port);
    assert.equal(sanitizeSettings({ port: 1024 }).port, 1024);
    assert.equal(sanitizeSettings({ port: 65535 }).port, 65535);

    // toastDurationSec bounds [3, 30] and rounding
    assert.equal(sanitizeSettings({ toastDurationSec: 2 }).toastDurationSec, DEFAULT_SETTINGS.toastDurationSec);
    assert.equal(sanitizeSettings({ toastDurationSec: 31 }).toastDurationSec, DEFAULT_SETTINGS.toastDurationSec);
    assert.equal(sanitizeSettings({ toastDurationSec: 3 }).toastDurationSec, 3);
    assert.equal(sanitizeSettings({ toastDurationSec: 30 }).toastDurationSec, 30);
    assert.equal(sanitizeSettings({ toastDurationSec: "14.6" }).toastDurationSec, 15);
    assert.equal(sanitizeSettings({ toastDurationSec: "" }).toastDurationSec, DEFAULT_SETTINGS.toastDurationSec);

    // Valid profile & IPv6 host + invalid dshThemeMode + silentStart modes & legacy autoOpen migration
    const valid = sanitizeSettings({
      profile: "work.dev_1-test",
      host: "[::1]",
      dshThemeMode: "neon",
      silentStart: "ALWAYS",
      extraArgs: "a".repeat(600)
    });
    assert.equal(valid.profile, "work.dev_1-test");
    assert.equal(valid.host, "[::1]");
    assert.equal(valid.dshThemeMode, "system");
    assert.equal(valid.silentStart, "always");
    assert.equal("autoOpen" in valid, false);
    assert.equal(valid.extraArgs.length, 500);

    assert.equal(sanitizeSettings({}).silentStart, "startup");
    assert.equal(sanitizeSettings({ silentStart: "off" }).silentStart, "off");
    assert.equal(sanitizeSettings({ silentStart: "startup" }).silentStart, "startup");
    assert.equal(sanitizeSettings({ silentStart: "never" }).silentStart, "startup");
    assert.equal(sanitizeSettings({ autoOpen: false }).silentStart, "always");
    assert.equal(sanitizeSettings({ autoOpen: true }).silentStart, "startup");
    assert.equal(sanitizeSettings({ silentStart: "off", autoOpen: false }).silentStart, "off");
  });

  it("falls back cleanly on corrupted JSON or non-plain-object settings files", () => {
    const settingsPath = getSettingsFilePath();
    fs.mkdirSync(path.dirname(settingsPath), { recursive: true });

    fs.writeFileSync(settingsPath, "{not valid json", "utf8");
    assert.deepEqual(loadSettings(), DEFAULT_SETTINGS);

    fs.writeFileSync(settingsPath, '["unexpected", "array"]', "utf8");
    assert.deepEqual(loadSettings(), DEFAULT_SETTINGS);

    fs.writeFileSync(settingsPath, "null", "utf8");
    assert.deepEqual(loadSettings(), DEFAULT_SETTINGS);
  });

  it("reads v1 options on upgrade without replacing an existing WebDesk profile", () => {
    const legacy = path.join(tmpHome, "dsh-lite");
    fs.mkdirSync(legacy);
    const old = path.join(legacy, "settings.json");
    fs.writeFileSync(old, JSON.stringify({ silentStart: "always", releaseOnClose: false }));
    assert.equal(loadSettings().silentStart, "always");
    assert.ok(!fs.existsSync(getSettingsFilePath()));
    saveSettings({ silentStart: "off" });
    assert.equal(loadSettings().silentStart, "off");
    assert.equal(loadSettings().releaseOnClose, false);
    assert.equal(JSON.parse(fs.readFileSync(old)).silentStart, "always");
  });

  it("prefers the last Desk profile over Lite and preserves the original options when upgrading", () => {
    for (const [dir, port] of [["dsh-lite", 3321], ["dsh-desk", 4432]]) {
      fs.mkdirSync(path.join(tmpHome, dir));
      fs.writeFileSync(path.join(tmpHome, dir, "settings.json"), JSON.stringify({ port, silentStart: "always" }));
    }
    assert.equal(loadSettings().port, 4432);
    saveSettings({ port: 5553 });
    assert.equal(loadSettings().silentStart, "always");
    assert.equal(loadSettings().port, 5553);
    assert.equal(JSON.parse(fs.readFileSync(path.join(tmpHome, "dsh-desk", "settings.json"))).port, 4432);
  });

  it("persists recovery and on-demand overrides independently and rejects invalid values", () => {
    assert.equal(loadSettings().lazyWindowsMcp, true);
    assert.equal(loadSettings().recoverBackend, true);
    saveSettings({ lazyWindowsMcp: false });
    assert.equal(loadSettings().recoverBackend, true);
    saveSettings({ recoverBackend: false, lazyWindowsMcp: "true" });
    assert.equal(loadSettings().lazyWindowsMcp, false);
    assert.equal(loadSettings().recoverBackend, false);
  });

  it("saves settings atomically without leaving temporary files behind", () => {
    const saved = saveSettings({ port: 4123, notifySound: false, silentStart: "off" });
    assert.equal(saved.port, 4123);
    assert.equal(saved.notifySound, false);
    assert.equal(saved.silentStart, "off");

    const reloaded = loadSettings();
    assert.equal(reloaded.port, 4123);
    assert.equal(reloaded.notifySound, false);
    assert.equal(reloaded.silentStart, "off");

    const files = fs.readdirSync(path.dirname(getSettingsFilePath()));
    assert.deepEqual(files, ["settings.json"]);
  });
});

describe("Host plugin lifecycle, approvals, masking, and i18n", () => {
  beforeEach(() => {
    fs.rmSync(tmpHome, { recursive: true, force: true });
    fs.mkdirSync(tmpHome, { recursive: true });
    capturedNotify.length = 0;
    capturedConfig.length = 0;
    capturedDismiss.length = 0;
  });

  it("lists pending requests by session even when muted, and removes only resolved rows", async () => {
    saveSettings({ ...DEFAULT_SETTINGS, notifyEnabled: false });
    const h = createMockPlugin();
    const session = h.listeners.get("session/event")[0].fn;
    const approval = h.listeners.get("approval/request")[0].fn;
    const ask = h.listeners.get("user-questions/request")[0].fn;
    session({ id: "one" }, { type: "session/title", data: { title: "First" } });
    session({ id: "one" }, { type: "turn/start" });
    session({ id: "two" }, { type: "turn/start" });
    let allow, reply;
    const pending = approval({ agent: {id:"one"}, toolName:"Build", reason:"private input" },
      () => new Promise(resolve => { allow = resolve; }));
    const plan = ask({ agent: {id:"two"}, questions:[{ intent:{kind:"plan-review"}, question:"private plan" }] },
      () => new Promise(resolve => { reply = resolve; }));
    const tasks = () => capturedConfig.at(-1).tasks;
    assert.deepEqual(tasks().map(t=>t.kind), ["approval","plan"]);
    assert.equal(tasks()[0].label,"First");
    assert.equal(tasks()[0].sessionId,"one");
    assert.doesNotMatch(JSON.stringify(tasks()), /private/);
    reply({});
    await plan;
    assert.deepEqual(tasks().map(t=>t.kind), ["approval","running"]);
    allow("rejected");
    await pending;
    session({ id: "one" }, { type: "turn/end" });
    session({ id: "two" }, { type: "turn/end" });
    assert.deepEqual(tasks(), []);
  });

  it("counts muted approvals and questions, including a rejected handler, without showing cards", async () => {
    saveSettings({ ...DEFAULT_SETTINGS, notifyEnabled: false });
    const { listeners } = createMockPlugin();
    const approve = listeners.get("approval/request")[0].fn;
    const ask = listeners.get("user-questions/request")[0].fn;
    let finish;
    const pending = approve({}, () => new Promise(resolve => { finish = resolve; }));
    const question = ask({}, async () => { throw new Error("cancel"); });
    assert.equal(capturedConfig.at(-1).waitingRequests, 2);
    await assert.rejects(question, /cancel/);
    assert.equal(capturedConfig.at(-1).waitingRequests, 1);
    finish("rejected");
    await pending;
    assert.equal(capturedConfig.at(-1).waitingRequests, 0);
    assert.throws(() => approve({}, () => { throw new Error("stopped"); }), /stopped/);
    assert.equal(capturedConfig.at(-1).waitingRequests, 0);
    assert.equal(capturedNotify.length, 0);
  });

  it("keeps simultaneous calls in one session separate and ignores a late duplicate click", async () => {
    const { listeners, invokeApi, pendingRemoteEvents, cancelledGatewayEvents } = createMockPlugin();
    const approve = listeners.get("approval/request")[0].fn;
    let resolveBrowser;
    const calls = ["one", "two"].map(callId => {
      pendingRemoteEvents.set(callId, {
        id: callId, frame: { event: "approval/request", agentId: "shared", request: { callId } }
      });
      return approve({ agent: { id: "shared" }, toolName: "test", callId },
        () => new Promise(resolve => { if (callId === "one") resolveBrowser = resolve; }));
    });
    const [first, second] = capturedNotify;
    assert.notEqual(first.requestId, second.requestId);
    assert.equal(capturedConfig.at(-1).waitingRequests, 2);
    const send = decision => invokeApi("POST", "/decision", { requestId: second.requestId, decision },
      { "x-dsh-webdesk-secret": process.env.DSH_WEBDESK_IPC_SECRET });
    assert.equal((await send("reject")).data.resolved, true);
    assert.equal(await calls[1], "rejected");
    assert.deepEqual(cancelledGatewayEvents, ["two"]);
    assert.equal(capturedConfig.at(-1).waitingRequests, 1);
    assert.equal((await send("allow")).data.resolved, false);
    resolveBrowser("allowed-once");
    assert.equal(await calls[0], "allowed-once");
    assert.equal(capturedDismiss.at(-1).requestId, first.requestId);
    assert.equal(capturedConfig.at(-1).waitingRequests, 0);
  });

  it("preserves system theme against bare resolvedDark and syncs explicit modes", async () => {
    const harness = createMockPlugin();
    assert.ok(harness.registeredRoute && harness.registeredRoute.path === "/dsh-webdesk/api");

    const keepSysRes = await harness.invokeApi("POST", "/theme", { resolvedDark: false });
    assert.equal(keepSysRes.status, 200);
    assert.equal(loadSettings().dshThemeMode, "system");

    const themeRes = await harness.invokeApi("POST", "/theme", { mode: "light" });
    assert.equal(themeRes.status, 200);
    assert.equal(loadSettings().dshThemeMode, "light");
    assert.equal(capturedConfig.at(-1).dshThemeMode, "light");

    const backSysRes = await harness.invokeApi("POST", "/theme", { mode: "system" });
    assert.equal(backSysRes.status, 200);
    assert.equal(loadSettings().dshThemeMode, "system");
  });

  it("handles approval/request inline allow, auth rejection, typertGateway cancel, and bidirectional dismiss", async () => {
    const harness = createMockPlugin();
    const sessionHandler = harness.listeners.get("session/event")[0].fn;
    const mainSess = { id: "sess-1", header: {} };

    sessionHandler(mainSess, { type: "session/title", data: { title: "重构托盘插件" } });
    sessionHandler(mainSess, {
      type: "assistant/message",
      data: {
        message: {
          content: [
            {
              type: "tool-call",
              id: "call-101",
              name: "pwsh",
              arguments: JSON.stringify({ command: "pnpm test && git status", cwd: "C:/Users/demo/dsh-webdesk" })
            }
          ]
        }
      }
    });

    const approvalHandler = harness.listeners.get("approval/request")[0];
    sessionHandler({ id: "other-session" }, {
      type: "assistant/message",
      data: { message: { content: [{ type: "tool-call", id: "call-101", name: "pwsh",
        arguments: JSON.stringify({ command: "unrelated preview" }) }] } }
    });
    harness.pendingRemoteEvents.set("unrelated", {
      id: "unrelated",
      frame: { event: "approval/request", agentId: "sess-1", request: {} }
    });
    harness.pendingRemoteEvents.set("gw-evt-1", {
      id: "gw-evt-1",
      frame: { event: "approval/request", agentId: "sess-1", request: { callId: "call-101" } }
    });

    const approvalPromise = approvalHandler.fn(
      {
        agent: { id: "sess-1" },
        toolName: "pwsh",
        callId: "call-101",
        displayReason: { "zh-CN": "运行测试命令" }
      },
      () => new Promise(() => {})
    );

    const approvalToast = capturedNotify.at(-1);
    assert.equal(approvalToast.kind, "approval");
    assert.equal(approvalToast.canDecide, true);
    assert.equal(approvalToast.badge, "pwsh");
    assert.match(approvalToast.preview, /\$ pnpm test && git status/);

    // Unauthenticated /decision without secret AND without browser auth must be rejected (403)
    harness.setAuthAllowed(false);
    const badDecision = await harness.invokeApi("POST", "/decision", {
      requestId: approvalToast.requestId,
      decision: "allow"
    });
    assert.equal(badDecision.status, 403);

    // Valid IPC secret resolves the approval directly without browser auth
    const okDecision = await harness.invokeApi(
      "POST",
      "/decision",
      { requestId: approvalToast.requestId, decision: "allow" },
      { "x-dsh-webdesk-secret": process.env.DSH_WEBDESK_IPC_SECRET }
    );
    assert.equal(okDecision.status, 200);
    assert.equal(okDecision.data.resolved, true);
    assert.equal(await approvalPromise, "allowed-once");
    assert.deepEqual(harness.cancelledGatewayEvents, ["gw-evt-1"]);

    // Bidirectional dismiss when Web UI answers first
    harness.setAuthAllowed(true);
    let resolveWebUi;
    const approvalPromise2 = approvalHandler.fn(
      { agent: { id: "sess-1" }, toolName: "fs_write", callId: "call-102" },
      () => new Promise((r) => {
        resolveWebUi = r;
      })
    );
    const toast2 = capturedNotify.at(-1);
    await Promise.resolve();
    resolveWebUi("rejected");
    assert.equal(await approvalPromise2, "rejected");
    assert.equal(capturedDismiss.at(-1).requestId, toast2.requestId);
  });

  it("handles user-questions/request plan-review, approval intent, plain questions, and abort cleanup", async () => {
    const harness = createMockPlugin();
    const questionHandler = harness.listeners.get("user-questions/request")[0];

    // Plan review inline Reject
    const planPromise = questionHandler.fn(
      {
        agent: { id: "sess-1" },
        questions: [
          {
            id: "plan-q",
            question: "请审批重构计划",
            detail: "1. 更新外壳样式\n2. 新增弹窗直审",
            options: [{ label: "批准" }, { label: "暂不执行" }],
            intent: { kind: "plan-review", approve: "批准" }
          }
        ]
      },
      () => new Promise(() => {})
    );
    const planToast = capturedNotify.at(-1);
    assert.equal(planToast.canDecide, true);
    assert.equal(planToast.title, "计划评审");
    assert.match(planToast.preview, /更新外壳样式/);

    await harness.invokeApi(
      "POST",
      "/decision",
      { requestId: planToast.requestId, decision: "reject" },
      { "x-dsh-webdesk-secret": process.env.DSH_WEBDESK_IPC_SECRET }
    );
    const planAnswer = await planPromise;
    assert.deepEqual(planAnswer, { answers: [{ id: "plan-q", selected: ["暂不执行"] }] });

    // Authorization approval intent inline Allow
    const authIntentPromise = questionHandler.fn(
      {
        agent: { id: "sess-1" },
        questions: [
          {
            id: "auth-q",
            question: "Allow network access?",
            detail: "Fetch docs",
            options: [{ label: "Allow once" }, { label: "Deny" }],
            intent: {
              kind: "approval",
              approve: "Allow once",
              reject: "Deny",
              subject: { name: "web_fetch" },
              display: {
                question: { "zh-CN": "允许访问外网？", en: "Allow network access?" },
                detail: { "zh-CN": "读取文档", en: "Fetch docs" },
                approve: { "zh-CN": "放行", en: "Allow" }
              }
            }
          }
        ]
      },
      () => new Promise(() => {})
    );
    const authToast = capturedNotify.at(-1);
    assert.equal(authToast.canDecide, true);
    assert.equal(authToast.badge, "web_fetch");
    assert.equal(authToast.allowLabel, "放行");
    await harness.invokeApi(
      "POST",
      "/decision",
      { requestId: authToast.requestId, decision: "allow" },
      { "x-dsh-webdesk-secret": process.env.DSH_WEBDESK_IPC_SECRET }
    );
    assert.deepEqual(await authIntentPromise, { answers: [{ id: "auth-q", selected: ["Allow once"] }] });

    // Plain question (non-decidable) dismisses toast once next() resolves
    let resolveQuestion;
    const plainPromise = questionHandler.fn(
      {
        agent: { id: "sess-1" },
        questions: [{ id: "q-plain", question: "Choose port?" }]
      },
      () => new Promise((r) => {
        resolveQuestion = r;
      })
    );
    const plainToast = capturedNotify.at(-1);
    assert.equal(plainToast.kind, "question");
    assert.equal(plainToast.canDecide, false);
    await Promise.resolve();
    resolveQuestion({ answers: [{ id: "q-plain", selected: ["3080"] }] });
    await plainPromise;
    assert.equal(capturedDismiss.at(-1).requestId, plainToast.requestId);

    // Plan review abort cleans up toast without hanging
    const abortController = new AbortController();
    let rejectPlanNext;
    const abortedPlanPromise = questionHandler.fn(
      {
        agent: { id: "sess-1" },
        signal: abortController.signal,
        questions: [
          {
            id: "plan-abort",
            question: "可中止计划",
            detail: "测试 abort 清理",
            options: [{ label: "批准" }, { label: "拒绝" }],
            intent: { kind: "plan-review", approve: "批准" }
          }
        ]
      },
      () => new Promise((_, rej) => {
        rejectPlanNext = rej;
      })
    );
    const abortToast = capturedNotify.at(-1);
    await Promise.resolve();
    abortController.abort();
    assert.equal(capturedDismiss.at(-1).requestId, abortToast.requestId);
    rejectPlanNext(new Error("aborted"));
    await assert.rejects(abortedPlanPromise, /aborted/);

    // Pre-aborted req.signal on approval/request and user-questions/request must emit 0 toasts
    const beforePreAborted = capturedNotify.length;
    const preAborted = new AbortController();
    preAborted.abort();
    const approvalHandler = harness.listeners.get("approval/request")[0];
    const preApprovalOutcome = await approvalHandler.fn(
      { agent: { id: "sess-1" }, toolName: "pwsh", callId: "call-pre-abort", signal: preAborted.signal },
      () => new Promise(() => {})
    );
    assert.equal(preApprovalOutcome, "cancelled");
    await assert.rejects(
      questionHandler.fn(
        {
          agent: { id: "sess-1" },
          signal: preAborted.signal,
          questions: [{ id: "q-pre", question: "Pre-aborted?" }]
        },
        () => new Promise(() => {})
      ),
      /aborted/
    );
    assert.equal(capturedNotify.length, beforePreAborted);

    // Mid-flight approval/request abort dismisses toast and resolves cancelled
    const midAbort = new AbortController();
    const midApprovalPromise = approvalHandler.fn(
      { agent: { id: "sess-1" }, toolName: "pwsh", callId: "call-mid-abort", signal: midAbort.signal },
      () => new Promise(() => {})
    );
    const midToast = capturedNotify.at(-1);
    midAbort.abort();
    assert.equal(await midApprovalPromise, "cancelled");
    assert.equal(capturedDismiss.at(-1).requestId, midToast.requestId);
  });

  it("masks secrets in tool previews & notifications and handles aliases", async () => {
    const harness = createMockPlugin();
    const sessionHandler = harness.listeners.get("session/event")[0].fn;
    const approvalHandler = harness.listeners.get("approval/request")[0];
    const sess = { id: "sess-sec", header: {} };

    sessionHandler(sess, {
      type: "assistant/message",
      data: {
        message: {
          content: [
            {
              type: "tool-call",
              id: "call-sec-1",
              name: "pwsh",
              arguments: JSON.stringify({
                command:
                  "curl -H 'Authorization: Bearer secretToken12345' https://user:mypass@api.example.com/v1?token=abc999 --api-key=sk-1234567890abcdef API_KEY=envsecret123"
              })
            },
            {
              type: "tool-call",
              id: "call-sec-2",
              name: "edit_file",
              arguments: JSON.stringify({
                file: "src/config.js",
                edits: [{ old: "a", new: "b" }, { old: "c", new: "d" }]
              })
            },
            {
              type: "tool-call",
              id: "call-sec-3",
              name: "custom_api",
              arguments: JSON.stringify({
                apiKey: "super-secret-value",
                endpoint: "https://example.com/?access_token=xyz12345"
              })
            },
            {
              type: "tool-call",
              id: "call-sec-4",
              name: "deploy_tool",
              arguments: JSON.stringify({
                config: {
                  apiKey: "nested-key-999",
                  token: "nested-tok-888",
                  password: "nested-pw-777"
                },
                env: ["NPM_TOKEN=npm_secret_value_123", "JWT_SECRET=jwt_secret_value_456"]
              })
            }
          ]
        }
      }
    });

    const p1 = approvalHandler.fn(
      { agent: { id: "sess-sec" }, toolName: "pwsh", callId: "call-sec-1" },
      () => Promise.resolve("allowed-once")
    );
    const t1 = capturedNotify.at(-1);
    await p1;
    assert.doesNotMatch(t1.preview, /secretToken12345|mypass|abc999|sk-1234567890abcdef|envsecret123/);
    assert.match(t1.preview, /Bearer \*\*\*/);
    assert.match(t1.preview, /\?token=\*\*\*/);
    assert.match(t1.preview, /--api-key=\*\*\*/);

    const p2 = approvalHandler.fn(
      { agent: { id: "sess-sec" }, toolName: "edit_file", callId: "call-sec-2" },
      () => Promise.resolve("allowed-once")
    );
    const t2 = capturedNotify.at(-1);
    await p2;
    assert.match(t2.preview, /src\/config\.js/);
    assert.match(t2.preview, /2 edits/);

    const p3 = approvalHandler.fn(
      { agent: { id: "sess-sec" }, toolName: "custom_api", callId: "call-sec-3" },
      () => Promise.resolve("allowed-once")
    );
    const t3 = capturedNotify.at(-1);
    await p3;
    assert.doesNotMatch(t3.preview, /super-secret-value|xyz12345/);
    assert.match(t3.preview, /apiKey: \*\*\*/);
    assert.match(t3.preview, /\?access_token=\*\*\*/);

    const p4 = approvalHandler.fn(
      { agent: { id: "sess-sec" }, toolName: "deploy_tool", callId: "call-sec-4" },
      () => Promise.resolve("allowed-once")
    );
    const t4 = capturedNotify.at(-1);
    await p4;
    assert.doesNotMatch(t4.preview, /nested-key-999|nested-tok-888|nested-pw-777|npm_secret_value_123|jwt_secret_value_456/);
    assert.match(t4.preview, /NPM_TOKEN=\*\*\*/);
    assert.match(t4.preview, /JWT_SECRET=\*\*\*/);

    sessionHandler(sess, {
      type: "assistant/message",
      data: { message: { content: [{
        type: "tool-call", id: "large-write", name: "edit_file",
        arguments: JSON.stringify({ content: "a".repeat(100000) })
      }] } }
    });
    const pending = approvalHandler.fn(
      { agent: { id: sess.id }, toolName: "edit_file", callId: "large-write" },
      () => Promise.resolve("rejected")
    );
    assert.match(capturedNotify.at(-1).preview, /主窗口/);
    assert.equal(await pending, "rejected");
  });

  it("tracks active sessions for shutdown even with all notifications muted", () => {
    saveSettings({ notifyEnabled: false });
    const { listeners } = createMockPlugin();
    const onEvent = listeners.get("session/event")[0].fn;
    const dispose = listeners.get("session/disposed")[0].fn;
    onEvent({ id: "a" }, { type: "turn/start" });
    onEvent({ id: "a" }, { type: "turn/start" });
    assert.equal(capturedConfig.at(-1).activeTurns, 1);
    onEvent({ id: "b" }, { type: "turn/start" });
    assert.equal(capturedConfig.at(-1).activeTurns, 2);
    onEvent({ id: "a" }, { type: "turn/end" });
    assert.equal(capturedConfig.at(-1).activeTurns, 1);
    dispose({ id: "b" });
    assert.equal(capturedConfig.at(-1).activeTurns, 0);
    assert.equal(capturedNotify.length, 0);
  });

  it("gates approval/asked, filters subagents, and localizes EN/ZH notifications live", async () => {
    const harness = createMockPlugin({
      initialSettingsDocs: [
        { ns: "locale", value: { active: "zh-CN" } },
        { ns: "ui-theme", value: { preference: "system" } }
      ]
    });
    const sessionHandler = harness.listeners.get("session/event")[0].fn;
    const approvalHandler = harness.listeners.get("approval/request")[0];
    const mainSess = { id: "sess-loc", header: {} };

    // Turn completed & error / max-tokens + subagent filtering
    sessionHandler(mainSess, { type: "turn/start", data: { turn: 1 } });
    sessionHandler(mainSess, { type: "step/start", data: { turn: 1, step: 1 } });
    sessionHandler(mainSess, { type: "turn/end", data: { turn: 1, reason: { kind: "completed" } } });
    assert.equal(capturedNotify.at(-1).kind, "completed");
    assert.equal(capturedNotify.at(-1).title, "任务完成");

    const beforeSub = capturedNotify.length;
    const subSess = { id: "sub-1", header: { origin: "subagent" } };
    sessionHandler(subSess, { type: "turn/start", data: { turn: 1 } });
    sessionHandler(subSess, { type: "step/start", data: { turn: 1, step: 1 } });
    sessionHandler(subSess, { type: "turn/end", data: { turn: 1, reason: { kind: "completed" } } });
    assert.equal(capturedNotify.length, beforeSub);

    // Dedupe skips approval/asked immediately after approval/request for same key
    await approvalHandler.fn(
      { agent: { id: "sess-loc" }, toolName: "pwsh", callId: "call-dedupe" },
      () => Promise.resolve("allowed-once")
    );
    const countAfterReq = capturedNotify.length;
    sessionHandler(mainSess, {
      type: "approval/asked",
      data: { toolName: "pwsh", callId: "call-dedupe", reason: "duplicate" }
    });
    assert.equal(capturedNotify.length, countAfterReq);

    // Distinct callId triggers approval/asked
    sessionHandler(mainSess, {
      type: "approval/asked",
      data: { toolName: "pwsh", callId: "call-asked-1", reason: "run script" }
    });
    assert.equal(capturedNotify.length, countAfterReq + 1);
    assert.equal(capturedNotify.at(-1).canDecide, false);
    assert.equal(capturedNotify.at(-1).title, "需要审批");

    // Disable notifyOnApproval via /settings -> approval/asked suppressed
    await harness.invokeApi("POST", "/settings", { notifyOnApproval: false });
    const countDisabled = capturedNotify.length;
    sessionHandler(mainSess, {
      type: "approval/asked",
      data: { toolName: "pwsh", callId: "call-asked-2", reason: "blocked" }
    });
    assert.equal(capturedNotify.length, countDisabled);

    // Live locale & theme update via settings/document-updated
    await harness.invokeApi("POST", "/settings", { notifyOnApproval: true });
    harness.setSettingsDocs(
      [
        { ns: "locale", value: { active: "en-US" } },
        { ns: "ui-theme", value: { preference: "dark" } }
      ],
      "locale"
    );
    assert.equal(loadSettings().dshThemeMode, "dark");

    sessionHandler(mainSess, {
      type: "approval/asked",
      data: { toolName: "pwsh", callId: "call-asked-en", reason: "run build" }
    });
    assert.equal(capturedNotify.at(-1).title, "Approval Required");

    sessionHandler(mainSess, { type: "turn/start", data: { turn: 2 } });
    sessionHandler(mainSess, { type: "step/start", data: { turn: 2, step: 1 } });
    sessionHandler(mainSess, {
      type: "turn/end",
      data: { turn: 2, reason: { kind: "error", error: { message: "boom" } } }
    });
    assert.equal(capturedNotify.at(-1).title, "Execution Error");
    assert.match(capturedNotify.at(-1).body, /boom/);

    // max-tokens notification
    sessionHandler(mainSess, { type: "turn/start", data: { turn: 3 } });
    sessionHandler(mainSess, { type: "step/start", data: { turn: 3, step: 1 } });
    sessionHandler(mainSess, {
      type: "turn/end",
      data: { turn: 3, reason: { kind: "max-tokens" } }
    });
    assert.equal(capturedNotify.at(-1).kind, "warning");
    assert.equal(capturedNotify.at(-1).badge, "max-tokens");
    assert.equal(capturedNotify.at(-1).title, "Output Limit Reached");

    // Browser mode (DSH_WEBDESK_LAUNCHER !== "1") must suppress approval/asked
    const browserHarness = createMockPlugin({ launcher: "0" });
    const browserSessionHandler = browserHarness.listeners.get("session/event")[0].fn;
    const beforeBrowser = capturedNotify.length;
    browserSessionHandler(mainSess, {
      type: "approval/asked",
      data: { toolName: "pwsh", callId: "call-browser", reason: "ignored" }
    });
    assert.equal(capturedNotify.length, beforeBrowser);
  });
});
