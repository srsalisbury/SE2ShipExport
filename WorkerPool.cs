namespace SE2ShipExport;

/// <summary>
/// A few below-normal-priority threads for the export's image work (decode, bake, encode, write), so the
/// textures are done in parallel without competing with the game. Jobs must be plain C#: no game calls (the
/// game's readers only work on the export thread, see ExportController). <see cref="Add"/> blocks while
/// <c>2 x workers</c> jobs are waiting, which keeps only a few images in memory. Plain C#, any thread.
/// </summary>
public sealed class WorkerPool : IDisposable
{
    private readonly Queue<Action> _jobs = new();
    private readonly Thread[] _threads;
    private readonly int _capacity;
    private int _running;
    private bool _closed;
    private Exception? _error;

    /// <param name="workers">Threads; default: a quarter of the cores, 1 to 4.</param>
    public WorkerPool(int? workers = null)
    {
        int n = workers ?? Math.Clamp(Environment.ProcessorCount / 4, 1, 4);
        _capacity = n * 2;
        _threads = new Thread[n];
        for (int i = 0; i < n; i++)
        {
            _threads[i] = new Thread(Run) { Name = $"SE2ShipExport worker {i + 1}", IsBackground = true, Priority = ThreadPriority.BelowNormal };
            _threads[i].Start();
        }
    }

    /// <summary>Queues a job; waits while the queue is full.</summary>
    public void Add(Action job)
    {
        lock (_jobs)
        {
            while (_jobs.Count >= _capacity && !_closed)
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
            if (_error is { } e)
            {
                _error = null;
                throw new AggregateException("A texture job failed", e);
            }
        }
    }

    /// <summary>Runs <paramref name="body"/> for every item on the pool and waits for all of them.</summary>
    public void ForEach<T>(IEnumerable<T> items, Action<T> body)
    {
        foreach (T item in items)
            Add(() => body(item));
        WaitAll();
    }

    private void Run()
    {
        while (true)
        {
            Action job;
            lock (_jobs)
            {
                while (_jobs.Count == 0 && !_closed)
                    Monitor.Wait(_jobs);
                if (_jobs.Count == 0)
                    return;
                job = _jobs.Dequeue();
                _running++;
                Monitor.PulseAll(_jobs);
            }
            try { job(); }
            catch (Exception ex) { lock (_jobs) _error ??= ex; }
            finally
            {
                lock (_jobs)
                {
                    _running--;
                    Monitor.PulseAll(_jobs);
                }
            }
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
        foreach (Thread t in _threads)
            t.Join();
    }
}
