using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace SE2ShipExport;

/// <summary>A growing buffer of UTF-8 text with the few line formats an .obj needs, much faster than string formatting.</summary>
internal sealed class ObjText
{
    /// <summary>Numbers are rounded to one part in this many: 100,000 is five decimals.</summary>
    public const long PositionPrecision = 100_000, TexCoordPrecision = 100_000, NormalPrecision = 10_000;

    /// <summary>More than any vector or face line can take.</summary>
    private const int LongestLine = 160;

    private byte[] _bytes = new byte[1 << 20];
    private PaddedNumber _length;

    /// <summary>
    /// The length, with unused bytes around it. It changes with every character, and the garbage collector may put the
    /// buffers of several threads side by side: sharing a processor cache line made the whole OBJ step up to twice as slow.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 2 * PaddingBytes)]
    private struct PaddedNumber
    {
        private const int PaddingBytes = 128;   // two cache lines: processors fetch them in pairs

        [FieldOffset(PaddingBytes)] public int Value;
    }

    public ReadOnlySpan<byte> Written => _bytes.AsSpan(0, _length.Value);

    public void Clear() => _length.Value = 0;

    public void Add(string text)
    {
        MakeRoom(Encoding.UTF8.GetMaxByteCount(text.Length));
        _length.Value += Encoding.UTF8.GetBytes(text, _bytes.AsSpan(_length.Value));
    }

    /// <summary>A line like "v 1.5 0 -2".</summary>
    public void AddVector(ReadOnlySpan<byte> keyword, Vector3 vector, long precision)
    {
        MakeRoom(LongestLine);
        Put(keyword);
        PutNumber(vector.X, precision);
        Put((byte)' ');
        PutNumber(vector.Y, precision);
        Put((byte)' ');
        PutNumber(vector.Z, precision);
        Put((byte)'\n');
    }

    public void AddVector(ReadOnlySpan<byte> keyword, Vector2 vector)
    {
        MakeRoom(LongestLine);
        Put(keyword);
        PutNumber(vector.X, TexCoordPrecision);
        Put((byte)' ');
        PutNumber(vector.Y, TexCoordPrecision);
        Put((byte)'\n');
    }

    /// <summary>A line "f vertex/texcoord/normal ..." for three corners of a mesh.</summary>
    /// <param name="firstVertex">The number in the file of the mesh's first vertex.</param>
    /// <param name="firstTexCoord">Likewise, or 0 for none.</param>
    /// <param name="firstNormal">Likewise, or 0 for none.</param>
    public void AddFace(int a, int b, int c, int firstVertex, int firstTexCoord, int firstNormal)
    {
        MakeRoom(LongestLine);
        Put((byte)'f');
        PutCorner(a, firstVertex, firstTexCoord, firstNormal);
        PutCorner(b, firstVertex, firstTexCoord, firstNormal);
        PutCorner(c, firstVertex, firstTexCoord, firstNormal);
        Put((byte)'\n');
    }

    private void PutCorner(int index, int firstVertex, int firstTexCoord, int firstNormal)
    {
        Put((byte)' ');
        PutWhole(firstVertex + index);
        if (firstTexCoord == 0 && firstNormal == 0)
            return;
        Put((byte)'/');
        if (firstTexCoord > 0)
            PutWhole(firstTexCoord + index);
        if (firstNormal == 0)
            return;
        Put((byte)'/');
        PutWhole(firstNormal + index);
    }

    /// <summary>A number without trailing zeros.</summary>
    /// <param name="precision">A power of ten (see <see cref="PositionPrecision"/>).</param>
    private void PutNumber(float value, long precision)
    {
        const float LargestFixedPoint = 1e9f;
        if (!(MathF.Abs(value) < LargestFixedPoint))   // huge or NaN
        {
            Utf8.TryWrite(_bytes.AsSpan(_length.Value), CultureInfo.InvariantCulture, $"{value}", out int written);
            _length.Value += written;
            return;
        }
        long fixedPoint = (long)Math.Round((double)value * precision);
        if (fixedPoint < 0)
        {
            Put((byte)'-');
            fixedPoint = -fixedPoint;
        }
        (long whole, long fraction) = Math.DivRem(fixedPoint, precision);
        PutWhole(whole);
        if (fraction == 0)
            return;
        Put((byte)'.');
        for (long digit = precision / 10; fraction > 0; digit /= 10)
        {
            Put((byte)('0' + fraction / digit));
            fraction %= digit;
        }
    }

    private void PutWhole(long number)
    {
        number.TryFormat(_bytes.AsSpan(_length.Value), out int written, default, CultureInfo.InvariantCulture);
        _length.Value += written;
    }

    private void Put(byte character) => _bytes[_length.Value++] = character;

    private void Put(ReadOnlySpan<byte> text)
    {
        text.CopyTo(_bytes.AsSpan(_length.Value));
        _length.Value += text.Length;
    }

    private void MakeRoom(int count)
    {
        if (_length.Value + count > _bytes.Length)
            Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, _length.Value + count));
    }
}
