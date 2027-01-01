namespace SE2ShipExport;

/// <summary>
/// Writes a big text file made of numbered lines. The text is the largest part of an export, so it is formatted in
/// chunks on the pool, several at once, and written in order. Small pieces (many blocks) are gathered into one chunk,
/// big ones (the hull) are split. Use from one thread.
/// </summary>
internal sealed class ParallelTextWriter(Stream output, WorkerPool pool)
{
    /// <summary>
    /// Adds the lines from <paramref name="first"/> up to, not including, <paramref name="end"/>. It gets a range and not one
    /// line at a time because a big ship has tens of millions of lines: a call for each costs about 5% of the time.
    /// </summary>
    public delegate void LineFormatter(ObjText text, int first, int end);

    /// <summary>About 1 MB of text.</summary>
    private const int LinesPerChunk = 30_000;

    private readonly int _chunksInFlight = Math.Max(1, pool.Workers * 2);
    private readonly Queue<Task<ObjText>> _pending = new();
    private readonly Stack<ObjText> _spareBuffers = new();
    private List<Action<ObjText>> _chunk = [];
    private int _linesInChunk;

    public void AddLine(string line) => AddLines(1, (text, _, _) => text.Add(line));

    /// <summary>Adds lines 0 up to <paramref name="count"/>. <paramref name="format"/> is called later, on the pool.</summary>
    public void AddLines(int count, LineFormatter format)
    {
        for (int next = 0; next < count;)
        {
            int start = next, end = Math.Min(count, next + LinesPerChunk - _linesInChunk);
            _chunk.Add(text => format(text, start, end));
            _linesInChunk += end - start;
            next = end;
            if (_linesInChunk == LinesPerChunk)
                StartChunk();
        }
    }

    /// <summary>Writes everything still in the works.</summary>
    public void Finish()
    {
        if (_chunk.Count > 0)
            StartChunk();
        while (_pending.Count > 0)
            WriteOldest();
    }

    private void StartChunk()
    {
        while (_pending.Count >= _chunksInFlight)
            WriteOldest();
        List<Action<ObjText>> pieces = _chunk;
        _chunk = [];
        _linesInChunk = 0;
        ObjText text = _spareBuffers.TryPop(out ObjText? spare) ? spare : new ObjText();
        var formatted = new TaskCompletionSource<ObjText>();
        _pending.Enqueue(formatted.Task);
        pool.Add(() =>
        {
            try
            {
                foreach (Action<ObjText> piece in pieces)
                    piece(text);
                formatted.SetResult(text);
            }
            catch (Exception ex)
            {
                formatted.SetException(ex);   // rethrown by WriteOldest
            }
        });
    }

    private void WriteOldest()
    {
        ObjText text = _pending.Dequeue().GetAwaiter().GetResult();
        output.Write(text.Written);
        text.Clear();
        _spareBuffers.Push(text);
    }
}
