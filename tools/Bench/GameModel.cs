using System.Numerics;
using Keen.VRage.Core.Model.Data;
using Keen.VRage.Core.Model.Serialization.Binary;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Library.Serialization.Binary;
using Keen.VRage.Library.Utils;

namespace SE2ShipExport.Bench;

/// <summary>A block model read as Game\ModelLoader reads it: full detail, and the lighter LOD 1 when there is one.</summary>
internal sealed record GameModel(string Name, Mesh Full, Mesh? Web)
{
    /// <summary>The first <paramref name="count"/> undamaged block models, by path.</summary>
    public static List<GameModel> LoadFirst(string content, int count)
    {
        // What the game sets up at startup for its readers.
        Singleton<MetadataManager>.Instance.PushContext(typeof(BinaryArchiveReader).Assembly, typeof(VRageBinaryModelReader).Assembly);
        if (!BumpAllocator.Instance.Initialized)
            BumpAllocator.Instance.Initialize();
        return Directory.EnumerateFiles(Path.Combine(content, "Blocks"), "*.vrm", SearchOption.AllDirectories)
            .Where(file => file.Contains("NonFractured"))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(Load).OfType<GameModel>().Take(count).ToList();
    }

    private static GameModel? Load(string file)
    {
        using var archive = new BinaryArchiveReader(new MemoryStream(File.ReadAllBytes(file)), file, leaveStreamOpen: true);
        using var reader = new VRageBinaryModelReader(archive);
        ModelData model = reader.ReadModelData();
        return ReadLod(reader, model, 0) is { } full
            ? new GameModel(Path.GetFileNameWithoutExtension(file), full, model.LODs.Length > 1 ? ReadLod(reader, model, 1) : null)
            : null;
    }

    private static Mesh? ReadLod(VRageBinaryModelReader reader, in ModelData model, int level)
    {
        var lod = reader.ReadLOD(level);
        VertexData vertices = lod.ReadVertexData();
        MeshData mesh = lod.ReadMeshData();
        if (vertices.Vertices == null || vertices.TriangleIndices is not { Length: > 0 } indices)
            return null;
        var parts = new List<MeshPart>();
        int start = 0;
        foreach (MeshData.Part part in mesh.Parts)
        {
            bool known = model.MaterialAssignments != null && model.MaterialAssignments.ContainsKey(part.Material);
            parts.Add(new MeshPart(start, part.IndicesCount, known ? model.MaterialAssignments![part.Material].ToString() : ""));
            start += part.IndicesCount;
        }
        return new Mesh
        {
            Positions = vertices.Vertices.Select(vertex => new Vector3(vertex.X, vertex.Y, vertex.Z)).ToArray(),
            Normals = vertices.Normals?.Select(normal => GameVertexFormat.UnpackNormal(normal.PackedValue)).ToArray(),
            TexCoords = vertices.TexCoords?.Select(packed => packed.ToVector2()).Select(uv => new Vector2(uv.X, uv.Y)).ToArray(),
            Indices = indices,
            Parts = parts,
        };
    }
}
