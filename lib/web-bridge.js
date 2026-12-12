import crypto from "node:crypto";
import fs from "node:fs";
import net from "node:net";
import path from "node:path";
import { getRuntimeDir, isValidProfile } from "./defaults.js";

// A terminal-owned dsh web can share its event stream with the local WebDesk
// process. Only the temporary rendezvous key lives on disk. The browser URL
// and decision secret are sent over the authenticated pipe.
export function serveWebBridge({ profile, origin, authenticatedUrl, onConnect, onDisconnect, onError }) {
  const url = new URL(origin);
  if (!isValidProfile(profile) || !["127.0.0.1", "[::1]", "localhost"].includes(url.hostname) ||
      !["http:", "https:"].includes(url.protocol) || !url.port) return null;

  const port = Number(url.port);
  const dir = getRuntimeDir();
  const record = path.join(dir, "bridge-" + profile.toLowerCase() + "-" + port + ".json");
  const key = crypto.randomBytes(32).toString("hex");
  const pipe = "dsh-webdesk-" + crypto.randomUUID();
  let active;
  let closed = false;
  const connections = new Set();
  const server = net.createServer(socket => {
    connections.add(socket);
    socket.on("error", () => socket.destroy());
    socket.on("close", () => {
      connections.delete(socket);
      if (active === socket) {
        active = null;
        onDisconnect();
      }
    });
    socket.setTimeout(3000, () => socket.destroy());
    let input = "";
    socket.on("data", function handshake(chunk) {
      input += chunk.toString("ascii");
      if (input.length > key.length || active) return socket.destroy();
      if (input.length < key.length) return;
      if (!crypto.timingSafeEqual(Buffer.from(input), Buffer.from(key))) return socket.destroy();
      socket.off("data", handshake);
      socket.setTimeout(0);
      try {
        const secret = crypto.randomBytes(32).toString("hex");
        const address = new URL(authenticatedUrl());
        if (address.origin !== url.origin) throw new Error("Unexpected dsh service origin");
        active = socket;
        socket.write(JSON.stringify({ url: address.href, secret }) + "\n");
        onConnect(socket, secret);
      } catch (err) {
        socket.destroy();
        onError(err);
      }
    });
  });

  function close() {
    if (closed) return;
    closed = true;
    process.off("exit", close);
    for (const socket of connections) socket.destroy();
    if (server.listening) server.close();
    try {
      if (JSON.parse(fs.readFileSync(record, "utf8")).pipe === pipe) fs.unlinkSync(record);
    } catch (err) {
      if (err.code !== "ENOENT") onError(err);
    }
  }

  server.on("error", err => { close(); onError(err); });
  server.listen("\\\\.\\pipe\\" + pipe, () => {
    if (closed) return server.close();
    const tmp = record + "." + pipe + ".tmp";
    try {
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(tmp, JSON.stringify({ pid: process.pid, pipe, key }), { mode: 0o600, flag: "wx" });
      fs.renameSync(tmp, record);
    } catch (err) {
      try { fs.unlinkSync(tmp); } catch {}
      close();
      onError(err);
    }
  });
  process.once("exit", close);
  server.unref();
  return { port, close };
}
