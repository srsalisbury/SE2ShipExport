using System.Numerics;
using System.Runtime.InteropServices;

namespace SE2ShipExport;

/// <summary>
/// A mesh as the .glb files store it (KHR_mesh_quantization): 16-bit positions, 8-bit normals, float UVs and the
/// index data of each part. Made once per mesh and used by both files. Plain C#, any thread.
/// </summary>
public sealed class PackedMesh
{
    /// <summary>Bytes per vertex; glTF wants each vertex to start at a multiple of 4.</summary>
    public const int PositionStride = 8, NormalStride = 4, TexCoordStride = 8;

    /// <summary>The most vertices 16-bit indices can address (65535 itself is reserved).</summary>
    private const int MaxShortIndexed = 65535;

    private const float LargestPosition = short.MaxValue, LargestNormal = sbyte.MaxValue;

    public sealed record Part(byte[] IndexData, int IndexCount, string MaterialKey);

    public required int VertexCount { get; init; }
    public required byte[] Positions { get; init; }
    public required byte[]? Normals { get; init; }
    public required byte[]? TexCoords { get; init; }
    public required Part[] Parts { get; init; }
    public bool HasShortIndices => VertexCount <= MaxShortIndexed;

    /// <summary>Smallest and largest stored position, per axis.</summary>
    public int[] Min { get; } = [short.MaxValue, short.MaxValue, short.MaxValue];
    public int[] Max { get; } = [short.MinValue, short.MinValue, short.MinValue];

    /// <summary>Stored positions (-1 to 1) back to mesh space.</summary>
    public required Matrix4x4 Dequantize { get; init; }

    /// <summary>
    /// The mesh packed (the first call does the work), or null when it has nothing to draw or is broken
    /// (<see cref="ErrorOf"/>).
    /// </summary>
    public static PackedMesh? Of(Mesh mesh)
    {
        lock (mesh)
        {
            if (mesh.Packed == null)
            {
                // One bad model must not lose the whole file.
                try { mesh.Packed = new Outcome(Pack(mesh), null); }
                catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException) { mesh.Packed = new Outcome(null, ex.Message); }
            }
            return mesh.Packed.Mesh;
        }
    }

    /// <summary>Why a mesh could not be packed, or null when it could or nobody has tried.</summary>
    public static string? ErrorOf(Mesh mesh) => mesh.Packed?.Error;

    /// <summary>What came of packing a mesh, kept with it.</summary>
    internal sealed record Outcome(PackedMesh? Mesh, string? Error);

    private static PackedMesh? Pack(Mesh mesh)
    {
        // Only the vertices triangles use: a partly built block's hidden parts leave theirs behind.
        int[] newIndex = NumberUsedVertices(mesh, out int vertexCount);
        Part[] parts = mesh.EffectiveParts.Select(part => PackPart(mesh, part, newIndex, vertexCount)).OfType<Part>().ToArray();
        if (parts.Length == 0)
            return null;

        Vector3[] positions = Used(mesh.Positions)!;
        Vector3 min = positions.Aggregate(Vector3.Min), max = positions.Aggregate(Vector3.Max);
        Vector3 centre = (min + max) / 2f, size = max - min;
        // One scale for all axes, so normals stay as they are.
        float scale = MathF.Max(1e-6f, MathF.Max(size.X, MathF.Max(size.Y, size.Z)) / 2f);
        var packed = new PackedMesh
        {
            VertexCount = vertexCount,
            Parts = parts,
            Positions = new byte[(long)vertexCount * PositionStride],
            Normals = Used(mesh.Normals) is { } normals ? PackNormals(normals) : null,
            // glTF and the game both put UV (0, 0) at the image's top left: no flip (unlike the OBJ).
            TexCoords = Used(mesh.TexCoords) is { } texCoords ? MemoryMarshal.AsBytes(texCoords.AsSpan()).ToArray() : null,
            Dequantize = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(centre),
        };
        packed.StorePositions(positions, centre, scale);
        return packed;

        // Null also for data that doesn't match the positions.
        T[]? Used<T>(T[]? all) =>
            all?.Length != newIndex.Length ? null
            : vertexCount == all.Length ? all
            : all.Where((_, vertex) => newIndex[vertex] >= 0).ToArray();
    }

    /// <summary>For each vertex its number among the used ones, or -1 when no triangle uses it.</summary>
    private static int[] NumberUsedVertices(Mesh mesh, out int usedCount)
    {
        var used = new bool[mesh.Positions.Length];
        foreach (MeshPart part in mesh.EffectiveParts)
            for (int i = part.Start; i < Math.Min(part.Start + part.Count, mesh.Indices.Length); i++)
                used[mesh.Indices[i]] = true;
        int count = 0;
        int[] numbers = Array.ConvertAll(used, isUsed => isUsed ? count++ : -1);
        usedCount = count;
        return numbers;
    }

    /// <summary>A part's triangles, or null when it has none.</summary>
    private static Part? PackPart(Mesh mesh, MeshPart part, int[] newIndex, int vertexCount)
    {
        int triangles = Math.Min(part.Count, mesh.Indices.Length - part.Start) / 3;
        if (triangles <= 0)
            return null;
        var indices = new int[triangles * 3];
        for (int i = 0; i < indices.Length; i += 3)
        {
            // The game's triangles are clockwise (Direct3D); glTF's front faces are counter-clockwise.
            indices[i] = newIndex[mesh.Indices[part.Start + i]];
            indices[i + 1] = newIndex[mesh.Indices[part.Start + i + 2]];
            indices[i + 2] = newIndex[mesh.Indices[part.Start + i + 1]];
        }
        byte[] data = vertexCount <= MaxShortIndexed
            ? MemoryMarshal.AsBytes(Array.ConvertAll(indices, index => (ushort)index).AsSpan()).ToArray()
            : MemoryMarshal.AsBytes(indices.AsSpan()).ToArray();
        return new Part(data, indices.Length, part.MaterialKey);
    }

    private void StorePositions(Vector3[] positions, Vector3 centre, float scale)
    {
        const int ShortsPerPosition = PositionStride / sizeof(short);
        Span<short> stored = MemoryMarshal.Cast<byte, short>(Positions);
        for (int vertex = 0; vertex < positions.Length; vertex++)
        {
            Vector3 normalized = (positions[vertex] - centre) / scale * LargestPosition;
            for (int axis = 0; axis < 3; axis++)
            {
                var value = (short)Math.Clamp((int)MathF.Round(normalized[axis]), -short.MaxValue, short.MaxValue);
                stored[vertex * ShortsPerPosition + axis] = value;
                Min[axis] = Math.Min(Min[axis], value);
                Max[axis] = Math.Max(Max[axis], value);
            }
        }
    }

    private static byte[] PackNormals(Vector3[] normals)
    {
        var packed = new byte[(long)normals.Length * NormalStride];
        for (int vertex = 0; vertex < normals.Length; vertex++)
        {
            Vector3 normal = normals[vertex].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[vertex]) : Vector3.UnitY;
            for (int axis = 0; axis < 3; axis++)
                packed[vertex * NormalStride + axis] =
                    (byte)(sbyte)Math.Clamp((int)MathF.Round(normal[axis] * LargestNormal), -sbyte.MaxValue, sbyte.MaxValue);
        }
        return packed;
    }
}
