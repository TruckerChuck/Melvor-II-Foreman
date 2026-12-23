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

    [Fact]
    public void Best_leaves_out_what_can_kill_you_and_what_is_locked()
    {
        var best = NextMath.Best([Row("deadly", 900, risk: "deadly"), Row("locked", 800, unlocked: false), Row("fine", 500)], NoBank, NoSource, OneGp);
        Assert.Equal("fine", best.XpRow?.Id);
        Assert.Equal(500, best.Xp);
    }

    [Fact]
    public void Best_counts_the_time_to_get_materials()
    {
        // 1,000 XP an hour from 100 ore, which take an hour to mine: 500 XP an hour in the long run, so 600 is better.
        var smelt = Row("smelt", 1000, costs: [Rate("ore", 100)]);
        double? hours(string item) => 0.01;
        Assert.Equal("chop", NextMath.Best([smelt, Row("chop", 600)], NoBank, hours, OneGp).XpRow?.Id);
        // With the hour's ore in the bank there's nothing to wait for.
        Assert.Equal("smelt", NextMath.Best([smelt, Row("chop", 600)], _ => 100, hours, OneGp).XpRow?.Id);
        // Ore that can't be had: the row can't be kept up at all.
        Assert.Equal("chop", NextMath.Best([smelt, Row("chop", 600)], NoBank, NoSource, OneGp).XpRow?.Id);
    }

    [Fact]
    public void A_potion_costs_gp_but_never_stops_the_action()
    {
        var row = Row("mine", 100, gives: [Rate("ore", 50)], costs: [Rate("potion", 20, "toolbelt: 5 in bank, lasts 15 min")]);
        Assert.Equal(0, NextMath.MaterialHours(row, NoBank, NoSource));
        Assert.Equal(30, NextMath.Profit(row, OneGp));
        Assert.Equal(8, NextMath.Project(_ => row, 8, 1, 0, _ => 1e9, NoBank).Hours);
    }

    [Theory]
    [InlineData("XP per action")]
    [InlineData("XP per tree")] // Woodcutting's own wording: the Planner used to read it as no actions at all.
    public void Actions_per_hour_come_from_the_xp_of_one(string name) =>
        Assert.Equal(40, NextMath.ActionsPerHour(Row("x", 1000, xpPer: 25, xpName: name)));

    [Fact]
    public void Tasks_of_one_activity_share_their_time()
    {
        TimedTask<string>[] tasks = [new("cut 100", 1, 1, "oak"), new("cut 1000", 2, 10, "oak"), new("fish 50", 1, 4, "pier")];
        var three = NextMath.ToRank(tasks, 3);
        // Cutting 1,000 oaks finishes the 100 on the way: 10 hours, not 11, but fishing first is quicker for two points.
        Assert.Equal(2, NextMath.ToRank(tasks, 2)!.Value.Tasks.Count);
        Assert.Equal(5, NextMath.ToRank(tasks, 2)!.Value.Hours);
        Assert.Equal(14, three!.Value.Hours);
        Assert.Equal(["cut 100", "fish 50", "cut 1000"], three.Value.Tasks);
        Assert.Null(NextMath.ToRank(tasks, 5));
        Assert.Null(NextMath.ToRank(tasks, 0));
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
}
