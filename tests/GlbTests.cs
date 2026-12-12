using System.Numerics;
using System.Text;
using System.Text.Json;
using SE2ShipExport;
using Xunit;

public class PngJpegTests
{
    [Fact]
    public void Png_round_trips_rgb_and_rgba()
    {
        var rgba = new byte[5 * 3 * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i * 7);
        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        Assert.Equal(rgba, Png.Read(Png.Encode(5, 3, rgba), out int w, out int h));
        Assert.Equal((5, 3), (w, h));
        rgba[3] = 10;   // now with alpha
        Assert.Equal(rgba, Png.Read(Png.Encode(5, 3, rgba), out _, out _));
    }

    [Fact]
    public void Jpeg_has_complete_huffman_tables_and_valid_markers()
    {
        Assert.Equal(Jpeg.AcLumBits.Sum(b => b), Jpeg.AcLumVals.Length);
        Assert.Equal(Jpeg.AcChrBits.Sum(b => b), Jpeg.AcChrVals.Length);
        Assert.Equal(Jpeg.DcLumBits.Sum(b => b), Jpeg.DcLumVals.Length);
        byte[] img = Enumerable.Range(0, 20 * 13).SelectMany(i => new byte[] { (byte)i, (byte)(i * 3), 90, 255 }).ToArray();
        byte[] jpg = Jpeg.Encode(20, 13, img);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpg[..2]);
        Assert.Equal(new byte[] { 0xFF, 0xD9 }, jpg[^2..]);
    }
}

public class GlbTests
{
    private static (JsonElement Json, byte[] Bin) ReadGlb(string path)
    {
        byte[] f = File.ReadAllBytes(path);
        Assert.Equal(0x46546C67u, BitConverter.ToUInt32(f, 0));
        Assert.Equal((uint)f.Length, BitConverter.ToUInt32(f, 8));
        int jsonLen = BitConverter.ToInt32(f, 12);
        var json = JsonDocument.Parse(Encoding.UTF8.GetString(f, 20, jsonLen)).RootElement;
        int binLen = BitConverter.ToInt32(f, 20 + jsonLen);
        return (json, f.AsSpan(28 + jsonLen, binLen).ToArray());
    }

    private static ShipModel TwoBoxes(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "textures"));
        byte[] grey = Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 120, 130, 140, 255 }).ToArray();
        Png.Write(Path.Combine(folder, "textures", "plate.png"), 4, 4, grey);
        var mesh = new Mesh
        {
            Positions = new[] { new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(0, 1, 0), new Vector3(2, 1, 0) },
            Normals = new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ },
            TexCoords = new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One },
            Indices = new[] { 0, 1, 2, 2, 1, 3 },
            Parts = { new MeshPart(0, 6, "steel") },
        };
        var model = new ShipModel { Name = "S" };
        model.Meshes["box"] = mesh;
        model.Materials["Plate"] = new ObjMaterial(Vector3.One, "textures/plate.png");
        model.Placements.Add(new Placement("a", "box", Matrix4x4.Identity, null) { PartMaterials = ["Plate"] });
        model.Placements.Add(new Placement("b", "box", Matrix4x4.CreateTranslation(10, 0, 0), null) { PartMaterials = ["Plate"] });
        return model;
    }

    [Fact]
    public void Repeated_blocks_share_one_mesh_and_positions_decode_through_the_node_matrix()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            ShipModel model = TwoBoxes(folder);
            string path = Path.Combine(folder, "s.glb");
            GlbWriter.Result r = GlbWriter.Write(model, folder, path, new GlbWriter.Options(false, 1024, 2048));
            var (json, bin) = ReadGlb(path);

            Assert.Equal(1, json.GetProperty("meshes").GetArrayLength());
            Assert.Equal(3, json.GetProperty("nodes").GetArrayLength());          // two blocks + the ship
            Assert.Equal(4, r.Triangles);
            Assert.Equal("image/jpeg", json.GetProperty("images")[0].GetProperty("mimeType").GetString());
            Assert.Contains("KHR_mesh_quantization", json.GetProperty("extensionsRequired").EnumerateArray().Select(e => e.GetString()));

            // Vertex 3 (2, 1, 0) of block b must land at (12, 1, 0).
            JsonElement node = json.GetProperty("nodes")[1];
            float[] m = node.GetProperty("matrix").EnumerateArray().Select(e => e.GetSingle()).ToArray();
            var matrix = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            JsonElement prim = json.GetProperty("meshes")[0].GetProperty("primitives")[0];
            JsonElement acc = json.GetProperty("accessors")[prim.GetProperty("attributes").GetProperty("POSITION").GetInt32()];
            JsonElement view = json.GetProperty("bufferViews")[acc.GetProperty("bufferView").GetInt32()];
            int offset = view.GetProperty("byteOffset").GetInt32();
            var found = Enumerable.Range(0, acc.GetProperty("count").GetInt32()).Select(i =>
            {
                Vector3 q = new(BitConverter.ToInt16(bin, offset + i * 8), BitConverter.ToInt16(bin, offset + i * 8 + 2),
                    BitConverter.ToInt16(bin, offset + i * 8 + 4));
                return Vector3.Transform(q / 32767f, matrix);
            }).ToList();
            Assert.Contains(found, p => Vector3.Distance(p, new Vector3(12, 1, 0)) < 1e-3f);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Web_file_uses_the_light_mesh_and_matches_materials_by_game_material()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            ShipModel model = TwoBoxes(folder);
            model.WebMeshes["box"] = new Mesh
            {
                Positions = new[] { new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(0, 1, 0) },
                Indices = new[] { 0, 1, 2 },
                Parts = { new MeshPart(0, 3, "steel") },
            };
            string path = Path.Combine(folder, "s_web.glb");
            GlbWriter.Result r = GlbWriter.Write(model, folder, path, new GlbWriter.Options(true, 512, 1024));
            var (json, _) = ReadGlb(path);
            Assert.Equal(2, r.Triangles);
            JsonElement prim = json.GetProperty("meshes")[0].GetProperty("primitives")[0];
            Assert.Equal("Plate", json.GetProperty("materials")[prim.GetProperty("material").GetInt32()].GetProperty("name").GetString());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Armor_paints_share_the_line_texture_with_their_colour_as_factor()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            ShipModel model = TwoBoxes(folder);
            model.Materials["Armor_A"] = new ObjMaterial(Vector3.One, "textures/plate.png") { GltfTexture = "textures/plate.png", GltfColor = new Vector3(0.5f, 0.1f, 0.1f) };
            model.Materials["Armor_B"] = new ObjMaterial(Vector3.One, "textures/plate.png") { GltfTexture = "textures/plate.png", GltfColor = new Vector3(0.1f, 0.1f, 0.5f) };
            model.Placements[0].PartMaterials = ["Armor_A"];
            model.Placements[1].PartMaterials = ["Armor_B"];
            string path = Path.Combine(folder, "s.glb");
            GlbWriter.Write(model, folder, path, new GlbWriter.Options(false, 1024, 2048));
            var (json, _) = ReadGlb(path);
            Assert.Equal(1, json.GetProperty("images").GetArrayLength());
            var factors = json.GetProperty("materials").EnumerateArray()
                .Select(m => m.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[2].GetSingle()).ToArray();
            Assert.Equal(new[] { 0.1f, 0.5f }, factors);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Parallel_texture_encoding_writes_the_same_file()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            ShipModel model = TwoBoxes(folder);
            byte[] red = Enumerable.Range(0, 64).SelectMany(_ => new byte[] { 200, 30, 30, 255 }).ToArray();
            Png.Write(Path.Combine(folder, "textures", "red.png"), 8, 8, red);
            Png.Write(Path.Combine(folder, "textures", "red_mr.png"), 8, 8, red);
            model.Materials["Red"] = new ObjMaterial(Vector3.One, "textures/red.png") { MetalRoughTexture = "textures/red_mr.png" };
            model.Placements[1].PartMaterials = ["Red"];
            var options = new GlbWriter.Options(false, 1024, 2048);
            GlbWriter.Write(model, folder, Path.Combine(folder, "serial.glb"), options);
            using (var pool = new WorkerPool(3))
                GlbWriter.Write(model, folder, Path.Combine(folder, "parallel.glb"), options, pool);
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "serial.glb")), File.ReadAllBytes(Path.Combine(folder, "parallel.glb")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}

public class LightTests
{
    [Fact]
    public void GlowKeyRoundTrips()
    {
        string key = LightGlow.Key("3f2a0000-0000-0000-0000-000000000001", new Vector3(1f, 0.5f, 0.25f));
        Assert.Equal("3f2a0000-0000-0000-0000-000000000001", LightGlow.Parse(key, out var glow));
        Assert.Equal(new Vector3(1f, 0.5f, 0.25f), glow);
        Assert.Equal("plain", LightGlow.Parse("plain", out var none));
        Assert.Null(none);
    }

    [Fact]
    public void TintColoursOnlyTheGlowingPixels()
    {
        byte[] cm = { 100, 100, 100, 0, 100, 100, 100, 0 };
        byte[] ext = { 255, 0, 0, 255, 255, 255, 0, 255 };   // second pixel fully emissive
        LightGlow.Tint(cm, ext, new Vector3(1f, 0f, 0f));
        Assert.Equal(new byte[] { 100, 100, 100, 0, 255, 0, 0, 0 }, cm);
    }

    [Fact]
    public void LightsAreWrittenAsKhrLightsPunctual()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var model = new ShipModel { Name = "S" };
            model.Meshes["m"] = new Mesh { Positions = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, Indices = new[] { 0, 1, 2 } };
            model.Materials["d"] = new ObjMaterial(Vector3.One);
            model.Placements.Add(new Placement("a", "m", Matrix4x4.Identity, null) { PartMaterials = ["d"] });
            model.Lights.Add(new ShipLight("lamp", new Vector3(1, 2, 3), Vector3.UnitX, new Vector3(1, 0.5f, 0), 6f, 12f, 0.5f));
            model.Lights.Add(new ShipLight("bulb", Vector3.Zero, -Vector3.UnitZ, Vector3.One, 3f, 12f, null));
            string path = Path.Combine(folder, "s.glb");
            GlbWriter.Write(model, folder, path, new GlbWriter.Options(false, 1024, 2048));
            byte[] f = File.ReadAllBytes(path);
            var json = JsonDocument.Parse(Encoding.UTF8.GetString(f, 20, BitConverter.ToInt32(f, 12))).RootElement;

            Assert.Contains("KHR_lights_punctual", json.GetProperty("extensionsUsed").EnumerateArray().Select(e => e.GetString()));
            var lights = json.GetProperty("extensions").GetProperty("KHR_lights_punctual").GetProperty("lights");
            Assert.Equal("spot", lights[0].GetProperty("type").GetString());
            Assert.Equal("point", lights[1].GetProperty("type").GetString());
            var node = json.GetProperty("nodes").EnumerateArray().First(n => n.GetProperty("name").GetString() == "lamp_light");
            var q = node.GetProperty("rotation").EnumerateArray().Select(e => e.GetSingle()).ToArray();
            // The spot shines along its node's -Z: rotated, that must point along +X.
            Vector3 d = Vector3.Transform(-Vector3.UnitZ, new Quaternion(q[0], q[1], q[2], q[3]));
            Assert.True(Vector3.Distance(d, Vector3.UnitX) < 1e-4f, $"{d}");
        }
        finally { Directory.Delete(folder, true); }
    }
}

public class WorkerPoolTests
{
    [Fact]
    public void Runs_every_job_and_reports_a_failure_once()
    {
        using var pool = new WorkerPool(3);
        int done = 0;
        pool.ForEach(Enumerable.Range(0, 100), _ => Interlocked.Increment(ref done));
        Assert.Equal(100, done);

        pool.Add(() => throw new InvalidOperationException("boom"));
        var e = Assert.Throws<AggregateException>(pool.WaitAll);
        Assert.IsType<InvalidOperationException>(e.InnerException);
        pool.WaitAll();   // the error was reported; the pool keeps working
    }
}
