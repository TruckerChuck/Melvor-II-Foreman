using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>The arithmetic of "What next" and "While you're away", on made-up calculator rows.</summary>
public class NextMathTests
{
    private static ObjectRefDto Item(string id) => new(id, "Item", id, null);

    private static ItemRateDto Rate(string id, double perHour, string when = "per action") => new(Item(id), perHour, 1, 1, when);

    private static CalcRowDto Row(string id, double xp, ItemRateDto[]? gives = null, ItemRateDto[]? costs = null, string? risk = null, bool unlocked = true,
        double xpPer = 0, string xpName = "XP per action") =>
        new(id, id, null, null, 1, null, unlocked, new Dictionary<string, double?> { ["xp"] = xp }, gives ?? [], costs ?? [],
            xpPer > 0 ? [new StatDto2(xpName, xpPer, "", [])] : [], Risk: risk);

    private static double NoBank(string item) => 0;
    private static double? NoSource(string item) => null;
    private static double OneGp(string item) => 1;

    /// <summary>A bank, and hours to get one of anything it lacks (null: it can't be had).</summary>
    private static Stock Bank(Func<string, double> bank, Func<string, double?> hours) =>
        new(bank, item => hours(item) is { } h ? new ItemWay(h, new Dictionary<string, double>()) : null);

    [Fact]
    public void Best_leaves_out_what_can_kill_you_and_what_is_locked()
    {
        var best = NextMath.Best([Row("deadly", 900, risk: "deadly"), Row("locked", 800, unlocked: false), Row("fine", 500)], Bank(NoBank, NoSource), OneGp);
        Assert.Equal("fine", best.XpRow?.Id);
        Assert.Equal(500, best.Xp);
    }

    [Fact]
    public void What_a_guild_task_counts_of_a_row_is_its_worth_or_what_it_keeps()
    {
        var wands = Row("wand", 100, gives: [Rate("wand", 10), Rate("rune", 5)]);
        Assert.Equal(3265, NextMath.Uncounted("ActionGainItemValue", null, i => i == "wand" ? 326 : 1)!(wands), 6);
        Assert.Equal(0, NextMath.Uncounted("ArtisanPreserveItem", null, OneGp)!(wands), 6);
        // One item's worth, or anything a goal stands for: planned another way.
        Assert.Null(NextMath.Uncounted("ActionGainItemValue", "MelvorBase:FireWand", OneGp));
        Assert.Null(NextMath.Uncounted("ArtisanCreateRecipe", null, OneGp));
        Assert.Null(NextMath.Uncounted(null, null, OneGp));
    }

    [Fact]
    public void Best_counts_the_time_to_get_materials()
    {
        // 1,000 XP an hour from 100 ore, which take an hour to mine: 500 XP an hour in the long run, so 600 is better.
        var smelt = Row("smelt", 1000, costs: [Rate("ore", 100)]);
        double? hours(string item) => 0.01;
        Assert.Equal("chop", NextMath.Best([smelt, Row("chop", 600)], Bank(NoBank, hours), OneGp).XpRow?.Id);
        // With the hour's ore in the bank there's nothing to wait for.
        Assert.Equal("smelt", NextMath.Best([smelt, Row("chop", 600)], Bank(_ => 100, hours), OneGp).XpRow?.Id);
        // Ore that can't be had: the row can't be kept up at all.
        Assert.Equal("chop", NextMath.Best([smelt, Row("chop", 600)], Bank(NoBank, NoSource), OneGp).XpRow?.Id);
    }

    [Fact]
    public void A_potion_costs_gp_but_never_stops_the_action()
    {
        var row = Row("mine", 100, gives: [Rate("ore", 50)], costs: [Rate("potion", 20, "toolbelt: 5 in bank, lasts 15 min")]);
        Assert.Equal(0, NextMath.MaterialHours(row, Bank(NoBank, NoSource)));
        Assert.Equal(30, NextMath.Profit(row, OneGp));
        Assert.Equal(8, NextMath.Project(_ => row, 8, 1, 0, _ => 1e9, NoBank).Hours);
    }

    [Fact]
    public void A_shortfall_is_made_from_what_the_bank_has_all_the_way_down()
    {
        // A spear takes a head (6 min), a head two bars (3 min), a bar one ore (1 min to smelt, 1 to mine).
        var ways = new Dictionary<string, ItemWay>
        {
            ["head"] = new(0.1, new Dictionary<string, double> { ["bar"] = 2 }),
            ["bar"] = new(1 / 60.0, new Dictionary<string, double> { ["ore"] = 1 }),
            ["ore"] = new(1 / 60.0, new Dictionary<string, double>()),
        };
        double? hours(double heads, double bars) => new Stock(i => i == "head" ? heads : i == "bar" ? bars : 0, ways.GetValueOrDefault).Hours([("head", 10)]);
        Assert.Equal(0, hours(10, 0));
        Assert.Equal(1, hours(0, 20)!.Value, 6);
        Assert.Equal(1 + 20 * 2 / 60.0, hours(0, 0)!.Value, 6);
        Assert.Null(new Stock(NoBank, ways.GetValueOrDefault).Hours([("herb", 1)]));
    }

    [Fact]
    public void A_recipe_you_hold_everything_for_beats_the_way_that_is_quickest_from_nothing()
    {
        // Dough: stolen in 2 min each, or mixed in 1 min from flour that takes 10 min to get.
        var flour = new ItemWay(1 / 60.0, new Dictionary<string, double> { ["flour"] = 1 });
        ItemWay? way(string item) => item == "dough" ? new(2 / 60.0, new Dictionary<string, double>()) : new(10 / 60.0, new Dictionary<string, double>());
        double? hours(double have) => new Stock(i => i == "flour" ? have : 0, way, i => i == "dough" ? [flour] : []).Hours([("dough", 60)]);
        Assert.Equal(1, hours(60)!.Value, 6);
        // Not enough flour for all of it: back to stealing.
        Assert.Equal(2, hours(59)!.Value, 6);
        Assert.Equal(2, hours(0)!.Value, 6);
        // The flour is only there once.
        Assert.Equal(1 + 2, new Stock(i => i == "flour" ? 60 : 0, way, i => i == "dough" ? [flour] : []).Hours([("dough", 60), ("dough", 60)])!.Value, 6);
    }

    [Fact]
    public void Taking_from_the_stock_leaves_less_and_asking_does_not()
    {
        var stock = Bank(_ => 10, _ => 1);
        Assert.Equal(0, stock.Hours([("log", 8)]));
        Assert.Equal(0, stock.Hours([("log", 8)], take: true));
        Assert.Equal(2, stock.Have("log"));
        Assert.Equal(6, stock.Hours([("log", 8)]));
    }

    /// <summary>1,000 XP a level, to keep the sums easy.</summary>
    private static double Thousand(int level) => (level - 1) * 1000;

    private static CalcRowDto At(CalcRowDto r, int level, int now) => r with { LevelRequired = level, Unlocked = level <= now };

    [Fact]
    public void A_route_changes_to_what_a_level_opens()
    {
        var way = NextMath.Route(l => [At(Row("oak", 1000), 1, l), At(Row("teak", 2000), 3, l)], 1, 500, 5, Thousand, Bank(NoBank, NoSource));
        Assert.Equal(["oak", "teak"], way.Legs.Select(l => l.Row.Id));
        Assert.Equal((1, 3, 3, 5), (way.Legs[0].From, way.Legs[0].To, way.Legs[1].From, way.Legs[1].To));
        Assert.Equal(1.5 + 1, way.Hours, 6);
        Assert.Null(way.Stuck);
    }

    [Fact]
    public void A_route_leaves_out_what_can_kill_you()
    {
        var way = NextMath.Route(_ => [Row("deadly", 9000, risk: "deadly"), Row("fine", 1000)], 1, 0, 3, Thousand, Bank(NoBank, NoSource));
        Assert.Equal("fine", Assert.Single(way.Legs).Row.Id);
    }

    [Fact]
    public void A_route_counts_getting_materials()
    {
        // 4,000 XP an hour, but its 400 ore take 40 hours to mine: 1,000 XP an hour for nothing wins.
        var smith = Row("smith", 4000, costs: [Rate("ore", 400)], xpPer: 10);
        CalcRowDto[] rows = [smith, Row("chop", 1000)];
        Assert.Equal("chop", Assert.Single(NextMath.Route(_ => rows, 1, 0, 3, Thousand, Bank(NoBank, _ => 0.1)).Legs).Row.Id);
        // Mined in no time, it's worth getting the ore, and the route says how much.
        var got = Assert.Single(NextMath.Route(_ => rows, 1, 0, 3, Thousand, Bank(_ => 50, _ => 0.001)).Legs);
        Assert.Equal(("smith", 200, 150), (got.Row.Id, Math.Round(got.Actions), Math.Round(got.Get["ore"].Quantity)));
        Assert.Equal(0.15, got.GetHours, 6);
    }

    [Fact]
    public void A_potion_has_to_bring_more_than_the_time_to_make_it()
    {
        // 14% more XP, and an hour uses 1,200 mitts.
        var with = Row("cook", 1140, costs: [Rate("mitts", 1200, "toolbelt: what-if")]);
        double xp(double hoursEach, string? makes = "mitts") => NextMath.Best([with], new Stock(NoBank, _ => new ItemWay(hoursEach, new Dictionary<string, double>())), _ => 0, makes).Xp;
        Assert.Equal(1200, NextMath.UsesOf(with, "mitts"));
        Assert.Equal(1140, xp(1, makes: null), 6);
        // 15 minutes to make an hour's worth: worse than the 1,000 without them. In 3 minutes they pay.
        Assert.Equal(1140 / 1.25, xp(0.25 / 1200), 6);
        Assert.Equal(1140 / 1.05, xp(0.05 / 1200), 6);
        // Ones you have cost nothing.
        Assert.Equal(1140, NextMath.Best([with], new Stock(_ => 1200, _ => null), _ => 0, "mitts").Xp, 6);
    }

    [Fact]
    public void A_route_keeps_you_on_what_you_are_doing_unless_changing_pays()
    {
        CalcRowDto[] rows = [Row("bottoms", 35000), Row("staff", 44500)];
        (NextMath.Way Way, bool Stays) from(string? doing, int to) => NextMath.RouteFrom(doing, _ => rows, 1, 0, to, Thousand, () => Bank(NoBank, NoSource));
        string first((NextMath.Way Way, bool Stays) r) => r.Way.Legs[0].Row.Id;
        // 1,000 XP: half a minute in it.
        Assert.Equal(("bottoms", true), (first(from("bottoms", 2)), from("bottoms", 2).Stays));
        // 10,000 XP saves 3.7 minutes, 20,000 saves 7.3.
        Assert.Equal("bottoms", first(from("bottoms", 11)));
        Assert.Equal(("staff", false), (first(from("bottoms", 21)), from("bottoms", 21).Stays));
        // Only the part you'd stay for counts, however far the goal is: from level 2 there's something better than both.
        var far = NextMath.RouteFrom("bottoms", l => [.. rows, At(Row("robes", 90000), 2, l)], 1, 0, 90, Thousand, () => Bank(NoBank, NoSource));
        Assert.Equal(["bottoms", "robes"], far.Way.Legs.Select(l => l.Row.Id));
        Assert.True(far.Stays);
        // Not doing either, or already doing the fastest: nothing to keep to.
        Assert.Equal(("staff", false), (first(from(null, 2)), from(null, 2).Stays));
        Assert.Equal(("staff", false), (first(from("staff", 2)), from("staff", 2).Stays));
        Assert.Equal(("staff", false), (first(from("fishing", 2)), from("fishing", 2).Stays));
    }

    [Fact]
    public void A_route_uses_up_the_bank_then_does_something_else()
    {
        // Ore for 1.5 levels, and no more to be had.
        var smith = Row("smith", 4000, costs: [Rate("ore", 400)], xpPer: 10);
        var way = NextMath.Route(_ => [smith, Row("chop", 1000)], 1, 0, 6, Thousand, Bank(i => i == "ore" ? 150 : 0, NoSource));
        Assert.Equal(["smith", "chop"], way.Legs.Select(l => l.Row.Id));
        Assert.Equal(1500.0 / 4000 + 3.5, way.Hours, 6);
        Assert.Empty(way.Legs[0].Get);
        // Nothing else to do: it says how far the bank goes.
        Assert.Equal(2, NextMath.Route(_ => [smith], 1, 0, 6, Thousand, Bank(i => i == "ore" ? 150 : 0, NoSource)).Stuck);
    }

    [Theory]
    [InlineData("XP per action")]
    [InlineData("XP per tree")] // Woodcutting's own wording: the Planner used to read it as no actions at all.
    public void Actions_per_hour_come_from_the_xp_of_one(string name) =>
        Assert.Equal(40, NextMath.ActionsPerHour(Row("x", 1000, xpPer: 25, xpName: name)));

    [Fact]
    public void A_route_uses_up_what_is_scarce_and_gets_the_rest_as_it_goes()
    {
        // The brew takes herbs, 200 of them in the bank and an hour each to get more, and essence, quick to mine but none in the bank.
        var brew = Row("brew", 4000, costs: [Rate("herb", 100), Rate("essence", 100)], xpPer: 40);
        var way = NextMath.Route(_ => [brew, Row("chop", 1000)], 1, 0, 11, Thousand, Bank(i => i == "herb" ? 200 : 0, i => i == "herb" ? 1 : 0.001));
        Assert.Equal(["brew", "chop"], way.Legs.Select(l => l.Row.Id));
        Assert.Equal(2, way.Legs[0].Hours, 6);
        Assert.Equal(["essence"], way.Legs[0].Get.Keys);
        Assert.Equal(2, way.Legs[1].Hours, 6);
    }

    [Fact]
    public void A_route_makes_what_has_to_come_first()
    {
        // The strong potion opens once 100 weak ones are made, half an hour's work.
        CalcRowDto weak = Row("weak", 1000, gives: [Rate("weak potion", 200)]), strong = Row("strong", 5000, gives: [Rate("strong potion", 200)]);
        var way = NextMath.Route(_ => [weak, strong], 1, 0, 11, Thousand, Bank(NoBank, NoSource), first: r => r.Id == "strong" ? ("weak potion", 100) : null);
        Assert.Equal(["weak", "strong"], way.Legs.Select(l => l.Row.Id));
        Assert.Equal(0.5, way.Legs[0].Hours, 6);
        Assert.Equal(1.9, way.Legs[1].Hours, 6);
        // Too short a way for it to be worth it.
        Assert.Equal("weak", Assert.Single(NextMath.Route(_ => [weak, strong], 1, 0, 2, Thousand, Bank(NoBank, NoSource), first: r => r.Id == "strong" ? ("weak potion", 1000) : null).Legs).Row.Id);
    }

    [Fact]
    public void A_route_uses_what_it_made_on_the_way()
    {
        // Bars train fastest until lanterns open, which take bars: the ones smelted on the way are there for them.
        var bars = Row("bar", 2000, gives: [Rate("bar", 100)]);
        var lantern = Row("lantern", 5000, costs: [Rate("bar", 50)]);
        var way = NextMath.Route(l => [At(bars, 1, l), At(lantern, 3, l)], 1, 0, 8, Thousand, Bank(NoBank, i => i == "bar" ? 0.01 : null));
        Assert.Equal(["bar", "lantern"], way.Legs.Select(l => l.Row.Id));
        Assert.Empty(way.Legs[1].Get);
        Assert.Equal(1 + 1, way.Hours, 6);
        Assert.Equal((2000, 7000), (way.Legs[0].ToXp, way.Legs[1].ToXp));
    }

    [Fact]
    public void Making_the_materials_with_the_same_skill_trains_it_too()
    {
        // 100 pancakes an hour take 100 dough, mixed in an hour for 1,000 XP: 3,000 XP takes an hour of each, not an hour and a half.
        var pancake = Row("pancake", 2000, costs: [Rate("dough", 100)], xpPer: 20);
        var dough = new ItemWay(0.01, new Dictionary<string, double>()) { From = ("CookingRecipe", "dough"), Trains = ("cooking", 10) };
        NextMath.Way way(string skill) => NextMath.Route(_ => [pancake], 1, 0, 4, Thousand, new Stock(NoBank, _ => dough) { Skill = skill });
        Assert.Equal(2, way("cooking").Hours, 6);
        Assert.Equal(3000, Assert.Single(way("cooking").Legs).ToXp, 6);
        Assert.Equal(("CookingRecipe", "dough"), way("cooking").Legs[0].Get["dough"].Way!.From);
        Assert.Equal(3, way("fishing").Hours, 6);
    }

    private static Stock Empty() => Bank(NoBank, NoSource);

    private static RankPlan<string>? Rank(int needed, CalcRowDto[] rows, params RankTask<string>[] tasks) =>
        RankMath.Plan(tasks, needed, l => rows.Select(r => r with { Unlocked = r.LevelRequired <= l }).ToList(), 1, 0, Thousand, Empty);

    [Fact]
    public void Rank_tasks_of_one_activity_share_their_time()
    {
        RankTask<string>[] tasks = [new("cut 100", 1, Hours: 1, Activity: "oak"), new("cut 1000", 2, Hours: 10, Activity: "oak"), new("fish 50", 1, Hours: 4, Activity: "pier")];
        // Cutting 1,000 oaks finishes the 100 on the way: 10 hours, not 11, but fishing first is quicker for two points.
        Assert.Equal(2, Rank(2, [], tasks)!.Steps.Count);
        Assert.Equal(5, Rank(2, [], tasks)!.Hours);
        // Then the 100 aren't needed any more: 1,000 oaks and the fish are three points, but so are the oaks alone.
        Assert.Equal(10, Rank(3, [], tasks)!.Hours);
        Assert.Null(Rank(5, [], tasks));
        Assert.Null(Rank(0, [], tasks));
    }

    [Fact]
    public void Rank_tasks_count_what_is_made_for_each_other()
    {
        CalcRowDto a = Row("a", 0, gives: [Rate("a", 100)]), b = Row("b", 0, gives: [Rate("b", 50)]);
        var plan = Rank(3, [a, b], new RankTask<string>("any 200", 1, 200, r => NextMath.Makes(r, r.Id)), new("100 b", 2, 100, r => NextMath.Makes(r, "b")))!;
        // The two hours for 100 of b leave 100 of anything, an hour of a.
        Assert.Equal(3, plan.Hours, 6);
        Assert.Equal(["100 b", "any 200"], plan.Steps.Select(s => s.Task));
        Assert.Equal("a", plan.Steps[1].How);
        Assert.Equal(("a", 100, 1), (plan.Steps[1].Row!.Id, plan.Steps[1].Left, plan.Steps[1].RowHours));
        // Something all of the others do takes nothing of its own.
        Assert.True(Rank(3, [a, b], new RankTask<string>("any 80", 1, 80, r => NextMath.Makes(r, r.Id)), new("100 b", 2, 100, r => NextMath.Makes(r, "b")))!.Steps.Single(s => s.Task == "any 80").Along);
    }

    [Fact]
    public void A_rank_looks_at_what_the_levels_ahead_open()
    {
        // 1,000 XP a level. The slow row takes 50 hours for a point now; from level 3 another does it in one, two hours of training away.
        CalcRowDto slow = Row("slow", 1000, gives: [Rate("x", 1)]), quick = Row("quick", 1000, gives: [Rate("x", 50)]) with { LevelRequired = 3 };
        var x = new RankTask<string>("50 x", 1, 50, r => NextMath.Makes(r, "x"));
        var plan = Rank(1, [slow, quick], x)!;
        Assert.Equal((3, 3, 2), (plan.Hours, plan.TrainTo!.Value, plan.TrainHours));
        Assert.Equal((3, "quick"), (plan.Steps[0].Level, plan.Steps[0].How));
        // Two hours of a task that trains the skill take the place of the training, and make two of the 50.
        plan = Rank(2, [slow, quick], x, new RankTask<string>("2 x with slow", 1, 2, r => r.Id == "slow" ? 1 : 0))!;
        Assert.Equal(2 + 48 / 50.0, plan.Hours, 6);
        Assert.Null(plan.TrainTo);
        // A level that's a task itself comes with the training.
        plan = Rank(2, [slow, quick], x, new RankTask<string>("level 3", 1, Level: 3))!;
        Assert.Equal(3, plan.Hours, 6);
        Assert.True(plan.Steps.Single(s => s.Task == "level 3").Along);
    }

    [Fact]
    public void Crops_take_whole_growing_cycles()
    {
        Assert.Equal(16, NextMath.GrowHours(harvests: 1, perCycle: 1, cycleHours: 16, plots: 6));
        Assert.Equal(160, NextMath.GrowHours(10, 1, 16, 1));
        Assert.Equal(32, NextMath.GrowHours(10, 1, 16, 6));
        Assert.Equal(24, NextMath.GrowHours(6, 4, 12, 1)); // a crop that regrows: four harvests a planting
    }

    [Fact]
    public void Growing_tasks_run_side_by_side()
    {
        GrowingTask<string> teak = new("teak", 2, 16, "trees", 16, 1), oak = new("oak", 2, 10, "trees", 10, 1), corn = new("corn", 2, 12, "crops", 24, 2);
        // Trees and crops grow at the same time: as long as the slower of the two.
        Assert.Equal(12, NextMath.ToRankGrowing([teak, oak, corn], 4)!.Value.Hours);
        // Two trees on one plot come after each other.
        Assert.Equal(26, NextMath.ToRankGrowing([teak, oak, corn], 6)!.Value.Hours);
        Assert.Null(NextMath.ToRankGrowing([teak, oak], 5));
    }

    [Fact]
    public void Away_goes_level_by_level()
    {
        // 100 XP an hour at level 1, 200 from level 2 on; level 2 at 100 XP, level 3 at 500.
        double xpFor(int level) => level switch { 1 => 0, 2 => 100, 3 => 500, _ => 1e9 };
        var run = NextMath.Project(l => Row("x", l == 1 ? 100 : 200, gives: [Rate("log", l == 1 ? 10 : 20)]), 4, 1, 0, xpFor, NoBank);
        Assert.Equal((1, 3), (run.FromLevel, run.ToLevel));
        Assert.Equal(100 + 3 * 200, run.Xp, 6);
        Assert.Equal(10 + 3 * 20, run.Made["log"], 6);
        Assert.Null(run.OutOf);
    }

    [Fact]
    public void Away_stops_when_the_bank_runs_out()
    {
        var row = Row("smelt", 100, gives: [Rate("bar", 30)], costs: [Rate("ore", 60), Rate("coal", 10)]);
        var run = NextMath.Project(_ => row, 8, 5, 1000, _ => 1e9, item => item == "ore" ? 90 : 1000);
        Assert.Equal("ore", run.OutOf);
        Assert.Equal(1.5, run.Hours, 6);
        Assert.Equal(150, run.Xp, 6);
        Assert.Equal(45, run.Made["bar"], 6);
    }

    [Fact]
    public void Away_uses_the_games_own_levels()
    {
        double start = ExperienceTable.XpForLevel(47);
        var run = NextMath.Project(_ => Row("oak", 7200), 6, 47, start, ExperienceTable.XpForLevel, NoBank);
        Assert.Equal(43_200, run.Xp, 3);
        Assert.Equal(ExperienceTable.LevelFromXp(start + 43_200), run.ToLevel);
    }

    [Fact]
    public void Away_says_when_it_can_kill_you() =>
        Assert.True(NextMath.Project(_ => Row("guard", 10, risk: "deadly"), 1, 1, 0, _ => 1e9, NoBank).Deadly);

    /// <summary>Ten catches at 63% are 16 tries on average, and the bait for them has to cover a run of bad luck.</summary>
    [Theory]
    [InlineData(10, 1, 10, 10)]
    [InlineData(10, 0.63, 21, 23)]
    [InlineData(1000, 0.5, 2050, 2100)]
    public void Tries_leave_some_for_bad_luck(double successes, double chance, double from, double to) =>
        Assert.InRange(NextMath.Tries(successes, chance), from, to);
}
