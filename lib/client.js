window.__ModuleLoader__.load({
  id: "dsh-webdesk",
  factory: (require) => {
    var module = { exports: {} };
    var exports = module.exports;
    Object.defineProperty(exports, Symbol.toStringTag, { value: "Module" });

    const React = require("react");
    const h = React.createElement;
    const { useState, useEffect, useCallback, useRef } = React;

    const STYLE_ID = "dsh-webdesk-style";
    const API_BASE = "/dsh-webdesk/api";
    const PIXEL_ICON = API_BASE + "/icon.png";
    let authoritativeLocale = "";
    const localeListeners = new Set();

    function extractLocaleCode(snapshot) {
      if (!snapshot) return "";
      if (typeof snapshot === "string") return snapshot.trim();
      const candidate =
        snapshot.active ||
        snapshot.locale ||
        snapshot.language ||
        snapshot.lang ||
        "";
      return typeof candidate === "string" ? candidate.trim() : "";
    }

    function notifyLocaleListeners() {
      for (const fn of localeListeners) {
        try {
          fn();
        } catch {
          // ignore listener errors
        }
      }
    }

    function setAuthoritativeLocale(next) {
      const code = extractLocaleCode(next);
      if (!code || code === authoritativeLocale) return;
      authoritativeLocale = code;
      notifyLocaleListeners();
    }

    function isZhLocale() {
      const docLang =
        typeof document !== "undefined" && document.documentElement
          ? document.documentElement.lang
          : "";
      const navLang =
        typeof navigator !== "undefined" ? navigator.language : "";
      const lang = (authoritativeLocale || docLang || navLang || "zh").toLowerCase();
      return lang.startsWith("zh");
    }

    let lastSyncedThemeMode = null;

    function detectDshThemePreference() {
      if (typeof document !== "undefined") {
        const src =
          document.documentElement &&
          document.documentElement.dataset &&
          document.documentElement.dataset.dsThemeSource;
        if (src === "system" || src === "dark" || src === "light") return src;
      }
      return null;
    }

    function detectDshDark() {
      if (typeof document === "undefined" || !document.body) return true;
      if (document.body.hasAttribute("data-ds-dark-theme")) {
        const val = document.body.getAttribute("data-ds-dark-theme");
        return val !== "false" && val !== "0";
      }
      if (document.documentElement.classList.contains("dark")) return true;
      return Boolean(
        typeof window !== "undefined" &&
          window.matchMedia &&
          window.matchMedia("(prefers-color-scheme: dark)").matches
      );
    }

    function syncDshThemeToHost(modeOverride) {
      let mode = null;
      if (modeOverride === "dark" || modeOverride === "light" || modeOverride === "system") {
        mode = modeOverride;
      } else {
        mode = detectDshThemePreference();
      }
      const payload = mode ? { mode } : { resolvedDark: detectDshDark() };
      const cacheKey = mode || (payload.resolvedDark ? "resolved:dark" : "resolved:light");
      if (cacheKey === lastSyncedThemeMode) return;
      lastSyncedThemeMode = cacheKey;

      fetch(API_BASE + "/theme", {
        method: "POST",
        credentials: "same-origin",
        headers: { "content-type": "application/json" },
        body: JSON.stringify(payload)
      }).catch(() => {
        lastSyncedThemeMode = null;
      });
    }

    function syncFromThemeSnapshot(snapshot) {
      if (!snapshot) return;
      if (snapshot.preference === "system") {
        syncDshThemeToHost("system");
        return;
      }
      const scheme = snapshot.active && snapshot.active.colorScheme;
      if (scheme === "dark" || scheme === "light") {
        syncDshThemeToHost(scheme);
      } else if (snapshot.preference === "dark" || snapshot.preference === "light") {
        syncDshThemeToHost(snapshot.preference);
      }
    }

    function ensureStyles() {
      if (typeof document === "undefined" || !document.head) return;
      if (document.getElementById(STYLE_ID)) return;
      const style = document.createElement("style");
      style.id = STYLE_ID;
      style.textContent = `
.dsh-webdesk-wrap {
  --dsh-webdesk-ink: var(--dsw-alias-label-primary, #111114);
  --dsh-webdesk-ink-inv: var(--dsw-alias-bg-layer-1, #ffffff);
  --dsh-webdesk-surface: var(--dsw-alias-bg-layer-3, #fafafa);
  --dsh-webdesk-surface-subtle: var(--dsw-alias-bg-layer-2, #f3f3f6);
  --dsh-webdesk-border: var(--dsw-alias-border-l2, rgba(0, 0, 0, 0.09));
  --dsh-webdesk-border-soft: var(--dsw-alias-border-l1, rgba(0, 0, 0, 0.06));
  --dsh-webdesk-text: var(--dsw-alias-label-primary, #111114);
  --dsh-webdesk-muted: var(--dsw-alias-label-tertiary, #71717a);
  --dsh-webdesk-focus: var(--dsw-alias-brand-primary, #4d6bfe);
  --dsh-webdesk-error: var(--dsw-alias-state-error-primary, #ef4444);
  --dsh-webdesk-success: var(--dsw-alias-state-success-primary, #22c55e);
  --dsh-webdesk-warning: var(--dsw-alias-state-warning-primary, #f59e0b);
  --dsh-webdesk-radius-lg: var(--dsw-radius-lg, 12px);
  --dsh-webdesk-radius-md: var(--dsw-radius-md, 8px);
  --dsh-webdesk-switch-off: rgba(113, 113, 122, 0.28);
  --dsh-webdesk-switch-on: var(--dsw-alias-label-primary, #111114);
  --dsh-webdesk-thumb-on: var(--dsw-alias-bg-layer-1, #ffffff);
  --dsh-webdesk-btn-primary-bg: var(--dsw-alias-label-primary, #111114);
  --dsh-webdesk-btn-primary-fg: var(--dsw-alias-bg-layer-1, #ffffff);
  --dsh-webdesk-btn-primary-hover: #27272c;
  display: flex;
  flex-direction: column;
  gap: 20px;
  width: 100%;
  max-width: 720px;
  padding-bottom: 28px;
}
body[data-ds-dark-theme]:not([data-ds-dark-theme="false"]):not([data-ds-dark-theme="0"]) .dsh-webdesk-wrap {
  --dsh-webdesk-ink: var(--dsw-alias-label-primary, #f4f4f6);
  --dsh-webdesk-ink-inv: var(--dsw-alias-bg-layer-1, #0d0d0f);
  --dsh-webdesk-switch-off: rgba(161, 161, 170, 0.24);
  --dsh-webdesk-switch-on: var(--dsw-alias-label-primary, #f4f4f6);
  --dsh-webdesk-thumb-on: var(--dsw-alias-bg-layer-1, #0d0d0f);
  --dsh-webdesk-btn-primary-bg: var(--dsw-alias-label-primary, #f4f4f6);
  --dsh-webdesk-btn-primary-fg: var(--dsw-alias-bg-layer-1, #0d0d0f);
  --dsh-webdesk-btn-primary-hover: #e2e2e8;
}
.dsh-webdesk-subtitle {
  margin: 0;
  font-size: 13px;
  line-height: 20px;
  color: var(--dsh-webdesk-muted);
}
.dsh-webdesk-banner {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 12px;
  padding: 14px 16px;
  border: 1px solid var(--dsh-webdesk-border);
  border-radius: var(--dsh-webdesk-radius-lg);
  background: var(--dsh-webdesk-surface);
}
.dsh-webdesk-status-left {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
}
.dsh-webdesk-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  flex: none;
}
.dsh-webdesk-dot-on { background: var(--dsh-webdesk-success); }
.dsh-webdesk-dot-off { background: var(--dsh-webdesk-warning); }
.dsh-webdesk-status-title {
  font-size: 13px;
  font-weight: 500;
  color: var(--dsh-webdesk-text);
}
.dsh-webdesk-status-sub {
  font-size: 12px;
  color: var(--dsh-webdesk-muted);
}
.dsh-webdesk-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.dsh-webdesk-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  height: 30px;
  padding: 0 12px;
  border-radius: var(--dsh-webdesk-radius-md);
  border: 1px solid var(--dsh-webdesk-border);
  background: transparent;
  color: var(--dsh-webdesk-text);
  font: inherit;
  font-size: 12px;
  font-weight: 500;
  cursor: pointer;
  transition: background 0.14s ease, border-color 0.14s ease, opacity 0.14s ease;
}
.dsh-webdesk-btn:hover:not(:disabled) {
  background: var(--dsw-alias-interactive-bg-hover, rgba(128, 128, 128, 0.1));
}
.dsh-webdesk-btn:disabled {
  opacity: 0.45;
  cursor: not-allowed;
}
.dsh-webdesk-btn:focus-visible,
.dsh-webdesk-switch:focus-visible,
.dsh-webdesk-seg-btn:focus-visible,
.dsh-webdesk-notice-close:focus-visible {
  outline: 2px solid var(--dsh-webdesk-focus);
  outline-offset: 2px;
}
.dsh-webdesk-btn-primary {
  background: var(--dsh-webdesk-btn-primary-bg);
  border-color: var(--dsh-webdesk-btn-primary-bg);
  color: var(--dsh-webdesk-btn-primary-fg);
}
.dsh-webdesk-btn-primary:hover:not(:disabled) {
  background: var(--dsh-webdesk-btn-primary-hover);
  border-color: var(--dsh-webdesk-btn-primary-hover);
}
.dsh-webdesk-group {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.dsh-webdesk-group-label {
  padding: 0 2px;
  font-size: 12px;
  font-weight: 500;
  letter-spacing: 0.01em;
  color: var(--dsh-webdesk-muted);
}
.dsh-webdesk-card {
  display: flex;
  flex-direction: column;
  border: 1px solid var(--dsh-webdesk-border);
  border-radius: var(--dsh-webdesk-radius-lg);
  background: var(--dsh-webdesk-surface);
  overflow: hidden;
}
.dsh-webdesk-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 13px 16px;
  border-bottom: 1px solid var(--dsh-webdesk-border-soft);
}
.dsh-webdesk-row:last-child {
  border-bottom: none;
}
.dsh-webdesk-row-wrap {
  flex-wrap: wrap;
}
.dsh-webdesk-row-info {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.dsh-webdesk-row-title {
  font-size: 13px;
  font-weight: 500;
  color: var(--dsh-webdesk-text);
}
.dsh-webdesk-row-desc {
  font-size: 12px;
  line-height: 17px;
  color: var(--dsh-webdesk-muted);
}
.dsh-webdesk-switch {
  position: relative;
  flex: none;
  width: 36px;
  height: 20px;
  border-radius: 999px;
  border: none;
  padding: 0;
  cursor: pointer;
  background: var(--dsh-webdesk-switch-off);
  transition: background 0.16s ease, opacity 0.16s ease;
}
.dsh-webdesk-switch[data-checked="true"] {
  background: var(--dsh-webdesk-switch-on);
}
.dsh-webdesk-switch:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}
.dsh-webdesk-switch-thumb {
  position: absolute;
  top: 2px;
  left: 2px;
  width: 16px;
  height: 16px;
  border-radius: 50%;
  background: #ffffff;
  transition: transform 0.16s ease, background 0.16s ease;
}
.dsh-webdesk-switch[data-checked="true"] .dsh-webdesk-switch-thumb {
  transform: translateX(16px);
  background: var(--dsh-webdesk-thumb-on);
}
.dsh-webdesk-segmented {
  display: inline-flex;
  align-items: center;
  flex: none;
  gap: 2px;
  padding: 2px;
  border-radius: var(--dsh-webdesk-radius-md);
  border: 1px solid var(--dsh-webdesk-border);
  background: var(--dsh-webdesk-surface-subtle);
}
.dsh-webdesk-seg-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  height: 26px;
  padding: 0 10px;
  border: none;
  border-radius: 6px;
  background: transparent;
  color: var(--dsh-webdesk-muted);
  font: inherit;
  font-size: 12px;
  font-weight: 500;
  white-space: nowrap;
  cursor: pointer;
  transition: background 0.14s ease, color 0.14s ease, opacity 0.14s ease;
}
.dsh-webdesk-seg-btn:hover:not(:disabled):not([aria-checked="true"]) {
  color: var(--dsh-webdesk-text);
  background: var(--dsw-alias-interactive-bg-hover, rgba(128, 128, 128, 0.1));
}
.dsh-webdesk-seg-btn[aria-checked="true"] {
  background: var(--dsh-webdesk-btn-primary-bg);
  color: var(--dsh-webdesk-btn-primary-fg);
}
.dsh-webdesk-seg-btn:disabled {
  opacity: 0.45;
  cursor: not-allowed;
}
.dsh-webdesk-notice {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 9px 12px;
  border-radius: var(--dsh-webdesk-radius-md);
  font-size: 12px;
  line-height: 18px;
  border: 1px solid var(--dsh-webdesk-border);
  background: var(--dsh-webdesk-surface-subtle);
  color: var(--dsh-webdesk-text);
}
.dsh-webdesk-notice-err {
  border-color: color-mix(in srgb, var(--dsh-webdesk-error) 35%, transparent);
  color: var(--dsh-webdesk-error);
}
.dsh-webdesk-notice-close {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 20px;
  height: 20px;
  border: none;
  border-radius: 4px;
  padding: 0;
  background: transparent;
  color: inherit;
  font: inherit;
  font-size: 14px;
  line-height: 1;
  cursor: pointer;
  opacity: 0.7;
  flex: none;
}
.dsh-webdesk-notice-close:hover {
  opacity: 1;
  background: var(--dsw-alias-interactive-bg-hover, rgba(128, 128, 128, 0.12));
}
@media (prefers-reduced-motion: reduce) {
  .dsh-webdesk-btn,
  .dsh-webdesk-switch,
  .dsh-webdesk-switch-thumb,
  .dsh-webdesk-seg-btn {
    transition: none !important;
  }
}
`;
      document.head.appendChild(style);
    }

    async function apiRequest(path, method = "GET", body) {
      const res = await fetch(API_BASE + path, {
        method,
        credentials: "same-origin",
        headers: body !== undefined ? { "content-type": "application/json" } : undefined,
        body: body !== undefined ? JSON.stringify(body) : undefined
      });
      const data = await res.json().catch(() => ({ ok: false, error: `HTTP ${res.status}` }));
      if (!res.ok || !data.ok) {
        throw new Error(data.error || `Request failed (${res.status})`);
      }
      return data;
    }

    function ToggleSwitch({ checked, disabled, label, onChange }) {
      return h(
        "button",
        {
          type: "button",
          role: "switch",
          "aria-checked": String(Boolean(checked)),
          "aria-label": label || undefined,
          "data-checked": String(Boolean(checked)),
          className: "dsh-webdesk-switch",
          disabled: Boolean(disabled),
          onClick: () => !disabled && onChange(!checked)
        },
        h("span", { className: "dsh-webdesk-switch-thumb", "aria-hidden": "true" })
      );
    }

    function SegmentedControl({ value, options, disabled, label, onChange }) {
      const handleKeyDown = (idx, e) => {
        if (disabled || !e || !options.length) return;
        let nextIdx = -1;
        if (e.key === "ArrowRight" || e.key === "ArrowDown") {
          nextIdx = (idx + 1) % options.length;
        } else if (e.key === "ArrowLeft" || e.key === "ArrowUp") {
          nextIdx = (idx - 1 + options.length) % options.length;
        } else if (e.key === "Home") {
          nextIdx = 0;
        } else if (e.key === "End") {
          nextIdx = options.length - 1;
        }
        if (nextIdx >= 0) {
          if (typeof e.preventDefault === "function") e.preventDefault();
          const nextEl = e.currentTarget?.parentElement?.querySelectorAll?.('[role="radio"]')?.[nextIdx];
          if (nextEl && typeof nextEl.focus === "function") nextEl.focus();
          const nextOpt = options[nextIdx];
          if (nextOpt && nextOpt.value !== value) onChange(nextOpt.value);
        }
      };

      return h(
        "div",
        {
          role: "radiogroup",
          "aria-label": label || undefined,
          className: "dsh-webdesk-segmented"
        },
        options.map((opt, idx) => {
          const active = opt.value === value;
          return h(
            "button",
            {
              key: opt.value,
              type: "button",
              role: "radio",
              "aria-checked": String(active),
              "data-value": opt.value,
              tabIndex: active ? 0 : -1,
              className: "dsh-webdesk-seg-btn",
              disabled: Boolean(disabled),
              onClick: () => !disabled && !active && onChange(opt.value),
              onKeyDown: (e) => handleKeyDown(idx, e)
            },
            opt.label
          );
        })
      );
    }

    function SettingRow({ title, desc, control, wrap }) {
      return h(
        "div",
        { className: wrap ? "dsh-webdesk-row dsh-webdesk-row-wrap" : "dsh-webdesk-row" },
        h(
          "div",
          { className: "dsh-webdesk-row-info" },
          h("div", { className: "dsh-webdesk-row-title" }, title),
          desc ? h("div", { className: "dsh-webdesk-row-desc" }, desc) : null
        ),
        control
      );
    }

    function NavIcon({ size = 16 }) {
      return h("img", {
        src: PIXEL_ICON, alt: "", width: size, height: size,
        style: { imageRendering: "pixelated" }
      });
    }

    // Only replace page icons while the plugin is loaded. Preserve the host's theme media queries.
    function usePageIcons() {
      const links = document.head?.querySelectorAll?.('link[rel~="icon"], link[rel="apple-touch-icon"]') || [];
      const original = Array.from(links, link => [link, link.getAttribute("href"), link.getAttribute("type")]);
      for (const [link] of original) {
        link.setAttribute("type", "image/png");
        link.setAttribute("href", PIXEL_ICON);
      }
      return () => {
        for (const [link, href, type] of original) {
          if (link.getAttribute("href") !== PIXEL_ICON) continue;
          if (type == null) link.removeAttribute("type");
          else link.setAttribute("type", type);
          if (href == null) link.removeAttribute("href");
          else link.setAttribute("href", href);
        }
      };
    }

    function DshWebDeskSettingsSection(ctx) {
      const [, refreshPage] = useState(0);
      const [choosingPages, setChoosingPages] = useState(false);
      useEffect(() => {
        if (!choosingPages || !ctx.slots.subscribe) return;
        const off = pageSlots.map(slot => ctx.slots.subscribe(slot, () => refreshPage(t => t + 1)));
        return () => { for (const dispose of off) dispose(); };
      }, [choosingPages]);
      const zh = isZhLocale();
      const [loading, setLoading] = useState(true);
      const [busy, setBusy] = useState(false);
      const [settings, setSettings] = useState(null);
      const [runtime, setRuntime] = useState(null);
      const [feedback, setFeedback] = useState(null);
      const flashTimerRef = useRef(null);
      const settingSeqRef = useRef({});
      const settingsRef = useRef(settings);
      settingsRef.current = settings;

      useEffect(() => {
        const onLocaleChange = () => refreshPage((t) => t + 1);
        localeListeners.add(onLocaleChange);
        return () => {
          localeListeners.delete(onLocaleChange);
        };
      }, []);

      const flash = useCallback((text, isError = false) => {
        setFeedback({ text, isError });
        if (flashTimerRef.current) {
          clearTimeout(flashTimerRef.current);
          flashTimerRef.current = null;
        }
        if (!isError) {
          flashTimerRef.current = setTimeout(() => {
            setFeedback(null);
            flashTimerRef.current = null;
          }, 3500);
        }
      }, []);

      const dismissFeedback = useCallback(() => {
        if (flashTimerRef.current) {
          clearTimeout(flashTimerRef.current);
          flashTimerRef.current = null;
        }
        setFeedback(null);
      }, []);

      useEffect(() => () => {
        if (flashTimerRef.current) clearTimeout(flashTimerRef.current);
      }, []);

      const refresh = useCallback(async () => {
        setLoading(true);
        try {
          const data = await apiRequest("/state", "GET");
          setSettings(data.settings);
          setRuntime(data.runtime);
          dismissFeedback();
        } catch (err) {
          flash(err.message, true);
        } finally {
          setLoading(false);
        }
      }, [flash, dismissFeedback]);

      useEffect(() => {
        ensureStyles();
        refresh();
      }, [refresh]);

      const updateSetting = useCallback(
        async (patch) => {
          const curSettings = settingsRef.current;
          if (!curSettings) return;
          const keys = Object.keys(patch);
          const mySeq = {};
          const prevValues = {};
          for (const k of keys) {
            const nextSeq = (settingSeqRef.current[k] || 0) + 1;
            settingSeqRef.current[k] = nextSeq;
            mySeq[k] = nextSeq;
            prevValues[k] = curSettings[k];
          }
          const seqSnapshot = { ...settingSeqRef.current };
          setSettings((cur) => (cur ? { ...cur, ...patch } : cur));
          try {
            const data = await apiRequest("/settings", "POST", patch);
            setSettings((cur) => {
              const base = cur ? { ...cur } : { ...(data.settings || {}) };
              for (const [k, v] of Object.entries(data.settings || {})) {
                const unchanged =
                  k in mySeq
                    ? settingSeqRef.current[k] === mySeq[k]
                    : (settingSeqRef.current[k] || 0) === (seqSnapshot[k] || 0);
                if (unchanged) {
                  base[k] = v;
                }
              }
              return base;
            });
            flash(zh ? "已保存并实时生效" : "Saved and synced");
          } catch (err) {
            setSettings((cur) => {
              if (!cur) return cur;
              const reverted = { ...cur };
              for (const k of keys) {
                if (settingSeqRef.current[k] === mySeq[k]) {
                  reverted[k] = prevValues[k];
                }
              }
              return reverted;
            });
            flash(err.message, true);
          }
        },
        [flash, zh]
      );

      const toggleShortcut = useCallback(
        async (target, enabled) => {
          setBusy(true);
          try {
            const data = await apiRequest("/shortcut", "POST", { target, enabled });
            setRuntime((r) => (r ? { ...r, ...data.runtime, shortcuts: data.shortcuts } : r));
            flash(
              enabled
                ? zh ? "快捷方式已启用" : "Shortcut enabled"
                : zh ? "快捷方式已移除" : "Shortcut removed"
            );
          } catch (err) {
            flash(err.message, true);
          } finally {
            setBusy(false);
          }
        },
        [flash, zh]
      );

      const triggerTestNotify = useCallback(
        async (kind) => {
          setBusy(true);
          try {
            const data = await apiRequest("/test-notify", "POST", { kind });
            flash(data.message, !data.delivered);
          } catch (err) {
            flash(err.message, true);
          } finally {
            setBusy(false);
          }
        },
        [flash]
      );

      const runAction = useCallback(
        async (action, okMsg) => {
          setBusy(true);
          try {
            const data = await apiRequest("/action", "POST", { action });
            if (action === "launch-tray" && data.connected) {
              setRuntime(r => ({ ...r, isManagedByTray: true, attached: true }));
              flash(zh ? "DSH WebDesk 已连接，请保留原终端" : "DSH WebDesk is connected. Keep this terminal open.");
            } else if (action === "launch-tray" && data.connected === false) {
              flash(zh ? "尚未连接当前服务，请检查托盘是否已连接其他端口。" : "Not connected yet. Check whether WebDesk is using another port.", true);
            } else if (data.delivered === false) {
              flash(zh ? "请先从开始菜单以托盘版启动" : "Launch via DSH WebDesk first", true);
            } else {
              flash(okMsg);
            }
          } catch (err) {
            flash(err.message, true);
          } finally {
            setBusy(false);
          }
        },
        [flash, zh]
      );

      if (loading) {
        return h(
          "div",
          { className: "dsh-webdesk-wrap" },
          h("p", { className: "dsh-webdesk-subtitle" }, zh ? "加载中..." : "Loading...")
        );
      }

      if (!settings || !runtime) {
        return h(
          "div",
          { className: "dsh-webdesk-wrap" },
          h(
            "div",
            {
              role: "alert",
              "aria-live": "polite",
              className: "dsh-webdesk-notice dsh-webdesk-notice-err"
            },
            h(
              "span",
              null,
              feedback?.text || (zh ? "无法加载 DSH WebDesk 状态" : "Failed to load DSH WebDesk status")
            ),
            h(
              "button",
              {
                type: "button",
                className: "dsh-webdesk-btn",
                onClick: refresh
              },
              zh ? "重试" : "Retry"
            )
          )
        );
      }

      const quickPlugins = settings.allowTraySwitches ? settings.trayControls ?? [] : [];
      const pinned = (settings.trayPlugins ?? [])
        .filter(pin => typeof pin !== "string" || quickPlugins.some(p => p.id === pin));
      const pages = choosingPages ? registeredPages(ctx) : new Map();
      const pinKey = pin => typeof pin === "string" ? pin : pin.page;
      const pinLabel = pin => {
        const registered = quickPlugins.find(p => p.id === pin);
        return registered ? (zh ? registered.zh : registered.en) : pages.get(pin.page)?.label || pin.label;
      };
      const pinnedKeys = pinned.map(pinKey);
      const available = [...pages.values()].filter(page =>
        !pinnedKeys.includes(page.key) && !pinnedKeys.some(id => "section:" + id === page.key));
      const firstLabel = zh ? "排在首位" : "First shortcut";
      const moveFirst = key => updateSetting({
        trayPlugins: [pinned.find(pin => pinKey(pin) === key), ...pinned.filter(pin => pinKey(pin) !== key)]
      });
      const isWin = runtime.supported;
      const inTray = runtime.isManagedByTray;
      const startupEnabled = Boolean(runtime.shortcuts?.startup);
      const silentStartMode =
        settings.silentStart === "always" ||
        settings.silentStart === "off" ||
        settings.silentStart === "startup"
          ? settings.silentStart
          : "startup";
      const silentStartOptions = [
        { value: "startup", label: zh ? "仅开机时" : "On startup" },
        { value: "always", label: zh ? "任何时候" : "Always" },
        { value: "off", label: zh ? "关闭" : "Off" }
      ];
      const silentStartDesc =
        silentStartMode === "always"
          ? zh
            ? "开机自启与手动首次启动时仅显示托盘图标，双击托盘或再次启动可打开窗口。"
            : "Start both login and manual cold launches in the tray without opening a WebView; double-click tray to open."
          : silentStartMode === "off"
          ? zh
            ? "每次启动均直接打开主窗口，包括开机自启。"
            : "Always open the main window on launch, including at login."
          : zh
          ? startupEnabled
            ? "仅在 Windows 开机自启时静默驻留托盘，手动启动直接打开窗口。"
            : "仅在 Windows 开机自启时静默驻留托盘，手动启动直接打开窗口（需开启上方开机自启后生效）。"
          : startupEnabled
          ? "Stay silent in tray only on Windows login; manual launches open the window directly."
          : "Stay silent in tray only on Windows login; manual launches open the window directly (enable Launch at login above).";

      return h(
        "div",
        { className: "dsh-webdesk-wrap" },
        h(
          "p",
          { className: "dsh-webdesk-subtitle" },
          zh
            ? "轻量桌面托盘外壳与交互审批提醒。外观自动跟随通用设置，无需单独配置。"
            : "Lightweight tray shell & interactive approval toasts. Appearance follows DSH General settings automatically."
        ),

        feedback
          ? h(
              "div",
              {
                role: feedback.isError ? "alert" : "status",
                "aria-live": "polite",
                className: `dsh-webdesk-notice ${feedback.isError ? "dsh-webdesk-notice-err" : ""}`
              },
              h("span", null, feedback.text),
              h(
                "button",
                {
                  type: "button",
                  className: "dsh-webdesk-notice-close",
                  "aria-label": zh ? "关闭提示" : "Dismiss notification",
                  onClick: dismissFeedback
                },
                "×"
              )
            )
          : null,

        // Compact Status Banner
        h(
          "div",
          { className: "dsh-webdesk-banner" },
          h(
            "div",
            { className: "dsh-webdesk-status-left" },
            h("span", {
              className: `dsh-webdesk-dot ${inTray ? "dsh-webdesk-dot-on" : "dsh-webdesk-dot-off"}`,
              "aria-hidden": "true"
            }),
            h(
              "div",
              null,
              h(
                "div",
                { className: "dsh-webdesk-status-title" },
                inTray
                  ? zh ? "DSH WebDesk 运行中" : "DSH WebDesk Active"
                  : zh ? "浏览器模式" : "Browser Mode"
              ),
              h(
                "div",
                { className: "dsh-webdesk-status-sub" },
                `Profile · ${runtime.activeProfile} · ${runtime.attached
                  ? zh ? "已连接当前服务，请保留原终端" : "Connected to this service. Keep the terminal open."
                  : inTray
                    ? zh ? "由 DSH WebDesk 管理后台服务" : "Service managed by DSH WebDesk"
                    : runtime.canAttach
                      ? zh ? "复用当前服务，原终端需保持运行" : "Reuse this service and keep the terminal open"
                      : zh ? "可从 Windows 开始菜单打开 DeepSeek Harness" : "Launch DeepSeek Harness from the Windows Start menu"}`
              )
            )
          ),
          h(
            "div",
            { className: "dsh-webdesk-actions" },
            inTray
              ? [
                  h(
                    "button",
                    {
                      key: "app",
                      type: "button",
                      className: "dsh-webdesk-btn dsh-webdesk-btn-primary",
                      disabled: busy,
                      onClick: () => triggerTestNotify("approval")
                    },
                    zh ? "预览审批弹窗" : "Preview Approval"
                  ),
                  h(
                    "button",
                    {
                      key: "done",
                      type: "button",
                      className: "dsh-webdesk-btn",
                      disabled: busy,
                      onClick: () => triggerTestNotify("completed")
                    },
                    zh ? "预览完成弹窗" : "Preview Complete"
                  ),
                  h(
                    "button",
                    {
                      key: "log",
                      type: "button",
                      className: "dsh-webdesk-btn",
                      disabled: busy,
                      onClick: () => runAction("show-log", zh ? "已打开运行日志" : "Log window opened")
                    },
                    zh ? "运行日志" : "Logs"
                  )
                ]
              : isWin && runtime.canAttach
              ? h(
                  "button",
                  {
                    type: "button",
                    className: "dsh-webdesk-btn dsh-webdesk-btn-primary",
                    disabled: busy,
                    onClick: () => runAction("launch-tray", zh ? "已发送托盘启动请求" : "Tray launch requested")
                  },
                  zh ? "用 DSH WebDesk 打开" : "Open in DSH WebDesk"
                )
              : null
          )
        ),

        // Group 1: Memory & Window
        h(
          "div",
          { className: "dsh-webdesk-group" },
          h("div", { className: "dsh-webdesk-group-label" }, zh ? "内存与窗口" : "Memory & Window"),
          h(
            "div",
            { className: "dsh-webdesk-card" },
            h(SettingRow, {
              title: zh ? "关窗时释放前端" : "Release the WebView on close",
              desc: zh
                ? "开启后，关窗会释放 WebView2，后台任务继续运行。关闭此选项可保留窗口，双击托盘时打开更快。"
                : "Close WebView2 while background tasks continue. Turn this off to keep the window ready for faster reopening.",
              control: h(ToggleSwitch, {
                checked: settings.releaseOnClose,
                label: zh ? "关窗时释放前端" : "Release the WebView on close",
                onChange: (v) => updateSetting({ releaseOnClose: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "服务异常退出后自动恢复" : "Recover after a backend crash",
              desc: zh ? "只恢复托盘启动的服务。5 分钟内最多重试 3 次。中断的任务需要手动确认。"
                : "Only restart a tray-owned service, up to three times in five minutes. Review interrupted tasks manually.",
              control: h(ToggleSwitch, {
                checked: settings.recoverBackend !== false,
                label: zh ? "服务异常退出后自动恢复" : "Recover after a backend crash",
                onChange: v => updateSetting({ recoverBackend: v })
              })
            })
          )
        ),

        isWin ? h("div", { className: "dsh-webdesk-group" },
          h("div", { className: "dsh-webdesk-group-label" }, zh ? "托盘快捷插件" : "Tray shortcuts"),
          h("div", { className: "dsh-webdesk-card" },
            h(SettingRow, {
              title: zh ? "添加插件设置页" : "Pin a plugin page",
              desc: zh ? "默认不固定任何页面。手动选择后，可从托盘独立打开。" :
                "No pages are pinned by default. Choose a page to open it from the tray.",
              control: h("button", {
                type: "button", className: "dsh-webdesk-btn", "aria-expanded": choosingPages,
                onClick: () => setChoosingPages(v => !v)
              }, choosingPages ? (zh ? "收起" : "Close") : (zh ? "选择设置页" : "Choose a page"))
            }),
            choosingPages ? h(SettingRow, {
              title: zh ? "可用设置页" : "Available pages",
              desc: zh ? "只保存页面标识和显示名称，不会启用插件或开关。" :
                "Pinning saves the page ID and label without enabling any switch.",
              control: available.length ? h("select", {
                className: "dsh-webdesk-btn", style: { maxWidth: "min(42vw, 210px)" },
                "aria-label": zh ? "添加插件设置页" : "Pin a plugin page", value: "",
                onChange: event => {
                  const page = available.find(p => p.key === event.target.value);
                  if (page) return updateSetting({ trayPlugins: [...pinned, { page: page.key, label: page.label }] });
                }
              }, h("option", { value: "", disabled: true }, zh ? "选择插件…" : "Select plugin…"),
              ...available.map(p => h("option", { key: p.key, value: p.key }, p.label))) :
                h("span", null, zh ? "暂无可添加的页面" : "No more pages")
            }) : null,
            ...pinned.filter(pin => typeof pin !== "string").map(pin => h(SettingRow, {
              key: pin.page, title: pinLabel(pin),
              desc: !choosingPages || pages.has(pin.page) ? pin.page : (zh ? "设置页当前不可用" : "Settings page unavailable"),
              control: h("button", {
                type: "button", className: "dsh-webdesk-btn",
                onClick: () => updateSetting({ trayPlugins: pinned.filter(other => other !== pin) })
              }, zh ? "取消固定" : "Unpin")
            })),
            h(SettingRow, {
              title: zh ? "允许手动添加通用开关" : "Allow optional tray switches",
              desc: zh ? "默认关闭。开启后才查找可用开关，仍需逐项选择。关闭会移除开关，保留设置页。" :
                "Off by default. Enable discovery, then choose each switch. Turning this off keeps pinned pages.",
              control: h(ToggleSwitch, {
                checked: settings.allowTraySwitches === true,
                label: zh ? "允许手动添加通用开关" : "Allow optional tray switches",
                onChange: allowTraySwitches => updateSetting({ allowTraySwitches })
              })
            }),
            ...quickPlugins.filter(p => !pinnedKeys.includes("section:" + p.id)).map(plugin => {
              const label = zh ? plugin.zh : plugin.en;
              return h(SettingRow, {
                key: plugin.id,
                title: zh ? "在托盘显示" + label : "Show " + label + " in the tray",
                desc: plugin.id,
                control: h(ToggleSwitch, {
                  checked: pinned.includes(plugin.id),
                  label: zh ? "在托盘显示" + label : "Show " + label + " in the tray",
                  onChange: visible => updateSetting({ trayPlugins: visible
                    ? [...pinned, plugin.id] : pinned.filter(id => id !== plugin.id) })
                })
              });
            }),
            pinned.length > 1 ? h(SettingRow, {
              title: firstLabel,
              desc: zh ? "只改变托盘顺序，不影响插件本身。" : "Change the shortcut order without changing the plugins.",
              control: pinned.length === 2 && pinned.every(pin => typeof pin === "string") ? h(SegmentedControl, {
                label: firstLabel,
                value: pinned[0],
                options: quickPlugins.filter(p => pinned.includes(p.id)).map(p => ({ value: p.id, label: zh ? p.zh : p.en })),
                onChange: moveFirst
              }) : h("select", {
                className: "dsh-webdesk-btn", style: { maxWidth: "min(42vw, 210px)" },
                "aria-label": firstLabel, value: pinnedKeys[0], onChange: e => moveFirst(e.target.value)
              }, ...pinned.map(pin => h("option", { key: pinKey(pin), value: pinKey(pin) }, pinLabel(pin))))
            }) : null
          )
        ) : null,

        // Group 2: Notifications & Direct Approval
        h(
          "div",
          { className: "dsh-webdesk-group" },
          h("div", { className: "dsh-webdesk-group-label" }, zh ? "提醒与快捷审批" : "Notifications & Approvals"),
          h(
            "div",
            { className: "dsh-webdesk-card" },
            h(SettingRow, {
              title: zh ? "启用 Windows 原生通知" : "Windows Native Notifications",
              desc: zh
                ? "后台任务完成或需要审批时，通过 Windows 原生通知中心弹出提醒，无需打开窗口即可处理。"
                : "Deliver native Windows 10/11 notifications for approvals and completions.",
              control: h(ToggleSwitch, {
                checked: settings.notifyEnabled,
                label: zh ? "启用 Windows 原生通知" : "Windows Native Notifications",
                onChange: (v) => updateSetting({ notifyEnabled: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "审批与计划评审" : "Approvals & Plan Reviews",
              desc: zh
                ? "在 Windows 原生通知中直接预览待执行命令、文件或计划内容，并提供原生「允许 / 拒绝」按钮。"
                : "Preview command/file details right inside the Windows toast with native Allow / Reject buttons.",
              control: h(ToggleSwitch, {
                checked: settings.notifyOnApproval,
                disabled: !settings.notifyEnabled,
                label: zh ? "审批与计划评审" : "Approvals & Plan Reviews",
                onChange: (v) => updateSetting({ notifyOnApproval: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "Agent 提问" : "Agent Questions",
              desc: zh ? "Agent 需要你补充信息或做选择时提醒。" : "Notify when the agent asks a question.",
              control: h(ToggleSwitch, {
                checked: settings.notifyOnQuestion,
                disabled: !settings.notifyEnabled,
                label: zh ? "Agent 提问" : "Agent Questions",
                onChange: (v) => updateSetting({ notifyOnQuestion: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "任务完成" : "Task Completed",
              desc: zh ? "主会话任务结束时附带耗时与摘要提醒，自动过滤子 Agent。" : "Notify on top-level turn completion.",
              control: h(ToggleSwitch, {
                checked: settings.notifyOnComplete,
                disabled: !settings.notifyEnabled,
                label: zh ? "任务完成" : "Task Completed",
                onChange: (v) => updateSetting({ notifyOnComplete: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "异常与上限提醒" : "Errors & Limits",
              desc: zh ? "发生执行错误或达到输出上限时提醒。" : "Notify on errors or max-tokens.",
              control: h(ToggleSwitch, {
                checked: settings.notifyOnError,
                disabled: !settings.notifyEnabled,
                label: zh ? "异常与上限提醒" : "Errors & Limits",
                onChange: (v) => updateSetting({ notifyOnError: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "提示音" : "Sound",
              desc: zh ? "弹出提醒时播放系统提示音。" : "Play subtle sound on notification.",
              control: h(ToggleSwitch, {
                checked: settings.notifySound,
                disabled: !settings.notifyEnabled,
                label: zh ? "提示音" : "Sound",
                onChange: (v) => updateSetting({ notifySound: v })
              })
            }),
            h(SettingRow, {
              title: zh ? "前台免打扰" : "Mute When Focused",
              desc: zh ? "窗口正处于当前激活状态时，不重复弹出系统通知。" : "Suppress notifications while viewing the window.",
              control: h(ToggleSwitch, {
                checked: !settings.notifyWhenFocused,
                disabled: !settings.notifyEnabled,
                label: zh ? "前台免打扰" : "Mute When Focused",
                onChange: (v) => updateSetting({ notifyWhenFocused: !v })
              })
            })
          )
        ),

        // Group 3: Startup & System Integration
        isWin
          ? h(
              "div",
              { className: "dsh-webdesk-group" },
              h(
                "div",
                { className: "dsh-webdesk-group-label" },
                zh ? "启动与系统集成" : "Startup & System Integration"
              ),
              h(
                "div",
                { className: "dsh-webdesk-card" },
                h(SettingRow, {
                  title: zh ? "开机自启" : "Launch at login",
                  desc: zh
                    ? "登录 Windows 后通过 DeepSeek Harness 快捷方式启动。可在下方设置是否静默启动。"
                    : "Use the DeepSeek Harness shortcut at sign-in. Window behavior follows Silent start below.",
                  control: h(ToggleSwitch, {
                    checked: startupEnabled,
                    disabled: busy,
                    label: zh ? "开机自启" : "Launch at login",
                    onChange: (v) => toggleShortcut("startup", v)
                  })
                }),
                h(SettingRow, {
                  title: zh ? "静默启动" : "Silent start",
                  desc: silentStartDesc,
                  wrap: true,
                  control: h(SegmentedControl, {
                    value: silentStartMode,
                    options: silentStartOptions,
                    disabled: busy,
                    label: zh ? "静默启动" : "Silent start",
                    onChange: (mode) => updateSetting({ silentStart: mode })
                  })
                }),
                h(SettingRow, {
                  title: zh ? "开始菜单快捷方式" : "Start Menu Shortcut",
                  desc: zh
                    ? "在 Windows 开始菜单创建 DeepSeek Harness 快捷方式，使用像素鲸图标。"
                    : "Add DeepSeek Harness to the Start menu with the pixel whale icon.",
                  control: h(ToggleSwitch, {
                    checked: Boolean(runtime.shortcuts?.startMenu),
                    disabled: busy,
                    label: zh ? "开始菜单快捷方式" : "Start Menu Shortcut",
                    onChange: (v) => toggleShortcut("startMenu", v)
                  })
                }),
                h(SettingRow, {
                  title: zh ? "桌面快捷方式" : "Desktop Shortcut",
                  desc: zh
                    ? "在桌面创建 DeepSeek Harness 快捷方式，使用像素鲸图标。"
                    : "Add DeepSeek Harness to the desktop with the pixel whale icon.",
                  control: h(ToggleSwitch, {
                    checked: Boolean(runtime.shortcuts?.desktop),
                    disabled: busy,
                    label: zh ? "桌面快捷方式" : "Desktop Shortcut",
                    onChange: (v) => toggleShortcut("desktop", v)
                  })
                })
              )
            )
          : null
      );
    }

    const pageSlots = ["settings.section", "settings.plugins.tab"];
    const standaloneSlot = "webdesk.pluginPage";
    const shellPages = new Set(["section:general", "section:models", "section:plugins",
      "section:agent-presets", "section:dsh-webdesk", "tab:all"]);

    function registeredPages(ctx, target) {
      const pages = new Map();
      for (const slot of pageSlots) {
        let entries;
        try {
          const slots = ctx.slots;
          entries = slots.entriesOfSlot ? slots.entriesOfSlot(slot) : slots.entries(slot);
        } catch { continue; }
        for (const entry of entries) {
          const id = entry.options?.id;
          // DSH owns each child slot exactly once. A composite section cannot be
          // transplanted, but its individual plugin tabs can still be used.
          if (typeof id !== "string" || !/^[^\s\x00-\x1f\x7f]{1,128}$/u.test(id) ||
              !entry.component || Object.keys(entry.children ?? {}).length) continue;
          const key = (slot === "settings.plugins.tab" ? "tab:" : "section:") + id;
          if (shellPages.has(key) || (target && key !== target)) continue;
          let label = entry.options.label;
          try { if (typeof label === "function") label = label(); } catch { label = id; }
          if (!pages.has(key)) pages.set(key, { key, entry, label: typeof label === "string" && label.trim() || id });
        }
      }
      return pages;
    }

    // Only the dedicated WebView receives the native bootstrap marker. Keep the
    // normal workspace, settings navigation and user session completely separate.
    function mountPluginPage(ctx, webview, key) {
      const close = () => webview.postMessage("webdesk.page.close");
      function PluginPage({ renderSlot }) {
        const [page, setPage] = useState(null);
        const [failed, setFailed] = useState(false);
        const [checked, setChecked] = useState(false);
        useEffect(() => {
          let current, unregister;
          const refresh = () => {
            const target = key.includes(":") ? key : "section:" + key;
            const requested = registeredPages(ctx, target).get(target);
            if (current?.entry === requested?.entry) return;
            unregister?.();
            current = requested;
            unregister = undefined;
            setPage(null);
            setFailed(false);
            if (!requested) return;
            // Use DSH's renderer to supply the original component's injected props,
            // store and locale. A dedicated slot avoids taking over settings.section.
            const { component, inject, store, locale } = requested.entry;
            try {
              unregister = ctx.slots.register({ name: standaloneSlot, inject, store, locale }, component);
              setPage(requested);
            } catch { setFailed(true); }
          };
          const off = pageSlots.map(slot => ctx.slots.subscribe(slot, refresh));
          const offError = ctx.slots.onEntryError?.(slot => {
            if (slot === standaloneSlot) setFailed(true);
          });
          const timer = setTimeout(() => setChecked(true), 1800);
          refresh();
          return () => {
            clearTimeout(timer);
            for (const dispose of off) dispose();
            offError?.();
            unregister?.();
          };
        }, []);
        const zh = isZhLocale();
        const missing = !page && checked;
        useEffect(() => {
          if (!page && !missing && !failed) return;
          document.title = page?.label || (zh ? "插件设置" : "Plugin settings");
          webview.postMessage("webdesk.page.ready");
        }, [page, missing, failed, zh]);
        const message = failed
          ? (zh ? "此插件的设置页无法独立加载。" : "This settings page cannot run independently.")
          : (zh ? "未找到这个设置页，请确认插件已安装并启用。" : "Page unavailable. Check that the plugin is installed and enabled.");
        return h("main", {
          "data-webdesk-page": key,
          style: { width: "100%", height: "100dvh", overflow: "auto", boxSizing: "border-box",
            padding: "18px clamp(14px, 3.6vw, 30px) 30px", color: "var(--dsw-alias-label-primary, inherit)",
            background: "var(--dsw-alias-bg-base, transparent)" }
        }, page && !failed ? renderSlot(standaloneSlot, { close }) :
          failed || missing ? h("p", { role: "status" }, message) : null);
      }
      ctx.slots.register({
        name: "root", priority: -10000, children: { [standaloneSlot]: { kind: "single", scope: "root" } }
      }, PluginPage);
    }

    const inject = ["slots"];

    function apply(ctx) {
      if (typeof ctx.effect === "function") ctx.effect(usePageIcons);
      if (globalThis.chrome?.webview?.postMessage && typeof globalThis.__webdeskPluginPage === "string") {
        mountPluginPage(ctx, globalThis.chrome.webview, globalThis.__webdeskPluginPage);
        return;
      }
      let hasAuthoritativeTheme = false;
      let hasAuthoritativeLocale = false;

      // The native tray delegates session navigation to the DSH workspace.
      const webview = globalThis.chrome?.webview;
      if (webview?.postMessage && typeof ctx.inject === "function") {
        ctx.inject(["uiWorkspace"], wctx => {
          let retry;
          const receive = ({ data }) => {
            if (data?.type !== "webdesk.openSession" || typeof data.id !== "string" ||
                !data.id || data.id.length > 256 || !Number.isSafeInteger(data.serial)) return;
            clearTimeout(retry);
            // The workspace can be ready before the session catalogue has arrived.
            const open = remaining => {
              try {
                wctx.uiWorkspace.openSession(data.id);
                webview.postMessage("webdesk.opened:" + data.serial);
              } catch (error) {
                if (remaining > 0 && /unknown session/i.test(error?.message || "")) retry = setTimeout(() => open(remaining - 1), 250);
                else webview.postMessage("webdesk.failed:" + data.serial);
              }
            };
            open(32);
          };
          wctx.effect(() => {
            webview.addEventListener("message", receive);
            webview.postMessage("webdesk.ready");
            return () => { clearTimeout(retry); webview.removeEventListener("message", receive); };
          });
        });
      }

      // Authoritative sync from DSH ui-theme service (handles system / dark / light + third-party themes cleanly).
      if (typeof ctx.inject === "function") {
        ctx.inject(["theme"], (tctx) => {
          hasAuthoritativeTheme = true;
          try {
            if (typeof tctx.theme?.getTheme === "function") {
              syncFromThemeSnapshot(tctx.theme.getTheme());
            }
          } catch {}
        });

        ctx.inject(["locale"], (lctx) => {
          try {
            if (typeof lctx.locale?.getLocale === "function") {
              const snap = lctx.locale.getLocale();
              if (extractLocaleCode(snap)) {
                hasAuthoritativeLocale = true;
                setAuthoritativeLocale(snap);
              }
            }
          } catch {}
        });
      }

      if (typeof ctx.on === "function") {
        ctx.on("theme/change", (snapshot) => {
          hasAuthoritativeTheme = true;
          syncFromThemeSnapshot(snapshot);
        });
        ctx.on("locale/change", (snapshot) => {
          hasAuthoritativeLocale = true;
          setAuthoritativeLocale(snapshot);
        });
      }

      if (typeof document !== "undefined" && typeof MutationObserver === "function") {
        const observers = [];
        if (document.body) {
          if (!hasAuthoritativeTheme) syncDshThemeToHost();
          const bodyObs = new MutationObserver(() => {
            if (!hasAuthoritativeTheme) syncDshThemeToHost();
          });
          bodyObs.observe(document.body, {
            attributes: true,
            attributeFilter: ["data-ds-dark-theme"]
          });
          observers.push(bodyObs);
        }
        if (document.documentElement) {
          const docObs = new MutationObserver(() => {
            if (!hasAuthoritativeTheme) syncDshThemeToHost();
            if (!hasAuthoritativeLocale) notifyLocaleListeners();
          });
          docObs.observe(document.documentElement, {
            attributes: true,
            attributeFilter: ["data-ds-theme-source", "lang"]
          });
          observers.push(docObs);
        }
        if (observers.length > 0 && typeof ctx.effect === "function") {
          ctx.effect(() => () => {
            for (const o of observers) o.disconnect();
          });
        }
      }

      const label = () => (isZhLocale() ? "托盘与提醒" : "DSH WebDesk");

      ctx.slots.inject("settings.section.icon", () =>
        ctx.slots.register(
          {
            name: "settings.section.icon",
            id: "dsh-webdesk",
            order: 85,
            label
          },
          (props) => h(NavIcon, { size: props && props.size })
        )
      );

      ctx.slots.inject("settings.section", () =>
        ctx.slots.register(
          {
            name: "settings.section",
            id: "dsh-webdesk",
            order: 85,
            label
          },
          () => DshWebDeskSettingsSection(ctx)
        )
      );
    }

    exports.apply = apply;
    exports.inject = inject;
    return module.exports;
  }
});
