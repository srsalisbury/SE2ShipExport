using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2ShipExport.Game;

/// <summary>
/// One export's card: status, ship and time, an overall bar, and for the running export a row per step with its own bar and
/// count. Finished cards show only the steps that went wrong. UI thread. Code-built controls, no XAML.
/// </summary>
internal sealed class ProgressCard
{
    public const double Width = 380;
    private const double BarWidth = 300, BarHeight = 6;

    private readonly TextBlock _title = new()
    {
        FontSize = 13, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
    };
    private readonly TextBlock _ship = new()
    {
        FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _elapsed = new()
    {
        FontSize = 14, Foreground = Theme.DimText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };
    private readonly ProgressBar _overall = new(BarWidth, BarHeight);
    private readonly TextBlock _percent = new()
    {
        FontSize = 14, Foreground = Theme.Text, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Grid _overallRow;
    private readonly StepRow[] _steps = ExportProgress.Steps.Select(_ => new StepRow()).ToArray();
    private readonly TextBlock _footer = new()
    {
        FontSize = 13, Foreground = Theme.DimText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
    };

    public ProgressCard(ExportProgress export)
    {
        Export = export;
        _overallRow = Row("*,Auto", new Thickness(0, 8, 0, 2), _overall.Track, _percent);
        var content = new StackPanel();
        content.Children.Add(Row("Auto,*,Auto", default, _title, _ship, _elapsed));
        content.Children.Add(_overallRow);
        content.Children.AddRange(_steps.Select(step => step.Root));
        content.Children.Add(_footer);
        Box = new Border
        {
            Width = Width, Background = Theme.Panel, CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 11, 14, 12),
            Child = content, IsHitTestVisible = false,
        };
    }

    public ExportProgress Export { get; }
    public Border Box { get; }

    /// <summary>Where the card is: its distance from its column (0 = in place) and from the top of the window.</summary>
    public Tween Left, Top;
    public bool IsLeaving;

    /// <param name="now">Seconds, for the pulsing dot.</param>
    public void Show(CardView view, double now)
    {
        bool isNotice = view.Status == CardStatus.Notice;
        IBrush tone = view.Status switch
        {
            CardStatus.Done => Theme.Good,
            CardStatus.Failed => Theme.Bad,
            CardStatus.Queued => Theme.DimText,
            CardStatus.Notice => Theme.Warning,
            _ => Theme.Accent,
        };
        Box.Background = DateTime.UtcNow < view.FlashUntil ? Theme.PanelFlash : Theme.Panel;
        _title.Text = view.Title;
        _title.Foreground = tone;
        _ship.Text = view.Ship;
        bool hasStarted = view.Status is CardStatus.Running or CardStatus.Done or CardStatus.Failed;
        _elapsed.Text = hasStarted ? $"{(int)view.Elapsed.TotalMinutes}:{view.Elapsed.Seconds:00}" : "";

        _overallRow.IsVisible = !isNotice;
        _overall.Show(view.Overall, tone);
        _percent.Text = $"{view.Overall * 100:0}%";

        foreach (var (row, step) in _steps.Zip(view.Steps))
        {
            bool wentWrong = step.State is StepState.Warning or StepState.Failed;
            row.Root.IsVisible = view.Status == CardStatus.Running || (!isNotice && wentWrong);
            if (row.Root.IsVisible)
                row.Show(step, now);
        }

        _footer.Text = view.Footer;
        _footer.IsVisible = view.Footer.Length > 0;
        _footer.Foreground = view.Status switch
        {
            CardStatus.Notice => Theme.Text,
            CardStatus.Failed => Theme.Bad,
            _ => Theme.DimText,
        };
    }

    /// <summary>Controls side by side, one per column.</summary>
    private static Grid Row(string columns, Thickness margin, params Control[] cells)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Margin = margin };
        for (int column = 0; column < cells.Length; column++)
        {
            Grid.SetColumn(cells[column], column);
            row.Children.Add(cells[column]);
        }
        return row;
    }

    /// <summary>One step: status dot, name, small bar and count (or its result).</summary>
    private sealed class StepRow
    {
        private const double StepBarWidth = 64, StepBarHeight = 4, PulseSpeed = 6;

        private readonly Ellipse _dot = new()
        {
            Width = 9, Height = 9, StrokeThickness = 1.5,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        };
        private readonly TextBlock _name = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        private readonly ProgressBar _bar = new(StepBarWidth, StepBarHeight);
        private readonly TextBlock _detail = new()
        {
            FontSize = 13, MinWidth = 54, TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
        };

        public StepRow()
        {
            _bar.Track.Margin = new Thickness(8, 0, 8, 0);
            Root = Row("18,*,Auto,Auto", new Thickness(0, 5, 0, 0), _dot, _name, _bar.Track, _detail);
        }

        public Grid Root { get; }

        public void Show(StepView step, double now)
        {
            (IBrush dot, IBrush name, IBrush detail) = step.State switch
            {
                StepState.Done => (Theme.Good, Theme.DimText, Theme.DimText),
                StepState.Running => (Theme.Accent, Theme.Text, Theme.DimText),
                StepState.Warning => (Theme.Warning, Theme.Text, Theme.Warning),
                StepState.Failed => (Theme.Bad, Theme.Text, Theme.Bad),
                _ => (Theme.WaitingText, Theme.WaitingText, Theme.DimText),
            };
            bool isRunning = step.State == StepState.Running;
            _dot.Stroke = dot;
            _dot.Fill = step.State == StepState.Waiting ? null : dot;
            _dot.Opacity = isRunning ? 0.55 + 0.45 * Math.Sin(now * PulseSpeed) : 1;
            _name.Text = step.Name;
            _name.Foreground = name;
            _bar.Track.IsVisible = isRunning && step.Fraction > 0;
            _bar.Show(step.Fraction, Theme.Accent);
            _detail.Text = step.Detail;
            _detail.Foreground = detail;
        }
    }

    /// <summary>A track with a fill on top. Solid Rectangles: the game's theme draws translucent bands on Borders used as lines.</summary>
    private sealed class ProgressBar
    {
        private readonly Rectangle _fill;

        public ProgressBar(double width, double height)
        {
            double radius = height / 2;
            _fill = new Rectangle { Width = 0, HorizontalAlignment = HorizontalAlignment.Left, RadiusX = radius, RadiusY = radius };
            Track = new Grid
            {
                Width = width, Height = height, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
                Children = { new Rectangle { Fill = Theme.BarTrack, RadiusX = radius, RadiusY = radius }, _fill },
            };
        }

        public Grid Track { get; }

        /// <param name="fraction">0 to 1.</param>
        public void Show(double fraction, IBrush color)
        {
            _fill.Width = Track.Width * Math.Clamp(fraction, 0, 1);
            _fill.Fill = color;
        }
    }
}
