namespace SE2ShipExport;

/// <summary>
/// A few below-normal-priority threads for the export's heavy work (decode, bake, encode, format), so it runs in parallel
/// without competing with the game. Jobs must be plain C#: no game calls (the game's readers only work on the export
/// thread, see ExportQueue). <see cref="Add"/> blocks while two jobs per thread are waiting, which keeps only a few
/// images in memory. Any thread, but a job must not wait for other jobs.
/// </summary>
public sealed class WorkerPool : IDisposable
{
    private const int WaitingJobsPerWorker = 2;

    /// <summary>
    /// A pool without threads: each job runs at once, on the thread that adds it. An error then comes straight out of
    /// <see cref="Add"/>, not out of <see cref="WaitAll"/>: everyone shares this pool, so it can't keep errors for later.
    /// </summary>
    public static readonly WorkerPool Inline = new(0);

    private readonly Queue<Action> _jobs = new();   // also the lock for everything below
    private readonly Thread[] _threads;
    private int _running;
    private bool _closed;
    private Exception? _firstError;

    /// <param name="workers">Number of threads. Default: a quarter of the processor's, 1 to 8.</param>
    public WorkerPool(int? workers = null)
    {
        int count = workers ?? Math.Clamp(Environment.ProcessorCount / 4, 1, 8);
        _threads = Enumerable.Range(1, count).Select(number => new Thread(Work)
        {
            Name = $"SE2ShipExport worker {number}", IsBackground = true, Priority = ThreadPriority.BelowNormal,
        }).ToArray();
        foreach (Thread thread in _threads)
            thread.Start();
    }

    /// <summary>How many jobs run at once.</summary>
    public int Workers => _threads.Length;

    /// <summary>Queues a job; waits while the queue is full.</summary>
    public void Add(Action job)
    {
        if (Workers == 0)
        {
            job();
            return;
        }
        lock (_jobs)
        {
            while (_jobs.Count >= Workers * WaitingJobsPerWorker && !_closed)
                Monitor.Wait(_jobs);
            ObjectDisposedException.ThrowIf(_closed, this);
            _jobs.Enqueue(job);
            Monitor.PulseAll(_jobs);
        }
    }

    /// <summary>Waits until every queued job has finished; rethrows the first job error, if any.</summary>
    public void WaitAll()
    {
        lock (_jobs)
        {
            while (_jobs.Count > 0 || _running > 0)
                Monitor.Wait(_jobs);
            if (_firstError is not { } error)
                return;
            _firstError = null;
            throw new AggregateException("A background job failed", error);
        }
    }

    /// <summary>Runs <paramref name="body"/> for every item on the pool and waits for all of them.</summary>
    public void ForEach<T>(IEnumerable<T> items, Action<T> body)
    {
        foreach (T item in items)
            Add(() => body(item));
        WaitAll();
    }

    /// <summary>Splits 0 up to <paramref name="count"/> into ranges, one job each, and waits for all of them.</summary>
    /// <param name="body">Gets a range: its first number, and the one after its last.</param>
    public void ForRanges(int count, int perJob, Action<int, int> body) =>
        ForEach(Enumerable.Range(0, (count + perJob - 1) / perJob), job => body(job * perJob, Math.Min(count, (job + 1) * perJob)));

    /// <summary>One thread: takes jobs until the pool is closed and the queue is empty.</summary>
    private void Work()
    {
        while (TakeJob() is { } job)
        {
            Exception? error = null;
            try { job(); }
            catch (Exception ex) { error = ex; }
            lock (_jobs)
            {
                _firstError ??= error;
                _running--;
                Monitor.PulseAll(_jobs);
            }
        }
    }

    private Action? TakeJob()
    {
        lock (_jobs)
        {
            while (_jobs.Count == 0 && !_closed)
                Monitor.Wait(_jobs);
            if (!_jobs.TryDequeue(out Action? job))
                return null;
            _running++;
            Monitor.PulseAll(_jobs);
            return job;
        }
    }

    /// <summary>Lets queued jobs finish, then stops the threads.</summary>
    public void Dispose()
    {
        lock (_jobs)
        {
            _closed = true;
            Monitor.PulseAll(_jobs);
        }
        foreach (Thread thread in _threads)
            thread.Join();
    }
}
