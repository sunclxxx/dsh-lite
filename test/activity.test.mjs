import { it } from "node:test";
import assert from "node:assert/strict";
import { readActivity } from "../lib/activity.js";
import { packHarnessIcon } from "../lib/harness-icon.js";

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

it("embeds the supplied 192px PNG in a Windows icon without resampling", () => {
  const png = Buffer.alloc(48);
  Buffer.from("89504e470d0a1a0a0000000d49484452", "hex").copy(png);
  png.writeUInt32BE(192, 16);
  png.writeUInt32BE(192, 20);
  const icon = packHarnessIcon(png);
  assert.equal(icon.readUInt16LE(2), 1);
  assert.equal(icon.readUInt16LE(4), 1);
  assert.equal(icon.readUInt16LE(6), 0xc0c0);
  assert.equal(icon.readUInt32LE(14), png.length);
  assert.deepEqual(icon.subarray(icon.readUInt32LE(18)), png);
  assert.throws(() => packHarnessIcon(Buffer.alloc(5)), /Unexpected/);
});
