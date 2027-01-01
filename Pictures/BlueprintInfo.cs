using System.Globalization;

namespace SE2ShipExport;

/// <summary>What the blueprint's title block shows.</summary>
/// <param name="Name">The ship's in-game name.</param>
/// <param name="Date">The whole date line: "Released 1 December 2026".</param>
/// <param name="Title">Shown instead of <paramref name="Name"/>.</param>
/// <param name="Class">Shown beside the title ("Light Fighter").</param>
/// <param name="Logo">An image file, drawn in the blueprint's ink.</param>
public sealed record BlueprintInfo(string Name, int Blocks, string Date, string? Title = null, string? Class = null, string? Logo = null)
{
    /// <summary>The title block of a ship nothing else is known about: its name and today's date.</summary>
    public static BlueprintInfo DrawnToday(string name, int blocks) => new(name, blocks, "Drawn " + LongDate(DateTime.Now));

    /// <summary>A date as the blueprint writes it: "1 December 2026".</summary>
    public static string LongDate(DateTime day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
