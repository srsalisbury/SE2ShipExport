using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>A block's look at its current build progress.</summary>
/// <param name="Model">The model to show.</param>
/// <param name="Changes">What to hide or recolour on it.</param>
/// <param name="IsUnderConstruction">It is still drawn in the construction colour.</param>
internal readonly record struct BlockStage(ResourceHandle Model, StageChanges Changes, bool IsUnderConstruction)
{
    public static BlockStage Finished(BlockModelComponent block) => new(block.Model, StageChanges.None, false);
}

/// <summary>
/// Works out what the game's BlockModelRenderer draws for a partly built block: the stage model
/// (BlockModelComponentDefinition.QueryChanges from no previous stage, as when a block first appears) and the parts
/// the stages up to now hide or recolour. Damage-only changes and fractured / damaged models are skipped on purpose.
/// Client scene thread.
/// </summary>
internal static class StageReader
{
    private static readonly List<PartStateChange> PartChanges = [];   // reused: this runs for every block

    public static BlockStage Read(CubeBlockComponent block, BlockModelComponent model)
    {
        BlockModelComponentDefinition definition = model.Definition;
        if (definition.BuildStagesCount == 0)
            return BlockStage.Finished(model);
        PartChanges.Clear();
        var (stageModel, stage, _) = definition.QueryChanges(block.Definition, null, block.BuildProgress, PartChanges);
        PartChanges.RemoveAll(change => change.ApplyOnlyWhenDamaged);

        var hidden = new HashSet<StringId>();
        BlockModelComponentDefinition.GatherHiddenModelParts(PartChanges, hidden);
        var materials = new Dictionary<StringId, MaterialDefinition>();
        BlockModelComponentDefinition.GatherMaterialChanges(PartChanges, materials);
        var changes = new StageChanges(
            hidden.Select(part => part.ToString()).ToHashSet(StringComparer.Ordinal),
            materials.ToDictionary(change => change.Key.ToString(), change => change.Value.Guid.ToString(), StringComparer.Ordinal));

        ResourceHandle shown = stageModel is { } handle ? handle : model.Model;
        return new BlockStage(shown, changes, IsUnderConstruction: stage < definition.BuildStagesCount - 1);
    }

    /// <summary>
    /// The construction colour from the block's render configuration, or null when there is
    /// none: the game then keeps the block's own colour (still over the whole texture).
    /// </summary>
    public static Paint? ConstructionColor(Entity block)
    {
        if (!Hooks.Construction.On)
            return null;
        try
        {
            if (block.TryGet<BlockRenderComponent>() is { } render
                && Bind.ReadAs<BlockRenderConfiguration>(render, "_configuration") is { ConstructionColorOverride: { } color })
                return color.ToHSV().ToPaint();
        }
        catch (Exception ex)
        {
            Log.Write($"Export: construction colour not readable ({ex.Message}), using the blocks' own paint");
        }
        return null;
    }
}
