using System.Numerics;
using System.Text;
using System.Text.Json;
using Xunit;
using static SE2ShipExport.Tests.TestData;

namespace SE2ShipExport.Tests;

public sealed class GlbWriterTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>Two copies of a plate, the second one 10 m along x.</summary>
    private ShipModel TwoPlates()
    {
        var model = new ShipModel { Name = "S" };
        model.Textures.Add(_folder.Path, "plate", Image(4, 4, Solid(16, 120, 130, 140, 255)), TextureKind.Color);
        model.Meshes["plate"] = new Mesh
        {
            Positions = [new(0, 0, 0), new(2, 0, 0), new(0, 1, 0), new(2, 1, 0)],
            Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            TexCoords = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One],
            Indices = [0, 1, 2, 2, 1, 3],
            Parts = { new MeshPart(0, 6, "steel") },
        };
        model.Materials["Plate"] = new ObjMaterial(Vector3.One, "textures/plate.png");
        model.Placements.Add(new Placement("a", "plate", Matrix4x4.Identity, null) { PartMaterials = ["Plate"] });
        model.Placements.Add(new Placement("b", "plate", Matrix4x4.CreateTranslation(10, 0, 0), null) { PartMaterials = ["Plate"] });
        return model;
    }

    private (GlbWriter.Result Result, JsonElement Json, byte[] Binary) WriteAndRead(ShipModel model, bool web = false)
    {
        string path = _folder.File("ship.glb");
        GlbWriter.Result result = GlbWriter.Write(model, path, web);
        byte[] file = File.ReadAllBytes(path);
        Assert.Equal("glTF"u8, file.AsSpan(0, 4));
        Assert.Equal(file.Length, BitConverter.ToInt32(file, 8));
        int jsonSize = BitConverter.ToInt32(file, 12);
        int binarySize = BitConverter.ToInt32(file, 20 + jsonSize);
        JsonElement json = JsonDocument.Parse(Encoding.UTF8.GetString(file, 20, jsonSize)).RootElement;
        return (result, json, file.AsSpan(28 + jsonSize, binarySize).ToArray());
    }

    private static JsonElement FirstPrimitive(JsonElement json) => json.GetProperty("meshes")[0].GetProperty("primitives")[0];

    private static float[] Floats(JsonElement array) => array.EnumerateArray().Select(value => value.GetSingle()).ToArray();

    private static IEnumerable<string?> Strings(JsonElement array) => array.EnumerateArray().Select(value => value.GetString());

    [Fact]
    public void Repeated_blocks_share_one_mesh()
    {
        var (result, json, _) = WriteAndRead(TwoPlates());
        Assert.Equal(1, json.GetProperty("meshes").GetArrayLength());
        Assert.Equal(3, json.GetProperty("nodes").GetArrayLength());          // two blocks + the ship
        Assert.Equal(4, result.Triangles);
        Assert.Equal("image/jpeg", json.GetProperty("images")[0].GetProperty("mimeType").GetString());
        Assert.Contains("KHR_mesh_quantization", Strings(json.GetProperty("extensionsRequired")));
    }

    [Fact]
    public void Positions_decode_through_the_node_matrix()
    {
        var (_, json, binary) = WriteAndRead(TwoPlates());
        float[] m = Floats(json.GetProperty("nodes")[1].GetProperty("matrix"));   // block b
        var matrix = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        JsonElement accessor = json.GetProperty("accessors")[FirstPrimitive(json).GetProperty("attributes").GetProperty("POSITION").GetInt32()];
        int start = json.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()].GetProperty("byteOffset").GetInt32();
        IEnumerable<Vector3> corners = Enumerable.Range(0, accessor.GetProperty("count").GetInt32()).Select(i =>
        {
            int at = start + i * PackedMesh.PositionStride;
            var stored = new Vector3(BitConverter.ToInt16(binary, at), BitConverter.ToInt16(binary, at + 2), BitConverter.ToInt16(binary, at + 4));
            return Vector3.Transform(stored / short.MaxValue, matrix);
        });
        Assert.Contains(corners, corner => Vector3.Distance(corner, new Vector3(12, 1, 0)) < 1e-3f);   // (2, 1, 0) moved by 10
    }

    [Fact]
    public void Web_file_uses_the_light_mesh_and_matches_materials_by_game_material()
    {
        ShipModel model = TwoPlates();
        model.WebMeshes["plate"] = new Mesh { Positions = Triangle().Positions, Indices = [0, 1, 2], Parts = { new MeshPart(0, 3, "steel") } };
        var (result, json, _) = WriteAndRead(model, web: true);
        Assert.Equal(2, result.Triangles);
        int material = FirstPrimitive(json).GetProperty("material").GetInt32();
        Assert.Equal("Plate", json.GetProperty("materials")[material].GetProperty("name").GetString());
    }

    [Fact]
    public void A_broken_mesh_is_left_out_and_named()
    {
        var model = new ShipModel { Name = "S" };
        model.Meshes["good"] = Triangle();
        model.Meshes["broken"] = new Mesh { Positions = [Vector3.Zero], Indices = [0, 1, 2] };   // points past its vertices
        foreach (string mesh in new[] { "good", "broken", "broken" })
            model.Placements.Add(new Placement(mesh, mesh, Matrix4x4.Identity, null));
        GlbWriter.Result result = GlbWriter.Write(model, _folder.File("ship.glb"), web: false);
        Assert.Equal(1, result.Meshes);
        Assert.StartsWith("broken: ", Assert.Single(result.MeshErrors));
    }

    [Fact]
    public void Armor_paints_share_the_line_texture_with_their_colour_as_factor()
    {
        ShipModel model = TwoPlates();
        model.Materials["Armor_A"] = Armor(new Vector3(0.5f, 0.1f, 0.1f));
        model.Materials["Armor_B"] = Armor(new Vector3(0.1f, 0.1f, 0.5f));
        model.Placements[0].PartMaterials = ["Armor_A"];
        model.Placements[1].PartMaterials = ["Armor_B"];
        var (_, json, _) = WriteAndRead(model);
        Assert.Equal(1, json.GetProperty("images").GetArrayLength());
        IEnumerable<float> blue = json.GetProperty("materials").EnumerateArray()
            .Select(material => Floats(material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor"))[2]);
        Assert.Equal([0.1f, 0.5f], blue);

        static ObjMaterial Armor(Vector3 color) =>
            new(Vector3.One, "textures/plate.png") { GltfTexture = "textures/plate.png", GltfColor = color };
    }

    [Fact]
    public void Parallel_packing_writes_the_same_file()
    {
        ShipModel model = TwoPlates();
        RgbaImage red = Image(8, 8, Solid(64, 200, 30, 30, 255));
        model.Textures.Add(_folder.Path, "red", red, TextureKind.Color);
        model.Textures.Add(_folder.Path, "red_mr", red, TextureKind.Color);
        model.Materials["Red"] = new ObjMaterial(Vector3.One, "textures/red.png") { MetalRoughTexture = "textures/red_mr.png" };
        model.Placements[1].PartMaterials = ["Red"];
        GlbWriter.Write(model, _folder.File("serial.glb"), web: false);
        using (var pool = new WorkerPool(3))
            GlbWriter.Write(model, _folder.File("parallel.glb"), web: false, pool);
        Assert.Equal(File.ReadAllBytes(_folder.File("serial.glb")), File.ReadAllBytes(_folder.File("parallel.glb")));
    }

    [Fact]
    public void Lights_are_written_as_khr_lights_punctual()
    {
        ShipModel model = TwoPlates();
        model.Lights.Add(new ShipLight("lamp", new Vector3(1, 2, 3), Vector3.UnitX, new Vector3(1, 0.5f, 0), 6f, 12f, 0.5f));
        model.Lights.Add(new ShipLight("bulb", Vector3.Zero, -Vector3.UnitZ, Vector3.One, 3f, 12f, null));
        var (_, json, _) = WriteAndRead(model);

        Assert.Contains("KHR_lights_punctual", Strings(json.GetProperty("extensionsUsed")));
        JsonElement lights = json.GetProperty("extensions").GetProperty("KHR_lights_punctual").GetProperty("lights");
        Assert.Equal(["spot", "point"], lights.EnumerateArray().Select(light => light.GetProperty("type").GetString()));
        // The spot shines along its node's -Z: rotated, that must point along +X.
        JsonElement node = json.GetProperty("nodes").EnumerateArray().First(node => node.GetProperty("name").GetString() == "lamp_light");
        float[] q = Floats(node.GetProperty("rotation"));
        Vector3 direction = Vector3.Transform(-Vector3.UnitZ, new Quaternion(q[0], q[1], q[2], q[3]));
        Assert.True(Vector3.Distance(direction, Vector3.UnitX) < 1e-4f, $"{direction}");
    }
}
