using System.Numerics;
using Xunit;

namespace SE2ShipExport.Tests;

/// <summary>A folder in %TEMP% that is gone when the test ends.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"se2shipexport_test_{Guid.NewGuid():N}");

    /// <summary>The full path of a file in the folder, from a path with forward slashes.</summary>
    public string File(string relativePath) => System.IO.Path.Combine(Path, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>A test on files of the installed game: shown as skipped on a PC without it. SE2_CONTENT can name another folder.</summary>
internal sealed class GameFilesFactAttribute : FactAttribute
{
    public GameFilesFactAttribute()
    {
        if (!Directory.Exists(TestData.GameContent))
            Skip = $"needs the game's files in {TestData.GameContent}";
    }
}

/// <summary>Small textures, meshes and materials the tests share.</summary>
internal static class TestData
{
    /// <summary>The installed game's content folder, for a <see cref="GameFilesFactAttribute"/> test.</summary>
    public static readonly string GameContent = Environment.GetEnvironmentVariable("SE2_CONTENT")
        ?? @"C:\program files (x86)\steam\steamapps\common\SpaceEngineers2\GameData\Vanilla\Content";

    /// <summary>The armor textures of the installed game.</summary>
    public static MaterialTextures GameLightArmor()
    {
        return new MaterialTextures("LightArmor", Read("cm"), Read("add"), Read("nr"), Read("displacement"));

        static byte[] Read(string kind) =>
            File.ReadAllBytes(Path.Combine(GameContent, @"ArmorSkins\LightArmor\Standard\V1", $"LightArmor_Standard_V1_{kind}.dds"));
    }

    /// <summary>An uncompressed RGBA8 DDS file with one or more mip levels.</summary>
    public static byte[] Dds(int width, int height, params byte[][] mipLevels)
    {
        var header = new byte[128];
        "DDS "u8.CopyTo(header);
        Put(4, 124);                  // header size
        Put(12, height);
        Put(16, width);
        Put(28, mipLevels.Length);
        Put(76, 32);                  // size of the pixel format
        Put(80, 0x41);                // RGB and alpha
        Put(88, 32);                  // bits per pixel
        return [.. header, .. mipLevels.SelectMany(level => level)];

        void Put(int at, int value) => BitConverter.GetBytes(value).CopyTo(header, at);
    }

    /// <summary>The pixels of an image in one colour.</summary>
    public static byte[] Solid(int pixels, byte red, byte green, byte blue, byte alpha) =>
        Enumerable.Repeat(new[] { red, green, blue, alpha }, pixels).SelectMany(pixel => pixel).ToArray();

    public static RgbaImage Image(int width, int height, params byte[] pixels) => new(width, height, pixels);

    public static Mesh Triangle() => new() { Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], Indices = [0, 1, 2] };

    public static ArmorMeshData ArmorTriangle() => new([Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
        [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], new Vector2[3], [0, 1, 2]);

    /// <summary>An armor material whose pattern is one tile, 7 x 7 m.</summary>
    public static TilingMaterial OneTile(MaterialTextures textures) => new(textures.Name, [textures], [(0, 0)], 1, 1, 7, 7);
}
