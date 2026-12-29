using Melvor.Host.GameQueue;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>What is made before a list's fights begin: food, arrows and runes for hours, from the bank first.</summary>
[Collection(MadeUpGameGroup.Name)]
public class QueueStockTests
{
    private static QueueStepDto Fight(string enemy, double kills, QueueOutfitDto? set = null) => new("combat", "MelvorBase:" + enemy, enemy, "actions", kills, Fight: "enemy", Set: set);

    [Fact]
    public void Enough_for_the_list_is_enough()
    {
        using var game = new MadeUpGame(MadeUpGame.With());
        var stock = game.Stock.Check(new([Fight("Cloth", 20)]));
        Assert.Empty(stock.Short);
        Assert.Empty(stock.Steps);
    }

    [Fact]
    public void Food_that_runs_out_is_caught_and_cooked_for_hours()
    {
        using var game = new MadeUpGame(MadeUpGame.With(fish: 1));
        var fight = game.Sim.QueueFight("enemy", "MelvorBase:Cloth", null)!;
        Assert.True(fight.FoodPerHour > 0);
        var stock = game.Stock.Check(new([Fight("Cloth", fight.KillsPerHour)], 8));
        var food = Assert.Single(stock.Short);
        Assert.True(food.Food);
        Assert.Equal("MelvorBase:Fish", food.Item.Id);
        Assert.Equal(fight.FoodPerHour, food.Need, fight.FoodPerHour * 0.01);
        // An hour of fighting, and there is food for eight.
        Assert.InRange(food.Make, fight.FoodPerHour * 8 - 2, fight.FoodPerHour * 8 + 1);
        Assert.Equal(8, food.Lasts, 0.1);
        var cook = Assert.Single(stock.Steps);
        Assert.Equal("cooking", cook.Segments[0].Skill);
        Assert.Equal("fishing", Assert.Single(cook.Children).Segments[0].Skill);
        // Only for the list.
        Assert.Equal(food.Need * 1.1, Assert.Single(game.Stock.Check(new([Fight("Cloth", fight.KillsPerHour)], 0)).Short).Make + 1, 2.0);
    }

    [Fact]
    public void What_the_bank_can_cook_is_not_caught()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["RawFish"] = 100000 }, fish: 1));
        var stock = game.Stock.Check(new([Fight("Cloth", 1000)]));
        Assert.Empty(Assert.Single(stock.Steps).Children);
        Assert.Null(Assert.Single(stock.Short).Other);
    }

    [Fact]
    public void Another_food_the_bank_can_cook_is_told()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["RawEel"] = 100000 }, fish: 1));
        var other = Assert.Single(game.Stock.Check(new([Fight("Cloth", 1000)])).Short).Other;
        Assert.Equal("MelvorBase:Eel", other?.Item.Id);
        Assert.True(other!.FromBank);
    }

    [Fact]
    public void Arrows_are_made_when_there_is_what_they_are_made_of()
    {
        QueueOutfitDto Bow(MadeUpGame game) => game.Sim.QueueOutfit(new([new("MelvorBase:Weapon", "MelvorBase:Bow"), new("MelvorBase:Ammo", "MelvorBase:Arrow"), new("MelvorBase:Torso", "MelvorBase:Plate")], "MelvorBase:Accurate", null))!;
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Bow"] = 1, ["Arrow"] = 20, ["Log"] = 100000 }, fish: 100000));
        var arrows = Assert.Single(game.Stock.Check(new([Fight("Cloth", 500, Bow(game))])).Short);
        Assert.False(arrows.Food);
        Assert.Equal("MelvorBase:Arrow", arrows.Item.Id);
        Assert.Null(arrows.Cannot);
        Assert.False(arrows.Worn);
        // Nothing to make them of: said, and not planned.
        using var none = new MadeUpGame(MadeUpGame.With(new() { ["Bow"] = 1, ["Arrow"] = 20 }, fish: 100000));
        var stock = none.Stock.Check(new([Fight("Cloth", 500, Bow(none))]));
        Assert.NotNull(Assert.Single(stock.Short).Cannot);
        Assert.Empty(stock.Steps);
    }
}
