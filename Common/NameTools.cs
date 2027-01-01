using System.Text;

namespace SE2ShipExport;

/// <summary>Names for materials and texture files.</summary>
internal static class NameTools
{
    /// <summary>A name that is safe in files and in the OBJ format: letters, digits, '-' and '_' only.</summary>
    public static string Safe(string name)
    {
        var safe = new StringBuilder(name.Length);
        foreach (char letter in name)
            safe.Append(char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' ? letter : '_');
        return safe.Length > 0 ? safe.ToString() : "material";
    }

    /// <summary>The name itself, or with a number behind it when it is taken. Adds the result to <paramref name="taken"/>.</summary>
    public static string MakeUnique(HashSet<string> taken, string name)
    {
        string candidate = name;
        for (int number = 2; !taken.Add(candidate); number++)
            candidate = $"{name}_{number}";
        return candidate;
    }
}
