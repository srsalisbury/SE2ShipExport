using System.IO.Compression;

namespace SE2ShipExport;

/// <summary>Minimal PNG writer: 8-bit RGBA or RGB, no filtering. Plain C#, any thread.</summary>
public static class Png
{
    /// <summary>Writes RGBA8 pixels (rows top to bottom). Drops the alpha channel when it is fully opaque.</summary>
    public static void Write(string path, int width, int height, byte[] rgba)
    {
        using var file = File.Create(path);
        Encode(file, width, height, rgba);
    }

    /// <summary>The PNG file's bytes (same encoding as <see cref="Write"/>).</summary>
    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        using var ms = new MemoryStream();
        Encode(ms, width, height, rgba);
        return ms.ToArray();
    }

    private static void Encode(Stream file, int width, int height, byte[] rgba)
    {
        bool alpha = false;
        for (int i = 3; i < rgba.Length; i += 4)
            if (rgba[i] != 255) { alpha = true; break; }
        int channels = alpha ? 4 : 3;

        file.Write(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });

        var ihdr = new byte[13];
        BigEndian(ihdr, 0, (uint)width);
        BigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8;                              // bit depth
        ihdr[9] = (byte)(alpha ? 6 : 2);          // colour type: RGBA or RGB
        Chunk(file, "IHDR", ihdr);

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + width * channels];
            for (int y = 0; y < height; y++)
            {
                row[0] = 0;                       // filter: none
                int src = y * width * 4;
                for (int x = 0, dst = 1; x < width; x++, src += 4)
                {
                    row[dst++] = rgba[src];
                    row[dst++] = rgba[src + 1];
                    row[dst++] = rgba[src + 2];
                    if (alpha) row[dst++] = rgba[src + 3];
                }
                z.Write(row);
            }
        }
        Chunk(file, "IDAT", compressed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    /// <summary>
    /// Reads an 8-bit RGB / RGBA / grey PNG (any filter, not interlaced) into RGBA8 pixels. Enough for this
    /// exporter's own files; null for anything else.
    /// </summary>
    public static byte[]? Read(byte[] png, out int width, out int height)
    {
        width = height = 0;
        if (png.Length < 33 || png[0] != 0x89 || png[1] != 'P')
            return null;
        static int Be(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        int w = Be(png, 16), h = Be(png, 20), depth = png[24], type = png[25], interlace = png[28];
        int ch = type switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (depth != 8 || ch == 0 || interlace != 0)
            return null;
        var idat = new MemoryStream();
        for (int o = 8; o + 8 <= png.Length;)
        {
            int len = Be(png, o);
            if (png[o + 4] == 'I' && png[o + 5] == 'D' && png[o + 6] == 'A' && png[o + 7] == 'T')
                idat.Write(png, o + 8, len);
            o += 12 + len;
        }
        idat.Position = 0;
        int stride = w * ch;
        var raw = new byte[(stride + 1) * h];
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int got = 0, n;
            while (got < raw.Length && (n = z.Read(raw, got, raw.Length - got)) > 0) got += n;
        }
        var cur = new byte[stride];
        var prev = new byte[stride];
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int filter = raw[y * (stride + 1)];
            Buffer.BlockCopy(raw, y * (stride + 1) + 1, cur, 0, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= ch ? cur[i - ch] : 0, b = prev[i], c = i >= ch ? prev[i - ch] : 0;
                int add = filter switch
                {
                    1 => a, 2 => b, 3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => 0,
                };
                cur[i] = (byte)(cur[i] + add);
            }
            for (int x = 0; x < w; x++)
            {
                int d = (y * w + x) * 4, s = x * ch;
                if (ch >= 3) { rgba[d] = cur[s]; rgba[d + 1] = cur[s + 1]; rgba[d + 2] = cur[s + 2]; }
                else rgba[d] = rgba[d + 1] = rgba[d + 2] = cur[s];
                rgba[d + 3] = ch == 4 ? cur[s + 3] : ch == 2 ? cur[s + 1] : (byte)255;
            }
            (cur, prev) = (prev, cur);
        }
        width = w;
        height = h;
        return rgba;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8];
        BigEndian(head, 0, (uint)data.Length);
        for (int i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        s.Write(head);
        s.Write(data);
        uint crc = Crc(head.AsSpan(4, 4), 0xFFFFFFFFu);
        crc = Crc(data, crc) ^ 0xFFFFFFFFu;
        var tail = new byte[4];
        BigEndian(tail, 0, crc);
        s.Write(tail);
    }

    private static void BigEndian(byte[] b, int at, uint v)
    {
        b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v;
    }

    private static readonly uint[] CrcTable = MakeTable();

    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
