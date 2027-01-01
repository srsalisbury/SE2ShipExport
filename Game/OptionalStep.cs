using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>A step the export can do without.</summary>
internal static class OptionalStep
{
    /// <summary>Runs a step and shows it on the progress card. A failure is logged and shown as a warning.</summary>
    /// <param name="failure">What the card says when it fails.</param>
    /// <param name="work">Returns what the card says when it is done.</param>
    /// <returns>False when it failed.</returns>
    public static bool Run(ExportProgress progress, ExportStep step, string failure, Func<string> work)
    {
        progress.Start(step);
        try
        {
            progress.Finish(step, work());
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Export: step {step} failed, going on without it: {ex}");
            progress.Warn(step, failure);
            return false;
        }
    }
}
