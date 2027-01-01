using System.Diagnostics;
using System.Text.Json;

namespace SE2ShipExport;

/// <summary>
/// Renders the shots and blueprint of an exported ship: a localhost-only server (<see cref="ShotServer"/>) hands
/// web\shots.html, three.js and the .glb to a hidden Edge or Chrome (<see cref="HeadlessBrowser"/>), and saves the images
/// the page posts back. Plain C#: any thread, no game code.
/// </summary>
public static class ShotRenderer
{
    /// <param name="Shots">Images saved, also when it then failed.</param>
    /// <param name="Error">What went wrong, or null.</param>
    public sealed record Result(int Shots, string? Error, TimeSpan Time);

    /// <summary>Saved next to the shots: the ship's in-game name and block count, which the .glb doesn't hold.</summary>
    public const string SourceFile = "blueprint-source.json";

    /// <summary>The biggest .glb to render from: a page can't hold much more than 2 GB in one piece.</summary>
    public const long MaxGlbBytes = 1_900_000_000;

    /// <summary>
    /// How long the page may stay silent, at the start and later. Silence means a failed import, a lost WebGL context or a
    /// crashed renderer: no reason to hold up the next ship until the timeout.
    /// </summary>
    private static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <param name="assets">The plugin's web folder (shots.html, three\).</param>
    /// <param name="glb">The ship to render.</param>
    /// <param name="outFolder">Where the images go (created).</param>
    /// <param name="progress">(images done, images) as they arrive.</param>
    public static Result Render(string assets, string glb, string outFolder, BlueprintInfo info, TimeSpan timeout,
        Action<int, int>? progress = null, Action<string>? log = null)
    {
        var clock = Stopwatch.StartNew();
        if (HeadlessBrowser.FindProgram() is not { } program)
            return new Result(0, "no Edge or Chrome found", clock.Elapsed);
        if (!File.Exists(Path.Combine(assets, ShotServer.PageName)))
            return new Result(0, $"{ShotServer.PageName} missing from {assets}", clock.Elapsed);

        Directory.CreateDirectory(outFolder);
        SaveSource(outFolder, info, log);
        using var server = new ShotServer(assets, glb, outFolder, info, progress, log);
        string? error;
        TimeSpan time;
        try
        {
            using var browser = new HeadlessBrowser(program, server.PageUrl);
            error = WaitForPage(server, timeout);
            time = clock.Elapsed;   // without closing the browser
        }
        catch (Exception ex)
        {
            error = ex.Message;
            time = clock.Elapsed;
        }
        return new Result(server.ImagesSaved, error, time);
    }

    /// <summary>What the blueprint needs that the .glb doesn't hold, so tools\redraw-blueprint can draw it again later.</summary>
    private static void SaveSource(string outFolder, BlueprintInfo info, Action<string>? log)
    {
        try
        {
            File.WriteAllText(Path.Combine(outFolder, SourceFile), JsonSerializer.Serialize(new { name = info.Name, blocks = info.Blocks }));
        }
        catch (Exception ex)
        {
            log?.Invoke($"Shots: {SourceFile} not written: {ex.Message}");
        }
    }

    /// <summary>
    /// Waits until the page says it is done. Returns what went wrong, or null. It doesn't watch the browser's process: the
    /// first one may hand over to another and exit.
    /// </summary>
    private static string? WaitForPage(ShotServer server, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        int requestsSeen = 0;
        TimeSpan lastContact = TimeSpan.Zero;
        while (!server.WaitForEnd(PollInterval))
        {
            int requests = server.Requests;
            if (requests != requestsSeen)
            {
                requestsSeen = requests;
                lastContact = clock.Elapsed;
            }
            if (clock.Elapsed - lastContact > LongestSilence)
                return $"the render page {(requestsSeen == 0 ? "never loaded" : "stopped answering")} ({LongestSilence.TotalSeconds:0} s)";
            if (clock.Elapsed > timeout)
                return $"timed out after {timeout.TotalSeconds:0} s";
        }
        return server.EndedWell ? null : "the render page reported an error (see the log)";
    }
}
