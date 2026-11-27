using System.Text;

namespace RbxMulti;

public static class Cli
{
    const string MutexName = "ROBLOX_singletonMutex";

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0) return Usage();
        return args[0].ToLowerInvariant() switch
        {
            "add" => await AddAsync(args),
            "list" => List(),
            "remove" => Remove(args),
            "launch" => await LaunchAsync(args),
            _ => Usage()
        };
    }

    static int Usage()
    {
        Console.WriteLine("""
            rbxmulti add <name> [--visible | --file <path>]   store an account (cookie hidden by default, verified, DPAPI-encrypted)
            rbxmulti list
            rbxmulti remove <name>
            rbxmulti launch <placeId> [--job <jobId> | --link <privateServerLinkCode> | --share <share url or code>] [--only a,b] [--stagger <sec>] [--client <path\to\RobloxPlayerBeta.exe>]
            """);
        return 1;
    }

    static string? Opt(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString().Trim().Trim('"');
    }

    static async Task<int> AddAsync(string[] args)
    {
        if (args.Length < 2) return Usage();
        string name = args[1];
        string? file = Opt(args, "--file");
        string cookie;
        if (file != null)
        {
            try { cookie = File.ReadAllText(file).Trim().Trim('"'); }
            catch (Exception ex) { Console.WriteLine("cannot read file: " + ex.Message); return 1; }
        }
        else if (args.Contains("--visible"))
        {
            Console.Write(".ROBLOSECURITY value (visible): ");
            cookie = (Console.ReadLine() ?? "").Trim().Trim('"');
        }
        else cookie = ReadSecret(".ROBLOSECURITY value: ");
        try
        {
            var (id, robloxName) = await RobloxAuth.WhoAmIAsync(cookie, CancellationToken.None);
            var all = AccountStore.Load();
            all.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            all.Add(new Account(name, AccountStore.Protect(cookie)));
            AccountStore.Save(all);
            Console.WriteLine($"stored '{name}' -> Roblox user {robloxName} (id {id})");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine("not stored: " + ex.Message); return 1; }
    }

    static int List()
    {
        var all = AccountStore.Load();
        Console.WriteLine($"store: {AccountStore.StorePath} ({(File.Exists(AccountStore.StorePath) ? "exists" : "missing")}), {all.Count} account(s)");
        foreach (var a in all) Console.WriteLine(a.Name);
        return 0;
    }

    static int Remove(string[] args)
    {
        if (args.Length < 2) return Usage();
        var all = AccountStore.Load();
        int n = all.RemoveAll(a => a.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase));
        AccountStore.Save(all);
        Console.WriteLine(n > 0 ? "removed" : "no such account");
        return 0;
    }

    static async Task<int> LaunchAsync(string[] args)
    {
        if (args.Length < 2 || !long.TryParse(args[1], out long placeId)) return Usage();
        string? job = Opt(args, "--job"), link = Opt(args, "--link"), only = Opt(args, "--only");
        int stagger = int.TryParse(Opt(args, "--stagger"), out int s) ? Math.Clamp(s, 0, 600) : 20;

        var accounts = AccountStore.Load();
        if (only != null)
        {
            var set = only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .ToHashSet(StringComparer.OrdinalIgnoreCase);
            accounts = accounts.Where(a => set.Contains(a.Name)).ToList();
        }
        if (accounts.Count == 0) { Console.WriteLine("no accounts selected"); return 1; }

        string? share = Opt(args, "--share");
        if (share != null)
        {
            int q = share.IndexOf("code=", StringComparison.OrdinalIgnoreCase);
            if (q >= 0) share = share[(q + 5)..].Split('&')[0];
            try
            {
                string c0 = AccountStore.Unprotect(accounts[0].ProtectedCookie);
                var (pid, lc) = await RobloxAuth.ResolveShareLinkAsync(c0, share, CancellationToken.None);
                if (pid != placeId) { Console.WriteLine($"share link is for place {pid}, not {placeId}"); return 1; }
                link = lc;
                Console.WriteLine("share link resolved to a private server link code");
            }
            catch (Exception ex) { Console.WriteLine("share link: " + ex.Message); return 1; }
        }

        using var mutex = new Mutex(true, MutexName, out bool owned);
        if (!owned)
        {
            Console.WriteLine("single-instance mutex is held by another process (Roblox already open?). Close all Roblox and retry.");
            return 1;
        }

        for (int i = 0; i < accounts.Count; i++)
        {
            var acct = accounts[i];
            try
            {
                string cookie = AccountStore.Unprotect(acct.ProtectedCookie);
                string tracker = Random.Shared.NextInt64(100_000_000_000, 130_000_000_000).ToString();
                string? access = link != null
                    ? await RobloxAuth.GetAccessCodeAsync(cookie, placeId, link, CancellationToken.None) : null;
                string ticket = await RobloxAuth.GetTicketAsync(cookie, placeId, CancellationToken.None);
                string url = ClientLauncher.BuildPlaceLauncherUrl(placeId, tracker, job, access, link);
                string uri = ClientLauncher.BuildProtocolUri(ticket, url, tracker, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                ClientLauncher.Start(uri, Opt(args, "--client"));
                Console.WriteLine($"[{acct.Name}] launched");
            }
            catch (Exception ex) { Console.WriteLine($"[{acct.Name}] FAILED: {ex.Message}"); }

            if (i < accounts.Count - 1) await Task.Delay(stagger * 1000);
        }

        Console.WriteLine("holding multi-instance mutex; press Enter to release (running clients are unaffected)");
        Console.ReadLine();
        return 0;
    }
}
