using System.Numerics;

namespace SE2ShipExport;

/// <summary>A game material's textures as raw DDS files, supplied by Game\.</summary>
/// <param name="Name">Readable name (from the colour texture's file name).</param>
public sealed record MaterialTextures(string Name, byte[]? ColorMetal, byte[]? Extensions, byte[]? NormalRoughness = null,
    byte[]? Displacement = null)
{
    /// <summary>A light block's glow colour (sRGB 0-1): the glowing areas take it (<see cref="LightGlow.Tint"/>).</summary>
    public Vector3? Glow { get; init; }
}

/// <summary>A game material's textures as pixels, all the size of the colour texture.</summary>
internal sealed record DecodedMaterial(RgbaImage ColorMetal, RgbaImage? Extensions, RgbaImage? NormalRoughness, RgbaImage? Displacement)
{
    /// <summary>Decodes a material's textures, or null when it has no readable colour texture.</summary>
    /// <param name="maxSize">Largest texture side (the nearest mip level not above it).</param>
    /// <param name="withDisplacement">Only the armor pattern needs the displacement: others save the time.</param>
    public static DecodedMaterial? From(MaterialTextures textures, int maxSize, bool withDisplacement = false)
    {
        if (textures.ColorMetal == null || Dds.Decode(textures.ColorMetal, maxSize) is not { } colorMetal)
            return null;
        return new DecodedMaterial(colorMetal, Matching(textures.Extensions), Matching(textures.NormalRoughness),
            withDisplacement ? Matching(textures.Displacement) : null);

        RgbaImage? Matching(byte[]? file) =>
            file == null ? null : Dds.Decode(file, maxSize)?.ResizedTo(colorMetal.Width, colorMetal.Height);
    }

    /// <summary>
    /// The normal map as glTF, three.js and Blender expect it: OpenGL convention (green points up, the game's points
    /// down) and opaque.
    /// </summary>
    public static RgbaImage ToOpenGlNormals(RgbaImage normalRoughness)
    {
        var normals = new RgbaImage(normalRoughness.Width, normalRoughness.Height);
        for (int at = 0; at < normals.Pixels.Length; at += RgbaImage.BytesPerPixel)
        {
            normals.Pixels[at] = normalRoughness.Pixels[at + NormalRoughnessChannel.NormalX];
            normals.Pixels[at + 1] = (byte)(255 - normalRoughness.Pixels[at + NormalRoughnessChannel.NormalY]);
            normals.Pixels[at + 2] = normalRoughness.Pixels[at + NormalRoughnessChannel.NormalZ];
            normals.Pixels[at + 3] = 255;
        }
        return normals;
    }
}
