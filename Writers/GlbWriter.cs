using System.Text;

namespace SE2ShipExport;

/// <summary>
/// Writes a ship as binary glTF 2.0 (.glb), the web / mobile format (three.js, model-viewer, Blender, phones). The
/// file is a header, a JSON chunk describing the scene (<see cref="GltfScene"/>) and a binary chunk with the geometry
/// and images it refers to. Plain C#, background thread.
/// </summary>
public static class GlbWriter
{
    public sealed record Result(long Bytes, int Meshes, int Nodes, int Triangles, int Images, long ImageBytes)
    {
        /// <summary>Meshes that had to be left out, each with the reason. Normally empty.</summary>
        public required IReadOnlyList<string> MeshErrors { get; init; }
    }

    /// <summary>A .glb holds its lengths in 32 bits.</summary>
    private const long MaxBytes = uint.MaxValue;

    private const uint Magic = 0x46546C67, FormatVersion = 2;              // "glTF"
    private const uint JsonChunk = 0x4E4F534A, BinaryChunk = 0x004E4942;   // "JSON", "BIN"
    private const int HeaderSize = 12, ChunkHeaderSize = 8;

    /// <param name="web">The light file for phones: the lighter meshes and the small textures.</param>
    /// <param name="pool">Packs the meshes in parallel; null packs them here.</param>
    public static Result Write(ShipModel model, string path, bool web, WorkerPool? pool = null)
    {
        var meshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        foreach (Placement placement in model.Placements)
            if (model.MeshFor(placement.MeshKey, web) is { } mesh)
                meshes.TryAdd(placement.MeshKey, mesh);
        (pool ?? WorkerPool.Inline).ForEach(meshes.Values, mesh => PackedMesh.Of(mesh));

        var scene = new GltfScene(model, web);
        byte[] json = Encoding.UTF8.GetBytes(scene.ToJson());
        long jsonSize = GltfScene.Padded(json.Length);
        long totalSize = HeaderSize + ChunkHeaderSize + jsonSize + ChunkHeaderSize + scene.BinarySize;
        if (totalSize > MaxBytes)
            throw new InvalidOperationException($"the ship needs {totalSize >> 20:N0} MB, more than a .glb can hold (4,096 MB)");

        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(Magic);
            file.Write(FormatVersion);
            file.Write((uint)totalSize);

            file.Write((uint)jsonSize);
            file.Write(JsonChunk);
            WritePadded(file, json, (byte)' ');

            file.Write((uint)scene.BinarySize);
            file.Write(BinaryChunk);
            foreach (byte[] data in scene.Binary)
                WritePadded(file, data, 0);
        }
        return new Result(totalSize, scene.MeshCount, scene.NodeCount, scene.Triangles, scene.ImageCount, scene.ImageBytes)
        {
            MeshErrors = meshes.Where(entry => PackedMesh.ErrorOf(entry.Value) != null)
                .Select(entry => $"{entry.Key}: {PackedMesh.ErrorOf(entry.Value)}").ToList(),
        };
    }

    private static void WritePadded(BinaryWriter file, byte[] data, byte padding)
    {
        file.Write(data);
        for (long i = data.Length; i < GltfScene.Padded(data.Length); i++)
            file.Write(padding);
    }
}
