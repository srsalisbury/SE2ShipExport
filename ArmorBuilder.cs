using System.Numerics;

namespace SE2ShipExport;

/// <summary>One visible armor side, copied out of the game.</summary>
/// <param name="MeshKey">Which side mesh (key into the mesh source).</param>
/// <param name="Transform">Side mesh space to grid space (row vectors).</param>
/// <param name="Paint">The side's colour as the game stores it (ColorHSV values).</param>
/// <param name="MaterialKey">The tiling armor material (key into the material source), or "" for none.</param>
/// <param name="LockedUvs">The side uses its authored UVs (no projection, no tiling).</param>
public sealed record ArmorSide(string MeshKey, Matrix4x4 Transform, Vector4 Paint, string MaterialKey, bool LockedUvs);

/// <summary>A side mesh's full-detail geometry, in side space (metres).</summary>
public sealed record ArmorMeshData(Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, int[] Indices);

/// <summary>A tiling armor material (TilingArmorMaterialDefinition) with its instances' textures.</summary>
/// <param name="Tiles">Per tile: material instance index and transform (0 none, 1 mirrored, 2 rotated, 3 rotated mirrored).</param>
public sealed record TilingMaterial(string Name, MaterialTextures[] Instances, (int Index, int Transform)[] Tiles,
    int TilesX, int TilesY, float TileSizeX, float TileSizeY);

/// <summary>
/// Turns the visible armor sides into meshes and textures the way the game's armor shaders draw them
/// (PBRArmorVertex.hlsl / PBRArmorPixel.hlsl):
/// - each side is placed by its integer transform;
/// - unlocked sides get UVs projected from their grid-space position (ComputeUVs), scaled by 1/TileSize;
/// - the look is "lines": the material's typical (median) surface, painted with the game's formula, with the
///   panel lines and rivets of its tile pattern (tile choice, half-pattern row offset, mirroring) baked into
///   one seamless texture covering a full repeat, plus its normal map; no grime, scratches or chips. The
///   projected UVs are divided by that repeat;
/// - locked sides (authored UVs) get the flat clean colour.
/// One mesh per (material, paint, locked), so the hull stays one object per look. Plain C#, background thread.
/// </summary>
public static class ArmorBuilder
{
    public sealed record Result(int Sides, int Groups, int Textures, int Triangles, int MissingSides);

    /// <summary>An unpainted texture ready for baking: colour-metal and extensions pixels, and its UV repeat.</summary>
    /// <remarks>Nr and Disp only when composed with detail; Nr is already flipped to match mirrored tiles.</remarks>
    internal sealed record Composed(byte[] Cm, byte[]? Ext, int W, int H, Vector2 Period, byte[]? Nr = null,
        byte[]? Disp = null);

    /// <summary>A "lines" look, ready to paint: flat colour, line shading in the AO channel, optional normal map.</summary>
    /// <param name="ShadeFile">The line shading alone (greyscale, sRGB-encoded linear factor), for glTF.</param>
    /// <param name="Surface">The clean surface (one pixel): painted, it gives the glTF colour factor.</param>
    private sealed record LinesLook(byte[] Cm, byte[] Ext, int W, int H, Vector2 Period, string? NormalFile,
        float Metallic, float? Roughness, string ShadeFile, CleanSurface Surface);

    /// <param name="pool">Writes the big textures in parallel; null writes them here.</param>
    /// <param name="progress">(groups done, groups).</param>
    public static Result Build(ShipModel model, IReadOnlyList<ArmorSide> sides, Func<string, ArmorMeshData?> meshes,
        Func<string, TilingMaterial?> materials, string folder, int textureSize, Action<string>? log = null,
        WorkerPool? pool = null, Action<int, int>? progress = null)
    {
        var linesCache = new Dictionary<string, LinesLook?>(StringComparer.Ordinal);
        var cleanCache = new Dictionary<string, CleanSurface?>(StringComparer.Ordinal);
        var meshCache = new Dictionary<string, ArmorMeshData?>(StringComparer.Ordinal);
        var materialCache = new Dictionary<string, TilingMaterial?>(StringComparer.Ordinal);
        ArmorMeshData? MeshOf(string k) => meshCache.TryGetValue(k, out var m) ? m : meshCache[k] = meshes(k);
        TilingMaterial? MaterialOf(string k) =>
            k.Length == 0 ? null : materialCache.TryGetValue(k, out var m) ? m : materialCache[k] = materials(k);

        string texFolder = Path.Combine(folder, "textures");
        var usedNames = new HashSet<string>(model.Materials.Keys, StringComparer.OrdinalIgnoreCase);
        int textures = 0, triangles = 0, groups = 0, missing = 0;

        var allGroups = sides.GroupBy(s => (s.MaterialKey, Paint: MaterialBuilder.PaintKey(s.Paint), s.LockedUvs)).ToList();
        int groupIndex = 0;
        foreach (var group in allGroups)
        {
            progress?.Invoke(groupIndex++, allGroups.Count);
            TilingMaterial? mat = MaterialOf(group.Key.MaterialKey);
            Vector4 paint = group.First().Paint;
            bool readable = mat != null && mat.Instances.Length > 0;

            string name = Unique(usedNames, $"Armor_{MaterialBuilder.Safe(mat?.Name ?? "default")}{(group.Key.LockedUvs ? "_locked" : "")}");
            Vector2 period = Vector2.One;
            ObjMaterial objMaterial = new(new Vector3(0.6f));
            LinesLook? look = null;
            if (readable && !group.Key.LockedUvs && !linesCache.TryGetValue(group.Key.MaterialKey, out look))
                linesCache[group.Key.MaterialKey] = look = MakeLines(mat!, textureSize, texFolder, name, pool, ref textures);
            if (look != null)
            {
                // The line pattern with this paint baked in (OBJ); glTF uses the shared shade texture instead.
                period = look.Period;
                Directory.CreateDirectory(texFolder);
                WritePng(pool, Path.Combine(texFolder, name + ".png"), look.W, look.H, () => PaintBaker.Bake(look.Cm, look.Ext, paint));
                textures++;
                objMaterial = new ObjMaterial(Vector3.One, $"textures/{name}.png", false, look.Metallic, look.Roughness,
                    look.NormalFile)
                {
                    // glTF: the shared line texture times this paint's colour. The game multiplies AO in linear
                    // space after painting, so colour x shade is exactly the baked texture.
                    GltfTexture = look.ShadeFile, GltfColor = PaintedLinear(look.Surface, paint),
                };
            }
            else if (readable)
            {
                // Locked sides (authored UVs), or no line pattern: the flat clean colour.
                if (!cleanCache.TryGetValue(group.Key.MaterialKey, out CleanSurface? surface))
                    cleanCache[group.Key.MaterialKey] = surface = CleanSurfaceOf(mat!);
                if (surface != null)
                {
                    // A tiny texture rather than Kd: image colours are sRGB in every viewer, Kd isn't.
                    byte[] one = PaintBaker.Bake(surface.Cm, surface.Ext, paint);
                    byte[] tile = Enumerable.Range(0, 16).SelectMany(_ => new[] { one[0], one[1], one[2], (byte)255 }).ToArray();
                    Directory.CreateDirectory(texFolder);
                    Png.Write(Path.Combine(texFolder, name + ".png"), 4, 4, tile);
                    textures++;
                    objMaterial = new ObjMaterial(Vector3.One, $"textures/{name}.png", false, surface.Metallic, surface.Roughness);
                }
            }
            if (readable && objMaterial.Texture == null)
                log?.Invoke($"Export: armor material {mat!.Name} has no readable texture: grey");
            model.Materials[name] = objMaterial;

            // Geometry: every side placed in grid space, triangles unshared so each gets its face's projection.
            var positions = new List<Vector3>();
            var uvs = new List<Vector2>();
            var normals = new List<Vector3>();
            Vector2 tileSize = mat != null ? new Vector2(mat.TileSizeX, mat.TileSizeY) : new Vector2(7f);
            foreach (ArmorSide side in group)
            {
                if (MeshOf(side.MeshKey) is not { } mesh)
                {
                    missing++;
                    continue;
                }
                AppendSide(mesh, side, tileSize, period, positions, uvs, normals);
            }
            if (positions.Count == 0)
                continue;
            string meshKey = "armor:" + name;
            model.Meshes[meshKey] = new Mesh
            {
                Positions = positions.ToArray(), TexCoords = uvs.ToArray(), Normals = normals.ToArray(),
                Indices = Enumerable.Range(0, positions.Count).ToArray(),
            };
            model.Placements.Add(new Placement(name, meshKey, Matrix4x4.Identity, paint) { PartMaterials = [name] });
            triangles += positions.Count / 3;
            groups++;
        }
        pool?.WaitAll();
        progress?.Invoke(allGroups.Count, allGroups.Count);
        return new Result(sides.Count, groups, textures, triangles, missing);
    }

    /// <summary>Makes and writes a PNG on the pool (or here without one). The pixels must not change afterwards.</summary>
    private static void WritePng(WorkerPool? pool, string path, int w, int h, Func<byte[]> pixels)
    {
        if (pool != null) pool.Add(() => Png.Write(path, w, h, pixels()));
        else Png.Write(path, w, h, pixels());
    }

    /// <summary>Places one side and adds its triangles with the shader's UVs.</summary>
    public static void AppendSide(ArmorMeshData mesh, ArmorSide side, Vector2 tileSize, Vector2 period,
        List<Vector3> positions, List<Vector2> uvs, List<Vector3>? normals = null)
    {
        int[] idx = mesh.Indices;
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            int ia = idx[i], ib = idx[i + 1], ic = idx[i + 2];
            Vector3 a = Vector3.Transform(mesh.Positions[ia], side.Transform);
            Vector3 b = Vector3.Transform(mesh.Positions[ib], side.Transform);
            Vector3 c = Vector3.Transform(mesh.Positions[ic], side.Transform);
            // Face normal, signed to agree with the authored vertex normals (winding conventions aside).
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-12f)
                continue;
            n = Vector3.Normalize(n);
            Vector3 authored = Vector3.TransformNormal(mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic], side.Transform);
            if (Vector3.Dot(n, authored) < 0f)
                n = -n;
            for (int k = 0; k < 3; k++)
            {
                Vector3 p = k == 0 ? a : k == 1 ? b : c;
                int vi = k == 0 ? ia : k == 1 ? ib : ic;
                positions.Add(p);
                normals?.Add(n);
                uvs.Add(side.LockedUvs ? mesh.TexCoords[vi] : ProjectUv(p, n, tileSize) / period);
            }
        }
    }

    /// <summary>
    /// An armor vertex normal as the game packs it (VertexFormatHelper.PackNormal / Packing.hlsli UnpackNormal):
    /// low 16 bits = x (15 bits, 0..32767 for -1..1) with the sign of z in bit 15, high 16 bits = y.
    /// </summary>
    public static Vector3 UnpackNormal(uint packed)
    {
        uint px = packed & 0xFFFF, py = packed >> 16;
        float zSign = px > 32767 ? 1f : -1f;
        px &= 0x7FFF;
        float x = px / 32767f * 2f - 1f, y = py / 32767f * 2f - 1f;
        return new Vector3(x, y, zSign * MathF.Sqrt(Math.Clamp(1f - x * x - y * y, 0f, 1f)));
    }

    /// <summary>PBRArmorVertex.hlsl: ComputeUVs(position, HalfCellSize, normal) * (1 / TileSize) + 8.</summary>
    public static Vector2 ProjectUv(Vector3 position, Vector3 normal, Vector2 tileSize)
    {
        Vector3 n = normal / MathF.Max(MathF.Abs(normal.X), MathF.Max(MathF.Abs(normal.Y), MathF.Abs(normal.Z)));
        n *= Vector3.Abs(n);
        n = new Vector3(MathF.Round(n.X), MathF.Round(n.Y), MathF.Round(n.Z));
        n = Vector3.Normalize(n);
        Vector3 u;
        if (MathF.Abs(n.Y) < 1e-2f) u = Vector3.UnitY;
        else if (MathF.Abs(n.Z) < 1e-2f) u = Vector3.UnitZ;
        else if (MathF.Abs(n.X) < 1e-2f) u = Vector3.UnitX;
        else u = new Vector3(n.Y, n.Z, 0f);
        Vector3 v = Vector3.Normalize(Vector3.Cross(n, u));
        u = Vector3.Normalize(Vector3.Cross(n, v));
        var uv = new Vector2(Vector3.Dot(u, position), Vector3.Dot(v, position)) + new Vector2(HalfCellSize);
        return uv / tileSize + new Vector2(SectorSizeInMeters);
    }

    public const float HalfCellSize = 0.125f;
    private const float SectorSizeInMeters = 8f;

    /// <summary>
    /// Integer side transform (Packing.hlsli UnpackIntegerTransform + TransformFromTranslationAndAxes): rows
    /// right = cross(up, -forward), up, -forward, translation = offset in half cells.
    /// Directions in Base6Directions order: Forward, Backward, Left, Right, Up, Down.
    /// </summary>
    public static Matrix4x4 SideTransform(int forward, int up, Vector3 offsetHalfCells)
    {
        Vector3 f = Direction(forward), u = Direction(up);
        Vector3 r = Vector3.Cross(u, -f);
        Vector3 t = offsetHalfCells * HalfCellSize;
        return new Matrix4x4(r.X, r.Y, r.Z, 0f, u.X, u.Y, u.Z, 0f, -f.X, -f.Y, -f.Z, 0f, t.X, t.Y, t.Z, 1f);
    }

    public static Vector3 Direction(int d) => d switch
    {
        0 => new Vector3(0, 0, -1), 1 => new Vector3(0, 0, 1), 2 => new Vector3(-1, 0, 0),
        3 => new Vector3(1, 0, 0), 4 => new Vector3(0, 1, 0), _ => new Vector3(0, -1, 0),
    };

    /// <summary>Tile transforms (PBRArmorPixel.hlsl TILE_TRANSFORMS): none, mirrored, rotated, rotated mirrored.</summary>
    private static Vector2 TileScale(int transform) => (transform & 3) switch
    {
        0 => new Vector2(1, 1), 1 => new Vector2(-1, 1), 2 => new Vector2(-1, -1), _ => new Vector2(1, -1),
    };

    private sealed record Decoded(byte[] Cm, byte[]? Ext, int W, int H, byte[]? Nr = null, byte[]? Disp = null);

    /// <param name="detail">Also decode the normal-roughness and displacement textures.</param>
    private static Decoded? Decode(MaterialTextures tex, int maxSize, bool detail = false)
    {
        if (tex.ColorMetal == null || Dds.Decode(tex.ColorMetal, maxSize, out int w, out int h) is not { } cm)
            return null;
        byte[]? Other(byte[]? file) =>
            file != null && Dds.Decode(file, maxSize, out int ow, out int oh) is { } o
                ? ow == w && oh == h ? o : PaintBaker.Resize(o, ow, oh, w, h)
                : null;
        return new Decoded(cm, Other(tex.Extensions), w, h,
            detail ? Other(tex.NormalRoughness) : null, detail ? Other(tex.Displacement) : null);
    }

    /// <summary>How strongly the displacement grooves darken the colour (0 none, 1 groove depth as is).</summary>
    public const float LineStrength = 0.6f;

    /// <summary>
    /// The "lines" look of a tiling material: the clean surface colour everywhere, darkened along the panel lines
    /// and rivets. The lines come from the displacement map (grooves, no grime), or from the AO channel clamped to
    /// its typical value when there is no displacement map. The normal map is written once per material, as
    /// "&lt;name&gt;_normal.png" in OpenGL convention (green up), as glTF and three.js expect.
    /// </summary>
    private static LinesLook? MakeLines(TilingMaterial mat, int maxSize, string texFolder, string name, WorkerPool? pool,
        ref int textures)
    {
        if (CleanSurfaceOf(mat) is not { } surface || ComposePattern(mat, maxSize, detail: true) is not { } c)
            return null;
        int n = c.W * c.H;
        var cm = new byte[n * 4];
        var ext = new byte[n * 4];
        byte typicalAo = surface.Ext[0];

        byte typicalDisp = 0;
        if (c.Disp != null)
        {
            var hist = new long[256];
            for (int i = 0; i < n; i++) hist[c.Disp[i * 4]]++;
            long seen = 0;
            for (int v = 0; v < 256; v++)
                if ((seen += hist[v]) > n / 2) { typicalDisp = (byte)v; break; }
        }

        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            Buffer.BlockCopy(surface.Cm, 0, cm, o, 4);
            float shade;
            if (c.Disp != null && typicalDisp > 0)
                shade = 1f - LineStrength * (1f - MathF.Min(1f, c.Disp[o] / (float)typicalDisp));
            else
                shade = c.Ext != null && typicalAo > 0 ? MathF.Min(1f, c.Ext[o] / (float)typicalAo) : 1f;
            ext[o] = (byte)Math.Clamp(MathF.Round(typicalAo * shade), 0, 255);
            ext[o + 1] = 0;
            ext[o + 2] = surface.Ext[2];
            ext[o + 3] = surface.Ext[3];
        }

        Directory.CreateDirectory(texFolder);
        string? normalFile = null;
        if (c.Nr is { } nr)
        {
            normalFile = $"textures/{name}_normal.png";
            WritePng(pool, Path.Combine(texFolder, name + "_normal.png"), c.W, c.H, () =>
            {
                var nrm = new byte[n * 4];
                for (int i = 0; i < n; i++)
                {
                    int o = i * 4;
                    nrm[o] = nr[o];
                    nrm[o + 1] = (byte)(255 - nr[o + 1]);   // DirectX (green down) to OpenGL (green up)
                    nrm[o + 2] = nr[o + 2];
                    nrm[o + 3] = 255;
                }
                return nrm;
            });
            textures++;
        }
        string shadeFile = $"textures/{name}_shade.png";
        WritePng(pool, Path.Combine(texFolder, name + "_shade.png"), c.W, c.H, () =>
        {
            var shade = new byte[n * 4];
            for (int i = 0; i < n; i++)
            {
                int o = i * 4;
                shade[o] = shade[o + 1] = shade[o + 2] = PaintBaker.LinearToSrgbByte(ext[o] / 255f);
                shade[o + 3] = 255;
            }
            return shade;
        });
        textures++;
        return new LinesLook(cm, ext, c.W, c.H, c.Period, normalFile, surface.Metallic, surface.Roughness, shadeFile, surface);
    }

    /// <summary>The clean surface painted, without AO, as a linear colour (the glTF base colour factor).</summary>
    private static Vector3 PaintedLinear(CleanSurface surface, Vector4 paint)
    {
        byte[] ext = { 255, 0, surface.Ext[2], 255 };
        byte[] px = PaintBaker.Bake(surface.Cm, ext, paint);
        return new Vector3(PaintBaker.SrgbToLinear(px[0] / 255f), PaintBaker.SrgbToLinear(px[1] / 255f),
            PaintBaker.SrgbToLinear(px[2] / 255f));
    }

    /// <summary>A material's typical surface as one unpainted pixel (cm, ext) plus metalness and roughness.</summary>
    public sealed record CleanSurface(byte[] Cm, byte[] Ext, float Metallic, float? Roughness);

    /// <summary>
    /// The material's typical surface, ignoring panel lines, grime, scratches and chips: per-channel medians
    /// over the pixels of the majority kind (paintable, or bare where most of it is unpaintable), from all
    /// material instances. Medians, not means, so thin dark lines and small bright chips drop out.
    /// </summary>
    public static CleanSurface? CleanSurfaceOf(TilingMaterial mat, int sampleSize = 256)
    {
        var decoded = new List<(Decoded D, byte[]? Nr)>();
        foreach (MaterialTextures t in mat.Instances)
        {
            if (Decode(t, sampleSize) is not { } d)
                continue;
            byte[]? nr = null;
            if (t.NormalRoughness != null && Dds.Decode(t.NormalRoughness, sampleSize, out int nw, out int nh) is { } n)
                nr = nw == d.W && nh == d.H ? n : PaintBaker.Resize(n, nw, nh, d.W, d.H);
            decoded.Add((d, nr));
        }
        if (decoded.Count == 0)
            return null;

        // Majority kind: paintable (extensions blue >= 128) or not. No extensions: everything is "bare".
        long paintable = 0, total = 0;
        foreach (var (d, _) in decoded)
            for (int i = 0; i < d.W * d.H; i++, total++)
                if (d.Ext != null && d.Ext[i * 4 + 2] >= 128) paintable++;
        bool painted = paintable * 2 >= total;

        var hist = new long[7, 256];   // cm r, g, b, a; ext r (AO); nr a (roughness); ext a (opacity)
        bool anyNr = false;
        foreach (var (d, nr) in decoded)
            for (int i = 0; i < d.W * d.H; i++)
            {
                bool isPainted = d.Ext != null && d.Ext[i * 4 + 2] >= 128;
                if (isPainted != painted)
                    continue;
                for (int c = 0; c < 4; c++) hist[c, d.Cm[i * 4 + c]]++;
                hist[4, d.Ext?[i * 4] ?? 255]++;
                hist[6, d.Ext?[i * 4 + 3] ?? 255]++;
                if (nr != null) { hist[5, nr[i * 4 + 3]]++; anyNr = true; }
            }
        byte Median(int c)
        {
            long count = 0;
            for (int v = 0; v < 256; v++) count += hist[c, v];
            long half = count / 2, seen = 0;
            for (int v = 0; v < 256; v++)
                if ((seen += hist[c, v]) > half) return (byte)v;
            return 0;
        }
        byte[] cm = { Median(0), Median(1), Median(2), Median(3) };
        byte[] ext = { Median(4), 0, painted ? (byte)255 : (byte)0, Median(6) };
        return new CleanSurface(cm, ext, cm[3] / 255f, anyNr ? Median(5) / 255f : null);
    }

    /// <summary>
    /// One full repeat of the tile pattern, unpainted: TilesX by lcm(TilesY, 2) UV units (the row offset
    /// alternates every row). Each pixel follows PBRArmorPixel.hlsl: shift odd rows by 1/VToURatio, pick the
    /// tile from floor(uv) mod TilesCount, scale the UV by the tile's transform, sample that instance (wrapping).
    /// </summary>
    /// <remarks>
    /// With <paramref name="detail"/> the normal map and displacement are composed the same way; the normal's x / y
    /// are negated where a tile is mirrored along u / v, so the bumps keep pointing the right way.
    /// </remarks>
    internal static Composed? ComposePattern(TilingMaterial mat, int maxSize, bool detail = false)
    {
        int px = Math.Max(1, mat.TilesX), py = Lcm(Math.Max(1, mat.TilesY), 2);
        int unit = Math.Max(16, maxSize / Math.Max(px, py));
        var decoded = mat.Instances.Select(t => Decode(t, unit, detail)).ToArray();
        if (decoded.Length == 0 || decoded[0] is not { } first)
            return null;
        float vToU = (float)first.W / first.H;
        int uw = first.W, uh = first.H;
        int width = px * uw, height = py * uh;
        var cm = new byte[width * height * 4];
        var ext = new byte[width * height * 4];
        byte[]? nr = detail && decoded.Any(d => d?.Nr != null) ? new byte[width * height * 4] : null;
        byte[]? disp = detail && decoded.Any(d => d?.Disp != null) ? new byte[width * height * 4] : null;
        bool anyExt = false;
        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / uh;
            float rowShift = PositiveMod(MathF.Floor(v), 2) / vToU;
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / uw + rowShift;
                int tx = (int)PositiveMod(MathF.Floor(u), Math.Max(1, mat.TilesX));
                int ty = (int)PositiveMod(MathF.Floor(v), Math.Max(1, mat.TilesY));
                int tileIndex = tx + ty * Math.Max(1, mat.TilesX);
                (int index, int transform) = tileIndex < mat.Tiles.Length ? mat.Tiles[tileIndex] : (0, 0);
                Decoded d = (index >= 0 && index < decoded.Length ? decoded[index] : null) ?? first;
                Vector2 s = TileScale(transform);
                float su = Frac(u * s.X), sv = Frac(v * s.Y);
                int sx = Math.Min(d.W - 1, (int)(su * d.W)), sy = Math.Min(d.H - 1, (int)(sv * d.H));
                int src = (sy * d.W + sx) * 4, dst = (y * width + x) * 4;
                Buffer.BlockCopy(d.Cm, src, cm, dst, 4);
                if (d.Ext != null)
                {
                    Buffer.BlockCopy(d.Ext, src, ext, dst, 4);
                    anyExt = true;
                }
                else
                {
                    ext[dst] = 255; ext[dst + 3] = 255;   // no extensions: full AO and opacity, not paintable
                }
                if (nr != null)
                {
                    if (d.Nr != null)
                    {
                        nr[dst] = s.X < 0 ? (byte)(255 - d.Nr[src]) : d.Nr[src];
                        nr[dst + 1] = s.Y < 0 ? (byte)(255 - d.Nr[src + 1]) : d.Nr[src + 1];
                        nr[dst + 2] = d.Nr[src + 2];
                        nr[dst + 3] = d.Nr[src + 3];
                    }
                    else
                    {
                        nr[dst] = 128; nr[dst + 1] = 128; nr[dst + 2] = 255; nr[dst + 3] = 255;   // flat
                    }
                }
                if (disp != null)
                {
                    if (d.Disp != null) Buffer.BlockCopy(d.Disp, src, disp, dst, 4);
                    else disp[dst] = disp[dst + 1] = disp[dst + 2] = disp[dst + 3] = 128;
                }
            }
        }
        return new Composed(cm, anyExt ? ext : null, width, height, new Vector2(px, py), nr, disp);
    }

    private static float Frac(float x) => x - MathF.Floor(x);
    private static float PositiveMod(float x, float m) => x - m * MathF.Floor(x / m);
    private static int Lcm(int a, int b) => a / Gcd(a, b) * b;
    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    private static string Unique(HashSet<string> used, string name)
    {
        string candidate = name;
        for (int i = 2; !used.Add(candidate); i++)
            candidate = $"{name}_{i}";
        return candidate;
    }
}
