// Bind only the two plugins' documented controls. Neither an arbitrary URL nor
// an arbitrary settings patch can be supplied by a tray client.
const controls = new Map([
  ["dsh-captions", { path: "/dsh-captions/api/", write: "toggle", read: data => data.status?.running }],
  ["dsh-select", { path: "/dsh-select/api/", write: "settings", read: data => data.settings?.enabled }]
]);

export const TRAY_PLUGINS = Object.freeze([...controls.keys()]);

export function trayPlugins(ids) {
  if (!Array.isArray(ids)) return [...TRAY_PLUGINS];
  const pins = new Map();
  for (const pin of ids) {
    if (controls.has(pin)) {
      pins.set(pin, pin);
      continue;
    }
    // Page pins are opaque slot IDs, never a path or an API capability.
    const page = pin?.page;
    if (typeof page !== "string" || !/^(section|tab):[^\s\x00-\x1f\x7f]{1,128}$/u.test(page) ||
        pins.has(page) || ["section:plugins", "section:dsh-webdesk", "section:dsh-captions", "section:dsh-select"].includes(page)) continue;
    const label = typeof pin.label === "string" ? pin.label.replace(/[\x00-\x1f\x7f]/g, " ").trim().slice(0, 64) : "";
    pins.set(page, { page, label: label || page.slice(page.indexOf(":") + 1) });
  }
  return [...pins.values()];
}

// Use the same local session exchange as the WebView, without opening the UI.
// Only the enabled bit crosses the native boundary. No history or settings payloads.
export function createTrayControls(ctx) {
  let auth;
  const changing = new Set();
  async function connect() {
    const base = new URL(ctx.webServer.getOrigin());
    if (!["127.0.0.1", "[::1]", "localhost"].includes(base.hostname) ||
        !["http:", "https:"].includes(base.protocol) || !base.port || base.username || base.password)
      throw new Error("Local web service required");
    const url = new URL(ctx.connection.authenticatedUrl(base.origin));
    if (url.origin !== base.origin) throw new Error("Unexpected service origin");
    const response = await fetch(url, { redirect: "manual", signal: AbortSignal.timeout(4000) });
    await response.body?.cancel();
    const cookie = response.headers.get("set-cookie")?.split(";")[0];
    if (response.status < 300 || response.status >= 400 || !cookie) throw new Error("Local session unavailable");
    return { origin: base.origin, cookie };
  }
  return async function control(id, enabled) {
    const adapter = controls.get(id);
    const write = enabled !== undefined;
    if (!adapter || (write && typeof enabled !== "boolean")) return { ok: false, reason: "unsupported" };
    if (changing.has(id)) return { ok: false, reason: "busy" };
    if (write) changing.add(id);
    try {
      auth ??= connect().catch(error => { auth = null; throw error; });
      const { origin, cookie } = await auth;
      const response = await fetch(origin + adapter.path + (write ? adapter.write : "state"), {
        method: write ? "POST" : "GET", redirect: "error",
        headers: { origin, cookie, "content-type": "application/json" },
        body: write ? JSON.stringify({ enabled }) : undefined,
        signal: AbortSignal.timeout(write ? 30000 : 6000)
      });
      if (!response.ok) {
        if (response.status === 401 || response.status === 403) auth = null;
        await response.body?.cancel();
        return { ok: false, reason: response.status === 404 ? "missing" : "unavailable" };
      }
      const data = await response.json();
      const actual = adapter.read(data);
      if (data.ok !== true || typeof actual !== "boolean") return { ok: false, reason: "unavailable" };
      return { ok: true, enabled: actual };
    } catch {
      return { ok: false, reason: "unavailable" };
    } finally {
      if (write) changing.delete(id);
    }
  };
}
