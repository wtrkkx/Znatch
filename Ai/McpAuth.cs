using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Znatch.Agents;

// Signing in to a remote MCP server (a connector), the way the MCP spec and Claude do it: OAuth 2.1 with
// discovery, dynamic client registration and PKCE. The login page opens in a Znatch tab; the answer comes back
// to a one-time listener on 127.0.0.1. Tokens are kept in Credential Manager, never in a file.
public static class McpAuth
{
    public sealed record Token(string Access, string? Refresh, DateTime Expires, string TokenEndpoint, string ClientId, string? ClientSecret, string Resource);

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    // what's stored for a server: a JSON token from signing in, or a key pasted by hand
    public static Token? Saved(string server)
    {
        var raw = Secrets.Get(McpClient.SecretKey(server));
        if (raw is not { Length: > 0 } || !raw.StartsWith('{')) return null;
        try { return JsonSerializer.Deserialize<Token>(raw); } catch (JsonException) { return null; }
    }

    public static bool HasCredential(string server) => Secrets.Get(McpClient.SecretKey(server)) is { Length: > 0 };

    // the Bearer for a request: a fresh access token (refreshed when it's about to run out), or the pasted key
    public static async Task<string?> Bearer(string server, CancellationToken ct)
    {
        var raw = Secrets.Get(McpClient.SecretKey(server));
        if (raw is not { Length: > 0 }) return null;
        if (!raw.StartsWith('{')) return raw; // an API key pasted by hand
        var t = Saved(server);
        if (t == null) return null;
        if (t.Expires > DateTime.UtcNow.AddMinutes(1) || t.Refresh == null) return t.Access;
        return (await Refresh(server, t, ct))?.Access ?? t.Access;
    }

    // after a 401: one refresh; false = the user has to connect again
    public static async Task<bool> TryRefresh(string server, CancellationToken ct) => Saved(server) is { Refresh: not null } t && await Refresh(server, t, ct) != null;

    static async Task<Token?> Refresh(string server, Token t, CancellationToken ct)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = t.Refresh!, ["client_id"] = t.ClientId, ["resource"] = t.Resource };
        if (t.ClientSecret != null) form["client_secret"] = t.ClientSecret;
        try
        {
            using var resp = await Http.PostAsync(t.TokenEndpoint, new FormUrlEncodedContent(form), ct);
            if (!resp.IsSuccessStatusCode) return null;
            var fresh = Parse(await resp.Content.ReadAsStringAsync(ct), t with { Refresh = t.Refresh });
            Secrets.Set(McpClient.SecretKey(server), JsonSerializer.Serialize(fresh));
            return fresh;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return null; }
    }

    static Token Parse(string json, Token basis)
    {
        var j = JsonDocument.Parse(json).RootElement;
        var access = j.GetProperty("access_token").GetString()!;
        var refresh = j.TryGetProperty("refresh_token", out var r) ? r.GetString() : basis.Refresh;
        var expires = j.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? DateTime.UtcNow.AddSeconds(s) : DateTime.UtcNow.AddHours(1);
        return basis with { Access = access, Refresh = refresh, Expires = expires };
    }

    // the whole sign-in; open: shows the login page (a Znatch tab; the smoke test follows it by itself)
    public static async Task SignIn(McpServer server, Func<string, Task> open, CancellationToken ct)
    {
        var mcp = new Uri(server.Url);
        // 1. where to sign in: the resource's metadata names its authorization server
        var prm = await Json(await ResourceMetadataUrl(mcp, ct), ct)
                  ?? await Json(new Uri(mcp, "/.well-known/oauth-protected-resource" + mcp.AbsolutePath.TrimEnd('/')), ct)
                  ?? await Json(new Uri(mcp, "/.well-known/oauth-protected-resource"), ct);
        var issuer = prm?["authorization_servers"]?[0]?.GetValue<string>() ?? mcp.GetLeftPart(UriPartial.Authority);
        var resource = prm?["resource"]?.GetValue<string>() ?? server.Url;
        var iss = new Uri(issuer);
        var asm = await Json(new Uri(iss, "/.well-known/oauth-authorization-server" + iss.AbsolutePath.TrimEnd('/')), ct)
                  ?? await Json(new Uri(iss, "/.well-known/oauth-authorization-server"), ct)
                  ?? await Json(new Uri(iss, "/.well-known/openid-configuration"), ct)
                  ?? throw new IOException("serwer nie podaje, gdzie się logować");
        string authorize = Need(asm, "authorization_endpoint"), tokenUrl = Need(asm, "token_endpoint");

        // 2. a one-time listener for the answer, on this computer only
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";

            // 3. Znatch introduces itself (dynamic client registration)
            string clientId; string? secret = null;
            if (asm["registration_endpoint"]?.GetValue<string>() is { } reg)
            {
                var body = new JsonObject
                {
                    ["client_name"] = "Znatch (ZntchAI)",
                    ["redirect_uris"] = new JsonArray(redirect),
                    ["grant_types"] = new JsonArray("authorization_code", "refresh_token"),
                    ["response_types"] = new JsonArray("code"),
                    ["token_endpoint_auth_method"] = "none",
                };
                using var resp = await Http.PostAsync(reg, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
                if (!resp.IsSuccessStatusCode) throw new IOException($"rejestracja klienta: HTTP {(int)resp.StatusCode}");
                var r = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))!;
                clientId = r["client_id"]!.GetValue<string>();
                secret = r["client_secret"]?.GetValue<string>();
            }
            else throw new IOException("serwer nie pozwala zarejestrować klienta; wklej klucz API ręcznie");

            // 4. PKCE and state, then the login page
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(24));
            var scopes = asm["scopes_supported"] is JsonArray sc && sc.Any(x => x?.GetValue<string>() == "offline_access") ? "offline_access" : null;
            var url = authorize + (authorize.Contains('?') ? "&" : "?") + string.Join("&", new Dictionary<string, string?>
            {
                ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirect, ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256", ["state"] = state, ["resource"] = resource, ["scope"] = scopes,
            }.Where(p => p.Value != null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));
            var waiting = WaitForCode(listener, state, ct);
            await open(url);
            var code = await waiting.WaitAsync(TimeSpan.FromMinutes(5), ct);

            // 5. the code for a token; the token into Credential Manager
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId,
                ["code_verifier"] = verifier, ["resource"] = resource,
            };
            if (secret != null) form["client_secret"] = secret;
            using var tok = await Http.PostAsync(tokenUrl, new FormUrlEncodedContent(form), ct);
            var text = await tok.Content.ReadAsStringAsync(ct);
            if (!tok.IsSuccessStatusCode) throw new IOException($"token: HTTP {(int)tok.StatusCode}");
            var token = Parse(text, new Token("", null, DateTime.UtcNow, tokenUrl, clientId, secret, resource));
            Secrets.Set(McpClient.SecretKey(server.Name), JsonSerializer.Serialize(token));
        }
        finally { listener.Stop(); }
    }

    // the 401's WWW-Authenticate names the resource metadata
    static async Task<Uri?> ResourceMetadataUrl(Uri mcp, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, mcp) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            using var resp = await Http.SendAsync(req, ct);
            var header = resp.Headers.WwwAuthenticate.ToString();
            return Regex.Match(header, "resource_metadata=\"([^\"]+)\"") is { Success: true } m && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var u) ? u : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    static async Task<JsonNode?> Json(Uri? url, CancellationToken ct)
    {
        if (url == null || url.Scheme is not ("https" or "http")) return null;
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            return resp.IsSuccessStatusCode ? JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    static string Need(JsonNode n, string key) => n[key]?.GetValue<string>() ?? throw new IOException($"brak {key}");

    // the browser comes back to 127.0.0.1/callback?code=…&state=…; anything else is turned away
    static async Task<string> WaitForCode(TcpListener listener, string state, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var first = await reader.ReadLineAsync(ct) ?? "";
            var m = Regex.Match(first, @"^GET /callback\?(\S+) HTTP");
            var q = m.Success ? m.Groups[1].Value.Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                                 .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' '))) : [];
            bool ok = q.TryGetValue("state", out var s) && s == state && q.TryGetValue("code", out _);
            var html = ok ? "<h2>Połączono z Znatch.</h2><p>Możesz zamknąć tę kartę.</p>"
                          : q.TryGetValue("error", out var err) ? $"<h2>Nie połączono</h2><p>{WebUtility.HtmlEncode(err)}</p>" : "<h2>Nieprawidłowa odpowiedź</h2>";
            var bytes = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>Znatch</title><body style='font-family:Segoe UI;background:#111;color:#eee;padding:40px'>{html}</body>");
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, ct);
            await stream.WriteAsync(bytes, ct);
            if (ok) return q["code"];
            if (q.TryGetValue("error", out var e2)) throw new IOException("logowanie: " + e2);
        }
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        // RFC 7636 appendix B
        var ch = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")));
        Debug.Assert(ch == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", "PKCE S256");
    }
}
