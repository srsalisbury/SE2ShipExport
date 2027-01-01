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

    private const string DateFormat = "yyyy-MM-dd";

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The title block for a ship. Settings that can't be used are logged and left out.</summary>
    public static BlueprintInfo For(string shipName, int blocks, string? settingsFile, Action<string>? log = null)
    {
        BlueprintInfo info = BlueprintInfo.DrawnToday(shipName, blocks);
        if (settingsFile == null || !File.Exists(settingsFile))
            return info;
        try
        {
            using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(settingsFile), Lenient);
            info = WithLogo(info, settings.RootElement, Path.GetDirectoryName(settingsFile) ?? ".", log);
            return WithShipSettings(info, settings.RootElement, log);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Blueprint: {settingsFile} unreadable: {ex.Message}");
            return info;
        }
    }

    private static BlueprintInfo WithLogo(BlueprintInfo info, JsonElement settings, string settingsFolder, Action<string>? log)
    {
        if (Text(settings, "logo") is not { } relativePath)
            return info;
        string logo = Path.GetFullPath(Path.Combine(settingsFolder, relativePath));
        if (File.Exists(logo))
            return info with { Logo = logo };
        log?.Invoke($"Blueprint: logo {logo} not found");
        return info;
    }

    private static BlueprintInfo WithShipSettings(BlueprintInfo info, JsonElement settings, Action<string>? log)
    {
        if (!settings.TryGetProperty("ships", out JsonElement ships) || ships.ValueKind != JsonValueKind.Object)
            return info;
        JsonProperty ship = ships.EnumerateObject()
            .FirstOrDefault(entry => string.Equals(entry.Name.Trim(), info.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (ship.Value.ValueKind != JsonValueKind.Object)   // also when the ship isn't listed
            return info;

        info = info with { Title = Text(ship.Value, "title"), Class = Text(ship.Value, "class") };
        if (Text(ship.Value, "released") is not { } released)
            return info;
        if (DateTime.TryParseExact(released, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
            return info with { Date = "Released " + BlueprintInfo.LongDate(day) };
        log?.Invoke($"Blueprint: '{released}' for {ship.Name} is not a {DateFormat} date");
        return info;
    }

    /// <summary>A text setting, or null when it is missing, empty or something else.</summary>
    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;
}
