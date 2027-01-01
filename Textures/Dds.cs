using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace SE2ShipExport;

/// <summary>
/// Reads one mip level of a DDS texture as RGBA8: BC1/3/4/5/7 (on the graphics card where possible, else with
/// BCnEncoder.NET) or plain RGBA8. Values come as stored: an sRGB texture gives sRGB bytes. Plain C#, any thread.
/// </summary>
public static class Dds
{
    private const int HeaderSize = 128, ExtendedHeaderSize = 148;
    private const int HeightOffset = 12, WidthOffset = 16, MipCountOffset = 28, FourCcOffset = 84, BitCountOffset = 88;

    /// <summary>Decodes BC7 while an export runs. Null or switched off: the CPU does.</summary>
    public static GpuDecoder? Gpu { get; set; }

    /// <summary>What a DDS header says.</summary>
    /// <param name="DataOffset">Where the pixels of the largest level start.</param>
    public sealed record Info(int Width, int Height, int MipCount, uint DxgiFormat, int DataOffset)
    {
        /// <summary>The block compression, or null for plain pixels and unknown formats.</summary>
        internal CompressionFormat? Compression => DxgiFormat switch
        {
            70 or 71 or 72 => CompressionFormat.Bc1,
            76 or 77 or 78 => CompressionFormat.Bc3,
            79 or 80 => CompressionFormat.Bc4,
            82 or 83 => CompressionFormat.Bc5,
            97 or 98 or 99 => CompressionFormat.Bc7,
            _ => null,
        };

        /// <summary>DXGI_FORMAT_R8G8B8A8_UNORM and its sRGB variant.</summary>
        internal bool IsPlainRgba => DxgiFormat is 28 or 29;

        internal bool IsSupported => IsPlainRgba || Compression != null;

        /// <summary>The largest level whose longer side is at most <paramref name="maxSize"/>, else the smallest there is.</summary>
        internal MipLevel LargestLevelWithin(int maxSize)
        {
            int width = Width, height = Height, index = 0;
            long offset = DataOffset;
            while (index < MipCount - 1 && Math.Max(width, height) > maxSize)
            {
                offset += LevelSize(width, height);
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
                index++;
            }
            return new MipLevel(index, width, height, offset, LevelSize(width, height));
        }

        private int LevelSize(int width, int height)
        {
            if (IsPlainRgba)
                return width * height * RgbaImage.BytesPerPixel;
            int bytesPerBlock = Compression is CompressionFormat.Bc1 or CompressionFormat.Bc4 ? 8 : 16;
            return Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * bytesPerBlock;
        }
    }

    /// <param name="Index">0 is the full size.</param>
    /// <param name="Offset">Where it starts in the file.</param>
    internal readonly record struct MipLevel(int Index, int Width, int Height, long Offset, int Size);

    /// <summary>The header of a DDS file, or null when it isn't one this reader understands.</summary>
    public static Info? ReadInfo(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderSize || !file.StartsWith("DDS "u8))
            return null;
        int height = BitConverter.ToInt32(file[HeightOffset..]);
        int width = BitConverter.ToInt32(file[WidthOffset..]);
        int mipCount = Math.Max(1, BitConverter.ToInt32(file[MipCountOffset..]));
        string fourCc = Encoding.ASCII.GetString(file.Slice(FourCcOffset, 4));
        if (fourCc == "DX10")
            return file.Length < ExtendedHeaderSize
                ? null
                : new Info(width, height, mipCount, BitConverter.ToUInt32(file[HeaderSize..]), ExtendedHeaderSize);

        uint? dxgiFormat = fourCc switch
        {
            "DXT1" => 71,
            "DXT5" => 77,
            "ATI1" or "BC4U" => 80,
            "ATI2" or "BC5U" => 83,
            _ => BitConverter.ToInt32(file[BitCountOffset..]) == 32 ? 28 : null,   // no FourCC: uncompressed 32-bit RGBA
        };
        return dxgiFormat is { } format ? new Info(width, height, mipCount, format, HeaderSize) : null;
    }

    /// <summary>
    /// The file without the mip levels above <paramref name="maxSize"/>, which hold nearly all of its bytes (a
    /// 4096 texture is 16 times a 1024 one). The whole file when it isn't understood or the stream can't skip.
    /// </summary>
    public static byte[] ReadSmall(Stream file, int maxSize)
    {
        var header = new byte[ExtendedHeaderSize];
        int headerLength = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (headerLength == header.Length && file.CanSeek && ReadInfo(header) is { IsSupported: true } info
            && info.LargestLevelWithin(maxSize) is { Index: > 0 } level)
        {
            headerLength = info.DataOffset;
            file.Position = level.Offset;
            BitConverter.TryWriteBytes(header.AsSpan(HeightOffset), level.Height);
            BitConverter.TryWriteBytes(header.AsSpan(WidthOffset), level.Width);
            BitConverter.TryWriteBytes(header.AsSpan(MipCountOffset), info.MipCount - level.Index);
        }
        // A cut-off file can end before the level it should hold.
        int remaining = file.CanSeek ? (int)Math.Max(0, file.Length - file.Position) : 0;
        using var small = new MemoryStream(headerLength + remaining);
        small.Write(header, 0, headerLength);
        file.CopyTo(small);
        return small.ToArray();
    }

    /// <summary>
    /// Decodes the largest mip level no bigger than <paramref name="maxSize"/> on its longer side. Null for
    /// unsupported formats and cut-off files.
    /// </summary>
    public static RgbaImage? Decode(byte[] file, int maxSize)
    {
        if (ReadInfo(file) is not { IsSupported: true } info)
            return null;
        MipLevel level = info.LargestLevelWithin(maxSize);
        if (level.Offset + level.Size > file.Length)
            return null;
        ReadOnlySpan<byte> data = file.AsSpan((int)level.Offset, level.Size);
        byte[] pixels = info.Compression is { } compression
            ? Decompress(data, level.Width, level.Height, compression)
            : data.ToArray();
        return new RgbaImage(level.Width, level.Height, pixels);
    }

    private static byte[] Decompress(ReadOnlySpan<byte> blocks, int width, int height, CompressionFormat compression)
    {
        if (compression == CompressionFormat.Bc7 && Gpu?.Decode(blocks, width, height) is { } decoded)
            return decoded;
        ColorRgba32[] colors = new BcDecoder().DecodeRaw(blocks.ToArray(), width, height, compression);
        var pixels = new byte[width * height * RgbaImage.BytesPerPixel];
        for (int i = 0; i < colors.Length; i++)
        {
            int at = i * RgbaImage.BytesPerPixel;
            pixels[at] = colors[i].r;
            pixels[at + 1] = colors[i].g;
            pixels[at + 2] = colors[i].b;
            pixels[at + 3] = colors[i].a;
        }
        return pixels;
    }
}
