using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SteamDrmCheck.Gui;

/// <summary>Shows an <see cref="MpvPlayer"/>'s pictures, filling the control (cropped, like UniformToFill).</summary>
internal sealed class VideoView : Control
{
    readonly MpvPlayer _player;
    WriteableBitmap? _bitmap;
    int _pending;

    public VideoView(MpvPlayer player)
    {
        _player = player;
        _player.FrameReady += () =>
        {
            if (Interlocked.Exchange(ref _pending, 1) == 0)
                Dispatcher.UIThread.Post(Present, DispatcherPriority.Render);
        };
    }

    void Present()
    {
        Interlocked.Exchange(ref _pending, 0);
        if (!_player.HasFrame) return;
        _bitmap ??= new WriteableBitmap(new PixelSize(_player.Width, _player.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var fb = _bitmap.Lock())
            _player.CopyFrame(fb.Address, fb.RowBytes);
        InvalidateVisual();
    }

    public void Clear()
    {
        _bitmap = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap == null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        double sw = _bitmap.PixelSize.Width, sh = _bitmap.PixelSize.Height;
        double scale = Math.Max(Bounds.Width / sw, Bounds.Height / sh);
        double cw = Bounds.Width / scale, ch = Bounds.Height / scale;
        var src = new Rect((sw - cw) / 2, (sh - ch) / 2, cw, ch);
        context.DrawImage(_bitmap, src, new Rect(Bounds.Size));
    }
}

/// <summary>
/// Saved TrailerSaver trailers of one store playing behind a check, muted. When a trailer
/// ends, the next is the game being checked (if TrailerSaver saved its trailer) or a
/// shuffled one from the same store.
/// </summary>
internal sealed class TrailerBackdrop : IDisposable
{
    readonly SavedTrailers _trailers;
    readonly Store _store;
    readonly MpvPlayer _player;
    readonly VideoView _view;
    readonly TextBlock _caption = Ui.Small("");
    readonly HashSet<SavedClip> _bad = new();
    SavedClip? _clip;
    GameEntry? _game;
    bool _disposed, _paused;

    public Control View { get; }

    /// <summary>Null if trailers are off, there are none for this store, or the player can't run here.</summary>
    public static TrailerBackdrop? TryCreate(Settings settings, Store store, SavedTrailers? trailers = null)
    {
        if (!settings.Trailers) return null;
        trailers ??= SavedTrailers.Load();
        if (trailers.CountFor(store) == 0) return null;
        var player = MpvPlayer.TryCreate();
        return player == null ? null : new TrailerBackdrop(trailers, store, player);
    }

    TrailerBackdrop(SavedTrailers trailers, Store store, MpvPlayer player)
    {
        _trailers = trailers;
        _store = store;
        _player = player;
        _view = new VideoView(player) { Opacity = 0 };
        _player.Ended += ok => Dispatcher.UIThread.Post(() => OnEnded(ok));

        _caption.Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
        _caption.HorizontalAlignment = HorizontalAlignment.Left;
        _caption.VerticalAlignment = VerticalAlignment.Bottom;
        _caption.Margin = new Thickness(56, 0, 0, 36);

        var shade = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(225, 11, 14, 19), 0),
                    new GradientStop(Color.FromArgb(150, 11, 14, 19), 0.7),
                    new GradientStop(Color.FromArgb(110, 11, 14, 19), 1),
                },
            },
        };
        var panel = new Panel { ClipToBounds = true };
        panel.Children.Add(_view);
        panel.Children.Add(shade);
        panel.Children.Add(_caption);
        View = panel;
        PlayNext();
    }

    public string? NowShowing => _clip?.Title;

    /// <summary>The check moved on to <paramref name="g"/> (its trailer plays next).</summary>
    public void OnGame(GameEntry g)
    {
        if (_disposed) return;
        _game = g;
        if (_clip == null) PlayNext();
    }

    public void SetPaused(bool paused)
    {
        if (_disposed || paused == _paused) return;
        _paused = paused;
        _player.SetPaused(paused);
    }

    void OnEnded(bool ok)
    {
        if (_disposed) return;
        if (!ok && _clip != null) _bad.Add(_clip);
        PlayNext();
    }

    void PlayNext()
    {
        SavedClip? next = null;
        for (int i = 0; i < 4 && (next == null || _bad.Contains(next)); i++)
            next = _trailers.Pick(_store, _game, _clip);
        if (next == null || _bad.Contains(next))
        {
            if (_clip != null) _player.Stop();
            _clip = null;
            _view.Opacity = 0;
            _view.Clear();
            _caption.Text = "";
            return;
        }
        _clip = next;
        _player.Play(next.Video);
        if (_paused) _player.SetPaused(true);
        _view.Opacity = 1;
        _caption.Text = string.IsNullOrEmpty(next.Title) ? "" : "Trailer: " + next.Title;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _player.Dispose();
    }
}
