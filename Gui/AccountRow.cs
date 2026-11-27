using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using RbxMulti;

namespace RbxMultiGui;

public sealed class AccountRow : INotifyPropertyChanged
{
    static Brush Make(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public static readonly Brush Idle = Make("#8A91A3");
    public static readonly Brush Good = Make("#4ADE80");
    public static readonly Brush Warn = Make("#FBBF24");
    public static readonly Brush Bad = Make("#F87171");

    public AccountRow(Account account) { Account = account; }

    public Account Account { get; }
    public string Name => Account.Name;

    public Process? Process { get; private set; }
    public TimeSpan Uptime => IsRunning ? DateTime.Now - _startedAt : TimeSpan.Zero;
    public string? JobId { get; private set; }
    DateTime _startedAt;

    bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    bool _private = true;
    public bool IsPrivate
    {
        get => _private;
        set { if (_private == value) return; _private = value; Raise(); Raise(nameof(IsPublic)); }
    }
    public bool IsPublic
    {
        get => !_private;
        set { if (value) IsPrivate = false; }
    }

    string _status = "Stopped";
    public string Status { get => _status; private set => Set(ref _status, value); }

    Brush _statusBrush = Idle;
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }

    string _detail = "Ready";
    public string Detail { get => _detail; private set => Set(ref _detail, value); }

    public bool IsRunning
    {
        get
        {
            try { return Process != null && !Process.HasExited; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public void SetStatus(string status, Brush brush, string? detail = null)
    {
        Status = status;
        StatusBrush = brush;
        if (detail != null) Detail = detail;
    }

    // The user wants this account up; auto-relaunch only acts on accounts with this set.
    public bool WantRunning { get; set; }
    public bool Relaunching { get; set; }
    public bool Tiled { get; set; }
    public List<DateTime> Failures { get; } = new();

    // Records a failure and returns how many fall inside the window.
    public int RecordFailure(TimeSpan window)
    {
        var now = DateTime.Now;
        Failures.RemoveAll(t => now - t > window);
        Failures.Add(now);
        return Failures.Count;
    }

    // Disconnect watching: the client's log tells us when it dropped to an error prompt while still running.
    ClientLog? _log;
    DateTime _logSearchUntil;
    public DateTime? DisconnectedAt { get; private set; }
    public string? DisconnectReason { get; private set; }

    // Called once a second; returns a reason the first time a fatal disconnect shows up.
    public string? CheckForDisconnect()
    {
        if (Process == null || !IsRunning || DisconnectedAt != null) return null;
        if (_log == null)
        {
            if (DateTime.Now > _logSearchUntil)
            {
                try { _log = ClientLog.Find(Process.StartTime.ToUniversalTime()); }
                catch (InvalidOperationException) { return null; }
                _logSearchUntil = DateTime.Now.AddSeconds(3);   // the log file appears a second or two after launch
            }
            if (_log == null) return null;
        }
        string? reason = _log.PollForFatalDisconnect();
        if (reason == null) return null;
        DisconnectedAt = DateTime.Now;
        DisconnectReason = reason;
        return reason;
    }

    public void Attach(Process process, string? jobId)
    {
        Process = process;
        JobId = jobId;
        _startedAt = DateTime.Now;
        _log = null;
        _logSearchUntil = DateTime.MinValue;
        DisconnectedAt = null;
        DisconnectReason = null;
        Tiled = false;
        SetStatus("Running", Good);
        Refresh();
    }

    // User-requested stop: never treated as a crash.
    public void Stop()
    {
        WantRunning = false;
        Kill();
        Process?.Dispose();
        Process = null;
        SetStatus("Stopped", Idle, "stopped by you");
    }

    // Called once a second by the window; also notices a client that vanished.
    public void Refresh()
    {
        if (Process == null) return;
        if (IsRunning)
        {
            var up = DateTime.Now - _startedAt;
            string where = JobId != null ? "public " + (JobId.Length > 8 ? JobId[..8] : JobId) : "private server";
            string ram = "";
            try
            {
                Process.Refresh();
                ram = $"  ·  RAM {Process.WorkingSet64 / 1073741824.0:0.0} GB" + (MemoryMb > 0 ? $" (cap {MemoryMb} MB)" : "");
            }
            catch (InvalidOperationException) { /* exited between checks; next tick reports it */ }
            Detail = (DisconnectReason != null ? DisconnectReason + "  ·  " : "")
                     + $"PID {Process.Id}  ·  up {(int)up.TotalMinutes}:{up.Seconds:00}  ·  {where}{ram}";
            return;
        }
        var lived = DateTime.Now - _startedAt;
        Process.Dispose();
        Process = null;
        bool early = lived < TimeSpan.FromMinutes(2);
        SetStatus(early ? "Closed early" : "Exited", early ? Warn : Idle,
            $"client ended after {(int)lived.TotalMinutes}:{lived.Seconds:00}" + (DisconnectReason != null ? $" ({DisconnectReason})" : ""));
    }

    // Physical RAM cap in MB for this account's client; 0 = no cap.
    public int MemoryMb { get; set; }

    public void ApplyMemory()
    {
        if (Process != null && IsRunning) MemoryLimiter.SetLimit(Process, MemoryMb);
    }

    public void Kill()
    {
        try { Process?.Kill(true); }
        catch (Exception) { /* already gone */ }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    void Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(n);
    }
}
