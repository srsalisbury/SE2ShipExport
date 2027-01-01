namespace SE2ShipExport.Game;

/// <summary>Where exports go: Documents\SE2ShipExport\&lt;ship&gt;_&lt;time&gt;\.</summary>
internal static class ExportFolder
{
    private const string RootName = "SE2ShipExport";

    /// <summary>Makes a new folder for an export, never one that exists.</summary>
    public static string Create(string shipName)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), RootName);
        string name = $"{FileName(shipName)}_{DateTime.Now:yyyyMMdd_HHmmss}", folder = Path.Combine(root, name);
        for (int number = 2; Directory.Exists(folder); number++)
            folder = Path.Combine(root, $"{name}_{number}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>The folder as the player finds it.</summary>
    public static string ForDisplay(string folder) => $"Documents\\{RootName}\\{Path.GetFileName(folder)}";

    /// <summary>A ship's name as a file name.</summary>
    public static string FileName(string shipName)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            shipName = shipName.Replace(invalid, '_');
        return shipName.Length > 0 ? shipName : "Ship";
    }
}
