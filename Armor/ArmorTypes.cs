using System.Numerics;

namespace SE2ShipExport;

/// <summary>One visible armor side, copied out of the game.</summary>
/// <param name="MeshKey">Which side mesh (key into the mesh source).</param>
/// <param name="Transform">Side mesh space to grid space (row vectors).</param>
/// <param name="Paint">The side's colour.</param>
/// <param name="MaterialKey">The tiling armor material (key into the material source), or "" for none.</param>
/// <param name="LockedUvs">The side uses its authored UVs (no projection, no tiling).</param>
public sealed record ArmorSide(string MeshKey, Matrix4x4 Transform, Paint Paint, string MaterialKey, bool LockedUvs);

/// <summary>A side mesh's full-detail geometry, in side space (metres).</summary>
public sealed record ArmorMeshData(Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, int[] Indices);

/// <summary>A tiling armor material (TilingArmorMaterialDefinition) with its instances' textures.</summary>
/// <param name="Tiles">
/// Row by row, which instance each tile of the pattern shows and how it is turned (0 none, 1 mirrored, 2 rotated,
/// 3 rotated and mirrored).
/// </param>
/// <param name="TileSizeX">Width of a tile in metres.</param>
public sealed record TilingMaterial(string Name, MaterialTextures[] Instances, (int Instance, int Transform)[] Tiles,
    int TilesX, int TilesY, float TileSizeX, float TileSizeY);
