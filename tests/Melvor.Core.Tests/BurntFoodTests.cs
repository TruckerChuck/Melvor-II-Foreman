using Xunit;

namespace Melvor.Core.Tests;

/// <summary>What burns has to be caught too: the time from nothing, and what a bank's worth makes.</summary>
[Collection(MadeUpGameGroup.Name)]
public class BurntFoodTests
{
    [Fact]
    public void What_burns_is_caught_again()
    {
        using var game = new MadeUpGame(MadeUpGame.With());
        // Nothing burns: 4 s to catch, 3 s to cook.
        Assert.Equal(7, game.Foods.UnitHours("MelvorBase:Fish")!.Value * 3600, 3);
        // Half of it burns: twice of both.
        Assert.Equal(14, game.Foods.UnitHours("MelvorBase:Carp")!.Value * 3600, 3);
    }

    [Fact]
    public void A_bank_cooks_as_many_as_do_not_burn()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["RawCarp"] = 100 }));
        Assert.Equal(50, game.Foods.Get().Rows.First(r => r.Item.Id == "MelvorBase:Carp").Bank!.CanMake, 1.0);
    }

    [Fact]
    public void The_item_page_catches_what_burns_too()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["RawCarp"] = 5 }));
        var root = game.Items.Tree("MelvorBase:Carp", 10, 4, 6, useBank: false, quests: true, automation: false, group: false)!;
        var cook = root.Children!.Single();
        // Ten cooked is twenty on the fire at 3 s; five are in the bank, so fifteen to catch at 4 s.
        Assert.Equal(20, cook.Times!.Value, 6);
        Assert.True(cook.Approximate);
        Assert.Equal(20, cook.Children!.Single().Quantity!.Value, 6);
        Assert.Equal(120, root.Personal!.TotalHours!.Value * 3600, 3);
    }

    [Fact]
    public void The_item_page_keeps_the_recipe_where_nothing_burns()
    {
        using var game = new MadeUpGame(MadeUpGame.With());
        var cook = game.Items.Tree("MelvorBase:Fish", 10, 4, 6, useBank: false, quests: true, automation: false, group: false)!.Children!.Single();
        Assert.Equal(10, cook.Times);
        Assert.NotEqual(true, cook.Approximate);
        Assert.Equal(10, cook.Children!.Single().Quantity);
    }
}
