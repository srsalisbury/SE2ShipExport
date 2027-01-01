namespace SE2ShipExport;

/// <summary>Counts byte values, to find the median of many without keeping them.</summary>
internal sealed class Histogram
{
    private readonly long[] _counts = new long[256];

    public long Count { get; private set; }

    public void Add(byte value)
    {
        _counts[value]++;
        Count++;
    }

    /// <summary>The value in the middle when all are sorted; 0 without any.</summary>
    public byte Median
    {
        get
        {
            long seen = 0;
            for (int value = 0; value < _counts.Length; value++)
            {
                seen += _counts[value];
                if (seen > Count / 2)
                    return (byte)value;
            }
            return 0;
        }
    }
}
