using Melvor.Calc;
using Melvor.Core.Data;
using Xunit.Abstractions;
using Melvor.Core.Modifiers;

namespace Melvor.Core.Tests;

public class CombatTests
{
    [Fact]
    public void Food_counts_as_the_time_it_takes_to_make()
    {
        // 200 kills an hour that take 5,000 HP, with food that heals 20,000 HP for an hour of making it: an hour and a quarter for 200.
        var counted = new Melvor.Calc.TrainingObjective([Melvor.Calc.TrainingObjective.Slayer]) { HealedPerHour = 20000 };
        Assert.Equal(160, counted.WithFood(200, 5000), 6);
        Assert.Equal(200, (counted with { HealedPerHour = null }).WithFood(200, 5000), 6);
    }

    [Fact]
    public void Attacks_to_kill_with_fixed_damage()
    {
        var ten = new List<(int, double)> { (10, 1.0) };
        Assert.Equal(3, CombatFight.AttacksToKill(25, 1, ten, 10), 9);   // 10 + 10 + 5
        Assert.Equal(6, CombatFight.AttacksToKill(25, 0.5, ten, 10), 9); // every other attack lands
        // A negated half of the hits doubles the attacks.
        var half = new List<(int, double)> { (10, 0.5) };
        Assert.Equal(6, CombatFight.AttacksToKill(25, 1, half, 5), 9);
    }

    [Fact]
    public void Landed_hits_to_kill_through_ward_and_armour()
    {
        // Fixed 10-damage hits (min = max), no crits or negation.
        double Hits(int armour, int ward, int hp, int dmg = 10) => CombatModel.LandedHitsToKill(dmg, dmg, 0, 1, 0, 1, armour, ward, hp, out _);
        Assert.Equal(100, Hits(0, 0, 1000), 9);
        // Ward 4 from full: × 0, ¼, ½, ¾ (the first clamps to 1) → 1 + 2.5 + 5 + 7.5 = 16 damage over 4 hits, 984 left.
        Assert.Equal(4 + 98.4, Hits(0, 4, 1000), 9);
        // Armour 3, broken by the first hit (10 − 3 ≥ 3): the breaking hit is counted at the unarmoured 10 (the model's
        // approximation; it deals 7), then 99 more.
        Assert.Equal(100, Hits(3, 0, 1000), 9);
        // Armour 6 never broken (10 − 6 < 6): every hit deals 4.
        Assert.Equal(250, Hits(6, 0, 1000), 9);
        // Lethal within the ward: 3 HP falls to the second hit's 2.5.
        Assert.Equal(1 + 2 / 2.5, Hits(0, 4, 3), 9);
    }

    [GameDataFact]
    public void Player_stats_follow_the_game_formulas()
    {
        var levels = TestEnv.Data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var loadout = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, "MelvorBase:Slash", null, [], null);
        var mods = new ModifierSet();
        var p = CombatModel.Compute(TestEnv.Data, CombatFight.PlayerSetup(TestEnv.Data, levels, loadout, mods, 0));
        // Iron Sword: slash attack 33, melee strength 20, 2700 ms.
        Assert.Equal((int)Math.Floor((99 + 9) * (33 + 64.0)), p.AccuracyRating);
        Assert.Equal((int)Math.Floor(22 + 99 + (99 + 17) * 20 / 64.0), p.MaxHit);
        Assert.Equal(2700, p.AttackInterval);
        Assert.Equal(990, p.MaxHitpoints);
        // Equal accuracy and evasion: 50 % to hit.
        Assert.Equal(0.5, CombatModel.HitChance(p, p with { EvasionRatings = new Dictionary<string, int> { ["MelvorBase:Slash"] = p.AccuracyRating } }, mods), 9);
    }
}

public class CombatEngineTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static (CombatLoadout L, Dictionary<string, int> Levels) Melee99(string weapon = "MelvorBase:IronSword")
    {
        var levels = TestEnv.Data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        return (new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = weapon }, "MelvorBase:Slash", null, [], null), levels);
    }

    [GameDataFact]
    public void Engine_matches_the_exact_kill_rate_without_effects()
    {
        var (l, levels) = Melee99();
        // An enemy with no armour, ward, passives or special attacks: the closed form is exact.
        var data = TestEnv.Data;
        var enemy = data.OfType("Enemy").First(e =>
            CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet()) is var s
            && CombatModel.Compute(data, s) is var st && st.Armour == 0 && st.MaxWard == 0 && st.MaxHitpoints > 200
            && !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0)
            && !(e.Json.TryGetProperty("Attacks", out var a) && a.GetArrayLength() > 0)
            && CombatFight.EnemyStances(e).Count == 1);
        var mods = new ModifierSet();
        var exact = CombatFight.Fight(data, enemy, levels, l, mods, null, 1);
        var food = new CombatFood("MelvorBase:Shark", null, mods);
        var sim = CombatFight.Simulate(exact, new CombatSetupInput(data, levels, l, mods, enemy, null, food), 3000, 50);
        output.WriteLine($"{enemy.Id}: exact {exact.KillsPerHour:0.0} kills/h, {exact.AttacksPerKill:0.00} attacks, taken {exact.DamageTakenPerHour:0}; sim {sim.KillsPerHour:0.0}, {sim.AttacksPerKill:0.00}, taken {sim.DamageTakenPerHour:0}, deaths {sim.DeathsPerHour:0.00}/h ({sim.SimulatedHours:0.0} h)");
        Assert.Equal(0, sim.DeathsPerHour);
        Assert.InRange(sim.AttacksPerKill / exact.AttacksPerKill, 0.97, 1.03);
        // Kill time: the closed form counts attack intervals; each fight also loses the turn that started it.
        Assert.InRange(sim.KillsPerHour / exact.KillsPerHour, 0.95, 1.05);
        Assert.InRange(sim.XpPerHour / exact.XpPerHour, 0.95, 1.05);
    }

    [GameDataFact]
    public void Engine_runs_every_enemy_quickly()
    {
        var (l, levels) = Melee99("MelvorBase:DragonSword");
        var data = TestEnv.Data;
        var mods = new ModifierSet();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int n = 0;
        var slow = new List<(string, double)>();
        System.Threading.Tasks.Parallel.ForEach(data.OfType("Enemy"), enemy =>
        {
            var c = System.Diagnostics.Stopwatch.StartNew();
            var exact = CombatFight.Fight(data, enemy, levels, l, mods, null, 1);
            var sim = CombatFight.Simulate(exact, new CombatSetupInput(data, levels, l, mods, enemy, null, new CombatFood("MelvorBase:Shark", null, mods)), 300, 3);
            lock (slow) { n++; slow.Add((enemy.Id + $" {exact.KillsPerHour:0}→{sim.KillsPerHour:0} kills/h, taken {exact.DamageTakenPerHour:0}→{sim.DamageTakenPerHour:0}, deaths {sim.DeathsPerHour:0.0}", c.Elapsed.TotalMilliseconds)); }
        });
        output.WriteLine($"{n} enemies in {clock.ElapsedMilliseconds} ms");
        foreach (var (id, ms) in slow.OrderByDescending(x => x.Item2).Take(15)) output.WriteLine($"  {ms:0} ms {id}");
    }

    private static ModifierSet WithOnHit(string type, string effect, double chance)
    {
        var m = new ModifierSet();
        string json = "{\"CombatEffect\":[{\"Character\":{\"Entity\":\"MelvorBase:Combat\",\"Component\":\"Player\"},"
            + "\"Modifier\":{\"Effect\":{\"Type\":\"MelvorBase:" + type + "\",\"Data\":{\"Effect\":\"MelvorBase:" + effect + "\",\"Configuration\":{}}},"
            + "\"Trigger\":{\"Type\":\"MelvorBase:OnAttack\",\"Data\":{\"Type\":\"OnHit\"}},\"AppliesTo\":\"Target\"},"
            + "\"Chance\":" + chance.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"Condition\":null,\"Scaling\":null}]}";
        m.Add(new ModifierSource("Test", effect), System.Text.Json.JsonDocument.Parse(json).RootElement);
        return m;
    }

    private static GameObject PlainEnemy() => TestEnv.Data.OfType("Enemy").First(e =>
        CombatModel.Compute(TestEnv.Data, CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet())) is var st
        && st.Armour == 0 && st.MaxWard == 0 && st.MaxHitpoints > 200
        && !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0)
        && !(e.Json.TryGetProperty("Attacks", out var a) && a.GetArrayLength() > 0));

    private static CombatTally Run(ModifierSet mods, GameObject enemy)
    {
        var (l, levels) = Melee99();
        var engine = new CombatEngine(new CombatSetupInput(TestEnv.Data, levels, l, mods, enemy, null, new CombatFood("MelvorBase:Shark", null, mods)), 7);
        engine.Run(e => e.Tally.Kills >= 1500, (long)(50 * CombatEngine.TicksPerHour));
        return engine.Tally;
    }

    [GameDataFact]
    public void Expected_drops_count_a_rare_drop_at_its_rate_not_its_rolls()
    {
        // Blackstone Golem: Map to Dense Cave is weight 2 of 6,002 in a table rolled every kill (1 in 3,001).
        var golem = TestEnv.Data.Get("Enemy", "MelvorBase:BlackstoneGolem")!;
        var tally = Run(new ModifierSet(), golem);
        double expected = tally.ExpectedDrops.GetValueOrDefault("MelvorBase:MapToDenseCave");
        output.WriteLine($"kills {tally.Kills}, maps rolled {tally.Drops.GetValueOrDefault("MelvorBase:MapToDenseCave")}, expected {expected:0.000}");
        Assert.Equal(tally.Kills * 2.0 / 6002, expected, 6);
        // Every kill drops its fixed item: expected equals rolled exactly (no doubling here).
        Assert.Equal(tally.Drops.GetValueOrDefault("MelvorBase:BlessedIronCore"), tally.ExpectedDrops.GetValueOrDefault("MelvorBase:BlessedIronCore"), 6);
    }

    [GameDataFact]
    public void Stun_on_every_hit_slows_the_enemy_until_staggered_wears_off()
    {
        var enemy = PlainEnemy();
        var plain = Run(new ModifierSet(), enemy);
        var stun = Run(WithOnHit("Stun", "Stun", 1), enemy);
        double perKillPlain = (double)plain.EnemyAttacks / plain.Kills, perKillStun = (double)stun.EnemyAttacks / stun.Kills;
        output.WriteLine($"enemy attacks per kill: {perKillPlain:0.00} → {perKillStun:0.00}; stunned turns {stun.EnemyStunnedTurns}, stuns {stun.Applied.GetValueOrDefault("enemy:MelvorBase:Stun")}, staggered {stun.Applied.GetValueOrDefault("enemy:MelvorBase:Staggered")}");
        Assert.True(perKillStun < perKillPlain * 0.9);
        // Each stun ends in Staggered (stun immunity), so stuns ≈ staggers.
        Assert.InRange(stun.Applied.GetValueOrDefault("enemy:MelvorBase:Staggered"), stun.Applied["enemy:MelvorBase:Stun"] - stun.Kills, stun.Applied["enemy:MelvorBase:Stun"]);
        Assert.True(stun.EnemyStunnedTurns > 0);
    }

    [GameDataFact]
    public void Bleed_adds_damage_over_time_that_gives_no_xp()
    {
        var enemy = PlainEnemy();
        var plain = Run(new ModifierSet(), enemy);
        var bleed = Run(WithOnHit("DamageOverTime", "Bleed", 1), enemy);
        double bleedDamage = bleed.DamageDealt.GetValueOrDefault("Bleed");
        output.WriteLine($"kills/h {plain.Kills / plain.Hours:0.0} → {bleed.Kills / bleed.Hours:0.0}; bleed share {bleedDamage / bleed.DamageDealt.Values.Sum():P1}; xp/kill {plain.Xp.Values.Sum() / plain.Kills:0.0} → {bleed.Xp.Values.Sum() / bleed.Kills:0.0}");
        Assert.True(bleedDamage > 0);
        Assert.True(bleed.Kills / bleed.Hours > plain.Kills / plain.Hours);
        // XP comes from attack damage only: with part of each kill done by Bleed, XP per kill drops.
        Assert.True(bleed.Xp.Values.Sum() / bleed.Kills < plain.Xp.Values.Sum() / plain.Kills * 0.99);
    }

    [GameDataFact]
    public void Dungeon_runs_give_their_rewards_once_per_completion_and_enemies_drop_nothing()
    {
        var data = TestEnv.Data;
        var (l, levels) = Melee99("MelvorBase:DragonSword");
        var dungeon = data.Get("Dungeon", "MelvorBase:HobgolbinCamp")!;
        var first = data.Get("Enemy", "MelvorBase:Golbin")!;
        var mods = new ModifierSet();
        var engine = new CombatEngine(new CombatSetupInput(data, levels, l, mods, first, dungeon, new CombatFood("MelvorBase:Shark", null, mods)), 3);
        engine.Run(e => e.Tally.Dungeons >= 50, (long)(20 * CombatEngine.TicksPerHour));
        var t = engine.Tally;
        Assert.Equal(50, t.Dungeons);
        Assert.Equal(50, t.Drops.GetValueOrDefault("MelvorBase:HobgolbinChest"));
        // 5 enemies a run: kills = 5 × runs plus the run in progress.
        Assert.InRange(t.Kills, 250, 254);
        Assert.Equal(new[] { "MelvorBase:GoldPieces", "MelvorBase:HobgolbinChest" }, t.Drops.Keys.Order().ToArray());
    }

    [GameDataFact]
    public void Imbuements_only_count_in_a_magic_stance_with_a_weapon_of_their_element()
    {
        var data = TestEnv.Data;
        var imb = data.OfType("Imbuement").First();
        string element = ActionCtx.Str(imb.Json, "Element")!;
        var staff = data.OfType("Item").First(i => i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
            && c.TryGetProperty("MelvorBase:Weapon", out var w) && ActionCtx.Str(w, "Type") == "MelvorBase:Staff"
            && w.TryGetProperty("Elements", out var e) && e.EnumerateArray().Any(x => x.GetString() == element));
        var magic = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = staff.Id }, "MelvorBase:Offensive", null, [], null);
        Assert.NotNull(CombatFight.ActiveImbuement(data, magic, imb.Id));
        Assert.Null(CombatFight.ActiveImbuement(data, magic with { Equipment = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, StanceId = "MelvorBase:Slash" }, imb.Id));
    }
}

/// <summary>Astrology (and other) bonuses with conditions on the player's stance, style or equipment, prayer XP bonuses, combat potions.</summary>
public class CombatConditionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static System.Text.Json.JsonElement Json(string s) => System.Text.Json.JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Resolved_conditions_count_when_met_and_stay_listed_when_not()
    {
        var bonuses = Json("""
            { "Component": [ { "Stat": { "StatsType": "MelvorBase:Character", "Name": "AttackDamageNegationChance" }, "Value": 0.04,
                "Condition": { "Type": "MelvorBase:EquipmentSlotEquipped", "Data": { "Slot": "MelvorBase:Offhand" } } } ] }
            """);
        var m = new ModifierSet();
        m.Add(new ModifierSource("Astrology", "Tellus"), bonuses);
        var empty = new HashSet<string>();
        Assert.Equal(0, m.Query("MelvorBase:Character", "AttackDamageNegationChance", empty).Total);

        var met = m.ResolveConditions(_ => true).Query("MelvorBase:Character", "AttackDamageNegationChance", empty);
        Assert.Equal(0.04, met.Total, 9);
        var unmet = m.ResolveConditions(_ => false).Query("MelvorBase:Character", "AttackDamageNegationChance", empty);
        Assert.Equal(0, unmet.Total);
        Assert.StartsWith("condition not met", Assert.Single(unmet.Skipped).Unevaluated);
        // Unknown stays unevaluated (and can still be resolved later).
        Assert.NotNull(Assert.Single(m.ResolveConditions(_ => null).Entries).Conditional);
    }

    private static ModifierSet Node(params string[] ids)
    {
        var m = new ModifierSet();
        foreach (var id in ids)
            m.Add(new ModifierSource("Astrology", id), TestEnv.Data.Get("AstrologyNode", "MelvorBase:" + id)!.Json.GetProperty("Bonuses"));
        return m;
    }

    private static Dictionary<string, int> Levels99() => TestEnv.Data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);

    private static CombatLoadout Gear(string stance, params (string Slot, string Item)[] items) =>
        new(items.ToDictionary(x => "MelvorBase:" + x.Slot, x => "MelvorBase:" + x.Item), "MelvorBase:" + stance, null, [], null);

    private static IReadOnlyList<EffectApplier> PlayerAppliers(ModifierSet mods, CombatLoadout l) =>
        CombatDefs.Of(TestEnv.Data).Appliers(CombatFight.FightModifiers(TestEnv.Data, mods, l, null, null)).Where(a => a.OnPlayer).ToList();

    [GameDataFact]
    public void Terra_armour_dent_needs_a_crush_powerful_or_offensive_stance()
    {
        var mods = Node("TerraMajor3");
        // Three entries (one per stance) share one table: only the stance in use counts, at 10 %.
        var crush = Assert.Single(PlayerAppliers(mods, Gear("Crush", ("Weapon", "StoneMallet"))));
        Assert.Equal("MelvorBase:ArmourDent", crush.Effect.Def.Id);
        Assert.Equal(0.1, crush.Chance, 9);
        Assert.True(crush.ToTarget);
        Assert.Empty(PlayerAppliers(mods, Gear("Slash", ("Weapon", "IronSword"))));
    }

    [GameDataFact]
    public void Chaining_and_ensnare_need_their_combat_style()
    {
        var melee = Gear("Slash", ("Weapon", "IronSword"));
        Assert.Equal("MelvorBase:MeleeChaining", Assert.Single(PlayerAppliers(Node("IridanMajor4"), melee)).Effect.Def.Id);
        Assert.Empty(PlayerAppliers(Node("SylliaMajor3", "SylliaMajor4", "ArachiMajor4"), melee));

        var bow = TestEnv.Data.OfType("Item").First(i => i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
            && c.TryGetProperty("MelvorBase:Weapon", out var w) && ActionCtx.Str(w, "Type") == "MelvorBase:Bow");
        var ranged = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = bow.Id }, "MelvorBase:Accurate", null, [], null);
        var ids = PlayerAppliers(Node("IridanMajor4", "SylliaMajor3", "SylliaMajor4", "ArachiMajor4"), ranged).Select(a => a.Effect.Def.Id).Order().ToArray();
        Assert.Equal(new[] { "MelvorBase:Ensnared", "MelvorBase:RangedChaining" }, ids);
    }

    [GameDataFact]
    public void Tellus_negation_needs_an_offhand_item_not_blocked_by_a_two_handed_weapon()
    {
        double Negation(CombatLoadout l) => CombatFight.FightModifiers(TestEnv.Data, Node("TellusMajor4"), l, null, null)
            .Query("MelvorBase:Character", "AttackDamageNegationChance", new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Player") }).Total;
        Assert.Equal(0.04, Negation(Gear("Slash", ("Weapon", "IronSword"), ("Offhand", "CopperShield"))), 9);
        Assert.Equal(0, Negation(Gear("Slash", ("Weapon", "IronSword"))));
        Assert.Equal(0, Negation(Gear("Crush", ("Weapon", "StoneMallet"), ("Offhand", "CopperShield"))));
    }

    private static GameObject PlainEnemy() => TestEnv.Data.OfType("Enemy").First(e =>
        CombatModel.Compute(TestEnv.Data, CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet())) is var st
        && st.Armour == 0 && st.MaxWard == 0 && st.MaxHitpoints > 200
        && !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0)
        && !(e.Json.TryGetProperty("Attacks", out var a) && a.GetArrayLength() > 0));

    [GameDataFact]
    public void Melee_chaining_charges_in_the_simulation()
    {
        var mods = Node("IridanMajor4");
        var engine = new CombatEngine(new CombatSetupInput(TestEnv.Data, Levels99(), Gear("Slash", ("Weapon", "IronSword")), mods, PlainEnemy(), null,
            new CombatFood("MelvorBase:Shark", null, mods)), 5);
        engine.Run(e => e.Tally.Kills >= 200, (long)(20 * CombatEngine.TicksPerHour));
        Assert.True(engine.Tally.Applied.GetValueOrDefault("player:MelvorBase:MeleeChaining") > 0);
        Assert.DoesNotContain(engine.Skipped, s => s.Contains("Chaining"));
    }

    [GameDataFact]
    public void Hyden_nodes_raise_prayer_xp_by_two_percent_each()
    {
        var l = Gear("Slash", ("Weapon", "IronSword")) with { Prayers = [TestEnv.Data.OfType("Prayer").First(p => p.Json.TryGetProperty("Cost", out _)).Id] };
        double PrayerXp(ModifierSet mods)
        {
            var engine = new CombatEngine(new CombatSetupInput(TestEnv.Data, Levels99(), l, mods, PlainEnemy(), null, new CombatFood("MelvorBase:Shark", null, mods)), 11);
            engine.Run(e => e.Tally.Kills >= 100, (long)(20 * CombatEngine.TicksPerHour));
            return engine.Tally.PrayerXp;
        }
        double plain = PrayerXp(new ModifierSet()), hyden = PrayerXp(Node("HydenA1", "HydenA2", "HydenA3", "HydenA4"));
        output.WriteLine($"prayer xp {plain:0.0} → {hyden:0.0}");
        Assert.True(plain > 0);
        // Same seed, XP bonuses don't change the fight: exactly +8 %.
        Assert.Equal(1.08, hyden / plain, 9);
    }

    [GameDataFact]
    public void Combat_potions_are_spent_each_turn_with_preservation_and_their_bonuses_end_at_zero()
    {
        var data = TestEnv.Data;
        const string potion = "MelvorBase:MeleePotionP1A", slot = "MelvorBase:CombatPotion";
        var item = data.Get("Item", potion)!;
        ModifierSet With(params string[] nodes)
        {
            var m = Node(nodes);
            m.Add(new ModifierSource("Combat toolbelt", item.DisplayName!), item.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Toolbelt").GetProperty("Bonuses"));
            return m;
        }
        var l = Gear("Slash", ("Weapon", "IronSword"));
        var tb = new Dictionary<string, string> { [slot] = potion };
        CombatEngine Run(ModifierSet mods, Dictionary<string, long>? supplies, int kills)
        {
            var e = new CombatEngine(new CombatSetupInput(data, Levels99(), l, mods, PlainEnemy(), null, new CombatFood("MelvorBase:Shark", null, mods), null, supplies, tb), 3);
            e.Run(x => x.Tally.Kills >= kills, (long)(50 * CombatEngine.TicksPerHour));
            return e;
        }

        var plain = Run(With(), null, 300).Tally;
        var qimican = Run(With("QimicanMajor2"), null, 300).Tally;
        double perTurn = plain.Used[potion] / plain.PlayerTurns, perTurnQ = qimican.Used[potion] / qimican.PlayerTurns;
        output.WriteLine($"potions per player turn: {perTurn:0.000} → {perTurnQ:0.000} with Qimican Major 2");
        Assert.Equal(1, perTurn, 9);
        Assert.InRange(perTurnQ, 0.90, 0.94);

        // 20 potions: used up, logged, and the max hit bonus is gone.
        var limited = Run(With(), new Dictionary<string, long> { [potion] = 20 }, 300);
        Assert.Equal(20, limited.Tally.Used[potion]);
        Assert.Contains(limited.Log, x => x.Kind == "supplies" && x.Id == potion);
        Assert.Equal(0, limited.SuppliesLeft![potion]);
        // The run keeps going after: when they ran out is recorded (as logged), so their rate is over that time only.
        double at = limited.Tally.RanOut[potion];
        Assert.Equal(limited.Log.First(x => x.Kind == "supplies" && x.Id == potion).Hours, at);
        Assert.True(at < limited.Tally.Hours / 10, $"ran out at {at} h of {limited.Tally.Hours} h");
        Assert.Empty(plain.RanOut);
        var row = Melvor.Host.SimAmountDto.Spent(new Melvor.Host.ObjectRefDto(potion, "Item", "", null), 20, limited.Tally.Hours, null, limited.Tally.RanOut);
        Assert.Equal(at, row.RanOutAt);
        Assert.Equal(20 / at, row.PerHour, 9);
    }

    /// <summary>A run with one toolbelt item (slot → item) and/or worn gear, unlimited supplies, 200 kills.</summary>
    private static CombatTally Spend(CombatLoadout l, Dictionary<string, string> tb, GameObject? area = null)
    {
        var data = TestEnv.Data;
        var mods = new ModifierSet();
        var e = new CombatEngine(new CombatSetupInput(data, Levels99(), l, mods, PlainEnemy(), area, new CombatFood("MelvorBase:Shark", null, mods), null, null, tb), 5);
        e.Run(x => x.Tally.Kills >= 200, (long)(50 * CombatEngine.TicksPerHour));
        return e.Tally;
    }

    [GameDataFact]
    public void Conditional_potions_are_spent_only_while_their_condition_holds()
    {
        var l = Gear("Slash", ("Weapon", "IronSword"));
        var slayer = new Dictionary<string, string> { ["MelvorBase:CombatPotion"] = "MelvorBase:SlayerPotionP1A" };
        Assert.False(Spend(l, slayer).Used.ContainsKey("MelvorBase:SlayerPotionP1A"));
        var onTask = Spend(l with { SlayerTask = true }, slayer);
        Assert.Equal(onTask.PlayerTurns, onTask.Used["MelvorBase:SlayerPotionP1A"], 0);

        var prayer = new Dictionary<string, string> { ["MelvorBase:CombatPotion"] = "MelvorBase:PrayerPotionP1A" };
        Assert.False(Spend(l, prayer).Used.ContainsKey("MelvorBase:PrayerPotionP1A"));
        var praying = Spend(l with { Prayers = ["MelvorBase:Guard"] }, prayer);
        Assert.Equal(praying.PlayerTurns, praying.Used["MelvorBase:PrayerPotionP1A"], 0);

        // HasWardCondition without bounds is always met in the game: spent every turn, ward or not.
        var ward = Spend(l, new Dictionary<string, string> { ["MelvorBase:CombatPotion"] = "MelvorBase:WardBreakerPotionP1A" });
        Assert.Equal(ward.PlayerTurns, ward.Used["MelvorBase:WardBreakerPotionP1A"], 0);
    }

    [GameDataFact]
    public void Attack_fight_start_food_and_kill_consumables_follow_their_triggers()
    {
        var l = Gear("Slash", ("Weapon", "IronSword"));
        var bone = Spend(l, new() { ["MelvorBase:CombatUtility1"] = "MelvorBase:BoneCasing" });
        Assert.Equal(bone.PlayerAttacks, bone.Used["MelvorBase:BoneCasing"], 0);
        // Evasion charm (0.11.9): when the player is attacked by an enemy using the charm's style.
        string enemyStyle = TestEnv.Data.Get("AttackStance", CombatFight.EnemyStances(PlainEnemy())[0].Stance) is { } es
            ? ActionCtx.Str(es.Json, "CombatStyle")!.Replace("MelvorBase:", "") : "";
        string same = $"MelvorBase:{enemyStyle}EvasionCharm", other = $"MelvorBase:{(enemyStyle == "Ranged" ? "Melee" : "Ranged")}EvasionCharm";
        var charm = Spend(l, new() { ["MelvorBase:CombatUtility1"] = same });
        Assert.Equal(charm.EnemyAttacks, charm.Used.GetValueOrDefault(same), 0);
        Assert.False(Spend(l, new() { ["MelvorBase:CombatUtility1"] = other }).Used.ContainsKey(other));
        // Butterfly jar (0.11.9): a 25 % chance per fight started.
        var jar = Spend(l, new() { ["MelvorBase:CombatUtility1"] = "MelvorBase:GreenButterflyinaJar" });
        Assert.InRange(jar.Used["MelvorBase:GreenButterflyinaJar"], 0.25 * jar.Kills - 25, 0.25 * jar.Kills + 25);
        // Warped Cacti Water: only Dancing Cactus kills.
        Assert.False(Spend(l, new() { ["MelvorBase:CombatUtility1"] = "MelvorBase:WarpedCactiWater" }).Used.ContainsKey("MelvorBase:WarpedCactiWater"));
        // Food pouch: once per eat, at most one per food eaten.
        var pouch = Spend(l, new() { ["MelvorBase:CombatUtility1"] = "MelvorBase:IronsteelFoodPouch" });
        if (pouch.FoodEaten > 0) Assert.InRange(pouch.Used.GetValueOrDefault("MelvorBase:IronsteelFoodPouch"), 1, pouch.FoodEaten);
    }

    [GameDataFact]
    public void Lit_lanterns_burn_when_hit_in_dark_areas_only()
    {
        var data = TestEnv.Data;
        var l = Gear("Slash", ("Weapon", "IronSword"), ("Offhand", "SteelLanternLit"));
        var plain = Spend(l, [], data.Get("CombatArea", "MelvorBase:GolbinForest"));
        Assert.False(plain.Used.ContainsKey("MelvorBase:SteelLanternLit"));
        var dark = Spend(l, [], data.Get("CombatArea", "MelvorBase:DrearyBarrens"));
        Assert.Equal(dark.EnemyHits, dark.Used["MelvorBase:SteelLanternLit"], 0);
    }
}

public class SlayerTaskTests
{
    private static byte[] Region(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        body(new BinaryWriter(ms, System.Text.Encoding.UTF8));
        return ms.ToArray();
    }

    /// <summary>A save with only the Slayer entity's Tasks component (SlayerTasksComponent.WriteTo layout).</summary>
    private static byte[] SyntheticSlayerSave()
    {
        byte[] Master(string? task, int length, int progress, string? blocked) => Region(w =>
        {
            w.Write(task is not null); if (task is not null) w.Write(task);
            w.Write(length); w.Write(progress); w.Write(false); w.Write(true);
            w.Write(2);
            foreach (var (slot, enemy) in new[] { ("S1", blocked), ("S2", (string?)null) })
            {
                w.Write(slot);
                byte[] b = Region(bw => { bw.Write(enemy is not null); bw.Write(enemy is not null); if (enemy is not null) bw.Write(enemy); });
                w.Write(b.Length); w.Write(b);
            }
        });
        byte[] tasks = Region(w =>
        {
            w.Write(2);
            foreach (var (id, m) in new[] { ("MelvorBase:Kuren", Master("MelvorBase:JackOLantern", 138, 120, "MelvorBase:Golbin")), ("MelvorBase:Zaos", Master(null, 0, 0, null)) })
            {
                w.Write(id); w.Write(m.Length); w.Write(m);
            }
            w.Write(true); w.Write("MelvorBase:Kuren");
        });
        byte[] entity = Region(w => { w.Write(1); w.Write("Tasks"); w.Write(tasks.Length); w.Write(tasks); });
        byte[] raw = Region(w =>
        {
            w.Write(32);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write("Combat"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1); w.Write("MelvorBase:Slayer"); w.Write(entity.Length); w.Write(entity);
            w.Write(new byte[16]);
        });
        var outMs = new MemoryStream();
        var brotli = new System.IO.Compression.BrotliStream(outMs, System.IO.Compression.CompressionLevel.Optimal);
        brotli.Write(raw);
        brotli.Flush();
        return outMs.ToArray();
    }

    [Fact]
    public void Reads_slayer_tasks_per_master()
    {
        var save = Melvor.Core.Saves.SaveFile.Parse(Melvor.Core.Saves.SaveFile.Decompress(SyntheticSlayerSave()));
        var tasks = Melvor.Core.Saves.SlayerReader.ReadSlayerTasks(save);
        Assert.Equal(2, tasks.Count);
        var kuren = tasks[0];
        Assert.Equal(("MelvorBase:Kuren", "MelvorBase:JackOLantern", 138, 120, true), (kuren.MasterId, kuren.EnemyId, kuren.Length, kuren.Progress, kuren.AutoSlayer));
        Assert.Equal(["MelvorBase:Golbin"], kuren.BlockedEnemies);
        Assert.Null(tasks[1].EnemyId);
        var byEnemy = Melvor.Core.Saves.SlayerReader.SlayerTaskEnemies(tasks);
        Assert.Equal(["MelvorBase:JackOLantern"], byEnemy.Keys);
    }

    [Fact]
    public void On_slayer_task_follows_the_toggle_then_the_save()
    {
        var targets = new Dictionary<string, IReadOnlyList<string>> { ["E:Task"] = ["M:One", "M:Two"] };
        var off = new CombatLoadout(new Dictionary<string, string>(), null, null, [], null, false, targets);
        Assert.True(off.OnSlayerTask("E:Task"));
        Assert.False(off.OnSlayerTask("E:Other"));
        Assert.Null(off.OnSlayerTask(null));
        var on = off with { SlayerTask = true };
        Assert.True(on.OnSlayerTask("E:Other"));
        Assert.True(on.OnSlayerTask(null));
        Assert.Equal(["M:One", "M:Two"], off.SlayerMastersFor("E:Task"));
        Assert.Empty(off.SlayerMastersFor("E:Other"));
        Assert.Equal([(string?)null], on.SlayerMastersFor("E:Other"));
    }

    [GameDataFact]
    public void Harpy_bow_max_hit_counts_only_on_a_slayer_task()
    {
        var data = TestEnv.Data;
        var enemy = data.OfType("Enemy").First();
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, new HashSet<string> { "MelvorBase:HarpyBow" });
        double MaxHit(CombatLoadout l) => CombatFight.FightModifiers(data, mods, l, enemy, null)
            .Query("MelvorBase:Character", "PercentMaxHit", new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Player") })
            .Counted.Where(e => e.Source.Name.Contains("Harpy")).Sum(e => e.Value);
        var l = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:HarpyBow" }, null, null, [], null);
        Assert.Equal(0, MaxHit(l));
        Assert.Equal(0.02, MaxHit(l with { SlayerTargets = new Dictionary<string, IReadOnlyList<string>> { [enemy.Id] = ["MelvorBase:Kuren"] } }), 9);
        Assert.Equal(0, MaxHit(l with { SlayerTargets = new Dictionary<string, IReadOnlyList<string>> { ["MelvorBase:Nope"] = ["MelvorBase:Kuren"] } }));
        Assert.Equal(0.02, MaxHit(l with { SlayerTask = true }), 9);
    }

    /// <summary>The weakest enemy fought with a strong weapon: kills come fast.</summary>
    private static (CombatTally Tally, int BaseHp) Run(bool toggle, IReadOnlyDictionary<string, IReadOnlyList<string>>? targets,
        IReadOnlyDictionary<string, int>? left, long kills)
    {
        var data = TestEnv.Data;
        var enemy = data.OfType("Enemy").Where(e => !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0))
            .MinBy(e => CombatModel.Compute(data, CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet())).MaxHitpoints)!;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var l = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, "MelvorBase:Slash", null, [], null, toggle, targets);
        var engine = new CombatEngine(new CombatSetupInput(data, levels, l, new ModifierSet(), enemy, null, null, SlayerKillsLeft: left), 7);
        engine.Run(e => e.Tally.Kills >= kills, (long)(50 * CombatEngine.TicksPerHour));
        int hp = CombatModel.Compute(data, CombatFight.EnemySetup(enemy, CombatFight.EnemyStances(enemy)[0].Stance, new ModifierSet())).MaxHitpoints;
        return (engine.Tally, hp);
    }

    [GameDataFact]
    public void Slayer_task_kills_give_slayer_xp_and_coins()
    {
        var (none, _) = Run(false, null, null, 20);
        Assert.Equal(0, none.Xp.GetValueOrDefault(CombatEngine.SlayerEntity));
        Assert.Equal(0, none.SlayerTaskKills);

        var (on, hp) = Run(true, null, null, 20);
        Assert.Equal(on.Kills, on.SlayerTaskKills);
        Assert.Equal(on.Kills * (hp / 8.0 + 4.0), on.Xp[CombatEngine.SlayerEntity], 6);
        Assert.Equal(on.Kills * Math.Max(1L, (long)(0.1 * Math.Pow(hp, 1.15))), on.Drops[CombatEngine.SlayerCoins], 6);
    }

    /// <summary>The Harpy Bow's "on a Slayer task" max hit in the engine's current fight modifiers.</summary>
    private static double HarpyMaxHit(CombatEngine e) => e.FightMods
        .Query("MelvorBase:Character", "PercentMaxHit", new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Player") })
        .Counted.Where(x => x.Source.Name.Contains("Harpy")).Sum(x => x.Value);

    private static CombatEngine HarpyRun(bool toggle, IReadOnlyDictionary<string, int>? left, params string[] masters)
    {
        var data = TestEnv.Data;
        var enemy = data.OfType("Enemy").Where(e => !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0))
            .MinBy(e => CombatModel.Compute(data, CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet())).MaxHitpoints)!;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, new HashSet<string> { "MelvorBase:HarpyBow" });
        var targets = new Dictionary<string, IReadOnlyList<string>> { [enemy.Id] = masters };
        // Fights with an Iron Sword; the Harpy Bow's bonuses (its "on a Slayer task" max hit) are only added as modifiers.
        var l = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, "MelvorBase:Slash", null, [], null, toggle, targets);
        return new CombatEngine(new CombatSetupInput(data, levels, l, mods, enemy, null, null, SlayerKillsLeft: left), 7);
    }

    [GameDataFact]
    public void On_a_slayer_task_bonuses_end_when_the_save_task_is_done()
    {
        var e = HarpyRun(false, new Dictionary<string, int> { ["MelvorBase:Kuren"] = 5 }, "MelvorBase:Kuren");
        e.Run(x => x.Tally.Kills >= 1, (long)(50 * CombatEngine.TicksPerHour));
        Assert.Equal(0.02, HarpyMaxHit(e), 9);
        e.Run(x => x.Tally.SlayerTaskKills >= 5 && x.Tally.Kills >= 8, (long)(50 * CombatEngine.TicksPerHour));
        Assert.Equal(0, HarpyMaxHit(e));
        Assert.Empty(e.FightLoadout.SlayerTargets!);
        Assert.Contains(e.Log, x => x.Text.Contains("bonuses end"));
    }

    [GameDataFact]
    public void On_a_slayer_task_bonuses_stay_with_the_toggle_or_another_unfinished_task()
    {
        var toggle = HarpyRun(true, null, "MelvorBase:Kuren");
        toggle.Run(x => x.Tally.Kills >= 10, (long)(50 * CombatEngine.TicksPerHour));
        Assert.Equal(0.02, HarpyMaxHit(toggle), 9);

        // Kuren's task ends after 2 kills; Allevia's (no count: without end) keeps the enemy a task.
        var two = HarpyRun(false, new Dictionary<string, int> { ["MelvorBase:Kuren"] = 2 }, "MelvorBase:Kuren", "MelvorBase:Allevia");
        two.Run(x => x.Tally.Kills >= 6, (long)(50 * CombatEngine.TicksPerHour));
        Assert.Equal(0.02, HarpyMaxHit(two), 9);
        Assert.DoesNotContain(two.Log, x => x.Text.Contains("bonuses end"));
    }

    [GameDataFact]
    public void A_save_task_stops_paying_after_its_remaining_kills()
    {
        var data = TestEnv.Data;
        var (probe, _) = Run(true, null, null, 1);
        // The same enemy as Run picks, on Kuren's task with 5 kills left; Allevia has it too, without end.
        string enemyId = data.OfType("Enemy").Where(e => !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0))
            .MinBy(e => CombatModel.Compute(data, CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet())).MaxHitpoints)!.Id;
        var targets = new Dictionary<string, IReadOnlyList<string>> { [enemyId] = ["MelvorBase:Kuren", "MelvorBase:Allevia"] };
        var (t, _) = Run(false, targets, new Dictionary<string, int> { ["MelvorBase:Kuren"] = 5 }, 20);
        Assert.True(probe.Kills >= 1);
        Assert.Equal(5 + t.Kills, t.SlayerTaskKills);
    }

    [SaveFact]
    public void Live_save_slayer_tasks_are_consistent()
    {
        var save = Melvor.Core.Saves.SaveFile.Load(TestEnv.NewestSave!);
        var tasks = Melvor.Core.Saves.SlayerReader.ReadSlayerTasks(save);
        var masters = TestEnv.Data.OfType("SlayerMaster").Select(m => m.Id).ToHashSet();
        Assert.NotEmpty(tasks);
        foreach (var t in tasks)
        {
            Assert.Contains(t.MasterId, masters);
            if (t.EnemyId is not null) Assert.NotNull(TestEnv.Data.Get("Enemy", t.EnemyId));
            Assert.InRange(t.Progress, 0, Math.Max(t.Length, t.Progress));
        }
    }
}

public class OptimizerEffectItemTests
{
    [GameDataFact]
    public void Desert_hat_counts_where_the_desert_passive_applies_desert_heat()
    {
        var data = TestEnv.Data;
        var area = data.Get("CombatArea", "MelvorBase:DesertPlains")!;
        var enemy = data.Get("Enemy", "MelvorBase:SandScorpion")!;
        var refs = CombatOptimizer.FightReferences(data, [enemy], area, []);
        Assert.Contains("MelvorBase:DesertHeat", refs);
        Assert.DoesNotContain("MelvorBase:DesertHeat", CombatOptimizer.FightReferences(data, [enemy], null, []));

        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var input = new OptimizerInput(data, levels, new ModifierSet(), enemy, area,
            [new OptimizerSlot(CombatOptimizer.ToolbeltPrefix + "MelvorBase:CombatUtility1", "MelvorBase:CombatUtility", ["MelvorBase:DesertHat"])],
            new Dictionary<string, string?> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, new Dictionary<string, string>(),
            "MelvorBase:Slash", null, null, []);
        var best = CombatOptimizer.Find(input).Best;
        Assert.NotEmpty(best);
        // The screening formulas can't see the effect, so only the simulated variant finds it: it must be the best.
        Assert.Equal("MelvorBase:DesertHat", best[0].Toolbelt.GetValueOrDefault("MelvorBase:CombatUtility1"));
        var without = best.FirstOrDefault(c => !c.Toolbelt.ContainsKey("MelvorBase:CombatUtility1"));
        if (without is not null) Assert.True(best[0].Run.KillsPerHour > without.Run.KillsPerHour);
    }
    [GameDataFact]
    public void In_a_dark_area_the_search_gathers_enough_light_to_hit_and_never_offers_a_loadout_that_cannot_kill()
    {
        // Dreary Barrens: 76 darkness; accuracy and evasion lose 5 % per point past light, all of it from 20 on. The light here
        // (lantern 42, ring 10, jar 10) only helps together: 62 leaves 14 (−70 %); anything less leaves the player blind.
        // One ring slot: Ring Slot 2 needs Crafting 150, above the level cap (the app pins locked slots empty). Gear after
        // a player's real 0.11.9 magic loadout that kills the Elder Vampire here.
        var data = TestEnv.Data;
        var area = data.Get("CombatArea", "MelvorBase:DrearyBarrens")!;
        Assert.Equal(76, (int)ActionCtx.Num(area.Json, "Darkness"));
        var enemy = data.Get("Enemy", "MelvorBase:ElderVampire")!;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var input = new OptimizerInput(data, levels, new ModifierSet(), enemy, area,
            [
                new OptimizerSlot("MelvorBase:Offhand", "MelvorBase:Offhand", ["MelvorBase:RuneDefender", "MelvorBase:RuneLanternLit"]),
                new OptimizerSlot("MelvorBase:RingSlot1", "MelvorBase:Ring", ["MelvorBase:GlowstoneRing"]),
                new OptimizerSlot(CombatOptimizer.ToolbeltPrefix + "MelvorBase:CombatUtility1", "MelvorBase:CombatUtility", ["MelvorBase:GhostlyButterflyinaJar"]),
            ],
            new Dictionary<string, string?>
            {
                ["MelvorBase:Weapon"] = "MelvorBase:PhantasmWand", ["MelvorBase:Helmet"] = "MelvorBase:PumpkinHead",
                ["MelvorBase:Torso"] = "MelvorBase:BeastslayerBodyII", ["MelvorBase:Legs"] = "MelvorBase:BeastslayerBottomsII",
                ["MelvorBase:Gloves"] = "MelvorBase:BattlemageMitts", ["MelvorBase:Boots"] = "MelvorBase:StripedFurBoots",
                ["MelvorBase:Cape"] = "MelvorBase:AstralCloak", ["MelvorBase:Amulet"] = "MelvorBase:EliteAmuletOfMagic",
            },
            new Dictionary<string, string> { ["MelvorBase:Offhand"] = "MelvorBase:RuneDefender" },
            "MelvorBase:Offensive", null, "MelvorBase:ApplePancake", ["MelvorBase:WaterCrush"]);
        var res = CombatOptimizer.Find(input);
        var best = res.Best;
        Assert.True(best.Count > 0, $"screen best {res.ScreenBest:0.##}/h, {res.Screened} screened, {res.Simulated} simulated; {string.Join(" ", res.Notes)}");
        Assert.All(best, c => Assert.True(c.Run.KillsPerHour > 0, "a loadout that never wins a fight was offered"));
        var top = best[0];
        Assert.Equal("MelvorBase:RuneLanternLit", top.Equipment.GetValueOrDefault("MelvorBase:Offhand"));
        Assert.Equal("MelvorBase:GlowstoneRing", top.Equipment.GetValueOrDefault("MelvorBase:RingSlot1"));
        Assert.Equal("MelvorBase:GhostlyButterflyinaJar", top.Toolbelt.GetValueOrDefault("MelvorBase:CombatUtility1"));
    }
}
