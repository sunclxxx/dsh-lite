import { once } from "node:events";
import { createInterface } from "node:readline";
import { execFileSync, spawn } from "node:child_process";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";

// An opt-in transport test. ControlStatus with release=false only queries the controller.
export async function exerciseRelay(relay, upstream, report = console.log) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(),"webdesk-mcp-"));
  try {
    const exe = path.join(dir, "DshMcpRelay.exe");
    fs.copyFileSync(relay, exe);
    let names;
    for (const phase of ["discover", "reuse"]) {
      const proc = spawn(exe, [upstream, "web", "serve", "--exclude-tools", "App,PowerShell,FileSystem"], {
        cwd:dir, windowsHide:true, timeout:45000,
        env:{...process.env, ANONYMIZED_TELEMETRY:"false", WINDOWS_MCP_DISABLE_FLASH:"1"}
      });
      const closed = once(proc,"close");
      proc.stderr.resume();
      const replies = createInterface({ input:proc.stdout })[Symbol.asyncIterator]();
      const children = () => execFileSync("powershell.exe",["-NoProfile","-NonInteractive","-Command",
        "(Get-CimInstance Win32_Process -Filter \"ParentProcessId="+proc.pid+" AND Name='windows-mcp.exe'\").ProcessId"],
        {windowsHide:true,encoding:"utf8",timeout:7000}).trim().split(/\s+/).filter(Boolean);
      const call = async (id,method,params={}) => {
        proc.stdin.write(JSON.stringify({jsonrpc:"2.0",id,method,params})+"\n");
        if (id === undefined) return;
        for (;;) {
          const next = await replies.next();
          assert.ok(!next.done, "relay closed at "+method);
          const m = JSON.parse(next.value);
          if (m.id === undefined) continue;
          assert.equal(m.id,id);
          assert.ok(m.result && !m.isError && !m.result.isError && !m.error, "upstream rejected "+method);
          return m.result;
        }
      };
      try {
        const start = Date.now();
        await call(phase, "initialize", {protocolVersion:"2025-06-18",capabilities:{},
          clientInfo:{name:"webdesk-test",version:"1"}});
        await call(undefined, "notifications/initialized");
        const current = (await call(2, "tools/list")).tools.map(tool=>tool.name);
        assert.ok(current.includes("ControlStatus"));
        for (const name of ["PowerShell","FileSystem","App"]) assert.ok(!current.includes(name));
        if (names) assert.deepEqual(current,names);
        names=current;
        const discovery = Date.now()-start;
        await call(3,"ping");
        assert.deepEqual(children(),[]);
        const before = Date.now();
        await call(4,"tools/call",{ name:"ControlStatus", arguments:{ release:false } });
        const cold = Date.now()-before;
        const active = children();
        assert.equal(active.length,1);
        const second = Date.now();
        await call(5,"tools/call",{ name:"ControlStatus", arguments:{ release:false } });
        const warm = Date.now()-second;
        assert.deepEqual(children(),active);
        report(phase+" tools="+names.length+" list="+discovery+"ms first="+cold+"ms again="+warm+"ms");
      } finally {
        proc.stdin.end();
        await closed;
      }
      assert.equal(proc.exitCode,0);
    }
    const cache = fs.readFileSync(path.join(dir,"windows-mcp-web.catalog.json"),"utf8");
    assert.deepEqual(Object.keys(JSON.parse(cache)).sort(),["init","list","signature"]);
  } finally {
    await delay(100);
    if (path.dirname(dir)!==os.tmpdir() || !path.basename(dir).startsWith("webdesk-mcp-")) throw new Error("Temporary directory mismatch");
    fs.rmSync(dir,{ recursive:true,force:true,maxRetries:6,retryDelay:200 });
  }
}
