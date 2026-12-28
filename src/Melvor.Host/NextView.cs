using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>The quickest way to get an item: from what, the hours for one, and whether doing it unattended can kill you.</summary>
public sealed record NextSourceDto(ObjectRefDto From, ObjectRefDto? Skill, double? Hours, bool Deadly);

/// <summary>
/// A toolbelt item that makes a skill better: shares of XP and profit an hour (0.1 = 10% more). Owned 0: get it first. For one that
/// gets used up and has to be made first: MakeHours, to make what an hour uses, PaysOff, whether anything is left of the gain with
/// that time counted, and RanOut, you had some.
/// </summary>
public sealed record NextToolDto(string Skill, ObjectRefDto SkillRef, string Slot, ObjectRefDto Item, ObjectRefDto? Replaces, long Owned, bool UsedUp,
    double XpGain, double GpGain, NextSourceDto? Source, double? MakeHours = null, bool PaysOff = true, bool RanOut = false);

/// <summary>A clearly faster way to train: the action, its XP an hour, and the best you have until then.</summary>
public sealed record NextTrainDto(string Action, double Xp, string Was, double XpNow);

/// <summary>A level worth getting: the faster training it opens, the toolbelt items it lets you get, or both. Hours: the fastest way there.</summary>
public sealed record NextLevelDto(string Skill, ObjectRefDto SkillRef, int Level, double Hours, NextTrainDto? Train, IReadOnlyList<NextToolDto> Items);

/// <summary>Something to get first for a stretch of a route: how many, the hours for them all, and from where.</summary>
public sealed record RouteGetDto(ObjectRefDto Item, double Quantity, double Hours, NextSourceDto? Source);

/// <summary>One stretch of a route: do Row from one level to the next. Hours count getting its materials first.</summary>
public sealed record RouteLegDto(ObjectRefDto Row, int From, int To, double Actions, double Hours, IReadOnlyList<RouteGetDto> Get);

/// <summary>
/// The fastest way from the save's XP to a level. GetHours: the part of Hours spent on materials the bank is short of. NeedsItems:
/// some action of the skill spends any. Stuck: the level the bank gets you to when nothing after it can be kept up. Stays: it goes
/// on with what the character is doing now, because changing to something faster would hardly save any time.
/// </summary>
public sealed record RouteDto(int From, int To, double Hours, double GetHours, bool NeedsItems, int? Stuck, bool Stays, IReadOnlyList<RouteLegDto> Legs);

/// <summary>
/// A task of the way to a rank: the hours it adds, on what. OpensAt: a level still ahead that it needs. Along: the rest of the way does
/// it. For one done with the skill's own actions, Row: which one, Times: how often, and Left: what of its count that does (the tasks
/// before it did the rest).
/// </summary>
public sealed record NextTaskDto(string Id, string Name, int Points, double Hours, double? Progress, double? Max, string? How, int? OpensAt = null, bool Along = false, string? Row = null, double? Times = null, double? Left = null);

/// <summary>
/// The next Mastery Guild rank of a skill and the quickest tasks to it. Hours null: too few of its tasks can be timed. TrainTo: the
/// level to train to on the way, for the tasks it opens (null: none); TrainHours: how much of Hours that is.
/// </summary>
public sealed record NextRankDto(string Skill, ObjectRefDto SkillRef, string Rank, int PointsNeeded, double? Hours, double XpGain, double GpGain,
    IReadOnlyList<string> Rewards, IReadOnlyList<NextTaskDto> Tasks, int? TrainTo = null, double TrainHours = 0);

/// <summary>A shop upgrade you can buy: its GP price, what it adds to the skill, and the hours of that skill to earn it back.</summary>
public sealed record NextShopDto(ObjectRefDto Purchase, ObjectRefDto SkillRef, double Cost, double XpGain, double GpGain, double? PaybackHours);

public sealed record NextDto(IReadOnlyList<NextToolDto> Wear, IReadOnlyList<NextToolDto> Get, IReadOnlyList<NextLevelDto> Levels,
    IReadOnlyList<NextRankDto> Ranks, IReadOnlyList<NextShopDto> Shop);

/// <summary>One way to get a toolbelt item, best first. PerHour: at your rates now (null: not a calculator action).</summary>
public sealed record GearSourceDto(ObjectRefDto From, ObjectRefDto? Skill, string Role, double? Chance, double? PerHour, string? Needs, bool Available, bool Deadly);

public sealed record GearItemDto(ObjectRefDto Item, long Owned, bool Worn, string? Requirement, IReadOnlyList<string> Effects, bool UsedUp,
    IReadOnlyList<GearSourceDto> Sources, int MoreSources);

/// <summary>A toolbelt slot with everything that fits it. SameAs: the slot listed before it that takes the same items.</summary>
public sealed record GearSlotDto(string Id, string Name, string? Locked, string? SameAs, IReadOnlyList<GearItemDto> Items);

/// <summary>
/// "What next": the next goals from the save, quickest first. Every gain is measured, not guessed: the skill's calculator is run again
/// with the item, purchase or guild rank added, and its best XP and profit (counting the time to get materials) compared.
/// </summary>
internal sealed partial class NextView(Lookups lookups, SaveWatcher? watcher, CalcView calculators, ItemView itemView, MasteryView masteryView, PlannerView plannerView)
{
    private readonly Lookups lk = lookups;
    private readonly SaveWatcher? save = watcher;
    private readonly CalcView calc = calculators;
    private readonly ItemView items = itemView;
    private readonly MasteryView mastery = masteryView;
    private readonly PlannerView planner = plannerView;

    public CombatView? Combat { get; set; }

    /// <summary>What the character is doing right now (skill entity and action), when there's a save.</summary>
    public Func<(string? Entity, string? Action)>? Doing { get; set; }

    private const double MinGain = 0.005;     // under half a percent isn't worth a trip
    private const double MinFaster = 1.08;    // a new action has to train at least this much faster to be worth naming
    private const int LevelsAhead = 12;
    private const int MaxLevel = 99;
    private static readonly IReadOnlyDictionary<string, string?> None = new Dictionary<string, string?>();

    /// <summary>Per plot and per animal: their calculators don't say what a skill does in an hour.</summary>
    private static bool Passive(string key) => key is "farming" or "ranching";

    private readonly object _gate = new();
    private (SaveFile Save, NextDto Dto)? _cache;
    private (SaveFile Save, Pass Pass)? _pass;

    /// <summary>The working-out for this read of the save, shared by What next and the routes.</summary>
    private Pass PassFor(SaveFile current, PlayerState state)
    {
        if (_pass is { } p && ReferenceEquals(p.Save, current)) return p.Pass;
        var made = new Pass(this, state);
        _pass = (current, made);
        return made;
    }

    /// <summary>The fastest way to a level of a skill (null: no save, no such skill, one that isn't trained by the hour, or a level you have).</summary>
    public RouteDto? Route(string skillKey, int to)
    {
        if (save?.Current is not { } current || calc.State is not { } state || Passive(skillKey)
            || CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity is not { } entity) return null;
        lock (_gate) return PassFor(current, state).RouteTo(skillKey, entity, Math.Min(MaxLevel, to));
    }

    /// <summary>
    /// The same way for the Planner, from where a plan has got to: the skill's XP and the bank then. Each row, and the XP it stops at
    /// (empty: nothing can be done; short of the level: what comes after can't be kept up).
    /// </summary>
    public IReadOnlyList<PlanLeg> Legs(string skillKey, double xp, int to, Func<string, double> inBank)
    {
        if (save?.Current is not { } current || calc.State is not { } state || Passive(skillKey)
            || CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity is not { } entity) return [];
        lock (_gate) return PassFor(current, state).LegsTo(skillKey, entity, xp, Math.Min(MaxLevel, to), inBank);
    }

    /// <summary>Null without a save. Worked out once per save read (it takes a few seconds).</summary>
    public NextDto? Get()
    {
        if (save?.Current is not { } current || calc.State is not { } state) return null;
        lock (_gate)
        {
            if (_cache is { } c && ReferenceEquals(c.Save, current)) return c.Dto;
            var dto = PassFor(current, state).All();
            _cache = (current, dto);
            return dto;
        }
    }

    private double Sell(string item) => MoneyView.SellGp(lk.Data, item);

    private static ObjectRefDto SkillRef(string entity) => new(entity, "Skill", Skills.Name(entity), Skills.Icon(entity));

    private static JsonElement? ToolbeltCap(GameObject? i) =>
        i is not null && i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Toolbelt", out var t) && t.ValueKind == JsonValueKind.Object ? t : null;

    /// <summary>One pass over one save: what several parts need is worked out once.</summary>
    private sealed partial class Pass(NextView v, PlayerState state)
    {
        private readonly Lookups lk = v.lk;
        private readonly CalcView calc = v.calc;
        private readonly Dictionary<string, long> bank = v.save?.Bank ?? [];
        private readonly IReadOnlyDictionary<string, double?> unitHours = v.items.UnitHoursFromScratch();
        private readonly IReadOnlyDictionary<string, ItemView.UnitWay> ways = v.items.UnitWaysFromScratch();
        private readonly Dictionary<string, CalcTableDto> tables = new(StringComparer.Ordinal);
        private readonly Dictionary<string, BestRates> bests = new(StringComparer.Ordinal);

        private double InBank(string item) => bank.GetValueOrDefault(item);
        private double? UnitHours(string item) => unitHours.GetValueOrDefault(item);

        private CalcTableDto? Table(string key)
        {
            if (tables.TryGetValue(key, out var t)) return t;
            if (calc.Table(key, None) is not { } made) return null;
            return tables[key] = made;
        }

        private BestRates Best(CalcTableDto? t, string? makes = null) => t is null ? BestRates.None : NextMath.Best(t.Rows, new Stock(InBank, SafeWay, Crafts), v.Sell, makes);

        private BestRates Now(string key) => bests.TryGetValue(key, out var b) ? b : bests[key] = Best(Table(key));

        private int Level(string entity) => Math.Min(MaxLevel, state.Level(entity));

        /// <summary>Gains of the skill with something added; XP counts for nothing once the skill is at its cap.</summary>
        private (double Xp, double Gp) Gain(string key, string entity, CalcTableDto? with, string? makes = null)
        {
            var (xp, gp) = BestRates.Gain(Now(key), Best(with, makes));
            return (Level(entity) >= MaxLevel ? 0 : xp, gp);
        }

        private HashSet<(string, string)>? deadly;

        private bool Deadly(string sourceType, string sourceId)
        {
            if (deadly is null)
            {
                deadly = [];
                foreach (var (key, _) in CalcView.SkillKeys)
                    foreach (var r in Table(key)?.Rows.Where(r => r.Risk == "deadly") ?? [])
                        if (calc.SourceType(key) is { } type) { deadly.Add((type, r.Id)); deadly.Add((type, r.Id[(r.Id.IndexOf('/') + 1)..])); }
            }
            return deadly.Contains((sourceType, sourceId));
        }

        private readonly Dictionary<string, (string Type, string Id, ItemWay Way)?> safe = new(StringComparer.Ordinal);

        private readonly Dictionary<string, IReadOnlyList<ItemWay>> crafts = new(StringComparer.Ordinal);

        /// <summary>The recipes for an item you can make now.</summary>
        private IReadOnlyList<ItemWay> Crafts(string item) => crafts.TryGetValue(item, out var known) ? known : crafts[item] =
            calc.Producers(item).Where(e => e.Unlocked && !Passive(e.Skill) && calc.SourceType(e.Skill) is { } type && Makes.Contains(type) && type != "FiremakingRecipe")
                .Select(e => (e.Skill, Row: Table(e.Skill)?.Rows.FirstOrDefault(r => r.Id == e.RowId), PerHour: e.Gives.GetValueOrDefault(item)))
                .Where(e => e.Row is not null && e.PerHour > 0 && NextMath.LeaveRunning(e.Row))
                .Select(e => new ItemWay(1 / e.PerHour, NextMath.Spends(e.Row!).Where(c => c.Item != item).GroupBy(c => c.Item).ToDictionary(g => g.Key, g => g.Sum(c => c.PerHour) / e.PerHour, StringComparer.Ordinal))
                    { From = (calc.SourceType(e.Skill)!, e.Row!.Id), Trains = Trains(e.Skill, e.Row!, e.PerHour) }).ToList();

        /// <summary>The XP one of an item brings, for a row that makes so many an hour.</summary>
        private static (string, double)? Trains(string key, CalcRowDto row, double perHour) =>
            CalcView.SkillKeys.FirstOrDefault(s => s.Key == key).Entity is { } entity && perHour > 0 ? (entity, NextMath.Value(row, "xp") / perHour) : null;

        private (string, double)? Trains(string type, string id, string item) =>
            lk.Skills.SkillOf(type, id) is { } skill && calc.SkillKey(skill) is { } key && !Passive(key) && Table(key)?.Rows.FirstOrDefault(r => r.Id == id) is { } row
                ? Trains(key, row, NextMath.Makes(row, item)) : null;

        /// <summary>The fastest way to make or get an item that can't kill you while you're away (null: there is none).</summary>
        private (string Type, string Id, ItemWay Way)? SafeSource(string item)
        {
            if (safe.TryGetValue(item, out var known)) return known;
            if (!ways.TryGetValue(item, out var way)) return safe[item] = null;
            if (!Deadly(way.SourceType, way.SourceId)) return safe[item] = (way.SourceType, way.SourceId, new ItemWay(way.OwnHours, way.Inputs) { From = (way.SourceType, way.SourceId), Trains = Trains(way.SourceType, way.SourceId, item) });
            (string, string, ItemWay)? best = null;
            double quickest = double.MaxValue;
            foreach (var e in calc.Producers(item).Where(e => e.Unlocked && !Passive(e.Skill)))
            {
                if (Table(e.Skill)?.Rows.FirstOrDefault(r => r.Id == e.RowId) is not { } row || !NextMath.LeaveRunning(row) || calc.SourceType(e.Skill) is not { } type
                    || e.Gives.GetValueOrDefault(item) is not (> 0 and var perHour)) continue;
                var takes = NextMath.Spends(row).Where(c => c.Item != item).ToDictionary(c => c.Item, c => c.PerHour / perHour, StringComparer.Ordinal);
                double hours = 1 / perHour + takes.Sum(t => t.Value * (UnitHours(t.Key) ?? double.PositiveInfinity));
                if (hours < quickest) (best, quickest) = ((type, e.RowId, new ItemWay(1 / perHour, takes) { From = (type, e.RowId), Trains = Trains(e.Skill, row, perHour) }), hours);
            }
            return safe[item] = best;
        }

        private ItemWay? SafeWay(string item) => SafeSource(item)?.Way;

        /// <summary>Better by enough to bother with, and not at the cost of more than it brings in.</summary>
        private static bool Helps(double xp, double gp) => Math.Max(xp, gp) >= MinGain && xp + gp >= MinGain;

        public NextDto All()
        {
            var (wear, get) = Tools();
            return new NextDto(wear, get, Levels(Soon()), Ranks(), Shop());
        }

        // ---------- toolbelt ----------

        private (List<NextToolDto> Wear, List<NextToolDto> Get) Tools()
        {
            var wear = new List<NextToolDto>();
            var get = new List<NextToolDto>();
            foreach (var (key, entity) in CalcView.SkillKeys.Where(s => !Passive(s.Key)))
            {
                if (Now(key).XpRow is null && Now(key).GpRow is null) continue;
                var tried = new HashSet<string>(StringComparer.Ordinal);
                var slots = calc.ToolbeltSlotsOf?.Invoke(entity) ?? [];
                var worn = slots.Where(s => s.Current is not null).Select(s => s.Current!.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var slot in slots.Where(s => s.Locked is null))
                {
                    // The best of what you own for this slot, and everything you could get for it.
                    NextToolDto? own = null;
                    foreach (var c in slot.Choices)
                    {
                        string id = c.Item.Id;
                        long owned = bank.GetValueOrDefault(id);
                        if (worn.Contains(id) || ToolbeltCap(lk.Data.Get("Item", id)) is not { } tb
                            || !tb.TryGetProperty("Bonuses", out var b) || b.ValueKind != JsonValueKind.Object) continue;
                        if (owned <= 0 && (UnitHours(id) is null || !tried.Add(id))) continue;
                        if (v.mastery.EquipBlock(id) is not null) continue;
                        var with = calc.Table(key, new Dictionary<string, string?> { ["tb:" + slot.Id] = id });
                        var (xp, gp) = Gain(key, entity, with);
                        if (!Helps(xp, gp)) continue;
                        var dto = new NextToolDto(key, SkillRef(entity), slot.Name, c.Item, slot.Current, owned, UsedUp(tb), xp, gp, owned > 0 ? null : Source(id));
                        if (owned <= 0 && dto.UsedUp)
                        {
                            // Potions and mitts you'd make first: what they bring has to be more than the time they take.
                            var best = Best(with);
                            double uses = (xp >= gp ? best.XpRow : best.GpRow) is { } r ? NextMath.UsesOf(r, id) : 0;
                            var (netXp, netGp) = Gain(key, entity, with, makes: id);
                            dto = dto with { MakeHours = new Stock(InBank, SafeWay, Crafts).Hours([(id, uses)]), PaysOff = Helps(netXp, netGp), RanOut = v.save?.Found.Contains(id) == true };
                        }
                        if (owned <= 0) get.Add(dto);
                        else if (own is null || Worth(dto) > Worth(own)) own = dto;
                    }
                    if (own is not null && wear.All(w => w.Item.Id != own.Item.Id)) wear.Add(own);
                }
            }
            return (wear.OrderByDescending(Worth).ToList(), get.OrderByDescending(Worth).ToList());

            static double Worth(NextToolDto t) => Math.Max(t.XpGain, t.GpGain) + Math.Min(t.XpGain, t.GpGain) / 100;
        }

        private static bool UsedUp(JsonElement tb) =>
            tb.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == JsonValueKind.True
            && tb.TryGetProperty("ConsumesOn", out var on) && on.ValueKind == JsonValueKind.Array && on.GetArrayLength() > 0;

        /// <summary>How a route gets an item: the way it counted, which isn't always the quickest from nothing (dough mixed from flour you have, not stolen).</summary>
        private NextSourceDto? Source(string item, (double Quantity, double Hours, ItemWay? Way) got) =>
            got.Way?.From is { } from && from.Type is not ("Free" or "Bank") && got.Quantity > 0 ? new NextSourceDto(v.items.SourceRef(from.Type, from.Id), lk.Skills.SkillOf(from.Type, from.Id) is { } skill ? SkillRef(skill) : null,
                got.Hours / got.Quantity, Deadly(from.Type, from.Id)) : Source(item);

        private NextSourceDto? Source(string item)
        {
            if (!ways.TryGetValue(item, out var way) || way.SourceType is "Free" or "Bank") return null;
            var (type, id) = SafeSource(item) is { } s ? (s.Type, s.Id) : (way.SourceType, way.SourceId);
            string? skill = lk.Skills.SkillOf(type, id);
            return new NextSourceDto(v.items.SourceRef(type, id), skill is null ? null : SkillRef(skill), new Stock(_ => 0, SafeWay).Hours([(item, 1)]) ?? UnitHours(item),
                Deadly(type, id));
        }

        // ---------- levels ----------

        /// <summary>The levels just ahead that open something: clearly faster training, or a toolbelt item that helps a skill.</summary>
        private List<NextLevelDto> Levels(ILookup<(string Skill, int Level), NextToolDto> soon)
        {
            var list = new List<NextLevelDto>();
            foreach (var (key, entity) in CalcView.SkillKeys.Where(s => !Passive(s.Key)))
            {
                int level = Level(entity);
                if (level >= MaxLevel || Table(key) is not { } table) continue;
                var now = Now(key);
                var train = new Dictionary<int, NextTrainDto>();
                foreach (int l in table.Rows.Select(r => r.LevelRequired).Where(l => l > level && l <= Math.Min(MaxLevel, level + LevelsAhead)).Distinct().Order())
                {
                    if (now.XpRow is null) break;
                    var then = Best(TableAt(key, entity, l));
                    if (then.XpRow is not { } row || row.LevelRequired != l || row.Id == now.XpRow.Id || then.Xp < now.Xp * MinFaster) continue;
                    train[l] = new NextTrainDto(row.Name, then.Xp, now.XpRow.Name, now.Xp);
                    break;
                }
                foreach (int l in soon.Where(g => g.Key.Skill == key).Select(g => g.Key.Level).Union(train.Keys))
                    if (Way(key, entity, l) is { Stuck: null } way)
                        list.Add(new NextLevelDto(key, SkillRef(entity), l, way.Hours, train.GetValueOrDefault(l),
                            soon[(key, l)].OrderByDescending(t => Math.Max(t.XpGain, t.GpGain)).ToList()));
            }
            return list.OrderBy(x => x.Hours).ToList();
        }

        /// <summary>Toolbelt items that would help and that you can't get yet, by the one level that would change that.</summary>
        private ILookup<(string Skill, int Level), NextToolDto> Soon()
        {
            var found = new List<((string, int) At, NextToolDto Tool)>();
            foreach (var (key, entity) in CalcView.SkillKeys.Where(s => !Passive(s.Key)))
            {
                if (Now(key).XpRow is null && Now(key).GpRow is null) continue;
                var tried = new HashSet<string>(StringComparer.Ordinal);
                foreach (var slot in (calc.ToolbeltSlotsOf?.Invoke(entity) ?? []).Where(s => s.Locked is null))
                    foreach (var c in slot.Choices)
                    {
                        string id = c.Item.Id;
                        if (bank.GetValueOrDefault(id) > 0 || slot.Current?.Id == id || !tried.Add(id) || ToolbeltCap(lk.Data.Get("Item", id)) is not { } tb
                            || !tb.TryGetProperty("Bonuses", out var b) || b.ValueKind != JsonValueKind.Object) continue;
                        if (OpensAt(id, key, entity) is not { } at) continue;
                        var with = calc.Table(key, new Dictionary<string, string?> { ["tb:" + slot.Id] = id });
                        var (xp, gp) = Gain(key, entity, with);
                        if (!Helps(xp, gp)) continue;
                        // A level isn't worth getting for a potion that takes longer to make than it saves.
                        if (UsedUp(tb))
                        {
                            var made = SafeWay(id) ?? WayAt(id, at);
                            var (netXp, netGp) = BestRates.Gain(Now(key), NextMath.Best(with?.Rows ?? [], new Stock(InBank, i => i == id ? made : SafeWay(i), Crafts), v.Sell, id));
                            if (!Helps(Level(entity) >= MaxLevel ? 0 : netXp, netGp)) continue;
                        }
                        found.Add((at, new NextToolDto(key, SkillRef(entity), slot.Name, c.Item, slot.Current, 0, UsedUp(tb), xp, gp, null)));
                    }
            }
            return found.ToLookup(f => f.At, f => f.Tool);
        }

        /// <summary>How an item would be made at the level that opens it.</summary>
        private ItemWay? WayAt(string item, (string Skill, int Level) at)
        {
            foreach (var e in calc.Producers(item).Where(e => e.Skill == at.Skill))
                if (SkillEntity(at.Skill) is { } skill && TableAt(at.Skill, skill, at.Level)?.Rows.FirstOrDefault(r => r.Id == e.RowId) is { } row
                    && row.LevelRequired <= at.Level && row.Items.Where(i => i.Item.Id == item).Sum(i => i.PerHour) is > 0 and var perHour)
                    return new ItemWay(1 / perHour, NextMath.Spends(row).Where(c => c.Item != item).GroupBy(c => c.Item).ToDictionary(g => g.Key, g => g.Sum(c => c.PerHour) / perHour, StringComparer.Ordinal));
            return null;
        }

        /// <summary>The level a few ahead that lets you make or get an item, or put it on; null when it's further off or takes more than that.</summary>
        private (string Skill, int Level)? OpensAt(string item, string key, string entity)
        {
            bool canGet = UnitHours(item) is not null;
            if (v.mastery.EquipBlock(item) is not null)
            {
                if (!canGet) return null;
                for (int l = Level(entity) + 1; l <= Math.Min(MaxLevel, Level(entity) + LevelsAhead); l++)
                    if (v.mastery.EquipBlock(item, AtLevel(entity, l)) is null) return (key, l);
                return null;
            }
            if (canGet) return null;
            (string, int)? best = null;
            double soonest = double.MaxValue;
            foreach (var e in calc.Producers(item).Where(e => !e.Unlocked && !Passive(e.Skill)))
            {
                if (SkillEntity(e.Skill) is not { } skill || Table(e.Skill)?.Rows.FirstOrDefault(r => r.Id == e.RowId)?.LevelRequired is not { } l
                    || l <= Level(skill) || l > Math.Min(MaxLevel, Level(skill) + LevelsAhead)) continue;
                if (TableAt(e.Skill, skill, l)?.Rows.FirstOrDefault(r => r.Id == e.RowId) is not { } row || !NextMath.LeaveRunning(row)
                    || NextMath.MaterialHours(row, new Stock(InBank, SafeWay, Crafts)) is null || Way(e.Skill, skill, l) is not { Stuck: null } way || way.Hours >= soonest) continue;
                (best, soonest) = ((e.Skill, l), way.Hours);
            }
            return best;
        }

        private readonly Dictionary<(string, int), CalcTableDto?> tablesAt = [];

        /// <summary>The skill's calculator as it would be at a level.</summary>
        private CalcTableDto? TableAt(string key, string entity, int level) =>
            level <= Level(entity) ? Table(key) : tablesAt.TryGetValue((key, level), out var t) ? t : tablesAt[(key, level)] = calc.Table(key, None, AtLevel(entity, level));

        private readonly Dictionary<(string, int), (NextMath.Way Way, bool Stays)> routes = [];

        private double Xp(string entity) => Math.Max(state.Xp.GetValueOrDefault(entity), ExperienceTable.XpForLevel(Level(entity)));

        /// <summary>The skill's action being done right now (null: something else).</summary>
        private string? DoingIn(string entity) => v.Doing?.Invoke() is { Action: { } action } now && now.Entity == entity ? action : null;

        private NextMath.Way Way(string key, string entity, int to) => WayFrom(key, entity, to).Way;

        private (NextMath.Way Way, bool Stays) WayFrom(string key, string entity, int to) => routes.TryGetValue((key, to), out var w) ? w : routes[(key, to)] =
            NextMath.RouteFrom(DoingIn(entity), l => RowsAt(key, entity, l), Level(entity), Xp(entity), to, ExperienceTable.XpForLevel, () => new Stock(InBank, SafeWay, Crafts) { Skill = entity }, r => First(key, entity, r.Id));

        private readonly Dictionary<(string, int), IReadOnlyList<CalcRowDto>> rowsAt = [];

        /// <summary>The skill's rows at a level, with what only waits for something you can make first (<see cref="First"/>) open too.</summary>
        private IReadOnlyList<CalcRowDto> RowsAt(string key, string entity, int level) => rowsAt.TryGetValue((key, level), out var known) ? known : rowsAt[(key, level)] =
            (TableAt(key, entity, level)?.Rows ?? []).Select(r => !r.Unlocked && r.LevelRequired <= Math.Max(level, Level(entity)) && First(key, entity, r.Id) is not null ? r with { Unlocked = true } : r).ToList();

        private readonly Dictionary<string, (string Item, double Count)?> firsts = new(StringComparer.Ordinal);

        /// <summary>
        /// What a recipe waits for besides a level: so many of an item made with the same skill ("Cooking Potion P1-A ×700" for its P2).
        /// Null: nothing, or something that can't simply be made.
        /// </summary>
        private (string Item, double Count)? First(string key, string entity, string row)
        {
            if (firsts.TryGetValue(row, out var known)) return known;
            return firsts[row] = calc.SourceType(key) is { } type && lk.Data.Get(type, row) is { } recipe ? RecipeRequirements.MadeFirst(recipe, entity, state) : null;
        }

        public IReadOnlyList<PlanLeg> LegsTo(string key, string entity, double xp, int to, Func<string, double> inBank) =>
            NextMath.RouteFrom(xp <= Xp(entity) ? DoingIn(entity) : null, l => RowsAt(key, entity, l), Math.Min(MaxLevel, ExperienceTable.LevelFromXp(xp)), xp, to, ExperienceTable.XpForLevel,
                () => new Stock(inBank, SafeWay, Crafts) { Skill = entity }, r => First(key, entity, r.Id)).Way.Legs.Select(l => new PlanLeg(l.Row.Id, l.ToXp)).ToList();

        public RouteDto? RouteTo(string key, string entity, int to)
        {
            if (to <= Level(entity) || Table(key) is not { } table || calc.SourceType(key) is not { } type) return null;
            var (way, stays) = WayFrom(key, entity, to);
            return new RouteDto(Level(entity), to, way.Hours, way.GetHours, table.Rows.Any(r => r.Costs.Any(c => c.Item.Type == "Item" && !NextMath.IsTool(c))), way.Stuck, stays,
                way.Legs.Select(l => new RouteLegDto(new ObjectRefDto(l.Row.Id, type, l.Row.Name, l.Row.Icon), l.From, l.To, Math.Ceiling(l.Actions - 1e-6), l.Hours + l.GetHours,
                    l.Get.Select(g => new RouteGetDto(lk.Ref("Item", g.Key), Math.Ceiling(g.Value.Quantity - 1e-6), g.Value.Hours, Source(g.Key, g.Value))).ToList())).ToList());
        }

        private PlayerState AtLevel(string entity, int level) =>
            state.With(xp: new Dictionary<string, double>(state.Xp, StringComparer.Ordinal) { [entity] = ExperienceTable.XpForLevel(level) });

        // ---------- guild ranks ----------

        private List<NextRankDto> Ranks()
        {
            var list = new List<NextRankDto>();
            foreach (var skill in v.mastery.List())
            {
                if (v.mastery.Detail(skill.Id) is not { NextRank: not null } guild || guild.Ranks.FirstOrDefault(r => !r.Reached) is not { } next) continue;
                int needed = next.PointsRequired - guild.Points;
                if (needed <= 0) continue;
                string? key = calc.SkillKey(skill.Id);
                var open = guild.Tasks.Where(t => t.State != "Complete");
                RankPlan<NextTaskDto>? plan;
                if (key == "farming")
                {
                    var growing = NextMath.ToRankGrowing(open.Select(t => (Task: t, Time: Time(skill.Id, t))).Where(t => t.Time is not null)
                        .Select(t => new GrowingTask<NextTaskDto>(Dto(t.Task) with { Hours = t.Time!.Hours, How = t.Time.How }, t.Task.Points, t.Time.Hours, t.Time.Plot, t.Time.PlotHours, t.Time.Plots)).ToList(), needed);
                    plan = growing is { } g ? new(g.Hours, null, 0, g.Tasks.Select(t => new RankStep<NextTaskDto>(t, t.Hours, t.How, 0, false)).ToList()) : null;
                }
                else
                {
                    bool trained = key is not null && !Passive(key);
                    plan = RankMath.Plan(open.Select(t => Ask(skill.Id, trained ? key : null, t)).OfType<RankTask<NextTaskDto>>().ToList(), needed,
                        l => trained ? RowsAt(key!, skill.Id, l) : [], Level(skill.Id), state.Xp.GetValueOrDefault(skill.Id), ExperienceTable.XpForLevel,
                        () => new Stock(InBank, SafeWay, Crafts) { Skill = skill.Id }, r => First(key!, skill.Id, r.Id), MaxLevel);
                }
                var (xp, gp) = plan is null ? (0, 0)
                    : key is null ? (Level(skill.Id) >= MaxLevel ? 0 : (1 + calc.CombatXpBonus(skill.Id, RankBonus(next.Id))) / (1 + calc.CombatXpBonus(skill.Id)) - 1, 0)
                    : Passive(key) ? (0, 0) : Gain(key, skill.Id, calc.Table(key, None, extra: RankBonus(next.Id)));
                list.Add(new NextRankDto(skill.Id, SkillRef(skill.Id), next.Name, needed, plan?.Hours, Math.Max(0, xp), Math.Max(0, gp),
                    next.Rewards.Select(r => r.Text).ToList(),
                    plan?.Steps.Select(s => s.Task with { Hours = s.Hours, How = s.How, OpensAt = s.Level > Level(skill.Id) ? s.Level : null, Along = s.Along, Row = s.Row?.Id, Times = s.Row is { } r ? s.RowHours * NextMath.ActionsPerHour(r) : null, Left = s.Row is null ? null : s.Left }).ToList() ?? [], plan?.TrainTo, plan?.TrainHours ?? 0));
            }
            return list.OrderBy(x => x.Hours ?? double.MaxValue).ThenBy(x => x.PointsNeeded).ToList();

            static NextTaskDto Dto(MasteryTaskDto t) => new(t.Id, t.Name, t.Points, 0, t.Progress, t.Max, null);
        }

        /// <summary>
        /// What's left of a task, for <see cref="RankMath"/>: what counts for it in the skill's own rows (actions, items, their value,
        /// ingredients kept) or the level it asks for; else the hours it takes. Null: it can't be timed.
        /// </summary>
        /// <param name="key">The skill's calculator (null: it has none that says what an hour does).</param>
        private RankTask<NextTaskDto>? Ask(string skill, string? key, MasteryTaskDto task)
        {
            var dto = new NextTaskDto(task.Id, task.Name, task.Points, 0, task.Progress, task.Max, null);
            if (key is not null && !task.Ready)
            {
                var (type, _, _, item) = v.mastery.GoalOf(task.Id);
                double left = Math.Max(0, (task.Max ?? 0) - (task.Progress ?? 0));
                RankTask<NextTaskDto> Counted(double count, Func<CalcRowDto, double> counts) => new(dto, task.Points, count, counts);
                if (left > 0 && type == "ActionGainItemValue" && item is null) return Counted(left, r => r.Items.Where(i => i.Item.Type == "Item" && double.IsFinite(i.PerHour)).Sum(i => i.PerHour * v.Sell(i.Item.Id)));
                if (left > 0 && type is "ArtisanPreserveItem" or "PreserveHerbloreItem" or "PreserveCookingItem") return Counted(left, r => NextMath.Keeps(r, item));
                if (v.planner.MasteryGoals(skill, task) is [{ } g])
                {
                    if (g.Kind == "action" && g.Skill == key)
                        return Counted(g.Count ?? 0, r => (g.RowId is { } id ? r.Id == id : g.Rows?.Contains(r.Id) == true) ? PerHour(g, r) : 0);
                    if (g.Kind == "item" && g.Item is { } makes && g.From == key)
                        return Counted(g.Quantity ?? 0, r => NextMath.Makes(r, makes));
                    if (g.Kind == "level" && g.Skill == key && g.Target is { } target) return new(dto, task.Points, Level: target);
                }
            }
            return Time(skill, task) is { } t ? new(dto, task.Points, Hours: t.Hours, How: t.How, Activity: t.Activity) : null;
        }

        /// <summary>
        /// How much of an action goal an hour of a row does. A craft can take several steps, and some tasks count those; others count what it makes. Of a hunt
        /// "without failing" only catches on the first try count, and one "with bait" has its bait to get too.
        /// </summary>
        private double PerHour(PlanGoalDto g, CalcRowDto r)
        {
            double each = PerHourOf(g, r);
            if (g.Skill != "hunting" || !(each > 0) || NextMath.Value(r, "trap") is not (> 0 and var chance)) return each;
            var (bait, firstTry) = v.mastery.HuntingGoal(PlannerView.TaskOf(g));
            if (firstTry) each *= chance;
            if (!bait || lk.Data.Get("HuntingAnimal", r.Id) is not { } animal || ActionCtx.Str(animal.Json, "PreferredBait") is not { } item) return each;
            double count = Math.Max(1, g.Count ?? 0), hours = count / each + Math.Max(0, count / chance - InBank(item)) * (UnitHours(item) ?? double.PositiveInfinity);
            return count / hours;
        }

        private static double PerHourOf(PlanGoalDto g, CalcRowDto r) =>
            g.Outputs == true ? r.Items.Where(i => i.Item.Type == "Item" && double.IsFinite(i.PerHour)).Select(i => i.PerHour).DefaultIfEmpty(0).Max()
            : NextMath.ActionsPerHour(r) * (g.Steps == true ? Math.Max(1, NextMath.Value(r, "steps")) : 1);

        /// <summary>Adds the bonuses of a guild rank, as PlayerModifiers does for ranks you have.</summary>
        private Action<ModifierSet> RankBonus(string rank) => mods =>
        {
            foreach (var bonus in lk.Data.OfType("MasteryGuildBonus"))
                if (bonus.Json.TryGetProperty("Requirements", out var reqs) && reqs.ValueKind == JsonValueKind.Array
                    && reqs.EnumerateArray().Any(r => r.TryGetProperty("Data", out var d) && d.TryGetProperty("Rank", out var id) && id.GetString() == rank)
                    && bonus.Json.TryGetProperty("Rewards", out var rw) && rw.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                    mods.Add(new ModifierSource("Mastery Guild (next rank)", bonus.DisplayName ?? bonus.Id), b);
        };

        /// <summary>
        /// Hours for what's left of a task, from the goals the Planner makes of it: actions, items and levels at your rates, and
        /// kills and damage with the gear you have on, in any stance its weapon has. Null when any part can't be timed (evasions, another
        /// weapon's stance, animals…).
        /// </summary>
        private Timing? Time(string skill, MasteryTaskDto task)
        {
            if (task.Ready) return new Timing(0, "Equip it: you have it");
            var goals = v.planner.MasteryGoals(skill, task);
            if (goals.Count == 0) return null;
            var all = new Timing(0);
            foreach (var g in goals)
            {
                Timing? part = g.Kind switch
                {
                    "action" when g.Skill == "farming" => Grow(r => g.RowId is { } id ? r.Id == id : g.Rows?.Contains(r.Id) == true, _ => 1, g.Count ?? 0),
                    "action" when g.Skill is { } key && !Passive(key) && Table(key) is { } t =>
                        Quickest(t.Rows.Where(r => g.RowId is { } id ? r.Id == id : g.Rows?.Contains(r.Id) == true), key, r => PerHour(g, r), g.Count ?? 0),
                    // "Gain Silk (Ranching)" counts only what that skill makes.
                    "item" when g.Item is { } item => ItemHours(item, g.Quantity ?? 0, g.From),
                    "level" when g.Skill is { } key && !Passive(key) && SkillEntity(key) is { } entity && g.Target is { } target
                        => target <= Level(entity) ? new Timing(0) : Way(key, entity, target) is { Stuck: null } way ? new Timing(way.Hours, way.Legs.FirstOrDefault()?.Row.Name) : null,
                    "kill" when g is { Enemies: { } enemies, Measure: "kills" or "damage" } => KillHours(enemies, g.Style, g.Stance, g.Measure == "damage", g.Count ?? 0),
                    _ => null,
                };
                if (part is not { } p || !double.IsFinite(p.Hours)) return null;
                all = goals.Count == 1 ? p : new Timing(all.Hours + p.Hours, all.How ?? p.How);
            }
            return all;
        }

        /// <summary>How long a task takes, on what, and what it shares with others: an activity, or plots of one kind.</summary>
        private sealed record Timing(double Hours, string? How = null, string? Activity = null, string? Plot = null, double PlotHours = 0, int Plots = 0);

        private readonly Dictionary<string, int> plots = v.planner.UnlockedPlots();

        /// <summary>A crop's harvests: whole growing cycles on every plot you have for it, and getting the seeds you're short of.</summary>
        private Timing? Grow(Func<CalcRowDto, bool> fits, Func<CalcRowDto, double> perHarvest, double count)
        {
            Timing? best = null;
            foreach (var r in Table("farming")?.Rows.Where(r => r.Unlocked && fits(r)) ?? [])
            {
                double cycle = NextMath.Value(r, "cycle"), perCycle = Math.Max(1, NextMath.Value(r, "harvests"));
                if (cycle <= 0 || perHarvest(r) is not (> 0 and var each) || lk.Data.Get("FarmingRecipe", r.Id) is not { } recipe
                    || ActionCtx.Str(recipe.Json, "Category") is not { } kind || plots.GetValueOrDefault(kind) is not (> 0 and var mine)) continue;
                double harvests = Math.Ceiling(count / each), planted = Math.Ceiling(harvests / perCycle), seeds = 0;
                foreach (var c in r.Costs.Where(c => c.Item.Type == "Item" && !NextMath.IsTool(c)))
                    seeds += Math.Max(0, planted * c.Quantity - InBank(c.Item.Id)) is > 0 and var shortBy ? shortBy * (UnitHours(c.Item.Id) ?? double.PositiveInfinity) : 0;
                double hours = NextMath.GrowHours(harvests, perCycle, cycle, mine) + seeds;
                if (double.IsFinite(hours) && (best is null || hours < best.Hours)) best = new Timing(hours, r.Name, null, kind, planted * cycle, mine);
            }
            return best;
        }

        private static string? SkillEntity(string key) => CalcView.SkillKeys.FirstOrDefault(s => s.Key == key).Entity;

        private Timing? Quickest(IEnumerable<CalcRowDto> rows, string key, Func<CalcRowDto, double> perHour, double count)
        {
            Timing? best = null;
            foreach (var r in rows.Where(NextMath.LeaveRunning))
            {
                if (perHour(r) is not (> 0 and var rate) || NextMath.WithMaterials(r, count / rate, new Stock(InBank, SafeWay, Crafts)) is not { } hours) continue;
                if (best is null || hours < best.Hours) best = new Timing(hours, r.Name, $"{key}|{r.Id}");
            }
            return best;
        }

        /// <param name="only">Calculator key of the only skill that counts (null: any).</param>
        private Timing? ItemHours(string item, double count, string? only)
        {
            if (only == "farming")
                return Grow(r => r.Items.Any(i => i.Item.Id == item), r => r.Items.Where(i => i.Item.Id == item).Sum(i => i.Quantity * i.Chance), count);
            Timing? best = null;
            foreach (var e in calc.Producers(item).Where(e => e.Unlocked && !Passive(e.Skill) && (only is null || e.Skill == only)))
                if (Table(e.Skill) is { } t && Quickest(t.Rows.Where(r => r.Id == e.RowId), e.Skill,
                        r => r.Items.Where(i => i.Item.Id == item && double.IsFinite(i.PerHour)).Sum(i => i.PerHour), count) is { } q
                    && (best is null || q.Hours < best.Hours)) best = q;
            return best;
        }

        private Timing? KillHours(IReadOnlyList<string> enemies, string? style, string? stance, bool damage, double count)
        {
            if (stance is not null) stance = GameData.Qualify("MelvorBase", stance);
            string? mine = stance is null ? Style() : lk.Data.Get("AttackStance", stance) is { } st ? ActionCtx.Str(st.Json, "CombatStyle") : null;
            if (style is not null && (mine is null || Skills.Name(mine) != Skills.Name(style))) return null;
            if (Fights(stance) is not { } f) return null;
            double PerHour(CombatEnemyRowDto e) => (e.Values.GetValueOrDefault("kills") ?? 0) * (damage ? e.Hp : 1);
            var best = f.Fights.Enemies.Where(e => enemies.Contains(e.Id) && e.Risk != "deadly" && PerHour(e) > 0).MaxBy(PerHour);
            return best is null ? null : new Timing(count / PerHour(best), string.Concat(best.Name, stance is null ? "" : $" in {lk.NameOf("AttackStance", stance)} stance", f.With is null ? "" : $", with your {f.With}"), $"fight|{stance}|{best.Id}");
        }

        private string? Style()
        {
            try { return v.Combat?.CurrentStyle(); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException) { return null; }
        }

        private readonly Dictionary<string, (CombatDto Fights, string? With)?> fights = new(StringComparer.Ordinal);

        /// <summary>
        /// The fights with the gear you have on, in a stance (null: the one you're in); With: the weapon to swap to for it. Null when
        /// they can't be worked out, or nothing you own has that stance.
        /// </summary>
        private (CombatDto Fights, string? With)? Fights(string? stance)
        {
            string key = stance ?? "";
            if (fights.TryGetValue(key, out var known) || v.Combat is null) return known;
            try
            {
                var ask = stance is null ? new CombatRequest(null, null, null, null, null) : v.Combat.InStance(stance, bank.Where(b => b.Value > 0).Select(b => b.Key), id => v.mastery.EquipBlock(id) is null);
                return fights[key] = ask is null ? null : (v.Combat.Compute(ask, rough: stance is not null), ask.Equipment is { } gear ? lk.NameOf("Item", gear["MelvorBase:Weapon"]) : null);
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException) { return fights[key] = null; }
        }

        // ---------- shop ----------

        private List<NextShopDto> Shop()
        {
            var list = new List<NextShopDto>();
            foreach (var p in lk.Data.OfType("ShopPurchase"))
            {
                if (!p.Json.TryGetProperty("Provides", out var prov) || prov.ValueKind != JsonValueKind.Object
                    || !prov.TryGetProperty("Bonuses", out var b) || b.ValueKind != JsonValueKind.Object) continue;
                double limit = ActionCtx.Num(p.Json, "DefaultBuyLimit");
                if (limit > 0 && state.ShopPurchases.GetValueOrDefault(p.Id) >= limit) continue;
                if (lk.Locations.UnavailableReason("ShopPurchase", p.Id) is not null || !QuestPlanner.ObjectDoable(p, state)) continue;
                double cost = 0;
                bool gold = true;
                foreach (var c in lk.Index.InputsOf("ShopPurchase", p.Id).Where(c => c.Cost == CostKind.PerAction))
                {
                    double q = c.Quantity ?? c.MinQuantity ?? 1;
                    if (c.TargetType == "Currency" && c.TargetId != MoneyView.GoldPieces) gold = false;
                    else cost += c.TargetType == "Currency" ? q : q * v.Sell(c.TargetId);
                }
                if (!gold) continue;
                string raw = b.GetRawText();
                foreach (var (key, entity) in CalcView.SkillKeys.Where(s => !Passive(s.Key)))
                {
                    if (!raw.Contains(entity + "\"", StringComparison.Ordinal) || Now(key).XpRow is null) continue;
                    var with = calc.Table(key, None, extra: mods => mods.Add(new ModifierSource("Shop", p.DisplayName ?? p.Id), b));
                    var (xp, gp) = Gain(key, entity, with);
                    if (xp < MinGain && gp < MinGain) continue;
                    double more = Now(key).Gp * gp;
                    list.Add(new NextShopDto(lk.Ref("ShopPurchase", p.Id), SkillRef(entity), cost, xp, gp, more > 0 && cost > 0 ? cost / more : null));
                }
            }
            return list.OrderBy(x => x.Cost).ToList();
        }
    }

    // ---------- where to get toolbelt gear ----------

    private const int SourcesShown = 3;

    /// <summary>Every item that fits each slot of a skill's toolbelt, what it does and how to get it (null: no such skill).</summary>
    public IReadOnlyList<GearSlotDto>? Gear(string skillKey)
    {
        string? entity = CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity;
        if (entity is null) return null;
        var result = new List<GearSlotDto>();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var deadly = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in new[] { "thieving", "agility" })
            foreach (var r in calc.Table(key, None)?.Rows.Where(r => r.Risk == "deadly") ?? []) deadly.Add(r.Id[(r.Id.IndexOf('/') + 1)..]);
        foreach (var slot in calc.ToolbeltSlotsOf?.Invoke(entity) ?? [])
        {
            string fits = lk.Data.Get("ToolbeltSlot", slot.Id) is { } o ? ActionCtx.Str(o.Json, "FitsType") ?? slot.Id : slot.Id;
            if (!seen.TryAdd(fits, slot.Name))
            {
                result.Add(new GearSlotDto(slot.Id, slot.Name, slot.Locked, seen[fits], []));
                continue;
            }
            result.Add(new GearSlotDto(slot.Id, slot.Name, slot.Locked, null, slot.Choices.Select(c => GearItem(c.Item, slot, deadly)).OfType<GearItemDto>()
                .OrderByDescending(i => i.Worn).ThenByDescending(i => i.Owned > 0).ThenBy(i => i.Item.Name, StringComparer.Ordinal).ToList()));
        }
        return result;
    }

    private GearItemDto? GearItem(ObjectRefDto item, SimSlotDto slot, HashSet<string> deadly)
    {
        if (items.Detail(item.Id) is not { } d) return null;
        var ways = d.Sources.Where(s => s.Unavailable is null)
            .Select(s =>
            {
                var rate = calc.Rate(s.Source.Type, s.Source.Id);
                double? perHour = rate is null ? null : rate.Gives.TryGetValue(item.Id, out var g) && g > 0 ? g : null;
                return new GearSourceDto(s.Source, s.Skill, s.Role, s.Chance, perHour, s.Requirement, rate?.Unlocked ?? true, deadly.Contains(s.Source.Id));
            })
            .OrderByDescending(s => s.Available).ThenBy(s => s.Deadly).ThenByDescending(s => s.PerHour ?? 0).ThenByDescending(s => s.Chance ?? 1).ToList();
        return new GearItemDto(item, save?.Bank.GetValueOrDefault(item.Id) ?? 0, slot.Current?.Id == item.Id, d.Toolbelt?.Requirement,
            d.Toolbelt?.Effects.Select(e => e.Text).ToList() ?? [], d.Toolbelt is { Stackable: true, UsedUp.Count: > 0 },
            ways.Take(SourcesShown).ToList(), Math.Max(0, ways.Count - SourcesShown));
    }
}
