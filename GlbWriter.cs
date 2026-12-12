using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace SE2ShipExport;

/// <summary>
/// Writes a ship as binary glTF 2.0 (.glb), the web / mobile format (three.js, model-viewer, Blender, phones):
/// - each distinct mesh once, placed by one node per block (instancing: repeated blocks cost nothing);
/// - vertices welded and quantised (KHR_mesh_quantization: 16-bit positions, 8-bit normals, float UVs);
/// - PBR materials: base colour, per-pixel metal-roughness, normal and emissive maps; armor shares one greyscale
///   line texture per armor type with the paint as the colour factor;
/// - textures re-encoded from the export's PNGs: JPEG where opaque (colour 4:2:0, data maps 4:4:4), PNG where
///   the alpha matters, scaled down to the size asked for.
/// Plain C#, background thread. Reads the textures from the export folder.
/// </summary>
public static class GlbWriter
{
    public sealed record Options(bool Web, int MaxTextureSize, int ArmorTextureSize, int Quality = 85);

    public sealed record Result(long Bytes, int Meshes, int Nodes, int Triangles, int Images, long ImageBytes);

    /// <param name="pool">Encodes the textures in parallel; null encodes them here.</param>
    /// <param name="progress">(images encoded, images), from any thread; the rest of the file is quick.</param>
    public static Result Write(ShipModel model, string folder, string path, Options options, WorkerPool? pool = null,
        Action<int, int>? progress = null)
    {
        var w = new Builder(model, folder, options);
        w.EncodeTextures(pool, progress);
        w.Build();
        byte[] json = Encoding.UTF8.GetBytes(w.Json.ToJsonString());
        int jsonPad = (4 - json.Length % 4) % 4;
        byte[] bin = w.Bin.ToArray();
        int binPad = (4 - bin.Length % 4) % 4;
        long total = 12 + 8 + json.Length + jsonPad + 8 + bin.Length + binPad;
        using (var f = File.Create(path))
        using (var o = new BinaryWriter(f))
        {
            o.Write(0x46546C67u); o.Write(2u); o.Write((uint)total);                        // "glTF", version 2
            o.Write((uint)(json.Length + jsonPad)); o.Write(0x4E4F534Au); o.Write(json);    // JSON chunk
            for (int i = 0; i < jsonPad; i++) o.Write((byte)' ');
            o.Write((uint)(bin.Length + binPad)); o.Write(0x004E4942u); o.Write(bin);       // BIN chunk
            for (int i = 0; i < binPad; i++) o.Write((byte)0);
        }
        return new Result(total, w.MeshCount, w.NodeCount, w.Triangles, w.ImageCount, w.ImageBytes);
    }

    private sealed class Builder(ShipModel model, string folder, Options options)
    {
        public readonly JsonObject Json = new();
        public readonly MemoryStream Bin = new();
        public int MeshCount, NodeCount, Triangles, ImageCount;
        public long ImageBytes;

        private readonly JsonArray _views = new(), _accessors = new(), _meshes = new(), _nodes = new(),
            _materials = new(), _textures = new(), _images = new();
        private readonly Dictionary<string, int> _materialIndex = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Path, Slot Slot), int> _textureIndex = new();
        private readonly Dictionary<string, Geometry?> _geometry = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _meshIndex = new(StringComparer.Ordinal);

        private enum Slot { Color, Data, Emissive }

        /// <summary>An image ready for the buffer.</summary>
        private sealed record Encoded(byte[] Bytes, string Mime);

        private readonly Dictionary<(string Path, Slot Slot), Encoded?> _encoded = new();

        /// <summary>The image files a material uses, with how each is encoded.</summary>
        private static IEnumerable<(string File, Slot Slot)> TexturesOf(ObjMaterial m)
        {
            if ((m.GltfTexture ?? m.Texture) is { } color) yield return (color, Slot.Color);
            if (m.MetalRoughTexture != null) yield return (m.MetalRoughTexture, Slot.Data);
            if (m.NormalMap != null) yield return (m.NormalMap, Slot.Data);
            if (m.EmissiveTexture != null) yield return (m.EmissiveTexture, Slot.Emissive);
        }

        private static bool IsArmor(string material) => material.StartsWith("Armor_", StringComparison.Ordinal);

        /// <summary>
        /// Encodes every image the placed parts' materials use, in parallel (decoding, scaling and JPEG encoding
        /// are the slow part of the file). <see cref="Build"/> then only copies the bytes, in order.
        /// </summary>
        public void EncodeTextures(WorkerPool? pool, Action<int, int>? progress = null)
        {
            var wanted = new Dictionary<(string, Slot), bool>();
            foreach (string name in model.Placements.SelectMany(p => p.PartMaterials ?? []).Distinct())
                if (model.Materials.TryGetValue(name, out ObjMaterial? m))
                    foreach (var t in TexturesOf(m))
                        wanted[t] = wanted.GetValueOrDefault(t) || IsArmor(name);
            var keys = wanted.Keys.ToArray();
            var results = new Encoded?[keys.Length];
            int encoded = 0;
            progress?.Invoke(0, keys.Length);
            void Encode(int i)
            {
                results[i] = TryEncode(keys[i].Item1, keys[i].Item2, wanted[keys[i]]);
                progress?.Invoke(Interlocked.Increment(ref encoded), keys.Length);
            }
            if (pool != null) pool.ForEach(Enumerable.Range(0, keys.Length), Encode);
            else for (int i = 0; i < keys.Length; i++) Encode(i);
            for (int i = 0; i < keys.Length; i++)
                _encoded[keys[i]] = results[i];
        }

        /// <summary>A mesh's welded, quantised vertex data in the buffer, plus its parts' index accessors.</summary>
        private sealed record Geometry(int Position, int? Normal, int? TexCoord, (int Accessor, string MaterialKey)[] Parts,
            Matrix4x4 Dequantize, int Triangles);

        public void Build()
        {
            var children = new JsonArray();
            foreach (Placement p in model.Placements)
            {
                if (!model.Meshes.TryGetValue(p.MeshKey, out Mesh? full) || full.Indices.Length == 0)
                    continue;
                Mesh mesh = options.Web && model.WebMeshes.TryGetValue(p.MeshKey, out Mesh? light) ? light : full;
                string geometryKey = (ReferenceEquals(mesh, full) ? "full:" : "web:") + p.MeshKey;
                if (!_geometry.TryGetValue(geometryKey, out Geometry? g))
                {
                    try { g = AddGeometry(mesh); }
                    catch { g = null; } // one bad model must not lose the whole file
                    _geometry[geometryKey] = g;
                }
                if (g == null)
                    continue;

                // Materials by game material: the web mesh can have other parts than the full one.
                var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
                var fullParts = full.EffectiveParts;
                for (int i = 0; i < fullParts.Count; i++)
                    byKey.TryAdd(fullParts[i].MaterialKey, p.PartMaterials is { } pm && i < pm.Length ? pm[i] : "");
                string fallback = byKey.Values.FirstOrDefault() ?? "";
                string[] mats = g.Parts.Select(part => byKey.TryGetValue(part.MaterialKey, out string? m) ? m : fallback).ToArray();

                string meshKey = geometryKey + "|" + string.Join("|", mats);
                if (!_meshIndex.TryGetValue(meshKey, out int meshIndex))
                {
                    var primitives = new JsonArray();
                    for (int i = 0; i < g.Parts.Length; i++)
                    {
                        var attributes = new JsonObject { ["POSITION"] = g.Position };
                        if (g.Normal is { } n) attributes["NORMAL"] = n;
                        if (g.TexCoord is { } t) attributes["TEXCOORD_0"] = t;
                        var primitive = new JsonObject { ["attributes"] = attributes, ["indices"] = g.Parts[i].Accessor };
                        if (Material(mats[i]) is { } mi) primitive["material"] = mi;
                        primitives.Add(primitive);
                    }
                    meshIndex = _meshes.Count;
                    string meshName = p.MeshKey.Split('|')[0];   // without the build-stage suffix
                    _meshes.Add(new JsonObject { ["name"] = meshName.Length > 60 ? meshName[^60..] : meshName, ["primitives"] = primitives });
                    _meshIndex[meshKey] = meshIndex;
                }
                Matrix4x4 m = g.Dequantize * p.Transform;
                children.Add(_nodes.Count);
                _nodes.Add(new JsonObject
                {
                    ["name"] = p.Name,
                    ["mesh"] = meshIndex,
                    ["matrix"] = new JsonArray(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44),
                });
                Triangles += g.Triangles;
            }
            // Light blocks (KHR_lights_punctual): a node each, a spot shining along the node's -Z.
            var lights = new JsonArray();
            foreach (ShipLight l in model.Lights)
            {
                var light = new JsonObject
                {
                    ["name"] = l.Name,
                    ["type"] = l.SpotAngle == null ? "point" : "spot",
                    ["color"] = new JsonArray(Clamp01(l.Color.X), Clamp01(l.Color.Y), Clamp01(l.Color.Z)),
                    ["intensity"] = l.Intensity,
                };
                if (l.Range > 0) light["range"] = l.Range;
                if (l.SpotAngle is { } outer)
                    light["spot"] = new JsonObject { ["innerConeAngle"] = outer * 0.6f, ["outerConeAngle"] = outer };
                Quaternion q = RotationFromMinusZ(l.Direction);
                children.Add(_nodes.Count);
                _nodes.Add(new JsonObject
                {
                    ["name"] = l.Name + "_light",
                    ["translation"] = new JsonArray(l.Position.X, l.Position.Y, l.Position.Z),
                    ["rotation"] = new JsonArray(q.X, q.Y, q.Z, q.W),
                    ["extensions"] = new JsonObject { ["KHR_lights_punctual"] = new JsonObject { ["light"] = lights.Count } },
                });
                lights.Add(light);
            }
            int root = _nodes.Count;
            _nodes.Add(new JsonObject { ["name"] = model.Name, ["children"] = children });

            Json["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "SE2ShipExport" };
            Json["extensionsUsed"] = lights.Count > 0
                ? new JsonArray("KHR_mesh_quantization", "KHR_lights_punctual")
                : new JsonArray("KHR_mesh_quantization");
            if (lights.Count > 0)
                Json["extensions"] = new JsonObject { ["KHR_lights_punctual"] = new JsonObject { ["lights"] = lights } };
            Json["extensionsRequired"] = new JsonArray("KHR_mesh_quantization");
            Json["scene"] = 0;
            Json["scenes"] = new JsonArray(new JsonObject { ["name"] = model.Name, ["nodes"] = new JsonArray(root) });
            Json["nodes"] = _nodes;
            if (_meshes.Count > 0) Json["meshes"] = _meshes; // glTF forbids an empty array
            if (_materials.Count > 0) Json["materials"] = _materials;
            if (_textures.Count > 0)
            {
                Json["textures"] = _textures;
                Json["images"] = _images;
                // Linear filtering with mipmaps, repeating (armor UVs tile).
                Json["samplers"] = new JsonArray(new JsonObject
                {
                    ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497,
                });
            }
            Json["accessors"] = _accessors;
            Json["bufferViews"] = _views;
            Json["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = Bin.Length });
            MeshCount = _meshes.Count;
            NodeCount = _nodes.Count;
        }

        private Geometry? AddGeometry(Mesh mesh)
        {
            // Weld identical vertices (armor comes as separate triangles; blocks are already indexed).
            bool hasN = mesh.Normals is { } ns && ns.Length == mesh.Positions.Length;
            bool hasT = mesh.TexCoords is { } ts && ts.Length == mesh.Positions.Length;
            var map = new Dictionary<(Vector3, Vector3, Vector2), int>();
            var pos = new List<Vector3>();
            var nrm = new List<Vector3>();
            var uv = new List<Vector2>();
            var remap = new int[mesh.Indices.Length];
            for (int i = 0; i < mesh.Indices.Length; i++)
            {
                int v = mesh.Indices[i];
                var key = (mesh.Positions[v], hasN ? mesh.Normals![v] : default, hasT ? mesh.TexCoords![v] : default);
                if (!map.TryGetValue(key, out int index))
                {
                    map[key] = index = pos.Count;
                    pos.Add(key.Item1);
                    nrm.Add(key.Item2);
                    uv.Add(key.Item3);
                }
                remap[i] = index;
            }
            // The game's triangles are clockwise (Direct3D); glTF's front faces are counter-clockwise.
            for (int i = 0; i + 2 < remap.Length; i += 3)
                (remap[i + 1], remap[i + 2]) = (remap[i + 2], remap[i + 1]);
            if (pos.Count == 0)
                return null;

            // Positions: 16-bit normalised around the centre, one uniform scale (keeps normals undistorted).
            Vector3 min = pos[0], max = pos[0];
            foreach (Vector3 p in pos) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            Vector3 centre = (min + max) / 2f;
            float scale = MathF.Max(1e-6f, MathF.Max(max.X - min.X, MathF.Max(max.Y - min.Y, max.Z - min.Z)) / 2f);
            var pb = new byte[pos.Count * 8];
            short[] qmin = { short.MaxValue, short.MaxValue, short.MaxValue }, qmax = { short.MinValue, short.MinValue, short.MinValue };
            for (int i = 0; i < pos.Count; i++)
            {
                Vector3 q = (pos[i] - centre) / scale * 32767f;
                for (int c = 0; c < 3; c++)
                {
                    short s = (short)Math.Clamp((int)MathF.Round(c == 0 ? q.X : c == 1 ? q.Y : q.Z), -32767, 32767);
                    BitConverter.TryWriteBytes(pb.AsSpan(i * 8 + c * 2), s);
                    qmin[c] = Math.Min(qmin[c], s);
                    qmax[c] = Math.Max(qmax[c], s);
                }
            }
            int position = Accessor(View(pb, 8, 34962), 5122, pos.Count, "VEC3", normalized: true,
                // min / max hold the stored (raw) integers; loaders scale them like the data.
                min: new JsonArray((int)qmin[0], (int)qmin[1], (int)qmin[2]),
                max: new JsonArray((int)qmax[0], (int)qmax[1], (int)qmax[2]));

            int? normal = null;
            if (hasN)
            {
                var nb = new byte[pos.Count * 4];
                for (int i = 0; i < pos.Count; i++)
                {
                    Vector3 n = nrm[i].LengthSquared() > 1e-12f ? Vector3.Normalize(nrm[i]) : Vector3.UnitY;
                    nb[i * 4] = (byte)(sbyte)Math.Clamp((int)MathF.Round(n.X * 127f), -127, 127);
                    nb[i * 4 + 1] = (byte)(sbyte)Math.Clamp((int)MathF.Round(n.Y * 127f), -127, 127);
                    nb[i * 4 + 2] = (byte)(sbyte)Math.Clamp((int)MathF.Round(n.Z * 127f), -127, 127);
                }
                normal = Accessor(View(nb, 4, 34962), 5120, pos.Count, "VEC3", normalized: true);
            }

            int? texCoord = null;
            if (hasT)
            {
                // glTF and the game both put UV (0, 0) at the image's top left: no flip (unlike the OBJ).
                var tb = new byte[pos.Count * 8];
                for (int i = 0; i < pos.Count; i++)
                {
                    BitConverter.TryWriteBytes(tb.AsSpan(i * 8), uv[i].X);
                    BitConverter.TryWriteBytes(tb.AsSpan(i * 8 + 4), uv[i].Y);
                }
                texCoord = Accessor(View(tb, 8, 34962), 5126, pos.Count, "VEC2");
            }

            // Indices: one accessor per part, 16-bit when they fit.
            bool small = pos.Count <= 65535;
            var parts = new List<(int, string)>();
            int triangles = 0;
            foreach (MeshPart part in mesh.EffectiveParts)
            {
                int count = Math.Min(part.Count, remap.Length - part.Start) / 3 * 3;
                if (count <= 0)
                    continue;
                var ib = new byte[count * (small ? 2 : 4)];
                for (int i = 0; i < count; i++)
                {
                    int v = remap[part.Start + i];
                    if (small) BitConverter.TryWriteBytes(ib.AsSpan(i * 2), (ushort)v);
                    else BitConverter.TryWriteBytes(ib.AsSpan(i * 4), (uint)v);
                }
                parts.Add((Accessor(View(ib, null, 34963), small ? 5123 : 5125, count, "SCALAR"), part.MaterialKey));
                triangles += count / 3;
            }
            if (parts.Count == 0)
                return null;
            Matrix4x4 dequantize = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(centre);
            return new Geometry(position, normal, texCoord, parts.ToArray(), dequantize, triangles);
        }

        private int View(byte[] data, int? stride, int? target)
        {
            while (Bin.Length % 4 != 0) Bin.WriteByte(0);
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = Bin.Length, ["byteLength"] = data.Length };
            if (stride is { } s) view["byteStride"] = s;
            if (target is { } t) view["target"] = t;
            Bin.Write(data);
            _views.Add(view);
            return _views.Count - 1;
        }

        private int Accessor(int view, int componentType, int count, string type, bool normalized = false,
            JsonArray? min = null, JsonArray? max = null)
        {
            var a = new JsonObject { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            if (normalized) a["normalized"] = true;
            if (min != null) a["min"] = min;
            if (max != null) a["max"] = max;
            _accessors.Add(a);
            return _accessors.Count - 1;
        }

        private int? Material(string name)
        {
            if (string.IsNullOrEmpty(name) || !model.Materials.TryGetValue(name, out ObjMaterial? m))
                return null;
            if (_materialIndex.TryGetValue(name, out int index))
                return index;
            bool armor = IsArmor(name);
            var pbr = new JsonObject();
            string? colorTexture = m.GltfTexture ?? m.Texture;
            if (m.GltfColor is { } gc)
                pbr["baseColorFactor"] = new JsonArray(gc.X, gc.Y, gc.Z, 1f);
            else if (colorTexture == null)
                pbr["baseColorFactor"] = new JsonArray(Lin(m.Color.X), Lin(m.Color.Y), Lin(m.Color.Z), 1f);
            if (colorTexture != null && Texture(colorTexture, Slot.Color, armor) is { } ct)
                pbr["baseColorTexture"] = new JsonObject { ["index"] = ct };
            if (m.MetalRoughTexture != null && Texture(m.MetalRoughTexture, Slot.Data, armor) is { } mr)
            {
                pbr["metallicRoughnessTexture"] = new JsonObject { ["index"] = mr };
                pbr["metallicFactor"] = 1f;
                pbr["roughnessFactor"] = 1f;
            }
            else
            {
                pbr["metallicFactor"] = m.Metallic ?? 0f;
                pbr["roughnessFactor"] = m.Roughness ?? 0.7f;
            }
            var mat = new JsonObject { ["name"] = name, ["pbrMetallicRoughness"] = pbr, ["doubleSided"] = true };
            if (m.NormalMap != null && Texture(m.NormalMap, Slot.Data, armor) is { } nt)
                mat["normalTexture"] = new JsonObject { ["index"] = nt };
            if (m.EmissiveTexture != null && Texture(m.EmissiveTexture, Slot.Emissive, armor) is { } et)
            {
                mat["emissiveTexture"] = new JsonObject { ["index"] = et };
                mat["emissiveFactor"] = new JsonArray(1f, 1f, 1f);
            }
            if (m.Cutout)
            {
                mat["alphaMode"] = "MASK";
                mat["alphaCutoff"] = 0.5f;
            }
            _materials.Add(mat);
            return _materialIndex[name] = _materials.Count - 1;
        }

        private static float Lin(float c) => PaintBaker.SrgbToLinear(Math.Clamp(c, 0f, 1f));
        private static float Clamp01(float v) => Math.Clamp(v, 0f, 1f);

        /// <summary>The rotation that turns glTF's light direction (-Z) to <paramref name="dir"/>.</summary>
        internal static Quaternion RotationFromMinusZ(Vector3 dir)
        {
            Vector3 from = -Vector3.UnitZ, to = Vector3.Normalize(dir);
            float d = Vector3.Dot(from, to);
            if (d > 0.99999f) return Quaternion.Identity;
            if (d < -0.99999f) return Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
            return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, to)), MathF.Acos(d)));
        }


        private int? Texture(string relative, Slot slot, bool armor)
        {
            if (_textureIndex.TryGetValue((relative, slot), out int index))
                return index;
            if (!_encoded.TryGetValue((relative, slot), out Encoded? encoded))
                encoded = _encoded[(relative, slot)] = TryEncode(relative, slot, armor);
            if (encoded == null)
                return null;   // an unreadable image: the material just goes without it
            int view = View(encoded.Bytes, null, null);
            _images.Add(new JsonObject { ["name"] = Path.GetFileNameWithoutExtension(relative), ["bufferView"] = view, ["mimeType"] = encoded.Mime });
            _textures.Add(new JsonObject { ["sampler"] = 0, ["source"] = _images.Count - 1 });
            ImageCount++;
            ImageBytes += encoded.Bytes.Length;
            return _textureIndex[(relative, slot)] = _textures.Count - 1;
        }

        /// <summary>Reads an exported PNG, scales it down to the size asked for and encodes it; null if unreadable.</summary>
        private Encoded? TryEncode(string relative, Slot slot, bool armor)
        {
            try
            {
                string file = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file) || Png.Read(File.ReadAllBytes(file), out int w, out int h) is not { } rgba)
                    return null;
                int max = armor ? options.ArmorTextureSize : options.MaxTextureSize;
                while (w > max || h > max)
                    (rgba, w, h) = Half(rgba, w, h);
                if (slot == Slot.Color && HasAlpha(rgba))
                    return new Encoded(Png.Encode(w, h, rgba), "image/png");
                // Data maps (normal, metal-roughness) and glow keep full chroma: their channels are separate values.
                return new Encoded(Jpeg.Encode(w, h, rgba, slot == Slot.Data ? Math.Min(100, options.Quality + 5) : options.Quality,
                    subsample: slot == Slot.Color), "image/jpeg");
            }
            catch
            {
                return null;
            }
        }

        private static bool HasAlpha(byte[] rgba)
        {
            for (int i = 3; i < rgba.Length; i += 4)
                if (rgba[i] < 250) return true;
            return false;
        }

        /// <summary>Halves an image (2x2 box filter; an odd last row / column is repeated).</summary>
        private static (byte[], int, int) Half(byte[] rgba, int w, int h)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var r = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int x0 = Math.Min(w - 1, x * 2), x1 = Math.Min(w - 1, x * 2 + 1);
                        int y0 = Math.Min(h - 1, y * 2), y1 = Math.Min(h - 1, y * 2 + 1);
                        int sum = rgba[(y0 * w + x0) * 4 + c] + rgba[(y0 * w + x1) * 4 + c]
                            + rgba[(y1 * w + x0) * 4 + c] + rgba[(y1 * w + x1) * 4 + c];
                        r[(y * nw + x) * 4 + c] = (byte)((sum + 2) / 4);
                    }
            return (r, nw, nh);
        }
    }
}
