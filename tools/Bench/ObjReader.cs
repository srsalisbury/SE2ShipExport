using System.Globalization;
using System.Numerics;

namespace SE2ShipExport.Bench;

/// <summary>Reads the .obj files the exporter writes, to check them.</summary>
internal static class ObjReader
{
    /// <summary>One corner of a triangle, with everything its face line refers to.</summary>
    public readonly record struct Corner(string Group, string Material, Vector3 Position, Vector2 TexCoord, Vector3 Normal);

    public static IEnumerable<Corner> Corners(string path)
    {
        List<Vector3> positions = [], normals = [];
        List<Vector2> texCoords = [];
        string group = "", material = "";
        foreach (string line in File.ReadLines(path))
        {
            string[] words = line.Split(' ');
            switch (words[0])
            {
                case "v": positions.Add(new Vector3(Number(words[1]), Number(words[2]), Number(words[3]))); break;
                case "vt": texCoords.Add(new Vector2(Number(words[1]), Number(words[2]))); break;
                case "vn": normals.Add(new Vector3(Number(words[1]), Number(words[2]), Number(words[3]))); break;
                case "g": group = words[1]; break;
                case "usemtl": material = words[1]; break;
                case "f":
                    foreach (string corner in words.Skip(1))
                    {
                        string[] indices = corner.Split('/');   // position/texcoord/normal, the last two optional
                        yield return new Corner(group, material,
                            Lookup(positions, indices, 0), Lookup(texCoords, indices, 1), Lookup(normals, indices, 2));
                    }
                    break;
            }
        }
    }

    private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    private static T? Lookup<T>(List<T> values, string[] indices, int place) =>
        place < indices.Length && indices[place] != "" ? values[int.Parse(indices[place]) - 1] : default;
}
