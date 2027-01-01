namespace SE2ShipExport;

/// <summary>
/// Merges materials that come out identical: the same texture pixels (e.g. two paints that bake to the same result, or a
/// paint mask too small to show) and the same settings. The duplicate texture files are deleted and every part points
/// at the first such material. Plain C#, background thread, run after all textures are made.
/// </summary>
public static class TextureDedupe
{
    public sealed record Result(int MaterialsMerged, int FilesDeleted, long BytesSaved);

    public static Result Run(ShipModel model, string exportFolder)
    {
        Dictionary<string, string> keptInstead = FindDuplicates(model);
        if (keptInstead.Count == 0)
            return new Result(0, 0, 0);

        foreach (Placement placement in model.Placements)
            if (placement.PartMaterials is { } materials)
                for (int i = 0; i < materials.Length; i++)
                    materials[i] = keptInstead.GetValueOrDefault(materials[i], materials[i]);

        List<ObjMaterial> removed = keptInstead.Keys.Select(name => model.Materials[name]).ToList();
        foreach (string name in keptInstead.Keys)
            model.Materials.Remove(name);
        var (filesDeleted, bytesSaved) = DeleteUnusedTextures(model, removed, exportFolder);
        return new Result(keptInstead.Count, filesDeleted, bytesSaved);
    }

    /// <summary>Each duplicate material's name, with the name of the material that looks the same and stays.</summary>
    private static Dictionary<string, string> FindDuplicates(ShipModel model)
    {
        var firstWithLook = new Dictionary<string, string>(StringComparer.Ordinal);
        var keptInstead = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, material) in model.Materials)
        {
            // What a material looks like: its settings, with each texture's path replaced by its content.
            string?[] textures = material.TextureSlots.Select(path => path == null ? "-" : model.Textures.Find(path)?.Hash).ToArray();
            if (textures.Contains(null))
                continue;   // a texture is missing: leave the material alone
            string look = $"{material.Color}|{material.Cutout}|{material.Metallic}|{material.Roughness}|{material.GltfColor}|"
                + string.Join("|", textures);
            if (!firstWithLook.TryAdd(look, name))
                keptInstead[name] = firstWithLook[look];
        }
        return keptInstead;
    }

    /// <summary>Deletes the textures of removed materials that no remaining material uses.</summary>
    private static (int Files, long Bytes) DeleteUnusedTextures(ShipModel model, IEnumerable<ObjMaterial> removed, string exportFolder)
    {
        int files = 0;
        long bytes = 0;
        var unused = removed.SelectMany(material => material.TextureSlots).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        unused.ExceptWith(model.Materials.Values.SelectMany(material => material.TextureSlots).OfType<string>());
        foreach (string relativePath in unused)
        {
            var file = new FileInfo(Path.Combine(exportFolder, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!file.Exists)
                continue;
            bytes += file.Length;
            file.Delete();
            files++;
        }
        return (files, bytes);
    }
}
