using System.Diagnostics;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// Copies a ship's blocks out of the game over several frames, so a big ship doesn't make the game stutter. Blocks that
/// leave the ship in between (ground off, shot off) are skipped and counted. Client scene thread.
/// </summary>
internal sealed class ShipCopy(ExportJob job, Scene scene, Entity grid)
{
    private BlockReader? _reader;
    private Entity[] _blocks = [];
    private int _next;
    private int _frames;
    private TimeSpan _longestFrame;

    public ExportJob Job => job;

    /// <summary>Copies blocks for about <paramref name="budget"/>, at least one. True when all are done.</summary>
    public bool Continue(TimeSpan budget)
    {
        long start = Stopwatch.GetTimestamp();
        if (!ReferenceEquals(scene, Sessions.Client?.Scene))
            throw new InvalidOperationException("the world was closed");

        _reader ??= new BlockReader(job.Snapshot);
        bool isFirstFrame = _frames == 0;
        _frames++;
        if (isFirstFrame)
            _blocks = ChildrenNow().ToArray();
        HashSet<Entity>? stillThere = isFirstFrame ? null : ChildrenNow().ToHashSet();   // no need to check a fresh list
        TimeSpan elapsed = TimeSpan.Zero;
        for (; _next < _blocks.Length && elapsed < budget; _next++, elapsed = Stopwatch.GetElapsedTime(start))
        {
            if (stillThere?.Contains(_blocks[_next]) == false)
                job.Snapshot.LostMeanwhile++;
            else
                _reader.Read(_blocks[_next]);
        }
        _longestFrame = elapsed > _longestFrame ? elapsed : _longestFrame;

        if (_next < _blocks.Length)
            return false;
        if (job.Snapshot is { LostMeanwhile: > 0, BlockCount: 0 })
            throw new InvalidOperationException("the ship was destroyed while it was copied");
        return true;
    }

    /// <summary>Tells the log and the player how the finished copy went.</summary>
    public void Report()
    {
        ShipSnapshot ship = job.Snapshot;
        Log.Write($"Export: '{ship.Name}' - {ship.Blocks.Count - ship.MovingParts} blocks + {ship.MovingParts} moving parts, " +
            $"{ship.ArmorBlocks} armor blocks, copied in {_frames} frames ({_longestFrame.TotalMilliseconds:0.0} ms in the longest)");
        if (ship.LostMeanwhile == 0)
        {
            job.Progress.Finish(ExportStep.Copy, $"{ship.Blocks.Count:N0} parts");
            return;
        }
        Log.Write($"Export: {ship.LostMeanwhile} blocks left the ship while it was copied");
        job.Progress.Warn(ExportStep.Copy, $"{ship.LostMeanwhile:N0} blocks lost meanwhile");
    }

    private IEnumerable<Entity> ChildrenNow() => grid.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>();
}
