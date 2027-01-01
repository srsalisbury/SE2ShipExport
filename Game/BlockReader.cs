using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Utils;
using NMatrix = System.Numerics.Matrix4x4;

namespace SE2ShipExport.Game;

/// <summary>Reads a ship's blocks into a snapshot, one at a time, as they look right now. Client scene thread.</summary>
internal sealed class BlockReader(ShipSnapshot snapshot)
{
    /// <summary>Moving parts of moving parts: how many levels to follow.</summary>
    private const int DeepestPart = 4;

    private readonly ContentCache _content = Singleton<FileSystem>.Instance.ContentCache;
    private readonly LimitedLog _stageErrors = new(1), _lightErrors = new(1);
    private (bool IsRead, Paint? Value) _constructionColor;   // the same for every block: read once

    /// <summary>Adds a block and its moving parts. Armor is only counted: the game keeps no model per armor block.</summary>
    public void Read(Entity entity)
    {
        if (entity.TryGet<CubeBlockComponent>() is not { } block)
            return;
        if (entity.TryGet<BlockModelComponent>() is not { } model)
        {
            snapshot.ArmorBlocks++;
            return;
        }
        if (!entity.Data.TryGet(out RelativeTransform place))
            return;

        Paint? ownPaint = block.Color?.ToPaint(), paint = ownPaint;
        BlockStage stage = ReadStage(block, model);
        StageChanges changes = stage.Changes;
        if (stage.IsUnderConstruction)
        {
            snapshot.Unfinished++;
            if ((ConstructionColor(entity) ?? ownPaint) is { } color)
                paint = color with { CoversWholeTexture = true };
        }
        LightSettings? light = Hooks.Lights.On && !stage.IsUnderConstruction ? ReadLight(entity) : null;
        if (light != null)
            snapshot.Lights++;
        if (light is { IsOn: true })
            changes = changes.WithMaterials(light.GlowingMaterials());

        string name = entity.DebugName ?? "block";
        NMatrix transform = place.ToNumerics();
        snapshot.Blocks.Add(new ShipBlock(name, FileOf(stage.Model), stage.Model + changes.Key(), transform, paint, changes, light));
        AddMovingParts(entity, name, transform, ownPaint, depth: 0);
    }

    /// <summary>
    /// Moving parts (thruster propellers and turbines, ...) are client-only child entities of the block with
    /// their own ModelComponent, placed by ChildTransformComponent relative to their parent. Exported in the
    /// pose they have right now, with the block's paint.
    /// </summary>
    private void AddMovingParts(Entity parent, string parentName, NMatrix parentTransform, Paint? paint, int depth)
    {
        if (depth > DeepestPart || parent.TryGet<HierarchyComponent>()?.Children is not { } children)
            return;
        foreach (Entity part in children)
        {
            NMatrix place;
            if (part.Data.TryGet(out RelativeTransform relative))
                place = relative.ToNumerics();
            else if (part.TryGet<ChildTransformComponent>() is { } child)
                place = child.ChildTransform.ToNumerics();
            else
                continue;
            NMatrix transform = place * parentTransform;   // row vectors: part -> parent -> grid
            string name = $"{parentName}_{part.DebugName ?? "subpart"}";
            if (part.TryGet<ModelComponent>() is { } model)
            {
                snapshot.Blocks.Add(new ShipBlock(name, FileOf(model.Model), model.Model.ToString(), transform, paint, StageChanges.None));
                snapshot.MovingParts++;
            }
            AddMovingParts(part, name, transform, paint, depth + 1);
        }
    }

    private FileHandle? FileOf(ResourceHandle model)
    {
        if (_content.TryTranslateResourceHandle(model, out FileHandle file))
            return file;
        snapshot.WithoutModelFile++;
        return null;
    }

    private BlockStage ReadStage(CubeBlockComponent block, BlockModelComponent model)
    {
        try { return StageReader.Read(block, model); }
        catch (Exception ex)
        {
            _stageErrors.Write("Export: build stage not readable, block exported finished", ex);
            return BlockStage.Finished(model);
        }
    }

    private LightSettings? ReadLight(Entity block)
    {
        try { return LightReader.Read(block); }
        catch (Exception ex)
        {
            _lightErrors.Write("Export: light block not readable, exported unlit", ex);
            return null;
        }
    }

    private Paint? ConstructionColor(Entity block)
    {
        if (!_constructionColor.IsRead)
            _constructionColor = (true, StageReader.ConstructionColor(block));
        return _constructionColor.Value;
    }
}
