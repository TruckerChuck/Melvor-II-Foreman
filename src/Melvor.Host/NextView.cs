using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>The quickest way to get an item: from what, the hours for one, and whether doing it unattended can kill you.</summary>
public sealed record NextSourceDto(ObjectRefDto From, ObjectRefDto? Skill, double? Hours, bool Deadly);

/// <summary>A toolbelt item that makes a skill better: shares of XP and profit an hour (0.1 = 10% more). Owned 0: get it first.</summary>
public sealed record NextToolDto(string Skill, ObjectRefDto SkillRef, string Slot, ObjectRefDto Item, ObjectRefDto? Replaces, long Owned, bool UsedUp,
    double XpGain, double GpGain, NextSourceDto? Source);

/// <summary>The next level that opens a clearly faster way to train: the action, its XP an hour and what you'd do until then.</summary>
public sealed record NextLevelDto(string Skill, ObjectRefDto SkillRef, int Level, double? Hours, string Action, double Xp, string Was, double XpNow);

public sealed record NextTaskDto(string Id, string Name, int Points, double Hours, double? Progress, double? Max, string? How);

/// <summary>The next Mastery Guild rank of a skill and the quickest tasks to it. Hours null: too few of its tasks can be timed.</summary>
public sealed record NextRankDto(string Skill, ObjectRefDto SkillRef, string Rank, int PointsNeeded, double? Hours, double XpGain, double GpGain,
    IReadOnlyList<string> Rewards, IReadOnlyList<NextTaskDto> Tasks);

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
/// "What next": the quickest wins from the save. Every gain is measured, not guessed: the skill's calculator is run again
/// with the item, purchase or guild rank added, and its best XP and profit (counting the time to get materials) compared.
/// </summary>
internal sealed class NextView(Lookups lookups, SaveWatcher? watcher, CalcView calculators, ItemView itemView, MasteryView masteryView, PlannerView plannerView)
{
    private readonly Lookups lk = lookups;
    private readonly SaveWatcher? save = watcher;
    private readonly CalcView calc = calculators;
    private readonly ItemView items = itemView;
    private readonly MasteryView mastery = masteryView;
    private readonly PlannerView planner = plannerView;

    public CombatView? Combat { get; set; }

    private const double MinGain = 0.005;     // under half a percent isn't worth a trip
    private const double MinFaster = 1.08;    // a new action has to train at least this much faster to be worth naming
    private const int LevelsAhead = 12;
    private const int MaxLevel = 99;
    private static readonly IReadOnlyDictionary<string, string?> None = new Dictionary<string, string?>();

    /// <summary>Per plot and per animal: their calculators don't say what a skill does in an hour.</summary>
    private static bool Passive(string key) => key is "farming" or "ranching";

    private readonly object _gate = new();
    private (SaveFile Save, NextDto Dto)? _cache;

    /// <summary>Null without a save. Worked out once per save read (it takes a few seconds).</summary>
    public NextDto? Get()
    {
        if (save?.Current is not { } current || calc.State is not { } state) return null;
        lock (_gate)
        {
            if (_cache is { } c && ReferenceEquals(c.Save, current)) return c.Dto;
            var dto = new Pass(this, state).All();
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
    private sealed class Pass(NextView v, PlayerState state)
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

        private BestRates Best(CalcTableDto? t) => t is null ? BestRates.None : NextMath.Best(t.Rows, InBank, UnitHours, v.Sell);

        private BestRates Now(string key) => bests.TryGetValue(key, out var b) ? b : bests[key] = Best(Table(key));

        private int Level(string entity) => Math.Min(MaxLevel, state.Level(entity));

        /// <summary>Gains of the skill with something added; XP counts for nothing once the skill is at its cap.</summary>
        private (double Xp, double Gp) Gain(string key, string entity, CalcTableDto? with)
        {
            var (xp, gp) = BestRates.Gain(Now(key), Best(with));
            return (Level(entity) >= MaxLevel ? 0 : xp, gp);
        }

        private bool Deadly(string sourceType, string sourceId) =>
            CalcView.SkillKeys.Where(s => calc.SourceType(s.Key) == sourceType).Any(s =>
                Table(s.Key)?.Rows.Any(r => r.Risk == "deadly" && (r.Id == sourceId || r.Id.EndsWith("/" + sourceId, StringComparison.Ordinal))) == true);

        public NextDto All()
        {
            var (wear, get) = Tools();
            return new NextDto(wear, get, Levels(), Ranks(), Shop());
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
                        if (xp < MinGain && gp < MinGain) continue;
                        var dto = new NextToolDto(key, SkillRef(entity), slot.Name, c.Item, slot.Current, owned, UsedUp(tb), xp, gp, owned > 0 ? null : Source(id));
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

        private NextSourceDto? Source(string item)
        {
            if (!ways.TryGetValue(item, out var way) || way.SourceType is "Free" or "Bank") return null;
            string? skill = lk.Skills.SkillOf(way.SourceType, way.SourceId);
            return new NextSourceDto(v.items.SourceRef(way.SourceType, way.SourceId), skill is null ? null : SkillRef(skill), UnitHours(item),
                Deadly(way.SourceType, way.SourceId));
        }

        // ---------- levels ----------

        private List<NextLevelDto> Levels()
        {
            var list = new List<NextLevelDto>();
            foreach (var (key, entity) in CalcView.SkillKeys.Where(s => !Passive(s.Key)))
            {
                int level = Level(entity);
                var now = Now(key);
                if (level >= MaxLevel || now.XpRow is null || Table(key) is not { } table) continue;
                foreach (int l in table.Rows.Select(r => r.LevelRequired).Where(l => l > level && l <= Math.Min(MaxLevel, level + LevelsAhead)).Distinct().Order())
                {
                    var then = Best(calc.Table(key, None, AtLevel(entity, l)));
                    if (then.XpRow is not { } row || row.LevelRequired != l || row.Id == now.XpRow.Id || then.Xp < now.Xp * MinFaster) continue;
                    list.Add(new NextLevelDto(key, SkillRef(entity), l, HoursTo(entity, l, now.Xp), row.Name, then.Xp, now.XpRow.Name, now.Xp));
                    break;
                }
            }
            return list.OrderBy(x => x.Hours ?? double.MaxValue).ToList();
        }

        private PlayerState AtLevel(string entity, int level) =>
            state.With(xp: new Dictionary<string, double>(state.Xp, StringComparer.Ordinal) { [entity] = ExperienceTable.XpForLevel(level) });

        private double? HoursTo(string entity, int level, double xpPerHour) =>
            xpPerHour > 0 ? Math.Max(0, ExperienceTable.XpForLevel(level) - state.Xp.GetValueOrDefault(entity)) / xpPerHour : null;

        // ---------- guild ranks ----------

        private List<NextRankDto> Ranks()
        {
            var list = new List<NextRankDto>();
            foreach (var skill in v.mastery.List())
            {
                if (v.mastery.Detail(skill.Id) is not { NextRank: not null } guild || guild.Ranks.FirstOrDefault(r => !r.Reached) is not { } next) continue;
                int needed = next.PointsRequired - guild.Points;
                if (needed <= 0) continue;
                var timed = guild.Tasks.Where(t => t.State != "Complete").Select(t => (Task: t, Time: Time(skill.Id, t))).Where(t => t.Time is not null)
                    .Select(t => (Dto: new NextTaskDto(t.Task.Id, t.Task.Name, t.Task.Points, t.Time!.Hours, t.Task.Progress, t.Task.Max, t.Time.How), t.Time)).ToList();
                var plan = calc.SkillKey(skill.Id) == "farming"
                    ? NextMath.ToRankGrowing(timed.Select(t => new GrowingTask<NextTaskDto>(t.Dto, t.Dto.Points, t.Time.Hours, t.Time.Plot, t.Time.PlotHours, t.Time.Plots)).ToList(), needed)
                    : NextMath.ToRank(timed.Select(t => new TimedTask<NextTaskDto>(t.Dto, t.Dto.Points, t.Time.Hours, t.Time.Activity)).ToList(), needed);
                var (xp, gp) = plan is null ? (0, 0)
                    : calc.SkillKey(skill.Id) is not { } key ? (Level(skill.Id) >= MaxLevel ? 0 : (1 + calc.CombatXpBonus(skill.Id, RankBonus(next.Id))) / (1 + calc.CombatXpBonus(skill.Id)) - 1, 0)
                    : Passive(key) ? (0, 0) : Gain(key, skill.Id, calc.Table(key, None, extra: RankBonus(next.Id)));
                list.Add(new NextRankDto(skill.Id, SkillRef(skill.Id), next.Name, needed, plan?.Hours, Math.Max(0, xp), Math.Max(0, gp),
                    next.Rewards.Select(r => r.Text).ToList(), plan?.Tasks ?? []));
            }
            return list.OrderBy(x => x.Hours ?? double.MaxValue).ThenBy(x => x.PointsNeeded).ToList();
        }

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
        /// kills with the gear you have on. Null when any part can't be timed (damage dealt, evasions, a stance you're not in, animals…).
        /// </summary>
        private Timing? Time(string skill, MasteryTaskDto task)
        {
            if (task.Ready) return new Timing(0, "Equip it: you have it");
            var goals = v.planner.MasteryGoals(skill, task);
            if (goals.Count == 0) return null;
            var all = new Timing(0);
            var (type, _, countsOutput) = v.mastery.GoalOf(task.Id);
            // A craft can take several steps, and some tasks count those.
            double PerHour(CalcRowDto r) => NextMath.ActionsPerHour(r) * (type == "ArtisanCompleteStep" ? Math.Max(1, NextMath.Value(r, "steps")) : 1);
            foreach (var g in goals)
            {
                Timing? part = g.Kind switch
                {
                    "action" when g.Skill == "farming" => Grow(r => g.RowId is { } id ? r.Id == id : g.Rows?.Contains(r.Id) == true, _ => 1, g.Count ?? 0),
                    "action" when g.Skill is { } key && !Passive(key) && Table(key) is { } t =>
                        Quickest(t.Rows.Where(r => g.RowId is { } id ? r.Id == id : g.Rows?.Contains(r.Id) == true), key, PerHour, g.Count ?? 0),
                    // "Gain Silk (Ranching)" counts only what that skill makes.
                    "item" when g.Item is { } item => ItemHours(item, g.Quantity ?? 0, g.UseBank == true ? null : SkillNamed(g.Label) ?? (countsOutput ? calc.SkillKey(skill) : null)),
                    "level" when g.Skill is { } key && !Passive(key) && SkillEntity(key) is { } entity && g.Target is { } target
                        && Now(key) is { Xp: > 0 } now => new Timing(HoursTo(entity, target, now.Xp) ?? 0, now.XpRow?.Name, $"{key}|{now.XpRow?.Id}"),
                    "kill" when g is { Enemies: { } enemies, Measure: "kills" } => KillHours(enemies, g.Style, g.Stance, g.Count ?? 0),
                    _ => null,
                };
                if (part is not { } p || !double.IsFinite(p.Hours)) return null;
                all = goals.Count == 1 ? p : new Timing(all.Hours + p.Hours, all.How ?? p.How);
            }
            return all;
        }

        /// <summary>How long a task takes, on what, and what it shares with others: an activity, or plots of one kind.</summary>
        private sealed record Timing(double Hours, string? How = null, string? Activity = null, string? Plot = null, double PlotHours = 0, int Plots = 0);

        /// <summary>The calculator key of the skill a goal ends with in brackets ("Gain Ash ×5,000 (Firemaking)"), or null.</summary>
        private static string? SkillNamed(string? label) =>
            CalcView.SkillKeys.FirstOrDefault(s => label?.EndsWith($"({Skills.Name(s.Entity)})", StringComparison.Ordinal) == true).Key;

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
                if (perHour(r) is not (> 0 and var rate) || NextMath.MaterialHours(r, InBank, UnitHours) is not { } wait) continue;
                double hours = count / rate * (1 + wait);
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

        private CombatDto? fights;
        private bool noFights;

        private Timing? KillHours(IReadOnlyList<string> enemies, string? style, string? stance, double count)
        {
            if (stance is not null || Fights() is not { } f || (style is not null && (Style() is not { } mine || Skills.Name(mine) != Skills.Name(style)))) return null;
            var best = f.Enemies.Where(e => enemies.Contains(e.Id) && e.Risk != "deadly" && e.Values.GetValueOrDefault("kills") is > 0)
                .MaxBy(e => e.Values.GetValueOrDefault("kills"));
            return best is null ? null : new Timing(count / best.Values.GetValueOrDefault("kills")!.Value, best.Name, $"fight|{best.Id}");
        }

        private string? Style()
        {
            try { return v.Combat?.CurrentStyle(); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException) { return null; }
        }

        /// <summary>The fights with the gear you have on (null when combat can't be worked out from this save).</summary>
        private CombatDto? Fights()
        {
            if (fights is not null || noFights || v.Combat is null) return fights;
            try { return fights = v.Combat.Compute(new CombatRequest(null, null, null, null, null)); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException)
            {
                noFights = true;
                return null;
            }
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
