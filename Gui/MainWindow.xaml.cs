using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using RbxMulti;

namespace RbxMultiGui;

public partial class MainWindow : Window
{
    const string MutexName = "ROBLOX_singletonMutex";
    const int MinLaunchGapSec = 5;
    const double FallbackClientGb = 2.2;   // used for the capacity estimate before any client is running
    const double ReserveGb = 3;            // RAM kept free for Windows and everything else

    readonly ObservableCollection<AccountRow> _rows = new();
    readonly Dictionary<string, string> _linkCache = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly CancellationTokenSource _appCts = new();
    readonly string _logFile = Path.Combine(Path.GetDirectoryName(AccountStore.StorePath)!, "rbxmulti.log");
    AppSettings _s = new();
    Mutex? _mutex;
    bool _ownsMutex;
    bool _busy;
    DateTime _lastLaunchEnd = DateTime.MinValue;
    DateTime _lastTrim = DateTime.Now;
    bool _tileClampLogged;
    CancellationTokenSource _cts = new();

    public MainWindow()
    {
        InitializeComponent();
        AccountsList.ItemsSource = _rows;
        Loaded += OnLoaded;
        Closing += OnClosing;
        _timer.Tick += (_, _) => Tick();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        _s = AppSettings.Load();
        if (string.IsNullOrWhiteSpace(_s.ClientPath) || !File.Exists(_s.ClientPath))
            _s.ClientPath = AppSettings.DetectClient();

        PlaceBox.Text = _s.PlaceId.ToString();
        StaggerBox.Text = _s.StaggerSec.ToString();
        ClientBox.Text = _s.ClientPath;
        LinkBox.Text = _s.PrivateLink;
        AutoRelaunchChk.IsChecked = _s.AutoRelaunch;
        MaxFailBox.Text = _s.MaxFailures.ToString();
        FailWinBox.Text = _s.FailureWindowMin.ToString();
        MinFreeBox.Text = _s.MinFreeGb.ToString("0.#");
        LowPrioChk.IsChecked = _s.LowPriority;
        TrimBox.Text = _s.TrimEveryMin.ToString();
        AutoTileChk.IsChecked = _s.AutoTile;
        TileWBox.Text = _s.TileW.ToString();
        TileHBox.Text = _s.TileH.ToString();
        RealInjectChk.IsChecked = _s.RealInject;
        LaunchOnStartChk.IsChecked = _s.LaunchOnStart;
        RestartHoursBox.Text = _s.RestartEveryHours.ToString();
        RealDelayBox.Text = _s.RealInjectDelaySec.ToString();

        LoadAccounts();
        TakeMutex();
        _timer.Start();
        Log($"account store: {AccountStore.StorePath}");
        if (ClientBox.Text.Length == 0) Log("no Roblox client found automatically; use Browse to pick RobloxPlayerBeta.exe");
        if (_s.LaunchOnStart && _ownsMutex && _rows.Count > 0)
        {
            Log("launch-on-start is on: starting all accounts");
            _ = LaunchAsync(_rows.ToList());
        }
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _timer.Stop();
        _cts.Cancel();
        _appCts.Cancel();
        ReadSettings(out _);
        try { _s.Save(); } catch (Exception) { /* non-fatal */ }
        // Running clients are unaffected by releasing the lock.
        try { if (_ownsMutex) _mutex?.ReleaseMutex(); } catch (Exception) { }
        _mutex?.Dispose();
    }

    // ---- multi-instance lock -------------------------------------------------

    void TakeMutex()
    {
        _mutex?.Dispose();
        _mutex = new Mutex(true, MutexName, out _ownsMutex);
        if (!_ownsMutex) { _mutex.Dispose(); _mutex = null; }
        Banner.Visibility = _ownsMutex ? Visibility.Collapsed : Visibility.Visible;
        MutexText.Text = _ownsMutex ? "multi-instance lock held" : "multi-instance lock NOT held";
        LaunchSelBtn.IsEnabled = LaunchAllBtn.IsEnabled = _ownsMutex;
    }

    void Retry_Click(object sender, RoutedEventArgs e)
    {
        TakeMutex();
        Log(_ownsMutex ? "multi-instance lock taken" : "lock still held by another process: close all Roblox first");
    }

    // ---- accounts ------------------------------------------------------------

    void LoadAccounts()
    {
        var stored = AccountStore.Load();
        foreach (var gone in _rows.Where(r => !stored.Any(a => a.Name == r.Name)).ToList()) _rows.Remove(gone);
        foreach (var a in stored)
        {
            if (_rows.Any(r => r.Name == a.Name)) continue;
            var row = new AccountRow(a);
            if (_s.Modes.TryGetValue(a.Name, out var m)) row.IsPrivate = !m.Equals("Public", StringComparison.OrdinalIgnoreCase);
            if (_s.MemoryMb.TryGetValue(a.Name, out int mb)) row.MemoryMb = mb;
            _rows.Add(row);
        }
        UpdateCount();
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var w = new AddAccountWindow { Owner = this };
        if (w.ShowDialog() == true) { LoadAccounts(); Log("account list updated"); }
    }

    bool _checking;

    // Tests every cookie against Roblox without launching, so dead or locked accounts show up before a run.
    async void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        if (_checking) return;
        _checking = true;
        int ok = 0, bad = 0, other = 0;
        try
        {
            var targets = _rows.Where(r => !r.IsRunning && !r.Relaunching).ToList();
            Log($"checking {targets.Count} account(s)…");
            foreach (var row in targets)
            {
                try
                {
                    string cookie = AccountStore.Unprotect(row.Account.ProtectedCookie);
                    var (id, robloxName) = await RetryTransientAsync(row, () => RobloxAuth.WhoAmIAsync(cookie, _appCts.Token), _appCts.Token);
                    row.SetStatus("Cookie OK", AccountRow.Good, $"Roblox user {robloxName} (id {id})");
                    ok++;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    HandleLaunchFailure(row, ex, "check");
                    if (ex is RobloxException { IsPermanent: true }) bad++; else other++;
                }
                await Task.Delay(400, _appCts.Token); // stay well under Roblox's rate limits
            }
            Log($"check done: {ok} good, {bad} need attention, {other} could not be checked");
        }
        catch (OperationCanceledException) { }
        finally { _checking = false; }
    }

    void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        ReadSettings(out _);
        var (total, avail) = SystemInfo.Memory();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"RbxMulti diagnostics {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"OS {Environment.OSVersion.VersionString}, {Environment.ProcessorCount} logical cores, RAM {avail:0.0} of {total:0.0} GB free");
        sb.AppendLine($"multi-instance lock held: {_ownsMutex}");
        sb.AppendLine($"client: {_s.ClientPath} (exists: {File.Exists(_s.ClientPath)})");
        sb.AppendLine($"place {_s.PlaceId}, stagger {_s.StaggerSec}s, min free RAM {_s.MinFreeGb:0.#} GB");
        sb.AppendLine($"auto-relaunch {_s.AutoRelaunch} ({_s.MaxFailures} in {_s.FailureWindowMin} min), low priority {_s.LowPriority}, tile {_s.AutoTile}, trim {_s.TrimEveryMin} min");
        sb.AppendLine($"REAL auto-inject {_s.RealInject} (delay {_s.RealInjectDelaySec}s), REAL running: {System.Diagnostics.Process.GetProcessesByName("Real").Length > 0}, injected pids: {string.Join(",", RealInjector.InjectedPids())}");
        sb.AppendLine($"Roblox clients running: {System.Diagnostics.Process.GetProcessesByName("RobloxPlayerBeta").Length}");
        sb.AppendLine();
        sb.AppendLine("accounts:");
        foreach (var r in _rows)
            sb.AppendLine($"  {r.Name,-20} {(r.IsPrivate ? "private" : "public"),-8} cap {r.MemoryMb,5} MB  {r.Status}: {r.Detail}");
        sb.AppendLine();
        sb.AppendLine("recent log:");
        sb.AppendLine(string.Join(Environment.NewLine, LogBox.Text.Split('\n').TakeLast(60).Select(l => l.TrimEnd('\r'))));

        string text = sb.ToString();
        try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(AccountStore.StorePath)!, "diagnostics.txt"), text); } catch (Exception) { }
        try { Clipboard.SetText(text); Log("diagnostics copied to the clipboard and saved as diagnostics.txt (no cookies included)"); }
        catch (Exception ex) { Log("diagnostics saved as diagnostics.txt (clipboard unavailable: " + ex.Message + ")"); }
    }

    // One account per line: "name cookie" (space, tab, comma or colon between), or the bare cookie.
    async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Text files|*.txt;*.csv|All files|*.*", Title = "Pick a file with one account per line" };
        if (dlg.ShowDialog(this) != true) return;

        string[] lines;
        try { lines = File.ReadAllLines(dlg.FileName); }
        catch (Exception ex) { Log("could not read the file: " + ex.Message); return; }

        var all = AccountStore.Load();
        int added = 0, failed = 0;
        foreach (var raw in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            string? name = null;
            string cookie = raw;
            int at = raw.IndexOf("_|WARNING", StringComparison.Ordinal);
            if (at > 0)
            {
                name = raw[..at].Trim().TrimEnd(',', ':', ';', '\t', ' ');
                cookie = raw[at..];
            }
            cookie = cookie.Trim().Trim('"');
            try
            {
                var (_, robloxName) = await RobloxAuth.WhoAmIAsync(cookie, _appCts.Token);
                if (string.IsNullOrWhiteSpace(name)) name = robloxName;
                all.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                all.Add(new Account(name, AccountStore.Protect(cookie)));
                added++;
                Log($"imported '{name}' (Roblox user {robloxName})");
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                failed++;
                Log($"skipped a line{(name != null ? $" ('{name}')" : "")}: {ex.Message}");
            }
        }
        if (added > 0) { AccountStore.Save(all); LoadAccounts(); }
        Log($"import done: {added} added, {failed} failed. Delete the file now: it holds your cookies in plain text.");
    }

    void RemoveRow_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        if (MessageBox.Show(this, $"Remove '{row.Name}' and delete its stored cookie?", "Remove account",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        row.Stop();
        var all = AccountStore.Load();
        all.RemoveAll(a => a.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase));
        AccountStore.Save(all);
        _rows.Remove(row);
        Log($"[{row.Name}] removed");
        UpdateCount();
    }

    void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        bool on = SelectAll.IsChecked == true;
        foreach (var r in _rows) r.IsSelected = on;
    }

    static AccountRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as AccountRow;

    // ---- settings ------------------------------------------------------------

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Roblox player|RobloxPlayerBeta.exe|Executables|*.exe", Title = "Pick RobloxPlayerBeta.exe" };
        if (dlg.ShowDialog(this) == true) ClientBox.Text = dlg.FileName;
    }

    bool ReadSettings(out string error)
    {
        error = "";
        if (long.TryParse(PlaceBox.Text.Trim(), out long pid) && pid > 0) _s.PlaceId = pid;
        else error = "Place ID must be a positive number";
        if (int.TryParse(StaggerBox.Text.Trim(), out int st)) _s.StaggerSec = Math.Clamp(st, 0, 600);
        _s.ClientPath = ClientBox.Text.Trim().Trim('"');
        _s.PrivateLink = LinkBox.Text.Trim();

        _s.AutoRelaunch = AutoRelaunchChk.IsChecked == true;
        if (int.TryParse(MaxFailBox.Text.Trim(), out int mf)) _s.MaxFailures = Math.Clamp(mf, 1, 100);
        if (int.TryParse(FailWinBox.Text.Trim(), out int fw)) _s.FailureWindowMin = Math.Clamp(fw, 1, 1440);
        if (double.TryParse(MinFreeBox.Text.Trim(), out double mfree)) _s.MinFreeGb = Math.Clamp(mfree, 0, 64);
        _s.LowPriority = LowPrioChk.IsChecked == true;
        if (int.TryParse(TrimBox.Text.Trim(), out int tr)) _s.TrimEveryMin = Math.Clamp(tr, 0, 1440);
        _s.AutoTile = AutoTileChk.IsChecked == true;
        if (int.TryParse(TileWBox.Text.Trim(), out int tw)) _s.TileW = Math.Clamp(tw, 100, 3840);
        if (int.TryParse(TileHBox.Text.Trim(), out int th)) _s.TileH = Math.Clamp(th, 100, 2160);
        _s.RealInject = RealInjectChk.IsChecked == true;
        _s.LaunchOnStart = LaunchOnStartChk.IsChecked == true;
        if (int.TryParse(RestartHoursBox.Text.Trim(), out int rh)) _s.RestartEveryHours = Math.Clamp(rh, 0, 168);
        if (int.TryParse(RealDelayBox.Text.Trim(), out int rd)) _s.RealInjectDelaySec = Math.Clamp(rd, 5, 300);

        foreach (var r in _rows)
        {
            _s.Modes[r.Name] = r.IsPrivate ? "Private" : "Public";
            _s.MemoryMb[r.Name] = r.MemoryMb;
        }
        return error.Length == 0;
    }

    // ---- launching -----------------------------------------------------------

    void LaunchSelected_Click(object sender, RoutedEventArgs e) => _ = LaunchAsync(_rows.Where(r => r.IsSelected).ToList());
    void LaunchAll_Click(object sender, RoutedEventArgs e) => _ = LaunchAsync(_rows.ToList());
    void LaunchRow_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _ = LaunchAsync(new List<AccountRow> { row });
    }

    async Task LaunchAsync(List<AccountRow> rows)
    {
        if (rows.Count == 0) { Log("nothing selected"); return; }
        if (!_ownsMutex) { Log("multi-instance lock not held: close all Roblox and press Retry"); return; }
        if (_busy) { Log("a launch run is already in progress (Stop all cancels it)"); return; }
        if (!ReadSettings(out string err)) { Log(err); return; }
        if (!File.Exists(_s.ClientPath)) { Log("Roblox client path is not a file: " + _s.ClientPath); return; }
        try { _s.Save(); } catch (Exception) { }

        _busy = true;
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.IsRunning) { Log($"[{row.Name}] already running, skipped"); continue; }
                row.WantRunning = true;
                row.Failures.Clear();
                try
                {
                    await LaunchGatedAsync(row, ct);
                }
                catch (OperationCanceledException) { row.SetStatus("Cancelled", AccountRow.Idle, "launch cancelled"); break; }
                catch (Exception ex) { HandleLaunchFailure(row, ex, "launch failed"); }

                if (i < rows.Count - 1 && _s.StaggerSec > 0)
                {
                    Log($"waiting {_s.StaggerSec}s before the next account…");
                    try { await Task.Delay(_s.StaggerSec * 1000, ct); }
                    catch (OperationCanceledException) { Log("launch run cancelled"); break; }
                }
            }
        }
        finally { _busy = false; UpdateCount(); }
    }

    // One launch at a time, at least MinLaunchGapSec apart, whether it came from a button or an auto-relaunch.
    async Task LaunchGatedAsync(AccountRow row, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var wait = _lastLaunchEnd.AddSeconds(MinLaunchGapSec) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            await LaunchOneAsync(row, ct);
        }
        finally
        {
            _lastLaunchEnd = DateTime.UtcNow;
            _gate.Release();
        }
    }

    async Task LaunchOneAsync(AccountRow row, CancellationToken ct)
    {
        var (_, avail) = SystemInfo.Memory();
        if (avail > 0 && avail < _s.MinFreeGb)
            throw new InvalidOperationException($"only {avail:0.0} GB RAM free (minimum {_s.MinFreeGb:0.#} GB)");

        row.SetStatus("Launching", AccountRow.Warn, "contacting Roblox…");
        string cookie = AccountStore.Unprotect(row.Account.ProtectedCookie);
        string tracker = Random.Shared.NextInt64(100_000_000_000, 130_000_000_000).ToString();
        long placeId = _s.PlaceId;

        // Network hiccups and rate limits are retried here; a dead cookie or a locked account is not.
        var (job, access, link, ticket) = await RetryTransientAsync(row, async () =>
        {
            string? j = null, acc = null, lnk = null;
            if (row.IsPrivate)
            {
                lnk = await ResolveLinkCodeAsync(cookie, placeId, _s.PrivateLink, ct);
                acc = await RobloxAuth.GetAccessCodeAsync(cookie, placeId, lnk, ct);
            }
            else
            {
                // Servers our other running accounts are already in are never picked.
                var occupied = _rows.Where(r => r.IsRunning && r.JobId != null).Select(r => r.JobId!).ToHashSet();
                j = await ServerFinder.PickPublicJobAsync(placeId, occupied, ct);
            }
            string t = await RobloxAuth.GetTicketAsync(cookie, placeId, ct);
            return (j, acc, lnk, t);
        }, ct);

        string url = ClientLauncher.BuildPlaceLauncherUrl(placeId, tracker, job, access, link);
        string uri = ClientLauncher.BuildProtocolUri(ticket, url, tracker, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var proc = ClientLauncher.StartProcess(uri, _s.ClientPath);
        row.Attach(proc, job);
        UpdateCount();
        string where = job == null ? "private server" : "public " + job[..Math.Min(8, job.Length)];
        Log($"[{row.Name}] launched ({where})");
        _ = ApplyTuningAsync(row);
        if (_s.RealInject) _ = InjectIntoRealAsync(row);
    }

    async Task<T> RetryTransientAsync<T>(AccountRow row, Func<Task<T>> op, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return await op(); }
            catch (RobloxException ex) when (ex.IsTransient && attempt < 3)
            {
                int wait = ex.Kind == FailureKind.RateLimited ? 20 * attempt : 5 * attempt;
                row.SetStatus("Retrying", AccountRow.Warn, $"{ex.Message} Trying again in {wait}s.");
                Log($"[{row.Name}] {ex.Message} retry {attempt}/2 in {wait}s");
                await Task.Delay(wait * 1000, ct);
            }
        }
    }

    // Permanent problems (dead cookie, locked account) stop auto-relaunch for that account: retrying
    // would only hammer Roblox and could make a challenged account worse.
    void HandleLaunchFailure(AccountRow row, Exception ex, string phase)
    {
        if (ex is RobloxException { IsPermanent: true } rex)
        {
            row.WantRunning = false;
            row.SetStatus(rex.Kind == FailureKind.BadCookie ? "Cookie expired" : "Needs attention", AccountRow.Bad, rex.Message);
            Log($"[{row.Name}] {phase}: {rex.Message} (auto-relaunch stopped for this account)");
            return;
        }
        row.SetStatus("Failed", AccountRow.Bad, ex.Message);
        Log($"[{row.Name}] {phase}: {ex.Message}");
    }

    // One click of REAL's Inject covers every client that is up, so launches close together share it.
    readonly SemaphoreSlim _injectGate = new(1, 1);

    async Task InjectIntoRealAsync(AccountRow row)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(_s.RealInjectDelaySec), _appCts.Token);
            await _injectGate.WaitAsync(_appCts.Token);
            try
            {
                var done = RealInjector.InjectedPids();
                var pending = _rows.Where(r => r.IsRunning && r.Process != null && !done.Contains(r.Process.Id))
                                   .Select(r => r.Process!.Id).ToList();
                if (pending.Count == 0) return;
                // REAL's UI is sometimes busy or mid-redraw; a failed click is worth a couple more tries.
                string result = "";
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    result = await RealInjector.InjectAsync(pending, _appCts.Token);
                    if (result.StartsWith("REAL injected", StringComparison.Ordinal)) break;
                    if (attempt < 3) { Log($"[{row.Name}] {result}; retrying ({attempt}/3)"); await Task.Delay(TimeSpan.FromSeconds(15), _appCts.Token); }
                    var still = RealInjector.InjectedPids();
                    pending = pending.Where(p => !still.Contains(p)).ToList();
                    if (pending.Count == 0) { result = "REAL injected the client(s) on its own"; break; }
                }
                Log($"[{row.Name}] {result}");
            }
            finally { _injectGate.Release(); }
        }
        catch (OperationCanceledException) { /* window closing */ }
        catch (Exception ex) { Log($"[{row.Name}] REAL inject failed: {ex.Message}"); }
    }

    async Task<string> ResolveLinkCodeAsync(string cookie, long placeId, string text, CancellationToken ct)
    {
        text = text.Trim();
        if (text.Length == 0) throw new InvalidOperationException("no private server link set (fill the field above or switch this account to Public)");
        if (_linkCache.TryGetValue(text, out var cached)) return cached;

        string result;
        int q = text.IndexOf("code=", StringComparison.OrdinalIgnoreCase);
        int p = text.IndexOf("privateServerLinkCode=", StringComparison.OrdinalIgnoreCase);
        if (p >= 0)
        {
            result = text[(p + "privateServerLinkCode=".Length)..].Split('&')[0];
        }
        else if (q >= 0 || (text.Length == 32 && text.All(Uri.IsHexDigit)))
        {
            string code = q >= 0 ? text[(q + 5)..].Split('&')[0] : text;
            var (pid, linkCode) = await RobloxAuth.ResolveShareLinkAsync(cookie, code, ct);
            if (pid != placeId) throw new InvalidOperationException($"that private server belongs to place {pid}, not {placeId}");
            result = linkCode;
        }
        else result = text;

        _linkCache[text] = result;
        return result;
    }

    // ---- auto-relaunch -------------------------------------------------------

    async Task RelaunchAsync(AccountRow row)
    {
        row.Relaunching = true;
        var ct = _appCts.Token;
        try
        {
            int max = _s.MaxFailures;
            int n = row.RecordFailure(TimeSpan.FromMinutes(_s.FailureWindowMin));
            if (n > max)
            {
                row.WantRunning = false;
                row.SetStatus("Gave up", AccountRow.Bad, $"{n} failures in {_s.FailureWindowMin} min; press Launch to try again");
                Log($"[{row.Name}] gave up after {n} failures in {_s.FailureWindowMin} min");
                return;
            }

            // 10s, 20s, 40s, 80s, then 120s: gentle on Roblox's rate limits.
            int delay = Math.Min(120, 10 * (1 << Math.Min(n - 1, 4)));
            row.SetStatus("Waiting", AccountRow.Warn, $"relaunching in {delay}s (failure {n} of {max})");
            Log($"[{row.Name}] relaunching in {delay}s (failure {n} of {max})");
            await Task.Delay(delay * 1000, ct);
            if (!row.WantRunning || row.IsRunning) return;
            await LaunchGatedAsync(row, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HandleLaunchFailure(row, ex, "relaunch failed"); }
        finally { row.Relaunching = false; }
    }

    // ---- per-client tuning ---------------------------------------------------

    // The client may still be starting; a short pause lets the process finish creating before it is tuned.
    async Task ApplyTuningAsync(AccountRow row)
    {
        await Task.Delay(1500);
        if (row.Process is not { } p || !row.IsRunning) return;
        if (_s.LowPriority) Try(row, "CPU priority", () => ProcessTuner.SetLowPriority(p, true));
        if (row.MemoryMb > 0) Try(row, $"RAM cap {row.MemoryMb} MB", row.ApplyMemory);
    }

    void Try(AccountRow row, string what, Action action)
    {
        try { action(); Log($"[{row.Name}] {what} applied"); }
        catch (Exception ex) { Log($"[{row.Name}] could not set {what}: {ex.Message}"); }
    }

    async void MemoryRow_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        var w = new MemoryWindow(row, row.MemoryMb) { Owner = this };
        if (w.ShowDialog() != true) return;

        var targets = w.ResultApplyAll ? _rows.ToList() : new List<AccountRow> { row };
        foreach (var t in targets)
        {
            t.MemoryMb = w.ResultMb;
            if (t.IsRunning) Try(t, w.ResultMb > 0 ? $"RAM cap {w.ResultMb} MB" : "RAM cap removed", t.ApplyMemory);
        }
        ReadSettings(out _);
        try { _s.Save(); } catch (Exception) { }
        if (!targets.Any(t => t.IsRunning)) Log($"RAM cap saved ({(w.ResultMb > 0 ? w.ResultMb + " MB" : "none")}); applies when the client launches");
        await Task.CompletedTask;
    }

    void TileNow_Click(object sender, RoutedEventArgs e)
    {
        ReadSettings(out _);
        foreach (var r in _rows) r.Tiled = false;
        int placed = TileAll();
        Log(placed > 0 ? $"tiled {placed} window(s)" : "no client windows found yet");
    }

    // Places every client window that exists into a grid of small windows; returns how many were placed.
    int TileAll()
    {
        var (sw, sh) = ProcessTuner.ScreenSize();
        int w = _s.TileW, h = _s.TileH;
        var windows = new List<(AccountRow Row, IntPtr Hwnd)>();
        foreach (var r in _rows.Where(r => r.IsRunning && r.Process != null))
        {
            var hwnd = ProcessTuner.WindowOf(r.Process!);
            if (hwnd != IntPtr.Zero) windows.Add((r, hwnd));
        }

        // Roblox clamps windows to a minimum size, so ask once, measure, and lay the grid out on the real size.
        int cellW = w, cellH = h;
        foreach (var (r, hwnd) in windows)
        {
            try { ProcessTuner.Place(hwnd, 0, 0, w, h); }
            catch (Exception ex) { Log($"[{r.Name}] could not move window: {ex.Message}"); r.Tiled = true; continue; }
            var (aw, ah) = ProcessTuner.SizeOf(hwnd);
            cellW = Math.Max(cellW, aw);
            cellH = Math.Max(cellH, ah);
        }
        if ((cellW > w || cellH > h) && !_tileClampLogged)
        {
            _tileClampLogged = true;
            Log($"Roblox enforces a minimum window size; tiling at {cellW}x{cellH} instead of {w}x{h}");
        }

        int cols = Math.Max(1, sw / cellW), rowsFit = Math.Max(1, sh / cellH);
        int slot = 0, placed = 0;
        foreach (var (r, hwnd) in windows)
        {
            int s = slot++ % (cols * rowsFit);
            try { ProcessTuner.Place(hwnd, (s % cols) * cellW, (s / cols) * cellH, cellW, cellH); placed++; }
            catch (Exception ex) { Log($"[{r.Name}] could not move window: {ex.Message}"); }
            r.Tiled = true;
        }
        return placed;
    }

    // ---- stopping ------------------------------------------------------------

    void StopRow_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) Stop(row);
    }
    void StopSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows.Where(r => r.IsSelected)) Stop(r);
    }
    void StopAll_Click(object sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        foreach (var r in _rows) Stop(r);
    }

    void Stop(AccountRow row)
    {
        bool was = row.IsRunning || row.WantRunning;
        row.Stop();
        if (was) Log($"[{row.Name}] stopped");
        UpdateCount();
    }

    // ---- housekeeping --------------------------------------------------------

    void Tick()
    {
        foreach (var r in _rows)
        {
            string before = r.Status;
            r.Refresh();
            if (before == "Running" && r.Status != "Running")
                Log($"[{r.Name}] {r.Status.ToLowerInvariant()}: {r.Detail}");

            // Scheduled restart: overnight sessions slowly leak memory. The kill is picked up by the normal relaunch path.
            if (_s.RestartEveryHours > 0 && _s.AutoRelaunch && r.WantRunning && r.IsRunning
                && r.Uptime > TimeSpan.FromHours(_s.RestartEveryHours))
            {
                Log($"[{r.Name}] scheduled restart after {r.Uptime.TotalHours:0.0} h");
                r.Kill();
            }

            // A dropped connection leaves the client open behind an error prompt: the log gives it away.
            if (r.CheckForDisconnect() is { } why)
            {
                r.SetStatus("Disconnected", AccountRow.Warn);
                Log($"[{r.Name}] {why}" + (_s.AutoRelaunch && r.WantRunning ? ": restarting it in 20s" : ""));
            }
            if (r.DisconnectedAt is { } dropped && r.IsRunning && _s.AutoRelaunch && r.WantRunning
                && DateTime.Now - dropped > TimeSpan.FromSeconds(20))
                r.Kill(); // the next tick sees the exit and the normal auto-relaunch takes over

            // The client resets its own priority to Normal after it finishes loading, so keep re-applying ours.
            if (_s.LowPriority && r.IsRunning && r.Process is { } pr)
            {
                try { if (pr.PriorityClass != ProcessPriorityClass.BelowNormal) pr.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception) { /* exiting, or access denied */ }
            }

            if (_s.AutoRelaunch && r.WantRunning && !r.Relaunching && !r.IsRunning && _ownsMutex
                && r.Status is "Exited" or "Closed early" or "Failed")
                _ = RelaunchAsync(r);
        }

        if (_s.TrimEveryMin > 0 && DateTime.Now - _lastTrim >= TimeSpan.FromMinutes(_s.TrimEveryMin))
        {
            _lastTrim = DateTime.Now;
            foreach (var r in _rows.Where(r => r.IsRunning && r.Process != null))
            {
                try { MemoryLimiter.Trim(r.Process!); } catch (Exception) { /* client may be exiting */ }
            }
            Log("auto-trim: cleared resident RAM of running clients");
        }

        if (_s.AutoTile && _rows.Any(r => r.IsRunning && !r.Tiled && r.Process != null && ProcessTuner.WindowOf(r.Process) != IntPtr.Zero))
            TileAll();

        UpdateCount();
    }

    void UpdateCount()
    {
        var running = _rows.Where(r => r.IsRunning).ToList();
        CountText.Text = $"{running.Count} running · {_rows.Count} accounts";

        var (total, avail) = SystemInfo.Memory();
        if (total <= 0) { CapacityText.Text = ""; return; }
        double avg = FallbackClientGb;
        var sizes = new List<double>();
        foreach (var r in running)
        {
            try { r.Process!.Refresh(); sizes.Add(r.Process.WorkingSet64 / 1073741824.0); } catch (Exception) { }
        }
        if (sizes.Count > 0) avg = Math.Max(0.5, sizes.Average());
        int room = (int)Math.Max(0, Math.Floor((avail - ReserveGb) / avg));
        CapacityText.Text = $"RAM {avail:0.0} of {total:0.0} GB free · avg client {avg:0.0} GB · room for ~{room} more";
    }

    void Log(string text)
    {
        string line = $"{DateTime.Now:HH:mm:ss}  {text}";
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
        try
        {
            if (File.Exists(_logFile) && new FileInfo(_logFile).Length > 2_000_000)
                File.Move(_logFile, _logFile + ".old", true);
            File.AppendAllText(_logFile, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}");
        }
        catch (Exception) { /* logging must never break the UI */ }
    }
}
