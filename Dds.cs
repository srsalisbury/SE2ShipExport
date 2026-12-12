using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace SE2ShipExport;

/// <summary>
/// Reads one mip level of a DDS texture and decodes it to RGBA8 (BC1/3/4/5/7 via BCnEncoder.NET, or plain
/// RGBA8). Values are returned as stored: an sRGB texture gives sRGB bytes. Plain C#, any thread.
/// </summary>
public static class Dds
{
    public sealed record Info(int Width, int Height, int MipCount, uint DxgiFormat, int DataOffset);

    /// <summary>Header of a DDS file, or null when it isn't one this reader understands.</summary>
    public static Info? ReadInfo(ReadOnlySpan<byte> file)
    {
        if (file.Length < 128 || file[0] != 'D' || file[1] != 'D' || file[2] != 'S' || file[3] != ' ')
            return null;
        int height = BitConverter.ToInt32(file[12..]);
        int width = BitConverter.ToInt32(file[16..]);
        int mips = Math.Max(1, BitConverter.ToInt32(file[28..]));
        string fourCc = System.Text.Encoding.ASCII.GetString(file.Slice(84, 4));
        uint format;
        int offset = 128;
        switch (fourCc)
        {
            case "DX10":
                if (file.Length < 148) return null;
                format = BitConverter.ToUInt32(file[128..]);
                offset = 148;
                break;
            case "DXT1": format = 71; break;
            case "DXT5": format = 77; break;
            case "ATI1": case "BC4U": format = 80; break;
            case "ATI2": case "BC5U": format = 83; break;
            default:
                // Uncompressed 32-bit RGBA (no FourCC): bit count 32 at offset 88.
                if (BitConverter.ToInt32(file[88..]) == 32) { format = 28; break; }
                return null;
        }
        return new Info(width, height, mips, format, offset);
    }

    /// <summary>
    /// Decodes the largest mip level no bigger than <paramref name="maxSize"/> on its longer side.
    /// Returns RGBA8 pixels (4 bytes each, rows top to bottom), or null for unsupported formats.
    /// </summary>
    public static byte[]? Decode(byte[] file, int maxSize, out int width, out int height)
    {
        width = height = 0;
        if (ReadInfo(file) is not { } info)
            return null;
        CompressionFormat? bc = Compression(info.DxgiFormat);
        bool raw = info.DxgiFormat is 28 or 29;
        if (bc == null && !raw)
            return null;

        int offset = info.DataOffset, w = info.Width, h = info.Height;
        for (int level = 0; level < info.MipCount; level++)
        {
            int size = LevelSize(info.DxgiFormat, w, h);
            bool last = level == info.MipCount - 1 || Math.Max(w, h) <= maxSize;
            if (last)
            {
                if (offset + size > file.Length)
                    return null;
                width = w;
                height = h;
                if (raw)
                    return file.AsSpan(offset, size).ToArray();
                ColorRgba32[] pixels = new BcDecoder().DecodeRaw(file.AsSpan(offset, size).ToArray(), w, h, bc!.Value);
                var rgba = new byte[w * h * 4];
                for (int i = 0; i < pixels.Length; i++)
                {
                    rgba[i * 4] = pixels[i].r;
                    rgba[i * 4 + 1] = pixels[i].g;
                    rgba[i * 4 + 2] = pixels[i].b;
                    rgba[i * 4 + 3] = pixels[i].a;
                }
                return rgba;
            }
            offset += size;
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        return null;
    }

    public static CompressionFormat? Compression(uint dxgi) => dxgi switch
    {
        70 or 71 or 72 => CompressionFormat.Bc1,
        76 or 77 or 78 => CompressionFormat.Bc3,
        79 or 80 => CompressionFormat.Bc4,
        82 or 83 => CompressionFormat.Bc5,
        97 or 98 or 99 => CompressionFormat.Bc7,
        _ => null,
    };

    /// <summary>Bytes of one mip level.</summary>
    public static int LevelSize(uint dxgi, int w, int h)
    {
        if (dxgi is 28 or 29)
            return w * h * 4;
        int blockBytes = dxgi is >= 70 and <= 72 or >= 79 and <= 81 ? 8 : 16;
        return Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * blockBytes;
    }
}
