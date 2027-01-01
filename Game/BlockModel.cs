using Keen.VRage.Core.Model.Data;
using Keen.VRage.Core.Model.Serialization.Binary;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Serialization.Binary;
using SE2Core;
using NVector3 = System.Numerics.Vector3;

namespace SE2ShipExport.Game;

/// <summary>A block model from its .vrm file, read with the game's own reader. Export thread.</summary>
/// <param name="Full">The highest detail (LOD 0).</param>
/// <param name="Web">The game's LOD 1, with fewer triangles, or null when the model has one LOD.</param>
internal sealed record BlockModel(Mesh Full, Mesh? Web)
{
    /// <exception cref="Exception">The file can't be read.</exception>
    public static BlockModel Read(FileHandle file)
    {
        using var content = new MemoryStream(file.ReadAllBytes());
        using var archive = new BinaryArchiveReader(content, file.Path, leaveStreamOpen: true);
        using var reader = new VRageBinaryModelReader(archive);
        // Same order as the game's ModelResourceData.LoadFrom: model data, then the LOD's vertices and mesh.
        ModelData model = reader.ReadModelData();
        Mesh full = ReadLod(reader, model, 0, file.Path) ?? throw new InvalidDataException("no LOD 0 geometry");
        Mesh? web = null;
        if (model.LODs is { Length: > 1 })
        {
            try { web = ReadLod(reader, model, 1, file.Path); }
            catch { /* the full model still exports */ }
        }
        return new BlockModel(full, web);
    }

    /// <summary>The model at a build stage (<see cref="StageChanges.Apply"/>).</summary>
    public BlockModel With(StageChanges changes, out List<string> unknownParts) =>
        new(changes.Apply(Full, out unknownParts), Web == null ? null : changes.Apply(Web, out _));

    /// <summary>Null when the LOD is empty or broken: better left out than exported as garbage.</summary>
    private static Mesh? ReadLod(VRageBinaryModelReader reader, in ModelData model, int level, string path)
    {
        var lod = reader.ReadLOD(level);
        VertexData vertices = lod.ReadVertexData();   // the order of these two is the file's
        MeshData mesh = lod.ReadMeshData();
        if (vertices.Vertices is not { } positions || vertices.TriangleIndices is not { Length: > 0 } indices)
            return null;
        if (indices.Any(index => (uint)index >= (uint)positions.Length))
            return null;
        return new Mesh
        {
            Positions = Array.ConvertAll(positions, position => new NVector3(position.X, position.Y, position.Z)),
            Normals = vertices.Normals is { } normals && normals.Length == positions.Length
                ? Array.ConvertAll(normals, normal => GameVertexFormat.UnpackNormal(normal.PackedValue)) : null,
            TexCoords = vertices.TexCoords is { } texCoords && texCoords.Length == positions.Length
                ? Array.ConvertAll(texCoords, texCoord => texCoord.ToVector2().ToNumerics()) : null,
            Indices = indices,
            Parts = PartsOf(mesh, model, indices.Length, path),
        };
    }

    /// <summary>
    /// The model's parts in order, each with its material Guid from the model's MaterialAssignments. They cover the indices
    /// one after the other, as the renderer's LOD.ConvertPartsAndSections lays them out.
    /// </summary>
    private static List<MeshPart> PartsOf(in MeshData mesh, in ModelData model, int indexCount, string path)
    {
        var parts = new List<MeshPart>();
        int start = 0;
        foreach (MeshData.Part part in mesh.Parts ?? [])
        {
            bool isAssigned = model.MaterialAssignments != null && model.MaterialAssignments.ContainsKey(part.Material);
            string material = isAssigned ? model.MaterialAssignments![part.Material].ToString() : "";
            parts.Add(new MeshPart(start, part.IndicesCount, material, part.PartId.Id.ToString()));
            start += part.IndicesCount;
        }
        if (parts.Count == 0 || start == indexCount)
            return parts;
        Log.Write($"Export: {Path.GetFileName(path)}: parts cover {start} of {indexCount} indices - one material used");
        return [];
    }
}
