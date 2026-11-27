using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RbxMulti;

// What went wrong, so callers can tell "retry later" from "this account needs you".
public enum FailureKind
{
    Other,
    BadCookie,    // expired, logged out or invalid: permanent until the cookie is replaced
    Challenge,    // Roblox wants a verification (captcha, 2-step) or the account is locked: permanent until fixed by hand
    RateLimited,  // HTTP 429: transient
    Server,       // HTTP 5xx: transient
    Network,      // no connection, DNS, timeout: transient
}

public sealed class RobloxException : InvalidOperationException
{
    public FailureKind Kind { get; }
    public RobloxException(FailureKind kind, string message) : base(message) { Kind = kind; }

    public bool IsTransient => Kind is FailureKind.RateLimited or FailureKind.Server or FailureKind.Network;
    public bool IsPermanent => Kind is FailureKind.BadCookie or FailureKind.Challenge;

    // Pure mapping from an HTTP status to a failure, kept separate so it can be tested without a network.
    public static RobloxException FromStatus(int status, string what, bool csrfOffered = false)
    {
        return status switch
        {
            401 => new(FailureKind.BadCookie, $"{what}: cookie expired or invalid (HTTP 401). Remove the account and add it again with a fresh cookie."),
            403 when !csrfOffered => new(FailureKind.Challenge, $"{what}: Roblox refused (HTTP 403). The account may be locked, banned, or waiting on a captcha or 2-step check: log in to it at roblox.com once."),
            429 => new(FailureKind.RateLimited, $"{what}: rate limited by Roblox (HTTP 429)."),
            >= 500 => new(FailureKind.Server, $"{what}: Roblox server error (HTTP {status})."),
            _ => new(FailureKind.Other, $"{what}: HTTP {status}."),
        };
    }
}

public static class RobloxAuth
{
    static readonly HttpClient NoRedirect = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    static readonly HttpClient Follow = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(30) };

    // Turns connection failures and timeouts into a RobloxException the caller can classify.
    static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage req, string what, CancellationToken ct)
    {
        try { return await http.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new RobloxException(FailureKind.Network, $"{what}: could not reach Roblox ({ex.Message})"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new RobloxException(FailureKind.Network, $"{what}: Roblox did not answer in time"); }
    }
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
        using var res = await SendAsync(NoRedirect, req, "cookie check", ct);
        if (!res.IsSuccessStatusCode) throw RobloxException.FromStatus((int)res.StatusCode, "cookie check");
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
            using var res = await SendAsync(NoRedirect, req, "login ticket", ct);

            bool csrfOffered = res.Headers.TryGetValues("x-csrf-token", out var c);
            if (res.StatusCode == HttpStatusCode.Forbidden && csrfOffered && csrf == null)
            { csrf = c!.First(); continue; }
            if (res.Headers.TryGetValues("rbx-authentication-ticket", out var t)) return t.First();
            throw RobloxException.FromStatus((int)res.StatusCode, "login ticket");
        }
        throw new RobloxException(FailureKind.Other, "login ticket: CSRF retry exhausted");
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
            using var res = await SendAsync(NoRedirect, req, "share link", ct);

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
        using var res = await SendAsync(Follow, req, "private server page", ct);
        string body = await res.Content.ReadAsStringAsync(ct);
        var m = AccessCodeRx.Match(body);
        if (!m.Success) throw new InvalidOperationException("private server access code not found in page (link invalid, not joinable by this account, or page format changed)");
        return m.Groups[1].Value;
    }
}
