namespace SE2ShipExport;

/// <summary>The stages of one export, in order. The progress window shows one row per step.</summary>
public enum ExportStep { Copy, Models, Textures, Armor, Obj, Glb, WebGlb, Shots, Web }

public enum StepState { Waiting, Running, Done, Warning, Failed }

/// <summary>Where an export (or a notice card) stands.</summary>
public enum CardStatus { Queued, Running, Done, Failed, Notice }

/// <summary>One step as the window draws it.</summary>
public sealed record StepView(string Name, StepState State, double Fraction, string Detail);

/// <summary>An immutable copy of a card, for the UI thread.</summary>
public sealed record CardView(CardStatus Status, string Title, string Ship, double Overall, StepView[] Steps,
    string Footer, TimeSpan Elapsed, int QueuePosition, DateTime FlashUntil);

/// <summary>
/// One export's progress: the export thread (and its pool threads) report into it, the progress window reads
/// <see cref="View"/> snapshots. Thread-safe; plain C#.
/// </summary>
public sealed class ExportProgress
{
    private sealed class Step
    {
        public StepState State;
        public int Done, Total;
        public string Detail = "";
    }

    /// <summary>Row names and how long each step usually takes (relative), so the overall bar moves evenly.</summary>
    public static readonly (string Name, double Weight)[] Steps =
    {
        ("Copy ship", 0.2), ("Read models", 1.0), ("Textures", 6.0), ("Armor hull", 4.0),
        ("OBJ file", 1.5), ("Web model (.glb)", 3.0), ("Phone model (_web.glb)", 1.5), ("Shots & blueprint", 1.5),
        ("Website folder", 0.4),
    };

    private readonly object _lock = new();
    private readonly Step[] _steps = Steps.Select(_ => new Step()).ToArray();
    private readonly DateTime _created = DateTime.UtcNow;
    private DateTime? _started, _finished;
    private CardStatus _status;
    private string _footer = "";
    private DateTime _flashUntil;

    public string Ship { get; }

    private object? _key;

    /// <summary>
    /// The grid it exports (same grid = same export), while queued or running. Dropped when the export ends, so a
    /// finished card doesn't keep a game entity alive. Null for notices.
    /// </summary>
    public object? Key { get { lock (_lock) return _key; } }

    /// <summary>How long a card stays after it finished, failed or was posted as a notice.</summary>
    public static readonly TimeSpan DoneShown = TimeSpan.FromSeconds(8), FailedShown = TimeSpan.FromSeconds(20),
        NoticeShown = TimeSpan.FromSeconds(4);

    public ExportProgress(string ship, object? key, CardStatus status = CardStatus.Queued, string footer = "")
    {
        Ship = ship;
        _key = key;
        _status = status;
        _footer = footer;
        if (status == CardStatus.Notice)
            _finished = _created;
    }

    public CardStatus Status { get { lock (_lock) return _status; } }

    /// <summary>When the card finished (done, failed or notice), else null.</summary>
    public DateTime? FinishedAt { get { lock (_lock) return _finished; } }

    /// <summary>Whether the card should still be on screen at <paramref name="now"/>.</summary>
    public bool Shown(DateTime now)
    {
        lock (_lock)
            return _finished is not { } f || now - f < _status switch
            {
                CardStatus.Failed => FailedShown,
                CardStatus.Notice => NoticeShown,
                _ => DoneShown,
            };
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

    public void Start(ExportStep step, int total = 0)
    {
        lock (_lock)
        {
            Step s = _steps[(int)step];
            s.State = StepState.Running;
            s.Done = 0;
            s.Total = total;
        }
    }

    /// <summary>Progress within a step; safe from several threads (the counts only go up).</summary>
    public void Report(ExportStep step, int done, int total)
    {
        lock (_lock)
        {
            Step s = _steps[(int)step];
            if (s.State is StepState.Waiting)
                s.State = StepState.Running;
            s.Total = Math.Max(0, total);
            s.Done = Math.Clamp(Math.Max(s.Done, done), 0, Math.Max(s.Total, done));
        }
    }

    /// <summary>A callback that reports into <paramref name="step"/>, for the builders.</summary>
    public Action<int, int> Reporter(ExportStep step) => (done, total) => Report(step, done, total);

    public void Finish(ExportStep step, string detail = "")
    {
        lock (_lock)
        {
            Step s = _steps[(int)step];
            if (s.State != StepState.Warning)
                s.State = StepState.Done;
            if (detail.Length > 0 || s.State != StepState.Warning)
                s.Detail = detail;
        }
    }

    /// <summary>The step had a problem but the export goes on (e.g. armor failed, blocks still exported).</summary>
    public void Warn(ExportStep step, string detail)
    {
        lock (_lock)
        {
            Step s = _steps[(int)step];
            s.State = StepState.Warning;
            s.Detail = detail;
        }
    }

    public void Complete(string footer)
    {
        lock (_lock)
        {
            _status = CardStatus.Done;
            _footer = footer;
            _finished = DateTime.UtcNow;
            _key = null;
        }
    }

    public void Fail(string reason)
    {
        lock (_lock)
        {
            foreach (Step s in _steps)
                if (s.State == StepState.Running)
                    s.State = StepState.Failed;
            _status = CardStatus.Failed;
            _footer = reason;
            _finished = DateTime.UtcNow;
            _key = null;
        }
    }

    /// <summary>Briefly highlights the card (the player asked for this ship again).</summary>
    public void Flash()
    {
        lock (_lock)
            _flashUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(900);
    }

    /// <summary>0..1: the steps' fractions weighted by their usual share of the time.</summary>
    public double Overall
    {
        get
        {
            lock (_lock)
                return OverallLocked();
        }
    }

    private double OverallLocked()
    {
        if (_status == CardStatus.Done)
            return 1;
        double sum = 0, total = 0;
        for (int i = 0; i < _steps.Length; i++)
        {
            total += Steps[i].Weight;
            sum += Steps[i].Weight * Fraction(_steps[i]);
        }
        return total > 0 ? sum / total : 0;
    }

    private static double Fraction(Step s) => s.State switch
    {
        StepState.Done or StepState.Warning => 1,
        StepState.Running when s.Total > 0 => Math.Clamp((double)s.Done / s.Total, 0, 1),
        _ => 0,
    };

    public CardView View(DateTime now, int queuePosition)
    {
        lock (_lock)
        {
            var steps = new StepView[_steps.Length];
            for (int i = 0; i < steps.Length; i++)
            {
                Step s = _steps[i];
                string detail = s.Detail.Length > 0 ? s.Detail
                    : s.State == StepState.Running && s.Total > 0 ? $"{s.Done} / {s.Total}" : "";
                steps[i] = new StepView(Steps[i].Name, s.State, Fraction(s), detail);
            }
            TimeSpan elapsed = _started is { } st ? (_finished ?? now) - st : TimeSpan.Zero;
            string title = _status switch
            {
                CardStatus.Queued => "QUEUED",
                CardStatus.Running => "EXPORTING",
                CardStatus.Done => "EXPORTED",
                CardStatus.Failed => "EXPORT FAILED",
                _ => "SHIP EXPORT",
            };
            string footer = _status == CardStatus.Queued
                ? queuePosition <= 1 ? "Next in line" : $"{Ordinal(queuePosition)} in line"
                : _footer;
            return new CardView(_status, title, Ship, OverallLocked(), steps, footer, elapsed, queuePosition, _flashUntil);
        }
    }

    private static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
}

/// <summary>
/// The cards on screen, newest first: queued and running exports plus short notices. The export controller adds
/// to it; the progress window reads <see cref="Current"/>. Thread-safe; plain C#.
/// </summary>
public static class ExportBoard
{
    private static readonly List<ExportProgress> Cards = new();
    private static volatile int _count;

    /// <summary>No cards at all: a cheap check the window makes every frame before asking for anything.</summary>
    public static bool Empty => _count == 0;

    /// <summary>Exports waiting behind the running one, at most.</summary>
    public const int MaxWaiting = 4;

    /// <summary>A new queued export card.</summary>
    public static ExportProgress Add(string ship, object key) => Insert(new ExportProgress(ship, key));

    /// <summary>A short message card (not in a cockpit, queue full...).</summary>
    public static void Notice(string title, string text) => Insert(new ExportProgress(title, null, CardStatus.Notice, text));

    private static ExportProgress Insert(ExportProgress card)
    {
        lock (Cards)
        {
            Cards.RemoveAll(c => !c.Shown(DateTime.UtcNow));
            Cards.Insert(0, card);
            _count = Cards.Count;
        }
        return card;
    }

    /// <summary>The unfinished export of this grid, if one is queued or running.</summary>
    public static ExportProgress? Active(object key)
    {
        lock (Cards)
            return Cards.FirstOrDefault(c => Equals(c.Key, key) && c.Status is CardStatus.Queued or CardStatus.Running);
    }

    public static int Waiting
    {
        get { lock (Cards) return Cards.Count(c => c.Status == CardStatus.Queued); }
    }

    /// <summary>The cards to show at <paramref name="now"/>, newest first; expired ones are dropped.</summary>
    public static (ExportProgress Card, CardView View)[] Current(DateTime now)
    {
        lock (Cards)
        {
            Cards.RemoveAll(c => !c.Shown(now));
            _count = Cards.Count;
            // Queue position counts from the oldest queued card (the next to run).
            var queued = Cards.Where(c => c.Status == CardStatus.Queued).Reverse().ToList();
            return Cards.Select(c => (c, c.View(now, queued.IndexOf(c) + 1))).ToArray();
        }
    }

    /// <summary>For tests.</summary>
    internal static void Clear()
    {
        lock (Cards)
        {
            Cards.Clear();
            _count = 0;
        }
    }
}

/// <summary>Ease-out animation of one value: plain C#, any clock.</summary>
public struct Tween
{
    private double _from, _to, _start, _duration;

    public Tween(double value) => _from = _to = value;

    /// <summary>Starts moving to <paramref name="to"/> from wherever the value is now (no jump mid-animation).</summary>
    public void MoveTo(double to, double now, double duration)
    {
        if (to == _to)
            return;
        _from = Value(now);
        _to = to;
        _start = now;
        _duration = duration;
    }

    /// <summary>Jumps straight to a value.</summary>
    public void Set(double value)
    {
        _from = _to = value;
        _duration = 0;
    }

    public readonly double Value(double now)
    {
        if (_duration <= 0 || now >= _start + _duration)
            return _to;
        double t = Math.Clamp((now - _start) / _duration, 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3);   // ease-out cubic
        return _from + (_to - _from) * eased;
    }

    public readonly bool Moving(double now) => _duration > 0 && now < _start + _duration;
}
