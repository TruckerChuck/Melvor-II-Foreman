using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// The player's combat setup: gear (slot → item), stance, spell, prayers and food. Slayer: <see cref="SlayerTask"/> treats
/// every enemy as a slayer task; otherwise only <see cref="SlayerTargets"/> (the save's current tasks: enemy → the
/// masters whose task it is) are.
/// </summary>
public sealed record CombatLoadout(
    IReadOnlyDictionary<string, string> Equipment, string? StanceId, string? SpellId, IReadOnlyList<string> Prayers, string? FoodId,
    bool SlayerTask = false, IReadOnlyDictionary<string, IReadOnlyList<string>>? SlayerTargets = null)
{
    /// <summary>
    /// The tasks a kill of this enemy progresses (ActiveSlayerMaster.EnemyKilledHandler, one per master on it): the
    /// save's masters; with the toggle and no real task, one task of no particular master (null).
    /// </summary>
    public IReadOnlyList<string?> SlayerMastersFor(string enemyId) =>
        SlayerTargets is not null && SlayerTargets.TryGetValue(enemyId, out var ms) && ms.Count > 0 ? ms.ToList<string?>()
        : SlayerTask ? [null] : [];

    /// <summary>
    /// FightingSlayerTaskCondition: the fought enemy is any master's current task (always, with the toggle on).
    /// Null without an enemy and the toggle off: unknown.
    /// </summary>
    public bool? OnSlayerTask(string? enemyId) =>
        SlayerTask ? true : enemyId is null ? null : SlayerTargets?.ContainsKey(enemyId) == true;
}

/// <summary>
/// Rates per hour from an engine run (see <see cref="CombatFight.Summarize"/>). <see cref="DropsPerHour"/>: expected drops per kill or
/// dungeon run (<see cref="CombatTally.ExpectedDrops"/>), not the rolls, so rare drops aren't luck of the seed; <see cref="DropEventsPerHour"/> is rolled. <see cref="UsedPerHour"/>: ammo, runes, potions…
/// (not food: <see cref="FoodPerHour"/> of the item <see cref="Food"/>). <see cref="BigHitsPerHour"/>: see <see cref="CombatTally.BigHits"/>.
/// <see cref="EvadesPerHour"/>: enemy hits that missed the player (EvadeAttacksGoal counts each missed hit of an attack).
/// </summary>
public sealed record RunSummary(double KillsPerHour, double DungeonsPerHour, double XpPerHour, IReadOnlyDictionary<string, double> XpBySkill,
    double DamageTakenPerHour, double FoodPerHour, double DeathsPerHour, double PrayerPointsPerHour,
    IReadOnlyDictionary<string, double> UsedPerHour, IReadOnlyDictionary<string, double> DropsPerHour,
    IReadOnlyDictionary<string, double> DropEventsPerHour, double Hours, string? CantAttack, double PrayerXpPerHour = 0,
    double BigHitsPerHour = 0, string? Food = null, double EvadesPerHour = 0);

/// <summary>One enemy attack choice: chance, and per hit (count, damage range or fixed share).</summary>
public sealed record EnemyAttackInfo(string Id, string Name, double Chance, int Hits, bool Avoidable, double MeanPerHit, int MaxPerHit,
    IReadOnlyList<string> OnHitEffects);

public sealed record FightResult(
    string EnemyId, string Name, string? Icon, int CombatLevel, int EnemyHp,
    double HitChance, int PlayerMinDamage, int PlayerMaxDamage, double DamagePerHit, double AttacksPerKill, double KillSeconds,
    double SpawnSeconds, double KillsPerHour, double XpPerHour, IReadOnlyDictionary<string, double> XpBySkill,
    double EnemyHitChance, int EnemyMaxHit, double EnemyAttacksPerHour, double DamageTakenPerHour, double LifestealPerHour,
    double FoodPerHour, double PrayerPointsPerHour, bool Immune, IReadOnlyList<EnemyAttackInfo> EnemyAttacks,
    IReadOnlyList<ItemRate> Drops, CombatantStats Player, CombatantStats Enemy, IReadOnlyList<StatBreakdown> Breakdown,
    double DeathsPerHour = 0, bool Simulated = false, IReadOnlyList<string>? EffectNotes = null, double SimulatedHours = 0,
    IReadOnlyDictionary<string, double>? UsedPerHour = null, double PrayerXpPerHour = 0);

/// <summary>
/// Combat calculator: player and enemy stats from <see cref="CombatModel"/>, then the fight run tick by tick
/// in <see cref="CombatEngine"/> (combat effects, special attacks, ward, armour breaking, passives, dungeon
/// waves, loot doubling). The closed form here (attacks per kill solved exactly over the enemy's HP when
/// small enough, else HP ÷ mean damage + ½; enemy damage from its attack table, the normal attack filling
/// the remaining chance) is only the quick estimate the engine's results replace: it ignores effects,
/// special attacks, ward and armour. Bonus conditions are settled from the loadout and fight (<see cref="PlayerCondition"/>);
/// one it can't tell returns null and the engine lists it as skipped.
/// </summary>
public static class CombatFight
{
    public const string Entity = "MelvorBase:Combat";
    public const string DefaultWeapon = "MelvorBase:DefaultWeapon";

    private static JsonElement? Cap(GameObject item, string cap) =>
        item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty(cap, out var x) ? x : null;

    /// <summary>The weapon's WeaponType (allowed stances), or the default weapon's.</summary>
    public static GameObject? WeaponType(GameData data, CombatLoadout l)
    {
        var weapon = data.Get("Item", l.Equipment.GetValueOrDefault("MelvorBase:Weapon") ?? DefaultWeapon) ?? data.Get("Item", DefaultWeapon);
        return weapon is not null && Cap(weapon, "MelvorBase:Weapon") is { } w && ActionCtx.Str(w, "Type") is { } t ? data.Get("WeaponType", t) : null;
    }

    public static IReadOnlyList<string> Stances(GameData data, CombatLoadout l) =>
        WeaponType(data, l) is { } wt && wt.Json.TryGetProperty("Stances", out var s) ? s.EnumerateArray().Select(x => x.GetString()!).ToList() : ["MelvorBase:Stab"];

    /// <summary>The stance the player fights in: the loadout's if the weapon allows it, else the weapon's first.</summary>
    public static string Stance(GameData data, CombatLoadout l)
    {
        var stances = Stances(data, l);
        return l.StanceId is { } want && stances.Contains(want) ? want : stances[0];
    }

    private static string StyleOf(GameData data, string stance) =>
        data.Get("AttackStance", stance) is { } so ? ActionCtx.Str(so.Json, "CombatStyle") ?? "" : "";

    /// <summary>
    /// Whether a modifier Condition holds for the player with this loadout against this enemy (null: not one we
    /// can tell, e.g. about the enemy, whose stance changes during a fight):
    /// <list type="bullet">
    /// <item>CharacterUsingStance (UsingAttackStanceCondition): the player's attack stance is that stance.</item>
    /// <item>CharacterUsingCombatStyle (UsingCombatStyleCondition): the stance's combat style is that style.</item>
    /// <item>EquipmentSlotEquipped (SlotEquippedCondition): an item is in that slot (not just blocked by a two-handed weapon).</item>
    /// <item>FightingSlayerTask (FightingSlayerTaskCondition): the enemy is a slayer task (<see cref="CombatLoadout.OnSlayerTask"/>).</item>
    /// <item>CombatInArea (InAreaCondition): fighting in an area (combat area or dungeon) that is Area, if set, and of Category, if set.</item>
    /// <item>PrayerActive (PrayerActiveCondition): that prayer is active, or any prayer when none is named.</item>
    /// <item>UsingSpell (UsingSpellCondition): the selected spell is that spell (whatever the stance).</item>
    /// </list>
    /// </summary>
    public static bool? PlayerCondition(GameData data, CombatLoadout l, JsonElement condition, string? enemyId = null, GameObject? area = null)
    {
        string type = (ActionCtx.Str(condition, "Type") ?? "").Replace("MelvorBase:", "");
        if (!condition.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object) return null;
        string? component = d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
            && ActionCtx.Str(c, "Entity") == Entity ? ActionCtx.Str(c, "Component") : null;
        switch (type)
        {
            case "CharacterUsingStance" when component == "Player" && ActionCtx.Str(d, "Stance") is { } want:
                return Stance(data, l) == want;
            case "CharacterUsingCombatStyle" when component == "Player" && ActionCtx.Str(d, "Style") is { } want:
                return StyleOf(data, Stance(data, l)) == want;
            case "EquipmentSlotEquipped" when component == "Equipment" && ActionCtx.Str(d, "Slot") is { } slot:
                return l.Equipment.TryGetValue(slot, out var item) && !string.IsNullOrEmpty(item) && !OccupiedByOther(data, l, slot);
            case "FightingSlayerTask":
                return l.OnSlayerTask(enemyId);
            case "CombatInArea" when component == "Areas":
                if (area is null) return null;
                return (ActionCtx.Str(d, "Area") is not { } wantArea || wantArea == area.Id)
                    && (ActionCtx.Str(d, "Category") is not { } wantCat || wantCat == ActionCtx.Str(area.Json, "Category"));
            case "PrayerActive" when component == "Prayer":
                return ActionCtx.Str(d, "Prayer") is { } prayer ? l.Prayers.Contains(prayer) : l.Prayers.Count > 0;
            case "UsingSpell" when component == "MagicSpells" && ActionCtx.Str(d, "Spell") is { } spellId:
                return l.SpellId == spellId;
            default:
                return null;
        }
    }

    /// <summary>Another worn item also takes up this slot (a two-handed weapon's offhand): the slot counts as occupied.</summary>
    private static bool OccupiedByOther(GameData data, CombatLoadout l, string slot) =>
        l.Equipment.Any(kv => kv.Key != slot && data.Get("Item", kv.Value) is { } it && Cap(it, "MelvorBase:Equipment") is { } eq
            && eq.TryGetProperty("OccupiesSlots", out var occ) && occ.ValueKind == JsonValueKind.Array
            && occ.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == slot));

    /// <summary>Player setup: summed gear stats (default weapon when unarmed), the spell's stats for magic.</summary>
    public static CombatantSetup PlayerSetup(GameData data, IReadOnlyDictionary<string, int> levels, CombatLoadout l, ModifierSet mods, int darkness)
    {
        var stats = new Dictionary<string, double>(StringComparer.Ordinal);
        var power = new Dictionary<string, int>(StringComparer.Ordinal);
        var protection = new Dictionary<string, int>(StringComparer.Ordinal);
        string element = "MelvorBase:Neutral", damageType = "MelvorBase:Normal";
        void AddGear(string id)
        {
            if (data.Get("Item", id) is not { } item) return;
            var g = GearStatsOf(item);
            foreach (var (k, v) in g.Stats) stats[k] = stats.GetValueOrDefault(k) + v;
            foreach (var (k, v) in g.Power) power[k] = power.GetValueOrDefault(k) + v;
            foreach (var (k, v) in g.Protection) protection[k] = protection.GetValueOrDefault(k) + v;
            if (g.Weapon)
            {
                damageType = g.DamageType ?? damageType;
                element = g.Element ?? element;
            }
        }
        foreach (var id in l.Equipment.Values) AddGear(id);
        if (!l.Equipment.ContainsKey("MelvorBase:Weapon")) AddGear(DefaultWeapon);
        string stance = Stance(data, l);
        var meta = CombatMeta.Of(data);
        string style = meta.Stances.TryGetValue(stance, out var stDef) ? stDef.StyleId : StyleOf(data, stance);
        if (meta.Styles.TryGetValue(style, out var styleDef) && styleDef.UsesSpells
            && l.SpellId is not null && data.Get("MagicSpell", l.SpellId) is { } spell)
        {
            var sg = SpellStatsOf(spell);
            foreach (var (k, v) in sg.Stats) stats[k] = stats.GetValueOrDefault(k) + v;
            foreach (var (k, v) in sg.Power) power[k] = power.GetValueOrDefault(k) + v;
            foreach (var (k, v) in sg.Protection) protection[k] = protection.GetValueOrDefault(k) + v;
            element = sg.Element ?? element;
        }
        return new CombatantSetup("Player", stance, WithStance(levels, stDef), stats, power, protection, element, damageType, darkness, mods);
    }

    /// <summary>Your levels in a stance that adds to them.</summary>
    private static IReadOnlyDictionary<string, int> WithStance(IReadOnlyDictionary<string, int> levels, CombatMeta.StanceDef? stance)
    {
        if (stance is not { LevelBonuses.Count: > 0 }) return levels;
        var with = new Dictionary<string, int>(levels, StringComparer.Ordinal);
        foreach (var (level, bonus) in stance.LevelBonuses) with[level] = with.GetValueOrDefault(level, 1) + bonus;
        return with;
    }

    /// <summary>An item's equipment stats (in data order) and weapon damage type / first element, read once per item.</summary>
    private sealed record GearStats(List<(string, double)> Stats, List<(string, int)> Power, List<(string, int)> Protection, bool Weapon, string? DamageType, string? Element);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, GearStats> GearStatsCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, GearStats> SpellStatsCache = new();

    private static GearStats SpellStatsOf(GameObject spell) => SpellStatsCache.GetValue(spell, static sp =>
    {
        var stats = new List<(string, double)>();
        var power = new List<(string, int)>();
        var protection = new List<(string, int)>();
        if (sp.Json.TryGetProperty("Stats", out var s) && s.ValueKind == JsonValueKind.Object)
        {
            if (s.TryGetProperty("Stats", out var st) && st.ValueKind == JsonValueKind.Array)
                foreach (var x in st.EnumerateArray()) if (ActionCtx.Str(x, "Stat") is { } id) stats.Add((id, ActionCtx.Num(x, "Value")));
            foreach (var (key, list) in new[] { ("PowerRatings", power), ("ProtectionRatings", protection) })
                if (s.TryGetProperty(key, out var r) && r.ValueKind == JsonValueKind.Array)
                    foreach (var x in r.EnumerateArray()) if (ActionCtx.Str(x, "DamageType") is { } dt) list.Add((dt, (int)ActionCtx.Num(x, "Value")));
        }
        return new GearStats(stats, power, protection, false, null, ActionCtx.Str(sp.Json, "Element"));
    });

    private static GearStats GearStatsOf(GameObject item) => GearStatsCache.GetValue(item, static it =>
    {
        var stats = new List<(string, double)>();
        var power = new List<(string, int)>();
        var protection = new List<(string, int)>();
        if (Cap(it, "MelvorBase:Equipment") is { } eq && eq.TryGetProperty("Stats", out var s) && s.ValueKind == JsonValueKind.Object)
        {
            if (s.TryGetProperty("Stats", out var st) && st.ValueKind == JsonValueKind.Array)
                foreach (var x in st.EnumerateArray()) if (ActionCtx.Str(x, "Stat") is { } id) stats.Add((id, ActionCtx.Num(x, "Value")));
            foreach (var (key, list) in new[] { ("PowerRatings", power), ("ProtectionRatings", protection) })
                if (s.TryGetProperty(key, out var r) && r.ValueKind == JsonValueKind.Array)
                    foreach (var x in r.EnumerateArray()) if (ActionCtx.Str(x, "DamageType") is { } dt) list.Add((dt, (int)ActionCtx.Num(x, "Value")));
        }
        if (Cap(it, "MelvorBase:Weapon") is not { } w) return new GearStats(stats, power, protection, false, null, null);
        string? element = w.TryGetProperty("Elements", out var els) && els.ValueKind == JsonValueKind.Array && els.GetArrayLength() > 0 ? els[0].GetString() : null;
        return new GearStats(stats, power, protection, true, ActionCtx.Str(w, "DamageType"), element);
    });

    /// <summary>Static enemy stats, element, damage type and stances, read once per enemy object.</summary>
    internal sealed record EnemyBase(
        IReadOnlyDictionary<string, int> Levels,
        IReadOnlyDictionary<string, double> Stats,
        IReadOnlyDictionary<string, int> Power,
        IReadOnlyDictionary<string, int> Protection,
        string Element, string DamageType,
        IReadOnlyList<(string Stance, double Weight)> Stances,
        string DominantStance);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, EnemyBase> EnemyBaseCache = new();

    internal static EnemyBase EnemyBaseOf(GameObject enemy) => EnemyBaseCache.GetValue(enemy, static en =>
    {
        var j = en.Json;
        var levels = j.TryGetProperty("Levels", out var ls) && ls.ValueKind == JsonValueKind.Array
            ? ls.EnumerateArray().ToDictionary(x => ActionCtx.Str(x, "Key") ?? "", x => (int)ActionCtx.Num(x, "Value"), StringComparer.Ordinal)
            : new Dictionary<string, int>(StringComparer.Ordinal);
        var stats = new Dictionary<string, double>(StringComparer.Ordinal);
        var power = new Dictionary<string, int>(StringComparer.Ordinal);
        var protection = new Dictionary<string, int>(StringComparer.Ordinal);
        if (j.TryGetProperty("Stats", out var s) && s.ValueKind == JsonValueKind.Object)
        {
            if (s.TryGetProperty("Stats", out var st) && st.ValueKind == JsonValueKind.Array)
                foreach (var x in st.EnumerateArray()) if (ActionCtx.Str(x, "Stat") is { } id) stats[id] = stats.GetValueOrDefault(id) + ActionCtx.Num(x, "Value");
            foreach (var (key, dict) in new[] { ("PowerRatings", power), ("ProtectionRatings", protection) })
                if (s.TryGetProperty(key, out var r) && r.ValueKind == JsonValueKind.Array)
                    foreach (var x in r.EnumerateArray()) if (ActionCtx.Str(x, "DamageType") is { } dt) dict[dt] = dict.GetValueOrDefault(dt) + (int)ActionCtx.Num(x, "Value");
        }
        IReadOnlyList<(string Stance, double Weight)> stances =
            j.TryGetProperty("Stances", out var sa) && sa.ValueKind == JsonValueKind.Array && sa.GetArrayLength() > 0
                ? sa.EnumerateArray().Select(x => (ActionCtx.Str(x, "Stance") ?? "MelvorBase:Stab", Math.Max(ActionCtx.Num(x, "Weight"), 0))).ToList()
                : [("MelvorBase:Stab", 1.0)];
        string dom = stances.MaxBy(x => x.Weight).Stance;
        return new EnemyBase(levels, stats, power, protection,
            ActionCtx.Str(j, "Element") ?? "MelvorBase:Neutral",
            ActionCtx.Str(j, "DamageType") ?? "MelvorBase:Normal",
            stances, dom);
    });

    /// <summary>Enemy setup for one of its stances.</summary>
    public static CombatantSetup EnemySetup(GameObject enemy, string stance, ModifierSet mods)
    {
        var b = EnemyBaseOf(enemy);
        return new CombatantSetup("Enemy", stance, b.Levels, b.Stats, b.Power, b.Protection, b.Element, b.DamageType, 0, mods);
    }

    /// <summary>Weighted stances of an enemy.</summary>
    public static IReadOnlyList<(string Stance, double Weight)> EnemyStances(GameObject enemy) => EnemyBaseOf(enemy).Stances;

    /// <summary>
    /// Modifiers for one fight: the player's, plus prayers, the selected imbuement, the enemy's and the
    /// area's passives and the area effect (× its magnitude). The combat triangle and elemental bonuses
    /// depend on both sides' styles: <see cref="AddMatchupModifiers"/>.
    /// </summary>
    public static ModifierSet FightModifiers(GameData data, ModifierSet playerMods, CombatLoadout l, GameObject? enemy, GameObject? area, string? imbuementId = null,
        bool resolveConditions = true)
    {
        var m = new ModifierSet();
        m.AddEntries(playerMods);
        foreach (var p in l.Prayers)
            if (data.Get("Prayer", p) is { } prayer && prayer.Json.TryGetProperty("Bonuses", out var b)) m.Add(new ModifierSource("Prayer", prayer.DisplayName ?? p), b);
        if (ActiveImbuement(data, l, imbuementId) is { } imb && imb.Json.TryGetProperty("Bonuses", out var ib))
            m.Add(new ModifierSource("Imbuement", imb.DisplayName ?? imb.Id), ib);
        foreach (var src in new[] { enemy, area })
            if (src is not null && src.Json.TryGetProperty("Passives", out var ps) && ps.ValueKind == JsonValueKind.Array)
                foreach (var pid in ps.EnumerateArray().Select(x => x.GetString()).OfType<string>())
                    if (data.Get("CombatPassive", pid) is { } passive && passive.Json.TryGetProperty("Modifiers", out var pm))
                        m.Add(new ModifierSource("Passive", passive.DisplayName ?? pid), pm);
        if (area is not null && area.Json.TryGetProperty("Effect", out var ae) && ae.ValueKind == JsonValueKind.Object && ae.TryGetProperty("Modifiers", out var am))
        {
            // CombatAreasStats.AreaEffectMagnitude: max(0, ⌊flat × 100⌋ + magnitude), 0 if disabled.
            var actx = new HashSet<string> { ModifierSet.ComponentKey(Entity, "Areas"), $"CombatArea={area.Id}" };
            int mag = m.Query("MelvorBase:CombatAreas", "DisableAreaEffect", actx).Total > 0 ? 0
                : Math.Max(0, (int)(m.Query("MelvorBase:CombatAreas", "FlatAreaEffectMagnitude", actx).Total * 100) + (int)ActionCtx.Num(ae, "Magnitude"));
            if (mag > 0) m.Add(new ModifierSource("Area effect", area.DisplayName ?? area.Id), am, mag);
        }
        // Conditions on the player's stance, style, equipment, slayer task, prayers, spell and area are known from the loadout and fight
        // (left open with resolveConditions: false, for a caller that shares this set between loadouts and settles them per loadout).
        return resolveConditions ? m.ResolveConditions(c => PlayerCondition(data, l, c, enemy?.Id, area)) : m;
    }

    /// <summary>
    /// The imbuement in effect: it sits with the spells (only usable in a magic stance, Empowered or
    /// Focused) and needs a weapon of its element (MagicSpellsComponent.SetAvailableElements).
    /// </summary>
    public static GameObject? ActiveImbuement(GameData data, CombatLoadout l, string? imbuementId)
    {
        if (imbuementId is null || data.Get("Imbuement", imbuementId) is not { } imb) return null;
        if (!UsesSpells(data, l)) return null;
        var weapon = data.Get("Item", l.Equipment.GetValueOrDefault("MelvorBase:Weapon") ?? DefaultWeapon);
        var elements = weapon is not null && Cap(weapon, "MelvorBase:Weapon") is { } w && w.TryGetProperty("Elements", out var els) && els.ValueKind == JsonValueKind.Array
            ? els.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [];
        return elements.Contains(ActionCtx.Str(imb.Json, "Element")) ? imb : null;
    }

    /// <summary>The stance's style casts spells (Magic).</summary>
    public static bool UsesSpells(GameData data, CombatLoadout l)
    {
        var meta = CombatMeta.Of(data);
        return l.StanceId is not null && meta.Stances.TryGetValue(l.StanceId, out var st)
            && meta.Styles.TryGetValue(st.StyleId, out var so) && so.UsesSpells;
    }

    /// <summary>Combat triangle (player style vs enemy style) and elemental bonuses (player element vs enemy element), applied while fighting.</summary>
    public static void AddMatchupModifiers(GameData data, ModifierSet m, string playerStyle, string enemyStyle, string playerElement, string enemyElement)
    {
        var meta = CombatMeta.Of(data);
        if (meta.TriangleBonuses.TryGetValue((playerStyle, enemyStyle), out var tb)) m.AddEntries(tb);
        if (meta.ElementalBonuses.TryGetValue((playerElement, enemyElement), out var eb)) m.AddEntries(eb);
    }

    /// <summary>Damage range one hit of an attack deals before reductions (by formula type).</summary>
    private static (double Min, double Max) HitRange(JsonElement hit, CombatantStats attacker, CombatantStats defender, bool worstCase)
    {
        double lo = 0, hi = 0;
        if (!hit.TryGetProperty("Damage", out var ds) || ds.ValueKind != JsonValueKind.Array) return (attacker.MinHit, attacker.MaxHit);
        foreach (var d in ds.EnumerateArray())
        {
            var who = ActionCtx.Str(d, "Character") == "Defender" ? defender : attacker;
            var f = d.TryGetProperty("Formula", out var ff) ? ff : default;
            double pct = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("Data", out var fd) ? ActionCtx.Num(fd, "Percent") : 1;
            switch (f.ValueKind == JsonValueKind.Object ? ActionCtx.Str(f, "Type") : null)
            {
                case "MelvorBase:NormalDamage":
                    lo += (int)(who.MinHit * pct); hi += (int)(who.MaxHit * pct); break;
                case "MelvorBase:MaxHit":
                    lo += (int)(who.MaxHit * pct); hi += (int)(who.MaxHit * pct); break;
                case "MelvorBase:CurrentHitpoints":
                    // Depends on the defender's current HP: full HP for the worst case, ~65 % on average.
                    lo += (int)(who.MaxHitpoints * pct * (worstCase ? 1 : 0.65)); hi += (int)(who.MaxHitpoints * pct * (worstCase ? 1 : 0.65)); break;
                case "MelvorBase:MaxHitpoints":
                    lo += (int)(who.MaxHitpoints * pct); hi += (int)(who.MaxHitpoints * pct); break;
                default:
                    lo += who.MinHit * pct; hi += who.MaxHit * pct; break;
            }
        }
        return (lo, hi);
    }

    /// <summary>Normalised attack table (AttackChances; the default attack fills up to 100 %).</summary>
    private static List<(GameObject Attack, double Chance)> AttackTable(GameData data, GameObject? character)
    {
        var list = new List<(GameObject, double)>();
        if (character is not null && character.Json.TryGetProperty("Attacks", out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var x in a.EnumerateArray())
                if (ActionCtx.Str(x, "Attack") is { } id && data.Get("Attack", id) is { } atk) list.Add((atk, ActionCtx.Num(x, "Chance")));
        double total = list.Sum(x => x.Item2);
        if (total < 1 && data.Get("Attack", "MelvorBase:Normal") is { } normal) list.Add((normal, 1 - total));
        else if (total > 1) list = list.Select(x => (x.Item1, x.Item2 / total)).ToList();
        return list;
    }

    /// <summary>Expected attacks to deal hp damage: exact over HP (E[T(h)] = (1 + p Σ P(d) E[T(h−d)]) / p) when small, else hp / (p·mean) + ½.</summary>
    public static double AttacksToKill(int hp, double p, IReadOnlyList<(int Damage, double P)> dist, double mean)
    {
        if (p <= 0 || mean <= 0) return double.PositiveInfinity;
        if ((long)hp * dist.Count > 4_000_000) return hp / (p * mean) + 0.5;
        var e = new double[hp + 1];
        double pDamage = dist.Sum(x => x.P); // the rest: negated hits that deal nothing
        if (pDamage <= 0) return double.PositiveInfinity;
        for (int h = 1; h <= hp; h++)
        {
            double s = 0;
            foreach (var (d, pd) in dist) s += pd * (d >= h ? 0 : e[h - d]);
            e[h] = (1 + p * s) / (p * pDamage);
        }
        return e[hp];
    }

    public static FightResult Fight(GameData data, GameObject enemy, IReadOnlyDictionary<string, int> levels, CombatLoadout l,
        ModifierSet playerMods, GameObject? area, int combatLevel, string? imbuementId = null)
    {
        int darkness = area is not null ? (int)ActionCtx.Num(area.Json, "Darkness") : 0;
        var breakdown = new List<StatBreakdown>();
        var probe = PlayerSetup(data, levels, l, playerMods, darkness);
        string playerStyle = data.Get("AttackStance", probe.StanceId) is { } ps ? ActionCtx.Str(ps.Json, "CombatStyle") ?? "" : "";
        var stances = EnemyStances(enemy);
        double totalW = Math.Max(1e-9, stances.Sum(s => s.Weight));
        string enemyStyle = data.Get("AttackStance", stances.MaxBy(s => s.Weight).Stance) is { } es ? ActionCtx.Str(es.Json, "CombatStyle") ?? "" : "";
        var mods = FightModifiers(data, playerMods, l, enemy, area, imbuementId);
        AddMatchupModifiers(data, mods, playerStyle, enemyStyle, probe.ElementId, ActionCtx.Str(enemy.Json, "Element") ?? "MelvorBase:Neutral");
        var player = CombatModel.Compute(data, probe with { Mods = mods });

        // Player → enemy (against the enemy's first-weighted stance for the defensive side).
        var enemyStats = CombatModel.Compute(data, EnemySetup(enemy, stances.MaxBy(s => s.Weight).Stance, mods));
        bool immune = CombatModel.Immune(player, enemyStats, mods);
        double hit = immune ? 0 : CombatModel.HitChance(player, enemyStats, mods);
        double factor = CombatModel.DamageFactor(player, enemyStats, mods, player.Setup.DamageTypeId);
        var (mean, dist) = CombatModel.HitDamage(player.MinHit, player.MaxHit, player.CritChance, player.CritMultiplier,
            enemyStats.DamageNegationChance, factor, enemyStats.Armour);
        int enemyHp = enemyStats.MaxHitpoints;
        double attacks = AttacksToKill(enemyHp, hit, dist, mean);
        double killSec = attacks * player.AttackInterval / 1000;
        var spawnCtx = new HashSet<string> { ModifierSet.ComponentKey(Entity, "Action") };
        double spawnMs = Math.Max((int)(3000 * (1 + mods.Query("MelvorBase:CombatAction", "PercentSpawnInterval", spawnCtx).Total)
            + mods.Query("MelvorBase:CombatAction", "FlatSpawnInterval", spawnCtx).Total), 250);
        double cycle = killSec + spawnMs / 1000;
        double kills = double.IsFinite(cycle) && cycle > 0 ? 3600 / cycle : 0;
        breakdown.Add(new StatBreakdown("Hit chance", hit,
            $"accuracy {player.AccuracyRating} vs evasion {enemyStats.EvasionRatings.GetValueOrDefault(player.Setup.StanceId)}{(immune ? " (immune!)" : "")}", []));
        breakdown.Add(new StatBreakdown("Damage per landed hit", mean,
            $"roll {player.MinHit}–{player.MaxHit} × {factor:0.###} (damage dealt/taken, resistance {CombatModel.Resistance(player, enemyStats, mods, player.Setup.DamageTypeId):P1}) − armour {enemyStats.Armour}, crit {player.CritChance:P0} × {player.CritMultiplier:0.##}", []));
        breakdown.Add(new StatBreakdown("Attacks per kill", attacks, $"{enemyHp} HP; {player.AttackInterval} ms per attack; respawn {spawnMs} ms", []));

        // Enemy → player, per enemy stance (weighted), per attack (normal attack fills the rest).
        var attacksInfo = new List<EnemyAttackInfo>();
        double expectedPerAttack = 0, enemyHitW = 0;
        int enemyMax = 0;
        double enemyInterval = enemyStats.AttackInterval;
        foreach (var (st, w) in stances)
        {
            var e = CombatModel.Compute(data, EnemySetup(enemy, st, mods));
            bool pImmune = CombatModel.Immune(e, player, mods);
            double q = pImmune ? 0 : CombatModel.HitChance(e, player, mods);
            double f = CombatModel.DamageFactor(e, player, mods, e.Setup.DamageTypeId);
            enemyHitW += q * w / totalW;
            foreach (var (atk, chance) in AttackTable(data, enemy))
            {
                bool avoidable = !(atk.Json.TryGetProperty("IsAvoidable", out var ia) && ia.ValueKind == JsonValueKind.False);
                int hitsCount = 0;
                double perAttack = 0, meanPerHit = 0;
                int maxPerHit = 0;
                foreach (var h in atk.Json.TryGetProperty("Hits", out var hs) ? hs.EnumerateArray() : default(JsonElement.ArrayEnumerator))
                {
                    int count = Math.Max(1, (int)ActionCtx.Num(h, "Count"));
                    var (lo, hi) = HitRange(h, e, player, worstCase: false);
                    var (_, hiWorst) = HitRange(h, e, player, worstCase: true);
                    double m = CombatModel.MeanHitDamage((int)lo, (int)hi, e.CritChance, e.CritMultiplier, player.DamageNegationChance, f, player.Armour);
                    perAttack += count * (avoidable ? q : 1) * m;
                    hitsCount += count;
                    meanPerHit = m;
                    maxPerHit = Math.Max(maxPerHit, (int)Math.Max(hiWorst * (e.CritChance > 0 ? e.CritMultiplier : 1) * f, 1));
                }
                expectedPerAttack += chance * w / totalW * perAttack;
                enemyMax = Math.Max(enemyMax, maxPerHit);
                if (st == stances[0].Stance)
                    attacksInfo.Add(new EnemyAttackInfo(atk.Id, atk.DisplayName ?? atk.Id, chance, hitsCount, avoidable, meanPerHit, maxPerHit,
                        atk.Json.TryGetProperty("OnHitEffects", out var oh) && oh.ValueKind == JsonValueKind.Array
                            ? oh.EnumerateArray().Select(x => x.TryGetProperty("Effect", out var ef) ? EffectName(data, ef) : "?").ToList() : []));
            }
        }
        double fightShare = cycle > 0 && double.IsFinite(cycle) ? killSec / cycle : 0;
        double enemyAttacksPerHour = enemyInterval > 0 ? fightShare * 3_600_000 / enemyInterval : 0;
        double damageTaken = enemyAttacksPerHour * expectedPerAttack;
        double lifesteal = kills * enemyHp * player.Lifesteal;
        breakdown.Add(new StatBreakdown("Enemy hit chance", enemyHitW, $"enemy accuracy vs your evasion for its stance{(stances.Count > 1 ? "s (weighted)" : "")}", []));
        breakdown.Add(new StatBreakdown("Damage taken per hour", damageTaken, $"{enemyAttacksPerHour:0} enemy attacks / h (only while fighting) × {expectedPerAttack:0.##} expected per attack", []));

        // Food, prayer points.
        double food = 0;
        if (l.FoodId is { } fid && data.Get("Item", fid) is { } fo)
        {
            var (heal, _, pres) = SurvivalInfo.FoodStats(mods, Entity, fo);
            food = heal > 0 ? Math.Max(0, damageTaken - lifesteal) / heal * (1 - pres) : 0;
        }
        // Prayers cost points per attack turn of the player or of the enemy (Prayer.ConsumesOn AttackTurn).
        double prayerPoints = 0, playerTurnsPerHour = player.AttackInterval > 0 ? fightShare * 3_600_000 / player.AttackInterval : 0;
        foreach (var p in l.Prayers)
            if (data.Get("Prayer", p) is { } prayer && prayer.Json.TryGetProperty("Cost", out var cost))
                prayerPoints += ActionCtx.Num(cost, "Quantity") * (PrayerOnPlayerTurn(prayer) ? playerTurnsPerHour : enemyAttacksPerHour);

        // XP: per point of damage dealt (an enemy's HP per kill) × the stance's XP per damage, with XP modifiers.
        var xpBy = new Dictionary<string, double>(StringComparer.Ordinal);
        if (data.Get("AttackStance", player.Setup.StanceId) is { } so && so.Json.TryGetProperty("ExperienceGain", out var gains))
            foreach (var g in gains.EnumerateArray())
            {
                string? skill = g.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null;
                if (skill is null) continue;
                var ctx = new HashSet<string> { ModifierSet.ComponentKey(skill, "Experience") };
                var from = new HashSet<string> { ModifierSet.ComponentKey(Entity, "ExperienceGain"), $"CombatStyle={player.StyleId}", $"AttackStance={player.Setup.StanceId}" };
                double pct = mods.Query("MelvorBase:Experience", "PercentXPGained", ctx, from, "GlobalPercentXpGained").Total;
                // Per damage dealt by attacks, plus a kill bonus of (4 × base armour + 50 × base ward) × the same rate (CombatExperienceStats).
                xpBy[skill] = kills * (enemyHp + 4.0 * enemyStats.BaseArmour + 50.0 * enemyStats.BaseMaxWard) * ActionCtx.Num(g, "ExperiencePerDamage") * (1 + pct);
            }

        return new FightResult(enemy.Id, enemy.DisplayName ?? enemy.Id, enemy.Icon, combatLevel, enemyHp,
            hit, (int)Math.Max(player.MinHit * factor - enemyStats.Armour, 1), (int)Math.Max(player.MaxHit * factor - enemyStats.Armour, 1), mean, attacks, killSec,
            spawnMs / 1000, kills, xpBy.Values.Sum(), xpBy, enemyHitW, enemyMax, enemyAttacksPerHour, damageTaken, lifesteal, food, prayerPoints, immune,
            attacksInfo, Drops(enemy, kills, mods), player, enemyStats, breakdown);
    }

    /// <summary>
    /// A seeded engine run with unlimited food and supplies, until <paramref name="minDone"/> kills (or
    /// dungeon completions when the area is a dungeon) or <paramref name="maxHours"/>; rates per hour.
    /// </summary>
    public static RunSummary Summarize(CombatSetupInput input, long minDone, double maxHours, int seed = 12345)
    {
        bool dungeon = input.Area?.Type == "Dungeon";
        var engine = new CombatEngine(input with { Food = input.Food is { } f ? f with { Count = null } : null, Supplies = null }, seed);
        engine.Run(e => (dungeon ? e.Tally.Dungeons : e.Tally.Kills) >= minDone, (long)(maxHours * CombatEngine.TicksPerHour));
        var t = engine.Tally;
        double h = Math.Max(t.Hours, 1e-9);
        return new RunSummary(t.Kills / h, t.Dungeons / h, t.Xp.Values.Sum() / h, t.Xp.ToDictionary(kv => kv.Key, kv => kv.Value / h),
            t.DamageTaken.Values.Sum() / h, t.FoodEaten / h, t.Deaths / h, t.PrayerPoints / h,
            t.Used.ToDictionary(kv => kv.Key, kv => kv.Value / h), t.ExpectedDrops.ToDictionary(kv => kv.Key, kv => kv.Value / h),
            t.DropEvents.ToDictionary(kv => kv.Key, kv => kv.Value / h), t.Hours, t.OutOfSuppliesHint(engine), t.PrayerXp / h,
            t.BigHits / h, input.Food?.ItemId, (t.EnemyAttacks - t.EnemyHits) / h);
    }

    /// <summary>
    /// Runs against several enemies merged as one kill of each in turn (a Slayer master's tasks: the enemy is picked
    /// uniformly and the task length doesn't depend on it, so in the long run every enemy gets as many kills): a kill of
    /// enemy i takes 1 / kills-per-hour(i) hours, and every rate is Σ rate(i) × time(i) ÷ Σ time(i). A run without kills
    /// makes the mix stall (no kills; its CantAttack, if any).
    /// </summary>
    public static RunSummary MergeMix(IReadOnlyList<RunSummary> runs)
    {
        if (runs.Count == 1) return runs[0];
        double hours = runs.Sum(r => r.Hours);
        if (runs.Count == 0 || runs.Any(r => r.KillsPerHour <= 0))
        {
            var stuck = runs.FirstOrDefault(r => r.KillsPerHour <= 0);
            return new RunSummary(0, 0, 0, new Dictionary<string, double>(), 0, 0, 0, 0, new Dictionary<string, double>(), new Dictionary<string, double>(),
                new Dictionary<string, double>(), hours, stuck?.CantAttack);
        }
        var time = runs.Select(r => 1 / r.KillsPerHour).ToList();
        double total = time.Sum();
        double Avg(Func<RunSummary, double> f) => runs.Select((r, i) => f(r) * time[i]).Sum() / total;
        Dictionary<string, double> AvgMap(Func<RunSummary, IReadOnlyDictionary<string, double>> f)
        {
            var m = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 0; i < runs.Count; i++)
                foreach (var (k, v) in f(runs[i])) m[k] = m.GetValueOrDefault(k) + v * time[i] / total;
            return m;
        }
        var xp = AvgMap(r => r.XpBySkill);
        return new RunSummary(runs.Count / total, 0, xp.Values.Sum(), xp, Avg(r => r.DamageTakenPerHour), Avg(r => r.FoodPerHour),
            Avg(r => r.DeathsPerHour), Avg(r => r.PrayerPointsPerHour), AvgMap(r => r.UsedPerHour), AvgMap(r => r.DropsPerHour),
            AvgMap(r => r.DropEventsPerHour), hours, runs.Select(r => r.CantAttack).FirstOrDefault(c => c is not null),
            Avg(r => r.PrayerXpPerHour), Avg(r => r.BigHitsPerHour), runs[0].Food, Avg(r => r.EvadesPerHour));
    }

    /// <summary>Prayer.ConsumesOn: AttackTurn of the player (true) or of the enemy.</summary>
    public static bool PrayerOnPlayerTurn(GameObject prayer) =>
        prayer.Json.TryGetProperty("ConsumesOn", out var co) && co.TryGetProperty("Data", out var cd)
        && cd.TryGetProperty("Character", out var ch) && ActionCtx.Str(ch, "Component") == "Player";

    /// <summary>
    /// The fight run through <see cref="CombatEngine"/> (seeded, so the same inputs give the same numbers):
    /// kill time, XP, damage taken, food, prayer points, runes and ammo come from the run; the per-hit
    /// numbers, max hit and stat breakdowns from <paramref name="analytic"/>. Unlimited food.
    /// </summary>
    public static FightResult Simulate(FightResult analytic, CombatSetupInput input, long minKills, double maxHours, int seed = 12345,
        CancellationToken cancel = default)
    {
        var engine = new CombatEngine(input with { Food = input.Food is { } f ? f with { Count = null } : null }, seed);
        long maxTicks = (long)(maxHours * CombatEngine.TicksPerHour);
        // A cancelled caller stops mid-fight: a long fight would otherwise keep a worker (and its memory) busy after the job was replaced.
        engine.Run(e => e.Tally.Kills >= minKills || cancel.IsCancellationRequested, maxTicks);
        cancel.ThrowIfCancellationRequested();
        var t = engine.Tally;
        double h = Math.Max(t.Hours, 1e-9);
        double kills = t.Kills / h;
        var lootCtx = new HashSet<string> { ModifierSet.ComponentKey(Entity, "Loot") };
        var notes = new List<string>();
        foreach (var (k, ticks) in t.Uptime.OrderByDescending(kv => kv.Value))
        {
            string side = k.StartsWith("player:") ? "you" : "enemy";
            string id = k[(k.IndexOf(':') + 1)..];
            var def = CombatDefs.Of(input.Data).Effect(id);
            double fight = Math.Max(t.FightTicks, 1);
            notes.Add($"{def?.Name ?? id} on {side}: up {Math.Min(1, ticks / fight):P0} of fight time, applied {t.Applied.GetValueOrDefault(k) / h:N0}/h");
        }
        foreach (var (cause, dmg) in t.DamageDealt.Where(kv => kv.Key != "Attacks")) notes.Add($"{cause} dealt {dmg / h:N0} damage/h");
        foreach (var (cause, dmg) in t.DamageTaken.Where(kv => kv.Key != "Attacks")) notes.Add($"{cause} hit you for {dmg / h:N0}/h");
        notes.AddRange(engine.Skipped.Select(s => "Not modelled (condition): " + s));
        return analytic with
        {
            HitChance = t.PlayerAttacks > 0 ? (double)t.PlayerHits / t.PlayerAttacks : analytic.HitChance,
            AttacksPerKill = t.Kills > 0 ? (double)t.PlayerAttacks / t.Kills : double.PositiveInfinity,
            KillSeconds = t.Kills > 0 ? t.FightTicks / CombatEngine.TicksPerSecond / t.Kills : double.PositiveInfinity,
            KillsPerHour = kills,
            XpPerHour = t.Xp.Values.Sum() / h,
            XpBySkill = t.Xp.ToDictionary(kv => kv.Key, kv => kv.Value / h),
            EnemyHitChance = t.EnemyAttacks > 0 ? (double)t.EnemyHits / t.EnemyAttacks : 0,
            EnemyAttacksPerHour = t.EnemyAttacks / h,
            DamageTakenPerHour = t.DamageTaken.Values.Sum() / h,
            LifestealPerHour = t.Healed.GetValueOrDefault("Lifesteal") / h,
            FoodPerHour = t.FoodEaten / h,
            PrayerPointsPerHour = t.PrayerPoints / h,
            Drops = Drops(input.Enemy, kills, engine.BaseModifiers),
            DeathsPerHour = t.Deaths / h,
            Simulated = true,
            EffectNotes = notes,
            SimulatedHours = t.Hours,
            UsedPerHour = t.Used.ToDictionary(kv => kv.Key, kv => kv.Value / h),
            PrayerXpPerHour = t.PrayerXp / h,
        };
    }

    private static string EffectName(GameData data, JsonElement effect)
    {
        string? id = effect.ValueKind == JsonValueKind.String ? effect.GetString()
            : effect.ValueKind == JsonValueKind.Object && effect.TryGetProperty("Data", out var d) ? ActionCtx.Str(d, "Effect") : null;
        if (id is null) return effect.ValueKind == JsonValueKind.Object ? (ActionCtx.Str(effect, "Type") ?? "effect").Replace("MelvorBase:", "") : "effect";
        foreach (var t in new[] { "DamageOverTimeEffect", "StunEffect", "TurnCountingEffect", "StackingEffect", "EndOfTurnDamageEffect", "AttackChargingEffect", "AttackCountingEffect" })
            if (data.Get(t, id) is { } o) return o.DisplayName ?? id;
        return id.Replace("MelvorBase:", "");
    }

    /// <summary>Expected drops per hour: fixed items/currencies every kill, item tables at their chance (weighted).</summary>
    public static IReadOnlyList<ItemRate> Drops(GameObject enemy, double killsPerHour, ModifierSet? mods = null) =>
        enemy.Json.TryGetProperty("Drops", out var d) && d.ValueKind == JsonValueKind.Object ? Drops(d, killsPerHour, mods) : [];

    /// <summary>Expected items from a drop block (enemy Drops or a dungeon's Rewards) rolled <paramref name="rollsPerHour"/> times an hour.</summary>
    public static IReadOnlyList<ItemRate> Drops(JsonElement d, double killsPerHour, ModifierSet? mods = null)
    {
        // CombatLootComponent.ProvideDrops: one item-doubling roll per kill for all items, buriable doubling per item, currency doubling.
        var lootCtx = new HashSet<string> { ModifierSet.ComponentKey(Entity, "Loot") };
        double itemX = 1 + Math.Clamp(mods?.Query("MelvorBase:CombatLoot", "ItemDoublingChance", lootCtx).Total ?? 0, 0, 1);
        double currencyX = 1 + Math.Clamp(mods?.Query("MelvorBase:CombatLoot", "CurrencyDoublingChance", lootCtx).Total ?? 0, 0, 1);
        var rates = new Dictionary<string, (double PerHour, double Chance, int Qty, string When)>(StringComparer.Ordinal);
        void Add(string id, double perKill, double chance, int qty, string when)
        {
            var prev = rates.GetValueOrDefault(id);
            rates[id] = (prev.PerHour + perKill * killsPerHour, Math.Max(prev.Chance, chance), Math.Max(prev.Qty, qty), prev.When ?? when);
        }
        double Avg(JsonElement x) => (ActionCtx.Num(x, "MinQuantity") + ActionCtx.Num(x, "MaxQuantity")) / 2;
        if (d.TryGetProperty("FixedItems", out var fi))
            foreach (var x in fi.EnumerateArray()) if (ActionCtx.Str(x, "Item") is { } id) Add(id, Avg(x) * itemX, 1, (int)ActionCtx.Num(x, "MaxQuantity"), "every kill");
        if (d.TryGetProperty("FixedCurrencies", out var fc))
            foreach (var x in fc.EnumerateArray()) if (ActionCtx.Str(x, "Currency") is { } id) Add(id, Avg(x) * currencyX, 1, (int)ActionCtx.Num(x, "MaxQuantity"), "every kill");
        if (d.TryGetProperty("ItemTables", out var it))
            foreach (var t in it.EnumerateArray())
            {
                double chance = ActionCtx.Num(t, "Chance");
                if (!t.TryGetProperty("Table", out var tab)) continue;
                double total = tab.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
                foreach (var x in tab.EnumerateArray())
                    if (ActionCtx.Str(x, "Item") is { } id && total > 0)
                    {
                        double share = chance * ActionCtx.Num(x, "Weight") / total;
                        Add(id, share * Avg(x) * itemX, share, (int)ActionCtx.Num(x, "MaxQuantity"), "drop");
                    }
            }
        return rates.Select(kv => new ItemRate(kv.Key, kv.Value.PerHour, kv.Value.Chance, kv.Value.Qty, kv.Value.When)).OrderByDescending(r => r.PerHour).ToList();
    }
}
