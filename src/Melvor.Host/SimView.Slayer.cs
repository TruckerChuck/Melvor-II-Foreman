using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>"Find loadouts" for one Slayer master: the combat setup (food, levels) to search with; items you own, locked slots kept empty.</summary>
public sealed record SlayerMasterRequest(string Master, CombatRequest? Combat);

/// <summary>
/// One enemy a master can give: its area, Locked (why you can't fight it now: area or enemy requirements; the game still
/// gives it), and for a loadout its share of the mix: kills per hour, the most one enemy hit can deal, deaths per hour.
/// </summary>
public sealed record SlayerEnemyDto(ObjectRefDto Enemy, string? Area, int CombatLevel, string? Locked,
    double KillsPerHour = 0, int MaxHit = 0, double DeathsPerHour = 0, double DamageTakenPerHour = 0);

/// <summary>
/// The best loadout of one group (Style "MelvorBase:Melee"/"Ranged"/"Magic", prayers allowed or not, consumable toolbelt
/// items in the utility slots allowed or not; never a potion: the potion slot stays empty) for a master's whole task mix, ranked by Slayer XP per hour. Rates are the long-run average over
/// the master's tasks (one kill of each enemy in turn). XpBySkill includes Prayer XP; Gold: Gold Pieces dropped; Sell: what the
/// other drops sell for; SlayerCoins: task rewards. Used: ammo, runes and consumables per hour (When: "ammo", "rune",
/// "consumable"). MaxHit: the most a single enemy hit can deal (MaxHitEnemy). Best is null when nothing fights the mix (Note says why).
/// </summary>
public sealed record SlayerLoadoutDto(string Style, bool Prayers, bool Consumables, OptimizeCandidateDto? Best, string? Note,
    double SlayerXpPerHour, IReadOnlyDictionary<string, double> XpBySkill, double KillsPerHour, double GoldPerHour, double SellGpPerHour,
    double SlayerCoinsPerHour, ObjectRefDto? Food, double FoodPerHour, double DamageTakenPerHour, double PrayerPointsPerHour,
    IReadOnlyList<ItemRateDto> Used, double DeathsPerHour, int MaxHit, ObjectRefDto? MaxHitEnemy, IReadOnlyList<SlayerEnemyDto> Enemies);

/// <summary>A master you unlocked: the enemies it can give (blocked ones left out) and its 12 loadouts (filled as they finish).</summary>
public sealed record SlayerMasterDto(ObjectRefDto Master, int SlayerLevel, IReadOnlyList<SlayerEnemyDto> Enemies,
    IReadOnlyList<ObjectRefDto> Blocked, IReadOnlyList<SlayerLoadoutDto> Loadouts, bool Done);

/// <summary>One master's loadout search: Phase "starting", "searching", "done"; Done/Total: loadout searches (12).</summary>
public sealed record SlayerStatusDto(string JobId, string Phase, int Done, int Total, double ElapsedMs, SlayerMasterDto Master,
    bool Finished, string? Error);

internal sealed partial class SimView
{
    /// <summary>One search per master at a time (another master's search keeps running).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JobSlot<SlayerStatusDto>> _slayer = new(StringComparer.Ordinal);

    /// <summary>The 12 groups: style × prayers × consumable toolbelt items.</summary>
    private static readonly (string Style, bool Prayers, bool Consumables)[] SlayerGroups =
        (from style in new[] { "MelvorBase:Melee", "MelvorBase:Ranged", "MelvorBase:Magic" }
         from prayers in new[] { true, false }
         from consumables in new[] { true, false }
         select (style, prayers, consumables)).ToArray();

    /// <summary>
    /// The masters you unlocked (highest first) and the enemies each can give: every enemy of its areas but the ones
    /// you blocked (ActiveSlayerMaster.AvailableEnemies), each in the area it is listed in, flagged when you can't fight it now.
    /// </summary>
    private List<(SlayerMaster Master, List<(GameObject Enemy, GameObject Area, string? Locked)> Enemies, List<string> Blocked)> SlayerMix()
    {
        var state = State;
        var tasks = save?.Current?.ReadSlayerTasks() ?? [];
        var list = new List<(SlayerMaster, List<(GameObject, GameObject, string?)>, List<string>)>();
        foreach (var m in Masters.All)
        {
            if (state is not null && m.UnlockRequirements.ValueKind == JsonValueKind.Array && state.AllMet(m.UnlockRequirements) == false) continue;
            var blocked = tasks.Where(t => GameData.Qualify("MelvorBase", t.MasterId) == m.Id).SelectMany(t => t.BlockedEnemies)
                .Select(e => GameData.Qualify("MelvorBase", e)).ToHashSet(StringComparer.Ordinal);
            var enemiesOf = new List<(GameObject, GameObject, string?)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var areaId in m.Areas)
            {
                if (Data.Get("CombatArea", areaId) is not { } area || !area.Json.TryGetProperty("Enemies", out var es) || es.ValueKind != JsonValueKind.Array) continue;
                foreach (var id in es.EnumerateArray().Select(x => x.GetString()).OfType<string>())
                {
                    if (blocked.Contains(id) || !seen.Add(id) || Data.Get("Enemy", id) is not { } e || DemoLocked(e)) continue;
                    string? locked = !Unlocked(state, area) ? $"{area.DisplayName ?? area.Id} is locked"
                        : state is not null && e.Json.TryGetProperty("Requirements", out var rq) && rq.ValueKind == JsonValueKind.Array && state.AllMet(rq) == false
                            ? "its requirements aren't met" : null;
                    enemiesOf.Add((e, area, locked));
                }
            }
            if (enemiesOf.Count > 0) list.Add((m, enemiesOf, blocked.ToList()));
        }
        return list.OrderByDescending(x => x.Item1.RequiredSlayerLevel).ToList();
    }

    private static bool DemoLocked(GameObject enemy) =>
        enemy.Json.TryGetProperty("Requirements", out var rq) && rq.ValueKind == JsonValueKind.Array
        && rq.EnumerateArray().Any(r => ActionCtx.Str(r, "Type")?.Contains("DemoLocked", StringComparison.Ordinal) == true);

    /// <summary>The masters you unlocked (highest first) with the enemies each gives; no search.</summary>
    public IReadOnlyList<SlayerMasterDto> SlayerMastersList() => SlayerMix().Select(MasterDto).ToList();

    private SlayerMasterDto MasterDto((SlayerMaster Master, List<(GameObject Enemy, GameObject Area, string? Locked)> Enemies, List<string> Blocked) x) =>
        new(lk.Ref("SlayerMaster", x.Master.Id) with { Icon = x.Master.Icon }, x.Master.RequiredSlayerLevel,
            x.Enemies.Select(e => new SlayerEnemyDto(lk.Ref("Enemy", e.Enemy.Id) with { Icon = e.Enemy.Icon }, e.Area.DisplayName ?? e.Area.Id,
                enemies.CombatLevel(e.Enemy), e.Locked)).ToList(),
            x.Blocked.Select(b => lk.Ref("Enemy", b)).ToList(), [], false);

    /// <summary>Starts one master's search (its 12 groups; again for the same master restarts it).</summary>
    public SlayerStatusDto StartSlayerMaster(SlayerMasterRequest req)
    {
        string id = GameData.Qualify("MelvorBase", req.Master);
        var mix = SlayerMix().FirstOrDefault(x => x.Master.Id == id);
        if (mix.Master is null) throw new InvalidOperationException("That Slayer master isn't unlocked or has no enemy to give.");
        var (master, fights, _) = mix;
        var dto = MasterDto(mix);
        int total = SlayerGroups.Length;
        var slot = _slayer.GetOrAdd(id, _ => new JobSlot<SlayerStatusDto>());

        var job = slot.Start(new SlayerStatusDto("", "starting", 0, total, 0, dto, false, null), (job, cancel, report) =>
        {
            var found = new SlayerLoadoutDto?[total];
            int done = 0;
            var gate = new Lock();
            SlayerStatusDto Status(string phase, bool finished)
            {
                lock (gate)
                    return new(job.Id, phase, done, total, job.Clock.Elapsed.TotalMilliseconds,
                        dto with { Loadouts = Settled(found), Done = found.All(x => x is not null) }, finished, null);
            }
            report(Status("searching", false));
            // Build player pool and master's fight mix once and share across all 12 style × prayers × consumables groups.
            var basePins = LockedSlotPins();
            foreach (var (slotId, slotObj) in ToolbeltSlots(CombatFight.Entity))
                if (ActionCtx.Str(slotObj.Json, "FitsType") == PotionSlotType) basePins[CombatOptimizer.ToolbeltPrefix + slotId] = null;
            var baseOpt = new OptimizeRequest("", req.Combat, "owned", false, basePins, null, null, null,
                "search", "search", NonConsumableToolbelt: false);
            var ctx = PrepareOptimizer(baseOpt, fights[0].Enemy, fights[0].Area);
            var pool = PreparedOptimizerPool.Build(ctx.Input);
            var mixFights = fights.Select(f => new MixFight(f.Enemy, f.Area)).ToList();
            var preparedFight = PreparedFight.Build(Data, fights[0].Enemy, fights[0].Area, mixFights);
            var targets = fights.ToDictionary(f => f.Enemy.Id, _ => (IReadOnlyList<string>)[master.Id], StringComparer.Ordinal);
            var prayerKeys = ctx.Input.Slots.Where(s => s.SlotId.StartsWith(CombatOptimizer.PrayerPrefix, StringComparison.Ordinal))
                .Select(s => s.SlotId).ToList();
            int innerParallel = Math.Max(1, Environment.ProcessorCount / SlayerParallel);

            // A few searches at once: one alone doesn't keep the cores busy, and inner parallelism shares the core budget.
            Parallel.For(0, total, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = SlayerParallel }, gi =>
            {
                var l = SlayerLoadout(ctx, pool, preparedFight, targets, prayerKeys, fights, SlayerGroups[gi], innerParallel, cancel);
                lock (gate) { found[gi] = l; done++; }
                report(Status("searching", false));
            });
            return Status("done", true);
        });
        return SlayerMastersStatus(job.Id)!;
    }

    private const string PotionSlotType = "MelvorBase:CombatPotion";

    /// <summary>How many group searches run at once.</summary>
    private static int SlayerParallel => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>
    /// The groups found so far, in group order. Allowing consumables (or prayers) only widens the search, so a group never
    /// shows less than the one without them: when the narrower one's loadout came out ahead (simulation noise, or a
    /// search that settled elsewhere), it stands for both.
    /// </summary>
    private static List<SlayerLoadoutDto> Settled(SlayerLoadoutDto?[] found)
    {
        var list = found.ToArray();
        for (int i = 0; i < list.Length; i++)
        {
            if (list[i] is not { } wide) continue;
            foreach (int j in Enumerable.Range(0, list.Length))
            {
                if (j == i || list[j] is not { Best: not null } narrow || narrow.Style != wide.Style) continue;
                bool subset = (!narrow.Prayers || wide.Prayers) && (!narrow.Consumables || wide.Consumables);
                if (subset && Ranks(narrow) > Ranks(list[i]!))
                    list[i] = narrow with { Prayers = wide.Prayers, Consumables = wide.Consumables };
            }
        }
        return list.OfType<SlayerLoadoutDto>().ToList();
    }

    /// <summary>Slayer XP per hour, a loadout that dies or finds nothing last.</summary>
    private static double Ranks(SlayerLoadoutDto l) => l.Best is null ? double.MinValue : l.DeathsPerHour > 0 ? -1 / (1 + l.SlayerXpPerHour) : l.SlayerXpPerHour;

    public SlayerStatusDto? SlayerMastersStatus(string id)
    {
        if (_slayer.Values.Select(sl => sl.Get(id)).FirstOrDefault(j => j is not null) is not { } job) return null;
        var s = job.Latest!;
        return s with { JobId = job.Id, ElapsedMs = job.Clock.Elapsed.TotalMilliseconds, Finished = job.Finished, Error = job.Error };
    }

    public bool CancelSlayerMasters(string id) => _slayer.Values.Any(sl => sl.Cancel(id));

    /// <summary>One group's best loadout for a master's task mix (always on task: every enemy is this master's task).</summary>
    private SlayerLoadoutDto SlayerLoadout(OptimizerContext ctx, PreparedOptimizerPool pool, PreparedFight preparedFight,
        Dictionary<string, IReadOnlyList<string>> targets, List<string> prayerKeys,
        List<(GameObject Enemy, GameObject Area, string? Locked)> fights,
        (string Style, bool Prayers, bool Consumables) g, int innerParallel, CancellationToken cancel)
    {
        var input = ctx.Input;
        var pins = new Dictionary<string, string?>(input.Pinned, StringComparer.Ordinal);
        if (!g.Prayers) foreach (var pk in prayerKeys) pins[pk] = null;
        var objective = new TrainingObjective([TrainingObjective.Slayer]);
        var opts = new OptimizerSearchOptions(pins, input.Start, Stance: null, Style: g.Style,
            SlayerTask: false, SlayerTargets: targets, Objective: objective, Simulate: true,
            StartStance: input.StartStance, StartSpell: input.StartSpell,
            FinalKills: 600, FinalTop: 4, ExcludeConsumableToolbelt: !g.Consumables, MaxParallelism: innerParallel);
        SlayerEnemyDto Plain((GameObject Enemy, GameObject Area, string? Locked) f) =>
            new(lk.Ref("Enemy", f.Enemy.Id) with { Icon = f.Enemy.Icon }, f.Area.DisplayName ?? f.Area.Id, enemies.CombatLevel(f.Enemy), f.Locked);
        SlayerLoadoutDto Empty(string note) => new(g.Style, g.Prayers, g.Consumables, null, note, 0, new Dictionary<string, double>(), 0, 0, 0, 0,
            null, 0, 0, 0, [], 0, 0, null, fights.Select(Plain).ToList());

        OptimizerResult result;
        try { result = CombatOptimizer.Find(pool, preparedFight, opts, cancel); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return Empty(e.Message); }
        if (result.Best.FirstOrDefault() is not { } best)
            return Empty(result.Notes.FirstOrDefault() ?? "No loadout of this kind fights every enemy this master gives.");

        // Each enemy's hardest single hit against this loadout (the formulas, worst case of its attacks).
        var l = new CombatLoadout(best.Equipment, best.Stance, best.Spell, best.Prayers, input.Food, false, targets);
        var mods = new ModifierSet();
        mods.AddEntries(input.BaseMods);
        PlayerModifiers.AddEquipment(Data, mods, best.Equipment.Values.ToHashSet());
        CombatOptimizer.AddToolbelt(Data, mods, best.Toolbelt.Values);
        var parts = best.Parts ?? [];
        var enemyRows = fights.Select(f =>
        {
            int maxHit = 0;
            try { maxHit = CombatFight.Fight(Data, f.Enemy, input.Levels, l, mods, f.Area, enemies.CombatLevel(f.Enemy), best.Imbuement).EnemyMaxHit; }
            catch (Exception) { }
            var run = parts.FirstOrDefault(p => p.Enemy.Id == f.Enemy.Id)?.Run;
            return Plain(f) with
            {
                MaxHit = maxHit, KillsPerHour = run?.KillsPerHour ?? 0, DeathsPerHour = run?.DeathsPerHour ?? 0,
                DamageTakenPerHour = run?.DamageTakenPerHour ?? 0,
            };
        }).ToList();
        var top = enemyRows.MaxBy(e => e.MaxHit);

        var r = best.Run;
        var xp = r.XpBySkill.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (r.PrayerXpPerHour > 0) xp[TrainingObjective.Prayer] = r.PrayerXpPerHour;
        double gold = r.DropsPerHour.GetValueOrDefault(MoneyView.GoldPieces);
        double sell = r.DropsPerHour.Where(kv => kv.Key != MoneyView.GoldPieces).Sum(kv => MoneyView.SellGp(Data, kv.Key) * kv.Value);
        var used = r.UsedPerHour.Where(kv => Data.Get("Item", kv.Key) is not null && kv.Value > 0)
            .Select(kv => new ItemRateDto(Item(kv.Key), kv.Value, 1, 1, UseKind(kv.Key))).OrderBy(x => x.When).ThenByDescending(x => x.PerHour).ToList();
        return new SlayerLoadoutDto(g.Style, g.Prayers, g.Consumables, CandidateDto(best, ctx), result.Notes.FirstOrDefault(n => n.Contains("dies")),
            objective.Of(r), xp, r.KillsPerHour, gold, sell, r.DropsPerHour.GetValueOrDefault(CombatEngine.SlayerCoins),
            r.Food is { } food ? Item(food) : null, r.FoodPerHour, r.DamageTakenPerHour, r.PrayerPointsPerHour, used, r.DeathsPerHour,
            top?.MaxHit ?? 0, top?.Enemy, enemyRows);
    }

    /// <summary>What a used-up item is: "ammo" (arrows, bolts…), "consumable" (toolbelt potions, lit lanterns) or "rune" (spell and imbuement costs).</summary>
    private string UseKind(string itemId)
    {
        if (Data.Get("Item", itemId) is not { } it || !it.Json.TryGetProperty("Capabilities", out var c) || c.ValueKind != JsonValueKind.Object) return "rune";
        if (c.TryGetProperty("MelvorBase:Equipment", out var eq)) return ActionCtx.Str(eq, "AmmoType") is not null ? "ammo" : "consumable";
        if (c.TryGetProperty("MelvorBase:Toolbelt", out _)) return "consumable";
        return "rune";
    }
}
