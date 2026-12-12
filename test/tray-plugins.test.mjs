import assert from "node:assert/strict";
import { test } from "node:test";
import http from "node:http";
import { sanitizeSettings } from "../lib/defaults.js";
import { createTrayControls } from "../lib/tray-plugins.js";

const captions = "dsh-captions", select = "dsh-select";

test("tray plugin preferences preserve order and allow hiding both shortcuts", () => {
  assert.deepEqual(sanitizeSettings({}).trayPlugins, [captions, select]);
  const config = sanitizeSettings({ trayPlugins: [select, null, "unknown", captions, select] });
  assert.deepEqual(config.trayPlugins, [select, captions]);
  assert.deepEqual(sanitizeSettings({ releaseOnClose: false }, config).trayPlugins, [select, captions]);
  assert.deepEqual(sanitizeSettings({ trayPlugins: [] }, config).trayPlugins, []);
});

test("page pins preserve slot identity without granting a switch or accepting a URL", async () => {
  const pin = { page: "section:third-party", label: "My plugin" };
  const tab = { page: "tab:other", label: "Extra tab" };
  const config = sanitizeSettings({ trayPlugins: [
    { ...pin, url: "https://example.org" }, select, pin, { ...tab, label: " Extra\ntab " },
    { page: "section:dsh-captions" }, { page: "tab:" }, { page: "section:with space" },
    { page: "https://example.org" }, { page: "tab:" + "a".repeat(129) }
  ] });
  assert.deepEqual(config.trayPlugins, [pin, select, tab]);
  assert.deepEqual(await createTrayControls({})(tab.page, true), { ok: false, reason: "unsupported" });
});

test("tray plugin controls return only confirmed state and reject duplicate writes", async t => {
  let logins = 0, status = 200;
  const calls = [];
  const server = http.createServer(async (req, res) => {
    if (req.url === "/login") {
      logins++;
      res.writeHead(302, { "set-cookie": "test=ok; HttpOnly", location: "/" }).end();
      return;
    }
    let body = "";
    for await (const chunk of req) body += chunk;
    calls.push([req.method, req.url, body, req.headers.origin, req.headers.cookie]);
    const enabled = body ? JSON.parse(body).enabled : false;
    res.writeHead(status, { "content-type": "application/json" });
    res.end(JSON.stringify(req.url.startsWith("/dsh-captions/")
      ? { ok: true, status: { running: enabled }, history: ["private"] }
      : { ok: true, settings: { enabled, other: "private" } }));
  });
  await new Promise((resolve, reject) => server.once("error", reject).listen(0, "127.0.0.1", resolve));
  t.after(() => server.close());
  const origin = "http://127.0.0.1:" + server.address().port;
  const control = createTrayControls({
    webServer: { getOrigin: () => origin },
    connection: { authenticatedUrl: base => base + "/login" }
  });
  const off = { ok: true, enabled: false };
  assert.deepEqual(await Promise.all([control(captions), control(select)]), [off, off]);
  const change = control(captions, true);
  assert.deepEqual(await control(captions, false), { ok: false, reason: "busy" });
  assert.deepEqual(await change, { ok: true, enabled: true });
  assert.deepEqual(await control(select, false), off);
  assert.equal(logins, 1);
  assert.deepEqual(calls.sort(), [
    ["GET", "/dsh-captions/api/state", "", origin, "test=ok"],
    ["GET", "/dsh-select/api/state", "", origin, "test=ok"],
    ["POST", "/dsh-captions/api/toggle", '{"enabled":true}', origin, "test=ok"],
    ["POST", "/dsh-select/api/settings", '{"enabled":false}', origin, "test=ok"]
  ]);
  status = 404;
  assert.deepEqual(await control(select), { ok: false, reason: "missing" });
  status = 403;
  assert.deepEqual(await control(select, true), { ok: false, reason: "unavailable" });
  status = 200;
  assert.deepEqual(await control(captions), off);
  assert.equal(logins, 2);
});

test("tray plugin requests cannot target arbitrary hosts, plugins or fields", async () => {
  let issued = false;
  const control = createTrayControls({
    webServer: { getOrigin: () => "http://outside.invalid:3080" },
    connection: { authenticatedUrl() { issued = true; } }
  });
  assert.deepEqual(await control("other", false), { ok: false, reason: "unsupported" });
  assert.deepEqual(await control(captions, "on"), { ok: false, reason: "unsupported" });
  assert.deepEqual(await control(select), { ok: false, reason: "unavailable" });
  assert.equal(issued, false);
});
