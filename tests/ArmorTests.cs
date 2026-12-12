using System.Numerics;
using SE2ShipExport;
using Xunit;

public class ArmorTests
{
    [Fact]
    public void Forward_and_up_give_the_identity_rotation_and_offsets_are_half_cells()
    {
        Matrix4x4 m = ArmorBuilder.SideTransform(0, 4, new Vector3(2, 0, -4));   // Forward = -Z, Up = +Y
        Assert.Equal(new Vector3(1, 0, 0), new Vector3(m.M11, m.M12, m.M13));
        Assert.Equal(new Vector3(0, 1, 0), new Vector3(m.M21, m.M22, m.M23));
        Assert.Equal(new Vector3(0, 0, 1), new Vector3(m.M31, m.M32, m.M33));
        Assert.Equal(new Vector3(0.25f, 0, -0.5f), m.Translation);
    }

    [Fact]
    public void Rotations_are_proper_and_follow_the_shader_axes()
    {
        for (int f = 0; f < 6; f++)
            for (int u = 0; u < 6; u++)
            {
                if (f / 2 == u / 2) continue;                    // forward and up must be perpendicular
                Matrix4x4 m = ArmorBuilder.SideTransform(f, u, Vector3.Zero);
                Assert.Equal(1f, m.GetDeterminant(), 3);
                Assert.Equal(-ArmorBuilder.Direction(f), Vector3.TransformNormal(Vector3.UnitZ, m));
                Assert.Equal(ArmorBuilder.Direction(u), Vector3.TransformNormal(Vector3.UnitY, m));
            }
    }

    [Fact]
    public void Projected_uvs_match_the_shader_for_a_face_looking_along_z()
    {
        // ComputeUVs: n = +Z, u basis Y -> v = cross(z, y) = -x, u = cross(z, -x) = -y.
        Vector2 uv = ArmorBuilder.ProjectUv(new Vector3(1, 2, 0), Vector3.UnitZ, new Vector2(7));
        Assert.Equal((-2f + 0.125f) / 7f + 8f, uv.X, 4);
        Assert.Equal((-1f + 0.125f) / 7f + 8f, uv.Y, 4);
    }

    private static byte[] RawDds(int w, int h, byte[] pixels)
    {
        var header = new byte[128];
        "DDS "u8.CopyTo(header);
        BitConverter.GetBytes(124).CopyTo(header, 4);
        BitConverter.GetBytes(h).CopyTo(header, 12);
        BitConverter.GetBytes(w).CopyTo(header, 16);
        BitConverter.GetBytes(1).CopyTo(header, 28);
        BitConverter.GetBytes(32).CopyTo(header, 88);
        return header.Concat(pixels).ToArray();
    }

    [Fact]
    public void Pattern_mirrors_tiles_and_shifts_every_other_row()
    {
        // 2x1 texture: left pixel 10, right pixel 200 (grey). Tiles: none, mirrored / rotated, none.
        byte[] tex = { 10, 10, 10, 255, 200, 200, 200, 255 };
        var mat = new TilingMaterial("T", new[] { new MaterialTextures("T", RawDds(2, 1, tex), null) },
            new[] { (0, 0), (0, 1), (0, 2), (0, 0) }, 2, 2, 7, 7);
        var c = ArmorBuilder.ComposePattern(mat, 4096);
        Assert.NotNull(c);
        byte[] p = c!.Cm;
        int w = c.W, h = c.H;
        Assert.Equal(new Vector2(2, 2), c.Period);
        Assert.Equal((4, 2), (w, h));
        byte Px(int x, int y) => p![(y * w + x) * 4];
        // Row 0: tile 0 as is (10, 200), tile 1 mirrored (200, 10).
        Assert.Equal(new byte[] { 10, 200, 200, 10 }, new[] { Px(0, 0), Px(1, 0), Px(2, 0), Px(3, 0) });
        // Row 1 is shifted by 1/VToURatio = half a unit (one pixel): u = 0.75, 1.25, 1.75, 2.25 fall in
        // tile 2 (rotated), 3, 3, 2 (rotated) -> samples 10, 10, 200, 200.
        Assert.Equal(new byte[] { 10, 10, 200, 200 }, new[] { Px(0, 1), Px(1, 1), Px(2, 1), Px(3, 1) });
    }

    [Fact]
    public void Builder_makes_one_group_per_material_and_paint_with_period_scaled_uvs()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            var quad = new ArmorMeshData(
                new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) },
                new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ }, new Vector2[3], new[] { 0, 1, 2 });
            byte[] grey = Enumerable.Repeat((byte)128, 16).ToArray();
            var mat = new TilingMaterial("Plate", new[] { new MaterialTextures("Plate", RawDds(2, 2, grey), null) },
                new[] { (0, 0) }, 1, 1, 7, 7);
            var red = new Vector4(0, 1, 0.55f, 1);
            var sides = new[]
            {
                new ArmorSide("q", Matrix4x4.Identity, red, "m", false),
                new ArmorSide("q", Matrix4x4.CreateTranslation(1, 0, 0), red, "m", false),
                new ArmorSide("q", Matrix4x4.Identity, Vector4.Zero, "m", false),
            };
            var model = new ShipModel { Name = "S" };
            using var pool = new WorkerPool(2);   // also checks the parallel texture writes
            ArmorBuilder.Result r = ArmorBuilder.Build(model, sides, _ => quad, _ => mat, folder, 64, pool: pool);
            Assert.True(File.Exists(Path.Combine(folder, "textures", "Armor_Plate.png")));

            Assert.Equal(2, r.Groups);                           // two paints
            Assert.Equal(3, r.Triangles);
            Placement first = model.Placements[0];
            Assert.Equal(6, model.Meshes[first.MeshKey].Positions.Length);
            Assert.Equal("textures/Armor_Plate.png", model.Materials[first.PartMaterials![0]].Texture);
            // UV = projected / period (period 1 x 2 for a 1x1 pattern: rows alternate).
            Vector2 expected = ArmorBuilder.ProjectUv(Vector3.Zero, Vector3.UnitZ, new Vector2(7)) / new Vector2(1, 2);
            Assert.Equal(expected, model.Meshes[first.MeshKey].TexCoords![0]);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}

public class CleanArmorTests
{
    private static byte[] RawDds(int w, int h, byte[] pixels)
    {
        var header = new byte[128];
        "DDS "u8.CopyTo(header);
        BitConverter.GetBytes(124).CopyTo(header, 4);
        BitConverter.GetBytes(h).CopyTo(header, 12);
        BitConverter.GetBytes(w).CopyTo(header, 16);
        BitConverter.GetBytes(1).CopyTo(header, 28);
        BitConverter.GetBytes(32).CopyTo(header, 88);
        return header.Concat(pixels).ToArray();
    }

    [Fact]
    public void Lines_and_chips_drop_out_of_the_clean_surface()
    {
        // 4x2: six plain grey paintable pixels (124, metal 100), one dark panel line, one bright bare chip.
        var cm = new List<byte>(); var ext = new List<byte>(); var nr = new List<byte>();
        for (int i = 0; i < 6; i++) { cm.AddRange(new byte[] { 124, 124, 124, 100 }); ext.AddRange(new byte[] { 250, 0, 255, 255 }); nr.AddRange(new byte[] { 128, 128, 255, 90 }); }
        cm.AddRange(new byte[] { 30, 30, 30, 100 }); ext.AddRange(new byte[] { 120, 0, 255, 255 }); nr.AddRange(new byte[] { 128, 128, 255, 200 });
        cm.AddRange(new byte[] { 240, 240, 240, 255 }); ext.AddRange(new byte[] { 255, 0, 0, 255 }); nr.AddRange(new byte[] { 128, 128, 255, 20 });
        var mat = new TilingMaterial("Plate", new[] { new MaterialTextures("Plate", RawDds(4, 2, cm.ToArray()), RawDds(4, 2, ext.ToArray()), RawDds(4, 2, nr.ToArray())) },
            new[] { (0, 0) }, 1, 1, 7, 7);

        ArmorBuilder.CleanSurface? s = ArmorBuilder.CleanSurfaceOf(mat);

        Assert.NotNull(s);
        Assert.Equal(new byte[] { 124, 124, 124, 100 }, s!.Cm);   // the line and the chip are gone
        Assert.Equal(255, s.Ext[2]);                               // paintable
        Assert.Equal(100 / 255f, s.Metallic, 3);
        Assert.Equal(90 / 255f, s.Roughness!.Value, 3);
    }

    [Fact]
    public void Locked_armor_sides_get_one_flat_painted_colour_with_metal_and_roughness()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            var tri = new ArmorMeshData(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
                new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ }, new Vector2[3], new[] { 0, 1, 2 });
            byte[] grey = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 124, 124, 124, 100 }).ToArray();
            byte[] ext = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 255, 0, 255, 255 }).ToArray();
            var mat = new TilingMaterial("Plate", new[] { new MaterialTextures("Plate", RawDds(2, 2, grey), RawDds(2, 2, ext)) },
                new[] { (0, 0) }, 1, 1, 7, 7);
            var sides = new[]
            {
                new ArmorSide("t", Matrix4x4.Identity, new Vector4(0.61f, 0.35f, 0.3f, 1f), "m", true),
                new ArmorSide("t", Matrix4x4.CreateTranslation(1, 0, 0), new Vector4(0.61f, 0.35f, 0.3f, 1f), "m", true),
            };
            var model = new ShipModel { Name = "S" };
            ArmorBuilder.Result r = ArmorBuilder.Build(model, sides, _ => tri, _ => mat, folder, 64);

            Assert.Equal(1, r.Groups);
            ObjMaterial m = model.Materials[model.Placements[0].PartMaterials![0]];
            Assert.Equal(100 / 255f, m.Metallic!.Value, 3);
            byte[] png = File.ReadAllBytes(Path.Combine(folder, m.Texture!.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Equal(4, png[19]);                                  // a 4x4 swatch
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Real_light_armor_cleans_to_its_mid_grey_when_the_game_is_installed()
    {
        string dir = @"C:\program files (x86)\steam\steamapps\common\SpaceEngineers2\GameData\Vanilla\Content\ArmorSkins\LightArmor\Standard\V1";
        if (!Directory.Exists(dir))
            return;
        byte[] F(string s) => File.ReadAllBytes(Path.Combine(dir, $"LightArmor_Standard_V1_{s}.dds"));
        var mat = new TilingMaterial("L", new[] { new MaterialTextures("L", F("cm"), F("add"), F("nr")) }, new[] { (0, 0) }, 1, 1, 7, 7);
        ArmorBuilder.CleanSurface s = ArmorBuilder.CleanSurfaceOf(mat)!;
        Assert.InRange(s.Cm[0], 110, 140);                         // the plain plate grey, not the lines
        Assert.Equal(255, s.Ext[2]);
        Assert.InRange(s.Metallic, 0.2f, 0.6f);
    }
}

public class LinesArmorTests
{
    private static byte[] RawDds(int w, int h, byte[] pixels)
    {
        var header = new byte[128];
        "DDS "u8.CopyTo(header);
        BitConverter.GetBytes(124).CopyTo(header, 4);
        BitConverter.GetBytes(h).CopyTo(header, 12);
        BitConverter.GetBytes(w).CopyTo(header, 16);
        BitConverter.GetBytes(1).CopyTo(header, 28);
        BitConverter.GetBytes(32).CopyTo(header, 88);
        return header.Concat(pixels).ToArray();
    }

    /// <summary>Reads back an unfiltered RGBA PNG written by <see cref="Png"/>.</summary>
    private static (int W, int H, byte[] Rgba) ReadPng(string path)
    {
        byte[] f = File.ReadAllBytes(path);
        int Be(int o) => (f[o] << 24) | (f[o + 1] << 16) | (f[o + 2] << 8) | f[o + 3];
        int w = Be(16), h = Be(20);
        var idat = new MemoryStream();
        for (int o = 8; o < f.Length;)
        {
            int len = Be(o);
            if (f[o + 4] == 'I' && f[o + 5] == 'D' && f[o + 6] == 'A' && f[o + 7] == 'T') idat.Write(f, o + 8, len);
            o += 12 + len;
        }
        idat.Position = 0;
        var raw = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(idat, System.IO.Compression.CompressionMode.Decompress)) z.CopyTo(raw);
        byte[] r = raw.ToArray();
        int ch = f[25] == 6 ? 4 : 3;
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 4; c++)
                    rgba[(y * w + x) * 4 + c] = c < ch ? r[y * (w * ch + 1) + 1 + x * ch + c] : (byte)255;
        return (w, h, rgba);
    }

    [Fact]
    public void Lines_darken_the_clean_colour_along_grooves_and_write_a_mirrored_opengl_normal_map()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            // 2x1 texture: a grimy dark left pixel that is plate (displacement 128) and a clean right pixel
            // that is a groove (displacement 32). Normal x = 200, y = 60 everywhere.
            byte[] cm = { 40, 40, 40, 100, 124, 124, 124, 100 };
            byte[] ext = { 255, 0, 255, 255, 255, 0, 255, 255 };
            byte[] nr = { 200, 60, 230, 90, 200, 60, 230, 90 };
            byte[] disp = { 128, 128, 128, 255, 32, 32, 32, 255 };
            var tex = new MaterialTextures("Plate", RawDds(2, 1, cm), RawDds(2, 1, ext), RawDds(2, 1, nr), RawDds(2, 1, disp));
            // 2x1 tiles: tile 0 plain, tile 1 mirrored along u.
            var mat = new TilingMaterial("Plate", new[] { tex }, new[] { (0, 0), (0, 1) }, 2, 1, 7, 7);
            var tri = new ArmorMeshData(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
                new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ }, new Vector2[3], new[] { 0, 1, 2 });
            var sides = new[] { new ArmorSide("t", Matrix4x4.Identity, Vector4.Zero, "m", false) };
            var model = new ShipModel { Name = "S" };

            ArmorBuilder.Build(model, sides, _ => tri, _ => mat, folder, 64);   // Lines is the default

            ObjMaterial m = model.Materials[model.Placements[0].PartMaterials![0]];
            Assert.NotNull(m.NormalMap);
            Assert.NotNull(m.Metallic);
            string P(string rel) => Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
            var colour = ReadPng(P(m.Texture!));
            Assert.Equal((4, 2), (colour.W, colour.H));                 // 2 tiles wide, 2 rows (row offset)
            // Row 0: tile 0 = plate, groove; tile 1 (mirrored) = groove, plate. The grime is gone: plate pixels match.
            Assert.Equal(colour.Rgba[0], colour.Rgba[12]);
            Assert.True(colour.Rgba[4] < colour.Rgba[0] - 20);         // the groove is darker
            Assert.Equal(colour.Rgba[4], colour.Rgba[8]);

            var normal = ReadPng(P(m.NormalMap!));
            Assert.Equal((byte)200, normal.Rgba[0]);                    // tile 0: x as is
            Assert.Equal((byte)(255 - 60), normal.Rgba[1]);             // green flipped to OpenGL
            Assert.Equal((byte)(255 - 200), normal.Rgba[8]);            // tile 1 mirrored along u: x negated
            Assert.Equal((byte)(255 - 60), normal.Rgba[9]);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Real_light_armor_lines_look_has_a_normal_map_when_the_game_is_installed()
    {
        string dir = @"C:\program files (x86)\steam\steamapps\common\SpaceEngineers2\GameData\Vanilla\Content\ArmorSkins\LightArmor\Standard\V1";
        if (!Directory.Exists(dir))
            return;
        byte[] F(string s) => File.ReadAllBytes(Path.Combine(dir, $"LightArmor_Standard_V1_{s}.dds"));
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            var mat = new TilingMaterial("L", new[] { new MaterialTextures("L", F("cm"), F("add"), F("nr"), F("displacement")) },
                new[] { (0, 0), (0, 1), (0, 2), (0, 3) }, 2, 2, 7, 7);
            var tri = new ArmorMeshData(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
                new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ }, new Vector2[3], new[] { 0, 1, 2 });
            var model = new ShipModel { Name = "S" };
            ArmorBuilder.Build(model, new[] { new ArmorSide("t", Matrix4x4.Identity, new Vector4(0.61f, 0.35f, 0.3f, 1f), "m", false) },
                _ => tri, _ => mat, folder, 512);
            ObjMaterial m = model.Materials[model.Placements[0].PartMaterials![0]];
            Assert.True(File.Exists(Path.Combine(folder, m.NormalMap!.Replace('/', Path.DirectorySeparatorChar))));
            // Normal map: mostly flat (blue high), so the channels really are x, y, z.
            var n = ReadPng(Path.Combine(folder, m.NormalMap!.Replace('/', Path.DirectorySeparatorChar)));
            long blue = 0;
            for (int i = 2; i < n.Rgba.Length; i += 4) blue += n.Rgba[i];
            Assert.True(blue / (n.Rgba.Length / 4) > 200);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}

public class ArmorNormalTests
{
    /// <summary>The game's VertexFormatHelper.PackNormal, re-stated for the test.</summary>
    private static uint Pack(Vector3 n)
    {
        uint x = (ushort)(0.5f * (n.X + 1f) * 32767f), y = (ushort)(0.5f * (n.Y + 1f) * 32767f);
        if (n.Z > 0f) x |= 1u << 15;
        return x | (y << 16);
    }

    [Theory]
    [InlineData(1, 0, 0)] [InlineData(-1, 0, 0)] [InlineData(0, 1, 0)] [InlineData(0, -1, 0)]
    [InlineData(0, 0, 1)] [InlineData(0, 0, -1)] [InlineData(0.6, 0, -0.8)] [InlineData(-0.577, 0.577, 0.577)]
    public void Packed_normals_unpack_with_their_signs(float x, float y, float z)
    {
        var n = Vector3.Normalize(new Vector3(x, y, z));
        Vector3 u = ArmorBuilder.UnpackNormal(Pack(n));
        Assert.True(Vector3.Distance(n, u) < 0.01f, $"{n} -> {u}");
    }
}
