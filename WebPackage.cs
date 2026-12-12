using System.Net;

namespace SE2ShipExport;

/// <summary>
/// Writes &lt;export&gt;\web\: a folder to upload as it is. index.html is the studio viewer pointed at the ship,
/// three.js sits next to it (no CDN), the .glb files are copied in, poster.jpg shows while the model loads, and
/// embed.html has the snippet to paste into another site. Plain C#, any thread.
/// </summary>
public static class WebPackage
{
    public const string CdnBuild = "https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js";
    public const string CdnAddons = "https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/";

    /// <param name="assets">The plugin's web folder (viewer.html, three\).</param>
    /// <param name="glbFiles">The .glb files to publish (full and _web); the first is the one the page opens.</param>
    /// <param name="poster">An image to show while loading (copied as poster.jpg), or null.</param>
    /// <returns>The web folder.</returns>
    public static string Write(string assets, string exportFolder, string shipName, IReadOnlyList<string> glbFiles, string? poster)
    {
        string web = Path.Combine(exportFolder, "web");
        Directory.CreateDirectory(web);
        CopyTree(Path.Combine(assets, "three"), Path.Combine(web, "three"));
        foreach (string glb in glbFiles)
            File.Copy(glb, Path.Combine(web, Path.GetFileName(glb)), overwrite: true);
        bool hasPoster = poster != null && File.Exists(poster);
        if (hasPoster)
            File.Copy(poster!, Path.Combine(web, "poster.jpg"), overwrite: true);

        string model = Path.GetFileName(glbFiles[0]);
        string page = Page(File.ReadAllText(Path.Combine(assets, "viewer.html")), model, shipName, hasPoster);
        File.WriteAllText(Path.Combine(web, "index.html"), page);
        File.WriteAllText(Path.Combine(web, "embed.html"), Embed(shipName));
        return web;
    }

    /// <summary>The viewer with three.js loaded from the folder and the ship (and poster) filled in.</summary>
    public static string Page(string viewer, string model, string shipName, bool poster)
    {
        string page = viewer.Replace(CdnBuild, "./three/three.module.js").Replace(CdnAddons, "./three/addons/");
        string title = WebUtility.HtmlEncode(shipName);
        page = page.Replace("<title>Ship viewer</title>", $"<title>{title}</title>");
        // A URL (the page loads it): spaces, # and % in ship names must be escaped.
        string attrs = $" data-model=\"{WebUtility.HtmlEncode(Uri.EscapeDataString(model))}\"" + (poster ? " data-poster=\"poster.jpg\"" : "");
        return page.Replace("<body>", $"<body{attrs}>");
    }

    public static string Embed(string shipName)
    {
        string title = WebUtility.HtmlEncode(shipName);
        string folder = WebUtility.HtmlEncode(Uri.EscapeDataString(shipName));
        return $"""
            <!-- Put the files of this folder in a folder of your site (here: ships/{title}/) and paste this where the ship
                 should appear. Drag to orbit, pinch or scroll to zoom; phones load the lighter _web.glb on their own.
                 Options after index.html?: spin=0, speed=<turns per minute>, bg=transparent, label=0. -->
            <iframe src="ships/{folder}/index.html" title="{title}" loading="lazy" allowfullscreen
                    style="width:100%;aspect-ratio:16/9;border:0;border-radius:12px"></iframe>

            """;
    }

    private static void CopyTree(string from, string to)
    {
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
