using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Melvor.Host;
using Melvor.Host.GameQueue;

namespace Melvor.Core.Tests;

/// <summary>The queue in the game, as far as it goes without the game: what is sent, and what is put into the game folder.</summary>
public class GameQueueTests
{
    private static (QueueFood.Meal?, (string, double)?) Eats(string skill, string step, string food, double perHour, double hours, double luck = 0, bool all = false) =>
        (new QueueFood.Meal(skill, step, food, perHour, hours, luck, all), null);

    [Fact]
    public void A_list_says_where_the_food_runs_out()
    {
        var bank = new Dictionary<string, long> { ["sushi"] = 817, ["glowfin"] = 100 };
        // 387 for the first, so 430 are left for the second: 1.13 hours of it.
        var gone = Assert.Single(QueueFood.Count([Eats("Thieving", "Herbalist", "sushi", 43, 9), Eats("Thieving", "Bandit", "sushi", 381, 3.64), Eats("Agility", "Arena", "glowfin", 10, 2)], bank));
        Assert.Equal(("Bandit", false), (gone.At.Step, gone.Tight));
        Assert.Equal(430 / 381.0, gone.After, 6);
        Assert.Equal(43 * 9 + 381 * 3.64, gone.Need, 6);
        // What the list makes of it before that counts, what it makes after doesn't.
        Assert.Empty(QueueFood.Count([(null, ("sushi", 1000)), Eats("Thieving", "Bandit", "sushi", 381, 3.64)], bank));
        Assert.Single(QueueFood.Count([Eats("Thieving", "Bandit", "sushi", 381, 3.64), (null, ("sushi", 1000))], bank));
    }

    [Fact]
    public void Food_two_skills_share_is_counted_together_and_a_step_until_it_is_gone_leaves_nothing()
    {
        var bank = new Dictionary<string, long> { ["glowfin"] = 100 };
        Assert.Equal("Bandit", Assert.Single(QueueFood.Count([Eats("Fights", "Slayer", "glowfin", 60, 1), Eats("Thieving", "Bandit", "glowfin", 60, 1)], bank)).At.Step);
        Assert.Empty(QueueFood.Count([Eats("Fights", "Slayer", "glowfin", 60, 5, all: true)], bank));
        Assert.Equal(0, Assert.Single(QueueFood.Count([Eats("Fights", "Slayer", "glowfin", 60, 1, all: true), Eats("Thieving", "Bandit", "glowfin", 60, 1)], bank)).After);
    }

    [Fact]
    public void One_rare_drop_can_take_much_longer_than_hundreds()
    {
        Assert.Equal(0.6, QueueFood.Luck("gain", 1), 6);
        Assert.InRange(QueueFood.Luck("gain", 300), 0.05, 0.06);
        var bank = new Dictionary<string, long> { ["sushi"] = 120 };
        Assert.True(Assert.Single(QueueFood.Count([Eats("Thieving", "Bandit", "sushi", 100, 1, QueueFood.Luck("gain", 1))], bank)).Tight);
        Assert.Empty(QueueFood.Count([Eats("Thieving", "Bandit", "sushi", 100, 1, QueueFood.Luck("gain", 300))], bank));
    }

    private static string Temp() => Directory.CreateTempSubdirectory("foreman-queue-").FullName;

    [Fact]
    public void The_built_queue_is_the_one_from_these_sources()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "mod", "ForemanQueue"))) root = root.Parent;
        if (root is null) return; // the tests run away from the repository
        var sources = Directory.GetFiles(Path.Combine(root.FullName, "mod", "ForemanQueue"), "*.cs").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal);
        string all = string.Concat(sources.Select(File.ReadAllText)).Replace("\r", "", StringComparison.Ordinal);
        string now = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all))).ToLowerInvariant();
        Assert.Equal(File.ReadAllText(Path.Combine(root.FullName, "src", "Melvor.Host", "GameQueue", "ForemanQueue.source.sha256")).Trim(), now);
        Assert.NotNull(QueueView.Built());
    }

    [Fact]
    public void A_plan_is_written_for_the_game_to_take()
    {
        string folder = Temp();
        var view = new QueueView(null, null, folder);
        Assert.Equal("unsupported", view.Get().State);
        Assert.Null(view.Send(new QueueSendDto("Smithing 30", [new QueueStepDto("smithing", "MelvorBase:BronzeBar", "Bronze Bar", "xp", 5000, "MelvorBase:BronzeBar", "until level 20", 0.5, 40),
            new QueueStepDto("smithing", "MelvorBase:BronzeDagger", "Bronze Dagger", "level", 30, Needs: [0])])));
        using var sent = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "queue.json")));
        var steps = sent.RootElement.GetProperty("steps");
        Assert.Equal(1, sent.RootElement.GetProperty("v").GetInt32());
        Assert.True(sent.RootElement.GetProperty("start").GetBoolean());
        Assert.Equal("MelvorBase:Smithing", steps[0].GetProperty("skill").GetString());
        Assert.Equal(40, steps[0].GetProperty("makes").GetDouble());
        Assert.Equal(0, steps[1].GetProperty("needs")[0].GetInt32());
        // Every time a new one, so the game takes the same plan again.
        string id = sent.RootElement.GetProperty("id").GetString()!;
        view.Send(new QueueSendDto("Smithing 30", [new QueueStepDto("smithing", "a", "A", "out", 0)]));
        Assert.DoesNotContain(id, File.ReadAllText(Path.Combine(folder, "queue.json")));
        Directory.Delete(folder, true);
    }

    [Theory]
    [InlineData("farming", "xp", 1, null)] // grows by itself: nothing to start
    [InlineData("juggling", "xp", 1, null)]
    [InlineData("smithing", "whenever", 1, null)]
    [InlineData("smithing", "gain", 10, null)] // of what?
    [InlineData("smithing", "xp", double.NaN, null)]
    public void What_the_queue_cannot_do_is_not_sent(string skill, string stop, double amount, string? item)
    {
        string folder = Temp();
        Assert.NotNull(new QueueView(null, null, folder).Send(new QueueSendDto("x", [new QueueStepDto(skill, "row", "Row", stop, amount, item)])));
        Assert.Empty(Directory.GetFiles(folder));
        Directory.Delete(folder, true);
    }

    private static QueueFoeDto Foe(string name, bool ok) => new(new ObjectRefDto("MelvorBase:" + name, "Enemy", name, null), 10, ok, ok ? null : "It can kill you");

    [Fact]
    public void A_fight_is_checked_again_when_it_is_sent()
    {
        string folder = Temp();
        var fights = new Dictionary<string, QueueFightDto>
        {
            ["Master"] = new("slayer", "MelvorBase:Master", "Master", null, true, null, Foes: [Foe("Bee", true), Foe("Dragon", false)]),
            ["Drake"] = new("enemy", "MelvorBase:Drake", "Drake", null, false, "It can kill you", Area: "MelvorBase:Pass"),
        };
        var view = new QueueView(null, null, folder) { Fight = (kind, id, _, _) => fights.GetValueOrDefault(id) is { } f && f.Kind == kind ? f : null, Gear = () => [("MelvorBase:Bow", "Bow", false), ("MelvorBase:Arrows", "Arrows", true)] };
        QueueStepDto Step(string kind, string row, string stop = "actions", double amount = 3) => new("combat", row, row, stop, amount, Fight: kind, Safe: [new("MelvorBase:Dragon", "Dragon")]);
        Assert.Contains("It can kill you", view.Send(new QueueSendDto("x", [Step("enemy", "Drake")])));
        Assert.NotNull(view.Send(new QueueSendDto("x", [Step("dungeon", "Nowhere")])));
        Assert.NotNull(view.Send(new QueueSendDto("x", [Step("slayer", "Master", "level", 50)]))); // of which skill?
        Assert.Empty(Directory.GetFiles(folder));

        Assert.Null(view.Send(new QueueSendDto("x", [Step("slayer", "Master"), new QueueStepDto("fishing", "MelvorBase:Shrimp", "Shrimp", "out", 0, Then: true)])));
        using var sent = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "queue.json")));
        var (first, then) = (sent.RootElement.GetProperty("steps")[0], sent.RootElement.GetProperty("steps")[1]);
        Assert.Equal(("MelvorBase:Combat", "slayer", "MelvorBase:Master"), (first.GetProperty("skill").GetString(), first.GetProperty("fight").GetString(), first.GetProperty("row").GetString()));
        // What is safe is the app's word, not the page's.
        Assert.Equal("MelvorBase:Bee", Assert.Single(first.GetProperty("safe").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal("MelvorBase:Dragon", Assert.Single(first.GetProperty("risky").EnumerateArray()).GetProperty("id").GetString());
        Assert.True(then.GetProperty("then").GetBoolean());
        Assert.Equal([false, true], sent.RootElement.GetProperty("gear").EnumerateArray().Select(g => g.GetProperty("stack").GetBoolean()));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void A_set_waits_for_a_queue_that_can_put_it_on()
    {
        string folder = Temp();
        var view = new QueueView(null, null, folder)
        {
            Fight = (kind, id, set, _) => new("slayer", "MelvorBase:Master", "Master", null, true, null, Foes: [Foe("Bee", true)]),
            Set = asked => asked ?? new QueueOutfitDto([], null, null),
        };
        var set = new QueueOutfitDto([new QueueWornDto("MelvorBase:Weapon", "MelvorBase:Scimitar")], "MelvorBase:Slash", null);
        var step = new QueueStepDto("combat", "MelvorBase:Master", "Master", "actions", 3, Fight: "slayer");
        // An older queue would fight in whatever is on, with the safe monsters of the set.
        Assert.Contains("update it first", view.Send(new QueueSendDto("x", [step with { Set = set }])));
        Assert.Empty(Directory.GetFiles(folder));
        Assert.False(view.Get().CanDress);
        Assert.Null(view.Send(new QueueSendDto("x", [step])));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void It_says_when_you_took_off_what_a_fight_counts_on()
    {
        string folder = Temp();
        List<(string, string, bool)> worn = [("MelvorBase:Sword", "Sword", false), ("MelvorBase:Arrows", "Arrows", true)];
        var view = new QueueView(null, null, folder) { Fight = (kind, id, _, _) => new("slayer", "MelvorBase:Master", "Master", null, true, null, Foes: [Foe("Bee", true)]), Gear = () => worn, Set = asked => asked ?? new QueueOutfitDto([], null, null) };
        Assert.Null(view.Send(new QueueSendDto("x", [new QueueStepDto("fishing", "MelvorBase:Shrimp", "Shrimp", "actions", 5), new QueueStepDto("combat", "MelvorBase:Master", "Master", "actions", 3, Fight: "slayer")])));
        Assert.Null(view.Get().List!.TookOff);
        // Arrows run out; a sword doesn't.
        worn = [("MelvorBase:Scimitar", "Scimitar", false)];
        Assert.Equal(["Sword"], view.Get().List!.TookOff);
        // Without a queue that can change it, the fight is left out.
        Assert.False(view.Get().List!.PutsBack);
        // Past the fight it doesn't matter any more.
        using var sent = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "queue.json")));
        File.WriteAllText(Path.Combine(folder, "status.json"), $$"""{ "planId": "{{sent.RootElement.GetProperty("id").GetString()}}", "state": "running", "at": 2, "count": 2, "written": "{{DateTime.UtcNow:O}}" }""");
        Assert.Null(view.Get().List!.TookOff);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void It_says_how_the_queue_in_the_game_is_doing()
    {
        string folder = Temp();
        File.WriteAllText(Path.Combine(folder, "status.json"),
            $$"""{ "planId": "p1", "title": "Smithing 30", "state": "running", "text": "", "at": 1, "count": 4, "share": 0.5, "written": "{{DateTime.UtcNow:O}}" }""");
        var now = new QueueView(null, null, folder).Get();
        Assert.True(now.Playing);
        Assert.Null(now.Doing!.Times);
        Assert.Equal(("running", 1, 4, 0.5), (now.Doing!.State, now.Doing.At, now.Doing.Count, now.Doing.Share));
        // Nothing heard for a while: the game is closed.
        File.WriteAllText(Path.Combine(folder, "status.json"), """{ "planId": "p1", "state": "running", "written": "2026-01-01T00:00:00Z" }""");
        Assert.False(new QueueView(null, null, folder).Get().Playing);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void Clearing_the_list_sends_one_with_nothing_in_it()
    {
        string folder = Temp();
        var view = new QueueView(null, null, folder);
        Assert.Null(view.Send(new QueueSendDto("x", [new QueueStepDto("smithing", "a", "A", "out", 0)])));
        void Says(string id) => File.WriteAllText(Path.Combine(folder, "status.json"), $$"""{ {{id}} "state": "running", "written": "{{DateTime.UtcNow.AddSeconds(-60):O}}" }""");
        using (var sent = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "queue.json")))) Says($"\"planId\": \"{sent.RootElement.GetProperty("id").GetString()}\",");
        Assert.NotNull(view.Get().Doing);
        Assert.Null(view.Clear());
        // The game is closed and still has it, so it only forgets it when it opens.
        var now = view.Get();
        Assert.Equal((true, null, null), (now.Clearing, now.Doing, now.List));
        Assert.Empty(view.Left().Steps);
        using (var sent = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "queue.json")))) Assert.Equal(0, sent.RootElement.GetProperty("steps").GetArrayLength());
        Says("");
        Assert.False(view.Get().Clearing);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void A_time_limit_waits_for_a_queue_that_keeps_to_it()
    {
        string folder = Temp();
        Assert.Contains("time limit", new QueueView(null, null, folder).Send(new QueueSendDto("x", [new QueueStepDto("smithing", "a", "A", "out", 0, Group: "g", Limit: 5)])));
        Assert.Empty(Directory.GetFiles(folder));
        // Without one, what the list is made of still goes along, to know it again.
        Assert.Null(new QueueView(null, null, folder).Send(new QueueSendDto("x", [new QueueStepDto("smithing", "a", "A", "out", 0, Group: "g", Tools: [new("Tool", "MelvorBase:Hammer")])])));
        Assert.Equal("g", Assert.Single(new QueueView(null, null, folder).Get().List!.Steps).Group);
        // No queue there that can put a tool on, so none is asked to.
        Assert.DoesNotContain("Hammer", File.ReadAllText(Path.Combine(folder, "queue.json")));
        Directory.Delete(folder, true);
    }

    // The first list ever sent, or one sent after the last was cleared: the Planner said nothing of it until the game was open.
    [Fact]
    public void A_list_waits_for_a_game_that_has_none()
    {
        string folder = Temp();
        var view = new QueueView(null, null, folder);
        Assert.Null(view.Get().Doing);
        Assert.Null(view.Send(new QueueSendDto("Smithing 30", [new QueueStepDto("smithing", "a", "A", "out", 0)])));
        Assert.False(view.Get().Doing!.Taken);
        string idle(int seconds) => $$"""{ "state": "idle", "written": "{{DateTime.UtcNow.AddSeconds(seconds):O}}" }""";
        File.WriteAllText(Path.Combine(folder, "status.json"), idle(-60));
        Assert.False(view.Get().Doing!.Taken);
        // The game has been open with it since, and it was cleared there.
        File.WriteAllText(Path.Combine(folder, "status.json"), idle(5));
        Assert.Null(view.Get().Doing);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void A_queue_says_which_one_it_is()
    {
        // One in the game that's a little older still takes plans, so you don't have to close the game for every update.
        Assert.True(QueueInstaller.VersionOf(QueueView.Built()!) >= QueueInstaller.Needed);
        // 1.2.1 could leave the game stuck on its loading screen when a new list came in, 1.2.2 counted "30 times" wrong: they take no more lists.
        Assert.True(QueueInstaller.Needed > new Version(1, 2, 2));
        Assert.Equal(new Version(0, 0), QueueInstaller.VersionOf([1, 2, 3]));
    }

    [Fact]
    public void Another_mod_loader_is_left_alone()
    {
        string game = Temp(), data = Path.Combine(game, "data_GamesByMalcs.Melvor2_windows_x86_64"), start = Path.Combine(game, "override.cfg");
        var queue = new QueueInstaller(game, [1, 2, 3]);
        Assert.Equal("missing", queue.State());
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "GamesByMalcs.Melvor2.dll"), "game");
        Assert.Equal("off", queue.State());
        File.WriteAllText(start, "[dotnet]\nproject/assembly_name=\"SomeLoader\"\n");
        Assert.Equal("other", queue.State());
        Assert.NotNull(queue.TurnOn());
        Assert.Null(queue.TurnOff());
        Assert.Contains("SomeLoader", File.ReadAllText(start));
        Directory.Delete(game, true);
    }

    [Theory]
    [InlineData("System.Private.CoreLib.dll", true)]
    [InlineData("coreclr.dll", true)]
    [InlineData("hostfxr.dll", true)]
    [InlineData("libclrjit.so", true)]
    [InlineData("GamesByMalcs.Melvor2.dll", false)] // the game's own come from its own folder, always the current ones
    [InlineData("GodotSharp.dll", false)]
    [InlineData("steam_api64.dll", false)]
    [InlineData("Serilog.dll", false)]
    public void Only_the_runtime_is_copied(string file, bool copied) => Assert.Equal(copied, QueueInstaller.IsRuntime(file));

    /// <summary>Plans kept from before 1.9.4 have the guild task in the goal's id only.</summary>
    [Theory]
    [InlineData("mt:MelvorBase:HuntingTask60#0", null, "MelvorBase:HuntingTask60")]
    [InlineData("a1b2", "MelvorBase:HuntingTask60", "MelvorBase:HuntingTask60")]
    [InlineData("a1b2", null, null)]
    [InlineData("mt:#0", null, null)]
    public void A_goal_knows_its_guild_task(string id, string? task, string? expected) =>
        Assert.Equal(expected, PlannerView.TaskOf(new PlanGoalDto(id, "action", Task: task)));

    [Fact]
    public void Hunting_is_trapless_unless_you_pick_traps() => Assert.True(Melvor.Calc.HuntingSetup.Default is { Trapless: true, Bait: false });
}
