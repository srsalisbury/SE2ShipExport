using System.IO.Compression;
using System.Numerics;
using SE2ShipExport;
using Xunit;

public class TextureTests
{
    /// <summary>An uncompressed RGBA8 DDS (no FourCC) with one or more mip levels.</summary>
    private static byte[] RawDds(int w, int h, params byte[][] levels)
    {
        var header = new byte[128];
        "DDS "u8.CopyTo(header);
        BitConverter.GetBytes(124).CopyTo(header, 4);
        BitConverter.GetBytes(h).CopyTo(header, 12);
        BitConverter.GetBytes(w).CopyTo(header, 16);
        BitConverter.GetBytes(levels.Length).CopyTo(header, 28);
        BitConverter.GetBytes(32).CopyTo(header, 76);
        BitConverter.GetBytes(0x41).CopyTo(header, 80);   // RGB | alpha
        BitConverter.GetBytes(32).CopyTo(header, 88);
        return header.Concat(levels.SelectMany(l => l)).ToArray();
    }

    private static byte[] Solid(int pixels, byte r, byte g, byte b, byte a) =>
        Enumerable.Range(0, pixels).SelectMany(_ => new[] { r, g, b, a }).ToArray();

    [Fact]
    public void Dds_picks_the_largest_mip_within_the_limit()
    {
        byte[] dds = RawDds(4, 4, Solid(16, 10, 10, 10, 255), Solid(4, 20, 20, 20, 255), Solid(1, 30, 30, 30, 255));
        byte[]? px = Dds.Decode(dds, 2, out int w, out int h);
        Assert.NotNull(px);
        Assert.Equal((2, 2), (w, h));
        Assert.Equal(20, px![0]);
        Dds.Decode(dds, 4096, out w, out _);
        Assert.Equal(4, w);
    }

    [Fact]
    public void Png_has_valid_header_and_pixels()
    {
        string path = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}.png");
        try
        {
            byte[] rgba = { 255, 0, 0, 255, 0, 255, 0, 128 };
            Png.Write(path, 2, 1, rgba);
            byte[] f = File.ReadAllBytes(path);
            Assert.Equal(0x89, f[0]);
            Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(f, 12, 4));
            Assert.Equal(6, f[25]);                          // RGBA, because one pixel is translucent
            int idatLen = (f[33] << 24) | (f[34] << 16) | (f[35] << 8) | f[36];
            using var z = new ZLibStream(new MemoryStream(f, 41, idatLen), CompressionMode.Decompress);
            var raw = new MemoryStream();
            z.CopyTo(raw);
            Assert.Equal(new byte[] { 0, 255, 0, 0, 255, 0, 255, 0, 128 }, raw.ToArray());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Paint_follows_the_shader_hue_and_saturation_on_masked_pixels_only()
    {
        byte[] grey = Solid(2, 128, 128, 128, 255);
        byte[] ext = { 255, 0, 255, 255, /* masked */ 255, 0, 0, 255 /* not masked */ };
        var red = new Vector4(0f, 1f, PaintBaker.ValueShift, 1f);   // hue 0, full saturation, brightness unchanged (V 0.55)
        byte[] baked = PaintBaker.Bake(grey, ext, red);
        Assert.Equal(128, baked[0]);                         // red keeps the texel's brightness (V = 128/255)
        Assert.Equal(0, baked[1]);
        Assert.Equal(0, baked[2]);
        Assert.Equal(new byte[] { 128, 128, 128, 255 }, baked[4..8]);
    }

    [Fact]
    public void Paint_brightness_is_an_offset_and_strength_zero_does_nothing()
    {
        byte[] grey = Solid(1, 100, 100, 100, 255);
        byte[] ext = { 255, 0, 255, 255 };
        byte[] brighter = PaintBaker.Bake(grey, ext, new Vector4(0f, 0f, PaintBaker.ValueShift + 0.2f, 1f));
        Assert.Equal(151, brighter[0]);                      // 100/255 + 0.2 = 0.592 -> 151
        Assert.Equal(new byte[] { 100, 100, 100, 255 }, PaintBaker.Bake(grey, ext, new Vector4(0.5f, 1f, 0f, 0f)));
    }

    [Fact]
    public void Ao_and_opacity_come_from_the_extensions_texture()
    {
        byte[] white = Solid(1, 255, 255, 255, 255);
        byte[] ext = { 0, 0, 0, 7 };                         // AO 0, opacity 7
        Assert.Equal(new byte[] { 0, 0, 0, 7 }, PaintBaker.Bake(white, ext, null));
    }

    [Fact]
    public void Builder_shares_unpaintable_textures_and_bakes_one_per_paint_otherwise()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            var mesh = new Mesh
            {
                Positions = new Vector3[3], Indices = new[] { 0, 1, 2, 0, 2, 1 },
                Parts = { new MeshPart(0, 3, "steel"), new MeshPart(3, 3, "paintable") },
            };
            var model = new ShipModel { Name = "S" };
            model.Meshes["m"] = mesh;
            model.Placements.Add(new Placement("A", "m", Matrix4x4.Identity, new Vector4(0f, 1f, 0f, 1f)));
            model.Placements.Add(new Placement("B", "m", Matrix4x4.Identity, new Vector4(0.5f, 1f, 0f, 1f)));
            byte[] cm = RawDds(2, 2, Solid(4, 128, 128, 128, 0));
            MaterialTextures? Source(string key) => key switch
            {
                "steel" => new MaterialTextures("Steel", cm, RawDds(2, 2, Solid(4, 255, 0, 0, 255))),
                "paintable" => new MaterialTextures("Paint Metal", cm, RawDds(2, 2, Solid(4, 255, 0, 255, 255))),
                _ => null,
            };

            MaterialBuilder.Result r = MaterialBuilder.Build(model, Source, folder, 1024);

            Assert.Equal(5, r.Textures);                     // Steel once, the paintable one per paint, a metal-roughness map each
            Assert.Equal(new[] { "Steel", "Paint_Metal_paint1" }, model.Placements[0].PartMaterials);
            Assert.Equal(new[] { "Steel", "Paint_Metal_paint2" }, model.Placements[1].PartMaterials);
            Assert.True(File.Exists(Path.Combine(folder, "textures", "Steel.png")));
            Assert.Equal("textures/Paint_Metal_paint2.png", model.Materials["Paint_Metal_paint2"].Texture);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Decodes_a_real_game_bc7_texture_when_the_game_is_installed()
    {
        string file = @"C:\program files (x86)\steam\steamapps\common\SpaceEngineers2\GameData\Vanilla\Content\BlockMaterials\HydrogenThrusterCone\HydrogenThrusterCone\HydrogenThrusterCone_cm.dds";
        if (!File.Exists(file))
            return;
        byte[]? px = Dds.Decode(File.ReadAllBytes(file), 256, out int w, out int h);
        Assert.NotNull(px);
        Assert.Equal(256, Math.Max(w, h));
        Assert.Contains(px!.Where((_, i) => i % 4 != 3), b => b > 0);   // not all black
    }
}

public class PaintShiftTests
{
    [Fact]
    public void Dark_desaturated_paint_darkens_the_texture()
    {
        // A desaturated navy as the game stores it: hue ~0.61, low saturation, V below 0.55.
        byte[] white = { 230, 230, 230, 255 };
        byte[] ext = { 255, 0, 255, 255 };
        byte[] navy = PaintBaker.Bake(white, ext, new System.Numerics.Vector4(0.61f, 0.35f, 0.15f, 1f));
        Assert.True(navy[2] > navy[0]);                      // bluish
        Assert.InRange(navy[2], 120, 135);                   // and dark: V = 230/255 + 0.15 - 0.55 = 0.50 -> 128
    }

    [Fact]
    public void Tiny_extensions_textures_are_stretched()
    {
        byte[] two = { 1, 2, 3, 4, 5, 6, 7, 8 };             // 2x1
        Assert.Equal(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4, 5, 6, 7, 8, 5, 6, 7, 8 }, PaintBaker.Resize(two, 2, 1, 4, 1));
    }
}
