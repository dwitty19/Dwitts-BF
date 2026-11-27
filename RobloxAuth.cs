using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RbxMulti;

public static class RobloxAuth
{
    static readonly HttpClient NoRedirect = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
    static readonly HttpClient Follow = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = true });
    static readonly Regex AccessCodeRx = new(@"joinPrivateGame\(\s*\d+\s*,\s*'([0-9a-fA-F\-]{36})'", RegexOptions.Compiled);

    static HttpRequestMessage Req(HttpMethod m, string url, string cookie)
    {
        var r = new HttpRequestMessage(m, url);
        r.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
        r.Headers.TryAddWithoutValidation("User-Agent", "Roblox/WinInet");
        return r;
    }

    public static async Task<(long Id, string Name)> WhoAmIAsync(string cookie, CancellationToken ct)
    {
        using var req = Req(HttpMethod.Get, "https://users.roblox.com/v1/users/authenticated", cookie);
        using var res = await NoRedirect.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"cookie rejected: HTTP {(int)res.StatusCode}");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        return (doc.RootElement.GetProperty("id").GetInt64(), doc.RootElement.GetProperty("name").GetString() ?? "?");
    }

    // Tickets are short-lived: call this immediately before starting the client.
    public static async Task<string> GetTicketAsync(string cookie, long placeId, CancellationToken ct)
    {
        string? csrf = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = Req(HttpMethod.Post, "https://auth.roblox.com/v1/authentication-ticket", cookie);
            req.Headers.TryAddWithoutValidation("Referer", $"https://www.roblox.com/games/{placeId}/");
            if (csrf != null) req.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrf);
            req.Content = new StringContent("", Encoding.UTF8, "application/json");
            using var res = await NoRedirect.SendAsync(req, ct);

            if (res.StatusCode == HttpStatusCode.Forbidden && res.Headers.TryGetValues("x-csrf-token", out var c))
            { csrf = c.First(); continue; }
            if (res.Headers.TryGetValues("rbx-authentication-ticket", out var t)) return t.First();
            throw new InvalidOperationException($"ticket request failed: HTTP {(int)res.StatusCode}");
        }
        throw new InvalidOperationException("ticket request failed: CSRF retry exhausted");
    }

    // Resolves a roblox.com/share?code=...&type=Server link to the classic privateServerLinkCode.
    // Endpoint and response shape come from memory of the web client, not from a capture: UNVERIFIED.
    public static async Task<(long PlaceId, string LinkCode)> ResolveShareLinkAsync(string cookie, string shareCode, CancellationToken ct)
    {
        string? csrf = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = Req(HttpMethod.Post, "https://apis.roblox.com/sharelinks/v1/resolve-link", cookie);
            if (csrf != null) req.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrf);
            var body = JsonSerializer.Serialize(new { linkId = shareCode, linkType = "Server" });
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var res = await NoRedirect.SendAsync(req, ct);

            if (res.StatusCode == HttpStatusCode.Forbidden && res.Headers.TryGetValues("x-csrf-token", out var c))
            { csrf = c.First(); continue; }

            string text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException($"share link resolve failed: HTTP {(int)res.StatusCode} {Trim(text)}");
            try
            {
                using var doc = JsonDocument.Parse(text);
                var d = doc.RootElement.GetProperty("privateServerInviteData");
                string lc = d.GetProperty("linkCode").GetString() ?? "";
                long pid = d.GetProperty("placeId").GetInt64();
                if (lc.Length == 0) throw new InvalidOperationException("empty linkCode");
                return (pid, lc);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new InvalidOperationException($"share link response not in expected shape ({ex.Message}): {Trim(text)}");
            }
        }
        throw new InvalidOperationException("share link resolve failed: CSRF retry exhausted");
    }

    static string Trim(string s) => s.Length <= 400 ? s : s[..400] + "...";

    public static async Task<string> GetAccessCodeAsync(string cookie, long placeId, string linkCode, CancellationToken ct)
    {
        using var req = Req(HttpMethod.Get,
            $"https://www.roblox.com/games/{placeId}?privateServerLinkCode={Uri.EscapeDataString(linkCode)}", cookie);
        using var res = await Follow.SendAsync(req, ct);
        string body = await res.Content.ReadAsStringAsync(ct);
        var m = AccessCodeRx.Match(body);
        if (!m.Success) throw new InvalidOperationException("private server access code not found in page (link invalid, not joinable by this account, or page format changed)");
        return m.Groups[1].Value;
    }
}
