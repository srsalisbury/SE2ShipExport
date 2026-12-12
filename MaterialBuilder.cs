using System.Globalization;
using System.Numerics;
using System.Text;

namespace SE2ShipExport;

/// <summary>A game material's textures as raw DDS files, supplied by Game\.</summary>
/// <param name="Name">Readable name (from the colour texture's file name).</param>
public sealed record MaterialTextures(string Name, byte[]? ColorMetal, byte[]? Extensions, byte[]? NormalRoughness = null,
    byte[]? Displacement = null)
{
    /// <summary>A light block's glow colour (sRGB 0-1): the glowing areas take it (<see cref="LightGlow.Tint"/>).</summary>
    public Vector3? Glow { get; init; }
}

/// <summary>
/// Gives every placed mesh part an output material and writes the textures as PNG: one texture per game
/// material, or one per material and paint where the material is paintable (paint baked in). With a pool, a
/// few materials are processed at once (the pool's queue limit bounds the memory). Plain C#, background thread.
/// </summary>
public static class MaterialBuilder
{
    public sealed record Result(int Materials, int Textures, int Missing);

    /// <param name="source">Looks up a game material by key; null when it can't be found.</param>
    /// <param name="folder">Folder of the .obj: textures go to its "textures" subfolder.</param>
    /// <param name="maxSize">Largest texture side written (the nearest mip level not above it).</param>
    /// <param name="pool">Runs the pixel work in parallel; null runs it here.</param>
    /// <param name="progress">(materials done, materials) as they finish, from any thread.</param>
    public static Result Build(ShipModel model, Func<string, MaterialTextures?> source, string folder, int maxSize,
        Action<string>? log = null, WorkerPool? pool = null, Action<int, int>? progress = null)
    {
        // Which paints each material is used with.
        var uses = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var paints = new Dictionary<string, Vector4?>(StringComparer.Ordinal);
        foreach (Placement p in model.Placements)
        {
            if (!model.Meshes.TryGetValue(p.MeshKey, out Mesh? mesh))
                continue;
            string pk = PaintKey(p.Paint);
            paints[pk] = p.Paint;
            foreach (MeshPart part in mesh.EffectiveParts)
            {
                if (!uses.TryGetValue(part.MaterialKey, out var set))
                    uses[part.MaterialKey] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(pk);
            }
        }

        string texFolder = Path.Combine(folder, "textures");
        var outputName = new Dictionary<(string Material, string Paint), string>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int textures = 0, missing = 0;

        // The game reads stay on this thread, in order (names come out the same every time); the pixel work
        // (decode, bake, write) of each material is a job on the pool. Results are applied in order afterwards.
        var jobs = new List<(string Key, string[] PaintKeys, string BaseName)>();
        var results = new Textured?[uses.Count];
        int finished = 0;
        void Finished() => progress?.Invoke(Interlocked.Increment(ref finished), uses.Count);
        progress?.Invoke(0, uses.Count);
        foreach (var (key, paintKeySet) in uses)
        {
            MaterialTextures? tex = key.Length > 0 ? source(key) : null;
            string[] paintKeys = paintKeySet.ToArray();
            string baseName = Unique(usedNames, Safe(tex?.Name ?? (key.Length > 0 ? "material_" + Short(key) : "default")));
            // One texture per paint when the material is paintable (names reserved now, used if it is).
            string[] paintNames = paintKeys.Length == 1
                ? [baseName]
                : paintKeys.Select((_, n) => Unique(usedNames, $"{baseName}_paint{n + 1}")).ToArray();
            int slot = jobs.Count;
            jobs.Add((key, paintKeys, baseName));
            if (tex?.ColorMetal == null)
            {
                Finished();
                continue;
            }
            void Work()
            {
                results[slot] = Process(tex, texFolder, baseName, paintKeys, paintNames, paints, maxSize, log);
                Finished();
            }
            if (pool != null) pool.Add(Work);
            else Work();
        }
        pool?.WaitAll();

        for (int i = 0; i < jobs.Count; i++)
        {
            var (key, paintKeys, baseName) = jobs[i];
            if (results[i] is not { } r)
            {
                // No texture: a plain grey material, shared by every paint.
                if (key.Length > 0) missing++;
                model.Materials[baseName] = new ObjMaterial(new Vector3(0.6f));
                foreach (string pk in paintKeys)
                    outputName[(key, pk)] = baseName;
                continue;
            }
            textures += r.Textures;
            foreach (var (name, material) in r.Materials)
                model.Materials[name] = material;
            for (int p = 0; p < paintKeys.Length; p++)
                outputName[(key, paintKeys[p])] = r.NameOfPaint[p];
        }

        foreach (Placement p in model.Placements)
        {
            if (!model.Meshes.TryGetValue(p.MeshKey, out Mesh? mesh))
                continue;
            string pk = PaintKey(p.Paint);
            p.PartMaterials = mesh.EffectiveParts.Select(part => outputName[(part.MaterialKey, pk)]).ToArray();
        }
        return new Result(uses.Count, textures, missing);
    }

    /// <summary>A material's written textures: its output materials and, per paint, which one it uses.</summary>
    private sealed record Textured(int Textures, List<(string Name, ObjMaterial Material)> Materials, string[] NameOfPaint);

    /// <summary>
    /// Decodes one game material and writes its textures: the shared maps, then one colour texture (unpaintable)
    /// or one per paint. Null when the colour texture can't be decoded. Runs on a pool thread.
    /// </summary>
    private static Textured? Process(MaterialTextures tex, string texFolder, string baseName, string[] paintKeys,
        string[] paintNames, Dictionary<string, Vector4?> paints, int maxSize, Action<string>? log)
    {
        try
        {
            if (Dds.Decode(tex.ColorMetal!, maxSize, out int w, out int h) is not { } cm)
                return null;
            byte[]? ext = null;
            if (tex.Extensions != null && Dds.Decode(tex.Extensions, maxSize, out int ew, out int eh) is { } e)
                ext = ew == w && eh == h ? e : PaintBaker.Resize(e, ew, eh, w, h);   // e.g. a 4x4 constant texture
            byte[]? nr = null;
            if (tex.NormalRoughness != null && Dds.Decode(tex.NormalRoughness, maxSize, out int nw, out int nh) is { } n)
                nr = nw == w && nh == h ? n : PaintBaker.Resize(n, nw, nh, w, h);

            Directory.CreateDirectory(texFolder);
            int textures = 0;
            bool cutout = ext != null && HasCutout(ext);
            if (tex.Glow is { } glow && ext != null)
                LightGlow.Tint(cm, ext, glow);   // a light that is on: its glowing areas in the player's colour
            Maps maps = WriteMaps(texFolder, baseName, cm, ext, nr, w, h, ref textures);
            ObjMaterial Material(string file) => new(Vector3.One, "textures/" + file, cutout, NormalMap: maps.Normal)
            {
                MetalRoughTexture = maps.MetalRough, EmissiveTexture = maps.Emissive,
            };
            var materials = new List<(string, ObjMaterial)>();
            // Without a paint mask paint changes nothing, except construction colour (it covers the whole texture).
            if (!PaintBaker.HasPaintMask(ext) && !paintKeys.Any(k => PaintBaker.IsWholeTexture(paints[k])))
            {
                Png.Write(Path.Combine(texFolder, baseName + ".png"), w, h, PaintBaker.Bake(cm, ext, null));
                materials.Add((baseName, Material(baseName + ".png")));
                return new Textured(textures + 1, materials, paintKeys.Select(_ => baseName).ToArray());
            }
            for (int p = 0; p < paintKeys.Length; p++)
            {
                Png.Write(Path.Combine(texFolder, paintNames[p] + ".png"), w, h, PaintBaker.Bake(cm, ext, paints[paintKeys[p]]));
                materials.Add((paintNames[p], Material(paintNames[p] + ".png")));
            }
            return new Textured(textures + paintKeys.Length, materials, paintNames);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Export: material {tex.Name} failed, exported grey: {ex.Message}");
            return null;
        }
    }

    private sealed record Maps(string? MetalRough, string? Normal, string? Emissive);

    /// <summary>
    /// The paint-independent maps of a game material, written once and shared by all its paints:
    /// metal-roughness (glTF layout: G = roughness from _nr alpha, B = metalness from _cm alpha), the normal map
    /// (_nr rgb, green flipped from DirectX to OpenGL convention as glTF expects) and, when anything glows, the
    /// emissive colour (unpainted colour times the _add green mask).
    /// </summary>
    private static Maps WriteMaps(string texFolder, string baseName, byte[] cm, byte[]? ext, byte[]? nr, int w, int h,
        ref int textures)
    {
        int n = w * h;
        var mr = new byte[n * 4];
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            mr[o] = 255;
            mr[o + 1] = nr != null ? nr[o + 3] : (byte)178;   // no roughness texture: fairly rough
            mr[o + 2] = cm[o + 3];
            mr[o + 3] = 255;
        }
        string mrFile = $"{baseName}_mr.png";
        Png.Write(Path.Combine(texFolder, mrFile), w, h, mr);
        textures++;

        string? normalFile = null;
        if (nr != null)
        {
            var nm = new byte[n * 4];
            for (int i = 0; i < n; i++)
            {
                int o = i * 4;
                nm[o] = nr[o];
                nm[o + 1] = (byte)(255 - nr[o + 1]);
                nm[o + 2] = nr[o + 2];
                nm[o + 3] = 255;
            }
            normalFile = $"{baseName}_normal.png";
            Png.Write(Path.Combine(texFolder, normalFile), w, h, nm);
            textures++;
        }

        string? emissiveFile = null;
        if (ext != null && HasGlow(ext))
        {
            byte[] colour = PaintBaker.Bake(cm, ext, null, bakeAo: false);
            for (int i = 0; i < n; i++)
            {
                int o = i * 4;
                float g = ext[o + 1] / 255f;
                colour[o] = (byte)(colour[o] * g);
                colour[o + 1] = (byte)(colour[o + 1] * g);
                colour[o + 2] = (byte)(colour[o + 2] * g);
                colour[o + 3] = 255;
            }
            emissiveFile = $"{baseName}_emissive.png";
            Png.Write(Path.Combine(texFolder, emissiveFile), w, h, colour);
            textures++;
        }
        return new Maps("textures/" + mrFile, normalFile == null ? null : "textures/" + normalFile,
            emissiveFile == null ? null : "textures/" + emissiveFile);
    }

    /// <summary>Whether a meaningful part of the material glows (emissive mask in the extensions' green).</summary>
    private static bool HasGlow(byte[] ext)
    {
        int lit = 0;
        for (int i = 1; i < ext.Length; i += 4)
            if (ext[i] > 16) lit++;
        return lit > ext.Length / 4 / 1000;   // more than 0.1% of the pixels
    }

    /// <summary>Paints that look the same share a key (3 decimals).</summary>
    public static string PaintKey(Vector4? paint) => paint is not { } p
        ? "none"
        : string.Create(CultureInfo.InvariantCulture, $"{p.X:0.###},{p.Y:0.###},{p.Z:0.###},{p.W:0.###}");

    private static bool HasCutout(byte[] ext)
    {
        for (int i = 3; i < ext.Length; i += 4)
            if (ext[i] < 128) return true;
        return false;
    }

    private static string Unique(HashSet<string> used, string name)
    {
        string candidate = name;
        for (int i = 2; !used.Add(candidate); i++)
            candidate = $"{name}_{i}";
        return candidate;
    }

    private static string Short(string key) => key.Length > 8 ? key[..8] : key;

    /// <summary>File- and OBJ-safe names: letters, digits, '-' and '_' only.</summary>
    public static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name)
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return sb.Length > 0 ? sb.ToString() : "material";
    }
}
