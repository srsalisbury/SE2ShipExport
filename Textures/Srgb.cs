namespace SE2ShipExport;

/// <summary>Conversions between sRGB and linear colour values (0-1), with lookup tables for whole images.</summary>
public static class Srgb
{
    public static float ToLinear(float srgb) =>
        srgb <= 0.04045f ? srgb / 12.92f : MathF.Pow((MathF.Abs(srgb) + 0.055f) / 1.055f, 2.4f);

    /// <summary>The linear value of an sRGB byte.</summary>
    public static float ToLinear(byte srgb) => LinearOfByte[srgb];

    /// <summary>The nearest sRGB byte to a linear value: exactly what the formula gives, several times faster.</summary>
    public static byte ByteFromLinear(float linear)
    {
        linear = Math.Clamp(linear, 0f, 1f);
        int value = FirstGuess[(int)(linear * (FirstGuess.Length - 1))];
        while (value < 255 && linear >= SmallestLinear[value + 1])
            value++;
        return (byte)value;
    }

    private static int ByteFromLinearByFormula(float linear)
    {
        float srgb = linear <= 0.0031308f ? linear * 12.92f : MathF.Pow(linear, 1f / 2.4f) * 1.055f - 0.055f;
        return Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
    }

    private static readonly float[] LinearOfByte = Enumerable.Range(0, 256).Select(value => ToLinear(value / 255f)).ToArray();

    /// <summary>For each sRGB byte, the smallest linear value that rounds to it.</summary>
    private static readonly float[] SmallestLinear = Enumerable.Range(0, 256).Select(FindSmallestLinear).ToArray();

    /// <summary>Where <see cref="ByteFromLinear"/> starts looking: the byte at every 4096th of the range.</summary>
    private static readonly byte[] FirstGuess =
        Enumerable.Range(0, 4097).Select(step => (byte)ByteFromLinearByFormula(step / 4096f)).ToArray();

    /// <summary>A binary search over the bits of the floats from 0 to 1, which sort in the same order as their values.</summary>
    private static float FindSmallestLinear(int srgbByte)
    {
        int low = 0, high = BitConverter.SingleToInt32Bits(1f);
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (ByteFromLinearByFormula(BitConverter.Int32BitsToSingle(middle)) >= srgbByte)
                high = middle;
            else
                low = middle + 1;
        }
        return BitConverter.Int32BitsToSingle(low);
    }
}
