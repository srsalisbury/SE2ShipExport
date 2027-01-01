using System.Numerics;

namespace SE2ShipExport;

/// <summary>How the game packs vertex data, in block models and armor alike.</summary>
public static class GameVertexFormat
{
    /// <summary>
    /// Unpacks a vertex normal (VertexFormatHelper.PackNormal / Packing.hlsli UnpackNormal): the low 16 bits hold x
    /// (15 bits, 0..32767 for -1..1) with the sign of z in the top bit, the high 16 bits hold y.
    /// </summary>
    public static Vector3 UnpackNormal(uint packed)
    {
        uint low = packed & 0xFFFF, high = packed >> 16;
        float signOfZ = low > 0x7FFF ? 1f : -1f;
        float x = (low & 0x7FFF) / 32767f * 2f - 1f, y = high / 32767f * 2f - 1f;
        return new Vector3(x, y, signOfZ * MathF.Sqrt(Math.Clamp(1f - x * x - y * y, 0f, 1f)));
    }
}
