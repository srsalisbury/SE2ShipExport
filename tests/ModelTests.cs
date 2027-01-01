using System.Numerics;
using Xunit;
using static SE2ShipExport.Tests.TestData;

namespace SE2ShipExport.Tests;

public class StageChangesTests
{
    private static Mesh ThreeParts() => new()
    {
        Positions = new Vector3[9],
        Indices = Enumerable.Range(0, 9).ToArray(),
        Parts = { new MeshPart(0, 3, "steel", "Frame"), new MeshPart(3, 3, "glass", "Window"), new MeshPart(6, 3, "steel", "Panel") },
    };

    private static StageChanges Changes(string[] hidden, params (string Part, string Material)[] materials) =>
        new(hidden.ToHashSet(), materials.ToDictionary(change => change.Part, change => change.Material));

    [Fact]
    public void Hidden_parts_are_removed_and_ranges_closed_up()
    {
        Mesh mesh = Changes(["Window"]).Apply(ThreeParts(), out List<string> unknown);
        Assert.Empty(unknown);
        Assert.Equal([0, 1, 2, 6, 7, 8], mesh.Indices);
        Assert.Equal([new MeshPart(0, 3, "steel", "Frame"), new MeshPart(3, 3, "steel", "Panel")], mesh.Parts);
    }

    [Fact]
    public void Material_overrides_replace_the_part_material()
    {
        Mesh mesh = Changes([], ("Panel", "scaffold")).Apply(ThreeParts(), out _);
        Assert.Equal(["steel", "glass", "scaffold"], mesh.Parts.Select(part => part.MaterialKey));
        Assert.Equal(9, mesh.Indices.Length);
    }

    [Fact]
    public void Unknown_parts_are_reported_and_change_nothing()
    {
        Mesh mesh = Changes(["Nope"], ("Other", "x")).Apply(ThreeParts(), out List<string> unknown);
        Assert.Equal(["Nope", "Other"], unknown);
        Assert.Equal(9, mesh.Indices.Length);
    }

    [Fact]
    public void Key_is_stable_and_empty_without_changes()
    {
        Assert.Equal("", StageChanges.None.Key());
        Assert.Equal(Changes(["b", "a"], ("p", "m")).Key(), Changes(["a", "b"], ("p", "m")).Key());
        Assert.NotEqual(Changes(["a"]).Key(), Changes(["b"]).Key());
    }

    [Fact]
    public void More_materials_replace_those_of_the_same_parts_and_keep_the_rest()
    {
        StageChanges changes = Changes(["Frame"], ("Window", "old"), ("Panel", "scaffold"))
            .WithMaterials([KeyValuePair.Create("Window", "glow")]);
        Assert.Equal(Changes(["Frame"], ("Window", "glow"), ("Panel", "scaffold")).Key(), changes.Key());
        Assert.True(StageChanges.None.IsEmpty);   // not changed by building on it
    }
}

public class ShipModelTests
{
    [Theory]
    [InlineData(0f, 0f, -1f, 0f, 1f, 0f)]   // VRage's default: forward -Z
    [InlineData(1f, 0f, 0f, 0f, 0f, 1f)]    // a ship built on its side
    [InlineData(0f, -1f, 0f, 1f, 0f, 0f)]
    public void Cockpit_forward_becomes_plus_z_and_up_plus_y(float forwardX, float forwardY, float forwardZ, float upX, float upY, float upZ)
    {
        Vector3 forward = new(forwardX, forwardY, forwardZ), up = new(upX, upY, upZ);
        Matrix4x4 frame = ShipModel.FrameFromCockpit(forward, up);
        Assert.True(Vector3.Distance(Vector3.TransformNormal(forward, frame), Vector3.UnitZ) < 1e-5f);
        Assert.True(Vector3.Distance(Vector3.TransformNormal(up, frame), Vector3.UnitY) < 1e-5f);
        Assert.Equal(1f, frame.GetDeterminant(), 4);   // a rotation: nothing mirrored
    }
}

public class PackedMeshTests
{
    [Fact]
    public void Hidden_corners_stay_out_of_the_glb()
    {
        // As StageChanges leaves them: the triangles are gone, the corners are not. One is even unusable.
        var mesh = new Mesh
        {
            Positions = [new(1000, 0, 0), Vector3.Zero, Vector3.UnitX, new(float.NaN, 0, 0), Vector3.UnitY],
            TexCoords = [new(9, 9), new(0, 0), new(1, 0), new(9, 9), new(0, 1)],
            Indices = [1, 2, 4],
        };
        PackedMesh packed = PackedMesh.Of(mesh)!;
        Assert.Equal(3, packed.VertexCount);
        Assert.Equal([0, 0, 2, 0, 1, 0], packed.Parts[0].IndexData);   // glTF winds the other way
        Assert.Equal(1f, BitConverter.ToSingle(packed.TexCoords!, PackedMesh.TexCoordStride));
        Vector3 corner = Vector3.Transform(new Vector3(packed.Max[0], packed.Max[1], packed.Max[2]) / short.MaxValue, packed.Dequantize);
        Assert.True(Vector3.Distance(new Vector3(1, 1, 0), corner) < 1e-3f, corner.ToString());
    }
}

public class LightGlowTests
{
    private const string Guid = "3f2a0000-0000-0000-0000-000000000001";

    [Fact]
    public void Glow_key_round_trips()
    {
        var orange = new Vector3(1f, 0.5f, 0.25f);
        Assert.Equal(Guid, LightGlow.Parse(LightGlow.Key(Guid, orange), out Vector3? glow));
        Assert.Equal(orange, glow);
        Assert.Equal("plain", LightGlow.Parse("plain", out Vector3? none));
        Assert.Null(none);
    }

    [Fact]
    public void Tint_colours_only_the_glowing_pixels()
    {
        RgbaImage color = Image(2, 1, Solid(2, 100, 100, 100, 0));
        RgbaImage extensions = Image(2, 1, 255, 0, 0, 255, 255, 255, 0, 255);   // second pixel fully emissive
        LightGlow.Tint(color, extensions, Vector3.UnitX);
        Assert.Equal([100, 100, 100, 0, 255, 0, 0, 0], color.Pixels);
    }
}
