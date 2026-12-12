import assert from "node:assert/strict";
import { test } from "node:test";
import { sanitizeSettings } from "../lib/defaults.js";
import { createTrayControls, trayPlugins } from "../lib/tray-plugins.js";

const fixture = (id, extra = {}) => ({ id, zh: "示例", en: "Tool", read: () => false, set: () => {}, ...extra });
const harness = entries => createTrayControls({ emit(event, register) {
  assert.equal(event, "desktop/tray-controls");
  entries.forEach(register);
} });

test("empty installations are independent and explicit empty pins stay empty", () => {
  assert.deepEqual(createTrayControls({}).snapshot(null).rows, []);
  const tray = harness([fixture("beta"), fixture("alpha")]);
  assert.deepEqual(tray.snapshot(null).trayPlugins, ["beta", "alpha"]);
  const config = sanitizeSettings({ trayPlugins: ["beta", null, "alpha", "beta", "/bad", "section:fake"] });
  assert.deepEqual(config.trayPlugins, ["beta", "alpha"]);
  assert.deepEqual(sanitizeSettings({ releaseOnClose: false }, config).trayPlugins, config.trayPlugins);
  assert.deepEqual(tray.snapshot(sanitizeSettings({ trayPlugins: [] }, config).trayPlugins).rows, []);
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

test("the host resolves aliases, deduplicates, limits glyphs, localizes and revokes removed controls", async () => {
  const entries = [fixture("alpha", { aliases: ["previous"], glyph: [[-3, -1, 3, 1, 1]] }),
    fixture("beta", { glyph: [[-50, 2, 3, 0]] })];
  const tray = harness(entries);
  const snapshot = tray.snapshot(["previous", "alpha", { page: "section:alpha" }, "beta"], false);
  assert.deepEqual(snapshot.trayPlugins, ["alpha", "beta"]);
  assert.equal(snapshot.rows[0].label, "Tool");
  assert.deepEqual(snapshot.rows[0].glyph, [[-3, -1, 3, 1, 1]]);
  assert.equal(snapshot.rows[1].glyph, undefined);
  assert.equal(tray.snapshot(null).rows[0].label, "示例");
  assert.equal((await tray.control(["previous"], "alpha")).enabled, false);
  assert.deepEqual(Object.keys(snapshot.trayControls[0]).sort(), ["en", "id", "zh"]);
  entries.pop();
  assert.deepEqual(await tray.control(["beta"], "beta", true), { ok: false, reason: "unsupported" });
  entries.push(fixture("alpha"));
  assert.deepEqual(tray.snapshot(null).rows, []);
});

test("only boolean state crosses the tray boundary, with one pending change per plugin", async () => {
  let finish, enabled = false;
  const tray = harness([fixture("alpha", {
    read: () => enabled, set: next => new Promise(resolve => { finish = () => { enabled = next; resolve(); }; })
  }), fixture("beta", { read: () => ({ secret: true }) }), fixture("failure", { read() { throw Error("private"); } })]);
  assert.equal((await tray.control(null, "alpha", "true")).reason, "unsupported");
  const action = tray.control(null, "alpha", true);
  assert.equal((await tray.control(null, "alpha", false)).reason, "busy");
  assert.equal((await tray.control(null, "beta")).reason, "unavailable");
  assert.equal((await tray.control(null, "failure")).reason, "unavailable");
  finish();
  assert.deepEqual(await action, { ok: true, enabled: true });
});
