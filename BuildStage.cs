using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// What a block's build stage changes on its model, as the game's renderer applies it: some mesh parts hidden,
/// some parts drawn with another material. Damage-only changes are left out (the export shows blocks undamaged).
/// Part names are the model's part ids. Plain data.
/// </summary>
public sealed record StageChanges(IReadOnlyCollection<string> Hidden, IReadOnlyDictionary<string, string> Materials)
{
    public bool IsEmpty => Hidden.Count == 0 && Materials.Count == 0;

    /// <summary>A stable text form for the model cache key: same changes, same key.</summary>
    public string Key()
    {
        if (IsEmpty)
            return "";
        string hidden = string.Join(",", Hidden.OrderBy(h => h, StringComparer.Ordinal));
        string mats = string.Join(",", Materials.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $"{m.Key}={m.Value}"));
        return $"|hide:{hidden}|mat:{mats}";
    }

    /// <summary>
    /// The mesh with hidden parts' triangles removed and overridden parts' materials replaced. Parts the mesh
    /// doesn't have are returned in <paramref name="unknown"/> (the caller logs them). A mesh without named parts
    /// comes back unchanged.
    /// </summary>
    public Mesh Apply(Mesh mesh, out List<string> unknown)
    {
        unknown = new List<string>();
        if (IsEmpty)
            return mesh;
        var names = new HashSet<string>(mesh.Parts.Select(p => p.Name ?? ""), StringComparer.Ordinal);
        foreach (string h in Hidden)
            if (!names.Contains(h)) unknown.Add(h);
        foreach (string m in Materials.Keys)
            if (!names.Contains(m) && !unknown.Contains(m)) unknown.Add(m);
        if (mesh.Parts.Count == 0)
            return mesh;

        var indices = new List<int>(mesh.Indices.Length);
        var parts = new List<MeshPart>(mesh.Parts.Count);
        foreach (MeshPart part in mesh.Parts)
        {
            string name = part.Name ?? "";
            if (Hidden.Contains(name))
                continue;
            string material = Materials.TryGetValue(name, out string? m) ? m : part.MaterialKey;
            parts.Add(part with { Start = indices.Count, MaterialKey = material });
            indices.AddRange(new ArraySegment<int>(mesh.Indices, part.Start, part.Count));
        }
        return new Mesh
        {
            Positions = mesh.Positions, Normals = mesh.Normals, TexCoords = mesh.TexCoords,
            Indices = indices.ToArray(), Parts = parts,
        };
    }

    /// <summary>
    /// While a block is unfinished the game draws it in one construction colour over the whole texture, not just
    /// the paintable areas (BlockModelRenderer.ApplyColor, IGNORE_COLORMASK in Color.hlsli): this paint value says so.
    /// </summary>
    public static Vector4 ConstructionPaint(Vector4 hsv) => hsv with { W = hsv.W + PaintBaker.WholeTexture };
}
