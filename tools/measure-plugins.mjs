// Measure a fresh import, not plugin activation. No profile settings, clients or model calls.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { pathToFileURL } from "node:url";

const home = process.env.DSH_HOME || path.join(os.homedir(), ".dsh");
const profile = path.resolve(process.argv[2] || path.join(home, "profiles", "web"));
const modules = path.join(profile, "node_modules");
const manifest = JSON.parse(fs.readFileSync(path.join(profile, "package.json"), "utf8"));
const sdk = process.argv[3] || path.join(process.env.APPDATA || "", "npm", "node_modules", "@deepseek-ai", "dsh");
const code = [
  "import { registerHooks } from 'node:module';",
  "registerHooks({ resolve(specifier, context, resolve) {",
  "  if (!specifier.startsWith('@deepseek-ai/') && !specifier.startsWith('@earendil-works/')) return resolve(specifier, context);",
  "  try { return resolve(specifier, context); } catch (err) {",
  "    if (err.code !== 'ERR_MODULE_NOT_FOUND') throw err;",
  "    return resolve(specifier, { ...context, parentURL: process.argv[2] });",
  "  }",
  "} });",
  "global.gc();",
  "const before = process.memoryUsage().heapUsed;",
  "try {",
  "  await import(process.argv[1]);",
  "  await new Promise(resolve => setImmediate(resolve));",
  "  global.gc();",
  "  const delta = (process.memoryUsage().heapUsed - before) / 1048576;",
  "  console.log('IMPORT_MIB=' + delta);",
  "} catch (err) { console.log('IMPORT_ERROR=' + (err.code || err.name)); }"
].join("\n");
const rows = [];
for (const name of Object.keys(manifest.dependencies ?? {}).sort()) {
  const dir = path.join(modules, name);
  const metadata = path.join(dir, "package.json");
  if (!fs.existsSync(metadata)) continue;
  const pkg = JSON.parse(fs.readFileSync(metadata, "utf8"));
  if (!pkg.dsh || !pkg.main) continue;
  const entry = pathToFileURL(path.join(dir, pkg.main)).href;
  const samples = [];
  let error;
  for (let i = 0; i < 3; i++) {
    const worker = spawnSync(process.execPath, [
      "--permission", "--allow-fs-read=" + process.execPath, "--allow-fs-read=" + modules, "--allow-fs-read=" + sdk, "--expose-gc",
      "--input-type=module", "-e", code, entry, pathToFileURL(path.join(sdk, "lib", "bin.js")).href
    ], {
      cwd: modules, encoding: "utf8", timeout: 15000, windowsHide: true,
      env: { SystemRoot: process.env.SystemRoot, WINDIR: process.env.WINDIR }
    });
    const delta = worker.stdout?.match(/^IMPORT_MIB=([-\d.]+)$/m);
    if (!delta) {
      error = worker.stdout?.match(/^IMPORT_ERROR=(\w+)$/m)?.[1] ?? worker.error?.code ?? "worker unavailable";
      break;
    }
    samples.push(Number(delta[1]));
  }
  rows.push({ plugin: name, version: pkg.version, heapMiB: error ?? +samples.sort((a, b) => a - b)[1].toFixed(2) });
}
console.table(rows);
