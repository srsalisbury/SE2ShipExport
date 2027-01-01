using System.Numerics;

namespace SE2ShipExport;

/// <summary>Places armor sides in the grid and projects their texture coordinates, as PBRArmorVertex.hlsl does.</summary>
public static class ArmorGeometry
{
    private const float HalfCellSize = 0.125f, SectorSizeInMeters = 8f;

    /// <summary>
    /// A side's integer transform (Packing.hlsli UnpackIntegerTransform + TransformFromTranslationAndAxes) as a
    /// matrix with the rows right, up, backward and translation.
    /// </summary>
    /// <param name="forward">Direction, see <see cref="Direction"/>.</param>
    /// <param name="up">Direction, perpendicular to <paramref name="forward"/>.</param>
    public static Matrix4x4 SideTransform(int forward, int up, Vector3 offsetHalfCells)
    {
        Vector3 backAxis = -Direction(forward), upAxis = Direction(up);
        Vector3 rightAxis = Vector3.Cross(upAxis, backAxis);
        Vector3 position = offsetHalfCells * HalfCellSize;
        return new Matrix4x4(
            rightAxis.X, rightAxis.Y, rightAxis.Z, 0f,
            upAxis.X, upAxis.Y, upAxis.Z, 0f,
            backAxis.X, backAxis.Y, backAxis.Z, 0f,
            position.X, position.Y, position.Z, 1f);
    }

    /// <summary>A unit vector by its number in the game's Base6Directions.</summary>
    public static Vector3 Direction(int number) => number switch
    {
        0 => new Vector3(0, 0, -1),   // forward
        1 => new Vector3(0, 0, 1),    // backward
        2 => new Vector3(-1, 0, 0),   // left
        3 => new Vector3(1, 0, 0),    // right
        4 => new Vector3(0, 1, 0),    // up
        _ => new Vector3(0, -1, 0),   // down
    };

    /// <summary>PBRArmorVertex.hlsl: ComputeUVs(position, HalfCellSize, normal) * (1 / TileSize) + 8.</summary>
    public static Vector2 ProjectUv(Vector3 position, Vector3 normal, Vector2 tileSize)
    {
        // The normal snapped to the nearest of the axes and diagonals: the plane to project on.
        float largest = MathF.Max(MathF.Abs(normal.X), MathF.Max(MathF.Abs(normal.Y), MathF.Abs(normal.Z)));
        Vector3 plane = normal / largest;
        plane *= Vector3.Abs(plane);
        plane = Vector3.Normalize(new Vector3(MathF.Round(plane.X), MathF.Round(plane.Y), MathF.Round(plane.Z)));

        Vector3 alongPlane =
            MathF.Abs(plane.Y) < 1e-2f ? Vector3.UnitY
            : MathF.Abs(plane.Z) < 1e-2f ? Vector3.UnitZ
            : MathF.Abs(plane.X) < 1e-2f ? Vector3.UnitX
            : new Vector3(plane.Y, plane.Z, 0f);
        Vector3 vAxis = Vector3.Normalize(Vector3.Cross(plane, alongPlane));
        Vector3 uAxis = Vector3.Normalize(Vector3.Cross(plane, vAxis));
        var projected = new Vector2(Vector3.Dot(uAxis, position), Vector3.Dot(vAxis, position));
        return (projected + new Vector2(HalfCellSize)) / tileSize + new Vector2(SectorSizeInMeters);
    }

    private readonly record struct Corner(Vector3 Position, Vector3 Normal, Vector2 TexCoord);

    /// <summary>Several sides as one mesh in grid space. Corners of a side that are the same in every way are shared.</summary>
    /// <param name="tileSize">Size of a texture tile in metres.</param>
    /// <param name="period">How many tiles the texture covers, across and down.</param>
    public static Mesh Merge(IEnumerable<(ArmorSide Side, ArmorMeshData Mesh)> sides, Vector2 tileSize, Vector2 period)
    {
        var corners = new List<Corner>();
        var indices = new List<int>();
        var numberInSide = new Dictionary<Corner, int>();
        foreach (var (side, mesh) in sides)
        {
            numberInSide.Clear();
            foreach (Corner corner in CornersOf(side, mesh, tileSize, period))
            {
                if (!numberInSide.TryGetValue(corner, out int number))
                {
                    numberInSide[corner] = number = corners.Count;
                    corners.Add(corner);
                }
                indices.Add(number);
            }
        }
        return new Mesh
        {
            Positions = corners.Select(corner => corner.Position).ToArray(),
            Normals = corners.Select(corner => corner.Normal).ToArray(),
            TexCoords = corners.Select(corner => corner.TexCoord).ToArray(),
            Indices = indices.ToArray(),
        };
    }

    /// <summary>A placed side's triangles, three corners each. Every triangle is flat and has its own projection.</summary>
    private static IEnumerable<Corner> CornersOf(ArmorSide side, ArmorMeshData mesh, Vector2 tileSize, Vector2 period)
    {
        var vertices = new int[3];
        var positions = new Vector3[3];
        for (int first = 0; first + 2 < mesh.Indices.Length; first += 3)
        {
            Vector3 authoredNormal = Vector3.Zero;
            for (int i = 0; i < 3; i++)
            {
                vertices[i] = mesh.Indices[first + i];
                positions[i] = Vector3.Transform(mesh.Positions[vertices[i]], side.Transform);
                authoredNormal += mesh.Normals[vertices[i]];
            }
            Vector3 normal = Vector3.Cross(positions[1] - positions[0], positions[2] - positions[0]);
            if (normal.LengthSquared() < 1e-12f)
                continue;
            normal = Vector3.Normalize(normal);
            // Which side is out comes from the authored normals, not from the winding.
            if (Vector3.Dot(normal, Vector3.TransformNormal(authoredNormal, side.Transform)) < 0f)
                normal = -normal;

            for (int i = 0; i < 3; i++)
                yield return new Corner(positions[i], normal,
                    side.LockedUvs ? mesh.TexCoords[vertices[i]] : ProjectUv(positions[i], normal, tileSize) / period);
        }
    }
}
