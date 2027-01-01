namespace SE2ShipExport;

/// <summary>Notices when the player gets into a ship. Plain C#: ships are compared by reference.</summary>
public sealed class ShipWatch
{
    /// <summary>The game can lose track of the pilot for a moment; only a longer gap counts as having left the ship.</summary>
    private const double SecondsUntilLeft = 1;

    private object? _ship;
    private double _lastSeen;

    /// <param name="ship">The ship the player sits in now, or null.</param>
    /// <param name="now">Seconds, any clock.</param>
    /// <returns>True once each time the player gets into a ship.</returns>
    public bool HasEntered(object? ship, double now)
    {
        if (ship == null)
        {
            if (now - _lastSeen > SecondsUntilLeft)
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
