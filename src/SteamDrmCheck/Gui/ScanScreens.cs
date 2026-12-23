using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SteamDrmCheck.Gui;

/// <summary>Which store to check (several can run at once).</summary>
public sealed class StoresScreen : Screen
{
    protected override Control Build()
    {
        var st = State.Settings;
        var stores = Enum.GetValues<Store>().Where(s => s switch
        {
            Store.Steam => st.Steam,
            Store.Epic => st.Epic,
            _ => st.Amazon,
        }).ToList();

        var s = new StackPanel { Spacing = 14 };
        s.Children.Add(Ui.Title("Check which games?"));
        s.Children.Add(Ui.Body("Each store is its own check, with its own trailers. You can run them at the same time, and leave them running while you do something else.", Ui.Muted, 20));
        if (stores.Count == 0)
            s.Children.Add(Ui.Body("No stores are turned on. Turn some on in Settings.", Ui.Warning));
        foreach (var store in stores)
        {
            var name = Labels.StoreName(store);
            s.Children.Add(new Tile($"{name} games", Status(store), () => Open(store)) { Key = "store:" + store });
        }
        if (stores.Count > 1)
            s.Children.Add(new Tile("All of them at once", string.Join(", ", stores.Select(Labels.StoreName)) + ", side by side.", () =>
            {
                foreach (var store in stores) State.Scans.Start(store);
                Shell.Home();
            }) { Key = "all" });
        return Ui.Scroll(s);
    }

    string Status(Store store)
    {
        if (State.Scans.Get(store) is { } a)
            return a.Status switch
            {
                ScanStatus.Preparing => "Starting now. Select to watch it.",
                ScanStatus.Running => $"Checking now: {a.Next} of {a.Total}. Select to watch it.",
                ScanStatus.Paused => $"Paused at {a.Next} of {a.Total}. Select to carry on.",
                _ => "Couldn't start last time. Select to try again.",
            };
        var extra = store == Store.Steam
            ? State.Settings.InstalledOnly || State.Steam == null ? " Installed games." : " Installed and not installed games."
            : " Installed games.";
        return State.Scans.LastDone(store) is { } d
            ? $"Last checked {d.Finished:g}: {d.Total} games. Select to check again.{extra}"
            : "Not checked yet." + extra;
    }

    void Open(Store store)
    {
        if (State.Scans.Get(store) is { Status: ScanStatus.Failed }) State.Scans.Dismiss(store);
        State.Scans.Start(store);
        Shell.Replace(new ScanScreen(store));
    }
}

/// <summary>
/// One store's check: progress, that store's trailers behind it, Pause/Resume.
/// B goes home and the check keeps running; cancelling is only in the side menu.
/// </summary>
public sealed class ScanScreen : Screen
{
    readonly Store _store;
    readonly SavedTrailers? _testTrailers;
    readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 14 };
    readonly TextBlock _count = Ui.Body("", Ui.Text, 26);
    readonly TextBlock _current = Ui.Body("", Ui.Muted);
    TrailerBackdrop? _backdrop;
    bool _backdropTried, _hooked, _leaving;
    Scan? _scan;

    public ScanScreen(Store store, SavedTrailers? trailers = null)
    {
        _store = store;
        _testTrailers = trailers;
    }

    public Store Store => _store;
    Scan? Scan => State.Scans.Get(_store);
    bool Paused => Scan?.Status == ScanStatus.Paused;

    internal TrailerBackdrop? Trailers => _backdrop;

    protected override IEnumerable<(string, string)> Hints =>
        new[] { ("Y", Paused ? "Resume" : "Pause"), ("≡", "Menu"), ("B", "Home") };

    protected override string? DefaultFocusKey => "pause";

    protected override Control? Backdrop
    {
        get
        {
            if (!_backdropTried)
            {
                _backdropTried = true;
                _backdrop = TrailerBackdrop.TryCreate(State.Settings, _store, _testTrailers);
            }
            return _backdrop?.View;
        }
    }

    protected override Control Build()
    {
        var name = Labels.StoreName(_store);
        foreach (var c in new Control[] { _bar, _count, _current })
            if (c.Parent is Panel old) old.Children.Remove(c);
        var s = new StackPanel { Spacing = 18, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Ui.Title($"Checking your {name} games"));
        s.Children.Add(_bar);
        s.Children.Add(_count);
        s.Children.Add(_current);
        if (Scan is { Offline: false })
            s.Children.Add(Ui.Small("The first check looks each game up online, a few seconds per game. Later checks reuse the answers and are much faster. Press B to do something else: the check keeps going."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(new Tile(Paused ? "Resume" : "Pause", null, TogglePause) { Key = "pause", MinWidth = 220 });
        buttons.Children.Add(new Tile("Menu", null, OpenMenu) { Key = "menu", MinWidth = 220 });
        buttons.Children.Add(new Tile("Home", null, () => Shell.Home()) { Key = "home", MinWidth = 220 });
        s.Children.Add(buttons);
        return s;
    }

    public override void Shown()
    {
        if (!_hooked)
        {
            _hooked = true;
            State.Scans.Changed += OnManagerChanged;
        }
        Hook();
        Refresh();
    }

    void Hook()
    {
        var scan = Scan;
        if (scan == _scan) return;
        if (_scan != null) _scan.Changed -= OnScanChanged;
        _scan = scan;
        if (_scan != null) _scan.Changed += OnScanChanged;
    }

    void OnScanChanged(Scan s)
    {
        if (Shell.Current == this || Shell.Current is SideMenuScreen) Refresh();
    }

    void OnManagerChanged()
    {
        Hook();
        if (Shell.Current == this) Refresh();
    }

    void Refresh()
    {
        if (_leaving) return;
        var scan = Scan;
        if (scan == null)
        {
            // Finished (or cancelled from elsewhere).
            if (Shell.Current != this) return;
            _leaving = true;
            if (State.Last != null && State.Scans.LastDone(_store) is { } done && done.Finished > DateTime.Now.AddMinutes(-1))
                Shell.Replace(new ResultsScreen());
            else Shell.Home();
            return;
        }
        switch (scan.Status)
        {
            case ScanStatus.Failed:
                if (Shell.Current != this) return;
                _leaving = true;
                Shell.Replace(new MessageScreen($"Couldn't check your {Labels.StoreName(_store)} games", scan.Error ?? "", "OK", () =>
                {
                    State.Scans.Dismiss(_store);
                    Shell.Home();
                }));
                return;
            case ScanStatus.Preparing:
                _bar.IsIndeterminate = true;
                _count.Text = "Finding your games...";
                _current.Text = "";
                break;
            default:
                _bar.IsIndeterminate = false;
                _bar.Value = scan.Total == 0 ? 0 : (double)scan.Next / scan.Total;
                _count.Text = scan.Status == ScanStatus.Paused
                    ? $"Paused: {scan.Next} of {scan.Total} checked"
                    : $"Game {Math.Min(scan.Next + 1, scan.Total)} of {scan.Total}";
                _current.Text = scan.Current is { } g ? g.Name : "";
                if (scan.Current is { } cur) _backdrop?.OnGame(cur);
                break;
        }
        _backdrop?.SetPaused(scan.Status == ScanStatus.Paused);
    }

    void TogglePause()
    {
        if (Scan is not { } scan) return;
        if (scan.Status == ScanStatus.Paused) scan.Resume();
        else scan.Pause();
        Rebuild();
    }

    void OpenMenu() => Shell.Push(new SideMenuScreen(this));

    internal void AfterMenu()
    {
        if (!_leaving && Shell.Current == this) Rebuild();
    }

    public override bool Handle(Cmd c)
    {
        switch (c)
        {
            case Cmd.Back: Shell.Home(); return true;
            case Cmd.Y: TogglePause(); return true;
            case Cmd.Menu: OpenMenu(); return true;
            default: return false;
        }
    }

    public override void Closed()
    {
        _leaving = true;
        State.Scans.Changed -= OnManagerChanged;
        if (_scan != null) _scan.Changed -= OnScanChanged;
        _backdrop?.Dispose();
    }
}

/// <summary>Side menu over a check: pause/resume, home, and the only way to cancel (with a confirmation).</summary>
public sealed class SideMenuScreen : Screen
{
    readonly ScanScreen _owner;

    public SideMenuScreen(ScanScreen owner) => _owner = owner;

    protected internal override bool IsOverlay => true;
    protected override bool FullBleed => true;

    Scan? Scan => State.Scans.Get(_owner.Store);

    protected override Control Build()
    {
        var name = Labels.StoreName(_owner.Store);
        var scan = Scan;
        var paused = scan?.Status == ScanStatus.Paused;

        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(Ui.Title($"{name} check"));
        if (scan != null)
            panel.Children.Add(Ui.Body(scan.Status == ScanStatus.Preparing ? "Finding your games..." : $"{scan.Next} of {scan.Total} games checked.", Ui.Muted, 20));
        panel.Children.Add(new Tile(paused ? "Resume" : "Pause", paused ? "Carry on from where it stopped." : "Stops after this game. Nothing is lost.", () =>
        {
            if (Scan is { } s) { if (s.Status == ScanStatus.Paused) s.Resume(); else s.Pause(); }
            Close();
        }) { Key = "pause" });
        panel.Children.Add(new Tile("Back to home", "The check keeps going.", () => Shell.Home()) { Key = "home" });
        panel.Children.Add(new Tile("Cancel check", "Throws away this check's progress.", AskCancel) { Key = "cancel" });
        panel.Children.Add(new Tile("Close menu", null, Close) { Key = "close" });

        var hints = Ui.HintBar(new[] { ("A", "Select"), ("B", "Close") });
        var side = new DockPanel { Margin = new Thickness(32, 44, 32, 28) };
        DockPanel.SetDock(hints, Dock.Bottom);
        side.Children.Add(hints);
        side.Children.Add(panel);

        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)) };
        shade.Tapped += (_, _) => Close();
        var sideBorder = new Border { Background = Ui.Brush("#121821"), Child = side, BoxShadow = BoxShadows.Parse("0 0 40 0 #000000") };
        Grid.SetColumn(sideBorder, 1);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,460") };
        grid.Children.Add(shade);
        grid.Children.Add(sideBorder);
        return grid;
    }

    void Close()
    {
        Shell.Pop();
        _owner.AfterMenu();
    }

    void AskCancel()
    {
        var name = Labels.StoreName(_owner.Store);
        var done = Scan?.Next ?? 0;
        Shell.Push(new AskScreen($"Cancel the {name} check?",
            $"{done} games are already checked. Cancelling throws that away, and the next {name} check starts from the beginning. " +
            "To stop for now without losing anything, choose Pause instead.",
            "Yes, cancel the check", "No, keep it", yes =>
            {
                if (yes)
                {
                    State.Scans.Cancel(_owner.Store);
                    Shell.Home();
                }
                else Shell.Pop();
            }) { SafeDefault = true });
    }

    public override bool Handle(Cmd c)
    {
        if (c is not (Cmd.Back or Cmd.Menu)) return false;
        Close();
        return true;
    }
}
