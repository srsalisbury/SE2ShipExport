using System.Globalization;
using System.Numerics;
using Xunit;

namespace SE2ShipExport.Tests;

public class ObjWriterTests
{
    private static ShipModel ShipOf(Mesh mesh, params Matrix4x4[] places)
    {
        var model = new ShipModel { Name = "Test" };
        model.Meshes["mesh"] = mesh;
        foreach (Matrix4x4 place in places)
            model.Placements.Add(new Placement($"Block {model.Placements.Count}", "mesh", place, null));
        return model;
    }

    private static Mesh TexturedTriangle() => new()
    {
        Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
        TexCoords = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
        Indices = [0, 1, 2],
    };

    private static (string[] Obj, string[] Mtl) WriteAndRead(ShipModel model, WorkerPool? pool = null)
    {
        using var folder = new TempFolder();
        ObjWriter.Write(model, folder.File("ship.obj"), pool);
        return (File.ReadAllLines(folder.File("ship.obj")), File.ReadAllLines(folder.File("ship.mtl")));
    }

    [Fact]
    public void Each_placement_is_a_group_with_transformed_vertices_and_offset_indices()
    {
        ShipModel model = ShipOf(TexturedTriangle(), Matrix4x4.Identity, Matrix4x4.CreateTranslation(10, 0, 0));
        model.Placements[1].PartMaterials = ["Steel"];
        model.Materials["Steel"] = new ObjMaterial(Vector3.One, "textures/Steel.png");
        var (obj, mtl) = WriteAndRead(model);

        Assert.Contains("g Block_0", obj);
        Assert.Contains("v 10 0 0", obj);                  // second copy moved
        Assert.Contains("f 1/1 3/3 2/2", obj);             // game clockwise -> OBJ counter-clockwise
        Assert.Contains("f 4/1 6/3 5/2", obj);             // positions continue across groups, UVs are shared
        Assert.Equal(3, obj.Count(line => line.StartsWith("vt ")));
        Assert.Contains("usemtl Steel", obj);
        Assert.Contains("newmtl Steel", mtl);
        Assert.Contains("map_Kd textures/Steel.png", mtl);
        Assert.Contains("newmtl default", mtl);
    }

    [Fact]
    public void Mirrored_placements_keep_faces_pointing_outward()
    {
        var (obj, _) = WriteAndRead(ShipOf(TexturedTriangle(), Matrix4x4.CreateScale(-1, 1, 1)));
        Assert.Contains("f 1/1 2/2 3/3", obj);
    }

    [Fact]
    public void Texture_v_is_flipped_for_obj()
    {
        var (obj, _) = WriteAndRead(ShipOf(TexturedTriangle(), Matrix4x4.Identity));
        Assert.Contains("vt 0 1", obj);
        Assert.Contains("vt 0 0", obj);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Chunks_come_out_whole_and_in_order(int workers)
    {
        const int Triangles = 70_000, Corners = Triangles * 3;   // more lines than one chunk
        var mesh = new Mesh
        {
            Positions = Enumerable.Range(0, Corners).Select(i => new Vector3(i * 0.25f, -i, 1f / (i + 1))).ToArray(),
            Normals = Enumerable.Repeat(Vector3.UnitY, Corners).ToArray(),
            Indices = Enumerable.Range(0, Corners).ToArray(),
        };
        // The first two are turned the same way: they share their normals.
        ShipModel model = ShipOf(mesh, Matrix4x4.Identity, Matrix4x4.CreateTranslation(1, 0, 0), Matrix4x4.CreateRotationX(MathF.PI));
        using var pool = new WorkerPool(workers);
        var (obj, _) = WriteAndRead(model, pool);

        string[] vertices = obj.Where(line => line.StartsWith("v ")).ToArray();
        Assert.Equal(Corners * 3, vertices.Length);
        for (int i = 0; i < Corners; i += 991)
        {
            string line = vertices[Corners + i];   // of the second copy
            float[] at = line.Split(' ')[1..].Select(number => float.Parse(number, CultureInfo.InvariantCulture)).ToArray();
            Assert.True(Vector3.Distance(mesh.Positions[i] + Vector3.UnitX, new Vector3(at[0], at[1], at[2])) < 0.02f, line);
        }
        Assert.Equal(Corners * 2, obj.Count(line => line.StartsWith("vn ")));
        const int LastVertex = Corners * 3, LastNormal = Corners * 2;
        Assert.Equal($"f {LastVertex - 2}//{LastNormal - 2} {LastVertex}//{LastNormal} {LastVertex - 1}//{LastNormal - 1}", obj[^1]);
    }
}
