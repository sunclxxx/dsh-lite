import { afterEach, beforeEach, describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import vm from "node:vm";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = path.resolve(__dirname, "..");
const CLIENT_JS_PATH = path.join(REPO_ROOT, "lib", "client.js");
const CLI_JS_PATH = path.join(REPO_ROOT, "bin", "dsh-webdesk.js");

function collectText(node) {
  if (node == null || typeof node === "boolean") return "";
  if (typeof node === "string" || typeof node === "number") return String(node);
  if (Array.isArray(node)) return node.map(collectText).join(" ");
  if (typeof node === "object") {
    if (typeof node.type === "function") {
      return collectText(node.type(node.props || {}));
    }
    return collectText(node.props?.children);
  }
  return "";
}

function collectClassNames(node, out = []) {
  if (!node || typeof node !== "object") return out;
  if (Array.isArray(node)) {
    for (const item of node) collectClassNames(item, out);
    return out;
  }
  if (typeof node.type === "function") {
    collectClassNames(node.type(node.props || {}), out);
    return out;
  }
  if (typeof node.props?.className === "string") {
    out.push(...node.props.className.split(/\s+/).filter(Boolean));
  }
  if (node.props?.children !== undefined) {
    collectClassNames(node.props.children, out);
  }
  return out;
}

function findNodes(node, pred, out = []) {
  if (!node || typeof node !== "object") return out;
  if (Array.isArray(node)) {
    for (const item of node) findNodes(item, pred, out);
    return out;
  }
  if (typeof node.type === "function") {
    findNodes(node.type(node.props || {}), pred, out);
    return out;
  }
  if (pred(node)) out.push(node);
  if (node.props?.children !== undefined) findNodes(node.props.children, pred, out);
  return out;
}

function loadClientModule({
  docLang = "zh-CN",
  themeSource = "system",
  darkAttr = "false",
  withSwitches = false,
  failInitialState = false
} = {}) {
  const code = fs.readFileSync(CLIENT_JS_PATH, "utf8");
  const headChildren = [];
  const fetchCalls = [];
  const observers = [];
  let loadedModule = null;
  let shouldFailState = failInitialState;
  let mockSettings = {
    allowTraySwitches: withSwitches,
    trayPlugins: withSwitches ? ["fixture-a", "fixture-b"] : [],
    trayControls: [
      { id: "fixture-a", zh: "示例甲", en: "Tool A" },
      { id: "fixture-b", zh: "示例乙", en: "Tool B" },
      { id: "fixture-c", zh: "示例丙", en: "Tool C" }
    ],
    silentStart: "startup",
    releaseOnClose: true,
    notifyEnabled: true,
    notifyOnApproval: true,
    notifyOnQuestion: true,
    notifyOnComplete: true,
    notifyOnError: true,
    notifySound: true,
    notifyWhenFocused: false
  };

  const docObj = {
    head: {
      appendChild(el) {
        headChildren.push(el);
      }
    },
    body: {
      hasAttribute: (k) => k === "data-ds-dark-theme",
      getAttribute: (k) => (k === "data-ds-dark-theme" ? darkAttr : null)
    },
    documentElement: {
      lang: docLang,
      dataset: { dsThemeSource: themeSource },
      classList: { contains: () => false }
    },
    getElementById(id) {
      return headChildren.find((el) => el.id === id) || null;
    },
    createElement(tag) {
      return { tagName: tag.toUpperCase(), id: "", textContent: "" };
    }
  };

  class MockMutationObserver {
    constructor(cb) {
      this.cb = cb;
      this.disconnected = false;
      observers.push(this);
    }
    observe() {}
    disconnect() {
      this.disconnected = true;
    }
  }

  let states = [];
  let hookIdx = 0;
  let pendingEffects = [];

  const mockReact = {
    createElement(type, props, ...children) {
      return {
        type,
        props: {
          ...(props || {}),
          children: children.length <= 1 ? children[0] : children
        }
      };
    },
    useState(init) {
      const idx = hookIdx++;
      if (!(idx in states)) states[idx] = typeof init === "function" ? init() : init;
      const setState = (val) => {
        states[idx] = typeof val === "function" ? val(states[idx]) : val;
      };
      return [states[idx], setState];
    },
    useEffect(fn) {
      pendingEffects.push(fn);
    },
    useCallback(fn) {
      return fn;
    },
    useRef(init) {
      const idx = hookIdx++;
      if (!(idx in states)) states[idx] = { current: init };
      return states[idx];
    }
  };

  const sandbox = {
    console,
    setTimeout,
    clearTimeout,
    navigator: { language: docLang },
    document: docObj,
    MutationObserver: MockMutationObserver,
    matchMedia: () => ({ matches: darkAttr === "true" }),
    fetch: async (url, opts = {}) => {
      fetchCalls.push({
        url,
        method: opts.method || "GET",
        body: opts.body ? JSON.parse(opts.body) : undefined
      });
      if (url.endsWith("/state")) {
        if (shouldFailState) {
          return {
            ok: false,
            status: 500,
            json: async () => ({ ok: false, error: "State unavailable" })
          };
        }
        return {
          ok: true,
          status: 200,
          json: async () => ({
            ok: true,
            settings: { ...mockSettings },
            runtime: {
              supported: true,
              isManagedByTray: true,
              activeProfile: "web",
              shortcuts: { startMenu: false, startup: false, desktop: false }
            }
          })
        };
      }
      if (url.endsWith("/settings")) {
        mockSettings = { ...mockSettings, ...(opts.body ? JSON.parse(opts.body) : {}) };
        return {
          ok: true,
          status: 200,
          json: async () => ({ ok: true, settings: { ...mockSettings } })
        };
      }
      return {
        ok: true,
        status: 200,
        json: async () => ({ ok: true })
      };
    },
    window: {
      __ModuleLoader__: {
        load({ id, factory }) {
          assert.equal(id, "dsh-webdesk");
          loadedModule = factory((dep) => {
            assert.equal(dep, "react");
            return mockReact;
          });
        }
      }
    }
  };
  sandbox.window.matchMedia = sandbox.matchMedia;

  vm.runInNewContext(code, sandbox, { filename: CLIENT_JS_PATH });
  assert.ok(loadedModule && typeof loadedModule.apply === "function");

  async function renderComponent(Component, { reset = true } = {}) {
    if (reset) {
      states = [];
      pendingEffects = [];
    }
    hookIdx = 0;
    let tree = Component({});
    const runEffects = [...pendingEffects];
    pendingEffects = [];
    for (const eff of runEffects) eff();
    await new Promise((r) => setTimeout(r, 15));
    hookIdx = 0;
    tree = Component({});
    return tree;
  }

  return {
    loadedModule,
    headChildren,
    fetchCalls,
    observers,
    docObj,
    setFailState(v) {
      shouldFailState = v;
    },
    renderComponent
  };
}

describe("Client UI contract (lib/client.js)", () => {
  it("does not discover pages on load or turn a manually chosen page into a switch", async () => {
    const env = loadClientModule();
    let lookupCount = 0, section;
    env.loadedModule.apply({
      slots: {
        inject(_name, fn) { fn(); },
        register(meta, component) { if (meta.name === "settings.section") section = component; },
        entriesOfSlot(name) {
          lookupCount++;
          return name === "settings.section" ? [
            { options: { id: "fixture-b", label: "Panel B" }, component: () => null }
          ] : [];
        }
      }
    });
    const initial = await env.renderComponent(section);
    assert.equal(lookupCount, 0);
    assert.doesNotMatch(collectText(initial), /示例甲|示例乙/);
    const [open] = findNodes(initial, n => n.type === "button" && collectText(n) === "选择设置页");
    open.props.onClick();
    const panel = await env.renderComponent(section, { reset: false });
    const [picker] = findNodes(panel, n => n.props?.["aria-label"] === "添加插件设置页");
    await picker.props.onChange({ target: { value: "section:fixture-b" } });
    assert.deepEqual(env.fetchCalls.at(-1).body, { trayPlugins: [{ page: "section:fixture-b", label: "Panel B" }] });
    assert.ok(env.fetchCalls.every(call => /^\/dsh-webdesk\/api\/(state|settings|theme)$/.test(call.url)));
  });

  it("registers settings.section & icon, uses only .dsh-webdesk-* CSS, reacts to theme/change & locale/change, and preserves system mode", async () => {
    const env = loadClientModule({ docLang: "zh-CN", themeSource: "system", darkAttr: "true", withSwitches: true });
    const eventHandlers = new Map();
    const registeredSlots = [];
    let localeSnapshot = { active: "zh-CN" };
    let themeSnapshot = { preference: "system", active: { colorScheme: "dark" } };

    let lookups = 0;
    const mockCtx = {
      inject(deps, cb) {
        if (deps.includes("theme")) cb({ theme: { getTheme: () => themeSnapshot } });
        if (deps.includes("locale")) cb({ locale: { getLocale: () => localeSnapshot } });
      },
      on(event, fn) {
        eventHandlers.set(event, fn);
        return () => true;
      },
      effect(fn) {
        return fn();
      },
      slots: {
        entriesOfSlot(name) {
          lookups++;
          const page = (id, label, children) => ({ options: { id, label }, component: () => null, children });
          return name === "settings.section" ? [
            page("fixture-b", "Tool B"), page("fixture-panel", () => "Example panel"),
            page("dsh-webdesk", "WebDesk"), page("composite", "Composite", { child: {} })
          ] : [page("third-party", "Third-party tab"), page("all", "All plugins")];
        },
        inject(_slotName, fn) {
          fn();
        },
        register(meta, component) {
          registeredSlots.push({ meta, component });
          return () => {};
        }
      }
    };

    env.loadedModule.apply(mockCtx);

    // Verify slots metadata
    const iconSlot = registeredSlots.find((s) => s.meta.name === "settings.section.icon");
    const pageSlot = registeredSlots.find((s) => s.meta.name === "settings.section");
    assert.ok(iconSlot && pageSlot);
    assert.equal(iconSlot.meta.id, "dsh-webdesk");
    const [icon] = findNodes(iconSlot.component({ size: 24 }), n => n.type === "img");
    assert.equal(icon.props.src, "/dsh-webdesk/api/icon.png");
    assert.equal(icon.props.width, 24);
    assert.equal(icon.props.height, 24);
    assert.equal(pageSlot.meta.id, "dsh-webdesk");
    assert.equal(pageSlot.meta.order, 85);
    assert.equal(pageSlot.meta.label(), "托盘与提醒");

    // Verify system theme preservation (never overwrites "system" with bare resolvedDark)
    const themePosts = env.fetchCalls.filter((c) => c.url === "/dsh-webdesk/api/theme");
    assert.ok(themePosts.length >= 1);
    for (const post of themePosts) {
      assert.equal(post.body.mode, "system");
      assert.equal("resolvedDark" in post.body, false);
    }

    // Verify theme/change updates to light and back to system
    eventHandlers.get("theme/change")({ preference: "light", active: { colorScheme: "light" } });
    assert.equal(env.fetchCalls.at(-1).body.mode, "light");
    eventHandlers.get("theme/change")({ preference: "system", active: { colorScheme: "dark" } });
    assert.equal(env.fetchCalls.at(-1).body.mode, "system");

    // Render settings section and verify CSS injection & .dsh-webdesk-* prefix compliance
    const treeZh = await env.renderComponent(pageSlot.component);
    const styleEl = env.headChildren.find((el) => el.id === "dsh-webdesk-style");
    assert.ok(styleEl, "Expected #dsh-webdesk-style element injected into document.head");
    const legacyPrefix = ["cd", "x-"].join("");
    assert.equal(styleEl.textContent.toLowerCase().includes(legacyPrefix), false);
    assert.match(styleEl.textContent, /\.dsh-webdesk-wrap/);
    assert.match(styleEl.textContent, /--dsh-webdesk-ink/);
    assert.match(styleEl.textContent, /:not\(\[data-ds-dark-theme="false"\]\):not\(\[data-ds-dark-theme="0"\]\)/);

    const classNames = collectClassNames(treeZh);
    assert.ok(classNames.length > 0);
    for (const cls of classNames) {
      assert.ok(cls.startsWith("dsh-webdesk-"), `Unexpected non-prefixed class: ${cls}`);
    }
    const decorativeDots = findNodes(treeZh, (n) => String(n.props?.className || "").includes("dsh-webdesk-dot"));
    const decorativeThumbs = findNodes(treeZh, (n) => String(n.props?.className || "").includes("dsh-webdesk-switch-thumb"));
    assert.ok(decorativeDots.length > 0 && decorativeThumbs.length > 0);
    for (const dec of [...decorativeDots, ...decorativeThumbs]) {
      assert.equal(dec.props["aria-hidden"], "true");
    }
    assert.match(collectText(treeZh), /内存与窗口/);
    assert.match(collectText(treeZh), /开机自启/);
    assert.match(collectText(treeZh), /静默启动/);
    assert.doesNotMatch(collectText(treeZh), /开机静默启动/);

    // Verify Startup shortcut toggle & scenario-based Silent Start radiogroup are separated
    const startupSwitch = findNodes(
      treeZh,
      (n) => n.props?.role === "switch" && n.props?.["aria-label"] === "开机自启"
    );
    assert.equal(startupSwitch.length, 1);
    const silentGroupZh = findNodes(
      treeZh,
      (n) => n.props?.role === "radiogroup" && n.props?.["aria-label"] === "静默启动"
    );
    assert.equal(silentGroupZh.length, 1);
    const silentRadiosZh = findNodes(silentGroupZh[0], (n) => n.props?.role === "radio");
    assert.deepEqual(
      silentRadiosZh.map((n) => [n.props["data-value"], collectText(n), n.props["aria-checked"]]),
      [
        ["startup", "仅开机时", "true"],
        ["always", "任何时候", "false"],
        ["off", "关闭", "false"]
      ]
    );

    // Selecting "always" posts { silentStart: "always" } without touching startup shortcut
    const alwaysRadio = silentRadiosZh.find((n) => n.props["data-value"] === "always");
    await alwaysRadio.props.onClick();
    const lastSettingsPost = env.fetchCalls.filter((c) => c.url === "/dsh-webdesk/api/settings").at(-1);
    assert.deepEqual(lastSettingsPost.body, { silentStart: "always" });

    // Customizing the tray changes only visibility and order, never plugin state.
    const [order] = findNodes(treeZh, n => n.props?.["aria-label"] === "排在首位");
    assert.equal(findNodes(order, n => n.props?.["data-value"] === "fixture-c").length, 0);
    const [selectFirst] = findNodes(order, n => n.props?.["data-value"] === "fixture-b");
    await selectFirst.props.onClick();
    assert.deepEqual(env.fetchCalls.at(-1).body, { trayPlugins: ["fixture-b", "fixture-a"] });
    const reordered = await env.renderComponent(pageSlot.component, { reset: false });
    const [firstSwitch] = findNodes(reordered, n => n.props?.["aria-label"] === "在托盘显示示例甲");
    assert.equal(firstSwitch.props["aria-checked"], "true");
    await firstSwitch.props.onClick();
    assert.deepEqual(env.fetchCalls.at(-1).body, { trayPlugins: ["fixture-b"] });
    assert.equal(env.fetchCalls.at(-1).url, "/dsh-webdesk/api/settings");

    assert.equal(lookups, 0, "page discovery must wait for a user action");
    const [openPicker] = findNodes(reordered, n => n.type === "button" && collectText(n) === "选择设置页");
    openPicker.props.onClick();
    const choose = async () => {
      const tree = await env.renderComponent(pageSlot.component, { reset: false });
      return findNodes(tree, n => n.props?.["aria-label"] === "添加插件设置页")[0];
    };
    const picker = await choose();
    assert.deepEqual(findNodes(picker, n => n.type === "option").map(o => o.props.value),
      ["", "section:fixture-panel", "tab:third-party"]);
    await picker.props.onChange({ target: { value: "section:fixture-panel" } });
    const pin = { page: "section:fixture-panel", label: "Example panel" };
    assert.deepEqual(env.fetchCalls.at(-1).body, { trayPlugins: ["fixture-b", pin] });
    const extra = await env.renderComponent(pageSlot.component, { reset: false });
    const [first] = findNodes(extra, n => n.props?.["aria-label"] === "排在首位");
    await first.props.onChange({ target: { value: pin.page } });
    assert.deepEqual(env.fetchCalls.at(-1).body, { trayPlugins: [pin, "fixture-b"] });
    const moved = await env.renderComponent(pageSlot.component, { reset: false });
    await findNodes(moved, n => n.type === "button" && collectText(n) === "取消固定")[0].props.onClick();
    assert.deepEqual(env.fetchCalls.at(-1).body, { trayPlugins: ["fixture-b"] });

    // Trigger locale/change -> label updates and in-place mounted component re-renders to English
    eventHandlers.get("locale/change")({ active: "en-US" });
    assert.equal(pageSlot.meta.label(), "DSH WebDesk");
    const treeEn = await env.renderComponent(pageSlot.component, { reset: false });
    assert.match(collectText(treeEn), /Tray shortcuts/);
    assert.doesNotMatch(collectText(treeEn), /First shortcut/);
    assert.match(collectText(treeEn), /Memory & Window/);
    assert.match(collectText(treeEn), /Launch at login/);
    assert.match(collectText(treeEn), /Silent start/);
    const [silentGroupEn] = findNodes(treeEn, n => n.props?.["aria-label"] === "Silent start");
    const silentRadiosEn = findNodes(silentGroupEn, n => n.props?.role === "radio");
    assert.deepEqual(
      silentRadiosEn.map((n) => [n.props["data-value"], collectText(n), n.props["aria-checked"]]),
      [
        ["startup", "On startup", "false"],
        ["always", "Always", "true"],
        ["off", "Off", "false"]
      ]
    );
  });

  it("renders error alert + Retry button when initial /state fails and treats data-ds-dark-theme='false' as light", async () => {
    const env = loadClientModule({
      docLang: "zh-CN",
      themeSource: "",
      darkAttr: "false",
      failInitialState: true
    });
    const registeredSlots = [];
    const minimalCtx = {
      slots: {
        inject(_name, fn) { fn(); },
        register(meta, component) {
          registeredSlots.push({ meta, component });
          return () => {};
        }
      }
    };
    env.loadedModule.apply(minimalCtx);
    const themePosts = env.fetchCalls.filter((c) => c.url === "/dsh-webdesk/api/theme");
    assert.equal(themePosts.length, 1);
    assert.deepEqual(themePosts[0].body, { resolvedDark: false });

    const pageSlot = registeredSlots.find((s) => s.meta.name === "settings.section");
    const errTree = await env.renderComponent(pageSlot.component);
    assert.doesNotMatch(collectText(errTree), /加载中\.\.\./);
    assert.match(collectText(errTree), /State unavailable/);
    const alertNodes = findNodes(errTree, (n) => n.props?.role === "alert");
    assert.equal(alertNodes.length, 1);
    const retryBtn = findNodes(errTree, (n) => n.type === "button" && collectText(n) === "重试")[0];
    assert.ok(retryBtn, "Expected Retry button on initial /state failure");

    // Clicking Retry recovers when /state starts succeeding
    env.setFailState(false);
    await retryBtn.props.onClick();
    await new Promise((r) => setTimeout(r, 15));
    const recoveredTree = await env.renderComponent(pageSlot.component, { reset: false });
    assert.match(collectText(recoveredTree), /内存与窗口/);
    assert.equal(findNodes(recoveredTree, (n) => n.props?.role === "alert").length, 0);
  });

  it("works gracefully when optional theme and locale services are absent", async () => {
    const env = loadClientModule({ docLang: "en-US", themeSource: "system", darkAttr: "false" });
    const registeredSlots = [];

    const minimalCtx = {
      slots: {
        inject(_name, fn) {
          fn();
        },
        register(meta, component) {
          registeredSlots.push({ meta, component });
          return () => {};
        }
      }
    };

    env.loadedModule.apply(minimalCtx);
    const pageSlot = registeredSlots.find((s) => s.meta.name === "settings.section");
    assert.ok(pageSlot);
    assert.equal(pageSlot.meta.label(), "DSH WebDesk");

    // dsThemeSource="system" sends { mode: "system" }, not { resolvedDark: false }
    const themePosts = env.fetchCalls.filter((c) => c.url === "/dsh-webdesk/api/theme");
    assert.equal(themePosts.length, 1);
    assert.deepEqual(themePosts[0].body, { mode: "system" });

    const tree = await env.renderComponent(pageSlot.component);
    assert.match(collectText(tree), /Notifications & Approvals/);
  });
});

describe("CLI UX (bin/dsh-webdesk.js)", () => {
  let tmpCliHome;

  beforeEach(() => {
    tmpCliHome = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-webdesk-cli-test-"));
  });

  afterEach(() => {
    if (tmpCliHome && fs.existsSync(tmpCliHome)) {
      fs.rmSync(tmpCliHome, { recursive: true, force: true });
    }
  });

  function runCli(args) {
    try {
      const stdout = execFileSync(process.execPath, [CLI_JS_PATH, ...args], {
        env: { ...process.env, DSH_HOME: tmpCliHome },
        encoding: "utf8",
        stdio: ["ignore", "pipe", "pipe"]
      });
      return { exitCode: 0, stdout, stderr: "" };
    } catch (err) {
      return {
        exitCode: typeof err.status === "number" ? err.status : 1,
        stdout: String(err.stdout || ""),
        stderr: String(err.stderr || "")
      };
    } finally {
      fs.rmSync(tmpCliHome, { recursive: true, force: true });
      fs.mkdirSync(tmpCliHome, { recursive: true });
    }
  }

  it("prints help with exit code 0", () => {
    for (const flag of ["--help", "-h"]) {
      const res = runCli([flag]);
      assert.equal(res.exitCode, 0);
      assert.match(res.stdout, /Usage:/);
      assert.match(res.stdout, /install-shortcuts/);
    }
  });

  it("exits with code 1 on unknown subcommands and unknown flags", () => {
    const badCmd = runCli(["nonexistent-cmd"]);
    assert.equal(badCmd.exitCode, 1);
    assert.match(badCmd.stderr, /Unknown command/);

    const badFlag = runCli(["--bogus-flag"]);
    assert.equal(badFlag.exitCode, 1);
    assert.match(badFlag.stderr, /Unknown option/);

    const badStatusArg = runCli(["status", "--extra"]);
    assert.equal(badStatusArg.exitCode, 1);

    const badInstallFlag = runCli(["install-shortcuts", "--bogus"]);
    assert.equal(badInstallFlag.exitCode, 1);

    const badBuildArg = runCli(["build", "--bogus"]);
    assert.equal(badBuildArg.exitCode, 1);

    const conflictingSignals = runCli(["--stop", "--release"]);
    assert.equal(conflictingSignals.exitCode, 1);

    const silentWithStop = runCli(["--no-open", "--stop"]);
    assert.equal(silentWithStop.exitCode, 1);

    const startupWithStop = runCli(["--startup", "--stop"]);
    assert.equal(startupWithStop.exitCode, 1);
  });

  it("exits with code 1 on missing or invalid --profile without writing settings", () => {
    for (const args of [["--profile"], ["--profile", "--no-open"], ["--profile", "bad/profile"],
      ["--profile", "."], ["--profile", ".."], ["--profile", "node_modules"]]) {
      const res = runCli(args);
      assert.equal(res.exitCode, 1, `Expected exit 1 for args: ${args.join(" ")}`);
      assert.match(res.stderr, /--profile/);
      assert.equal(fs.existsSync(path.join(tmpCliHome, "dsh-webdesk", "settings.json")), false);
    }
  });

  it("outputs valid JSON from status and handles stop/release cleanly when exe is absent", () => {
    const statusRes = runCli(["status"]);
    assert.equal(statusRes.exitCode, 0);
    const parsed = JSON.parse(statusRes.stdout);
    assert.ok(parsed.runtime && typeof parsed.runtime.exePath === "string");
    assert.ok(parsed.shortcuts && typeof parsed.shortcuts.startMenu === "boolean");
    assert.ok(parsed.settings && parsed.settings.profile === "web");

    const stopRes = runCli(["stop"]);
    assert.equal(stopRes.exitCode, 0);
    assert.match(stopRes.stdout, /nothing to stop/i);

    const stopFlagRes = runCli(["--stop"]);
    assert.equal(stopFlagRes.exitCode, 0);
    assert.match(stopFlagRes.stdout, /nothing to stop/i);

    const releaseFlagRes = runCli(["--profile", "web", "--release"]);
    assert.equal(releaseFlagRes.exitCode, 0);
    assert.match(releaseFlagRes.stdout, /nothing to release/i);
  });
});
