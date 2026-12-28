using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>The Planner's guild goals, checked with the game.</summary>
public class GuildNowTests
{
    private const string Rank = "Runecrafting guild: Apprentice Runecrafter", Group = "rank:MelvorBase:Runecrafting";

    private static MasteryView Mastery(SaveWatcher? save = null)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        return new MasteryView(lk, save, new EnemyView(lk, new ItemView(lk, save)));
    }

    private static PlanGoalDto Wands(string? task = null) => new("a1b2", "action", Skill: "runecrafting", RowId: "MelvorBase:FireWand", RowName: "Fire Wand", Count: 57,
        Label: "Gain value Gold Pieces ×200000", Group: Group, GroupLabel: Rank, Task: task);

    /// <summary>57 Fire Wands came 970 GP short of a guild task: the goal was from before 1.9.4, and nothing said which task it was for.</summary>
    [GameDataFact]
    public void A_goal_from_before_1_9_4_finds_its_task_by_name()
    {
        Assert.Equal("MelvorBase:RunecraftingTask66", new GuildNow(Mastery()).Task(Wands())?.Task.Id);
        Assert.Equal("MelvorBase:RunecraftingTask67", new GuildNow(Mastery()).Task(Wands("MelvorBase:RunecraftingTask67"))?.Task.Id);
        // Your own goals aren't guild tasks, whatever they're called.
        Assert.Null(new GuildNow(Mastery()).Task(Wands() with { Group = null }));
        Assert.Null(new GuildNow(Mastery()).Task(Wands() with { Label = null }));
    }

    /// <summary>Goals are found by name only for tasks no goal stands for: in every skill each of those has a name of its own.</summary>
    [GameDataFact]
    public void Tasks_found_by_name_have_a_name_of_their_own()
    {
        var mastery = Mastery();
        foreach (var skill in mastery.List())
        {
            var tasks = mastery.Detail(skill.Id)!.Tasks;
            foreach (var t in tasks.Where(t => mastery.GoalOf(t.Id) is var (type, _, _, item) && NextMath.Uncounted(type, item, _ => 1) is not null))
                Assert.Single(tasks, x => x.Name == t.Name);
        }
    }

    [GameDataFact]
    public void Without_a_save_nothing_is_done()
    {
        Assert.False(new GuildNow(Mastery()).Done(Wands()));
        Assert.Null(Mastery().Rank(Rank));
        Assert.Null(Mastery().RankShort(Rank));
    }

    /// <summary>What the Planner calls done is what the guild page says.</summary>
    [SaveFact]
    public void Tasks_and_ranks_are_done_when_the_guild_says_so()
    {
        using var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        Assert.NotNull(watch.Current);
        var mastery = Mastery(watch);
        foreach (var skill in mastery.List())
        {
            var guild = mastery.Detail(skill.Id)!;
            var now = new GuildNow(mastery);
            foreach (var t in guild.Tasks.Take(30))
                Assert.True((t.State == "Complete") == now.Done(new PlanGoalDto("g", "action", Group: "mt:" + t.Id, Task: t.Id)), $"{t.Id} {t.State}");
            foreach (var r in guild.Ranks)
            {
                string title = $"{guild.Name} guild: {r.Name}";
                Assert.True(r.Reached == mastery.RankShort(title) is null, $"{title} {r.PointsRequired} {guild.Points}");
                // A target of your own in the rank's tab isn't done with the rank.
                Assert.False(now.Done(new PlanGoalDto("own", "item", Item: "MelvorBase:FireWand", Quantity: 1, Group: "rank:" + guild.Id, GroupLabel: title)));
                if (r.Reached && guild.Tasks.FirstOrDefault(t => t.State != "Complete") is { } open)
                    Assert.True(now.Done(new PlanGoalDto("g", "action", Group: "rank:" + guild.Id, GroupLabel: title, Task: open.Id)), $"{title}: {open.Id}");
            }
        }
        Assert.Null(mastery.RankShort("Astrology 80"));
    }
}
