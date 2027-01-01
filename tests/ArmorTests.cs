using System.Numerics;
using Xunit;
using static SE2ShipExport.Tests.TestData;

namespace SE2ShipExport.Tests;

public class ArmorGeometryTests
{
    [Fact]
    public void Forward_and_up_give_the_identity_rotation_and_offsets_are_half_cells()
    {
        Matrix4x4 transform = ArmorGeometry.SideTransform(0, 4, new Vector3(2, 0, -4));   // Forward = -Z, Up = +Y
        Assert.Equal(Matrix4x4.CreateTranslation(0.25f, 0, -0.5f), transform);
    }

    [Fact]
    public void Rotations_are_proper_and_follow_the_shader_axes()
    {
        for (int forward = 0; forward < 6; forward++)
            for (int up = 0; up < 6; up++)
            {
                if (forward / 2 == up / 2)
                    continue;   // the same axis: they must be perpendicular
                Matrix4x4 transform = ArmorGeometry.SideTransform(forward, up, Vector3.Zero);
                Assert.Equal(1f, transform.GetDeterminant(), 3);
                Assert.Equal(-ArmorGeometry.Direction(forward), Vector3.TransformNormal(Vector3.UnitZ, transform));
                Assert.Equal(ArmorGeometry.Direction(up), Vector3.TransformNormal(Vector3.UnitY, transform));
            }
    }

    [Fact]
    public void Projected_uvs_match_the_shader_for_a_face_looking_along_z()
    {
        // ComputeUVs: n = +Z, u basis Y -> v = cross(z, y) = -x, u = cross(z, -x) = -y.
        Vector2 uv = ArmorGeometry.ProjectUv(new Vector3(1, 2, 0), Vector3.UnitZ, new Vector2(7));
        Assert.Equal((-2f + 0.125f) / 7f + 8f, uv.X, 4);
        Assert.Equal((-1f + 0.125f) / 7f + 8f, uv.Y, 4);
    }

    [Theory]
    [InlineData(1, 0, 0)] [InlineData(-1, 0, 0)] [InlineData(0, 1, 0)] [InlineData(0, -1, 0)]
    [InlineData(0, 0, 1)] [InlineData(0, 0, -1)] [InlineData(0.6, 0, -0.8)] [InlineData(-0.577, 0.577, 0.577)]
    public void Packed_normals_unpack_with_their_signs(float x, float y, float z)
    {
        Vector3 normal = Vector3.Normalize(new Vector3(x, y, z)), unpacked = GameVertexFormat.UnpackNormal(Pack(normal));
        Assert.True(Vector3.Distance(normal, unpacked) < 0.01f, $"{normal} -> {unpacked}");

        // The game's VertexFormatHelper.PackNormal, re-stated for the test.
        static uint Pack(Vector3 normal)
        {
            uint x = (ushort)(0.5f * (normal.X + 1f) * 32767f), y = (ushort)(0.5f * (normal.Y + 1f) * 32767f);
            uint signOfZ = normal.Z > 0f ? 1u << 15 : 0;
            return x | signOfZ | (y << 16);
        }
    }
}

public class ArmorPatternTests
{
    [Fact]
    public void Pattern_mirrors_tiles_and_shifts_every_other_row()
    {
        // 2x1 texture: left pixel 10, right pixel 200 (grey). Tiles: none, mirrored / rotated, none.
        byte[] texture = Dds(2, 1, [10, 10, 10, 255, 200, 200, 200, 255]);
        var material = new TilingMaterial("T", [new MaterialTextures("T", texture, null)], [(0, 0), (0, 1), (0, 2), (0, 0)], 2, 2, 7, 7);

        ArmorPattern pattern = ArmorPattern.Compose(material, 4096, WorkerPool.Inline)!;

        Assert.Equal(new Vector2(2, 2), pattern.Period);
        Assert.Equal((4, 2), (pattern.ColorMetal.Width, pattern.ColorMetal.Height));
        // Row 0: tile 0 as is (10, 200), tile 1 mirrored (200, 10).
        Assert.Equal([10, 200, 200, 10], Row(0));
        // Row 1 is shifted by 1/VToURatio = half a unit (one pixel): u = 0.75, 1.25, 1.75, 2.25 fall in
        // tile 2 (rotated), 3, 3, 2 (rotated) -> samples 10, 10, 200, 200.
        Assert.Equal([10, 10, 200, 200], Row(1));

        byte[] Row(int y) => Enumerable.Range(0, 4).Select(x => pattern.ColorMetal.Pixels[(y * 4 + x) * 4]).ToArray();
    }

    [Fact]
    public void Lines_and_chips_drop_out_of_the_clean_surface()
    {
        // 4x2: six plain grey paintable pixels (124, metal 100), one dark panel line, one bright bare chip.
        byte[] colorMetal = [.. Solid(6, 124, 124, 124, 100), 30, 30, 30, 100, 240, 240, 240, 255];
        byte[] extensions = [.. Solid(6, 250, 0, 255, 255), 120, 0, 255, 255, 255, 0, 0, 255];
        byte[] normalRoughness = [.. Solid(6, 128, 128, 255, 90), 128, 128, 255, 200, 128, 128, 255, 20];
        var plate = new MaterialTextures("Plate", Dds(4, 2, colorMetal), Dds(4, 2, extensions), Dds(4, 2, normalRoughness));

        CleanSurface surface = CleanSurface.Of(OneTile(plate))!;

        Assert.Equal([124, 124, 124, 100], surface.ColorMetal.Pixels);   // the line and the chip are gone
        Assert.Equal(255, surface.Extensions.Pixels[ExtensionsChannel.PaintMask]);
        Assert.Equal(100 / 255f, surface.Metallic, 3);
        Assert.Equal(90 / 255f, surface.Roughness!.Value, 3);
    }

    [GameFilesFact]
    public void Real_light_armor_cleans_to_its_mid_grey()
    {
        CleanSurface surface = CleanSurface.Of(OneTile(GameLightArmor()))!;
        Assert.InRange(surface.ColorMetal.Pixels[0], 110, 140);          // the plain plate grey, not the lines
        Assert.Equal(255, surface.Extensions.Pixels[ExtensionsChannel.PaintMask]);
        Assert.InRange(surface.Metallic, 0.2f, 0.6f);
    }
}

public class ArmorBuilderTests
{
    private static readonly Paint Navy = new(0.61f, 0.35f, 0.3f, 1f);

    private readonly ShipModel _model = new() { Name = "S" };

    [Fact]
    public void Builder_makes_one_mesh_per_material_and_paint_with_period_scaled_uvs()
    {
        using var folder = new TempFolder();
        TilingMaterial material = OneTile(new MaterialTextures("Plate", Dds(2, 2, Solid(4, 128, 128, 128, 128)), null));
        var red = new Paint(0, 1, 0.55f, 1);
        ArmorSide[] sides =
        [
            new("triangle", Matrix4x4.Identity, red, "m", false),
            new("triangle", Matrix4x4.CreateTranslation(1, 0, 0), red, "m", false),
            new("triangle", Matrix4x4.Identity, default, "m", false),
        ];
        using var pool = new WorkerPool(2);   // also checks the parallel texture writes

        ArmorBuilder.Result result = ArmorBuilder.Build(_model, sides, _ => ArmorTriangle(), _ => material, folder.Path, 64, pool: pool);

        Assert.Equal(2, result.Looks);                       // two paints
        Assert.Equal(3, result.Triangles);
        Assert.True(File.Exists(folder.File("textures/Armor_Plate.png")));
        Placement first = _model.Placements[0];
        Assert.Equal(6, _model.Meshes[first.MeshKey].Positions.Length);
        Assert.Equal("textures/Armor_Plate.png", FirstMaterial().Texture);
        // UV = projected / period (period 1 x 2 for a 1x1 pattern: rows alternate).
        Vector2 expected = ArmorGeometry.ProjectUv(Vector3.Zero, Vector3.UnitZ, new Vector2(7)) / new Vector2(1, 2);
        Assert.Equal(expected, _model.Meshes[first.MeshKey].TexCoords![0]);
    }

    [Fact]
    public void Locked_armor_sides_get_one_flat_painted_colour_with_metal_and_roughness()
    {
        using var folder = new TempFolder();
        TilingMaterial material = OneTile(new MaterialTextures("Plate",
            Dds(2, 2, Solid(4, 124, 124, 124, 100)), Dds(2, 2, Solid(4, 255, 0, 255, 255))));
        ArmorSide[] sides =
        [
            new("triangle", Matrix4x4.Identity, Navy, "m", true),
            new("triangle", Matrix4x4.CreateTranslation(1, 0, 0), Navy, "m", true),
        ];

        ArmorBuilder.Result result = ArmorBuilder.Build(_model, sides, _ => ArmorTriangle(), _ => material, folder.Path, 64);

        Assert.Equal(1, result.Looks);
        Assert.Equal(100 / 255f, FirstMaterial().Metallic!.Value, 3);
        Assert.Equal(4, PngReader.Read(folder.File(FirstMaterial().Texture!)).Width);   // a small swatch
    }

    [Fact]
    public void Lines_darken_the_clean_colour_along_grooves_and_write_a_mirrored_opengl_normal_map()
    {
        using var folder = new TempFolder();
        // 2x1 texture: a grimy dark left pixel that is plate (displacement 128) and a clean right pixel
        // that is a groove (displacement 32). Normal x = 200, y = 60 everywhere.
        var textures = new MaterialTextures("Plate", Dds(2, 1, [40, 40, 40, 100, 124, 124, 124, 100]), Dds(2, 1, Solid(2, 255, 0, 255, 255)),
            Dds(2, 1, Solid(2, 200, 60, 230, 90)), Dds(2, 1, [128, 128, 128, 255, 32, 32, 32, 255]));
        // 2x1 tiles: tile 0 plain, tile 1 mirrored along u.
        var material = new TilingMaterial("Plate", [textures], [(0, 0), (0, 1)], 2, 1, 7, 7);

        ArmorBuilder.Build(_model, [new("triangle", Matrix4x4.Identity, default, "m", false)], _ => ArmorTriangle(), _ => material, folder.Path, 64);

        Assert.NotNull(FirstMaterial().Metallic);
        RgbaImage color = PngReader.Read(folder.File(FirstMaterial().Texture!));
        Assert.Equal((4, 2), (color.Width, color.Height));          // 2 tiles wide, 2 rows (row offset)
        // Row 0: tile 0 = plate, groove; tile 1 (mirrored) = groove, plate. The grime is gone: plate pixels match.
        byte plate = color.Pixels[0], groove = color.Pixels[4];
        Assert.Equal([plate, groove, groove, plate], new[] { 0, 4, 8, 12 }.Select(at => color.Pixels[at]));
        Assert.True(groove < plate - 20);

        RgbaImage normal = PngReader.Read(folder.File(FirstMaterial().NormalMap!));
        Assert.Equal([200, 255 - 60], normal.Pixels[..2]);          // tile 0: x as is, green flipped to OpenGL
        Assert.Equal([255 - 200, 255 - 60], normal.Pixels[8..10]);  // tile 1 mirrored along u: x negated
    }

    [GameFilesFact]
    public void Real_light_armor_gets_a_mostly_flat_normal_map()
    {
        using var folder = new TempFolder();
        var material = new TilingMaterial("L", [GameLightArmor()], [(0, 0), (0, 1), (0, 2), (0, 3)], 2, 2, 7, 7);
        ArmorBuilder.Build(_model, [new("triangle", Matrix4x4.Identity, Navy, "m", false)], _ => ArmorTriangle(), _ => material, folder.Path, 512);
        // Blue is the height of the normal: high on flat surfaces, so the channels really are x, y, z.
        RgbaImage normal = PngReader.Read(folder.File(FirstMaterial().NormalMap!));
        Assert.True(normal.Pixels.Chunk(4).Average(pixel => pixel[2]) > 200);
    }

    [Fact]
    public void A_texture_that_cannot_be_written_does_not_lose_the_hull()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("textures/Armor_plate.png"));   // a folder is in the file's place
        TilingMaterial material = OneTile(new MaterialTextures("plate", Dds(2, 2, new byte[16]), null));
        ArmorSide[] sides = [new("triangle", Matrix4x4.Identity, default, "m", false)];
        using var pool = new WorkerPool(2);
        Assert.ThrowsAny<Exception>(() => ArmorBuilder.Build(_model, sides, _ => ArmorTriangle(), _ => material, folder.Path, 64, pool: pool));
        Assert.Single(_model.Placements);
    }

    private ObjMaterial FirstMaterial() => _model.Materials[_model.Placements[0].PartMaterials![0]];
}
