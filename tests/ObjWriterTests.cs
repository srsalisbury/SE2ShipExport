using System.Numerics;
using SE2ShipExport;
using Xunit;

public class ObjWriterTests
{
    private static Mesh Triangle() => new()
    {
        Positions = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) },
        TexCoords = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1) },
        Indices = new[] { 0, 1, 2 },
    };

    private static (string[] Obj, string[] Mtl) WriteAndRead(ShipModel model)
    {
        string path = Path.Combine(Path.GetTempPath(), $"se2shipexport_test_{Guid.NewGuid():N}.obj");
        try
        {
            ObjWriter.Write(model, path);
            return (File.ReadAllLines(path), File.ReadAllLines(Path.ChangeExtension(path, ".mtl")));
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, ".mtl"));
        }
    }

    [Fact]
    public void Each_placement_is_a_group_with_transformed_vertices_and_offset_indices()
    {
        var model = new ShipModel { Name = "Test" };
        model.Meshes["tri"] = Triangle();
        model.Placements.Add(new Placement("Block A", "tri", Matrix4x4.Identity, null));
        model.Placements.Add(new Placement("BlockB", "tri", Matrix4x4.CreateTranslation(10, 0, 0), null) { PartMaterials = ["Steel"] });
        model.Materials["Steel"] = new ObjMaterial(Vector3.One, "textures/Steel.png");
        var (obj, mtl) = WriteAndRead(model);

        Assert.Contains("g Block_A", obj);
        Assert.Contains("v 10 0 0", obj);                  // second copy moved
        Assert.Contains("f 1/1 3/3 2/2", obj);
        Assert.Contains("f 4/4 6/6 5/5", obj);             // game clockwise -> OBJ counter-clockwise; indices continue across groups
        Assert.Contains("usemtl Steel", obj);
        Assert.Contains("newmtl Steel", mtl);
        Assert.Contains("map_Kd textures/Steel.png", mtl);
        Assert.Contains("newmtl default", mtl);
    }

    [Fact]
    public void Mirrored_placements_keep_faces_pointing_outward()
    {
        var model = new ShipModel { Name = "Test" };
        model.Meshes["tri"] = Triangle();
        model.Placements.Add(new Placement("M", "tri", Matrix4x4.CreateScale(-1, 1, 1), null));
        var (obj, _) = WriteAndRead(model);
        Assert.Contains("f 1/1 2/2 3/3", obj);
    }

    [Fact]
    public void Texture_v_is_flipped_for_obj()
    {
        var model = new ShipModel { Name = "Test" };
        model.Meshes["tri"] = Triangle();
        model.Placements.Add(new Placement("A", "tri", Matrix4x4.Identity, null));
        var (obj, _) = WriteAndRead(model);
        Assert.Contains("vt 0 1", obj);
        Assert.Contains("vt 0 0", obj);
    }
}
