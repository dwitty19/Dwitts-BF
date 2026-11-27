using System.Text.Json;
using System.Text.Json.Nodes;

namespace RbxMultiGui;

// Writes the client's ClientSettings\ClientAppSettings.json next to the chosen RobloxPlayerBeta.exe.
// The flag name DFIntTaskSchedulerTargetFps is from memory of Roblox's fast-flag list and it is
// not confirmed that this client build honours it; only a restarted client can show whether the FPS dropped.
public static class FpsCap
{
    const string Flag = "DFIntTaskSchedulerTargetFps";

    public static string Apply(string clientExe, int fps)
    {
        string dir = Path.Combine(Path.GetDirectoryName(clientExe)!, "ClientSettings");
        string file = Path.Combine(dir, "ClientAppSettings.json");
        Directory.CreateDirectory(dir);

        JsonObject obj = new();
        if (File.Exists(file))
            obj = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject();

        if (fps > 0) obj[Flag] = fps;
        else obj.Remove(Flag);

        File.WriteAllText(file, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return file;
    }
}
