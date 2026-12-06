window.__ModuleLoader__.load({
  id: "dsh-lite",
  factory: (require) => {
    var module = { exports: {} };
    var exports = module.exports;
    Object.defineProperty(exports, Symbol.toStringTag, { value: "Module" });

    const React = require("react");
    const h = React.createElement;
    const { useState, useEffect, useCallback, useRef } = React;

    const STYLE_ID = "dsh-lite-style";
    const API_BASE = "/dsh-lite/api";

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
.dsh-lite-wrap {
  --dsh-lite-ink: var(--dsw-alias-label-primary, #111114);
  --dsh-lite-ink-inv: var(--dsw-alias-bg-layer-1, #ffffff);
  --dsh-lite-surface: var(--dsw-alias-bg-layer-3, #fafafa);
  --dsh-lite-surface-subtle: var(--dsw-alias-bg-layer-2, #f3f3f6);
  --dsh-lite-border: var(--dsw-alias-border-l2, rgba(0, 0, 0, 0.09));
  --dsh-lite-border-soft: var(--dsw-alias-border-l1, rgba(0, 0, 0, 0.06));
  --dsh-lite-text: var(--dsw-alias-label-primary, #111114);
  --dsh-lite-muted: var(--dsw-alias-label-tertiary, #71717a);
  --dsh-lite-focus: var(--dsw-alias-brand-primary, #4d6bfe);
  --dsh-lite-error: var(--dsw-alias-state-error-primary, #ef4444);
  --dsh-lite-success: var(--dsw-alias-state-success-primary, #22c55e);
  --dsh-lite-warning: var(--dsw-alias-state-warning-primary, #f59e0b);
  --dsh-lite-radius-lg: var(--dsw-radius-lg, 12px);
  --dsh-lite-radius-md: var(--dsw-radius-md, 8px);
  --dsh-lite-switch-off: rgba(113, 113, 122, 0.28);
  --dsh-lite-switch-on: var(--dsw-alias-label-primary, #111114);
  --dsh-lite-thumb-on: var(--dsw-alias-bg-layer-1, #ffffff);
  --dsh-lite-btn-primary-bg: var(--dsw-alias-label-primary, #111114);
  --dsh-lite-btn-primary-fg: var(--dsw-alias-bg-layer-1, #ffffff);
  --dsh-lite-btn-primary-hover: #27272c;
  display: flex;
  flex-direction: column;
  gap: 20px;
  width: 100%;
  max-width: 720px;
  padding-bottom: 28px;
}
body[data-ds-dark-theme]:not([data-ds-dark-theme="false"]):not([data-ds-dark-theme="0"]) .dsh-lite-wrap {
  --dsh-lite-ink: var(--dsw-alias-label-primary, #f4f4f6);
  --dsh-lite-ink-inv: var(--dsw-alias-bg-layer-1, #0d0d0f);
  --dsh-lite-switch-off: rgba(161, 161, 170, 0.24);
  --dsh-lite-switch-on: var(--dsw-alias-label-primary, #f4f4f6);
  --dsh-lite-thumb-on: var(--dsw-alias-bg-layer-1, #0d0d0f);
  --dsh-lite-btn-primary-bg: var(--dsw-alias-label-primary, #f4f4f6);
  --dsh-lite-btn-primary-fg: var(--dsw-alias-bg-layer-1, #0d0d0f);
  --dsh-lite-btn-primary-hover: #e2e2e8;
}
.dsh-lite-subtitle {
  margin: 0;
  font-size: 13px;
  line-height: 20px;
  color: var(--dsh-lite-muted);
}
.dsh-lite-banner {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 12px;
  padding: 14px 16px;
  border: 1px solid var(--dsh-lite-border);
  border-radius: var(--dsh-lite-radius-lg);
  background: var(--dsh-lite-surface);
}
.dsh-lite-status-left {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
}
.dsh-lite-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  flex: none;
}
.dsh-lite-dot-on { background: var(--dsh-lite-success); }
.dsh-lite-dot-off { background: var(--dsh-lite-warning); }
.dsh-lite-status-title {
  font-size: 13px;
  font-weight: 500;
  color: var(--dsh-lite-text);
}
.dsh-lite-status-sub {
  font-size: 12px;
  color: var(--dsh-lite-muted);
}
.dsh-lite-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.dsh-lite-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  height: 30px;
  padding: 0 12px;
  border-radius: var(--dsh-lite-radius-md);
  border: 1px solid var(--dsh-lite-border);
  background: transparent;
  color: var(--dsh-lite-text);
  font: inherit;
  font-size: 12px;
  font-weight: 500;
  cursor: pointer;
  transition: background 0.14s ease, border-color 0.14s ease, opacity 0.14s ease;
}
.dsh-lite-btn:hover:not(:disabled) {
  background: var(--dsw-alias-interactive-bg-hover, rgba(128, 128, 128, 0.1));
}
.dsh-lite-btn:disabled {
  opacity: 0.45;
  cursor: not-allowed;
}
.dsh-lite-btn:focus-visible,
.dsh-lite-switch:focus-visible,
.dsh-lite-seg-btn:focus-visible,
.dsh-lite-notice-close:focus-visible {
  outline: 2px solid var(--dsh-lite-focus);
  outline-offset: 2px;
}
.dsh-lite-btn-primary {
  background: var(--dsh-lite-btn-primary-bg);
  border-color: var(--dsh-lite-btn-primary-bg);
  color: var(--dsh-lite-btn-primary-fg);
}
.dsh-lite-btn-primary:hover:not(:disabled) {
  background: var(--dsh-lite-btn-primary-hover);
  border-color: var(--dsh-lite-btn-primary-hover);
}
.dsh-lite-group {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.dsh-lite-group-label {
  padding: 0 2px;
  font-size: 12px;
  font-weight: 500;
  letter-spacing: 0.01em;
  color: var(--dsh-lite-muted);
}
.dsh-lite-card {
  display: flex;
  flex-direction: column;
  border: 1px solid var(--dsh-lite-border);
  border-radius: var(--dsh-lite-radius-lg);
  background: var(--dsh-lite-surface);
  overflow: hidden;
}
.dsh-lite-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 13px 16px;
  border-bottom: 1px solid var(--dsh-lite-border-soft);
}
.dsh-lite-row:last-child {
  border-bottom: none;
}
.dsh-lite-row-wrap {
  flex-wrap: wrap;
}
.dsh-lite-row-info {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.dsh-lite-row-title {
  font-size: 13px;
  font-weight: 500;
  color: var(--dsh-lite-text);
}
.dsh-lite-row-desc {
  font-size: 12px;
  line-height: 17px;
  color: var(--dsh-lite-muted);
}
.dsh-lite-switch {
  position: relative;
  flex: none;
  width: 36px;
  height: 20px;
  border-radius: 999px;
  border: none;
  padding: 0;
  cursor: pointer;
  background: var(--dsh-lite-switch-off);
  transition: background 0.16s ease, opacity 0.16s ease;
}
.dsh-lite-switch[data-checked="true"] {
  background: var(--dsh-lite-switch-on);
}
.dsh-lite-switch:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}
.dsh-lite-switch-thumb {
  position: absolute;
  top: 2px;
  left: 2px;
  width: 16px;
  height: 16px;
  border-radius: 50%;
  background: #ffffff;
  transition: transform 0.16s ease, background 0.16s ease;
}
.dsh-lite-switch[data-checked="true"] .dsh-lite-switch-thumb {
  transform: translateX(16px);
  background: var(--dsh-lite-thumb-on);
}
.dsh-lite-segmented {
  display: inline-flex;
  align-items: center;
  flex: none;
  gap: 2px;
  padding: 2px;
  border-radius: var(--dsh-lite-radius-md);
  border: 1px solid var(--dsh-lite-border);
  background: var(--dsh-lite-surface-subtle);
}
.dsh-lite-seg-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  height: 26px;
  padding: 0 10px;
  border: none;
  border-radius: 6px;
  background: transparent;
  color: var(--dsh-lite-muted);
  font: inherit;
  font-size: 12px;
  font-weight: 500;
  white-space: nowrap;
  cursor: pointer;
  transition: background 0.14s ease, color 0.14s ease, opacity 0.14s ease;
}
.dsh-lite-seg-btn:hover:not(:disabled):not([aria-checked="true"]) {
  color: var(--dsh-lite-text);
  background: var(--dsw-alias-interactive-bg-hover, rgba(128, 128, 128, 0.1));
}
.dsh-lite-seg-btn[aria-checked="true"] {
  background: var(--dsh-lite-btn-primary-bg);
  color: var(--dsh-lite-btn-primary-fg);
}
.dsh-lite-seg-btn:disabled {
  opacity: 0.45;
  cursor: not-allowed;
}
.dsh-lite-notice {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 9px 12px;
  border-radius: var(--dsh-lite-radius-md);
  font-size: 12px;
  line-height: 18px;
  border: 1px solid var(--dsh-lite-border);
  background: var(--dsh-lite-surface-subtle);
  color: var(--dsh-lite-text);
}
.dsh-lite-notice-err {
  border-color: color-mix(in srgb, var(--dsh-lite-error) 35%, transparent);
  color: var(--dsh-lite-error);
}
.dsh-lite-notice-close {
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
.dsh-lite-notice-close:hover {
  opacity: 1;
  background: var(--dsw-alias-interactive-bg-hover, rgba(128, 128, 128, 0.12));
}
@media (prefers-reduced-motion: reduce) {
  .dsh-lite-btn,
  .dsh-lite-switch,
  .dsh-lite-switch-thumb,
  .dsh-lite-seg-btn {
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
          className: "dsh-lite-switch",
          disabled: Boolean(disabled),
          onClick: () => !disabled && onChange(!checked)
        },
        h("span", { className: "dsh-lite-switch-thumb", "aria-hidden": "true" })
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
          className: "dsh-lite-segmented"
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
              className: "dsh-lite-seg-btn",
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
        { className: wrap ? "dsh-lite-row dsh-lite-row-wrap" : "dsh-lite-row" },
        h(
          "div",
          { className: "dsh-lite-row-info" },
          h("div", { className: "dsh-lite-row-title" }, title),
          desc ? h("div", { className: "dsh-lite-row-desc" }, desc) : null
        ),
        control
      );
    }

    function NavIcon({ size }) {
      const s = size || 16;
      return h(
        "svg",
        {
          width: s,
          height: s,
          viewBox: "0 0 24 24",
          fill: "none",
          stroke: "currentColor",
          strokeWidth: "1.75",
          strokeLinecap: "round",
          strokeLinejoin: "round"
        },
        h("rect", { x: "3", y: "4", width: "18", height: "13", rx: "2.5" }),
        h("path", { d: "M9 20h6" }),
        h("circle", { cx: "17.5", cy: "7.5", r: "1.8", fill: "currentColor", stroke: "none" })
      );
    }

    function DshLiteSettingsSection() {
      const [, setLocaleTick] = useState(0);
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
        const onLocaleChange = () => setLocaleTick((t) => t + 1);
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
            if (data.delivered === false) {
              flash(zh ? "请先从开始菜单以托盘版启动" : "Launch via DSH Lite first", true);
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
          { className: "dsh-lite-wrap" },
          h("p", { className: "dsh-lite-subtitle" }, zh ? "加载中..." : "Loading...")
        );
      }

      if (!settings || !runtime) {
        return h(
          "div",
          { className: "dsh-lite-wrap" },
          h(
            "div",
            {
              role: "alert",
              "aria-live": "polite",
              className: "dsh-lite-notice dsh-lite-notice-err"
            },
            h(
              "span",
              null,
              feedback?.text || (zh ? "无法加载 DSH Lite 状态" : "Failed to load DSH Lite status")
            ),
            h(
              "button",
              {
                type: "button",
                className: "dsh-lite-btn",
                onClick: refresh
              },
              zh ? "重试" : "Retry"
            )
          )
        );
      }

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
            ? "开机自启与手动首次启动均静默驻留托盘（零前端占用），双击托盘或再次启动可打开窗口。"
            : "Start silently in tray on both login and manual cold launches (0 MB UI RAM); double-click tray to open."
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
        { className: "dsh-lite-wrap" },
        h(
          "p",
          { className: "dsh-lite-subtitle" },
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
                className: `dsh-lite-notice ${feedback.isError ? "dsh-lite-notice-err" : ""}`
              },
              h("span", null, feedback.text),
              h(
                "button",
                {
                  type: "button",
                  className: "dsh-lite-notice-close",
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
          { className: "dsh-lite-banner" },
          h(
            "div",
            { className: "dsh-lite-status-left" },
            h("span", {
              className: `dsh-lite-dot ${inTray ? "dsh-lite-dot-on" : "dsh-lite-dot-off"}`,
              "aria-hidden": "true"
            }),
            h(
              "div",
              null,
              h(
                "div",
                { className: "dsh-lite-status-title" },
                inTray
                  ? zh ? "DSH Lite 运行中" : "DSH Lite Active"
                  : zh ? "浏览器模式" : "Browser Mode"
              ),
              h(
                "div",
                { className: "dsh-lite-status-sub" },
                inTray
                  ? `Profile · ${runtime.activeProfile} · ${zh ? "托盘与原生通知已就绪" : "Tray & native toasts ready"}`
                  : `Profile · ${runtime.activeProfile} · ${zh ? "仅浏览器会话" : "Browser session only"}`
              )
            )
          ),
          h(
            "div",
            { className: "dsh-lite-actions" },
            inTray
              ? [
                  h(
                    "button",
                    {
                      key: "app",
                      type: "button",
                      className: "dsh-lite-btn dsh-lite-btn-primary",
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
                      className: "dsh-lite-btn",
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
                      className: "dsh-lite-btn",
                      disabled: busy,
                      onClick: () => runAction("show-log", zh ? "已打开运行日志" : "Log window opened")
                    },
                    zh ? "运行日志" : "Logs"
                  )
                ]
              : isWin
              ? h(
                  "button",
                  {
                    type: "button",
                    className: "dsh-lite-btn dsh-lite-btn-primary",
                    disabled: busy,
                    onClick: () => runAction("launch-tray", zh ? "已启动 DSH Lite" : "DSH Lite launched")
                  },
                  zh ? "启动托盘版" : "Launch Tray Shell"
                )
              : null
          )
        ),

        // Group 1: Memory & Window
        h(
          "div",
          { className: "dsh-lite-group" },
          h("div", { className: "dsh-lite-group-label" }, zh ? "内存与窗口" : "Memory & Window"),
          h(
            "div",
            { className: "dsh-lite-card" },
            h(SettingRow, {
              title: zh ? "关闭窗口立即释放前端内存" : "Release UI memory immediately on close",
              desc: zh
                ? "点击 × 隐藏到托盘并销毁 WebView2（省约 320–370 MB），后台任务继续运行，双击托盘恢复会话与草稿。"
                : "Destroy WebView2 when closing to tray (~320-370 MB freed). Double-click tray to restore session & draft.",
              control: h(ToggleSwitch, {
                checked: settings.releaseOnClose,
                label: zh ? "关闭窗口立即释放前端内存" : "Release UI memory immediately on close",
                onChange: (v) => updateSetting({ releaseOnClose: v })
              })
            })
          )
        ),

        // Group 2: Notifications & Direct Approval
        h(
          "div",
          { className: "dsh-lite-group" },
          h("div", { className: "dsh-lite-group-label" }, zh ? "提醒与快捷审批" : "Notifications & Approvals"),
          h(
            "div",
            { className: "dsh-lite-card" },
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
              { className: "dsh-lite-group" },
              h(
                "div",
                { className: "dsh-lite-group-label" },
                zh ? "启动与系统集成" : "Startup & System Integration"
              ),
              h(
                "div",
                { className: "dsh-lite-card" },
                h(SettingRow, {
                  title: zh ? "开机自启" : "Launch at login",
                  desc: zh
                    ? "登录 Windows 后自动启动 DeepSeek Harness，是否静默由下方「静默启动」场景决定。"
                    : "Start DeepSeek Harness automatically when signing in to Windows. Window behavior follows Silent start below.",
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
                    ? "在 Windows 开始菜单创建入口，并启用系统原生通知。"
                    : "Add DeepSeek Harness to Start Menu and enable native Windows notifications.",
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
                    ? "在桌面创建快捷启动图标。"
                    : "Add a quick-launch shortcut on Desktop.",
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

    const inject = ["slots"];

    function apply(ctx) {
      let hasAuthoritativeTheme = false;
      let hasAuthoritativeLocale = false;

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

      const label = () => (isZhLocale() ? "托盘与提醒" : "DSH Lite");

      ctx.slots.inject("settings.section.icon", () =>
        ctx.slots.register(
          {
            name: "settings.section.icon",
            id: "dsh-lite",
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
            id: "dsh-lite",
            order: 85,
            label
          },
          DshLiteSettingsSection
        )
      );
    }

    exports.apply = apply;
    exports.inject = inject;
    return module.exports;
  }
});
