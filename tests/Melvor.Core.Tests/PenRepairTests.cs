using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>What the pens' repairs take over a plan, with what the player has against wear.</summary>
[Collection(MadeUpGameGroup.Name)]
public class PenRepairTests
{
    private static double LogsPerHour(params string[] bought)
    {
        using var game = new MadeUpGame(MadeUpGame.With(bought: bought.ToDictionary(b => b, _ => 1), hens: 2));
        var id = game.Plans.Start(new PlanRequestDto([new PlanGoalDto("fish", "item", Item: "MelvorBase:RawFish", Quantity: 5000)])).JobId;
        for (int i = 0; i < 400 && !game.Plans.Status(id)!.Finished; i++) Thread.Sleep(25);
        var done = game.Plans.Status(id)!;
        Assert.Null(done.Error);
        var plan = done.Result!;
        return plan.RanchUpkeep!.Single(u => u.Kind == "Maintenance").Items.Single().Quantity / plan.TotalHours;
    }

    [Fact]
    public void A_pen_is_repaired_every_25_hours() => Assert.Equal(4, LogsPerHour(), 6);

    [Fact]
    public void Wear_that_is_skipped_is_not_repaired() => Assert.Equal(3, LogsPerHour("SturdyPens"), 6);

    [Fact]
    public void A_pen_that_wears_slower_is_repaired_less() => Assert.Equal(2.4, LogsPerHour("SturdyPens", "SlowRot"), 6);
}
