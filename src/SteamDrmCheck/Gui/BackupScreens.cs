using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace SteamDrmCheck.Gui;

/// <summary>
/// Pick games to back up (one by one, all shown, by platform) and copy them to a drive
/// or cloud folder, each platform in its own folder. Lists only games that can run without
/// their platform (DRM-free, probably, maybe).
/// </summary>
public sealed class BackupScreen : Screen
{
    readonly HashSet<string> _chosen = new();
    readonly Dictionary<string, long> _sizes = new();
    Store? _platform;
    bool _measuring, _rebuildPending;

    static string Key(GameEntry g) => $"{g.Store}:{g.Id}";

    List<GameEntry> All() => (State.Last?.Games ?? new()).Where(Backup.CanBackUp)
        .OrderBy(g => g.Store).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();

    List<GameEntry> Visible() => All().Where(g => _platform == null || g.Store == _platform).ToList();

    List<GameEntry> Chosen() => All().Where(g => _chosen.Contains(Key(g))).ToList();

    string? Target => State.Settings.BackupTarget;

    protected override IEnumerable<(string, string)> Hints => new[]
    {
        ("A", "Pick"), ("Y", AllShownChosen() ? "None" : "All"), ("LB", "Platform"), ("RB", "Platform"), ("X", "Where"), ("≡", "Back up"), ("B", "Back"),
    };

    bool AllShownChosen()
    {
        var shown = Visible();
        return shown.Count > 0 && shown.All(g => _chosen.Contains(Key(g)));
    }

    protected override string? DefaultFocusKey => Visible().FirstOrDefault() is { } g ? "game:" + Key(g) : "where";

    public override void Shown()
    {
        if (_measuring) return;
        _measuring = true;
        var games = All();
        _ = Task.Run(() =>
        {
            foreach (var g in games)
            {
                var size = Backup.SizeOf(g.Folder!);
                Dispatcher.UIThread.Post(() =>
                {
                    _sizes[Key(g)] = size;
                    RebuildSoon();
                });
            }
        });
    }

    void RebuildSoon()
    {
        if (_rebuildPending) return;
        _rebuildPending = true;
        DispatcherTimer.RunOnce(() =>
        {
            _rebuildPending = false;
            if (Shell.Current == this) Rebuild();
        }, TimeSpan.FromMilliseconds(400));
    }

    protected override Control Build()
    {
        var all = All();
        var shown = Visible();
        var chosen = Chosen();

        var head = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(Ui.Title("Back up games"));
        head.Children.Add(Ui.Body("Pick games to copy. Each platform gets its own folder, like \"Steam Game Backups\\Terraria\". " +
            "Only games that can run without their platform are listed. Copying again later only copies what changed.", Ui.Muted, 19));

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var platforms = all.Select(g => g.Store).Distinct().OrderBy(s => s).ToList();
        tabs.Children.Add(Tab("All", null, all.Count));
        foreach (var p in platforms) tabs.Children.Add(Tab(Labels.StoreName(p), p, all.Count(g => g.Store == p)));
        head.Children.Add(tabs);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(new Tile(AllShownChosen() ? "Pick none" : "Pick all shown", null, ToggleAll, 20) { Key = "all", Padding = new Thickness(18, 8) });
        var where = Target == null ? "Choose where to copy" : "To: " + Ellipsis(Target, 38);
        actions.Children.Add(new Tile(where, null, ChooseTarget, 20) { Key = "where", Padding = new Thickness(18, 8) });
        long total = chosen.Sum(g => _sizes.GetValueOrDefault(Key(g)));
        var measured = chosen.All(g => _sizes.ContainsKey(Key(g)));
        var go = chosen.Count == 0 ? "Back up" : $"Back up {chosen.Count} game{(chosen.Count == 1 ? "" : "s")}" + (measured ? $" ({Backup.Size(total)})" : "");
        actions.Children.Add(new Tile(go, null, Start, 20) { Key = "go", Padding = new Thickness(18, 8) });
        head.Children.Add(actions);

        var list = new StackPanel { Spacing = 8 };
        if (all.Count == 0)
            list.Children.Add(Ui.Body("No installed games can be backed up yet. Run a check first: games marked DRM-free, Probably DRM-free or Maybe needs platform show up here.", Ui.Muted));
        foreach (var g in shown) list.Children.Add(Row(g));

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(Ui.Scroll(list));
        return root;
    }

    Tile Tab(string name, Store? p, int n) => new($"{name} ({n})", null, () => SetPlatform(p), 20)
    {
        Key = "tab:" + (p?.ToString() ?? "all"), IsSelected = _platform == p, Padding = new Thickness(18, 8),
    };

    static string Ellipsis(string s, int max) => s.Length <= max ? s : "..." + s[^(max - 3)..];

    Tile Row(GameEntry g)
    {
        var picked = _chosen.Contains(Key(g));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("40,250,*,Auto,96"), ColumnSpacing = 16 };
        grid.Children.Add(new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(6),
            BorderBrush = picked ? Ui.Accent : Ui.Muted, BorderThickness = new Thickness(2),
            Background = picked ? Ui.Accent : Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = picked ? "✓" : "", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Ui.Background,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var chip = Ui.Chip(Labels.Verdict(g.Verdict, g.Store), Ui.VerdictBrush(g.Verdict), 240);
        Grid.SetColumn(chip, 1);
        grid.Children.Add(chip);
        var name = new TextBlock
        {
            Text = g.Name, FontSize = 22, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);
        var already = Target != null && Directory.Exists(Backup.FolderFor(Target, g));
        var size = _sizes.TryGetValue(Key(g), out var b) ? Backup.Size(b) : "...";
        var info = Ui.Small(already ? $"{size} · backed up" : size);
        info.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(info, 3);
        grid.Children.Add(info);
        var tag = Ui.StoreTag(g.Store);
        Grid.SetColumn(tag, 4);
        grid.Children.Add(tag);
        return new Tile(grid, "game:" + Key(g), () => Toggle(g)) { Padding = new Thickness(12, 8), IsSelected = picked };
    }

    void Toggle(GameEntry g)
    {
        if (!_chosen.Remove(Key(g))) _chosen.Add(Key(g));
        Rebuild();
    }

    void ToggleAll()
    {
        var shown = Visible();
        if (AllShownChosen()) foreach (var g in shown) _chosen.Remove(Key(g));
        else foreach (var g in shown) _chosen.Add(Key(g));
        Rebuild();
    }

    void SetPlatform(Store? p)
    {
        _platform = p;
        Content = null;
        EnsureBuilt();
        Shell.FocusLater(this, DefaultFocusKey);
    }

    void CyclePlatform(int step)
    {
        var list = new List<Store?> { null };
        list.AddRange(All().Select(g => g.Store).Distinct().OrderBy(s => s).Select(s => (Store?)s));
        var i = (list.IndexOf(_platform) + step + list.Count) % list.Count;
        SetPlatform(list[i]);
    }

    void ChooseTarget() => Shell.Push(new TargetScreen(() => { Shell.Pop(); Rebuild(); }));

    internal void Start()
    {
        var chosen = Chosen();
        if (chosen.Count == 0)
        {
            Shell.Push(new MessageScreen("Pick some games first", "Press A on a game to pick it, or Y to pick every game shown.", "OK", () => Shell.Pop()));
            return;
        }
        if (Target == null)
        {
            ChooseTarget();
            return;
        }
        if (State.Backup is { Finished: false })
        {
            Shell.Push(new MessageScreen("A backup is already running", "Wait for it to finish, or cancel it, before starting another.", "OK", () => Shell.Pop()));
            return;
        }
        long need = chosen.Sum(g => _sizes.GetValueOrDefault(Key(g)));
        long free = Backup.FreeSpace(Target);
        if (free > 0 && need > free)
        {
            Shell.Push(new MessageScreen("Not enough space",
                $"The games you picked need about {Backup.Size(need)}, but {Target} has {Backup.Size(free)} free. Pick fewer games or another place.", "OK", () => Shell.Pop()));
            return;
        }
        var job = new BackupJob(chosen, Target);
        State.Backup = job;
        _ = job.RunAsync();
        Shell.Replace(new BackupProgressScreen());
    }

    public override bool Handle(Cmd c)
    {
        switch (c)
        {
            case Cmd.Y: ToggleAll(); return true;
            case Cmd.X: ChooseTarget(); return true;
            case Cmd.Menu: Start(); return true;
            case Cmd.PrevTab: CyclePlatform(-1); return true;
            case Cmd.NextTab: CyclePlatform(1); return true;
            default: return false;
        }
    }
}

/// <summary>Where to copy: drives (USB first), cloud folders, or any folder (mouse/touch).</summary>
public sealed class TargetScreen : Screen
{
    readonly Action _chosen;

    public TargetScreen(Action chosen) => _chosen = chosen;

    protected override Control Build()
    {
        var s = new StackPanel { Spacing = 14 };
        s.Children.Add(Ui.Title("Where should the backups go?"));
        s.Children.Add(Ui.Body("A USB or second drive is best. A cloud folder (OneDrive, Google Drive, Dropbox) works too: the files upload in the background.", Ui.Muted, 20));
        var targets = Backup.Targets()
            .OrderBy(t => t.IsSystemDrive).ThenBy(t => t.IsCloud).ThenBy(t => t.Name).ToList();
        foreach (var t in targets)
        {
            var current = State.Settings.BackupTarget is { } cur && cur.Equals(t.Path, StringComparison.OrdinalIgnoreCase);
            s.Children.Add(new Tile($"{t.Name}{(current ? "  (chosen)" : "")}", $"{t.Detail} · {Backup.Size(t.FreeBytes)} free · {t.Path}", () => Pick(t.Path))
            { Key = "target:" + t.Path, IsSelected = current });
        }
        s.Children.Add(new Tile("Another folder...", "Pick any folder with the mouse or touch screen.", BrowseAsync) { Key = "browse" });
        return Ui.Scroll(s);
    }

    void Pick(string path)
    {
        State.Settings.BackupTarget = path;
        State.Settings.Save();
        _chosen();
    }

    async void BrowseAsync()
    {
        try
        {
            var folders = await Shell.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should the backups go?" });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) Pick(path);
        }
        catch (Exception) { }
    }
}

/// <summary>A backup copying (B goes home and it keeps going), then what happened.</summary>
public sealed class BackupProgressScreen : Screen
{
    readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 14 };
    readonly TextBlock _count = Ui.Body("", Ui.Text, 26);
    readonly TextBlock _detail = Ui.Body("", Ui.Muted);
    BackupJob? _job;
    bool _pending, _showedDone;

    BackupJob? Job => State.Backup;

    protected override IEnumerable<(string, string)> Hints =>
        Job is { Finished: true } ? new[] { ("A", "Select"), ("B", "Home") } : new[] { ("B", "Home: keeps copying") };

    protected override Control Build()
    {
        var job = Job;
        foreach (var c in new Control[] { _bar, _count, _detail })
            if (c.Parent is Panel old) old.Children.Remove(c);
        var s = new StackPanel { Spacing = 18, VerticalAlignment = VerticalAlignment.Center };
        if (job == null) return s;
        if (job.Finished)
        {
            _showedDone = true;
            s.Children.Add(Ui.Title(job.Cancelled ? "Backup cancelled" : "Backup finished"));
            s.Children.Add(Ui.Body($"{job.Done.Count} of {job.Games.Count} games copied to {job.Target}, each platform in its own folder.", Ui.Text));
            foreach (var (g, e) in job.Failed.Take(6))
                s.Children.Add(Ui.Small($"{g.Name}: couldn't copy ({e})", Ui.Warning));
            if (job.Done.Count > 0)
                s.Children.Add(Ui.Small("Test each backup once: close its platform, open the game's backup folder and start the .exe. Each folder has an \"About this backup\" note saying which one."));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            row.Children.Add(new Tile("Open the backup folder", null, () => Open(job.Target)) { Key = "open" });
            row.Children.Add(new Tile("Done", null, () => { State.Backup = null; Shell.Home(); }) { Key = "done", MinWidth = 200 });
            s.Children.Add(row);
            return s;
        }
        s.Children.Add(Ui.Title($"Backing up {job.Games.Count} game{(job.Games.Count == 1 ? "" : "s")}"));
        s.Children.Add(_bar);
        s.Children.Add(_count);
        s.Children.Add(_detail);
        s.Children.Add(Ui.Small($"To {job.Target}. You can go home and use the app meanwhile: copying keeps going."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        buttons.Children.Add(new Tile("Home", null, () => Shell.Home()) { Key = "home", MinWidth = 200 });
        buttons.Children.Add(new Tile("Cancel backup", null, AskCancel) { Key = "cancel" });
        s.Children.Add(buttons);
        Refresh();
        return s;
    }

    public override void Shown()
    {
        if (_job != Job)
        {
            if (_job != null) _job.Progress -= OnProgress;
            _job = Job;
            if (_job != null) _job.Progress += OnProgress;
        }
        if (Job is { Finished: true } && !_showedDone) Rebuild();
        else Refresh();
    }

    void OnProgress()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(200);
            _pending = false;
            if (Shell.Current != this) return;
            if (Job is { Finished: true } && !_showedDone) Rebuild();
            else Refresh();
        });
    }

    void Refresh()
    {
        if (Job is not { } job || job.Finished) return;
        if (job.Measuring)
        {
            _bar.IsIndeterminate = true;
            _count.Text = "Measuring the games...";
            _detail.Text = "";
            return;
        }
        _bar.IsIndeterminate = false;
        _bar.Value = job.BytesTotal == 0 ? 0 : Math.Min(1, (double)job.BytesDone / job.BytesTotal);
        _count.Text = job.Current is { } g ? $"Game {job.Index + 1} of {job.Games.Count}: {g.Name}" : "Finishing...";
        _detail.Text = $"{Backup.Size(job.BytesDone)} of {Backup.Size(job.BytesTotal)}";
    }

    void AskCancel() => Shell.Push(new AskScreen("Cancel the backup?",
        "Games already copied stay on the drive. The game being copied now is left half done; backing it up again finishes it.",
        "Yes, cancel", "No, keep copying", yes =>
        {
            if (yes) Job?.Cancel();
            Shell.Pop();
        }) { SafeDefault = true });

    static void Open(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception) { }
    }

    public override bool Handle(Cmd c)
    {
        if (c != Cmd.Back) return false;
        if (Job is { Finished: true }) State.Backup = null;
        Shell.Home();
        return true;
    }

    public override void Closed()
    {
        if (_job != null) _job.Progress -= OnProgress;
    }
}
