using System.Security.Cryptography;

namespace SE2ShipExport;

/// <summary>
/// Merges materials that come out identical: same texture bytes (e.g. two paints that bake to the same pixels,
/// or a paint mask too small to show) and same settings. The duplicate texture files are deleted and every part
/// points at the first material. Plain C#, background thread, run after all textures are written.
/// </summary>
public static class TextureDedupe
{
    public sealed record Result(int MaterialsMerged, int FilesDeleted, long BytesSaved);

    public static Result Run(ShipModel model, string folder)
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // texture path -> hash
        string? Hash(string? rel)
        {
            if (rel == null) return "-";
            if (hashes.TryGetValue(rel, out string? h)) return h;
            string path = Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return null;
            using var s = File.OpenRead(path);
            return hashes[rel] = Convert.ToHexString(SHA256.HashData(s));
        }

        // Identity of a material's look: its settings, with texture paths replaced by their content.
        var firstByLook = new Dictionary<string, string>(StringComparer.Ordinal);
        var replace = new Dictionary<string, string>(StringComparer.Ordinal);   // material -> material kept
        foreach (var (name, m) in model.Materials)
        {
            string?[] files = Files(m).Select(Hash).ToArray();
            if (files.Any(h => h == null))
                continue;   // a file is missing: leave it alone
            string look = $"{m.Color}|{m.Cutout}|{m.Metallic}|{m.Roughness}|{m.GltfColor}|{string.Join("|", files)}";
            if (firstByLook.TryGetValue(look, out string? keep))
                replace[name] = keep;
            else
                firstByLook[look] = name;
        }
        if (replace.Count == 0)
            return new Result(0, 0, 0);

        foreach (Placement p in model.Placements)
            if (p.PartMaterials is { } parts)
                for (int i = 0; i < parts.Length; i++)
                    if (replace.TryGetValue(parts[i], out string? keep))
                        parts[i] = keep;

        // Delete texture files no remaining material uses.
        var removed = replace.Keys.Select(k => model.Materials[k]).ToList();
        foreach (string k in replace.Keys)
            model.Materials.Remove(k);
        var stillUsed = new HashSet<string>(
            model.Materials.Values.SelectMany(Files).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        int deleted = 0;
        long bytes = 0;
        foreach (string rel in removed.SelectMany(Files).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (stillUsed.Contains(rel)) continue;
            var file = new FileInfo(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!file.Exists) continue;
            bytes += file.Length;
            file.Delete();
            deleted++;
        }
        return new Result(replace.Count, deleted, bytes);
    }

    /// <summary>Every texture slot of a material, in a fixed order (null where unused).</summary>
    private static string?[] Files(ObjMaterial m) =>
        new[] { m.Texture, m.NormalMap, m.MetalRoughTexture, m.EmissiveTexture, m.GltfTexture };
}
