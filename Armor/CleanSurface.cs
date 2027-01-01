namespace SE2ShipExport;

/// <summary>
/// An armor material's typical surface, without its panel lines, grime, scratches and chips: one unpainted pixel plus
/// its metalness and roughness.
/// </summary>
public sealed record CleanSurface(RgbaImage ColorMetal, RgbaImage Extensions, float Metallic, float? Roughness)
{
    private const int SampleSize = 256;

    /// <summary>A paint mask from here on counts as paintable.</summary>
    private const byte PaintableMask = 128;

    /// <summary>
    /// The median of each channel over the pixels of the majority kind (paintable or bare), from all of the material's
    /// instances. Medians, not means, so thin dark lines and small bright chips drop out. Null without a readable texture.
    /// </summary>
    public static CleanSurface? Of(TilingMaterial material)
    {
        List<DecodedMaterial> instances = material.Instances
            .Select(textures => DecodedMaterial.From(textures, SampleSize)).OfType<DecodedMaterial>().ToList();
        if (instances.Count == 0)
            return null;

        long total = instances.Sum(instance => (long)instance.ColorMetal.PixelCount);
        long paintableCount = instances.Sum(CountPaintable);
        bool mostlyPaintable = paintableCount * 2 >= total;

        Histogram red = new(), green = new(), blue = new(), metalness = new(), occlusion = new(), opacity = new(), roughness = new();
        foreach (var (colorMetal, extensions, normalRoughness, _) in instances)
            for (int at = 0; at < colorMetal.Pixels.Length; at += RgbaImage.BytesPerPixel)
            {
                if (IsPaintable(extensions, at) != mostlyPaintable)
                    continue;
                red.Add(colorMetal.Pixels[at + ColorMetalChannel.Red]);
                green.Add(colorMetal.Pixels[at + ColorMetalChannel.Green]);
                blue.Add(colorMetal.Pixels[at + ColorMetalChannel.Blue]);
                metalness.Add(colorMetal.Pixels[at + ColorMetalChannel.Metalness]);
                occlusion.Add(extensions?.Pixels[at + ExtensionsChannel.AmbientOcclusion] ?? 255);
                opacity.Add(extensions?.Pixels[at + ExtensionsChannel.Opacity] ?? 255);
                if (normalRoughness != null)
                    roughness.Add(normalRoughness.Pixels[at + NormalRoughnessChannel.Roughness]);
            }
        return new CleanSurface(
            RgbaImage.SinglePixel(red.Median, green.Median, blue.Median, metalness.Median),
            RgbaImage.SinglePixel(occlusion.Median, 0, mostlyPaintable ? (byte)255 : (byte)0, opacity.Median),
            metalness.Median / 255f,
            roughness.Count > 0 ? roughness.Median / 255f : null);
    }

    private static long CountPaintable(DecodedMaterial instance)
    {
        long count = 0;
        for (int at = 0; at < instance.ColorMetal.Pixels.Length; at += RgbaImage.BytesPerPixel)
            if (IsPaintable(instance.Extensions, at))
                count++;
        return count;
    }

    private static bool IsPaintable(RgbaImage? extensions, int at) =>
        extensions != null && extensions.Pixels[at + ExtensionsChannel.PaintMask] >= PaintableMask;
}
