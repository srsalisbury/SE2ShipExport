using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Utils;
using SE2Core;
using NVector4 = System.Numerics.Vector4;

namespace SE2ShipExport.Game;

/// <summary>A block's look at its current build progress: the model to use, part changes, construction colour.</summary>
internal readonly record struct BlockStage(ResourceHandle Model, StageChanges? Changes, bool UnderConstruction);

/// <summary>
/// Works out what the game's BlockModelRenderer draws for a partly built block (engine thread): the stage model
/// (BlockModelComponentDefinition.QueryChanges from no previous stage, as when a block first appears), the parts
/// the stages up to now hide or recolour, and whether it is still drawn in construction colour. Damage-only
/// changes and fractured / damaged models are skipped on purpose.
/// </summary>
internal static class StageReader
{
    private static readonly List<PartStateChange> Changes = new();

    public static BlockStage Read(CubeBlockComponent block, BlockModelComponent model)
    {
        BlockModelComponentDefinition def = model.Definition;
        if (def.BuildStagesCount == 0)
            return new BlockStage(model.Model, null, false);
        Changes.Clear();
        var (newModel, stage, _) = def.QueryChanges(block.Definition, null, block.BuildProgress, Changes);
        Changes.RemoveAll(c => c.ApplyOnlyWhenDamaged);

        var hidden = new HashSet<StringId>();
        BlockModelComponentDefinition.GatherHiddenModelParts(Changes, hidden);
        var materials = new Dictionary<StringId, Keen.VRage.Core.Render.Materials.MaterialDefinition>();
        BlockModelComponentDefinition.GatherMaterialChanges(Changes, materials);
        var changes = new StageChanges(
            hidden.Select(h => h.ToString()).ToHashSet(StringComparer.Ordinal),
            materials.ToDictionary(m => m.Key.ToString(), m => m.Value.Guid.ToString(), StringComparer.Ordinal));

        ResourceHandle handle = newModel is { } stageModel ? stageModel : model.Model;
        return new BlockStage(handle, changes.IsEmpty ? null : changes, stage < def.BuildStagesCount - 1);
    }

    /// <summary>
    /// The construction colour (ColorHSV values) from the block's render configuration, or null when there is
    /// none: the game then keeps the block's own colour (still over the whole texture).
    /// </summary>
    public static NVector4? ConstructionColour(Entity blockEntity)
    {
        try
        {
            if (blockEntity.TryGet<BlockRenderComponent>() is { } render
                && Bind.ReadAs<BlockRenderConfiguration>(render, "_configuration") is { ConstructionColorOverride: { } c })
            {
                var hsv = c.ToHSV();
                return new NVector4(hsv.Values.X, hsv.Values.Y, hsv.Values.Z, hsv.Values.W);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Export: construction colour not readable ({ex.Message}), using the blocks' own paint");
        }
        return null;
    }
}
