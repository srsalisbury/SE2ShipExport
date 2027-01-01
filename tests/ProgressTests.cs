using Xunit;

namespace SE2ShipExport.Tests;

public class ExportProgressTests
{
    private readonly ExportProgress _progress = new("Ship", new object());

    private StepView View(ExportStep step) => _progress.View(DateTime.UtcNow, 0).Steps[(int)step];

    [Fact]
    public void Every_step_is_described_in_order() =>
        Assert.Equal(Enum.GetValues<ExportStep>(), ExportProgress.Steps.Select(step => step.Step));

    [Fact]
    public void Overall_is_the_weighted_share_of_finished_and_running_steps()
    {
        _progress.Finish(ExportStep.Copy);
        _progress.Begin();
        _progress.Report(ExportStep.Textures, 25, 100);
        double expected = (Weight(ExportStep.Copy) + 0.25 * Weight(ExportStep.Textures)) / ExportProgress.Steps.Sum(step => step.Weight);
        Assert.Equal(expected, _progress.Overall, 6);
        Assert.Equal(CardStatus.Running, _progress.Status);

        _progress.Complete("Saved");
        Assert.Equal(1.0, _progress.Overall);

        static double Weight(ExportStep step) => ExportProgress.Steps[(int)step].Weight;
    }

    [Fact]
    public void Reports_from_several_threads_never_go_backwards()
    {
        _progress.Start(ExportStep.Glb);
        _progress.Report(ExportStep.Glb, 40, 89);
        _progress.Report(ExportStep.Glb, 39, 89);   // a slower thread reporting late
        Assert.Equal("40 / 89", View(ExportStep.Glb).Detail);
        Assert.Equal(StepState.Running, View(ExportStep.Glb).State);
    }

    [Fact]
    public void A_warning_counts_as_done_and_keeps_its_message()
    {
        _progress.Warn(ExportStep.Textures, "3 materials grey");
        _progress.Finish(ExportStep.Textures, "20 materials");
        Assert.Equal(StepState.Warning, View(ExportStep.Textures).State);
        Assert.Equal("3 materials grey", View(ExportStep.Textures).Detail);
        Assert.Equal(1.0, View(ExportStep.Textures).Fraction);
    }

    [Fact]
    public void Failing_marks_the_running_step_and_keeps_the_reason()
    {
        _progress.Begin();
        _progress.Start(ExportStep.Obj);
        _progress.Fail("IOException: disk full");
        CardView view = _progress.View(DateTime.UtcNow, 0);
        Assert.Equal(CardStatus.Failed, view.Status);
        Assert.Equal("EXPORT FAILED", view.Title);
        Assert.Equal(StepState.Failed, View(ExportStep.Obj).State);
        Assert.Equal("IOException: disk full", view.Footer);
    }

    [Fact]
    public void Finished_cards_stay_for_a_while_then_go()
    {
        DateTime soonAfter = DateTime.UtcNow + ExportProgress.DoneShown + TimeSpan.FromSeconds(1);
        Assert.True(_progress.IsShown(soonAfter));   // not finished
        _progress.Complete("Saved");
        Assert.True(_progress.IsShown(DateTime.UtcNow));
        Assert.False(_progress.IsShown(soonAfter));

        var failed = new ExportProgress("Ship", new object());
        failed.Fail("x");
        Assert.True(failed.IsShown(soonAfter));      // failures stay longer
    }
}

/// <summary>ExportBoard is static: these tests run one after the other, and each starts with an empty board.</summary>
[Collection("Board")]
public sealed class ExportBoardTests : IDisposable
{
    public ExportBoardTests() => ExportBoard.Clear();
    public void Dispose() => ExportBoard.Clear();

    [Fact]
    public void Newest_card_comes_first_and_queue_positions_count_from_the_oldest()
    {
        ExportProgress first = ExportBoard.Add("A", new object());
        ExportBoard.Add("B", new object());
        ExportBoard.Add("C", new object());
        first.Begin();   // A is running, B and C wait

        CardView[] cards = ExportBoard.Current(DateTime.UtcNow).Select(card => card.View).ToArray();
        Assert.Equal(["C", "B", "A"], cards.Select(card => card.Ship));
        Assert.Equal("2nd in line", cards[0].Footer);
        Assert.Equal("Next in line", cards[1].Footer);
        Assert.Equal(2, ExportBoard.Waiting);
    }

    [Fact]
    public void A_ship_is_found_until_its_models_are_saved()
    {
        var grid = new object();
        ExportProgress progress = ExportBoard.Add("A", grid);
        Assert.Same(progress, ExportBoard.Active(grid));
        progress.Begin();
        Assert.Same(progress, ExportBoard.Active(grid));
        progress.ModelsSaved("Saved - making the pictures");
        Assert.Null(ExportBoard.Active(grid));       // pictures still going: the ship is free again
        Assert.Equal(CardStatus.Running, progress.Status);
        Assert.Null(ExportBoard.Active(new object()));
    }

    [Fact]
    public void Expired_cards_drop_off_and_notices_are_short()
    {
        ExportBoard.Add("A", new object()).Complete("Saved");
        ExportBoard.Notice("EXPORT QUEUE FULL", "Try again later.");
        DateTime now = DateTime.UtcNow;
        Assert.Equal(["EXPORT QUEUE FULL", "EXPORTED"], ExportBoard.Current(now).Select(card => card.View.Title));
        Assert.Single(ExportBoard.Current(now + ExportProgress.NoticeShown + TimeSpan.FromSeconds(1)));   // notice gone
        Assert.Empty(ExportBoard.Current(now + ExportProgress.DoneShown + TimeSpan.FromSeconds(1)));
        Assert.True(ExportBoard.IsEmpty);
    }
}

public class TweenTests
{
    [Fact]
    public void Eases_out_to_the_target()
    {
        var tween = new Tween(400);
        tween.MoveTo(0, now: 10, duration: 1);
        Assert.Equal(400, tween.Value(10), 6);
        Assert.True(tween.Value(10.5) < 200, "ease-out covers more than half the way in half the time");
        Assert.Equal(0, tween.Value(11), 6);
        Assert.False(tween.IsMoving(11));
    }

    [Fact]
    public void Changes_its_target_half_way_without_jumping()
    {
        var tween = new Tween(0);
        tween.MoveTo(100, now: 0, duration: 1);
        double halfWay = tween.Value(0.5);
        tween.MoveTo(200, now: 0.5, duration: 1);
        Assert.Equal(halfWay, tween.Value(0.5), 6);
        Assert.Equal(200, tween.Value(1.5), 6);
    }
}

public class KeyHintTests
{
    [Fact]
    public void Hint_shows_once_per_entry_and_again_after_leaving()
    {
        var watch = new ShipWatch();
        object ship = new(), otherShip = new();
        Assert.False(watch.HasEntered(null, 0));
        Assert.True(watch.HasEntered(ship, 10));
        Assert.False(watch.HasEntered(ship, 11));
        Assert.False(watch.HasEntered(null, 11.5));   // a short gap is not leaving
        Assert.False(watch.HasEntered(ship, 11.8));
        Assert.False(watch.HasEntered(null, 14));
        Assert.True(watch.HasEntered(ship, 15));
        Assert.True(watch.HasEntered(otherShip, 16));   // straight into another ship
    }

    [Fact]
    public void Hint_fades_in_holds_and_is_gone_within_three_to_five_seconds()
    {
        var fade = new HintFade();
        Assert.False(fade.IsActive);
        fade.Start();
        Assert.InRange(fade.Advance(HintFade.FadeIn / 2), 0.4, 0.6);
        Assert.Equal(1, fade.Advance(1), 6);
        fade.Advance(HintFade.Hold - 1);
        Assert.InRange(fade.Advance(HintFade.FadeOut / 2), 0.01, 0.99);
        Assert.True(fade.IsActive);
        Assert.Equal(0, fade.Advance(1));
        Assert.False(fade.IsActive);
        Assert.InRange(HintFade.Total, 3, 5);
    }
}
