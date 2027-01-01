using System.Globalization;
using System.Numerics;
using System.Text;

namespace SE2ShipExport;

/// <summary>
/// Writes a <see cref="ShipModel"/> as Wavefront OBJ plus a .mtl. One group per placement, so blocks stay separate
/// objects in Blender, and one material switch per mesh part. Copies of a mesh share its texture coordinates, and its
/// normals when they are turned the same way. Plain C#: safe on a background thread.
/// </summary>
public sealed class ObjWriter
{
    private const string DefaultMaterial = "default";

    private readonly ShipModel _model;
    private readonly ParallelTextWriter _output;
    private readonly HashSet<string> _usedMaterials = new(StringComparer.Ordinal);

    // OBJ counts from 1, through the whole file. 0 stands for "this mesh has none".
    private int _nextVertex = 1, _nextTexCoord = 1, _nextNormal = 1;
    private readonly Dictionary<Mesh, int> _firstTexCoord = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string MeshKey, Matrix4x4 Turn), int> _firstNormal = new();
    private int _triangles;

    private ObjWriter(ShipModel model, ParallelTextWriter output)
    {
        _model = model;
        _output = output;
    }

    /// <summary>Writes <paramref name="objPath"/> and the .mtl beside it. Returns the number of triangles written.</summary>
    /// <param name="pool">Formats the text in parallel; null formats it here.</param>
    public static int Write(ShipModel model, string objPath, WorkerPool? pool = null)
    {
        string mtlPath = Path.ChangeExtension(objPath, ".mtl");
        ObjWriter writer;
        using (var file = new FileStream(objPath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0))
        {
            var output = new ParallelTextWriter(file, pool ?? WorkerPool.Inline);
            writer = new ObjWriter(model, output);
            output.AddLine($"# {model.Name} - exported by SE2ShipExport\nmtllib {Path.GetFileName(mtlPath)}\n");
            foreach (Placement placement in model.Placements)
                if (model.Meshes.TryGetValue(placement.MeshKey, out Mesh? mesh) && mesh.Indices.Length >= 3)
                    writer.AddPlacement(placement, mesh);
            output.Finish();
        }
        writer.WriteMaterials(mtlPath);
        return writer._triangles;
    }

    private void AddPlacement(Placement placement, Mesh mesh)
    {
        _output.AddLine($"g {WithoutSpaces(placement.Name)}\n");
        int firstVertex = AddVertices(placement, mesh);
        int firstTexCoord = AddTexCoords(mesh);
        int firstNormal = AddNormals(placement, mesh);

        // The game's triangles are clockwise (Direct3D), OBJ's front faces counter-clockwise: swap two corners, unless a
        // mirrored placement has already turned the winding over.
        bool mirrored = Determinant3x3(placement.Transform) < 0f;
        int second = mirrored ? 1 : 2, third = mirrored ? 2 : 1;
        int[] indices = mesh.Indices;
        IReadOnlyList<MeshPart> parts = mesh.EffectiveParts;
        for (int part = 0; part < parts.Count; part++)
        {
            string material = MaterialOf(placement, part);
            _usedMaterials.Add(material);
            _output.AddLine($"usemtl {material}\n");

            int start = parts[part].Start;
            int triangles = Math.Max(0, Math.Min(indices.Length - start, parts[part].Count) / 3);
            _output.AddLines(triangles, (text, first, end) =>
            {
                for (int triangle = first; triangle < end; triangle++)
                {
                    int corner = start + triangle * 3;
                    text.AddFace(indices[corner], indices[corner + second], indices[corner + third], firstVertex, firstTexCoord, firstNormal);
                }
            });
            _triangles += triangles;
        }
    }

    private int AddVertices(Placement placement, Mesh mesh)
    {
        int firstVertex = _nextVertex;
        Vector3[] positions = mesh.Positions;
        _nextVertex += positions.Length;
        _output.AddLines(positions.Length, (text, first, end) =>
        {
            for (int i = first; i < end; i++)
                text.AddVector("v "u8, Vector3.Transform(positions[i], placement.Transform), ObjText.PositionPrecision);
        });
        return firstVertex;
    }

    /// <summary>Returns the number of the mesh's first texture coordinate, or 0. Written once per mesh.</summary>
    private int AddTexCoords(Mesh mesh)
    {
        if (mesh.TexCoords is not { } texCoords || texCoords.Length != mesh.Positions.Length)
            return 0;
        if (_firstTexCoord.TryGetValue(mesh, out int firstTexCoord))
            return firstTexCoord;
        _firstTexCoord[mesh] = firstTexCoord = _nextTexCoord;
        _nextTexCoord += texCoords.Length;
        _output.AddLines(texCoords.Length, (text, first, end) =>
        {
            for (int i = first; i < end; i++)
                text.AddVector("vt "u8, new Vector2(texCoords[i].X, 1f - texCoords[i].Y));   // OBJ: v points up
        });
        return firstTexCoord;
    }

    /// <summary>Returns the number of the mesh's first normal, or 0. Written once per mesh and way it is turned.</summary>
    private int AddNormals(Placement placement, Mesh mesh)
    {
        if (mesh.Normals is not { } normals || normals.Length != mesh.Positions.Length)
            return 0;
        Matrix4x4 turn = NormalMatrix(placement.Transform);
        if (_firstNormal.TryGetValue((placement.MeshKey, turn), out int firstNormal))
            return firstNormal;
        _firstNormal[(placement.MeshKey, turn)] = firstNormal = _nextNormal;
        _nextNormal += normals.Length;
        _output.AddLines(normals.Length, (text, first, end) =>
        {
            for (int i = first; i < end; i++)
            {
                Vector3 normal = Vector3.TransformNormal(normals[i], turn);
                float length = normal.Length();
                text.AddVector("vn "u8, length > 1e-6f ? normal / length : normal, ObjText.NormalPrecision);
            }
        });
        return firstNormal;
    }

    private string MaterialOf(Placement placement, int part) =>
        placement.PartMaterials is { } materials && part < materials.Length && _model.Materials.ContainsKey(materials[part])
            ? materials[part]
            : DefaultMaterial;

    /// <summary>The .mtl: every material the .obj uses. Pm, Pr and norm are the format's widely read PBR extension.</summary>
    private void WriteMaterials(string mtlPath)
    {
        using var file = new StreamWriter(mtlPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        file.WriteLine($"# {_model.Name} - exported by SE2ShipExport");
        foreach (string name in _usedMaterials)
        {
            ObjMaterial material = _model.Materials.GetValueOrDefault(name, MaterialBuilder.Grey);
            file.WriteLine($"newmtl {name}");
            file.WriteLine(Invariant($"Kd {material.Color.X:0.####} {material.Color.Y:0.####} {material.Color.Z:0.####}"));
            file.WriteLine("Ka 0 0 0");
            file.WriteLine("Ks 0.1 0.1 0.1");
            file.WriteLine("d 1");
            file.WriteLine("illum 2");
            if (material.Texture != null)
                file.WriteLine($"map_Kd {material.Texture}");
            if (material.Metallic is { } metallic)
                file.WriteLine(Invariant($"Pm {metallic:0.###}"));
            if (material.Roughness is { } roughness)
                file.WriteLine(Invariant($"Pr {roughness:0.###}"));
            if (material.NormalMap != null)
                file.WriteLine($"norm {material.NormalMap}");
        }

        static string Invariant(FormattableString line) => line.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Inverse transpose of the upper 3x3: normals stay perpendicular under non-uniform scale.</summary>
    private static Matrix4x4 NormalMatrix(Matrix4x4 transform)
    {
        transform.Translation = Vector3.Zero;
        return Matrix4x4.Invert(transform, out Matrix4x4 inverse) ? Matrix4x4.Transpose(inverse) : transform;
    }

    private static float Determinant3x3(Matrix4x4 m) =>
        m.M11 * (m.M22 * m.M33 - m.M23 * m.M32) - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31) + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);

    /// <summary>A group name: OBJ would split it at spaces.</summary>
    private static string WithoutSpaces(string name) =>
        name.Length == 0 ? "block" : string.Concat(name.Select(letter => char.IsWhiteSpace(letter) ? '_' : letter));
}
