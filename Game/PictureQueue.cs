using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>An export whose models are on disk.</summary>
/// <param name="Blocks">How many blocks the ship has, for the blueprint.</param>
/// <param name="Glbs">The .glb files written, the full one first.</param>
internal sealed record SavedExport(string Folder, string ShipName, int Blocks, List<string> Glbs, ExportProgress Progress);

/// <summary>
/// Makes the pictures and the website folder of saved exports, one ship at a time on a thread of their own. They take the
/// longest and need nothing from the game, so the next ship's export doesn't wait for them. Failures only warn: the
/// models are already saved.
/// </summary>
internal static class PictureQueue
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(4);

    /// <summary>The plugin's web folder: the pages and three.js.</summary>
    private static readonly string Assets = Path.Combine(Path.GetDirectoryName(typeof(PictureQueue).Assembly.Location) ?? ".", "web");

    private static Task _last = Task.CompletedTask;

    /// <summary>Export thread.</summary>
    public static void Add(SavedExport export)
    {
        export.Progress.ModelsSaved(SavedText(export) + " - making the pictures");
        _last = _last.ContinueWith(_ => MakePictures(export), CancellationToken.None, TaskContinuationOptions.LongRunning, TaskScheduler.Default);
    }

    private static string SavedText(SavedExport export) => $"Saved to {ExportFolder.ForDisplay(export.Folder)}";

    private static void MakePictures(SavedExport export)
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        if (export.Glbs.Count == 0)
        {
            export.Progress.Warn(ExportStep.Shots, "no .glb");
            export.Progress.Warn(ExportStep.Web, "no .glb");
        }
        else
        {
            string shots = Path.Combine(export.Folder, "shots");
            OptionalStep.Run(export.Progress, ExportStep.Shots, "failed", () => RenderShots(export, shots));
            OptionalStep.Run(export.Progress, ExportStep.Web, "failed", () => WriteWebsite(export, shots));
        }
        export.Progress.Complete(SavedText(export));
        Log.Flush();
    }

    private static string RenderShots(SavedExport export, string shots)
    {
        // The full ship, or the light one when that is too big for a web page.
        string glb = export.Glbs.Find(file => new FileInfo(file).Length <= ShotRenderer.MaxGlbBytes) ?? export.Glbs[^1];
        string settings = Path.Combine(Path.GetDirectoryName(export.Folder) ?? export.Folder, BlueprintSettings.FileName);
        ShotRenderer.Result result = ShotRenderer.Render(Assets, glb, shots,
            BlueprintSettings.For(export.ShipName, export.Blocks, settings, Log.Write), Timeout,
            export.Progress.Reporter(ExportStep.Shots), Log.Write);
        Log.Write($"Export: {result.Shots} shots in {result.Time.TotalSeconds:0.0} s{(result.Error != null ? $" - {result.Error}" : "")}");
        if (result.Error != null)
            export.Progress.Warn(ExportStep.Shots, result.Shots > 0 ? $"{result.Shots} images, then: {result.Error}" : result.Error);
        return $"{result.Shots} images";
    }

    private static string WriteWebsite(SavedExport export, string shots)
    {
        string web = WebPackage.Write(Assets, export.Folder, export.ShipName, export.Glbs, Path.Combine(shots, "poster.jpg"));
        Log.Write($"Export: website folder {web}");
        return "web\\index.html";
    }
}
