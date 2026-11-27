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
            var window = FindRealWindow();
            if (window == null) return "REAL is not running (open it, or turn Auto-inject off)";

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

    static AutomationElement? FindRealWindow()
    {
        foreach (var proc in Process.GetProcessesByName("Real"))
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero) continue;
                return AutomationElement.FromHandle(proc.MainWindowHandle);
            }
            catch (Exception) { /* process exited */ }
            finally { proc.Dispose(); }
        }
        return null;
    }

    static AutomationElement? FindInjectButton(AutomationElement window)
    {
        var cond = new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, InjectButtonName),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        return window.FindFirst(TreeScope.Descendants, cond);
    }
}
