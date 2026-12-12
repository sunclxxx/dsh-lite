using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace DshWebDesk
{
    // Only the process that started dsh owns its lifetime. WebDesk can join a
    // terminal-owned server via a per-user descriptor and a local event pipe.
    internal sealed class WebBridge : IDisposable
    {
        private sealed class Record
        {
            public int pid { get; set; }
            public string pipe { get; set; }
            public string key { get; set; }
        }

        private sealed class Welcome
        {
            public string url { get; set; }
            public string secret { get; set; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverPid);

        private readonly NamedPipeClientStream _pipe;
        private readonly StreamReader _reader;
        public Uri Service { get; private set; }
        public int ServerPid { get; private set; }
        public string Secret { get; private set; }

        private WebBridge(string pipeName)
        {
            _pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            _reader = new StreamReader(_pipe, Encoding.UTF8);
        }

        public static async Task<WebBridge> ConnectAsync(string runtimeDir, string profile, int port)
        {
            var file = Path.Combine(runtimeDir, "bridge-" + profile.ToLowerInvariant() + "-" + port + ".json");
            if (!File.Exists(file)) return null;
            var serializer = new JavaScriptSerializer();
            var record = serializer.Deserialize<Record>(File.ReadAllText(file));
            if (record == null || record.pid <= 0 ||
                !Regex.IsMatch(record.pipe ?? "", @"\Adsh-webdesk-[a-f0-9-]{36}\z") ||
                !Regex.IsMatch(record.key ?? "", @"\A[a-f0-9]{64}\z")) return null;
            try
            {
                using (var process = Process.GetProcessById(record.pid))
                    if (process.HasExited) return null;
            }
            catch (ArgumentException) { return null; } // stale record from an interrupted host

            var bridge = new WebBridge(record.pipe);
            try
            {
                await Task.Run(() => bridge._pipe.Connect(1000));
                uint pid;
                if (!GetNamedPipeServerProcessId(bridge._pipe.SafePipeHandle, out pid) || pid != record.pid)
                    throw new IOException("本地服务进程已变化。");
                var key = Encoding.ASCII.GetBytes(record.key);
                await bridge._pipe.WriteAsync(key, 0, key.Length);
                var first = bridge.ReadLineAsync();
                if (await Task.WhenAny(first, Task.Delay(4000)) != first)
                    throw new TimeoutException("本地服务连接超时。");
                var hello = serializer.Deserialize<Welcome>(await first ?? "{}");
                Uri url;
                if (hello == null || !Regex.IsMatch(hello.secret ?? "", @"\A[a-f0-9]{64}\z") ||
                    !Uri.TryCreate(hello.url, UriKind.Absolute, out url) || !url.IsLoopback ||
                    url.Port != port || url.UserInfo.Length != 0 ||
                    (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
                    throw new IOException("本地服务未返回有效连接信息。");
                bridge.Service = url;
                bridge.ServerPid = record.pid;
                bridge.Secret = hello.secret;
                return bridge;
            }
            catch
            {
                bridge.Dispose();
                throw;
            }
        }

        public Task<string> ReadLineAsync() { return _reader.ReadLineAsync(); }
        public void Dispose() { _reader.Dispose(); }
    }
}
