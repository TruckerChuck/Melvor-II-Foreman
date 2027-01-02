using Melvor.Host;
using Melvor.Host.GameQueue;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>What goes on a skill's toolbelt before a step of the list.</summary>
[Collection(MadeUpGameGroup.Name)]
public class ToolsForTests
{
    private static QueueStepDto Arrows(double hours, string stop = "gain") => new("fletching", "MelvorBase:Arrow", "Arrow", stop, 1000, "MelvorBase:Arrow", Hours: hours);
    private static string On(QueueStepToolsDto s) => string.Join(" ", s.Tools.Select(t => t.Name + (t.Stack ? "*" : "")));

    [Fact]
    public void The_best_of_what_you_own_goes_on()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Log"] = 9000, ["Knife"] = 1, ["SharpKnife"] = 1, ["Brew"] = 100_000, ["Gloves"] = 1 }, belt: new() { ["Tool"] = ("Knife", 1) }));
        var s = Assert.Single(game.Next.ToolsFor(new([new("fishing", "MelvorBase:RawFish", "RawFish", "xp", 100, Hours: 1), Arrows(1)])));
        Assert.Equal((1, "SharpKnife Brew* Gloves"), (s.Index, On(s)));
        // 2 seconds a craft: the knife's 10% less is 1.8, and with the sharp one and the brew it is 0.6.
        Assert.Equal(0.6 / 1.8, s.Hours, 0.02);
        Assert.Equal(["SharpKnife", "Brew", "Gloves"], s.New.Select(n => n.Item.Name));
        Assert.Equal("Knife", s.New[0].Replaces!.Name);
        Assert.Null(s.New[1].Lasts);
        // What gets used up stays in the bank when you say so.
        Assert.Equal("SharpKnife Gloves", On(Assert.Single(game.Next.ToolsFor(new([Arrows(1)], Potions: false)))));
    }

    [Fact]
    public void Potions_count_for_as_long_as_they_last_and_only_once()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Log"] = 90_000, ["Brew"] = 1800 }));
        // 1,800 crafts of 1 second: half an hour of brew, in which an hour of the work gets done.
        var steps = game.Next.ToolsFor(new([Arrows(3), Arrows(2)]));
        var s = Assert.Single(steps);
        Assert.Equal(0.5 + 2, s.Hours, 0.02);
        Assert.Equal(0.5, Assert.Single(s.New).Lasts!.Value, 0.01);
    }

    [Fact]
    public void What_the_list_is_for_stays_in_the_bank()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Log"] = 9000, ["Brew"] = 1800, ["Knife"] = 1 }));
        var s = Assert.Single(game.Next.ToolsFor(new([new("cooking", "MelvorBase:Fish", "Fish", "gain", 5, "MelvorBase:Brew"), Arrows(1)])));
        Assert.Equal("Knife", On(s));
    }
}
