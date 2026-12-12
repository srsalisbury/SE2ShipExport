using System.Numerics;
using SE2ShipExport;
using Xunit;

public class TextureDedupeTests
{
    [Fact]
    public void Identical_textures_merge_their_materials_and_the_copy_is_deleted()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"se2se_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "textures"));
            byte[] red = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 255, 0, 0, 255 }).ToArray();
            byte[] blue = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 0, 0, 255, 255 }).ToArray();
            Png.Write(Path.Combine(folder, "textures", "a.png"), 2, 2, red);
            Png.Write(Path.Combine(folder, "textures", "b.png"), 2, 2, red);
            Png.Write(Path.Combine(folder, "textures", "c.png"), 2, 2, blue);
            Png.Write(Path.Combine(folder, "textures", "d.png"), 2, 2, red);
            var model = new ShipModel { Name = "S" };
            model.Materials["A"] = new ObjMaterial(Vector3.One, "textures/a.png");
            model.Materials["B"] = new ObjMaterial(Vector3.One, "textures/b.png");
            model.Materials["C"] = new ObjMaterial(Vector3.One, "textures/c.png");
            model.Materials["D"] = new ObjMaterial(Vector3.One, "textures/d.png", Metallic: 0.5f);   // same pixels, other look
            model.Placements.Add(new Placement("p", "m", Matrix4x4.Identity, null) { PartMaterials = ["B", "C", "A", "D"] });

            TextureDedupe.Result r = TextureDedupe.Run(model, folder);

            Assert.Equal(1, r.MaterialsMerged);
            Assert.Equal(1, r.FilesDeleted);
            Assert.Equal(new[] { "A", "C", "A", "D" }, model.Placements[0].PartMaterials);
            Assert.False(model.Materials.ContainsKey("B"));
            Assert.False(File.Exists(Path.Combine(folder, "textures", "b.png")));
            Assert.True(File.Exists(Path.Combine(folder, "textures", "d.png")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
