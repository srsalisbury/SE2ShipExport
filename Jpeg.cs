namespace SE2ShipExport;

/// <summary>
/// Minimal baseline JPEG encoder (JFIF, Huffman tables and quantisation tables from the standard's Annex K,
/// IJG quality scaling). Colour textures use 4:2:0 chroma subsampling; normal maps use 4:4:4 so their x / y
/// stay sharp. Alpha is ignored: transparent textures stay PNG. Plain C#, any thread.
/// </summary>
public static class Jpeg
{
    /// <param name="rgba">RGBA8 pixels, rows top to bottom.</param>
    /// <param name="quality">1-100 (IJG scale).</param>
    /// <param name="subsample">4:2:0 chroma (smaller) instead of 4:4:4.</param>
    public static byte[] Encode(int width, int height, byte[] rgba, int quality = 85, bool subsample = true)
    {
        var lumQ = Scale(LumQuant, quality);
        var chrQ = Scale(ChrQuant, quality);
        var output = new MemoryStream();
        void Bytes(params byte[] b) => output.Write(b);
        void Word(int v) => Bytes((byte)(v >> 8), (byte)v);

        Bytes(0xFF, 0xD8);                                                       // SOI
        Bytes(0xFF, 0xE0); Word(16);                                             // APP0 JFIF
        Bytes((byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0); Word(1); Word(1); Bytes(0, 0);
        Bytes(0xFF, 0xDB); Word(2 + 2 * 65);                                     // DQT
        Bytes(0); foreach (int z in ZigZag) Bytes((byte)lumQ[z]);
        Bytes(1); foreach (int z in ZigZag) Bytes((byte)chrQ[z]);
        Bytes(0xFF, 0xC0); Word(17); Bytes(8); Word(height); Word(width); Bytes(3);   // SOF0
        Bytes(1, (byte)(subsample ? 0x22 : 0x11), 0, 2, 0x11, 1, 3, 0x11, 1);
        Bytes(0xFF, 0xC4);                                                       // DHT
        Word(2 + 4 * 17 + DcLumVals.Length + AcLumVals.Length + DcChrVals.Length + AcChrVals.Length);
        Table(0x00, DcLumBits, DcLumVals); Table(0x10, AcLumBits, AcLumVals);
        Table(0x01, DcChrBits, DcChrVals); Table(0x11, AcChrBits, AcChrVals);
        void Table(byte id, byte[] bits, byte[] vals) { Bytes(id); Bytes(bits); Bytes(vals); }
        Bytes(0xFF, 0xDA); Word(12); Bytes(3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0);   // SOS

        var bits = new BitWriter(output);
        var dcLum = Codes(DcLumBits, DcLumVals); var acLum = Codes(AcLumBits, AcLumVals);
        var dcChr = Codes(DcChrBits, DcChrVals); var acChr = Codes(AcChrBits, AcChrVals);
        int prevY = 0, prevCb = 0, prevCr = 0;
        var block = new float[64];
        int mcu = subsample ? 16 : 8;
        for (int my = 0; my < height; my += mcu)
            for (int mx = 0; mx < width; mx += mcu)
            {
                for (int by = 0; by < mcu; by += 8)
                    for (int bx = 0; bx < mcu; bx += 8)
                    {
                        Fill(block, rgba, width, height, mx + bx, my + by, 1, 0);
                        prevY = EncodeBlock(bits, block, lumQ, prevY, dcLum, acLum);
                    }
                int step = subsample ? 2 : 1;
                Fill(block, rgba, width, height, mx, my, step, 1);
                prevCb = EncodeBlock(bits, block, chrQ, prevCb, dcChr, acChr);
                Fill(block, rgba, width, height, mx, my, step, 2);
                prevCr = EncodeBlock(bits, block, chrQ, prevCr, dcChr, acChr);
            }
        bits.Flush();
        Bytes(0xFF, 0xD9);                                                       // EOI
        return output.ToArray();
    }

    /// <summary>One 8x8 block of a channel (0 Y, 1 Cb, 2 Cr), level-shifted; step 2 averages 2x2 pixels.</summary>
    private static void Fill(float[] block, byte[] rgba, int w, int h, int x0, int y0, int step, int channel)
    {
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                float sum = 0;
                for (int dy = 0; dy < step; dy++)
                    for (int dx = 0; dx < step; dx++)
                    {
                        int px = Math.Min(w - 1, x0 + x * step + dx), py = Math.Min(h - 1, y0 + y * step + dy);
                        int o = (py * w + px) * 4;
                        float r = rgba[o], g = rgba[o + 1], b = rgba[o + 2];
                        sum += channel switch
                        {
                            0 => 0.299f * r + 0.587f * g + 0.114f * b - 128f,
                            1 => -0.168736f * r - 0.331264f * g + 0.5f * b,
                            _ => 0.5f * r - 0.418688f * g - 0.081312f * b,
                        };
                    }
                block[y * 8 + x] = sum / (step * step);
            }
    }

    private static readonly float[] Cos = MakeCos();

    private static float[] MakeCos()
    {
        var c = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                c[u * 8 + x] = (float)(Math.Cos((2 * x + 1) * u * Math.PI / 16) * (u == 0 ? Math.Sqrt(0.125) : 0.5));
        return c;
    }

    /// <summary>Forward DCT, quantisation, then Huffman coding of one block. Returns its DC value.</summary>
    private static int EncodeBlock(BitWriter bits, float[] block, int[] q, int prevDc,
        (int Code, int Length)[] dc, (int Code, int Length)[] ac)
    {
        Span<float> tmp = stackalloc float[64];
        for (int y = 0; y < 8; y++)
            for (int u = 0; u < 8; u++)
            {
                float s = 0;
                for (int x = 0; x < 8; x++) s += block[y * 8 + x] * Cos[u * 8 + x];
                tmp[y * 8 + u] = s;
            }
        Span<int> coef = stackalloc int[64];
        for (int v = 0; v < 8; v++)
            for (int u = 0; u < 8; u++)
            {
                float s = 0;
                for (int y = 0; y < 8; y++) s += tmp[y * 8 + u] * Cos[v * 8 + y];
                int i = v * 8 + u;
                coef[i] = (int)MathF.Round(s / q[i]);
            }

        int dcValue = coef[0];
        WriteValue(bits, dc, 0, dcValue - prevDc);
        int run = 0;
        for (int k = 1; k < 64; k++)
        {
            int c = coef[ZigZag[k]];
            if (c == 0) { run++; continue; }
            while (run >= 16) { bits.Write(ac[0xF0].Code, ac[0xF0].Length); run -= 16; }
            WriteValue(bits, ac, run, c);
            run = 0;
        }
        if (run > 0)
            bits.Write(ac[0x00].Code, ac[0x00].Length);   // end of block
        return dcValue;
    }

    /// <summary>Huffman symbol (run, size) followed by the value's bits.</summary>
    private static void WriteValue(BitWriter bits, (int Code, int Length)[] table, int run, int value)
    {
        int abs = Math.Abs(value), size = 0;
        while (abs > 0) { size++; abs >>= 1; }
        var (code, length) = table[(run << 4) | size];
        bits.Write(code, length);
        if (size > 0)
            bits.Write(value < 0 ? value - 1 + (1 << size) : value, size);
    }

    private sealed class BitWriter(Stream output)
    {
        private int _buffer, _count;

        public void Write(int code, int length)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                _buffer = (_buffer << 1) | ((code >> i) & 1);
                if (++_count == 8) Emit();
            }
        }

        public void Flush()
        {
            while (_count != 0) Write(1, 1);   // pad with ones
        }

        private void Emit()
        {
            output.WriteByte((byte)_buffer);
            if (_buffer == 0xFF) output.WriteByte(0);   // byte stuffing
            _buffer = 0;
            _count = 0;
        }
    }

    /// <summary>Canonical Huffman codes indexed by symbol.</summary>
    private static (int Code, int Length)[] Codes(byte[] bits, byte[] vals)
    {
        var table = new (int, int)[256];
        int code = 0, k = 0;
        for (int len = 1; len <= 16; len++)
        {
            for (int i = 0; i < bits[len - 1]; i++)
                table[vals[k++]] = (code++, len);
            code <<= 1;
        }
        return table;
    }

    private static int[] Scale(int[] table, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        int scale = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        return table.Select(v => Math.Clamp((v * scale + 50) / 100, 1, 255)).ToArray();
    }

    public static readonly int[] ZigZag =
    {
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21,
        28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61,
        54, 47, 55, 62, 63,
    };

    private static readonly int[] LumQuant =
    {
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62, 18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    };

    private static readonly int[] ChrQuant =
    {
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    };

    public static readonly byte[] DcLumBits = { 0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0 };
    public static readonly byte[] DcLumVals = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
    public static readonly byte[] DcChrBits = { 0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0 };
    public static readonly byte[] DcChrVals = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };

    public static readonly byte[] AcLumBits = { 0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d };
    public static readonly byte[] AcLumVals =
    {
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07, 0x22, 0x71,
        0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0, 0x24, 0x33, 0x62, 0x72,
        0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28, 0x29, 0x2a, 0x34, 0x35, 0x36, 0x37,
        0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59,
        0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83,
        0x84, 0x85, 0x86, 0x87, 0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3,
        0xa4, 0xa5, 0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
        0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8, 0xf9, 0xfa,
    };

    public static readonly byte[] AcChrBits = { 0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77 };
    public static readonly byte[] AcChrVals =
    {
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71, 0x13, 0x22,
        0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0, 0x15, 0x62, 0x72, 0xd1,
        0x0a, 0x16, 0x24, 0x34, 0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26, 0x27, 0x28, 0x29, 0x2a, 0x35, 0x36,
        0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58,
        0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a,
        0x82, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a,
        0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba,
        0xc2, 0xc3, 0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
        0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8, 0xf9, 0xfa,
    };
}
