using System.Diagnostics;
using System.Text.Json;
using System.Windows.Automation;

namespace RbxMultiGui;

// Drives the REAL executor's own "Inject" button through UI Automation, so a relaunched client gets
// injected (and REAL's AutoExec folder runs in it) without anyone clicking. REAL has no command line or
// auto-attach for clients it did not launch itself, and its UI is the only entry point.
public static class RealInjector
{
    const string InjectButtonName = "Inject";
    static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(45);

    // REAL records the clients it injected here; also how we verify that a click did something.
    static string PidsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Real", "data", "sessions", "injection", "injected-pids.json");

    public static HashSet<int> InjectedPids()
    {
        var set = new HashSet<int>();
        try
        {
            if (!File.Exists(PidsFile)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllText(PidsFile));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return set;
            foreach (var item in doc.RootElement.EnumerateArray())
                if (item.TryGetProperty("pid", out var p) && p.TryGetInt32(out int pid)) set.Add(pid);
        }
        catch (Exception) { /* file mid-write or unreadable: treat as nothing injected yet */ }
        return set;
    }

    // Returns a one-line result for the log.
    public static Task<string> InjectAsync(IReadOnlyCollection<int> pids, CancellationToken ct) =>
        Task.Run(async () =>
        {
            var window = await FindOrOpenRealWindowAsync(ct);
            if (window == null) return "REAL has no open window and could not be reopened (start REAL, or turn Auto-inject off)";

            AutomationElement? button = null;
            // Chromium builds its accessibility tree lazily, so the first queries can come back empty.
            for (int attempt = 0; attempt < 10 && button == null; attempt++)
            {
                button = FindInjectButton(window);
                if (button == null) await Task.Delay(2000, ct);
            }
            if (button == null) return "REAL's Inject button was not found (keep the REAL window open, not minimized to tray)";

            if (!button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                return "REAL's Inject button cannot be clicked from outside";
            ((InvokePattern)pattern).Invoke();

            var deadline = DateTime.UtcNow + VerifyTimeout;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (pids.All(InjectedPids().Contains)) return $"REAL injected {pids.Count} client(s)";
                await Task.Delay(2000, ct);
            }
            var missing = pids.Where(p => !InjectedPids().Contains(p)).ToList();
            return $"clicked Inject, but REAL did not report {string.Join(", ", missing)} as injected within {VerifyTimeout.TotalSeconds:0}s";
        }, ct);

    // REAL's main window is the top-level window named "Real" owned by Real.exe. Its other windows
    // (a 16x16 single-instance helper, for one) are not it. When REAL was closed to the tray there is no
    // such window, and nothing in the UI can be clicked.
    static AutomationElement? FindRealWindow()
    {
        var pids = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("Real")) { pids.Add(p.Id); p.Dispose(); }
        if (pids.Count == 0) return null;

        foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            try { if (pids.Contains(w.Current.ProcessId) && w.Current.Name == "Real") return w; }
            catch (ElementNotAvailableException) { /* window closed while enumerating */ }
        }
        return null;
    }

    // Does what double-clicking REAL's shortcut does: REAL is single-instance, so this just brings its window back.
    static async Task<AutomationElement?> FindOrOpenRealWindowAsync(CancellationToken ct)
    {
        var window = FindRealWindow();
        if (window != null) return window;

        string updater = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Real", "Update.exe");
        if (!File.Exists(updater)) return null;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(updater, "--processStart Real.exe") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(updater)! });
        }
        catch (Exception) { return null; }

        for (int i = 0; i < 20 && window == null; i++)
        {
            await Task.Delay(1500, ct);
            window = FindRealWindow();
        }
        return window;
    }

    static AutomationElement? FindInjectButton(AutomationElement window)
    {
        var cond = new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, InjectButtonName),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        return window.FindFirst(TreeScope.Descendants, cond);
    }
}
