using System.Numerics;
using System.Text.Json.Nodes;

namespace SE2ShipExport;

/// <summary>
/// A ship described as a glTF 2.0 scene, with the binary data it refers to:
/// - each distinct mesh once, placed by one node per block (instancing: repeated blocks cost nothing);
/// - vertices quantised (<see cref="PackedMesh"/>);
/// - PBR materials: base colour, per-pixel metal-roughness, normal and emissive maps; armor shares one greyscale
///   line texture per armor type with the paint as the colour factor;
/// - textures as <see cref="TextureStore"/> encoded them;
/// - a light per light block (KHR_lights_punctual).
/// </summary>
internal sealed class GltfScene
{
    private const string Quantization = "KHR_mesh_quantization", PunctualLights = "KHR_lights_punctual";

    // Numbers glTF took over from OpenGL.
    private const int VertexData = 34962, IndexData = 34963;
    private const int SignedByte = 5120, SignedShort = 5122, UnsignedShort = 5123, UnsignedInt = 5125, Float = 5126;
    private const int Linear = 9729, LinearMipmapLinear = 9987, Repeat = 10497;

    private const float DefaultRoughness = 0.7f;   // the same as in MaterialBuilder (178 of 255)
    private const float AlphaCutoff = 0.5f;
    private const int LongestMeshName = 60;

    /// <summary>How much of a spot's cone has full brightness. The game has no such setting.</summary>
    private const float InnerConeShare = 0.6f;

    private readonly ShipModel _model;
    private readonly bool _web;
    private readonly JsonArray _views = new(), _accessors = new(), _meshes = new(), _nodes = new(), _materials = new(),
        _textures = new(), _images = new(), _lights = new();
    private readonly JsonArray _shipParts = new();
    private readonly List<byte[]> _binary = [];

    // What has been written already, by key.
    private readonly Dictionary<string, Geometry?> _geometries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _meshIndices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _materialIndices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _textureIndices = new(StringComparer.Ordinal);

    /// <summary>A mesh's vertex data and index data, by accessor number.</summary>
    private sealed record Geometry(PackedMesh Mesh, int Positions, int? Normals, int? TexCoords, int[] PartIndices);

    /// <param name="web">The light file for phones: the lighter meshes and the small textures.</param>
    public GltfScene(ShipModel model, bool web)
    {
        _model = model;
        _web = web;
        foreach (Placement placement in model.Placements)
            AddPlacement(placement);
        foreach (ShipLight light in model.Lights)
            AddLight(light);
        _nodes.Add(new JsonObject { ["name"] = model.Name, ["children"] = _shipParts });
    }

    /// <summary>The binary chunk, piece by piece (each to be padded to 4 bytes): it can be bigger than one array.</summary>
    public IReadOnlyList<byte[]> Binary => _binary;
    public long BinarySize { get; private set; }
    public int MeshCount => _meshes.Count;
    public int NodeCount => _nodes.Count;
    public int ImageCount => _images.Count;
    public long ImageBytes { get; private set; }
    /// <summary>Triangles on screen: those of every copy.</summary>
    public int Triangles { get; private set; }

    /// <summary>The JSON chunk. Call once.</summary>
    public string ToJson()
    {
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "SE2ShipExport" },
            ["extensionsUsed"] = _lights.Count > 0 ? new JsonArray(Quantization, PunctualLights) : new JsonArray(Quantization),
        };
        if (_lights.Count > 0)
            json["extensions"] = new JsonObject { [PunctualLights] = new JsonObject { ["lights"] = _lights } };
        json["extensionsRequired"] = new JsonArray(Quantization);
        json["scene"] = 0;
        json["scenes"] = new JsonArray(new JsonObject { ["name"] = _model.Name, ["nodes"] = new JsonArray(_nodes.Count - 1) });
        json["nodes"] = _nodes;
        // glTF forbids empty arrays.
        if (_meshes.Count > 0)
            json["meshes"] = _meshes;
        if (_materials.Count > 0)
            json["materials"] = _materials;
        if (_textures.Count > 0)
        {
            json["textures"] = _textures;
            json["images"] = _images;
            json["samplers"] = new JsonArray(new JsonObject
            {
                ["magFilter"] = Linear, ["minFilter"] = LinearMipmapLinear, ["wrapS"] = Repeat, ["wrapT"] = Repeat,   // armor tiles
            });
        }
        json["accessors"] = _accessors;
        json["bufferViews"] = _views;
        json["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = BinarySize });
        return json.ToJsonString();
    }

    private void AddPlacement(Placement placement)
    {
        if (_model.MeshFor(placement.MeshKey, _web) is not { } mesh)
            return;
        Mesh fullMesh = _model.Meshes[placement.MeshKey];
        string geometryKey = (ReferenceEquals(mesh, fullMesh) ? "full:" : "web:") + placement.MeshKey;
        if (!_geometries.TryGetValue(geometryKey, out Geometry? geometry))
            _geometries[geometryKey] = geometry = PackedMesh.Of(mesh) is { } packed ? AddGeometry(packed) : null;
        if (geometry == null)
            return;

        string[] materials = MaterialsOf(placement, fullMesh, geometry.Mesh);
        string meshKey = geometryKey + "|" + string.Join("|", materials);
        if (!_meshIndices.TryGetValue(meshKey, out int meshIndex))
            _meshIndices[meshKey] = meshIndex = AddMesh(placement.MeshKey, geometry, materials);

        Matrix4x4 m = geometry.Mesh.Dequantize * placement.Transform;
        AddShipPart(new JsonObject
        {
            ["name"] = placement.Name,
            ["mesh"] = meshIndex,
            ["matrix"] = new JsonArray(
                m.M11, m.M12, m.M13, m.M14,
                m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34,
                m.M41, m.M42, m.M43, m.M44),
        });
        Triangles += geometry.Mesh.Parts.Sum(part => part.IndexCount) / 3;
    }

    private void AddShipPart(JsonObject node)
    {
        _shipParts.Add(_nodes.Count);
        _nodes.Add(node);
    }

    /// <summary>
    /// The output material of each part of the mesh shown. Matched by game material, not by position: the web mesh can
    /// have other parts than the full one, which the placement's materials belong to.
    /// </summary>
    private static string[] MaterialsOf(Placement placement, Mesh fullMesh, PackedMesh shown)
    {
        var byGameMaterial = new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyList<MeshPart> fullParts = fullMesh.EffectiveParts;
        for (int i = 0; i < fullParts.Count; i++)
            byGameMaterial.TryAdd(fullParts[i].MaterialKey, placement.PartMaterials?.ElementAtOrDefault(i) ?? "");
        string fallback = byGameMaterial.Values.FirstOrDefault() ?? "";
        return shown.Parts.Select(part => byGameMaterial.GetValueOrDefault(part.MaterialKey, fallback)).ToArray();
    }

    private Geometry AddGeometry(PackedMesh mesh)
    {
        // The smallest and largest position are the stored integers; loaders scale them like the data.
        int positions = AddAccessor(AddView(mesh.Positions, PackedMesh.PositionStride, VertexData), SignedShort, mesh.VertexCount, "VEC3",
            normalized: true, min: new JsonArray(mesh.Min[0], mesh.Min[1], mesh.Min[2]), max: new JsonArray(mesh.Max[0], mesh.Max[1], mesh.Max[2]));
        int? normals = mesh.Normals == null ? null
            : AddAccessor(AddView(mesh.Normals, PackedMesh.NormalStride, VertexData), SignedByte, mesh.VertexCount, "VEC3", normalized: true);
        int? texCoords = mesh.TexCoords == null ? null
            : AddAccessor(AddView(mesh.TexCoords, PackedMesh.TexCoordStride, VertexData), Float, mesh.VertexCount, "VEC2");
        int[] partIndices = mesh.Parts.Select(part => AddAccessor(AddView(part.IndexData, null, IndexData),
            mesh.HasShortIndices ? UnsignedShort : UnsignedInt, part.IndexCount, "SCALAR")).ToArray();
        return new Geometry(mesh, positions, normals, texCoords, partIndices);
    }

    /// <summary>A geometry with a material for each part. Copies in other colours share the geometry.</summary>
    private int AddMesh(string meshKey, Geometry geometry, string[] materials)
    {
        var primitives = new JsonArray();
        for (int part = 0; part < materials.Length; part++)
        {
            var attributes = new JsonObject { ["POSITION"] = geometry.Positions };
            if (geometry.Normals is { } normals)
                attributes["NORMAL"] = normals;
            if (geometry.TexCoords is { } texCoords)
                attributes["TEXCOORD_0"] = texCoords;
            var primitive = new JsonObject { ["attributes"] = attributes, ["indices"] = geometry.PartIndices[part] };
            if (MaterialIndex(materials[part]) is { } material)
                primitive["material"] = material;
            primitives.Add(primitive);
        }
        string name = meshKey.Split('|')[0];   // without the build-stage suffix
        return Append(_meshes, new JsonObject
        {
            ["name"] = name.Length > LongestMeshName ? name[^LongestMeshName..] : name, ["primitives"] = primitives,
        });
    }

    /// <summary>A light and the node that places it; a spot shines along the node's -Z.</summary>
    private void AddLight(ShipLight light)
    {
        var json = new JsonObject
        {
            ["name"] = light.Name,
            ["type"] = light.SpotAngle == null ? "point" : "spot",
            ["color"] = new JsonArray(Clamp01(light.Color.X), Clamp01(light.Color.Y), Clamp01(light.Color.Z)),
            ["intensity"] = light.Intensity,
        };
        if (light.Range > 0)
            json["range"] = light.Range;
        if (light.SpotAngle is { } angle)
            json["spot"] = new JsonObject { ["innerConeAngle"] = angle * InnerConeShare, ["outerConeAngle"] = angle };
        int index = Append(_lights, json);

        Quaternion rotation = RotationFromMinusZ(light.Direction);
        AddShipPart(new JsonObject
        {
            ["name"] = light.Name + "_light",
            ["translation"] = new JsonArray(light.Position.X, light.Position.Y, light.Position.Z),
            ["rotation"] = new JsonArray(rotation.X, rotation.Y, rotation.Z, rotation.W),
            ["extensions"] = new JsonObject { [PunctualLights] = new JsonObject { ["light"] = index } },
        });
    }

    /// <summary>A material's number, written on first use; null when the ship has no such material.</summary>
    private int? MaterialIndex(string name)
    {
        if (!_model.Materials.TryGetValue(name, out ObjMaterial? material))
            return null;
        if (_materialIndices.TryGetValue(name, out int index))
            return index;

        var surface = new JsonObject();
        string? colorTexture = material.GltfTexture ?? material.Texture;
        if (material.GltfColor is { } color)
            surface["baseColorFactor"] = new JsonArray(color.X, color.Y, color.Z, 1f);
        else if (colorTexture == null)
            surface["baseColorFactor"] = new JsonArray(ToLinear(material.Color.X), ToLinear(material.Color.Y), ToLinear(material.Color.Z), 1f);
        AddTexture(surface, "baseColorTexture", colorTexture);
        // Factors multiply the texture, so they are 1 where there is one.
        bool perPixel = AddTexture(surface, "metallicRoughnessTexture", material.MetalRoughTexture);
        surface["metallicFactor"] = perPixel ? 1f : material.Metallic ?? 0f;
        surface["roughnessFactor"] = perPixel ? 1f : material.Roughness ?? DefaultRoughness;

        var json = new JsonObject { ["name"] = name, ["pbrMetallicRoughness"] = surface, ["doubleSided"] = true };
        AddTexture(json, "normalTexture", material.NormalMap);
        if (AddTexture(json, "emissiveTexture", material.EmissiveTexture))
            json["emissiveFactor"] = new JsonArray(1f, 1f, 1f);
        if (material.Cutout)
        {
            json["alphaMode"] = "MASK";
            json["alphaCutoff"] = AlphaCutoff;
        }
        return _materialIndices[name] = Append(_materials, json);
    }

    /// <summary>Puts a texture into a slot of a material. False when there is none: the material goes without it.</summary>
    private bool AddTexture(JsonObject material, string slot, string? relativePath)
    {
        if (relativePath == null || TextureIndex(relativePath) is not { } index)
            return false;
        material[slot] = new JsonObject { ["index"] = index };
        return true;
    }

    private int? TextureIndex(string relativePath)
    {
        if (_textureIndices.TryGetValue(relativePath, out int index))
            return index;
        StoredTexture? stored = _model.Textures.Find(relativePath);
        if ((_web ? stored?.Web : stored?.Full) is not { } image)
            return null;
        int imageIndex = Append(_images, new JsonObject
        {
            ["name"] = Path.GetFileNameWithoutExtension(relativePath),
            ["bufferView"] = AddView(image.Bytes, stride: null, use: null),
            ["mimeType"] = image.MimeType,
        });
        ImageBytes += image.Bytes.Length;
        return _textureIndices[relativePath] = Append(_textures, new JsonObject { ["sampler"] = 0, ["source"] = imageIndex });
    }

    /// <summary>Adds data to the binary chunk.</summary>
    /// <param name="stride">Bytes per vertex, or null for other data.</param>
    /// <param name="use"><see cref="VertexData"/>, <see cref="IndexData"/> or null for images.</param>
    private int AddView(byte[] data, int? stride, int? use)
    {
        var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = BinarySize, ["byteLength"] = data.Length };
        if (stride != null)
            view["byteStride"] = stride;
        if (use != null)
            view["target"] = use;
        _binary.Add(data);
        BinarySize += Padded(data.Length);
        return Append(_views, view);
    }

    /// <summary>A size rounded up to a multiple of 4: everything in a .glb starts at one.</summary>
    public static long Padded(long size) => (size + 3) / 4 * 4;

    /// <summary>Describes what a view's bytes mean.</summary>
    private int AddAccessor(int view, int componentType, int count, string type, bool normalized = false,
        JsonArray? min = null, JsonArray? max = null)
    {
        var accessor = new JsonObject { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
        if (normalized)
            accessor["normalized"] = true;
        if (min != null)
            accessor["min"] = min;
        if (max != null)
            accessor["max"] = max;
        return Append(_accessors, accessor);
    }

    /// <summary>Adds an item and returns its number, which is how glTF refers to it.</summary>
    private static int Append(JsonArray array, JsonObject item)
    {
        array.Add(item);
        return array.Count - 1;
    }

    private static float ToLinear(float srgb) => Srgb.ToLinear(Clamp01(srgb));
    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    /// <summary>The rotation that turns glTF's light direction (-Z) to <paramref name="direction"/>.</summary>
    private static Quaternion RotationFromMinusZ(Vector3 direction)
    {
        const float Parallel = 0.99999f;
        Vector3 from = -Vector3.UnitZ, to = Vector3.Normalize(direction);
        float cosine = Vector3.Dot(from, to);
        if (cosine > Parallel)
            return Quaternion.Identity;
        if (cosine < -Parallel)
            return Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, to)), MathF.Acos(cosine)));
    }
}
