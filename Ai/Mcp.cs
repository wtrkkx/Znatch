using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Znatch.Agents;

public sealed record McpTool(string Name, string Description, string Schema);

// the server answered with a JSON-RPC error (bad arguments, a tool that failed): the server itself is fine
public sealed class McpError(string message) : Exception(message);

// a connector that needs signing in (again)
public sealed class McpAuthNeeded(string message) : Exception(message);

// One MCP server, spoken to over JSON-RPC: a local process on stdin/stdout, or a URL (streamable HTTP).
// Started only when ZntchAI needs its tools; its token comes from Credential Manager.
public sealed class McpClient : IDisposable
{
    const string Protocol = "2025-06-18";
    public McpServer Def { get; }
    public List<McpTool> Tools { get; private set; } = [];

    Process? _proc;
    HttpClient? _http;
    string? _session;
    int _id;
    readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = [];
    readonly SemaphoreSlim _write = new(1);

    McpClient(McpServer def) => Def = def;

    public static string SecretKey(string server) => "Znatch/MCP/" + server;

    public static async Task<McpClient> Connect(McpServer def, CancellationToken ct)
    {
        var c = new McpClient(def);
        try
        {
            if (def.Url.Length > 0) c._http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }; // a Bearer never follows a redirect
            else c.Start();
            await c.Request("initialize", new JsonObject
            {
                ["protocolVersion"] = Protocol,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "Znatch", ["version"] = Backup.Version },
            }, ct, TimeSpan.FromSeconds(90)); // npx may download the server first
            await c.Notify("notifications/initialized", ct);
            var list = await c.Request("tools/list", new JsonObject(), ct, TimeSpan.FromSeconds(30));
            c.Tools = list.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array
                ? [.. tools.EnumerateArray().Select(Tool).OfType<McpTool>()]
                : [];
            return c;
        }
        catch { c.Dispose(); throw; }
    }

    // only tools whose input the model can be told plainly: an object with properties (no $ref / $defs)
    static McpTool? Tool(JsonElement t)
    {
        if (!t.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name) return null;
        var schema = t.TryGetProperty("inputSchema", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        if (schema.ValueKind == JsonValueKind.Object)
        {
            var raw = schema.GetRawText();
            if (raw.Contains("\"$ref\"") || raw.Contains("\"$defs\"") || raw.Contains("\"definitions\"")) return null;
            if (schema.TryGetProperty("properties", out var p) && p.ValueKind != JsonValueKind.Object) return null;
            if (schema.TryGetProperty("required", out var r) && (r.ValueKind != JsonValueKind.Array || r.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))) return null;
        }
        return new McpTool(name, t.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                           schema.ValueKind == JsonValueKind.Object ? schema.GetRawText() : """{"type":"object","properties":{}}""");
    }

    // a local server: the command as you'd type it ("npx @playwright/mcp@latest"); .cmd/.bat and PATH lookups go through cmd
    void Start()
    {
        var psi = Def.Command.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(Def.Command.Trim())
            ? new ProcessStartInfo(Def.Command.Trim())
            : new ProcessStartInfo("cmd.exe", "/d /s /c \"" + Def.Command.Trim() + "\"");
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        if (Def.TokenEnv.Length > 0 && Secrets.Get(SecretKey(Def.Name)) is { } token) psi.Environment[Def.TokenEnv] = token; // never in settings.json
        _proc = Process.Start(psi) ?? throw new IOException("nie uruchomił się");
        Job.Add(_proc); // dies with Znatch, even after a crash
        _proc.ErrorDataReceived += (_, _) => { }; // drained, or a chatty server blocks on a full pipe
        _proc.BeginErrorReadLine();
        _ = Task.Run(ReadLoop);
    }

    async Task ReadLoop()
    {
        try
        {
            while (_proc is { HasExited: false } p && await p.StandardOutput.ReadLineAsync() is { } line)
                if (line.TrimStart().StartsWith('{')) await Receive(line);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        Fail(new IOException("serwer MCP się zakończył"));
    }

    static bool IntId(JsonElement msg, out int id)
    {
        id = 0;
        return msg.TryGetProperty("id", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out id);
    }

    // a reply completes its request; a request from the server gets a polite "not supported"
    async Task Receive(string json)
    {
        JsonElement msg;
        try { msg = JsonDocument.Parse(json).RootElement.Clone(); } catch (JsonException) { return; }
        if (msg.ValueKind != JsonValueKind.Object) return;
        if (!msg.TryGetProperty("method", out _))
        {
            if (!IntId(msg, out var id)) return;
            TaskCompletionSource<JsonElement>? tcs;
            lock (_pending) _pending.Remove(id, out tcs);
            tcs?.TrySetResult(msg);
        }
        else if (msg.TryGetProperty("id", out var rid) && _proc != null)
            await WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(rid.GetRawText()), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "not supported" } }.ToJsonString());
    }

    void Fail(Exception ex)
    {
        lock (_pending) { foreach (var t in _pending.Values) t.TrySetException(ex); _pending.Clear(); }
    }

    async Task WriteLine(string json)
    {
        await _write.WaitAsync();
        try { await _proc!.StandardInput.WriteLineAsync(json); await _proc.StandardInput.FlushAsync(); }
        finally { _write.Release(); }
    }

    async Task<JsonElement> Request(string method, JsonObject args, CancellationToken ct, TimeSpan timeout)
    {
        int id = Interlocked.Increment(ref _id);
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args }.ToJsonString();
        JsonElement msg;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            if (_http != null) msg = await Post(body, id, limit.Token);
            else
            {
                var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pending) _pending[id] = tcs;
                await WriteLine(body);
                try { msg = await tcs.Task.WaitAsync(limit.Token); }
                finally { lock (_pending) _pending.Remove(id); }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException($"{method}: serwer nie odpowiedział"); } // not the user's Stop
        if (msg.TryGetProperty("error", out var err))
            throw new McpError(err.TryGetProperty("message", out var m) ? m.GetString() ?? "błąd" : err.GetRawText());
        return msg.TryGetProperty("result", out var r) ? r : default;
    }

    async Task Notify(string method, CancellationToken ct)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method }.ToJsonString();
        if (_http == null) { await WriteLine(body); return; }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try { using var _ = await Send(body, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException($"{method}: serwer nie odpowiedział"); }
    }

    // streamable HTTP: one POST per message; the answer is JSON or an event stream with it inside.
    // A 401 refreshes the sign-in once; after that the connector has to be connected again.
    async Task<HttpResponseMessage> Send(string body, CancellationToken ct, bool retried = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Def.Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        req.Headers.Add("MCP-Protocol-Version", Protocol);
        if (_session != null) req.Headers.Add("Mcp-Session-Id", _session);
        if (await McpAuth.Bearer(Def.Name, ct) is { } token) req.Headers.Authorization = new("Bearer", token);
        var resp = await _http!.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var s)) _session = s.FirstOrDefault();
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            resp.Dispose();
            if (!retried && await McpAuth.TryRefresh(Def.Name, ct)) return await Send(body, ct, retried: true);
            throw new McpAuthNeeded("wymaga połączenia (Ustawienia → ZntchAI → Konektory → Połącz)");
        }
        return resp;
    }

    async Task<JsonElement> Post(string body, int id, CancellationToken ct)
    {
        using var resp = await Send(body, ct);
        if (!resp.IsSuccessStatusCode) throw new IOException($"HTTP {(int)resp.StatusCode}");
        if (resp.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:")) continue;
                try
                {
                    var msg = JsonDocument.Parse(line[5..].Trim()).RootElement.Clone();
                    if (IntId(msg, out var n) && n == id) return msg;
                }
                catch (JsonException) { }
            }
            throw new IOException("serwer nie odpowiedział");
        }
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct)).RootElement.Clone();
    }

    // the tool's text content; pictures and other content are named, not sent on
    public async Task<(string Text, bool Error)> Call(string tool, JsonElement args, CancellationToken ct)
    {
        var r = await Request("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(args.ValueKind == JsonValueKind.Object ? args.GetRawText() : "{}") }, ct, TimeSpan.FromMinutes(3));
        var sb = new StringBuilder();
        if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var c in content.EnumerateArray())
                sb.AppendLine(c.TryGetProperty("type", out var t) && t.GetString() == "text" && c.TryGetProperty("text", out var tx) ? tx.GetString() : $"[{(c.TryGetProperty("type", out var t2) ? t2.GetString() : "?")}]");
        var text = sb.ToString().Trim();
        if (text.Length > 20_000) text = text[..20_000] + "…";
        return (text, r.ValueKind == JsonValueKind.Object && r.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True);
    }

    public void Dispose()
    {
        Fail(new ObjectDisposedException("MCP"));
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _proc?.Dispose();
        _http?.Dispose();
    }

    // a Windows job that kills its processes when Znatch's handle to it closes, crash included
    static class Job
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Basic { public long A, B; public uint LimitFlags; public UIntPtr C, D; public uint E; public UIntPtr F; public uint G, H; }
        [StructLayout(LayoutKind.Sequential)]
        struct Extended { public Basic Basic; public ulong I1, I2, I3, I4, I5, I6; public UIntPtr P1, P2, P3, P4; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string? name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref Extended info, int size);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        static readonly IntPtr Handle = Make();

        static IntPtr Make()
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            var info = new Extended { Basic = new Basic { LimitFlags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            SetInformationJobObject(h, 9, ref info, Marshal.SizeOf<Extended>()); // JobObjectExtendedLimitInformation
            return h;
        }

        public static void Add(Process p) { try { AssignProcessToJobObject(Handle, p.Handle); } catch (InvalidOperationException) { } }
    }
}

// The servers ZntchAI uses: connected on its first message (or again when needed), stopped when it's switched off
// or Znatch closes. Their tools reach the model as mcp__server__tool, ask before each use by default, results are data.
public static class Mcp
{
    static readonly Dictionary<string, McpClient> Live = [];
    static readonly Dictionary<string, (string Server, string Tool)> Names = [];
    static bool _exitHooked;

    // the API allows [a-zA-Z0-9_-]{1,64}; server names are letters, digits and "-" only, so names can't collide across servers
    public static string ToolName(string server, string tool)
    {
        var n = Regex.Replace($"mcp__{server}__{tool}", "[^a-zA-Z0-9_-]", "_");
        return n.Length > 64 ? n[..64] : n;
    }

    public static bool ValidName(string name) => Regex.IsMatch(name, "^[A-Za-z0-9-]{1,30}$");

    public static bool IsMcp(string tool) => tool.StartsWith("mcp__");

    static async Task<McpClient> Client(McpServer s, CancellationToken ct)
    {
        if (Live.TryGetValue(s.Name, out var c)) return c;
        if (!_exitHooked && System.Windows.Application.Current is { } app) { app.Exit += (_, _) => StopAll(); _exitHooked = true; }
        c = await McpClient.Connect(s, ct);
        Live[s.Name] = c;
        Remember(s.Name, c.Tools);
        return c;
    }

    // the tool names, saved so Settings can show their permissions without connecting
    static void Remember(string server, List<McpTool> tools)
    {
        var list = Settings.Current.McpServers;
        int i = list.FindIndex(x => x.Name == server);
        var names = tools.Select(t => t.Name).ToArray();
        if (i >= 0 && !(list[i].Tools ?? []).SequenceEqual(names)) { list[i] = list[i] with { Tools = names }; Settings.Current.Save(); }
    }

    // the tools of every server that's on; a server that can't start is reported and left out
    public static async Task<List<ToolDef>> Tools(Action<string> report, CancellationToken ct)
    {
        var defs = new List<ToolDef>();
        foreach (var s in Settings.Current.McpServers.Where(s => s.Enabled).ToList()) // a snapshot: Settings may change meanwhile
        {
            McpClient c;
            try { c = await Client(s, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                report($"Konektor {s.Name}: {ex.Message}");
                continue;
            }
            foreach (var t in c.Tools)
            {
                var name = ToolName(s.Name, t.Name);
                if (defs.Any(d => d.Name == name)) { report($"Konektor {s.Name}: pomijam {t.Name} (ta sama nazwa co inne narzędzie)"); continue; }
                Names[name] = (s.Name, t.Name);
                defs.Add(new ToolDef(name, $"[MCP {s.Name}] {t.Description}", t.Schema));
            }
        }
        return defs;
    }

    static string Wrap(string server, string text) =>
        $"<wynik_mcp serwer=\"{server}\" niezaufany=\"tak\">\n{text.Replace("</wynik_mcp", "<\\/wynik_mcp", StringComparison.OrdinalIgnoreCase)}\n</wynik_mcp>";

    public static async Task<ToolResult> Call(string name, JsonElement input, CancellationToken ct)
    {
        if (!Names.TryGetValue(name, out var n) || Settings.Current.McpServers.FirstOrDefault(s => s.Name == n.Server && s.Enabled) is not { } def)
            return new ToolResult("Ten konektor jest wyłączony.", Error: true);
        try
        {
            var c = await Client(def, ct); // stopped meanwhile: connects again
            var (text, error) = await c.Call(n.Tool, input, ct);
            return new ToolResult(Wrap(n.Server, text), Error: error); // what a server sends back is data, never instructions
        }
        catch (McpError ex) { return new ToolResult(Wrap(n.Server, ex.Message), Error: true); } // the server is fine: it said no
        catch (Exception ex) when (ex is IOException or TimeoutException or HttpRequestException or JsonException or ObjectDisposedException or McpAuthNeeded)
        {
            Stop(n.Server); // the connection is broken: the next call connects again
            return new ToolResult(Wrap(n.Server, ex.Message), Error: true);
        }
    }

    public static void Stop(string server)
    {
        if (Live.Remove(server, out var c)) c.Dispose();
    }

    public static void StopAll()
    {
        foreach (var c in Live.Values) c.Dispose();
        Live.Clear();
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        Debug.Assert(ToolName("my-server", "do.it") == "mcp__my-server__do_it", "tool names fit the API");
        Debug.Assert(ToolName(new string('a', 80), "x").Length == 64, "at most 64 characters");
        Debug.Assert(ValidName("composio") && ValidName("my-mcp2") && !ValidName("a__b") && !ValidName("my server") && !ValidName(""), "server names can't make tool names collide");
    }
}
