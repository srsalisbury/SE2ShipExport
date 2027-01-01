using System.Numerics;

namespace SE2ShipExport.Bench;

/// <summary>
/// Checks that two exports of the same ship hold the same thing, however each file is laid out: every texture pixel, every
/// corner of the .obj, and the .glb files' parts, materials, images and (for a sample) vertices.
/// </summary>
internal static class ExportComparer
{
    // How far rounding may move things: relative to the distance from the origin, except for normals.
    private const float ObjTolerance = 2e-5f, NormalTolerance = 3e-4f, GlbTolerance = 1e-4f;

    /// <summary>Copies of a block share their mesh, so the vertices of one part in this many are compared (and all armor).</summary>
    private const int SampleEvery = 7;

    /// <returns>The number of problems found.</returns>
    public static int Run(string first, string second)
    {
        int problems = CompareTextures(first, second) + CompareObj(Path.Combine(first, "ship.obj"), Path.Combine(second, "ship.obj"));
        foreach (string glb in new[] { "ship.glb", "ship_web.glb" })
            problems += CompareGlb(Path.Combine(first, glb), Path.Combine(second, glb));
        Console.WriteLine(problems == 0 ? "SAME" : $"DIFFERENT: {problems} problems");
        return problems;
    }

    private static int CompareTextures(string first, string second)
    {
        string[] names = TextureNames(first), otherNames = TextureNames(second);
        bool sameNames = names.SequenceEqual(otherNames);
        int different = names.Intersect(otherNames).AsParallel().Count(name => !SamePixels(
            PngReader.Read(Path.Combine(first, "textures", name)), PngReader.Read(Path.Combine(second, "textures", name))));
        Console.WriteLine($"textures: {names.Length} PNGs, {different} with different pixels{(sameNames ? "" : ", file names differ")}");
        return different + (sameNames ? 0 : 1);

        static string[] TextureNames(string export) =>
            Directory.GetFiles(Path.Combine(export, "textures")).Select(file => Path.GetFileName(file)).Order().ToArray();
        static bool SamePixels(RgbaImage a, RgbaImage b) => a.Width == b.Width && a.Pixels.AsSpan().SequenceEqual(b.Pixels);
    }

    /// <summary>Reads both files side by side, corner by corner, with every index looked up.</summary>
    private static int CompareObj(string first, string second)
    {
        using IEnumerator<ObjReader.Corner> ours = ObjReader.Corners(first).GetEnumerator(), theirs = ObjReader.Corners(second).GetEnumerator();
        long corners = 0, mismatches = 0;
        float position = 0, texCoord = 0, normal = 0;   // the largest differences
        while (true)
        {
            bool more = ours.MoveNext();
            if (more != theirs.MoveNext())
            {
                mismatches++;   // one file is longer
                break;
            }
            if (!more)
                break;
            corners++;
            ObjReader.Corner a = ours.Current, b = theirs.Current;
            if (a.Group != b.Group || a.Material != b.Material)
                mismatches++;
            position = Math.Max(position, RelativeDistance(a.Position, b.Position));
            texCoord = Math.Max(texCoord, Vector2.Distance(a.TexCoord, b.TexCoord) / Math.Max(1, a.TexCoord.Length()));
            normal = Math.Max(normal, Vector3.Distance(a.Normal, b.Normal));
        }
        Console.WriteLine($"obj: {corners / 3:N0} triangles, {mismatches} mismatches; largest difference: " +
            $"position {position:0.0e0}, uv {texCoord:0.0e0} (relative), normal {normal:0.0e0}");
        return mismatches == 0 && position < ObjTolerance && texCoord < ObjTolerance && normal < NormalTolerance ? 0 : 1;
    }

    private static int CompareGlb(string first, string second)
    {
        GlbReader ours = new(first), theirs = new(second);
        GlbReader.Part[] parts = ours.Parts().ToArray(), otherParts = theirs.Parts().ToArray();
        int mismatches = Math.Abs(parts.Length - otherParts.Length);
        long triangles = 0;
        float position = 0;
        foreach (var (number, (part, other)) in parts.Zip(otherParts).Index())
        {
            if (part.Primitives.Length != other.Primitives.Length)
            {
                mismatches++;
                continue;
            }
            bool withVertices = number % SampleEvery == 0 || part.Name.StartsWith(ArmorBuilder.NamePrefix);
            foreach (var (a, b) in part.Primitives.Zip(other.Primitives))
            {
                int[] indices = ours.Indices(a), otherIndices = theirs.Indices(b);
                if (indices.Length != otherIndices.Length || ours.MaterialName(a) != theirs.MaterialName(b))
                {
                    mismatches++;
                    continue;
                }
                triangles += indices.Length / 3;
                if (!withVertices)
                    continue;
                GlbReader.Vertex[] vertices = ours.Vertices(a), otherVertices = theirs.Vertices(b);
                foreach (var (index, otherIndex) in indices.Zip(otherIndices))
                {
                    GlbReader.Vertex vertex = vertices[index], otherVertex = otherVertices[otherIndex];
                    position = Math.Max(position, RelativeDistance(Vector3.Transform(vertex.Position, part.Transform),
                        Vector3.Transform(otherVertex.Position, other.Transform)));
                    if (vertex.PackedNormal != otherVertex.PackedNormal || vertex.TexCoord != otherVertex.TexCoord)
                        mismatches++;
                }
            }
        }
        string[] images = ours.ImageHashes(), otherImages = theirs.ImageHashes();
        int differentImages = images.Except(otherImages).Count() + otherImages.Except(images).Count();
        Console.WriteLine($"{Path.GetFileName(first)}: {parts.Length} / {otherParts.Length} parts, {triangles:N0} triangles, " +
            $"{mismatches} mismatches, largest position difference {position:0.0e0} (relative); " +
            $"images {images.Length} / {otherImages.Length}, {differentImages} different; " +
            $"materials {ours.MaterialCount} / {theirs.MaterialCount}");
        return mismatches + differentImages + Math.Abs(ours.MaterialCount - theirs.MaterialCount) + (position < GlbTolerance ? 0 : 1);
    }

    private static float RelativeDistance(Vector3 a, Vector3 b) => Vector3.Distance(a, b) / Math.Max(1, a.Length());
}
