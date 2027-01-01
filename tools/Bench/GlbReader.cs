using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace SE2ShipExport.Bench;

/// <summary>Reads the .glb files the exporter writes (up to 2 GB), to check them.</summary>
internal sealed class GlbReader
{
    /// <summary>A placed mesh; its primitives are the JSON to pass to the other methods.</summary>
    public sealed record Part(string Name, Matrix4x4 Transform, JsonElement[] Primitives);

    public readonly record struct Vertex(Vector3 Position, int PackedNormal, Vector2 TexCoord);

    private const int JsonSizeAt = 12, JsonAt = 20, ChunkHeaderSize = 8, UnsignedShort = 5123;

    private readonly byte[] _file;
    private readonly JsonElement _json;
    private readonly int _binaryAt;

    public GlbReader(string path)
    {
        _file = File.ReadAllBytes(path);
        int jsonSize = BitConverter.ToInt32(_file, JsonSizeAt);
        _json = JsonDocument.Parse(_file.AsMemory(JsonAt, jsonSize)).RootElement;
        _binaryAt = JsonAt + jsonSize + ChunkHeaderSize;
    }

    public int MaterialCount => _json.GetProperty("materials").GetArrayLength();

    public IEnumerable<Part> Parts() =>
        from node in _json.GetProperty("nodes").EnumerateArray()
        where node.TryGetProperty("mesh", out _)
        let mesh = Item("meshes", node.GetProperty("mesh"))
        select new Part(node.GetProperty("name").GetString()!, TransformOf(node),
            mesh.GetProperty("primitives").EnumerateArray().ToArray());

    public string MaterialName(JsonElement primitive) =>
        primitive.TryGetProperty("material", out JsonElement material) ? Item("materials", material).GetProperty("name").GetString()! : "";

    public int[] Indices(JsonElement primitive)
    {
        JsonElement accessor = Item("accessors", primitive.GetProperty("indices"));
        bool isShort = accessor.GetProperty("componentType").GetInt32() == UnsignedShort;
        int start = StartOf(accessor);
        return Enumerable.Range(0, accessor.GetProperty("count").GetInt32())
            .Select(i => isShort ? BitConverter.ToUInt16(_file, start + i * 2) : BitConverter.ToInt32(_file, start + i * 4)).ToArray();
    }

    /// <summary>Positions as stored (-1 to 1: the part's transform scales them).</summary>
    public Vertex[] Vertices(JsonElement primitive)
    {
        JsonElement attributes = primitive.GetProperty("attributes");
        JsonElement accessor = Item("accessors", attributes.GetProperty("POSITION"));
        int positions = StartOf(accessor);
        int? normals = StartOfOptional("NORMAL"), texCoords = StartOfOptional("TEXCOORD_0");
        return Enumerable.Range(0, accessor.GetProperty("count").GetInt32()).Select(i =>
        {
            int position = positions + i * PackedMesh.PositionStride;
            return new Vertex(
                new Vector3(BitConverter.ToInt16(_file, position), BitConverter.ToInt16(_file, position + 2),
                    BitConverter.ToInt16(_file, position + 4)) / short.MaxValue,
                normals is { } normal ? BitConverter.ToInt32(_file, normal + i * PackedMesh.NormalStride) : 0,
                texCoords is { } texCoord ? ReadVector2(texCoord + i * PackedMesh.TexCoordStride) : default);
        }).ToArray();

        int? StartOfOptional(string name) =>
            attributes.TryGetProperty(name, out JsonElement attribute) ? StartOf(Item("accessors", attribute)) : null;
        Vector2 ReadVector2(int at) => new(BitConverter.ToSingle(_file, at), BitConverter.ToSingle(_file, at + sizeof(float)));
    }

    /// <summary>The embedded images in a fixed order: PNGs by their pixels, JPEGs by their bytes.</summary>
    public string[] ImageHashes() =>
        _json.GetProperty("images").EnumerateArray().Select(image =>
        {
            JsonElement view = Item("bufferViews", image.GetProperty("bufferView"));
            byte[] bytes = _file.AsSpan(StartOfView(view), view.GetProperty("byteLength").GetInt32()).ToArray();
            return Convert.ToHexString(SHA256.HashData(PngReader.Read(bytes)?.Pixels ?? bytes));
        }).Order().ToArray();

    private JsonElement Item(string list, JsonElement number) => _json.GetProperty(list)[number.GetInt32()];

    private int StartOf(JsonElement accessor) => StartOfView(Item("bufferViews", accessor.GetProperty("bufferView")));
    private int StartOfView(JsonElement view) => _binaryAt + view.GetProperty("byteOffset").GetInt32();

    private static Matrix4x4 TransformOf(JsonElement node)
    {
        float[] m = node.GetProperty("matrix").EnumerateArray().Select(value => value.GetSingle()).ToArray();
        return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
    }
}
