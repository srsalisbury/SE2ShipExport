using System.Globalization;
using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// Light blocks: their glowing parts take the player's light colour, and each light becomes a glTF light
/// (KHR_lights_punctual). Plain C#, any thread.
/// </summary>
public static class LightGlow
{
    /// <summary>
    /// Game light brightness to glTF intensity (candela), tuned by eye. A typical brightness of 25 gives 2 cd: a
    /// soft pool around the lamp next to the viewer's studio key light (1.4), not a floodlight on the hull.
    /// </summary>
    public const float CandelaPerBrightness = 0.08f;

    /// <summary>Game falloff range multiplier to glTF range (metres).</summary>
    public const float MetresPerRange = 6f;

    private const string GlowMark = "#glow=";

    /// <summary>A material key for a game material drawn glowing in <paramref name="srgb"/> (0-1).</summary>
    public static string Key(string materialGuid, Vector3 srgb) =>
        string.Create(CultureInfo.InvariantCulture, $"{materialGuid}{GlowMark}{srgb.X:0.###},{srgb.Y:0.###},{srgb.Z:0.###}");

    /// <summary>Splits a material key into the game material and, for a glowing one, its colour.</summary>
    public static string Parse(string key, out Vector3? glow)
    {
        glow = null;
        int mark = key.IndexOf(GlowMark, StringComparison.Ordinal);
        if (mark < 0)
            return key;
        string[] channels = key[(mark + GlowMark.Length)..].Split(',');
        if (channels.Length == 3 && TryParse(channels[0], out float red) && TryParse(channels[1], out float green)
            && TryParse(channels[2], out float blue))
            glow = new Vector3(red, green, blue);
        return key[..mark];

        static bool TryParse(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Tints the colour texture, in place, the way the game's emissive shader does when the light is on
    /// (PBREmissiveColoredPixel.hlsl: lerp(colour, EmissiveColor, emissivity)): where it glows, the surface becomes the
    /// light colour. The emissive map, made from the colour times the mask afterwards, then glows in that colour.
    /// </summary>
    public static void Tint(RgbaImage colorMetal, RgbaImage extensions, Vector3 srgb)
    {
        byte[] color = colorMetal.Pixels, extra = extensions.Pixels;
        if (extra.Length != color.Length)
            return;
        byte red = ToByte(srgb.X), green = ToByte(srgb.Y), blue = ToByte(srgb.Z);
        for (int at = 0; at < color.Length; at += RgbaImage.BytesPerPixel)
        {
            // The shader's 1 - 1/(e*k + 1) saturates quickly for a lit bulb: the mask itself is close enough.
            float emissivity = Math.Clamp((extra[at + ExtensionsChannel.Emissive] - 1) / 254f, 0f, 1f);
            if (emissivity <= 0f)
                continue;
            color[at] = Blend(color[at], red, emissivity);
            color[at + 1] = Blend(color[at + 1], green, emissivity);
            color[at + 2] = Blend(color[at + 2], blue, emissivity);
        }

        static byte ToByte(float channel) => (byte)Math.Clamp(channel * 255f + 0.5f, 0, 255);
        static byte Blend(byte from, byte to, float amount) => (byte)(from + (to - from) * amount);
    }

    /// <summary>
    /// Where a light block's light sits: the middle of its glowing parts (the game puts the light on a model
    /// dummy we don't read; the bulb is the best stand-in), else the middle of the model. Mesh space.
    /// </summary>
    public static Vector3 Centre(Mesh mesh, IReadOnlyCollection<string> glowParts)
    {
        List<Vector3> glowing = mesh.Parts
            .Where(part => part.Name != null && glowParts.Contains(part.Name))
            .SelectMany(part => Enumerable.Range(part.Start, part.Count).Select(i => mesh.Positions[mesh.Indices[i]]))
            .ToList();
        IReadOnlyList<Vector3> corners = glowing.Count > 0 ? glowing : mesh.Positions;
        if (corners.Count == 0)
            return Vector3.Zero;
        return (corners.Aggregate(Vector3.Min) + corners.Aggregate(Vector3.Max)) / 2;
    }

    /// <summary>
    /// A spot's outer cone half-angle in radians for glTF (0 to pi/2), from SpotLightDefinition.OuterAngle
    /// (radians by its documentation). Taken as the half-angle: unverified, compare a spot with the game.
    /// </summary>
    public static float SpotHalfAngle(float gameAngle) => Math.Clamp(gameAngle, 0.05f, MathF.PI / 2 - 0.01f);
}
