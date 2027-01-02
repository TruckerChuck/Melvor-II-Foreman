using Melvor.Core.Index;
using Melvor.Host;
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

    private static QueueStock.Use Use(double have, double late = 1, double hours = 2) => new("Jack", "Arrow", 100, hours, have, late);

    // One drop in 600 kills takes longer than 660 in 1 fight out of 3. There were arrows for 660.
    [Fact]
    public void A_fight_for_one_rare_drop_has_arrows_for_bad_luck_too()
    {
        Assert.Null(QueueStock.Lack([Use(230)], 8));
        var (need, make, lasts) = QueueStock.Lack([Use(230, 3)], 8)!.Value;
        Assert.Equal(200, need);
        Assert.Equal(570, make);
        Assert.Equal(8, lasts, 6);
        Assert.Null(QueueStock.Lack([Use(600, 3)], 8));
        // Never for more hours of bad luck than you asked for: 100 hours for a drop could be 300.
        Assert.Null(QueueStock.Lack([Use(11_801, 3, 100)], 8));
        Assert.NotNull(QueueStock.Lack([Use(11_700, 3, 100)], 8));
        // Just enough is just enough.
        Assert.Null(QueueStock.Lack([Use(221, 3)], 0));
        // Two of them aren't both that unlucky.
        Assert.Null(QueueStock.Lack([Use(1000, 3), Use(1000, 3)], 24));
        Assert.NotNull(QueueStock.Lack([Use(900, 3), Use(900, 3)], 24));
    }

    [Fact]
    public void Food_for_a_fight_for_a_drop_allows_for_bad_luck()
    {
        static (double Need, int Short) For(Func<double, double> fish, string stop)
        {
            using var any = new MadeUpGame(MadeUpGame.With());
            var fight = any.Sim.QueueFight("enemy", "MelvorBase:Cloth", null)!;
            double hours = 50 / fight.KillsPerHour, eaten = fight.FoodPerHour * hours;
            using var game = new MadeUpGame(MadeUpGame.With(fish: (int)Math.Ceiling(fish(eaten))));
            var step = Fight("Cloth", 50) with { Stop = stop, Amount = stop == "gain" ? 1 : 50, Item = "MelvorBase:Gourd", Hours = hours };
            return (eaten, game.Stock.Check(new([step])).Short.Count);
        }
        Assert.Equal(1, For(x => 1.5 * x + 1, "gain").Short);
        Assert.Equal(0, For(x => 3.1 * x + 1, "gain").Short);
        // Fifty kills are fifty kills.
        Assert.Equal(0, For(x => 1.5 * x + 1, "actions").Short);
    }

    // An older queue leaves the arrows you wear as they are, so the bank's don't count for a fight that begins with a few.
    [Fact]
    public void An_older_queue_has_only_the_arrows_you_wear()
    {
        var worn = new Dictionary<string, (string, int)> { ["Weapon"] = ("Bow", 1), ["Torso"] = ("Plate", 1), ["Ammo"] = ("Arrow", 20) };
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Arrow"] = 50000 }, worn: worn, fish: 100000));
        var steps = new[] { Fight("Cloth", 500, game.Sim.QueueOutfit(null)) };
        Assert.Empty(game.Stock.Check(new(steps)).Short);
        var arrows = Assert.Single(new QueueStock(game.Sim, game.Foods, game.Save, new Lookups(game.Data, ReverseIndex.Build(game.Data))) { Plan = game.Plans.Make, FillsUp = () => false }.Check(new(steps)).Short);
        Assert.Equal(20, arrows.Have);
        Assert.True(arrows.Worn);
    }
}
