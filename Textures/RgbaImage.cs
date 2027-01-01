using System.Runtime.InteropServices;

namespace SE2ShipExport;

/// <summary>An image in memory: 8-bit RGBA pixels, 4 bytes each, rows from top to bottom.</summary>
public sealed record RgbaImage(int Width, int Height, byte[] Pixels)
{
    public const int BytesPerPixel = 4;

    /// <summary>A transparent black image, to be filled in.</summary>
    public RgbaImage(int width, int height) : this(width, height, new byte[width * height * BytesPerPixel]) { }

    public int PixelCount => Width * Height;

    /// <summary>The same pixels as one number each (0xAABBGGRR), to copy them whole.</summary>
    public Span<uint> WholePixels => MemoryMarshal.Cast<byte, uint>(Pixels);

    /// <summary>An image of one pixel: a colour that goes through the same code as a texture.</summary>
    public static RgbaImage SinglePixel(byte red, byte green, byte blue, byte alpha) => new(1, 1, [red, green, blue, alpha]);

    /// <summary>This one-pixel image stretched to any size.</summary>
    public RgbaImage FilledTo(int width, int height)
    {
        var filled = new RgbaImage(width, height);
        filled.WholePixels.Fill(WholePixels[0]);
        return filled;
    }

    /// <summary>
    /// The image at another size, by nearest neighbour; the image itself when it already fits. Some materials use a
    /// tiny (4x4) texture as a constant, which is stretched to the size of the colour texture.
    /// </summary>
    public RgbaImage ResizedTo(int width, int height)
    {
        if (width == Width && height == Height)
            return this;
        var resized = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            int sourceY = Math.Min(Height - 1, y * Height / height);
            for (int x = 0; x < width; x++)
            {
                int sourceX = Math.Min(Width - 1, x * Width / width);
                resized.WholePixels[y * width + x] = WholePixels[sourceY * Width + sourceX];
            }
        }
        return resized;
    }
}
