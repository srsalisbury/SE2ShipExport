using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Takes a .glb apart into a folder a website can serve well: scene.gltf (the description), scene.bin (geometry) and
/// textures\ (one file per image), so no single file is large (Cloudflare Pages takes files up to 25 MiB) and browsers
/// fetch textures in parallel. Every mesh and texture size stays as exported. A PNG whose alpha nothing reads is stored as
/// JPEG when that is smaller; PNGs that see-through materials use stay PNG, byte for byte.
/// </summary>
internal sealed class GlbRepacker
{
    private const uint GlbMagic = 0x46546C67;   // "glTF"
    private const int JsonSizeAt = 12, JsonAt = 20, ChunkHeaderSize = 8;
    private const string SceneName = "scene.gltf", GeometryName = "scene.bin", TextureFolder = "textures";

    private readonly string _name;
    private readonly byte[] _file;
    private readonly int _binaryAt;
    private readonly JsonObject _json;
    private readonly JsonArray _views, _images;
    private readonly int _quality;

    // Counted for the summary.
    private int _jpegs, _pngs, _converted;
    private long _bytesSaved;

    /// <param name="quality">JPEG quality for converted images, 1 to 100.</param>
    /// <exception cref="InvalidDataException">The file is not a .glb.</exception>
    public GlbRepacker(string path, int quality)
    {
        _name = Path.GetFileName(path);
        _quality = quality;
        _file = File.ReadAllBytes(path);
        if (_file.Length < JsonAt + ChunkHeaderSize || BitConverter.ToUInt32(_file, 0) != GlbMagic)
            throw new InvalidDataException("not a .glb");
        int jsonSize = BitConverter.ToInt32(_file, JsonSizeAt);
        _json = JsonNode.Parse(Encoding.UTF8.GetString(_file, JsonAt, jsonSize))!.AsObject();
        _binaryAt = JsonAt + jsonSize + ChunkHeaderSize;
        _views = ArrayOf("bufferViews");
        _images = ArrayOf("images");
    }

    /// <summary>Writes the folder (call once) and returns a summary to print.</summary>
    /// <exception cref="InvalidDataException">The folder holds something other than an earlier repack.</exception>
    public string WriteTo(string folder)
    {
        PrepareFolder(folder);
        HashSet<int> imageViews = WriteImages(folder);
        int geometrySize = WriteGeometry(folder, imageViews);
        File.WriteAllText(Path.Combine(folder, SceneName), _json.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        long[] sizes = new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories).Select(file => file.Length).ToArray();
        return $"{_name} {Megabytes(_file.Length)} -> {folder} " +
            $"({Megabytes(sizes.Sum())} in {sizes.Length} files, largest {Megabytes(sizes.Max())})\n" +
            $"  geometry {Megabytes(geometrySize)}; textures: {_jpegs} JPEG, {_pngs} PNG; " +
            $"{_converted} alpha-free PNGs stored as JPEG (saved {Megabytes(_bytesSaved)})";
    }

    /// <summary>Empties an earlier repack, but never a folder that holds anything else.</summary>
    private static void PrepareFolder(string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            if (!File.Exists(Path.Combine(folder, SceneName)))
                throw new InvalidDataException($"{folder} is not empty and not an earlier repack: choose another folder");
            Directory.Delete(folder, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(folder, TextureFolder));
    }

    /// <summary>Gives each image its own file. Returns the views that held them, which the geometry goes without.</summary>
    private HashSet<int> WriteImages(string folder)
    {
        HashSet<int> withoutAlpha = ImagesWithUnusedAlpha();
        var imageViews = new HashSet<int>();
        for (int number = 0; number < _images.Count; number++)
        {
            JsonObject image = _images[number]!.AsObject();
            if (image["bufferView"] is not { } viewNumber)
                continue;
            int view = viewNumber.GetValue<int>();
            imageViews.Add(view);
            byte[] data = ViewBytes(view);
            bool isJpeg = image["mimeType"]?.GetValue<string>() == "image/jpeg";
            if (!isJpeg && withoutAlpha.Contains(number) && ToJpeg(data) is { } jpeg && jpeg.Length < data.Length)
            {
                _converted++;
                _bytesSaved += data.Length - jpeg.Length;
                data = jpeg;
                isJpeg = true;
            }
            if (isJpeg)
                _jpegs++;
            else
                _pngs++;
            string uri = $"{TextureFolder}/{number:000}{(isJpeg ? ".jpg" : ".png")}";
            File.WriteAllBytes(Path.Combine(folder, uri), data);
            image.Remove("bufferView");
            image.Remove("mimeType");
            image["uri"] = uri;
        }
        return imageViews;
    }

    /// <summary>
    /// Images whose alpha nothing reads: normal, metal/roughness, occlusion and emissive maps, and the base colour of
    /// opaque materials. An image in a slot this tool doesn't know (material extensions) keeps its alpha.
    /// </summary>
    private HashSet<int> ImagesWithUnusedAlpha()
    {
        HashSet<int> unused = [], used = [];
        foreach (JsonNode material in ArrayOf("materials").OfType<JsonNode>())
        {
            bool isOpaque = (material["alphaMode"]?.GetValue<string>() ?? "OPAQUE") == "OPAQUE";
            Add(isOpaque ? unused : used, material["pbrMetallicRoughness"]?["baseColorTexture"]);
            Add(unused, material["pbrMetallicRoughness"]?["metallicRoughnessTexture"]);
            Add(unused, material["normalTexture"]);
            Add(unused, material["occlusionTexture"]);
            Add(unused, material["emissiveTexture"]);
            IEnumerable<JsonObject> extensions = material["extensions"]?.AsObject().Select(extension => extension.Value).OfType<JsonObject>() ?? [];
            foreach (var (name, slot) in extensions.SelectMany(extension => extension))
                if (name.EndsWith("Texture"))
                    Add(used, slot);
        }
        unused.ExceptWith(used);
        return unused;

        void Add(HashSet<int> images, JsonNode? slot)
        {
            if (slot?["index"] is { } texture && ArrayOf("textures")[texture.GetValue<int>()]?["source"] is { } image)
                images.Add(image.GetValue<int>());
        }
    }

    /// <summary>Everything but the images into scene.bin, with the remaining views renumbered. Returns its size.</summary>
    private int WriteGeometry(string folder, HashSet<int> imageViews)
    {
        var newNumbers = new Dictionary<int, int>();
        var keptViews = new JsonArray();
        using var geometry = new MemoryStream();
        for (int number = 0; number < _views.Count; number++)
        {
            if (imageViews.Contains(number))
                continue;
            JsonObject view = _views[number]!.AsObject();
            byte[] data = ViewBytes(number);
            view["byteOffset"] = (int)geometry.Length;
            view["byteLength"] = data.Length;
            geometry.Write(data);
            while (geometry.Length % 4 != 0)   // glTF wants views to start at a multiple of 4
                geometry.WriteByte(0);
            newNumbers[number] = keptViews.Count;
            _views[number] = null;             // a node can only be in one array
            keptViews.Add(view);
        }
        _json["bufferViews"] = keptViews;
        foreach (JsonNode accessor in ArrayOf("accessors").OfType<JsonNode>())
        {
            Renumber(accessor);
            Renumber(accessor["sparse"]?["indices"]);
            Renumber(accessor["sparse"]?["values"]);
        }
        _json["buffers"] = new JsonArray(new JsonObject { ["uri"] = GeometryName, ["byteLength"] = (int)geometry.Length });
        File.WriteAllBytes(Path.Combine(folder, GeometryName), geometry.ToArray());
        return (int)geometry.Length;

        void Renumber(JsonNode? user)
        {
            if (user?["bufferView"] is { } view)
                user["bufferView"] = newNumbers[view.GetValue<int>()];
        }
    }

    /// <summary>The image as JPEG, or null when Windows can't read it.</summary>
    private byte[]? ToJpeg(byte[] png)
    {
        try
        {
            var decoder = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var encoder = new JpegBitmapEncoder { QualityLevel = _quality };
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgr24, null, 0)));
            using var jpeg = new MemoryStream();
            encoder.Save(jpeg);
            return jpeg.ToArray();
        }
        catch { return null; }
    }

    private JsonArray ArrayOf(string name) => _json[name]?.AsArray() ?? [];

    private byte[] ViewBytes(int number)
    {
        JsonNode view = _views[number]!;
        int offset = view["byteOffset"]?.GetValue<int>() ?? 0;
        return _file.AsSpan(_binaryAt + offset, view["byteLength"]!.GetValue<int>()).ToArray();
    }

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:0.0} MB";
}
