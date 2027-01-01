using System.Text.Json;
using Keen.VRage.Core.Input;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// A keyboard shortcut, optionally with Shift ("Shift+Keyboard::U"). Players change them in keys.json next to the DLL:
/// {"export": "Shift+Keyboard::P"}.
/// </summary>
internal sealed class Shortcut
{
    private const string ShiftPrefix = "Shift+", KeyboardPrefix = "Keyboard::", OemPrefix = "Oem";

    private static readonly Lazy<Dictionary<string, string>> Overrides = new(LoadOverrides);

    private readonly bool _withShift;
    private readonly DigitalInput _key;
    private bool _wasDown;

    private Shortcut(bool withShift, DigitalInput key, string label)
    {
        _withShift = withShift;
        _key = key;
        Label = label;
    }

    /// <summary>The shortcut as a player reads it: "Shift+Minus".</summary>
    public string Label { get; }

    /// <summary>The shortcut of an action: the one in keys.json, else <paramref name="defaultKeys"/>.</summary>
    public static Shortcut Get(string action, string defaultKeys)
    {
        string keys = Overrides.Value.GetValueOrDefault(action, defaultKeys);
        Shortcut? shortcut = Parse(keys);
        if (shortcut == null)
        {
            Log.Write($"Keys: {action} = \"{keys}\" is not a valid key - using {defaultKeys}");
            shortcut = Parse(defaultKeys) ?? throw new ArgumentException($"\"{defaultKeys}\" is not a valid key", nameof(defaultKeys));
        }
        Log.Write($"Keys: {action} = {shortcut.Label}");
        return shortcut;
    }

    /// <summary>Call every frame: true on the one in which the combination goes down.</summary>
    public bool WasPressed(IInputDevice keyboard)
    {
        bool isDown = keyboard.GetDigitalState(_key) && (!_withShift || keyboard.GetDigitalState(KeyboardInputs.Shift));
        bool isNew = isDown && !_wasDown;
        _wasDown = isDown;
        return isNew;
    }

    private static Shortcut? Parse(string keys)
    {
        string name = keys.Trim();
        bool withShift = name.StartsWith(ShiftPrefix, StringComparison.OrdinalIgnoreCase);
        if (withShift)
            name = name[ShiftPrefix.Length..].Trim();
        if (name.StartsWith(KeyboardPrefix, StringComparison.Ordinal))
            name = name[KeyboardPrefix.Length..];
        if (KeyboardInputs.TryGetInputFromName(KeyboardPrefix + name) is not InputId key || key.Type != InputType.Digital)
            return null;
        if (name.StartsWith(OemPrefix, StringComparison.Ordinal))
            name = name[OemPrefix.Length..];   // "OemMinus" is the Minus key to a player
        return new Shortcut(withShift, new DigitalInput(key), (withShift ? ShiftPrefix : "") + name);
    }

    /// <summary>Action to keys, from keys.json; empty when there is none.</summary>
    private static Dictionary<string, string> LoadOverrides()
    {
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(typeof(Shortcut).Assembly.Location) ?? ".", "keys.json");
            if (!File.Exists(file))
                return [];
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonProperty entry in json.RootElement.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 } keys)
                    overrides[entry.Name] = keys;   // an action listed twice: the last one counts
            return overrides;
        }
        catch (Exception ex)
        {
            Log.Write($"Keys: keys.json unreadable, using defaults ({ex.Message})");
            return [];
        }
    }
}
