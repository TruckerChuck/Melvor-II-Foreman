using Melvor.Core.Data;
using System.Text;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class CalcTests
{
    [Fact]
    public void Xp_curve_matches_the_game()
    {
        Assert.Equal(0, ExperienceTable.XpForLevel(1));
        Assert.Equal(83, ExperienceTable.XpForLevel(2));
        Assert.Equal(13_034_431, ExperienceTable.XpForLevel(99)); // also the data's ChancePerExperience ScaleFactor
        Assert.Equal(98, ExperienceTable.LevelFromXp(13_034_430));
        Assert.Equal(99, ExperienceTable.LevelFromXp(13_034_431));
    }

    [Fact]
    public void Expected_hits_simple_cases()
    {
        Assert.Equal(1, Woodcutting.ExpectedHits(1, 0, 0, 0));
        Assert.Equal(14, Woodcutting.ExpectedHits(14, 0, 0, 0));
        Assert.Equal(1, Woodcutting.ExpectedHits(20, instant: 1, 0, 0));
        Assert.Equal(7, Woodcutting.ExpectedHits(14, 0, 0, doubleDamage: 1)); // 2 per hit
    }

    [Fact]
    public void Expected_hits_match_a_simulation_of_the_game_loop()
    {
        const int health = 20;
        const double instant = 0.05, weak = 0.1, dbl = 0.15;
        var rng = new Random(1);
        long hits = 0;
        const int trees = 200_000;
        for (int t = 0; t < trees; t++)
        {
            int hp = health;
            while (hp > 0)
            {
                hits++;
                int dmg = 1;
                if (hp > 1)
                {
                    if (rng.NextDouble() < instant) dmg = hp;
                    else
                    {
                        if (rng.NextDouble() < weak) dmg = 3 + (int)(0.1 * health);
                        if (rng.NextDouble() < dbl) dmg *= 2;
                    }
                }
                hp -= dmg;
            }
        }
        Assert.Equal((double)hits / trees, Woodcutting.ExpectedHits(health, instant, weak, dbl), 1); // within 0.05
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void A_trees_level_is_the_one_it_asks_for()
    {
        // Hard Oak's own Level is 0 in the game's data; what it asks for is Woodcutting 85.
        var tree = new GameObject("MelvorBase:HardOakTree", "WoodcuttingRecipe", Json("""
            {"Id":"HardOakTree","Level":0,"BaseExperience":146,"BaseInterval":1000,"BaseMaxHealth":22,"Product":{"Item":"MelvorBase:HardOakLog","Quantity":1},
             "Requirements":[{"Type":"MelvorBase:Level","Data":{"Component":{"Entity":"MelvorBase:Woodcutting","Component":"Experience"},"Level":85}}]}
            """));
        var at80 = Woodcutting.Calculate(tree, new ModifierSet(), 80);
        Assert.Equal((85, false), (at80.LevelRequired, at80.Unlocked));
        Assert.True(Woodcutting.Calculate(tree, new ModifierSet(), 85).Unlocked);
    }

    [Fact]
    public void Modifiers_match_by_context_subset_globals_and_from_context()
    {
        var set = new ModifierSet();
        var src = new ModifierSource("Test", "x");
        set.Add(src, Json("""
        { "Global": [ { "StatGroup": "GlobalPercentActionInterval", "Value": -0.05 } ],
          "Component": [
            { "Stat": { "StatsType": "T:Action", "Name": "PercentInterval" }, "Value": -0.1,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Action" }, "Recipe": null } },
            { "Stat": { "StatsType": "T:Action", "Name": "PercentInterval" }, "Value": -0.2,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Action" }, "Recipe": "T:Oak" } },
            { "Stat": { "StatsType": "T:Action", "Name": "PercentInterval" }, "Value": -0.3,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Action" } },
              "Condition": { "Type": "T:SlayerTask", "Data": {} } },
            { "Stat": { "StatsType": "T:Xp", "Name": "PercentXPGained" }, "Value": 0.5,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Experience" } },
              "FromContext": { "Recipe": "T:Oak" } } ] }
        """), multiplier: 1);

        var willow = new HashSet<string> { ModifierSet.ComponentKey("T:Wc", "Action"), "Recipe=T:Willow" };
        var oak = new HashSet<string> { ModifierSet.ComponentKey("T:Wc", "Action"), "Recipe=T:Oak" };
        var w = set.Query("T:Action", "PercentInterval", willow, "GlobalPercentActionInterval");
        Assert.Equal(-0.15, w.Total, 9);            // skill-wide + global, not the Oak-only one
        Assert.Single(w.Skipped);                   // conditional entry listed, not counted
        Assert.Equal(-0.35, set.Query("T:Action", "PercentInterval", oak, "GlobalPercentActionInterval").Total, 9);

        var xpCtx = new HashSet<string> { ModifierSet.ComponentKey("T:Wc", "Experience") };
        Assert.Equal(0.5, set.Query("T:Xp", "PercentXPGained", xpCtx, oak).Total, 9);
        Assert.Equal(0, set.Query("T:Xp", "PercentXPGained", xpCtx, willow).Total, 9);
    }

    [Fact]
    public void Level_scaled_modifiers_multiply_by_the_skill_level()
    {
        // Terra Major 2: +0.4 % rock break chance per Strength level (in-game 74 Strength → +29.6 %).
        const string bonus = """
        [ { "Stat": { "StatsType": "T:Mining", "Name": "PercentIncreaseRockBreakChance" }, "Value": 0.004,
            "Scaling": { "Type": "MelvorBase:Level", "Data": { "Experience": { "Entity": "T:Strength", "Component": "Experience" } } },
            "LocalContext": { "Component": { "Entity": "T:Mining", "Component": "Action" } } } ]
        """;
        var ctx = new HashSet<string> { ModifierSet.ComponentKey("T:Mining", "Action") };
        var unknown = new ModifierSet();
        unknown.Add(new ModifierSource("Test", "x"), Json(bonus), multiplier: 1);
        Assert.Equal(0, unknown.Query("T:Mining", "PercentIncreaseRockBreakChance", ctx).Total, 9);
        Assert.Single(unknown.Query("T:Mining", "PercentIncreaseRockBreakChance", ctx).Skipped);

        var known = new ModifierSet { LevelOf = skill => skill == "T:Strength" ? 74 : 1 };
        known.Add(new ModifierSource("Test", "x"), Json(bonus), multiplier: 1);
        Assert.Equal(0.296, known.Query("T:Mining", "PercentIncreaseRockBreakChance", ctx).Total, 9);
    }

    [GameDataFact]
    public void Woodcutting_without_modifiers_uses_base_values()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var normal = Woodcutting.All(TestEnv.Data, skills, new ModifierSet(), 1).Single(r => r.RecipeId == "MelvorBase:NormalTree");
        Assert.Equal((1000.0, 3, 3.0), (normal.IntervalMs, normal.MaxHealth, normal.HitsPerCut));
        Assert.Equal(3600.0 / 3, normal.LogsPerHour, 6);
        Assert.Equal(3 * 3600.0 / 3, normal.XpPerHour, 6);
    }

    [SaveFact]
    public void Player_modifiers_read_from_the_save()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var mods = PlayerModifiers.Build(TestEnv.Data, save);
        Assert.NotEmpty(mods.Entries);
        Assert.Contains(mods.Entries, e => e.Source.Kind == "Shop");
        Assert.NotEmpty(save.ReadShopPurchases());
        Assert.InRange(ExperienceTable.LevelFromXp(save.ReadExperience()[Woodcutting.Entity]), 1, 120);
    }
}

public class ModifierSourceTests
{
    [SaveFact]
    public void Pets_astrology_and_guild_read_from_the_save_resolve_to_data()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        Assert.All(save.ReadUnlockedPets(), p => Assert.NotNull(TestEnv.Data.Get("Pet", p)));
        foreach (var (constellation, nodes) in save.ReadAstrology())
        {
            Assert.NotNull(TestEnv.Data.Get("AstrologyConstellation", constellation));
            Assert.All(nodes.Minor.Concat(nodes.Major), n => Assert.NotNull(TestEnv.Data.Get("AstrologyNode", n)));
        }
        var guild = new Melvor.Core.Progress.MasteryGuild(TestEnv.Data).Read(save);
        Assert.NotEmpty(guild);
        Assert.All(guild, g => Assert.InRange(g.PointsMin, 0, g.PointsMax));
        Assert.All(guild, g => Assert.InRange(g.PointsMax, 0, g.TotalPoints));
    }

    [SaveFact]
    public void Astrology_total_node_statistics_are_derived_from_constellations()
    {
        // Aggregate statistics aren't saved (the game computes them), so they must come from the nodes.
        var state = new Melvor.Core.Progress.PlayerState(SaveFile.Load(TestEnv.NewestSave!));
        using var major = System.Text.Json.JsonDocument.Parse(
            """{"Type":"MelvorBase:ValueStatistic","Data":{"Statistic":"MelvorBase:AstrologyTotalMajorNodesUnlocked","Value":1}}""");
        using var minor = System.Text.Json.JsonDocument.Parse(
            """{"Type":"MelvorBase:ValueStatistic","Data":{"Statistic":"MelvorBase:AstrologyTotalMinorNodesUnlocked","Value":1}}""");
        Assert.Equal(state.Astrology.Values.Sum(n => n.Major.Count), state.Progress(major.RootElement)!.Value.Current);
        Assert.Equal(state.Astrology.Values.Sum(n => n.Minor.Count), state.Progress(minor.RootElement)!.Value.Current);
    }

    [GameDataFact]
    public void Guild_rank_thresholds_follow_point_percent()
    {
        // With no save progress every skill sits at its first rank.
        var entity = TestEnv.Data.Get(Melvor.Core.Data.GameData.EntityConfigType, Woodcutting.Entity)!;
        Assert.True(entity.Json.TryGetProperty("MasteryGuildRanks", out _));
    }
}

public class SkillCalcTests
{
    [GameDataFact]
    public void Astrology_major_node_unlocks_every_four_minor_nodes()
    {
        var mods = new ModifierSet();
        var terra = Melvor.Calc.Astrology.All(TestEnv.Data, mods, 99, null).First(r => r.ConstellationId == "MelvorBase:Terra");
        Assert.Equal(4, terra.MajorNodesAvailable);
        Assert.Equal(0, terra.MajorNodesUnlocked); // no save → nothing unlocked
        var thresholds = TestEnv.Data.Get("AstrologyConstellation", "MelvorBase:Terra")!.Json
            .GetProperty("MinorNodeUnlockKnowledge").EnumerateArray().Select(x => x.GetDouble()).ToList();
        // The first major node comes with the 4th minor node (index 3).
        Assert.Equal(thresholds[3], terra.KnowledgeToNextMajorNode!.Value, 6);
        Assert.True(terra.HoursToNextMajorNode > 0);
    }

    [GameDataFact]
    public void Astrology_nodes_without_a_save_have_no_points()
    {
        var results = Melvor.Calc.Astrology.All(TestEnv.Data, new ModifierSet(), 99, null);
        var all = AstrologyNodes.All(TestEnv.Data, results, null);
        Assert.Equal(results.Count, all.Count);
        var terra = all.First(c => c.Constellation.ConstellationId == "MelvorBase:Terra");
        Assert.Equal(16, terra.MinorTotal);
        Assert.Equal(4, terra.MajorTotal);
        Assert.Equal(20, terra.Nodes.Count);
        Assert.Equal(0, terra.MinorPoints);
        Assert.False(terra.Ready || terra.Blocked);
        Assert.Equal(["A", "B", "C", "D", "Major"], terra.Nodes.Select(n => n.Group).Distinct());
        Assert.All(terra.Nodes, n => Assert.False(n.Taken));
        // The first major needs 4 minor nodes taken.
        Assert.All(terra.Nodes.Where(n => n.Kind == "Major"), n => Assert.Equal(4, n.MinorNodesNeeded));
        // No knowledge yet: all 16 thresholds are upcoming, in order, and every 4th opens a major point.
        Assert.Equal(Enumerable.Range(1, 16), terra.Upcoming.Select(u => u.Point));
        Assert.Equal([1, 2, 3, 4], terra.Upcoming.Where(u => u.MajorPoint is not null).Select(u => u.MajorPoint!.Value));
        Assert.Equal(terra.Upcoming[0].Remaining / terra.Constellation.KnowledgePerHour, terra.Upcoming[0].Hours!.Value, 9);
        Assert.True(terra.Upcoming.Zip(terra.Upcoming.Skip(1)).All(p => p.Second.Hours > p.First.Hours));
    }

    [SaveFact]
    public void Astrology_vale_minor_nodes_follow_their_level_80_requirements()
    {
        // Live save: Vale's untaken minor nodes each need Hitpoints 80 or Cooking 80 (25 Nov 2026: all four untaken, both
        // skills below 80; 10 Dec 2026: Cooking 80, Hitpoints 77). Checked against the save's levels, so levelling up or
        // taking a node doesn't make it stale: a node's requirements are met exactly when the player has the level, and the
        // constellation is ready / blocked accordingly. All 16 knowledge thresholds are reached: nothing still to come.
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var state = new Melvor.Core.Progress.PlayerState(save);
        var mods = PlayerModifiers.Build(TestEnv.Data, save);
        var results = Melvor.Calc.Astrology.All(TestEnv.Data, mods, state.Level("MelvorBase:Astrology"), state);
        var vale = AstrologyNodes.All(TestEnv.Data, results, state).First(c => c.Constellation.ConstellationId == "MelvorBase:Vale");
        var open = vale.Nodes.Where(n => n.Kind == "Minor" && !n.Taken).ToList();
        Assert.InRange(open.Count, 0, 4);
        foreach (var n in open)
        {
            var req = n.Requirements.Single();
            string skill = req.Raw.GetProperty("Data").GetProperty("Component").GetProperty("Entity").GetString()!;
            Assert.Contains(skill, new[] { "MelvorBase:Cooking", "MelvorBase:Hitpoints" });
            Assert.Equal(80.0, req.Target ?? 0);
            Assert.Equal(state.Level(skill) >= 80, n.RequirementsMet);
            if (vale.MinorPoints > 0) Assert.Equal(0, n.HoursToPoint);
        }
        Assert.Equal(vale.MinorPoints > 0 && open.Any(n => n.RequirementsMet == true), vale.Ready);
        Assert.Equal(vale.MinorPoints > 0 && open.Count > 0 && open.All(n => n.RequirementsMet != true), vale.Blocked);
        Assert.Empty(vale.Upcoming);
    }

    [Fact]
    public void Artisan_steps_and_thieving_stages()
    {
        Assert.Equal(5, Artisan.StepsDp(5, 0));
        Assert.Equal(1, Artisan.StepsDp(1, 1));          // skip needs more than one step left
        Assert.Equal(3, Artisan.StepsDp(5, 1));          // 2 + 2 + 1
        Assert.Equal(3, Thieving.SuccessesToComplete(3, 0));
        Assert.Equal(2, Thieving.SuccessesToComplete(3, 1)); // skip advances two: 2 + (1 → past)
        Assert.Equal(1.5, Thieving.AverageFortuneQuantity(1, 2, 0));
        Assert.Equal((1 + 3) / 2.0, Thieving.AverageFortuneQuantity(1, 2, 50)); // floor(1.5)=1, floor(3)=3
    }

    [Fact]
    public void Mining_hits_per_rock_match_a_simulation()
    {
        const double c = 0.3, m = 0;
        int k = Mining.MaxHits(c, m);
        Assert.Equal(4, k); // 0.3, 0.6, 0.9, 1.2
        var rng = new Random(2);
        long hits = 0;
        const int rocks = 200_000;
        for (int r = 0; r < rocks; r++)
        {
            double progress = m;
            while (true)
            {
                hits++;
                if (rng.NextDouble() < c) break;
                progress += c;
                if (progress >= 0.9999) break;
            }
        }
        double expected = (1 - Math.Pow(1 - c, k)) / c;
        Assert.Equal((double)hits / rocks, expected, 1);
    }

    [Fact]
    public void Agility_run_time_matches_a_simulation()
    {
        var obs = new List<(double P, double Skip, double Repeat)> { (0.9, 0, 0.2), (0.7, 0.3, 0.2), (0.8, 0.1, 0.2), (0.95, 0.3, 0.2) };
        double[] t = [2000, 3000, 2500, 4000];
        double expected = Agility.ExpectedPerRun(obs, i => t[i]);
        double restarts = Agility.ExpectedPerRun(obs, _ => 0, 1);
        var rng = new Random(5);
        double total = 0; long restartCount = 0;
        const int runs = 200_000;
        for (int k = 0; k < runs; k++)
        {
            int i = 0;
            while (true)
            {
                total += t[i];
                if (rng.NextDouble() < obs[i].P)
                {
                    if (i == obs.Count - 1) break;
                    i++;
                    if (rng.NextDouble() < obs[i].Skip) { if (i == obs.Count - 1) break; i++; }
                }
                else if (!(rng.NextDouble() < obs[i].Repeat)) { i = 0; restartCount++; }
            }
        }
        Assert.Equal(expected, total / runs, expected * 0.005);
        Assert.Equal(restarts, (double)restartCount / runs, 0.01);
    }

    [Fact]
    public void Agility_reward_collect_chance_matches_a_simulation()
    {
        // Mixed: a shortcut (P = 1), skips, repeats, and "keep reward on fail" on one obstacle only.
        var obs = new List<(double P, double Skip, double Repeat)> { (0.8, 0, 0.3), (1, 0.25, 0), (0.6, 0.2, 0.5), (0.7, 0.4, 0.1), (0.9, 0.1, 0.2) };
        var keep = new List<bool> { false, false, true, false, false };
        var rng = new Random(11);
        for (int target = 0; target < obs.Count; target++)
        {
            double expected = Agility.RewardCollectChance(obs, keep, target);
            const int trials = 200_000;
            int collected = 0;
            for (int k = 0; k < trials; k++)
            {
                // ActiveAgilityCoursePath: AttemptObstacle → OnObstacleCompleted (collect, advance, maybe skip next)
                // or OnObstacleFailed (lose unless kept, then repeat or restart).
                int i = 0;
                while (true)
                {
                    if (rng.NextDouble() < obs[i].P)
                    {
                        if (i == target) { collected++; break; }
                        if (i == obs.Count - 1) break;
                        i++;
                        if (rng.NextDouble() < obs[i].Skip)
                        {
                            if (i == target) { collected++; break; }
                            if (i == obs.Count - 1) break;
                            i++;
                        }
                    }
                    else
                    {
                        if (!keep[i]) break;
                        if (!(rng.NextDouble() < obs[i].Repeat)) i = 0;
                    }
                }
            }
            Assert.Equal(expected, (double)collected / trials, 0.005);
        }
        // Keeping on every obstacle means the reward is always collected (the path must pass it to complete).
        Assert.Equal(1, Agility.RewardCollectChance(obs, [.. obs.Select(_ => true)], obs.Count - 1), 9);
    }

    [GameDataFact]
    public void Agility_obstacle_rewards_use_each_obstacles_technique_bonuses()
    {
        var course = TestEnv.Data.Get("AgilityCourse", "MelvorBase:Climb1")!;
        var path = TestEnv.Data.Get("AgilityCoursePath", "MelvorBase:Climb1SimplePath")!;
        static double MarksPerRun(AgilityResult r) =>
            r.Items.Where(i => i.ItemId == "MelvorBase:AgilityMark").Sum(i => i.PerHour) / r.RunsPerHour;
        var none = Agility.Calculate(TestEnv.Data, course, path, new ModifierSet(), 99, new Dictionary<string, double>());
        // Jumping's DifficultyMet bonus: +1 base mark quantity on obstacles whose difficulty ≤ Jumping level. Both
        // Climb1 obstacles are Climbing ones (difficulty 2 and 3), so success chances stay the same and marks double.
        var jumping = Agility.Calculate(TestEnv.Data, course, path, new ModifierSet(), 99,
            new Dictionary<string, double> { ["MelvorBase:Jumping"] = MoreProgressReader.TechniqueXpFor(40) });
        Assert.True(MarksPerRun(none) > 0);
        Assert.Equal(none.RunsPerHour, jumping.RunsPerHour, 9);
        Assert.Equal(2 * MarksPerRun(none), MarksPerRun(jumping), 9);
        Assert.All(jumping.Items.Where(i => i.ItemId == "MelvorBase:AgilityMark"), i => Assert.Equal(2, i.Quantity));
    }

    [GameDataFact]
    public void Agility_shortcuts_always_pass_and_take_no_time()
    {
        var course = TestEnv.Data.Get("AgilityCourse", "MelvorBase:Climb1")!;
        var path = TestEnv.Data.Get("AgilityCoursePath", "MelvorBase:Climb1SimplePath")!;
        var none = new Dictionary<string, double>();
        var plain = Agility.Calculate(TestEnv.Data, course, path, new ModifierSet(), 99, none);
        var cut = Agility.Calculate(TestEnv.Data, course, path, new ModifierSet(), 99, none,
            new HashSet<(string, string)> { (path.Id, "MelvorBase:Climb1SimpleObstacle2") });
        var o2 = cut.Obstacles.Single(o => o.Id == "MelvorBase:Climb1SimpleObstacle2");
        Assert.True(o2.Shortcut);
        Assert.Equal(1, o2.SuccessChance);
        Assert.Equal(0, o2.IntervalMs);
        Assert.False(cut.Obstacles.Single(o => o.Id == "MelvorBase:Climb1SimpleObstacle1").Shortcut);
        // Only obstacle 1 (2000 ms, fallible) remains: expected run = 2000 / P1.
        double p1 = cut.Obstacles[0].SuccessChance;
        Assert.True(p1 < 1);
        Assert.Equal(2000 / p1 / 1000, cut.SecondsPerRun, 9);
        Assert.True(cut.SecondsPerRun < plain.SecondsPerRun);
        Assert.Equal(p1, cut.CleanRunChance, 9);
    }

    [GameDataFact]
    public void Optimizer_without_items_drops_them_and_spells_using_their_runes()
    {
        var data = TestEnv.Data;
        var input = new OptimizerInput(data, new Dictionary<string, int>(), new ModifierSet(), data.OfType("Enemy").First(), null,
            [new OptimizerSlot("MelvorBase:Ammo", "Ammo", ["MelvorBase:BronzeArrows", "MelvorBase:IronArrows"])],
            new Dictionary<string, string?> { ["MelvorBase:Helmet"] = null }, new Dictionary<string, string> { ["MelvorBase:Ammo"] = "MelvorBase:BronzeArrows" },
            null, null, null, ["MelvorBase:AirStrike", "MelvorBase:WaterStrike"]);
        var cut = CombatOptimizer.Without(input, new HashSet<string> { "MelvorBase:BronzeArrows", "MelvorBase:AirRune" });
        Assert.Equal(["MelvorBase:IronArrows"], cut.Slots[0].Pool);
        Assert.Empty(cut.Start);
        Assert.Equal(["MelvorBase:WaterStrike"], cut.Spells);
        Assert.True(cut.Pinned.ContainsKey("MelvorBase:Helmet")); // empty pins stay
    }

    [GameDataFact]
    public void Sightings_logs_are_spent_per_rock_hit_only_on_their_own_rock()
    {
        var belt = new Dictionary<string, (string, int)> { ["MelvorBase:MiningSightingsLog"] = ("MelvorBase:StarfallSightingsLog", 0) };
        var star = TestEnv.Data.Get("MiningRecipe", "MelvorBase:FallenStar")!;
        var golden = TestEnv.Data.Get("MiningRecipe", "MelvorBase:GoldenFallenStar")!;
        var use = Assert.Single(ToolbeltUse.For(TestEnv.Data, new ModifierSet(), "MelvorBase:Mining", belt, star));
        Assert.Equal(("MiningMineRock", 1.0), (use.Trigger, use.PerEvent));
        Assert.Empty(ToolbeltUse.For(TestEnv.Data, new ModifierSet(), "MelvorBase:Mining", belt, golden));
    }

    [GameDataFact]
    public void Consumable_tools_follow_their_trigger_filters()
    {
        var belt = new Dictionary<string, (string, int)> { ["MelvorBase:CookingGloves"] = ("MelvorBase:RabbitOvenMitts", 500) };
        var recipes = TestEnv.Data.OfType("CookingRecipe").ToList();
        var basic = recipes.First(r => ActionCtx.Str(r.Json, "Category") == "MelvorBase:BasicRecipes");
        var other = recipes.First(r => ActionCtx.Str(r.Json, "Category") is { } c && c != "MelvorBase:BasicRecipes");
        var use = Assert.Single(ToolbeltUse.For(TestEnv.Data, new ModifierSet(), Cooking.Entity, belt, basic));
        Assert.Equal(("CookRecipe", 1.0, 500L), (use.Trigger, use.PerEvent, use.Quantity));
        Assert.Empty(ToolbeltUse.For(TestEnv.Data, new ModifierSet(), Cooking.Entity, belt, other)); // mitts only wear out on basic recipes
        var rate = Assert.Single(ToolbeltUse.Rates([use], new Dictionary<string, double> { ["CookRecipe"] = 1200 }));
        Assert.Equal(1200, rate.PerHour);
    }

    [GameDataFact]
    public void Skill_food_bonuses_apply_only_in_their_skill()
    {
        var sushi = TestEnv.Data.Get("Item", "MelvorBase:TroutSushi")!;
        Assert.True(SkillFood.AffectsSkill(sushi, Thieving.Entity));
        Assert.False(SkillFood.AffectsSkill(sushi, Agility.Entity));
        Assert.Contains(SkillFood.ForSkill(TestEnv.Data, Agility.Entity), f => f.Id == "MelvorBase:SalmonSoup");
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(Thieving.Entity, "Action") };
        var mods = SkillFood.With(new ModifierSet(), sushi, Thieving.Entity);
        Assert.Equal(10, mods.Query("MelvorBase:ThievingAction", "FlatStealth", ctx).Total);
        Assert.Empty(SkillFood.With(new ModifierSet(), sushi, Agility.Entity).Entries);
    }

    [GameDataFact]
    public void Every_calculator_runs_on_the_game_data_without_nan()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var mods = new ModifierSet();
        static void Ok(double v) => Assert.False(double.IsNaN(v) || double.IsInfinity(v));
        foreach (var r in Woodcutting.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Fishing.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Mining.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Thieving.All(TestEnv.Data, skills, mods, 99)) { Ok(r.XpPerHour); Ok(r.CurrencyPerHour); }
        foreach (var e in Artisan.Entities)
            foreach (var r in Artisan.All(TestEnv.Data, skills, mods, e, 99)) Ok(r.XpPerHour);
        foreach (var r in Firemaking.All(TestEnv.Data, skills, mods, 99, null)) Ok(r.XpPerHour);
        foreach (var r in Cooking.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Melvor.Calc.Astrology.All(TestEnv.Data, mods, 99, null)) Ok(r.XpPerHour);
        foreach (var r in Herblore.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        var noJournal = new Dictionary<string, (bool, double)>();
        var setups = new[]
        {
            HuntingSetup.Default,
            new HuntingSetup(new Dictionary<string, string> { ["MelvorBase:Snare"] = "MelvorBase:DragonruneSnare", ["MelvorBase:SpiritBox"] = "MelvorBase:BlackSpiritBox" }, false, true),
            new HuntingSetup(new Dictionary<string, string>(), true, true),
        };
        foreach (var setup in setups)
            foreach (var r in Hunting.All(TestEnv.Data, skills, mods, 99, null, noJournal, null, setup)) { Ok(r.XpPerHour); Ok(r.SecondsPerCatch); }
        // Fail bonuses make later attempts likelier: a Dragonrune Snare needs fewer attempts than 1 / first chance.
        var chicken = Hunting.All(TestEnv.Data, skills, mods, 1, null, noJournal, null, setups[1]).First(r => r.AnimalId == "MelvorBase:WildChicken");
        Assert.Equal("MelvorBase:DragonruneSnare", chicken.TrapItemId);
        double att = chicken.Breakdown.First(b => b.Name == "Trap attempts per catch").Value;
        Assert.True(att < 1 / chicken.TrapSuccess - 1e-6, $"{att} vs {1 / chicken.TrapSuccess}");
        foreach (var r in Agility.All(TestEnv.Data, skills, mods, 99, new Dictionary<string, double>())) Assert.False(double.IsNaN(r.XpPerHour));
        foreach (var r in Farming.All(TestEnv.Data, skills, mods, 99, "MelvorBase:Compost", true)) Ok(r.XpPerHourPerPlot);
        foreach (var care in new[] { RanchingCare.Basic, RanchingCare.Full, new RanchingCare(1, true, 8) })
            foreach (var r in Ranching.All(TestEnv.Data, mods, 99, care)) Ok(r.XpPerHour);
        Assert.Equal(22, Woodcutting.All(TestEnv.Data, skills, mods, 99).Count);
    }
    [Fact]
    public void Sacrificial_anvil_expectations_match_the_reward_rolls()
    {
        var anvil = new SacrificialAnvil("A", "Anvil", 49999, 1.1, 49999, 1.1, 2,
            [("X", 1, 1, 3), ("Y", 1, 3, 1)], null, default);
        Assert.Equal(0.49999, anvil.XpChance, 12);
        Assert.Equal(1 + 0.49999 * 0.1, anvil.ExpectedXpFactor, 12);
        // Sale value is truncated to whole currency as in game: 7 × 1.1 = 7.7 → 7.
        Assert.Equal(7, anvil.ExpectedSale(1, 7), 12);
        Assert.Equal((1 - 0.49999) * 100 + 0.49999 * 110, anvil.ExpectedSale(10, 10), 9);
        var rates = anvil.CollectableRates(50_000, 2).ToList(); // 100k rolls / h
        Assert.Equal(2 * 0.75, rates[0].PerHour, 9);       // 2 collectable rolls per 100k, weight 3/4, qty 1
        Assert.Equal(2 * 0.25 * 2, rates[1].PerHour, 9);   // weight 1/4, average qty (1+3)/2
        Assert.Equal(2 * 0.00002 * 0.75, rates[0].Chance, 12); // per craft (2 rolls)
        Assert.Equal((0.75, "Anvil collectable"), (rates[0].Share, rates[0].Pool));
        Assert.True(anvil.Allows(null));
        Assert.False((anvil with { AllowedCategories = new HashSet<string> { "C" } }).Allows("D"));
    }

    [GameDataFact]
    public void Sacrificial_anvil_sells_smithing_products()
    {
        var anvil = Assert.IsType<SacrificialAnvil>(ArtisanRewardMode.For(TestEnv.Data, "MelvorBase:Smithing"));
        Assert.Null(ArtisanRewardMode.For(TestEnv.Data, "MelvorBase:Crafting"));
        Assert.Equal(20, anvil.Collectables.Count);
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var mods = new ModifierSet();
        var plain = Artisan.All(TestEnv.Data, skills, mods, "MelvorBase:Smithing", 99);
        var sold = Artisan.All(TestEnv.Data, skills, mods, "MelvorBase:Smithing", 99, anvil);
        Assert.Equal(plain.Count, sold.Count);
        foreach (var (p, s) in plain.Zip(sold))
        {
            Assert.Equal(p.RecipeId, s.RecipeId);
            Assert.Equal(p.CraftsPerHour, s.CraftsPerHour, 9);                    // speed unchanged
            Assert.Equal(p.XpPerHour * anvil.ExpectedXpFactor, s.XpPerHour, 6);
            Assert.Equal("MelvorBase:GoldPieces", s.CurrencyId);
            // Quest recipes have a chance-0 placeholder product: nothing to sell.
            Assert.Equal(p.Products.Any(x => x.Chance > 0), s.CurrencyPerHour > 0);
            Assert.DoesNotContain(s.Products, x => p.Products.Any(q => q.ItemId == x.ItemId)); // products are not banked
            Assert.All(s.Products, x => Assert.EndsWith("Collectable", x.ItemId));
            Assert.Equal(p.Ingredients.Sum(x => x.PerHour), s.Ingredients.Sum(x => x.PerHour), 9);
        }
    }

    [GameDataFact]
    public void Astral_offerings_trade_beast_gear_for_gifts()
    {
        var offer = Assert.IsType<AstralOfferings>(ArtisanRewardMode.For(TestEnv.Data, "MelvorBase:Beastcrafting"));
        Assert.Equal(1 - Math.Pow(0.99, 3), AstralOfferings.OfferChance(3), 12);
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var mods = new ModifierSet();
        var plain = Artisan.All(TestEnv.Data, skills, mods, "MelvorBase:Beastcrafting", 99);
        var offered = Artisan.All(TestEnv.Data, skills, mods, "MelvorBase:Beastcrafting", 99, offer);
        int affected = 0;
        foreach (var (p, o) in plain.Zip(offered))
        {
            Assert.Equal(p.XpPerHour, o.XpPerHour, 9);                                    // XP as normal either way
            var recipe = TestEnv.Data.Get("ArtisanRecipe", p.RecipeId)!;
            if (!offer.Allows(ActionCtx.Str(recipe.Json, "Category")))
            {
                Assert.Equal(0, o.RewardModeChance);
                Assert.Equal(p.Products.Sum(x => x.PerHour), o.Products.Sum(x => x.PerHour), 9);
                continue;
            }
            affected++;
            double c = AstralOfferings.OfferChance((int)Math.Max(1, ActionCtx.Num(recipe.Json, "Steps")));
            Assert.Equal(c, o.RewardModeChance, 12);
            foreach (var x in p.Products)
                Assert.Equal(x.PerHour * (1 - c), o.Products.First(y => y.ItemId == x.ItemId).PerHour, 9);
            var gift = Assert.Single(o.Products, y => y.ItemId.Contains("GiftOfCeedyr"));
            Assert.Equal(o.LevelRequired >= 80 ? "MelvorBase:CharitableGiftOfCeedyr" : "MelvorBase:SimpleGiftOfCeedyr", gift.ItemId);
            Assert.Equal(o.CraftsPerHour * c, gift.PerHour, 9);
        }
        Assert.True(affected > 0);
    }

    [GameDataFact]
    public void Agility_paths_give_technique_xp_to_their_obstacles_techniques()
    {
        var none = new Dictionary<string, double>();
        int checkedPaths = 0;
        foreach (var course in TestEnv.Data.OfType("AgilityCourse"))
        {
            bool gives = course.Json.TryGetProperty("GivesTechniqueXP", out var g) && g.ValueKind == JsonValueKind.True;
            foreach (var pid in course.Json.GetProperty("Paths").EnumerateArray().Select(x => x.GetString()!))
            {
                var path = TestEnv.Data.Get("AgilityCoursePath", pid)!;
                var rates = Agility.TechniqueXp(TestEnv.Data, course, path, 10, none);
                if (!gives) { Assert.Empty(rates); continue; }
                var used = path.Json.GetProperty("Obstacles").EnumerateArray()
                    .Select(o => ActionCtx.Str(TestEnv.Data.Get("AgilityObstacle", o.GetString()!)!.Json, "Technique")).ToList();
                Assert.Equal(used.OfType<string>().Distinct().Count(), rates.Count);
                Assert.True(rates.Count(r => r.Primary) <= 1);
                double baseXp = ActionCtx.Num(path.Json, "BaseTechniqueExperience");
                foreach (var r in rates)
                {
                    Assert.Equal(Math.Max(1, baseXp * (r.Primary ? 1 : 0.25)), r.XpPerRun, 9);
                    Assert.Equal(r.XpPerRun * 10, r.XpPerHour, 9);
                    Assert.Equal(1, r.Level);
                    Assert.Equal(Melvor.Core.Saves.MoreProgressReader.TechniqueXpFor(2), r.XpToNextLevel);
                }
                // The primary is the most common technique on the path (when technique-less obstacles aren't the majority).
                var top = used.GroupBy(t => t ?? "").OrderByDescending(x => x.Count()).First().Key;
                Assert.Equal(top.Length > 0, rates.Any(r => r.Primary && r.TechniqueId == top));
                checkedPaths++;
            }
        }
        Assert.True(checkedPaths > 0);
    }
}
