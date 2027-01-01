using System.Numerics;

namespace SE2ShipExport;

/// <summary>
/// One mesh as the exporter sees it: positions, optional normals and texture coordinates, triangles, and the
/// parts that say which material each range of triangles uses. Plain data, filled by Game\.
/// </summary>
public sealed class Mesh
{
    public required Vector3[] Positions { get; init; }
    public Vector3[]? Normals { get; init; }
    public Vector2[]? TexCoords { get; init; }
    /// <summary>Triangle list: three indices per triangle into Positions.</summary>
    public required int[] Indices { get; init; }
    /// <summary>Material ranges over <see cref="Indices"/>. Empty: the whole mesh is one part with no material.</summary>
    public List<MeshPart> Parts { get; init; } = new();

    /// <summary>The parts to write: <see cref="Parts"/>, or one part covering everything.</summary>
    public IReadOnlyList<MeshPart> EffectiveParts =>
        Parts.Count > 0 ? Parts : new[] { new MeshPart(0, Indices.Length, "") };

    /// <summary>The mesh as the .glb files store it, once asked for (<see cref="PackedMesh.Of"/>).</summary>
    internal PackedMesh.Outcome? Packed;
}

/// <summary>A range of a mesh's indices drawn with one material.</summary>
/// <param name="Start">First index (into <see cref="Mesh.Indices"/>).</param>
/// <param name="Count">Number of indices (three per triangle).</param>
/// <param name="MaterialKey">The game material (its Guid as text), or "" when unknown.</param>
/// <param name="Name">The model's id for the part (build stages hide or recolour parts by it), or null.</param>
public sealed record MeshPart(int Start, int Count, string MaterialKey, string? Name = null);

/// <summary>A light (glTF KHR_lights_punctual): ship space, linear colour, candela, metres; a spot when SpotAngle is set.</summary>
/// <param name="SpotAngle">Outer cone half-angle in radians, or null for a point light.</param>
public sealed record ShipLight(string Name, Vector3 Position, Vector3 Direction, Vector3 Color, float Intensity, float Range,
    float? SpotAngle);

/// <summary>One placed copy of a mesh in the ship: which mesh, where (ship space), and its paint.</summary>
/// <param name="Name">Group name in the file (the block's name).</param>
/// <param name="MeshKey">Key into <see cref="ShipModel.Meshes"/>.</param>
/// <param name="Transform">Mesh space to ship space (row-vector convention: v' = v * M).</param>
/// <param name="Paint">The block's paint, or null for none.</param>
public sealed record Placement(string Name, string MeshKey, Matrix4x4 Transform, Paint? Paint)
{
    /// <summary>Output material name per mesh part (same order as the mesh's EffectiveParts). Null: "default".</summary>
    public string[]? PartMaterials { get; set; }
}

/// <summary>
/// A material in the .mtl: a colour, or a texture (path relative to the .obj), optionally with PBR metallic and
/// roughness factors (0-1, written as the MTL PBR extension Pm / Pr).
/// </summary>
public sealed record ObjMaterial(Vector3 Color, string? Texture = null, bool Cutout = false, float? Metallic = null,
    float? Roughness = null, string? NormalMap = null)
{
    /// <summary>glTF metallic-roughness texture (G = roughness, B = metalness), per pixel. Null: the factors.</summary>
    public string? MetalRoughTexture { get; init; }

    /// <summary>Glow texture (screens, lights): emitted colour, black where nothing glows.</summary>
    public string? EmissiveTexture { get; init; }

    /// <summary>
    /// glTF only: use this texture times <see cref="GltfColor"/> (linear) instead of <see cref="Texture"/>. Armor
    /// uses it to share one greyscale line texture across all paints (the paint becomes the colour factor).
    /// </summary>
    public string? GltfTexture { get; init; }

    public Vector3? GltfColor { get; init; }

    /// <summary>
    /// Every texture slot, in a fixed order (null where unused). A new one must be added here, or
    /// <see cref="TextureDedupe"/> merges materials that differ only in it.
    /// </summary>
    public string?[] TextureSlots => [Texture, NormalMap, MetalRoughTexture, EmissiveTexture, GltfTexture];
}

/// <summary>A whole ship ready to write: distinct meshes, where each copy goes, and the materials used.</summary>
public sealed class ShipModel
{
    public required string Name { get; init; }
    public Dictionary<string, Mesh> Meshes { get; } = new(StringComparer.Ordinal);
    /// <summary>Lighter versions of <see cref="Meshes"/> (the game's LOD1) for the web file; missing: use the full one.</summary>
    public Dictionary<string, Mesh> WebMeshes { get; } = new(StringComparer.Ordinal);
    public List<Placement> Placements { get; } = new();
    public Dictionary<string, ObjMaterial> Materials { get; } = new(StringComparer.Ordinal);
    public TextureStore Textures { get; } = new();
    /// <summary>The ship's lights (light blocks that are on), ship space.</summary>
    public List<ShipLight> Lights { get; } = new();

    /// <summary>The mesh a file shows for a mesh key, or null when there is nothing to draw.</summary>
    /// <param name="web">The lighter version, where there is one.</param>
    public Mesh? MeshFor(string meshKey, bool web)
    {
        if (!Meshes.TryGetValue(meshKey, out Mesh? full) || full.Indices.Length == 0)
            return null;
        return web ? WebMeshes.GetValueOrDefault(meshKey, full) : full;
    }

    /// <summary>Moves every placement by <paramref name="frame"/> (row vectors: applied after each placement's own transform).</summary>
    public void Reorient(Matrix4x4 frame)
    {
        if (frame.IsIdentity)
            return;
        for (int i = 0; i < Placements.Count; i++)
            Placements[i] = Placements[i] with { Transform = Placements[i].Transform * frame };
        for (int i = 0; i < Lights.Count; i++)
            Lights[i] = Lights[i] with
            {
                Position = Vector3.Transform(Lights[i].Position, frame),
                Direction = Vector3.Normalize(Vector3.TransformNormal(Lights[i].Direction, frame)),
            };
    }

    /// <summary>
    /// The rotation that turns a ship whose cockpit looks along <paramref name="forward"/> with <paramref name="up"/>
    /// up into glTF's convention: front +Z, up +Y (so +X is the ship's left).
    /// </summary>
    public static Matrix4x4 FrameFromCockpit(Vector3 forward, Vector3 up)
    {
        Vector3 f = Vector3.Normalize(forward);
        Vector3 x = Vector3.Normalize(Vector3.Cross(up, f));
        Vector3 u = Vector3.Cross(f, x);
        return new Matrix4x4(x.X, u.X, f.X, 0, x.Y, u.Y, f.Y, 0, x.Z, u.Z, f.Z, 0, 0, 0, 0, 1);
    }
}
