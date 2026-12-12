using SE2ShipExport;
using Xunit;

namespace SE2ShipExport.Tests;

public class KeyHintTests
{
    [Fact]
    public void Hint_shows_once_per_entry_and_again_after_leaving()
    {
        var watch = new ShipWatch();
        object a = new(), b = new();
        Assert.False(watch.Entered(null, 0));
        Assert.True(watch.Entered(a, 10));
        Assert.False(watch.Entered(a, 11));
        Assert.False(watch.Entered(null, 11.5));   // a short gap is not leaving
        Assert.False(watch.Entered(a, 11.8));
        Assert.False(watch.Entered(null, 14));
        Assert.True(watch.Entered(a, 15));
        Assert.True(watch.Entered(b, 16));         // straight into another ship
    }

    [Fact]
    public void Hint_fades_in_holds_and_is_gone_within_three_to_five_seconds()
    {
        var fade = new HintFade();
        Assert.False(fade.Active);
        fade.Start();
        Assert.InRange(fade.Advance(HintFade.FadeIn / 2), 0.4, 0.6);
        Assert.Equal(1, fade.Advance(1), 6);
        fade.Advance(HintFade.Hold - 1);
        Assert.InRange(fade.Advance(HintFade.FadeOut / 2), 0.01, 0.99);
        Assert.True(fade.Active);
        Assert.Equal(0, fade.Advance(1));
        Assert.False(fade.Active);
        Assert.InRange(HintFade.FadeIn + HintFade.Hold + HintFade.FadeOut, 3, 5);
    }
}
