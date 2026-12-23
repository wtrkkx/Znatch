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
        if (t.Expires > DateTime.UtcNow.AddMinutes(1)) return t.Access;
        if (t.Refresh == null) { Secrets.Delete(McpClient.SecretKey(server)); return null; } // ran out, nothing to renew it with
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
            // refused (expired or revoked): the connector shows "Nie połączono" and asks to sign in again
            // (busy, "429", is not a refusal: the sign-in stays)
            if ((int)resp.StatusCode is 400 or 401) { Secrets.Delete(McpClient.SecretKey(server)); return null; }
            if (!resp.IsSuccessStatusCode) return null;
            var fresh = Parse(await resp.Content.ReadAsStringAsync(ct), t with { Refresh = t.Refresh });
            if (!Secrets.Set(McpClient.SecretKey(server), JsonSerializer.Serialize(fresh))) return null;
            return fresh;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return null; }
    }

    static Token Parse(string json, Token basis)
    {
        var j = JsonDocument.Parse(json).RootElement;
        var access = j.GetProperty("access_token").GetString()!;
        var refresh = j.TryGetProperty("refresh_token", out var r) ? r.GetString() : basis.Refresh;
        var expires = j.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? DateTime.UtcNow.AddSeconds(s) : DateTime.MaxValue; // no end given: used until the server says no (401)
        return basis with { Access = access, Refresh = refresh, Expires = expires };
    }

    // the whole sign-in; open: shows the login page (a Znatch tab; the smoke test follows it by itself)
    public static async Task SignIn(McpServer server, Func<string, Task> open, CancellationToken ct)
    {
        var mcp = new Uri(server.Url);
        // 1. where to sign in: the resource's metadata names its authorization server
        var (metaUrl, wantScope) = await Challenge(mcp, ct);
        var prm = await Json(metaUrl, ct)
                  ?? await Json(new Uri(mcp, "/.well-known/oauth-protected-resource" + mcp.AbsolutePath.TrimEnd('/')), ct)
                  ?? await Json(new Uri(mcp, "/.well-known/oauth-protected-resource"), ct);
        var resource = prm?["resource"]?.GetValue<string>() ?? server.Url;
        // the metadata must be about this very address, or a server could get a token meant for another service
        if (!Uri.TryCreate(resource, UriKind.Absolute, out var ru) || ru.GetLeftPart(UriPartial.Authority) != mcp.GetLeftPart(UriPartial.Authority)
            || !mcp.AbsolutePath.TrimEnd('/').StartsWith(ru.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal))
            throw new IOException("metadane serwera wskazują inny adres");
        var issuer = Secure(prm?["authorization_servers"]?[0]?.GetValue<string>() ?? mcp.GetLeftPart(UriPartial.Authority));
        var iss = new Uri(issuer);
        var path = iss.AbsolutePath.TrimEnd('/');
        var asm = (path.Length > 0
                      ? await Json(new Uri(iss, "/.well-known/oauth-authorization-server" + path), ct)
                        ?? await Json(new Uri(iss, "/.well-known/openid-configuration" + path), ct)
                        ?? await Json(new Uri(issuer.TrimEnd('/') + "/.well-known/openid-configuration"), ct)
                      : await Json(new Uri(iss, "/.well-known/oauth-authorization-server"), ct)
                        ?? await Json(new Uri(iss, "/.well-known/openid-configuration"), ct))
                  ?? throw new IOException("serwer nie podaje, gdzie się logować");
        if (asm["issuer"]?.GetValue<string>() is { } named && named.TrimEnd('/') != issuer.TrimEnd('/')) throw new IOException("metadane logowania są o innym serwerze");
        string authorize = Secure(Need(asm, "authorization_endpoint")), tokenUrl = Secure(Need(asm, "token_endpoint"));

        // 2. a one-time listener for the answer, on this computer only
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";

            // 3. Znatch introduces itself (dynamic client registration)
            string clientId; string? secret = null;
            if (asm["registration_endpoint"]?.GetValue<string>() is { } regRaw && Secure(regRaw) is var reg)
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
            // what the server asks for (its 401, else its metadata), plus offline_access for a refresh token when offered
            var scopeList = (wantScope ?? (prm?["scopes_supported"] is JsonArray ps ? string.Join(' ', ps.Select(x => x?.GetValue<string>())) : ""))
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (asm["scopes_supported"] is JsonArray sc && sc.Any(x => x?.GetValue<string>() == "offline_access") && !scopeList.Contains("offline_access")) scopeList.Add("offline_access");
            var scopes = scopeList.Count > 0 ? string.Join(' ', scopeList) : null;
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
            if (!Secrets.Set(McpClient.SecretKey(server.Name), JsonSerializer.Serialize(token))) throw new IOException("nie udało się zapisać tokenu w Menedżerze poświadczeń");
        }
        finally { listener.Stop(); }
    }

    // the 401's WWW-Authenticate names the resource metadata and, sometimes, the scopes it wants
    static async Task<(Uri? Meta, string? Scope)> Challenge(Uri mcp, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, mcp) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            using var resp = await Http.SendAsync(req, ct);
            var header = resp.Headers.WwwAuthenticate.ToString();
            var meta = Regex.Match(header, "resource_metadata=\"([^\"]+)\"") is { Success: true } m && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var u) ? u : null;
            var scope = Regex.Match(header, "scope=\"([^\"]+)\"") is { Success: true } s ? s.Groups[1].Value : null;
            return (meta, scope);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (null, null); }
    }

    // OAuth only over TLS (plain http only on this computer)
    static string Secure(string u) =>
        Uri.TryCreate(u, UriKind.Absolute, out var x) && (x.Scheme == "https" || (x.Scheme == "http" && x.IsLoopback)) ? u : throw new IOException("wymagany https: " + u);

    static async Task<JsonNode?> Json(Uri? url, CancellationToken ct)
    {
        if (url == null || !(url.Scheme == "https" || (url.Scheme == "http" && url.IsLoopback))) return null;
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
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quick.CancelAfter(TimeSpan.FromSeconds(5)); // a connection that says nothing doesn't hold the sign-in
            string first;
            try { first = await reader.ReadLineAsync(quick.Token) ?? ""; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
            var m = Regex.Match(first, @"^GET /callback\?(\S+) HTTP");
            var q = m.Success ? m.Groups[1].Value.Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                                 .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' '))) : [];
            bool ok = q.TryGetValue("state", out var s) && s == state && q.TryGetValue("code", out _);
            var html = ok ? "<h2>Połączono z Znatch.</h2><p>Możesz zamknąć tę kartę.</p>"
                          : q.TryGetValue("error", out var err) ? $"<h2>Nie połączono</h2><p>{WebUtility.HtmlEncode(err)}</p>" : "<h2>Nieprawidłowa odpowiedź</h2>";
            var bytes = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>Znatch</title><body style='font-family:Segoe UI;background:#111;color:#eee;padding:40px'>{html}</body>");
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, ct);
            await stream.WriteAsync(bytes, ct);
            if (ok) return q["code"];
            if (q.TryGetValue("state", out var s2) && s2 == state && q.TryGetValue("error", out var e2)) throw new IOException("logowanie: " + e2);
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
