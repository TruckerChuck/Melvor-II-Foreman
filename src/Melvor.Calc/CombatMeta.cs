using System.Runtime.CompilerServices;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Pre-parsed static combat schema metadata per <see cref="GameData"/> instance (styles, stances, stats, damage types,
/// matchup bonuses and equipment set bonuses). Cached via <see cref="ConditionalWeakTable{TKey,TValue}"/> so it is
/// collected automatically when game data is reloaded.
/// </summary>
internal sealed class CombatMeta
{
    private static readonly ConditionalWeakTable<GameData, CombatMeta> Cache = new();
    public static CombatMeta Of(GameData data) => Cache.GetValue(data, static d => new CombatMeta(d));

    public sealed record StatDef(string Id, string DisplayName, bool IsPercent, bool AllowNegative);
    public sealed record LevelRatio(string LevelId, double Ratio);
    public sealed record StanceDef(string Id, string StyleId, string AccuracyStat, string EvasionStat, IReadOnlyList<(string SkillId, double XpPerDamage)> XpGains,
        IReadOnlyDictionary<string, int> LevelBonuses);
    public sealed record StyleDef(
        string Id, bool UsesSpells, LevelRatio[] AccuracyLevels, LevelRatio[] EvasionLevels,
        string AttackIntervalStat, string MaxHitpointsLevel, string MaxWardStat, string ArmourStat, string LifestealStat,
        string? MaxHitType, LevelRatio[] MaxHitLevels, string StrengthBonusStat, string MaxHitStat, string DamageBonusStat);
    public sealed record SetBonusDef(string Id, string Name, HashSet<string> Items, IReadOnlyList<(int ItemCount, ModifierSet Mods)> Tiers);

    public string[] CombatLevelIds { get; }
    public StatDef[] CombatStats { get; }
    public string[] DamageTypeIds { get; }
    public StanceDef[] StanceList { get; }
    public Dictionary<string, StanceDef> Stances { get; }
    public Dictionary<string, StyleDef> Styles { get; }
    public Dictionary<(string PlayerStyle, string EnemyStyle), ModifierSet> TriangleBonuses { get; }
    public Dictionary<(string PlayerElement, string EnemyElement), ModifierSet> ElementalBonuses { get; }
    public SetBonusDef[] SetBonuses { get; }
    public HashSet<string> AllSetItems { get; }

    /// <summary>
    /// The levels a stance adds while you fight in it (Block, Long-Range and Focused: 3 Defence), from whichever way the data says it: a
    /// FlatCombatLevel modifier, or a level with its bonus.
    /// </summary>
    private Dictionary<string, int> StanceLevels(JsonElement stance)
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string? level, double value)
        {
            if (level is not null && value != 0 && CombatLevelIds.Contains(level)) found[level] = found.GetValueOrDefault(level) + (int)value;
        }
        void Visit(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Visit(x); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            if (e.TryGetProperty("Stat", out var stat))
            {
                if (stat.ValueKind == JsonValueKind.Object && ActionCtx.Str(stat, "Name") == "FlatCombatLevel" && e.TryGetProperty("LocalContext", out var ctx) && ctx.ValueKind == JsonValueKind.Object)
                    Add(ActionCtx.Str(ctx, "CombatLevel"), ActionCtx.Num(e, "Value"));
                return;
            }
            string? level = ActionCtx.Str(e, "CombatLevel") ?? ActionCtx.Str(e, "Level") ?? ActionCtx.Str(e, "Key");
            if (level is not null) { Add(level, new[] { "Value", "Bonus", "Levels", "Amount" }.Select(k => ActionCtx.Num(e, k)).FirstOrDefault(v => v != 0)); return; }
            foreach (var p in e.EnumerateObject()) if (p.Name != "ExperienceGain") Visit(p.Value);
        }
        Visit(stance);
        return found;
    }

    private CombatMeta(GameData data)
    {
        CombatLevelIds = data.OfType("CombatLevel").Select(l => l.Id).ToArray();
        CombatStats = data.OfType("CombatStat").Select(cs => new StatDef(
            cs.Id, cs.DisplayName ?? cs.Id, Flag(cs.Json, "IsPercent"), Flag(cs.Json, "AllowNegative"))).ToArray();
        DamageTypeIds = data.OfType("DamageType").Select(dt => dt.Id).ToArray();

        Styles = new Dictionary<string, StyleDef>(StringComparer.Ordinal);
        foreach (var st in data.OfType("CombatStyle"))
        {
            var j = st.Json;
            string? maxType = null;
            LevelRatio[] maxLevels = [];
            string strStat = "", maxHitStat = "", dmgBonusStat = "";
            if (j.TryGetProperty("MaxHitFormula", out var f) && f.ValueKind == JsonValueKind.Object)
            {
                maxType = ActionCtx.Str(f, "Type");
                if (f.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object)
                {
                    if (d.TryGetProperty("Levels", out var ml)) maxLevels = ParseRatios(ml);
                    strStat = ActionCtx.Str(d, "StrengthBonusStat") ?? "";
                    maxHitStat = ActionCtx.Str(d, "MaxHitStat") ?? "";
                    dmgBonusStat = ActionCtx.Str(d, "DamageBonusStat") ?? "";
                }
            }
            Styles[st.Id] = new StyleDef(
                st.Id,
                Flag(j, "UsesSpells"),
                j.TryGetProperty("AccuracyRatingLevels", out var al) ? ParseRatios(al) : [],
                j.TryGetProperty("EvasionLevels", out var el) ? ParseRatios(el) : [],
                ActionCtx.Str(j, "AttackIntervalStat") ?? "",
                ActionCtx.Str(j, "MaxHitpointsLevel") ?? "",
                ActionCtx.Str(j, "MaxWardStat") ?? "",
                ActionCtx.Str(j, "ArmourStat") ?? "",
                ActionCtx.Str(j, "LifestealStat") ?? "",
                maxType, maxLevels, strStat, maxHitStat, dmgBonusStat);
        }

        var stanceList = new List<StanceDef>();
        Stances = new Dictionary<string, StanceDef>(StringComparer.Ordinal);
        foreach (var so in data.OfType("AttackStance"))
        {
            var j = so.Json;
            var gains = new List<(string, double)>();
            if (j.TryGetProperty("ExperienceGain", out var eg) && eg.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in eg.EnumerateArray())
                    if (g.TryGetProperty("Component", out var c) && ActionCtx.Str(c, "Entity") is { } sk)
                        gains.Add((sk, ActionCtx.Num(g, "ExperiencePerDamage")));
            }
            var def = new StanceDef(
                so.Id,
                ActionCtx.Str(j, "CombatStyle") ?? "MelvorBase:Melee",
                ActionCtx.Str(j, "AccuracyStat") ?? "",
                ActionCtx.Str(j, "EvasionStat") ?? "",
                gains, StanceLevels(j));
            stanceList.Add(def);
            Stances[so.Id] = def;
        }
        StanceList = stanceList.ToArray();

        TriangleBonuses = new Dictionary<(string, string), ModifierSet>();
        foreach (var t in data.OfType("CombatTriangleBonus"))
        {
            if (ActionCtx.Str(t.Json, "PlayerStyle") is not { } ps || ActionCtx.Str(t.Json, "EnemyStyle") is not { } es
                || !t.Json.TryGetProperty("Bonuses", out var tb)) continue;
            if (!TriangleBonuses.TryGetValue((ps, es), out var m)) TriangleBonuses[(ps, es)] = m = new ModifierSet();
            m.Add(new ModifierSource("Combat triangle", t.DisplayName ?? t.Id), tb);
        }
        foreach (var m in TriangleBonuses.Values) m.WarmIndex();

        ElementalBonuses = new Dictionary<(string, string), ModifierSet>();
        foreach (var e in data.OfType("ElementalBonus"))
        {
            if (ActionCtx.Str(e.Json, "PlayerElement") is not { } pe || ActionCtx.Str(e.Json, "EnemyElement") is not { } ee
                || !e.Json.TryGetProperty("Bonuses", out var eb)) continue;
            if (!ElementalBonuses.TryGetValue((pe, ee), out var m)) ElementalBonuses[(pe, ee)] = m = new ModifierSet();
            m.Add(new ModifierSource("Elements", e.DisplayName ?? e.Id), eb);
        }
        foreach (var m in ElementalBonuses.Values) m.WarmIndex();

        var setList = new List<SetBonusDef>();
        AllSetItems = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sb in data.OfType("EquipmentSetBonus"))
        {
            if (!sb.Json.TryGetProperty("Items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array
                || !sb.Json.TryGetProperty("Bonuses", out var tiersEl) || tiersEl.ValueKind != JsonValueKind.Array) continue;
            var items = new HashSet<string>(StringComparer.Ordinal);
            foreach (var it in itemsEl.EnumerateArray())
                if (it.GetString() is { } s) { items.Add(s); AllSetItems.Add(s); }
            var tiers = new List<(int, ModifierSet)>();
            foreach (var tier in tiersEl.EnumerateArray())
            {
                if (!tier.TryGetProperty("ItemCount", out var ic) || !tier.TryGetProperty("Modifiers", out var modsEl)) continue;
                var m = new ModifierSet();
                m.Add(new ModifierSource("Equipment set", sb.DisplayName ?? sb.Id), modsEl);
                m.WarmIndex();
                tiers.Add((ic.GetInt32(), m));
            }
            if (items.Count > 0 && tiers.Count > 0)
                setList.Add(new SetBonusDef(sb.Id, sb.DisplayName ?? sb.Id, items, tiers));
        }
        SetBonuses = setList.ToArray();
    }

    private static LevelRatio[] ParseRatios(JsonElement arr)
    {
        if (arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<LevelRatio>();
        foreach (var r in arr.EnumerateArray())
            list.Add(new LevelRatio(ActionCtx.Str(r, "Level") ?? "", ActionCtx.Num(r, "Ratio")));
        return list.ToArray();
    }

    private static bool Flag(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
}
