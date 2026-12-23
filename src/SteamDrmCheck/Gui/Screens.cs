using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SteamDrmCheck.Gui;

// ======================================================================
// Home
// ======================================================================

public sealed class HomeScreen : Screen
{
    bool _hooked;

    protected override IEnumerable<(string, string)> Hints => new[] { ("A", "Select") };

    public override void Shown()
    {
        if (!_hooked)
        {
            _hooked = true;
            State.Changed += () => { if (Shell.Current == this) Rebuild(); };
        }
        Rebuild();
    }

    protected override Control Build()
    {
        var stores = string.Join(", ", new[] { (State.Settings.Steam, "Steam"), (State.Settings.Epic, "Epic"), (State.Settings.Amazon, "Amazon") }
            .Where(s => s.Item1).Select(s => s.Item2));
        var tiles = new StackPanel { Spacing = 14 };

        if (State.Update is { } up)
            tiles.Children.Add(new Tile($"Update to version {up.Build}", $"You have version {Updater.CurrentBuild}. Takes a few seconds.",
                () => Shell.Push(new UpdateScreen(up))));

        tiles.Children.Add(new Tile("Check my games",
            stores == "" ? "No stores selected: turn some on in Settings." : $"Looks at your {stores} games.",
            StartCheck));

        var steamSub = State.Settings.Offline ? "Offline mode is on (Settings)." :
            !State.StartupDone && State.Steam == null ? "Checking for a saved login..." : State.SteamStatus;
        if (State.SteamProblem != null) steamSub = State.SteamProblem;
        tiles.Children.Add(new Tile(State.Steam == null ? "Connect to Steam" : "Steam connection", steamSub,
            () => Shell.Push(new ConnectScreen())));

        if (State.Last is { } last)
            tiles.Children.Add(new Tile("Last results", $"{last.Games.Count} games, checked {last.When:t}.",
                () => Shell.Push(new ResultsScreen())));

        tiles.Children.Add(new Tile("Settings", "Stores, offline mode, saved login, updates.", () => Shell.Push(new SettingsScreen())));
        tiles.Children.Add(new Tile("Quit", null, GuiApp.Quit));

        var head = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 26) };
        head.Children.Add(Ui.Title("Steam DRM Check"));
        head.Children.Add(Ui.Body("Which of your games can you keep and play without the launcher?", Ui.Muted));

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(Ui.Scroll(tiles));
        return root;
    }

    void StartCheck()
    {
        if (!State.Settings.Steam && !State.Settings.Epic && !State.Settings.Amazon)
        {
            Shell.Push(new MessageScreen("No stores selected", "Turn on at least one store in Settings.", "OK", () => Shell.Pop()));
            return;
        }
        Shell.Push(new ProgressScreen());
    }
}

// ======================================================================
// Steam connection
// ======================================================================

public sealed class ConnectScreen : Screen
{
    protected override Control Build()
    {
        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(Ui.Title("Connect to Steam"));
        stack.Children.Add(Ui.Body("Only needed to include Steam games you own but haven't installed.", Ui.Muted));
        stack.Children.Add(Ui.Body(State.SteamStatus, State.Steam != null ? Ui.Text : Ui.Muted, 20));
        stack.Children.Add(new Border { Height = 6 });

        stack.Children.Add(new Tile("Scan a QR code with the Steam app", "Easiest: no typing. " + SteamConnector.QrSecurityNote,
            () => Shell.Push(new QrScreen())));
        stack.Children.Add(new Tile("Enter an API key", SteamConnector.KeySecurityNote + " Get one at steamcommunity.com/dev/apikey.",
            () => ConnectFlow.EnterKey(Shell)));
        if (SavedLogin.Load() != null || State.Steam?.FromSaved == true)
            stack.Children.Add(new Tile("Forget saved login", "Removes the saved key or sign-in from this PC.", () =>
            {
                SavedLogin.Forget();
                State.Steam = null;
                State.OwnedCount = null;
                Shell.Replace(new MessageScreen("Forgotten",
                    "The saved Steam login was removed from this PC. A QR sign-in also shows among the authorized devices in your Steam account settings; you can remove it there too.",
                    "OK", () => Shell.Pop()));
            }));
        return Ui.Scroll(stack);
    }
}

/// <summary>Steps shared by the QR and key screens: ask to remember, check with Steam, report.</summary>
public static class ConnectFlow
{
    public static void EnterKey(Shell shell)
    {
        shell.Push(new KeypadScreen("Enter your Steam API key",
            SteamConnector.KeySecurityNote + " Create it at steamcommunity.com/dev/apikey (any domain name works), then type it here or use Paste.",
            "0123456789ABCDEF", 32, mask: true,
            validate: k => k.Length == 32 ? null : "A Steam API key has 32 characters.",
            done: key =>
            {
                var id = shell.State.LocalSteamId;
                if (id != null) AskRemember(shell, new Connection("key", key, id, "", null, false), "your key");
                else
                    shell.Replace(new KeypadScreen("Your SteamID64",
                        "Steam needs your account number for an API key: 17 digits starting 7656. It's in your Steam profile's address.",
                        "0123456789", 17, mask: false,
                        validate: s => Program.IsSteamId(s) ? null : "That isn't a SteamID64 (17 digits starting 7656).",
                        done: sid => AskRemember(shell, new Connection("key", key, sid, "", null, false), "your key")));
            }));
    }

    public static void AskRemember(Shell shell, Connection conn, string what)
    {
        if (!SavedLogin.CanRemember)
        {
            Verify(shell, conn);
            return;
        }
        shell.Replace(new AskScreen($"Remember {what} on this PC?", SteamConnector.RememberNote,
            "Yes, remember", "No, just this time",
            yes => Verify(shell, conn with
            {
                ToSave = yes
                    ? new SavedLogin(conn.IsQr ? SavedLogin.QrSignIn : SavedLogin.ApiKey, conn.IsQr ? RefreshTokenFor(conn) : conn.Value, conn.SteamId, conn.Account)
                    : null,
            })));
    }

    // The QR screen stashes the refresh token here (it isn't part of the connection itself).
    static readonly Dictionary<string, string> RefreshTokens = new();
    public static void StashRefreshToken(string accessToken, string refresh) => RefreshTokens[accessToken] = refresh;
    static string RefreshTokenFor(Connection c) => RefreshTokens.TryGetValue(c.Value, out var r) ? r : "";

    public static void Verify(Shell shell, Connection conn)
    {
        var state = shell.State;
        shell.Replace(new BusyScreen("Checking with Steam...", async () =>
        {
            try
            {
                var owned = await SteamConnector.OwnedGamesAsync(state.Online, conn);
                if (owned.Count == 0)
                {
                    shell.Replace(new MessageScreen("No games returned", SteamConnector.EmptyLibraryHint, "OK", () => shell.Pop()));
                    return;
                }
                state.Steam = conn with { ToSave = null, FromSaved = conn.ToSave != null };
                state.OwnedCount = owned.Count;
                state.SteamProblem = null;
                shell.Replace(new MessageScreen("Connected to Steam",
                    $"Steam sees {owned.Count} games on your account. They'll be included when you check your games." +
                    (conn.ToSave != null ? " Remembered on this PC (encrypted)." : ""),
                    "OK", () => shell.Home()));
            }
            catch (Exception e)
            {
                var msg = e.Message;
                if (conn.IsQr) msg += " Steam may not share the games list with this kind of sign-in: try the API key option instead.";
                shell.Replace(new MessageScreen("Couldn't connect", msg, "OK", () => shell.Pop()));
            }
        }));
    }
}

public sealed class QrScreen : Screen
{
    readonly CancellationTokenSource _cts = new();
    SteamLogin.QrSession? _session;
    string _status = "Starting...";

    public QrScreen() { }

    /// <summary>Screenshot/test version: shows a code without talking to Steam.</summary>
    internal QrScreen(SteamLogin.QrSession demo)
    {
        _session = demo;
        _status = "Waiting for you to approve it...";
    }

    protected override IEnumerable<(string, string)> Hints => new[] { ("B", "Cancel") };

    public override void Shown()
    {
        if (_session == null) _ = RunAsync();
    }

    public override void Closed() => _cts.Cancel();

    protected override Control Build()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 48 };
        Control qr = _session != null
            ? new QrView(_session.ChallengeUrl, 440)
            : new Border { Width = 440, Height = 440, Background = Ui.TileBg, CornerRadius = new CornerRadius(12) };
        grid.Children.Add(new Border { VerticalAlignment = VerticalAlignment.Top, Child = qr });

        var right = new StackPanel { Spacing = 14 };
        right.Children.Add(Ui.Title("Scan with the Steam app"));
        right.Children.Add(Ui.Body("1. Open the Steam app on your phone.\n2. Tap the Steam Guard shield.\n3. Tap \"Scan a QR code\" and scan this code.\n4. Approve the sign-in."));
        right.Children.Add(Ui.Body(_status, Ui.Accent, 22));
        right.Children.Add(Ui.Small("Security: " + SteamConnector.QrSecurityNote));
        right.Children.Add(new Tile("Cancel", null, () => Shell.Pop()) { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220 });
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    async Task RunAsync()
    {
        var ct = _cts.Token;
        try
        {
            _session = await State.Login.BeginQrAsync();
            _status = "Waiting for you to approve it...";
            Rebuild();
            var shown = _session.ChallengeUrl;
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(_session.Interval, ct);
                var ok = await State.Login.PollAsync(_session);
                if (ct.IsCancellationRequested) return;
                if (_session.ChallengeUrl != shown)
                {
                    shown = _session.ChallengeUrl;
                    Rebuild(); // Steam issued a fresh code
                }
                if (ok == null) continue;
                var id = SteamLogin.SteamIdFromToken(ok.AccessToken) ?? SteamLogin.SteamIdFromToken(ok.RefreshToken);
                if (id == null)
                {
                    Fail("Signed in, but couldn't read your SteamID from Steam's answer.");
                    return;
                }
                ConnectFlow.StashRefreshToken(ok.AccessToken, ok.RefreshToken);
                ConnectFlow.AskRemember(Shell, new Connection("access_token", ok.AccessToken, id, ok.Account, null, false), "this sign-in");
                return;
            }
            Fail("The code wasn't scanned in time.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) Fail($"{e.Message}. You can try again or use an API key instead.");
        }
    }

    void Fail(string msg) =>
        Shell.Replace(new MessageScreen("QR sign-in didn't work", msg, "OK", () => Shell.Pop()));
}

/// <summary>Controller/touch text entry for a limited alphabet (hex API keys, digits).</summary>
public sealed class KeypadScreen : Screen
{
    readonly string _title, _note, _chars;
    readonly int _max;
    readonly Func<string, string?> _validate;
    readonly Action<string> _done;
    bool _mask, _hidden;
    string _text = "", _error = "";

    public KeypadScreen(string title, string note, string chars, int max, bool mask, Func<string, string?> validate, Action<string> done)
    {
        _title = title; _note = note; _chars = chars; _max = max;
        _mask = _hidden = mask;
        _validate = validate; _done = done;
    }

    protected override IEnumerable<(string, string)> Hints =>
        new[] { ("A", "Type"), ("X", "Delete"), ("Y", "Paste"), ("B", "Back") };

    protected override Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title(_title));
        root.Children.Add(Ui.Small(_note));

        var shown = _hidden ? new string('\u2022', _text.Length) : _text;
        root.Children.Add(new Border
        {
            Background = Ui.TileBg, CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 12),
            Child = new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = $"{_text.Length} / {_max}", FontSize = 20, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, [DockPanel.DockProperty] = Dock.Right },
                    new TextBlock { Text = shown == "" ? " " : shown, FontSize = 32, FontFamily = new FontFamily("Consolas, Menlo, monospace"), Foreground = Ui.Text },
                },
            },
        });
        root.Children.Add(Ui.Body(_error, Ui.Warning, 20));

        var cols = _chars.Length > 10 ? 4 : 3;
        var keys = new UniformGrid { Columns = cols, Width = cols * 118 };
        foreach (var c in _chars)
        {
            var ch = c.ToString();
            keys.Children.Add(new Tile(new TextBlock
            {
                Text = ch, FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Ui.Text,
                HorizontalAlignment = HorizontalAlignment.Center,
            }, ch, () => Type(ch)) { Margin = new Thickness(5), Height = 68, Key = "key:" + ch });
        }

        var side = new StackPanel { Spacing = 10, Width = 280 };
        side.Children.Add(new Tile("Delete", null, Delete, 24));
        side.Children.Add(new Tile("Paste", null, () => _ = PasteAsync(), 24));
        if (_mask) side.Children.Add(new Tile(_hidden ? "Show" : "Hide", null, () => { _hidden = !_hidden; Rebuild(); }, 24) { Key = "showhide" });
        side.Children.Add(new Tile("Done", null, Done, 24));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 40 };
        row.Children.Add(keys);
        row.Children.Add(side);
        root.Children.Add(row);
        return root;
    }

    public override bool Handle(Cmd c)
    {
        switch (c)
        {
            case Cmd.X: Delete(); return true;
            case Cmd.Y: _ = PasteAsync(); return true;
            default: return false;
        }
    }

    public override void OnText(string text)
    {
        foreach (var ch in text.ToUpperInvariant())
            if (_chars.Contains(ch)) Type(ch.ToString());
    }

    void Type(string ch)
    {
        if (_text.Length >= _max) return;
        _text += ch;
        _error = "";
        Rebuild();
    }

    void Delete()
    {
        if (_text.Length == 0) return;
        _text = _text[..^1];
        _error = "";
        Rebuild();
    }

    async Task PasteAsync()
    {
        try
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
#pragma warning disable CS0618 // GetTextAsync: fine for plain text
            var text = clip != null ? await clip.GetTextAsync() : null;
#pragma warning restore CS0618
            var clean = new string((text ?? "").ToUpperInvariant().Where(ch => _chars.Contains(ch)).ToArray());
            if (clean == "") { _error = "Nothing to paste."; Rebuild(); return; }
            _text = clean.Length > _max ? clean[.._max] : clean;
            _error = "";
            Rebuild();
        }
        catch (Exception)
        {
            _error = "Couldn't read the clipboard.";
            Rebuild();
        }
    }

    void Done()
    {
        var problem = _validate(_text);
        if (problem != null) { _error = problem; Rebuild(); return; }
        _done(_text);
    }
}

// ======================================================================
// Simple screens
// ======================================================================

public sealed class AskScreen : Screen
{
    readonly string _title, _body, _yes, _no;
    readonly Action<bool> _answer;

    public AskScreen(string title, string body, string yes, string no, Action<bool> answer)
    {
        _title = title; _body = body; _yes = yes; _no = no; _answer = answer;
    }

    protected override Control Build()
    {
        var s = new StackPanel { Spacing = 18, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        s.Children.Add(Ui.Title(_title));
        s.Children.Add(Ui.Body(_body, Ui.Muted));
        s.Children.Add(new Tile(_yes, null, () => _answer(true)));
        s.Children.Add(new Tile(_no, null, () => _answer(false)));
        return s;
    }

    public override bool Handle(Cmd c)
    {
        if (c != Cmd.Back) return false;
        _answer(false);
        return true;
    }
}

public sealed class MessageScreen : Screen
{
    readonly string _title, _body, _button;
    readonly Action _ok;

    public MessageScreen(string title, string body, string button, Action ok)
    {
        _title = title; _body = body; _button = button; _ok = ok;
    }

    protected override IEnumerable<(string, string)> Hints => new[] { ("A", _button) };

    protected override Control Build()
    {
        var s = new StackPanel { Spacing = 18, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        s.Children.Add(Ui.Title(_title));
        s.Children.Add(Ui.Body(_body));
        s.Children.Add(new Tile(_button, null, _ok) { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240 });
        return s;
    }

    public override bool Handle(Cmd c)
    {
        if (c != Cmd.Back) return false;
        _ok();
        return true;
    }
}

public sealed class BusyScreen : Screen
{
    readonly string _title;
    readonly Func<Task> _work;
    bool _started;

    public BusyScreen(string title, Func<Task> work)
    {
        _title = title; _work = work;
    }

    protected override IEnumerable<(string, string)> Hints => Array.Empty<(string, string)>();

    protected override Control Build()
    {
        var s = new StackPanel { Spacing = 24, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(Ui.Title(_title));
        s.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 600, Height = 12 });
        return s;
    }

    public override void Shown()
    {
        if (_started) return;
        _started = true;
        Dispatcher.UIThread.Post(async () => await _work());
    }

    public override bool Handle(Cmd c) => c == Cmd.Back; // can't back out of a request in flight
}

// ======================================================================
// Checking and results
// ======================================================================

public sealed class ProgressScreen : Screen
{
    readonly CancellationTokenSource _cts = new();
    readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 14 };
    readonly TextBlock _count = Ui.Body("Finding your games...", Ui.Text, 26);
    readonly TextBlock _current = Ui.Body("", Ui.Muted);
    bool _started;
    readonly Options? _options;
    readonly SavedTrailers? _testTrailers;
    TrailerBackdrop? _backdrop;
    bool _backdropTried;

    public ProgressScreen() { }

    /// <summary>Tests: check with these options (and trailers) instead of the settings.</summary>
    internal ProgressScreen(Options options, SavedTrailers? trailers = null, bool run = true)
    {
        _options = options;
        _testTrailers = trailers;
        _started = !run;
    }

    internal TrailerBackdrop? Trailers => _backdrop;

    protected override Control? Backdrop
    {
        get
        {
            if (!_backdropTried)
            {
                _backdropTried = true;
                _backdrop = TrailerBackdrop.TryCreate(State.Settings, _testTrailers);
            }
            return _backdrop?.View;
        }
    }

    protected override IEnumerable<(string, string)> Hints => new[] { ("B", "Cancel") };

    protected override Control Build()
    {
        var s = new StackPanel { Spacing = 18, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Ui.Title("Checking your games"));
        s.Children.Add(_bar);
        s.Children.Add(_count);
        s.Children.Add(_current);
        if (!State.Settings.Offline)
            s.Children.Add(Ui.Small("The first check looks each game up online, a few seconds per game. Later checks reuse the answers and are much faster."));
        s.Children.Add(new Tile("Cancel", null, () => Shell.Pop()) { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220, Margin = new Thickness(0, 10, 0, 0) });
        return s;
    }

    public override void Shown()
    {
        if (_started) return;
        _started = true;
        _ = RunAsync();
    }

    public override void Closed()
    {
        _cts.Cancel();
        _backdrop?.Dispose();
    }

    internal void ShowGame(int i, int total, GameEntry g)
    {
        _bar.Value = (double)i / total;
        _count.Text = i < total ? $"Game {i + 1} of {total}" : $"Checked {total} games";
        if (i >= total) return;
        _current.Text = $"{Labels.StoreName(g.Store)}: {g.Name}";
        _backdrop?.OnGame(g);
    }

    async Task RunAsync()
    {
        var ct = _cts.Token;
        var st = State;
        try
        {
            var o = _options ?? st.Settings.ToOptions();
            var found = await Task.Run(() => Checker.FindInstalled(o), ct);
            var notes = found.Notes.Where(n => n.IsWarning || !n.Text.Contains(" installed games")).ToList();
            var games = found.Games;

            if (o.Stores.Contains(Store.Steam) && !o.InstalledOnly && !o.Offline)
            {
                if (st.Steam == null) await st.ConnectSavedAsync();
                if (st.Steam is { } conn)
                {
                    _count.Text = "Getting your Steam library...";
                    try
                    {
                        var owned = await SteamConnector.OwnedGamesAsync(st.Online, conn);
                        st.OwnedCount = owned.Count;
                        games = Checker.MergeOwned(games, owned);
                    }
                    catch (Exception e)
                    {
                        if (e is SteamRefusedException) st.Steam = null;
                        notes.Add(new Note($"Couldn't get your Steam library ({e.Message}): only installed Steam games were checked.", true));
                    }
                }
                else notes.Add(new Note("Not connected to Steam: only installed Steam games were checked. Connect on the home screen to include the rest."));
            }
            ct.ThrowIfCancellationRequested();

            if (games.Count == 0)
            {
                Shell.Replace(new MessageScreen("No games found",
                    string.Join("\n", found.Notes.Select(n => n.Text)), "OK", () => Shell.Pop()));
                return;
            }

            var total = games.Count;
            await Checker.CheckAsync(games, o.Offline, st.Online, st.Cache, (i, g) => Dispatcher.UIThread.Post(() => ShowGame(i, total, g)), ct);

            var sorted = Checker.Sorted(games);
            string? csv = o.OutFile ?? Checker.DefaultCsvPath();
            try { Output.WriteCsv(csv, sorted); }
            catch (Exception) { csv = null; }
            st.Last = new Results(sorted, notes, csv, DateTime.Now);
            if (!ct.IsCancellationRequested) Shell.Replace(new ResultsScreen());
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
                Shell.Replace(new MessageScreen("Something went wrong", e.Message, "OK", () => Shell.Pop()));
        }
    }
}

public sealed class ResultsScreen : Screen
{
    static readonly (string name, Func<Verdict, bool> match)[] Filters =
    {
        ("All", _ => true),
        ("DRM-free", v => v is Verdict.DrmFree or Verdict.ProbablyDrmFree),
        ("Needs launcher", v => v is Verdict.MaybeNeedsLauncher or Verdict.ProbablyNeedsLauncher or Verdict.NeedsLauncher or Verdict.Locked),
        ("Unknown", v => v == Verdict.Unknown),
    };

    int _filter;

    protected override IEnumerable<(string, string)> Hints =>
        new[] { ("A", "Details"), ("LB", "Filter"), ("RB", "Filter"), ("Y", "Check again"), ("B", "Home") };

    protected override string? DefaultFocusKey => FirstRowKey();

    string? FirstRowKey()
    {
        var g = Visible().FirstOrDefault();
        return g == null ? "filter:" + _filter : RowKey(g);
    }

    static string RowKey(GameEntry g) => $"game:{g.Store}:{g.Id}";

    IEnumerable<GameEntry> Visible() =>
        (State.Last?.Games ?? new List<GameEntry>()).Where(g => Filters[_filter].match(g.Verdict));

    protected override Control Build()
    {
        var last = State.Last!;
        var games = last.Games;

        var head = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(Ui.Title("Your games"));
        int free = games.Count(g => Filters[1].match(g.Verdict)), needs = games.Count(g => Filters[2].match(g.Verdict));
        head.Children.Add(Ui.Body($"{games.Count} games: {free} DRM-free or probably, {needs} need their launcher, {games.Count - free - needs} unknown.", Ui.Muted, 20));

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < Filters.Length; i++)
        {
            var idx = i;
            var n = games.Count(g => Filters[idx].match(g.Verdict));
            tabs.Children.Add(new Tile($"{Filters[i].name} ({n})", null, () => SetFilter(idx), 20)
            {
                Key = "filter:" + i, IsSelected = i == _filter, Padding = new Thickness(18, 8),
            });
        }
        tabs.Children.Add(new Tile("Check again", null, CheckAgain, 20) { Padding = new Thickness(18, 8), Margin = new Thickness(30, 0, 0, 0) });
        head.Children.Add(tabs);

        var list = new StackPanel { Spacing = 8 };
        foreach (var n in last.Notes)
            list.Children.Add(Ui.Small(n.Text, n.IsWarning ? Ui.Warning : Ui.Muted));
        var visible = Visible().ToList();
        if (visible.Count == 0) list.Children.Add(Ui.Body("No games here.", Ui.Muted));
        foreach (var g in visible) list.Children.Add(Row(g));
        if (last.CsvPath != null) list.Children.Add(Ui.Small($"The full list is saved as {last.CsvPath} (opens in Excel)."));

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(Ui.Scroll(list));
        return root;
    }

    Tile Row(GameEntry g)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("250,*,Auto"), ColumnSpacing = 18 };
        grid.Children.Add(Ui.Chip(Labels.Verdict(g.Verdict, g.Store), Ui.VerdictBrush(g.Verdict), 236));
        var name = new TextBlock
        {
            Text = g.Name, FontSize = 22, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        var where = Ui.Small(Labels.StoreName(g.Store) + (g.Installed ? "" : " \u00B7 not installed"));
        where.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(where, 2);
        grid.Children.Add(where);
        return new Tile(grid, RowKey(g), () => Shell.Push(new DetailsScreen(g))) { Padding = new Thickness(12, 8) };
    }

    void SetFilter(int i)
    {
        _filter = (i + Filters.Length) % Filters.Length;
        Content = null;
        EnsureBuilt();
        Shell.FocusLater(this, FirstRowKey());
    }

    void CheckAgain() => Shell.Replace(new ProgressScreen());

    public override bool Handle(Cmd c)
    {
        switch (c)
        {
            case Cmd.PrevTab: SetFilter(_filter - 1); return true;
            case Cmd.NextTab: SetFilter(_filter + 1); return true;
            case Cmd.Y: CheckAgain(); return true;
            case Cmd.Back: Shell.Home(); return true;
            default: return false;
        }
    }
}

public sealed class DetailsScreen : Screen
{
    readonly GameEntry _g;

    public DetailsScreen(GameEntry g) => _g = g;

    protected override IEnumerable<(string, string)> Hints => new[] { ("B", "Back") };

    protected override Control Build()
    {
        var g = _g;
        var store = Labels.StoreName(g.Store);
        var s = new StackPanel { Spacing = 14 };
        s.Children.Add(Ui.Title(g.Name));
        s.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 16,
            Children =
            {
                Ui.Chip(Labels.Verdict(g.Verdict, g.Store), Ui.VerdictBrush(g.Verdict)),
                Ui.Body($"{store} \u00B7 {(g.Installed ? "installed" : "not installed")}", Ui.Muted, 20),
            },
        });
        s.Children.Add(Ui.Body(Advice(g, store)));

        void Line(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            s.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children = { Ui.Small(label), Ui.Body(value, Ui.Text, 20) },
            });
        }
        Line("What the files show", g.Evidence);
        Line("PCGamingWiki", g.WikiDrm);
        Line("Steam store", g.StoreDrm);
        Line("Folder", g.Folder ?? "");
        s.Children.Add(new Tile("Back", null, () => Shell.Pop()) { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220 });
        return Ui.Scroll(s);
    }

    static string Advice(GameEntry g, string store) => g.Verdict switch
    {
        Verdict.DrmFree => $"PCGamingWiki says this copy runs without {store}. You can back up the game's folder and play it without the launcher.",
        Verdict.ProbablyDrmFree => $"No sign of {store}'s DRM in the game's files. To be sure: close {store}, then start the game's .exe from its folder.",
        Verdict.MaybeNeedsLauncher => "The game includes Epic Online Services. Many games only use it for online features. Test it: close the Epic launcher and start the game's .exe.",
        Verdict.ProbablyNeedsLauncher => $"The game uses {store}'s own library, so it most likely won't start without {store}. Some still do: test it with {store} closed.",
        Verdict.NeedsLauncher => $"Needs {store} or other DRM to run, according to PCGamingWiki or the Steam store.",
        Verdict.Locked => "The game's program is wrapped in Steam's DRM. It won't run without Steam.",
        _ => g.Installed
            ? "Couldn't tell from the files, and nobody has recorded it on PCGamingWiki yet."
            : "Not installed, and nobody has recorded it on PCGamingWiki yet. Install it to let the app check its files.",
    };
}

// ======================================================================
// Settings and updates
// ======================================================================

public sealed class SettingsScreen : Screen
{
    static string TrailersNote()
    {
        var t = SavedTrailers.Load();
        var what = t.Clips.Count == 0
            ? "No TrailerSaver trailers found on this PC."
            : $"{t.Clips.Count} TrailerSaver trailers found (Steam {t.CountFor(Store.Steam)}, Epic {t.CountFor(Store.Epic)}, Amazon {t.CountFor(Store.Amazon)}).";
        return "Plays your saved TrailerSaver trailers behind the progress bar, matched to each game's store. Nothing is downloaded. " + what;
    }

    protected override Control Build()
    {
        var st = State.Settings;
        void Save() => st.Save();
        var s = new StackPanel { Spacing = 12 };
        s.Children.Add(Ui.Title("Settings"));
        s.Children.Add(new ToggleTile("Steam games", null, st.Steam, v => { st.Steam = v; Save(); }));
        s.Children.Add(new ToggleTile("Epic games", "Installed games only: Epic has no public list of owned games.", st.Epic, v => { st.Epic = v; Save(); }));
        s.Children.Add(new ToggleTile("Amazon games", "Installed games only: Amazon has no public list of owned games.", st.Amazon, v => { st.Amazon = v; Save(); }));
        s.Children.Add(new ToggleTile("Installed games only", "Skip Steam games you own but haven't installed.", st.InstalledOnly, v => { st.InstalledOnly = v; Save(); }));
        s.Children.Add(new ToggleTile("Offline", "No internet: only the files of installed games are checked.", st.Offline, v => { st.Offline = v; Save(); }));
        s.Children.Add(new ToggleTile("Trailers while checking", TrailersNote(), st.Trailers, v => { st.Trailers = v; Save(); }));
        s.Children.Add(new Tile("Forget saved Steam login", SavedLogin.Load() != null ? "A login is saved on this PC (encrypted)." : "Nothing saved.", () =>
        {
            var had = SavedLogin.Forget();
            if (State.Steam?.FromSaved == true) { State.Steam = null; State.OwnedCount = null; }
            Shell.Push(new MessageScreen(had ? "Forgotten" : "Nothing to forget",
                had ? "The saved Steam login was removed from this PC." : "There was no saved Steam login.",
                "OK", () => { Shell.Pop(); Rebuild(); }));
        }));
        var build = Updater.CurrentBuild;
        s.Children.Add(new Tile("Check for updates", build > 0 ? $"You have version {build}." : "Local build: updates are off.", () =>
        {
            if (!Updater.CanUpdate)
            {
                Shell.Push(new MessageScreen("Updates are off", "This copy wasn't downloaded from GitHub, so it can't update itself.", "OK", () => Shell.Pop()));
                return;
            }
            Shell.Push(new BusyScreen("Checking for updates...", async () =>
            {
                try
                {
                    var info = await Updater.NewerAsync(State.Http);
                    State.Update = info;
                    if (info != null) Shell.Replace(new UpdateScreen(info));
                    else Shell.Replace(new MessageScreen("Up to date", $"You have the latest version ({build}).", "OK", () => Shell.Pop()));
                }
                catch (Exception e)
                {
                    Shell.Replace(new MessageScreen("Couldn't check", e.Message, "OK", () => Shell.Pop()));
                }
            }));
        }));
        return Ui.Scroll(s);
    }
}

public sealed class UpdateScreen : Screen
{
    readonly Updater.Info _info;
    readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 14, IsVisible = false };
    readonly TextBlock _status = Ui.Body("", Ui.Muted);
    bool _busy;

    public UpdateScreen(Updater.Info info) => _info = info;

    protected override Control Build()
    {
        var s = new StackPanel { Spacing = 18, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        s.Children.Add(Ui.Title($"Update to version {_info.Build}"));
        s.Children.Add(Ui.Body($"You have version {Updater.CurrentBuild}. The app downloads the new version from GitHub, checks it isn't damaged, and restarts.", Ui.Muted));
        s.Children.Add(_bar);
        s.Children.Add(_status);
        s.Children.Add(new Tile("Update now", null, () => _ = InstallAsync()));
        s.Children.Add(new Tile("Not now", null, () => { if (!_busy) Shell.Pop(); }));
        return s;
    }

    public override bool Handle(Cmd c) => _busy && c == Cmd.Back;

    async Task InstallAsync()
    {
        if (_busy) return;
        _busy = true;
        _bar.IsVisible = true;
        _status.Text = "Downloading...";
        try
        {
            await Updater.InstallAsync(State.Http, _info, new Progress<double>(p => _bar.Value = p));
            _status.Text = "Restarting...";
            Updater.Start(new[] { "--gui", "--no-update" });
            GuiApp.Quit();
        }
        catch (Exception e)
        {
            _busy = false;
            Shell.Replace(new MessageScreen("Couldn't update", e.Message + " This version keeps working.", "OK", () => Shell.Pop()));
        }
    }
}
