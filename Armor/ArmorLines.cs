using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// The look of plain armor, ready to paint: the material's clean surface everywhere, darkened along the panel lines and
/// rivets of its pattern, with a matching normal map. No grime, scratches or chips.
/// </summary>
/// <param name="ColorMetal">The clean surface's colour, as an image.</param>
/// <param name="Extensions">The clean surface's extensions, with the lines as ambient occlusion.</param>
/// <param name="Surface">The clean surface itself.</param>
/// <param name="Period">How many tiles the images cover, across and down.</param>
/// <param name="ShadeTexture">Path of the lines alone, as a grey texture all paints can share.</param>
/// <param name="NormalTexture">Path of the normal map, or null.</param>
internal sealed record ArmorLines(RgbaImage ColorMetal, RgbaImage Extensions, CleanSurface Surface, Vector2 Period,
    string ShadeTexture, string? NormalTexture)
{
    /// <summary>How strongly the grooves darken the colour (0 not at all, 1 as much as they are deep).</summary>
    private const float LineStrength = 0.6f;

    /// <summary>Makes the look and writes its two shared textures. Null when the material has no readable texture.</summary>
    /// <param name="name">Start of the textures' names.</param>
    public static ArmorLines? Make(TilingMaterial material, int maxSize, TextureStore store, string exportFolder, string name, WorkerPool pool)
    {
        if (CleanSurface.Of(material) is not { } surface || ArmorPattern.Compose(material, maxSize, pool) is not { } pattern)
            return null;

        var (colorMetal, extensions) = DrawLines(surface, pattern, pool);
        pool.Add(() => store.Add(exportFolder, name + "_shade", ShadeOf(extensions), TextureKind.Color, isArmorPattern: true));
        if (pattern.NormalRoughness is { } normalRoughness)
            pool.Add(() => store.Add(exportFolder, name + "_normal", DecodedMaterial.ToOpenGlNormals(normalRoughness), TextureKind.Data,
                isArmorPattern: true));
        return new ArmorLines(colorMetal, extensions, surface, pattern.Period, TextureStore.PathOf(name + "_shade"),
            pattern.NormalRoughness == null ? null : TextureStore.PathOf(name + "_normal"));
    }

    /// <summary>
    /// The clean surface over the whole pattern, with the lines in the ambient occlusion channel. They come from the
    /// displacement map (grooves, no grime), or else from the pattern's own ambient occlusion.
    /// </summary>
    private static (RgbaImage ColorMetal, RgbaImage Extensions) DrawLines(CleanSurface surface, ArmorPattern pattern, WorkerPool pool)
    {
        int width = pattern.ColorMetal.Width, height = pattern.ColorMetal.Height;
        RgbaImage colorMetal = surface.ColorMetal.FilledTo(width, height);
        RgbaImage extensions = surface.Extensions.FilledTo(width, height);
        byte typicalOcclusion = surface.Extensions.Pixels[ExtensionsChannel.AmbientOcclusion];
        byte typicalHeight = pattern.Displacement == null ? (byte)0 : TypicalHeight(pattern.Displacement);

        int bytesPerRow = width * RgbaImage.BytesPerPixel;
        pool.ForRanges(height, ArmorPattern.RowsPerJob, (firstRow, endRow) =>
        {
            for (int at = firstRow * bytesPerRow; at < endRow * bytesPerRow; at += RgbaImage.BytesPerPixel)
                extensions.Pixels[at + ExtensionsChannel.AmbientOcclusion] =
                    (byte)Math.Clamp(MathF.Round(typicalOcclusion * ShadeAt(at)), 0, 255);
        });
        return (colorMetal, extensions);

        float ShadeAt(int at)
        {
            if (typicalHeight > 0)
                return 1f - LineStrength * (1f - MathF.Min(1f, pattern.Displacement!.Pixels[at] / (float)typicalHeight));
            if (pattern.Extensions != null && typicalOcclusion > 0)
                return MathF.Min(1f, pattern.Extensions.Pixels[at + ExtensionsChannel.AmbientOcclusion] / (float)typicalOcclusion);
            return 1f;
        }
    }

    private static byte TypicalHeight(RgbaImage displacement)
    {
        var heights = new Histogram();
        for (int at = 0; at < displacement.Pixels.Length; at += RgbaImage.BytesPerPixel)
            heights.Add(displacement.Pixels[at]);
        return heights.Median;
    }

    /// <summary>The lines as a grey sRGB image, for glTF to multiply with the paint's colour.</summary>
    private static RgbaImage ShadeOf(RgbaImage extensions)
    {
        var shade = new RgbaImage(extensions.Width, extensions.Height);
        for (int at = 0; at < shade.Pixels.Length; at += RgbaImage.BytesPerPixel)
        {
            byte grey = Srgb.ByteFromLinear(extensions.Pixels[at + ExtensionsChannel.AmbientOcclusion] / 255f);
            shade.Pixels[at] = shade.Pixels[at + 1] = shade.Pixels[at + 2] = grey;
            shade.Pixels[at + 3] = 255;
        }
        return shade;
    }
}
