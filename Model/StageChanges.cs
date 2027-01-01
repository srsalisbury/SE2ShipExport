namespace SE2ShipExport;

/// <summary>
/// What a block's build stage changes on its model, as the game's renderer applies it: some mesh parts hidden,
/// some parts drawn with another material. Damage-only changes are left out (the export shows blocks undamaged).
/// Plain data.
/// </summary>
/// <param name="Hidden">Names of the hidden parts (<see cref="MeshPart.Name"/>).</param>
/// <param name="Materials">Part name to the material key it is drawn with instead.</param>
public sealed record StageChanges(IReadOnlyCollection<string> Hidden, IReadOnlyDictionary<string, string> Materials)
{
    /// <summary>A finished block: nothing hidden, nothing recoloured.</summary>
    public static readonly StageChanges None = new([], new Dictionary<string, string>());

    public bool IsEmpty => Hidden.Count == 0 && Materials.Count == 0;

    /// <summary>A stable text form for the model cache key: same changes, same key.</summary>
    public string Key()
    {
        if (IsEmpty)
            return "";
        string hidden = string.Join(",", Hidden.Order(StringComparer.Ordinal));
        string materials = string.Join(",", Materials.OrderBy(change => change.Key, StringComparer.Ordinal)
            .Select(change => $"{change.Key}={change.Value}"));
        return $"|hide:{hidden}|mat:{materials}";
    }

    /// <summary>The same changes, with more parts in another material.</summary>
    public StageChanges WithMaterials(IEnumerable<KeyValuePair<string, string>> more)
    {
        var all = new Dictionary<string, string>(Materials, StringComparer.Ordinal);
        foreach (var (part, material) in more)
            all[part] = material;
        return this with { Materials = all };
    }

    /// <summary>
    /// The mesh without the hidden parts' triangles and with the overridden materials. A mesh without named parts
    /// comes back unchanged.
    /// </summary>
    /// <param name="unknown">Parts named here that the mesh doesn't have (the caller logs them).</param>
    public Mesh Apply(Mesh mesh, out List<string> unknown)
    {
        HashSet<string> partNames = mesh.Parts.Select(part => part.Name ?? "").ToHashSet(StringComparer.Ordinal);
        unknown = Hidden.Concat(Materials.Keys).Distinct().Where(name => !partNames.Contains(name)).ToList();
        if (IsEmpty || mesh.Parts.Count == 0)
            return mesh;

        var indices = new List<int>(mesh.Indices.Length);
        var parts = new List<MeshPart>(mesh.Parts.Count);
        foreach (MeshPart part in mesh.Parts)
        {
            string name = part.Name ?? "";
            if (Hidden.Contains(name))
                continue;
            parts.Add(part with { Start = indices.Count, MaterialKey = Materials.GetValueOrDefault(name, part.MaterialKey) });
            indices.AddRange(new ArraySegment<int>(mesh.Indices, part.Start, part.Count));
        }
        return new Mesh
        {
            Positions = mesh.Positions, Normals = mesh.Normals, TexCoords = mesh.TexCoords,
            Indices = indices.ToArray(), Parts = parts,
        };
    }
}
