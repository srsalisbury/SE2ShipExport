using System.Text.Json;
using SE2ShipExport;

// Draws the blueprint of an existing export again, with the title-block settings in blueprint.json
// (Documents\SE2ShipExport\blueprint.json unless --settings says otherwise). Only shots\blueprint.png changes.
// Usage: redraw-blueprint <export folder> [--blocks N] [--settings <blueprint.json>]

const string Usage = "usage: redraw-blueprint <export folder> [--blocks N] [--settings <blueprint.json>]";
const string BlueprintName = "blueprint.png";

string? folder = null, settings = null;
int? blocks = null;
for (int i = 0; i < args.Length; i++)
{
    bool hasValue = i + 1 < args.Length;
    if (args[i] == "--blocks" && hasValue && int.TryParse(args[i + 1], out int number))
    {
        blocks = number;
        i++;
    }
    else if (args[i] == "--settings" && hasValue)
        settings = args[++i];
    else if (!args[i].StartsWith("--"))
        folder = args[i];
    else
        return Fail($"unknown option {args[i]}\n{Usage}");
}
if (!Directory.Exists(folder))
    return Fail(Usage);
folder = Path.GetFullPath(folder);
settings ??= Path.Combine(Path.GetDirectoryName(folder) ?? folder, BlueprintSettings.FileName);

if (FindFullGlb(folder) is not { } glb)
    return Fail($"no full .glb in {folder}");
if (FindAssets() is not { } assets)
    return Fail("can't find the plugin's web\\shots.html");

string shots = Path.Combine(folder, "shots");
string source = Path.Combine(shots, ShotRenderer.SourceFile);
(string? shipName, int? savedBlocks) = ReadSource(source);
blocks ??= savedBlocks;
if (blocks == null)
    return Fail($"this export predates {ShotRenderer.SourceFile}: pass --blocks N (the number on its old blueprint)");

BlueprintInfo info = BlueprintSettings.For(shipName ?? Path.GetFileNameWithoutExtension(glb), blocks.Value, settings, Console.WriteLine);
Console.WriteLine($"{info.Name}: \"{info.Title ?? info.Name}\", {info.Class ?? "no class"}, {info.Date}, {(info.Logo != null ? "logo" : "no logo")}");

// All images are rendered, to a temporary folder; only the blueprint is taken over.
string rendered = Path.Combine(Path.GetTempPath(), $"SE2ShipExport-redraw-{Guid.NewGuid():N}");
try
{
    ShotRenderer.Result result = ShotRenderer.Render(assets, glb, rendered, info, TimeSpan.FromMinutes(4), log: Console.WriteLine);
    if (!File.Exists(Path.Combine(rendered, BlueprintName)))
        return Fail(result.Error ?? "no blueprint drawn");
    Directory.CreateDirectory(shots);
    File.Copy(Path.Combine(rendered, BlueprintName), Path.Combine(shots, BlueprintName), overwrite: true);
    File.Copy(Path.Combine(rendered, ShotRenderer.SourceFile), source, overwrite: true);
    Console.WriteLine($"Wrote {Path.Combine(shots, BlueprintName)} ({result.Time.TotalSeconds:0.0} s)");
    return 0;
}
finally
{
    try { Directory.Delete(rendered, recursive: true); }
    catch { /* never made, or Windows cleans it up */ }
}

// The full .glb, not the light one for phones: the game draws the blueprint from it too.
static string? FindFullGlb(string folder) =>
    Directory.GetFiles(folder, "*.glb")
        .Where(file => !Path.GetFileNameWithoutExtension(file).EndsWith("_web", StringComparison.OrdinalIgnoreCase))
        .MaxBy(file => new FileInfo(file).Length);

// The ship's in-game name and block count, as the export saved them.
static (string? Name, int? Blocks) ReadSource(string file)
{
    if (!File.Exists(file))
        return (null, null);
    using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
    string? name = json.RootElement.TryGetProperty("name", out JsonElement savedName) ? savedName.GetString() : null;
    int? blocks = json.RootElement.TryGetProperty("blocks", out JsonElement savedBlocks) && savedBlocks.TryGetInt32(out int count) ? count : null;
    return (string.IsNullOrEmpty(name) ? null : name, blocks);
}

// The plugin's web folder: above this program, or above the current folder.
static string? FindAssets()
{
    foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        for (var folder = new DirectoryInfo(start); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "web", "shots.html")))
                return Path.Combine(folder.FullName, "web");
    return null;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
