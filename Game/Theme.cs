using Avalonia.Media;

namespace SE2ShipExport.Game;

/// <summary>The colours of the plugin's overlay. Made on first use, which must be on the UI thread.</summary>
internal static class Theme
{
    public static readonly IBrush
        Panel = Brush(225, 10, 11, 14),
        PanelFlash = Brush(235, 70, 56, 20),
        Text = Brush(255, 255, 255, 255),
        DimText = Brush(200, 205, 208, 214),
        WaitingText = Brush(110, 205, 208, 214),
        BarTrack = Brush(70, 255, 255, 255),
        Accent = Brush(255, 232, 160, 40),
        Good = Brush(255, 96, 204, 128),
        Warning = Brush(255, 240, 190, 70),
        Bad = Brush(255, 235, 88, 76);

    private static IBrush Brush(byte alpha, byte red, byte green, byte blue) => new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
}
