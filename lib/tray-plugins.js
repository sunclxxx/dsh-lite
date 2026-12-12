// Settings store preferences only. A live plugin must register its own switch in the host process.
// No path, credentials, command or settings patch can be supplied from the tray.
const validId = id => typeof id === "string" && /^[a-zA-Z0-9@][a-zA-Z0-9@._/-]{0,127}$/.test(id)
  && id !== "plugins" && id !== "dsh-webdesk";
const clean = text => typeof text === "string" ? text.replace(/[\x00-\x1f\x7f]/g, " ").trim().slice(0, 64) : "";

// A glyph consists only of bounded strokes with an optional radius for rounded boxes.
function glyphFor(lines) {
  if (!Array.isArray(lines) || !lines.length || lines.length > 12 || !lines.every(line =>
    Array.isArray(line) && (line.length === 4 || line.length === 5) &&
    line.every(v => Number.isFinite(v) && Math.abs(v) <= 8) &&
    (line.length === 4 || (line[2] > line[0] && line[3] > line[1] && line[4] >= 0)))) return undefined;
  return lines.map(line => [...line]);
}

export function trayPlugins(ids) {
  if (!Array.isArray(ids)) return null; // Follow available switches until the user chooses pins.
  const pins = new Map();
  for (const pin of ids) {
    if (validId(pin)) {
      pins.set(pin, pin);
      continue;
    }
    const page = pin?.page;
    if (typeof page !== "string" || !/^(section|tab):[^\s\x00-\x1f\x7f]{1,128}$/u.test(page) ||
        pins.has(page) || ["section:plugins", "section:dsh-webdesk"].includes(page)) continue;
    pins.set(page, { page, label: clean(pin.label) || page.slice(page.indexOf(":") + 1) });
  }
  return [...pins.values()];
}

// Cordis owns listener lifetimes. Collect fresh descriptors so unloading a plugin revokes its control.
export function createTrayControls(ctx) {
  const changing = new Set();
  function collect() {
    const controls = new Map(), aliases = new Map(), conflicts = new Set();
    let accepting = true;
    function register(entry) {
      if (!accepting || !validId(entry?.id) || typeof entry.read !== "function" || typeof entry.set !== "function") return;
      const { id, read, set } = entry;
      if (controls.has(id)) { conflicts.add(id); return; }
      const zh = clean(entry.zh) || clean(entry.en) || id;
      controls.set(id, { id, zh, en: clean(entry.en) || zh, glyph: glyphFor(entry.glyph), read, set });
      if (Array.isArray(entry.aliases)) for (const alias of entry.aliases) {
        if (validId(alias)) aliases.set(alias, aliases.has(alias) ? null : id);
      }
    }
    try { ctx.emit?.("desktop/tray-controls", register); }
    catch { controls.clear(); }
    finally { accepting = false; }
    for (const id of conflicts) controls.delete(id);
    function resolve(pins) {
      const result = new Map();
      for (const pin of pins ?? controls.keys()) {
        const key = typeof pin === "string" ? pin : pin.page;
        const id = key.startsWith("section:") ? key.slice(8) : key;
        const canonical = controls.has(id) ? id : !conflicts.has(id) && aliases.get(id);
        if (canonical && controls.has(canonical)) result.set(canonical, canonical);
        else if (typeof pin !== "string") result.set(key, pin);
      }
      return [...result.values()];
    }
    return { controls, resolve };
  }

  function snapshot(pins, zh = true) {
    const { controls, resolve } = collect();
    const trayPlugins = resolve(pins);
    const trayControls = [...controls.values()].map(({ id, zh, en }) => ({ id, zh, en }));
    const rows = trayPlugins.map(pin => {
      if (typeof pin !== "string") return pin;
      const descriptor = controls.get(pin);
      return { id: pin, label: zh ? descriptor.zh : descriptor.en, glyph: descriptor.glyph };
    });
    return { trayPlugins, trayControls, rows };
  }

  async function control(pins, id, enabled) {
    if (!validId(id) || (enabled !== undefined && typeof enabled !== "boolean")) return { ok: false, reason: "unsupported" };
    const { controls, resolve } = collect();
    const adapter = controls.get(id);
    if (!adapter || !resolve(pins).includes(id)) return { ok: false, reason: "unsupported" };
    if (changing.has(id)) return { ok: false, reason: "busy" };
    const write = enabled !== undefined;
    if (write) changing.add(id);
    let timer;
    try {
      const deadline = new Promise((_, reject) => {
        timer = setTimeout(() => reject(new Error("Tray control timed out")), write ? 30000 : 6000);
        timer.unref?.();
      });
      const action = async () => {
        if (write) await adapter.set(enabled);
        return adapter.read();
      };
      const actual = await Promise.race([action(), deadline]);
      if (typeof actual === "boolean") return { ok: true, enabled: actual };
      return { ok: false, reason: "unavailable" };
    } catch {
      return { ok: false, reason: "unavailable" };
    } finally {
      clearTimeout(timer);
      if (write) changing.delete(id);
    }
  }
  return { snapshot, control };
}
