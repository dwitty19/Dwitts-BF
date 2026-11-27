using System.Text.Json;
using RbxMulti;

namespace RbxMultiGui;

public sealed class AppSettings
{
    // 120219252362013 is the root place of "Throw Food For Animals" (the universe id 10766972131 does NOT work for launching).
    public long PlaceId { get; set; } = 120219252362013;
    public string ClientPath { get; set; } = "";
    public string PrivateLink { get; set; } = "";
    public int StaggerSec { get; set; } = 20;
    // Recovery
    public bool AutoRelaunch { get; set; } = false;
    public int MaxFailures { get; set; } = 5;
    public int FailureWindowMin { get; set; } = 15;
    // Resource tuning
    public bool LowPriority { get; set; } = true;
    public int TrimEveryMin { get; set; } = 0;
    public bool AutoTile { get; set; } = false;
    public int TileW { get; set; } = 480;
    public int TileH { get; set; } = 270;
    public double MinFreeGb { get; set; } = 3;
    // Unattended operation
    public bool LaunchOnStart { get; set; } = false;
    public int RestartEveryHours { get; set; } = 0;
    // REAL executor integration
    public bool RealInject { get; set; } = false;
    public int RealInjectDelaySec { get; set; } = 25;
    // account name -> "Private" | "Public"
    public Dictionary<string, string> Modes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // account name -> RAM cap in MB (0 or missing = no cap)
    public Dictionary<string, int> MemoryMb { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    static string FilePath => Path.Combine(Path.GetDirectoryName(AccountStore.StorePath)!, "gui.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception) { /* corrupt settings file: fall back to defaults */ }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    // The path you launched successfully by hand if it still exists, otherwise the newest installed player.
    public static string DetectClient()
    {
        const string known = @"C:\Program Files\Roblox\Versions\version-2c6fd5e09aaf4cfa\RobloxPlayerBeta.exe";
        if (File.Exists(known)) return known;
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Roblox", "Versions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Roblox", "Versions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions"),
        };
        return roots.Where(Directory.Exists)
            .SelectMany(r => Directory.GetDirectories(r))
            .Select(d => Path.Combine(d, "RobloxPlayerBeta.exe"))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault() ?? "";
    }
}
