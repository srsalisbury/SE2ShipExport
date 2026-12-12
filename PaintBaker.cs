using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// Bakes a block's paint into its colour texture the way the game's shader does (Common/Color.hlsli,
/// ColorizeGray, used by DwarfStarPixel.hlsl):
///   colorMask = extensions.b;  hsv = SRGBToHSV(texel); hsv.xy = 0;
///   final = saturate(hsv + paint.hsv);  texel = lerp(texel, SRGBToLinear(HSVToSRGB(final)), colorMask * paint.a)
/// so painted pixels take the paint's hue and saturation and keep the texture's brightness plus the paint's
/// brightness offset. Unpainted pixels keep the texture. Plain C#, any thread.
/// </summary>
public static class PaintBaker
{
    /// <summary>
    /// colorMetal: RGBA8 of the _cm texture (sRGB colour, alpha = metalness).
    /// extensions: RGBA8 of the _add texture (r = AO, g = emissive, b = paint mask, a = opacity), same size, or null.
    /// paint: the block's ColorHSV values (H, S, V offsets, A = strength), or null for none.
    /// Returns RGBA8 sRGB colour with alpha = opacity; AO multiplied in when <paramref name="bakeAo"/>.
    /// </summary>
    public static byte[] Bake(byte[] colorMetal, byte[]? extensions, Vector4? paint, bool bakeAo = true)
    {
        var result = new byte[colorMetal.Length];
        bool ext = extensions != null && extensions.Length == colorMetal.Length;
        Vector4 p = paint ?? Vector4.Zero;
        bool whole = IsWholeTexture(paint);
        if (whole)
            p.W -= WholeTexture;
        bool painting = (ext || whole) && p.W > 0f;
        float h = Math.Clamp(p.X, 0f, 1f), s = Math.Clamp(p.Y, 0f, 1f);
        float vOffset = p.Z - ValueShift;

        for (int i = 0; i < colorMetal.Length; i += 4)
        {
            float r = ToLinear[colorMetal[i]], g = ToLinear[colorMetal[i + 1]], b = ToLinear[colorMetal[i + 2]];
            if (painting)
            {
                // IGNORE_COLORMASK: max(1, mask), and the mask is at most 1.
                float factor = whole ? p.W : extensions![i + 2] / 255f * p.W;
                if (factor > 0f)
                {
                    // SRGBToHSV(texel).z is the largest sRGB channel; hue and saturation are replaced.
                    float v = Math.Max(colorMetal[i], Math.Max(colorMetal[i + 1], colorMetal[i + 2])) / 255f;
                    Vector3 painted = HsvToSrgb(h, s, Math.Clamp(v + vOffset, 0f, 1f));
                    r += (SrgbToLinear(painted.X) - r) * factor;
                    g += (SrgbToLinear(painted.Y) - g) * factor;
                    b += (SrgbToLinear(painted.Z) - b) * factor;
                }
            }
            if (bakeAo && ext)
            {
                float ao = extensions![i] / 255f;
                r *= ao; g *= ao; b *= ao;
            }
            result[i] = LinearToSrgbByte(r);
            result[i + 1] = LinearToSrgbByte(g);
            result[i + 2] = LinearToSrgbByte(b);
            result[i + 3] = ext ? extensions![i + 3] : (byte)255;
        }
        return result;
    }

    /// <summary>
    /// The game stores paint brightness on a 0-1 scale but shifts it before the shader sees it
    /// (HSVDeltaColoring.PackAsDeltaColoring: V - 0.55; saturation unshifted). So paint V 0.55 keeps the
    /// texture's brightness, lower darkens, higher brightens.
    /// </summary>
    public const float ValueShift = 0.55f;

    /// <summary>
    /// Added to a paint's strength (W) to mean "the whole texture, ignoring the paint mask", as the game draws
    /// unfinished blocks (see <see cref="StageChanges.ConstructionPaint"/>). Real strengths are 0-1.
    /// </summary>
    public const float WholeTexture = 2f;

    public static bool IsWholeTexture(Vector4? paint) => paint is { W: >= WholeTexture };

    /// <summary>
    /// Nearest-neighbour resize of RGBA8 pixels. Some materials use a tiny (4x4) extensions texture as a
    /// constant: it is stretched to the colour texture's size.
    /// </summary>
    public static byte[] Resize(byte[] rgba, int w, int h, int newW, int newH)
    {
        var result = new byte[newW * newH * 4];
        for (int y = 0; y < newH; y++)
        {
            int sy = Math.Min(h - 1, y * h / newH);
            for (int x = 0; x < newW; x++)
            {
                int sx = Math.Min(w - 1, x * w / newW);
                Buffer.BlockCopy(rgba, (sy * w + sx) * 4, result, (y * newW + x) * 4, 4);
            }
        }
        return result;
    }

    /// <summary>Whether any pixel of the extensions texture is paintable (blue channel above zero).</summary>
    public static bool HasPaintMask(byte[]? extensions)
    {
        if (extensions == null)
            return false;
        for (int i = 2; i < extensions.Length; i += 4)
            if (extensions[i] > 0) return true;
        return false;
    }

    /// <summary>Color.hlsli HSVToSRGB.</summary>
    public static Vector3 HsvToSrgb(float h, float s, float v)
    {
        static float Channel(float h, float k, float s, float v)
        {
            float p = MathF.Abs(Frac(h + k) * 6f - 3f);
            return v * (1f + (Math.Clamp(p - 1f, 0f, 1f) - 1f) * s);
        }
        return new Vector3(Channel(h, 1f, s, v), Channel(h, 2f / 3f, s, v), Channel(h, 1f / 3f, s, v));
    }

    private static float Frac(float x) => x - MathF.Floor(x);

    public static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((MathF.Abs(c) + 0.055f) / 1.055f, 2.4f);

    public static byte LinearToSrgbByte(float c)
    {
        c = Math.Clamp(c, 0f, 1f);
        float s = c <= 0.0031308f ? c * 12.92f : MathF.Pow(c, 1f / 2.4f) * 1.055f - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(s * 255f), 0, 255);
    }

    private static readonly float[] ToLinear = Enumerable.Range(0, 256).Select(i => SrgbToLinear(i / 255f)).ToArray();
}
