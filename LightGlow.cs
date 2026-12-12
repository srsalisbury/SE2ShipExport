using System.Globalization;
using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// Light blocks: their glowing parts take the player's light colour, and each light becomes a glTF light
/// (KHR_lights_punctual). Plain C#, any thread.
/// </summary>
public static class LightGlow
{
    /// <summary>A material key for a game material drawn glowing in <paramref name="srgb"/> (0-1).</summary>
    public static string Key(string materialGuid, Vector3 srgb) =>
        string.Create(CultureInfo.InvariantCulture, $"{materialGuid}#glow={srgb.X:0.###},{srgb.Y:0.###},{srgb.Z:0.###}");

    /// <summary>Splits a material key into the game material and, for a glowing one, its colour.</summary>
    public static string Parse(string key, out Vector3? glow)
    {
        glow = null;
        int hash = key.IndexOf("#glow=", StringComparison.Ordinal);
        if (hash < 0)
            return key;
        string[] parts = key[(hash + 6)..].Split(',');
        if (parts.Length == 3
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g)
            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
            glow = new Vector3(r, g, b);
        return key[..hash];
    }

    /// <summary>
    /// Tints the colour texture the way the game's emissive shader does when the light is on
    /// (PBREmissiveColoredPixel.hlsl: lerp(colour, EmissiveColor, emissivity) with the emissive mask in the
    /// extensions' green): where it glows, the surface becomes the light colour. The emissive map, made from the
    /// colour times the mask afterwards, then glows in that colour. In place; RGBA8, same size.
    /// </summary>
    public static void Tint(byte[] colorMetal, byte[] extensions, Vector3 srgb)
    {
        if (extensions.Length != colorMetal.Length)
            return;
        byte r = (byte)Math.Clamp(srgb.X * 255f + 0.5f, 0, 255), g = (byte)Math.Clamp(srgb.Y * 255f + 0.5f, 0, 255),
            b = (byte)Math.Clamp(srgb.Z * 255f + 0.5f, 0, 255);
        for (int i = 0; i < colorMetal.Length; i += 4)
        {
            // The shader's 1 - 1/(e*k + 1) saturates quickly for a lit bulb: the mask itself is close enough.
            float e = Math.Clamp((extensions[i + 1] - 1) / 254f, 0f, 1f);
            if (e <= 0f) continue;
            colorMetal[i] = (byte)(colorMetal[i] + (r - colorMetal[i]) * e);
            colorMetal[i + 1] = (byte)(colorMetal[i + 1] + (g - colorMetal[i + 1]) * e);
            colorMetal[i + 2] = (byte)(colorMetal[i + 2] + (b - colorMetal[i + 2]) * e);
        }
    }

    /// <summary>
    /// Where a light block's light sits: the middle of its glowing parts (the game puts the light on a model
    /// dummy we don't read; the bulb is the best stand-in), else the middle of the model. Mesh space.
    /// </summary>
    public static Vector3 Centre(Mesh mesh, IReadOnlyCollection<string> glowParts)
    {
        var glowing = mesh.Parts
            .Where(part => part.Name != null && glowParts.Contains(part.Name))
            .SelectMany(part => Enumerable.Range(part.Start, part.Count).Select(i => mesh.Positions[mesh.Indices[i]]))
            .ToList();
        IReadOnlyList<Vector3> points = glowing.Count > 0 ? glowing : mesh.Positions;
        if (points.Count == 0)
            return Vector3.Zero;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (Vector3 p in points)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return (min + max) / 2;
    }

    /// <summary>
    /// Game light brightness to glTF intensity (candela), tuned by eye. A typical brightness of 25 gives 2 cd: a
    /// soft pool around the lamp next to the viewer's studio key light (1.4), not a floodlight on the hull.
    /// </summary>
    public const float CandelaPerBrightness = 0.08f;

    /// <summary>Game falloff range multiplier to glTF range (metres).</summary>
    public const float MetresPerRange = 6f;

    /// <summary>
    /// A spot's outer cone half-angle in radians for glTF (0 to pi/2), from SpotLightDefinition.OuterAngle
    /// (radians by its documentation). Taken as the half-angle: unverified, compare a spot with the game.
    /// </summary>
    public static float SpotHalfAngle(float game) => Math.Clamp(game, 0.05f, MathF.PI / 2 - 0.01f);
}
