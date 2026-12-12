using Keen.VRage.Core.Model.Data;
using Keen.VRage.Core.Model.Serialization.Binary;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Serialization.Binary;
using SE2Core;
using NVector2 = System.Numerics.Vector2;
using NVector3 = System.Numerics.Vector3;

namespace SE2ShipExport.Game;

/// <summary>
/// Turns a snapshot into a <see cref="ShipModel"/>: each distinct block model read once from its .vrm file
/// with the game's own reader (highest detail, LOD 0). Background thread: only reads content files.
/// </summary>
internal static class ModelLoader
{
    /// <param name="progress">(models read, distinct models).</param>
    public static ShipModel Build(ShipSnapshot snapshot, Action<int, int>? progress = null)
    {
        var model = new ShipModel { Name = snapshot.Name };
        int failed = 0, staged = 0, unknownLogged = 0, lightsLogged = 0;
        int distinct = snapshot.Blocks.Where(b => b.Model != null).Select(b => b.ModelKey).Distinct().Count();
        progress?.Invoke(0, distinct);
        foreach (BlockItem b in snapshot.Blocks)
        {
            if (b.Model is not { } file)
                continue;
            if (!model.Meshes.ContainsKey(b.ModelKey))
            {
                progress?.Invoke(model.Meshes.Count, distinct);
                Mesh? mesh = Load(file, out string? error, out Mesh? web, fullError: failed == 0);
                if (mesh == null)
                {
                    if (failed++ < 5)
                        Log.Write($"Export: could not read {file.Path} ({error})");
                    model.Meshes[b.ModelKey] = Empty;
                    continue;
                }
                if (b.Stage is { } stage)
                {
                    mesh = stage.Apply(mesh, out List<string> unknown);
                    web = web == null ? null : stage.Apply(web, out _);
                    staged++;
                    if (unknown.Count > 0 && unknownLogged++ < 5)
                        Log.Write($"Export: {Path.GetFileName(file.Path)}: build stage names parts the model doesn't have " +
                            $"({string.Join(", ", unknown)}); has {string.Join(", ", mesh.Parts.Select(p => p.Name))}");
                }
                model.Meshes[b.ModelKey] = mesh;
                if (web != null)
                    model.WebMeshes[b.ModelKey] = web;
            }
            model.Placements.Add(new Placement(b.Name, b.ModelKey, b.Transform, b.Paint));
            if (b.Light is { On: true } light && model.Meshes.TryGetValue(b.ModelKey, out Mesh? lit))
            {
                // At the bulb, pointing along the block's forward (VRage: -Z), in the player's colour.
                var at = NVector3.Transform(LightGlow.Centre(lit, light.GlowParts.Keys.ToList()), b.Transform);
                var forward = NVector3.Normalize(NVector3.TransformNormal(-NVector3.UnitZ, b.Transform));
                model.Lights.Add(new ShipLight(b.Name, at, forward, light.Linear,
                    light.Brightness * LightGlow.CandelaPerBrightness, light.RangeMultiplier * LightGlow.MetresPerRange,
                    light.SpotAngle is { } a ? LightGlow.SpotHalfAngle(a) : null));
                if (lightsLogged++ < 3)
                    Log.Write($"Export: light {b.Name}: colour {light.Srgb}, brightness {light.Brightness}, range x{light.RangeMultiplier}, " +
                        $"spot {light.SpotAngle?.ToString() ?? "-"}, {light.GlowParts.Count} glowing parts");
            }
        }
        Log.Write($"Export: {model.Meshes.Count} models read ({failed} failed, {snapshot.Unresolved} blocks without a model file), " +
            $"{model.WebMeshes.Count} with a lighter LOD1, {staged} build-stage variants " +
            $"({snapshot.Unfinished} unfinished blocks), {model.Lights.Count} lights on of {snapshot.Lights}");
        return model;
    }

    /// <summary>A content file's bytes (one plain read, no parsing on the content stream).</summary>
    public static byte[] ReadAll(FileHandle file)
    {
        using Stream s = file.OpenRead();
        using var copy = new MemoryStream();
        s.CopyTo(copy);
        return copy.ToArray();
    }

    private static readonly Mesh Empty = new() { Positions = Array.Empty<NVector3>(), Indices = Array.Empty<int>() };

    /// <param name="web">The game's LOD1 of the model (fewer triangles), or null when the model has one LOD.</param>
    private static Mesh? Load(FileHandle file, out string? error, out Mesh? web,
        bool fullError = false)
    {
        web = null;
        try
        {
            // Whole file into memory first, as for textures: parsing straight from the content stream failed
            // intermittently (NullReferenceException) while plain reads of the same file system kept working.
            using var s = new MemoryStream(ReadAll(file));
            using var archive = new BinaryArchiveReader(s, file.Path, leaveStreamOpen: true);
            using var reader = new VRageBinaryModelReader(archive);
            // Same order as the game's ModelResourceData.LoadFrom: model data, then the LOD's vertices and mesh.
            ModelData modelData = reader.ReadModelData();
            Mesh? full = ReadLod(reader, modelData, 0, file.Path);
            if (full == null)
            {
                error = "no LOD 0 geometry";
                return null;
            }
            if (modelData.LODs != null && modelData.LODs.Length > 1)
            {
                try { web = ReadLod(reader, modelData, 1, file.Path); }
                catch { web = null; }   // the full model still exports
            }
            error = null;
            return full;
        }
        catch (Exception ex)
        {
            error = fullError ? $"{ex} [thrown in {ex.TargetSite?.DeclaringType?.FullName}.{ex.TargetSite?.Name}]" : ex.Message;
            return null;
        }
    }

    private static Mesh? ReadLod(VRageBinaryModelReader reader, in ModelData modelData, int index, string path)
    {
        var lod = reader.ReadLOD(index);
        VertexData vd = lod.ReadVertexData();
        MeshData meshData = lod.ReadMeshData();
        if (vd.Vertices == null || vd.TriangleIndices == null || vd.TriangleIndices.Length == 0)
            return null;
        int vertexCount = vd.Vertices.Length;
        foreach (var t in vd.TriangleIndices)
            if ((uint)t >= (uint)vertexCount)
                return null; // a broken LOD: skip it rather than export garbage
        List<MeshPart> parts = Parts(meshData, modelData, vd.TriangleIndices.Length, path);
        var positions = new NVector3[vertexCount];
        for (int i = 0; i < positions.Length; i++)
            positions[i] = new NVector3(vd.Vertices[i].X, vd.Vertices[i].Y, vd.Vertices[i].Z);
        NVector2[]? uvs = null;
        if (vd.TexCoords is { } tc && tc.Length == positions.Length)
        {
            uvs = new NVector2[tc.Length];
            for (int i = 0; i < tc.Length; i++)
            {
                var t = tc[i].ToVector2();
                uvs[i] = new NVector2(t.X, t.Y);
            }
        }
        // Normals are packed like the armor's (VertexFormatHelper.PackNormalB4: two 16-bit halves).
        NVector3[]? normals = null;
        if (vd.Normals is { } nb && nb.Length == positions.Length)
        {
            normals = new NVector3[nb.Length];
            for (int i = 0; i < nb.Length; i++)
                normals[i] = ArmorBuilder.UnpackNormal(nb[i].PackedValue);
        }
        return new Mesh { Positions = positions, Normals = normals, TexCoords = uvs, Indices = vd.TriangleIndices, Parts = parts };
    }

    /// <summary>
    /// The model's parts in order: part i covers the indices after parts 0..i-1 (as the renderer's
    /// LOD.ConvertPartsAndSections lays them out), with its material Guid from the model's MaterialAssignments.
    /// </summary>
    private static List<MeshPart> Parts(in MeshData mesh, in ModelData model, int indexCount, string path)
    {
        var parts = new List<MeshPart>();
        if (mesh.Parts == null)
            return parts;
        int start = 0;
        foreach (MeshData.Part part in mesh.Parts)
        {
            string key = model.MaterialAssignments != null && model.MaterialAssignments.TryGetValue(part.Material, out Guid g)
                ? g.ToString() : "";
            parts.Add(new MeshPart(start, part.IndicesCount, key, part.PartId.Id.ToString()));
            start += part.IndicesCount;
        }
        if (start != indexCount)
        {
            Log.Write($"Export: {Path.GetFileName(path)}: parts cover {start} of {indexCount} indices - one material used");
            parts.Clear();
        }
        return parts;
    }
}
