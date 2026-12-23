using System.Text.Json;

namespace SteamDrmCheck;

public enum ScanStatus { Preparing, Running, Paused, Done, Failed }

/// <summary>
/// One store's check. Runs a game at a time, can be paused and resumed, and is saved to
/// disk as it goes (<see cref="Save"/>) so it continues after the app is closed.
/// All members are used from one thread (the UI thread); file checks run on the pool.
/// </summary>
public sealed class Scan
{
    public Store Store { get; }
    public ScanStatus Status { get; private set; } = ScanStatus.Preparing;
    public List<GameEntry> Games { get; private set; } = new();
    public List<Note> Notes { get; } = new();
    /// <summary>Games checked so far (index of the next one).</summary>
    public int Next { get; internal set; }
    public bool Offline { get; init; }
    public DateTime Started { get; private set; } = DateTime.Now;
    public DateTime? Finished { get; private set; }
    public string? Error { get; private set; }

    /// <summary>The game being checked now.</summary>
    public GameEntry? Current => Status is ScanStatus.Running or ScanStatus.Paused && Next < Games.Count ? Games[Next] : null;

    public int Total => Games.Count;
    public bool IsActive => Status is ScanStatus.Preparing or ScanStatus.Running or ScanStatus.Paused;

    /// <summary>Something changed (status, next game). Raised on the thread that runs the scan.</summary>
    public event Action<Scan>? Changed;

    /// <summary>Where it's saved; null = not saved (tests).</summary>
    public string? File { get; set; }

    TaskCompletionSource? _resume;
    bool _cancelled;
    bool _wantPause;
    DateTime _lastSave = DateTime.MinValue;

    public Scan(Store store) => Store = store;

    /// <summary>Games found: the check can start.</summary>
    public void SetGames(List<GameEntry> games, IEnumerable<Note> notes)
    {
        Games = games;
        Notes.AddRange(notes);
        Status = _wantPause ? ScanStatus.Paused : ScanStatus.Running;
        Save(force: true);
        Changed?.Invoke(this);
    }

    public void Fail(string error)
    {
        Error = error;
        Status = ScanStatus.Failed;
        Delete();
        Changed?.Invoke(this);
    }

    public void Pause()
    {
        if (Status == ScanStatus.Preparing) { _wantPause = true; return; }
        if (Status != ScanStatus.Running) return;
        Status = ScanStatus.Paused;
        Save(force: true);
        Changed?.Invoke(this);
    }

    public void Resume()
    {
        _wantPause = false;
        if (Status != ScanStatus.Paused) return;
        Status = ScanStatus.Running;
        Save(force: true);
        Changed?.Invoke(this);
        _resume?.TrySetResult();
    }

    /// <summary>Stops for good and forgets the progress.</summary>
    public void Cancel()
    {
        _cancelled = true;
        _resume?.TrySetResult();
        Delete();
    }

    public bool Cancelled => _cancelled;

    /// <summary>Checks the remaining games. Returns when done, or cancelled.</summary>
    public async Task RunAsync(Online online, Cache cache)
    {
        while (!_cancelled && Next < Games.Count)
        {
            if (Status == ScanStatus.Paused)
            {
                _resume = new TaskCompletionSource();
                if (Status == ScanStatus.Paused) await _resume.Task;
                continue;
            }
            if (Status != ScanStatus.Running) return;
            Changed?.Invoke(this);
            try { await Checker.CheckOneAsync(Games[Next], Offline, online); }
            catch (Exception e) { Games[Next].Evidence = "couldn't check: " + e.Message; }
            if (_cancelled) return;
            Next++;
            if (!Offline && Next % 20 == 0) cache.Save();
            Save();
        }
        if (_cancelled) return;
        cache.Save();
        Status = ScanStatus.Done;
        Finished = DateTime.Now;
        Save(force: true);
        Changed?.Invoke(this);
    }

    // ---------- saving ----------

    /// <summary>Saves (at most every 2 s unless forced). Never throws.</summary>
    public void Save(bool force = false)
    {
        if (File == null || _cancelled || Status == ScanStatus.Failed) return;
        if (!force && DateTime.UtcNow - _lastSave < TimeSpan.FromSeconds(2)) return;
        _lastSave = DateTime.UtcNow;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            var tmp = File + ".tmp";
            using (var fs = System.IO.File.Create(tmp))
            using (var w = new Utf8JsonWriter(fs))
            {
                w.WriteStartObject();
                w.WriteNumber("version", 1);
                w.WriteString("store", Store.ToString());
                w.WriteString("status", Status == ScanStatus.Preparing ? nameof(ScanStatus.Running) : Status.ToString());
                w.WriteNumber("next", Next);
                w.WriteBoolean("offline", Offline);
                w.WriteString("started", Started);
                if (Finished is { } f) w.WriteString("finished", f);
                w.WriteStartArray("notes");
                foreach (var n in Notes)
                {
                    w.WriteStartObject();
                    w.WriteString("text", n.Text);
                    w.WriteBoolean("warning", n.IsWarning);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("games");
                foreach (var g in Games)
                {
                    w.WriteStartObject();
                    w.WriteString("id", g.Id);
                    w.WriteString("name", g.Name);
                    if (g.Folder != null) w.WriteString("folder", g.Folder);
                    w.WriteBoolean("installed", g.Installed);
                    w.WriteString("verdict", g.Verdict.ToString());
                    w.WriteString("evidence", g.Evidence);
                    w.WriteString("wiki", g.WikiDrm);
                    w.WriteString("store", g.StoreDrm);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            System.IO.File.Move(tmp, File, true);
        }
        catch (Exception)
        {
            // Can't save: the check still runs, it just can't continue after a restart.
        }
    }

    void Delete()
    {
        try { if (File != null) System.IO.File.Delete(File); }
        catch (Exception) { }
    }

    /// <summary>Moves the save to <paramref name="file"/> (a finished check is kept as the store's results).</summary>
    public void MoveTo(string file)
    {
        Delete();
        File = file;
        Save(force: true);
    }

    /// <summary>A saved check, or null if the file is missing or unreadable.</summary>
    public static Scan? Load(string file)
    {
        try
        {
            if (!System.IO.File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file));
            var r = doc.RootElement;
            if (!Enum.TryParse<Store>(r.GetProperty("store").GetString(), out var store)) return null;
            if (!Enum.TryParse<ScanStatus>(r.GetProperty("status").GetString(), out var status)) return null;
            var scan = new Scan(store) { Offline = r.TryGetProperty("offline", out var off) && off.GetBoolean(), File = file };
            scan.Status = status;
            scan.Started = r.GetProperty("started").GetDateTime();
            if (r.TryGetProperty("finished", out var fin)) scan.Finished = fin.GetDateTime();
            foreach (var n in r.GetProperty("notes").EnumerateArray())
                scan.Notes.Add(new Note(n.GetProperty("text").GetString() ?? "", n.GetProperty("warning").GetBoolean()));
            foreach (var g in r.GetProperty("games").EnumerateArray())
            {
                string S(string name) => g.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                scan.Games.Add(new GameEntry
                {
                    Store = store,
                    Id = S("id"),
                    Name = S("name"),
                    Folder = g.TryGetProperty("folder", out var f) ? f.GetString() : null,
                    Installed = g.TryGetProperty("installed", out var i) && i.GetBoolean(),
                    Verdict = Enum.TryParse<Verdict>(S("verdict"), out var v) ? v : Verdict.Unknown,
                    Evidence = S("evidence"),
                    WikiDrm = S("wiki"),
                    StoreDrm = S("store"),
                });
            }
            scan.Next = Math.Clamp(r.GetProperty("next").GetInt32(), 0, scan.Games.Count);
            if (scan.Status is ScanStatus.Preparing or ScanStatus.Failed) return null;
            if (scan.Status == ScanStatus.Done && scan.Next < scan.Games.Count) scan.Status = ScanStatus.Paused;
            return scan;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
