using System.Numerics;
using SE2ShipExport;
using Xunit;

public class BuildStageTests
{
    private static Mesh ThreeParts() => new()
    {
        Positions = new Vector3[9],
        Indices = Enumerable.Range(0, 9).ToArray(),
        Parts = { new MeshPart(0, 3, "steel", "Frame"), new MeshPart(3, 3, "glass", "Window"), new MeshPart(6, 3, "steel", "Panel") },
    };

    private static StageChanges Changes(string[] hidden, params (string Part, string Material)[] materials) =>
        new(hidden.ToHashSet(), materials.ToDictionary(m => m.Part, m => m.Material));

    [Fact]
    public void HiddenPartsAreRemovedAndRangesCompacted()
    {
        Mesh m = Changes(new[] { "Window" }).Apply(ThreeParts(), out var unknown);
        Assert.Empty(unknown);
        Assert.Equal(new[] { 0, 1, 2, 6, 7, 8 }, m.Indices);
        Assert.Equal(2, m.Parts.Count);
        Assert.Equal((0, 3, "Frame"), (m.Parts[0].Start, m.Parts[0].Count, m.Parts[0].Name));
        Assert.Equal((3, 3, "Panel"), (m.Parts[1].Start, m.Parts[1].Count, m.Parts[1].Name));
    }

    [Fact]
    public void MaterialOverridesReplaceThePartMaterial()
    {
        Mesh m = Changes(Array.Empty<string>(), ("Panel", "scaffold")).Apply(ThreeParts(), out _);
        Assert.Equal(new[] { "steel", "glass", "scaffold" }, m.Parts.Select(p => p.MaterialKey));
        Assert.Equal(9, m.Indices.Length);
    }

    [Fact]
    public void UnknownPartsAreReportedAndChangeNothing()
    {
        Mesh m = Changes(new[] { "Nope" }, ("Other", "x")).Apply(ThreeParts(), out var unknown);
        Assert.Equal(new[] { "Nope", "Other" }, unknown);
        Assert.Equal(9, m.Indices.Length);
    }

    [Fact]
    public void KeyIsStableAndEmptyWithoutChanges()
    {
        Assert.Equal("", Changes(Array.Empty<string>()).Key());
        Assert.Equal(Changes(new[] { "b", "a" }, ("p", "m")).Key(), Changes(new[] { "a", "b" }, ("p", "m")).Key());
        Assert.NotEqual(Changes(new[] { "a" }).Key(), Changes(new[] { "b" }).Key());
    }

    [Fact]
    public void ConstructionPaintCoversTheWholeTextureIgnoringTheMask()
    {
        // Mid-grey texture, no paint mask anywhere: normal paint changes nothing, construction paint changes all.
        byte[] cm = { 200, 100, 50, 0, 200, 100, 50, 0 };
        byte[] ext = { 255, 0, 0, 255, 255, 0, 0, 255 };
        var red = new Vector4(0f, 1f, PaintBaker.ValueShift, 1f);
        Assert.Equal(PaintBaker.Bake(cm, ext, null), PaintBaker.Bake(cm, ext, red));

        Vector4 construction = StageChanges.ConstructionPaint(new Vector4(0f, 0f, 0.333f, 1f));
        Assert.True(PaintBaker.IsWholeTexture(construction));
        byte[] grey = PaintBaker.Bake(cm, ext, construction);
        Assert.Equal(grey[0], grey[1]);   // saturation 0: grey
        Assert.Equal(grey[1], grey[2]);
        // Also without an extensions texture.
        byte[] noExt = PaintBaker.Bake(cm, null, construction);
        Assert.Equal(noExt[0], noExt[2]);
    }
}

public class FrameTests
{
    [Theory]
    [InlineData(0f, 0f, -1f, 0f, 1f, 0f)]   // VRage's default: forward -Z
    [InlineData(1f, 0f, 0f, 0f, 0f, 1f)]    // a ship built on its side
    [InlineData(0f, -1f, 0f, 1f, 0f, 0f)]
    public void CockpitForwardBecomesPlusZAndUpPlusY(float fx, float fy, float fz, float ux, float uy, float uz)
    {
        var m = ShipModel.FrameFromCockpit(new Vector3(fx, fy, fz), new Vector3(ux, uy, uz));
        Vector3 f = Vector3.TransformNormal(new Vector3(fx, fy, fz), m), u = Vector3.TransformNormal(new Vector3(ux, uy, uz), m);
        Assert.True(Vector3.Distance(f, Vector3.UnitZ) < 1e-5f, $"forward -> {f}");
        Assert.True(Vector3.Distance(u, Vector3.UnitY) < 1e-5f, $"up -> {u}");
        Assert.Equal(1f, m.GetDeterminant(), 4);   // a rotation: nothing mirrored
    }
}
