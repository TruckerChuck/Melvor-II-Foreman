using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Everything that goes into one combatant's stats. Component: "Player" or "Enemy" (the modifier
/// context Combat/Player or Combat/Enemy). Base stats are the summed CombatStat values of the gear
/// (or the enemy's own stats, plus a spell's stats for magic).
/// </summary>
public sealed record CombatantSetup(
    string Component, string StanceId, IReadOnlyDictionary<string, int> Levels, IReadOnlyDictionary<string, double> BaseStats,
    IReadOnlyDictionary<string, int> PowerRatings, IReadOnlyDictionary<string, int> ProtectionRatings,
    string ElementId, string DamageTypeId, int AreaDarkness, ModifierSet Mods);

/// <summary>One combatant's computed stats (CharacterStats), with a breakdown of what went into them.</summary>
public sealed record CombatantStats(
    CombatantSetup Setup, string StyleId, IReadOnlyDictionary<string, int> Levels, IReadOnlyDictionary<string, double> Stats,
    int AccuracyRating, IReadOnlyDictionary<string, int> EvasionRatings, int MaxHit, int MinHit, double AttackInterval,
    int MaxHitpoints, int MaxWard, int Armour, int BaseArmour, int BaseMaxWard, double Lifesteal, double CritChance, double CritMultiplier,
    int DarknessPenalty, double PercentDamageDealt, double PercentDamageTaken, double DamageNegationChance,
    IReadOnlyDictionary<string, int> Power, IReadOnlyDictionary<string, int> Protection, IReadOnlyList<StatBreakdown> Breakdown,
    int BaseMaxHitpoints = 0);

/// <summary>
/// The game's combat stat formulas (CharacterStats, TargetCharacterStats, CharacterComponent; 0.11.6).
/// Styles, stances, levels and stats are data: a style names its accuracy/evasion level mix, max hit
/// formula and armour/ward/lifesteal/interval stats; a stance names its accuracy and evasion stats.
/// </summary>
public static class CombatModel
{
    public const string CharacterStats = "MelvorBase:Character";
    /// <summary>Darkness past light at which accuracy is gone: −5 % per point, at most 20 points.</summary>
    public const int MaxDarkness = 20;
    public const string TargetStats = "MelvorBase:Target";

    private static string Ctx(string component) => ModifierSet.ComponentKey("MelvorBase:Combat", component);

    /// <summary>CharacterModifierContext: component, style, stance, plus level/stat/damage type/element.</summary>
    /// <remarks>Built once per combination and shared (read-only): the loadout search asks for the same few thousands of times.</remarks>
    private static HashSet<string> Context(string component, string style, string stance, string element,
        string? level = null, string? stat = null, string? damageType = null) =>
        ContextCache.GetOrAdd((component, style, stance, element, level, stat, damageType), static k =>
        {
            var c = new HashSet<string>(StringComparer.Ordinal) { Ctx(k.Component), $"CombatStyle={k.Style}", $"AttackStance={k.Stance}", $"Element={k.Element}" };
            if (k.Level is not null) c.Add($"CombatLevel={k.Level}");
            if (k.Stat is not null) c.Add($"CombatStat={k.Stat}");
            if (k.DamageType is not null) c.Add($"DamageType={k.DamageType}");
            return c;
        });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Component, string Style, string Stance, string Element,
        string? Level, string? Stat, string? DamageType), HashSet<string>> ContextCache = new();

    public static CombatantStats Compute(GameData data, CombatantSetup s) =>
        ComputeCore(data, s, includeBreakdown: true, onlyEvasionStance: null, onlyPowerType: null, onlyProtectionType: null);

    /// <summary>
    /// Fast path for screening and simulation: skips <see cref="StatBreakdown"/> formatting and optional unused
    /// evasion stances or damage types, while computing identical numeric stats.
    /// </summary>
    public static CombatantStats ComputeFast(GameData data, CombatantSetup s,
        string? onlyEvasionStance = null, string? onlyPowerType = null, string? onlyProtectionType = null) =>
        ComputeCore(data, s, includeBreakdown: false, onlyEvasionStance, onlyPowerType, onlyProtectionType);

    private static CombatantStats ComputeCore(GameData data, CombatantSetup s, bool includeBreakdown,
        string? onlyEvasionStance, string? onlyPowerType, string? onlyProtectionType)
    {
        var meta = CombatMeta.Of(data);
        if (!meta.Stances.TryGetValue(s.StanceId, out var stance))
            throw new ArgumentException($"Unknown stance {s.StanceId}");
        string style = stance.StyleId;
        var styleDef = meta.Styles[style];
        var mods = s.Mods;
        List<StatBreakdown>? breakdown = includeBreakdown ? new List<StatBreakdown>(6) : null;
        HashSet<string> Base(string? level = null, string? stat = null, string? dt = null) => Context(s.Component, style, s.StanceId, s.ElementId, level, stat, dt);
        double QT(string name, HashSet<string> ctx) => mods.QueryTotal(CharacterStats, name, ctx);
        ModifierTotal Q(string name, HashSet<string> ctx) => mods.Query(CharacterStats, name, ctx);

        // Levels: base + FlatCombatLevel.
        var levels = new Dictionary<string, int>(meta.CombatLevelIds.Length, StringComparer.Ordinal);
        foreach (var lvlId in meta.CombatLevelIds)
            levels[lvlId] = s.Levels.GetValueOrDefault(lvlId, 1) + (int)QT("FlatCombatLevel", Base(level: lvlId));

        // Combat stats: round((base + flat) × (1 + %)) unless a percent stat; ≥ 0 unless negatives allowed.
        var stats = new Dictionary<string, double>(meta.CombatStats.Length, StringComparer.Ordinal);
        foreach (var cs in meta.CombatStats)
        {
            double b = s.BaseStats.GetValueOrDefault(cs.Id);
            var ctx = Base(stat: cs.Id);
            double v = (b + QT("FlatCombatStatValue", ctx)) * (1 + QT("PercentCombatStatValue", ctx));
            if (!cs.IsPercent) v = Math.Round(v);
            if (!cs.AllowNegative) v = Math.Max(0, v);
            stats[cs.Id] = v;
        }
        static double SumLevels(CombatMeta.LevelRatio[] ratios, Dictionary<string, int> lvls)
        {
            double sum = 0;
            foreach (var r in ratios) sum += lvls.GetValueOrDefault(r.LevelId) * r.Ratio;
            return sum;
        }

        var all = Base();
        int darkness = (int)(s.AreaDarkness * (1 + QT("PercentDarkness", all)) + QT("FlatDarkness", all) - QT("FlatLight", all));
        double darkFactor = 1 - 0.05 * Math.Clamp(darkness, 0, MaxDarkness);

        // Accuracy with this stance.
        double accLevel = SumLevels(styleDef.AccuracyLevels, levels);
        string accStat = stance.AccuracyStat;
        int baseAcc = (int)Math.Floor((accLevel + 9) * (stats.GetValueOrDefault(accStat) + 64));
        int accuracy;
        if (includeBreakdown)
        {
            var pctAcc = Q("PercentAccuracyRating", all);
            accuracy = Math.Max((int)(Math.Floor(baseAcc * (1 + pctAcc.Total)) * darkFactor), 1);
            breakdown!.Add(new StatBreakdown("Accuracy rating", accuracy,
                $"⌊({accLevel:0.#} level + 9) × ({stats.GetValueOrDefault(accStat):0} {Short(data, accStat)} + 64)⌋ = {baseAcc}, × (1 + %){(darkness > 0 ? $", darkness −{5 * Math.Clamp(darkness, 0, MaxDarkness)} %" : "")}",
                [ModifierPart.From("PercentAccuracyRating", pctAcc)]));
        }
        else
            accuracy = Math.Max((int)(Math.Floor(baseAcc * (1 + QT("PercentAccuracyRating", all))) * darkFactor), 1);

        // Evasion against every attacker stance (or just the opponent's stance on the fast path).
        var evasion = new Dictionary<string, int>(onlyEvasionStance is not null ? 1 : meta.StanceList.Length, StringComparer.Ordinal);
        void AddEvasion(CombatMeta.StanceDef st)
        {
            double evLevel = meta.Styles.TryGetValue(st.StyleId, out var stStyle) ? SumLevels(stStyle.EvasionLevels, levels) : 0;
            int baseEv = (int)Math.Floor((evLevel + 9) * (stats.GetValueOrDefault(st.EvasionStat) + 64));
            var ectx = Context(s.Component, st.StyleId, st.Id, s.ElementId);
            evasion[st.Id] = Math.Max((int)(Math.Floor(baseEv * (1 + QT("PercentEvasionRating", ectx)) + QT("FlatEvasionRating", ectx)) * darkFactor), 1);
        }
        if (onlyEvasionStance is not null && meta.Stances.TryGetValue(onlyEvasionStance, out var onlySt))
            AddEvasion(onlySt);
        else
            foreach (var st in meta.StanceList) AddEvasion(st);

        // Max/min hit (style formula), interval, HP, ward, armour, lifesteal, crits.
        int baseMax = BaseMaxHit(styleDef, stats, levels);
        int maxHit, minHit, maxHp;
        double interval, crit, critMult, dealtTotal, takenTotal, negationTotal;
        int baseInterval = (int)stats.GetValueOrDefault(styleDef.AttackIntervalStat);
        string hpLevel = styleDef.MaxHitpointsLevel;
        int baseHp = levels.GetValueOrDefault(hpLevel, 10) * 10;
        if (includeBreakdown)
        {
            var flatMax = Q("FlatMaxHit", all); var pctMax = Q("PercentMaxHit", all); var tri = Q("MaxHitCombatTriangle", all);
            maxHit = Math.Max((int)Math.Floor((baseMax * (1 + pctMax.Total) + flatMax.Total) * (1 + tri.Total)), 1);
            breakdown!.Add(new StatBreakdown("Max hit", maxHit, $"⌊({baseMax} × (1 + %) + flat) × (1 + combat triangle)⌋",
                [ModifierPart.From("PercentMaxHit", pctMax), ModifierPart.From("FlatMaxHit", flatMax), ModifierPart.From("MaxHitCombatTriangle", tri)]));
            var flatMin = Q("FlatMinHit", all); var minOfMax = Q("MinHitBasedOnMaxHit", all);
            minHit = Math.Clamp((int)Math.Floor(1 + flatMin.Total + maxHit * minOfMax.Total), 1, maxHit);
            breakdown.Add(new StatBreakdown("Min hit", minHit, "clamp(⌊1 + flat + max hit × %⌋, 1, max hit)",
                [ModifierPart.From("FlatMinHit", flatMin), ModifierPart.From("MinHitBasedOnMaxHit", minOfMax)]));
            var flatI = Q("FlatAttackInterval", all); var pctI = Q("PercentAttackInterval", all);
            interval = Math.Max(Math.Floor(baseInterval * (1 + pctI.Total) + flatI.Total), 250);
            breakdown.Add(new StatBreakdown("Attack interval", interval, $"max(⌊{baseInterval} × (1 + %) + flat⌋, 250) ms",
                [ModifierPart.From("PercentAttackInterval", pctI), ModifierPart.From("FlatAttackInterval", flatI)]));
            var flatHp = Q("FlatMaxHitpoints", all); var pctHp = Q("PercentMaxHitpoints", all);
            maxHp = Math.Max((int)Math.Floor(baseHp * (1 + pctHp.Total) + flatHp.Total), 1);
            breakdown.Add(new StatBreakdown("Max hitpoints", maxHp, $"{levels.GetValueOrDefault(hpLevel, 10)} × 10 × (1 + %) + flat",
                [ModifierPart.From("PercentMaxHitpoints", pctHp), ModifierPart.From("FlatMaxHitpoints", flatHp)]));
            var critC = Q("FlatCriticalHitChance", all); var critM = Q("FlatCriticalHitMultiplier", all);
            crit = Math.Clamp(critC.Total, 0, 1); critMult = Math.Max(1.5 + critM.Total, 1);
            breakdown.Add(new StatBreakdown("Critical hit", crit, $"{crit:P0} chance, × {critMult:0.##} damage",
                [ModifierPart.From("FlatCriticalHitChance", critC), ModifierPart.From("FlatCriticalHitMultiplier", critM)]));
            var dealt = Q("PercentDamageDealt", all); var taken = Q("PercentDamageTaken", all); var negation = Q("AttackDamageNegationChance", all);
            dealtTotal = dealt.Total; takenTotal = taken.Total; negationTotal = negation.Total;
            breakdown.Add(new StatBreakdown("Damage dealt / taken", dealtTotal, $"dealt {Pct(dealtTotal)}, taken {Pct(takenTotal)}, negate a hit {negationTotal:P0}",
                [ModifierPart.From("PercentDamageDealt", dealt), ModifierPart.From("PercentDamageTaken", taken), ModifierPart.From("AttackDamageNegationChance", negation)]));
        }
        else
        {
            maxHit = Math.Max((int)Math.Floor((baseMax * (1 + QT("PercentMaxHit", all)) + QT("FlatMaxHit", all)) * (1 + QT("MaxHitCombatTriangle", all))), 1);
            minHit = Math.Clamp((int)Math.Floor(1 + QT("FlatMinHit", all) + maxHit * QT("MinHitBasedOnMaxHit", all)), 1, maxHit);
            interval = Math.Max(Math.Floor(baseInterval * (1 + QT("PercentAttackInterval", all)) + QT("FlatAttackInterval", all)), 250);
            maxHp = Math.Max((int)Math.Floor(baseHp * (1 + QT("PercentMaxHitpoints", all)) + QT("FlatMaxHitpoints", all)), 1);
            crit = Math.Clamp(QT("FlatCriticalHitChance", all), 0, 1);
            critMult = Math.Max(1.5 + QT("FlatCriticalHitMultiplier", all), 1);
            dealtTotal = QT("PercentDamageDealt", all);
            takenTotal = QT("PercentDamageTaken", all);
            negationTotal = QT("AttackDamageNegationChance", all);
        }
        string wardStat = styleDef.MaxWardStat, armourStat = styleDef.ArmourStat;
        int maxWard = (int)stats.GetValueOrDefault(wardStat), armour = Math.Max((int)stats.GetValueOrDefault(armourStat), 0);
        int baseArmour = Math.Max((int)s.BaseStats.GetValueOrDefault(armourStat), 0), baseWard = Math.Max((int)s.BaseStats.GetValueOrDefault(wardStat), 0);
        double lifesteal = QT("DisableLifesteal", all) > 0 ? 0 : stats.GetValueOrDefault(styleDef.LifestealStat);

        // Power / protection ratings per damage type (or just the active fight's types on the fast path).
        var power = new Dictionary<string, int>(onlyPowerType is not null ? 1 : meta.DamageTypeIds.Length, StringComparer.Ordinal);
        var protection = new Dictionary<string, int>(onlyProtectionType is not null ? 1 : meta.DamageTypeIds.Length, StringComparer.Ordinal);
        if (onlyPowerType is not null)
        {
            var dctx = Base(dt: onlyPowerType);
            power[onlyPowerType] = Math.Max((int)((s.PowerRatings.GetValueOrDefault(onlyPowerType) + QT("FlatPowerRating", dctx)) * (1 + QT("PercentPowerRating", dctx))), 1);
        }
        else
        {
            foreach (var dt in meta.DamageTypeIds)
            {
                var dctx = Base(dt: dt);
                power[dt] = Math.Max((int)((s.PowerRatings.GetValueOrDefault(dt) + QT("FlatPowerRating", dctx)) * (1 + QT("PercentPowerRating", dctx))), 1);
            }
        }
        if (onlyProtectionType is not null)
        {
            var dctx = Base(dt: onlyProtectionType);
            protection[onlyProtectionType] = Math.Max((int)((s.ProtectionRatings.GetValueOrDefault(onlyProtectionType) + QT("FlatProtectionRating", dctx)) * (1 + QT("PercentProtectionRating", dctx))), 1);
        }
        else
        {
            foreach (var dt in meta.DamageTypeIds)
            {
                var dctx = Base(dt: dt);
                protection[dt] = Math.Max((int)((s.ProtectionRatings.GetValueOrDefault(dt) + QT("FlatProtectionRating", dctx)) * (1 + QT("PercentProtectionRating", dctx))), 1);
            }
        }

        return new CombatantStats(s, style, levels, stats, accuracy, evasion, maxHit, minHit, interval, maxHp, Math.Max(maxWard, 0), armour,
            baseArmour, baseWard, lifesteal, crit, critMult, darkness, dealtTotal, takenTotal, Math.Clamp(negationTotal, 0, 1), power, protection,
            breakdown ?? (IReadOnlyList<StatBreakdown>)[], baseHp);
    }

    private static string Pct(double v) => $"{(v >= 0 ? "+" : "")}{v * 100:0.#} %";
    private static string Short(GameData data, string stat) => data.Get("CombatStat", stat)?.DisplayName ?? stat;

    /// <summary>The style's MaxHitFormula: StrengthBonus (melee/ranged) or DamageBonus (magic).</summary>
    private static int BaseMaxHit(CombatMeta.StyleDef style, IReadOnlyDictionary<string, double> stats, IReadOnlyDictionary<string, int> levels)
    {
        double l = 0;
        foreach (var r in style.MaxHitLevels) l += levels.GetValueOrDefault(r.LevelId) * r.Ratio;
        switch (style.MaxHitType)
        {
            case "MelvorBase:StrengthBonus":
                double str = stats.GetValueOrDefault(style.StrengthBonusStat);
                return (int)Math.Floor(22 + l + (l + 17) * str / 64);
            case "MelvorBase:DamageBonus":
                double spell = stats.GetValueOrDefault(style.MaxHitStat);
                double bonus = stats.GetValueOrDefault(style.DamageBonusStat);
                return (int)Math.Floor(spell * (1 + bonus) * (1 + (l + 1) / 200));
            default:
                return 1;
        }
    }

    /// <summary>TargetCharacterStats context: the defender with the attacker's style, stance and element.</summary>
    private static HashSet<string> DefenderContext(CombatantStats attacker, CombatantStats defender) =>
        Context(defender.Setup.Component, attacker.StyleId, attacker.Setup.StanceId, attacker.Setup.ElementId);

    /// <summary>A ≥ E ? 1 − E/(2A) : A/(2E), + flat hit chance (attacker context), clamped.</summary>
    public static double HitChance(CombatantStats attacker, CombatantStats defender, ModifierSet mods)
    {
        int a = attacker.AccuracyRating, e = defender.EvasionRatings.GetValueOrDefault(attacker.Setup.StanceId, 1);
        double h = a >= e ? 1 - e / 2.0 / a : a / 2.0 / e;
        var actx = Context(attacker.Setup.Component, attacker.StyleId, attacker.Setup.StanceId, attacker.Setup.ElementId);
        return Math.Clamp(h + mods.QueryTotal(TargetStats, "FlatHitChance", actx), 0, 1);
    }

    /// <summary>clamp(clamp((P/(power + P) + flat) × (1 + %), 0, 0.7) × (1 + triangle), 0, 1).</summary>
    public static double Resistance(CombatantStats attacker, CombatantStats defender, ModifierSet mods, string damageType)
    {
        var ctx = DefenderContext(attacker, defender);
        int p = attacker.Power.GetValueOrDefault(damageType, 1), d = defender.Protection.GetValueOrDefault(damageType, 1);
        double r = Math.Clamp(((double)d / (p + d) + mods.QueryTotal(TargetStats, "FlatResistance", ctx))
            * (1 + mods.QueryTotal(TargetStats, "PercentResistance", ctx)), 0, 0.7);
        return Math.Clamp(r * (1 + mods.QueryTotal(TargetStats, "ResistanceCombatTriangle", ctx)), 0, 1);
    }

    /// <summary>TargetCharacterStats.PercentDamageTakenFrom (any damage from this attacker).</summary>
    public static double TakenFrom(CombatantStats attacker, CombatantStats defender, ModifierSet mods) =>
        mods.QueryTotal(TargetStats, "PercentDamageTakenFrom", DefenderContext(attacker, defender));

    /// <summary>TargetCharacterStats.PercentDamageTakenFromAttacks (attacks only, not effects).</summary>
    public static double TakenFromAttacks(CombatantStats attacker, CombatantStats defender, ModifierSet mods) =>
        mods.QueryTotal(TargetStats, "PercentDamageTakenFromAttacks", DefenderContext(attacker, defender));

    /// <summary>A Character stat of this combatant not kept in <see cref="CombatantStats"/> (reflect, double ward damage…).</summary>
    public static double Stat(CombatantStats c, ModifierSet mods, string name) =>
        mods.QueryTotal(CharacterStats, name, Context(c.Setup.Component, c.StyleId, c.Setup.StanceId, c.Setup.ElementId));

    /// <summary>A CombatEffectStats value for an effect on (or from) this combatant: AvoidanceChance, PercentDamageTaken, EffectLifesteal.</summary>
    public static double EffectStat(CombatantStats c, ModifierSet mods, string name, string effectId) =>
        mods.QueryTotal("MelvorBase:CombatEffect", name, new HashSet<string> { Ctx(c.Setup.Component), $"Effect={effectId}" });

    /// <summary>Damage multiplier before armour: (1 + dealt) × (1 + taken + taken-from + taken-from-attacks) × (1 − resistance).</summary>
    public static double DamageFactor(CombatantStats attacker, CombatantStats defender, ModifierSet mods, string damageType)
    {
        var ctx = DefenderContext(attacker, defender);
        double taken = defender.PercentDamageTaken + mods.QueryTotal(TargetStats, "PercentDamageTakenFrom", ctx)
            + mods.QueryTotal(TargetStats, "PercentDamageTakenFromAttacks", ctx);
        return (1 + attacker.PercentDamageDealt) * (1 + taken) * (1 - Resistance(attacker, defender, mods, damageType));
    }

    /// <summary>The defender is immune to this attacker (ImmunityFrom).</summary>
    public static bool Immune(CombatantStats attacker, CombatantStats defender, ModifierSet mods) =>
        mods.QueryTotal(TargetStats, "ImmunityFrom", DefenderContext(attacker, defender)) > 0;

    /// <summary>
    /// Expected landed hits to kill (CombatEngine.PerformAttack / ModifyAttackDamage), in phases: the target's ward (each
    /// landed hit deals × (1 − ward/maxWard) and strips 1, from full: ≈ (W+1)/2 hits lost), then armour (subtracted until a
    /// hit's damage after armour reaches the armour, which breaks it for the rest of the target's life: a geometric wait
    /// at the per-hit chance), then the rest without armour. Hits roll uniformly in [min, max] with crits and negation (a
    /// negated hit counts as a landed hit dealing 0). No overkill term. <paramref name="meanOn"/>: mean damage per landed
    /// hit with armour on (as <see cref="HitDamage"/>). Ranks loadouts like the exact two-state DP over the target's HP
    /// (Spearman ≥ 0.997 over 10 reference fights), a few % low in absolute terms.
    /// </summary>
    public static double LandedHitsToKill(int min, int max, double critChance, double critMult, double negation, double factor,
        int armour, int maxWard, int hp, out double meanOn)
    {
        double on = 0, off = 0, breaks = 0;
        int hi = Math.Max(min, max);
        int n = Math.Max(1, hi - min + 1);
        double invN = (1 - negation) / n;
        double wNormal = (1 - critChance) * invN;
        double wCrit = critChance * invN;
        for (int x = min; x <= hi; x++)
        {
            if (wNormal > 0)
            {
                int dOn = (int)Math.Max(x * factor - armour, 1);
                on += wNormal * dOn;
                off += wNormal * (int)Math.Max(x * factor, 1);
                if (armour > 0 && dOn >= armour) breaks += wNormal;
            }
            if (wCrit > 0)
            {
                int roll = (int)(x * critMult);
                int dOn = (int)Math.Max(roll * factor - armour, 1);
                on += wCrit * dOn;
                off += wCrit * (int)Math.Max(roll * factor, 1);
                if (armour > 0 && dOn >= armour) breaks += wCrit;
            }
        }
        meanOn = on;
        if (off <= 0 || hp <= 0) return hp <= 0 ? 0 : double.PositiveInfinity;
        double hits = 0, left = hp;
        // Ward: W landed hits from full ward down (armour stays on: hits under ward rarely reach it).
        for (int ward = Math.Max(0, maxWard); ward > 0 && left > 0; ward--)
        {
            double d = Math.Max(off * (1.0 - (double)ward / maxWard) - armour, 1);
            if (left <= d) { hits += left / d; left = 0; }
            else { left -= d; hits++; }
        }
        // Armour: until a hit breaks it (expected 1/chance hits, the last one dealing about the unarmoured damage).
        if (left > 0 && armour > 0)
        {
            double wait = breaks > 0 ? 1 / breaks : double.PositiveInfinity;
            double before = (wait - 1) * on;
            if (breaks <= 0 || before + off >= left) { hits += left / Math.Max(on, 1e-9); left = 0; }
            else { hits += wait; left -= before + off; }
        }
        if (left > 0) hits += left / off;
        return hits;
    }

    /// <summary>Allocation-free mean of <see cref="HitDamage"/> for callers that do not need the full distribution.</summary>
    public static double MeanHitDamage(int min, int max, double critChance, double critMult,
        double negation, double factor, int armour)
    {
        int hi = Math.Max(min, max);
        int n = Math.Max(1, hi - min + 1);
        double invN = (1 - negation) / n;
        double wNormal = (1 - critChance) * invN;
        double wCrit = critChance * invN;
        double mean = 0;
        for (int x = min; x <= hi; x++)
        {
            if (wNormal > 0) mean += wNormal * (int)Math.Max(x * factor - armour, 1);
            if (wCrit > 0) mean += wCrit * (int)Math.Max((int)(x * critMult) * factor - armour, 1);
        }
        return mean;
    }

    /// <summary>
    /// Damage dealt by one landed hit rolling uniformly in [min, max]: crits, negation, the damage factor and
    /// armour (max(1, ⌊x × factor − armour⌋)). Armour is subtracted until a hit ≥ armour breaks it; here
    /// it is either always on (unbroken) or off.
    /// </summary>
    public static (double Mean, IReadOnlyList<(int Damage, double P)> Distribution) HitDamage(int min, int max, double critChance, double critMult,
        double negation, double factor, int armour)
    {
        var dist = new Dictionary<int, double>();
        int hi = Math.Max(min, max);
        int n = Math.Max(1, hi - min + 1);
        double invN = (1 - negation) / n;
        double wNormal = (1 - critChance) * invN;
        double wCrit = critChance * invN;
        for (int x = min; x <= hi; x++)
        {
            if (wNormal > 0)
            {
                int d = (int)Math.Max(x * factor - armour, 1);
                dist[d] = dist.GetValueOrDefault(d) + wNormal;
            }
            if (wCrit > 0)
            {
                int d = (int)Math.Max((int)(x * critMult) * factor - armour, 1);
                dist[d] = dist.GetValueOrDefault(d) + wCrit;
            }
        }
        double mean = dist.Sum(kv => kv.Key * kv.Value);
        return (mean, dist.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)).ToList());
    }
}
