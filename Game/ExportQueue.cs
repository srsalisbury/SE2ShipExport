using Keen.VRage.Library.Memory;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>A ship on its way through the export.</summary>
/// <param name="Armor">Its hull, or null when that can't be read. Whoever ends the job disposes it.</param>
internal sealed record ExportJob(ShipSnapshot Snapshot, ArmorCapture? Armor, ExportProgress Progress);

/// <summary>
/// The copied ships waiting for their export, one at a time, and the thread that works through them. The thread starts when
/// there is work and ends when the queue is empty.
/// </summary>
/// <remarks>
/// It is a thread of our own, not one from the thread pool: the game's file readers allocate from a per-thread
/// BumpAllocator that must be initialized on that thread. Pool threads the game hasn't used yet don't have one, and every
/// model read on them failed (NullReferenceException in BumpAllocator.Allocate). For the same reason all reads of game
/// files stay on this thread; the worker pool only gets plain data.
/// </remarks>
internal static class ExportQueue
{
    private static readonly Queue<ExportJob> Jobs = new();   // also the lock
    private static bool _hasThread;

    /// <summary>Any thread: queues a copied ship and makes sure the export thread runs.</summary>
    public static void Add(ExportJob job)
    {
        lock (Jobs)
        {
            Jobs.Enqueue(job);
            if (_hasThread)
                return;
            _hasThread = true;
        }
        try
        {
            new Thread(Work) { Name = "SE2ShipExport", IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        }
        catch (Exception ex)
        {
            Log.Write($"Export: could not start the export thread: {ex.Message}");
            FailAll("Could not start the export: see the plugin log.");   // the next key press tries again
        }
    }

    /// <summary>The export thread.</summary>
    private static void Work()
    {
        BumpAllocator? allocator = null;
        try
        {
            allocator = BumpAllocator.Instance;
            if (!allocator.Initialized)
                allocator.Initialize();
            using var pool = new WorkerPool();
            using var gpu = new GpuDecoder(Log.Write);
            Dds.Gpu = gpu;
            try
            {
                while (TakeJob() is { } job)
                    new ExportPipeline(job, pool).Run();
            }
            finally
            {
                if (ReferenceEquals(Dds.Gpu, gpu))   // the next export thread may have put its own there already
                    Dds.Gpu = null;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Export thread failed: {ex}");
            FailAll("Export failed: see the plugin log.");
        }
        finally
        {
            try { allocator?.Dispose(); }
            catch (Exception ex) { Log.Write($"Export: allocator release failed: {ex.Message}"); }
            Log.Flush();
        }
    }

    /// <summary>The next job, or null when there is none: the thread then counts as stopped.</summary>
    private static ExportJob? TakeJob()
    {
        lock (Jobs)
        {
            if (Jobs.TryDequeue(out ExportJob? job))
                return job;
            _hasThread = false;
            return null;
        }
    }

    private static void FailAll(string reason)
    {
        while (TakeJob() is { } job)
        {
            job.Armor?.Dispose();
            job.Progress.Fail(reason);
        }
    }
}
