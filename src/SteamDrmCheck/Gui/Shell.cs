using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SteamDrmCheck.Gui;

/// <summary>Everything the user can do, from controller, keyboard, touch or mouse.</summary>
public enum Cmd { Up, Down, Left, Right, Accept, Back, X, Y, PrevTab, NextTab, Menu }

/// <summary>One full-screen page. Screens build their content in Build() and can rebuild it.</summary>
public abstract class Screen : UserControl
{
    public Shell Shell { get; internal set; } = null!;
    protected AppState State => Shell.State;
    internal string? SavedFocusKey;

    /// <summary>Controller hints shown at the bottom.</summary>
    protected virtual IEnumerable<(string, string)> Hints => new[] { ("A", "Select"), ("B", "Back") };

    protected abstract Control Build();

    /// <summary>Key of the tile focused when the screen opens (default: the first tile).</summary>
    protected virtual string? DefaultFocusKey => null;

    internal void EnsureBuilt()
    {
        if (Content == null) Content = Layout();
    }

    /// <summary>Rebuilds the content, keeping focus on the same tile if it still exists.</summary>
    public void Rebuild()
    {
        var key = Shell.FocusedTile?.Key;
        Content = Layout();
        Shell.FocusLater(this, key);
    }

    /// <summary>Optional full-bleed layer behind the screen's content (e.g. trailers).</summary>
    protected virtual Control? Backdrop => null;

    /// <summary>Drawn over the screen below it (side menus).</summary>
    protected internal virtual bool IsOverlay => false;

    /// <summary>Build() fills the whole stage itself (no margins or hint bar added).</summary>
    protected virtual bool FullBleed => false;

    Control Layout()
    {
        if (FullBleed) return Build();
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(56, 44, 56, 28) };
        var body = Build();
        var hints = Ui.HintBar(Hints);
        hints.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(hints, 1);
        grid.Children.Add(body);
        grid.Children.Add(hints);
        if (Backdrop is not { } back) return grid;
        if (back.Parent is Panel old) old.Children.Remove(back);
        var layers = new Panel();
        layers.Children.Add(back);
        layers.Children.Add(grid);
        return layers;
    }

    public virtual void Shown() { }

    /// <summary>The screen is gone for good (popped or replaced): stop its work.</summary>
    public virtual void Closed() { }

    /// <summary>Screen-specific handling; return true if handled.</summary>
    public virtual bool Handle(Cmd c) => false;

    /// <summary>Typed text (keyboard users on the keypad screens).</summary>
    public virtual void OnText(string text) { }

    internal string? InitialFocusKey => SavedFocusKey ?? DefaultFocusKey;
}

/// <summary>The window: a 1280×800 stage scaled to the screen, a stack of screens, and input routing.</summary>
public sealed class Shell : Window
{
    readonly Panel _stage = new() { Width = Ui.StageWidth, Height = Ui.StageHeight, Background = Ui.Background };
    readonly Stack<Screen> _stack = new();
    GamepadInput? _pad;

    public AppState State { get; }
    public Screen Current => _stack.Peek();

    public Shell(AppState state)
    {
        State = state;
        Title = "Steam DRM Check";
        using (var icon = typeof(Shell).Assembly.GetManifestResourceStream("app.ico"))
            if (icon != null) Icon = new WindowIcon(icon);
        Background = Ui.Background;
        Width = Ui.StageWidth;
        Height = Ui.StageHeight;
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = _stage };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => { if (e.Text is { Length: > 0 } t) Current.OnText(t); }, RoutingStrategies.Tunnel);
    }

    /// <summary>Starts reading Xbox controllers (Windows only).</summary>
    public void StartGamepad()
    {
        _pad = new GamepadInput(() => IsActive);
        _pad.Command += Command;
        _pad.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _pad?.Dispose();
        foreach (var s in _stack) s.Closed();
        base.OnClosed(e);
    }

    // ---------- navigation between screens ----------

    public void Push(Screen s)
    {
        if (_stack.Count > 0) Current.SavedFocusKey = FocusedTile?.Key;
        _stack.Push(s);
        Show(s);
    }

    public void Replace(Screen s)
    {
        if (_stack.Count > 0) _stack.Pop().Closed();
        _stack.Push(s);
        Show(s);
    }

    public void Pop()
    {
        if (_stack.Count <= 1) return;
        _stack.Pop().Closed();
        Show(Current);
    }

    /// <summary>Back to the first screen.</summary>
    public void Home()
    {
        while (_stack.Count > 1) _stack.Pop().Closed();
        Show(Current);
    }

    void Show(Screen s)
    {
        s.Shell = this;
        s.EnsureBuilt();
        _stage.Children.Clear();
        if (s.IsOverlay && _stack.Count > 1 && _stack.ElementAt(1) is { } below)
        {
            below.EnsureBuilt();
            _stage.Children.Add(below);
        }
        _stage.Children.Add(s);
        s.Shown();
        FocusLater(s, s.InitialFocusKey);
    }

    // ---------- focus ----------

    public Tile? FocusedTile =>
        (FocusManager?.GetFocusedElement() as Visual)?.GetSelfAndVisualAncestors().OfType<Tile>().FirstOrDefault();

    public void FocusLater(Screen s, string? key) =>
        Dispatcher.UIThread.Post(() => { if (_stack.Count > 0 && Current == s) FocusTile(s, key); }, DispatcherPriority.Loaded);

    public static IEnumerable<Tile> Tiles(Visual root) =>
        root.GetVisualDescendants().OfType<Tile>().Where(t => t.IsEffectivelyVisible && t.IsEffectivelyEnabled);

    public void FocusTile(Screen s, string? key)
    {
        var tiles = Tiles(s).ToList();
        var t = (key != null ? tiles.FirstOrDefault(x => x.Key == key) : null) ?? tiles.FirstOrDefault();
        t?.Focus(NavigationMethod.Directional);
    }

    /// <summary>Moves focus to the nearest tile in that direction (by position on screen).</summary>
    public void MoveFocus(Cmd dir)
    {
        var tiles = Tiles(Current).ToList();
        var cur = FocusedTile;
        if (cur == null || !tiles.Contains(cur))
        {
            FocusTile(Current, null);
            return;
        }
        var from = BoundsOf(cur);
        Tile? best = null;
        double bestScore = double.MaxValue;
        foreach (var t in tiles)
        {
            if (t == cur) continue;
            var r = BoundsOf(t);
            double gap, offset;
            switch (dir)
            {
                case Cmd.Down:
                    if (r.Center.Y <= from.Center.Y + 1) continue;
                    gap = Math.Max(0, r.Top - from.Bottom);
                    offset = Offset(from.Left, from.Right, r.Left, r.Right);
                    break;
                case Cmd.Up:
                    if (r.Center.Y >= from.Center.Y - 1) continue;
                    gap = Math.Max(0, from.Top - r.Bottom);
                    offset = Offset(from.Left, from.Right, r.Left, r.Right);
                    break;
                case Cmd.Right:
                    if (r.Center.X <= from.Center.X + 1) continue;
                    gap = Math.Max(0, r.Left - from.Right);
                    offset = Offset(from.Top, from.Bottom, r.Top, r.Bottom);
                    break;
                case Cmd.Left:
                    if (r.Center.X >= from.Center.X - 1) continue;
                    gap = Math.Max(0, from.Left - r.Right);
                    offset = Offset(from.Top, from.Bottom, r.Top, r.Bottom);
                    break;
                default:
                    return;
            }
            var score = gap + offset * 3;
            if (score < bestScore) { bestScore = score; best = t; }
        }
        best?.Focus(NavigationMethod.Directional);
    }

    /// <summary>0 when the ranges overlap, else the distance between them.</summary>
    static double Offset(double a1, double a2, double b1, double b2) =>
        b2 < a1 ? a1 - b2 : b1 > a2 ? b1 - a2 : 0;

    Rect BoundsOf(Visual v)
    {
        var p = v.TranslatePoint(new Point(0, 0), _stage) ?? new Point(0, 0);
        return new Rect(p, v.Bounds.Size);
    }

    // ---------- input ----------

    public void Command(Cmd c)
    {
        if (_stack.Count == 0) return;
        if (Current.Handle(c)) return;
        switch (c)
        {
            case Cmd.Up: case Cmd.Down: case Cmd.Left: case Cmd.Right:
                MoveFocus(c);
                break;
            case Cmd.Accept:
                FocusedTile?.Activate();
                break;
            case Cmd.Back:
                Pop();
                break;
        }
    }

    void OnKeyDown(object? sender, KeyEventArgs e)
    {
        Cmd? c = e.Key switch
        {
            Key.Up => Cmd.Up,
            Key.Down => Cmd.Down,
            Key.Left => Cmd.Left,
            Key.Right => Cmd.Right,
            Key.Tab => (e.KeyModifiers & KeyModifiers.Shift) != 0 ? Cmd.Up : Cmd.Down,
            Key.Enter or Key.Space => Cmd.Accept,
            Key.Escape or Key.BrowserBack => Cmd.Back,
            Key.Back or Key.Delete => Cmd.X,
            Key.PageUp => Cmd.PrevTab,
            Key.PageDown => Cmd.NextTab,
            Key.Apps or Key.F10 => Cmd.Menu,
            _ => null,
        };
        if (c == null) return;
        e.Handled = true;
        Command(c.Value);
    }
}

/// <summary>
/// Reads Xbox-style controllers through XInput (Windows). D-pad / left stick move, A select,
/// B back, X / Y screen actions, LB / RB switch tabs. Directions repeat while held.
/// Buttons already held when the app starts (the A press that launched it) are ignored.
/// </summary>
public sealed class GamepadInput : IDisposable
{
    const ushort Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008,
        MenuButton = 0x0010, LB = 0x0100, RB = 0x0200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;
    const short StickOn = 16000, StickOff = 9000;

    public event Action<Cmd>? Command;
    readonly Func<bool> _active;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    ushort _prev;
    bool _first = true, _broken;
    ushort _stick; // stick as virtual d-pad, with hysteresis
    ushort _heldDir;
    DateTime _heldSince, _lastRepeat;

    public GamepadInput(Func<bool> isActive)
    {
        _active = isActive;
        _timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        if (OperatingSystem.IsWindows()) _timer.Start();
    }

    public void Dispose() => _timer.Stop();

    [StructLayout(LayoutKind.Sequential)]
    struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    static extern int GetState14(int user, out XInputState state);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    static extern int GetState910(int user, out XInputState state);

    static bool _use910;

    static bool TryGet(int user, out XInputState s)
    {
        if (!_use910)
        {
            try { return GetState14(user, out s) == 0; }
            catch (DllNotFoundException) { _use910 = true; }
            catch (EntryPointNotFoundException) { _use910 = true; }
        }
        return GetState910(user, out s) == 0;
    }

    void Tick()
    {
        if (_broken) return;
        ushort buttons = 0;
        short lx = 0, ly = 0;
        try
        {
            for (int i = 0; i < 4; i++)
            {
                if (!TryGet(i, out var s)) continue;
                buttons |= s.Gamepad.Buttons;
                if (Math.Abs((int)s.Gamepad.ThumbLX) > Math.Abs((int)lx)) lx = s.Gamepad.ThumbLX;
                if (Math.Abs((int)s.Gamepad.ThumbLY) > Math.Abs((int)ly)) ly = s.Gamepad.ThumbLY;
            }
        }
        catch (Exception)
        {
            _broken = true; // no XInput on this system
            return;
        }

        _stick = StickBits(_stick, lx, ly);
        var now = (ushort)(buttons | _stick);
        if (_first) { _prev = now; _first = false; return; }
        if (!_active()) { _prev = now; return; }

        var pressed = (ushort)(now & ~_prev);
        _prev = now;
        Fire(pressed, A, Cmd.Accept);
        Fire(pressed, B, Cmd.Back);
        Fire(pressed, X, Cmd.X);
        Fire(pressed, Y, Cmd.Y);
        Fire(pressed, LB, Cmd.PrevTab);
        Fire(pressed, RB, Cmd.NextTab);
        Fire(pressed, MenuButton, Cmd.Menu);

        // Directions: on press, then repeat while held.
        var dirs = (ushort)(now & (Up | Down | Left | Right));
        var t = DateTime.UtcNow;
        var newDir = (ushort)(pressed & (Up | Down | Left | Right));
        if (newDir != 0)
        {
            _heldDir = Lowest(newDir);
            _heldSince = _lastRepeat = t;
            FireDir(_heldDir);
        }
        else if (_heldDir != 0 && (dirs & _heldDir) != 0)
        {
            if (t - _heldSince > TimeSpan.FromMilliseconds(400) && t - _lastRepeat > TimeSpan.FromMilliseconds(110))
            {
                _lastRepeat = t;
                FireDir(_heldDir);
            }
        }
        else _heldDir = 0;
    }

    static ushort Lowest(ushort bits) => (ushort)(bits & -bits);

    static ushort StickBits(ushort prev, short x, short y)
    {
        ushort b = 0;
        bool Held(ushort bit, int v) => v > ((prev & bit) != 0 ? StickOff : StickOn);
        if (Held(Up, y)) b |= Up;
        if (Held(Down, -y)) b |= Down;
        if (Held(Right, x)) b |= Right;
        if (Held(Left, -x)) b |= Left;
        // Diagonals: keep only the stronger axis so lists don't jump sideways.
        if ((b & (Up | Down)) != 0 && (b & (Left | Right)) != 0)
            b &= Math.Abs((int)y) >= Math.Abs((int)x) ? (ushort)(Up | Down) : (ushort)(Left | Right);
        return b;
    }

    void Fire(ushort pressed, ushort bit, Cmd c)
    {
        if ((pressed & bit) != 0) Command?.Invoke(c);
    }

    void FireDir(ushort dir) => Command?.Invoke(dir switch
    {
        Up => Cmd.Up,
        Down => Cmd.Down,
        Left => Cmd.Left,
        _ => Cmd.Right,
    });
}
