import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { createRequire } from "node:module";

// Use the icon named by the installed DeepSeek Harness web manifest. A Windows icon
// directory can embed the original PNG bytes directly, without drawing a replacement.
export function packHarnessIcon(png) {
  if (png.length < 33 || png.readUInt32BE(0) !== 0x89504e47 || png.readUInt32BE(4) !== 0x0d0a1a0a ||
      png.readUInt32BE(16) !== 192 || png.readUInt32BE(20) !== 192) {
    throw new Error("Unexpected DeepSeek Harness app icon.");
  }
  const header = Buffer.alloc(22);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(1, 4);
  header[6] = header[7] = 192;
  header.writeUInt16LE(1, 10);
  header.writeUInt16LE(32, 12);
  header.writeUInt32LE(png.length, 14);
  header.writeUInt32LE(header.length, 18);
  return Buffer.concat([header, png]);
}

function writeIfChanged(output, bytes) {
  if (fs.existsSync(output) && bytes.equals(fs.readFileSync(output))) return;
  const tmp = output + "." + process.pid + ".tmp";
  try {
    fs.writeFileSync(tmp, bytes);
    fs.renameSync(tmp, output);
  } finally { fs.rmSync(tmp, { force: true }); }
}

export function ensureHarnessShortcutIcon(dir) {
  const output = path.join(dir, "DeepSeek Harness.ico");
  const roots = [
    path.dirname(process.argv[1] || process.execPath),
    path.dirname(process.execPath),
    path.join(process.env.APPDATA || path.join(os.homedir(), "AppData", "Roaming"), "npm"),
    ...(process.env.PATH || "").split(path.delimiter).filter(p => p && fs.existsSync(path.join(p, "dsh.cmd")))
  ];
  for (const root of roots) {
    const pkg = path.join(root, "node_modules", "@deepseek-ai", "dsh");
    for (const base of [root, fs.existsSync(pkg) ? fs.realpathSync(pkg) : pkg]) {
      const req = createRequire(path.resolve(base, "index.js"));
      for (const modules of req.resolve.paths("@deepseek-ai/dsh-web-frontend") || []) {
        const source = path.join(modules, "@deepseek-ai", "dsh-web-frontend", "dist", "icon-192.png");
        if (!fs.existsSync(source)) continue;
        const original = fs.readFileSync(source);
        writeIfChanged(output, packHarnessIcon(original));
        // Windows resolves the Start menu app ID through its PNG registration too.
        writeIfChanged(path.join(dir, "DeepSeek Harness.png"), original);
        return output;
      }
    }
  }
  if (fs.existsSync(output)) return output;
  throw new Error("找不到 DeepSeek Harness 原始图标，请检查 dsh-web-frontend 是否已安装。");
}
