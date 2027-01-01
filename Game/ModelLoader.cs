using SE2Core;
using NVector3 = System.Numerics.Vector3;

namespace SE2ShipExport.Game;

/// <summary>
/// Turns a snapshot into a <see cref="ShipModel"/>: reads each distinct block model once and places its copies, and adds a
/// light for every light block that is on. Export thread.
/// </summary>
internal sealed class ModelLoader
{
    private static readonly Mesh Empty = new() { Positions = [], Indices = [] };

    private readonly ShipSnapshot _snapshot;
    private readonly ShipModel _model;
    private readonly LimitedLog _unreadable = new(5), _unknownParts = new(5), _lights = new(3);
    private int _changedModels;

    private ModelLoader(ShipSnapshot snapshot)
    {
        _snapshot = snapshot;
        _model = new ShipModel { Name = snapshot.Name };
    }

    /// <param name="progress">(models read, distinct models).</param>
    /// <returns>The ship, and how many models could not be read: their blocks are missing from it.</returns>
    public static (ShipModel Model, int Unreadable) Load(ShipSnapshot snapshot, Action<int, int>? progress = null)
    {
        var loader = new ModelLoader(snapshot);
        loader.LoadAll(progress);
        return (loader._model, loader._unreadable.Count);
    }

    private void LoadAll(Action<int, int>? progress)
    {
        int distinct = _snapshot.Blocks.Where(block => block.Model != null).Select(block => block.MeshKey).Distinct().Count();
        foreach (ShipBlock block in _snapshot.Blocks.Where(block => block.Model != null))
        {
            if (!_model.Meshes.ContainsKey(block.MeshKey))
            {
                progress?.Invoke(_model.Meshes.Count, distinct);
                LoadMesh(block);
            }
            Mesh mesh = _model.Meshes[block.MeshKey];
            if (ReferenceEquals(mesh, Empty))
                continue;
            _model.Placements.Add(new Placement(block.Name, block.MeshKey, block.Transform, block.Paint));
            if (block.Light is { IsOn: true } light)
                AddLight(block, light, mesh);
        }
        Log.Write($"Export: {_model.Meshes.Count} models read ({_unreadable.Count} failed, " +
            $"{_snapshot.WithoutModelFile} blocks without a model file), " +
            $"{_model.WebMeshes.Count} with a lighter LOD1, {_changedModels} build-stage variants " +
            $"({_snapshot.Unfinished} unfinished blocks), {_model.Lights.Count} lights on of {_snapshot.Lights}");
    }

    /// <summary>Adds the block's mesh as it looks at its build stage, or <see cref="Empty"/> when it can't be read.</summary>
    private void LoadMesh(ShipBlock block)
    {
        string path = block.Model!.Value.Path;
        BlockModel model;
        try
        {
            model = BlockModel.Read(block.Model.Value);
        }
        catch (Exception ex)
        {
            _unreadable.Write($"Export: could not read {path}", ex);
            _model.Meshes[block.MeshKey] = Empty;
            return;
        }
        if (!block.Changes.IsEmpty)
        {
            model = model.With(block.Changes, out List<string> unknownParts);
            _changedModels++;
            if (unknownParts.Count > 0)
                _unknownParts.Write($"Export: {Path.GetFileName(path)}: build stage names parts the model doesn't have " +
                    $"({string.Join(", ", unknownParts)}); has {string.Join(", ", model.Full.Parts.Select(part => part.Name))}");
        }
        _model.Meshes[block.MeshKey] = model.Full;
        if (model.Web != null)
            _model.WebMeshes[block.MeshKey] = model.Web;
    }

    /// <summary>A light at the block's bulb, pointing along its forward (VRage: -Z), in the player's colour.</summary>
    private void AddLight(ShipBlock block, LightSettings light, Mesh mesh)
    {
        NVector3 bulb = NVector3.Transform(LightGlow.Centre(mesh, light.GlowParts.Keys.ToList()), block.Transform);
        NVector3 forward = NVector3.Normalize(NVector3.TransformNormal(-NVector3.UnitZ, block.Transform));
        _model.Lights.Add(new ShipLight(block.Name, bulb, forward, light.Linear,
            light.Brightness * LightGlow.CandelaPerBrightness, light.RangeMultiplier * LightGlow.MetresPerRange,
            light.SpotAngle is { } angle ? LightGlow.SpotHalfAngle(angle) : null));
        _lights.Write($"Export: light {block.Name}: colour {light.Srgb}, brightness {light.Brightness}, range x{light.RangeMultiplier}, " +
            $"spot {light.SpotAngle?.ToString() ?? "-"}, {light.GlowParts.Count} glowing parts");
    }
}
