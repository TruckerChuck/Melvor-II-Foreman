using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class PlannerTests
{
    private const string Smith = "MelvorBase:Smithing";
    private const string Mine = "MelvorBase:Mining";

    /// <summary>
    /// A made-up world: mining "ore" (1000 XP/h, 100 ore/h); smithing "bar" (2000 XP/h, 50 bars/h from 100 ore/h,
    /// level 1) and "fastbar" (4000 XP/h from level 10, same bars and ore).
    /// </summary>
    private sealed class FakeRates : IPlanRates
    {
        public int RowsCalls;
        /// <summary>Extra rows per skill (skill key → rows at a smithing level).</summary>
        public Func<string, int, IEnumerable<PlanRow>>? Extra { get; init; }
        public Dictionary<string, double> Hours { get; } = new(StringComparer.Ordinal) { ["ore"] = 0.01 };
        public List<PlanRecipe> RecipeList { get; } = [];
        public Dictionary<string, List<PlanProducer>> MoreProducers { get; } = new(StringComparer.Ordinal);

        public IReadOnlyList<PlanRecipe> Recipes(string itemId, IReadOnlyDictionary<string, double> xp) =>
            RecipeList.Where(r => r.Gives.ContainsKey(itemId)).ToList();
        public string ItemName(string itemId) => itemId;
        public string SkillName(string s) => s;
        public string? SkillEntity(string key) => key switch { "smithing" => Smith, "mining" => Mine, "herblore" => "MelvorBase:Herblore", "agility" => Agil, _ => null };

        /// <summary>The calculators' fastest way to a level (none when empty), and what the planner asked for.</summary>
        public List<PlanLeg> Way { get; init; } = [];
        public List<(string Skill, double Xp, int To, double Ore)> Asked { get; } = [];
        public IReadOnlyList<PlanLeg> Route(string skillKey, double xp, int to, IReadOnlyDictionary<string, double> bank)
        {
            Asked.Add((skillKey, xp, to, bank.GetValueOrDefault("ore")));
            return Way;
        }

        /// <summary>Agility rows from the XP the planner passes (skill and technique XP together).</summary>
        public Func<IReadOnlyDictionary<string, double>, IEnumerable<PlanRow>>? AgilityRows { get; init; }

        public (string Name, int Cap)? Technique(string techniqueId) => techniqueId.StartsWith("tech:", StringComparison.Ordinal) ? (techniqueId[5..], 40) : null;

        public IReadOnlyList<PlanRow> Rows(string skillKey, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null)
        {
            RowsCalls++;
            int lv(string s) => ExperienceTable.LevelFromXp(xp.GetValueOrDefault(s));
            // Option "pick" = "on" doubles mining's ore per hour (a calculator option such as a hunting trap).
            double ore = options?.GetValueOrDefault("pick") == "on" ? 200 : 100;
            var extra = Extra?.Invoke(skillKey, lv(Smith)).ToList() ?? [];
            return skillKey switch
            {
                "mining" => [new PlanRow("ore", "Ore", true, 1, 1000, 100, D(("ore", ore)), D()), .. extra],
                "agility" => AgilityRows?.Invoke(xp).ToList() ?? [],
                "smithing" =>
                [
                    new PlanRow("bar", "Bar", true, 1, 2000, 50, D(("bar", 50)), D(("ore", 100))),
                    new PlanRow("fastbar", "Fast bar", lv(Smith) >= 10, 10, 4000, 50, D(("bar", 50)), D(("ore", 100))),
                    // A kit takes ore and a pick, and the pick takes ore too (a Trap's String and its Net's String).
                    new PlanRow("kit", "Kit", true, 1, 1, 50, D(("kit", 50)), D(("ore", 100), ("pick", 10))),
                    new PlanRow("pick", "Pick", true, 1, 1, 50, D(("pick", 50)), D(("ore", 100))),
                    .. extra,
                ],
                _ => extra,
            };
        }

        public IReadOnlyList<PlanProducer> Producers(string itemId) => MoreProducers.TryGetValue(itemId, out var more) ? more : itemId switch
        {
            "ore" => [new PlanProducer("mining", "ore")],
            "bar" => [new PlanProducer("smithing", "bar"), new PlanProducer("smithing", "fastbar")],
            "kit" => [new PlanProducer("smithing", "kit")],
            "pick" => [new PlanProducer("smithing", "pick")],
            _ => [],
        };

        public double? UnitHours(string itemId) => Hours.TryGetValue(itemId, out var h) ? h : null;

        public List<PlanCombatSource> Fights { get; } = [];
        /// <summary>The training spot's drops and supplies per hour (null: none).</summary>
        public Dictionary<string, double>? SpotGives { get; set; }
        public Dictionary<string, double>? SpotCosts { get; set; }
        public PlanFoodNeed? SpotFood { get; set; }
        public PlanCombatSpot? SpotStocked { get; set; }
        public List<PlanFood> FoodList { get; } = [];
        public IReadOnlyList<PlanFood> Foods() => FoodList;
        public List<PlanPassive> PassiveList { get; } = [];

        public IReadOnlyList<PlanPassive> Passives(string itemId, IReadOnlyDictionary<string, double> xp) =>
            PassiveList.Where(p => p.Gives.ContainsKey(itemId)).ToList();

        public IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemies, string? style, string? stance, bool damage,
            Action<string, int, int>? progress, CancellationToken cancel, int? minHit = null) => Fights.Where(f => enemies.Contains(f.EnemyId)).ToList();

        public IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel) =>
            Fights.Where(f => f.Gives.ContainsKey(itemId)).ToList();

        /// <summary>What the best gear you own does to an enemy, and which were looked for.</summary>
        public Dictionary<string, PlanCombatSource> Best { get; } = new(StringComparer.Ordinal);
        public List<string> Searched { get; } = [];

        public PlanCombatSource? BestFight(string enemyId, Action<string, int, int>? progress, CancellationToken cancel)
        {
            Searched.Add(enemyId);
            return Best.GetValueOrDefault(enemyId);
        }

        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel)
        {
            progress?.Invoke("training", 1, 2);
            progress?.Invoke("training", 2, 2);
            return new PlanCombatSpot(skills.ToDictionary(s => s, _ => 10_000.0), "spot:" + string.Join(",", skills), SpotGives, SpotCosts, SpotFood)
            {
                Stocked = SpotStocked,
            };
        }

        internal static Dictionary<string, double> D(params (string K, double V)[] kv) => kv.ToDictionary(x => x.K, x => x.V, StringComparer.Ordinal);
    }

    private static Dictionary<string, double> D(params (string K, double V)[] kv) => FakeRates.D(kv);

    private static Dictionary<string, double> Xp(double smith = 0, double mine = 0) => new(StringComparer.Ordinal) { [Smith] = smith, [Mine] = mine };

    [Fact]
    public void Stretches_say_why_they_switch_and_what_each_makes_and_uses()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9 });
        var step = Assert.Single(planner.Run([new SkillLevelGoal("g", "smithing", 15, LevelMethod.XpPerHour, [])]).Steps);
        Assert.Null(step.Segments[0].Reason);
        Assert.Equal("Fast bar unlocks at level 10", step.Segments[1].Reason);
        foreach (var seg in step.Segments)
        {
            // Bar: 50 bars and 100 ore an hour.
            Assert.Equal(50 * seg.Hours, seg.Gives!["bar"], 6);
            Assert.Equal(100 * seg.Hours, seg.Costs!["ore"], 6);
        }
        Assert.Equal(step.Produced["bar"], step.Segments.Sum(x => x.Gives!["bar"]), 6);
    }

    [Fact]
    public void A_stretch_after_the_bank_stock_ran_out_says_so()
    {
        // Bar runs on the bank's 6 ore (2,000 XP/h, free; at level 2 too little is left for another level); after that, mining ore for it makes it slower than Slow bar
        // (1,500 XP/h, no inputs): the switch is the stock running short, not Slow bar being faster.
        var rates = new FakeRates
        {
            Extra = (skill, lv) => skill == "smithing" ? [new PlanRow("slowbar", "Slow bar", true, 1, 1500, 50, D(("bar", 50)), D())] : [],
        };
        var step = Assert.Single(new Planner(rates, Xp(), D(("ore", 6))).Run([new SkillLevelGoal("g", "smithing", 5, LevelMethod.SelfSufficient, [])]).Steps);
        Assert.Equal(["bar", "slowbar"], step.Segments.Select(x => x.RowId));
        Assert.True(step.Segments[0].BankInputs);
        Assert.Equal("The bank's ore runs short for another level", step.Segments[1].Reason);
    }

    [Fact]
    public void Level_goal_sums_hours_and_switches_to_the_faster_row_once_unlocked()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9 });
        var r = planner.Run([new SkillLevelGoal("g", "smithing", 15, LevelMethod.XpPerHour, [])]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        Assert.Equal(2, step.Segments.Count);
        Assert.Equal("bar", step.Segments[0].RowId);
        Assert.Equal(1, step.Segments[0].FromLevel);
        Assert.Equal(10, step.Segments[0].ToLevel);
        Assert.Equal("fastbar", step.Segments[1].RowId);
        Assert.Equal(15, step.Segments[1].ToLevel);
        double expected = ExperienceTable.XpForLevel(10) / 2000 + (ExperienceTable.XpForLevel(15) - ExperienceTable.XpForLevel(10)) / 4000;
        Assert.Equal(expected, r.TotalHours, 6);
        var skill = Assert.Single(r.Skills);
        Assert.Equal(15, skill.ToLevel);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Chosen_rows_restrict_the_pick()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9 });
        var r = planner.Run([new SkillLevelGoal("g", "smithing", 15, LevelMethod.Chosen, ["bar"])]);
        Assert.All(r.Steps[0].Segments, s => Assert.Equal("bar", s.RowId));
        Assert.Equal(ExperienceTable.XpForLevel(15) / 2000, r.TotalHours, 6);
    }

    [Fact]
    public void Missing_inputs_become_sub_steps()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>());
        var r = planner.Run([new ActionGoal("g", "smithing", ["bar"], 100)]);
        var step = r.Steps[0];
        Assert.Equal(2, step.Hours, 6); // 100 crafts at 50/h
        var ore = Assert.Single(step.Children);
        Assert.Equal("ore", ore.ItemId);
        Assert.Equal(2, ore.Hours, 6); // 200 ore at 100/h
        Assert.Empty(step.Missing);
        Assert.Empty(r.Shopping);
        Assert.Equal(0, r.BankChange.GetValueOrDefault("ore"), 6);
    }

    [Fact]
    public void Bought_inputs_go_to_the_shopping_list_with_unit_hours()
    {
        var goal = new ActionGoal("g", "smithing", ["bar"], 100) { Sources = new Dictionary<string, string> { ["ore"] = Planner.BuySource } };
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run([goal]);
        var line = Assert.Single(r.Shopping);
        Assert.Equal("ore", line.ItemId);
        Assert.Equal(200, line.Quantity, 6);
        Assert.Equal(0.01, line.UnitHours);
    }

    [Fact]
    public void Ordered_goals_share_xp_and_bank()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>());
        var r = planner.Run(
        [
            new ActionGoal("mine", "mining", ["ore"], 200),   // 2 h, 200 ore into the bank
            new ActionGoal("smith", "smithing", ["bar"], 100), // spends exactly that ore
        ]);
        Assert.Empty(r.Shopping);
        Assert.Equal(200, r.Steps[1].FromBank["ore"], 6);
        Assert.Equal(100, r.BankChange["bar"], 6);
        Assert.False(r.BankChange.ContainsKey("ore"));
    }

    private static PlanLists Lists(string[]? free = null, string[]? banned = null) =>
        new((free ?? []).ToHashSet(StringComparer.Ordinal), (banned ?? []).ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void Whitelisted_inputs_are_free_not_made_bought_or_spent()
    {
        var bank = new Dictionary<string, double> { ["ore"] = 30 };
        var planner = new Planner(new FakeRates(), Xp(), bank, lists: Lists(free: ["ore"]));
        var r = planner.Run([new ItemGoal("g", "kit", 50, UseBank: false)]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        // Only the pick is made (its ore is free too); no ore step, nothing missing, the bank's ore untouched.
        var pick = Assert.Single(step.Children);
        Assert.Equal("pick", pick.ItemId);
        Assert.Equal(100, step.Free["ore"], 6);       // 50 kits: 100 ore
        Assert.Equal(20, pick.Free["ore"], 6);        // 10 picks: 20 ore
        Assert.False(step.Consumed.ContainsKey("ore"));
        Assert.Empty(r.Shopping);
        Assert.Equal(120, r.Free!["ore"], 6);
        Assert.False(r.BankChange.ContainsKey("ore"));
    }

    [Fact]
    public void Whitelisted_item_goal_is_free_and_reached()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>(), lists: Lists(free: ["bar"]))
            .Run([new ItemGoal("g", "bar", 10, UseBank: true)]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        Assert.Equal(0, r.TotalHours, 6);
        Assert.Equal(10, step.Free["bar"], 6);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Blacklisted_input_rules_out_the_rows_that_spend_it()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9, ["pick"] = 1e9 }, lists: Lists(banned: ["pick"]))
            .Run([new ActionGoal("g", "smithing", ["kit"], 10)]);
        var step = Assert.Single(r.Steps);
        Assert.False(step.Reached);
        Assert.Contains(step.Notes, n => n.Contains("blacklisted", StringComparison.Ordinal));
        Assert.Equal(0, step.Hours, 6);
    }

    [Fact]
    public void Blacklisted_item_is_never_got_but_owned_ones_count()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["pick"] = 3 }, lists: Lists(banned: ["pick"]))
            .Run([new ItemGoal("g", "pick", 5, UseBank: true)]);
        var step = Assert.Single(r.Steps);
        Assert.False(step.Reached);
        Assert.Equal(3, step.FromBank["pick"], 6);
        Assert.Equal(2, step.Missing["pick"], 6);
        Assert.Empty(step.Segments);
    }

    [Fact]
    public void Blacklisted_main_product_rules_a_row_out_but_a_byproduct_does_not()
    {
        var lists = Lists(banned: ["gem"]);
        var mine = new PlanRow("ore", "Ore", true, 1, 1000, 100, D(("ore", 100), ("gem", 1)), D());
        var cut = new PlanRow("gem", "Gem", true, 1, 1000, 100, D(("gem", 50)), D());
        Assert.False(lists.Bans(mine));
        Assert.True(lists.Bans(cut));
        Assert.False(PlanLists.None.Bans(cut));
    }

    [Fact]
    public void Level_goal_skips_rows_making_a_blacklisted_item()
    {
        // Banning bars leaves only kit and pick (1 XP/h each): the level goal must use one of those.
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9, ["pick"] = 1e9 }, lists: Lists(banned: ["bar"]))
            .Run([new SkillLevelGoal("g", "smithing", 2, LevelMethod.XpPerHour, [])]);
        Assert.DoesNotContain(r.Steps[0].Segments, x => x.RowId is "bar" or "fastbar");
        Assert.NotEmpty(r.Steps[0].Segments);
    }

    [Fact]
    public void Item_goal_gets_its_inputs_first()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>());
        var r = planner.Run([new ItemGoal("g", "bar", 50, UseBank: true)]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        var child = Assert.Single(step.Children);
        Assert.Equal("ore", child.ItemId);
        Assert.Equal(1, child.Hours, 6);     // 100 ore at 100/h
        Assert.Equal(1, step.Hours, 6);      // 50 bars at 50/h
        Assert.Equal(2, r.TotalHours, 6);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Item_goal_uses_the_bank_when_allowed_and_not_otherwise()
    {
        var bank = new Dictionary<string, double> { ["bar"] = 30, ["ore"] = 1e9 };
        var a = new Planner(new FakeRates(), Xp(), bank).Run([new ItemGoal("g", "bar", 50, UseBank: true)]);
        Assert.Equal(20.0 / 50, a.TotalHours, 6);
        // From scratch: the 50 bars (1 h) and their 100 ore (1 h); the bank's ore is ignored too.
        var b = new Planner(new FakeRates(), Xp(), bank).Run([new ItemGoal("g", "bar", 50, UseBank: false)]);
        Assert.Equal(2, b.TotalHours, 6);
    }

    [Fact]
    public void Demand_table_sums_per_goal_and_counts_an_item_target_once()
    {
        // Goal A: 50 bars with 30 in the bank (20 made, 40 ore mined). Goal B: 20 more bars, from scratch (40 ore).
        var bank = new Dictionary<string, double> { ["bar"] = 30 };
        var r = new Planner(new FakeRates(), Xp(), bank).Run(
        [
            new ItemGoal("a", "bar", 50, UseBank: true),
            new ItemGoal("b", "bar", 20, UseBank: false),
        ]);
        var demand = PlanDemand.Demand(r.Steps, id => id).ToDictionary(l => l.ItemId);
        var bar = demand["bar"].PerGoal;
        Assert.Equal(50, bar["a"].Need, 6);
        Assert.Equal(30, bar["a"].Bank, 6);
        Assert.Equal(20, bar["a"].Make, 6);
        Assert.Equal(20, bar["b"].Need, 6);
        Assert.Equal(20, bar["b"].Make, 6);
        Assert.Equal(0, bar["b"].Bank, 6);
        var ore = demand["ore"].PerGoal;
        Assert.Equal(40, ore["a"].Need, 6);
        Assert.Equal(40, ore["a"].Make, 6);
        // The ore step's own bank line repeats what the bar step took: counted once, at the bar step.
        Assert.Equal(40, ore["a"].Bank, 6);
        Assert.Equal(40, ore["b"].Need, 6);
        Assert.Equal(70, demand["bar"].Need, 6);
    }

    [Fact]
    public void Shared_steps_merge_the_same_rows_across_goals_only()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run(
        [
            new ActionGoal("a1", "smithing", ["bar"], 100),
            new ActionGoal("a2", "smithing", ["bar"], 10),
            new ActionGoal("b", "smithing", ["bar"], 50),
        ]);
        // a1 and a2 are one goal (a Mastery task's targets): only b makes the bar row shared.
        string Tab(string id) => id.StartsWith('a') ? "A" : "B";
        var shared = PlanDemand.Shared(r.Steps, Tab);
        var bar = Assert.Single(shared, x => x.Key == "row:smithing/bar");
        Assert.Equal(["A", "B"], bar.PerGoal.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(110, bar.PerGoal["A"].Actions, 6);
        Assert.Equal(50, bar.PerGoal["B"].Actions, 6);
        Assert.Equal(110.0 / 50 + 1, bar.Hours, 6);
        Assert.Contains(shared, x => x.Key.StartsWith("row:mining/", StringComparison.Ordinal));
        // One goal alone shares nothing.
        Assert.Empty(PlanDemand.Shared(r.Steps, _ => "A"));
    }

    private static Dictionary<string, double> Bank(params (string Id, double Q)[] items) => items.ToDictionary(x => x.Id, x => x.Q, StringComparer.Ordinal);

    [Fact]
    public void Progress_stays_done_when_a_later_step_spends_an_earlier_steps_output()
    {
        // 50 bars from scratch: mine 100 ore (step 0/0), smelt 50 bars (step 0) — 1 h each.
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run([new ItemGoal("g", "bar", 50, UseBank: false)]);
        var nodes = PlanTracking.Nodes(r.Steps);
        Assert.Equal(["0/0", "0"], nodes.Select(n => n.Path));
        var baseline = new ProgressBaseline(Xp(), Bank());
        // All the ore mined, nothing smelted.
        var a = PlanTracking.Compute(nodes, baseline, Xp(), Bank(("ore", 100)));
        Assert.Equal(1, a.Nodes["0/0"], 6);
        Assert.Equal(0, a.Nodes["0"], 6);
        Assert.Equal(0.5, a.Goals["g"], 6);
        // 30 bars smelted (60 ore spent): the ore step stays done.
        var b = PlanTracking.Compute(nodes, baseline, Xp(), Bank(("ore", 40), ("bar", 30)));
        Assert.Equal(1, b.Nodes["0/0"], 6);
        Assert.Equal(0.6, b.Nodes["0"], 6);
        Assert.Equal(0.8, b.Goals["g"], 6);
    }

    [Fact]
    public void Progress_of_an_action_goal_follows_xp_since_its_start()
    {
        var r = new Planner(new FakeRates(), Xp(smith: 500), Bank(("ore", 1e9))).Run([new ActionGoal("g", "smithing", ["bar"], 100)]);
        var nodes = PlanTracking.Nodes(r.Steps);
        var node = Assert.Single(nodes);
        var xp = Assert.Single(node.Xp);
        Assert.Equal(500, xp.StartXp, 6);
        var p = PlanTracking.Compute(nodes, new ProgressBaseline(Xp(smith: 500), Bank(("ore", 1e9))), Xp(smith: 500 + xp.XpGained / 4), Bank(("ore", 1e9)));
        Assert.Equal(0.25, p.Nodes["0"], 6);
        Assert.Equal(0.25, p.Goals["g"], 6);
    }

    [Fact]
    public void Progress_of_an_item_made_for_two_goals_fills_them_in_plan_order()
    {
        var r = new Planner(new FakeRates(), Xp(), Bank(("ore", 1e9))).Run(
        [
            new ItemGoal("a", "bar", 50, UseBank: false),
            new ItemGoal("b", "bar", 20, UseBank: false),
        ]);
        var nodes = PlanTracking.Nodes(r.Steps);
        var p = PlanTracking.Compute(nodes, new ProgressBaseline(Xp(), Bank(("ore", 1e9))), Xp(), Bank(("ore", 1e9), ("bar", 60)));
        Assert.Equal(1, p.Goals["a"], 6);
        Assert.Equal(0.5, p.Goals["b"], 6);
    }

    /// <summary>A guild goal is done when the game says so: what was mined for it stays done when the bars from it are gone, and what others made is still theirs.</summary>
    [Fact]
    public void Progress_of_a_goal_the_game_calls_done_is_all_done()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run([new ItemGoal("guild", "bar", 50, UseBank: false), new ItemGoal("own", "bar", 20, UseBank: false)]);
        var nodes = PlanTracking.Nodes(r.Steps);
        var baseline = new ProgressBaseline(Xp(), Bank());
        var without = PlanTracking.Compute(nodes, baseline, Xp(), Bank(("bar", 10)));
        Assert.True(without.Goals["guild"] < 1);
        var p = PlanTracking.Compute(nodes, baseline, Xp(), Bank(("bar", 10)), new HashSet<string> { "guild" });
        Assert.All(nodes.Where(n => n.GoalId == "guild"), n => Assert.Equal(1, p.Nodes[n.Path], 6));
        Assert.Equal(1, p.Goals["guild"], 6);
        Assert.True(p.Goals["own"] < 1);
    }

    private const string Def = "MelvorBase:Defensive", Foc = "MelvorBase:Focused", Mag = "MelvorBase:Magic";

    private static CombatTarget T(string id, double need, string measure, string? style = null, string? stance = null, params string[] enemies) =>
        new(id, need, measure, (enemies.Length == 0 ? ["golem"] : enemies).ToHashSet(StringComparer.Ordinal), style, stance);

    [Fact]
    public void Combat_schedule_runs_one_block_when_one_configuration_covers_every_target()
    {
        // Defence: evade 1,000 attacks (any style); Defence: 200 kills with Focused stance; Magic: 300 kills with Magic.
        var targets = new[] { T("evade", 1000, "evades"), T("focused", 200, "kills", stance: Foc), T("magic", 300, "kills", style: Mag) };
        var configs = new[]
        {
            new CombatConfig("golem|magic|focused", "golem", Mag, Foc, null, 100, 0, 0, 400),
            new CombatConfig("golem|any", "golem", null, null, null, 150, 0, 0, 500),
            new CombatConfig("golem|magic", "golem", Mag, null, null, 90, 0, 0, 300),
        };
        var plan = CombatSchedule.Solve(targets, configs);
        var block = Assert.Single(plan.Blocks);
        Assert.Equal("golem|magic|focused", block.Config.Key);
        Assert.Equal(3, block.Hours, 6); // Magic's 300 kills at 100/h; the evades and Focused kills are done before.
        Assert.Equal(1000, block.Advances["evade"], 6);
        Assert.Equal(200, block.Advances["focused"], 6);
        Assert.Equal(300, block.Advances["magic"], 6);
        Assert.Empty(plan.Unreachable);
    }

    [Fact]
    public void Combat_schedule_keeps_separate_blocks_when_no_configuration_covers_two_targets()
    {
        var targets = new[] { T("a", 100, "kills", enemies: "golem"), T("b", 100, "kills", enemies: "dragon"), T("c", 5, "kills", enemies: "nowhere") };
        var configs = new[]
        {
            new CombatConfig("golem", "golem", null, null, null, 50, 0, 0, 0),
            new CombatConfig("dragon", "dragon", null, null, null, 10, 0, 0, 0),
        };
        var plan = CombatSchedule.Solve(targets, configs);
        Assert.Equal(2, plan.Blocks.Count);
        Assert.All(plan.Blocks, b => Assert.Single(b.Advances));
        Assert.Equal(12, plan.Blocks.Sum(b => b.Hours), 6);
        Assert.Equal(["c"], plan.Unreachable);
    }

    [Fact]
    public void Combat_schedule_puts_incompatible_stances_in_different_blocks()
    {
        var targets = new[] { T("focused", 100, "kills", stance: Foc), T("defensive", 100, "kills", stance: Def) };
        var configs = new[]
        {
            new CombatConfig("f", "golem", null, Foc, null, 50, 0, 0, 0),
            new CombatConfig("d", "golem", null, Def, null, 25, 0, 0, 0),
            new CombatConfig("any", "golem", null, null, null, 1000, 0, 0, 0),
        };
        var plan = CombatSchedule.Solve(targets, configs);
        Assert.Equal(["f", "d"], plan.Blocks.Select(b => b.Config.Key));
        Assert.Equal(6, plan.Blocks.Sum(b => b.Hours), 6);
    }

    [Fact]
    public void Two_compatible_kill_goals_share_one_fight_counted_once()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("golem", "Golem", 100, D(), D(), D()) { EvadesPerHour = 400 });
        var plan = new Planner(rates, Xp(), D()).Run(
        [
            new KillGoal("kills", ["golem"], 300, null, null, false, "Kill"),
            new KillGoal("evades", ["golem"], 800, null, null, false, "Evade") { Evades = true },
        ]);
        Assert.Equal(3, plan.TotalHours, 6);
        Assert.Equal(3, plan.Steps[0].TotalHours, 6);
        Assert.Equal(0, plan.Steps[1].TotalHours, 6);
        Assert.Equal("golem", plan.Steps[1].Enemy);
        Assert.Equal(300, plan.Steps[0].Advances["kills"], 6);
        Assert.Equal(800, plan.Steps[1].Advances["evades"], 6);
    }

    [Fact]
    public void An_action_goal_can_count_what_is_made()
    {
        // 50 crafts an hour, three nails each: 300 nails are 100 crafts, 300 crafts take three times as long.
        double Hours(bool outputs) => new Planner(new FakeRates { Extra = (skill, _) => skill == "smithing" ? [new PlanRow("nails", "Nails", true, 1, 100, 50, D(("nail", 150)), D())] : [] },
            Xp(), new Dictionary<string, double>()).Run([new ActionGoal("g", "smithing", ["nails"], 300) { Outputs = outputs }]).TotalHours;
        Assert.Equal(2, Hours(true), 6);
        Assert.Equal(6, Hours(false), 6);
    }

    [Fact]
    public void Locked_action_is_reported_not_reached()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run([new ActionGoal("g", "smithing", ["fastbar"], 10)]);
        Assert.False(r.Steps[0].Reached);
        Assert.Contains(r.Steps[0].Notes, n => n.Contains("unlocked", StringComparison.Ordinal));
    }

    [Fact]
    public void Combat_goal_uses_the_given_rates()
    {
        var rates = new Dictionary<string, double> { ["MelvorBase:Attack"] = 20_000, ["MelvorBase:Hitpoints"] = 5_000 };
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>())
            .Run([new CombatLevelGoal("g", ["MelvorBase:Attack"], 30, rates, null)]);
        Assert.Equal(ExperienceTable.XpForLevel(30) / 20_000, r.TotalHours, 6);
        Assert.Contains(r.Skills, s => s.Skill == "MelvorBase:Hitpoints" && s.XpGained > 0);
    }

    [Fact]
    public void Rows_are_asked_once_per_level_not_per_segment_merge()
    {
        var fake = new FakeRates();
        new Planner(fake, Xp(), new Dictionary<string, double> { ["ore"] = 1e9 }).Run([new SkillLevelGoal("g", "smithing", 20, LevelMethod.XpPerHour, [])]);
        Assert.InRange(fake.RowsCalls, 19, 21);
    }

    [Fact]
    public void Combat_search_progress_reaches_the_caller()
    {
        var seen = new List<PlanProgress>();
        new Planner(new FakeRates(), Xp(), new Dictionary<string, double>())
            .Run([new ActionGoal("a", "mining", ["ore"], 10), new CombatLevelGoal("g", ["MelvorBase:Attack"], 10, null, null)], seen.Add);
        Assert.Contains(seen, p => p.Phase == "training" && p.GoalsDone == 1 && p.Done == 1 && p.Total == 2);
        var half = seen.First(p => p.Phase == "training" && p.Done == 1);
        Assert.Equal(0.75, half.Fraction, 6);
        Assert.Equal(1, seen[^1].Fraction, 6);
    }

    /// <summary>Fire and Water at 100 an hour each, or a pack making 75 of both an hour (a Steam Rune Pack).</summary>
    private static FakeRates PackRates()
    {
        var rates = new FakeRates
        {
            Extra = (skill, _) => skill == "mining"
                ?
                [
                    new PlanRow("fire", "Fire", true, 1, 1, 100, D(("fire", 100)), D()),
                    new PlanRow("water", "Water", true, 1, 1, 100, D(("water", 100)), D()),
                    new PlanRow("pack", "Pack", true, 1, 1, 75, D(("fire", 75), ("water", 75)), D()),
                ]
                : [],
        };
        rates.Hours["fire"] = 0.01;
        rates.Hours["water"] = 0.01;
        rates.MoreProducers["fire"] = [new PlanProducer("mining", "fire"), new PlanProducer("mining", "pack")];
        rates.MoreProducers["water"] = [new PlanProducer("mining", "water"), new PlanProducer("mining", "pack")];
        return rates;
    }

    [Theory]
    [InlineData("fire", "water")]
    [InlineData("water", "fire")]
    public void A_row_making_two_wanted_items_is_credited_for_both(string first, string second)
    {
        // Separately: 3 h + 3 h. The pack: 4 h for 300 of each, the second goal from the bank.
        var r = new Planner(PackRates(), Xp(), D()).Run([new ItemGoal("a", first, 300, true), new ItemGoal("b", second, 300, true)]);
        Assert.Equal("row:mining/pack", r.Steps[0].Source);
        Assert.Equal(4, r.Steps[0].Hours, 6);
        Assert.Equal(0, r.Steps[1].TotalHours, 6);
        Assert.Equal(300, r.Steps[1].FromBank[second], 6);
        Assert.Contains(r.Steps[0].Notes, n => n.Contains("Also makes about 300 " + second, StringComparison.Ordinal));
        Assert.Equal(4, r.TotalHours, 6);
    }

    [Fact]
    public void A_row_making_two_items_is_not_credited_for_one_nobody_wants()
    {
        var r = new Planner(PackRates(), Xp(), D()).Run([new ItemGoal("a", "fire", 300, true)]);
        Assert.Equal("row:mining/fire", r.Steps[0].Source);
        Assert.Equal(3, r.TotalHours, 6);
    }

    [Fact]
    public void Inputs_of_one_step_credit_a_row_that_makes_several_of_them()
    {
        // A spell's runes: 300 Fire and 300 Water for one recipe; the pack makes both.
        var rates = PackRates();
        rates.RecipeList.Add(new PlanRecipe("shop:spell", PlanRecipe.Shop, "Spell", D(("spell", 1)), D(("fire", 300), ("water", 300)),
            D(), true, null, null, D()));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("a", "spell", 1, true)]);
        var fire = r.Steps[0].Children.First(c => c.ItemId == "fire");
        Assert.Equal("row:mining/pack", fire.Source);
        Assert.Equal(4, r.TotalHours, 6);
    }

    [Fact]
    public void Enemy_drop_is_a_source_when_no_skill_makes_it()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 100, D(("MelvorBase:Attack", 5000)), D(("hide", 50), ("bones", 100)), D(("food", 20))));
        var r = new Planner(rates, Xp(), D(("food", 1000))).Run([new ItemGoal("g", "hide", 100, true)]);
        var step = r.Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("dragon", step.Enemy);
        Assert.Equal(2, step.Hours, 6);
        Assert.Equal(200, step.Kills, 6);
        Assert.Equal(200, step.Produced["bones"], 6);
        Assert.Equal(40, step.FromBank["food"], 6);
        Assert.Equal(10_000, step.Skills.Single(k => k.Skill == "MelvorBase:Attack").XpGained, 6);
        Assert.Empty(r.Shopping);
    }

    private static PlanPassive Herb(string item = "herb", string lane = "farm:herbs", Dictionary<string, double>? costs = null) =>
        new($"farm:{item}", lane, "Herb plots", $"{item} plots", PlanPassive.Farm, "MelvorBase:Farming", true, D((item, 10)), costs ?? D(), 100);

    [Fact]
    public void Passive_lane_grows_alongside_earlier_steps()
    {
        var rates = new FakeRates();
        rates.PassiveList.Add(Herb());
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("o", "ore", 1000, false), new ItemGoal("h", "herb", 50, false)]);
        Assert.Equal(10, r.Steps[0].TotalHours, 6);
        var herb = r.Steps[1];
        Assert.Equal(Planner.PassivePrefix + "farm:herb", herb.Source);
        Assert.Equal(0, herb.Hours, 6);
        Assert.Equal(50, herb.Produced["herb"], 6);
        Assert.Equal(500, herb.Skills.Single(k => k.Skill == "MelvorBase:Farming").XpGained, 6);
        var lane = Assert.Single(r.Passive!);
        Assert.Equal(5, lane.Hours, 6);
        Assert.Equal(0, lane.Waited, 6);
    }

    [Fact]
    public void Passive_lane_needed_at_the_start_is_waited_for_and_shared_by_its_recipes()
    {
        var rates = new FakeRates();
        rates.PassiveList.Add(Herb());
        rates.PassiveList.Add(Herb("weed"));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("h", "herb", 50, false), new ItemGoal("w", "weed", 50, false)]);
        Assert.Equal(5, r.Steps[0].Wait, 6);
        Assert.Equal(5, r.Steps[0].Hours, 6);
        // Same plots: the weed grows after the herb, hours 5–10.
        Assert.Equal(5, r.Steps[1].Wait, 6);
        Assert.Equal(10, r.TotalHours, 6);
    }

    [Fact]
    public void Passive_lane_inputs_are_got_first_and_it_runs_from_then()
    {
        var rates = new FakeRates { Extra = (skill, _) => skill == "mining" ? [new PlanRow("seedrow", "Seeds", true, 1, 0, 100, D(("seed", 100)), D())] : [] };
        rates.MoreProducers["seed"] = [new PlanProducer("mining", "seedrow")];
        rates.Hours["seed"] = 0.01;
        rates.PassiveList.Add(Herb(costs: D(("seed", 10))));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("h", "herb", 50, false)]);
        var step = r.Steps[0];
        Assert.Equal(0.5, step.Children.Single(c => c.ItemId == "seed").TotalHours, 6);
        // Seeds 0–0.5 h, growing 0.5–5.5 h: waits 5 h after the seeds.
        Assert.Equal(5, step.Wait, 6);
        Assert.Equal(5.5, step.TotalHours, 6);
        Assert.Contains(step.Notes, n => n.Contains("first thing", StringComparison.Ordinal));
    }

    [Fact]
    public void Faster_active_source_beats_waiting_on_a_lane()
    {
        var rates = new FakeRates();
        rates.PassiveList.Add(new PlanPassive("farm:ore", "farm:x", "Ore plots", "Ore plots", PlanPassive.Farm, "MelvorBase:Farming", true, D(("ore", 1)), D(), 0));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("o", "ore", 100, false)]).Steps[0];
        Assert.Equal("row:mining/ore", step.Source);
        Assert.Contains(step.Sources, o => o.Key == Planner.PassivePrefix + "farm:ore" && o.Note!.StartsWith("waits", StringComparison.Ordinal));
    }

    private const string Agil = "MelvorBase:Agility";

    private static PlanRow Course(string id, double techPerHour, bool unlocked = true, string tech = "tech:Climbing") =>
        new(id, id, unlocked, 1, 500, 100, D(), D(), Progress: D((tech, techPerHour)));

    [Fact]
    public void Technique_goal_runs_the_course_with_the_most_technique_xp_and_lands_on_the_level()
    {
        var rates = new FakeRates { AgilityRows = _ => [Course("slow", 100), Course("fast", 300), Course("other", 900, tech: "tech:Jumping")] };
        var r = new Planner(rates, Xp(), D(), techniqueXp: D(("tech:Climbing", 0))).Run([new TechniqueGoal("t", "tech:Climbing", 10)]);
        var step = r.Steps[0];
        double want = MoreProgressReader.TechniqueXpFor(10);
        Assert.True(step.Reached);
        Assert.All(step.Segments, g => Assert.Equal("fast", g.RowId));
        Assert.Equal(want / 300, step.Hours, 6);
        var t = Assert.Single(r.Techniques!);
        Assert.Equal(10, t.ToLevel);
        Assert.Equal(want, t.XpGained, 3);
        Assert.Equal(500 * want / 300, r.Skills.Single(k => k.Skill == Agil).XpGained, 3);
    }

    [Fact]
    public void Technique_goal_picks_again_when_a_technique_level_unlocks_a_better_course()
    {
        var rates = new FakeRates
        {
            AgilityRows = xp => [Course("slow", 100), Course("late", 1000, MoreProgressReader.TechniqueLevel(xp.GetValueOrDefault("tech:Climbing"), 40) >= 5)],
        };
        var step = new Planner(rates, Xp(), D()).Run([new TechniqueGoal("t", "tech:Climbing", 10)]).Steps[0];
        Assert.Equal(["slow", "late"], step.Segments.Select(g => g.RowId).Distinct().ToArray());
        double at5 = MoreProgressReader.TechniqueXpFor(5);
        Assert.Equal(at5 / 100 + (MoreProgressReader.TechniqueXpFor(10) - at5) / 1000, step.Hours, 6);
    }

    [Fact]
    public void Technique_goal_already_met_takes_no_time_and_any_agility_step_levels_techniques()
    {
        var rates = new FakeRates { AgilityRows = _ => [Course("c", 100)] };
        var r = new Planner(rates, Xp(), D(), techniqueXp: D(("tech:Climbing", MoreProgressReader.TechniqueXpFor(12))))
            .Run([new TechniqueGoal("t", "tech:Climbing", 10), new ActionGoal("a", "agility", ["c"], 1000)]);
        Assert.Equal(0, r.Steps[0].Hours, 9);
        Assert.Contains(r.Steps[0].Notes, n => n.StartsWith("Already", StringComparison.Ordinal));
        Assert.Equal(1000, r.Techniques!.Single().XpGained, 6);
    }

    [Fact]
    public void Kill_goal_fights_the_eligible_enemy_done_soonest()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("a", "A", 100, D(), D(), D()));
        rates.Fights.Add(new PlanCombatSource("b", "B", 200, D(), D(), D()));
        rates.Fights.Add(new PlanCombatSource("c", "C", 1000, D(), D(), D()));
        var step = new Planner(rates, Xp(), D()).Run([new KillGoal("g", ["a", "b"], 400, null, null, false, "Kill ×400")]).Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("b", step.Enemy);
        Assert.Equal(2, step.Hours, 6);
        Assert.Equal(400, step.Kills, 6);
    }

    [Fact]
    public void Damage_goal_counts_kills_by_the_enemy_hitpoints()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("a", "A", 100, D(), D(), D(), Hitpoints: 100));
        rates.Fights.Add(new PlanCombatSource("b", "B", 150, D(), D(), D(), Hitpoints: 50));
        var step = new Planner(rates, Xp(), D()).Run([new KillGoal("g", ["a", "b"], 10_000, null, null, true, null)]).Steps[0];
        Assert.Equal("a", step.Enemy);
        Assert.Equal(1, step.Hours, 6);
        Assert.Equal(100, step.Kills, 6);
    }

    [Fact]
    public void Kill_goal_still_fights_when_a_supply_has_no_known_source()
    {
        var rates = new FakeRates();
        // "bolts": not in the bank, no producer, no unit hours: the fight is still planned, the bolts listed to get.
        rates.Fights.Add(new PlanCombatSource("a", "A", 100, D(), D(), D(("bolts", 50))));
        var plan = new Planner(rates, Xp(), D()).Run([new KillGoal("g", ["a"], 200, null, null, false, null)]);
        var step = plan.Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("a", step.Enemy);
        Assert.Equal(2, step.Hours, 6);
        Assert.Equal(100, step.Consumed["bolts"], 6);
    }

    [Fact]
    public void Single_hit_goal_counts_big_hits_per_kill()
    {
        var rates = new FakeRates();
        // A: 100 kills/h, 50 big hits/h (0.5 per kill); B: 50 kills/h, 100 big hits/h (2 per kill): B lands 300 sooner.
        rates.Fights.Add(new PlanCombatSource("a", "A", 100, D(), D(), D(), BigHitsPerHour: 50));
        rates.Fights.Add(new PlanCombatSource("b", "B", 50, D(), D(), D(), BigHitsPerHour: 100));
        rates.Fights.Add(new PlanCombatSource("c", "C", 500, D(), D(), D()));
        var step = new Planner(rates, Xp(), D()).Run([new KillGoal("g", ["a", "b", "c"], 300, null, "MelvorBase:Crush", false, null) { MinHit = 70 }]).Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("b", step.Enemy);
        Assert.Equal(3, step.Hours, 6);
        Assert.Equal(150, step.Kills, 6);
        Assert.Contains("hits of ≥ 70", step.Title);
    }

    [Fact]
    public void Combat_level_goal_spends_the_spots_supplies_and_banks_its_drops()
    {
        var rates = new FakeRates
        {
            SpotCosts = D(("food", 100), ("arrows", 1000)),
            SpotGives = D(("bones", 10)),
        };
        var plan = new Planner(rates, Xp(), D(("food", 10_000), ("arrows", 100))).Run([new CombatLevelGoal("g", ["MelvorBase:Ranged"], 10, null, null)]);
        var step = plan.Steps[0];
        double h = step.Hours;
        Assert.True(h > 0);
        Assert.Equal(100 * h, step.Consumed["food"], 6);
        Assert.Equal(1000 * h, step.Consumed["arrows"], 6);
        Assert.Equal(100 * h, step.FromBank["food"], 6);
        // No way to make arrows: the bank's 100 are used, the rest goes to the shopping list.
        Assert.Equal(1000 * h - 100, plan.Shopping.Single(x => x.ItemId == "arrows").Quantity, 6);
        Assert.Equal(10 * h, step.Produced["bones"], 6);
    }

    /// <summary>Foods: "shrimp" 100 HP (0.001 h to make), "glowfin" 500 HP (0.01 h), "cake" 300 HP (can't be made).</summary>
    private static FakeRates FoodRates()
    {
        var rates = new FakeRates();
        rates.FoodList.AddRange([new PlanFood("shrimp", 100), new PlanFood("glowfin", 500), new PlanFood("cake", 300)]);
        rates.Hours["shrimp"] = 0.001; // 1e-5 h per HP
        rates.Hours["glowfin"] = 0.01; // 2e-5 h per HP
        return rates;
    }

    [Fact]
    public void Fight_food_comes_from_the_bank_first_then_the_food_fastest_per_hp()
    {
        var rates = FoodRates();
        // 10 kills/h, 30,000 HP of food an hour (simulated with glowfin), 4 hours: 120,000 HP.
        rates.Fights.Add(new PlanCombatSource("a", "A", 10, D(), D(), D(), FoodHp: new PlanFoodNeed(30_000, "glowfin", 500)));
        // Cake: 300 × 300 = 90,000 HP (3 hours): used; the 30,000 HP left made as shrimp (fastest per HP), not glowfin.
        var step = new Planner(rates, Xp(), D(("cake", 300))).Run([new KillGoal("g", ["a"], 40, null, null, false, null)]).Steps[0];
        Assert.True(step.Reached);
        Assert.Equal(300, step.Consumed["cake"], 6);
        Assert.Equal(300, step.Consumed["shrimp"], 6);
        Assert.False(step.Consumed.ContainsKey("glowfin"));
    }

    [Fact]
    public void Fight_food_skips_bank_food_that_lasts_under_an_hour()
    {
        var rates = FoodRates();
        rates.Fights.Add(new PlanCombatSource("a", "A", 10, D(), D(), D(), FoodHp: new PlanFoodNeed(30_000, "glowfin", 500)));
        // 50 cakes = 15,000 HP: half an hour: not worth switching to; all 120,000 HP as shrimp.
        var step = new Planner(rates, Xp(), D(("cake", 50))).Run([new KillGoal("g", ["a"], 40, null, null, false, null)]).Steps[0];
        Assert.False(step.Consumed.ContainsKey("cake"));
        Assert.Equal(1200, step.Consumed["shrimp"], 6);
    }

    [Fact]
    public void Kill_goal_takes_the_stocked_loadout_when_making_supplies_is_slower()
    {
        var rates = new FakeRates();
        rates.Hours["rune arrows"] = 0.01; // 36 s each to make
        // Fastest: 200 kills/h on 1,000 rune arrows/h (none in the bank); stocked: 150 kills/h on bronze arrows the bank has.
        rates.Fights.Add(new PlanCombatSource("a", "A", 200, D(), D(), D(("rune arrows", 1000)))
        {
            Stocked = new PlanCombatSource("a", "A", 150, D(), D(), D(("bronze arrows", 800))) { BankSupplies = true },
        });
        var step = new Planner(rates, Xp(), D(("bronze arrows", 100_000))).Run([new KillGoal("g", ["a"], 300, null, null, false, null)]).Steps[0];
        Assert.True(step.Reached);
        Assert.Equal(2, step.Hours, 6);
        Assert.Equal(1600, step.Consumed["bronze arrows"], 6);
        Assert.False(step.Consumed.ContainsKey("rune arrows"));
        Assert.Contains(step.Notes, n => n.Contains("short of"));
    }

    [Fact]
    public void Kill_goal_keeps_the_fastest_loadout_when_its_supplies_are_quick_to_make()
    {
        var rates = new FakeRates();
        rates.Hours["rune arrows"] = 1e-6;
        rates.Fights.Add(new PlanCombatSource("a", "A", 200, D(), D(), D(("rune arrows", 1000)))
        {
            Stocked = new PlanCombatSource("a", "A", 150, D(), D(), D(("bronze arrows", 800))) { BankSupplies = true },
        });
        var step = new Planner(rates, Xp(), D(("bronze arrows", 100_000))).Run([new KillGoal("g", ["a"], 300, null, null, false, null)]).Steps[0];
        Assert.Equal(1.5, step.Hours, 6);
        Assert.False(step.Consumed.ContainsKey("bronze arrows"));
    }

    [Fact]
    public void Combat_level_goal_trains_with_bank_supplies_when_sooner()
    {
        var rates = new FakeRates
        {
            SpotCosts = D(("runes", 5000)),
            // Half the XP, on runes the bank has plenty of.
            SpotStocked = new PlanCombatSpot(new Dictionary<string, double> { ["MelvorBase:Magic"] = 5_000 }, "stocked", null, D(("air runes", 1000))),
        };
        rates.Hours["runes"] = 0.01;
        var step = new Planner(rates, Xp(), D(("air runes", 1e7))).Run([new CombatLevelGoal("g", ["MelvorBase:Magic"], 20, null, null)]).Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("stocked", step.CombatSpot);
        Assert.True(step.Consumed.ContainsKey("air runes"));
        Assert.False(step.Consumed.ContainsKey("runes"));
    }

    [Fact]
    public void Kill_goal_with_no_enemy_it_can_kill_is_not_reached()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("a", "A", 0, D(), D(), D()));
        var step = new Planner(rates, Xp(), D()).Run([new KillGoal("g", ["a"], 10, null, null, false, null)]).Steps[0];
        Assert.False(step.Reached);
        Assert.Null(step.Enemy);
    }

    [Fact]
    public void Fight_supplies_are_made_as_sub_steps_or_listed_when_off()
    {
        FakeRates Rates()
        {
            var r = new FakeRates();
            r.Hours["bar"] = 0.02;
            r.Fights.Add(new PlanCombatSource("golem", "Golem", 100, D(), D(("hide", 10)), D(("bar", 50))));
            return r;
        }
        var on = new Planner(Rates(), Xp(), D(("ore", 1e9))).Run([new ItemGoal("g", "hide", 10, false)]);
        Assert.Equal("golem", on.Steps[0].Enemy);
        Assert.Contains(on.Steps[0].Children, c => c.ItemId == "bar" && c.Produced.GetValueOrDefault("bar") >= 50 - 1e-6);
        Assert.Empty(on.Shopping);

        var off = new Planner(Rates(), Xp(), D(("ore", 1e9)), fightSupplies: false).Run([new ItemGoal("g", "hide", 10, false)]);
        Assert.Empty(off.Steps[0].Children);
        Assert.Equal(50, off.Shopping.Single(l => l.ItemId == "bar").Quantity, 6);
    }

    [Fact]
    public void Self_feeding_fight_covers_its_own_use_less_one_standard_deviation()
    {
        var rates = new FakeRates();
        rates.Hours["arrows"] = 0.001;
        rates.Fights.Add(new PlanCombatSource("archer", "Archer", 100, D(), D(("hide", 10), ("arrows", 100)), D(("arrows", 100))));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 100, false)]);
        var step = r.Steps[0];
        Assert.Equal(10, step.Hours, 6);
        // 1,000 used, 1,000 expected dropped: 1,000 − √1,000 covered, the rest (√1,000) got outside the plan (no way to make it).
        Assert.Equal(Math.Sqrt(1000), r.Shopping.Single(l => l.ItemId == "arrows").Quantity, 6);
        Assert.Contains(step.Notes, n => n.StartsWith("Self-feeding", StringComparison.Ordinal));
    }

    [Fact]
    public void No_fight_is_planned_for_a_fights_supplies()
    {
        var rates = new FakeRates();
        rates.Hours["bones"] = 0.01;
        rates.Fights.Add(new PlanCombatSource("a", "A", 100, D(), D(("hide", 10)), D(("bones", 10))));
        rates.Fights.Add(new PlanCombatSource("b", "B", 100, D(), D(("bones", 100)), D()));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]);
        Assert.Equal("a", r.Steps[0].Enemy);
        Assert.DoesNotContain(r.Steps[0].Children, c => c.Enemy is not null);
        Assert.Equal(10, r.Shopping.Single(l => l.ItemId == "bones").Quantity, 6);
    }

    [Fact]
    public void Enemy_the_gear_cannot_kill_is_named_not_used()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 0, D(), D(("hide", 0)), D()));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]).Steps[0];
        Assert.False(step.Reached);
        Assert.Null(step.Enemy);
        Assert.Contains(step.Notes, n => n.Contains("Dragon") && n.Contains("kills none"));
    }

    // One Pumpkin from something that drops 1 to 3 of them was planned as half a drop: half the kills, and half the arrows for them.
    [Fact]
    public void One_of_a_drop_that_brings_several_takes_a_whole_drop_and_is_still_one()
    {
        var rates = new FakeRates();
        rates.Hours["arrows"] = 0.001;
        rates.Fights.Add(new PlanCombatSource("jack", "Jack", 300, D(), D(("pumpkin", 1), ("bones", 300)), D(("arrows", 100)))
            { Odds = new Dictionary<string, DropOdds> { ["pumpkin"] = new([new DropRoll(1 / 600.0, 1, 3)]) } });
        PlanStep Get(double n) => new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "pumpkin", n, false)]).Steps[0];
        var one = Get(1);
        Assert.Equal(600, one.Kills, 6);
        Assert.Equal(2, one.Hours, 6);
        Assert.Equal(200, one.Consumed["arrows"], 6);
        Assert.Equal(600, one.Produced["bones"], 6);
        // What the queue asks for is still one, and it is said that there can be more.
        Assert.Equal(1, one.Produced["pumpkin"], 6);
        Assert.Contains(one.Notes, n => n.StartsWith("Jack drops 1 to 3 pumpkin at a time", StringComparison.Ordinal));
        // Hundreds of them are as the rate says.
        var many = Get(500);
        Assert.InRange(many.Hours, 500, 501);
        Assert.Equal(500, many.Produced["pumpkin"], 6);
        Assert.DoesNotContain(many.Notes, n => n.Contains("at a time"));
    }

    private static PlanCombatSource Worn(string id, string item) => new(id, id.ToUpperInvariant(), 0, D(), D((item, 0)), D());

    private static PlanCombatSource Owned(string id, string item, double perHour) => new(id, id.ToUpperInvariant(), perHour * 10, D(), D((item, perHour)), D(), Loadout: id + "|sig");

    [Fact]
    public void An_item_only_a_fight_gives_is_got_in_the_best_gear_you_own_when_what_you_wear_kills_none()
    {
        var rates = new FakeRates();
        rates.Fights.Add(Worn("slime", "gel"));
        rates.Best["slime"] = Owned("slime", "gel", 5);
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "gel", 10, false)]).Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("slime", step.Enemy);
        Assert.Equal("slime|sig", step.FightLoadout);
        Assert.Equal(2, step.Hours, 6);
        Assert.Contains(step.Notes, n => n.Contains("What you're wearing can't win this fight"));
        Assert.True(Assert.Single(step.Sources).Available);
    }

    [Fact]
    public void A_fight_what_you_wear_cannot_win_is_there_to_choose_and_then_planned_in_the_best_gear_you_own()
    {
        var rates = new FakeRates();
        rates.Fights.Add(Worn("rock", "ore"));
        rates.Best["rock"] = Owned("rock", "ore", 5);
        // Mining gives ore too, so nothing is looked for (it takes seconds), but it isn't ruled out either.
        var mined = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]).Steps[0];
        Assert.Equal("row:mining/ore", mined.Source);
        Assert.Empty(rates.Searched);
        Assert.True(mined.Sources.Single(o => o.Key == "enemy:rock") is { Available: false, Untried: true });
        var goal = new ItemGoal("g", "ore", 100, false) { Sources = new Dictionary<string, string> { ["ore"] = "enemy:rock" } };
        var fought = new Planner(rates, Xp(), D()).Run([goal]).Steps[0];
        Assert.Equal("enemy:rock", fought.Source);
        Assert.Equal(20, fought.Hours, 6);
        Assert.DoesNotContain(fought.Notes, n => n.Contains("your choice"));
    }

    [Fact]
    public void A_guild_task_for_drops_finds_gear_for_it_although_a_skill_gives_the_item_too()
    {
        var rates = new FakeRates();
        rates.Fights.Add(Worn("rock", "ore"));
        rates.Best["rock"] = Owned("rock", "ore", 5);
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "ore", 100, false) { From = "enemy:" }]).Steps[0];
        Assert.Equal("enemy:rock", step.Source);
    }

    [Fact]
    public void A_fight_no_gear_you_own_wins_says_so()
    {
        var rates = new FakeRates();
        rates.Fights.Add(Worn("rock", "ore"));
        rates.Best["rock"] = Owned("rock", "ore", 0);
        var goal = new ItemGoal("g", "ore", 100, false) { Sources = new Dictionary<string, string> { ["ore"] = "enemy:rock" } };
        var step = new Planner(rates, Xp(), D()).Run([goal]).Steps[0];
        Assert.Equal("row:mining/ore", step.Source);
        Assert.Contains("ROCK (your choice) isn't available (even the best gear you own can't win it): using the fastest.", step.Notes);
        Assert.True(step.Sources.Single(o => o.Key == "enemy:rock") is { Available: false, Untried: false });
    }

    [Fact]
    public void Only_the_likeliest_few_are_looked_for_until_one_can_be_won()
    {
        var rates = new FakeRates();
        foreach (var i in Enumerable.Range(1, 12))
        {
            rates.Fights.Add(Worn("m" + i, "gel"));
            rates.Best["m" + i] = Owned("m" + i, "gel", i is 2 or 3 or 12 ? i : 0);
        }
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "gel", 10, false)]).Steps[0];
        Assert.Equal("m3", step.Enemy);
        Assert.Equal(["m1", "m2", "m3", "m4"], rates.Searched);
        rates.Searched.Clear();
        foreach (var i in Enumerable.Range(1, 5)) rates.Best["m" + i] = Owned("m" + i, "gel", 0);
        rates.Best["m6"] = Owned("m6", "gel", 1);
        Assert.Equal("m6", new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "gel", 10, false)]).Steps[0].Enemy);
        Assert.Equal(6, rates.Searched.Count);
    }

    [Fact]
    public void Fight_with_a_searched_loadout_names_it()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 100, D(), D(("hide", 10)), D(), Loadout: "dragon|sig"));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]).Steps[0];
        Assert.Equal("dragon|sig", step.FightLoadout);
        Assert.Equal(["dragon"], step.DroppedBy);
    }

    [Fact]
    public void Best_loadout_that_cannot_kill_says_so()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 0, D(), D(("hide", 0)), D(), Loadout: "dragon|sig"));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]).Steps[0];
        Assert.Contains(step.Notes, n => n.Contains("even the best loadout"));
    }

    [Fact]
    public void Chosen_source_beats_the_fastest()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("rock", "Rock golem", 100, D(), D(("ore", 10)), D()));
        var goal = new ItemGoal("g", "ore", 100, false) { Sources = new Dictionary<string, string> { ["ore"] = "enemy:rock" } };
        var step = new Planner(rates, Xp(), D()).Run([goal]).Steps[0];
        Assert.Equal("rock", step.Enemy);
        Assert.Equal("enemy:rock", step.Source);
        Assert.Equal(["row:mining/ore", "enemy:rock"], step.Sources.Select(o => o.Key));
    }

    [Fact]
    public void A_later_input_does_not_spend_an_earlier_inputs_items()
    {
        var r = new Planner(new FakeRates(), Xp(), D()).Run([new ItemGoal("g", "kit", 50, false)]);
        var kit = r.Steps[0];
        Assert.Empty(kit.Missing);
        Assert.Empty(r.Shopping);
        Assert.Equal(100, kit.Consumed["ore"], 6);
        // The pick's ore is mined for the pick (20), not taken from the kit's 100.
        var pick = kit.Children.Single(c => c.ItemId == "pick");
        Assert.Equal(20, pick.Children.Single(c => c.ItemId == "ore").Produced["ore"], 6);
    }

    [Fact]
    public void Item_goal_without_the_bank_makes_its_inputs_too()
    {
        // 500 ore in the bank: counted for a bank goal's inputs, ignored (but kept) for one from scratch.
        var withBank = new Planner(new FakeRates(), Xp(), D(("ore", 500))).Run([new ItemGoal("g", "bar", 50, true)]);
        Assert.Empty(withBank.Steps[0].Children);
        var scratch = new Planner(new FakeRates(), Xp(), D(("ore", 500))).Run([new ItemGoal("g", "bar", 50, false)]);
        var ore = scratch.Steps[0].Children.Single();
        Assert.Equal("ore", ore.ItemId);
        Assert.Equal(100, ore.Produced["ore"], 6);
        Assert.Equal(500, scratch.BankChange.GetValueOrDefault("ore") + 500, 6);
    }

    [Fact]
    public void Goal_options_reach_the_calculator_rows()
    {
        var plain = new Planner(new FakeRates(), Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]).Steps[0];
        var goal = new ItemGoal("g", "ore", 100, false)
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["mining"] = new Dictionary<string, string> { ["pick"] = "on" } },
        };
        var withPick = new Planner(new FakeRates(), Xp(), D()).Run([goal]).Steps[0];
        Assert.Equal(plain.Hours / 2, withPick.Hours, 6);
    }

    [Fact]
    public void Chosen_source_applies_to_inputs()
    {
        var goal = new ItemGoal("g", "bar", 50, false) { Sources = new Dictionary<string, string> { ["ore"] = Planner.BuySource } };
        var r = new Planner(new FakeRates(), Xp(), D()).Run([goal]);
        var ore = r.Steps[0].Children.Single();
        Assert.Equal(Planner.BuySource, ore.Source);
        Assert.Empty(ore.Segments);
        Assert.Equal(100, r.Shopping.Single(l => l.ItemId == "ore").Quantity, 6);
    }

    [Fact]
    public void Unavailable_chosen_source_falls_back()
    {
        var goal = new ItemGoal("g", "bar", 50, false) { Sources = new Dictionary<string, string> { ["bar"] = "row:smithing/fastbar" } };
        var step = new Planner(new FakeRates(), Xp(), D(("ore", 1000))).Run([goal]).Steps[0];
        Assert.Equal("row:smithing/bar", step.Source);
        Assert.Contains(step.Notes, n => n.Contains("your choice"));
    }

    [Fact]
    public void Faster_skilling_beats_a_slow_drop()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("rock", "Rock golem", 100, D(), D(("ore", 10)), D()));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]);
        Assert.Null(r.Steps[0].Enemy);
        Assert.Equal("ore", r.Steps[0].Segments[0].RowId);
    }

    [Fact]
    public void Searched_combat_goal_names_its_spot()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>())
            .Run([new CombatLevelGoal("g", ["MelvorBase:Attack"], 10, null, null)]);
        Assert.Equal("spot:MelvorBase:Attack", r.Steps[0].CombatSpot);
    }

    // ---- shop, openables, upgrades -----------------------------------------------------------------------------------

    private static PlanRecipe Recipe(string key, string kind, (string, double)[] gives, (string, double)[] costs, double gp = 0, bool available = true,
        double? maxUses = null, (string, double)[]? chances = null) =>
        new(key, kind, key, D(gives), D(costs), gp > 0 ? D(("gp", gp)) : D(), available, available ? null : "requirements not met", maxUses, D(chances ?? []));

    [Fact]
    public void Shop_purchase_beats_mining_and_counts_gold()
    {
        var rates = new FakeRates();
        rates.RecipeList.Add(Recipe("shop:ore", PlanRecipe.Shop, [("ore", 1)], [], gp: 5));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]).Steps[0];
        Assert.Equal("shop:ore", step.Source);
        Assert.Equal(0, step.Hours);
        Assert.Equal(500, step.Currencies["gp"], 6);
        Assert.Contains(step.Sources, o => o.Key == "row:mining/ore");
    }

    [Fact]
    public void Locked_or_limited_purchase_is_listed_not_used()
    {
        var rates = new FakeRates();
        rates.RecipeList.Add(Recipe("shop:locked", PlanRecipe.Shop, [("ore", 1)], [], available: false));
        rates.RecipeList.Add(Recipe("shop:few", PlanRecipe.Shop, [("ore", 1)], [], maxUses: 10));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]).Steps[0];
        Assert.Equal("row:mining/ore", step.Source);
        Assert.Contains(step.Sources, o => o.Key == "shop:locked" && !o.Available && o.Note == "requirements not met");
        Assert.Contains(step.Sources, o => o.Key == "shop:few" && !o.Available && o.Note!.Contains("buy limit"));
    }

    [Fact]
    public void Openable_is_got_then_opened_and_rare_drops_are_warned()
    {
        // A geode (mined, 1 per hour of ore) holds a gem at 0.5 % and stone always.
        var rates = new FakeRates { Extra = (skill, _) => skill == "mining" ? [new PlanRow("geodes", "Geodes", true, 1, 1000, 100, D(("geode", 10)), D())] : [] };
        rates.MoreProducers["geode"] = [new PlanProducer("mining", "geodes")];
        rates.Hours["geode"] = 0.1;
        rates.RecipeList.Add(Recipe("open:geode", PlanRecipe.Open, [("gem", 0.005), ("stone", 5)], [("geode", 1)], chances: [("gem", 0.005), ("stone", 1)]));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "gem", 1, false)]).Steps[0];
        Assert.Equal("open:geode", step.Source);
        var child = Assert.Single(step.Children);
        Assert.Equal("geode", child.ItemId);
        Assert.Equal(200, child.Produced["geode"], 6);
        Assert.Equal(1000, step.Produced["stone"], 6);
        Assert.Contains(step.Notes, n => n.Contains("variance"));
    }

    [Fact]
    public void Upgrade_gets_its_parts_first()
    {
        var rates = new FakeRates();
        rates.RecipeList.Add(Recipe("upgrade:amulet", PlanRecipe.Upgrade, [("amulet", 1)], [("bar", 2), ("ore", 3)]));
        rates.Hours["bar"] = 0.05;
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "amulet", 1, false)]).Steps[0];
        Assert.True(step.Reached, string.Join("; ", step.Notes));
        Assert.Equal("upgrade:amulet", step.Source);
        Assert.Contains(step.Children, c => c.ItemId == "bar");
        Assert.Contains(step.Children, c => c.ItemId == "ore");
        Assert.Equal(1, step.Produced["amulet"], 6);
    }

    private static FakeRates Jewellery()
    {
        var rates = new FakeRates();
        rates.RecipeList.Add(Recipe("upgrade:amulet", PlanRecipe.Upgrade, [("amulet", 1)], [("bar", 2), ("ore", 3)]));
        rates.RecipeList.Add(Recipe("upgrade:ring", PlanRecipe.Upgrade, [("ring", 1)], [("bar", 3)]));
        rates.Hours["bar"] = 0.05;
        return rates;
    }

    [Fact]
    public void Merged_mode_runs_the_items_two_goals_make_first_sized_for_both()
    {
        PlanGoal[] goals = [new ItemGoal("a", "amulet", 5, true), new ItemGoal("r", "ring", 4, true)];
        var plain = new Planner(Jewellery(), Xp(), D()).Run(goals);
        var first = PlanMerge.SharedFirst(goals, plain, id => id, D());
        // Ore (inputs first): 5 × 3 for amulets + 2 per bar × (10 + 12) bars; then the 22 bars.
        Assert.Equal(["shared:ore", "shared:bar"], first.Select(g => g.Id));
        Assert.Equal(59, ((ItemGoal)first[0]).Quantity, 6);
        Assert.Equal(22, ((ItemGoal)first[1]).Quantity, 6);

        var merged = new Planner(Jewellery(), Xp(), D()).Run([.. first, .. goals]);
        // Same work in another order: no saving claimed.
        Assert.Equal(plain.TotalHours, merged.TotalHours, 6);
        // The goals take the shared items from the bank instead of making them.
        Assert.DoesNotContain(merged.Steps[2].Children, c => c.ItemId == "bar" && c.Produced.GetValueOrDefault("bar") > 1e-9);
        Assert.DoesNotContain(merged.Steps[3].Children, c => c.ItemId == "bar" && c.Produced.GetValueOrDefault("bar") > 1e-9);
        Assert.Empty(merged.Shopping);
    }

    [Fact]
    public void Merged_mode_leaves_a_plan_alone_when_nothing_is_shared()
    {
        PlanGoal[] goals = [new ItemGoal("a", "amulet", 5, true)];
        Assert.Empty(PlanMerge.SharedFirst(goals, new Planner(Jewellery(), Xp(), D()).Run(goals), id => id, D()));
        // Count bank off: planned as if the bank were empty, so nothing made first can feed it.
        goals = [new ItemGoal("a", "amulet", 5, true), new ItemGoal("r", "ring", 4, false)];
        Assert.Empty(PlanMerge.SharedFirst(goals, new Planner(Jewellery(), Xp(), D()).Run(goals), id => id, D()));
    }

    [Fact]
    public void A_goal_can_override_the_plans_fight_supplies()
    {
        var rates = new FakeRates();
        rates.Hours["bar"] = 0.02;
        rates.Fights.Add(new PlanCombatSource("golem", "Golem", 100, D(), D(("hide", 10)), D(("bar", 50))));
        var r = new Planner(rates, Xp(), D(("ore", 1e9))).Run(
        [
            new ItemGoal("on", "hide", 10, false),
            new ItemGoal("off", "hide", 10, false) { FightSupplies = false },
        ]);
        Assert.Contains(r.Steps[0].Children, c => c.ItemId == "bar");
        Assert.Empty(r.Steps[1].Children);
        Assert.Equal(50, r.Shopping.Single(l => l.ItemId == "bar").Quantity, 6);
    }

    // ---- level goals: inputs as the step goes, bank, toolbelt consumables -----------------------------------------------

    /// <summary>"plate": 3000 Smithing XP/h, spends 50 bars/h; bars are smelted in Smithing (2000 XP/h, 50/h).</summary>
    private static FakeRates Plates(Func<string, int, IEnumerable<PlanRow>>? more = null) =>
        new()
        {
            Extra = (skill, lv) => (skill == "smithing" ? [new PlanRow("plate", "Plate", true, 1, 3000, 50, D(("plate", 50)), D(("bar", 50)))] : Enumerable.Empty<PlanRow>())
                .Concat(more?.Invoke(skill, lv) ?? []),
        };

    [Fact]
    public void Inputs_made_in_the_same_skill_count_towards_the_level()
    {
        var rates = Plates();
        var r = new Planner(rates, Xp(), D()).Run([new SkillLevelGoal("g", "smithing", 30, LevelMethod.Chosen, ["plate"])]);
        var step = r.Steps[0];
        Assert.True(step.Reached, string.Join("; ", step.Notes));
        var smith = r.Skills.Single(k => k.Skill == Smith);
        // Exactly the goal: the bars' XP ends the goal sooner instead of pushing it past.
        Assert.Equal(30, smith.ToLevel);
        Assert.InRange(smith.StartXp + smith.XpGained, ExperienceTable.XpForLevel(30), ExperienceTable.XpForLevel(30) * 1.02);
        var bars = Assert.Single(step.Children, c => c.ItemId == "bar");
        Assert.True(bars.Skills.Single(k => k.Skill == Smith).XpGained > 0);
        // Level by level, merged into one sub-step.
        Assert.Single(step.Children, c => c.ItemId == "bar");
        Assert.All(step.Segments, x => Assert.False(x.BankInputs));
    }

    private static double Sum(PlanStep s, Func<PlanStep, Dictionary<string, double>> of, string id) =>
        of(s).GetValueOrDefault(id) + s.Children.Sum(c => Sum(c, of, id));

    // Issue 5: bars got for "plate" level Smithing too, so the plates run less; when "fastplate" (no inputs) takes over
    // at level 10, no bars may be left over from batches sized as if the bars gave no XP.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inputs_got_for_an_action_are_not_left_over_when_it_is_dropped(bool overnight)
    {
        var rates = Plates((skill, lv) => skill == "smithing" ? [new PlanRow("fastplate", "Fast plate", lv >= 10, 10, 50_000, 50, D(("plate", 50)), D())] : []);
        var r = new Planner(rates, Xp(), D(), overnight: overnight).Run([new SkillLevelGoal("g", "smithing", 20, LevelMethod.XpPerHour, [])]);
        var step = r.Steps[0];
        Assert.True(step.Reached, string.Join("; ", step.Notes));
        Assert.Contains(step.Segments, x => x.RowId == "plate");
        Assert.Contains(step.Segments, x => x.RowId == "fastplate");
        double made = Sum(step, s => s.Produced, "bar"), used = Sum(step, s => s.Consumed, "bar");
        Assert.True(made > 0);
        Assert.InRange(made, used * 0.999, used * 1.01);
    }

    // Currencies an action earns (a Blessed Core's prayer points) show as made by the step and its stretch, but stay out
    // of the bank and the picks.
    [Fact]
    public void Earned_currencies_show_on_the_step_and_stay_out_of_the_bank()
    {
        var rates = new FakeRates
        {
            Extra = (skill, _) => skill == "smithing"
                ? [new PlanRow("burn", "Burn", true, 1, 1000, 100, D(("glass", 100)), D(("ore", 100)), Earns: D(("prayer", 5500)))]
                : [],
        };
        var r = new Planner(rates, Xp(), D(("ore", 1e9))).Run([new ActionGoal("g", "smithing", ["burn"], 10)]);
        var step = r.Steps[0];
        Assert.Equal(550, step.Produced["prayer"], 6);
        Assert.Equal(10, step.Produced["glass"], 6);
        Assert.Equal(550, step.Segments.Single().Gives!["prayer"], 6);
        Assert.DoesNotContain(r.BankChange, kv => kv.Key == "prayer");
    }

    [Fact]
    public void Level_goal_lands_on_its_level_not_a_hair_under()
    {
        var r = new Planner(new FakeRates(), Xp(), D(("ore", 1e9))).Run([new SkillLevelGoal("g", "smithing", 37, LevelMethod.XpPerHour, [])]);
        Assert.Equal(37, r.Skills.Single(k => k.Skill == Smith).ToLevel);
        Assert.Equal(37, r.Steps[0].Segments[^1].ToLevel);
    }

    [Fact]
    public void The_fastest_way_to_a_level_is_the_calculators_one()
    {
        // Left to itself it would smith "bar" and then "fastbar"; the calculator says kits first, to part way through level 5.
        double part = ExperienceTable.XpForLevel(5) + 10, goal = ExperienceTable.XpForLevel(12);
        var rates = new FakeRates { Way = [new("kit", part), new("bar", goal)] };
        PlanStep plan(FakeRates r, LevelMethod how = LevelMethod.Fastest, bool overnight = false) =>
            new Planner(r, Xp(), D(("ore", 1e9), ("pick", 1e9)), overnight: overnight).Run([new SkillLevelGoal("g", "smithing", 12, how, [])]).Steps[0];
        var step = plan(rates);
        Assert.Equal(["kit", "bar"], step.Segments.Select(x => x.RowId));
        Assert.Equal((5, 5, 12), (step.Segments[0].ToLevel, step.Segments[1].FromLevel, step.Segments[1].ToLevel));
        Assert.Equal(part / 1 + (goal - part) / 2000, step.Hours, 3);
        Assert.Equal([("smithing", 0, 12, 1e9)], rates.Asked);
        // A blacklist only takes out its own actions.
        PlanStep banned(string item) => new Planner(rates, Xp(), D(("ore", 1e9), ("pick", 1e9)), lists: new PlanLists(new HashSet<string>(), new HashSet<string> { item }))
            .Run([new SkillLevelGoal("g", "smithing", 12, LevelMethod.Fastest, [])]).Steps[0];
        Assert.Equal(["kit", "bar"], banned("something else").Segments.Select(x => x.RowId));
        Assert.Equal(["bar"], banned("kit").Segments.Select(x => x.RowId));
        // A way that stops short is carried on; without one, or for a night's plan, it finds its own.
        Assert.Equal(["kit", "bar", "fastbar"], plan(new FakeRates { Way = [new("kit", part)] }).Segments.Select(x => x.RowId));
        Assert.Equal(["bar", "fastbar"], plan(new FakeRates()).Segments.Select(x => x.RowId));
        Assert.DoesNotContain("kit", plan(rates, overnight: true).Segments.Select(x => x.RowId));
        Assert.DoesNotContain("kit", plan(rates, LevelMethod.XpPerHour).Segments.Select(x => x.RowId));
    }

    [Fact]
    public void Counting_inputs_prefers_what_the_bank_covers()
    {
        // "slowplate" is slower raw, but the bank holds all its "scrap"; "plate" needs bars made from scratch.
        var rates = Plates((skill, _) => skill == "smithing" ? [new PlanRow("slowplate", "Slow plate", true, 1, 2500, 50, D(("plate", 50)), D(("scrap", 50)))] : []);
        rates.Hours["bar"] = 0.1;
        rates.Hours["scrap"] = 0.1;
        var bank = D(("scrap", 1e6));
        var withBank = new Planner(rates, Xp(), bank).Run([new SkillLevelGoal("g", "smithing", 20, LevelMethod.SelfSufficient, [])]).Steps[0];
        Assert.All(withBank.Segments, x => Assert.Equal("slowplate", x.RowId));
        Assert.All(withBank.Segments, x => Assert.True(x.BankInputs));
        Assert.Empty(withBank.Children);
        // From scratch the bank is ignored: "plate"'s bars (with their XP credited) beat making scrap.
        var scratch = new Planner(rates, Xp(), bank).Run([new SkillLevelGoal("g", "smithing", 20, LevelMethod.SelfSufficient, []) { UseBank = false }]).Steps[0];
        Assert.Contains(scratch.Segments, x => x.RowId == "plate");
    }

    [Fact]
    public void Bank_stretch_comes_first_then_inputs_are_made()
    {
        var rates = Plates();
        var step = new Planner(rates, Xp(), D(("bar", 100))).Run([new SkillLevelGoal("g", "smithing", 30, LevelMethod.Chosen, ["plate"])]).Steps[0];
        Assert.True(step.Segments[0].BankInputs);
        Assert.Contains(step.Segments, x => x.BankInputs == false);
        Assert.Contains(step.Notes, n => n.Contains("bank's inputs last"));
    }

    [Fact]
    public void Potion_is_made_only_when_it_pays_for_itself()
    {
        // "fastore" with a potion: 1500 XP/h, 10 potions/h; without: 1000 XP/h. Potions come from Herblore.
        IEnumerable<PlanRow> More(string skill, int _) => skill switch
        {
            "mining" =>
            [
                new PlanRow("fastore", "Fast ore", true, 1, 1500, 100, D(("ore", 100)), D(("potion", 10))),
                new PlanRow("fastore", "Fast ore (no consumables)", true, 1, 1000, 100, D(("ore", 100)), D(), PlanRow.NoPotion),
            ],
            "herblore" => [new PlanRow("brew", "Brew", true, 1, 100, 100, D(("potion", 100)), D())],
            _ => [],
        };
        var cheap = new FakeRates { Extra = More };
        cheap.MoreProducers["potion"] = [new PlanProducer("herblore", "brew")];
        cheap.Hours["potion"] = 0.001; // 10/h × 0.001 h: worth it
        var a = new Planner(cheap, Xp(), D()).Run([new SkillLevelGoal("g", "mining", 20, LevelMethod.SelfSufficient, [])]).Steps[0];
        Assert.Contains(a.Segments, x => x.RowId == "fastore" && x.Variant is null);
        Assert.Contains(a.Children, c => c.ItemId == "potion");

        var dear = new FakeRates { Extra = More };
        dear.MoreProducers["potion"] = [new PlanProducer("herblore", "brew")];
        dear.Hours["potion"] = 0.1; // 10/h × 0.1 h = an extra hour per hour: not worth it
        var b = new Planner(dear, Xp(), D()).Run([new SkillLevelGoal("g", "mining", 20, LevelMethod.SelfSufficient, [])]).Steps[0];
        Assert.All(b.Segments.Where(x => x.RowId == "fastore"), x => Assert.Equal(PlanRow.NoPotion, x.Variant));
        Assert.DoesNotContain(b.Children, c => c.ItemId == "potion");
    }

    [Fact]
    public void Overnight_keeps_the_action_when_switching_barely_pays()
    {
        // "bar2" unlocks at level 10, a hair faster than "bar": normal mode switches, overnight friendly stays.
        var rates = new FakeRates { Extra = (skill, lv) => skill == "smithing" ? [new PlanRow("bar2", "Bar 2", lv >= 10, 10, 2010, 50, D(("bar", 50)), D(("ore", 100)))] : [] };
        PlanGoal goal = new SkillLevelGoal("g", "smithing", 15, LevelMethod.Chosen, ["bar", "bar2"]);
        var normal = new Planner(rates, Xp(), D(("ore", 1e9))).Run([goal]);
        Assert.Contains(normal.Steps[0].Segments, x => x.RowId == "bar2");
        var overnight = new Planner(rates, Xp(), D(("ore", 1e9)), overnight: true).Run([goal]);
        Assert.All(overnight.Steps[0].Segments, x => Assert.Equal("bar", x.RowId));
        Assert.Contains(overnight.Notes, n => n.Contains("Overnight"));
        Assert.Equal(15, overnight.Skills.Single(k => k.Skill == Smith).ToLevel);
    }

    [Fact]
    public void Overnight_still_switches_when_it_saves_real_time()
    {
        // "fastbar" (4000 XP/h from level 10) halves the rest of the goal: worth a switch.
        var r = new Planner(new FakeRates(), Xp(), D(("ore", 1e9)), overnight: true)
            .Run([new SkillLevelGoal("g", "smithing", 40, LevelMethod.Chosen, ["bar", "fastbar"])]);
        Assert.Contains(r.Steps[0].Segments, x => x.RowId == "fastbar");
    }

    [Fact]
    public void Overnight_batches_inputs_and_reaches_the_level()
    {
        var r = new Planner(Plates(), Xp(), D(), overnight: true).Run([new SkillLevelGoal("g", "smithing", 30, LevelMethod.Chosen, ["plate"])]);
        Assert.True(r.Steps[0].Reached, string.Join("; ", r.Steps[0].Notes));
        Assert.Equal(30, r.Skills.Single(k => k.Skill == Smith).ToLevel);
        // One batch of bars first: their XP levels Smithing before the plates start.
        Assert.True(r.Steps[0].Segments[0].FromLevel > 1);
    }

    // ---- real data and save ----------------------------------------------------------------------------------------

    private static (PlannerView Planner, SaveWatcher Watch) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var view = new ItemView(lk, watch);
        var enemies = new EnemyView(lk, view);
        var calc = new CalcView(lk, watch);
        view.Calc = calc;
        var combat = new CombatView(lk, enemies, watch);
        var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
        var mastery = new MasteryView(lk, watch, enemies);
        return (new PlannerView(lk, watch, calc, view, sim, mastery, combat), watch);
    }

    private static PlanResultDto Run(PlannerView planner, params PlanGoalDto[] goals)
    {
        var s = planner.Start(new PlanRequestDto(goals));
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (planner.Status(s.JobId) is { Finished: false } && DateTime.UtcNow < deadline) Thread.Sleep(20);
        var done = planner.Status(s.JobId)!;
        Assert.Null(done.Error);
        return done.Result!;
    }

    // Woodcutting five levels up by the fastest tree: segments chain level to level, and the hours are positive.
    [SaveFact]
    public void Real_level_plan_chains_segments()
    {
        var (planner, watch) = Setup();
        try
        {
            int level = ExperienceTable.LevelFromXp(new Melvor.Core.Progress.PlayerState(watch.Current!, TestEnv.Data).Xp.GetValueOrDefault("MelvorBase:Woodcutting"));
            if (level >= Planner.LevelCap - 5) return;
            var r = Run(planner, new PlanGoalDto("g", "level", Skill: "woodcutting", Target: level + 5, Method: "fastest"));
            var step = Assert.Single(r.Steps);
            Assert.True(step.Reached, string.Join("; ", step.Notes));
            Assert.True(r.TotalHours > 0);
            Assert.Equal(level, step.Segments[0].FromLevel);
            Assert.Equal(level + 5, step.Segments[^1].ToLevel);
            for (int i = 1; i < step.Segments.Count; i++) Assert.Equal(step.Segments[i - 1].ToLevel, step.Segments[i].FromLevel);
        }
        finally { watch.Dispose(); }
    }

    // Burning Blessed Logs: the step shows the prayer points it earns (a level goal first when Firemaking is too low).
    [SaveFact]
    public void Real_firemaking_action_shows_the_prayer_points_it_earns()
    {
        var (planner, watch) = Setup();
        try
        {
            int level = ExperienceTable.LevelFromXp(new Melvor.Core.Progress.PlayerState(watch.Current!, TestEnv.Data).Xp.GetValueOrDefault("MelvorBase:Firemaking"));
            var goals = new List<PlanGoalDto>();
            if (level < 37) goals.Add(new PlanGoalDto("lv", "level", Skill: "firemaking", Target: 37, Method: "fastest"));
            goals.Add(new PlanGoalDto("g", "action", Skill: "firemaking", Rows: ["MelvorBase:BlessedLog"], Count: 10));
            var r = Run(planner, [.. goals]);
            var step = r.Steps[^1];
            Assert.True(step.Reached, string.Join("; ", step.Notes));
            var prayer = Assert.Single(step.Produced, q => q.Item.Type == "Currency");
            Assert.Contains("Prayer", prayer.Item.Id);
            Assert.True(prayer.Quantity >= 10 * 55 * 0.99, $"{prayer.Quantity} prayer points for 10 Blessed Logs");
        }
        finally { watch.Dispose(); }
    }

    // A copper bar from nothing: the plan mines its ores first (children), then smelts.
    [SaveFact]
    public void Real_item_plan_expands_into_its_inputs()
    {
        var (planner, watch) = Setup();
        try
        {
            var r = Run(planner, new PlanGoalDto("g", "item", Item: "MelvorBase:CopperBar", Quantity: 10, UseBank: false));
            var step = Assert.Single(r.Steps);
            Assert.True(step.Hours > 0, string.Join("; ", step.Notes));
            Assert.NotEmpty(step.Children);
        }
        finally { watch.Dispose(); }
    }

    // Every Mastery Guild task of every skill expands into at least one goal, each with a kind the planner knows.
    [SaveFact]
    public void Mastery_tasks_expand_into_goals()
    {
        var (planner, watch) = Setup();
        try
        {
            var lk = new Lookups(TestEnv.Data, TestEnv.Index);
            var mastery = new MasteryView(lk, watch, new EnemyView(lk, new ItemView(lk, watch)));
            var tasks = mastery.List().SelectMany(s => mastery.Detail(s.Id)!.Tasks.Take(8)).ToList();
            Assert.NotEmpty(tasks);
            foreach (var t in tasks)
            {
                var dto = planner.MasteryTask(t.Id);
                Assert.NotNull(dto);
                Assert.NotEmpty(dto.Goals);
                Assert.All(dto.Goals, g => Assert.Contains(g.Kind, new[] { "level", "action", "item", "combat", "kill", "note" }));
                Assert.All(dto.Goals.Where(g => g.Kind == "kill"), g => Assert.True(g.Count > 0 && g.Enemies is { Count: > 0 }));
            }
        }
        finally { watch.Dispose(); }
    }

    /// <summary>The made-up world where bars can also be stolen, far faster than they're smithed.</summary>
    private static FakeRates Thieves(double stolen) => new()
    {
        Extra = (skill, _) => skill == "mining" ? [new PlanRow("steal", "Steal", true, 1, 0, stolen, D(("bar", stolen)), D())] : [],
        MoreProducers = { ["bar"] = [new PlanProducer("mining", "steal"), new PlanProducer("smithing", "bar")] },
    };

    [Fact]
    public void A_task_counts_what_its_skill_makes_from_what_the_bank_holds()
    {
        var bank = new Dictionary<string, double> { ["bar"] = 500, ["ore"] = 1000 };
        // Stealing is quicker, but only smithing counts; the bars in the bank don't, and the ore there does.
        var step = Assert.Single(new Planner(Thieves(10_000), Xp(), bank).Run([new ItemGoal("g", "bar", 100, UseBank: true) { From = "row:smithing/" }]).Steps);
        Assert.True(step.Reached);
        Assert.Equal("row:smithing/bar", step.Source);
        Assert.Equal(["row:smithing/bar"], step.Sources.Select(o => o.Key));
        Assert.Empty(step.Children);
        Assert.Equal(2, step.TotalHours, 6);
        Assert.Equal(200, step.Consumed["ore"], 6);
        // Without the bank the ore is mined first (two hours).
        step = Assert.Single(new Planner(Thieves(10_000), Xp(), bank).Run([new ItemGoal("g", "bar", 100, UseBank: false) { From = "row:smithing/" }]).Steps);
        Assert.Equal(4, step.TotalHours, 6);
        // Nothing of that skill gives it: stuck, not stolen.
        Assert.False(Assert.Single(new Planner(Thieves(10_000), Xp(), bank).Run([new ItemGoal("g", "bar", 100, UseBank: true) { From = "row:fishing/" }]).Steps).Reached);
    }

    [Fact]
    public void Steps_are_counted_as_steps()
    {
        var rates = new FakeRates { Extra = (skill, _) => skill == "smithing" ? [new PlanRow("shield", "Shield", true, 1, 1, 50, D(("shield", 50)), D()) { Steps = 4, Kept = 0.1 }] : [] };
        var step = Assert.Single(new Planner(rates, Xp(), D()).Run([new ActionGoal("g", "smithing", ["shield"], 600) { Steps = true }]).Steps);
        // 600 steps are 150 shields, three hours.
        Assert.Equal(3, step.TotalHours, 6);
        Assert.Equal(150, step.Produced["shield"], 6);
        // The app says the level it opens at and how often its ingredients are kept.
        Assert.Equal((1, 0.1), (step.Segments[0].LevelRequired, step.Segments[0].Kept));
    }

    [Fact]
    public void Running_out_of_something_that_only_grows_does_not_rule_a_recipe_out()
    {
        FakeRates World() => new()
        {
            Extra = (skill, _) => skill switch
            {
                "mining" => [new PlanRow("steal", "Steal", true, 1, 0, 10, D(("cake", 10)), D())],
                "smithing" => [new PlanRow("cake", "Cake", true, 1, 1, 100, D(("cake", 100)), D(("dough", 100))), new PlanRow("dough", "Dough", true, 1, 1, 100, D(("dough", 100)), D(("herb", 100)))],
                _ => [],
            },
            MoreProducers =
            {
                ["cake"] = [new PlanProducer("mining", "steal"), new PlanProducer("smithing", "cake")],
                ["dough"] = [new PlanProducer("smithing", "dough")],
            },
            PassiveList = { Herb() },
        };
        // One herb short: 100 cakes take an hour and the dough for them another, not the ten hours of stealing them all.
        var step = Assert.Single(new Planner(World(), Xp(), D(("herb", 99))).Run([new ItemGoal("g", "cake", 100, UseBank: true)]).Steps);
        Assert.Equal("row:smithing/cake", step.Source);
        Assert.InRange(step.TotalHours, 2, 2.2);
        // And with nowhere to get herbs at all, stealing it is.
        var none = World();
        none.PassiveList.Clear();
        Assert.Equal("row:mining/steal", Assert.Single(new Planner(none, Xp(), D(("herb", 99))).Run([new ItemGoal("g", "cake", 100, UseBank: true)]).Steps).Source);
    }
}
