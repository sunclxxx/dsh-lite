import fs from "node:fs";
import path from "node:path";

// The packaged pixel whale has native Windows sizes plus a 256px PNG frame.
// Use that same frame for the Web UI, splash and Windows notification identity.
export const PIXEL_ICO = new URL("../native/tray.ico", import.meta.url);

export function pixelPng(ico = fs.readFileSync(PIXEL_ICO)) {
  if (ico.length >= 6 && ico.readUInt32LE(0) === 0x00010000) {
    const end = 6 + 16 * ico.readUInt16LE(4);
    for (let i = 6; i < end && end <= ico.length; i += 16) {
      if (ico[i] || ico[i + 1]) continue; // 0 represents 256 in an ICO directory.
      const length = ico.readUInt32LE(i + 8);
      const offset = ico.readUInt32LE(i + 12);
      if (offset < end || length < 33 || offset + length > ico.length) continue;
      const png = ico.subarray(offset, offset + length);
      if (png.readUInt32BE(0) === 0x89504e47 && png.readUInt32BE(4) === 0x0d0a1a0a &&
          png.readUInt32BE(16) === 256 && png.readUInt32BE(20) === 256) return png;
    }
  }
  throw new Error("Missing 256px PNG in the WebDesk pixel icon.");
}

function writeIfChanged(output, bytes) {
  if (fs.existsSync(output) && bytes.equals(fs.readFileSync(output))) return;
  const tmp = output + "." + process.pid + ".tmp";
  try {
    fs.writeFileSync(tmp, bytes);
    fs.renameSync(tmp, output);
  } finally { fs.rmSync(tmp, { force: true }); }
}

export function ensurePixelIcons(dir) {
  const ico = fs.readFileSync(PIXEL_ICO);
  const png = pixelPng(ico);
  const output = path.join(dir, "app.ico");
  writeIfChanged(output, ico);
  writeIfChanged(path.join(dir, "app-256.png"), png);

  // Existing and pinned shortcuts may still refer to the pre-upgrade filenames.
  for (const [name, bytes] of [["DeepSeek Harness.ico", ico], ["DeepSeek Harness.png", png]]) {
    const legacy = path.join(dir, name);
    if (fs.existsSync(legacy)) writeIfChanged(legacy, bytes);
  }
  return output;
}
