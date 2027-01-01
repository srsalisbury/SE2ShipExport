namespace SE2ShipExport;

/// <summary>
/// The cards on screen, newest first: queued and running exports plus short notices. The export controller adds
/// to it; the progress window reads <see cref="Current"/>. Thread-safe; plain C#.
/// </summary>
public static class ExportBoard
{
    /// <summary>Exports waiting behind the running one, at most.</summary>
    public const int MaxWaiting = 4;

    private static readonly List<ExportProgress> Cards = [];   // also the lock
    private static volatile bool _isEmpty = true;

    /// <summary>No cards at all: a cheap check the window makes every frame before asking for anything.</summary>
    public static bool IsEmpty => _isEmpty;

    public static int Waiting
    {
        get { lock (Cards) return Cards.Count(card => card.Status == CardStatus.Queued); }
    }

    /// <summary>A new queued export card.</summary>
    /// <param name="grid">The game's ship, for <see cref="Active"/>.</param>
    public static ExportProgress Add(string ship, object grid) => Insert(new ExportProgress(ship, grid));

    /// <summary>A short message card (not in a cockpit, queue full...).</summary>
    public static void Notice(string title, string text) => Insert(ExportProgress.Notice(title, text));

    /// <summary>The export of this ship whose models are not saved yet, if there is one.</summary>
    public static ExportProgress? Active(object grid)
    {
        lock (Cards)
            return Cards.FirstOrDefault(card => Equals(card.Grid, grid));
    }

    /// <summary>The cards to show at <paramref name="now"/> (UTC), newest first; expired ones are dropped.</summary>
    public static (ExportProgress Card, CardView View)[] Current(DateTime now)
    {
        lock (Cards)
        {
            DropExpired(now);
            // The oldest queued card runs next.
            List<ExportProgress> queued = Cards.Where(card => card.Status == CardStatus.Queued).Reverse().ToList();
            return Cards.Select(card => (card, card.View(now, queued.IndexOf(card) + 1))).ToArray();
        }
    }

    private static ExportProgress Insert(ExportProgress card)
    {
        lock (Cards)
        {
            DropExpired(DateTime.UtcNow);
            Cards.Insert(0, card);
            _isEmpty = false;
        }
        return card;
    }

    private static void DropExpired(DateTime now)
    {
        Cards.RemoveAll(card => !card.IsShown(now));
        _isEmpty = Cards.Count == 0;
    }

    /// <summary>For tests.</summary>
    internal static void Clear()
    {
        lock (Cards)
        {
            Cards.Clear();
            _isEmpty = true;
        }
    }
}
