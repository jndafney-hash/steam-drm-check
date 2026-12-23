using Avalonia.Threading;

namespace SteamDrmCheck.Gui;

/// <summary>
/// The checks: one per store, any number at once, each running in the background whatever
/// screen is open. Unfinished checks are saved and carry on the next time the app starts.
/// A finished check becomes that store's results until the next one finishes.
/// Files: &lt;dir&gt;/steam.json (running or paused), &lt;dir&gt;/steam.done.json (last results).
/// </summary>
public sealed class ScanManager
{
    readonly AppState _st;
    readonly string _dir;
    readonly Dictionary<Store, Scan> _active = new();
    readonly Dictionary<Store, Scan> _done = new();
    bool _notifyPending;

    /// <summary>Where the combined results are saved as CSV (null: don't).</summary>
    public string? CsvPath { get; set; } = Checker.DefaultCsvPath();
    string? _csvWritten;

    /// <summary>Something changed (throttled to a few times a second; UI thread).</summary>
    public event Action? Changed;

    public static string DefaultDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDrmCheck", "checks");

    public ScanManager(AppState st, string dir)
    {
        _st = st;
        _dir = dir;
    }

    string ActiveFile(Store s) => Path.Combine(_dir, s.ToString().ToLowerInvariant() + ".json");
    string DoneFile(Store s) => Path.Combine(_dir, s.ToString().ToLowerInvariant() + ".done.json");

    /// <summary>The store's running, paused or failed check.</summary>
    public Scan? Get(Store s) => _active.GetValueOrDefault(s);

    public Scan? LastDone(Store s) => _done.GetValueOrDefault(s);

    public IEnumerable<Scan> Active => Enum.GetValues<Store>().Select(Get).OfType<Scan>();

    public bool AnyRunning => _active.Values.Any(s => s.Status is ScanStatus.Running or ScanStatus.Preparing);

    /// <summary>Loads saved checks and results; unfinished checks that were running carry on.</summary>
    public void LoadSaved()
    {
        foreach (var store in Enum.GetValues<Store>())
        {
            if (Scan.Load(DoneFile(store)) is { Status: ScanStatus.Done } done) _done[store] = done;
            if (Scan.Load(ActiveFile(store)) is { } scan && scan.IsActive)
            {
                Attach(scan);
                _ = scan.RunAsync(_st.Online, _st.Cache);
            }
        }
        _csvWritten = CsvPath != null && File.Exists(CsvPath) ? CsvPath : null;
    }

    /// <summary>Starts a check of one store (or returns the one already running).</summary>
    public Scan Start(Store store, Options? options = null)
    {
        if (Get(store) is { IsActive: true } running) return running;
        var o = options ?? _st.Settings.ToOptions();
        o.Stores.Clear();
        o.Stores.Add(store);
        var scan = new Scan(store) { Offline = o.Offline, File = ActiveFile(store) };
        Attach(scan);
        Notify();
        _ = PrepareAndRunAsync(scan, o);
        return scan;
    }

    void Attach(Scan scan)
    {
        _active[scan.Store] = scan;
        scan.Changed += OnScanChanged;
    }

    async Task PrepareAndRunAsync(Scan scan, Options o)
    {
        try
        {
            var found = await Task.Run(() => Checker.FindInstalled(o));
            var notes = found.Notes.Where(n => n.IsWarning || !n.Text.Contains(" installed games")).ToList();
            var games = found.Games.Where(g => g.Store == scan.Store).ToList();

            if (scan.Store == Store.Steam && !o.InstalledOnly && !o.Offline)
            {
                if (_st.Steam == null) await _st.ConnectSavedAsync();
                if (_st.Steam is { } conn)
                {
                    try
                    {
                        var owned = await SteamConnector.OwnedGamesAsync(_st.Online, conn);
                        _st.OwnedCount = owned.Count;
                        games = Checker.MergeOwned(games, owned);
                    }
                    catch (Exception e)
                    {
                        if (e is SteamRefusedException) _st.Steam = null;
                        notes.Add(new Note($"Couldn't get your Steam library ({e.Message}): only installed Steam games were checked.", true));
                    }
                }
                else notes.Add(new Note("Not connected to Steam: only installed Steam games were checked. Connect on the home screen to include the rest."));
            }
            if (scan.Cancelled) return;
            if (games.Count == 0)
            {
                scan.Fail(found.Notes.Count > 0 ? string.Join("\n", found.Notes.Select(n => n.Text)) : $"No {Labels.StoreName(scan.Store)} games found.");
                return;
            }
            scan.SetGames(games, notes);
            await scan.RunAsync(_st.Online, _st.Cache);
        }
        catch (Exception e)
        {
            if (!scan.Cancelled) scan.Fail(e.Message);
        }
    }

    void OnScanChanged(Scan scan)
    {
        if (scan.Status == ScanStatus.Done && _active.GetValueOrDefault(scan.Store) == scan)
        {
            _active.Remove(scan.Store);
            scan.Changed -= OnScanChanged;
            scan.MoveTo(DoneFile(scan.Store));
            _done[scan.Store] = scan;
            _combined = null;
            WriteCsv();
        }
        Notify();
    }

    public void Cancel(Store store)
    {
        if (!_active.Remove(store, out var scan)) return;
        scan.Changed -= OnScanChanged;
        scan.Cancel();
        Notify();
    }

    /// <summary>Clears a check that couldn't start.</summary>
    public void Dismiss(Store store)
    {
        if (Get(store) is { Status: ScanStatus.Failed }) Cancel(store);
    }

    public void SaveAll()
    {
        foreach (var s in _active.Values) s.Save(force: true);
    }

    Results? _combined;

    /// <summary>The latest finished check of each store, together.</summary>
    public Results? Combined()
    {
        if (_done.Count == 0) return null;
        if (_combined != null) return _combined;
        var scans = Enum.GetValues<Store>().Select(LastDone).OfType<Scan>().ToList();
        var games = Checker.Sorted(scans.SelectMany(s => s.Games));
        var notes = scans.SelectMany(s => s.Notes).ToList();
        var when = scans.Max(s => s.Finished ?? s.Started);
        return _combined = new Results(games, notes, _csvWritten, when);
    }

    void WriteCsv()
    {
        var all = Combined();
        if (all == null || CsvPath == null) return;
        try
        {
            Output.WriteCsv(CsvPath, all.Games);
            _csvWritten = CsvPath;
        }
        catch (Exception) { _csvWritten = null; }
        _combined = all with { CsvPath = _csvWritten };
    }

    /// <summary>Tests: a finished check without running it.</summary>
    internal void AddDone(Scan scan)
    {
        _done[scan.Store] = scan;
        _combined = null;
    }

    /// <summary>Tests and screenshots: a check that isn't running.</summary>
    internal void AddActive(Scan scan) => Attach(scan);

    void Notify()
    {
        if (_notifyPending) return;
        _notifyPending = true;
        DispatcherTimer.RunOnce(() =>
        {
            _notifyPending = false;
            Changed?.Invoke();
        }, TimeSpan.FromMilliseconds(250));
    }
}
