using System.Buffers.Binary;
using System.IO.Compression;

namespace SE2ShipExport;

/// <summary>
/// Reads the PNGs the exporter writes, to check them: 8 bits per channel, grey, RGB or RGBA, any filter, not interlaced.
/// </summary>
internal static class PngReader
{
    private const int SignatureSize = 8, HeaderEnd = 33;

    public static RgbaImage Read(string path) =>
        Read(File.ReadAllBytes(path)) ?? throw new InvalidDataException($"{path} is not a PNG this reader knows");

    /// <summary>The image, or null for anything but the PNGs described above.</summary>
    public static RgbaImage? Read(byte[] file)
    {
        if (file.Length < HeaderEnd || file[0] != 0x89 || file[1] != 'P')
            return null;
        int width = BigEndian(file, 16), height = BigEndian(file, 20);
        int bitDepth = file[24], colorType = file[25], interlace = file[28];
        int channels = colorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (bitDepth != 8 || channels == 0 || interlace != 0)
            return null;

        int stride = width * channels;
        byte[] filtered = Inflate(file, (stride + 1) * height);   // each row starts with its filter's number
        byte[] row = new byte[stride], rowAbove = new byte[stride];
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            int start = y * (stride + 1);
            Unfilter(filtered[start], filtered.AsSpan(start + 1, stride), row, rowAbove, channels);
            for (int x = 0; x < width; x++)
                ToRgba(row.AsSpan(x * channels, channels), image.Pixels.AsSpan((y * width + x) * RgbaImage.BytesPerPixel));
            (row, rowAbove) = (rowAbove, row);
        }
        return image;
    }

    private static int BigEndian(byte[] bytes, int at) => BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at));

    /// <summary>The IDAT chunks put together and unpacked.</summary>
    private static byte[] Inflate(byte[] file, int size)
    {
        var packed = new MemoryStream();
        for (int at = SignatureSize; at + 8 <= file.Length;)
        {
            int length = BigEndian(file, at);   // then the chunk's name, its data and a checksum, 4 bytes each but the data
            if (file.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
                packed.Write(file, at + 8, length);
            at += 12 + length;
        }
        packed.Position = 0;
        var unpacked = new byte[size];
        using var zlib = new ZLibStream(packed, CompressionMode.Decompress);
        zlib.ReadAtLeast(unpacked, size, throwOnEndOfStream: false);
        return unpacked;
    }

    /// <summary>Adds the prediction back that the filter took off: from the pixel to the left, the one above, or both.</summary>
    private static void Unfilter(int filter, ReadOnlySpan<byte> filtered, byte[] row, byte[] rowAbove, int channels)
    {
        for (int i = 0; i < row.Length; i++)
        {
            int left = i >= channels ? row[i - channels] : 0, above = rowAbove[i], aboveLeft = i >= channels ? rowAbove[i - channels] : 0;
            int prediction = filter switch
            {
                1 => left,
                2 => above,
                3 => (left + above) / 2,
                4 => Paeth(left, above, aboveLeft),
                _ => 0,
            };
            row[i] = (byte)(filtered[i] + prediction);
        }
    }

    private static int Paeth(int left, int above, int aboveLeft)
    {
        int estimate = left + above - aboveLeft;
        int toLeft = Math.Abs(estimate - left), toAbove = Math.Abs(estimate - above), toAboveLeft = Math.Abs(estimate - aboveLeft);
        return toLeft <= toAbove && toLeft <= toAboveLeft ? left : toAbove <= toAboveLeft ? above : aboveLeft;
    }

    private static void ToRgba(ReadOnlySpan<byte> pixel, Span<byte> rgba)
    {
        bool isGrey = pixel.Length < 3, hasAlpha = pixel.Length is 2 or 4;
        rgba[0] = pixel[0];
        rgba[1] = pixel[isGrey ? 0 : 1];
        rgba[2] = pixel[isGrey ? 0 : 2];
        rgba[3] = hasAlpha ? pixel[^1] : (byte)255;
    }
}
