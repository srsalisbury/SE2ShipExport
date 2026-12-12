namespace SE2ShipExport;

/// <summary>Notices when the player gets into a ship. Plain C#: ships are compared by reference.</summary>
public sealed class ShipWatch
{
    /// <summary>The game can lose track of the pilot for a moment; only a longer gap counts as having left the ship.</summary>
    public const double LeftAfter = 1.0;   // seconds

    private object? _ship;
    private double _lastSeen;

    /// <param name="ship">The ship the player sits in now, or null.</param>
    /// <param name="now">Seconds, any clock.</param>
    /// <returns>True once each time the player gets into a ship.</returns>
    public bool Entered(object? ship, double now)
    {
        if (ship == null)
        {
            if (now - _lastSeen > LeftAfter)
                _ship = null;
            return false;
        }
        _lastSeen = now;
        if (ReferenceEquals(ship, _ship))
            return false;
        _ship = ship;
        return true;
    }
}

/// <summary>Timing of the "press this key to export" hint: fades in, stays readable for a few seconds, fades out.</summary>
public sealed class HintFade
{
    public const double FadeIn = 0.3, Hold = 3.2, FadeOut = 1.0;   // seconds: 4.5 in all

    private double _shown = double.PositiveInfinity;

    public bool Active => _shown < FadeIn + Hold + FadeOut;

    public void Start() => _shown = 0;

    /// <summary>Moves on by <paramref name="seconds"/> of time on screen; returns the opacity (0 - 1).</summary>
    public double Advance(double seconds)
    {
        _shown += seconds;
        return Math.Clamp(Math.Min(_shown / FadeIn, (FadeIn + Hold + FadeOut - _shown) / FadeOut), 0, 1);
    }
}
