using System.Net;
using System.Text.Json;

namespace RbxMultiGui;

public static class ServerFinder
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Roblox/WinInet");
        return c;
    }

    // Picks a random non-full public server that none of our own running accounts is in.
    // Endpoint and field names (data[].id/playing/maxPlayers, nextPageCursor) are from memory of the
    // public games API and not yet checked against a live response on this machine.
    public static async Task<string> PickPublicJobAsync(long placeId, ISet<string> occupied, CancellationToken ct)
    {
        var candidates = new List<string>();
        string? cursor = null;
        for (int page = 0; page < 3; page++)
        {
            string url = $"https://games.roblox.com/v1/games/{placeId}/servers/Public?sortOrder=Asc&excludeFullGames=true&limit=100"
                         + (cursor != null ? "&cursor=" + Uri.EscapeDataString(cursor) : "");
            using var res = await Http.GetAsync(url, ct);
            if (res.StatusCode == (HttpStatusCode)429)
                throw new InvalidOperationException("server list rate-limited (HTTP 429); wait a minute and retry");
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException($"server list failed: HTTP {(int)res.StatusCode}");

            string body = await res.Content.ReadAsStringAsync(ct);
            try
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var s in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    string id = s.GetProperty("id").GetString() ?? "";
                    int playing = s.GetProperty("playing").GetInt32();
                    int max = s.GetProperty("maxPlayers").GetInt32();
                    if (id.Length == 0 || occupied.Contains(id) || playing >= max) continue;
                    candidates.Add(id);
                }
                cursor = doc.RootElement.TryGetProperty("nextPageCursor", out var nc) && nc.ValueKind == JsonValueKind.String
                    ? nc.GetString() : null;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                string snip = body.Length <= 300 ? body : body[..300] + "...";
                throw new InvalidOperationException($"server list response not in expected shape ({ex.Message}): {snip}");
            }
            if (cursor == null || candidates.Count >= 25) break;
        }
        if (candidates.Count == 0)
            throw new InvalidOperationException("no free public server found (all full or already used by your other accounts)");
        return candidates[Random.Shared.Next(candidates.Count)];
    }
}
