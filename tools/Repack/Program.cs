using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Repacks a full-detail .glb for a website without lowering its detail. The output is a folder holding the same
// model as separate files: scene.gltf (the description), scene.bin (geometry) and textures\ (one file per image),
// so no single file is large (Cloudflare Pages takes files up to 25 MiB) and browsers fetch textures in parallel.
// Every mesh and texture size stays as exported. A PNG whose alpha nothing reads (normal, metal/roughness,
// occlusion and emissive maps, and the base colour of opaque materials) is stored as JPEG (quality 92 unless
// --quality says otherwise) when that is smaller; PNGs that see-through materials use stay PNG, byte for byte.
// Usage: repack-web <in.glb> [out folder] [--quality N]

string? input = null, output = null;
int quality = 92;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--quality" && i + 1 < args.Length && int.TryParse(args[++i], out int q)) quality = Math.Clamp(q, 50, 100);
    else if (input == null) input = args[i];
    else output = args[i];
}
if (input == null || !File.Exists(input))
    return Fail("usage: repack-web <in.glb> [out folder] [--quality N]");
output = Path.GetFullPath(output ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input))!, Path.GetFileNameWithoutExtension(input) + "_site"));

byte[] file = File.ReadAllBytes(input);
if (file.Length < 28 || BitConverter.ToUInt32(file, 0) != 0x46546C67)
    return Fail("not a .glb");
int jsonLength = BitConverter.ToInt32(file, 12);
var json = JsonNode.Parse(Encoding.UTF8.GetString(file, 20, jsonLength))!.AsObject();
int binStart = 20 + jsonLength + 8;
var views = json["bufferViews"]!.AsArray();
var images = json["images"]?.AsArray() ?? new JsonArray();
var textures = json["textures"]?.AsArray() ?? new JsonArray();
byte[] ViewBytes(int v) => file.AsSpan(binStart + (views[v]!["byteOffset"]?.GetValue<int>() ?? 0), views[v]!["byteLength"]!.GetValue<int>()).ToArray();

// Images whose alpha matters: the base colour of a material that isn't OPAQUE, or any texture slot this tool
// doesn't know (material extensions). Only images seen in known alpha-blind slots may lose their alpha.
var needsAlpha = new HashSet<int>();
var alphaBlind = new HashSet<int>();
int? ImageOf(JsonNode? texRef) => texRef?["index"] is JsonNode t && textures[t.GetValue<int>()]?["source"] is JsonNode s ? s.GetValue<int>() : null;
foreach (JsonNode? m in json["materials"]?.AsArray() ?? new JsonArray())
{
    if (m == null) continue;
    string mode = m["alphaMode"]?.GetValue<string>() ?? "OPAQUE";
    if (ImageOf(m["pbrMetallicRoughness"]?["baseColorTexture"]) is int bc) (mode == "OPAQUE" ? alphaBlind : needsAlpha).Add(bc);
    if (ImageOf(m["pbrMetallicRoughness"]?["metallicRoughnessTexture"]) is int mr) alphaBlind.Add(mr);
    foreach (var key in new[] { "normalTexture", "occlusionTexture", "emissiveTexture" })
        if (ImageOf(m[key]) is int i) alphaBlind.Add(i);
    foreach (var ext in m["extensions"]?.AsObject() ?? new JsonObject())
        foreach (var node in ext.Value?.AsObject() ?? new JsonObject())
            if (node.Key.EndsWith("Texture") && ImageOf(node.Value) is int e) needsAlpha.Add(e);
}

// Only an earlier repack is replaced: never empty a folder that holds anything else.
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
{
    if (!File.Exists(Path.Combine(output, "scene.gltf")))
        return Fail($"{output} is not empty and not an earlier repack: choose another folder");
    Directory.Delete(output, recursive: true);
}
Directory.CreateDirectory(Path.Combine(output, "textures"));

// Images out to their own files.
var imageViews = new HashSet<int>();
int converted = 0, png = 0, jpg = 0;
long saved = 0;
for (int n = 0; n < images.Count; n++)
{
    JsonNode image = images[n]!;
    if (image["bufferView"] is not JsonNode bv)
        continue;
    int v = bv.GetValue<int>();
    imageViews.Add(v);
    byte[] data = ViewBytes(v);
    string mime = image["mimeType"]?.GetValue<string>() ?? "image/png";
    if (mime == "image/png" && alphaBlind.Contains(n) && !needsAlpha.Contains(n) && ToJpeg(data, quality) is { } j && j.Length < data.Length)
    {
        saved += data.Length - j.Length;
        data = j; mime = "image/jpeg"; converted++;
    }
    string name = $"textures/{n:000}{(mime == "image/jpeg" ? ".jpg" : ".png")}";
    if (mime == "image/jpeg") jpg++; else png++;
    File.WriteAllBytes(Path.Combine(output, name), data);
    image.AsObject().Remove("bufferView");
    image.AsObject().Remove("mimeType");
    image["uri"] = name;
}

// Everything else (geometry, animation) into scene.bin, with the image views dropped and the rest renumbered.
var renumber = new Dictionary<int, int>();
var keptViews = new JsonArray();
using var bin = new MemoryStream();
for (int v = 0; v < views.Count; v++)
{
    if (imageViews.Contains(v))
        continue;
    var view = views[v]!.AsObject();
    byte[] data = ViewBytes(v);
    while (bin.Length % 4 != 0) bin.WriteByte(0);
    view["byteOffset"] = (int)bin.Length;
    view["byteLength"] = data.Length;
    bin.Write(data);
    renumber[v] = keptViews.Count;
    views[v] = null;
    keptViews.Add(view);
}
while (bin.Length % 4 != 0) bin.WriteByte(0);
json["bufferViews"] = keptViews;
foreach (JsonNode? a in json["accessors"]?.AsArray() ?? new JsonArray())
{
    if (a?["bufferView"] is JsonNode b) a["bufferView"] = renumber[b.GetValue<int>()];
    if (a?["sparse"] is JsonNode sp)
        foreach (var part in new[] { "indices", "values" })
            if (sp[part]?["bufferView"] is JsonNode pb) sp[part]!["bufferView"] = renumber[pb.GetValue<int>()];
}
json["buffers"] = new JsonArray(new JsonObject { ["uri"] = "scene.bin", ["byteLength"] = (int)bin.Length });
File.WriteAllBytes(Path.Combine(output, "scene.bin"), bin.ToArray());
File.WriteAllText(Path.Combine(output, "scene.gltf"), json.ToJsonString(), new UTF8Encoding(false));

long total = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
long largest = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Max(f => new FileInfo(f).Length);
Console.WriteLine($"{Path.GetFileName(input)} {file.Length / 1048576.0:0.0} MB -> {output} ({total / 1048576.0:0.0} MB in {png + jpg + 2} files, largest {largest / 1048576.0:0.0} MB)");
Console.WriteLine($"  geometry {bin.Length / 1048576.0:0.0} MB; textures: {jpg} JPEG, {png} PNG; {converted} alpha-free PNGs stored as JPEG (saved {saved / 1048576.0:0.0} MB)");
return 0;

static byte[]? ToJpeg(byte[] pngBytes, int quality)
{
    try
    {
        BitmapSource bmp = new PngBitmapDecoder(new MemoryStream(pngBytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
    catch { return null; }
}

static int Fail(string m) { Console.Error.WriteLine(m); return 1; }
