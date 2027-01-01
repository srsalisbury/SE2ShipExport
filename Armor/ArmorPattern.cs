using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// One full repeat of an armor material's tile pattern, unpainted, as one seamless image per texture. It follows
/// PBRArmorPixel.hlsl: every other row is shifted by 1/VToURatio tiles (half a tile where tiles are twice as wide
/// as high), and each tile shows one of the material's instances, mirrored or rotated.
/// </summary>
/// <param name="NormalRoughness">Null when no instance has one. The normals are flipped along with mirrored tiles.</param>
/// <param name="Displacement">Null when no instance has one.</param>
/// <param name="Period">How many tiles the images cover, across and down.</param>
internal sealed record ArmorPattern(RgbaImage ColorMetal, RgbaImage? Extensions, RgbaImage? NormalRoughness,
    RgbaImage? Displacement, Vector2 Period)
{
    private const int SmallestTile = 16;

    /// <summary>How many rows of an image one job on the pool works on.</summary>
    public const int RowsPerJob = 64;

    /// <summary>Composes the pattern, or null when the first instance has no readable texture.</summary>
    /// <param name="maxSize">Largest side of the result.</param>
    /// <param name="pool">Composes the rows in parallel. This method must not run on the pool itself.</param>
    public static ArmorPattern? Compose(TilingMaterial material, int maxSize, WorkerPool pool)
    {
        int tilesX = Math.Max(1, material.TilesX), tilesY = Math.Max(1, material.TilesY);
        int rows = tilesY % 2 == 0 ? tilesY : tilesY * 2;   // the shift alternates, so it repeats after an even number
        int tileSize = Math.Max(SmallestTile, maxSize / Math.Max(tilesX, rows));
        DecodedMaterial?[] instances = material.Instances
            .Select(textures => DecodedMaterial.From(textures, tileSize, withDisplacement: true)).ToArray();
        if (instances.Length == 0 || instances[0] is not { } first)
            return null;

        int tileWidth = first.ColorMetal.Width, tileHeight = first.ColorMetal.Height;
        int width = tilesX * tileWidth, height = rows * tileHeight;
        float vToU = (float)tileWidth / tileHeight;
        var pattern = new ArmorPattern(new RgbaImage(width, height),
            NewImageIfAny(instance => instance.Extensions), NewImageIfAny(instance => instance.NormalRoughness),
            NewImageIfAny(instance => instance.Displacement), new Vector2(tilesX, rows));

        pool.ForRanges(height, RowsPerJob, (firstRow, endRow) =>
        {
            for (int y = firstRow; y < endRow; y++)
                ComposeRow(y);
        });
        return pattern;

        RgbaImage? NewImageIfAny(Func<DecodedMaterial, RgbaImage?> texture) =>
            instances.Any(instance => instance != null && texture(instance) != null) ? new RgbaImage(width, height) : null;

        void ComposeRow(int y)
        {
            float v = (y + 0.5f) / tileHeight;
            float rowShift = PositiveModulo(MathF.Floor(v), 2) / vToU;
            int tileY = (int)PositiveModulo(MathF.Floor(v), tilesY);
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / tileWidth + rowShift;
                int tileX = (int)PositiveModulo(MathF.Floor(u), tilesX);
                int tile = tileX + tileY * tilesX;
                var (number, transform) = tile < material.Tiles.Length ? material.Tiles[tile] : (0, 0);
                DecodedMaterial instance = (number >= 0 && number < instances.Length ? instances[number] : null) ?? first;
                Vector2 flip = FlipOf(transform);
                pattern.CopyPixel(instance, Fraction(u * flip.X), Fraction(v * flip.Y), flip, y * width + x);
            }
        }
    }

    /// <summary>Which axes a tile transform turns over (PBRArmorPixel.hlsl TILE_TRANSFORMS), as a factor for its UVs.</summary>
    private static Vector2 FlipOf(int transform) => (transform & 3) switch
    {
        0 => new Vector2(1, 1),     // none
        1 => new Vector2(-1, 1),    // mirrored
        2 => new Vector2(-1, -1),   // rotated
        _ => new Vector2(1, -1),    // rotated and mirrored
    };

    /// <summary>Copies the pixel at (u, v) of an instance's textures to pixel number <paramref name="to"/>.</summary>
    private void CopyPixel(DecodedMaterial instance, float u, float v, Vector2 flip, int to)
    {
        RgbaImage source = instance.ColorMetal;
        int x = Math.Min(source.Width - 1, (int)(u * source.Width)), y = Math.Min(source.Height - 1, (int)(v * source.Height));
        int from = y * source.Width + x;

        ColorMetal.WholePixels[to] = source.WholePixels[from];
        CopyOrFill(instance.Extensions, Extensions, NoExtensions);
        CopyOrFill(instance.NormalRoughness, NormalRoughness, FlatNormal);
        CopyOrFill(instance.Displacement, Displacement, NoDisplacement);
        if (NormalRoughness != null && instance.NormalRoughness != null)
        {
            // Bumps of a mirrored tile must keep pointing the right way.
            int toByte = to * RgbaImage.BytesPerPixel;
            if (flip.X < 0)
                Invert(ref NormalRoughness.Pixels[toByte + NormalRoughnessChannel.NormalX]);
            if (flip.Y < 0)
                Invert(ref NormalRoughness.Pixels[toByte + NormalRoughnessChannel.NormalY]);
        }

        void CopyOrFill(RgbaImage? texture, RgbaImage? target, uint neutral)
        {
            if (target != null)
                target.WholePixels[to] = texture != null ? texture.WholePixels[from] : neutral;
        }
        static void Invert(ref byte component) => component = (byte)(255 - component);
    }

    // What a pixel gets from an instance that lacks a texture others have (0xAABBGGRR).
    private const uint NoExtensions = 0xFF0000FF;   // full light and opacity, not paintable
    private const uint FlatNormal = 0xFFFF8080;
    private const uint NoDisplacement = 0x80808080;

    private static float Fraction(float value) => value - MathF.Floor(value);
    private static float PositiveModulo(float value, float divisor) => value - divisor * MathF.Floor(value / divisor);
}
