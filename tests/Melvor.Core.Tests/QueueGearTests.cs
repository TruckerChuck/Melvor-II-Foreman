using Melvor.Host;
using Melvor.Host.GameQueue;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>What the queue puts on for a plan's fights and for each Slayer task, by what the monster is weak to.</summary>
[Collection(MadeUpGameGroup.Name)]
public class QueueGearTests
{
    private const string Shell = "MelvorBase:Shell", Cloth = "MelvorBase:Cloth";

    private static string? In(QueueOutfitDto? set, string slot) => set?.Gear.FirstOrDefault(g => g.Slot == "MelvorBase:" + slot)?.Id?["MelvorBase:".Length..];
    private static QueueGearDto Ask(MadeUpGame game, QueueGearAskDto ask) => Assert.Single(game.Sim.QueueGears([ask]).Fights);

    [Fact]
    public void A_fight_is_fought_in_what_the_monster_is_weak_to()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Mallet"] = 1 }));
        var shell = Ask(game, new(Shell));
        Assert.True(shell.Worn.Ok);
        Assert.Equal("Mallet", In(shell.BestSet, "Weapon"));
        Assert.Equal("MelvorBase:Crush", shell.BestSet!.Stance);
        Assert.Equal("Plate", In(shell.BestSet, "Torso"));
        Assert.True(shell.BestRate > shell.WornRate * 1.2, $"{shell.WornRate:0} -> {shell.BestRate:0}");
        // The sword is right for this one: nothing to change.
        Assert.Null(Ask(game, new(Cloth)).BestSet);
    }

    [Fact]
    public void What_a_saved_outfit_holds_is_not_put_on()
    {
        using var game = new MadeUpGame(MadeUpGame.With(stored: new() { ["Weapon"] = ("Mallet", 1) }));
        Assert.Null(Ask(game, new(Shell)).BestSet);
    }

    [Fact]
    public void With_nothing_on_the_set_comes_from_the_bank()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Sword"] = 1, ["Mallet"] = 1, ["Plate"] = 1 }, worn: []));
        Assert.Equal("Mallet", In(Ask(game, new(Shell)).BestSet, "Weapon"));
        var cloth = Ask(game, new(Cloth)).BestSet;
        Assert.Equal("Sword", In(cloth, "Weapon"));
        Assert.Equal("Plate", In(cloth, "Torso"));
    }

    [Fact]
    public void A_task_that_names_a_style_or_stance_is_fought_in_it()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Mallet"] = 1, ["Bow"] = 1, ["Arrow"] = 12000 }));
        var crush = Ask(game, new(Cloth, Stance: "MelvorBase:Crush"));
        Assert.False(crush.Fits);
        Assert.Equal("Mallet", In(crush.BestSet, "Weapon"));
        var ranged = Ask(game, new(Cloth, Style: "MelvorBase:Ranged"));
        Assert.False(ranged.Fits);
        Assert.Equal("Bow", In(ranged.BestSet, "Weapon"));
        Assert.Equal("Arrow", In(ranged.BestSet, "Ammo"));
        // For a skill's XP: the stance that trains it.
        Assert.Equal("MelvorBase:Crush", Ask(game, new(Cloth, Trains: "MelvorBase:Strength")).BestSet?.Stance);
        Assert.Null(Ask(game, new(Cloth, Trains: "MelvorBase:Attack")).BestSet);
    }

    [Fact]
    public void Arrows_that_last_go_before_a_handful_of_better_ones()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Bow"] = 1, ["Arrow"] = 20, ["Dart"] = 12000 }));
        Assert.Equal("Dart", In(Ask(game, new(Cloth, Style: "MelvorBase:Ranged", Kills: 500)).BestSet, "Ammo"));
    }

    [Fact]
    public void Arrows_that_would_run_out_and_that_you_cannot_make_are_no_set()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Bow"] = 1, ["Arrow"] = 20 }));
        var ranged = Ask(game, new(Cloth, Style: "MelvorBase:Ranged", Kills: 500));
        Assert.Null(ranged.BestSet);
        Assert.False(ranged.Fits);
    }

    [Fact]
    public void What_could_kill_you_in_everything_has_no_set()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Mallet"] = 1 }));
        var ogre = Ask(game, new("MelvorBase:Ogre"));
        Assert.False(ogre.Worn.Ok);
        Assert.Null(ogre.BestSet);
    }

    [Fact]
    public void Armour_from_the_bank_can_make_a_fight_safe()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Plate"] = 1, ["Mallet"] = 1 }, worn: new() { ["Weapon"] = ("Sword", 1), ["Torso"] = ("Shirt", 1) }));
        Assert.Equal("Plate", In(Ask(game, new(Shell)).BestSet, "Torso"));
    }

    [Fact]
    public void Each_monster_of_a_master_gets_its_own_set()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Mallet"] = 1 }, tasks: new() { ["Ann"] = ("Shell", 20, 5) }));
        var sets = game.Sim.QueueSets("Ann")!;
        Assert.NotNull(sets.Each);
        Assert.True(sets.EachNet > sets.BestNet * 1.02, $"{sets.BestNet:0} -> {sets.EachNet:0}");
        Assert.Equal("Mallet", In(sets.Tasks!.Single(t => t.Enemy.Id == Shell).Set, "Weapon"));
        Assert.Null(sets.Tasks!.Single(t => t.Enemy.Id == Cloth).Set);
    }

    [Fact]
    public void A_set_never_asks_for_a_style_its_weapon_does_not_have()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Mallet"] = 1 }));
        // The game can't pick Crush with a sword, and would leave the whole fight out for it.
        var asked = new QueueOutfitDto([new("MelvorBase:Weapon", "MelvorBase:Sword"), new("MelvorBase:Torso", "MelvorBase:Plate")], "MelvorBase:Crush", null);
        Assert.Equal("MelvorBase:Stab", game.Sim.QueueOutfit(asked)!.Stance);
    }

    // The Planner keeps the loadouts it searched: they were kept after you sold the sword they were for, or picked another food.
    [Fact]
    public void The_planner_searches_again_when_your_gear_or_food_changes()
    {
        static string Key(Dictionary<string, int> bank, string food = "Fish")
        {
            using var game = new MadeUpGame(MadeUpGame.With(bank, food: food));
            return game.Plans.Inputs([], true).Signature;
        }
        string with = Key(new() { ["Mallet"] = 1, ["Arrow"] = 500 });
        Assert.NotEqual(with, Key(new() { ["Arrow"] = 500 }));
        Assert.NotEqual(with, Key(new() { ["Mallet"] = 1, ["Arrow"] = 500 }, "Eel"));
        // Not for a few arrows shot, or for something that isn't gear.
        Assert.Equal(with, Key(new() { ["Mallet"] = 1, ["Arrow"] = 400, ["Log"] = 7 }));
    }
}
