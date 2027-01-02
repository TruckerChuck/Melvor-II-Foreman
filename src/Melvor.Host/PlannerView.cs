using System.Globalization;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// One goal of a plan, as the UI sends it. Kind: "level" (Skill, Target, Method fastest|xprate|chosen, Rows),
/// "action" (Skill, RowId — or Rows, any of which counts — Count; Outputs: of the items made, Steps: of the steps completed, not the actions), "item" (Item, Quantity, UseBank; From: only what this skill gives counts, a calculator key or "combat"), "combat" (Skills, Target, XpPerHour from a training
/// spot or null), "note" (Text). Group/GroupLabel: the Mastery Guild task the goal came from (UI grouping only). Task: that task, when it is one.
/// </summary>
public sealed record PlanGoalDto(string Id, string Kind, string? Skill = null, int? Target = null, string? Method = null,
    IReadOnlyList<string>? Rows = null, string? RowId = null, string? RowName = null, double? Count = null, string? Item = null,
    double? Quantity = null, bool? UseBank = null, IReadOnlyList<string>? Skills = null, Dictionary<string, double>? XpPerHour = null,
    string? Text = null, string? Label = null, string? Group = null, string? GroupLabel = null, IReadOnlyList<string>? BestLoadout = null,
    Dictionary<string, string>? Sources = null, Dictionary<string, Dictionary<string, string>>? Options = null,
    IReadOnlyList<string>? Enemies = null, string? Style = null, string? Stance = null, string? Measure = null, string? Technique = null,
    int? MinHit = null, bool? Overnight = null, bool? FightSupplies = null, bool? Outputs = null, string? From = null, bool? Steps = null,
    string? Task = null);

/// <summary>A way to get a step's item: key (goal "sources" value), name, skill (rows), its icon, items per hour now, usable now.</summary>
/// HoursPerUnit: hours per item with its inputs from scratch (what the planner compares); Kind: row, enemy, shop, open, upgrade;
/// Note: why it isn't usable, or a warning (rare drop); Untried: a fight that what you wear can't win, and other gear is only looked for once you pick it.
public sealed record PlanSourceDto(string Key, string Name, ObjectRefDto? Skill, string? Icon, double PerHour, bool Available,
    double? HoursPerUnit = null, string? Note = null, string Kind = "row", IReadOnlyList<PlanQuantityDto>? Takes = null, bool Untried = false);

/// <summary>
/// AlwaysBestLoadout: every fight uses the best loadout you own (searched per enemy), not only the goals' BestLoadout enemies.
/// Whitelist: item ids taken as free and unlimited; Blacklist: item ids treated as nonexistent (<see cref="PlanLists"/>).
/// Overnight: fewer, longer jobs (overnight friendly mode, WIP; see <see cref="Planner"/>). FightSupplies: food, ammo, runes and
/// potions a fight uses are got as sub-steps (off: the bank's, then the shopping list). Loadout: settings of every loadout and
/// training search the plan makes (null: defaults).
/// </summary>
public sealed record PlanRequestDto(IReadOnlyList<PlanGoalDto> Goals, bool AlwaysBestLoadout = false,
    IReadOnlyList<string>? Whitelist = null, IReadOnlyList<string>? Blacklist = null, bool Overnight = false, bool FightSupplies = true,
    PlanFarmingDto? Farming = null, bool MergeShared = false, PlanLoadoutDto? Loadout = null);

/// <summary>Farming for the plan: compost on every plot that takes it (null: none); plots per category id the plan may use (missing: every unlocked one).</summary>
public sealed record PlanFarmingDto(string? Compost = null, Dictionary<string, int>? Plots = null);

/// <summary>What the passive lanes can use: Farming categories (plots unlocked in the save of all), composts, the save's pastures.</summary>
public sealed record PlanPassiveSetupDto(IReadOnlyList<PlanFarmCategoryDto> Categories, IReadOnlyList<PlanQuantityDto> Composts,
    IReadOnlyList<PlanPastureDto> Pastures);

public sealed record PlanFarmCategoryDto(string Id, string Name, string? Icon, int Unlocked, int Total);

/// <summary>A pasture the save holds: its enclosure (null: none built), how many animals it holds, the animals in it.</summary>
public sealed record PlanPastureDto(string Land, string Name, string? Enclosure, int Capacity, IReadOnlyList<PlanQuantityDto> Animals);

/// <summary>A passive lane over the plan (<see cref="PlanPassiveReport"/>).</summary>
public sealed record PlanPassiveDto(string Lane, string Name, string Kind, double Hours, double Waited,
    IReadOnlyList<PlanQuantityDto> Gave, IReadOnlyList<PlanQuantityDto> Took, IReadOnlyList<PlanSkillXpDto> Xp);

public sealed record PlanSkillXpDto(ObjectRefDto Skill, double Xp);

/// <summary>The Planner's default item lists: an empty whitelist, pickaxes that come from geodes (blacklist).</summary>
public sealed record PlanListsDto(IReadOnlyList<ObjectRefDto> Whitelist, IReadOnlyList<ObjectRefDto> Blacklist);

/// <summary>A stretch of one calculator row (Row: its id, source type and name) between two levels of Skill (calculator key).</summary>
/// BankInputs: true when the stretch ran on the bank's own inputs, false when its inputs were got for it, null when it spends none.
/// NoPotion: the row without the toolbelt's consumables. Makes / Uses: what the stretch makes and spends. Reason: why the plan
/// switched to it from the stretch before (null for the first). LevelRequired: the level the row opens at.
/// Kept: how often an action keeps its ingredients (0 to 1; Uses has that counted). Trap: the trap a hunt uses (null: trapless).
public sealed record PlanSegmentDto(string Skill, ObjectRefDto Row, int FromLevel, int ToLevel, double XpPerHour, double Hours, double Actions,
    bool? BankInputs = null, bool NoPotion = false, IReadOnlyList<PlanQuantityDto>? Makes = null, IReadOnlyList<PlanQuantityDto>? Uses = null,
    string? Reason = null, int LevelRequired = 0, double Kept = 0, double ToXp = 0, string? Trap = null);

/// <summary>A skill's levels over a step (or the plan) and its XP when that started (StartXp), for live progress.</summary>
public sealed record PlanSkillChangeDto(ObjectRefDto Skill, int FromLevel, int ToLevel, double XpGained, double StartXp);

public sealed record PlanQuantityDto(ObjectRefDto Item, double Quantity);

/// <summary>
/// One goal worked out (or, under Children, an input an item goal needed first). Hours: its own; TotalHours: with
/// its children. Missing: inputs the bank lacked; FromBank: what it took from the bank. Combat: the training spot a
/// combat goal searched (enemy, loadout, XP per hour). Options: the calculator options that shape this step's rows (hunting:
/// the trap of each trap type it uses, trapless, bait), with the goal's choices selected; null when the step has none.
/// Task: the guild task its goal is for, and Left: what that still counted to when this was planned (a goal's own step only).
/// Unlucky: how many hours longer than its own hours it takes when its drops come late, which 1 time in 10 is even more (0: luck hardly matters).
/// </summary>
public sealed record PlanStepDto(string GoalId, string Title, double Hours, double TotalHours, bool Reached, ObjectRefDto? Item,
    string? Skill, string? RowId, TrainSpotDto? Combat, ObjectRefDto? Enemy, double Kills, OptimizeCandidateDto? Loadout,
    IReadOnlyList<ObjectRefDto> DroppedBy, string? Source, IReadOnlyList<PlanSourceDto> Sources, IReadOnlyList<PlanSegmentDto> Segments, IReadOnlyList<PlanSkillChangeDto> Skills,
    IReadOnlyList<PlanQuantityDto> Consumed, IReadOnlyList<PlanQuantityDto> Produced, IReadOnlyList<PlanQuantityDto> Missing,
    IReadOnlyList<PlanQuantityDto> FromBank, IReadOnlyList<string> Notes, IReadOnlyList<PlanStepDto> Children,
    IReadOnlyList<CalcOptionDto>? Options = null, IReadOnlyList<PlanQuantityDto>? Free = null, IReadOnlyList<PlanQuantityDto>? Currencies = null,
    double Wait = 0, string? Lane = null, double Quantity = 0, IReadOnlyDictionary<string, double>? Advances = null, PlanUnlockDto? Unlock = null,
    string? Task = null, double? Left = null, double Unlucky = 0);

/// <summary>The level that opens a step that can't be done yet: of a skill (its calculator key; Now: the one you have), for Action (with its icon). The closest one when there are several ways.</summary>
public sealed record PlanUnlockDto(string Skill, ObjectRefDto SkillRef, int Level, int Now, string Action, string? Icon);

/// <summary>An item no step could make: how many, and the hours to get one (and all) from scratch when known.</summary>
public sealed record PlanShoppingDto(ObjectRefDto Item, double Quantity, double? UnitHours, double? Hours);

/// <summary>
/// InputSkills/UsesCombat: what of the save the plan depends on beyond the bank and the skills it levels itself (those are
/// its progress); InputSignature: their state when it was computed (compare with GET /api/plan/inputs to know whether a save re-read changes the plan).
/// Stock: what it began with of everything its steps make or spend, with the ammo and potions you wear.
/// </summary>
public sealed record PlanResultDto(IReadOnlyList<PlanStepDto> Steps, double TotalHours, IReadOnlyList<PlanSkillChangeDto> Skills,
    IReadOnlyList<PlanShoppingDto> Shopping, IReadOnlyList<PlanQuantityDto> BankChange, IReadOnlyList<string> Notes,
    IReadOnlyList<string> InputSkills, bool UsesCombat, string InputSignature, IReadOnlyDictionary<string, double> StartBank,
    IReadOnlyList<PlanQuantityDto>? Free = null, IReadOnlyList<PlanQuantityDto>? Currencies = null,
    IReadOnlyList<PlanPassiveDto>? Passive = null, IReadOnlyList<PlanUpkeepDto>? RanchUpkeep = null,
    IReadOnlyList<PlanSkillChangeDto>? Techniques = null, IReadOnlyList<PlanDemandDto>? Demand = null,
    IReadOnlyList<PlanSharedStepDto>? SharedSteps = null, PlanBaselineDto? Baseline = null, double? UnmergedHours = null, IReadOnlyDictionary<string, double>? Stock = null);

/// <summary>
/// What the save held when the plan was computed: XP per skill (entity id) and the bank count of every item a step
/// makes, spends or is about. Live progress (POST /api/plan/progress) is measured against it.
/// </summary>
public sealed record PlanBaselineDto(IReadOnlyDictionary<string, double> Xp, IReadOnlyDictionary<string, double> Bank);

/// <summary>XP one plan step gains in a skill (entity id), from the XP it starts at in the plan.</summary>
public sealed record PlanTrackXpDto(string Skill, double StartXp, double XpGained);

/// <summary>
/// One plan step for live progress: its path in the step tree ("0/2/1"), goal id, the item it is about, its own hours,
/// and what it makes and spends itself (item id → quantity) and the XP it gains.
/// </summary>
public sealed record PlanTrackNodeDto(string Path, string GoalId, string? Item, double Hours, IReadOnlyDictionary<string, double> Produced,
    IReadOnlyDictionary<string, double> Consumed, IReadOnlyList<PlanTrackXpDto> Xp);

/// <summary>POST /api/plan/progress: a computed plan's steps, the baseline it was computed from, and its goals (for the guild tasks among them).</summary>
public sealed record PlanTrackRequestDto(IReadOnlyList<PlanTrackNodeDto> Nodes, PlanBaselineDto Baseline, IReadOnlyList<PlanGoalDto>? Goals = null);

/// <summary>
/// Live progress against the current save: share done (0–1) per step path that can be measured and per goal id, and
/// the save's XP per skill.
/// </summary>
public sealed record PlanTrackDto(IReadOnlyDictionary<string, double> Nodes, IReadOnlyDictionary<string, double> Goals, IReadOnlyDictionary<string, double> Xp);

/// <summary>One goal's share of an item (see <see cref="PlanDemandShare"/>).</summary>
public sealed record PlanDemandShareDto(double Need, double Bank, double Make, double Buy);

/// <summary>
/// An item across the plan's goals: goal key (the UI's goal tab: Group, else the goal's Id) → its need, bank, make and
/// buy. In order of first appearance.
/// </summary>
public sealed record PlanDemandDto(ObjectRefDto Item, IReadOnlyDictionary<string, PlanDemandShareDto> PerGoal);

/// <summary>One goal's part of a shared step: hours, actions, kills, and how many of its main item it makes.</summary>
public sealed record PlanSharedShareDto(double Hours, double Actions, double Kills, double Quantity);

/// <summary>
/// A step two or more goals have (same calculator rows, enemy and loadout, or training spot), merged: what it does and
/// each goal's part (goal key as in <see cref="PlanDemandDto"/>). Hours: all goals' together.
/// </summary>
public sealed record PlanSharedStepDto(string Key, string Title, ObjectRefDto? Item, ObjectRefDto? Row, string? SkillName, ObjectRefDto? Enemy,
    IReadOnlyDictionary<string, PlanSharedShareDto> PerGoal, double Hours);

/// <summary>What the save's pastures use over the plan's hours, by kind (Food, Treats, Maintenance, Replacements): not in the plan's steps.</summary>
public sealed record PlanUpkeepDto(string Kind, IReadOnlyList<PlanQuantityDto> Items);

public sealed record PlanInputsDto(string Signature);

/// <summary>The current save's XP per skill (entity id), for the Planner's live progress bars.</summary>
public sealed record PlanProgressDto(IReadOnlyDictionary<string, double> Xp);

/// <summary>A Mastery Guild task turned into plan goals (one per unfinished requirement).</summary>
public sealed record PlanTaskDto(string TaskId, string Name, ObjectRefDto Skill, int Points, IReadOnlyList<PlanGoalDto> Goals);

/// <summary>
/// The Planner: runs an ordered list of goals (<see cref="Planner"/>) against the calculators at the levels the plan
/// reaches, as a background job; and turns Mastery Guild tasks into goals.
/// </summary>
internal sealed class PlannerView(Lookups lk, SaveWatcher? save, CalcView calc, ItemView items, SimView sim, MasteryView mastery, CombatView combat)
{
    private readonly JobSlot<JobStatusDto<PlanResultDto>> _job = new();

    /// <summary>The calculators' fastest way to a level from an XP and a bank (<see cref="NextView.Legs"/>).</summary>
    public Func<string, double, int, Func<string, double>, IReadOnlyList<PlanLeg>>? Route { get; set; }

    /// <summary>Goal key of merged mode's shared-item goals (<see cref="PlanMerge"/>): they belong to no goal tab.</summary>
    public const string SharedTab = "shared";

    public JobStatusDto<PlanResultDto> Start(PlanRequestDto req)
    {
        if (save?.Current is null || calc.State is not { } state)
            throw new InvalidOperationException("The Planner needs a save: none is loaded.");
        var guild = new GuildNow(mastery);
        var left = req.Goals.Select(g => Left(g, guild)).ToList();
        var tasks = left.Where(x => x.Task is not null).DistinctBy(x => x.Goal.Id).ToDictionary(x => x.Goal.Id, x => (x.Task!, x.Count), StringComparer.Ordinal);
        var (goals, open) = MadeFirst(left.Select(x => ToGoal(x.Goal)).ToList(), state);
        var (bank, belts) = Stock();
        var job = _job.Start(new JobStatusDto<PlanResultDto>("", "starting", 0, goals.Count, 0, 0, false, null, null), (job, cancel, report) =>
        {
            var bestFor = req.Goals.SelectMany(g => g.BestLoadout ?? []).ToHashSet(StringComparer.Ordinal);
            var loadout = (req.Loadout ?? PlanLoadoutDto.Default).Normalized();
            var rates = new Rates(lk, calc, items, sim, combat, DroppedBy(), state, _combatCache, CombatSignature(state) + "|" + loadout.Key, bestFor, _loadoutCache,
                req.AlwaysBestLoadout, belts, Setup(req.Farming), bank, loadout) { Open = open, Way = Route };
            var lists = new PlanLists((req.Whitelist ?? []).ToHashSet(StringComparer.Ordinal), (req.Blacklist ?? []).ToHashSet(StringComparer.Ordinal));
            var techniques = save.Current.ReadAgilityTechniques();
            Action<PlanProgress> progress = p =>
                report(new JobStatusDto<PlanResultDto>(job.Id, p.Phase, p.Phase == "planning" ? p.GoalsDone : p.Done,
                    p.Phase == "planning" ? p.Goals : p.Total, p.Fraction, 0, false, null, null));
            var result = new Planner(rates, state.Xp, bank, cancel, lists, req.Overnight, req.FightSupplies, techniques).Run(goals, progress);
            var tabs = req.Goals.ToDictionary(g => g.Id, g => g.Group ?? g.Id, StringComparer.Ordinal);
            string Key(string id) => id.StartsWith(PlanMerge.Prefix, StringComparison.Ordinal) ? SharedTab
                : id.EndsWith(FirstGoal, StringComparison.Ordinal) ? Key(id[..^FirstGoal.Length]) : tabs.GetValueOrDefault(id, id);
            // Merged mode: plan again with the items two or more goals make run first, sized for all of them.
            double? plain = null;
            var planned = goals;
            if (req.MergeShared && PlanMerge.SharedFirst(goals, result, Key, bank) is { Count: > 0 } first)
            {
                plain = result.TotalHours;
                planned = [.. first, .. goals];
                result = new Planner(rates, state.Xp, bank, cancel, lists, req.Overnight, req.FightSupplies, techniques).Run(planned, progress);
            }
            var dto = Dto(WithFirst(result), rates, planned, state, Key, bank) with { UnmergedHours = plain };
            dto = dto with { Steps = dto.Steps.Select(s => tasks.TryGetValue(s.GoalId, out var t) ? s with { Task = t.Item1, Left = t.Count } : s).ToList() };
            return new JobStatusDto<PlanResultDto>(job.Id, "done", goals.Count, goals.Count, 1, 0, true, null, dto);
        });
        return Status(job.Id)!;
    }

    /// <summary>What there is to use: the bank, the potions on the toolbelts and the ammo you wear; and the toolbelts.</summary>
    private (Dictionary<string, double> Bank, IReadOnlyDictionary<string, Dictionary<string, (string Item, int Quantity)>> Belts) Stock()
    {
        var bank = save!.Bank.ToDictionary(kv => kv.Key, kv => (double)kv.Value, StringComparer.Ordinal);
        // Skilling consumables already on a toolbelt (potions) are owned stock too: rows spend them before more are made.
        var belts = save.Current!.ReadToolbelts();
        foreach (var (key, entity) in CalcView.SkillKeys)
            foreach (var (_, (item, qty)) in belts.GetValueOrDefault(entity) ?? [])
                if (qty > 0 && Consumable(item)) bank[item] = bank.GetValueOrDefault(item) + qty;
        // So are fight supplies outside the bank: potions on the combat toolbelt, worn ammo.
        foreach (var (_, (item, qty)) in belts.GetValueOrDefault(Melvor.Calc.CombatFight.Entity) ?? [])
            if (qty > 0 && Consumable(item)) bank[item] = bank.GetValueOrDefault(item) + qty;
        foreach (var sl in save.Current!.ReadEquipment()?.Slots ?? [])
            if (sl.ItemId is { } worn && !sl.IsOccupied && sl.Quantity > 0 && Ammo(worn)) bank[worn] = bank.GetValueOrDefault(worn) + sl.Quantity;
        return (bank, belts);
    }

    /// <summary>
    /// The steps to these items from what there is now, at once and beside the plan: for what a fight uses up (<see cref="GameQueue.QueueStock"/>). None of
    /// it is fought for.
    /// </summary>
    public IReadOnlyList<PlanStepDto> Make(IReadOnlyList<PlanGoalDto> asked)
    {
        if (save?.Current is null || calc.State is not { } state) return [];
        var (bank, belts) = Stock();
        var goals = asked.Select(ToGoal).ToList();
        var loadout = PlanLoadoutDto.Default;
        var rates = new Rates(lk, calc, items, sim, combat, new Dictionary<string, HashSet<string>>(), state, _combatCache, CombatSignature(state) + "|" + loadout.Key, new HashSet<string>(StringComparer.Ordinal), _loadoutCache,
            false, belts, Setup(null), bank, loadout) { Way = Route };
        var lists = new PlanLists(new HashSet<string>(StringComparer.Ordinal), DefaultLists().Blacklist.Select(i => i.Id).ToHashSet(StringComparer.Ordinal));
        var result = new Planner(rates, state.Xp, bank, CancellationToken.None, lists, false, false, save.Current.ReadAgilityTechniques()).Run(goals, null);
        return Dto(result, rates, goals, state, id => id, bank).Steps;
    }

    /// <summary>The pickaxes whose damaged form only drops from geodes (Smithing repairs it): both forms are blacklisted by default.</summary>
    private static readonly string[] DefaultBlacklist =
    [
        "StonersPickaxe", "StonersPickaxeDamaged", "EssenceImbuedPickaxe", "EssenceImbuedPickaxeDamaged",
        "InfernalPickaxe", "InfernalPickaxeDamaged", "GemstonePickaxe", "GemstonePickaxeDamaged",
    ];

    /// <summary>
    /// Default lists: an empty whitelist (Farming produce comes from the plots now, as a passive lane) and the geode
    /// pickaxes (blacklist).
    /// </summary>
    public PlanListsDto DefaultLists()
    {
        var banned = DefaultBlacklist.Select(i => GameData.Qualify("MelvorBase", i)).Where(i => lk.Data.Get("Item", i) is not null);
        return new([], banned.Select(ItemRef).ToList());
    }

    /// <summary>Ammo (arrows, bolts, knives…): equipment with an ammo type, spent as it is used.</summary>
    private bool Ammo(string itemId) =>
        lk.Data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Equipment", out var eq) && eq.ValueKind == System.Text.Json.JsonValueKind.Object
        && Melvor.Calc.ActionCtx.Str(eq, "AmmoType") is not null;

    /// <summary>A toolbelt item spent as it is used (a potion): stackable with ConsumesOn triggers.</summary>
    private bool Consumable(string itemId) => Consumable(lk, itemId);

    private static bool Consumable(Lookups lk, string itemId) =>
        lk.Data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Toolbelt", out var tb) && tb.ValueKind == System.Text.Json.JsonValueKind.Object
        && tb.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.True
        && tb.TryGetProperty("ConsumesOn", out var on) && on.ValueKind == System.Text.Json.JsonValueKind.Array && on.GetArrayLength() > 0;

    public JobStatusDto<PlanResultDto>? Status(string id) => _job.Get(id) is { } job ? job.Status() : null;

    /// <summary>Training searches by skill set and combat setup, kept across plan runs (the search takes tens of seconds).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TrainSpotDto?> _combatCache = new(StringComparer.Ordinal);

    /// <summary>Best-loadout searches by enemy and combat setup, kept across plan runs.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)?> _loadoutCache =
        new(StringComparer.Ordinal);

    /// <summary>What the training search depends on: combat skill levels, worn items, slots still locked, the gear you own and the food you picked.</summary>
    private string CombatSignature(PlayerState state) =>
        string.Join(",", SimView.TrainableSkills.Select(s => state.Level(s).ToString(CultureInfo.InvariantCulture)))
        + "|" + string.Join(",", state.WornItems.Order(StringComparer.Ordinal))
        + "|" + string.Join(",", sim.LockedSlotPins().Keys.Order(StringComparer.Ordinal))
        + "|" + sim.GearKey();

    private IReadOnlyDictionary<string, HashSet<string>>? _droppedBy;

    /// <summary>Item → the enemies whose drop table names it (game data only, built once).</summary>
    private IReadOnlyDictionary<string, HashSet<string>> DroppedBy()
    {
        if (_droppedBy is not null) return _droppedBy;
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var e in lk.Data.OfType("Enemy"))
            if (e.Json.TryGetProperty("Drops", out var d)) Walk(d, e.Id);
        return _droppedBy = map;

        void Walk(System.Text.Json.JsonElement el, string enemy)
        {
            switch (el.ValueKind)
            {
                case System.Text.Json.JsonValueKind.String:
                    if (el.GetString() is { } id && lk.Data.Get("Item", id) is not null)
                        (map.TryGetValue(id, out var set) ? set : map[id] = new HashSet<string>(StringComparer.Ordinal)).Add(enemy);
                    break;
                case System.Text.Json.JsonValueKind.Object:
                    foreach (var p in el.EnumerateObject()) Walk(p.Value, enemy);
                    break;
                case System.Text.Json.JsonValueKind.Array:
                    foreach (var x in el.EnumerateArray()) Walk(x, enemy);
                    break;
            }
        }
    }

    /// <summary>The current save's state of what a plan depends on (levels of these skills, and the combat setup).</summary>
    public PlanInputsDto Inputs(IReadOnlyList<string> skills, bool combat) =>
        new(calc.State is { } state ? Signature(state, skills, combat) : "");

    /// <summary>Among a plan's <see cref="PlanResultDto.InputSkills"/>: the gear you own (not what of it you wear), for a fight that none of it wins.</summary>
    private const string OwnedGear = "gear";

    private string Signature(PlayerState state, IReadOnlyList<string> skills, bool combat) =>
        string.Join(",", skills.Order(StringComparer.Ordinal).Select(s => $"{s}={(s == OwnedGear ? sim.GearKey() : state.Level(s))}")) + (combat ? "|" + CombatSignature(state) : "");

    public bool Cancel(string id) => _job.Cancel(id);

    private bool IsTrap(string item) =>
        lk.Data.Get("Item", item) is { } i && i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object && c.TryGetProperty("MelvorBase:HuntingTrap", out _);

    /// <summary>The guild task a goal is for: its id has it too, for those a plan kept from before 1.9.4.</summary>
    internal static string? TaskOf(PlanGoalDto g) => g.Task ?? (g.Id.StartsWith("mt:", StringComparison.Ordinal) && g.Id.IndexOf('#') is > 3 and var end ? g.Id[3..end] : null);

    /// <summary>
    /// A guild goal with what the game still wants of it, whatever it was when you added it: nothing (a line without steps) once its task is complete or its
    /// rank is there. Task: the guild task; Count: what it still counts to.
    /// </summary>
    private (PlanGoalDto Goal, string? Task, double? Count) Left(PlanGoalDto g, GuildNow guild)
    {
        if (guild.Done(g)) return (new PlanGoalDto(g.Id, "note", Text: g.Label ?? g.GroupLabel ?? "", Group: g.Group, GroupLabel: g.GroupLabel), null, null);
        if (g.Kind is not ("action" or "item" or "kill") || guild.Task(g) is not var (skill, task)) return (g, null, null);
        g = g with { Task = task.Id };
        var now = MasteryGoals(skill, task).Where(x => x.Kind != "note").ToList();
        if (now.Count == 0)
        {
            var (type, _, _, item) = mastery.GoalOf(task.Id);
            if (g is not { Kind: "action", Skill: { } key, RowId: { } id } || task.Max is not { } max || NextMath.Uncounted(type, item, i => MoneyView.SellGp(lk.Data, i)) is not { } counts
                || calc.Table(key, new Dictionary<string, string?>())?.Rows.FirstOrDefault(r => r.Id == id) is not { } row || counts(row) is not (> 0 and var perHour)) return (g, task.Id, null);
            double missing = Math.Max(0, max - (task.Progress ?? 0));
            return (g with { Count = Math.Min(g.Count ?? double.MaxValue, Math.Ceiling(missing / perHour * NextMath.ActionsPerHour(row) - 1e-6)) }, task.Id, missing);
        }
        // Never more than the goal said: the goals before it can do part of the same task.
        if (now.FirstOrDefault(x => x.Kind == g.Kind && x.Label == g.Label) is not { } same) return (g, task.Id, g.Count ?? g.Quantity);
        return g.Kind == "item" ? (g with { Quantity = Math.Min(g.Quantity ?? double.MaxValue, same.Quantity ?? double.MaxValue) } is var i ? (i, task.Id, i.Quantity) : default)
            : g with { Count = Math.Min(g.Count ?? double.MaxValue, same.Count ?? double.MaxValue) } is var a ? (a, task.Id, a.Count) : default;
    }

    /// <summary>
    /// What a hunting task wants of a catch: "with bait" is planned with it, bait and all, and of catches "without failing" there have to be more, because
    /// only those on the first try count.
    /// </summary>
    private PlanGoalDto Hunt(PlanGoalDto dto)
    {
        var g = Baited(dto);
        if (g is not { Kind: "action", Skill: "hunting" } || !mastery.HuntingGoal(TaskOf(g)).FirstTry) return g;
        var options = g.Options?.GetValueOrDefault("hunting")?.ToDictionary(kv => kv.Key, kv => (string?)kv.Value) ?? [];
        double chance = calc.Table("hunting", options)?.Rows.Where(r => r.Id == g.RowId || g.Rows?.Contains(r.Id) == true).Select(r => NextMath.Value(r, "trap")).DefaultIfEmpty(1).Min() ?? 1;
        return chance is > 0 and < 1 ? g with { Count = Math.Ceiling((g.Count ?? 0) / chance) } : g;
    }

    private PlanGoalDto Baited(PlanGoalDto g)
    {
        if (g is not { Kind: "action", Skill: "hunting" } || !mastery.HuntingGoal(TaskOf(g)).Bait) return g;
        var options = g.Options is null ? new Dictionary<string, Dictionary<string, string>>() : new Dictionary<string, Dictionary<string, string>>(g.Options);
        options["hunting"] = new Dictionary<string, string>(options.GetValueOrDefault("hunting") ?? []) { ["bait"] = "on" };
        return g with { Options = options };
    }

    private PlanGoal ToGoal(PlanGoalDto dto)
    {
        var g = Hunt(dto);
        return ToGoalKind(g) with
        {
            Sources = g.Sources,
            Options = g.Options?.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, string>)kv.Value, StringComparer.Ordinal),
            Overnight = g.Overnight,
            FightSupplies = g.FightSupplies,
        };
    }

    private static PlanGoal ToGoalKind(PlanGoalDto g) => g.Kind switch
    {
        "level" => new SkillLevelGoal(g.Id, g.Skill ?? "", g.Target ?? 1, g.Method switch
        {
            "xprate" => LevelMethod.XpPerHour,
            "chosen" => LevelMethod.Chosen,
            _ => LevelMethod.Fastest,   // "selfsufficient" too: what plans from before 1.5.4 call it
        }, g.Rows ?? []) { UseBank = g.UseBank ?? true },
        "action" => new ActionGoal(g.Id, g.Skill ?? "", g.RowId is { } one ? [one] : g.Rows ?? [], g.Count ?? 0) { UseBank = g.UseBank ?? true, Outputs = g.Outputs == true, Steps = g.Steps == true },
        "item" => new ItemGoal(g.Id, g.Item ?? "", g.Quantity ?? 0, g.UseBank ?? true)
        {
            From = g.From switch
            {
                null => null,
                "farming" => $"{Planner.PassivePrefix}{PlanPassive.Farm}:",
                "ranching" => $"{Planner.PassivePrefix}{PlanPassive.Ranch}:",
                "combat" => "enemy:",
                { } skill => $"row:{skill}/",
            },
        },
        "technique" => new TechniqueGoal(g.Id, GameData.Qualify("MelvorBase", g.Technique ?? ""), g.Target ?? 1) { UseBank = g.UseBank ?? true },
        "kill" => new KillGoal(g.Id, (g.Enemies ?? []).Select(e => GameData.Qualify("MelvorBase", e)).ToList(), g.Count ?? 0,
            g.Style, g.Stance, g.Measure == "damage", g.Label) { MinHit = g.Measure == "hits" ? g.MinHit : null, Evades = g.Measure == "evades" },
        "combat" => new CombatLevelGoal(g.Id, (g.Skills ?? []).Select(s => GameData.Qualify("MelvorBase", s)).ToList(), g.Target ?? 1,
            g.XpPerHour?.ToDictionary(kv => GameData.Qualify("MelvorBase", kv.Key), kv => kv.Value, StringComparer.Ordinal), g.Label),
        _ => new NoteGoal(g.Id, g.Text ?? g.Label ?? ""),
    };

    // ---- result → DTO ---------------------------------------------------------------------------------------------

    private ObjectRefDto SkillRef(string keyOrEntity)
    {
        string entity = keyOrEntity.Contains(':') ? keyOrEntity
            : CalcView.SkillKeys.FirstOrDefault(s => s.Key == keyOrEntity).Entity ?? keyOrEntity;
        return new ObjectRefDto(entity, "Skill", Skills.Name(entity), Skills.Icon(entity));
    }

    private ObjectRefDto EnemyRef(string id) => lk.Ref("Enemy", id) with { Icon = lk.Data.Get("Enemy", id)?.Icon };

    private ObjectRefDto ItemRef(string id) => lk.Ref(lk.Data.Get("Item", id) is null ? "Currency" : "Item", id);

    private IReadOnlyList<PlanQuantityDto> Quantities(IReadOnlyDictionary<string, double> q) =>
        q.Where(kv => Math.Abs(kv.Value) > 1e-9).OrderByDescending(kv => Math.Abs(kv.Value))
            .Select(kv => new PlanQuantityDto(ItemRef(kv.Key), kv.Value)).ToList();

    private PlanSkillChangeDto Skill(PlanSkillChange s) => new(SkillRef(s.Skill), s.FromLevel, s.ToLevel, s.XpGained, s.StartXp);

    private PlanResultDto Dto(PlanResult r, Rates rates, IReadOnlyList<PlanGoal> goals, PlayerState state, Func<string, string> goalKey, IReadOnlyDictionary<string, double> bank)
    {
        // Skills whose level shaped the plan: every skill a step levelled or used (their start level sets the rates).
        var skills = new HashSet<string>(StringComparer.Ordinal);
        var bankItems = new HashSet<string>(StringComparer.Ordinal);
        bool lost = false;
        void Walk(PlanStep s)
        {
            if (s.ItemId is not null) bankItems.Add(s.ItemId);
            lost |= !s.Reached && s.DroppedBy.Count > 0;
            foreach (var k in s.Skills) skills.Add(k.Skill);
            foreach (var seg in s.Segments) if (rates.SkillEntity(seg.Skill) is { } e) skills.Add(e);
            foreach (var c in s.Children) Walk(c);
        }
        foreach (var s in r.Steps) Walk(s);
        var touched = new HashSet<string>(bankItems, StringComparer.Ordinal);
        void Touch(PlanStep s)
        {
            touched.UnionWith(s.Produced.Keys);
            touched.UnionWith(s.Consumed.Keys);
            touched.UnionWith(s.FromBank.Keys);
            foreach (var c in s.Children) Touch(c);
        }
        foreach (var s in r.Steps) Touch(s);
        foreach (var g in goals)
            if (g switch { SkillLevelGoal l => l.Skill, ActionGoal a => a.Skill, TechniqueGoal => "agility", _ => null } is { } key && rates.SkillEntity(key) is { } e) skills.Add(e);
        bool combat = goals.Any(g => g is CombatLevelGoal { XpPerHour: null });
        // A fight too hard for the gear you own is looked at again once you own something else, or a level more.
        if (lost || goals.Any(g => g is KillGoal && r.Steps.Any(s => s.GoalId == g.Id && !s.Reached))) skills.UnionWith([.. SimView.TrainableSkills, OwnedGear]);
        // Skills the plan itself levels are its progress (the live bars show it), not a reason to recompute.
        skills.ExceptWith(r.Skills.Select(k => k.Skill));
        var list = skills.Order(StringComparer.Ordinal).ToList();
        return new(
            r.Steps.Select(s =>
            {
                var goal = goals.FirstOrDefault(g => g.Id == s.GoalId);
                var step = Step(s, rates, goal?.Options);
                return !s.Reached && step.Unlock is null && goal is ActionGoal a ? step with { Unlock = Unlock(a.Rows.Select(x => (a.Skill, x))) } : step;
            }).ToList(), r.TotalHours, r.Skills.Select(Skill).ToList(),
            r.Shopping.Select(l => new PlanShoppingDto(ItemRef(l.ItemId), l.Quantity, l.UnitHours, l.UnitHours * l.Quantity)).ToList(),
            Quantities(r.BankChange), r.Notes, list, combat, Signature(state, list, combat),
            bankItems.ToDictionary(i => i, i => (double)(save?.Bank.GetValueOrDefault(i) ?? 0), StringComparer.Ordinal),
            Quantities(r.Free ?? new Dictionary<string, double>()), Quantities(r.Currencies ?? new Dictionary<string, double>()),
            (r.Passive ?? []).Select(p => new PlanPassiveDto(p.Lane, p.Name, p.Kind, p.Hours, p.Waited, Quantities(p.Gave), Quantities(p.Took),
                p.Xp.Select(kv => new PlanSkillXpDto(SkillRef(kv.Key), kv.Value)).ToList())).ToList(),
            r.TotalHours > 0
                ? rates.RanchUpkeepPerHour(state.Xp).OrderBy(kv => Array.IndexOf(UpkeepOrder, kv.Key))
                    .Select(kv => new PlanUpkeepDto(kv.Key, Quantities(kv.Value.ToDictionary(x => x.Key, x => x.Value * r.TotalHours)))).ToList()
                : [],
            (r.Techniques ?? []).Select(t => new PlanSkillChangeDto(lk.Ref("AgilityTechnique", t.Skill), t.FromLevel, t.ToLevel, t.XpGained, t.StartXp)).ToList(),
            PlanDemand.Demand(r.Steps, goalKey).Select(l => new PlanDemandDto(ItemRef(l.ItemId),
                l.PerGoal.ToDictionary(kv => kv.Key, kv => new PlanDemandShareDto(kv.Value.Need, kv.Value.Bank, kv.Value.Make, kv.Value.Buy)))).ToList(),
            PlanDemand.Shared(r.Steps, goalKey).Select(x => new PlanSharedStepDto(x.Key, x.Title, x.ItemId is null ? null : ItemRef(x.ItemId),
                x.Skill is not null && x.RowId is not null ? rates.RowRef(x.Skill, x.RowId, x.Title) : null,
                x.Skill is null ? null : SkillRef(x.Skill).Name, x.Enemy is null ? x.CombatSpot is null ? null : _combatCache.GetValueOrDefault(x.CombatSpot)?.Enemy : EnemyRef(x.Enemy),
                x.PerGoal.ToDictionary(kv => kv.Key, kv => new PlanSharedShareDto(kv.Value.Hours, kv.Value.Actions, kv.Value.Kills, kv.Value.Quantity)), x.Hours)).ToList(),
            new PlanBaselineDto(new Dictionary<string, double>(state.Xp, StringComparer.Ordinal),
                touched.ToDictionary(i => i, i => (double)(save?.Bank.GetValueOrDefault(i) ?? 0), StringComparer.Ordinal)),
            Stock: touched.ToDictionary(i => i, i => bank.GetValueOrDefault(i), StringComparer.Ordinal));
    }

    private static readonly string[] UpkeepOrder = ["Food", "Treats", "Maintenance", "Replacements"];

    /// <summary>
    /// The passive lanes' setup: plots per Farming category the plan may use (those unlocked in the save, at most the
    /// number asked for), compost (none unless asked), and the save's pastures that hold animals.
    /// </summary>
    private PassiveSetup Setup(PlanFarmingDto? farming)
    {
        var unlocked = UnlockedPlots();
        var plots = unlocked.ToDictionary(kv => kv.Key,
            kv => farming?.Plots?.TryGetValue(kv.Key, out var want) == true ? Math.Clamp(want, 0, kv.Value) : kv.Value, StringComparer.Ordinal);
        string? compost = farming?.Compost is { Length: > 0 } c && lk.Data.Get("Item", c) is not null ? c : null;
        var lands = RanchPastures.Lands(save?.Current);
        return new PassiveSetup(plots, compost, lands);
    }

    /// <summary>Farming category id → plots the save has unlocked in it.</summary>
    internal Dictionary<string, int> UnlockedPlots()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in save?.Current?.ReadFarmingPlots() ?? [])
            if (p.State != Melvor.Core.Saves.FarmingPlotSave.Locked && lk.Data.Get("FarmingPlot", p.Plot) is { } plot
                && Melvor.Calc.ActionCtx.Str(plot.Json, "Category") is { } cat)
                counts[cat] = counts.GetValueOrDefault(cat) + 1;
        return counts;
    }

    /// <summary>The Planner's farming and ranching setup: categories with their unlocked plots, composts you own, pastures.</summary>
    public PlanPassiveSetupDto PassiveSetupInfo()
    {
        var unlocked = UnlockedPlots();
        var cats = lk.Data.OfType("FarmingCategory").Select(c => new PlanFarmCategoryDto(c.Id, c.DisplayName ?? c.Id, c.Icon, unlocked.GetValueOrDefault(c.Id),
            lk.Data.OfType("FarmingPlot").Count(p => Melvor.Calc.ActionCtx.Str(p.Json, "Category") == c.Id))).Where(c => c.Total > 0).ToList();
        var composts = Melvor.Calc.Farming.Composts(lk.Data).Select(i => new PlanQuantityDto(ItemRef(i.Id), save?.Bank.GetValueOrDefault(i.Id) ?? 0)).ToList();
        var pastures = (save?.Current?.ReadRanching() ?? []).Where(l => l.Purchased).Select(l =>
        {
            var encl = l.Enclosure is { } e ? lk.Data.Get("RanchingEnclosure", e) : null;
            return new PlanPastureDto(l.Land, lk.NameOf("RanchingLand", l.Land), encl?.DisplayName, encl is null ? 0 : (int)Melvor.Calc.ActionCtx.Num(encl.Json, "AnimalLimit"),
                l.Animals.GroupBy(a => a.Animal, StringComparer.Ordinal).Select(g => new PlanQuantityDto(lk.Ref("RanchingAnimal", g.Key)
                    with { Icon = lk.Data.Get("RanchingAnimal", g.Key)?.Icon }, g.Count())).ToList());
        }).ToList();
        return new PlanPassiveSetupDto(cats, composts, pastures);
    }

    public PlanProgressDto Progress() => new(calc.State?.Xp ?? new Dictionary<string, double>());

    /// <summary>
    /// Live progress of a computed plan (<see cref="PlanTracking"/>) against the current save's XP and bank, measured
    /// from the plan's baseline; no planning. Of guild goals the game says whether they're done, both ways: all their steps are once the task is, and
    /// a goal isn't before that, even when everything planned for it is made.
    /// </summary>
    public PlanTrackDto Track(PlanTrackRequestDto req)
    {
        var xp = calc.State?.Xp ?? new Dictionary<string, double>();
        var bank = (save?.Bank ?? []).ToDictionary(kv => kv.Key, kv => (double)kv.Value, StringComparer.Ordinal);
        var nodes = req.Nodes.Select(n => new ProgressNode(n.Path, n.GoalId, n.Item, n.Hours, n.Produced, n.Consumed,
            n.Xp.Select(x => new ProgressXp(x.Skill, x.StartXp, x.XpGained)).ToList())).ToList();
        var guild = new GuildNow(mastery);
        var done = (req.Goals ?? []).Where(guild.Done).SelectMany(g => new[] { g.Id, g.Id + FirstGoal }).ToHashSet(StringComparer.Ordinal);
        var open = (req.Goals ?? []).Where(g => !done.Contains(g.Id) && g.Kind != "note" && guild.Task(g) is not null).Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var r = PlanTracking.Compute(nodes, new ProgressBaseline(req.Baseline.Xp, req.Baseline.Bank), xp, bank, done);
        var own = nodes.Where(n => open.Contains(n.GoalId) && !n.Path.Contains('/')).Select(n => n.Path).ToHashSet(StringComparer.Ordinal);
        return new PlanTrackDto(r.Nodes.ToDictionary(n => n.Key, n => own.Contains(n.Key) ? Math.Min(n.Value, NotYet) : n.Value, StringComparer.Ordinal),
            r.Goals.ToDictionary(g => g.Key, g => open.Contains(g.Key) ? Math.Min(g.Value, NotYet) : g.Value, StringComparer.Ordinal), xp);
    }

    /// <summary>As far as a guild goal gets while the game doesn't call it done.</summary>
    private const double NotYet = 0.99;

    private PlanStepDto Step(PlanStep s, Rates rates, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? options) => new(
        s.GoalId, s.Title, s.Hours, s.TotalHours, s.Reached, s.ItemId is null ? null : ItemRef(s.ItemId), s.Skill, s.RowId,
        s.CombatSpot is null ? null : _combatCache.GetValueOrDefault(s.CombatSpot),
        s.Enemy is null ? null : EnemyRef(s.Enemy), s.Kills,
        s.FightLoadout is null ? null : _loadoutCache.GetValueOrDefault(s.FightLoadout)?.Loadout,
        s.DroppedBy.Select(EnemyRef).ToList(), s.Source,
        s.Sources.Select(o => new PlanSourceDto(o.Key, o.Name, o.Skill is null ? null : SkillRef(o.Skill),
            o.Key.StartsWith("enemy:", StringComparison.Ordinal) ? lk.Data.Get("Enemy", o.Key[6..])?.Icon
                : o.Key.StartsWith("row:", StringComparison.Ordinal) ? o.Skill is null ? null : rates.RowRef(o.Skill, o.Key[(o.Key.IndexOf('/') + 1)..], o.Name).Icon
                : o.Key.StartsWith(Planner.PassivePrefix, StringComparison.Ordinal) ? PassiveIcon(o.Key[Planner.PassivePrefix.Length..])
                : ItemRecipes.Icon(lk, o.Key),
            o.PerHour, o.Available, o.HoursPerUnit, o.Note, SourceKind(o.Key), o.Takes is { Count: > 0 } t ? Quantities(t) : null, o.Untried)).ToList(),
        s.Segments.Select(x => new PlanSegmentDto(x.Skill, rates.RowRef(x.Skill, x.RowId, x.Name), x.FromLevel, x.ToLevel, x.XpPerHour, x.Hours, x.Actions,
            x.BankInputs, x.Variant == PlanRow.NoPotion, x.Gives is { Count: > 0 } g ? Quantities(g) : null, x.Costs is { Count: > 0 } c ? Quantities(c) : null,
            x.Reason, x.LevelRequired, x.Kept, x.ToXp, x.Skill == "hunting" ? x.Costs?.Keys.FirstOrDefault(IsTrap) : null)).ToList(),
        s.Skills.Select(Skill).ToList(), Quantities(s.Consumed), Quantities(s.Produced), Quantities(s.Missing), Quantities(s.FromBank),
        [.. s.Segments.Where(x => rates.Deadly(x.Skill, x.RowId)).Select(x => x.Name).Distinct()
                .Select(n => $"{n} can kill you if you leave it running: its hits get past your auto-eat."), .. s.Notes],
        s.Children.Select(c => Step(c, rates, options)).ToList(), HuntingOptions(s, rates, options?.GetValueOrDefault("hunting")),
        Quantities(s.Free), Quantities(s.Currencies), s.Wait, s.Lane, s.Quantity, s.Advances.Count > 0 ? s.Advances : null,
        s.Reached ? null : Unlock(s.Sources.Where(o => !o.Available && o.Skill is not null && o.Key.StartsWith("row:", StringComparison.Ordinal)).Select(o => (o.Skill!, o.Key[(o.Key.IndexOf('/') + 1)..]))), Unlucky: Unlucky(s));

    /// <summary>What a step for an item can take on top of its average: a drop that is one in hundreds comes when it comes.</summary>
    private double Unlucky(PlanStep s)
    {
        if (s.ItemId is not { } item || !s.Produced.TryGetValue(item, out double made) || made <= 0 || s.Hours <= 0) return 0;
        double late = 1;
        if (s.Enemy is { } foe) late = lk.Data.Get("Enemy", foe) is { } enemy && Melvor.Calc.DropOdds.Of(enemy, item) is { } odds ? odds.Unlucky(made, sure: Melvor.Calc.DropOdds.Mostly) : 1;
        else if (s.Segments.Sum(x => x.Actions) is > 0 and var actions && made / actions is < 0.5 and var each) late = Melvor.Calc.DropOdds.Slow(made, 1 - each, Melvor.Calc.DropOdds.Mostly);
        double more = s.Hours * (late - 1);
        return late >= 1.05 && more >= 0.02 ? more : 0;
    }

    /// <summary>The closest of these calculator rows that a level would open, and nothing but a level (or what the plan makes first, <see cref="MadeFirst"/>).</summary>
    private PlanUnlockDto? Unlock(IEnumerable<(string Skill, string Row)> rows)
    {
        if (calc.State is not { } state) return null;
        PlanUnlockDto? best = null;
        foreach (var (skill, id) in rows)
        {
            if (CalcView.SkillKeys.FirstOrDefault(k => k.Key == skill).Entity is not { } entity || calc.SourceType(skill) is not { } type || lk.Data.Get(type, id) is not { } recipe
                || calc.Table(skill, new Dictionary<string, string?>())?.Rows.FirstOrDefault(r => r.Id == id) is not { } row) continue;
            int now = state.Level(entity);
            if (row.LevelRequired <= now || (best is not null && best.Level <= row.LevelRequired)
                || (!RecipeRequirements.OtherThanLevel(state)(recipe) && RecipeRequirements.MadeFirst(recipe, entity, state) is null)) continue;
            best = new PlanUnlockDto(skill, SkillRef(entity), row.LevelRequired, now, row.Name, row.Icon);
        }
        return best;
    }

    private const string FirstGoal = "#first";

    /// <summary>
    /// Goals for a recipe that only opens after making enough of another (a P2 potion after its P1) get that other one planned right
    /// before them, once for all of them, and a hunt with bait its bait; Open: those recipes ("skill|row"), which the plan may then use.
    /// </summary>
    private (List<PlanGoal> Goals, HashSet<string> Open) MadeFirst(IReadOnlyList<PlanGoal> goals, PlayerState state)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        var made = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<PlanGoal>();
        foreach (var g in goals)
        {
            var rows = g switch
            {
                ActionGoal a => a.Rows.Select(r => (a.Skill, Row: r)).ToList(),
                ItemGoal i => calc.Producers(i.ItemId).Where(e => i.From is null || i.From == $"row:{e.Skill}/").Select(e => (e.Skill, Row: e.RowId)).ToList(),
                _ => [],
            };
            var needs = rows.Select(r => (r.Skill, r.Row, First: CalcView.SkillKeys.FirstOrDefault(k => k.Key == r.Skill).Entity is { } entity && calc.SourceType(r.Skill) is { } type
                && lk.Data.Get(type, r.Row) is { } recipe ? RecipeRequirements.MadeFirst(recipe, entity, state) : null)).ToList();
            // Any of its actions open without it: nothing to make first.
            if (needs.Count > 0 && needs.TrueForAll(n => n.First is not null) && needs[0].First is { } first && needs.TrueForAll(n => n.First!.Value.Item == first.Item))
            {
                foreach (var n in needs) open.Add(n.Skill + "|" + n.Row);
                var makers = calc.Producers(first.Item).Where(e => e.Skill == needs[0].Skill).Select(e => e.RowId).ToList();
                if (made.Add(first.Item) && makers.Count > 0)
                    all.Add(new ActionGoal(g.Id + FirstGoal, needs[0].Skill, makers, Math.Ceiling(needs.Max(n => n.First!.Value.Count))) { Outputs = true });
            }
            if (Baits(g) is { } baits) all.Add(new ItemGoal(g.Id + FirstGoal, baits.Bait, baits.Count, true));
            all.Add(g);
        }
        return (all, open);
    }

    /// <summary>
    /// The bait a hunt with bait wants in the bank before it starts: each try takes one, and with bad luck there are more tries than the average. Without
    /// any the game hunts on, but no guild task counts that.
    /// </summary>
    private (string Bait, double Count)? Baits(PlanGoal g)
    {
        if (g is not ActionGoal { Skill: "hunting", Rows: [var animal], Count: > 0 and var n } || g.Options?.GetValueOrDefault("hunting") is not { } chosen || chosen.GetValueOrDefault("bait") != "on"
            || lk.Data.Get("HuntingAnimal", animal) is not { } a || Melvor.Calc.ActionCtx.Str(a.Json, "PreferredBait") is not { } bait
            || calc.Table("hunting", chosen.ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.Ordinal))?.Rows.FirstOrDefault(r => r.Id == animal) is not { } row
            || NextMath.Value(row, "trap") is not (> 0 and <= 1 and var chance)) return null;
        return (bait, Math.Ceiling(NextMath.Tries(n, chance)));
    }

    /// <summary>What was planned to be made first becomes the first part of the goal it's for.</summary>
    private static PlanResult WithFirst(PlanResult r)
    {
        var steps = new List<PlanStep>();
        PlanStep? first = null;
        foreach (var s in r.Steps)
        {
            if (s.GoalId.EndsWith(FirstGoal, StringComparison.Ordinal)) { first = s; continue; }
            if (first is not null) s.Children.Insert(0, first);
            first = null;
            steps.Add(s);
        }
        return r with { Steps = steps };
    }

    /// <summary>Source kind: the key's prefix (row, enemy, shop, open, upgrade); passive producers: farm or ranch.</summary>
    private static string SourceKind(string key)
    {
        if (key.StartsWith(Planner.PassivePrefix, StringComparison.Ordinal))
            return key[Planner.PassivePrefix.Length..].StartsWith(PlanPassive.Farm, StringComparison.Ordinal) ? PlanPassive.Farm : PlanPassive.Ranch;
        return key[..Math.Max(0, key.IndexOf(':'))];
    }

    /// <summary>A passive key's icon: "farm:recipe" → the recipe; "ranch:land/animal/item" and "hint:animal" → the animal.</summary>
    private string? PassiveIcon(string key)
    {
        int colon = key.IndexOf(':');
        if (colon < 0) return null;
        string kind = key[..colon], rest = key[(colon + 1)..];
        return kind switch
        {
            "farm" => lk.Data.Get("FarmingRecipe", rest.Split('#')[0])?.Icon,
            "ranch" => lk.Data.Get("RanchingAnimal", rest.Split('/').ElementAtOrDefault(1) ?? "")?.Icon,
            "hint" => lk.Data.Get("RanchingAnimal", rest)?.Icon,
            _ => null,
        };
    }

    /// <summary>
    /// A step's hunting setup: the trap option of each trap type its animals use, and trapless / bait when one of them
    /// allows it (the Hunting calculator's options, with the goal's choices).
    /// </summary>
    private IReadOnlyList<CalcOptionDto>? HuntingOptions(PlanStep s, Rates rates, IReadOnlyDictionary<string, string>? chosen)
    {
        var animals = s.Segments.Where(x => x.Skill == "hunting").Select(x => x.RowId).ToHashSet(StringComparer.Ordinal);
        if (s.Skill == "hunting" && s.RowId is not null) animals.Add(s.RowId);
        if (animals.Count == 0) return null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in animals)
        {
            if (lk.Data.Get("HuntingAnimal", id) is not { } a) continue;
            if (Melvor.Calc.ActionCtx.Str(a.Json, "TrapType") is { } tt) keys.Add("trap:" + tt);
            if (a.Json.TryGetProperty("EnableTrapless", out var et) && et.ValueKind == System.Text.Json.JsonValueKind.True) keys.Add("traps");
            if (Melvor.Calc.ActionCtx.Str(a.Json, "PreferredBait") is not null) keys.Add("bait");
        }
        var list = rates.CalcOptions("hunting", chosen).Where(o => keys.Contains(o.Key)).ToList();
        return list.Count == 0 ? null : list;
    }

    // ---- Mastery Guild task → goals -------------------------------------------------------------------------------

    /// <summary>
    /// One goal per unfinished requirement: crafting a recipe → do it the remaining times; gaining an item → get that
    /// many with that skill (the ones in the bank don't count, but what they're made of does come from it); equipping → get one (bank counts) and a checklist line; killing or
    /// damaging enemies → a kill goal on the eligible enemies; anything else (conditions) → a checklist line with its progress.
    /// </summary>
    public PlanTaskDto? MasteryTask(string taskId)
    {
        if (mastery.Task(taskId) is not { } found) return null;
        var (skill, task) = found;
        return new PlanTaskDto(task.Id, task.Name, SkillRef(skill), task.Points, MasteryGoals(skill, task));
    }

    private static readonly HashSet<string> Uncounted = new(StringComparer.Ordinal)
        { "ArtisanPreserveItem", "PreserveCookingItem", "PreserveHerbloreItem", "RanchingAnimalStatistic", "AstrologyEventStatistic" };

    /// <summary>A Mastery Guild task's unfinished requirements as plan goals.</summary>
    internal IReadOnlyList<PlanGoalDto> MasteryGoals(string skill, MasteryTaskDto task)
    {
        var goals = new List<PlanGoalDto>();
        string group = "mt:" + task.Id;
        string groupLabel = $"{Skills.Name(skill)} mastery: {task.Name}";
        int n = 0;
        string Id() => $"{group}#{n++}";
        string? taskSkill = calc.SkillKey(skill);
        var fight = mastery.CombatGoal(task.Id);
        var (goalType, goalRecipe, countsOutput, _) = mastery.GoalOf(task.Id);
        bool? steps = goalType == "ArtisanCompleteStep" ? true : null;
        // The recipe as the task's own skill knows it: ids are shared with items and other skills' recipes.
        string? ownType = taskSkill is null || goalRecipe is null ? null : calc.SourceType(taskSkill);
        if (ownType is null || lk.Data.Get(ownType, goalRecipe!) is null || lk.Skills.SkillOf(ownType, goalRecipe!) != skill) goalRecipe = null;
        foreach (var r in task.Requirements)
        {
            if (r.Met == true) continue;
            if (fight is not null && r.Kind == "goal" && (r.Ref is null || r.Ref.Type == "Enemy") && r.Max is { } total)
            {
                double left = Math.Max(0, total - (r.Progress ?? 0));
                if (left <= 0) continue;
                goals.Add(new PlanGoalDto(Id(), "kill", Count: left, Label: r.Label, Group: group, GroupLabel: groupLabel,
                    Enemies: fight.Enemies, Style: fight.Style, Stance: fight.Stance, Measure: fight.Evades ? "evades" : fight.MinHit is not null ? "hits" : fight.Damage ? "damage" : "kills",
                    MinHit: fight.MinHit));
                if (fight.Unplanned.Count > 0)
                    goals.Add(new PlanGoalDto(Id(), "note", Text: $"{r.Label}: also {string.Join(", ", fight.Unplanned)} (not planned)", Group: group, GroupLabel: groupLabel));
                fight = null;
                continue;
            }
            double? remaining = r.Max is { } max ? Math.Max(0, max - (r.Progress ?? 0)) : r.Quantity;
            string progress = r.Max is { } m ? $" ({r.Progress ?? 0:N0} / {m:N0})" : "";
            // Agility: a technique to a level; a course completed N times (any of its paths); N techniques at a level.
            if (r.Ref is { Type: "AgilityTechnique" } tech && r.Quantity is { } techLevel)
            {
                goals.Add(new PlanGoalDto(Id(), "technique", Target: (int)techLevel, Label: r.Label, Group: group, GroupLabel: groupLabel, Technique: tech.Id));
                continue;
            }
            if (r.Ref is { Type: "AgilityCourse" } course && remaining is > 0 && CourseRows(course.Id) is { Count: > 0 } paths)
            {
                goals.Add(new PlanGoalDto(Id(), "action", Skill: "agility", Rows: paths, Count: Math.Ceiling(remaining.Value),
                    Label: r.Label, Group: group, GroupLabel: groupLabel));
                continue;
            }
            if (r.Ref is null && TechniquesCondition(r.Label) is { } nt)
            {
                var levels = (save?.Current?.ReadAgilityTechniques() ?? []);
                var techs = lk.Data.OfType("AgilityTechnique").Select(t => (Id: GameData.Qualify("MelvorBase", t.Id),
                    Xp: levels.GetValueOrDefault(GameData.Qualify("MelvorBase", t.Id)), Cap: (int)Math.Max(1, Melvor.Calc.ActionCtx.Num(t.Json, "LevelCap")))).ToList();
                double want = Melvor.Core.Saves.MoreProgressReader.TechniqueXpFor(nt.Level);
                int have = techs.Count(t => Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(t.Xp, t.Cap) >= nt.Level);
                // The ones closest to the level make up the rest.
                foreach (var t in techs.Where(t => Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(t.Xp, t.Cap) < nt.Level && t.Cap >= nt.Level)
                    .OrderBy(t => want - t.Xp).Take(Math.Max(0, nt.Count - have)))
                    goals.Add(new PlanGoalDto(Id(), "technique", Target: nt.Level, Label: r.Label, Group: group, GroupLabel: groupLabel, Technique: t.Id));
                continue;
            }
            // Counted by something no goal stands for: materials saved, hours an animal lived, events seen in the sky.
            if (r.Kind != "trigger" && goalType is not null && Uncounted.Contains(goalType))
            {
                goals.Add(new PlanGoalDto(Id(), "note", Text: r.Label + progress, Group: group, GroupLabel: groupLabel));
                continue;
            }
            if (r.Kind == "goal" && goalRecipe is not null && remaining is > 0)
            {
                // The plots run alongside the plan: "harvest 9 Willow Trees" is the logs nine harvests give.
                if (taskSkill == "farming" && lk.Index.MainOutputOf(ownType!, goalRecipe) is { } crop
                    && calc.Table(taskSkill, new Dictionary<string, string?>())?.Rows.FirstOrDefault(x => x.Id == goalRecipe) is { } plot
                    && plot.Items.Where(i => i.Item.Id == crop).Sum(i => i.Quantity * i.Chance) is >= 1 and var each)
                {
                    goals.Add(new PlanGoalDto(Id(), "item", Item: crop, Quantity: Math.Floor(Math.Ceiling(remaining.Value) * each), From: taskSkill, Label: r.Label, Group: group, GroupLabel: groupLabel));
                    continue;
                }
                goals.Add(countsOutput && lk.Index.MainOutputOf(ownType!, goalRecipe) is { } made
                    ? new PlanGoalDto(Id(), "item", Item: made, Quantity: Math.Ceiling(remaining.Value), From: taskSkill, Label: r.Label, Group: group, GroupLabel: groupLabel)
                    : new PlanGoalDto(Id(), "action", Skill: taskSkill, RowId: goalRecipe, RowName: lk.Data.Get(ownType!, goalRecipe)?.DisplayName ?? r.Ref?.Name,
                        Count: Math.Ceiling(remaining.Value), Label: r.Label, Group: group, GroupLabel: groupLabel, Steps: steps));
                continue;
            }
            string? rowSkill = r.Ref is { } rf && CalcSourceTypes.Contains(rf.Type) && lk.Skills.SkillOf(rf.Type, rf.Id) is { } ent ? calc.SkillKey(ent) : null;
            List<string>? matching = r.Kind == "goal" && rowSkill is null && taskSkill is not null && r.Ref is { } cat && r.Ref.Type != "Item"
                ? MatchingRows(taskSkill, [cat.Id, .. r.Extras.Where(e => e.Ref is not null).Select(e => e.Ref!.Id)]) : null;
            if (r.Kind == "goal" && rowSkill is not null && remaining is > 0)
                goals.Add(new PlanGoalDto(Id(), "action", Skill: rowSkill, RowId: r.Ref!.Id, RowName: r.Ref.Name, Count: Math.Ceiling(remaining.Value),
                    Label: r.Label, Group: group, GroupLabel: groupLabel, Steps: steps));
            else if (matching is { Count: > 0 } && remaining is > 0)
                goals.Add(new PlanGoalDto(Id(), "action", Skill: taskSkill, Rows: matching, Count: Math.Ceiling(remaining.Value),
                    Label: r.Label, Group: group, GroupLabel: groupLabel, Outputs: countsOutput ? true : null, Steps: steps));
            else if (r.Ref is null && LevelCondition(r.Label) is { } lv)
                goals.Add(lv.Combat
                    ? new PlanGoalDto(Id(), "combat", Skills: [lv.Skill], Target: lv.Level, Label: null, Group: group, GroupLabel: groupLabel)
                    : new PlanGoalDto(Id(), "level", Skill: lv.Skill, Target: lv.Level, Method: "fastest", Group: group, GroupLabel: groupLabel));
            else if (r.Ref is { Type: "Item" } item && (r.Before ?? "").StartsWith("Equip", StringComparison.Ordinal))
            {
                if ((r.Owned ?? 0) < 1)
                    goals.Add(new PlanGoalDto(Id(), "item", Item: item.Id, Quantity: 1, UseBank: true, Label: r.Label, Group: group, GroupLabel: groupLabel));
                goals.Add(new PlanGoalDto(Id(), "note", Text: r.Label, Group: group, GroupLabel: groupLabel));
            }
            else if ((r.Ref?.Type == "Item" || r.Jump is not null) && remaining is > 0 && r.Kind != "trigger")
                goals.Add(new PlanGoalDto(Id(), "item", Item: r.Ref?.Type == "Item" ? r.Ref.Id : r.Jump, Quantity: Math.Ceiling(remaining.Value), From: mastery.GainedBy(task.Id),
                    Label: r.Label, Group: group, GroupLabel: groupLabel));
            else
                goals.Add(new PlanGoalDto(Id(), "note", Text: r.Label + progress, Group: group, GroupLabel: groupLabel));
        }
        if (goals.Count == 0)
            goals.Add(new PlanGoalDto(Id(), "note", Text: task.State == "Complete" ? "Task already complete." : task.Name, Group: group, GroupLabel: groupLabel));
        // "With bait" shows in the goal's own setup.
        return [.. goals.Select(g => Baited(g with { Task = task.Id }))];
    }

    /// <summary>
    /// The skill's calculator rows whose recipe names every one of <paramref name="refs"/> (as its category,
    /// subcategory, potion group, recipe type… or one of its goal categories): "craft any [Copper Gear] [Melee Weapons]".
    /// </summary>
    private List<string> MatchingRows(string skillKey, IReadOnlyList<string> refs)
    {
        if (calc.SourceType(skillKey) is not { } type || CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity is not { } entity) return [];
        var rows = new List<string>();
        foreach (var o in lk.Data.OfType(type))
        {
            if (lk.Skills.SkillOf(type, o.Id) != entity) continue;
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in o.Json.EnumerateObject())
                if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String && p.Value.GetString() is { } v) values.Add(v);
                else if (p.Name == "GoalCategories" && p.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var g in p.Value.EnumerateArray())
                        if (g.ValueKind == System.Text.Json.JsonValueKind.String && g.GetString() is { } gv) values.Add(gv);
            if (refs.All(values.Contains)) rows.Add(o.Id);
        }
        return rows;
    }

    /// <summary>An Agility course's calculator rows (one per path: "course/path").</summary>
    private List<string> CourseRows(string courseId) =>
        lk.Data.Get("AgilityCourse", courseId) is { } c && c.Json.TryGetProperty("Paths", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array
            ? p.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(x => $"{GameData.Qualify("MelvorBase", c.Id)}/{GameData.Qualify("MelvorBase", x.GetString()!)}").ToList()
            : [];

    /// <summary>"5 techniques at level 25": how many techniques and the level, or null.</summary>
    private static (int Count, int Level)? TechniquesCondition(string label)
    {
        var m = System.Text.RegularExpressions.Regex.Match(label, @"^(\d+) techniques at level (\d+)$");
        return m.Success ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>"Agility 80": a skill (calculator key, or a combat skill entity) and level, or null.</summary>
    private (string Skill, int Level, bool Combat)? LevelCondition(string label)
    {
        int space = label.LastIndexOf(' ');
        if (space <= 0 || !int.TryParse(label[(space + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int level)) return null;
        string name = label[..space];
        foreach (var (key, entity) in CalcView.SkillKeys)
            if (Skills.Name(entity) == name) return (key, level, false);
        foreach (var entity in SimView.TrainableSkills)
            if (Skills.Name(entity) == name) return (entity, level, true);
        return null;
    }

    /// <summary>Source types the calculators have rows for.</summary>
    private static readonly HashSet<string> CalcSourceTypes =
    [
        "WoodcuttingRecipe", "FishingRecipe", "MiningRecipe", "ThievingRecipe", "ArtisanRecipe", "FiremakingRecipe", "CookingRecipe",
        "AstrologyConstellation", "HerbloreRecipe", "HuntingAnimal", "FarmingRecipe", "RanchingAnimal",
    ];

    // ---- the calculators for the planner --------------------------------------------------------------------------

    /// <summary>
    /// The planner's view of the calculators: rows at the plan's levels (a what-if player with the plan's XP; cached
    /// per skill and level set within one plan), producers from the rate book, unit hours from scratch, combat spots.
    /// </summary>
    private sealed class Rates(Lookups lk, CalcView calc, ItemView items, SimView sim, CombatView combat,
        IReadOnlyDictionary<string, HashSet<string>> droppedBy, PlayerState state,
        System.Collections.Concurrent.ConcurrentDictionary<string, TrainSpotDto?> combatCache, string combatSignature,
        IReadOnlySet<string> bestFor,
        System.Collections.Concurrent.ConcurrentDictionary<string, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)?> loadoutCache,
        bool alwaysBest, IReadOnlyDictionary<string, Dictionary<string, (string Item, int Quantity)>> belts, PassiveSetup setup,
        IReadOnlyDictionary<string, double> stock, PlanLoadoutDto loadout) : IPlanRates
    {
        /// <summary>Recipes ("skill|row") the plan makes what they wait for: open at their level.</summary>
        public IReadOnlySet<string> Open { get; init; } = new HashSet<string>();

        public Func<string, double, int, Func<string, double>, IReadOnlyList<PlanLeg>>? Way { get; init; }

        public IReadOnlyList<PlanLeg> Route(string skillKey, double xp, int to, IReadOnlyDictionary<string, double> bank) =>
            Way?.Invoke(skillKey, xp, to, id => bank.GetValueOrDefault(id)) ?? [];

        private static readonly IReadOnlyDictionary<string, string?> NoOptions = new Dictionary<string, string?>();
        private readonly Dictionary<string, IReadOnlyList<CalcOptionDto>> _calcOptions = new(StringComparer.Ordinal);

        private static string OptionsKey(IReadOnlyDictionary<string, string>? options) =>
            options is null ? "" : string.Join(";", options.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));

        private static IReadOnlyDictionary<string, string?> Opts(IReadOnlyDictionary<string, string>? options) =>
            options is null ? NoOptions : options.ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.Ordinal);

        /// <summary>A calculator's options with these choices selected (from a plan run's tables, else the current levels).</summary>
        public IReadOnlyList<CalcOptionDto> CalcOptions(string skillKey, IReadOnlyDictionary<string, string>? options)
        {
            string key = skillKey + "|" + OptionsKey(options);
            if (_calcOptions.TryGetValue(key, out var cached)) return cached;
            return _calcOptions[key] = calc.Table(skillKey, Opts(options), state)?.Options ?? [];
        }
        private readonly Dictionary<string, IReadOnlyList<PlanRow>> _rows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string? Icon, string Type)> _rowInfo = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, double?>? _unitHours;

        public string ItemName(string itemId) => lk.NameOf("Item", itemId);

        public string SkillName(string keyOrEntity) =>
            Skills.Name(keyOrEntity.Contains(':') ? keyOrEntity : SkillEntity(keyOrEntity) ?? keyOrEntity);

        public string? SkillEntity(string skillKey) => CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity;

        public IReadOnlyList<PlanRow> Rows(string skillKey, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null)
        {
            string levels = string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => Technique(kv.Key) is { } t ? "t" + Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(kv.Value, t.Cap).ToString(CultureInfo.InvariantCulture)
                    : Melvor.Core.Saves.ExperienceTable.LevelFromXp(kv.Value).ToString(CultureInfo.InvariantCulture)));
            string key = skillKey + "|" + OptionsKey(options) + "|" + levels;
            if (_rows.TryGetValue(key, out var cached)) return cached;
            // Farming and Ranching are passive: one row, every plot (or pasture) the plan may use at once.
            if (skillKey == "farming")
                return _rows[key] = FarmTables(xp).Select(t => FarmRow(t.Table, t.Bare)).OfType<PlanRow>().ToList();
            if (skillKey == "ranching") return _rows[key] = RanchRow(xp) is { } rr ? [rr] : [];
            // A consumable toolbelt item a row requires (a Sightings Log for a Fallen Star) is an input like any other, not a lock.
            var who = state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal), canEquip: item => Consumable(lk, item));
            var table = calc.Table(skillKey, Opts(options), who);
            if (table is not null) _calcOptions[skillKey + "|" + OptionsKey(options)] = table.Options;
            var rows = table is null ? [] : table.Rows.Select(r =>
            {
                _rowInfo[skillKey + "|" + r.Id] = (r.Icon, calc.SourceType(skillKey) ?? "CalcRow");
                if (r.Risk == "deadly") _deadly.Add(skillKey + "|" + r.Id);
                bool opened = !r.Unlocked && Open.Contains(skillKey + "|" + r.Id) && SkillEntity(skillKey) is { } own && r.LevelRequired <= who.Level(own);
                return ToRow(opened ? r with { Unlocked = true } : r);
            }).ToList();
            if (table is not null) WithRequiredTools(skillKey, options, who, table, rows);
            // Rows that spend toolbelt consumables (potions) also come without them: the planner takes the faster in total time.
            if (table is not null && SkillEntity(skillKey) is { } entity && belts.GetValueOrDefault(entity) is { Count: > 0 } belt)
            {
                var spent = table.Rows.SelectMany(r => r.Costs.Where(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal)).Select(c => c.Item.Id))
                    .ToHashSet(StringComparer.Ordinal);
                var slots = belt.Where(kv => spent.Contains(kv.Value.Item)).Select(kv => kv.Key).ToList();
                if (slots.Count > 0)
                {
                    var bare = new Dictionary<string, string>(options ?? new Dictionary<string, string>(), StringComparer.Ordinal);
                    foreach (var slot in slots) bare["tb:" + slot] = "none";
                    var withTools = table.Rows.Where(r => r.Costs.Any(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal))).Select(r => r.Id)
                        .ToHashSet(StringComparer.Ordinal);
                    // Not a row that can't be done without the item (a Fallen Star without its Sightings Log).
                    string? type = calc.SourceType(skillKey);
                    withTools.RemoveWhere(id => type is not null && RequiredTools(type, id, entity).Any());
                    if (withTools.Count > 0 && calc.Table(skillKey, Opts(bare), who) is { } plain)
                        rows.AddRange(plain.Rows.Where(r => withTools.Contains(r.Id))
                            .Select(r => ToRow(r) with { Name = r.Name + " (no consumables)", Variant = PlanRow.NoPotion }));
                }
            }
            return _rows[key] = rows;
        }

        /// <summary>
        /// Rows that require a consumable toolbelt item not on the save's toolbelt (a Sightings Log, spent per rock mined): their
        /// rates with it put in its slot, so it is a cost the plan takes from the bank (toolbelt stock joined it) or gets first.
        /// </summary>
        private void WithRequiredTools(string skillKey, IReadOnlyDictionary<string, string>? options, PlayerState who, CalcTableDto table, List<PlanRow> rows)
        {
            if (SkillEntity(skillKey) is not { } entity || calc.SourceType(skillKey) is not { } type) return;
            var gated = new List<(string RowId, string Slot, string Item)>();
            foreach (var r in table.Rows)
                foreach (var (slot, item) in RequiredTools(type, r.Id, entity))
                    if (!r.Costs.Any(c => c.Item.Id == item)) gated.Add((r.Id, slot, item));
            foreach (var g in gated.GroupBy(x => (x.Slot, x.Item)))
            {
                var with = new Dictionary<string, string>(options ?? new Dictionary<string, string>(), StringComparer.Ordinal) { ["tb:" + g.Key.Slot] = g.Key.Item };
                if (calc.Table(skillKey, Opts(with), who) is not { } t) continue;
                foreach (var (rowId, _, _) in g)
                {
                    int at = rows.FindIndex(x => x.RowId == rowId && x.Variant is null);
                    if (at >= 0 && t.Rows.FirstOrDefault(x => x.Id == rowId) is { } r) rows[at] = ToRow(r);
                }
            }
        }

        /// <summary>The consumable toolbelt items an action requires equipped (ToolbeltItemEquipped), with the skill's slot each fits.</summary>
        private IEnumerable<(string Slot, string Item)> RequiredTools(string type, string rowId, string entity)
        {
            if (lk.Data.Get(type, rowId) is not { } action || !action.Json.TryGetProperty("Requirements", out var reqs)
                || reqs.ValueKind != System.Text.Json.JsonValueKind.Array) yield break;
            foreach (var req in reqs.EnumerateArray())
            {
                if (Melvor.Calc.ActionCtx.Str(req, "Type") != "MelvorBase:ToolbeltItemEquipped" || !req.TryGetProperty("Data", out var d)
                    || Melvor.Calc.ActionCtx.Str(d, "Item") is not { } item || !Consumable(lk, item)) continue;
                if (ToolSlot(entity, item) is { } slot) yield return (slot, item);
            }
        }

        /// <summary>The skill's toolbelt slot an item fits (its FitsInSlot is the slot's FitsType), or null.</summary>
        private string? ToolSlot(string entity, string itemId)
        {
            if (lk.Data.Get("Item", itemId) is not { } it || !it.Json.TryGetProperty("Capabilities", out var c)
                || !c.TryGetProperty("MelvorBase:Toolbelt", out var tb) || Melvor.Calc.ActionCtx.Str(tb, "FitsInSlot") is not { } fits) return null;
            if (lk.Data.Get(GameData.EntityConfigType, entity) is not { } cfg || !cfg.Json.TryGetProperty("ToolbeltSlots", out var ts)
                || ts.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
            foreach (var s in ts.EnumerateArray())
                if (Melvor.Calc.ActionCtx.Str(s, "Id") is { } id && lk.Data.Get("ToolbeltSlot", id) is { } slot
                    && Melvor.Calc.ActionCtx.Str(slot.Json, "FitsType") == fits) return id;
            return null;
        }

        private readonly Dictionary<string, IReadOnlyList<PlanRecipe>> _recipes = new(StringComparer.Ordinal);

        public IReadOnlyList<PlanRecipe> Recipes(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            string key = itemId + "|" + string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => Melvor.Core.Saves.ExperienceTable.LevelFromXp(kv.Value).ToString(CultureInfo.InvariantCulture)));
            if (_recipes.TryGetValue(key, out var cached)) return cached;
            return _recipes[key] = ItemRecipes.For(lk, itemId, state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal)));
        }

        private static PlanRow ToRow(CalcRowDto r)
        {
            double V(string k) => r.Values.TryGetValue(k, out var v) && v is { } d && double.IsFinite(d) ? d : 0;
            double xp = V("xp");
            double xpPer = CalcView.XpPerAction(r);
            double actions = V("crafts") > 0 ? V("crafts") : V("runs") > 0 ? V("runs") : xpPer > 0 ? xp / xpPer : 0;
            var gives = r.Items.Where(i => i.Item.Type == "Item" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            // Toolbelt consumables (potions) are inputs too: equipped ones joined the plan's bank, more get made or bought.
            var costs = r.Costs.Where(i => i.Item.Type == "Item" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            // Agility: technique XP per hour (course runs).
            var progress = r.Progress?.Where(p => p.Target.Type == "AgilityTechnique" && p.PerHour > 0)
                .ToDictionary(p => GameData.Qualify("MelvorBase", p.Target.Id), p => p.PerHour, StringComparer.Ordinal);
            // Currencies the action earns (Firemaking's prayer points, Thieving's GP): shown on the step, not planned with.
            var earns = r.Items.Where(i => i.Item.Type == "Currency" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            return new PlanRow(r.Id, r.Name, r.Unlocked, r.LevelRequired, xp, actions, gives, costs,
                Progress: progress is { Count: > 0 } ? progress : null, Earns: earns.Count > 0 ? earns : null) { Steps = Math.Max(1, V("steps")), Kept = V("kept") };
        }

        public (string Name, int Cap)? Technique(string techniqueId) =>
            lk.Data.Get("AgilityTechnique", techniqueId) is { } t
                ? (t.DisplayName ?? t.Id, (int)Math.Max(1, Melvor.Calc.ActionCtx.Num(t.Json, "LevelCap"))) : null;

        private readonly HashSet<string> _deadly = new(StringComparer.Ordinal);

        /// <summary>Whether a row the plan rated can kill you when left running, at the levels the plan had then.</summary>
        public bool Deadly(string skillKey, string rowId) => _deadly.Contains(skillKey + "|" + rowId);

        public ObjectRefDto RowRef(string skillKey, string rowId, string name) =>
            _rowInfo.TryGetValue(skillKey + "|" + rowId, out var i) ? new ObjectRefDto(rowId, i.Type, name, i.Icon) : new ObjectRefDto(rowId, "CalcRow", name, null);

        public IReadOnlyList<PlanProducer> Producers(string itemId) =>
            calc.Producers(itemId)
                .Where(e => calc.SourceType(e.Skill) is not { } type || lk.Locations.UnavailableReason(type, e.RowId) is null)
                .Select(e => new PlanProducer(e.Skill, e.RowId)).ToList();

        public double? UnitHours(string itemId) => (_unitHours ??= items.UnitHoursFromScratch()).GetValueOrDefault(itemId);

        /// <summary>With "always best loadout", how many of an item's droppers get a loadout search.</summary>
        private const int AlwaysBestMax = 4;

        private CombatDto? _fights;
        private bool _fightsFailed;

        // ---- passive lanes: Farming plots and the save's pastures ----------------------------------------------------

        private readonly Dictionary<string, IReadOnlyList<CalcRowDto>> _passiveTables = new(StringComparer.Ordinal);

        private static string Levels(IReadOnlyDictionary<string, double> xp) => string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => Melvor.Core.Saves.ExperienceTable.LevelFromXp(kv.Value).ToString(CultureInfo.InvariantCulture)));

        /// <summary>A calculator's rows at the plan's levels with these options (per plot / per animal), cached.</summary>
        private IReadOnlyList<CalcRowDto> PassiveTable(string skillKey, IReadOnlyDictionary<string, string> options, IReadOnlyDictionary<string, double> xp)
        {
            string key = skillKey + "|" + OptionsKey(options) + "|" + Levels(xp);
            if (_passiveTables.TryGetValue(key, out var t)) return t;
            var who = state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal));
            return _passiveTables[key] = calc.Table(skillKey, Opts(options), who)?.Rows ?? [];
        }

        /// <summary>Farming rows per plot; <paramref name="bare"/>: with the Farming toolbelt emptied (its consumables, e.g. Poison Pods, not used).</summary>
        private IReadOnlyList<CalcRowDto> FarmTable(IReadOnlyDictionary<string, double> xp, bool bare = false)
        {
            var options = setup.Compost is { } c ? new Dictionary<string, string> { ["compost"] = c } : new Dictionary<string, string>();
            if (bare) foreach (var slot in FarmBelt) options["tb:" + slot] = "none";
            return PassiveTable("farming", options, xp);
        }

        /// <summary>Farming toolbelt slots holding something: a variant without them is judged too.</summary>
        private IReadOnlyList<string> FarmBelt => belts.GetValueOrDefault("MelvorBase:Farming")?.Keys.ToList() ?? [];

        /// <summary>The Farming tables to judge: as set up, and without the toolbelt when it holds anything.</summary>
        private IEnumerable<(IReadOnlyList<CalcRowDto> Table, bool Bare)> FarmTables(IReadOnlyDictionary<string, double> xp)
        {
            yield return (FarmTable(xp), false);
            if (FarmBelt.Count > 0) yield return (FarmTable(xp, true), true);
        }

        private string? FarmCategory(string recipeId) => lk.Data.Get("FarmingRecipe", recipeId) is { } r ? Melvor.Calc.ActionCtx.Str(r.Json, "Category") : null;

        /// <summary>
        /// A Farming level goal's row: on every category with plots the plan may use, the unlocked recipe with the most XP
        /// per hour, on all of them at once (seeds and compost as inputs). Keeps those categories' lanes busy.
        /// </summary>
        private PlanRow? FarmRow(IReadOnlyList<CalcRowDto> table, bool bare)
        {
            var best = new Dictionary<string, (CalcRowDto Row, double Xp)>(StringComparer.Ordinal);
            foreach (var r in table)
            {
                if (!r.Unlocked || FarmCategory(r.Id) is not { } cat || setup.Plots.GetValueOrDefault(cat) <= 0) continue;
                double x = r.Values.GetValueOrDefault("xp") ?? 0;
                if (x > 0 && (!best.TryGetValue(cat, out var b) || x > b.Xp)) best[cat] = (r, x);
            }
            if (best.Count == 0) return null;
            var gives = new Dictionary<string, double>(StringComparer.Ordinal);
            var costs = new Dictionary<string, double>(StringComparer.Ordinal);
            double xpSum = 0;
            var parts = new List<string>();
            foreach (var (cat, (r, x)) in best.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                int plots = setup.Plots[cat];
                var row = ToRow(r);
                foreach (var (id, q) in row.Gives) gives[id] = gives.GetValueOrDefault(id) + q * plots;
                foreach (var (id, q) in row.Costs) costs[id] = costs.GetValueOrDefault(id) + q * plots;
                xpSum += x * plots;
                parts.Add($"{r.Name} × {plots}");
            }
            return new PlanRow("farm:all", "Plots: " + string.Join(", ", parts) + (bare ? " (no consumables)" : ""), true, 1, xpSum, 0, gives, costs,
                bare ? PlanRow.NoPotion : null, best.Keys.Select(c => PlanPassive.Farm + ":" + c).ToList());
        }

        /// <summary>One animal of a pasture's kind with the save's care (hunger, safety, satisfaction, treats given; averaged).</summary>
        private PlanRow? AnimalRow(IReadOnlyList<Melvor.Core.Saves.RanchingAnimalSave> group, IReadOnlyDictionary<string, double> xp)
        {
            return PassiveTable("ranching", RanchPastures.AnimalOptions(group), xp).FirstOrDefault(r => r.Id == group[0].Animal) is { } row ? ToRow(row) : null;
        }

        private static IEnumerable<IGrouping<string, Melvor.Core.Saves.RanchingAnimalSave>> Kinds(Melvor.Core.Saves.RanchingLandSave land) =>
            land.Animals.GroupBy(a => a.Animal, StringComparer.Ordinal);

        /// <summary>A Ranching level goal's row: every pasture as the save has it (its animals, their care), all at once.</summary>
        private PlanRow? RanchRow(IReadOnlyDictionary<string, double> xp)
        {
            var gives = new Dictionary<string, double>(StringComparer.Ordinal);
            var costs = new Dictionary<string, double>(StringComparer.Ordinal);
            var lanes = new List<string>();
            var parts = new List<string>();
            double xpSum = 0;
            foreach (var land in setup.Lands)
                foreach (var kind in Kinds(land))
                {
                    if (AnimalRow(kind.ToList(), xp) is not { } row) continue;
                    int n = kind.Count();
                    // Upkeep (food, treats, maintenance) is listed under the plan, not spent by its steps.
                    foreach (var (id, q) in row.Gives) { gives[id] = gives.GetValueOrDefault(id) + q * n; lanes.Add($"{PlanPassive.Ranch}:{land.Land}/{id}"); }
                    xpSum += row.XpPerHour * n;
                    parts.Add($"{n} {lk.NameOf("RanchingAnimal", kind.Key)}");
                }
            return xpSum > 0 ? new PlanRow("ranch:all", "Pastures: " + string.Join(", ", parts), true, 1, xpSum, 0, gives, costs, Lanes: lanes.Distinct().ToList()) : null;
        }

        public IReadOnlyList<PlanPassive> Passives(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            var list = new List<PlanPassive>();
            // Farming: recipes whose product it is, on the plots the plan may use in their category (with and without the
            // toolbelt's consumables; the planner takes the one that costs less time).
            foreach (var (table, bare) in FarmTables(xp))
            foreach (var r in table)
            {
                var row = ToRow(r);
                if (bare && FarmTable(xp).FirstOrDefault(x => x.Id == r.Id) is { } withTools
                    && !withTools.Costs.Any(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal)))
                    continue; // the toolbelt doesn't touch this recipe: no second option
                if (row.Gives.GetValueOrDefault(itemId) <= 0 || FarmCategory(r.Id) is not { } cat) continue;
                int plots = setup.Plots.GetValueOrDefault(cat);
                string catName = lk.NameOf("FarmingCategory", cat);
                string? why = !r.Unlocked ? $"needs Farming {r.LevelRequired}" : plots <= 0 ? $"no {catName} plot unlocked or allowed" : null;
                int n = Math.Max(plots, 1);
                list.Add(new PlanPassive($"farm:{r.Id}" + (bare ? "#bare" : ""), $"{PlanPassive.Farm}:{cat}", $"{catName} ({n} plot{(n > 1 ? "s" : "")})",
                    $"{r.Name} on {n} {catName} plot{(n > 1 ? "s" : "")}" + (bare ? " (no consumables)" : ""), PlanPassive.Farm, "MelvorBase:Farming", why is null,
                    new Dictionary<string, double> { [itemId] = row.Gives[itemId] * n }, row.Costs.ToDictionary(kv => kv.Key, kv => kv.Value * n),
                    row.XpPerHour * n, why));
            }
            // Ranching: the save's pastures as they are. A pasture's products come together, so each has its own lane and a
            // share of the XP. Pastures run (and eat) whatever the plan does: their upkeep is listed under the plan, not spent here.
            foreach (var land in setup.Lands)
            {
                var kinds = Kinds(land).Select(k => (Kind: k, Row: AnimalRow(k.ToList(), xp), N: k.Count())).Where(k => k.Row is not null).ToList();
                int products = kinds.SelectMany(k => k.Row!.Gives.Where(g => g.Value > 0).Select(g => g.Key)).Distinct().Count();
                foreach (var (kind, row, n) in kinds)
                {
                    if (row!.Gives.GetValueOrDefault(itemId) <= 0) continue;
                    string landName = lk.NameOf("RanchingLand", land.Land);
                    string animals = $"{n} {lk.NameOf("RanchingAnimal", kind.Key)}";
                    double share = 1.0 / Math.Max(1, products);
                    list.Add(new PlanPassive($"ranch:{land.Land}/{kind.Key}/{itemId}", $"{PlanPassive.Ranch}:{land.Land}/{itemId}", $"{landName} ({animals})",
                        $"{landName}: {animals}", PlanPassive.Ranch, "MelvorBase:Ranching", true,
                        new Dictionary<string, double> { [itemId] = row.Gives[itemId] * n }, new Dictionary<string, double>(),
                        row.XpPerHour * n * share));
                }
            }
            if (!list.Any(p => p.Kind == PlanPassive.Ranch) && RanchHint(itemId, xp) is { } hint) list.Add(hint);
            return list;
        }

        /// <summary>
        /// When no pasture gives the item but an animal does: one change that would (one pasture, one animal type) — swap the
        /// animals of a pasture whose enclosure takes it, else build one on free land — as an unavailable source with the cost.
        /// </summary>
        private PlanPassive? RanchHint(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            var table = PassiveTable("ranching", new Dictionary<string, string>(), xp);
            var animal = table.Select(r => (Row: r, Rate: ToRow(r).Gives.GetValueOrDefault(itemId))).Where(x => x.Rate > 0)
                .OrderByDescending(x => x.Row.Unlocked).ThenByDescending(x => x.Rate).FirstOrDefault();
            if (animal.Row is null) return null;
            string name = lk.NameOf("RanchingAnimal", animal.Row.Id);
            string price = CostText(lk.Data.Get("RanchingAnimal", animal.Row.Id), "PurchaseCosts");
            static bool Holds(GameObject e, string a) => e.Json.TryGetProperty("Animals", out var x) && x.ValueKind == System.Text.Json.JsonValueKind.Array
                && x.EnumerateArray().Any(v => v.GetString() == a);
            static int Limit(GameObject e) => (int)Melvor.Calc.ActionCtx.Num(e.Json, "AnimalLimit");
            string text;
            int count;
            if (!animal.Row.Unlocked) { text = $"hint: {name} needs Ranching {animal.Row.LevelRequired}"; count = 1; }
            else if (setup.Lands.Select(l => (Land: l, Encl: l.Enclosure is { } id ? lk.Data.Get("RanchingEnclosure", id) : null))
                         .FirstOrDefault(x => x.Encl is not null && Holds(x.Encl, animal.Row.Id)) is { Encl: { } encl } swap)
            {
                count = Limit(encl);
                text = $"hint: put {count} {name} in {lk.NameOf("RanchingLand", swap.Land.Land)} instead (its {encl.DisplayName} holds them; {price} each)";
            }
            else if (lk.Data.OfType("RanchingEnclosure").Where(e => Holds(e, animal.Row.Id) && QuestPlanner.ObjectDoable(e, state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal))))
                         .OrderBy(Limit).FirstOrDefault() is { } build)
            {
                count = Limit(build);
                text = $"hint: build {build.DisplayName} ({CostText(build, "Costs")}) on a free pasture and add {count} {name} ({price} each)";
            }
            else { text = $"hint: {name} gives it, but no enclosure for it is open to you yet"; count = 1; }
            return new PlanPassive($"hint:{animal.Row.Id}", $"{PlanPassive.Ranch}:hint/{itemId}", name, $"Ranching: {count} {name}", PlanPassive.Ranch,
                "MelvorBase:Ranching", false, new Dictionary<string, double> { [itemId] = animal.Rate * count }, new Dictionary<string, double>(), 0, text);
        }

        private string CostText(GameObject? o, string prop)
        {
            if (o is null || !o.Json.TryGetProperty(prop, out var c) || c.ValueKind != System.Text.Json.JsonValueKind.Object) return "free";
            var parts = new List<string>();
            foreach (var (arr, type, key) in new[] { ("Items", "Item", "Item"), ("Currencies", "Currency", "Currency") })
                if (c.TryGetProperty(arr, out var xs) && xs.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var x in xs.EnumerateArray())
                        parts.Add($"{Melvor.Calc.ActionCtx.Num(x, "Quantity"):N0} {lk.NameOf(type, Melvor.Calc.ActionCtx.Str(x, key) ?? "")}");
            return parts.Count == 0 ? "free" : string.Join(", ", parts);
        }

        /// <summary>
        /// The save's pastures' upkeep per hour, by kind: Food (what the animals eat), Treats (the ones given), Maintenance
        /// (enclosure repairs: 1 % lost at a time with animals in it, see <see cref="CalcView.HoursPerWear"/>, repaired at 75 % for
        /// ⌈⌊build cost ÷ 1,000⌋ × 25⌉ of each build item, at least 1) and Replacements (animals bought again when they die,
        /// spread over a life).
        /// </summary>
        public Dictionary<string, Dictionary<string, double>> RanchUpkeepPerHour(IReadOnlyDictionary<string, double> xp)
        {
            var kinds = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
            void Add(string kind, string id, double q)
            {
                if (!(q > 0)) return;
                if (!kinds.TryGetValue(kind, out var d)) kinds[kind] = d = new Dictionary<string, double>(StringComparer.Ordinal);
                d[id] = d.GetValueOrDefault(id) + q;
            }
            HashSet<string> Ids(GameObject? o, string prop, string key) => o is not null && o.Json.TryGetProperty(prop, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array
                ? a.EnumerateArray().Select(x => Melvor.Calc.ActionCtx.Str(x, key)).OfType<string>().ToHashSet(StringComparer.Ordinal) : [];
            foreach (var land in setup.Lands)
            {
                foreach (var kind in Kinds(land))
                {
                    if (AnimalRow(kind.ToList(), xp) is not { } row) continue;
                    var animal = lk.Data.Get("RanchingAnimal", kind.Key);
                    var food = Ids(animal, "Eats", "Item");
                    var treats = Ids(animal, "Treats", "Item");
                    int n = kind.Count();
                    foreach (var (id, q) in row.Costs)
                        Add(food.Contains(id) ? "Food" : treats.Contains(id) ? "Treats" : "Replacements", id, q * n);
                }
                if (land.Animals.Count > 0 && land.Enclosure is { } eid && lk.Data.Get("RanchingEnclosure", eid) is { } encl
                    && encl.Json.TryGetProperty("Costs", out var c) && c.TryGetProperty("Items", out var its) && its.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var it in its.EnumerateArray())
                    {
                        double perRepair = Math.Max(1, Math.Ceiling(Math.Floor(Melvor.Calc.ActionCtx.Num(it, "Quantity") / 1000) * 25));
                        Add("Maintenance", Melvor.Calc.ActionCtx.Str(it, "Item") ?? "", perRepair / (25 * calc.HoursPerWear));
                    }
            }
            return kinds;
        }

        public IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (!droppedBy.TryGetValue(itemId, out var enemyIds) || !EnsureFights(progress, cancel)) return [];
            double PerKill(CombatEnemyRowDto e) => e.Drops.Where(d => d.Item.Id == itemId).Sum(d => d.Chance * d.Quantity);
            // The likeliest to give it soon in other gear first: the most of it for the HP it has.
            var reachable = _fights!.Enemies
                .Where(e => enemyIds.Contains(e.Id) && (sim.Unlocks?.Enemy(e.Id) ?? Access.Open) != Access.Locked)
                .OrderByDescending(e => PerKill(e) / Math.Max(1, e.Hp)).ToList();
            // "Always best loadout": search the enemies that drop the most of it per kill (a common drop like bones has
            // dozens of droppers; each search takes seconds).
            var searched = alwaysBest
                ? reachable.OrderByDescending(PerKill).Take(AlwaysBestMax).Select(e => e.Id).ToHashSet(StringComparer.Ordinal)
                : [];
            return reachable
                .Select(e => bestFor.Contains(e.Id) || searched.Contains(e.Id) ? Best(e, progress, cancel) : new PlanCombatSource(e.Id, e.Name, e.Values["kills"] ?? 0,
                    e.XpBySkill ?? new Dictionary<string, double>(),
                    Sum(e.Drops), Sum(e.Used), null, e.Hp, FoodHp: FoodNeed(e.Values.GetValueOrDefault("food") ?? 0, CurrentFood())) { Odds = Odds(e) })
                .ToList();
        }

        private readonly Dictionary<string, IReadOnlyDictionary<string, Melvor.Calc.DropOdds>> _odds = new(StringComparer.Ordinal);

        /// <summary>How often an enemy drops each of its items, and how many at once.</summary>
        private IReadOnlyDictionary<string, Melvor.Calc.DropOdds> Odds(CombatEnemyRowDto e)
        {
            if (_odds.TryGetValue(e.Id, out var known)) return known;
            var odds = new Dictionary<string, Melvor.Calc.DropOdds>(StringComparer.Ordinal);
            if (lk.Data.Get("Enemy", e.Id) is { } enemy)
                foreach (string id in e.Drops.Select(d => d.Item.Id).Distinct())
                    if (Melvor.Calc.DropOdds.Of(enemy, id) is { } o) odds[id] = o;
            return _odds[e.Id] = odds;
        }

        public PlanCombatSource? BestFight(string enemyId, Action<string, int, int>? progress, CancellationToken cancel) =>
            EnsureFights(progress, cancel) && _fights!.Enemies.FirstOrDefault(e => e.Id == enemyId) is { } e ? Best(e, progress, cancel) : null;

        /// <summary>The enemy's rates with the best loadout you own (searched once per enemy and combat setup).</summary>
        private PlanCombatSource Best(CombatEnemyRowDto e, Action<string, int, int>? progress, CancellationToken cancel)
        {
            string key = e.Id + "|" + combatSignature;
            if (!loadoutCache.TryGetValue(key, out var found))
                loadoutCache[key] = found = sim.BestLoadout(e.Id, progress is null ? null : p => progress("optimizing", p.Done, p.Total), cancel, settings: loadout);
            return WithStocked(e, found, key, exclude => sim.BestLoadout(e.Id, progress is null ? null : p => progress("optimizing (bank supplies)", p.Done, p.Total),
                cancel, exclude: exclude, settings: loadout));
        }

        private string? _food;
        private bool _foodRead;
        private IReadOnlyList<PlanFood>? _foods;

        /// <summary>The save's combat food (what the All enemies table fights with), read once per plan run.</summary>
        private string? CurrentFood()
        {
            if (_foodRead) return _food;
            _foodRead = true;
            try { _food = combat.Resolve(new CombatRequest(null, null, null, null, null)).Food; } catch (Exception) { _food = null; }
            return _food;
        }

        /// <summary>Every combat food with the HP one eaten item is worth in combat (heal per food with your modifiers ÷ (1 − preservation)).</summary>
        public IReadOnlyList<PlanFood> Foods()
        {
            if (_foods is not null) return _foods;
            return _foods = combat.Foods().Select(f => new PlanFood(f.ItemId, f.Hp)).ToList();
        }

        /// <summary>A fight's food as HP per hour: items eaten per hour × what one of its food is worth (null: none eaten).</summary>
        private PlanFoodNeed? FoodNeed(double foodPerHour, string? food)
        {
            if (!(foodPerHour > 0) || !double.IsFinite(foodPerHour) || food is null) return null;
            double hp = Foods().FirstOrDefault(f => f.ItemId == food)?.Hp ?? 0;
            return hp > 0 ? new PlanFoodNeed(foodPerHour * hp, food, hp) : null;
        }

        /// <summary>Hours that something nothing gives has to last: a fight can take longer than an hour, and there is no more of it then.</summary>
        private const double OnlyStock = 24;

        /// <summary>
        /// Consumables a run uses (ammo, runes, potions) that the plan's starting stock has for under an hour of it. <paramref name="sure"/>: and those
        /// that can't be made, found or bought when there are, for under <see cref="OnlyStock"/>.
        /// </summary>
        private HashSet<string> Short(Melvor.Calc.RunSummary run, bool sure = true) =>
            run.UsedPerHour.Where(kv => kv.Value > 0 && double.IsFinite(kv.Value) && lk.Data.Get("Item", kv.Key) is not null
                    && stock.GetValueOrDefault(kv.Key) is var have && (have < kv.Value || sure && have < kv.Value * OnlyStock && !CanGet(kv.Key)))
                .Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);

        private readonly Dictionary<string, bool> _canGet = new(StringComparer.Ordinal);

        /// <summary>The planner knows a way to more of it (a fight's supplies aren't fought for).</summary>
        private bool CanGet(string itemId)
        {
            if (_canGet.TryGetValue(itemId, out bool known)) return known;
            var xp = state.Xp;
            return _canGet[itemId] = UnitHours(itemId) is { } h && double.IsFinite(h) || Recipes(itemId, xp).Any(r => r.Available) || Passives(itemId, xp).Any(p => p.Available)
                || Producers(itemId).Any(p => Rows(p.Skill, xp).Any(r => r.RowId == p.RowId && r.Unlocked));
        }

        /// <summary>
        /// A loadout search again without the consumables the bank is short of (and those the new one is short of, a few rounds):
        /// what the plan can fight with from stock. Null when the first already lasts, or nothing does.
        /// </summary>
        private T? StockedSearch<T>(Melvor.Calc.RunSummary run, Func<IReadOnlySet<string>, T?> search, Func<T, Melvor.Calc.RunSummary?> runOf) where T : class
        {
            var exclude = Short(run);
            if (exclude.Count == 0) return null;
            T? lasts = null;
            for (int round = 0; round < 3; round++)
            {
                if (search(exclude) is not { } found || runOf(found) is not { } r) return lasts;
                var more = Short(r);
                more.ExceptWith(exclude);
                if (more.Count == 0) return found;
                // At least an hour of everything: better than nothing when the next ones don't do.
                if (Short(r, sure: false).Count == 0) lasts ??= found;
                exclude.UnionWith(more);
            }
            return lasts;
        }

        /// <summary>The fight from a searched loadout, with its stocked variant (<see cref="PlanCombatSource.Stocked"/>) when the bank is short of its consumables.</summary>
        private PlanCombatSource WithStocked(CombatEnemyRowDto e, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? found, string key,
            Func<IReadOnlySet<string>, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)?> search)
        {
            var source = FromRun(e, found, key);
            if (found is not { Run: var run } || !(run.KillsPerHour > 0)) return source;
            string altKey = key + "|stocked";
            if (!loadoutCache.TryGetValue(altKey, out var alt))
                loadoutCache[altKey] = alt = StockedSearch(run, ex => search(ex) is { } x ? new Box(x) : null, b => b.Value.Run)?.Value;
            return alt is { Run.KillsPerHour: > 0 } ? source with { Stocked = FromRun(e, alt, altKey) with { BankSupplies = true } } : source;
        }

        private sealed record Box((OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run) Value);

        /// <summary>What a run uses per hour: ammo, runes, potions (its food: <see cref="FoodNeed"/>, the planner picks which).</summary>
        private Dictionary<string, double> Supplies(Melvor.Calc.RunSummary run) =>
            run.UsedPerHour.Where(kv => lk.Data.Get("Item", kv.Key) is not null && double.IsFinite(kv.Value) && kv.Value > 0)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        /// <summary>An enemy's rates from a searched loadout's run (0 kills when nothing could fight it); what it uses are costs, its food a need.</summary>
        private PlanCombatSource FromRun(CombatEnemyRowDto e, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? found, string key)
        {
            if (found is not { Run: var run }) return new PlanCombatSource(e.Id, e.Name, 0, new Dictionary<string, double>(), Zero(e.Drops), new Dictionary<string, double>(), key, e.Hp);
            var xp = new Dictionary<string, double>(run.XpBySkill, StringComparer.Ordinal);
            if (run.PrayerXpPerHour > 0) xp["MelvorBase:Prayer"] = xp.GetValueOrDefault("MelvorBase:Prayer") + run.PrayerXpPerHour;
            var gives = Zero(e.Drops);
            foreach (var (id, q) in run.DropsPerHour) if (lk.Data.Get("Item", id) is not null && double.IsFinite(q) && q >= 0) gives[id] = q;
            var costs = Supplies(run);
            return new PlanCombatSource(e.Id, e.Name, run.KillsPerHour, xp, gives, costs, key, e.Hp, run.BigHitsPerHour, FoodNeed(run.FoodPerHour, run.Food))
                { EvadesPerHour = run.EvadesPerHour, Odds = Odds(e) };

            static Dictionary<string, double> Zero(IEnumerable<ItemRateDto> rates) =>
                rates.GroupBy(r => r.Item.Id).ToDictionary(g => g.Key, _ => 0.0, StringComparer.Ordinal);
        }

        /// <summary>Enemies searched per kill/damage task: ranked by the All enemies table (current gear), the best few searched.</summary>
        private const int TaskFightsSearched = 3;

        public IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemyIds, string? style, string? stance, bool damage,
            Action<string, int, int>? progress, CancellationToken cancel, int? minHit = null)
        {
            if (!EnsureFights(progress, cancel)) return [];
            var wanted = enemyIds.ToHashSet(StringComparer.Ordinal);
            // Likeliest first: most kills (damage: kills × HP) per hour with the current gear; then the weakest.
            // Single hit: the enemy must have the HP for one (damage is capped by HP left); then the likeliest by kills.
            var picks = _fights!.Enemies
                .Where(e => wanted.Contains(e.Id) && !lk.Locations.IsDungeonOnly(e.Id) && (sim.Unlocks?.Enemy(e.Id) ?? Access.Open) != Access.Locked
                    && (minHit is not { } mh || e.Hp >= mh))
                .OrderByDescending(e => (e.Values["kills"] ?? 0) * (damage || minHit is not null ? e.Hp : 1)).ThenBy(e => e.Hp)
                .Take(TaskFightsSearched).ToList();
            var list = new List<PlanCombatSource>();
            for (int i = 0; i < picks.Count; i++)
            {
                var e = picks[i];
                string key = $"{e.Id}|{style}|{stance}|{minHit}|{combatSignature}";
                int at = i;
                if (!loadoutCache.TryGetValue(key, out var found))
                    loadoutCache[key] = found = sim.BestLoadout(e.Id, progress is null ? null : p => progress($"optimizing {at + 1}/{picks.Count}", p.Done, p.Total),
                        cancel, style, stance, minHit, settings: loadout);
                list.Add(WithStocked(e, found, key, exclude => sim.BestLoadout(e.Id,
                    progress is null ? null : p => progress($"optimizing {at + 1}/{picks.Count} (bank supplies)", p.Done, p.Total), cancel, style, stance, minHit, exclude, loadout)));
            }
            return list;
        }

        /// <summary>
        /// Every enemy with the current gear (the All enemies table; cached there across save re-reads), once per plan run;
        /// false when it failed.
        /// </summary>
        private bool EnsureFights(Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (_fightsFailed) return false;
            if (_fights is not null) return true;
            try
            {
                _fights = combat.Compute(new CombatRequest(null, null, null, null, null), cancel,
                    progress is null ? null : (done, total) => progress("fighting", done, total));
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                _fightsFailed = true;
                return false;
            }
        }

        private static Dictionary<string, double> Sum(IEnumerable<ItemRateDto> rates)
        {
            var d = new Dictionary<string, double>(StringComparer.Ordinal);
            // Zero rates stay (an enemy your gear can't kill still names the drop).
            foreach (var r in rates) if (double.IsFinite(r.PerHour) && r.PerHour >= 0) d[r.Item.Id] = d.GetValueOrDefault(r.Item.Id) + r.PerHour;
            return d;
        }

        private PlanCombatSpot Spot(TrainSpotDto spot, string key)
        {
            if (spot.Run is not { } run) return new PlanCombatSpot(spot.XpBySkill, key);
            var gives = run.DropsPerHour.Where(kv => lk.Data.Get("Item", kv.Key) is not null && double.IsFinite(kv.Value) && kv.Value > 0)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            return new PlanCombatSpot(spot.XpBySkill, key, gives, Supplies(run), FoodNeed(run.FoodPerHour, run.Food));
        }

        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel)
        {
            // The training search works from the save's levels and gear, so one search per skill set and combat setup
            // serves every level and every later plan run until that setup changes.
            string key = string.Join(",", skills.Order(StringComparer.Ordinal)) + "|" + combatSignature;
            if (!combatCache.TryGetValue(key, out var spot))
                combatCache[key] = spot = sim.TrainingSpot(skills, progress is null ? null : (phase, done, total) => progress("training", done, total), cancel, loadout);
            if (spot is null) return null;
            var plain = Spot(spot, key);
            if (spot.Run is not { } run || spot.Target is not { } target) return plain;
            // The bank short of the spot's consumables: the same enemy again with what it has.
            string altKey = key + "|stocked";
            if (!combatCache.TryGetValue(altKey, out var alt))
                combatCache[altKey] = alt = StockedSearch(run, ex => sim.TrainingSpotWithout(skills, target, ex, cancel, loadout), d => d.Run);
            return alt is null ? plain : plain with { Stocked = Spot(alt, altKey) };
        }
    }
}

/// <summary>The passive lanes a plan may use: plots per Farming category, compost (null: none), the save's pastures with animals.</summary>
internal sealed record PassiveSetup(IReadOnlyDictionary<string, int> Plots, string? Compost, IReadOnlyList<Melvor.Core.Saves.RanchingLandSave> Lands);
