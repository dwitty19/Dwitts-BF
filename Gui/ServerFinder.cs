using System.Net;
using System.Text.Json;
using RbxMulti;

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

    // Launching many accounts in a row used to fetch the server list once per account, which gets rate
    // limited quickly. One fetch now feeds several launches; picked servers are removed from the pool.
    static readonly object PoolLock = new();
    static readonly List<string> Pool = new();
    static long _poolPlace;
    static DateTime _poolAt = DateTime.MinValue;
    static readonly TimeSpan PoolMaxAge = TimeSpan.FromSeconds(45);
    static readonly SemaphoreSlim FetchGate = new(1, 1);

    // Picks a random non-full public server that none of our own running accounts is in.
    // Endpoint and field names (data[].id/playing/maxPlayers, nextPageCursor) are from memory of the
    // public games API; they were exercised against live responses while launching two accounts.
    public static async Task<string> PickPublicJobAsync(long placeId, ISet<string> occupied, CancellationToken ct)
    {
        string? job = TryTake(placeId, occupied);
        if (job != null) return job;

        await FetchGate.WaitAsync(ct);
        try
        {
            // Someone else may have refilled the pool while we waited for the gate.
            job = TryTake(placeId, occupied);
            if (job != null) return job;

            var fresh = await FetchAsync(placeId, ct);
            lock (PoolLock)
            {
                Pool.Clear();
                Pool.AddRange(fresh);
                _poolPlace = placeId;
                _poolAt = DateTime.UtcNow;
            }
            job = TryTake(placeId, occupied);
            if (job != null) return job;
        }
        finally { FetchGate.Release(); }

        throw new InvalidOperationException("no free public server found (all full or already used by your other accounts)");
    }

    static string? TryTake(long placeId, ISet<string> occupied)
    {
        lock (PoolLock)
        {
            if (_poolPlace != placeId || DateTime.UtcNow - _poolAt > PoolMaxAge) return null;
            Pool.RemoveAll(occupied.Contains);
            if (Pool.Count == 0) return null;
            int i = Random.Shared.Next(Pool.Count);
            string id = Pool[i];
            Pool.RemoveAt(i);
            return id;
        }
    }

    static async Task<List<string>> FetchAsync(long placeId, CancellationToken ct)
    {
        var found = new List<string>();
        string? cursor = null;
        for (int page = 0; page < 3; page++)
        {
            string url = $"https://games.roblox.com/v1/games/{placeId}/servers/Public?sortOrder=Asc&excludeFullGames=true&limit=100"
                         + (cursor != null ? "&cursor=" + Uri.EscapeDataString(cursor) : "");
            string body = await GetWithBackoffAsync(url, ct);
            try
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var s in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    string id = s.GetProperty("id").GetString() ?? "";
                    int playing = s.GetProperty("playing").GetInt32();
                    int max = s.GetProperty("maxPlayers").GetInt32();
                    if (id.Length > 0 && playing < max) found.Add(id);
                }
                cursor = doc.RootElement.TryGetProperty("nextPageCursor", out var nc) && nc.ValueKind == JsonValueKind.String
                    ? nc.GetString() : null;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                string snip = body.Length <= 300 ? body : body[..300] + "...";
                throw new InvalidOperationException($"server list response not in expected shape ({ex.Message}): {snip}");
            }
            if (cursor == null || found.Count >= 60) break;
        }
        return found;
    }

    // 429s are common on this endpoint: honour Retry-After (capped) a couple of times before giving up.
    static async Task<string> GetWithBackoffAsync(string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            HttpResponseMessage res;
            try { res = await Http.GetAsync(url, ct); }
            catch (HttpRequestException ex) { throw new RobloxException(FailureKind.Network, $"server list: could not reach Roblox ({ex.Message})"); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new RobloxException(FailureKind.Network, "server list: Roblox did not answer in time"); }

            using (res)
            {
                if (res.StatusCode == (HttpStatusCode)429 && attempt < 3)
                {
                    var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt);
                    await Task.Delay(wait > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : wait, ct);
                    continue;
                }
                if (!res.IsSuccessStatusCode) throw RobloxException.FromStatus((int)res.StatusCode, "server list");
                return await res.Content.ReadAsStringAsync(ct);
            }
        }
    }
}
