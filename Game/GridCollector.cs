using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using NMatrix = System.Numerics.Matrix4x4;
using NVector4 = System.Numerics.Vector4;

namespace SE2ShipExport.Game;

/// <summary>
/// One block to export: its model file (null when the handle has no file), placement in the grid, paint (raw
/// ColorHSV values) and, for a partly built block, what its build stage hides or recolours.
/// </summary>
internal sealed record BlockItem(string Name, FileHandle? Model, string ModelKey, NMatrix Transform, NVector4? Paint,
    StageChanges? Stage = null, LightRead? Light = null);

/// <summary>What the engine thread copies out of the game for one export.</summary>
internal sealed class ShipSnapshot
{
    public required string Name { get; init; }
    public List<BlockItem> Blocks { get; } = new();
    public int ArmorBlocks { get; set; }
    public int Unresolved { get; set; }
    /// <summary>Moving parts (propellers, turbines...) included in <see cref="Blocks"/>.</summary>
    public int Subparts { get; set; }
    /// <summary>Blocks not fully built (exported at their build stage, in construction colour).</summary>
    public int Unfinished { get; set; }
    /// <summary>Light blocks read (on or off).</summary>
    public int Lights { get; set; }
    public int DistinctModels => Blocks.Select(b => b.ModelKey).Distinct().Count();
    /// <summary>Grid space to the export's frame (cockpit forward = +Z, up = +Y); identity if unknown.</summary>
    public NMatrix Frame { get; set; } = NMatrix.Identity;
    /// <summary>The block the frame was taken from, for the log.</summary>
    public string? FrameFrom { get; set; }
}

/// <summary>Reads a grid's blocks on the engine (client scene) thread.</summary>
internal static class GridCollector
{
    /// <summary>
    /// Orients the export by the seat the player sits in: its forward (VRage: -Z row of the block's transform, the
    /// way thrusters point their flames back along) becomes the front. Walks up from the seated entity to the
    /// block that is a direct child of the grid.
    /// </summary>
    public static void SetFrame(ShipSnapshot snapshot, Entity grid, params Entity?[] candidates)
    {
        // The first candidate on this grid wins (the camera's observed entity, then the controlled seat).
        foreach (Entity? seated in candidates)
            if (snapshot.FrameFrom == null)
                TrySetFrame(snapshot, grid, seated);
    }

    private static void TrySetFrame(ShipSnapshot snapshot, Entity grid, Entity? seated)
    {
        for (Entity? e = seated; e != null; e = e.TryGet<HierarchyComponent>()?.Parent)
        {
            Entity? parent = e.TryGet<HierarchyComponent>()?.Parent;
            if (parent != grid)
                continue;
            if (!e.Data.TryGet<RelativeTransform>(out RelativeTransform rt))
                return;
            NMatrix m = ToNumerics(rt);
            var forward = new System.Numerics.Vector3(-m.M31, -m.M32, -m.M33);
            var up = new System.Numerics.Vector3(m.M21, m.M22, m.M23);
            if (forward.LengthSquared() < 1e-6f || up.LengthSquared() < 1e-6f)
                return;
            snapshot.Frame = ShipModel.FrameFromCockpit(forward, up);
            snapshot.FrameFrom = e.DebugName;
            return;
        }
    }

    public static ShipSnapshot Collect(Entity grid)
    {
        var snapshot = new ShipSnapshot { Name = ShipName(grid) };
        if (grid.TryGet<HierarchyComponent>()?.Children is not { } children)
            return snapshot;
        ContentCache cache = Singleton<FileSystem>.Instance.ContentCache;
        int stageErrors = 0, lightErrors = 0;
        NVector4? construction = null;
        bool constructionRead = false;
        foreach (Entity child in children)
        {
            if (child.TryGet<CubeBlockComponent>() is not { } block)
                continue;
            // Armor has no per-block model: the game meshes it per grid sector (phase B).
            if (child.TryGet<BlockModelComponent>() is not { } model)
            {
                snapshot.ArmorBlocks++;
                continue;
            }
            if (!child.Data.TryGet<RelativeTransform>(out RelativeTransform rt))
                continue;
            // Partly built blocks: the stage's model and part changes, as the game draws them (not damage).
            BlockStage stage;
            try { stage = StageReader.Read(block, model); }
            catch (Exception ex)
            {
                if (stageErrors++ == 0)
                    Log.Write($"Export: build stage not readable, block exported finished: {ex.Message}");
                stage = new BlockStage(model.Model, null, false);
            }
            ResourceHandle handle = stage.Model;
            FileHandle? file = cache.TryTranslateResourceHandle(handle, out FileHandle f) ? f : null;
            if (file == null)
                snapshot.Unresolved++;
            // The shader uses the ColorHSV values as offsets on the texture (PaintBaker), so keep them raw.
            NVector4? paint = null;
            if (block.Color is { } hsv)
                paint = new NVector4(hsv.Values.X, hsv.Values.Y, hsv.Values.Z, hsv.Values.W);
            NVector4? blockPaint = paint;
            if (stage.UnderConstruction)
            {
                snapshot.Unfinished++;
                if (!constructionRead)
                {
                    construction = StageReader.ConstructionColour(child);
                    constructionRead = true;
                }
                if ((construction ?? paint) is { } c)
                    blockPaint = StageChanges.ConstructionPaint(c);
            }
            // Light blocks: the glowing parts in the light's colour while it is on, and the light itself.
            StageChanges? changes = stage.Changes;
            LightRead? light = null;
            if (Hooks.Lights.On && !stage.UnderConstruction)
            {
                try { light = LightReader.Read(child); }
                catch (Exception ex)
                {
                    if (lightErrors++ == 0)
                        Log.Write($"Export: light block not readable, exported unlit: {ex.Message}");
                }
                if (light != null)
                {
                    snapshot.Lights++;
                    if (light.On && light.GlowParts.Count > 0)
                    {
                        var materials = new Dictionary<string, string>(changes?.Materials ?? new Dictionary<string, string>(), StringComparer.Ordinal);
                        foreach (var (part, guid) in light.GlowParts)
                            materials[part] = LightGlow.Key(guid, light.Srgb);
                        changes = new StageChanges(changes?.Hidden ?? Array.Empty<string>(), materials);
                    }
                }
            }
            string name = child.DebugName ?? "block";
            NMatrix blockTransform = ToNumerics(rt);
            snapshot.Blocks.Add(new BlockItem(name, file, handle.ToString() + (changes?.Key() ?? ""),
                blockTransform, blockPaint, changes, light));
            AddSubparts(snapshot, cache, child, name, blockTransform, paint, 0);
        }
        return snapshot;
    }

    /// <summary>
    /// Moving parts (thruster propellers and turbines, ...) are client-only child entities of the block with
    /// their own ModelComponent, placed by ChildTransformComponent relative to their parent. Exported in the
    /// pose they have right now, with the block's paint.
    /// </summary>
    private static void AddSubparts(ShipSnapshot snapshot, ContentCache cache, Entity parent, string parentName,
        NMatrix parentTransform, NVector4? paint, int depth)
    {
        if (depth > 4 || parent.TryGet<HierarchyComponent>()?.Children is not { } children)
            return;
        foreach (Entity sub in children)
        {
            NMatrix? local = null;
            if (sub.Data.TryGet<RelativeTransform>(out RelativeTransform rt))
                local = ToNumerics(rt);
            else if (sub.TryGet<ChildTransformComponent>() is { } ct)
                local = ToNumerics(ct.ChildTransform);
            if (local == null)
                continue;
            NMatrix transform = local.Value * parentTransform;   // row vectors: sub -> parent -> grid
            string name = $"{parentName}_{sub.DebugName ?? "subpart"}";
            if (sub.TryGet<ModelComponent>() is { } model)
            {
                ResourceHandle handle = model.Model;
                FileHandle? file = cache.TryTranslateResourceHandle(handle, out FileHandle f) ? f : null;
                if (file == null)
                    snapshot.Unresolved++;
                snapshot.Blocks.Add(new BlockItem(name, file, handle.ToString(), transform, paint));
                snapshot.Subparts++;
            }
            AddSubparts(snapshot, cache, sub, name, transform, paint, depth + 1);
        }
    }

    private static string ShipName(Entity grid)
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

    /// <summary>VRage matrices are row-vector (v * M, translation in row 4), like System.Numerics.</summary>
    private static NMatrix ToNumerics(in RelativeTransform rt)
    {
        Matrix m = rt;
        return new NMatrix(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
    }
}
