using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2ShipExport.Game;

/// <summary>The "Shift+Minus exports this ship" line shown for a few seconds on getting into a ship. UI thread, except Show.</summary>
internal sealed class HintOverlay
{
    private const double TopFraction = 0.14;   // of the window height

    private static string? _requested;         // the key to name, set by the scene thread

    private readonly HintFade _fade = new();
    private readonly TextBlock _key;
    private readonly Border _box;
    private double _last;

    /// <summary>Any thread: shows the hint, naming <paramref name="key"/>.</summary>
    public static void Show(string key) => Interlocked.Exchange(ref _requested, key);

    /// <summary>There is something to draw.</summary>
    public bool Active => _fade.Active || Volatile.Read(ref _requested) != null;

    public HintOverlay(Canvas root, IBrush panel, IBrush text, IBrush accent)
    {
        _key = new TextBlock { FontSize = 20, FontWeight = FontWeight.Bold, Foreground = accent };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock { Text = "Press ", FontSize = 20, Foreground = text });
        line.Children.Add(_key);
        line.Children.Add(new TextBlock { Text = " to export this ship", FontSize = 20, Foreground = text });
        _box = new Border
        {
            Background = panel, CornerRadius = new CornerRadius(6), Padding = new Thickness(18, 10), Child = line,
            IsHitTestVisible = false, IsVisible = false,
        };
        root.Children.Add(_box);
    }

    /// <param name="visible">False while a menu hides the overlay: the hint then waits, so it is not missed.</param>
    public void Update(Size window, double now, bool visible)
    {
        double step = Math.Min(now - _last, 0.1);   // a long frame must not skip the hint
        _last = now;
        if (!visible)
            return;
        if (Interlocked.Exchange(ref _requested, null) is { } key)
        {
            _key.Text = key;
            _fade.Start();
        }
        if (_fade.Active)
        {
            _box.Opacity = _fade.Advance(step);
            _box.Measure(Size.Infinity);
            Canvas.SetLeft(_box, (window.Width - _box.DesiredSize.Width) / 2);
            Canvas.SetTop(_box, window.Height * TopFraction);
        }
        _box.IsVisible = _fade.Active;
    }
}
