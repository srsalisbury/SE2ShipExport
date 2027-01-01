using System.Net;

namespace SE2ShipExport;

/// <summary>
/// Writes &lt;export&gt;\web\: a folder to upload as it is. index.html is the studio viewer pointed at the ship,
/// three.js sits next to it (no CDN), the .glb files are copied in, poster.jpg shows while the model loads, and
/// embed.html has the snippet to paste into another site. Plain C#, any thread.
/// </summary>
public static class WebPackage
{
    private const string PosterName = "poster.jpg";

    // What web\viewer.html holds, to be replaced: where it loads three.js from, its title and its body tag.
    private const string CdnBuild = "https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js";
    private const string CdnAddons = "https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/";
    private const string ViewerTitle = "<title>Ship viewer</title>", ViewerBody = "<body>";

    /// <param name="assets">The plugin's web folder (viewer.html, three\).</param>
    /// <param name="glbFiles">The .glb files to publish (full and _web); the first is the one the page opens.</param>
    /// <param name="poster">An image to show while loading, or null.</param>
    /// <returns>The web folder.</returns>
    public static string Write(string assets, string exportFolder, string shipName, IReadOnlyList<string> glbFiles, string? poster)
    {
        string web = Path.Combine(exportFolder, "web");
        Directory.CreateDirectory(web);
        CopyFolder(Path.Combine(assets, "three"), Path.Combine(web, "three"));
        foreach (string glb in glbFiles)
            File.Copy(glb, Path.Combine(web, Path.GetFileName(glb)), overwrite: true);
        bool hasPoster = File.Exists(poster);
        if (hasPoster)
            File.Copy(poster!, Path.Combine(web, PosterName), overwrite: true);

        string viewer = File.ReadAllText(Path.Combine(assets, "viewer.html"));
        File.WriteAllText(Path.Combine(web, "index.html"), Page(viewer, Path.GetFileName(glbFiles[0]), shipName, hasPoster));
        File.WriteAllText(Path.Combine(web, "embed.html"), EmbedSnippet(shipName));
        return web;
    }

    /// <summary>The viewer with three.js loaded from the folder and the ship (and poster) filled in.</summary>
    internal static string Page(string viewer, string glbName, string shipName, bool hasPoster)
    {
        string body = $"<body data-model=\"{UrlAttribute(glbName)}\"" + (hasPoster ? $" data-poster=\"{PosterName}\"" : "") + ">";
        foreach (var (old, replacement) in new[]
        {
            (CdnBuild, "./three/three.module.js"), (CdnAddons, "./three/addons/"),
            (ViewerTitle, $"<title>{WebUtility.HtmlEncode(shipName)}</title>"), (ViewerBody, body),
        })
        {
            if (!viewer.Contains(old))   // viewer.html was changed: better no page than one that only half works
                throw new InvalidDataException($"viewer.html has no {old}");
            viewer = viewer.Replace(old, replacement);
        }
        return viewer;
    }

    private static string EmbedSnippet(string shipName)
    {
        string title = WebUtility.HtmlEncode(shipName);
        return $"""
            <!-- Put the files of this folder in a folder of your site (here: ships/{title}/) and paste this where the ship
                 should appear. Drag to orbit, pinch or scroll to zoom; phones load the lighter _web.glb on their own.
                 Options after index.html?: spin=0, speed=<turns per minute>, bg=transparent, label=0. -->
            <iframe src="ships/{UrlAttribute(shipName)}/index.html" title="{title}" loading="lazy" allowfullscreen
                    style="width:100%;aspect-ratio:16/9;border:0;border-radius:12px"></iframe>

            """;
    }

    /// <summary>A name as part of a URL in an HTML attribute: ship names have spaces, # and %.</summary>
    private static string UrlAttribute(string name) => WebUtility.HtmlEncode(Uri.EscapeDataString(name));

    private static void CopyFolder(string from, string to)
    {
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
