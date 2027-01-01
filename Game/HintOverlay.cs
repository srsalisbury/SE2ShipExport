using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2ShipExport.Game;

/// <summary>The "Press Shift+Minus to export this ship" line shown for a few seconds on getting into a ship. UI thread, except Show.</summary>
internal sealed class HintOverlay
{
    private const double TopFraction = 0.14;   // of the window height
    private const double FontSize = 20;

    /// <summary>A longer frame counts as this long, or it would skip the hint.</summary>
    private const double LongestFrame = 0.1;   // seconds

    private static string? _requested;         // the key to name, set by the scene thread

    private readonly HintFade _fade = new();
    private readonly TextBlock _key = new() { FontSize = FontSize, FontWeight = FontWeight.Bold, Foreground = Theme.Accent };
    private readonly Border _box;
    private double _lastUpdate;

    /// <summary>Any thread: shows the hint, naming <paramref name="key"/>.</summary>
    public static void Show(string key) => Interlocked.Exchange(ref _requested, key);

    /// <summary>There is something to draw.</summary>
    public bool IsActive => _fade.IsActive || Volatile.Read(ref _requested) != null;

    public HintOverlay(Canvas root)
    {
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = "Press ", FontSize = FontSize, Foreground = Theme.Text },
                _key,
                new TextBlock { Text = " to export this ship", FontSize = FontSize, Foreground = Theme.Text },
            },
        };
        _box = new Border
        {
            Background = Theme.Panel, CornerRadius = new CornerRadius(6), Padding = new Thickness(18, 10), Child = line,
            IsHitTestVisible = false, IsVisible = false,
        };
        root.Children.Add(_box);
    }

    /// <param name="now">Seconds, any clock.</param>
    /// <param name="isVisible">False while a menu hides the overlay: the hint then waits, so it is not missed.</param>
    public void Update(Size window, double now, bool isVisible)
    {
        double elapsed = Math.Min(now - _lastUpdate, LongestFrame);
        _lastUpdate = now;
        if (!isVisible)
            return;
        if (Interlocked.Exchange(ref _requested, null) is { } key)
        {
            _key.Text = key;
            _fade.Start();
        }
        if (_fade.IsActive)
        {
            _box.Opacity = _fade.Advance(elapsed);
            _box.Measure(Size.Infinity);
            Canvas.SetLeft(_box, (window.Width - _box.DesiredSize.Width) / 2);
            Canvas.SetTop(_box, window.Height * TopFraction);
        }
        _box.IsVisible = _fade.IsActive;
    }
}
