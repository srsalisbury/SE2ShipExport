namespace SE2ShipExport;

/// <summary>Ease-out animation of one value. Plain C#, any clock (times and durations in its unit).</summary>
public struct Tween
{
    private double _from, _to, _start, _duration;

    public Tween(double value) => _from = _to = value;

    /// <summary>Starts moving to <paramref name="target"/> from wherever the value is now (no jump mid-animation).</summary>
    public void MoveTo(double target, double now, double duration)
    {
        if (target == _to)
            return;
        _from = Value(now);
        _to = target;
        _start = now;
        _duration = duration;
    }

    /// <summary>Jumps straight to a value.</summary>
    public void Set(double value) => this = new Tween(value);

    public readonly double Value(double now)
    {
        if (!IsMoving(now))
            return _to;
        double elapsed = Math.Clamp((now - _start) / _duration, 0, 1);
        double eased = 1 - Math.Pow(1 - elapsed, 3);   // fast at first, then slowing down
        return _from + (_to - _from) * eased;
    }

    public readonly bool IsMoving(double now) => now < _start + _duration;
}
