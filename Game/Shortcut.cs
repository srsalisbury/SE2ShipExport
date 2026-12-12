using System.Text.Json;
using Keen.VRage.Core.Input;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// A keyboard shortcut, optionally with Shift ("Shift+Keyboard::U"). Shortcuts are read from keys.json next
/// to the DLL: {"export": "Shift+Keyboard::P"}.
/// </summary>
internal sealed class Shortcut
{
    public readonly bool Shift;
    public readonly DigitalInput Key;
    public readonly string Label; // "Shift+O"
    private bool _wasDown;

    private Shortcut(bool shift, DigitalInput key, string label)
    {
        Shift = shift;
        Key = key;
        Label = label;
    }

    /// <summary>True on the frame the combination becomes pressed.</summary>
    public bool Pressed(IInputDevice keyboard)
    {
        bool down = keyboard.GetDigitalState(Key) && (!Shift || keyboard.GetDigitalState(KeyboardInputs.Shift));
        bool pressed = down && !_wasDown;
        _wasDown = down;
        return pressed;
    }

    private static Dictionary<string, string>? _overrides;

    public static Shortcut Get(string id, string defaultSpec)
    {
        _overrides ??= LoadOverrides();
        string spec = _overrides.TryGetValue(id, out string? o) && o.Length > 0 ? o : defaultSpec;
        if (!TryParse(spec, out Shortcut? s))
        {
            Log.Write($"Keys: {id} = \"{spec}\" is not a valid key - using {defaultSpec}");
            TryParse(defaultSpec, out s);
        }
        Log.Write($"Keys: {id} = {s!.Label}");
        return s;
    }

    private static bool TryParse(string spec, out Shortcut? shortcut)
    {
        shortcut = null;
        string rest = spec.Trim();
        bool shift = false;
        if (rest.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase))
        {
            shift = true;
            rest = rest[6..].Trim();
        }
        if (!rest.StartsWith("Keyboard::", StringComparison.Ordinal))
            rest = "Keyboard::" + rest;
        if (KeyboardInputs.TryGetInputFromName(rest) is not InputId key || key.Type != InputType.Digital)
            return false;
        string name = rest["Keyboard::".Length..];
        if (name.StartsWith("Oem", StringComparison.Ordinal))
            name = name[3..];   // "OemMinus" is the Minus key to a player
        string label = (shift ? "Shift+" : "") + name;
        shortcut = new Shortcut(shift, new DigitalInput(key), label);
        return true;
    }

    private static Dictionary<string, string> LoadOverrides()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            string folder = Path.GetDirectoryName(typeof(Shortcut).Assembly.Location) ?? ".";
            string path = Path.Combine(folder, "keys.json");
            if (File.Exists(path))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String)
                        map[p.Name] = p.Value.GetString()!;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Keys: keys.json unreadable, using defaults ({ex.Message})");
        }
        return map;
    }
}
