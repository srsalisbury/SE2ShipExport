using System.Numerics;

namespace SE2ShipExport.Bench;

/// <summary>How much of everything a made-up ship has.</summary>
internal sealed record BenchSize(int Models, int Blocks, int Materials, int Paints, int ArmorSides)
{
    public static BenchSize Named(string name) => name switch
    {
        "small" => new BenchSize(Models: 15, Blocks: 150, Materials: 20, Paints: 2, ArmorSides: 3_000),
        "medium" => new BenchSize(Models: 50, Blocks: 1_000, Materials: 50, Paints: 3, ArmorSides: 20_000),
        "large" => new BenchSize(Models: 120, Blocks: 6_000, Materials: 100, Paints: 4, ArmorSides: 120_000),
        _ => throw new ArgumentException($"no size '{name}': small, medium or large"),
    };
}

/// <summary>
/// A ship made of the game's own block models and textures, placed at random. The files are chosen by sorted path and the
/// random numbers are seeded, so every run gets the same ship. A material's textures are a real set, but not necessarily
/// that model's own.
/// </summary>
internal sealed class BenchShip
{
    private const int TextureSize = 1024, ArmorSkins = 2;

    /// <summary>Armor sides whose texture the player locked, which the export draws without lines: one in this many.</summary>
    private const int LockedEvery = 50;

    private readonly BenchSize _size;
    private readonly List<GameModel> _models;
    private readonly string[] _colorTextures, _armorTextures;

    public BenchShip(string content, BenchSize size)
    {
        _size = size;
        _models = GameModel.LoadFirst(content, size.Models);
        _colorTextures = FindColorTextures(content, ["Blocks", "BlockMaterials"], size.Materials);
        _armorTextures = FindColorTextures(content, ["ArmorSkins"], ArmorSkins);
    }

    public string Description => $"{_models.Count} models, {_colorTextures.Length} texture sets";

    /// <summary>The blocks, as Game\ModelLoader hands them over.</summary>
    public ShipModel NewModel()
    {
        var ship = new ShipModel { Name = "Bench" };
        foreach (GameModel model in _models)
        {
            ship.Meshes[model.Name] = model.Full;
            if (model.Web != null)
                ship.WebMeshes[model.Name] = model.Web;
        }
        var random = new Random(1);
        for (int i = 0; i < _size.Blocks; i++)
        {
            var cell = new Vector3(random.Next(-400, 400), random.Next(-100, 100), random.Next(-800, 800));
            ship.Placements.Add(new Placement($"Block_{i}", _models[i % _models.Count].Name,
                ArmorGeometry.SideTransform(forward: i % 2, up: 4, cell), PaintOf(i)));
        }
        return ship;
    }

    /// <summary>Gives every material of the model one of the texture sets.</summary>
    public Func<string, MaterialTextures?> TexturesFor(ShipModel ship)
    {
        List<string> keys = ship.Meshes.Values.SelectMany(mesh => mesh.EffectiveParts).Select(part => part.MaterialKey)
            .Distinct().Order(StringComparer.Ordinal).ToList();
        return key => LoadTextures(_colorTextures[keys.IndexOf(key) % _colorTextures.Length]);
    }

    public List<ArmorSide> ArmorSides()
    {
        var random = new Random(2);
        return Enumerable.Range(0, _size.ArmorSides).Select(i =>
        {
            int forward = i % 6, up = forward < 4 ? 4 : 0;   // never along the same axis
            var cell = new Vector3(random.Next(-800, 800), random.Next(-200, 200), random.Next(-1600, 1600));
            return new ArmorSide("plate" + i % 3, ArmorGeometry.SideTransform(forward, up, cell),
                PaintOf(i) ?? new Paint(0, 0, PaintBaker.ValueShift, 0), "tiling" + i % _armorTextures.Length, i % LockedEvery == 0);
        }).ToList();
    }

    /// <summary>A bevelled plate: a grid of a few dozen triangles, as an armor side has. The key's last digit sets how many.</summary>
    public static ArmorMeshData ArmorPlate(string key)
    {
        const float Side = 2.5f, Bevel = 0.05f;
        int cells = 3 + LastDigit(key), row = cells + 1;
        var positions = new List<Vector3>();
        var indices = new List<int>();
        for (int y = 0; y <= cells; y++)
            for (int x = 0; x <= cells; x++)
                positions.Add(new Vector3(x * Side / cells, y * Side / cells, x % cells == 0 || y % cells == 0 ? Bevel : 0f));
        for (int y = 0; y < cells; y++)
            for (int x = 0; x < cells; x++)
            {
                int corner = y * row + x;
                indices.AddRange([corner, corner + 1, corner + row + 1, corner, corner + row + 1, corner + row]);
            }
        return new ArmorMeshData(positions.ToArray(), positions.Select(_ => -Vector3.UnitZ).ToArray(),
            positions.Select(position => new Vector2(position.X, position.Y) / Side).ToArray(), indices.ToArray());
    }

    /// <summary>One texture in a 2x2 pattern that uses each way a tile can be turned.</summary>
    public TilingMaterial ArmorMaterial(string key) =>
        new("Bench" + key, [LoadTextures(_armorTextures[LastDigit(key)])], [(0, 0), (0, 1), (0, 2), (0, 3)], 2, 2, 5, 5);

    /// <summary>One in <see cref="BenchSize.Paints"/> blocks is unpainted, the others have different hues.</summary>
    private Paint? PaintOf(int number)
    {
        int paint = number % _size.Paints;
        return paint == 0 ? null : new Paint(paint / (float)_size.Paints, 0.7f, 0.5f, 1f);
    }

    private static int LastDigit(string key) => key[^1] - '0';

    /// <summary>The first colour textures ("_cm.dds") that are big enough and have a normal map beside them.</summary>
    private static string[] FindColorTextures(string content, string[] folders, int count) =>
        folders.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(content, folder), "*_cm.dds", SearchOption.AllDirectories))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Where(file => File.Exists(Sibling(file, "_nr")) && LargestSide(file) >= TextureSize)
            .Take(count).ToArray();

    private static int LargestSide(string ddsFile)
    {
        const int LongestHeader = 148;
        using FileStream file = File.OpenRead(ddsFile);
        var header = new byte[LongestHeader];
        file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return Dds.ReadInfo(header) is { } info ? Math.Max(info.Width, info.Height) : 0;
    }

    private static MaterialTextures LoadTextures(string colorTexture) =>
        new(Path.GetFileNameWithoutExtension(colorTexture)[..^"_cm".Length], Load(colorTexture), Load(Sibling(colorTexture, "_add")),
            Load(Sibling(colorTexture, "_nr")), Load(Sibling(colorTexture, "_displacement")));

    private static byte[]? Load(string ddsFile)
    {
        if (!File.Exists(ddsFile))
            return null;
        using FileStream file = File.OpenRead(ddsFile);
        return Dds.ReadSmall(file, TextureSize);
    }

    /// <summary>Another texture of the same material.</summary>
    private static string Sibling(string colorTexture, string suffix) => colorTexture[..^"_cm.dds".Length] + suffix + ".dds";
}
