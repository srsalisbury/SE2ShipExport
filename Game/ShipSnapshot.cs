using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Filesystem;
using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace SE2ShipExport.Game;

/// <summary>One block, or moving part of a block, to export.</summary>
/// <param name="Model">Its model file, or null when the game has none for it.</param>
/// <param name="MeshKey">The same for blocks that look the same but for their paint: the model and the changes to it.</param>
/// <param name="Transform">Its place in the grid.</param>
/// <param name="Paint">Its paint, or null for none.</param>
/// <param name="Changes">What its build stage or its light changes on the model.</param>
/// <param name="Light">For a light block, how it shines.</param>
internal sealed record ShipBlock(string Name, FileHandle? Model, string MeshKey, NMatrix Transform, Paint? Paint,
    StageChanges Changes, LightSettings? Light = null);

/// <summary>A ship copied out of the game: everything the export thread needs, without touching the game's objects.</summary>
internal sealed class ShipSnapshot
{
    public required string Name { get; init; }

    /// <summary>Grid space to the export's frame (cockpit forward = +Z, up = +Y); identity if unknown.</summary>
    public NMatrix Frame { get; private set; } = NMatrix.Identity;
    /// <summary>The seat the frame was taken from, for the log.</summary>
    public string? FrameFrom { get; private set; }

    /// <summary>The blocks and their moving parts. Armor is not among them (<see cref="ArmorCapture"/>).</summary>
    public List<ShipBlock> Blocks { get; } = [];

    // Counts, for the log and the blueprint.
    public int ArmorBlocks { get; set; }
    /// <summary>How many of <see cref="Blocks"/> are moving parts (propellers, turbines...).</summary>
    public int MovingParts { get; set; }
    public int WithoutModelFile { get; set; }
    public int Unfinished { get; set; }
    /// <summary>Light blocks, on or off.</summary>
    public int Lights { get; set; }
    /// <summary>Blocks that left the ship (ground off, shot off) before they were copied.</summary>
    public int LostMeanwhile { get; set; }

    /// <summary>All the ship's blocks, armor included.</summary>
    public int BlockCount => Blocks.Count - MovingParts + ArmorBlocks;

    /// <summary>A snapshot without blocks yet (<see cref="ShipCopy"/> adds them), facing the way the player sits.</summary>
    /// <param name="seats">What may be the player's seat, or a character in it; the first one on this ship counts.</param>
    public static ShipSnapshot Of(Entity grid, IEnumerable<Entity?> seats)
    {
        var snapshot = new ShipSnapshot { Name = NameOf(grid) };
        foreach (Entity? seat in seats)
            if (BlockOn(grid, seat) is { } block && FrameOf(block) is { } frame)
            {
                snapshot.Frame = frame;
                snapshot.FrameFrom = block.DebugName;
                break;
            }
        return snapshot;
    }

    private static string NameOf(Entity grid)
    {
        try
        {
            string? name = grid.Get<CubeGridComponent>().DisplayName.ToString();
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch { /* fall back to the debug name */ }
        return grid.DebugName ?? "Ship";
    }

    /// <summary>The block of this grid that an entity is, or is inside of.</summary>
    private static Entity? BlockOn(Entity grid, Entity? entity)
    {
        while (entity?.TryGet<HierarchyComponent>()?.Parent is { } parent)
        {
            if (parent == grid)
                return entity;
            entity = parent;
        }
        return null;
    }

    /// <summary>The export's frame when this block's forward (VRage: -Z, as thrusters have it) is the front of the ship.</summary>
    private static NMatrix? FrameOf(Entity seat)
    {
        const float Shortest = 1e-6f;
        if (!seat.Data.TryGet(out RelativeTransform transform))
            return null;
        NMatrix m = transform.ToNumerics();
        NVector3 forward = new(-m.M31, -m.M32, -m.M33), up = new(m.M21, m.M22, m.M23);
        return forward.LengthSquared() < Shortest || up.LengthSquared() < Shortest ? null : ShipModel.FrameFromCockpit(forward, up);
    }
}
