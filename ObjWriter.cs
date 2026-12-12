using System.Globalization;
using System.Numerics;
using System.Text;

namespace SE2ShipExport;

/// <summary>
/// Writes a <see cref="ShipModel"/> as Wavefront OBJ plus a .mtl. One group per placement, so blocks stay
/// separate objects in Blender, and one material switch per mesh part. Plain C#: safe on a background thread.
/// </summary>
public static class ObjWriter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const string DefaultMaterial = "default";

    /// <summary>Writes <paramref name="objPath"/> and the .mtl beside it. Returns the triangle count written.</summary>
    public static int Write(ShipModel model, string objPath)
    {
        string mtlPath = Path.ChangeExtension(objPath, ".mtl");
        var used = new HashSet<string>(StringComparer.Ordinal);
        int triangles = 0;

        using (var w = new StreamWriter(objPath, false, new UTF8Encoding(false)))
        {
            w.WriteLine($"# {model.Name} - exported by SE2ShipExport");
            w.WriteLine($"mtllib {Path.GetFileName(mtlPath)}");
            int vBase = 1, vtBase = 1, vnBase = 1;
            foreach (Placement p in model.Placements)
            {
                if (!model.Meshes.TryGetValue(p.MeshKey, out Mesh? mesh) || mesh.Indices.Length < 3)
                    continue;
                w.WriteLine($"g {Safe(p.Name)}");

                Matrix4x4 normalM = NormalMatrix(p.Transform);
                bool mirrored = Determinant3(p.Transform) < 0f;

                foreach (Vector3 v in mesh.Positions)
                {
                    Vector3 t = Vector3.Transform(v, p.Transform);
                    w.WriteLine(string.Create(Inv, $"v {t.X:0.#####} {t.Y:0.#####} {t.Z:0.#####}"));
                }
                bool hasUv = mesh.TexCoords is { } uv0 && uv0.Length == mesh.Positions.Length;
                if (hasUv)
                    foreach (Vector2 t in mesh.TexCoords!)
                        w.WriteLine(string.Create(Inv, $"vt {t.X:0.#####} {1f - t.Y:0.#####}"));   // OBJ: v up
                bool hasN = mesh.Normals is { } n0 && n0.Length == mesh.Positions.Length;
                if (hasN)
                    foreach (Vector3 n in mesh.Normals!)
                    {
                        Vector3 t = Vector3.TransformNormal(n, normalM);
                        float len = t.Length();
                        if (len > 1e-6f) t /= len;
                        w.WriteLine(string.Create(Inv, $"vn {t.X:0.####} {t.Y:0.####} {t.Z:0.####}"));
                    }

                int[] idx = mesh.Indices;
                IReadOnlyList<MeshPart> parts = mesh.EffectiveParts;
                for (int pi = 0; pi < parts.Count; pi++)
                {
                    string mat = p.PartMaterials is { } pm && pi < pm.Length && model.Materials.ContainsKey(pm[pi])
                        ? pm[pi] : DefaultMaterial;
                    used.Add(mat);
                    w.WriteLine($"usemtl {mat}");
                    int end = Math.Min(idx.Length, parts[pi].Start + parts[pi].Count);
                    for (int i = parts[pi].Start; i + 2 < end; i += 3)
                    {
                        // The game's triangles are clockwise (Direct3D), OBJ's front faces counter-clockwise:
                        // swap two corners, unless a mirrored placement has already turned the winding over.
                        int a = idx[i], b = mirrored ? idx[i + 1] : idx[i + 2], c = mirrored ? idx[i + 2] : idx[i + 1];
                        w.WriteLine(Face(a, b, c, vBase, vtBase, vnBase, hasUv, hasN));
                        triangles++;
                    }
                }
                vBase += mesh.Positions.Length;
                if (hasUv) vtBase += mesh.Positions.Length;
                if (hasN) vnBase += mesh.Positions.Length;
            }
        }

        using (var m = new StreamWriter(mtlPath, false, new UTF8Encoding(false)))
        {
            m.WriteLine($"# {model.Name} - exported by SE2ShipExport");
            foreach (string name in used)
            {
                ObjMaterial mat = model.Materials.TryGetValue(name, out ObjMaterial? found) ? found : new ObjMaterial(new Vector3(0.6f));
                m.WriteLine($"newmtl {name}");
                m.WriteLine(string.Create(Inv, $"Kd {mat.Color.X:0.####} {mat.Color.Y:0.####} {mat.Color.Z:0.####}"));
                m.WriteLine("Ka 0 0 0");
                m.WriteLine("Ks 0.1 0.1 0.1");
                m.WriteLine("d 1");
                m.WriteLine("illum 2");
                if (mat.Texture != null)
                    m.WriteLine($"map_Kd {mat.Texture}");
                if (mat.Metallic is { } metal)
                    m.WriteLine(string.Create(Inv, $"Pm {metal:0.###}"));
                if (mat.Roughness is { } rough)
                    m.WriteLine(string.Create(Inv, $"Pr {rough:0.###}"));
                if (mat.NormalMap != null)
                    m.WriteLine($"norm {mat.NormalMap}");   // tangent-space normal map, OpenGL convention
            }
        }
        return triangles;
    }

    private static string Face(int a, int b, int c, int vBase, int vtBase, int vnBase, bool uv, bool n)
    {
        string C(int i)
        {
            string s = (vBase + i).ToString(Inv);
            if (uv && n) return $"{s}/{(vtBase + i).ToString(Inv)}/{(vnBase + i).ToString(Inv)}";
            if (uv) return $"{s}/{(vtBase + i).ToString(Inv)}";
            if (n) return $"{s}//{(vnBase + i).ToString(Inv)}";
            return s;
        }
        return $"f {C(a)} {C(b)} {C(c)}";
    }

    /// <summary>Inverse transpose of the upper 3x3: normals stay perpendicular under non-uniform scale.</summary>
    private static Matrix4x4 NormalMatrix(Matrix4x4 m)
    {
        m.M41 = m.M42 = m.M43 = 0f;
        return Matrix4x4.Invert(m, out Matrix4x4 inv) ? Matrix4x4.Transpose(inv) : m;
    }

    private static float Determinant3(Matrix4x4 m) =>
        m.M11 * (m.M22 * m.M33 - m.M23 * m.M32) - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31) + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);

    /// <summary>Group names: no spaces (OBJ splits on them).</summary>
    private static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name)
            sb.Append(char.IsWhiteSpace(ch) ? '_' : ch);
        return sb.Length > 0 ? sb.ToString() : "block";
    }
}
