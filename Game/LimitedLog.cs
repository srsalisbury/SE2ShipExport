using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>Logs the first few messages of a kind and counts all of them, so a big ship can't flood the log.</summary>
internal sealed class LimitedLog(int limit)
{
    public int Count { get; private set; }

    public void Write(string message)
    {
        if (Count++ < limit)
            Log.Write(message);
    }

    /// <summary>The first error comes with its stack trace, the others in one line.</summary>
    public void Write(string message, Exception error)
    {
        string details = Count > 0 ? error.Message
            : $"{error} [thrown in {error.TargetSite?.DeclaringType?.FullName}.{error.TargetSite?.Name}]";
        Write($"{message}: {details}");
    }
}
