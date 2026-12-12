import { after, beforeEach, describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import { EventEmitter } from "node:events";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = path.resolve(__dirname, "..");

const tmpHome = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-webdesk-sec-test-"));
const prevEnv = {
  DSH_HOME: process.env.DSH_HOME,
  DSH_WEBDESK_LAUNCHER: process.env.DSH_WEBDESK_LAUNCHER,
  DSH_WEBDESK_IPC_SECRET: process.env.DSH_WEBDESK_IPC_SECRET
};

process.env.DSH_HOME = tmpHome;
process.env.DSH_WEBDESK_LAUNCHER = "1";
process.env.DSH_WEBDESK_IPC_SECRET = "sec-test-secret-token";

const { apply } = await import("../lib/index.js");

const origWrite = process.stdout.write.bind(process.stdout);
process.stdout.write = (chunk, ...rest) => {
  const text = String(chunk);
  if (
    text.startsWith("__DSH_WEBDESK_NOTIFY__ ") ||
    text.startsWith("__DSH_WEBDESK_CONFIG__ ") ||
    text.startsWith("__DSH_WEBDESK_DISMISS__ ") ||
    text.startsWith("__DSH_WEBDESK_CMD__ ") ||
    text.startsWith("[dsh-webdesk]")
  ) {
    return true;
  }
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

function createApiHarness({ allowAuth = true, ipcSecret = "sec-test-secret-token" } = {}) {
  process.env.DSH_WEBDESK_IPC_SECRET = ipcSecret;
  let registeredRoute = null;
  let authAllowed = allowAuth;

  const mockCtx = {
    emit(name, register) {
      if (name === "desktop/tray-controls") for (const id of ["fixture-a", "fixture-b"])
        register({ id, read: () => true, set: () => {} });
    },
    fiber: {},
    get: () => ({ name: "web" }),
    on: () => () => true,
    effect(fn) {
      fn();
      return () => {};
    },
    inject(deps, cb) {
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

  async function invokeRaw(method, subPath, rawBody, headers = {}) {
    const req = new EventEmitter();
    req.method = method;
    req.url = `/dsh-webdesk/api${subPath}`;
    req.headers = headers;
    req.destroy = () => {};
    let statusCode = 0;
    let resHeaders = {};
    let rawOut = "";
    const res = {
      writeHead(code, hdrs = {}) {
        statusCode = code;
        resHeaders = hdrs;
      },
      end(chunk) {
        rawOut += chunk || "";
      }
    };
    const promise = registeredRoute.handler(req, res);
    if (rawBody !== undefined) {
      req.emit("data", Buffer.isBuffer(rawBody) ? rawBody : Buffer.from(String(rawBody), "utf8"));
    }
    req.emit("end");
    await promise;
    return {
      status: statusCode,
      headers: resHeaders,
      data: JSON.parse(rawOut)
    };
  }

  return {
    getHandler: () => registeredRoute.handler,
    setAuthAllowed(v) {
      authAllowed = v;
    },
    invokeRaw
  };
}

describe("HTTP API security, auth, CSRF, and validation", () => {
  beforeEach(() => {
    fs.rmSync(tmpHome, { recursive: true, force: true });
    fs.mkdirSync(tmpHome, { recursive: true });
  });

  it("only accepts pinned plugin IDs and boolean changes from the native tray", async () => {
    const api = createApiHarness();
    const send = (body, headers) => api.invokeRaw("POST", "/tray-plugin", JSON.stringify(body), headers);
    const headers = { "x-dsh-webdesk-secret": "sec-test-secret-token" };
    const id = "fixture-b";
    assert.equal((await send({ id })).status, 403);
    assert.equal((await send({ id }, { "x-dsh-webdesk-secret": "wrong" })).status, 403);
    for (const body of [{}, { id: "other" }, { id, enabled: 1 }, { id, enabled: null }, { id, url: "/" }])
      assert.equal((await send(body, headers)).status, 400);
    assert.equal((await send({ id }, headers)).status, 400);
    const pin = { page: "section:" + id, label: "Sample" };
    const post = body => api.invokeRaw("POST", "/settings", JSON.stringify(body));
    await post({ trayPlugins: [pin, id] });
    assert.equal((await send({ id, enabled: false }, headers)).status, 400);
    await post({ allowTraySwitches: true });
    assert.equal((await send({ id, enabled: true }, headers)).status, 400);
    await post({ trayPlugins: [id] });
    assert.equal((await send({ id }, headers)).status, 200);
    const config = await api.invokeRaw("POST", "/settings", JSON.stringify({ trayPlugins: ["fixture-a"] }));
    assert.equal(config.status, 200);
    assert.equal((await send({ id, enabled: false }, headers)).status, 400);
  });

  it("rejects wrong or empty x-dsh-webdesk-secret on /decision without falling through to fence", async () => {
    // Notice allowAuth=true: wrong or empty secret MUST still return 403!
    const harness = createApiHarness({ allowAuth: true });

    const wrongSecret = await harness.invokeRaw(
      "POST",
      "/decision",
      JSON.stringify({ requestId: "r1", decision: "allow" }),
      { "x-dsh-webdesk-secret": "wrong-secret" }
    );
    assert.equal(wrongSecret.status, 403);
    assert.equal(wrongSecret.headers["Cache-Control"], "private, no-store");
    assert.equal(wrongSecret.headers["X-Content-Type-Options"], "nosniff");

    const emptySecret = await harness.invokeRaw(
      "POST",
      "/decision",
      JSON.stringify({ requestId: "r1", decision: "allow" }),
      { "x-dsh-webdesk-secret": "" }
    );
    assert.equal(emptySecret.status, 403);

    // When configured ipcSecret is empty, supplied secret must also 403
    const noSecretEnv = createApiHarness({ allowAuth: true, ipcSecret: "" });
    const rejectedWhenUnset = await noSecretEnv.invokeRaw(
      "POST",
      "/decision",
      JSON.stringify({ requestId: "r1", decision: "allow" }),
      { "x-dsh-webdesk-secret": "anything" }
    );
    assert.equal(rejectedWhenUnset.status, 403);

    // Absent secret + failing fence -> 403
    harness.setAuthAllowed(false);
    const missingAuth = await harness.invokeRaw(
      "POST",
      "/decision",
      JSON.stringify({ requestId: "r1", decision: "allow" })
    );
    assert.equal(missingAuth.status, 403);
  });

  it("enforces fence and strict same-origin Origin validation on POST routes", async () => {
    const harness = createApiHarness({ allowAuth: false });
    const blockedGet = await harness.invokeRaw("GET", "/state");
    assert.equal(blockedGet.status, 403);

    harness.setAuthAllowed(true);

    // Cross-origin, null, malformed, userinfo/path, port mismatch, and missing Host -> 403
    for (const headers of [
      { origin: "https://evil.example", host: "127.0.0.1:3080" },
      { origin: "http://127.0.0.1:9999", host: "127.0.0.1:3080" },
      { origin: "http://user@127.0.0.1:3080", host: "127.0.0.1:3080" },
      { origin: "http://127.0.0.1:3080/evil", host: "127.0.0.1:3080" },
      { origin: "null", host: "127.0.0.1:3080" },
      { origin: "not-a-valid-url", host: "127.0.0.1:3080" },
      { origin: "file:///C:/test.html", host: "127.0.0.1:3080" },
      { origin: "http://127.0.0.1:3080" }
    ]) {
      const res = await harness.invokeRaw(
        "POST",
        "/settings",
        JSON.stringify({ notifySound: true }),
        headers
      );
      assert.equal(res.status, 403, `Expected 403 for headers ${JSON.stringify(headers)}`);
    }

    // Same-origin and loopback host alias with matching port -> 200
    const sameOrigin = await harness.invokeRaw(
      "POST",
      "/settings",
      JSON.stringify({ notifySound: false }),
      { origin: "http://127.0.0.1:3080", host: "127.0.0.1:3080" }
    );
    assert.equal(sameOrigin.status, 200);

    const loopbackAlias = await harness.invokeRaw(
      "POST",
      "/settings",
      JSON.stringify({ notifySound: true }),
      { origin: "http://localhost:3080", host: "127.0.0.1:3080" }
    );
    assert.equal(loopbackAlias.status, 200);
  });

  it("returns 400 on malformed JSON, oversized body, non-object JSON, invalid shortcut, and unknown action", async () => {
    const harness = createApiHarness({ allowAuth: true });

    const badJson = await harness.invokeRaw("POST", "/settings", "{bad-json");
    assert.equal(badJson.status, 400);

    const oversized = await harness.invokeRaw("POST", "/settings", "x".repeat(70000));
    assert.equal(oversized.status, 400);

    for (const nonObj of ["[]", "null", '"str"', "42"]) {
      const res = await harness.invokeRaw("POST", "/settings", nonObj);
      assert.equal(res.status, 400, `Expected 400 for body ${nonObj}`);
    }

    const badShortcut = await harness.invokeRaw(
      "POST",
      "/shortcut",
      JSON.stringify({ target: "quickLaunch", enabled: true })
    );
    assert.equal(badShortcut.status, 400);

    const invalidFlag = await harness.invokeRaw("POST", "/shortcut", JSON.stringify({ target: "startup", enabled: "false" }));
    assert.equal(invalidFlag.status, 400);
    const invalidDecision = await harness.invokeRaw("POST", "/decision", JSON.stringify({ requestId: "pending", decision: "later" }));
    assert.equal(invalidDecision.status, 400);

    const badAction = await harness.invokeRaw(
      "POST",
      "/action",
      JSON.stringify({ action: "rm-rf" })
    );
    assert.equal(badAction.status, 400);

    const badNotifyKind = await harness.invokeRaw(
      "POST",
      "/test-notify",
      JSON.stringify({ kind: "bogus" })
    );
    assert.equal(badNotifyKind.status, 400);

    const nonStringNotifyKind = await harness.invokeRaw(
      "POST",
      "/test-notify",
      JSON.stringify({ kind: 123 })
    );
    assert.equal(nonStringNotifyKind.status, 400);

    // Malformed req.url -> 400
    const req = new EventEmitter();
    req.method = "GET";
    req.url = "http://[invalid";
    req.headers = {};
    let badUrlStatus = 0;
    let badUrlOut = "";
    await harness.getHandler()(req, {
      writeHead(code) { badUrlStatus = code; },
      end(chunk) { badUrlOut += chunk || ""; }
    });
    assert.equal(badUrlStatus, 400);
    assert.match(JSON.parse(badUrlOut).error, /Invalid request URL/);
  });

  it("returns clean HTTP 400 over a real TCP connection on 80 KB oversized body without ECONNRESET", async () => {
    const harness = createApiHarness({ allowAuth: true });
    const server = http.createServer((req, res) => harness.getHandler()(req, res));
    await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
    const { port } = server.address();

    try {
      const largeBody = JSON.stringify({ pad: "x".repeat(80 * 1024) });
      const res = await new Promise((resolve, reject) => {
        const req = http.request(
          {
            hostname: "127.0.0.1",
            port,
            path: "/dsh-webdesk/api/settings",
            method: "POST",
            headers: {
              "content-type": "application/json",
              "content-length": Buffer.byteLength(largeBody)
            }
          },
          (resp) => {
            let out = "";
            resp.setEncoding("utf8");
            resp.on("data", (d) => { out += d; });
            resp.on("end", () => resolve({ status: resp.statusCode, data: JSON.parse(out) }));
          }
        );
        req.on("error", reject);
        req.write(largeBody);
        req.end();
      });

      assert.equal(res.status, 400);
      assert.equal(res.data.ok, false);
      assert.match(res.data.error, /Request body too large/);
    } finally {
      await new Promise((resolve) => server.close(resolve));
    }
  });

  it("returns 404 with security headers on unknown paths or methods", async () => {
    const harness = createApiHarness({ allowAuth: true });

    const unknownPath = await harness.invokeRaw("GET", "/does-not-exist");
    assert.equal(unknownPath.status, 404);
    assert.equal(unknownPath.headers["Content-Type"], "application/json; charset=utf-8");
    assert.equal(unknownPath.headers["Cache-Control"], "private, no-store");
    assert.equal(unknownPath.headers["X-Content-Type-Options"], "nosniff");

    const wrongMethod = await harness.invokeRaw("GET", "/settings");
    assert.equal(wrongMethod.status, 404);
  });
});

describe("Repository compliance gate", () => {
  it("contains zero forbidden legacy strings across all non-git, non-node_modules files", () => {
    const forbidden = [
      ["Co", "dex"].join(""),
      ["Open", "AI"].join(""),
      ["lite", "-tray"].join(""),
      ["cd", "x-"].join("")
    ];
    const pattern = new RegExp(forbidden.map((s) => s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")).join("|"), "i");

    const textExts = new Set([
      ".js",
      ".mjs",
      ".cjs",
      ".cs",
      ".json",
      ".md",
      ".yml",
      ".yaml",
      ".txt",
      ".ps1",
      ".gitignore",
      ".gitattributes"
    ]);

    const extensionlessText = new Set(["license", ".gitignore", ".gitattributes"]);

    const hits = [];
    function walk(dir) {
      for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        if (entry.name === ".git" || entry.name === "node_modules") continue;
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
          walk(full);
        } else if (entry.isFile()) {
          const ext = path.extname(entry.name).toLowerCase();
          if (!textExts.has(ext) && !extensionlessText.has(entry.name.toLowerCase())) continue;
          const content = fs.readFileSync(full, "utf8");
          const match = content.match(pattern);
          if (match) {
            hits.push(`${path.relative(REPO_ROOT, full)} matched "${match[0]}"`);
          }
        }
      }
    }

    walk(REPO_ROOT);
    assert.deepEqual(hits, []);
  });
});
