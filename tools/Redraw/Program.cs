using System.Text.Json;
using SE2ShipExport;

// Draws the blueprint of an existing export again, with the title-block settings in blueprint.json
// (Documents\SE2ShipExport\blueprint.json unless --settings says otherwise). Only shots\blueprint.png changes.
// Usage: redraw-blueprint <export folder> [--blocks N] [--settings <blueprint.json>]

string? folder = null, settings = null;
int? blocks = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--blocks" && i + 1 < args.Length && int.TryParse(args[++i], out int b)) blocks = b;
    else if (args[i] == "--settings" && i + 1 < args.Length) settings = args[++i];
    else if (!args[i].StartsWith("--")) folder = args[i];
    else return Fail($"unknown option {args[i]}");
}
if (folder == null || !Directory.Exists(folder))
    return Fail("usage: redraw-blueprint <export folder> [--blocks N] [--settings <blueprint.json>]");
folder = Path.GetFullPath(folder);
settings ??= Path.Combine(Path.GetDirectoryName(folder) ?? folder, BlueprintSettings.FileName);

// The full .glb (the blueprint is drawn from it, as in the game).
string? glb = Directory.GetFiles(folder, "*.glb")
    .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith("_web", StringComparison.OrdinalIgnoreCase))
    .OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
if (glb == null)
    return Fail($"no full .glb in {folder}");

string shots = Path.Combine(folder, "shots");
string name = Path.GetFileNameWithoutExtension(glb);
string source = Path.Combine(shots, ShotRenderer.SourceFile);
if (File.Exists(source))
{
    using var doc = JsonDocument.Parse(File.ReadAllText(source));
    if (doc.RootElement.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s) name = s;
    if (blocks == null && doc.RootElement.TryGetProperty("blocks", out var bl) && bl.TryGetInt32(out int count)) blocks = count;
}
if (blocks == null)
    return Fail($"this export predates {ShotRenderer.SourceFile}: pass --blocks N (the number on its old blueprint)");

string? assets = FindAssets();
if (assets == null)
    return Fail("can't find the plugin's web\\shots.html");

var info = BlueprintSettings.For(name, blocks.Value, settings, Console.WriteLine);
Console.WriteLine($"{name}: \"{info.Title ?? info.Name}\", {info.Class ?? "no class"}, {info.Date}, {(info.Logo != null ? "logo" : "no logo")}");
string temp = Path.Combine(Path.GetTempPath(), "SE2ShipExport-redraw-" + Guid.NewGuid().ToString("N")[..8]);
try
{
    var r = ShotRenderer.Render(assets, glb, temp, info, TimeSpan.FromMinutes(4), log: Console.WriteLine);
    string drawn = Path.Combine(temp, "blueprint.png");
    if (!File.Exists(drawn))
        return Fail(r.Error ?? "no blueprint drawn");
    Directory.CreateDirectory(shots);
    File.Copy(drawn, Path.Combine(shots, "blueprint.png"), overwrite: true);
    File.Copy(Path.Combine(temp, ShotRenderer.SourceFile), source, overwrite: true);
    Console.WriteLine($"Wrote {Path.Combine(shots, "blueprint.png")} ({r.Time.TotalSeconds:0.0} s)");
    return 0;
}
finally
{
    try { Directory.Delete(temp, recursive: true); } catch { }
}

static string? FindAssets()
{
    foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "web", "shots.html")))
                return Path.Combine(d.FullName, "web");
    return null;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
