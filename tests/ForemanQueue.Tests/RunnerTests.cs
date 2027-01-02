using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ForemanQueue;

/// <summary>What the queue in the game does with a list, on a stand-in for the game.</summary>
public class RunnerTests
{
    private static Outfit Set(string weapon, string stance, string? ammo = null) => new()
    {
        Gear = [new() { Slot = "Weapon", Id = weapon, Name = weapon }, new() { Slot = "Ammo", Id = ammo, Name = ammo ?? "", Stack = ammo is not null }], Stance = stance,
    };
    private static List<Named> Foes(params string[] ids) => [.. ids.Select(i => new Named { Id = i, Name = i })];
    private static Step Slayer(int tasks) => new() { Skill = "Combat", Fight = "slayer", Row = "Ann", Name = "Ann", Stop = "actions", Amount = tasks, Safe = Foes("Shell", "Cloth", "Wisp") };
    private static Step Cook(double n, string item = "Fish") => new() { Skill = "Cooking", Row = item, Name = item, Stop = "gain", Item = item, Amount = n };
    private static Plan List(params Step[] steps) => new() { Id = "1", Start = true, KeepGoing = false, Steps = [.. steps], Gear = [new() { Id = "Sword", Name = "Sword" }], Set = Set("Sword", "Stab") };

    private static World With(params (string, int)[] tasks)
    {
        var w = new World(tasks);
        w.Wear("Weapon", "Sword", 1);
        w.Have("Mallet", 1);
        w.Have("Fish", 100);
        w.Eat("Fish");
        return w;
    }

    [Fact]
    public void Each_task_is_fought_in_its_own_set_from_the_first_blow()
    {
        var w = With(("Shell", 5), ("Cloth", 5), ("Shell", 5));
        var step = Slayer(3);
        step.Sets = new() { ["Shell"] = Set("Mallet", "Crush") };
        w.Runner.Load(List(step));
        w.Run(60);
        Assert.Equal(15, w.Kills.Count);
        Assert.All(w.Kills.Take(5), k => Assert.Equal("Shell:Mallet:Crush", k));
        // No set of its own: back in what the list was made with.
        Assert.All(w.Kills.Skip(5).Take(5), k => Assert.Equal("Cloth:Sword:Stab", k));
        Assert.All(w.Kills.Skip(10), k => Assert.Equal("Shell:Mallet:Crush", k));
        Assert.Equal([null], w.Runner.Status().Ended);
    }

    [Fact]
    public void Two_tasks_in_a_row_in_the_same_set_change_nothing()
    {
        var w = With(("Shell", 5), ("Shell", 5));
        var step = Slayer(2);
        step.Sets = new() { ["Shell"] = Set("Mallet", "Crush") };
        w.Runner.Load(List(step));
        w.Run(2);
        int changes = w.Combat.ItemEquipping.Changes;
        w.Run(30);
        Assert.Equal(10, w.Kills.Count);
        Assert.Equal(changes, w.Combat.ItemEquipping.Changes);
    }

    [Fact]
    public void Arrows_that_run_out_are_made_and_put_on_and_the_same_task_goes_on()
    {
        var w = With(("Wisp", 90));
        w.Have("Bow", 1);
        w.Have("Arrow", 30);
        var step = Slayer(1);
        step.Sets = new() { ["Wisp"] = Set("Bow", "Accurate", "Arrow") };
        step.Needs = [0, 1];
        // Nothing to make yet for either: they're steps the fight comes back to.
        w.Runner.Load(List(Cook(10), Cook(10, "Arrow"), step));
        w.Run(600);
        Assert.Equal(90, w.Kills.Count);
        Assert.All(w.Kills, k => Assert.Equal("Wisp:Bow:Accurate", k));
        Assert.Equal([null, null, null], w.Runner.Status().Ended);
        // Arrows were short, not fish: only arrows were made more of.
        Assert.Equal(110 - 90 / 5, w.Count("Fish"));
    }

    // A costume of three drops, all shot with the same arrows. They ran out in the first fight, and the other two were left out.
    [Fact]
    public void Three_fights_for_a_drop_with_too_few_arrows_all_get_done_and_stop_at_the_drop()
    {
        var w = With();
        w.Have("Bow", 1);
        w.Have("Arrow", 10);
        w.Drops["Shell"] = ("Pumpkin", 2, 45);
        w.Drops["Cloth"] = ("Gel", 1, 40);
        w.Drops["Wisp"] = ("Map", 1, 35);
        Step For(string enemy, string item, params int[] needs) => new() { Skill = "Combat", Fight = "enemy", Row = enemy, Area = "Meadow", Name = enemy, Stop = "gain", Item = item, Amount = 1, Set = Set("Bow", "Accurate", "Arrow"), Needs = [.. needs] };
        w.Runner.Load(List(Cook(20, "Arrow"), For("Shell", "Pumpkin", 0), For("Cloth", "Gel", 0), For("Wisp", "Map", 0)));
        w.Run(600);
        Assert.Equal([null, null, null, null], w.Runner.Status().Ended);
        // Not a kill more than it took, also when the drop brought two.
        Assert.Equal((45, 40, 35), (w.Kills.Count(k => k.StartsWith("Shell")), w.Kills.Count(k => k.StartsWith("Cloth")), w.Kills.Count(k => k.StartsWith("Wisp"))));
        Assert.Equal(2, w.Count("Pumpkin"));
        // What happened with a queue that can't go back: the first ends without its drop, and the rest without a shot.
        var old = With();
        old.Have("Bow", 1);
        old.Have("Arrow", 10);
        old.Runner.Load(List(Cook(20, "Arrow"), For("Shell", "Pumpkin"), For("Cloth", "Gel"), For("Wisp", "Map")));
        old.Run(600);
        Assert.Equal([null, "out of Arrow", "you don't have Arrow any more", "you don't have Arrow any more"], old.Runner.Status().Ended);
    }

    [Fact]
    public void Food_that_runs_out_is_cooked_before_you_die()
    {
        var w = With(("Cloth", 400));
        w.Have("Fish", -90);
        var step = Slayer(1);
        step.Needs = [0];
        w.Runner.Load(List(Cook(10), step));
        w.Run(2000);
        Assert.Equal(400, w.Kills.Count);
        Assert.True(w.Combat.Player.GlobalHealth.Current > 0);
        Assert.Equal([null, null], w.Runner.Status().Ended);
    }

    [Fact]
    public void Without_a_way_to_make_more_the_fight_ends_and_says_so()
    {
        var w = With(("Wisp", 90));
        w.Have("Bow", 1);
        w.Have("Arrow", 30);
        var step = Slayer(1);
        step.Set = Set("Bow", "Accurate", "Arrow");
        w.Runner.Load(List(step));
        w.Run(200);
        Assert.Equal(30, w.Kills.Count);
        Assert.Equal(["out of Arrow"], w.Runner.Status().Ended);
    }

    [Fact]
    public void More_arrows_from_the_bank_go_on_with_the_ones_you_wear()
    {
        var w = With();
        w.Wear("Weapon", "Bow", 1);
        w.Wear("Ammo", "Arrow", 5);
        w.Have("Arrow", 40);
        w.Runner.Load(List(new Step { Skill = "Combat", Fight = "enemy", Row = "Shell", Area = "Meadow", Name = "Shell", Stop = "actions", Amount = 40, Set = Set("Bow", "Accurate", "Arrow") }));
        w.Run(80);
        Assert.Equal(40, w.Kills.Count);
        Assert.Equal([null], w.Runner.Status().Ended);
    }

    [Fact]
    public void A_fight_without_a_set_gets_back_what_you_wore()
    {
        var w = With();
        Step Fight(string enemy, Outfit? set) => new() { Skill = "Combat", Fight = "enemy", Row = enemy, Area = "Meadow", Name = enemy, Stop = "actions", Amount = 3, Set = set };
        w.Runner.Load(List(Fight("Shell", Set("Mallet", "Crush")), Fight("Cloth", null)));
        w.Run(30);
        Assert.Equal(["Shell:Mallet:Crush", "Shell:Mallet:Crush", "Shell:Mallet:Crush", "Cloth:Sword:Stab", "Cloth:Sword:Stab", "Cloth:Sword:Stab"], w.Kills);
    }

    // "As many as food and ammo allow", with food made before it: it went back for more every time, so nothing after it ever came up.
    [Fact]
    public void A_fight_until_the_food_is_gone_ends_when_it_is_gone()
    {
        var w = With(Enumerable.Repeat(("Cloth", 50), 400).ToArray());
        w.Have("Fish", -90);
        var step = Slayer(0);
        (step.Stop, step.Needs) = ("out", [0]);
        w.Runner.Load(List(Cook(10), step, Cook(10, "Arrow")));
        w.Run(4000);
        Assert.Equal([null, null, null], w.Runner.Status().Ended);
        Assert.InRange(w.Kills.Count, 100, 130);
    }

    private static Step In(string group, double ticks, Step step) { (step.Group, step.Limit) = (group, ticks / 3600); return step; }

    // A tick is a second here. A drop that won't come, with what it needs made first, and a fight after it.
    [Fact]
    public void A_goal_with_a_time_limit_is_left_when_its_time_is_up()
    {
        var w = With();
        var drop = new Step { Skill = "Combat", Fight = "enemy", Row = "Shell", Area = "Meadow", Name = "Shell", Stop = "gain", Item = "Pumpkin", Amount = 1, Needs = [0] };
        w.Runner.Load(List(In("a", 100, Cook(50)), In("a", 100, drop), In("a", 100, Cook(20, "Gel")), new Step { Skill = "Combat", Fight = "enemy", Row = "Cloth", Area = "Meadow", Name = "Cloth", Stop = "actions", Amount = 7 }));
        w.Run(130);
        var s = w.Runner.Status();
        Assert.Null(s.Ended[0]);
        Assert.StartsWith("moved on after", s.Ended[1]);
        // What came after the drop was for that goal too.
        Assert.StartsWith("moved on after", s.Ended[2]);
        Assert.InRange(w.Kills.Count(k => k.StartsWith("Shell")), 85, 97);
        Assert.Equal(7, w.Kills.Count(k => k.StartsWith("Cloth")));
        Assert.Equal(0, w.Count("Gel"));
        Assert.Equal(4, s.Times.Count);
        Assert.NotNull(s.Began);
    }

    [Fact]
    public void A_goal_that_is_there_in_time_ends_as_always_and_the_next_has_its_own_time()
    {
        var w = With();
        w.Runner.Load(List(In("a", 12, Cook(100, "Gel")), In("b", 12, Cook(100, "Map"))));
        w.Run(60);
        Assert.Equal([null, null], w.Runner.Status().Ended);
        Assert.Equal((100, 100), (w.Count("Gel"), w.Count("Map")));
    }

    [Fact]
    public void The_time_a_goal_had_is_kept_with_the_save()
    {
        var w = With();
        var plan = List(In("a", 50, Cook(10_000, "Gel")));
        w.Runner.Load(plan);
        w.Run(30);
        var kept = w.Runner.Snapshot()!.Value.Progress;
        var later = With();
        later.Runner.Load(plan, kept);
        later.Run(100);
        Assert.InRange(later.Count("Gel"), 150, 250);
        Assert.StartsWith("moved on after", later.Runner.Status().Ended[0]);
    }

    private static Worn Tool(string id, string slot, bool stack = false) => new() { Id = id, Name = id, Slot = slot, Stack = stack };

    [Fact]
    public void Tools_and_potions_go_on_before_a_step_and_others_before_the_next()
    {
        var w = With();
        foreach (var (item, n) in new[] { ("Brew", 30), ("Tonic", 5), ("Knife", 1), ("Spoon", 1) }) w.Have(item, n);
        var first = Cook(50, "Gel");
        first.Tools = [Tool("Brew", "Potion", true), Tool("Knife", "Tool2")];
        var second = Cook(50, "Map");
        second.Tools = [Tool("Tonic", "Potion", true), Tool("Knife", "Tool2"), Tool("Spoon", "Tool1")];
        w.Runner.Load(List(first, second));
        w.Run(3);
        Assert.Equal("Brew30 - Knife", w.Tools);
        w.Run(20);
        Assert.Equal("Tonic5 Spoon Knife", w.Tools);
        Assert.Equal(30, w.Count("Brew"));
        Assert.Equal([null, null], w.Runner.Status().Ended);
        Assert.Empty(w.Runner.Status().Notes);
    }

    [Fact]
    public void A_tool_that_is_gone_or_a_game_without_this_toolbelt_stops_nothing()
    {
        var w = With();
        var step = Cook(50, "Gel");
        step.Tools = [Tool("Knife", "Tool1")];
        w.Runner.Load(List(step));
        w.Run(20);
        Assert.Equal([null], w.Runner.Status().Ended);
        Assert.Contains("Knife didn't go on", Assert.Single(w.Runner.Status().Notes));

        var other = With();
        other.Have("Knife", 1);
        other.Kitchen.Remove("ToolbeltEquipping");
        other.Runner.Load(List(step));
        other.Run(20);
        Assert.Equal([null], other.Runner.Status().Ended);
        Assert.Contains("another toolbelt", Assert.Single(other.Runner.Status().Notes));
    }
}
