using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Platform;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// The plugin's overlay (UI thread): the export key hint (HintOverlay) and the progress cards on the right of
/// the screen. Each export, queued or running, has a card: overall bar, and for the running one each step with its own bar and count. Finished cards turn green (or red)
/// and leave after a few seconds. New cards slide in from the right at the top of the stack; the others slide
/// down to make room, and up when one leaves. Hidden while a game menu shows the cursor. It only reads
/// <see cref="ExportBoard"/>: plain data the export thread writes. Code-built controls, no XAML; solid
/// Rectangles for the bars (the game's theme draws translucent bands on Borders used as lines).
/// </summary>
internal static class ProgressWindow
{
    private const double CardWidth = 380, RightMargin = 28, Gap = 10, TopFraction = 0.2;
    private const double SlideIn = 0.35, SlideMove = 0.25, SlideOut = 0.3;   // seconds
    private const double BarWidth = 300, StepBarWidth = 64;

    private static bool _requested;
    private static volatile bool _shutdown;
    private static TopLevel? _top;
    private static OverlayLayer? _layer;
    private static Canvas? _root;
    private static DispatcherTimer? _timer;
    private static HintOverlay? _hint;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly List<CardUi> Cards = new();

    private static IBrush _panel = null!, _panelFlash = null!, _text = null!, _dim = null!, _track = null!, _accent = null!,
        _good = null!, _warn = null!, _bad = null!, _waiting = null!;

    /// <summary>Engine thread, every frame: installs the window once on the UI thread.</summary>
    public static void EnsureStarted()
    {
        if (_requested || _shutdown)
            return;
        _requested = true;
        Dispatcher.UIThread.Post(() => Hooks.Progress.Run(Install));
    }

    private static void Install()
    {
        if (_shutdown)
            return;
        Window? window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        _top = window;
        _layer = window == null ? null : OverlayLayer.GetOverlayLayer(window);
        if (_layer == null)
        {
            _requested = false;   // try again next frame: the window isn't up yet
            return;
        }
        _panel = new SolidColorBrush(Color.FromArgb(225, 10, 11, 14));
        _panelFlash = new SolidColorBrush(Color.FromArgb(235, 70, 56, 20));
        _text = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        _dim = new SolidColorBrush(Color.FromArgb(200, 205, 208, 214));
        _track = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
        _accent = new SolidColorBrush(Color.FromArgb(255, 232, 160, 40));
        _good = new SolidColorBrush(Color.FromArgb(255, 96, 204, 128));
        _warn = new SolidColorBrush(Color.FromArgb(255, 240, 190, 70));
        _bad = new SolidColorBrush(Color.FromArgb(255, 235, 88, 76));
        _waiting = new SolidColorBrush(Color.FromArgb(110, 205, 208, 214));

        _root = new Canvas { IsHitTestVisible = false };
        _hint = new HintOverlay(_root, _panel, _text, _accent);
        _layer.Children.Add(_root);
        // ~60 Hz while cards are on screen, for the slides. Animation times come from a clock, not tick counts,
        // so a slow tick only makes the motion less smooth, never slower.
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => Hooks.Progress.Run(Refresh));
        _timer.Start();
        Log.Write("Progress window: installed");
    }

    private static void Refresh()
    {
        if (_root == null || _layer == null || _hint == null)
            return;
        if (Cards.Count == 0 && ExportBoard.Empty && !_hint.Active)
            return;   // nothing on screen: no work, no allocations
        double now = Clock.Elapsed.TotalSeconds;
        var items = ExportBoard.Current(DateTime.UtcNow);

        _root.IsVisible = !CursorShown();
        Size size = _top?.ClientSize ?? _layer.Bounds.Size;
        _root.Width = size.Width;
        _root.Height = size.Height;
        _hint.Update(size, now, _root.IsVisible);

        // Cards that left the board slide out to the right, then go.
        foreach (CardUi c in Cards)
            if (!c.Leaving && !items.Any(i => ReferenceEquals(i.Card, c.Model)))
            {
                c.Leaving = true;
                c.X.MoveTo(CardWidth + RightMargin + 40, now, SlideOut);
            }
        foreach (CardUi c in Cards.Where(c => c.Leaving && !c.X.Moving(now)).ToList())
        {
            _root.Children.Remove(c.Box);
            Cards.Remove(c);
        }

        // New cards, and every card's content and place in the stack (newest at the top).
        double y = size.Height * TopFraction;
        foreach (var (model, view) in items)
        {
            CardUi? c = Cards.FirstOrDefault(x => ReferenceEquals(x.Model, model));
            bool isNew = c == null;
            if (c == null)
            {
                c = Build(model);
                Cards.Add(c);
                _root.Children.Add(c.Box);
            }
            c.Show(view, now);
            c.Box.Measure(new Size(CardWidth, double.PositiveInfinity));
            if (isNew)
            {
                c.Y.Set(y);
                c.X.Set(CardWidth + RightMargin + 40);   // off screen, then slide in
                c.X.MoveTo(0, now, SlideIn);
            }
            else
                c.Y.MoveTo(y, now, SlideMove);
            y += c.Box.DesiredSize.Height + Gap;
        }

        foreach (CardUi c in Cards)
        {
            Canvas.SetLeft(c.Box, size.Width - RightMargin - CardWidth + c.X.Value(now));
            Canvas.SetTop(c.Box, c.Y.Value(now));
        }
    }

    private static bool _cursorErrorLogged;

    /// <summary>The game's own cursor flag: on while a menu (pause, terminal, inventory) is open.</summary>
    private static bool CursorShown()
    {
        try
        {
            return EngineComponent.FromTag<IPlatformWindows>().Window.ShowCursor;
        }
        catch (Exception ex)
        {
            if (!_cursorErrorLogged)
            {
                _cursorErrorLogged = true;
                Log.Write($"Progress window: cannot read the cursor state, menus will not hide it ({ex.Message})");
            }
            return false;
        }
    }

    private static CardUi Build(ExportProgress model)
    {
        var c = new CardUi(model);
        var stack = new StackPanel();

        // Header: status word, ship name, elapsed time.
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        c.Title = new TextBlock { FontSize = 13, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        c.Ship = new TextBlock { FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = _text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        c.Elapsed = new TextBlock { FontSize = 14, Foreground = _dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(c.Ship, 1);
        Grid.SetColumn(c.Elapsed, 2);
        header.Children.Add(c.Title);
        header.Children.Add(c.Ship);
        header.Children.Add(c.Elapsed);
        stack.Children.Add(header);

        // Overall bar and percentage.
        c.OverallRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 8, 0, 2) };
        (c.OverallTrack, c.OverallFill) = Bar(BarWidth, 6);
        c.Percent = new TextBlock { FontSize = 14, Foreground = _text, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(c.Percent, 1);
        c.OverallRow.Children.Add(c.OverallTrack);
        c.OverallRow.Children.Add(c.Percent);
        stack.Children.Add(c.OverallRow);

        // One row per step: status dot, name, small bar and count (or a result).
        for (int i = 0; i < ExportProgress.Steps.Length; i++)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("18,*,Auto,Auto"), Margin = new Thickness(0, 5, 0, 0) };
            var dot = new Ellipse { Width = 9, Height = 9, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            var name = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            var (track, fill) = Bar(StepBarWidth, 4);
            track.Margin = new Thickness(8, 0, 8, 0);
            var detail = new TextBlock { FontSize = 13, Foreground = _dim, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 54, TextAlignment = TextAlignment.Right };
            Grid.SetColumn(name, 1);
            Grid.SetColumn(track, 2);
            Grid.SetColumn(detail, 3);
            row.Children.Add(dot);
            row.Children.Add(name);
            row.Children.Add(track);
            row.Children.Add(detail);
            stack.Children.Add(row);
            c.Rows.Add(new RowUi(row, dot, name, track, fill, detail));
        }

        c.Footer = new TextBlock { FontSize = 13, Foreground = _dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(c.Footer);

        c.Box = new Border
        {
            Width = CardWidth, Background = _panel, CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 11, 14, 12),
            Child = stack, IsHitTestVisible = false,
        };
        return c;
    }

    /// <summary>A track with a fill on top, left-aligned: set the fill's Width to show progress.</summary>
    private static (Grid Track, Rectangle Fill) Bar(double width, double height)
    {
        var track = new Grid { Width = width, Height = height, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        track.Children.Add(new Rectangle { Fill = _track, RadiusX = height / 2, RadiusY = height / 2 });
        var fill = new Rectangle { Fill = _accent, Width = 0, HorizontalAlignment = HorizontalAlignment.Left, RadiusX = height / 2, RadiusY = height / 2 };
        track.Children.Add(fill);
        return (track, fill);
    }

    private sealed record RowUi(Grid Row, Ellipse Dot, TextBlock Name, Grid Track, Rectangle Fill, TextBlock Detail);

    private sealed class CardUi(ExportProgress model)
    {
        public readonly ExportProgress Model = model;
        public Border Box = null!;
        public TextBlock Title = null!, Ship = null!, Elapsed = null!, Percent = null!, Footer = null!;
        public Grid OverallRow = null!, OverallTrack = null!;
        public Rectangle OverallFill = null!;
        public readonly List<RowUi> Rows = new();
        public Tween X, Y;
        public bool Leaving;

        public void Show(CardView v, double now)
        {
            bool notice = v.Status == CardStatus.Notice;
            IBrush tone = v.Status switch
            {
                CardStatus.Done => _good,
                CardStatus.Failed => _bad,
                CardStatus.Queued => _dim,
                _ => _accent,
            };
            Box.Background = DateTime.UtcNow < v.FlashUntil ? _panelFlash : _panel;
            Title.Text = v.Title;
            Title.Foreground = notice ? _warn : tone;
            Ship.Text = notice ? "" : v.Ship;
            Elapsed.Text = v.Status is CardStatus.Running or CardStatus.Done or CardStatus.Failed
                ? $"{(int)v.Elapsed.TotalMinutes}:{v.Elapsed.Seconds:00}" : "";

            OverallRow.IsVisible = !notice;
            OverallFill.Width = BarWidth * Math.Clamp(v.Overall, 0, 1);
            OverallFill.Fill = tone;
            Percent.Text = $"{v.Overall * 100:0}%";

            for (int i = 0; i < Rows.Count; i++)
            {
                StepView s = v.Steps[i];
                RowUi r = Rows[i];
                // The running export shows every step; finished ones only what went wrong.
                r.Row.IsVisible = !notice && (v.Status == CardStatus.Running || s.State is StepState.Warning or StepState.Failed);
                if (!r.Row.IsVisible)
                    continue;
                (IBrush dot, bool filled, IBrush text) = s.State switch
                {
                    StepState.Done => (_good, true, _dim),
                    StepState.Running => (_accent, true, _text),
                    StepState.Warning => (_warn, true, _text),
                    StepState.Failed => (_bad, true, _text),
                    _ => (_waiting, false, _waiting),
                };
                r.Dot.Stroke = dot;
                r.Dot.Fill = filled ? dot : null;
                // The working step's dot pulses.
                r.Dot.Opacity = s.State == StepState.Running ? 0.55 + 0.45 * Math.Sin(now * 6) : 1;
                r.Name.Text = s.Name;
                r.Name.Foreground = text;
                r.Track.IsVisible = s.State == StepState.Running && s.Fraction > 0;
                r.Fill.Width = StepBarWidth * s.Fraction;
                r.Detail.Text = s.Detail;
                r.Detail.Foreground = s.State is StepState.Warning ? _warn : s.State is StepState.Failed ? _bad : _dim;
            }
            Footer.Text = v.Footer;
            Footer.IsVisible = v.Footer.Length > 0;
            Footer.Foreground = notice ? _text : v.Status == CardStatus.Failed ? _bad : _dim;
        }
    }

    /// <summary>Plugin unload: take the cards off screen.</summary>
    public static void Shutdown()
    {
        _shutdown = true;
        if (_root == null)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            _timer?.Stop();
            _layer?.Children.Remove(_root!);
            _root = null;
        });
    }
}
