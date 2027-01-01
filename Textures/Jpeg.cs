using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SE2ShipExport;

/// <summary>
/// Minimal baseline JPEG encoder (JFIF, the standard's example tables, IJG quality scaling). It works through the image
/// in units of 8x8 or 16x16 pixels; each unit gives a few 8x8 blocks (brightness Y, then the colour differences Cb and
/// Cr), which are turned into frequencies, rounded and Huffman coded. Alpha is ignored. Plain C#, any thread.
/// </summary>
public static class Jpeg
{
    private const int BlockSize = 8, BlockLength = BlockSize * BlockSize;
    /// <summary>Pixels per row in a unit's buffer, whatever the unit's size.</summary>
    private const int UnitStride = 16;

    /// <summary>How a channel is mixed from a pixel: red, green and blue weights plus an offset.</summary>
    private readonly record struct ChannelMix(float Red, float Green, float Blue, float Offset);

    private static readonly ChannelMix Luma = new(0.299f, 0.587f, 0.114f, -128f);
    private static readonly ChannelMix ChromaBlue = new(-0.168736f, -0.331264f, 0.5f, 0f);
    private static readonly ChannelMix ChromaRed = new(0.5f, -0.418688f, -0.081312f, 0f);

    private static readonly HuffmanCode[] LumaDcCodes = CodesOf(JpegTables.LuminanceDcLengths, JpegTables.LuminanceDcSymbols);
    private static readonly HuffmanCode[] LumaAcCodes = CodesOf(JpegTables.LuminanceAcLengths, JpegTables.LuminanceAcSymbols);
    private static readonly HuffmanCode[] ChromaDcCodes = CodesOf(JpegTables.ChrominanceDcLengths, JpegTables.ChrominanceDcSymbols);
    private static readonly HuffmanCode[] ChromaAcCodes = CodesOf(JpegTables.ChrominanceAcLengths, JpegTables.ChrominanceAcSymbols);

    /// <param name="quality">1-100 (IJG scale).</param>
    /// <param name="subsample">Store the colour at half size (4:2:0): smaller, and fine for anything but data.</param>
    public static byte[] Encode(RgbaImage image, int quality = 85, bool subsample = true)
    {
        float[] lumaQuantization = ScaledToQuality(JpegTables.LuminanceQuantization, quality);
        float[] chromaQuantization = ScaledToQuality(JpegTables.ChrominanceQuantization, quality);
        var output = new MemoryStream();
        WriteHeaders(output, image, lumaQuantization, chromaQuantization, subsample);

        var bits = new BitWriter(output);
        var luma = new ChannelEncoder(bits, lumaQuantization, LumaDcCodes, LumaAcCodes);
        var chromaBlue = new ChannelEncoder(bits, chromaQuantization, ChromaDcCodes, ChromaAcCodes);
        var chromaRed = new ChannelEncoder(bits, chromaQuantization, ChromaDcCodes, ChromaAcCodes);
        int unitSize = subsample ? 2 * BlockSize : BlockSize;
        Span<uint> unit = stackalloc uint[UnitStride * UnitStride];
        Span<float> block = stackalloc float[BlockLength];
        for (int unitY = 0; unitY < image.Height; unitY += unitSize)
            for (int unitX = 0; unitX < image.Width; unitX += unitSize)
            {
                LoadUnit(image, unitX, unitY, unitSize, unit);
                for (int y = 0; y < unitSize; y += BlockSize)
                    for (int x = 0; x < unitSize; x += BlockSize)
                    {
                        LoadBlock(unit[(y * UnitStride + x)..], Luma, block);
                        luma.Encode(block);
                    }
                LoadChromaBlock(unit, ChromaBlue, subsample, block);
                chromaBlue.Encode(block);
                LoadChromaBlock(unit, ChromaRed, subsample, block);
                chromaRed.Encode(block);
            }
        bits.Flush();
        output.Write([0xFF, 0xD9]);   // end of image
        return output.ToArray();
    }

    /// <summary>Everything before the compressed pixels: sizes, quantisation tables and Huffman tables.</summary>
    private static void WriteHeaders(Stream output, RgbaImage image, float[] lumaQuantization, float[] chromaQuantization, bool subsample)
    {
        const byte LumaTables = 0x00, ChromaTables = 0x11;   // which DC (high half) and AC (low half) table a channel uses
        const byte FullSize = 0x11, DoubleSize = 0x22;       // samples per unit, across and down

        Write(0xFF, 0xD8);   // start of image

        Write(0xFF, 0xE0);   // APP0: a JFIF file, version 1.1, square pixels
        WriteWord(16);
        Write((byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0);
        WriteWord(1);
        WriteWord(1);
        Write(0, 0);

        Write(0xFF, 0xDB);   // DQT: quantisation tables
        WriteWord(2 + 2 * (1 + BlockLength));
        WriteQuantization(0, lumaQuantization);
        WriteQuantization(1, chromaQuantization);

        Write(0xFF, 0xC0);   // SOF0: baseline, 8 bits, three channels (number, size in the unit, quantisation table)
        WriteWord(17);
        Write(8);
        WriteWord(image.Height);
        WriteWord(image.Width);
        Write(3);
        Write(1, subsample ? DoubleSize : FullSize, 0);
        Write(2, FullSize, 1);
        Write(3, FullSize, 1);

        Write(0xFF, 0xC4);   // DHT: Huffman tables
        WriteWord(2 + 4 * (1 + 16) + JpegTables.LuminanceDcSymbols.Length + JpegTables.LuminanceAcSymbols.Length
            + JpegTables.ChrominanceDcSymbols.Length + JpegTables.ChrominanceAcSymbols.Length);
        WriteHuffman(0x00, JpegTables.LuminanceDcLengths, JpegTables.LuminanceDcSymbols);
        WriteHuffman(0x10, JpegTables.LuminanceAcLengths, JpegTables.LuminanceAcSymbols);
        WriteHuffman(0x01, JpegTables.ChrominanceDcLengths, JpegTables.ChrominanceDcSymbols);
        WriteHuffman(0x11, JpegTables.ChrominanceAcLengths, JpegTables.ChrominanceAcSymbols);

        Write(0xFF, 0xDA);   // SOS: the compressed pixels follow, all frequencies at once
        WriteWord(12);
        Write(3);
        Write(1, LumaTables, 2, ChromaTables, 3, ChromaTables);
        Write(0, 63, 0);

        void Write(params ReadOnlySpan<byte> bytes) => output.Write(bytes);
        void WriteWord(int value) => Write((byte)(value >> 8), (byte)value);
        void WriteQuantization(byte id, float[] table)
        {
            Write(id);
            foreach (int position in JpegTables.ZigZag)
                Write((byte)table[position]);
        }
        void WriteHuffman(byte id, byte[] lengths, byte[] symbols)
        {
            Write(id);
            Write(lengths);
            Write(symbols);
        }
    }

    /// <summary>Copies a unit's pixels out of the image. Past the right and bottom edges the last pixel is repeated.</summary>
    private static void LoadUnit(RgbaImage image, int unitX, int unitY, int unitSize, Span<uint> unit)
    {
        ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(image.Pixels);
        int inside = Math.Min(unitSize, image.Width - unitX);
        for (int y = 0; y < unitSize; y++)
        {
            ReadOnlySpan<uint> imageRow = pixels.Slice(Math.Min(image.Height - 1, unitY + y) * image.Width, image.Width);
            Span<uint> unitRow = unit.Slice(y * UnitStride, unitSize);
            imageRow.Slice(unitX, inside).CopyTo(unitRow);
            unitRow[inside..].Fill(imageRow[^1]);
        }
    }

    private static void LoadChromaBlock(ReadOnlySpan<uint> unit, ChannelMix channel, bool subsample, Span<float> block)
    {
        if (subsample)
            LoadHalvedBlock(unit, channel, block);
        else
            LoadBlock(unit, channel, block);
    }

    private static void LoadBlock(ReadOnlySpan<uint> unit, ChannelMix channel, Span<float> block)
    {
        for (int y = 0; y < BlockSize; y++)
            Mix(Vector256.Create(unit.Slice(y * UnitStride, BlockSize)), channel).CopyTo(block[(y * BlockSize)..]);
    }

    /// <summary>A block from twice the pixels across and down: each value is the average of 2x2 pixels.</summary>
    private static void LoadHalvedBlock(ReadOnlySpan<uint> unit, ChannelMix channel, Span<float> block)
    {
        for (int y = 0; y < BlockSize; y++)
        {
            Vector256<float> sum = Vector256<float>.Zero;
            for (int row = 2 * y; row < 2 * y + 2; row++)
            {
                // As 64-bit pairs, the low halves are the even pixels and the high halves the odd ones.
                Vector256<ulong> left = Vector256.Create(unit.Slice(row * UnitStride, BlockSize)).AsUInt64();
                Vector256<ulong> right = Vector256.Create(unit.Slice(row * UnitStride + BlockSize, BlockSize)).AsUInt64();
                sum = sum + Mix(Vector256.Narrow(left, right), channel) + Mix(Vector256.Narrow(left >> 32, right >> 32), channel);
            }
            (sum / 4f).CopyTo(block[(y * BlockSize)..]);
        }
    }

    /// <summary>One channel of eight pixels.</summary>
    private static Vector256<float> Mix(Vector256<uint> pixels, ChannelMix channel)
    {
        Vector256<uint> lowByte = Vector256.Create(0xFFu);
        return Vector256.ConvertToSingle((pixels & lowByte).AsInt32()) * channel.Red
            + Vector256.ConvertToSingle((pixels >> 8 & lowByte).AsInt32()) * channel.Green
            + Vector256.ConvertToSingle((pixels >> 16 & lowByte).AsInt32()) * channel.Blue
            + Vector256.Create(channel.Offset);
    }

    private static float[] ScaledToQuality(int[] table, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        int percent = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        return table.Select(step => (float)Math.Clamp((step * percent + 50) / 100, 1, 255)).ToArray();
    }

    private readonly record struct HuffmanCode(int Bits, int Length);

    /// <summary>The canonical Huffman codes of a table, by symbol.</summary>
    private static HuffmanCode[] CodesOf(byte[] lengths, byte[] symbols)
    {
        var codes = new HuffmanCode[256];
        int nextCode = 0, nextSymbol = 0;
        for (int length = 1; length <= lengths.Length; length++)
        {
            for (int i = 0; i < lengths[length - 1]; i++)
                codes[symbols[nextSymbol++]] = new HuffmanCode(nextCode++, length);
            nextCode <<= 1;
        }
        return codes;
    }

    /// <summary>Compresses the blocks of one channel. Each block's average is stored as the difference from the last one's.</summary>
    private sealed class ChannelEncoder(BitWriter bits, float[] quantization, HuffmanCode[] dcCodes, HuffmanCode[] acCodes)
    {
        private const int LongestRun = 16, SixteenZeros = 0xF0, EndOfBlock = 0x00;

        /// <summary>The cosine transform's weights by frequency and position: [frequency * 8 + position].</summary>
        private static readonly float[] Cosines = (
            from frequency in Enumerable.Range(0, BlockSize)
            from position in Enumerable.Range(0, BlockSize)
            select (float)(Math.Cos((2 * position + 1) * frequency * Math.PI / 16) * (frequency == 0 ? Math.Sqrt(0.125) : 0.5))).ToArray();

        /// <summary>The same weights as one vector per position, holding all eight frequencies.</summary>
        private static readonly Vector256<float>[] CosinesByPosition = Enumerable.Range(0, BlockSize)
            .Select(position => Vector256.Create(Enumerable.Range(0, BlockSize).Select(f => Cosines[f * BlockSize + position]).ToArray()))
            .ToArray();

        private int _previousAverage;

        public void Encode(ReadOnlySpan<float> block)
        {
            Span<int> coefficients = stackalloc int[BlockLength];
            Transform(block, coefficients);

            int average = coefficients[0];
            WriteValue(dcCodes, 0, average - _previousAverage);
            _previousAverage = average;

            int zeros = 0;
            for (int i = 1; i < BlockLength; i++)
            {
                int value = coefficients[JpegTables.ZigZag[i]];
                if (value == 0)
                {
                    zeros++;
                    continue;
                }
                for (; zeros >= LongestRun; zeros -= LongestRun)
                    bits.Write(acCodes[SixteenZeros]);
                WriteValue(acCodes, zeros, value);
                zeros = 0;
            }
            if (zeros > 0)
                bits.Write(acCodes[EndOfBlock]);
        }

        /// <summary>The block as rounded frequencies (a forward DCT over rows, then columns), eight at a time.</summary>
        private void Transform(ReadOnlySpan<float> block, Span<int> coefficients)
        {
            Span<Vector256<float>> rows = stackalloc Vector256<float>[BlockSize];
            for (int y = 0; y < BlockSize; y++)
            {
                Vector256<float> sum = Vector256<float>.Zero;
                for (int x = 0; x < BlockSize; x++)
                    sum += Vector256.Create(block[y * BlockSize + x]) * CosinesByPosition[x];
                rows[y] = sum;
            }
            for (int frequency = 0; frequency < BlockSize; frequency++)
            {
                int start = frequency * BlockSize;
                Vector256<float> sum = Vector256<float>.Zero;
                for (int y = 0; y < BlockSize; y++)
                    sum += rows[y] * Vector256.Create(Cosines[start + y]);
                Vector256<float> quantized = Vector256.Round(sum / Vector256.Create(quantization, start));
                Vector256.ConvertToInt32(quantized).CopyTo(coefficients[start..]);
            }
        }

        /// <summary>A Huffman symbol (the zeros skipped, and how many bits the value has), then the value's bits.</summary>
        private void WriteValue(HuffmanCode[] codes, int zeros, int value)
        {
            int size = 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));
            bits.Write(codes[(zeros << 4) | size]);
            if (size > 0)
                bits.Write(new HuffmanCode(value < 0 ? value - 1 + (1 << size) : value, size));
        }
    }

    private sealed class BitWriter(Stream output)
    {
        private readonly byte[] _bytes = new byte[8192];
        private int _byteCount, _pendingBits;
        private ulong _pending;

        /// <summary>Adds the low bits of a code (at most 16), highest first.</summary>
        public void Write(HuffmanCode code)
        {
            _pending = (_pending << code.Length) | (uint)(code.Bits & ((1 << code.Length) - 1));
            _pendingBits += code.Length;
            while (_pendingBits >= 8)
            {
                _pendingBits -= 8;
                byte next = (byte)(_pending >> _pendingBits);
                _bytes[_byteCount++] = next;
                if (next == 0xFF)
                    _bytes[_byteCount++] = 0;   // or a reader would take it for a marker
                if (_byteCount > _bytes.Length - 2)
                    Send();
            }
        }

        /// <summary>Fills the last byte with ones and sends everything.</summary>
        public void Flush()
        {
            if (_pendingBits > 0)
                Write(new HuffmanCode(0x7F, 8 - _pendingBits));
            Send();
        }

        private void Send()
        {
            output.Write(_bytes, 0, _byteCount);
            _byteCount = 0;
        }
    }
}
