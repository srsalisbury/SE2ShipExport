using System.Globalization;
using System.Text.Json;

namespace SE2ShipExport;

/// <summary>
/// Optional title-block settings for blueprints, read from blueprint.json in the exports folder
/// (Documents\SE2ShipExport\blueprint.json). Without the file, or for a ship it doesn't list, the blueprint shows
/// the in-game name and the day it was drawn. Plain C#: no game code.
/// </summary>
/// <example>
/// {
///   "logo": "logo.svg",
///   "ships": {
///     "My Ship Mk2": { "title": "My Ship", "class": "Light Fighter", "released": "2026-12-01" }
///   }
/// }
/// "logo" is a path relative to blueprint.json (or absolute); any colour works, it is drawn in the blueprint's ink.
/// Ships are matched by their in-game name, ignoring case.
/// </example>
public static class BlueprintSettings
{
    public const string FileName = "blueprint.json";

    /// <summary>The title-block info for a ship: settings from <paramref name="settingsFile"/> when it lists the ship.</summary>
    public static ShotRenderer.Info For(string shipName, int blocks, string? settingsFile, Action<string>? log = null)
    {
        var info = new ShotRenderer.Info(shipName, blocks, "Drawn " + ShotRenderer.Today());
        if (settingsFile == null || !File.Exists(settingsFile))
            return info;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsFile),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            JsonElement root = doc.RootElement;
            string? logo = Text(root, "logo");
            if (logo != null)
            {
                logo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(settingsFile) ?? ".", logo));
                if (File.Exists(logo))
                    info = info with { Logo = logo };
                else
                    log?.Invoke($"Blueprint: logo {logo} not found");
            }
            if (root.TryGetProperty("ships", out JsonElement ships) && ships.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty ship in ships.EnumerateObject())
                {
                    if (!string.Equals(ship.Name.Trim(), shipName.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;
                    info = info with { Title = Text(ship.Value, "title"), Class = Text(ship.Value, "class") };
                    string? released = Text(ship.Value, "released");
                    if (released != null)
                    {
                        if (DateTime.TryParseExact(released, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
                            info = info with { Date = "Released " + day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) };
                        else
                            log?.Invoke($"Blueprint: '{released}' for {ship.Name} is not a yyyy-MM-dd date");
                    }
                    break;
                }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Blueprint: {settingsFile} unreadable: {ex.Message}");
        }
        return info;
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
        && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
}
