using Xunit;

namespace SE2ShipExport.Tests;

public class WorkerPoolTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Ranges_cover_every_number_once(int workers)
    {
        using var pool = new WorkerPool(workers);
        var visits = new int[130];
        pool.ForRanges(visits.Length, perJob: 64, (first, end) =>
        {
            for (int i = first; i < end; i++)
                Interlocked.Increment(ref visits[i]);
        });
        Assert.All(visits, count => Assert.Equal(1, count));
    }

    [Fact]
    public void Runs_every_job_and_reports_a_failure_once()
    {
        using var pool = new WorkerPool(3);
        int done = 0;
        pool.ForEach(Enumerable.Range(0, 100), _ => Interlocked.Increment(ref done));
        Assert.Equal(100, done);

        pool.Add(() => throw new InvalidOperationException("boom"));
        var error = Assert.Throws<AggregateException>(pool.WaitAll);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        pool.WaitAll();   // the error was reported; the pool keeps working
    }

    [Fact]
    public void Without_threads_a_job_runs_at_once()
    {
        bool hasRun = false;
        WorkerPool.Inline.Add(() => hasRun = true);
        Assert.True(hasRun);
    }
}
