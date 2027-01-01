using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;

namespace SE2ShipExport;

/// <summary>What a texture holds, which decides how the .glb files store it.</summary>
public enum TextureKind
{
    /// <summary>Colour: JPEG with halved colour resolution, or PNG where the alpha matters.</summary>
    Color,
    /// <summary>Glow: JPEG at full colour resolution.</summary>
    Emissive,
    /// <summary>Normals or metal-roughness: the channels are separate values, so full resolution and higher quality.</summary>
    Data,
    /// <summary>Only the OBJ uses it: not encoded for the .glb files.</summary>
    ObjOnly,
}

/// <summary>An image file's bytes, ready for a .glb's buffer.</summary>
public sealed record EncodedImage(byte[] Bytes, string MimeType);

/// <summary>A written texture: the hash of its pixels (<see cref="TextureDedupe"/>) and its copies for the two .glb files.</summary>
public sealed record StoredTexture(string Hash, EncodedImage? Full, EncodedImage? Web);

/// <summary>
/// The export's textures. Each is encoded for every file that uses it, once, while its pixels are in memory: a PNG for
/// the OBJ and smaller copies for the two .glb files. Plain C#, any thread.
/// </summary>
public sealed class TextureStore
{
    /// <summary>How a .glb holds its textures. Armor patterns cover several tiles, so they keep twice the size.</summary>
    private readonly record struct GlbTextures(int MaxSize, int MaxPatternSize, int Quality);

    private static readonly GlbTextures FullGlb = new(TextureLimits.BlockSize, TextureLimits.ArmorPatternSize, Quality: 85);
    private static readonly GlbTextures WebGlb = new(TextureLimits.BlockSize / 2, TextureLimits.ArmorPatternSize / 2, Quality: 80);

    /// <summary>Added to the JPEG quality of <see cref="TextureKind.Data"/>.</summary>
    private const int ExtraDataQuality = 5;

    /// <summary>Alpha below this counts as see-through; compression leaves opaque textures slightly under 255.</summary>
    private const byte OpaqueAlpha = 250;

    private readonly ConcurrentDictionary<string, StoredTexture> _textures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many textures were added.</summary>
    public int Count => _textures.Count;

    /// <summary>A texture's path as materials refer to it: relative to the export folder.</summary>
    public static string PathOf(string name) => $"textures/{name}.png";

    public StoredTexture? Find(string relativePath) => _textures.GetValueOrDefault(relativePath);

    /// <summary>Writes the PNG to the export folder and keeps the .glb copies. Returns <see cref="PathOf"/> the name.</summary>
    /// <param name="isArmorPattern">It covers several armor tiles: the .glb copies may be larger.</param>
    public string Add(string exportFolder, string name, RgbaImage image, TextureKind kind, bool isArmorPattern = false)
    {
        string relativePath = PathOf(name);
        Directory.CreateDirectory(Path.Combine(exportFolder, "textures"));
        Png.Write(Path.Combine(exportFolder, "textures", name + ".png"), image);

        string hash = $"{image.Width}x{image.Height}:{Convert.ToHexString(SHA256.HashData(image.Pixels))}";
        EncodedImage? full = null, web = null;
        if (kind != TextureKind.ObjOnly)
        {
            (full, RgbaImage shrunk) = Encode(image, kind, FullGlb, isArmorPattern);
            (web, _) = Encode(shrunk, kind, WebGlb, isArmorPattern);   // from the smaller copy: less work, same result
        }
        _textures[relativePath] = new StoredTexture(hash, full, web);
        return relativePath;
    }

    private static (EncodedImage Encoded, RgbaImage Shrunk) Encode(RgbaImage image, TextureKind kind, GlbTextures target,
        bool isArmorPattern)
    {
        RgbaImage shrunk = HalvedUntil(image, isArmorPattern ? target.MaxPatternSize : target.MaxSize);
        if (kind == TextureKind.Color && IsSeeThrough(shrunk))
            return (new EncodedImage(Png.Encode(shrunk, CompressionLevel.Optimal), "image/png"), shrunk);
        int quality = target.Quality + (kind == TextureKind.Data ? ExtraDataQuality : 0);
        return (new EncodedImage(Jpeg.Encode(shrunk, quality, subsample: kind == TextureKind.Color), "image/jpeg"), shrunk);
    }

    private static bool IsSeeThrough(RgbaImage image)
    {
        for (int at = 3; at < image.Pixels.Length; at += RgbaImage.BytesPerPixel)
            if (image.Pixels[at] < OpaqueAlpha)
                return true;
        return false;
    }

    /// <summary>Halves an image until neither side is above <paramref name="maxSize"/>.</summary>
    private static RgbaImage HalvedUntil(RgbaImage image, int maxSize)
    {
        while (image.Width > maxSize || image.Height > maxSize)
            image = Halved(image);
        return image;
    }

    /// <summary>Half the size: each pixel is the average of 2x2. The only row or column of a thin image counts twice.</summary>
    private static RgbaImage Halved(RgbaImage image)
    {
        var half = new RgbaImage(Math.Max(1, image.Width / 2), Math.Max(1, image.Height / 2));
        byte[] from = image.Pixels, to = half.Pixels;
        int stride = image.Width * RgbaImage.BytesPerPixel;
        for (int y = 0; y < half.Height; y++)
        {
            int upperRow = y * 2 * stride, lowerRow = Math.Min(image.Height - 1, y * 2 + 1) * stride;
            for (int x = 0; x < half.Width; x++)
            {
                int left = x * 2 * RgbaImage.BytesPerPixel, right = Math.Min(image.Width - 1, x * 2 + 1) * RgbaImage.BytesPerPixel;
                int at = (y * half.Width + x) * RgbaImage.BytesPerPixel;
                for (int channel = 0; channel < RgbaImage.BytesPerPixel; channel++)
                {
                    int sum = from[upperRow + left + channel] + from[upperRow + right + channel]
                        + from[lowerRow + left + channel] + from[lowerRow + right + channel];
                    to[at + channel] = (byte)((sum + 2) / 4);
                }
            }
        }
        return half;
    }
}
