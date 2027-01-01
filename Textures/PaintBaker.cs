using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// Bakes a block's paint into its colour texture the way the game's shader does (Common/Color.hlsli,
/// ColorizeGray, used by DwarfStarPixel.hlsl):
/// <code>
/// colorMask = extensions.b;  hsv = SRGBToHSV(texel);  hsv.xy = 0;
/// final = saturate(hsv + paint.hsv);  texel = lerp(texel, SRGBToLinear(HSVToSRGB(final)), colorMask * paint.a)
/// </code>
/// Painted pixels take the paint's hue and saturation, and keep the texture's brightness plus the paint's brightness
/// offset. Unpainted pixels keep the texture. Plain C#, any thread.
/// </summary>
public static class PaintBaker
{
    /// <summary>
    /// The game stores paint brightness on a 0-1 scale but shifts it before the shader sees it
    /// (HSVDeltaColoring.PackAsDeltaColoring: V - 0.55; saturation unshifted). So paint V 0.55 keeps the texture's
    /// brightness, lower darkens, higher brightens.
    /// </summary>
    public const float ValueShift = 0.55f;

    /// <summary>The painted colour texture: sRGB colour, with the opacity as alpha.</summary>
    /// <param name="colorMetal">The "_cm" texture (see <see cref="ColorMetalChannel"/>).</param>
    /// <param name="extensions">The "_add" texture (see <see cref="ExtensionsChannel"/>) at the same size, or null.</param>
    /// <param name="paint">The block's paint, or null for none.</param>
    /// <param name="bakeAo">Multiply the ambient occlusion in.</param>
    public static RgbaImage Bake(RgbaImage colorMetal, RgbaImage? extensions, Paint? paint, bool bakeAo = true)
    {
        byte[] source = colorMetal.Pixels;
        byte[]? extra = extensions?.Pixels.Length == source.Length ? extensions.Pixels : null;
        bool wholeTexture = paint is { CoversWholeTexture: true };
        float strength = paint?.Strength ?? 0f;
        bool painting = (extra != null || wholeTexture) && strength > 0f;
        Vector3[] paintedColors = painting ? PaintedColors(paint!.Value) : [];

        var baked = new RgbaImage(colorMetal.Width, colorMetal.Height);
        for (int at = 0; at < source.Length; at += RgbaImage.BytesPerPixel)
        {
            byte redByte = source[at], greenByte = source[at + 1], blueByte = source[at + 2];
            float red = Srgb.ToLinear(redByte), green = Srgb.ToLinear(greenByte), blue = Srgb.ToLinear(blueByte);
            if (painting)
            {
                float coverage = wholeTexture ? strength : extra![at + ExtensionsChannel.PaintMask] / 255f * strength;
                if (coverage > 0f)
                {
                    Vector3 painted = paintedColors[Math.Max(redByte, Math.Max(greenByte, blueByte))];
                    red += (painted.X - red) * coverage;
                    green += (painted.Y - green) * coverage;
                    blue += (painted.Z - blue) * coverage;
                }
            }
            if (bakeAo && extra != null)
            {
                float occlusion = extra[at + ExtensionsChannel.AmbientOcclusion] / 255f;
                red *= occlusion;
                green *= occlusion;
                blue *= occlusion;
            }
            baked.Pixels[at] = Srgb.ByteFromLinear(red);
            baked.Pixels[at + 1] = Srgb.ByteFromLinear(green);
            baked.Pixels[at + 2] = Srgb.ByteFromLinear(blue);
            baked.Pixels[at + 3] = extra != null ? extra[at + ExtensionsChannel.Opacity] : (byte)255;
        }
        return baked;
    }

    /// <summary>
    /// The linear colour of a fully painted pixel, by its largest sRGB channel. That byte is the "value" in HSV, and
    /// the paint replaces hue and saturation, so nothing else of the pixel matters.
    /// </summary>
    private static Vector3[] PaintedColors(Paint paint)
    {
        float hue = Math.Clamp(paint.Hue, 0f, 1f), saturation = Math.Clamp(paint.Saturation, 0f, 1f);
        float valueOffset = paint.Value - ValueShift;
        var colors = new Vector3[256];
        for (int value = 0; value < colors.Length; value++)
        {
            Vector3 srgb = HsvToSrgb(hue, saturation, Math.Clamp(value / 255f + valueOffset, 0f, 1f));
            colors[value] = new Vector3(Srgb.ToLinear(srgb.X), Srgb.ToLinear(srgb.Y), Srgb.ToLinear(srgb.Z));
        }
        return colors;
    }

    /// <summary>Color.hlsli HSVToSRGB.</summary>
    private static Vector3 HsvToSrgb(float hue, float saturation, float value)
    {
        return new Vector3(Channel(1f), Channel(2f / 3f), Channel(1f / 3f));

        float Channel(float hueOffset)
        {
            float shifted = hue + hueOffset;
            float ramp = MathF.Abs((shifted - MathF.Floor(shifted)) * 6f - 3f);
            return value * (1f + (Math.Clamp(ramp - 1f, 0f, 1f) - 1f) * saturation);
        }
    }

    /// <summary>Whether any pixel can be painted.</summary>
    public static bool HasPaintMask(RgbaImage? extensions)
    {
        if (extensions == null)
            return false;
        for (int at = ExtensionsChannel.PaintMask; at < extensions.Pixels.Length; at += RgbaImage.BytesPerPixel)
            if (extensions.Pixels[at] > 0)
                return true;
        return false;
    }
}
