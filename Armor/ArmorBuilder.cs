using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// Turns the visible armor sides into meshes and textures the way the game's armor shaders draw them
/// (PBRArmorVertex.hlsl / PBRArmorPixel.hlsl). There is one mesh per look: material, paint and kind of UVs.
/// <list type="bullet">
/// <item>Most sides get UVs projected from their place in the grid and the <see cref="ArmorLines"/> of the material.</item>
/// <item>Sides with locked UVs get the flat <see cref="CleanSurface"/> colour.</item>
/// </list>
/// Plain C#, background thread.
/// </summary>
public sealed class ArmorBuilder
{
    /// <summary>The start of every armor material's and texture's name.</summary>
    public const string NamePrefix = "Armor_";

    public sealed record Result(int Sides, int Looks, int Textures, int Triangles, int MissingSides);

    /// <summary>Tile size in metres for sides without a material.</summary>
    private const float DefaultTileSize = 7f;

    private readonly ShipModel _model;
    private readonly Func<string, ArmorMeshData?> _meshSource;
    private readonly Func<string, TilingMaterial?> _materialSource;
    private readonly string _exportFolder;
    private readonly int _textureSize;
    private readonly Action<string>? _log;
    private readonly WorkerPool _pool;

    private readonly Dictionary<string, ArmorMeshData?> _meshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TilingMaterial?> _materials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ArmorLines?> _lines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CleanSurface?> _cleanSurfaces = new(StringComparer.Ordinal);
    private readonly HashSet<string> _takenNames;
    private readonly List<Hull> _hulls = [];
    private int _missingSides;

    /// <summary>The sides of one look, merged to one mesh by a job on the pool.</summary>
    private sealed class Hull(string name, Paint paint)
    {
        public readonly string Name = name;
        public readonly Paint Paint = paint;
        public Mesh? Mesh;
    }

    private ArmorBuilder(ShipModel model, Func<string, ArmorMeshData?> meshSource, Func<string, TilingMaterial?> materialSource,
        string exportFolder, int textureSize, Action<string>? log, WorkerPool pool)
    {
        _model = model;
        _meshSource = meshSource;
        _materialSource = materialSource;
        _exportFolder = exportFolder;
        _textureSize = textureSize;
        _log = log;
        _pool = pool;
        _takenNames = new HashSet<string>(model.Materials.Keys, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Adds the hull to the model. After a failure, what was made so far is still in it.</summary>
    /// <param name="meshSource">Looks up a side mesh by key. Called on this thread, once per key.</param>
    /// <param name="materialSource">Looks up a material by key. Called on this thread, once per key.</param>
    /// <param name="textureSize">Largest texture side for a full repeat of the pattern.</param>
    /// <param name="pool">Makes the textures and the geometry in parallel; null makes them here.</param>
    /// <param name="progress">(looks done, looks).</param>
    public static Result Build(ShipModel model, IReadOnlyList<ArmorSide> sides, Func<string, ArmorMeshData?> meshSource,
        Func<string, TilingMaterial?> materialSource, string exportFolder, int textureSize, Action<string>? log = null,
        WorkerPool? pool = null, Action<int, int>? progress = null)
    {
        var builder = new ArmorBuilder(model, meshSource, materialSource, exportFolder, textureSize, log, pool ?? WorkerPool.Inline);
        return builder.Build(sides, progress);
    }

    private Result Build(IReadOnlyList<ArmorSide> sides, Action<int, int>? progress)
    {
        int texturesBefore = _model.Textures.Count;
        var looks = sides.GroupBy(side => (side.MaterialKey, Paint: Paint.KeyOf(side.Paint), side.LockedUvs)).ToList();
        List<Mesh> added;
        try
        {
            for (int i = 0; i < looks.Count; i++)
            {
                progress?.Invoke(i, looks.Count);
                StartLook(looks[i].Key.MaterialKey, looks[i].Key.LockedUvs, looks[i].ToList());
            }
        }
        finally
        {
            try { _pool.WaitAll(); }
            finally { added = AddHullsToModel(); }
        }
        progress?.Invoke(looks.Count, looks.Count);
        return new Result(sides.Count, added.Count, _model.Textures.Count - texturesBefore,
            added.Sum(mesh => mesh.Indices.Length / 3), _missingSides);
    }

    /// <summary>Makes one look's material here (it reads game files) and leaves merging its sides to the pool.</summary>
    private void StartLook(string materialKey, bool lockedUvs, List<ArmorSide> sides)
    {
        TilingMaterial? material = materialKey.Length > 0 ? Cached(_materials, materialKey, _materialSource) : null;
        Paint paint = sides[0].Paint;
        string name = NameTools.MakeUnique(_takenNames,
            NamePrefix + NameTools.Safe(material?.Name ?? "default") + (lockedUvs ? "_locked" : ""));

        ArmorLines? lines = null;
        ObjMaterial? look = null;
        if (material is { Instances.Length: > 0 })
        {
            if (!lockedUvs)   // shared by every paint of the material; its textures carry the name of the first
                lines = Cached(_lines, materialKey,
                    _ => ArmorLines.Make(material, _textureSize, _model.Textures, _exportFolder, name, _pool));
            look = lines != null ? LinesMaterial(name, lines, paint) : FlatMaterial(name, materialKey, material, paint);
            if (look == null)
                _log?.Invoke($"Export: armor material {material.Name} has no readable texture: grey");
        }
        _model.Materials[name] = look ?? MaterialBuilder.Grey;

        var placed = new List<(ArmorSide, ArmorMeshData)>();
        foreach (ArmorSide side in sides)
        {
            if (Cached(_meshes, side.MeshKey, _meshSource) is { } mesh)
                placed.Add((side, mesh));
            else
                _missingSides++;
        }
        Vector2 tileSize = material != null ? new Vector2(material.TileSizeX, material.TileSizeY) : new Vector2(DefaultTileSize);
        Vector2 period = lines?.Period ?? Vector2.One;
        var hull = new Hull(name, paint);
        _hulls.Add(hull);
        _pool.Add(() => hull.Mesh = ArmorGeometry.Merge(placed, tileSize, period));
    }

    /// <summary>
    /// The pattern of lines in one paint. The OBJ gets a texture with the paint baked in. glTF gets the line texture all
    /// paints share, times this paint's colour: the game multiplies ambient occlusion in linear space after painting,
    /// so the product is exactly the baked texture.
    /// </summary>
    private ObjMaterial LinesMaterial(string name, ArmorLines lines, Paint paint)
    {
        _pool.Add(() => _model.Textures.Add(_exportFolder, name, PaintBaker.Bake(lines.ColorMetal, lines.Extensions, paint), TextureKind.ObjOnly));
        byte[] painted = PaintBaker.Bake(lines.Surface.ColorMetal, lines.Surface.Extensions, paint, bakeAo: false).Pixels;
        return new ObjMaterial(Vector3.One, TextureStore.PathOf(name), false, lines.Surface.Metallic, lines.Surface.Roughness, lines.NormalTexture)
        {
            GltfTexture = lines.ShadeTexture,
            GltfColor = new Vector3(Srgb.ToLinear(painted[0]), Srgb.ToLinear(painted[1]), Srgb.ToLinear(painted[2])),
        };
    }

    /// <summary>The clean surface in one paint, without lines, or null when there is no readable texture.</summary>
    private ObjMaterial? FlatMaterial(string name, string materialKey, TilingMaterial material, Paint paint)
    {
        if (Cached(_cleanSurfaces, materialKey, _ => CleanSurface.Of(material)) is not { } surface)
            return null;
        // A tiny texture rather than a colour setting: image colours are sRGB in every viewer, the setting isn't.
        byte[] painted = PaintBaker.Bake(surface.ColorMetal, surface.Extensions, paint).Pixels;
        RgbaImage swatch = RgbaImage.SinglePixel(painted[0], painted[1], painted[2], 255).FilledTo(4, 4);
        string texture = _model.Textures.Add(_exportFolder, name, swatch, TextureKind.Color);
        return new ObjMaterial(Vector3.One, texture, false, surface.Metallic, surface.Roughness);
    }

    /// <summary>Places the finished hull meshes in the model and returns them.</summary>
    private List<Mesh> AddHullsToModel()
    {
        var added = new List<Mesh>();
        foreach (Hull hull in _hulls)
        {
            if (hull.Mesh is not { Indices.Length: > 0 } mesh)
                continue;
            string meshKey = "armor:" + hull.Name;
            _model.Meshes[meshKey] = mesh;
            _model.Placements.Add(new Placement(hull.Name, meshKey, Matrix4x4.Identity, hull.Paint) { PartMaterials = [hull.Name] });
            added.Add(mesh);
        }
        return added;
    }

    private static T Cached<T>(Dictionary<string, T> cache, string key, Func<string, T> make) =>
        cache.TryGetValue(key, out T? value) ? value : cache[key] = make(key);
}
