namespace SE2ShipExport;

/// <summary>Timing of the "press this key to export" hint: fades in, stays readable for a few seconds, fades out. Plain C#.</summary>
public sealed class HintFade
{
    public const double FadeIn = 0.3, Hold = 3.2, FadeOut = 1.0;   // seconds
    public const double Total = FadeIn + Hold + FadeOut;

    private double _shown = double.PositiveInfinity;   // seconds on screen

    public bool IsActive => _shown < Total;

    public void Start() => _shown = 0;

    /// <summary>Moves on by <paramref name="seconds"/> of time on screen; returns the opacity (0 - 1).</summary>
    public double Advance(double seconds)
    {
        _shown += seconds;
        return Math.Clamp(Math.Min(_shown / FadeIn, (Total - _shown) / FadeOut), 0, 1);
    }
}
