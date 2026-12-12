using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Message = System.Collections.Generic.Dictionary<string, object>;

internal static class McpRelay
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 2097152 };
    private static string _exe, _args, _catalog, _init;
    private static Message _metadata;
    private static readonly string Initialized = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";

    private static string Fingerprint(Message init)
    {
        var file = new FileInfo(_exe);
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".windows-mcp", "config.toml");
        var raw = "1\n" + _exe + "\n" + _args + "\n" + file.Length + "\n" + file.LastWriteTimeUtc.Ticks +
            "\n" + File.GetLastWriteTimeUtc(config).Ticks + "\n" + Json.Serialize(init["params"]);
        using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Utf8.GetBytes(raw)));
    }

    private static Process Start()
    {
        var start = new ProcessStartInfo(_exe, _args) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, StandardOutputEncoding = Utf8
        };
        start.EnvironmentVariables["PYTHONUTF8"] = "1";
        return Process.Start(start);
    }

    private static object Receive(Process child, object id)
    {
        for (int n = 0; n < 32; n++)
        {
            var read = child.StandardOutput.ReadLineAsync();
            if (!read.Wait(15000) || read.Result == null) throw new IOException();
            var reply = Json.Deserialize<Message>(read.Result);
            if (!reply.ContainsKey("id")) continue;
            if (!object.Equals(reply["id"], id) || !reply.ContainsKey("result")) throw new InvalidDataException();
            return reply["result"];
        }
        throw new InvalidDataException();
    }

    private static void Stop(Process child)
    {
        try { child.StandardInput.Close(); } catch { }
        try { if (!child.WaitForExit(2500)) child.Kill(); } catch { }
        child.Dispose();
    }

    // Discovery stores only public server information and tool schemas, never a call or its result.
    private static Message Discover(Message init)
    {
        string signature = Fingerprint(init);
        try
        {
            if (File.Exists(_catalog) && new FileInfo(_catalog).Length < Json.MaxJsonLength)
            {
                var cached = Json.Deserialize<Message>(File.ReadAllText(_catalog));
                if (object.Equals(cached["signature"], signature) && cached.ContainsKey("init") && cached.ContainsKey("list"))
                    return cached;
            }
        }
        catch { /* Rediscover missing or damaged metadata. */ }
        var child = Start();
        try
        {
            child.StandardInput.WriteLine(_init);
            var hello = Receive(child, init["id"]);
            child.StandardInput.WriteLine(Initialized);
            child.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
            var list = Receive(child, 1) as Message;
            if (list == null || !list.ContainsKey("tools")) throw new InvalidDataException();
            var data = new Message { { "signature", signature }, { "init", hello }, { "list", list } };
            try
            {
                var tmp = _catalog + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(data), Utf8);
                if (File.Exists(_catalog)) File.Replace(tmp, _catalog, null); else File.Move(tmp, _catalog);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return data;
        }
        finally { Stop(child); }
    }

    private static void Reply(Message request, object result)
    {
        Console.WriteLine(Json.Serialize(new { jsonrpc = "2.0", id = request["id"], result = result }));
    }

    private static async Task CopyLines(TextReader input, TextWriter output)
    {
        string line;
        while ((line = await input.ReadLineAsync().ConfigureAwait(false)) != null)
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
    }

    // Once activated, the upstream owns the entire protocol, including cancellation.
    // Never replay a request after an upstream failure.
    private static int Forward(string first, object id)
    {
        var child = Start();
        try
        {
            child.StandardInput.WriteLine(_init);
            Receive(child, id);
            child.StandardInput.WriteLine(Initialized);
            child.StandardInput.WriteLine(first);
            var output = Task.Run(() => CopyLines(child.StandardOutput, Console.Out));
            var input = Task.Run(() => CopyLines(Console.In, child.StandardInput));
            Task.WaitAny(input, output);
            return output.IsCompleted && !input.IsCompleted ? 1 : 0;
        }
        finally { Stop(child); }
    }

    private static int Main(string[] args)
    {
        if ((args.Length != 3 && args.Length != 5) || args[2] != "serve" ||
            !Regex.IsMatch(args[1], @"^(web|[A-F0-9]{32})$") ||
            !Path.IsPathRooted(args[0]) || !string.Equals(Path.GetFileName(args[0]), "windows-mcp.exe", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (args.Length == 5 && (args[3] != "--exclude-tools" || !Regex.IsMatch(args[4], @"^[A-Za-z0-9_,.-]+$"))) return 2;
        _exe = args[0];
        _args = args.Length == 3 ? "serve" : "serve --exclude-tools " + args[4];
        _catalog = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "windows-mcp-" + args[1] + ".catalog.json");
        try
        {
            Console.InputEncoding = Console.OutputEncoding = Utf8;
            _init = Console.ReadLine();
            if (_init == null) return 0;
            var init = Json.Deserialize<Message>(_init);
            if (!object.Equals(init["method"], "initialize")) return 2;
            _metadata = Discover(init);
            Reply(init, _metadata["init"]);
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                var request = Json.Deserialize<Message>(line);
                object method, parameters;
                request.TryGetValue("method", out method);
                request.TryGetValue("params", out parameters);
                var options = parameters as Message;
                if (object.Equals(method, "notifications/initialized")) continue;
                if (object.Equals(method, "ping")) Reply(request, new Message());
                else if (object.Equals(method, "tools/list") && (options == null || !options.ContainsKey("cursor")))
                    Reply(request, _metadata["list"]);
                else return Forward(line, init["id"]);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("WebDesk MCP transport stopped: " + ex.GetType().Name);
            return 1;
        }
    }
}
