using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Combat setup to compute: gear (slot → item; null = the save's), stance, spell, prayers, food (null = the save's; "none").
/// SlayerTask: count every enemy as a slayer task (else only the save's current tasks are).
/// </summary>
public sealed record CombatRequest(Dictionary<string, string>? Equipment, string? Stance, string? Spell, List<string>? Prayers, string? Food,
    string? Imbuement = null, bool? SlayerTask = null);

/// <summary>A slayer master's current task on this enemy (from the save).</summary>
public sealed record SlayerTaskDto(ObjectRefDto Master, int Progress, int Length);

public sealed record CombatStatLineDto(string Name, string Value, string? Hint = null);

/// <summary>Effects and bonuses the worn gear gives (one group per item).</summary>
public sealed record GearEffectsDto(ObjectRefDto Item, IReadOnlyList<EffectLineDto> Lines);

public sealed record CombatChoiceDto(ObjectRefDto Item, string? Sub = null);

public sealed record CombatSetupDto(
    IReadOnlyDictionary<string, int> Levels, string? Stance, IReadOnlyList<ObjectRefDto> Stances, string? Spell, IReadOnlyList<CombatChoiceDto> Spells,
    IReadOnlyList<string> Prayers, IReadOnlyList<CombatChoiceDto> PrayerChoices, int PrayerSlots, string? Food, IReadOnlyList<CombatChoiceDto> Foods,
    string? Imbuement, IReadOnlyList<CombatChoiceDto> Imbuements, IReadOnlyList<CombatChoiceDto> AllStances);

/// <summary>A combat effect the player (or an enemy) can apply: what, when, how likely, from where.</summary>
public sealed record CombatEffectDto(string Text, string When, double Chance, bool OnSelf, IReadOnlyList<string> Sources, string? Icon);

public sealed record CombatEnemyRowDto(
    string Id, string Name, string? Icon, string? Area, int CombatLevel, int Hp, IReadOnlyDictionary<string, double?> Values, string? Risk,
    IReadOnlyList<ItemRateDto> Drops, IReadOnlyList<StatDto2> Breakdown, IReadOnlyList<string> EnemyAttacks,
    bool Simulated, IReadOnlyList<string> Notes, IReadOnlyList<ItemRateDto> Used, IReadOnlyList<string> EnemyEffects,
    IReadOnlyList<UnfoundDropDto>? Unfound = null, IReadOnlyList<SlayerTaskDto>? SlayerTasks = null,
    IReadOnlyDictionary<string, double>? XpBySkill = null);

public sealed record CombatDto(
    CombatSetupDto Setup, IReadOnlyList<CombatStatLineDto> Offence, IReadOnlyList<CombatStatLineDto> Defence, IReadOnlyList<GearEffectsDto> Effects,
    IReadOnlyList<CombatEffectDto> PlayerEffects, IReadOnlyList<string> PlayerAttacks,
    SurvivalDto? Survival, IReadOnlyList<CalcColumnDto> Columns, IReadOnlyList<CombatEnemyRowDto> Enemies, IReadOnlyList<string> NotModelled, double ComputeMs);

/// <summary>Combat calculator for the Combat sim's All enemies table: the player's stats for a loadout and a fight against every enemy.</summary>
internal sealed class CombatView(Lookups lk, EnemyView enemies, SaveWatcher? save)
{
    private GameData Data => lk.Data;

    private static readonly string[] NotModelled =
    [
        "bonuses with conditions on the fight's state (HP thresholds…)",
        "dungeon waves and dungeon-only effects (each enemy is fought on its own, in its first area)",
        "the death penalty (the run just restarts)",
    ];

    /// <summary>Kills (or simulated hours) per enemy for the rates: seeded runs, so the same setup gives the same numbers.</summary>
    private const int SimKills = 300;
    private const double SimHours = 10;

    internal Dictionary<string, int> Levels()
    {
        var xp = save?.Current?.ReadExperience() ?? new Dictionary<string, double>();
        return Data.OfType("CombatLevel").ToDictionary(l => l.Id, l =>
        {
            string? entity = l.Json.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null;
            return entity is not null && xp.TryGetValue(entity, out var v) ? ExperienceTable.LevelFromXp(v) : 99;
        }, StringComparer.Ordinal);
    }

    /// <summary>A combat request resolved against the save: levels, the loadout, modifiers with and without food.</summary>
    internal sealed record Resolved(Dictionary<string, int> Levels, CombatLoadout Loadout, IReadOnlyList<string> StanceIds,
        ModifierSet Mods, ModifierSet WithoutFood, string? Food, string? SavedFood, string? Imbuement)
    {
        /// <summary>The combat toolbelt (slot → item) the modifiers were built with: its potions are spent per turn.</summary>
        public IReadOnlyDictionary<string, string> Toolbelt { get; init; } = new Dictionary<string, string>();

        /// <summary>The save's current slayer tasks by enemy (the loadout's <see cref="CombatLoadout.SlayerTargets"/>).</summary>
        public IReadOnlyDictionary<string, List<SlayerTask>> SlayerTasks { get; init; } = new Dictionary<string, List<SlayerTask>>();
    }

    private (SaveFile? Save, string? Style) styleCache;

    /// <summary>
    /// The combat style the save fights with ("Melee", "Ranged" or "Magic"): the equipped weapon's type and the stance
    /// selected for it, as <see cref="Resolve"/> picks them. Null without a save. Cached per save read (status polls it).
    /// </summary>
    internal string? CurrentStyle()
    {
        var current = save?.Current;
        if (current is null) return null;
        var cached = styleCache;
        if (ReferenceEquals(cached.Save, current)) return cached.Style;
        var gear = current.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied)
            .ToDictionary(s => s.SlotId, s => s.ItemId!) ?? new Dictionary<string, string>();
        var probe = new CombatLoadout(gear, null, null, [], null);
        var stanceIds = CombatFight.Stances(Data, probe);
        var weaponTypes = Data.OfType("WeaponType").Select(o => o.Id).ToHashSet();
        var allStances = Data.OfType("AttackStance").Select(o => o.Id).ToHashSet();
        var savedStances = current.ReadSelectedStances(weaponTypes, allStances);
        string? wt = CombatFight.WeaponType(Data, probe)?.Id;
        string stance = wt is not null && savedStances.TryGetValue(wt, out var saved) && stanceIds.Contains(saved) ? saved : stanceIds[0];
        string? styleId = Data.Get("AttackStance", stance) is { } st ? ActionCtx.Str(st.Json, "CombatStyle") : null;
        string? style = styleId is null ? null : styleId[(styleId.IndexOf(':') + 1)..];
        styleCache = (current, style);
        return style;
    }

    /// <summary>
    /// The save's gear in a stance: as it is when the weapon you have on allows it, else with the strongest melee weapon you
    /// own that does. Null when none does (other styles need ammo or a spell too, so those aren't tried).
    /// </summary>
    internal CombatRequest? InStance(string stance, IEnumerable<string> owned, Func<string, bool> canEquip)
    {
        const string slot = "MelvorBase:Weapon";
        var gear = save?.Current?.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied).ToDictionary(s => s.SlotId, s => s.ItemId!) ?? [];
        bool Allows(Dictionary<string, string> g) => CombatFight.Stances(Data, new CombatLoadout(g, null, null, [], null)).Contains(stance);
        if (Allows(gear)) return new CombatRequest(null, stance, null, null, null);
        if (Data.Get("AttackStance", stance) is not { } st || ActionCtx.Str(st.Json, "CombatStyle") != "MelvorBase:Melee") return null;
        Dictionary<string, string>? best = null;
        double strongest = 0;
        foreach (string id in owned)
        {
            if (Data.Get("Item", id) is not { } item || !item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object
                || !caps.TryGetProperty("MelvorBase:Equipment", out var eq) || eq.ValueKind != JsonValueKind.Object || ActionCtx.Str(eq, "Type") != slot) continue;
            var with = new Dictionary<string, string>(gear) { [slot] = id };
            if (eq.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array)
                foreach (var s in o.EnumerateArray()) with.Remove(s.GetString() ?? "");
            if (!Allows(with) || !eq.TryGetProperty("Stats", out var stats) || !stats.TryGetProperty("PowerRatings", out var p) || p.ValueKind != JsonValueKind.Array) continue;
            double interval = stats.TryGetProperty("Stats", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(x => ActionCtx.Str(x, "Stat") == "MelvorBase:AttackInterval").Sum(x => ActionCtx.Num(x, "Value")) : 0;
            double power = p.EnumerateArray().Sum(x => ActionCtx.Num(x, "Value")) / Math.Max(1000, interval);
            if (power > strongest && canEquip(id)) (best, strongest) = (with, power);
        }
        return best is null ? null : new CombatRequest(best, stance, null, null, null);
    }

    internal Resolved Resolve(CombatRequest req, IReadOnlyDictionary<string, string?>? combatToolbelt = null)
    {
        var current = save?.Current;
        var levels = Levels();
        var gear = req.Equipment ?? current?.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied)
            .ToDictionary(s => s.SlotId, s => s.ItemId!) ?? new Dictionary<string, string>();
        var weaponTypes = Data.OfType("WeaponType").Select(o => o.Id).ToHashSet();
        var allStances = Data.OfType("AttackStance").Select(o => o.Id).ToHashSet();
        var savedStances = current?.ReadSelectedStances(weaponTypes, allStances) ?? new Dictionary<string, string>();
        var savedSpell = current?.ReadSelectedSpell().Spell;
        // Without prayer points a chosen prayer does nothing (an empty wallet is one the save can't tell).
        bool noPoints = current?.ReadWallet() is { Count: > 0 } wallet && wallet.GetValueOrDefault("MelvorBase:PrayerPoints") <= 0;
        var savedPrayers = noPoints ? [] : current?.ReadSelectedPrayers().Values.ToList() ?? [];
        string? savedFood = current?.ReadSelectedFood(CombatFight.Entity);
        string? food = req.Food switch { null or "" => savedFood, "none" => null, var f => f };

        var probe = new CombatLoadout(gear, null, req.Spell ?? savedSpell, req.Prayers ?? savedPrayers, food);
        var stanceIds = CombatFight.Stances(Data, probe);
        string? wt = CombatFight.WeaponType(Data, probe)?.Id;
        string stance = req.Stance is { } s && stanceIds.Contains(s) ? s
            : wt is not null && savedStances.TryGetValue(wt, out var saved) && stanceIds.Contains(saved) ? saved : stanceIds[0];
        var slayerTasks = current?.ReadSlayerTasks().SlayerTaskEnemies() ?? new Dictionary<string, List<SlayerTask>>();
        var loadout = probe with
        {
            StanceId = stance, SlayerTask = req.SlayerTask == true,
            SlayerTargets = slayerTasks.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value.Select(t => t.MasterId).ToList(), StringComparer.Ordinal),
        };
        string? savedImbuement = current?.ReadSelectedSpell().Imbuement;
        string? imbuement = req.Imbuement switch { null or "" => savedImbuement, "none" => null, var i => i };

        var tbOver = combatToolbelt is null ? null : new Dictionary<string, IReadOnlyDictionary<string, string?>> { [CombatFight.Entity] = combatToolbelt };
        var withoutFood = PlayerModifiers.Build(Data, current, tbOver, gear);
        var mods = SkillFood.With(withoutFood, food is null ? null : Data.Get("Item", food), CombatFight.Entity);
        var toolbelt = PlayerModifiers.ApplyOverride(current?.ReadToolbelts() ?? [], tbOver).GetValueOrDefault(CombatFight.Entity)?
            .ToDictionary(kv => kv.Key, kv => kv.Value.Item, StringComparer.Ordinal) ?? new Dictionary<string, string>();
        return new Resolved(levels, loadout, stanceIds, mods, withoutFood, food, savedFood, imbuement) { Toolbelt = toolbelt, SlayerTasks = slayerTasks };
    }

    /// <summary>Just the fighting setup (stances, spells, prayers, food, imbuement choices) for a request.</summary>
    public CombatSetupDto SetupFor(CombatRequest req)
    {
        var r = Resolve(req);
        return Setup(r.Levels, r.Loadout, r.StanceIds, r.SavedFood, r.Imbuement);
    }

    private readonly JobSlot<JobStatusDto<CombatDto>> _all = new();

    /// <summary>The fight against every enemy as a background job (one at a time; a new one cancels the running one).</summary>
    public JobStatusDto<CombatDto> StartAll(CombatRequest req)
    {
        // Keyed by what the fights depend on: a save re-read that changes none of it joins the running job instead of
        // restarting it (a full run can take longer than the game takes to rewrite the save, so it would never finish).
        string key = Signature(req, Resolve(req), save?.Current is null ? null : save.Found.Count);
        var job = _all.Start(new JobStatusDto<CombatDto>("", "starting", 0, 0, 0, 0, false, null, null), (job, cancel, report) =>
        {
            var r = Compute(req, cancel, (done, total) =>
                report(new JobStatusDto<CombatDto>(job.Id, "fighting", done, total, total == 0 ? 0 : (double)done / total, 0, false, null, null)));
            return new JobStatusDto<CombatDto>(job.Id, "done", r.Enemies.Count, r.Enemies.Count, 1, 0, true, null, r);
        }, key);
        return AllStatus(job.Id)!;
    }

    public JobStatusDto<CombatDto>? AllStatus(string id) => _all.Get(id) is { } job ? job.Status() : null;

    public bool CancelAll(string id) => _all.Cancel(id);

    /// <summary>
    /// The player's stats and one tick-by-tick fight per enemy. <paramref name="progress"/> gets (fights done, total)
    /// as they finish (from worker threads); <paramref name="cancel"/> stops between fights.
    /// </summary>
    /// <param name="rough">A fifth of the kills per enemy: for how long something takes, not for what a table shows.</param>
    public CombatDto Compute(CombatRequest req, CancellationToken cancel = default, Action<int, int>? progress = null, bool rough = false)
    {
        var clock = Stopwatch.StartNew();
        var resolved = Resolve(req);
        var (levels, loadout, stanceIds, mods, withoutFood, food, savedFood, imbuement) = resolved;
        string stance = loadout.StanceId!;
        var gear = loadout.Equipment;
        var combatFood = food is null ? null : new CombatFood(food, null, withoutFood);

        var (plain, player, survival) = PlayerStats(resolved);

        // Save re-reads (every few seconds while playing) rarely change anything combat uses: reuse the last result then.
        string signature = Signature(req, resolved, save?.Current is null ? null : save.Found.Count);
        lock (_cacheLock)
            if (_lastSignature == signature && _last is not null)
                return _last with { Enemies = WithTaskProgress(_last.Enemies, resolved.SlayerTasks), ComputeMs = clock.Elapsed.TotalMilliseconds };

        var defs = CombatDefs.Of(Data);
        var enemyList = Data.OfType("Enemy").ToList();
        var rows = new CombatEnemyRowDto?[enemyList.Count];
        var areas = enemyList.Select(e => lk.Locations.AreasOf(e.Id).FirstOrDefault()).ToList();
        var cl = enemyList.Select(enemies.CombatLevel).ToList();
        var results = new FightResult?[enemyList.Count];
        // The fights run in parallel (game data is read-only); text lookups below are not thread-safe.
        int done = 0;
        progress?.Invoke(0, enemyList.Count);
        // At most one worker per core: long fights would otherwise make the thread pool add threads, each with its own fight's memory.
        Parallel.For(0, enemyList.Count, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            try
            {
                var exact = CombatFight.Fight(Data, enemyList[i], levels, loadout, mods, areas[i], cl[i], imbuement);
                results[i] = CombatFight.Simulate(exact, new CombatSetupInput(Data, levels, loadout, mods, enemyList[i], areas[i], combatFood, imbuement,
                    Toolbelt: resolved.Toolbelt), rough ? SimKills / 5 : SimKills, rough ? SimHours / 5 : SimHours, cancel: cancel);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception) { }
            progress?.Invoke(Interlocked.Increment(ref done), enemyList.Count);
        });
        for (int i = 0; i < enemyList.Count; i++)
            if (results[i] is { } r) rows[i] = Row(defs, enemyList[i], areas[i], r, survival, food, resolved.SlayerTasks);

        // The player's combat effects from every source (gear, prayers, imbuement, astrology, set bonuses…).
        var playerEffects = defs.Appliers(plain).Where(a => a.OnPlayer).Select(a => new CombatEffectDto(
            CombatDefs.Describe(a.Effect), a.Trigger.Text, Math.Min(1, a.Chance), !a.ToTarget,
            a.Sources.Select(src => $"{src.Kind}: {src.Name}").ToList(), a.Effect.Def.Icon)).ToList();
        var attackTable = new CombatEngine(new CombatSetupInput(Data, levels, loadout, mods, enemyList[0], null, null, imbuement), 1).PlayerAttackTable;
        var playerAttacks = attackTable.Count == 1 && attackTable[0].Attack.Id == "MelvorBase:Normal" ? [] : attackTable.Select(x => AttackLine(x.Attack, x.Chance)).ToList();

        var dto = new CombatDto(Setup(levels, loadout, stanceIds, savedFood, imbuement), Offence(player), Defence(player), GearEffects(gear),
            playerEffects, playerAttacks,
            new SurvivalDto(survival.MaxHp, survival.Threshold, survival.AutoEatHp, food is null ? null : lk.Ref("Item", food)),
            [
                Col("hit", "Hit chance", "percent", true), Col("dmg", "Dmg / hit", "number"), Col("kill", "Kill time", "seconds", true),
                Col("kills", "Kills / h", "number", true), Col("xp", "XP / h", "number", true, true), Col("gp", "GP / h", "number", true),
                Col("enemyHit", "Enemy hit", "percent", true), Col("maxhit", "Enemy max hit", "int", true), Col("taken", "Damage taken / h", "number", true),
                Col("food", food is null ? "Food / h" : $"{lk.Ref("Item", food).Name} / h", "number", true), Col("prayer", "Prayer pts / h", "number"),
                Col("deaths", "Deaths / h", "number", true),
            ],
            rows.OfType<CombatEnemyRowDto>().ToList(), NotModelled, clock.Elapsed.TotalMilliseconds);
        if (!rough) lock (_cacheLock) { _lastSignature = signature; _last = dto; }
        return dto;
    }

    /// <summary>
    /// Player stats without an enemy (no triangle, no darkness), with prayers, and the auto-eat
    /// survival info: the combat food component's threshold on the combat max HP (which has modifiers).
    /// </summary>
    private (ModifierSet Plain, CombatantStats Player, SurvivalInfo Survival) PlayerStats(Resolved r)
    {
        var plain = CombatFight.FightModifiers(Data, r.Mods, r.Loadout, null, null, r.Imbuement);
        var player = CombatModel.Compute(Data, CombatFight.PlayerSetup(Data, r.Levels, r.Loadout, plain, 0));
        double threshold = SurvivalInfo.For(plain, CombatFight.Entity, 1, r.Food).Threshold;
        var survival = new SurvivalInfo(player.MaxHitpoints, threshold,
            (int)Math.Round(threshold * player.MaxHitpoints, MidpointRounding.ToEven) + 1, r.Food);
        return (plain, player, survival);
    }

    /// <summary>Everything a fight depends on, for reusing the last result across save re-reads.</summary>
    internal static string Signature(CombatRequest req, Resolved r, int? foundCount) =>
        string.Join("|", JsonSerializer.Serialize(req), JsonSerializer.Serialize(r.Levels), r.Food, r.Imbuement, r.Loadout.StanceId, r.Loadout.SpellId,
            // Most gear only has stats and gives no bonus, so the bonuses below don't tell an iron sword from an adamant one.
            string.Join(";", r.Loadout.Equipment.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")), string.Join(",", r.Loadout.Prayers),
            string.Join(";", r.Mods.Entries.Select(e => $"{e.Source.Kind}:{e.Source.Name}:{e.Name}:{e.Value}")),
            string.Join(";", r.Mods.CombatEffects.Select(e => $"{e.Source.Name}:{e.Key}:{e.Chance}")),
            string.Join(";", r.Toolbelt.Select(kv => $"{kv.Key}={kv.Value}")),
            // The task itself, not its kill count: the fights only use which enemy each master's task is (the count, shown on
            // the rows, moves on every kill and is refreshed on a cached result by WithTaskProgress).
            string.Join(";", r.SlayerTasks.SelectMany(kv => kv.Value).Select(t => $"{t.MasterId}={t.EnemyId}:{t.Length}:{t.Progress >= t.Length}")),
            // Found items only grow: their count changes when a new one is found (the rows' unfound loot).
            foundCount?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-");

    /// <summary>The All enemies row for one fought enemy (rates, drops, used items, breakdowns).</summary>
    private CombatEnemyRowDto Row(CombatDefs defs, GameObject enemy, GameObject? area, FightResult r, SurvivalInfo survival, string? food,
        IReadOnlyDictionary<string, List<SlayerTask>> slayerTasks)
    {
        var risk = survival.Risk(r.EnemyMaxHit, r.EnemyHitChance > 0);
        var enemyEffects = new List<string>();
        foreach (var pid in enemy.Json.TryGetProperty("Passives", out var ps) && ps.ValueKind == JsonValueKind.Array ? ps.EnumerateArray().Select(x => x.GetString()).OfType<string>() : [])
            if (Data.Get("CombatPassive", pid) is { } passive && passive.Json.TryGetProperty("Modifiers", out var pm))
            {
                var lines = lk.Lines(pm).Select(l => l.Text).ToList();
                enemyEffects.Add($"{passive.DisplayName}: {string.Join("; ", lines)}");
            }
        return new CombatEnemyRowDto(enemy.Id, r.Name, r.Icon, area?.DisplayName, r.CombatLevel, r.EnemyHp,
            Finite(new Dictionary<string, double?>
            {
                ["hit"] = r.HitChance, ["dmg"] = r.DamagePerHit, ["kill"] = double.IsFinite(r.KillSeconds) ? r.KillSeconds * 1000 : null,
                ["kills"] = r.KillsPerHour, ["xp"] = r.XpPerHour, ["enemyHit"] = r.EnemyHitChance, ["maxhit"] = r.EnemyMaxHit,
                ["taken"] = r.DamageTakenPerHour, ["food"] = food is null ? null : r.FoodPerHour, ["prayer"] = r.PrayerPointsPerHour,
                ["deaths"] = r.DeathsPerHour,
                ["gp"] = r.Drops.Where(d => d.ItemId == "MelvorBase:GoldPieces").Sum(d => d.PerHour),
            }),
            risk switch { HitRisk.Safe => "safe", HitRisk.Careful => "careful", HitRisk.Deadly => "deadly", _ => null },
            r.Drops.Where(d => Data.Get("Item", d.ItemId) is not null && double.IsFinite(d.PerHour))
                .Select(d => new ItemRateDto(lk.Ref("Item", d.ItemId), d.PerHour, d.Chance, d.Quantity, d.When)).ToList(),
            [.. r.Breakdown.Select(StatDto), .. r.Player.Breakdown.Select(StatDto)],
            EnemyAttackLines(defs, enemy, r),
            r.Simulated, r.EffectNotes ?? [],
            (r.UsedPerHour ?? new Dictionary<string, double>()).Where(kv => Data.Get("Item", kv.Key) is not null)
                .Select(kv => new ItemRateDto(lk.Ref("Item", kv.Key), kv.Value, 1, 1, "used")).ToList(),
            enemyEffects,
            save?.Current is null ? null : enemies.UnfoundLoot(enemy.Id, save.Found),
            SlayerTaskDtos(slayerTasks, enemy.Id), r.XpBySkill);
    }

    /// <summary>Cached rows with the save's current slayer task kill counts.</summary>
    private List<CombatEnemyRowDto> WithTaskProgress(IReadOnlyList<CombatEnemyRowDto> rows, IReadOnlyDictionary<string, List<SlayerTask>> slayerTasks) =>
        rows.Select(row => row.SlayerTasks is null && !slayerTasks.ContainsKey(row.Id) ? row : row with { SlayerTasks = SlayerTaskDtos(slayerTasks, row.Id) }).ToList();

    /// <summary>The masters whose current task is this enemy (null: none).</summary>
    internal IReadOnlyList<SlayerTaskDto>? SlayerTaskDtos(IReadOnlyDictionary<string, List<SlayerTask>> slayerTasks, string enemyId) =>
        slayerTasks.TryGetValue(enemyId, out var ts)
            ? ts.Select(t => new SlayerTaskDto(lk.Ref("SlayerMaster", t.MasterId), t.Progress, t.Length)).ToList()
            : null;

    /// <summary>A combat food: HP one eaten item heals with the save's modifiers, the preservation chance, and Hp: what one item is worth (heal ÷ (1 − preservation)).</summary>
    internal sealed record CombatFoodValue(string ItemId, int Heal, double Preservation, double Hp);

    /// <summary>Every combat food with what one item is worth in combat (the save's modifiers, no gear changes); empty without a save.</summary>
    internal IReadOnlyList<CombatFoodValue> Foods()
    {
        ModifierSet mods;
        try { mods = Resolve(new CombatRequest(null, null, null, null, null)).WithoutFood; }
        catch (Exception) { return []; }
        var list = new List<CombatFoodValue>();
        foreach (var it in Data.OfType("Item"))
        {
            if (!it.Json.TryGetProperty("Capabilities", out var c) || c.ValueKind != JsonValueKind.Object
                || !c.TryGetProperty("MelvorBase:Food", out _)) continue;
            var (heal, _, pres) = SurvivalInfo.FoodStats(mods, CombatFight.Entity, it);
            if (heal > 0) list.Add(new CombatFoodValue(it.Id, heal, pres, heal / (1 - Math.Min(pres, 0.95))));
        }
        return list;
    }

    /// <summary>The fight the save is in right now: its row, XP per hour per skill (prayer included) and the food eaten.</summary>
    internal sealed record LiveFight(CombatEnemyRowDto Row, IReadOnlyDictionary<string, double> XpBySkill, string? Food, double FoodPerHour);

    /// <summary>
    /// The save's own loadout against one enemy, or in a dungeon (matched by display name, else by the enemy's icon): the same seeded
    /// simulation as the All enemies table, but only that enemy, so the Live tab stays fast. Cached on the
    /// same signature as <see cref="Compute"/> plus the enemy.
    /// </summary>
    public LiveFight? Live(string? enemyName, string? enemyIcon)
    {
        var enemy = Data.OfType("Enemy").FirstOrDefault(e => enemyName is not null && string.Equals(e.DisplayName?.Trim(), enemyName.Trim(), StringComparison.OrdinalIgnoreCase));
        // In a dungeon the save names the dungeon, not the enemy of the wave.
        var dungeon = enemy is not null ? null
            : Data.OfType("Dungeon").FirstOrDefault(d => enemyName is not null && string.Equals(d.DisplayName?.Trim(), enemyName.Trim(), StringComparison.OrdinalIgnoreCase));
        // An icon says which enemy only when it is its own: the game's "missing artwork" one stands for anything.
        if (enemy is null && dungeon is null && enemyIcon is not null && enemyIcon != ToolHost.MissingArtwork)
            enemy = Data.OfType("Enemy").Where(e => e.Icon == enemyIcon).Take(2).ToList() is [var only] ? only : null;
        if (enemy is null && dungeon is null) return null;

        var req = new CombatRequest(null, null, null, null, null);
        var resolved = Resolve(req);
        string signature = (dungeon ?? enemy)!.Id + "|" + Signature(req, resolved, save?.Current is null ? null : save.Found.Count);
        lock (_cacheLock)
            if (_liveSignature == signature)
                return _live is null ? null : _live with { Row = _live.Row with { SlayerTasks = SlayerTaskDtos(resolved.SlayerTasks, _live.Row.Id) } };

        var live = Try((dungeon ?? enemy)!, enemy is null ? null : lk.Locations.AreasOf(enemy.Id).FirstOrDefault(), resolved);
        lock (_cacheLock) { _liveSignature = signature; _live = live; }
        return live;
    }

    /// <summary>A fight against one enemy in an area, or runs of a dungeon, with this loadout. Null when it can't be worked out.</summary>
    internal LiveFight? Try(GameObject target, GameObject? area, Resolved resolved)
    {
        var (_, _, survival) = PlayerStats(resolved);
        var combatFood = resolved.Food is null ? null : new CombatFood(resolved.Food, null, resolved.WithoutFood);
        try
        {
            if (target.Type == "Dungeon") return LiveDungeon(target, resolved, survival, combatFood);
            var enemy = target;
            var exact = CombatFight.Fight(Data, enemy, resolved.Levels, resolved.Loadout, resolved.Mods, area, enemies.CombatLevel(enemy), resolved.Imbuement);
            var r = CombatFight.Simulate(exact, new CombatSetupInput(Data, resolved.Levels, resolved.Loadout, resolved.Mods, enemy, area, combatFood,
                resolved.Imbuement, Toolbelt: resolved.Toolbelt), SimKills, SimHours);
            var xp = new Dictionary<string, double>(r.XpBySkill, StringComparer.Ordinal);
            // Prayer XP is tallied apart from the combat XP total (it does not count towards "XP / h").
            if (r.PrayerXpPerHour > 0) xp["MelvorBase:Prayer"] = xp.GetValueOrDefault("MelvorBase:Prayer") + r.PrayerXpPerHour;
            return new LiveFight(Row(CombatDefs.Of(Data), enemy, area, r, survival, resolved.Food, resolved.SlayerTasks), xp, resolved.Food,
                double.IsFinite(r.FoodPerHour) ? r.FoodPerHour : 0);
        }
        catch (Exception) { return null; }
    }

    /// <summary>The HP a hit has to reach to get past the food (see <see cref="SurvivalInfo"/>).</summary>
    internal int EatsAt(Resolved resolved) => PlayerStats(resolved).Item3.AutoEatHp;

    private const int DungeonRuns = 100;

    /// <summary>
    /// Whole runs of a dungeon, wave after wave, as one row: "runs" next to "kills" per hour, the hardest hit of any wave (its
    /// risk is the dungeon's), and what finishing a run gives.
    /// </summary>
    private LiveFight? LiveDungeon(GameObject dungeon, Resolved r, SurvivalInfo survival, CombatFood? food)
    {
        var waves = dungeon.Json.TryGetProperty("Enemies", out var w) && w.ValueKind == JsonValueKind.Array
            ? w.EnumerateArray().SelectMany(x => x.TryGetProperty("Enemies", out var es) && es.ValueKind == JsonValueKind.Array ? es.EnumerateArray() : [])
                .Select(x => Data.Get("Enemy", ActionCtx.Str(x, "Enemy") ?? "")).OfType<GameObject>().DistinctBy(e => e.Id).ToList()
            : [];
        if (waves.Count == 0) return null;
        var fights = waves.Select(e => CombatFight.Fight(Data, e, r.Levels, r.Loadout, r.Mods, dungeon, enemies.CombatLevel(e), r.Imbuement)).ToList();
        var run = CombatFight.Summarize(new CombatSetupInput(Data, r.Levels, r.Loadout, r.Mods, waves[0], dungeon, food, r.Imbuement, Toolbelt: r.Toolbelt),
            DungeonRuns, SimHours);
        var risk = fights.Select(f => survival.Risk(f.EnemyMaxHit, f.EnemyHitChance > 0)).Append(run.DeathsPerHour > 0 ? HitRisk.Deadly : HitRisk.None).Max();
        double runs = run.DungeonsPerHour;
        var row = new CombatEnemyRowDto(dungeon.Id, dungeon.DisplayName ?? dungeon.Id, waves[^1].Icon, "Dungeon", waves.Max(enemies.CombatLevel), fights.Sum(f => f.EnemyHp),
            Finite(new Dictionary<string, double?>
            {
                ["runs"] = runs, ["kills"] = run.KillsPerHour, ["xp"] = run.XpPerHour, ["maxhit"] = fights.Max(f => f.EnemyMaxHit),
                ["taken"] = run.DamageTakenPerHour, ["food"] = food is null ? null : run.FoodPerHour, ["prayer"] = run.PrayerPointsPerHour,
                ["deaths"] = run.DeathsPerHour, ["gp"] = run.DropsPerHour.GetValueOrDefault("MelvorBase:GoldPieces"),
            }),
            risk switch { HitRisk.Safe => "safe", HitRisk.Careful => "careful", HitRisk.Deadly => "deadly", _ => null },
            run.DropsPerHour.Where(d => Data.Get("Item", d.Key) is not null)
                .Select(d => new ItemRateDto(lk.Ref("Item", d.Key), d.Value, runs > 0 ? Math.Min(1, d.Value / runs) : 0, 1, "per run")).ToList(),
            [], [], true, [],
            run.UsedPerHour.Where(u => Data.Get("Item", u.Key) is not null).Select(u => new ItemRateDto(lk.Ref("Item", u.Key), u.Value, 1, 1, "used")).ToList(), []);
        var xp = new Dictionary<string, double>(run.XpBySkill, StringComparer.Ordinal);
        if (run.PrayerXpPerHour > 0) xp["MelvorBase:Prayer"] = xp.GetValueOrDefault("MelvorBase:Prayer") + run.PrayerXpPerHour;
        return new LiveFight(row, xp, r.Food, double.IsFinite(run.FoodPerHour) ? run.FoodPerHour : 0);
    }

    private string? _liveSignature;
    private LiveFight? _live;

    private readonly Lock _cacheLock = new();
    private string? _lastSignature;
    private CombatDto? _last;

    private static string AttackLine(AttackDef a, double chance)
    {
        var parts = new List<string>();
        if (a.TotalHits > 1) parts.Add($"{a.TotalHits} hits");
        var dmg = a.Hits.SelectMany(h => h.Damage).Select(d => d.Text).Distinct().ToList();
        if (dmg.Count > 0 && !(dmg.Count == 1 && dmg[0] == "100% of a normal hit")) parts.Add(string.Join(" + ", dmg));
        if (!a.IsAvoidable) parts.Add("can't miss");
        foreach (var e in a.PreHit) parts.Add($"before hitting: {e.Chance:0.#%} {(e.ToTarget ? "" : "self ")}{CombatDefs.Describe(e.Effect)}");
        foreach (var e in a.OnHit) parts.Add($"on hit: {e.Chance:0.#%} {(e.ToTarget ? "" : "self ")}{CombatDefs.Describe(e.Effect)}");
        return $"{a.Name} ({chance:0.#%}){(parts.Count > 0 ? " — " + string.Join("; ", parts) : "")}";
    }

    private static List<string> EnemyAttackLines(CombatDefs defs, GameObject enemy, FightResult r) =>
        r.EnemyAttacks.Select(a => defs.Attack(a.Id) is { } ad ? AttackLine(ad, a.Chance) + $" — up to {a.MaxPerHit}" : a.Name).ToList();

    /// <summary>Infinite/NaN (e.g. a kill that never happens) → null: JSON can't carry them.</summary>
    private static Dictionary<string, double?> Finite(Dictionary<string, double?> values) =>
        values.ToDictionary(kv => kv.Key, kv => kv.Value is { } v && double.IsFinite(v) ? kv.Value : null);

    private static CalcColumnDto Col(string key, string label, string format, bool sortable = false, bool primary = false) => new(key, label, format, sortable, primary);

    private static StatDto2 StatDto(StatBreakdown s) => new(s.Name, double.IsFinite(s.Value) ? s.Value : 0, double.IsFinite(s.Value) ? s.Formula : s.Formula + " (never: no damage gets through)",
        s.Parts.Select(p => new ModifierPartDto(p.Stat, p.Total,
            p.Counted.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, null))
                .Concat(p.Skipped.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, e.Unevaluated))).ToList())).ToList());

    private CombatSetupDto Setup(Dictionary<string, int> levels, CombatLoadout l, IReadOnlyList<string> stanceIds, string? savedFood, string? imbuement)
    {
        var bank = save?.Current is null ? null : save.Bank;
        string Owned(string id) => bank is null ? "" : $"{bank.GetValueOrDefault(id):N0} in bank";
        var spells = Data.OfType("MagicSpell").Select(sp => new CombatChoiceDto(lk.Ref("MagicSpell", sp.Id) with { Icon = sp.Icon },
            sp.Json.TryGetProperty("Stats", out var st) && st.TryGetProperty("Stats", out var ss)
                ? string.Join(", ", ss.EnumerateArray().Select(x => $"{lk.NameOf("CombatStat", ActionCtx.Str(x, "Stat") ?? "")} {ActionCtx.Num(x, "Value")}")) : null)).ToList();
        var prayers = Data.OfType("Prayer").Select(p => new CombatChoiceDto(lk.Ref("Prayer", p.Id) with { Icon = p.Icon },
            p.Json.TryGetProperty("Cost", out var c) ? $"{ActionCtx.Num(c, "Quantity")} pts per {(CombatFight.PrayerOnPlayerTurn(p) ? "attack of yours" : "enemy attack")}" : null)).ToList();
        var imbuements = Data.OfType("Imbuement").Select(im => new CombatChoiceDto(lk.Ref("Imbuement", im.Id) with { Icon = im.Icon },
            string.Join(" · ", new[]
            {
                lk.NameOf("Element", ActionCtx.Str(im.Json, "Element") ?? ""),
                im.Json.TryGetProperty("RuneCosts", out var rc) && rc.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", rc.EnumerateArray().Select(x => $"{ActionCtx.Num(x, "Quantity")} {lk.NameOf("Item", ActionCtx.Str(x, "Item") ?? "")}")) + " per turn" : "",
            }.Where(x => x.Length > 0)))).ToList();
        var foods = Data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Food", out _))
            .Select(i => (Item: i, Have: bank?.GetValueOrDefault(i.Id) ?? 0, Heal: i.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Food").TryGetProperty("BaseHealing", out var h) ? h.GetDouble() : 0))
            .OrderByDescending(x => x.Have > 0).ThenByDescending(x => x.Heal)
            .Select(x => new CombatChoiceDto(lk.Ref("Item", x.Item.Id), $"heals {x.Heal:0} · {Owned(x.Item.Id)}{(SkillFood.AffectsSkill(x.Item, CombatFight.Entity) ? " · has a combat bonus" : "")}")).ToList();
        int slots = Data.Get(GameData.EntityConfigType, CombatFight.Entity) is { } cfg && cfg.Json.TryGetProperty("PrayerSlots", out var ps) ? ps.GetArrayLength() : 2;
        return new CombatSetupDto(levels, l.StanceId, stanceIds.Select(s => lk.Ref("AttackStance", s) with { Icon = Data.Get("AttackStance", s)?.Icon }).ToList(),
            l.SpellId, spells, l.Prayers, prayers, slots, l.FoodId, foods, imbuement, imbuements,
            // Every stance with its style id as Sub (for the loadout finder's stance choice).
            Data.OfType("AttackStance").Select(st => new CombatChoiceDto(lk.Ref("AttackStance", st.Id) with { Icon = st.Icon }, ActionCtx.Str(st.Json, "CombatStyle"))).ToList());
    }

    private string StatName(string id) => lk.NameOf("CombatStat", id);

    private IReadOnlyList<CombatStatLineDto> Offence(CombatantStats p)
    {
        string style = lk.NameOf("CombatStyle", p.StyleId);
        var list = new List<CombatStatLineDto>
        {
            new("Style · stance", $"{style} · {lk.NameOf("AttackStance", p.Setup.StanceId)}"),
            new("Accuracy rating", $"{p.AccuracyRating:N0}"),
            new("Max hit", $"{p.MaxHit:N0}", $"min hit {p.MinHit:N0}"),
            new("Attack interval", $"{p.AttackInterval / 1000:0.###} s"),
            new("Power rating", string.Join(", ", p.Power.Select(kv => $"{kv.Value:N0}"))),
        };
        if (p.CritChance > 0) list.Add(new("Critical hit", $"{p.CritChance:P1}", $"× {p.CritMultiplier:0.##} damage"));
        if (p.Lifesteal > 0) list.Add(new("Lifesteal", $"{p.Lifesteal:P1}"));
        if (p.PercentDamageDealt != 0) list.Add(new("Damage dealt", $"{p.PercentDamageDealt:+0.#%;-0.#%}"));
        return list;
    }

    private IReadOnlyList<CombatStatLineDto> Defence(CombatantStats p)
    {
        var list = new List<CombatStatLineDto>
        {
            new("Max hitpoints", $"{p.MaxHitpoints:N0}"),
            new("Armour", $"{p.Armour:N0}"),
            new("Protection rating", string.Join(", ", p.Protection.Select(kv => $"{kv.Value:N0}"))),
        };
        if (p.MaxWard > 0) list.Add(new("Ward", $"{p.MaxWard:N0}"));
        if (p.PercentDamageTaken != 0) list.Add(new("Damage taken", $"{p.PercentDamageTaken:+0.#%;-0.#%}"));
        if (p.DamageNegationChance > 0) list.Add(new("Negate a hit", $"{p.DamageNegationChance:P1}"));
        // Evasion per attacker stance, grouped by the attacker's style.
        foreach (var style in Data.OfType("CombatStyle"))
        {
            var parts = Data.OfType("AttackStance").Where(s => ActionCtx.Str(s.Json, "CombatStyle") == style.Id)
                .Select(s => $"{s.DisplayName} {p.EvasionRatings.GetValueOrDefault(s.Id):N0}").ToList();
            if (parts.Count > 0) list.Add(new($"Evasion vs {style.DisplayName}", string.Join(" · ", parts)));
        }
        return list;
    }

    /// <summary>Each worn item's bonuses and combat effects ("x % chance to apply Bleed on hit") as text lines.</summary>
    private IReadOnlyList<GearEffectsDto> GearEffects(IReadOnlyDictionary<string, string> gear)
    {
        var list = new List<GearEffectsDto>();
        foreach (var id in gear.Values.Distinct())
            if (Data.Get("Item", id) is { } item && item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("MelvorBase:Equipment", out var eq) && eq.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                var lines = lk.Lines(b);
                if (lines.Count > 0) list.Add(new GearEffectsDto(lk.Ref("Item", id), lines));
            }
        return list;
    }
}
