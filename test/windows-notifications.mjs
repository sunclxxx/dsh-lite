import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import fs from "node:fs";
import http from "node:http";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { apply } from "../lib/index.js";
import { API_PREFIX } from "../lib/defaults.js";

// Only the DSH event source is a fixture. The tray, pipe, Windows history, buttons,
// activation handler, authenticated decision endpoint and dismissals are real.
export async function testWindowsNotifications(t, { home, exe, mode }) {
  assert.ok(["callback", "manual"].includes(mode));
  const previous = { DSH_HOME: process.env.DSH_HOME, DSH_WEBDESK_LAUNCHER: process.env.DSH_WEBDESK_LAUNCHER };
  const runtime = path.join(home, "dsh-webdesk");
  const profile = "webdesk-test";
  const listeners = new Map(), disposers = [], outcomes = [];
  const abort = new AbortController();
  let route, child, calls = 0, output = "";
  const server = http.createServer((req, res) => {
    if (route && req.method === "POST" && req.url === API_PREFIX + "/decision" && req.headers["x-dsh-webdesk-secret"]) {
      calls++;
      return route.handler(req, res);
    }
    res.writeHead(404).end();
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  try {
    const { port } = server.address();
    const origin = "http://127.0.0.1:" + port;
    process.env.DSH_HOME = home;
    process.env.DSH_WEBDESK_LAUNCHER = "0";
    fs.writeFileSync(path.join(runtime, "settings.json"), JSON.stringify({
      profile, port, notifySound: false, notifyWhenFocused: true, notifyOnComplete: false
    }));
    const effect = fn => { const dispose = fn(); if (typeof dispose === "function") disposers.push(dispose); };
    apply({
      get: key => key === "profileContext" ? { name: profile } : undefined,
      on: (key, fn) => listeners.set(key, fn),
      effect,
      inject(deps, cb) {
        if (deps.includes("webServer")) cb({
          effect, inject() {},
          webServer: { getOrigin: () => origin, register(value) { route = value; } },
          connection: { authenticatedUrl: () => origin + "/?token=fixture-only", admit: () => ({ rejection: true }) }
        });
      }
    });
    const record = path.join(runtime, "bridge-" + profile + "-" + port + ".json");
    for (let n = 0; n < 100 && !fs.existsSync(record); n++) await delay(50);
    assert.ok(fs.existsSync(record), "isolated pipe missing");
    child = spawn(exe, [runtime, String(port), mode], { windowsHide: true, timeout: 115000 });
    const closed = once(child, "close");
    let requests;
    child.stderr.on("data", chunk => { output += chunk; });
    child.stdout.on("data", chunk => {
      output += chunk;
      if (requests || !output.includes("CONNECTED")) return;
      requests = ["WD-A", "WD-B"].map(async id => {
        const session = listeners.get("session/event");
        session({ id }, { type: "turn/start", data: { turn: 1 } });
        const result = await listeners.get("approval/request")({
          agent: { id }, callId: "test-" + id, toolName: id, signal: abort.signal,
          reason: id + " 仅测试，无任何操作。请" + (id === "WD-A" ? "允许" : "拒绝")
        }, () => new Promise(() => {}));
        outcomes.push([id, result]);
        session({ id }, { type: "turn/end", data: { turn: 1 } });
      });
    });
    const [code] = await closed;
    assert.equal(code, 0, "Windows probe failed");
    assert.ok(requests);
    abort.abort();
    await Promise.all(requests);
    assert.equal(calls, 2);
    assert.deepEqual(outcomes, [["WD-B", "rejected"], ["WD-A", "allowed-once"]]);
    assert.match(output, /history=2 pending=2 turns=2[\s\S]+history=1 pending=1 turns=1[\s\S]+history=0 pending=0 turns=0 memory=True/);
  } finally {
    t.diagnostic(output.trim());
    abort.abort();
    if (child && child.exitCode === null && !child.killed) child.kill();
    for (const dispose of disposers.reverse()) dispose();
    for (const [name, value] of Object.entries(previous)) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
    server.closeAllConnections();
    server.close();
  }
}
