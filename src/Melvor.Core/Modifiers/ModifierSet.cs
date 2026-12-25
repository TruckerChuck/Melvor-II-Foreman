using System.Text.Json;

namespace Melvor.Core.Modifiers;

/// <summary>Where a modifier came from, for breakdowns ("Equipment: Adamant Axe", "Shop: Iron Axe ×1").</summary>
public sealed record ModifierSource(string Kind, string Name);

/// <summary>
/// One modifier value. Component modifiers have a stat (StatsType + Name) and a context: the set of
/// objects it is limited to ("Component=MelvorBase:Woodcutting/Action", "Recipe=MelvorBase:Oak").
/// Global modifiers have a StatGroup and apply to every stat that lists that group.
/// </summary>
public sealed record ModifierEntry(
    ModifierSource Source,
    string? StatsType,
    string Name,
    IReadOnlySet<string> Context,
    double Value,
    bool IsGlobal,
    /// <summary>FromContext: the modifier only counts when the stat is computed from this context (e.g. XP from a recipe).</summary>
    IReadOnlySet<string>? FromContext,
    /// <summary>Has a Condition (e.g. "while on a slayer task") or Scaling we don't evaluate: never counted.</summary>
    string? Unevaluated,
    /// <summary>The unresolved Condition, which a caller that knows the situation can settle (<see cref="ModifierSet.ResolveConditions"/>).</summary>
    ConditionalPart? Conditional = null);

/// <summary>
/// A Condition not yet evaluated, and what <see cref="ModifierEntry.Unevaluated"/> becomes when it's met
/// (null: counted; else the Scaling we still can't evaluate).
/// </summary>
public sealed record ConditionalPart(JsonElement Condition, string? IfMet);

/// <summary>
/// A combat effect bonus (Bonuses.CombatEffect[]): when <see cref="Character"/>'s trigger fires, roll
/// <see cref="Chance"/> and apply the effect to itself or its target. <see cref="Modifier"/> is the raw
/// { Effect, Trigger, AppliesTo } (CombatEffectModifier); entries with the same one share a table
/// whose chances add up (CombatEffectModifierTable).
/// </summary>
public sealed record CombatEffectEntry(ModifierSource Source, string? Character, JsonElement Modifier, double Chance, string? Unevaluated,
    ConditionalPart? Conditional = null)
{
    /// <summary>Structural identity: character + effect + trigger + target.</summary>
    public string Key => $"{Character}|{Modifier.GetRawText()}";
}

/// <summary>A stat's total plus the entries that made it (counted and skipped).</summary>
public sealed record ModifierTotal(double Total, IReadOnlyList<ModifierEntry> Counted, IReadOnlyList<ModifierEntry> Skipped);

/// <summary>
/// The player's active modifiers, as the game's ModifierSystem would hold them. Matching follows
/// ModifierQuery.Matches: an entry applies when its context objects are a subset of the query's.
/// </summary>
public sealed class ModifierSet
{
    private readonly List<ModifierEntry> _entries = [];
    public IReadOnlyList<ModifierEntry> Entries => _entries;

    private readonly List<CombatEffectEntry> _combatEffects = [];
    /// <summary>Combat effect bonuses (applied by triggers in combat), from every source added.</summary>
    public IReadOnlyList<CombatEffectEntry> CombatEffects => _combatEffects;

    /// <summary>Sources the calculator knows about but doesn't read from the save yet.</summary>
    public List<string> NotYetRead { get; } = [];

    /// <summary>Caveats about sources that were read (e.g. a guild rank that may be higher).</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Mastery Guild standings the guild bonuses were taken from.</summary>
    public IReadOnlyList<Melvor.Core.Progress.GuildStanding> Guild { get; set; } = [];

    /// <summary>Copies another set's entries and notes (to add calculator options on top).</summary>
    public void AddEntries(ModifierSet other)
    {
        _entries.AddRange(other._entries);
        _combatEffects.AddRange(other._combatEffects);
        NotYetRead.AddRange(other.NotYetRead);
        Notes.AddRange(other.Notes);
        Guild = other.Guild;
        LevelOf ??= other.LevelOf;
    }

    /// <summary>Adds a bonuses block { Global[], Component[] } (or a bare component modifier list) × multiplier.</summary>
    public void Add(ModifierSource source, JsonElement bonuses, double multiplier = 1) => Add(source, bonuses, multiplier, null);

    /// <summary>
    /// Same, for modifier templates: context fields set to "Placeholder:Placeholder" are filled from
    /// <paramref name="placeholders"/> (e.g. Category → the thieving location), as CreateModifiers does.
    /// </summary>
    public void Add(ModifierSource source, JsonElement bonuses, double multiplier, IReadOnlyDictionary<string, string>? placeholders)
    {
        _placeholders = placeholders;
        try { AddInner(source, bonuses, multiplier); }
        finally { _placeholders = null; }
    }

    private IReadOnlyDictionary<string, string>? _placeholders;

    /// <summary>
    /// Skill level lookup for modifiers that scale with a level (Scaling { Type: Level, Data.Experience.Entity }):
    /// value × level, as LevelModifierScaling does. Without it such modifiers are listed, not counted.
    /// </summary>
    public Func<string, int>? LevelOf { get; set; }

    private (double Value, string? Unevaluated, ConditionalPart? Conditional) Evaluate(JsonElement m, double multiplier)
    {
        double v = Num(m, "Value") * multiplier;
        string? scaling = ScalingUnevaluated(m);
        if (LevelOf is not null && m.TryGetProperty("Scaling", out var s) && s.ValueKind == JsonValueKind.Object
            && s.TryGetProperty("Type", out var t) && t.GetString() == "MelvorBase:Level"
            && s.TryGetProperty("Data", out var d) && d.TryGetProperty("Experience", out var ex) && ex.TryGetProperty("Entity", out var en)
            && en.GetString() is { } entity)
        {
            v *= LevelOf(entity);
            scaling = null;
        }
        return ConditionOf(m) is { } c ? (v, ConditionText(c), new ConditionalPart(c, scaling)) : (v, scaling, null);
    }

    private void AddInner(ModifierSource source, JsonElement bonuses, double multiplier)
    {
        if (bonuses.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in bonuses.EnumerateArray()) AddComponent(source, m, multiplier);
            return;
        }
        if (bonuses.ValueKind != JsonValueKind.Object) return;
        if (bonuses.TryGetProperty("Global", out var g) && g.ValueKind == JsonValueKind.Array)
            foreach (var m in g.EnumerateArray())
            {
                if (!m.TryGetProperty("StatGroup", out var sg) || sg.GetString() is not { } group) continue;
                var (gv, gu, gc) = Evaluate(m, multiplier);
                _entries.Add(new ModifierEntry(source, null, group, EmptySet, gv, IsGlobal: true, null, gu, gc));
            }
        if (bonuses.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Array)
            foreach (var m in c.EnumerateArray()) AddComponent(source, m, multiplier);
        if (bonuses.TryGetProperty("CombatEffect", out var ce) && ce.ValueKind == JsonValueKind.Array)
            foreach (var e in ce.EnumerateArray())
            {
                if (!e.TryGetProperty("Modifier", out var mod) || mod.ValueKind != JsonValueKind.Object) continue;
                string? who = e.TryGetProperty("Character", out var ch) && ch.ValueKind == JsonValueKind.Object
                    && ch.TryGetProperty("Entity", out var en) && ch.TryGetProperty("Component", out var co)
                    ? ComponentKey(en.GetString()!, co.GetString()!) : null;
                var cond = ConditionOf(e);
                _combatEffects.Add(new CombatEffectEntry(source, who, mod, Num(e, "Chance") * multiplier, Unevaluated(e),
                    cond is { } ec ? new ConditionalPart(ec, ScalingUnevaluated(e)) : null));
            }
    }

    /// <summary>
    /// A copy with only the entries <paramref name="keep"/> accepts (combat effects are kept, unless
    /// <paramref name="keepEffect"/> says otherwise; notes are kept).
    /// </summary>
    public ModifierSet Filter(Func<ModifierEntry, bool> keep, Func<CombatEffectEntry, bool>? keepEffect = null)
    {
        var m = new ModifierSet { Guild = Guild, LevelOf = LevelOf };
        m._entries.AddRange(_entries.Where(keep));
        m._combatEffects.AddRange(keepEffect is null ? _combatEffects : _combatEffects.Where(keepEffect));
        m.NotYetRead.AddRange(NotYetRead);
        m.Notes.AddRange(Notes);
        return m;
    }

    /// <summary>
    /// A copy with the conditions <paramref name="isMet"/> can settle (true/false; null: still unknown) settled,
    /// as ModifierCondition.IsMet would: a met condition's entries count (unless they also scale with something
    /// we can't evaluate); an unmet one's stay listed, not counted.
    /// </summary>
    public ModifierSet ResolveConditions(Func<JsonElement, bool?> isMet)
    {
        var m = new ModifierSet { Guild = Guild, LevelOf = LevelOf };
        foreach (var e in _entries)
            m._entries.Add(e.Conditional is not { } c ? e : isMet(c.Condition) switch
            {
                true => e with { Unevaluated = c.IfMet, Conditional = null },
                false => e with { Unevaluated = "condition not met: " + ConditionName(c.Condition), Conditional = null },
                null => e,
            });
        foreach (var e in _combatEffects)
            m._combatEffects.Add(e.Conditional is not { } c ? e : isMet(c.Condition) switch
            {
                true => e with { Unevaluated = c.IfMet, Conditional = null },
                false => e with { Unevaluated = "condition not met: " + ConditionName(c.Condition), Conditional = null },
                null => e,
            });
        m.NotYetRead.AddRange(NotYetRead);
        m.Notes.AddRange(Notes);
        return m;
    }

    /// <summary>Adds entries (e.g. an active combat effect's modifiers) from another set.</summary>
    public void AddRange(IEnumerable<ModifierEntry> entries) => _entries.AddRange(entries);

    /// <summary>
    /// Appends only active entries from <paramref name="source"/>, resolving conditions inline via <paramref name="isMet"/>.
    /// Skips already-unevaluated entries, unmet conditions, combat effects and notes — for hot-path scoring that only queries totals.
    /// </summary>
    public void AddEntriesResolved(ModifierSet source, Func<JsonElement, bool?> isMet)
    {
        foreach (var e in source._entries)
        {
            if (e.Conditional is not { } c)
            {
                if (e.Unevaluated is null) _entries.Add(e);
                continue;
            }
            if (c.IfMet is null && isMet(c.Condition) == true)
                _entries.Add(e with { Unevaluated = null, Conditional = null });
        }
    }

    /// <summary>Pre-builds the stat index so a read-only set can be queried concurrently without rebuilding it.</summary>
    public void WarmIndex() => _ = StatIndex();

    private void AddComponent(ModifierSource source, JsonElement m, double multiplier)
    {
        if (!m.TryGetProperty("Stat", out var stat) || stat.ValueKind != JsonValueKind.Object) return;
        string statsType = stat.GetProperty("StatsType").GetString()!;
        string name = stat.GetProperty("Name").GetString()!;
        var (v, u, cond) = Evaluate(m, multiplier);
        _entries.Add(new ModifierEntry(source, statsType, name, ContextOf(m, "LocalContext", _placeholders), v, IsGlobal: false,
            m.TryGetProperty("FromContext", out var fc) && fc.ValueKind == JsonValueKind.Object ? ContextOf(m, "FromContext", _placeholders) : null,
            u, cond));
    }

    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>();

    /// <summary>LocalContext → context object keys; null fields are "any".</summary>
    public static IReadOnlySet<string> ContextOf(JsonElement modifier, string field = "LocalContext",
        IReadOnlyDictionary<string, string>? placeholders = null)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!modifier.TryGetProperty(field, out var lc) || lc.ValueKind != JsonValueKind.Object) return set;
        foreach (var p in lc.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("Entity", out var e) && p.Value.TryGetProperty("Component", out var comp))
            {
                // Effect templates leave the component as a placeholder, filled with the affected character.
                if (e.GetString() == "Placeholder:Placeholder" && placeholders is not null && placeholders.TryGetValue(p.Name, out var who)) set.Add(who);
                else set.Add(ComponentKey(e.GetString()!, comp.GetString()!));
            }
            else if (p.Value.ValueKind == JsonValueKind.String)
            {
                string id = p.Value.GetString()!;
                if (id == "Placeholder:Placeholder" && placeholders is not null && placeholders.TryGetValue(p.Name, out var filled)) id = filled;
                set.Add($"{p.Name}={id}");
            }
        }
        return set;
    }

    public static string ComponentKey(string entity, string component) => $"Component={entity}/{component}";

    private static string? Unevaluated(JsonElement m) =>
        ConditionOf(m) is { } c ? ConditionText(c) : ScalingUnevaluated(m);

    private static JsonElement? ConditionOf(JsonElement m) =>
        m.TryGetProperty("Condition", out var c) && c.ValueKind == JsonValueKind.Object ? c : null;

    private static string ConditionName(JsonElement c) => c.TryGetProperty("Type", out var t) ? t.GetString() ?? "?" : "?";

    private static string ConditionText(JsonElement c) => "condition: " + ConditionName(c);

    private static string? ScalingUnevaluated(JsonElement m) =>
        m.TryGetProperty("Scaling", out var s) && s.ValueKind == JsonValueKind.Object
            ? "scales with: " + (s.TryGetProperty("Type", out var t) ? t.GetString() : "?") : null;

    private static double Num(JsonElement o, string k) =>
        o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    /// <summary>
    /// Total of a stat for an action context (ModifiableStat: its own component modifiers plus the
    /// global stat groups it lists, e.g. PercentInterval ← GlobalPercentActionInterval).
    /// </summary>
    public ModifierTotal Query(string statsType, string name, IReadOnlySet<string> context, params string[] globalGroups) =>
        Query(statsType, name, context, fromContext: null, globalGroups);

    /// <summary>Same, for stats that allow FromContext modifiers (XP: the action the XP comes from).</summary>
    public ModifierTotal Query(string statsType, string name, IReadOnlySet<string> context, IReadOnlySet<string>? fromContext, params string[] globalGroups)
    {
        var counted = new List<ModifierEntry>();
        var skipped = new List<ModifierEntry>();
        // Only the entries of this stat and the global ones, in the order they were added (so the sum is the same).
        var ix = StatIndex();
        int[] stat = ix.ByStat.TryGetValue((statsType, name), out var found) ? found : [];
        int[] globals = globalGroups.Length > 0 ? ix.Globals : [];
        int a = 0, b = 0;
        while (a < stat.Length || b < globals.Length)
        {
            int i = b >= globals.Length || (a < stat.Length && stat[a] < globals[b]) ? stat[a++] : globals[b++];
            var e = _entries[i];
            bool applies = e.IsGlobal
                ? globalGroups.Contains(e.Name)
                : Subset(e.Context, context) && (e.FromContext is null || (fromContext is not null && Subset(e.FromContext, fromContext)));
            if (!applies) continue;
            (e.Unevaluated is null ? counted : skipped).Add(e);
        }
        return new ModifierTotal(counted.Sum(e => e.Value), counted, skipped);
    }

    /// <summary>Allocation-free total for hot-path callers that do not need counted/skipped breakdowns.</summary>
    public double QueryTotal(string statsType, string name, IReadOnlySet<string> context) =>
        QueryTotal(statsType, name, context, fromContext: null, globalGroup: null);

    /// <summary>Same, with optional FromContext and a single global stat group (matches <see cref="Query"/> addition order).</summary>
    public double QueryTotal(string statsType, string name, IReadOnlySet<string> context, IReadOnlySet<string>? fromContext, string? globalGroup = null)
    {
        // Short-lived small sets (e.g. optimizer Score()): a linear scan avoids allocating EntryIndex dictionaries/arrays.
        var ix = Volatile.Read(ref _index);
        if ((ix is null || ix.Count != _entries.Count) && _entries.Count <= 64)
        {
            double sum = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Unevaluated is not null) continue;
                bool applies = e.IsGlobal
                    ? globalGroup is not null && e.Name == globalGroup
                    : e.Name == name && e.StatsType == statsType
                        && Subset(e.Context, context)
                        && (e.FromContext is null || (fromContext is not null && Subset(e.FromContext, fromContext)));
                if (applies) sum += e.Value;
            }
            return sum;
        }
        ix = StatIndex();
        int[] stat = ix.ByStat.TryGetValue((statsType, name), out var found) ? found : [];
        int[] globals = globalGroup is not null ? ix.Globals : [];
        double total = 0;
        int a = 0, b = 0;
        while (a < stat.Length || b < globals.Length)
        {
            int i = b >= globals.Length || (a < stat.Length && stat[a] < globals[b]) ? stat[a++] : globals[b++];
            var e = _entries[i];
            if (e.Unevaluated is not null) continue;
            bool applies = e.IsGlobal
                ? e.Name == globalGroup
                : Subset(e.Context, context) && (e.FromContext is null || (fromContext is not null && Subset(e.FromContext, fromContext)));
            if (applies) total += e.Value;
        }
        return total;
    }

    private static bool Subset(IReadOnlySet<string> part, IReadOnlySet<string> whole)
    {
        foreach (var x in part) if (!whole.Contains(x)) return false;
        return true;
    }

    /// <summary>Entry positions by (StatsType, Name), and the global entries' positions. Entries are only ever appended: rebuilt when the count changed.</summary>
    private sealed record EntryIndex(int Count, Dictionary<(string?, string), int[]> ByStat, int[] Globals);
    private EntryIndex? _index;

    private EntryIndex StatIndex()
    {
        var ix = Volatile.Read(ref _index);
        if (ix is not null && ix.Count == _entries.Count) return ix;
        var lists = new Dictionary<(string?, string), List<int>>();
        var globals = new List<int>();
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (e.IsGlobal) { globals.Add(i); continue; }
            if (!lists.TryGetValue((e.StatsType, e.Name), out var l)) lists[(e.StatsType, e.Name)] = l = [];
            l.Add(i);
        }
        var byStat = new Dictionary<(string?, string), int[]>(lists.Count);
        foreach (var (k, v) in lists) byStat[k] = v.ToArray();
        ix = new EntryIndex(_entries.Count, byStat, globals.ToArray());
        Volatile.Write(ref _index, ix);
        return ix;
    }
}
