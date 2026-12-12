using SE2ShipExport;
using Xunit;

namespace SE2ShipExport.Tests;

public class ExportProgressTests
{
    private static double Weight(ExportStep s) => ExportProgress.Steps[(int)s].Weight;
    private static double TotalWeight => ExportProgress.Steps.Sum(s => s.Weight);

    [Fact]
    public void Overall_is_the_weighted_share_of_finished_and_running_steps()
    {
        var p = new ExportProgress("Ship", new object());
        p.Finish(ExportStep.Copy);
        p.Begin();
        p.Report(ExportStep.Textures, 25, 100);
        double expected = (Weight(ExportStep.Copy) + 0.25 * Weight(ExportStep.Textures)) / TotalWeight;
        Assert.Equal(expected, p.Overall, 6);
        Assert.Equal(CardStatus.Running, p.Status);

        p.Complete("Saved");
        Assert.Equal(1.0, p.Overall);
    }

    [Fact]
    public void Reports_from_several_threads_never_go_backwards()
    {
        var p = new ExportProgress("Ship", new object());
        p.Start(ExportStep.Glb);
        p.Report(ExportStep.Glb, 40, 89);
        p.Report(ExportStep.Glb, 39, 89);   // a slower thread reporting late
        CardView v = p.View(DateTime.UtcNow, 0);
        Assert.Equal("40 / 89", v.Steps[(int)ExportStep.Glb].Detail);
        Assert.Equal(StepState.Running, v.Steps[(int)ExportStep.Glb].State);
    }

    [Fact]
    public void A_warning_counts_as_done_and_keeps_its_message()
    {
        var p = new ExportProgress("Ship", new object());
        p.Warn(ExportStep.Armor, "failed: blocks only");
        p.Finish(ExportStep.Armor);
        StepView s = p.View(DateTime.UtcNow, 0).Steps[(int)ExportStep.Armor];
        Assert.Equal(StepState.Warning, s.State);
        Assert.Equal("failed: blocks only", s.Detail);
        Assert.Equal(1.0, s.Fraction);
    }

    [Fact]
    public void Failing_marks_the_running_step_and_keeps_the_reason()
    {
        var p = new ExportProgress("Ship", new object());
        p.Begin();
        p.Start(ExportStep.Obj);
        p.Fail("IOException: disk full");
        CardView v = p.View(DateTime.UtcNow, 0);
        Assert.Equal(CardStatus.Failed, v.Status);
        Assert.Equal("EXPORT FAILED", v.Title);
        Assert.Equal(StepState.Failed, v.Steps[(int)ExportStep.Obj].State);
        Assert.Equal("IOException: disk full", v.Footer);
    }

    [Fact]
    public void Finished_cards_stay_for_a_while_then_go()
    {
        var done = new ExportProgress("Ship", new object());
        done.Complete("Saved");
        DateTime t = done.FinishedAt!.Value;
        Assert.True(done.Shown(t + ExportProgress.DoneShown - TimeSpan.FromSeconds(1)));
        Assert.False(done.Shown(t + ExportProgress.DoneShown + TimeSpan.FromSeconds(1)));

        var failed = new ExportProgress("Ship", new object());
        failed.Fail("x");
        Assert.True(failed.Shown(failed.FinishedAt!.Value + ExportProgress.DoneShown + TimeSpan.FromSeconds(1)));   // failures stay longer

        var running = new ExportProgress("Ship", new object());
        Assert.True(running.Shown(DateTime.UtcNow + TimeSpan.FromHours(1)));
    }
}

[Collection("Board")]   // ExportBoard is static: these tests must not run at the same time as each other
public class ExportBoardTests
{
    [Fact]
    public void Newest_card_comes_first_and_queue_positions_count_from_the_oldest()
    {
        ExportBoard.Clear();
        var gridA = new object();
        var gridB = new object();
        var gridC = new object();
        ExportProgress a = ExportBoard.Add("A", gridA);
        ExportProgress b = ExportBoard.Add("B", gridB);
        ExportProgress c = ExportBoard.Add("C", gridC);
        a.Begin();   // A is running, B and C wait

        var cards = ExportBoard.Current(DateTime.UtcNow);
        Assert.Equal(new[] { "C", "B", "A" }, cards.Select(x => x.View.Ship));
        Assert.Equal("Next in line", cards[1].View.Footer);   // B
        Assert.Equal("2nd in line", cards[0].View.Footer);    // C
        Assert.Equal(2, ExportBoard.Waiting);
        ExportBoard.Clear();
    }

    [Fact]
    public void A_grid_already_queued_or_running_is_found_until_it_finishes()
    {
        ExportBoard.Clear();
        var grid = new object();
        ExportProgress p = ExportBoard.Add("A", grid);
        Assert.Same(p, ExportBoard.Active(grid));
        p.Begin();
        Assert.Same(p, ExportBoard.Active(grid));
        p.Complete("Saved");
        Assert.Null(ExportBoard.Active(grid));   // the player can export it again
        Assert.Null(ExportBoard.Active(new object()));
        ExportBoard.Clear();
    }

    [Fact]
    public void Expired_cards_drop_off_and_notices_are_short()
    {
        ExportBoard.Clear();
        ExportProgress done = ExportBoard.Add("A", new object());
        done.Complete("Saved");
        ExportBoard.Notice("SHIP EXPORT", "Sit in a ship's cockpit to export it.");
        DateTime now = DateTime.UtcNow;
        Assert.Equal(2, ExportBoard.Current(now).Length);
        Assert.Single(ExportBoard.Current(now + ExportProgress.NoticeShown + TimeSpan.FromSeconds(1)));   // notice gone
        Assert.Empty(ExportBoard.Current(now + ExportProgress.DoneShown + TimeSpan.FromSeconds(1)));
        ExportBoard.Clear();
    }
}

public class TweenTests
{
    [Fact]
    public void Eases_out_to_the_target_and_retargets_without_jumping()
    {
        var t = new Tween(400);
        t.MoveTo(0, now: 10, duration: 1);
        Assert.Equal(400, t.Value(10), 6);
        double half = t.Value(10.5);
        Assert.True(half < 200, "ease-out covers more than half the way in half the time");
        Assert.Equal(0, t.Value(11), 6);
        Assert.False(t.Moving(11));

        // Retarget mid-way: it starts from where it is, not from the old start.
        var u = new Tween(0);
        u.MoveTo(100, 0, 1);
        double at = u.Value(0.5);
        u.MoveTo(200, 0.5, 1);
        Assert.Equal(at, u.Value(0.5), 6);
        Assert.Equal(200, u.Value(1.5), 6);
    }
}
