using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// Gives every placed mesh part an output material and writes the textures: one per game material, or one per material
/// and paint where the material can be painted (the paint is baked in). The pixel work runs on the pool, whose queue
/// limit bounds the memory. Plain C#, background thread.
/// </summary>
public static class MaterialBuilder
{
    public sealed record Result(int Materials, int Textures, int Missing);

    /// <summary>What a part without a readable texture looks like.</summary>
    internal static readonly ObjMaterial Grey = new(new Vector3(0.6f));

    private const byte DefaultRoughness = 178;       // for materials without a roughness texture (GltfScene has the same: 0.7)
    private const byte CutoutOpacity = 128;          // below it, a pixel is a hole
    private const byte VisibleGlow = 16;             // an emissive mask above it shows
    private const int PixelsPerGlowingPixel = 1000;  // more than one pixel in this many must glow

    /// <param name="source">Looks up a game material by key; null when it can't be found. Called on this thread.</param>
    /// <param name="maxSize">Largest texture side written (the nearest mip level not above it).</param>
    /// <param name="pool">Runs the pixel work in parallel; null runs it here.</param>
    /// <param name="progress">(materials done, materials) as they finish, from any thread.</param>
    public static Result Build(ShipModel model, Func<string, MaterialTextures?> source, string exportFolder, int maxSize,
        Action<string>? log = null, WorkerPool? pool = null, Action<int, int>? progress = null)
    {
        pool ??= WorkerPool.Inline;
        List<GameMaterial> materials = MaterialsInUse(model);
        int finished = 0;
        progress?.Invoke(0, materials.Count);

        // The game's files are read on this thread, in order, so the names come out the same every time.
        var takenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GameMaterial material in materials)
        {
            MaterialTextures? textures = material.Key.Length > 0 ? source(material.Key) : null;
            material.ReserveNames(textures?.Name, takenNames);
            pool.Add(() =>
            {
                if (textures != null)
                    material.Output = TryWrite(material, textures, model.Textures, exportFolder, maxSize, log);
                progress?.Invoke(Interlocked.Increment(ref finished), materials.Count);
            });
        }
        pool.WaitAll();

        foreach (GameMaterial material in materials)
            foreach (var (name, output) in material.Output ?? [(material.Name, Grey)])
                model.Materials[name] = output;
        AssignToParts(model, materials);
        int missing = materials.Count(material => material.Output == null && material.Key.Length > 0);
        return new Result(materials.Count, model.Textures.Count, missing);
    }

    /// <summary>A game material, the paints it is used with, and what was made of it.</summary>
    private sealed class GameMaterial(string key)
    {
        public string Key { get; } = key;

        /// <summary>The paints of the blocks using it, by <see cref="Paint.KeyOf"/>, in the order they were met.</summary>
        public OrderedDictionary<string, Paint?> Paints { get; } = new(StringComparer.Ordinal);

        public string Name { get; private set; } = "";

        /// <summary>The name for each paint, used when the material turns out to be paintable.</summary>
        public string[] PaintedNames { get; private set; } = [];

        /// <summary>The materials written: one for all paints, or one per paint. Null: no readable texture.</summary>
        public (string Name, ObjMaterial Material)[]? Output { get; set; }

        public void ReserveNames(string? textureName, HashSet<string> takenNames)
        {
            string fallback = Key.Length > 0 ? "material_" + Key[..Math.Min(8, Key.Length)] : "default";
            Name = NameTools.MakeUnique(takenNames, NameTools.Safe(textureName ?? fallback));
            PaintedNames = Paints.Count == 1
                ? [Name]
                : Enumerable.Range(1, Paints.Count).Select(number => NameTools.MakeUnique(takenNames, $"{Name}_paint{number}")).ToArray();
        }

        public string NameFor(string paintKey) =>
            Output is { Length: > 1 } perPaint ? perPaint[Paints.IndexOf(paintKey)].Name : Output?[0].Name ?? Name;
    }

    private static List<GameMaterial> MaterialsInUse(ShipModel model)
    {
        var materials = new OrderedDictionary<string, GameMaterial>(StringComparer.Ordinal);
        foreach (Placement placement in model.Placements)
        {
            if (!model.Meshes.TryGetValue(placement.MeshKey, out Mesh? mesh))
                continue;
            string paintKey = Paint.KeyOf(placement.Paint);
            foreach (MeshPart part in mesh.EffectiveParts)
            {
                if (!materials.TryGetValue(part.MaterialKey, out GameMaterial? material))
                    materials[part.MaterialKey] = material = new GameMaterial(part.MaterialKey);
                material.Paints[paintKey] = placement.Paint;
            }
        }
        return materials.Values.ToList();
    }

    private static void AssignToParts(ShipModel model, List<GameMaterial> materials)
    {
        Dictionary<string, GameMaterial> byKey = materials.ToDictionary(material => material.Key, StringComparer.Ordinal);
        foreach (Placement placement in model.Placements)
        {
            if (!model.Meshes.TryGetValue(placement.MeshKey, out Mesh? mesh))
                continue;
            string paintKey = Paint.KeyOf(placement.Paint);
            placement.PartMaterials = mesh.EffectiveParts.Select(part => byKey[part.MaterialKey].NameFor(paintKey)).ToArray();
        }
    }

    /// <summary>Writes a material's textures. Null, with a log line, when that fails: one bad material must not stop an export.</summary>
    private static (string, ObjMaterial)[]? TryWrite(GameMaterial material, MaterialTextures textures, TextureStore store,
        string exportFolder, int maxSize, Action<string>? log)
    {
        try
        {
            return DecodedMaterial.From(textures, maxSize) is { } decoded
                ? WriteTextures(material, decoded, textures.Glow, store, exportFolder)
                : null;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Export: material {textures.Name} failed, exported grey: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes the maps every paint shares, then one colour texture (not paintable) or one per paint.</summary>
    private static (string, ObjMaterial)[] WriteTextures(GameMaterial material, DecodedMaterial textures, Vector3? glow,
        TextureStore store, string exportFolder)
    {
        var (colorMetal, extensions, normalRoughness, _) = textures;
        bool cutout = extensions != null && HasHoles(extensions);
        if (glow is { } glowColor && extensions != null)
            LightGlow.Tint(colorMetal, extensions, glowColor);   // a light that is on, in the player's colour

        string metalRough = store.Add(exportFolder, material.Name + "_mr", MetalRoughness(colorMetal, normalRoughness), TextureKind.Data);
        string? normals = normalRoughness == null ? null
            : store.Add(exportFolder, material.Name + "_normal", DecodedMaterial.ToOpenGlNormals(normalRoughness), TextureKind.Data);
        string? emissive = extensions == null || !Glows(extensions) ? null
            : store.Add(exportFolder, material.Name + "_emissive", EmittedColor(colorMetal, extensions), TextureKind.Emissive);

        // Without a paint mask paint changes nothing, except construction colour (it covers the whole texture).
        bool paintable = PaintBaker.HasPaintMask(extensions) || material.Paints.Values.Any(paint => paint is { CoversWholeTexture: true });
        return paintable
            ? material.PaintedNames.Zip(material.Paints.Values, WriteColor).ToArray()
            : [WriteColor(material.Name, null)];

        (string, ObjMaterial) WriteColor(string name, Paint? paint)
        {
            string texture = store.Add(exportFolder, name, PaintBaker.Bake(colorMetal, extensions, paint), TextureKind.Color);
            return (name, new ObjMaterial(Vector3.One, texture, cutout, NormalMap: normals)
            {
                MetalRoughTexture = metalRough, EmissiveTexture = emissive,
            });
        }
    }

    /// <summary>Roughness and metalness where glTF expects them: in green and blue.</summary>
    private static RgbaImage MetalRoughness(RgbaImage colorMetal, RgbaImage? normalRoughness)
    {
        var map = new RgbaImage(colorMetal.Width, colorMetal.Height);
        for (int at = 0; at < map.Pixels.Length; at += RgbaImage.BytesPerPixel)
        {
            map.Pixels[at] = 255;
            map.Pixels[at + 1] = normalRoughness?.Pixels[at + NormalRoughnessChannel.Roughness] ?? DefaultRoughness;
            map.Pixels[at + 2] = colorMetal.Pixels[at + ColorMetalChannel.Metalness];
            map.Pixels[at + 3] = 255;
        }
        return map;
    }

    /// <summary>The light a surface gives off: its unpainted colour where the emissive mask is set, black elsewhere.</summary>
    private static RgbaImage EmittedColor(RgbaImage colorMetal, RgbaImage extensions)
    {
        RgbaImage color = PaintBaker.Bake(colorMetal, extensions, paint: null, bakeAo: false);
        for (int at = 0; at < color.Pixels.Length; at += RgbaImage.BytesPerPixel)
        {
            float glow = extensions.Pixels[at + ExtensionsChannel.Emissive] / 255f;
            for (int channel = 0; channel < 3; channel++)
                color.Pixels[at + channel] = (byte)(color.Pixels[at + channel] * glow);
            color.Pixels[at + 3] = 255;
        }
        return color;
    }

    /// <summary>Whether a meaningful part of the material glows.</summary>
    private static bool Glows(RgbaImage extensions)
    {
        int glowing = 0;
        for (int at = ExtensionsChannel.Emissive; at < extensions.Pixels.Length; at += RgbaImage.BytesPerPixel)
            if (extensions.Pixels[at] > VisibleGlow)
                glowing++;
        return glowing > extensions.PixelCount / PixelsPerGlowingPixel;
    }

    private static bool HasHoles(RgbaImage extensions)
    {
        for (int at = ExtensionsChannel.Opacity; at < extensions.Pixels.Length; at += RgbaImage.BytesPerPixel)
            if (extensions.Pixels[at] < CutoutOpacity)
                return true;
        return false;
    }
}
