using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using QRCoder;

namespace SteamDrmCheck.Gui;

/// <summary>Colours and text styles. Everything is laid out on a 1280×800 stage that scales to the screen.</summary>
public static class Ui
{
    public const double StageWidth = 1280, StageHeight = 800;

    public static readonly IBrush Background = Brush("#0b0f14");
    public static readonly IBrush TileBg = Brush("#18202a");
    public static readonly IBrush TileFocusBg = Brush("#24324a");
    public static readonly IBrush Accent = Brush("#4cc2ff");
    public static readonly IBrush Text = Brushes.White;
    public static readonly IBrush Muted = Brush("#9aa7b4");
    public static readonly IBrush Warning = Brush("#ffcc4d");
    public static readonly IBrush Selected = Brush("#3a4f6b");

    public static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    public static IBrush VerdictBrush(Verdict v) => v switch
    {
        Verdict.DrmFree => Brush("#2e9e4f"),
        Verdict.ProbablyDrmFree => Brush("#5f9e3a"),
        Verdict.MaybeNeedsLauncher => Brush("#b08a1e"),
        Verdict.ProbablyNeedsLauncher => Brush("#c0662a"),
        Verdict.NeedsLauncher => Brush("#c24a2e"),
        Verdict.Locked => Brush("#b3262e"),
        _ => Brush("#4d5866"),
    };

    /// <summary>Vertical scrolling (controller focus, touch swipe, mouse wheel), clear of the scroll bar.</summary>
    public static ScrollViewer Scroll(Control content)
    {
        content.Margin = new Thickness(0, 0, 18, 0);
        return new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    public static TextBlock Title(string text) => new()
    {
        Text = text, FontSize = 40, FontWeight = FontWeight.Bold, Foreground = Text, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Body(string text, IBrush? color = null, double size = 22) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Text, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Small(string text, IBrush? color = null) => Body(text, color ?? Muted, 18);

    public static Border Chip(string text, IBrush bg, double width = double.NaN) => new()
    {
        Background = bg,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 6),
        Width = width,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis },
    };

    static Avalonia.Media.Imaging.Bitmap? _logo;

    /// <summary>The app logo (open padlock with a D-pad).</summary>
    public static Image? Logo(double size)
    {
        try
        {
            if (_logo == null)
            {
                using var s = typeof(Ui).Assembly.GetManifestResourceStream("logo.png");
                if (s == null) return null;
                _logo = new Avalonia.Media.Imaging.Bitmap(s);
            }
            return new Image { Source = _logo, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        }
        catch (Exception) { return null; }
    }

    /// <summary>Platform colours: Steam blue, Epic red, GOG purple, Amazon orange.</summary>
    public static IBrush StoreBrush(Store s) => s switch
    {
        Store.Steam => Brush("#1f6fd1"),
        Store.Epic => Brush("#d32f2f"),
        Store.Gog => Brush("#8e44c9"),
        _ => Brush("#e8850c"),
    };

    /// <summary>Small coloured platform tag (Steam, Epic, GOG, Amazon).</summary>
    public static Border StoreTag(Store s, double width = 96)
    {
        var tag = Chip(Labels.StoreName(s), StoreBrush(s), width);
        tag.Padding = new Thickness(8, 4);
        if (tag.Child is TextBlock t) { t.FontSize = 16; t.HorizontalAlignment = HorizontalAlignment.Center; }
        return tag;
    }

    /// <summary>Controller hints, e.g. (A) Select  (B) Back.</summary>
    public static Control HintBar(IEnumerable<(string button, string label)> hints)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 28, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (button, label) in hints)
        {
            var color = button switch
            {
                "A" => Brush("#3cb043"),
                "B" => Brush("#e53935"),
                "X" => Brush("#1e88e5"),
                "Y" => Brush("#d4b106"),
                _ => Brush("#56606c"),
            };
            var round = button.Length == 1;
            row.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new Border
                    {
                        Background = color,
                        CornerRadius = new CornerRadius(round ? 15 : 8),
                        MinWidth = 30, Height = 30, Padding = new Thickness(round ? 0 : 8, 0),
                        Child = new TextBlock
                        {
                            Text = button, FontSize = 16, FontWeight = FontWeight.Bold, Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                    new TextBlock { Text = label, FontSize = 18, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }
        return row;
    }
}

/// <summary>
/// A big focusable button for controller, touch and mouse. Directional focus moves between
/// tiles (see Shell); A / Enter / tap activates.
/// </summary>
public class Tile : Border
{
    public string Key { get; set; }
    public event Action? Activated;
    bool _selected;

    public Tile(string title, string? subtitle = null, Action? onActivate = null, double titleSize = 26)
    {
        Key = title;
        Focusable = true;
        Background = Ui.TileBg;
        BorderBrush = Brushes.Transparent;
        BorderThickness = new Thickness(4);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(22, 14);
        var stack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = title, FontSize = titleSize, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(subtitle)) stack.Children.Add(Ui.Small(subtitle));
        Child = stack;
        if (onActivate != null) Activated += onActivate;
        Hook();
    }

    /// <summary>A tile with custom content.</summary>
    public Tile(Control content, string key, Action? onActivate = null)
    {
        Key = key;
        Focusable = true;
        Background = Ui.TileBg;
        BorderBrush = Brushes.Transparent;
        BorderThickness = new Thickness(4);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(18, 10);
        Child = content;
        if (onActivate != null) Activated += onActivate;
        Hook();
    }

    void Hook()
    {
        FocusAdorner = null; // our own accent border shows focus
        GotFocus += (_, _) => { Paint(); this.BringIntoView(); };
        LostFocus += (_, _) => Paint();
        Tapped += (_, e) =>
        {
            Focus(NavigationMethod.Pointer);
            e.Handled = true;
            Activate();
        };
    }

    /// <summary>"Selected" look (e.g. the current filter tab), separate from focus.</summary>
    public bool IsSelected
    {
        get => _selected;
        set { _selected = value; Paint(); }
    }

    void Paint()
    {
        BorderBrush = IsFocused ? Ui.Accent : Brushes.Transparent;
        Background = IsFocused ? Ui.TileFocusBg : _selected ? Ui.Selected : Ui.TileBg;
    }

    public virtual void Activate() => Activated?.Invoke();
}

/// <summary>An on/off setting.</summary>
public sealed class ToggleTile : Tile
{
    readonly Border _pill;
    readonly TextBlock _pillText;
    readonly Action<bool> _changed;
    bool _on;

    public ToggleTile(string title, string? subtitle, bool on, Action<bool> changed)
        : base(MakeContent(title, subtitle, out var pill, out var pillText), title)
    {
        _pill = pill;
        _pillText = pillText;
        _changed = changed;
        _on = on;
        Show();
    }

    static Control MakeContent(string title, string? subtitle, out Border pill, out TextBlock pillText)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(subtitle)) text.Children.Add(Ui.Small(subtitle));
        pillText = new TextBlock { FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
        pill = new Border
        {
            Width = 76, Padding = new Thickness(0, 6), CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Child = pillText,
        };
        Grid.SetColumn(pill, 1);
        grid.Children.Add(text);
        grid.Children.Add(pill);
        return grid;
    }

    public bool IsOn => _on;

    void Show()
    {
        _pillText.Text = _on ? "ON" : "OFF";
        _pill.Background = _on ? Ui.Brush("#2e9e4f") : Ui.Brush("#4d5866");
    }

    public override void Activate()
    {
        _on = !_on;
        Show();
        _changed(_on);
    }
}

/// <summary>Draws a QR code: black modules on white, with its quiet zone.</summary>
public sealed class QrView : Control
{
    readonly bool[,] _modules;
    readonly int _n;

    public QrView(string text, double size)
    {
        Width = Height = size;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.L);
        var m = data.ModuleMatrix;
        _n = m.Count;
        _modules = new bool[_n, _n];
        for (int y = 0; y < _n; y++)
            for (int x = 0; x < _n; x++)
                _modules[x, y] = m[y][x];
    }

    public override void Render(DrawingContext ctx)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, size, size));
        var cell = size / _n;
        for (int y = 0; y < _n; y++)
            for (int x = 0; x < _n; x++)
                if (_modules[x, y])
                    ctx.DrawRectangle(Brushes.Black, null, new Rect(x * cell, y * cell, cell + 0.6, cell + 0.6));
    }
}
