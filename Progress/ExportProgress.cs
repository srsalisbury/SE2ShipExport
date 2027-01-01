namespace SE2ShipExport;

/// <summary>The stages of one export, in order; <see cref="ExportProgress.Steps"/> describes them. The card shows a row for each.</summary>
public enum ExportStep { Copy, Models, Textures, Armor, Obj, Glb, WebGlb, Shots, Web }

/// <summary>
/// One export's progress: the export thread (and its pool threads) report into it, the progress window reads
/// <see cref="View"/> snapshots. Thread-safe; plain C#.
/// </summary>
public sealed class ExportProgress
{
    /// <summary>
    /// Every step in the order of <see cref="ExportStep"/>: its row's name, and how long it usually takes (relative), so the
    /// overall bar moves evenly.
    /// </summary>
    public static readonly (ExportStep Step, string Name, double Weight)[] Steps =
    [
        (ExportStep.Copy, "Copy ship", 0.2),
        (ExportStep.Models, "Read models", 0.5),
        (ExportStep.Textures, "Textures", 2.4),
        (ExportStep.Armor, "Armor hull", 0.6),
        (ExportStep.Obj, "OBJ file", 0.9),
        (ExportStep.Glb, "Web model (.glb)", 0.2),
        (ExportStep.WebGlb, "Phone model (_web.glb)", 0.1),
        (ExportStep.Shots, "Shots & blueprint", 6.0),
        (ExportStep.Web, "Website folder", 0.2),
    ];

    /// <summary>How long a card stays after it finished, failed or was posted as a notice.</summary>
    public static readonly TimeSpan DoneShown = TimeSpan.FromSeconds(8), FailedShown = TimeSpan.FromSeconds(20),
        NoticeShown = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan FlashTime = TimeSpan.FromMilliseconds(900);

    private sealed class Step
    {
        public StepState State;
        public int Done, Total;
        public string Detail = "";

        public double Fraction => State switch
        {
            StepState.Done or StepState.Warning => 1,
            StepState.Running when Total > 0 => Math.Clamp((double)Done / Total, 0, 1),
            _ => 0,
        };

        public StepView View(string name)
        {
            string count = State == StepState.Running && Total > 0 ? $"{Done} / {Total}" : "";
            return new StepView(name, State, Fraction, Detail.Length > 0 ? Detail : count);
        }
    }

    private readonly Lock _lock = new();   // for everything below
    private readonly Step[] _steps = Steps.Select(_ => new Step()).ToArray();
    private object? _grid;
    private DateTime? _started, _finished;
    private CardStatus _status;
    private string _footer;
    private DateTime _flashUntil;

    private readonly string _ship, _noticeTitle = "";

    /// <summary>A queued export.</summary>
    /// <param name="grid">See <see cref="Grid"/>.</param>
    public ExportProgress(string ship, object grid)
    {
        _ship = ship;
        _grid = grid;
        _status = CardStatus.Queued;
        _footer = "";
    }

    private ExportProgress(string title, string text)
    {
        _ship = "";
        _noticeTitle = title;
        _status = CardStatus.Notice;
        _footer = text;
        _finished = DateTime.UtcNow;
    }

    /// <summary>Just a message, on a card like the others.</summary>
    public static ExportProgress Notice(string title, string text) => new(title, text);

    /// <summary>
    /// The game's ship, to recognise a second export of it. Only while the models are being made: a card that stays on
    /// screen must not keep a game object alive. Null for notices.
    /// </summary>
    public object? Grid { get { lock (_lock) return _grid; } }

    public CardStatus Status { get { lock (_lock) return _status; } }

    /// <summary>0 to 1: how far the steps are, weighted by their usual share of the time.</summary>
    public double Overall
    {
        get
        {
            lock (_lock)
                return _status == CardStatus.Done ? 1
                    : _steps.Zip(Steps).Sum(step => step.First.Fraction * step.Second.Weight) / Steps.Sum(step => step.Weight);
        }
    }

    /// <summary>The export thread picked it up.</summary>
    public void Begin()
    {
        lock (_lock)
        {
            _status = CardStatus.Running;
            _started = DateTime.UtcNow;
        }
    }

    public void Start(ExportStep step)
    {
        lock (_lock)
            _steps[(int)step].State = StepState.Running;
    }

    /// <summary>Progress within a step; from any thread, in any order (the count only goes up).</summary>
    public void Report(ExportStep step, int done, int total)
    {
        lock (_lock)
        {
            Step current = _steps[(int)step];
            if (current.State == StepState.Waiting)
                current.State = StepState.Running;
            current.Total = total;
            current.Done = Math.Max(current.Done, done);
        }
    }

    /// <summary>A callback that reports into <paramref name="step"/>, for the builders.</summary>
    public Action<int, int> Reporter(ExportStep step) => (done, total) => Report(step, done, total);

    /// <summary>The step is done. One that gave a warning keeps it.</summary>
    public void Finish(ExportStep step, string detail = "")
    {
        lock (_lock)
        {
            Step finished = _steps[(int)step];
            if (finished.State == StepState.Warning)
                return;
            finished.State = StepState.Done;
            finished.Detail = detail;
        }
    }

    /// <summary>The step had a problem but the export goes on (e.g. armor failed, blocks still exported).</summary>
    public void Warn(ExportStep step, string detail)
    {
        lock (_lock)
        {
            _steps[(int)step].State = StepState.Warning;
            _steps[(int)step].Detail = detail;
        }
    }

    /// <summary>The models are on disk and only pictures are left: the ship can be exported again.</summary>
    public void ModelsSaved(string footer)
    {
        lock (_lock)
        {
            _footer = footer;
            _grid = null;
        }
    }

    public void Complete(string footer)
    {
        lock (_lock)
            End(CardStatus.Done, footer);
    }

    public void Fail(string reason)
    {
        lock (_lock)
        {
            foreach (Step step in _steps.Where(step => step.State == StepState.Running))
                step.State = StepState.Failed;
            End(CardStatus.Failed, reason);
        }
    }

    private void End(CardStatus status, string footer)
    {
        _status = status;
        _footer = footer;
        _finished = DateTime.UtcNow;
        _grid = null;
    }

    /// <summary>Briefly highlights the card (the player asked for this ship again).</summary>
    public void Flash()
    {
        lock (_lock)
            _flashUntil = DateTime.UtcNow + FlashTime;
    }

    /// <summary>Whether the card should still be on screen at <paramref name="now"/> (UTC).</summary>
    public bool IsShown(DateTime now)
    {
        lock (_lock)
            return _finished is not { } finished || now - finished < _status switch
            {
                CardStatus.Failed => FailedShown,
                CardStatus.Notice => NoticeShown,
                _ => DoneShown,
            };
    }

    /// <param name="now">UTC.</param>
    /// <param name="queuePosition">For a queued export: 1 is the next to run.</param>
    public CardView View(DateTime now, int queuePosition)
    {
        lock (_lock)
        {
            string title = _status switch
            {
                CardStatus.Queued => "QUEUED",
                CardStatus.Running => "EXPORTING",
                CardStatus.Done => "EXPORTED",
                CardStatus.Failed => "EXPORT FAILED",
                _ => _noticeTitle,
            };
            string footer = _status != CardStatus.Queued ? _footer
                : queuePosition <= 1 ? "Next in line"
                : $"{Ordinal(queuePosition)} in line";
            TimeSpan elapsed = _started is { } started ? (_finished ?? now) - started : TimeSpan.Zero;
            StepView[] steps = _steps.Zip(Steps, (step, description) => step.View(description.Name)).ToArray();
            return new CardView(_status, title, _ship, Overall, steps, footer, elapsed, _flashUntil);
        }
    }

    private static string Ordinal(int number)
    {
        bool isTeen = number % 100 is 11 or 12 or 13;
        return number + (isTeen ? "th" : (number % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
    }
}
