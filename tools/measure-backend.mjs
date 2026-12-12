// Compare a clean DSH web host with the same host running this checkout.
// Both samples use a disposable profile without loading any installed plugin.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import net from "node:net";
import { spawn, execFileSync } from "node:child_process";
import { once } from "node:events";
import { setTimeout as delay } from "node:timers/promises";

if (process.argv.length > 2) throw new Error("Usage: node tools/measure-backend.mjs");
const cli = process.env.DSH_WEBDESK_TEST_CLI || path.join(process.env.APPDATA, "npm/node_modules/@deepseek-ai/dsh/lib/bin.js");
const { name, version } = JSON.parse(fs.readFileSync(new URL("../package.json", import.meta.url), "utf8"));
const entry = new URL("../lib/index.js", import.meta.url).href;
const rounds = Number(process.env.WEBDESK_ROUNDS || 3);
if (!Number.isInteger(rounds) || rounds < 1 || rounds > 10) throw new Error("Invalid round count");
const median = values => [...values].sort((a,b) => a-b)[Math.floor(values.length / 2)];
const mb = n => +(n / 1048576).toFixed(2);
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "webdesk-ab-"));

async function measure(withWebDesk) {
  const trial = fs.mkdtempSync(path.join(temp, "trial-"));
  const env = { DSH_HOME: trial, HOME: trial, USERPROFILE: trial, LOCALAPPDATA: trial, APPDATA: trial,
    TEMP: trial, TMP: trial, NO_COLOR: "1" };
  for (const key of ["SystemRoot","WINDIR","ComSpec","PATH","PATHEXT","ProgramFiles","ProgramData","SystemDrive"]) {
    if (process.env[key]) env[key] = process.env[key];
  }
  const web = path.join(trial, "profiles/web");
  fs.mkdirSync(web, {recursive:true});
  const uri = JSON.stringify(entry);
  const wrapper = [
    'import fs from "node:fs";',
    withWebDesk ? 'export * from ' + uri + '; import * as plugin from ' + uri + ';' : "",
    "export async function apply(ctx, config) {",
    withWebDesk ? "const dispose = await plugin.apply(ctx, config);" : "const dispose = undefined;",
    'fs.writeFileSync("activated", "yes");',
    'const watch = setInterval(() => { if (!fs.existsSync("sample")) return;',
    'clearInterval(watch); global.gc(); setImmediate(() => { global.gc();',
    'fs.writeFileSync("values.json", JSON.stringify(process.memoryUsage())); }); }, 50);',
    "watch.unref(); return dispose; }"
  ].join("\n");
  fs.writeFileSync(path.join(web, "measure.mjs"), wrapper);
  fs.writeFileSync(path.join(web, "cordis.patch.yml"), "- insert:\n    - id: webdesk-bench\n      name: './measure.mjs'\n");
  const listener = net.createServer();
  listener.listen(0, "127.0.0.1");
  await once(listener, "listening");
  const port = listener.address().port;
  await new Promise(r => listener.close(r));
  const proc = spawn(process.execPath, ["--expose-gc", cli, "--profile","web","--no-open","--host","127.0.0.1","--port",String(port)],
    { env, cwd:trial, windowsHide:true, stdio:["ignore","pipe","pipe"] });
  const closed = once(proc, "close");
  let announced = false, tail = "", reason = "";
  function scan(chunk) {
    const content = tail + String(chunk);
    if (content.includes("dsh web: http")) announced = true;
    const code = content.match(/ERR_[A-Z_]+|MODULE_NOT_FOUND|TypeError|SyntaxError|ReferenceError/);
    if (code) reason = code[0];
    tail = content.slice(-128);
  }
  proc.stdout.on("data", scan);
  proc.stderr.on("data", scan);
  const has = file => fs.existsSync(path.join(trial,file));
  try {
    for (let i=0;i<350 && proc.exitCode === null && !(announced && (has("activated") || reason));i++) await delay(100);
    if (!announced || !has("activated")) throw new Error("startup="+announced+" activated="+has("activated")+" "+reason);
    await delay(1300);
    fs.writeFileSync(path.join(trial, "sample"), "");
    for (let i=0;i<60 && !has("values.json");i++) await delay(50);
    const data = JSON.parse(fs.readFileSync(path.join(trial,"values.json"),"utf8"));
    const bytes = Number(execFileSync("powershell.exe",["-NoProfile","-NonInteractive","-Command",
      "(Get-Process -Id " + proc.pid + ").PrivateMemorySize64"], {encoding:"utf8",windowsHide:true,timeout:6000}));
    return { heap:mb(data.heapUsed), private:mb(bytes) };
  } finally {
    if (proc.exitCode === null) proc.kill();
    await closed;
  }
}
try {
  const rows = [];
  for (let i = 0; i < rounds; i++) {
    const baseline = await measure(false);
    const sample = await measure(true);
    const row = { round: i + 1, name, version, baseline, ...sample,
      heapDelta: +(sample.heap - baseline.heap).toFixed(2),
      privateDelta: +(sample.private - baseline.private).toFixed(2) };
    rows.push(row);
    console.log(JSON.stringify(row));
  }
  console.log(JSON.stringify({ name, samples: rows.length, heapMedian: median(rows.map(row => row.heapDelta)),
    privateMedian: median(rows.map(row => row.privateDelta)) }));
} finally {
  if (path.dirname(temp) !== os.tmpdir() || !path.basename(temp).startsWith("webdesk-ab-")) throw new Error("Unexpected trial directory");
  fs.rmSync(temp, {recursive:true,force:true,maxRetries:6,retryDelay:200});
}
