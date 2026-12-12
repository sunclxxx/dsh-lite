import assert from "node:assert/strict";
import { test } from "node:test";
import { sanitizeSettings } from "../lib/defaults.js";
import { createTrayControls, trayPlugins } from "../lib/tray-plugins.js";

const fixture = (id, extra = {}) => ({ id, zh: "示例", en: "Tool", read: () => false, set: () => {}, ...extra });
const harness = entries => createTrayControls({ emit(event, register) {
  assert.equal(event, "desktop/tray-controls");
  entries.forEach(register);
} });

test("legacy names and defaults are inert, page pins never discover or switch a provider", async () => {
  const page = { page: "section:alpha", label: "My page" };
  const fresh = sanitizeSettings({});
  assert.equal(fresh.allowTraySwitches, false);
  assert.deepEqual(fresh.trayPlugins, []);
  const upgraded = sanitizeSettings({ trayPlugins: ["beta", "alpha", page, null, page] });
  assert.deepEqual(upgraded.trayPlugins, [page]);
  let probes = 0;
  const tray = createTrayControls({ emit(event, register) { probes++; register(fixture("alpha")); } });
  for (const pins of [null, [], upgraded.trayPlugins]) {
    assert.deepEqual(tray.snapshot(pins).rows, pins ?? []);
    assert.deepEqual(await tray.control(pins, "alpha", true), { ok: false, reason: "unsupported" });
  }
  assert.equal(probes, 0);
  assert.deepEqual(tray.snapshot([page], true, true).rows, [page]);
  assert.equal(probes, 1);
});

test("switch discovery and pinning require separate opt-ins and can be revoked", () => {
  const page = { page: "tab:extra", label: "Tab" };
  const tray = harness([fixture("beta"), fixture("alpha")]);
  const config = sanitizeSettings({ allowTraySwitches: true });
  const available = tray.snapshot(config.trayPlugins, true, config.allowTraySwitches);
  assert.deepEqual(available.trayControls.map(p => p.id), ["beta", "alpha"]);
  assert.deepEqual(available.rows, []);
  const pinned = sanitizeSettings({ trayPlugins: ["beta", null, "alpha", "beta", "/bad", "section:fake", page] }, config);
  assert.deepEqual(pinned.trayPlugins, ["beta", "alpha", page]);
  assert.deepEqual(sanitizeSettings({ releaseOnClose: false }, pinned).trayPlugins, pinned.trayPlugins);
  const off = sanitizeSettings({ allowTraySwitches: false }, pinned);
  assert.deepEqual(off.trayPlugins, [page]);
  assert.deepEqual(sanitizeSettings({ allowTraySwitches: true }, off).trayPlugins, [page]);
});

test("slot pins are data, never permission to supply a route, credentials or control", async () => {
  const tab = { page: "tab:extra", label: "Extra tab" };
  const pins = trayPlugins([{ ...tab, url: "https://example.org", label: " Extra\ntab " },
    { page: "section:plugins" }, { page: "section:dsh-webdesk" }, { page: "tab:" }, { page: "section:bad key" }]);
  assert.deepEqual(pins, [tab]);
  const tray = harness([fixture("alpha")]);
  assert.deepEqual(await tray.control(pins, "alpha", true), { ok: false, reason: "unsupported" });
  assert.deepEqual(await tray.control(null, "tab:extra", true), { ok: false, reason: "unsupported" });
});

test("switches require exact IDs, reject conflicts, limit glyphs and follow unloads", async () => {
  const entries = [fixture("alpha", { aliases: ["previous"], glyph: [[-3, -1, 3, 1, 1]] }),
    fixture("beta", { glyph: [[-50, 2, 3, 0]] })];
  const tray = harness(entries);
  const snapshot = tray.snapshot(["previous", "alpha", "beta"], false);
  assert.deepEqual(snapshot.trayPlugins, ["alpha", "beta"]);
  assert.equal(snapshot.rows[0].label, "Tool");
  assert.deepEqual(snapshot.rows[0].glyph, [[-3, -1, 3, 1, 1]]);
  assert.equal(snapshot.rows[1].glyph, undefined);
  assert.equal(tray.snapshot(["alpha"]).rows[0].label, "示例");
  assert.equal((await tray.control(["previous"], "alpha")).reason, "unsupported");
  assert.deepEqual(Object.keys(snapshot.trayControls[0]).sort(), ["en", "id", "zh"]);
  entries.pop();
  assert.deepEqual(await tray.control(["beta"], "beta", true), { ok: false, reason: "unsupported" });
  entries.push(fixture("alpha"));
  assert.deepEqual(tray.snapshot(["alpha"]).rows, []);
});

test("only boolean state crosses the tray boundary, with one pending change per plugin", async () => {
  const pins = ["alpha", "beta", "failure"];
  let finish, enabled = false;
  const tray = harness([fixture("alpha", {
    read: () => enabled, set: next => new Promise(resolve => { finish = () => { enabled = next; resolve(); }; })
  }), fixture("beta", { read: () => ({ secret: true }) }), fixture("failure", { read() { throw Error("private"); } })]);
  assert.equal((await tray.control(pins, "alpha", "true")).reason, "unsupported");
  const action = tray.control(pins, "alpha", true);
  assert.equal((await tray.control(pins, "alpha", false)).reason, "busy");
  assert.equal((await tray.control(pins, "beta")).reason, "unavailable");
  assert.equal((await tray.control(pins, "failure")).reason, "unavailable");
  finish();
  assert.deepEqual(await action, { ok: true, enabled: true });
});
