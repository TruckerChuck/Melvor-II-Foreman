using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>Sell or keep knows what the Planner's goals take from the bank.</summary>
[Collection(MadeUpGameGroup.Name)]
public class SellGoalTests
{
    private const string Log = "MelvorBase:Log";

    private static (double Sell, KeepItemDto? Keep) Logs(MadeUpGame game, params SellGoalDto[] goals)
    {
        var s = game.Next.SellOrKeep(goals)!;
        return (s.Sell.FirstOrDefault(x => x.Item.Id == Log)?.Quantity ?? 0, s.Keep.FirstOrDefault(x => x.Item.Id == Log));
    }

    [Fact]
    public void What_a_goal_needs_is_not_sold()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Log"] = 1000, ["Arrow"] = 10 }));
        double without = Logs(game).Sell;
        var (sell, keep) = Logs(game, new SellGoalDto("Arrow ×8,000", [new(Log, 400)]));
        Assert.True(sell <= 600, $"{sell} of 1000, {without} without a goal");
        Assert.Contains(keep!.Why, w => w is { Kind: "goal", Text: "Arrow ×8,000", Quantity: 400 });
        Assert.Equal("goal", keep.Why[0].Kind);
        // Asked again, nothing is counted twice, and a goal that's gone holds nothing.
        Assert.Equal(sell, Logs(game, new SellGoalDto("Arrow ×8,000", [new(Log, 400)])).Sell);
        Assert.Equal(without, Logs(game).Sell);
    }

    [Fact]
    public void A_goal_for_all_of_it_keeps_all_of_it()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Log"] = 1000 }));
        Assert.Equal(0, Logs(game, new SellGoalDto("Arrow ×40,000", [new(Log, 2000)])).Sell);
    }
}
