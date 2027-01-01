namespace SE2ShipExport;

// What the game keeps in each channel of its textures, as offsets into an RGBA pixel.

/// <summary>"_cm" textures: sRGB colour, with the metalness as alpha.</summary>
internal static class ColorMetalChannel
{
    public const int Red = 0, Green = 1, Blue = 2, Metalness = 3;
}

/// <summary>"_add" textures ("extensions" in the game's shaders).</summary>
internal static class ExtensionsChannel
{
    public const int AmbientOcclusion = 0, Emissive = 1, PaintMask = 2, Opacity = 3;
}

/// <summary>"_nr" textures: a DirectX tangent-space normal (green points down), with the roughness as alpha.</summary>
internal static class NormalRoughnessChannel
{
    public const int NormalX = 0, NormalY = 1, NormalZ = 2, Roughness = 3;
}
