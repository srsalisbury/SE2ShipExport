using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Mathematics;
using NMatrix = System.Numerics.Matrix4x4;
using NVector2 = System.Numerics.Vector2;

namespace SE2ShipExport.Game;

/// <summary>The game's values as the plain types the rest of the plugin works with.</summary>
internal static class GameTypes
{
    /// <summary>VRage matrices are row-vector (v * M, translation in row 4), like System.Numerics.</summary>
    public static NMatrix ToNumerics(this RelativeTransform transform)
    {
        Matrix m = transform;
        return new NMatrix(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44);
    }

    public static NVector2 ToNumerics(this Vector2 vector) => new(vector.X, vector.Y);

    public static Paint ToPaint(this ColorHSV color) => new(color.Values.X, color.Values.Y, color.Values.Z, color.Values.W);

    /// <summary>
    /// A content file's bytes. Read whole before parsing: the game's readers failed now and then (NullReferenceException)
    /// when they parsed straight from a content stream.
    /// </summary>
    public static byte[] ReadAllBytes(this FileHandle file)
    {
        using Stream content = file.OpenRead();
        using var bytes = new MemoryStream();
        content.CopyTo(bytes);
        return bytes.ToArray();
    }
}
