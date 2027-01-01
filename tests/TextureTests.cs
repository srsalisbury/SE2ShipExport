using System.IO.Compression;
using System.Numerics;
using System.Text;
using Xunit;
using static SE2ShipExport.Tests.TestData;

namespace SE2ShipExport.Tests;

public class DdsTests
{
    /// <summary>A texture of random pixels with all its mip levels.</summary>
    private static byte[] RandomDds(int side)
    {
        var random = new Random(1);
        var mipLevels = new List<byte[]>();
        for (; side > 0; side /= 2)
        {
            mipLevels.Add(new byte[side * side * 4]);
            random.NextBytes(mipLevels[^1]);
        }
        return Dds(1 << (mipLevels.Count - 1), 1 << (mipLevels.Count - 1), mipLevels.ToArray());
    }

    [Fact]
    public void Decoding_picks_the_largest_mip_within_the_limit()
    {
        byte[] file = Dds(4, 4, Solid(16, 10, 10, 10, 255), Solid(4, 20, 20, 20, 255), Solid(1, 30, 30, 30, 255));
        RgbaImage image = SE2ShipExport.Dds.Decode(file, 2)!;
        Assert.Equal((2, 2), (image.Width, image.Height));
        Assert.Equal(20, image.Pixels[0]);
        Assert.Equal(4, SE2ShipExport.Dds.Decode(file, 4096)!.Width);
    }

    [Fact]
    public void Small_read_decodes_the_same_as_the_whole_texture()
    {
        byte[] whole = RandomDds(64);
        byte[] small = SE2ShipExport.Dds.ReadSmall(new MemoryStream(whole), 16);
        Assert.True(small.Length < whole.Length / 10);
        foreach (int maxSize in new[] { 16, 8, 1 })
        {
            RgbaImage expected = SE2ShipExport.Dds.Decode(whole, maxSize)!, actual = SE2ShipExport.Dds.Decode(small, maxSize)!;
            Assert.Equal(maxSize, actual.Width);
            Assert.Equal(expected.Pixels, actual.Pixels);
        }
        Assert.Equal(whole, SE2ShipExport.Dds.ReadSmall(new MemoryStream(whole), 64));
    }

    [Fact]
    public void Small_read_of_a_cut_off_file_is_no_texture_rather_than_an_error()
    {
        byte[] cutOff = Dds(64, 64, new byte[22], []);   // says 64x64 with two levels, but the pixels are missing
        Assert.Null(SE2ShipExport.Dds.Decode(SE2ShipExport.Dds.ReadSmall(new MemoryStream(cutOff), 1), 1));
    }

    [GameFilesFact]
    public void Decodes_a_real_game_bc7_texture()
    {
        string path = Path.Combine(GameContent, @"BlockMaterials\HydrogenThrusterCone\HydrogenThrusterCone\HydrogenThrusterCone_cm.dds");
        RgbaImage image = SE2ShipExport.Dds.Decode(File.ReadAllBytes(path), 256)!;
        Assert.Equal(256, Math.Max(image.Width, image.Height));
        Assert.Contains(image.Pixels.Chunk(4), pixel => pixel[0] > 0);   // not all black
    }

    [Fact]
    public void Gpu_decoder_turns_down_what_it_cannot_do()
    {
        using var gpu = new GpuDecoder();   // also fine on a PC without a card
        bool wasOn = gpu.On;
        Assert.Null(gpu.Decode(new byte[16388 * 4], 16388, 4));
        Assert.Null(gpu.Decode([], 0, 4));
        Assert.Equal(wasOn, gpu.On);
    }
}

public class ImageFileTests
{
    [Fact]
    public void Png_has_a_valid_header_and_pixels()
    {
        const int HeaderName = 12, ColorType = 25, DataLength = 33, Data = 41;
        byte[] png = Png.Encode(Image(2, 1, 255, 0, 0, 255, 0, 255, 0, 128));
        Assert.Equal(0x89, png[0]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, HeaderName, 4));
        Assert.Equal(6, png[ColorType]);                     // RGBA, because one pixel is translucent
        int length = (png[DataLength] << 24) | (png[DataLength + 1] << 16) | (png[DataLength + 2] << 8) | png[DataLength + 3];
        using var zlib = new ZLibStream(new MemoryStream(png, Data, length), CompressionMode.Decompress);
        var rows = new MemoryStream();
        zlib.CopyTo(rows);
        Assert.Equal([1, 255, 0, 0, 255, 1, 255, 0, 129], rows.ToArray());   // each pixel minus the one before
    }

    [Theory]
    [InlineData(255)]   // stored as RGB
    [InlineData(10)]    // stored as RGBA
    public void Png_round_trips(byte alpha)
    {
        byte[] pixels = Enumerable.Range(0, 5 * 3 * 4).Select(i => i % 4 == 3 ? (byte)255 : (byte)(i * 7)).ToArray();
        pixels[3] = alpha;
        RgbaImage read = PngReader.Read(Png.Encode(Image(5, 3, pixels)))!;
        Assert.Equal((5, 3), (read.Width, read.Height));
        Assert.Equal(pixels, read.Pixels);
    }

    [Fact]
    public void Jpeg_has_complete_huffman_tables_and_valid_markers()
    {
        Assert.Equal(JpegTables.LuminanceAcLengths.Sum(count => count), JpegTables.LuminanceAcSymbols.Length);
        Assert.Equal(JpegTables.ChrominanceAcLengths.Sum(count => count), JpegTables.ChrominanceAcSymbols.Length);
        Assert.Equal(JpegTables.LuminanceDcLengths.Sum(count => count), JpegTables.LuminanceDcSymbols.Length);
        byte[] pixels = Enumerable.Range(0, 20 * 13).SelectMany(i => new byte[] { (byte)i, (byte)(i * 3), 90, 255 }).ToArray();
        byte[] jpeg = Jpeg.Encode(Image(20, 13, pixels));
        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        Assert.Equal([0xFF, 0xD9], jpeg[^2..]);
    }

    [Fact]
    public void Tiny_images_are_stretched()
    {
        RgbaImage stretched = Image(2, 1, 1, 2, 3, 4, 5, 6, 7, 8).ResizedTo(4, 1);
        Assert.Equal([1, 2, 3, 4, 1, 2, 3, 4, 5, 6, 7, 8, 5, 6, 7, 8], stretched.Pixels);
    }

    [Fact]
    public void Srgb_table_gives_the_formula_s_byte_everywhere()
    {
        int one = BitConverter.SingleToInt32Bits(1f);
        for (int bits = 0; bits <= one; bits += 997)   // a million floats, dense near zero
        {
            float linear = BitConverter.Int32BitsToSingle(bits);
            if (Formula(linear) != Srgb.ByteFromLinear(linear))
                Assert.Fail($"{linear:R}");
        }
        Assert.Equal(0, Srgb.ByteFromLinear(-1f));
        Assert.Equal(255, Srgb.ByteFromLinear(2f));

        static byte Formula(float linear)
        {
            float srgb = linear <= 0.0031308f ? linear * 12.92f : MathF.Pow(linear, 1f / 2.4f) * 1.055f - 0.055f;
            return (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
        }
    }
}

public class PaintBakerTests
{
    private static readonly RgbaImage Paintable = Image(1, 1, 255, 0, 255, 255);

    [Fact]
    public void Paint_follows_the_shader_hue_and_saturation_on_masked_pixels_only()
    {
        RgbaImage grey = Image(2, 1, Solid(2, 128, 128, 128, 255));
        RgbaImage extensions = Image(2, 1, 255, 0, 255, 255, /* masked */ 255, 0, 0, 255 /* not masked */);
        var red = new Paint(0f, 1f, PaintBaker.ValueShift, 1f);   // hue 0, full saturation, brightness unchanged (V 0.55)
        // Red keeps the texel's brightness (V = 128/255).
        Assert.Equal([128, 0, 0, 255, 128, 128, 128, 255], PaintBaker.Bake(grey, extensions, red).Pixels);
    }

    [Fact]
    public void Paint_brightness_is_an_offset_and_strength_zero_does_nothing()
    {
        RgbaImage grey = Image(1, 1, 100, 100, 100, 255);
        RgbaImage brighter = PaintBaker.Bake(grey, Paintable, new Paint(0f, 0f, PaintBaker.ValueShift + 0.2f, 1f));
        Assert.Equal(151, brighter.Pixels[0]);                      // 100/255 + 0.2 = 0.592 -> 151
        Assert.Equal(grey.Pixels, PaintBaker.Bake(grey, Paintable, new Paint(0.5f, 1f, 0f, 0f)).Pixels);
    }

    [Fact]
    public void Dark_desaturated_paint_darkens_the_texture()
    {
        // A desaturated navy as the game stores it: hue ~0.61, low saturation, V below 0.55.
        byte[] navy = PaintBaker.Bake(Image(1, 1, 230, 230, 230, 255), Paintable, new Paint(0.61f, 0.35f, 0.15f, 1f)).Pixels;
        Assert.True(navy[2] > navy[0]);                      // bluish
        Assert.InRange(navy[2], 120, 135);                   // and dark: V = 230/255 + 0.15 - 0.55 = 0.50 -> 128
    }

    [Fact]
    public void Ao_and_opacity_come_from_the_extensions_texture()
    {
        RgbaImage extensions = Image(1, 1, 0, 0, 0, 7);      // AO 0, opacity 7
        Assert.Equal([0, 0, 0, 7], PaintBaker.Bake(Image(1, 1, 255, 255, 255, 255), extensions, null).Pixels);
    }

    [Fact]
    public void Construction_paint_covers_the_whole_texture_ignoring_the_mask()
    {
        // No paint mask anywhere: normal paint changes nothing, construction paint changes all.
        RgbaImage orange = Image(2, 1, Solid(2, 200, 100, 50, 0)), unpaintable = Image(2, 1, Solid(2, 255, 0, 0, 255));
        var red = new Paint(0f, 1f, PaintBaker.ValueShift, 1f);
        Assert.Equal(PaintBaker.Bake(orange, unpaintable, null).Pixels, PaintBaker.Bake(orange, unpaintable, red).Pixels);

        Paint construction = new Paint(0f, 0f, 0.333f, 1f, CoversWholeTexture: true);   // saturation 0: grey
        foreach (RgbaImage? extensions in new[] { unpaintable, null })
        {
            byte[] baked = PaintBaker.Bake(orange, extensions, construction).Pixels;
            Assert.Equal(baked[0], baked[1]);
            Assert.Equal(baked[1], baked[2]);
        }
    }
}

public class PaintTests
{
    [Fact]
    public void Paints_that_look_the_same_share_a_key()
    {
        var paint = new Paint(0.1f, 0.2f, 0.3f, 1f);
        Assert.Equal(Paint.KeyOf(paint), Paint.KeyOf(paint with { Hue = 0.10001f }));
        Assert.Equal(4, new Paint?[] { null, paint, paint with { Hue = 0.11f }, paint with { CoversWholeTexture = true } }
            .Select(Paint.KeyOf).Distinct().Count());
    }
}

public class MaterialBuilderTests
{
    [Fact]
    public void Builder_shares_unpaintable_textures_and_bakes_one_per_paint_otherwise()
    {
        using var folder = new TempFolder();
        var model = new ShipModel { Name = "S" };
        model.Meshes["m"] = new Mesh
        {
            Positions = new Vector3[3], Indices = [0, 1, 2, 0, 2, 1],
            Parts = { new MeshPart(0, 3, "steel"), new MeshPart(3, 3, "paintable") },
        };
        model.Placements.Add(new Placement("A", "m", Matrix4x4.Identity, new Paint(0f, 1f, 0f, 1f)));
        model.Placements.Add(new Placement("B", "m", Matrix4x4.Identity, new Paint(0.5f, 1f, 0f, 1f)));

        MaterialBuilder.Result result = MaterialBuilder.Build(model, TexturesOf, folder.Path, 1024);

        Assert.Equal(5, result.Textures);                    // Steel once, the paintable one per paint, a metal-roughness map each
        Assert.Equal(["Steel", "Paint_Metal_paint1"], model.Placements[0].PartMaterials);
        Assert.Equal(["Steel", "Paint_Metal_paint2"], model.Placements[1].PartMaterials);
        Assert.True(File.Exists(folder.File("textures/Steel.png")));
        Assert.Equal("textures/Paint_Metal_paint2.png", model.Materials["Paint_Metal_paint2"].Texture);

        static MaterialTextures? TexturesOf(string materialKey)
        {
            byte[] grey = Dds(2, 2, Solid(4, 128, 128, 128, 0));
            return materialKey switch
            {
                "steel" => new MaterialTextures("Steel", grey, Dds(2, 2, Solid(4, 255, 0, 0, 255))),
                "paintable" => new MaterialTextures("Paint Metal", grey, Dds(2, 2, Solid(4, 255, 0, 255, 255))),
                _ => null,
            };
        }
    }
}

public class TextureDedupeTests
{
    [Fact]
    public void Materials_that_differ_in_any_one_texture_stay_apart()
    {
        using var folder = new TempFolder();
        // By reflection, so a texture property somebody adds later is covered too.
        foreach (var slot in typeof(ObjMaterial).GetProperties().Where(property => property.PropertyType == typeof(string)))
        {
            var model = new ShipModel { Name = "S" };
            foreach (var (name, shade) in new (string, byte)[] { ("a", 10), ("b", 20) })
            {
                var material = new ObjMaterial(Vector3.One);
                slot.SetValue(material, model.Textures.Add(folder.Path, name, Image(1, 1, shade, 0, 0, 255), TextureKind.Color));
                model.Materials[name] = material;
            }
            Assert.Equal(0, TextureDedupe.Run(model, folder.Path).MaterialsMerged);
        }
    }

    [Fact]
    public void Identical_textures_merge_their_materials_and_the_copy_is_deleted()
    {
        using var folder = new TempFolder();
        RgbaImage red = Image(2, 2, Solid(4, 255, 0, 0, 255)), blue = Image(2, 2, Solid(4, 0, 0, 255, 255));
        var model = new ShipModel { Name = "S" };
        foreach (var (name, image) in new[] { ("a", red), ("b", red), ("c", blue), ("d", red) })
            model.Textures.Add(folder.Path, name, image, TextureKind.Color);
        model.Materials["A"] = new ObjMaterial(Vector3.One, "textures/a.png");
        model.Materials["B"] = new ObjMaterial(Vector3.One, "textures/b.png");
        model.Materials["C"] = new ObjMaterial(Vector3.One, "textures/c.png");
        model.Materials["D"] = new ObjMaterial(Vector3.One, "textures/d.png", Metallic: 0.5f);   // same pixels, other look
        model.Placements.Add(new Placement("p", "m", Matrix4x4.Identity, null) { PartMaterials = ["B", "C", "A", "D"] });

        TextureDedupe.Result result = TextureDedupe.Run(model, folder.Path);

        Assert.Equal(1, result.MaterialsMerged);
        Assert.Equal(1, result.FilesDeleted);
        Assert.Equal(["A", "C", "A", "D"], model.Placements[0].PartMaterials);
        Assert.False(model.Materials.ContainsKey("B"));
        Assert.False(File.Exists(folder.File("textures/b.png")));
        Assert.True(File.Exists(folder.File("textures/d.png")));
    }
}
