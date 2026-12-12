import { it } from "node:test";
import assert from "node:assert/strict";
import { readActivity } from "../lib/activity.js";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { ensurePixelIcons, pixelPng, PIXEL_ICO } from "../lib/harness-icon.js";

it("deduplicates observed and live turns, shared jobs, and remote prompts", () => {
  const registries = {
    agents: { list: () => ["a", "b", "idle"].map(id => ({ id, status: id === "idle" ? "idle" : "running" })) },
    sessions: { list: () => [{ id: "detached" }] },
    jobs: { list: owner => [
      { id: "shared", status: "running" }, { id: "ended", status: "succeeded" },
      ...(owner === "detached" ? [{ id: "work", status: "stopping" }] : [])
    ] }
  };
  const gateway = { getPendingRemoteEvents: () => [
    { event: "approval/request" }, { event: "user-questions/request" }, { event: "unrelated" }
  ] };
  const ctx = { get: key => registries[key] };
  assert.deepEqual(readActivity(ctx, new Set(["a", "c"]), 1, gateway),
    { activeTurns: 3, activeJobs: 2, waitingRequests: 2, partial: false });
  assert.equal(readActivity(ctx, new Set(), 4, gateway).waitingRequests, 4);
  assert.deepEqual(readActivity({ get() { throw new Error("disposed"); } }, new Set(["a"]), 1),
    { activeTurns: 1, activeJobs: 0, waitingRequests: 1, partial: true });
});

it("uses the shipped multi-size pixel whale for the app, shortcuts and PNG consumers", () => {
  const ico = fs.readFileSync(PIXEL_ICO);
  assert.deepEqual(Array.from({ length: ico.readUInt16LE(4) }, (_, i) => ico[6 + 16 * i] || 256),
    [16, 24, 32, 48, 256]);
  const png = pixelPng();
  assert.equal(png.readUInt32BE(16), 256);
  assert.equal(png.readUInt32BE(20), 256);
  assert.ok(ico.includes(png));
  assert.throws(() => pixelPng(ico.subarray(0, -1)), /Missing/);

  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dsh-webdesk-icons-"));
  try {
    const app = ensurePixelIcons(dir);
    assert.equal(app, path.join(dir, "app.ico"));
    assert.deepEqual(fs.readFileSync(app), ico);
    assert.deepEqual(fs.readFileSync(path.join(dir, "app-256.png")), png);
    assert.equal(fs.existsSync(path.join(dir, "DeepSeek Harness.ico")), false);
    for (const file of ["DeepSeek Harness.ico", "DeepSeek Harness.png", "custom.ico"])
      fs.writeFileSync(path.join(dir, file), "old");
    ensurePixelIcons(dir);
    assert.deepEqual(fs.readFileSync(path.join(dir, "DeepSeek Harness.ico")), ico);
    assert.deepEqual(fs.readFileSync(path.join(dir, "DeepSeek Harness.png")), png);
    assert.equal(fs.readFileSync(path.join(dir, "custom.ico"), "utf8"), "old");
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
