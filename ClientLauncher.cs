using System.Diagnostics;
using Microsoft.Win32;

namespace RbxMulti;

public static class ClientLauncher
{
    // Pure: easy to compare against a real launch captured from your machine.
    public static string BuildPlaceLauncherUrl(long placeId, string trackerId, string? jobId, string? accessCode, string? linkCode)
    {
        const string b = "https://assetgame.roblox.com/game/PlaceLauncher.ashx";
        if (accessCode != null && linkCode != null)
            return $"{b}?request=RequestPrivateGame&placeId={placeId}&accessCode={accessCode}&linkCode={Uri.EscapeDataString(linkCode)}";
        if (jobId != null)
            return $"{b}?request=RequestGameJob&browserTrackerId={trackerId}&placeId={placeId}&gameId={jobId}&isPlayTogetherGame=false";
        return $"{b}?request=RequestGame&browserTrackerId={trackerId}&placeId={placeId}&isPlayTogetherGame=false";
    }

    public static string BuildProtocolUri(string ticket, string placeLauncherUrl, string trackerId, long launchTimeMs) =>
        $"roblox-player:1+launchmode:play+gameinfo:{ticket}+launchtime:{launchTimeMs}" +
        $"+placelauncherurl:{Uri.EscapeDataString(placeLauncherUrl)}+browsertrackerid:{trackerId}" +
        "+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp";

    public static void Start(string protocolUri, string? clientExe = null)
    {
        using var started = StartProcess(protocolUri, clientExe);
    }

    // Returns the started process so a caller can track it. With clientExe the player is started
    // directly; otherwise whatever the roblox-player protocol handler points at is used.
    public static Process StartProcess(string protocolUri, string? clientExe = null)
    {
        if (clientExe != null)
        {
            if (!File.Exists(clientExe)) throw new InvalidOperationException("client exe not found: " + clientExe);
            return Process.Start(new ProcessStartInfo(clientExe, protocolUri) { UseShellExecute = false })
                ?? throw new InvalidOperationException("failed to start " + clientExe);
        }

        using var key = Registry.ClassesRoot.OpenSubKey(@"roblox-player\shell\open\command")
            ?? throw new InvalidOperationException("roblox-player protocol handler not registered; install Roblox first");
        string cmd = (key.GetValue(null) as string)?.Trim()
            ?? throw new InvalidOperationException("roblox-player handler has no command");

        string exe, args;
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end < 0) throw new InvalidOperationException("malformed handler command");
            exe = cmd[1..end];
            args = cmd[(end + 1)..].Trim();
        }
        else
        {
            int sp = cmd.IndexOf(' ');
            exe = sp < 0 ? cmd : cmd[..sp];
            args = sp < 0 ? "" : cmd[sp..].Trim();
        }
        args = args.Contains("%1") ? args.Replace("%1", protocolUri) : protocolUri;
        return Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })
            ?? throw new InvalidOperationException("failed to start " + exe);
    }
}
