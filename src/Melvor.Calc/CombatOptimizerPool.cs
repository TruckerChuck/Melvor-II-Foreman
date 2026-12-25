using System.Collections.Concurrent;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Pre-parsed player-side optimizer pool: equipment stats/modifiers, toolbelt modifiers, prayer modifiers,
/// dominance-pruned gear pools, weapon×stance table and filtered combat base modifiers. Thread-safe and reusable
/// across enemies (<see cref="CombatTrainer"/>) and Slayer master groups (<c>SimView.Slayer</c>).
/// </summary>
public sealed class PreparedOptimizerPool
{
    internal sealed class ItemInfo
    {
        public required GameObject Item;
        public required ModifierSet Mods;
        public required IReadOnlyList<string> Occupies;
        public string? AmmoType, RequiredAmmo, WeaponType;
        public bool Special;
        public double SpChance, SpNormal, SpMax;
        public bool HasBonuses;
        public required Dictionary<string, double> Stats;
    }

    internal sealed record WeaponStanceEntry(string? Weapon, string Stance, string Style, bool UsesSpells, IReadOnlyList<string> Spells);

    internal GameData Data { get; }
    internal CombatMeta Meta { get; }
    internal IReadOnlyDictionary<string, int> Levels { get; }
    internal ModifierSet BaseMods { get; }
    internal ModifierSet CombatBase { get; }
    internal ModifierSet TrainingCombatBase { get; }
    internal string? Food { get; }
    internal IReadOnlyList<string> Spells { get; }
    internal IReadOnlyDictionary<string, long>? Copies { get; }
    internal IReadOnlyList<OptimizerSlot> RawSlots { get; }
    internal IReadOnlyDictionary<string, OptimizerSlot> SlotById { get; }

    internal ConcurrentDictionary<string, ItemInfo?> InfoCache { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, ModifierSet> TbMods { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, ModifierSet> PrayerMods { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> BaseSpecial { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> ConsumableToolbelt { get; } = new(StringComparer.Ordinal);
    /// <summary>Items, toolbelt items and prayers that carry CombatEffect or CombatAreas modifiers (subset checked against a fight's refs).</summary>
    internal List<(string Id, ModifierSet Mods)> EffectModifierSources { get; } = [];
    /// <summary>Dominance-pruned pool per non-weapon gear slot (without pins applied).</summary>
    internal Dictionary<string, List<string?>> PrunedGearPools { get; } = new(StringComparer.Ordinal);
    /// <summary>Precomputed weapon × stance combinations for every weapon in the Weapon slot (plus unarmed).</summary>
    internal List<WeaponStanceEntry> WeaponStances { get; } = [];

    private PreparedOptimizerPool(OptimizerInput template)
    {
        Data = template.Data;
        Meta = CombatMeta.Of(Data);
        Levels = template.Levels;
        BaseMods = template.BaseMods;
        Food = template.Food;
        Spells = template.Spells;
        Copies = template.Copies;
        RawSlots = template.Slots;
        SlotById = template.Slots.ToDictionary(s => s.SlotId, StringComparer.Ordinal);

        CombatBase = template.BaseMods.Filter(e => e.IsGlobal || e.StatsType is "MelvorBase:Character" or "MelvorBase:Target"
            or "MelvorBase:CombatEffect" or "MelvorBase:CombatAction");
        CombatBase.WarmIndex();
        TrainingCombatBase = template.BaseMods.Filter(e => e.IsGlobal || e.StatsType is "MelvorBase:Character" or "MelvorBase:Target"
            or "MelvorBase:CombatEffect" or "MelvorBase:CombatAction"
            or "MelvorBase:Experience" or "MelvorBase:SlayerTasks" or "MelvorBase:Prayer");
        TrainingCombatBase.WarmIndex();

        var seenEffectSource = new HashSet<string>(StringComparer.Ordinal);
        void TrackEffectSource(string id, ModifierSet m)
        {
            if (seenEffectSource.Add(id) && m.Entries.Any(e => e.StatsType is "MelvorBase:CombatEffect" or "MelvorBase:CombatAreas"))
                EffectModifierSources.Add((id, m));
        }

        void Note(string key, string id)
        {
            if (CombatOptimizer.IsGearKey(key))
            {
                if (GetInfo(id) is { } x)
                {
                    if (x.Special) BaseSpecial.Add(id);
                    TrackEffectSource(id, x.Mods);
                }
                return;
            }
            if (key.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal))
            {
                var m = GetTbMods(id);
                if (m.CombatEffects.Count > 0) BaseSpecial.Add(id);
                if (CombatOptimizer.IsConsumableToolbelt(Data, id)) ConsumableToolbelt.Add(id);
                TrackEffectSource(id, m);
                return;
            }
            if (key.StartsWith(CombatOptimizer.PrayerPrefix, StringComparison.Ordinal))
            {
                if (!PrayerMods.TryGetValue(id, out var pm) && Data.Get("Prayer", id) is { } pr && pr.Json.TryGetProperty("Bonuses", out var pb))
                {
                    if (pb.TryGetProperty("CombatEffect", out var ce) && ce.ValueKind == JsonValueKind.Array && ce.GetArrayLength() > 0)
                        BaseSpecial.Add(id);
                    pm = new ModifierSet();
                    pm.Add(new ModifierSource("Prayer", pr.DisplayName ?? id), pb);
                    pm.WarmIndex();
                    PrayerMods[id] = pm;
                    TrackEffectSource(id, pm);
                }
                return;
            }
            if (key == CombatOptimizer.ImbuementKey) BaseSpecial.Add(id);
        }

        foreach (var s in template.Slots) foreach (var id in s.Pool) Note(s.SlotId, id);
        foreach (var (k, id) in template.Start) Note(k, id);
        foreach (var (k, id) in template.Pinned) if (id is not null) Note(k, id);

        // Dominance pruning per non-weapon gear slot (done once, reused across enemies and groups).
        var setItems = Meta.AllSetItems;
        foreach (var s in template.Slots)
        {
            if (s.SlotId == CombatOptimizer.WeaponSlotId || !CombatOptimizer.IsGearKey(s.SlotId)) continue;
            var items = s.Pool.Where(id => GetInfo(id) is not null).Distinct(StringComparer.Ordinal).ToList();
            var kept = items.Where(a =>
            {
                var ia = GetInfo(a)!;
                if (ia.Special || ia.HasBonuses || setItems.Contains(a) || ia.AmmoType is not null) return true;
                return !items.Any(b => b != a && CombatOptimizer.Dominates(GetInfo(b)!, ia));
            }).Cast<string?>().ToList();
            kept.Add(null);
            PrunedGearPools[s.SlotId] = kept;
        }

        // Precompute weapon × stance table for all weapons in the slot + unarmed.
        var weaponSlot = template.Slots.FirstOrDefault(s => s.SlotId == CombatOptimizer.WeaponSlotId);
        var weapons = (weaponSlot?.Pool ?? []).Cast<string?>().Append(null).Distinct().ToList();
        foreach (var w in weapons) AddWeaponStances(w);
    }

    private void AddWeaponStances(string? w)
    {
        if (w is not null) GetInfo(w);
        var probe = new CombatLoadout(w is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [CombatOptimizer.WeaponSlotId] = w }, null, null, [], null);
        foreach (var st in CombatFight.Stances(Data, probe))
        {
            string style = Meta.Stances.TryGetValue(st, out var sd) ? sd.StyleId : "";
            bool usesSpells = Meta.Styles.TryGetValue(style, out var stObj) && stObj.UsesSpells;
            var validSpells = usesSpells ? CombatOptimizer.SpellsFor(Data, w, st, Spells) : (IReadOnlyList<string>)[];
            WeaponStances.Add(new WeaponStanceEntry(w, st, style, usesSpells, validSpells));
        }
    }

    internal ItemInfo? GetInfo(string id) => InfoCache.GetOrAdd(id, ParseInfo);

    internal ModifierSet GetTbMods(string id) => TbMods.GetOrAdd(id, static (itemId, data) =>
    {
        var m = new ModifierSet();
        CombatOptimizer.AddToolbelt(data, m, [itemId]);
        m.WarmIndex();
        return m;
    }, Data);

    private ItemInfo? ParseInfo(string id)
    {
        if (Data.Get("Item", id) is not { } it || !it.Json.TryGetProperty("Capabilities", out var c) || c.ValueKind != JsonValueKind.Object
            || !c.TryGetProperty("MelvorBase:Equipment", out var eq)) return null;
        var m = new ModifierSet();
        if (eq.TryGetProperty("Bonuses", out var b)) m.Add(new ModifierSource("Equipment", it.DisplayName ?? id), b);
        m.WarmIndex();
        var stats = new Dictionary<string, double>(StringComparer.Ordinal);
        if (eq.TryGetProperty("Stats", out var st) && st.ValueKind == JsonValueKind.Object)
        {
            if (st.TryGetProperty("Stats", out var ss) && ss.ValueKind == JsonValueKind.Array)
                foreach (var s in ss.EnumerateArray()) if (ActionCtx.Str(s, "Stat") is { } sid) stats[sid] = stats.GetValueOrDefault(sid) + ActionCtx.Num(s, "Value");
            foreach (var k in new[] { "PowerRatings", "ProtectionRatings" })
                if (st.TryGetProperty(k, out var r) && r.ValueKind == JsonValueKind.Array)
                    foreach (var s in r.EnumerateArray()) stats[$"{k}:{ActionCtx.Str(s, "DamageType")}"] = ActionCtx.Num(s, "Value");
        }
        var w = c.TryGetProperty("MelvorBase:Weapon", out var wj) ? wj : default;
        var sp = CombatOptimizer.SpecialAttacks(Data, eq);
        return new ItemInfo
        {
            Item = it, Mods = m, Stats = stats,
            Occupies = eq.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array ? o.EnumerateArray().Select(v => v.GetString()!).ToList() : [],
            AmmoType = ActionCtx.Str(eq, "AmmoType"),
            RequiredAmmo = w.ValueKind == JsonValueKind.Object ? ActionCtx.Str(w, "RequiredAmmoType") : null,
            WeaponType = w.ValueKind == JsonValueKind.Object ? ActionCtx.Str(w, "Type") : null,
            Special = m.CombatEffects.Count > 0 || (eq.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() > 0),
            HasBonuses = m.Entries.Count > 0,
            SpChance = sp.Chance, SpNormal = sp.Normal, SpMax = sp.Max,
        };
    }

    public static PreparedOptimizerPool Build(OptimizerInput template) => new(template);
}

/// <summary>
/// Pre-parsed fight target (single enemy, dungeon waves, or Slayer mix): enemy metadata, darkness, area effects,
/// fight-referenced effect ids (scanned once), and shared <c>FightModifiers</c> cache.
/// </summary>
public sealed class PreparedFight
{
    internal sealed record FightSlice(
        GameObject Enemy, CombatFight.EnemyBase Base, string DominantStance, string DominantStyle,
        double Count, GameObject? Area, int Darkness);

    internal GameObject PrimaryEnemy { get; }
    internal GameObject? PrimaryArea { get; }
    internal bool IsMix { get; }
    internal bool IsDungeon { get; }
    internal IReadOnlyList<FightSlice> Slices { get; }
    internal int MaxDarkness { get; }
    internal bool HasAreaEffect { get; }
    internal HashSet<string> BaseFightRefs { get; }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModifierSet, ConcurrentDictionary<string, ModifierSet>> _fightBases = new();

    internal ConcurrentDictionary<string, ModifierSet> FightBasesFor(ModifierSet combatBase) =>
        _fightBases.GetValue(combatBase, static _ => new ConcurrentDictionary<string, ModifierSet>(StringComparer.Ordinal));

    private PreparedFight(GameData data, GameObject enemy, GameObject? area, IReadOnlyList<MixFight>? mix)
    {
        var meta = CombatMeta.Of(data);
        PrimaryEnemy = enemy;
        PrimaryArea = area;
        IsMix = mix is { Count: > 0 };
        IsDungeon = !IsMix && area?.Type == "Dungeon";

        static int DarknessOf(GameObject? a) => a is not null ? (int)ActionCtx.Num(a.Json, "Darkness") : 0;
        FightSlice MakeSlice(GameObject e, double count, GameObject? a)
        {
            var eb = CombatFight.EnemyBaseOf(e);
            string est = eb.DominantStance;
            string eStyle = meta.Stances.TryGetValue(est, out var es) ? es.StyleId : "";
            return new FightSlice(e, eb, est, eStyle, count, a, DarknessOf(a));
        }

        var slices = new List<FightSlice>();
        if (IsMix)
        {
            foreach (var f in mix!) slices.Add(MakeSlice(f.Enemy, 1.0, f.Area));
        }
        else if (IsDungeon && area!.Json.TryGetProperty("Enemies", out var waves))
        {
            var counts = new Dictionary<string, (GameObject E, double N)>(StringComparer.Ordinal);
            foreach (var wv in waves.EnumerateArray())
            {
                var table = wv.GetProperty("Enemies").EnumerateArray()
                    .Select(x => (E: data.Get("Enemy", ActionCtx.Str(x, "Enemy") ?? ""), W: ActionCtx.Num(x, "Weight")))
                    .Where(x => x.E is not null).ToList();
                double tw = Math.Max(1e-9, table.Sum(x => x.W)), n = Math.Max(1, ActionCtx.Num(wv, "Count"));
                foreach (var (e, wt) in table) counts[e!.Id] = (e, counts.GetValueOrDefault(e.Id).N + n * wt / tw);
            }
            foreach (var v in counts.Values) slices.Add(MakeSlice(v.E, v.N, area));
        }
        else
        {
            slices.Add(MakeSlice(enemy, 1.0, area));
        }

        Slices = slices;
        MaxDarkness = slices.Max(f => f.Darkness);
        var areas = slices.Select(f => f.Area).Where(a => a is not null).Distinct().ToList();
        HasAreaEffect = areas.Any(a => a!.Json.TryGetProperty("Effect", out var aeff) && aeff.ValueKind == JsonValueKind.Object);
        BaseFightRefs = CombatOptimizer.FightReferences(data, slices.Select(f => f.Enemy), IsMix ? null : area, []);
        if (IsMix) foreach (var a in areas) BaseFightRefs.UnionWith(CombatOptimizer.FightReferences(data, [], a, []));
    }

    public static PreparedFight Build(GameData data, GameObject enemy, GameObject? area, IReadOnlyList<MixFight>? mix = null) =>
        new(data, enemy, area, mix);
}

/// <summary>Per-search variable options layered over a shared <see cref="PreparedOptimizerPool"/> and <see cref="PreparedFight"/>.</summary>
public sealed record OptimizerSearchOptions(
    IReadOnlyDictionary<string, string?> Pinned,
    IReadOnlyDictionary<string, string> Start,
    string? Stance = null,
    string? Style = null,
    bool SlayerTask = false,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? SlayerTargets = null,
    TrainingObjective? Objective = null,
    bool Simulate = true,
    int? BigHitAt = null,
    string? StartStance = null,
    string? StartSpell = null,
    int FinalKills = 1500,
    int FinalTop = 8,
    bool ExcludeConsumableToolbelt = false,
    int? MaxParallelism = null);
