import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import fs from "node:fs";
import net from "node:net";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";

async function until(predicate, message) {
  for (let i = 0; i < 250; i++) {
    if (predicate()) return;
    await delay(100);
  }
  throw new Error(message);
}

function alive(pid) {
  try { process.kill(pid, 0); return true; } catch { return false; }
}

// Run only against a disposable DSH_HOME. Use a real local DSH distribution,
// with a fresh profile and no model calls, shortcuts or toast registration.
export async function testServices(t, { root, home, exe, cli, measure }) {
  const runtime = path.join(home, "dsh-webdesk");
  const profile = path.join(home, "profiles", "web");
  const pkg = path.join(profile, "node_modules", "dsh-webdesk");
  fs.mkdirSync(pkg, { recursive: true });
  for (const item of ["package.json", "lib", "cordis.patch.yml"])
    fs.cpSync(path.join(root, item), path.join(pkg, item), { recursive: true });
  fs.copyFileSync(path.join(root, "cordis.patch.yml"), path.join(profile, "cordis.patch.yml"));
  const marker = path.join(home, "services.txt");
  // Register two inert promises in the real job registry of the isolated managed
  // instance. Short jobs exercise event delivery between reconciliation ticks.
  const host = path.join(pkg, "lib", "index.js");
  const plugin = fs.readFileSync(host, "utf8");
  const hook = 'ctx.inject(["jobs"], jctx => {';
  assert.ok(plugin.includes(hook));
  fs.writeFileSync(host, plugin.replace(hook, hook + `
    if (launchedByWebDesk) {
      // This empty profile has no agent composition to control unowned jobs.
      jctx.jobs.attachController("webdesk-test");
      setTimeout(() => {
        for (const ms of [500, 1000]) {
          jctx.jobs.start({
            kind: "test", label: "WebDesk counter fixture",
            run: () => ({ done: delay(ms, { status: "completed" }), cancel() {} })
          });
        }
      }, 700);
    }
  `));
  fs.appendFileSync(host,
    '\nimport { appendFileSync as mark } from "node:fs";\nmark(' + JSON.stringify(marker) + ', process.pid+"\\n");\n');
  const pids = () => fs.existsSync(marker) ? fs.readFileSync(marker, "utf8").trim().split(/\s+/).map(Number) : [];
  const listener = net.createServer();
  await new Promise((resolve, reject) => listener.once("error", reject).listen(0, "127.0.0.1", resolve));
  const port = listener.address().port;
  await new Promise(resolve => listener.close(resolve));
  const origin = "http://127.0.0.1:" + port;
  const bridge = path.join(runtime, "bridge-web-" + port + ".json");
  const logPath = path.join(runtime, "dsh-webdesk.log");
  const log = () => fs.existsSync(logPath) ? fs.readFileSync(logPath, "utf8") : "";
  fs.writeFileSync(path.join(runtime, "settings.json"), JSON.stringify({ port, silentStart: "always" }));
  const env = { ...process.env, DSH_HOME: home };
  delete env.DSH_WEBDESK_LAUNCHER;
  delete env.DSH_WEBDESK_IPC_SECRET;
  const opts = { env, cwd: home, windowsHide: true, stdio: "ignore" };
  const signal = flag => execFileSync(exe, [flag], { ...opts, timeout: 5000 });
  const server = spawn(process.execPath, [cli, "--profile", "web", "--no-open", "--host", "127.0.0.1",
    "--port", String(port)], { ...opts, stdio: ["ignore", "pipe", "pipe"] });
  let output = "";
  server.stdout.on("data", chunk => { output += chunk; });
  server.stderr.on("data", chunk => { output += chunk; });
  let tray;
  try {
    await until(() => server.exitCode !== null || (fs.existsSync(bridge) && /dsh web: http/.test(output)),
      "Missing local bridge or service announcement");
    assert.equal(server.exitCode, null);
    const address = output.match(/dsh web: (http:\/\/127\.0\.0\.1:\d+\/\S+)/)?.[1];
    assert.ok(address?.startsWith(origin + "/"));
    const login = await fetch(address, { redirect: "manual" });
    const cookie = login.headers.get("set-cookie")?.split(";")[0];
    assert.ok(cookie);
    const state = async () => {
      const res = await fetch(origin + "/dsh-webdesk/api/state", { headers: { cookie, origin } });
      assert.equal(res.status, 200);
      return (await res.json()).runtime;
    };
    assert.equal((await state()).canAttach, true);
    assert.equal(JSON.parse(fs.readFileSync(bridge)).pid, server.pid);
    assert.doesNotMatch(fs.readFileSync(bridge, "utf8"), /token=|secret|https?:/);
    tray = spawn(exe, ["--no-open"], opts);
    await until(() => /已就绪|ERROR/.test(log()), "WebDesk did not connect");
    assert.ok(log().includes("复用当前终端"));
    assert.equal((await state()).attached, true);
    assert.deepEqual(pids(), [server.pid]);
    signal("--stop");
    await until(() => tray.exitCode !== null, "Tray did not stop");
    assert.equal((await state()).attached, false);
    assert.equal(server.exitCode, null);
    t.diagnostic("One terminal backend remained responsive after the tray disconnected");
    await measure(address);
    assert.equal((await state()).attached, false);
    const bytes = execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
      "(Get-Process -Id " + server.pid + ").PrivateMemorySize64"], { windowsHide: true, encoding: "utf8" });
    t.diagnostic("After closing the real dsh web page, backend privateMiB=" + (Number(bytes) / 1048576).toFixed(1));
    const next = net.createServer();
    await new Promise((resolve, reject) => next.once("error", reject).listen(0, "127.0.0.1", resolve));
    const secondPort = next.address().port;
    await new Promise(resolve => next.close(resolve));
    fs.writeFileSync(path.join(runtime, "settings.json"), JSON.stringify({ port: secondPort, silentStart: "always" }));
    const previous = log().length;
    tray = spawn(exe, ["--no-open"], opts);
    await until(() => /已就绪|ERROR/.test(log().slice(previous)), "WebDesk did not start its own backend");
    assert.ok(log().slice(previous).includes("已就绪"));
    assert.equal(pids().length, 2);
    await until(() => log().slice(previous).includes("[PROBE] scoped metrics ready"), "Missing live tray readings");
    const jobCounts = () => [...log().slice(previous).matchAll(/\[PROBE\] jobs=(\d+)/g)].map(m => m[1]).join("");
    await until(() => jobCounts().includes("01210"), "Unexpected DSH job counts " + jobCounts());
    t.diagnostic("Verified the managed PID, private bytes, zero WebViews and DSH job counts 0-1-2-1-0");
    const owned = pids()[1];
    assert.ok(alive(owned));
    signal("--no-open");
    signal("--release");
    assert.deepEqual(pids(), [server.pid, owned]);
    assert.ok(alive(owned));
    signal("--stop");
    await until(() => tray.exitCode !== null && !alive(owned), "Owned service did not stop");
    assert.equal(server.exitCode, null);
    t.diagnostic("Silent repeat launch and release retained the owned PID. Stop ended only that PID");
    assert.doesNotMatch(log(), /[?&]token=[a-z0-9]{12}/i);
  } catch (err) {
    t.diagnostic("Service exit=" + server.exitCode + ", plugin loads=" + pids().length +
      ", local bridge=" + fs.existsSync(bridge) + ", ready=" + log().includes("已就绪"));
    throw err;
  } finally {
    if (tray?.exitCode === null) tray.kill();
    if (server.exitCode === null) server.kill();
  }
}
