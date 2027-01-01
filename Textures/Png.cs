using System.Buffers.Binary;
using System.IO.Compression;

namespace SE2ShipExport;

/// <summary>
/// Minimal PNG writer: 8-bit RGBA, or RGB when the image is fully opaque. Rows use the "sub" filter (each pixel minus
/// the one to its left), which suits textures and costs little. Plain C#, any thread.
/// </summary>
public static class Png
{
    private const byte ColorTypeRgb = 2, ColorTypeRgba = 6, SubFilter = 1;

    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static void Write(string path, RgbaImage image)
    {
        using var file = File.Create(path);
        Write(file, image, CompressionLevel.Fastest);
    }

    /// <summary>The bytes of the PNG file.</summary>
    public static byte[] Encode(RgbaImage image, CompressionLevel level = CompressionLevel.Fastest)
    {
        using var output = new MemoryStream();
        Write(output, image, level);
        return output.ToArray();
    }

    private static void Write(Stream output, RgbaImage image, CompressionLevel level)
    {
        bool hasAlpha = HasAlpha(image.Pixels);

        var header = new byte[13];   // the last three stay 0: deflate, adaptive filtering, not interlaced
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        header[8] = 8;   // bits per channel
        header[9] = hasAlpha ? ColorTypeRgba : ColorTypeRgb;

        output.Write(Signature);
        WriteChunk(output, "IHDR"u8, header);
        WriteChunk(output, "IDAT"u8, CompressRows(image, hasAlpha, level));
        WriteChunk(output, "IEND"u8, []);
    }

    private static bool HasAlpha(byte[] pixels)
    {
        for (int at = 3; at < pixels.Length; at += RgbaImage.BytesPerPixel)
            if (pixels[at] != 255)
                return true;
        return false;
    }

    private static byte[] CompressRows(RgbaImage image, bool hasAlpha, CompressionLevel level)
    {
        byte[] pixels = image.Pixels;
        int channels = hasAlpha ? 4 : 3;
        using var compressed = new MemoryStream();
        using (var deflate = new ZLibStream(compressed, level, leaveOpen: true))
        {
            var row = new byte[1 + image.Width * channels];
            row[0] = SubFilter;
            for (int y = 0; y < image.Height; y++)
            {
                int from = y * image.Width * RgbaImage.BytesPerPixel;
                byte red = 0, green = 0, blue = 0, alpha = 0;   // of the pixel to the left
                for (int to = 1; to < row.Length; to += channels, from += RgbaImage.BytesPerPixel)
                {
                    row[to] = (byte)(pixels[from] - red);
                    row[to + 1] = (byte)(pixels[from + 1] - green);
                    row[to + 2] = (byte)(pixels[from + 2] - blue);
                    (red, green, blue) = (pixels[from], pixels[from + 1], pixels[from + 2]);
                    if (hasAlpha)
                    {
                        row[to + 3] = (byte)(pixels[from + 3] - alpha);
                        alpha = pixels[from + 3];
                    }
                }
                deflate.Write(row);
            }
        }
        return compressed.ToArray();
    }

    /// <summary>Length, type, data, then a checksum of type and data.</summary>
    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        uint checksum = ~UpdateCrc(UpdateCrc(uint.MaxValue, type), data);
        BinaryPrimitives.WriteUInt32BigEndian(number, checksum);
        output.Write(number);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    /// <summary>CRC-32 as the PNG standard defines it (annex D), one entry per byte value.</summary>
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        uint entry = (uint)value;
        for (int bit = 0; bit < 8; bit++)
            entry = (entry & 1) != 0 ? 0xEDB88320u ^ (entry >> 1) : entry >> 1;
        return entry;
    }).ToArray();
}
