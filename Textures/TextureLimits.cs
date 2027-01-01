namespace SE2ShipExport;

/// <summary>The largest texture sides the export writes, in pixels. Lower is faster and smaller, higher is sharper.</summary>
public static class TextureLimits
{
    /// <summary>A block's texture, and a single armor tile: raise this too when the pattern gets more than twice as big.</summary>
    public const int BlockSize = 1024;

    /// <summary>An armor texture: one full repeat of the tile pattern, at least two tiles high.</summary>
    public const int ArmorPatternSize = 2048;
}
