using System.Globalization;

namespace SE2ShipExport;

/// <summary>
/// A paint as the game stores it (ColorHSV, all 0-1). The values are raw because the shader applies them to the texture:
/// see <see cref="PaintBaker"/>.
/// </summary>
/// <param name="Value">Brightness, as an offset: <see cref="PaintBaker.ValueShift"/> keeps the texture's.</param>
/// <param name="Strength">How much of the paint shows: 0 none, 1 all.</param>
/// <param name="CoversWholeTexture">
/// Paint everything, not just the texture's paintable areas. The game draws unfinished blocks this way, in one construction
/// colour (BlockModelRenderer.ApplyColor, IGNORE_COLORMASK in Color.hlsli).
/// </param>
public readonly record struct Paint(float Hue, float Saturation, float Value, float Strength, bool CoversWholeTexture = false)
{
    /// <summary>Text that is the same for paints that look the same (3 decimals).</summary>
    public static string KeyOf(Paint? paint) => paint is { } p
        ? string.Create(CultureInfo.InvariantCulture, $"{p.Hue:0.###},{p.Saturation:0.###},{p.Value:0.###},{p.Strength:0.###}")
            + (p.CoversWholeTexture ? ",whole" : "")
        : "none";
}
