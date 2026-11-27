using System.Globalization;
using System.Text.RegularExpressions;

namespace RbxMultiGui;

// A Roblox client that loses its connection keeps running behind an error prompt, so the process
// looks healthy to everything outside it. The client's own log says what happened: this tails it.
public sealed class ClientLog
{
    // Fatal disconnect reasons: connection lost / failed to join / kicked / same account joined elsewhere / idle timeout.
    // Reason 285 also shows up during normal place changes, so it is deliberately not on this list.
    static readonly HashSet<int> FatalReasons = new() { 261, 266, 267, 268, 272, 273, 277, 279 };
    static readonly Regex ReasonRx = new(@"Sending disconnect with reason: (\d+)", RegexOptions.Compiled);
    static readonly Regex StampRx = new(@"_(\d{8}T\d{6})Z_Player_", RegexOptions.Compiled);

    public static string LogDir => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");

    public string FilePath { get; }
    long _offset;

    ClientLog(string path) { FilePath = path; }

    // Log files carry their creation time (UTC) in the name, not the process id, so match on the process start time.
    public static ClientLog? Find(DateTime processStartUtc)
    {
        try
        {
            if (!Directory.Exists(LogDir)) return null;
            string? best = null;
            double bestGap = double.MaxValue;
            foreach (var file in Directory.EnumerateFiles(LogDir, "*_Player_*.log"))
            {
                string name = System.IO.Path.GetFileName(file);
                if (name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase)) continue;
                var m = StampRx.Match(name);
                if (!m.Success) continue;
                if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created)) continue;
                double gap = Math.Abs((created - processStartUtc).TotalSeconds);
                bool plausible = (created - processStartUtc).TotalSeconds is >= -3 and <= 25;
                if (plausible && gap < bestGap) { best = file; bestGap = gap; }
            }
            return best == null ? null : new ClientLog(best);
        }
        catch (Exception) { return null; }
    }

    // Returns a description of the first fatal disconnect found since the last call, or null.
    public string? PollForFatalDisconnect()
    {
        try
        {
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _offset) _offset = 0;               // file was replaced
            if (fs.Length == _offset) return null;
            fs.Seek(_offset, SeekOrigin.Begin);
            using var reader = new StreamReader(fs);
            string text = reader.ReadToEnd();
            _offset = fs.Position;

            foreach (Match m in ReasonRx.Matches(text))
                if (int.TryParse(m.Groups[1].Value, out int code) && FatalReasons.Contains(code))
                    return code == 277 ? "connection lost (error 277)" : $"disconnected (error {code})";
        }
        catch (IOException) { /* being written to: try again next tick */ }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
