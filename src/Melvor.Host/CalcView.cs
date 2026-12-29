using System.Globalization;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record ModifierEntryDto(string Kind, string Source, double Value, string? NotCounted);

public sealed record ModifierPartDto(string Stat, double Total, IReadOnlyList<ModifierEntryDto> Entries);

public sealed record StatDto2(string Name, double Value, string Formula, IReadOnlyList<ModifierPartDto> Parts);

/// <summary>Pool/Share: see <see cref="ItemRate"/>; the UI shows a pool's items as one block.</summary>
public sealed record ItemRateDto(ObjectRefDto Item, double PerHour, double Chance, int Quantity, string When, string? Pool = null, double Share = 0);

/// <summary>A column of a calculator table. Format: seconds (value in ms), percent, number, int, hours.</summary>
public sealed record CalcColumnDto(string Key, string Label, string Format, bool Sortable = false, bool Primary = false);

public sealed record CalcRowDto(
    string Id, string Name, string? Icon, string? Group, int LevelRequired, string? Requirement, bool Unlocked,
    IReadOnlyDictionary<string, double?> Values,
    IReadOnlyList<ItemRateDto> Items, IReadOnlyList<ItemRateDto> Costs, IReadOnlyList<StatDto2> Breakdown,
    string? Detail = null, string? Risk = null, IReadOnlyList<ObjectRefDto>? Tags = null, IReadOnlyList<ProgressRateDto>? Progress = null);

/// <summary>
/// XP a row gives to something other than the skill (e.g. an agility technique): per action/run and per hour,
/// the target's current level of its cap, and hours to its next level (null at the cap or without a save).
/// </summary>
public sealed record ProgressRateDto(ObjectRefDto Target, double PerAction, double PerHour, int Level, int Cap, double? HoursToNext, string Note);

/// <summary>Health and auto-eat of the skill: hits of AutoEatHp or more can kill.</summary>
public sealed record SurvivalDto(int MaxHp, double Threshold, int AutoEatHp, ObjectRefDto? Food);

/// <summary>
/// A calculator option. Toggle: a single "on" choice shown as a checkbox (Label next to it, NoneLabel unused);
/// Hint: a tooltip / note under it (e.g. why it is locked).
/// </summary>
public sealed record CalcOptionDto(string Key, string Label, IReadOnlyList<ObjectRefDto> Choices, string? Selected, string NoneLabel = "None",
    bool Toggle = false, string? Hint = null);

public sealed record CalcTableDto(
    string Skill, string Name, string Icon, int Level, int ModifierCount,
    IReadOnlyList<string> Read, IReadOnlyList<string> NotYetRead, IReadOnlyList<string> Notes, IReadOnlyList<string> NotModelled,
    IReadOnlyList<CalcColumnDto> Columns, IReadOnlyList<CalcOptionDto> Options, IReadOnlyList<CalcRowDto> Rows,
    bool GroupRows = false, SurvivalDto? Survival = null, IReadOnlyList<SimSlotDto>? Toolbelt = null);

public sealed record CalcSkillDto(string Key, string Name, string Icon, int Level);

/// <summary>One calculator row as a way to get items: per-hour gains, what is spent on them and how often it is made (crafts, cooks), with the save's modifiers (default options).</summary>
public sealed record RateEntry(string Skill, string RowId, string Name, bool Unlocked, IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Takes,
    double? Crafts = null)
{
    /// <summary>What one of the item costs this player, or null when the row doesn't give it.</summary>
    public PerItemCost? CostOf(string itemId) => Gives.GetValueOrDefault(itemId) is var perHour && perHour > 0
        ? new(Crafts / perHour, Takes.ToDictionary(t => t.Key, t => t.Value / perHour, StringComparer.Ordinal)) : null;
}

/// <summary>Skill calculators fed by the synced save's modifiers, as generic tables for the UI.</summary>
internal sealed class CalcView(Lookups lk, SaveWatcher? save)
{
    private (SaveFile? Save, ModifierSet Mods, PlayerState? State)? _cache;

    private static readonly (string Key, string Entity)[] Skills =
    [
        ("woodcutting", "MelvorBase:Woodcutting"), ("fishing", "MelvorBase:Fishing"), ("mining", "MelvorBase:Mining"),
        ("thieving", "MelvorBase:Thieving"), ("smithing", "MelvorBase:Smithing"), ("crafting", "MelvorBase:Crafting"),
        ("fletching", "MelvorBase:Fletching"), ("runecrafting", "MelvorBase:Runecrafting"), ("beastcrafting", "MelvorBase:Beastcrafting"),
        ("firemaking", "MelvorBase:Firemaking"), ("cooking", "MelvorBase:Cooking"), ("astrology", "MelvorBase:Astrology"),
        ("herblore", "MelvorBase:Herblore"), ("hunting", "MelvorBase:Hunting"), ("agility", "MelvorBase:Agility"),
        ("farming", "MelvorBase:Farming"), ("ranching", "MelvorBase:Ranching"),
    ];

    private static ObjectRefDto Choice(string id, string name) => new(id, "Option", name, null);

    /// <summary>The skill's toolbelt slots with their choices (set by the host; the simulators build them).</summary>
    public Func<string, List<SimSlotDto>>? ToolbeltSlotsOf { get; set; }

    /// <summary>Toolbelt slots changed in the UI: options "tb:&lt;slot&gt;" = item id, or "none" for an empty slot.</summary>
    private static Dictionary<string, string?>? ToolbeltOverride(IReadOnlyDictionary<string, string?> options)
    {
        Dictionary<string, string?>? over = null;
        foreach (var (k, v) in options)
            if (k.StartsWith("tb:", StringComparison.Ordinal) && !string.IsNullOrEmpty(v))
                (over ??= new(StringComparer.Ordinal))[k[3..]] = v == "none" ? null : v;
        return over;
    }

    /// <summary>Modifiers and player state are rebuilt only when a new save read arrives.</summary>
    private (ModifierSet Mods, PlayerState? State) Load()
    {
        var current = save?.Current;
        if (_cache is { } c && ReferenceEquals(c.Save, current)) return (c.Mods, c.State);
        var mods = PlayerModifiers.Build(lk.Data, current);
        var state = current is null ? null : new PlayerState(current, lk.Data);
        _cache = (current, mods, state);
        return (mods, state);
    }

    /// <summary>A copy of the player's modifiers to add calculator options (bait…) to.</summary>
    /// <summary>The XP bonus on a skill trained by fighting (0.1: +10%), with something added; those have no calculator to run again.</summary>
    internal double CombatXpBonus(string entity, Action<ModifierSet>? extra = null)
    {
        var mods = Copy(Load().Mods);
        extra?.Invoke(mods);
        return mods.Query("MelvorBase:Experience", "PercentXPGained", new HashSet<string> { ModifierSet.ComponentKey(entity, "Experience") },
            new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "ExperienceGain") }, "GlobalPercentXpGained").Total;
    }

    private static ModifierSet Copy(ModifierSet mods)
    {
        var copy = new ModifierSet();
        copy.AddEntries(mods);
        return copy;
    }

    private (SaveFile? Save, Dictionary<string, List<RateEntry>> Book, Dictionary<string, List<RateEntry>> Producers)? _rates;

    /// <summary>Which calculator(s) a source type of the reverse index is computed by.</summary>
    private static readonly Dictionary<string, string[]> SkillsOfSource = new()
    {
        ["WoodcuttingRecipe"] = ["woodcutting"], ["FishingRecipe"] = ["fishing"], ["MiningRecipe"] = ["mining"],
        ["ThievingRecipe"] = ["thieving"], ["ArtisanRecipe"] = ["smithing", "crafting", "fletching", "runecrafting", "beastcrafting"],
        ["FiremakingRecipe"] = ["firemaking"], ["CookingRecipe"] = ["cooking"], ["AstrologyConstellation"] = ["astrology"],
        ["HerbloreRecipe"] = ["herblore"], ["HuntingAnimal"] = ["hunting"], ["AgilityCoursePath"] = ["agility"], ["AgilityCourse"] = ["agility"],
        ["FarmingRecipe"] = ["farming"], ["RanchingAnimal"] = ["ranching"],
    };

    /// <summary>
    /// Every calculator row (default options) keyed by its id (agility rows also by path id), rebuilt
    /// when a new save read arrives. Used by the acquisition tree for rates and availability.
    /// </summary>
    public RateEntry? Rate(string sourceType, string sourceId)
    {
        if (!SkillsOfSource.TryGetValue(sourceType, out var skills)) return null;
        return Book().TryGetValue(sourceId, out var list) ? list.FirstOrDefault(e => skills.Contains(e.Skill)) : null;
    }

    private Dictionary<string, List<RateEntry>> Book()
    {
        var current = save?.Current;
        if (_rates is not { } r || !ReferenceEquals(r.Save, current))
        {
            var book = new Dictionary<string, List<RateEntry>>(StringComparer.Ordinal);
            var producers = new Dictionary<string, List<RateEntry>>(StringComparer.Ordinal);
            var none = new Dictionary<string, string?>();
            foreach (var (key, _) in Skills)
                if (Table(key, none) is { } t)
                    foreach (var row in t.Rows)
                    {
                        var gives = row.Items.GroupBy(i => i.Item.Id).ToDictionary(g => g.Key, g => g.Sum(x => x.PerHour), StringComparer.Ordinal);
                        var takes = row.Costs.GroupBy(i => i.Item.Id).ToDictionary(g => g.Key, g => g.Sum(x => x.PerHour), StringComparer.Ordinal);
                        var e = new RateEntry(key, row.Id, row.Name, row.Unlocked, gives, takes, row.Values.GetValueOrDefault("crafts") is > 0 and var crafts ? crafts : null);
                        Add(book, row.Id, e);
                        if (row.Id.IndexOf('/') is var slash && slash > 0) Add(book, row.Id[(slash + 1)..], e);
                        foreach (var item in row.Items.Where(i => i.Item.Type == "Item" && i.PerHour > 0).Select(i => i.Item.Id).Distinct())
                            Add(producers, item, e);
                    }
            _rates = r = (current, book, producers);
        }
        return r.Book;

        static void Add(Dictionary<string, List<RateEntry>> book, string id, RateEntry e)
        {
            if (!book.TryGetValue(id, out var list)) book[id] = list = [];
            list.Add(e);
        }
    }

    /// <summary>Every calculator row (default options, any level) that gives this item.</summary>
    public IReadOnlyList<RateEntry> Producers(string itemId)
    {
        Book();
        return _rates!.Value.Producers.TryGetValue(itemId, out var list) ? list : [];
    }

    /// <summary>XP one finished action gives (0: the row doesn't say). Woodcutting's breakdown words it per tree.</summary>
    internal static double XpPerAction(CalcRowDto r) =>
        r.Breakdown.FirstOrDefault(b => b.Name is "XP per action" or "XP per tree")?.Value ?? 0;

    private int Level(PlayerState? state, string entity) => state is null ? 99 : state.Level(entity);

    /// <summary>The player state the calculators use (null without a save), for what-ifs on it.</summary>
    public PlayerState? State => Load().State;

    /// <summary>Hours an enclosure with animals in it takes to lose 1% (<see cref="Ranching.HoursPerWear"/>), with the save's modifiers.</summary>
    public double HoursPerWear => Ranching.HoursPerWear(Load().Mods);

    /// <summary>Every calculator key with its skill entity.</summary>
    public static IEnumerable<(string Key, string Entity)> SkillKeys => Skills;

    /// <summary>The calculator key ("woodcutting") for a skill entity id, or null.</summary>
    public string? SkillKey(string entity) => Skills.FirstOrDefault(s => s.Entity == entity).Key;

    /// <summary>The source-object type a skill's calculator rows come from (e.g. "ArtisanRecipe").</summary>
    public string? SourceType(string skillKey) => ActionType.GetValueOrDefault(skillKey);

    public IReadOnlyList<CalcSkillDto> List()
    {
        var (_, state) = Load();
        return Skills.Select(s => new CalcSkillDto(s.Key, Melvor.Core.Data.Skills.Name(s.Entity), Melvor.Core.Data.Skills.Icon(s.Entity), Level(state, s.Entity))).ToList();
    }

    private static ModifierPartDto Part(ModifierPart p) => new(p.Stat, p.Total,
        p.Counted.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, null))
            .Concat(p.Skipped.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, e.Unevaluated))).ToList());

    private static IReadOnlyList<StatDto2> Stats(IEnumerable<StatBreakdown> b) =>
        b.Select(s => new StatDto2(s.Name, s.Value, s.Formula, s.Parts.Select(Part).ToList())).ToList();

    private IReadOnlyList<ItemRateDto> Items(IEnumerable<ItemRate> rates) =>
        rates.Select(x => new ItemRateDto(lk.Ref("Item", x.ItemId), x.PerHour, x.Chance, x.Quantity, x.When, x.Pool, x.Share)).ToList();

    private ItemRateDto Currency(string id, double perHour, string when) => new(lk.Ref("Currency", id), perHour, 1, 0, when);

    private IReadOnlyList<ItemRateDto> Costs(IEnumerable<IngredientRate> ing) =>
        ing.Select(x => new ItemRateDto(lk.Ref(x.Type, x.Id), x.PerHour, 1, (int)Math.Round(x.PerAction), "spent")).ToList();

    private string? Req(string type, string id)
    {
        if (lk.Data.Get(type, id) is not { } o) return null;
        string? req = lk.Skills.DescribeRequirements(o);
        return QuestOnly(o) ? (req is null ? "Quest only" : req + " · quest only") : req;
    }

    /// <summary>Shown only while a quest step is active (DisplayRequirements: QuestStepActive / QuestTaskGoalActive).</summary>
    private static bool QuestOnly(GameObject o) =>
        o.Json.TryGetProperty("DisplayRequirements", out var d) && d.ValueKind == JsonValueKind.Array
        && d.EnumerateArray().Any(r => r.TryGetProperty("Type", out var t) && t.GetString() is "MelvorBase:QuestStepActive" or "MelvorBase:QuestTaskGoalActive");

    /// <summary>
    /// Unlocked = the calculator's level check AND every requirement the save lets us check
    /// (toolbelt items, shop purchases, statistics…). Unknown requirement kinds don't lock.
    /// </summary>
    private bool Unlocked(PlayerState? state, string type, string id, bool levelOk)
    {
        if (!levelOk) return false;
        if (lk.Data.Get(type, id) is { } q && QuestOnly(q)
            && (state is null || state.AllMet(q.Json.GetProperty("DisplayRequirements")) != true)) return false; // only while its quest step is active
        if (state is null || lk.Data.Get(type, id) is not { } o) return levelOk;
        bool? met = true;
        foreach (var key in new[] { "Requirements", "AccessRequirements", "SecondaryRequirements" })
            if (o.Json.TryGetProperty(key, out var r) && state.AllMet(r) == false) met = false;
        return met != false;
    }

    /// <summary>Hours the bank can keep this going: min over ingredients of owned ÷ spent per hour.</summary>
    private double? BankLasts(IEnumerable<IngredientRate> costs)
    {
        if (save?.Current is null) return null;
        double hours = double.PositiveInfinity;
        foreach (var c in costs.Where(c => c.Type == "Item" && c.PerHour > 0))
            hours = Math.Min(hours, save.Bank.GetValueOrDefault(c.Id) / c.PerHour);
        return double.IsInfinity(hours) ? null : hours;
    }

    private static Dictionary<string, double?> V(params (string Key, double? Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);

    /// <summary>Astrology node points and nodes per constellation, at the save's knowledge and rates.</summary>
    public (IReadOnlyList<Melvor.Calc.ConstellationNodeStatus> Constellations, PlayerState? State) AstrologyNodes()
    {
        var (mods, state) = Load();
        var results = Melvor.Calc.Astrology.All(lk.Data, mods, Level(state, "MelvorBase:Astrology"), state);
        return (Melvor.Calc.AstrologyNodes.All(lk.Data, results, state), state);
    }

    /// <param name="stateOverride">A what-if player (the planner's later levels) for levels and unlocks; modifiers stay the save's.</param>
    /// <param name="extra">A what-if on the modifiers (a shop upgrade, a guild rank) added to a copy of the save's.</param>
    public CalcTableDto? Table(string key, IReadOnlyDictionary<string, string?> options, PlayerState? stateOverride = null, Action<ModifierSet>? extra = null)
    {
        var skill = Skills.FirstOrDefault(s => s.Key == key);
        if (skill.Entity is null) return null;
        var (mods, state) = Load();
        if (stateOverride is not null) state = stateOverride;
        var tbOver = ToolbeltOverride(options);
        if (tbOver is not null)
            mods = PlayerModifiers.Build(lk.Data, save?.Current, new Dictionary<string, IReadOnlyDictionary<string, string?>> { [skill.Entity] = tbOver });
        if (extra is not null)
        {
            mods = Copy(mods);
            extra(mods);
        }
        int level = Level(state, skill.Entity);
        var notModelled = new List<string>();
        var notes = new List<string>();
        var opts = new List<CalcOptionDto>();
        IReadOnlyList<CalcColumnDto> cols;
        List<CalcRowDto> rows;
        bool groupRows = false;
        SurvivalInfo? survival = null;

        switch (key)
        {
            case "woodcutting":
            {
                string? ogOpt = options.GetValueOrDefault("overgrowth");
                var ogMode = ogOpt switch { "on" => OvergrowthMode.On, "off" => OvergrowthMode.Off, _ => OvergrowthMode.FromSave };
                var ogStacks = save?.Current?.ReadOvergrowth() ?? [];
                opts.Add(new CalcOptionDto("overgrowth", "Overgrowth", [Choice("on", "Always on"), Choice("off", "Off")],
                    ogOpt is "on" or "off" ? ogOpt : null, "From save",
                    Hint: "Bushes with overgrowth stacks get +1 logs, +1 on-hit and +1 on-cut item quantity; each cut spends a stack. "
                        + "From save: on where the save has stacks. Stacks are added by hits on other trees (application chance, e.g. Deedree major node 1)."));
                var wc = Woodcutting.All(lk.Data, lk.Skills, mods, level, new OvergrowthSetup(ogMode, ogStacks));
                bool anyRate = wc.Any(r => r.Overgrowth?.StacksPerHour > 0);
                cols = [Col("interval", "Hit every", "seconds"), Col("health", "Health", "int"), Col("hits", "Hits / tree", "number", true),
                    Col("output", "Logs / h", "number", true), Col("xp", "XP / h", "number", true, true),
                    Col("og", "Overgrowth stacks", "int", true), Col("oglasts", "Stacks last", "hours", true),
                    .. anyRate ? new[] { Col("ogph", "Overgrowth / h", "number", true) } : []];
                rows = wc.Select(r => Row(r.RecipeId, r.Name, r.Icon, null, r.LevelRequired,
                    Req("WoodcuttingRecipe", r.RecipeId), Unlocked(state, "WoodcuttingRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("health", r.MaxHealth), ("hits", r.HitsPerCut), ("output", r.LogsPerHour), ("xp", r.XpPerHour),
                        ("og", r.Overgrowth is { AppliesHere: true } o ? o.Stacks : null), ("oglasts", r.Overgrowth?.HoursLeft),
                        ("ogph", r.Overgrowth?.StacksPerHour > 0 ? r.Overgrowth.StacksPerHour : null)),
                    [new ItemRateDto(lk.Ref("Item", r.ProductId), r.LogsPerHour, 1, r.ProductQuantity, "per tree"), .. Items(r.ExtraItems)], [], r.Breakdown)).ToList();
                break;
            }

            case "fishing":
            {
                var baits = Fishing.Baits(lk.Data).ToList();
                // The bait in use in the game counts while you have some; "off" or another one is a what-if.
                string? baitId = options.GetValueOrDefault("bait"), saved = save?.Current?.ReadFishingBait();
                if (saved is not null && (save?.Bank.GetValueOrDefault(saved) ?? 0) <= 0) saved = null;
                var fmods = mods;
                if (baits.FirstOrDefault(b => b.Id == (baitId ?? saved)) is { } bait)
                {
                    fmods = Copy(mods);
                    Fishing.AddBait(fmods, bait);
                }
                opts.Add(new CalcOptionDto("bait", "Bait", [Choice("off", "No bait"), .. baits.Select(b => lk.Ref("Item", b.Id))], baitId,
                    saved is null ? "From save (none)" : $"From save ({lk.NameOf("Item", saved)})"));

                // Priority fish: the save's per spot (the game keeps a saved one even if the rank is lost), or a what-if fish.
                string? prioOpt = options.GetValueOrDefault("priority");
                var savedPrio = save?.Current?.ReadFishingPriorities() ?? [];
                var fishRecipes = lk.Data.OfType("FishingRecipe").Where(r => lk.Skills.SkillOf("FishingRecipe", r.Id) == Fishing.Entity)
                    .OrderBy(r => ActionCtx.LevelRequired(r, Fishing.Entity)).ToList();
                var fishItems = fishRecipes.SelectMany(Fishing.FishOf).Distinct().ToList();
                bool? prioMet = null;
                string? prioReq = null;
                foreach (var loc in lk.Data.OfType("FishingLocation"))
                    if (loc.Json.TryGetProperty("PriorityRequirements", out var pr) && pr.ValueKind == JsonValueKind.Array && pr.GetArrayLength() > 0)
                    {
                        prioMet = pr.EnumerateArray().All(r => Auroras.RequirementMet(lk.Data, r, mods.Guild, state));
                        prioReq = lk.Skills.DescribeRequirements(new GameObject(loc.Id, "FishingPriority", JsonDocument.Parse(
                            $"{{\"Requirements\":{pr.GetRawText()}}}").RootElement));
                        break;
                    }
                opts.Add(new CalcOptionDto("priority", prioMet == false ? "Priority fish (locked)" : "Priority fish",
                    [Choice("off", "No priority"), .. fishItems.Select(i => lk.Ref("Item", i))],
                    prioOpt == "off" || (prioOpt is not null && fishItems.Contains(prioOpt)) ? prioOpt : null, "From save",
                    Hint: "Each cast first rolls the fish chance and the fish table; the priority fish is kept, anything else falls through to the normal roll. "
                        + "A picked fish applies to every spot that has it; on a one-fish spot priority is a second fish roll. "
                        + $"From save: each spot's own priority ({(savedPrio.Count == 0 ? "none set" : string.Join(", ", savedPrio.Select(kv => $"{lk.NameOf(kv.Key)} → {lk.Ref("Item", kv.Value).Name}")))}). "
                        + (prioReq is null ? "" : $"Needs {prioReq} (Lifebinder Pool needs nothing)") + (prioMet == false ? " — not met, shown as a what-if." : ".")));
                Func<string, string?> priority = prioOpt switch
                {
                    "off" => _ => null,
                    null => id => savedPrio.GetValueOrDefault(id),
                    _ => _ => prioOpt,
                };
                cols = [Col("interval", "Avg cast", "seconds"), Col("fish", "Fish chance", "percent", true), Col("xp", "XP / h", "number", true, true),
                    Col("gp", "Junk → GP / h", "number")];
                rows = Fishing.All(lk.Data, lk.Skills, fmods, level, priority).Select(r => Row(r.RecipeId, r.Name, r.Icon, r.Location, r.LevelRequired,
                    Req("FishingRecipe", r.RecipeId), Unlocked(state, "FishingRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", (r.MinIntervalMs + r.MaxIntervalMs) / 2), ("fish", r.FishChance), ("xp", r.XpPerHour), ("gp", r.JunkGpPerHour)),
                    Items(r.Items), [], r.Breakdown)).ToList();
                break;
            }

            case "mining":
                cols = [Col("interval", "Hit every", "seconds"), Col("hits", "Hits / rock", "number", true), Col("ore", "Ore / rock", "number"),
                    Col("output", "Ore / h", "number", true), Col("xp", "XP / h", "number", true, true)];
                rows = Mining.All(lk.Data, lk.Skills, mods, level).Select(r => Row(r.RecipeId, r.Name, r.Icon, null, r.LevelRequired,
                    Req("MiningRecipe", r.RecipeId), Unlocked(state, "MiningRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("hits", r.HitsPerRock), ("ore", r.OrePerRock), ("output", r.OrePerHour), ("xp", r.XpPerHour)),
                    [new ItemRateDto(lk.Ref("Item", r.ProductId), r.OrePerHour, 1, 1, "per rock"), .. Items(r.Extras)], [], r.Breakdown)).ToList();
                break;

            case "thieving":
            {
                (mods, var foodId) = ApplyFood(skill.Entity, mods, options, opts);
                survival = Survival(mods, state, skill.Entity, foodId);
                var sv = survival;
                var (foodCol, foodPerHour) = FoodRate(mods, skill.Entity, foodId);
                cols = [Col("interval", "Attempt every", "seconds"), Col("success", "Success", "percent", true), Col("stages", "Successes / completion", "number"),
                    Col("xp", "XP / h", "number", true, true), Col("gp", "Currency / h", "number", true), Col("maxhit", "Max hit", "int", true),
                    Col("damage", "Damage taken / h", "number"), foodCol];
                groupRows = true;
                rows = Thieving.All(lk.Data, lk.Skills, mods, level, RecipeRequirements.OtherThanLevel(state)).Select(r =>
                {
                    double maxHit = lk.Data.Get("ThievingRecipe", r.RecipeId) is { } tr ? ActionCtx.Num(tr.Json, "Damage") : 0;
                    var risk = sv.Risk(maxHit, r.SuccessChance < 1);
                    return Row(r.RecipeId, r.Name, r.Icon, r.Location, r.LevelRequired, Req("ThievingRecipe", r.RecipeId),
                        Unlocked(state, "ThievingRecipe", r.RecipeId, r.Unlocked),
                        V(("interval", r.IntervalMs), ("success", r.SuccessChance), ("stages", r.SuccessesPerCompletion), ("xp", r.XpPerHour),
                            ("gp", r.CurrencyPerHour), ("maxhit", maxHit), ("damage", r.DamagePerHour), ("food", foodPerHour(r.DamagePerHour))),
                        [.. (r.CurrencyId is null ? [] : new[] { Currency(r.CurrencyId, r.CurrencyPerHour, "per success") }), .. Items(r.Items)], [], r.Breakdown,
                        detail: r.RecipeType, risk: RiskName(risk));
                }).ToList();
                break;
            }

            case "smithing" or "crafting" or "fletching" or "runecrafting" or "beastcrafting":
            {
                var mode = ArtisanRewardMode.For(lk.Data, skill.Entity);
                bool useMode = mode is not null && options.GetValueOrDefault("reward") == "on";
                if (mode is not null)
                {
                    bool? met = state is null ? null : state.AllMet(mode.UnlockRequirements);
                    string? req = lk.Data.Get(mode.Type, mode.Id) is { } mo ? lk.Skills.DescribeRequirements(mo) : null;
                    string cats = mode.AllowedCategories is null ? "" : " Only for " + string.Join(", ",
                        mode.AllowedCategories.Select(c => lk.Data.ById(c).FirstOrDefault()?.DisplayName ?? c)) + "; other recipes are crafted normally.";
                    string what = mode switch
                    {
                        SacrificialAnvil an => $"Products are sold instead of banked: {an.XpChance:P2} for ×{an.XpMultiplier} XP or {an.SaleChance:P2} for ×{an.SaleMultiplier} sale value, "
                            + $"and a {an.CollectableChance:P3} collectable chance per base step.",
                        AstralOfferings ao => "Each craft has a 1 − 0.99^steps chance (base steps) to offer its products for a gift: "
                            + string.Join(", ", ao.Rewards.Select(r => $"{r.Quantity}× {lk.Ref("Item", r.Item).Name} (recipe level {r.MinLevel}–{r.MaxLevel})"))
                            + "; XP is unchanged.",
                        _ => "",
                    };
                    string hint = what + cats + (met == false ? $" Not unlocked yet{(req is null ? "" : $" ({req})")} — shown as a what-if." : "");
                    opts.Add(new CalcOptionDto("reward", met == false ? $"{mode.Name} (locked)" : mode.Name, [Choice("on", mode.Name)],
                        useMode ? "on" : null, Toggle: true, Hint: hint));
                    if (useMode)
                        notes.Add(mode switch
                        {
                            SacrificialAnvil => $"{mode.Name} on: products are sold for GP (expected value, truncated as in game); collectables come from one roll per base step.",
                            _ => $"{mode.Name} on: expected values — products are lost on the crafts that become offerings.{cats}",
                        });
                }
                cols = !useMode ? CraftCols(steps: true) : mode is SacrificialAnvil ? AnvilCols() : OfferingCols();
                rows = Artisan.All(lk.Data, lk.Skills, mods, skill.Entity, level, useMode ? mode : null).Select(r => CraftRow("ArtisanRecipe", r, state)).ToList();
                break;
            }

            case "firemaking":
                notModelled.Add("Lighting bonfires");
                cols = CraftCols(steps: false);
                rows = Firemaking.All(lk.Data, lk.Skills, mods, level, state).Select(r => CraftRow("FiremakingRecipe", r, state)).ToList();
                break;

            case "cooking":
                cols = [Col("interval", "Cook every", "seconds"), Col("success", "Success", "percent", true), Col("kept", "Ingredients kept", "percent"),
                    Col("crafts", "Cooks / h", "number"), Col("xp", "XP / h", "number", true, true), Col("lasts", "Bank lasts", "hours", true)];
                rows = Cooking.All(lk.Data, lk.Skills, mods, level).Select(r => CraftRow("CookingRecipe", r, state)).ToList();
                break;

            case "astrology":
                cols = [Col("interval", "Study every", "seconds"), Col("knowledge", "Knowledge / h", "number", true), Col("xp", "XP / h", "number", true, true),
                    Col("next", "Next node in", "hours", true), Col("nextmajor", "Next major in", "hours", true)];
                rows = Melvor.Calc.Astrology.All(lk.Data, mods, level, state).Select(r => Row(r.ConstellationId, r.Name, r.Icon,
                    $"{r.MinorNodesUnlocked} nodes unlocked · {r.Knowledge:0} knowledge", r.LevelRequired, r.Requirement,
                    Unlocked(state, "AstrologyConstellation", r.ConstellationId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("knowledge", r.KnowledgePerHour), ("xp", r.XpPerHour), ("next", r.HoursToNextNode),
                        ("nextmajor", r.HoursToNextMajorNode)),
                    Items(r.Items), [], [.. r.Breakdown, .. r.Events.Select(e => new StatBreakdown($"Event: {e.Name}", e.PerHour,
                        $"{e.Kind}, {e.Chance:P4} per study → {e.PerHour:0.###} per hour", []))])).ToList();
                break;

            case "herblore":
                cols = [Col("interval", "Avg per bottle", "seconds"), Col("kept", "Ingredients kept", "percent"), Col("doubling", "Doubling", "percent"),
                    Col("crafts", "Potions / h", "number", true), Col("xp", "XP / h", "number", true, true), Col("lasts", "Bank lasts", "hours", true)];
                rows = Herblore.All(lk.Data, lk.Skills, mods, level).Select(r => CraftRow("HerbloreRecipe", r, state)).ToList();
                break;

            case "hunting":
            {
                var bank = save?.Current is null ? null : save.Bank;
                string[] order = ["Snare", "SmallBirdCatcher", "ButterflyKit", "Net", "PitfallTrap", "LargeBirdNet", "SpiritBox", "ToragTrap"];
                var trapTypes = lk.Data.OfType("HuntingTrapType")
                    .OrderBy(t => Array.IndexOf(order, t.Id.Replace("MelvorBase:", "")) is var i && i >= 0 ? i : order.Length).ToList();
                var byType = new Dictionary<string, string>();
                foreach (var tt in trapTypes)
                {
                    var traps = Hunting.TrapsOfType(lk.Data, tt.Id);
                    if (traps.Count == 0) continue;
                    string optKey = "trap:" + tt.Id;
                    string? chosen = options.GetValueOrDefault(optKey);
                    if (chosen is not null && traps.Any(t => t.Id == chosen)) byType[tt.Id] = chosen; else chosen = null;
                    var best = Hunting.BestOwned(traps, bank);
                    opts.Add(new CalcOptionDto(optKey, Plural(tt.DisplayName ?? tt.Id),
                        traps.Select(t => new ObjectRefDto(t.Id, "Item", $"{t.DisplayName}{(bank is not null ? $" ({bank.GetValueOrDefault(t.Id):N0} in bank)" : "")}", lk.Ref("Item", t.Id).Icon)).ToList(),
                        chosen, best is null ? "Best in bank" : $"Best in bank: {best.DisplayName}"));
                }
                // Trapless adds more to the chance than all but the best traps, and nothing is used up: the way to hunt wherever it is open.
                bool trapless = options.GetValueOrDefault("traps") != "on";
                bool bait = options.GetValueOrDefault("bait") == "on";
                opts.Add(new CalcOptionDto("traps", "Use traps even where trapless is unlocked", [Choice("on", "Use traps even where trapless is unlocked")], trapless ? null : "on", Toggle: true,
                    Hint: "Off: trapless wherever you've unlocked it. It catches more than most traps and uses none up."));
                opts.Add(new CalcOptionDto("bait", "Preferred bait", [Choice("on", "Preferred bait")], bait ? "on" : null, Toggle: true, Hint: "Off: no bait"));
                notes.Add("Surveying gives no XP and no insights in this game version: the locations' survey XP and insight chance are in the data but the game never uses them.");
                var journal = save?.Current is { } sv ? sv.ReadHuntingJournal() : new Dictionary<string, (bool, double)>();
                cols = [Col("cycle", "Per catch", "seconds"), Col("track", "Track chance", "percent"), Col("trap", "Trap chance", "percent", true),
                    Col("steps", "Steps", "number"), Col("size", "Size ×", "number"), Col("xp", "XP / h", "number", true, true), Col("lasts", "Bank lasts", "hours", true)];
                groupRows = true;
                rows = Hunting.All(lk.Data, lk.Skills, mods, level, state, journal, bank, new HuntingSetup(byType, trapless, bait))
                    .Select(r => Row(r.AnimalId, r.Name, r.Icon, r.Location, r.LevelRequired,
                        Req("HuntingAnimal", r.AnimalId), Unlocked(state, "HuntingAnimal", r.AnimalId, r.Unlocked),
                        V(("cycle", r.SecondsPerCatch * 1000), ("track", r.TrackSuccess), ("trap", r.TrapSuccess), ("steps", r.StepsPerHunt),
                            ("size", r.SizeMultiplier), ("xp", r.XpPerHour), ("lasts", BankLasts(r.Costs))),
                        Items(r.Items), Costs(r.Costs), r.Breakdown,
                        detail: $"{(r.TrapTypeId is null ? "" : lk.Data.Get("HuntingTrapType", r.TrapTypeId)?.DisplayName + ": ")}{r.Method} · journal {r.JournalLevel}",
                        tags: r.TrapItemId is null ? null : [lk.Ref("Item", r.TrapItemId)])).ToList();
                break;
            }

            case "agility":
            {
                (mods, var foodId) = ApplyFood(skill.Entity, mods, options, opts);
                survival = Survival(mods, state, skill.Entity, foodId);
                var sv2 = survival;
                var (foodCol, foodPerHour) = FoodRate(mods, skill.Entity, foodId);
                var tech = save?.Current is { } sv ? sv.ReadAgilityTechniques() : new Dictionary<string, double>();
                // The Planner passes technique XP as it has it so far (technique ids among the skill XP).
                foreach (var t in lk.Data.OfType("AgilityTechnique"))
                    if (state?.Xp is { } sx && sx.TryGetValue(GameData.Qualify("MelvorBase", t.Id), out var planned)) tech[GameData.Qualify("MelvorBase", t.Id)] = planned;
                var shortcuts = save?.Current?.ReadAgilityShortcuts();
                bool hasSave = save?.Current is not null;
                cols = [Col("run", "Per run", "seconds"), Col("clean", "Clean run", "percent", true), Col("fails", "Fails / run", "number"),
                    Col("runs", "Runs / h", "number", true), Col("xp", "XP / h", "number", true, true),
                    Col("tech", "Technique XP / h", "number", true), Col("maxhit", "Max hit", "int", true),
                    Col("damage", "Damage / h", "number"), foodCol, Col("lasts", "Bank lasts", "hours", true)];
                rows = Agility.All(lk.Data, lk.Skills, mods, level, tech, shortcuts).Select(r =>
                {
                    // Only obstacles that can fail can hit; the max hit shown is the worst of all of them (shortcuts excluded, GetMaxDamageOnFail).
                    double maxHit = r.Obstacles.Where(o => !o.Shortcut).Select(o => o.Damage).DefaultIfEmpty(0).Max();
                    double maxFailHit = r.Obstacles.Where(o => o.SuccessChance < 1).Select(o => o.Damage).DefaultIfEmpty(0).Max();
                    var risk = sv2.Risk(maxFailHit, maxFailHit > 0);
                    return Row($"{r.CourseId}/{r.PathId}", r.Name, r.Icon, r.Location,
                        r.LevelRequired, Req("AgilityCourse", r.CourseId), Unlocked(state, "AgilityCourse", r.CourseId, r.Unlocked),
                        V(("run", r.SecondsPerRun * 1000), ("clean", r.CleanRunChance), ("fails", r.FailsPerRun), ("runs", r.RunsPerHour),
                            ("xp", r.XpPerHour), ("tech", r.Techniques.Count == 0 ? null : r.Techniques.Sum(t => t.XpPerHour)), ("maxhit", maxHit), ("damage", r.DamagePerHour), ("food", foodPerHour(r.DamagePerHour)),
                            ("lasts", BankLasts(r.Costs))),
                        Items(r.Items), Costs(r.Costs), r.Breakdown, risk: RiskName(risk),
                        progress: r.Techniques.Select(t => new ProgressRateDto(lk.Ref("AgilityTechnique", t.TechniqueId), t.XpPerRun, t.XpPerHour,
                            t.Level, t.LevelCap, hasSave ? t.HoursToNextLevel : null,
                            t.Primary ? "primary technique, per run" : "secondary (× 0.25), per run")).ToList());
                }).ToList();
                break;
            }

            case "farming":
            {
                var composts = Farming.Composts(lk.Data).ToList();
                string? compost = options.GetValueOrDefault("compost");
                if (compost is not null && composts.All(c => c.Id != compost)) compost = null;
                bool water = options.GetValueOrDefault("water") == "on";
                opts.Add(new CalcOptionDto("compost", "Compost", composts.Select(c => lk.Ref("Item", c.Id)).ToList(), compost, "No compost"));
                opts.Add(new CalcOptionDto("water", "Watered", [Choice("on", "Watered")], water ? "on" : null, Toggle: true, Hint: "Off: not watered"));
                string? flowerMode = options.GetValueOrDefault("flowers");
                if (flowerMode is not ("none" or "pick")) flowerMode = null;
                var allFlowers = Farming.Flowers(lk.Data).ToList();
                var savedFlowers = save?.Current is { } sf ? Farming.FlowersFromSave(lk.Data, sf.ReadFarmingPlots(), mods) : [];
                IReadOnlyList<FlowerBonus> flowers = flowerMode switch
                {
                    "none" => [],
                    "pick" => allFlowers.Where(f => options.GetValueOrDefault("flower:" + f.Id) == "on")
                        .Select(f => new FlowerBonus(f, 1, f.DisplayName ?? f.Id)).ToList(),
                    _ => savedFlowers,
                };
                opts.Add(new CalcOptionDto("flowers", "Flowers", [Choice("none", "No flowers"), Choice("pick", "Pick flowers")], flowerMode, "From save",
                    Hint: savedFlowers.Count == 0 ? "From save: no flower is growing or giving its bonus"
                        : "From save: " + string.Join("; ", savedFlowers.Select(f => f.Label))));
                if (flowerMode == "pick")
                    foreach (var f in allFlowers)
                        opts.Add(new CalcOptionDto("flower:" + f.Id, f.DisplayName ?? f.Id, [Choice("on", f.DisplayName ?? f.Id)],
                            options.GetValueOrDefault("flower:" + f.Id) == "on" ? "on" : null, Toggle: true,
                            Hint: "Full bonus (after it has grown): " + string.Join(", ", lk.Lines(f.Json.GetProperty("BonusesWhenGrown")).Select(l => l.Text))
                                + ". Up to 4 flower plots."));
                notModelled.Add("Automation (wine) costs, the grain mill; rates are per plot");
                cols = [Col("cycle", "Cycle", "hours"), Col("harvests", "Harvests", "int"), Col("product", "Per harvest", "number"),
                    Col("output", "Product / h / plot", "number", true), Col("xp", "XP / h / plot", "number", true, true), Col("plots", "Plots", "int")];
                rows = Farming.All(lk.Data, lk.Skills, mods, level, compost, water, flowers).Select(r => Row(r.RecipeId, r.Name, r.Icon, r.Category,
                    r.LevelRequired, Req("FarmingRecipe", r.RecipeId), Unlocked(state, "FarmingRecipe", r.RecipeId, r.Unlocked),
                    V(("cycle", r.HoursPerCycle), ("harvests", r.Harvests), ("product", r.ProductPerHarvest), ("output", r.ProductPerHourPerPlot),
                        ("xp", r.XpPerHourPerPlot), ("plots", r.PlotsInCategory)),
                    Items(r.Items), Costs(r.Costs), r.Breakdown)).ToList();
                break;
            }

            case "ranching":
            {
                string? treatOpt = options.GetValueOrDefault("treats"), petOpt = options.GetValueOrDefault("pet"), packOpt = options.GetValueOrDefault("pack");
                int treats = treatOpt == "all" ? int.MaxValue : int.TryParse(treatOpt, out var tn) ? tn : 0;
                int pack = int.TryParse(packOpt, out var pn) ? pn : 1;
                // Hidden options (the planner, for an animal in a pasture): the save's hunger, safety and satisfaction.
                static double? Num(string? v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
                var care = new RanchingCare(treats, petOpt == "on", pack, Num(options.GetValueOrDefault("hunger")),
                    Num(options.GetValueOrDefault("safety")), Num(options.GetValueOrDefault("satisfaction")));
                opts.Add(new CalcOptionDto("treats", "Treats", [Choice("1", "First treat"), Choice("all", "All treats")],
                    treatOpt is "1" or "all" ? treatOpt : null, "No treats"));
                opts.Add(new CalcOptionDto("pet", "Petted", [Choice("on", "Petted")], petOpt == "on" ? "on" : null, Toggle: true, Hint: "Off: not petted"));
                opts.Add(new CalcOptionDto("pack", "Same animals in enclosure", [Choice("8", "8+"), Choice("15", "15+"), Choice("22", "22+")],
                    packOpt is "8" or "15" or "22" ? packOpt : null, "Fewer than 8"));
                notModelled.Add("Sickness, breeding, enclosure maintenance; rates are per animal");
                cols = [Col("happiness", "Happiness", "percent", true), Col("life", "Lifespan", "hours"), Col("child", "Child for", "hours"),
                    Col("xp", "XP / h / animal", "number", true, true), Col("xplife", "XP / life", "number", true)];
                rows = Melvor.Calc.Ranching.All(lk.Data, mods, level, care).Select(r => Row(r.AnimalId, r.Name, r.Icon, null, r.LevelRequired,
                    Req("RanchingAnimal", r.AnimalId), Unlocked(state, "RanchingAnimal", r.AnimalId, r.Unlocked),
                    V(("happiness", r.Happiness), ("life", r.LifespanHours), ("child", r.ChildHours), ("xp", r.XpPerHour), ("xplife", r.XpPerLife)),
                    Items(r.Items), Costs(r.Costs), r.Breakdown)).ToList();
                break;
            }

            default:
                return null;
        }

        var toolbelt = WithOverride(Toolbelt(skill.Entity), tbOver);
        var picked = tbOver?.Keys.ToHashSet(StringComparer.Ordinal);
        if (toolbelt is { Count: > 0 }) rows = rows.Select(r => WithTools(key, skill.Entity, mods, toolbelt, r, picked)).ToList();

        return new CalcTableDto(key, Melvor.Core.Data.Skills.Name(skill.Entity), Melvor.Core.Data.Skills.Icon(skill.Entity), level,
            mods.Entries.Count, PlayerModifiers.Read, mods.NotYetRead, [.. mods.Notes, .. notes], notModelled, cols, opts, rows, groupRows,
            survival is null ? null : new SurvivalDto(survival.MaxHp, survival.Threshold, survival.AutoEatHp, survival.FoodId is null ? null : lk.Ref("Item", survival.FoodId)),
            ToolbeltSlotsOf?.Invoke(skill.Entity));
    }

    /// <summary>
    /// The save's toolbelt with the UI's changes: an unchanged item keeps its equipped quantity, a newly
    /// picked one counts what the bank holds (0: not owned, a what-if).
    /// </summary>
    private Dictionary<string, (string Item, int Quantity)>? WithOverride(Dictionary<string, (string Item, int Quantity)>? saved, Dictionary<string, string?>? over)
    {
        if (over is null) return saved;
        var belt = saved is null ? new Dictionary<string, (string Item, int Quantity)>(StringComparer.Ordinal) : new(saved, StringComparer.Ordinal);
        var bank = save?.Current is null ? null : save.Bank;
        foreach (var (slot, item) in over)
            if (item is null) belt.Remove(slot);
            else belt[slot] = (item, saved is not null && saved.TryGetValue(slot, out var had) && had.Item == item ? had.Quantity
                : (int)Math.Min(int.MaxValue, bank?.GetValueOrDefault(item) ?? 0));
        return belt;
    }

    private (SaveFile? Save, Dictionary<string, Dictionary<string, (string Item, int Quantity)>> Belts)? _belts;

    /// <summary>The save's toolbelt of one skill (slot → item, quantity), read once per save.</summary>
    private Dictionary<string, (string Item, int Quantity)>? Toolbelt(string entity)
    {
        var current = save?.Current;
        if (current is null) return null;
        if (_belts is not { } b || !ReferenceEquals(b.Save, current)) _belts = b = (current, current.ReadToolbelts());
        return b.Belts.GetValueOrDefault(entity);
    }

    private static readonly Dictionary<string, string> ActionType = new()
    {
        ["woodcutting"] = "WoodcuttingRecipe", ["fishing"] = "FishingRecipe", ["mining"] = "MiningRecipe", ["thieving"] = "ThievingRecipe",
        ["smithing"] = "ArtisanRecipe", ["crafting"] = "ArtisanRecipe", ["fletching"] = "ArtisanRecipe", ["runecrafting"] = "ArtisanRecipe",
        ["beastcrafting"] = "ArtisanRecipe", ["firemaking"] = "FiremakingRecipe", ["cooking"] = "CookingRecipe", ["astrology"] = "AstrologyConstellation",
        ["herblore"] = "HerbloreRecipe", ["hunting"] = "HuntingAnimal", ["agility"] = "AgilityCoursePath", ["farming"] = "FarmingRecipe",
        ["ranching"] = "RanchingAnimal",
    };

    /// <summary>
    /// Adds the consumable toolbelt items a row spends (ConsumesOn triggers) to its costs. Trigger events
    /// per hour come from the row: XP gains (XP per hour ÷ XP per action), hits, casts, attempts, crafts…
    /// </summary>
    /// <param name="picked">Slots changed in the UI: their quantity is the bank's, not what is equipped.</param>
    private CalcRowDto WithTools(string key, string entity, ModifierSet mods, Dictionary<string, (string Item, int Quantity)> belt, CalcRowDto r,
        IReadOnlySet<string>? picked = null)
    {
        double V(string k) => r.Values.TryGetValue(k, out var v) && v is { } d && double.IsFinite(d) ? d : 0;
        double PerHour(double ms) => ms > 0 ? 3_600_000 / ms : 0;
        double xpPer = XpPerAction(r);
        double xpEvents = xpPer > 0 ? V("xp") / xpPer : V("crafts");
        var e = new Dictionary<string, double>();
        switch (key)
        {
            case "woodcutting":
                e["WoodcuttingDamageTree"] = PerHour(V("interval"));
                e["WoodcuttingCutTree"] = V("hits") > 0 ? PerHour(V("interval")) / V("hits") : 0;
                e["GainExperience"] = xpEvents;
                break;
            case "fishing":
                e["FishingFishRecipe"] = PerHour(V("interval"));
                e["GainExperience"] = xpEvents;
                break;
            case "mining":
                e["MiningMineRock"] = PerHour(V("interval"));
                e["GainExperience"] = xpEvents;
                break;
            case "thieving":
            {
                double completions = xpEvents, successes = completions * V("stages"), success = V("success");
                double attempts = success > 0 ? successes / success : 0;
                e["ThievingActionPerformed"] = attempts;
                e["ThievingActionPerformed:success"] = successes;
                e["ThievingActionPerformed:fail"] = attempts - successes;
                e["GainExperience"] = completions;
                break;
            }
            case "smithing" or "crafting" or "fletching" or "runecrafting" or "beastcrafting":
                e["ArtisanPerformStep"] = V("crafts") * Math.Max(1, V("steps"));
                e["ArtisanCreateRecipe"] = V("crafts");
                e["GainExperience"] = V("crafts");
                break;
            case "firemaking":
                e["FiremakingBurnRecipe"] = V("crafts");
                e["GainExperience"] = V("crafts");
                // Each burn of a log with a currency reward (Blessed logs: prayer points) adds that currency.
                foreach (var c in r.Items.Where(i => i.Item.Type == "Currency" && i.PerHour > 0))
                    e["ActionGainCurrency=" + c.Item.Id] = V("crafts");
                break;
            case "farming":
            {
                // Per plot: a planting per cycle; each harvest (1 + regrows) is preceded by the crop becoming grown.
                // Flowers have no harvest, so never "grown" (they go straight to giving their bonus).
                double cycles = V("cycle") > 0 ? 1 / V("cycle") : 0;
                e["FarmingRecipePlanted"] = cycles;
                e["FarmingRecipeGrown"] = cycles * V("harvests");
                e["FarmingRecipeHarvested"] = cycles * V("harvests");
                break;
            }
            case "ranching":
            {
                // Per animal: XP and each product every hour (product timer), a feeding every food interval.
                double foodHours = r.Breakdown.FirstOrDefault(b => b.Name == "Food")?.Value ?? 0;
                e["GainExperience"] = 1;
                e["ActionGainItem"] = r.Items.Count(i => i.PerHour > 0);
                e["RanchingAnimalFed"] = foodHours > 0 && r.Costs.Count > 0 ? 1 / foodHours : 0;
                break;
            }
            case "cooking":
                e["CookRecipe"] = V("crafts");
                e["ActionGainItem"] = V("crafts") * (r.Values.ContainsKey("success") ? V("success") : 1);
                e["GainExperience"] = xpEvents;
                break;
            case "herblore":
                e["ActionGainItem"] = V("crafts");
                e["GainExperience"] = xpEvents;
                break;
            case "hunting":
                e["GainExperience"] = PerHour(V("cycle"));
                break;
            case "agility":
            {
                int obstacles = r.Breakdown.Count(b => b.Name.StartsWith("Obstacle:", StringComparison.Ordinal));
                e["AgilityObstacleAttempted"] = V("runs") * (obstacles + V("fails"));
                e["AgilityObstacleAttempted:success"] = V("runs") * obstacles;
                e["GainExperience"] = V("runs") * Math.Max(1, obstacles);
                break;
            }
            case "astrology":
                e["AstrologyConstellationStudied"] = PerHour(V("interval"));
                e["GainExperience"] = PerHour(V("interval"));
                break;
            default:
                return r;
        }
        string actionId = key == "agility" && r.Id.IndexOf('/') is var slash and > 0 ? r.Id[(slash + 1)..] : r.Id;
        var action = ActionType.TryGetValue(key, out var type) ? lk.Data.Get(type, actionId) : null;
        var tools = ToolbeltUse.Rates(ToolbeltUse.For(lk.Data, mods, entity, belt, action), e).ToList();
        if (tools.Count == 0) return r;
        int plots = key == "farming" ? Math.Max(1, (int)V("plots")) : 1;
        string Lasts(ToolUse t, double perHour)
        {
            string have = picked?.Contains(t.SlotId) == true ? "in bank" : "equipped";
            return t.Quantity <= 0 ? "toolbelt: none owned (what-if)"
                : key == "farming" ? $"toolbelt: {t.Quantity:N0} {have}, per plot; lasts {HoursText(t.Quantity / perHour)} on one plot"
                    + (plots > 1 ? $", {HoursText(t.Quantity / perHour / plots)} on all {plots}" : "")
                : key == "ranching" ? $"toolbelt: {t.Quantity:N0} {have}, per animal; lasts {HoursText(t.Quantity / perHour)} for one animal"
                : $"toolbelt: {t.Quantity:N0} {have}, lasts {HoursText(t.Quantity / perHour)}";
        }
        // An item spent by several triggers (a Super Farming Potion: planted and grown) is one cost.
        var extra = tools.GroupBy(x => (x.Tool.SlotId, x.Tool.ItemId)).Select(g =>
        {
            var t = g.First().Tool;
            double perHour = g.Sum(x => x.PerHour);
            return new ItemRateDto(lk.Ref("Item", t.ItemId), perHour, g.Count() == 1 ? t.PerEvent : 1, 1, Lasts(t, perHour));
        }).ToList();
        return r with { Costs = [.. r.Costs, .. extra] };
    }

    /// <summary>
    /// Food eaten per hour for a damage rate: every HP lost is healed by auto-eat, HealPerFood per food,
    /// and a meal is free with the food preservation chance. The column is named after the food.
    /// </summary>
    private (CalcColumnDto Column, Func<double, double?> PerHour) FoodRate(ModifierSet mods, string entity, string? foodId)
    {
        if (foodId is null || lk.Data.Get("Item", foodId) is not { } food) return (Col("food", "Food / h", "number"), _ => null);
        var (heal, _, pres) = SurvivalInfo.FoodStats(mods, entity, food);
        return (Col("food", $"{food.DisplayName} / h", "number", true), dmg => heal > 0 ? dmg / heal * (1 - pres) : null);
    }

    private static string HoursText(double h) =>
        double.IsInfinity(h) ? "forever" : h < 1 ? $"{Math.Max(1, Math.Round(h * 60))} min" : h < 48 ? $"{h:0.#} h" : $"{h / 24:0.#} d";

    private static CalcColumnDto Col(string key, string label, string format, bool sortable = false, bool primary = false) =>
        new(key, label, format, sortable, primary);

    private static IReadOnlyList<CalcColumnDto> CraftCols(bool steps) =>
    [
        Col("interval", "Action every", "seconds"),
        .. steps ? new[] { Col("steps", "Actions / craft", "number") } : [],
        Col("kept", "Ingredients kept", "percent"), Col("doubling", "Doubling", "percent"),
        Col("crafts", "Crafts / h", "number", true), Col("xp", "XP / h", "number", true, true),
        Col("lasts", "Bank lasts", "hours", true),
    ];

    /// <summary>Craft columns with the products' sale value instead of banked products (Sacrificial Anvil).</summary>
    private static IReadOnlyList<CalcColumnDto> AnvilCols() =>
    [
        Col("interval", "Action every", "seconds"), Col("steps", "Actions / craft", "number"),
        Col("kept", "Ingredients kept", "percent"), Col("doubling", "Doubling", "percent"),
        Col("crafts", "Crafts / h", "number", true), Col("xp", "XP / h", "number", true, true),
        Col("gp", "GP / h", "number", true), Col("lasts", "Bank lasts", "hours", true),
    ];

    /// <summary>Craft columns plus the chance a craft becomes an offering (Astral Offerings).</summary>
    private static IReadOnlyList<CalcColumnDto> OfferingCols() =>
    [
        Col("interval", "Action every", "seconds"), Col("steps", "Actions / craft", "number"),
        Col("kept", "Ingredients kept", "percent"), Col("doubling", "Doubling", "percent"),
        Col("offer", "Offering chance", "percent", true),
        Col("crafts", "Crafts / h", "number", true), Col("xp", "XP / h", "number", true, true),
        Col("lasts", "Bank lasts", "hours", true),
    ];

    private CalcRowDto CraftRow(string type, CraftResult r, PlayerState? state) => Row(r.RecipeId, r.Name, r.Icon, r.Category, r.LevelRequired,
        Req(type, r.RecipeId), Unlocked(state, type, r.RecipeId, r.Unlocked),
        V(("interval", r.IntervalMs), ("steps", r.IntervalsPerCraft), ("kept", r.PreservationChance), ("doubling", r.DoublingChance),
            ("crafts", r.CraftsPerHour), ("xp", r.XpPerHour), ("success", r.SuccessChance), ("gp", r.CurrencyPerHour), ("offer", r.RewardModeChance > 0 ? r.RewardModeChance : null), ("lasts", BankLasts(r.Ingredients))),
        [.. Items(r.Products), .. (r.CurrencyId is null ? [] : new[] { Currency(r.CurrencyId, r.CurrencyPerHour, "per action") })],
        Costs(r.Ingredients), r.Breakdown);

    private static CalcRowDto Row(string id, string name, string? icon, string? group, int level, string? req, bool unlocked,
        IReadOnlyDictionary<string, double?> values, IReadOnlyList<ItemRateDto> items, IReadOnlyList<ItemRateDto> costs, IEnumerable<StatBreakdown> breakdown,
        string? detail = null, string? risk = null, IReadOnlyList<ObjectRefDto>? tags = null, IReadOnlyList<ProgressRateDto>? progress = null) =>
        new(id, name, icon, group, level, req, unlocked, values, items, costs, Stats(breakdown), detail, risk, tags, progress);

    private static string? RiskName(HitRisk r) => r switch
    {
        HitRisk.Safe => "safe", HitRisk.Careful => "careful", HitRisk.Deadly => "deadly", _ => null,
    };

    /// <summary>Hitpoints and this skill's auto-eat food from the save (none without a save).</summary>
    private static SurvivalInfo Survival(ModifierSet mods, PlayerState? state, string entity, string? foodId) =>
        SurvivalInfo.For(mods, entity, state?.Level("MelvorBase:Hitpoints") ?? 10, foodId);

    /// <summary>
    /// The skill's food: the one selected in game (default), "none", or any food whose bonuses apply to
    /// this skill. Its bonuses are added to the modifiers, and it is the auto-eat food. As in game, a
    /// food with none left in the bank gives no bonus and can't be eaten (a food picked here is assumed stocked).
    /// </summary>
    private (ModifierSet Mods, string? FoodId) ApplyFood(string entity, ModifierSet mods, IReadOnlyDictionary<string, string?> options, List<CalcOptionDto> opts)
    {
        var bank = save?.Current is null ? null : save.Bank;
        string? saved = save?.Current?.ReadSelectedFood(entity);
        var foods = SkillFood.ForSkill(lk.Data, entity);
        string? opt = options.GetValueOrDefault("food");
        if (opt is not null && opt != "none" && foods.All(f => f.Id != opt)) opt = null;
        string? foodId = opt == "none" ? null : opt ?? saved;
        // Any food at all, also one without a bonus here (the queue's food check): only asked for from the inside.
        if (options.GetValueOrDefault("eat") is { } eat) foodId = opt = eat;

        string Label(GameObject f)
        {
            string effect = SkillFood.Bonuses(f) is { } b && b.TryGetProperty("Modifiers", out var m)
                ? string.Join(", ", lk.Effects.Bonuses(m).Select(l => l.Text)) : "";
            return $"{f.DisplayName}{(effect.Length > 0 ? $": {effect}" : "")}{(bank is not null ? $" ({bank.GetValueOrDefault(f.Id):N0} in bank)" : "")}";
        }
        string savedName = saved is null ? "none" : lk.Data.Get("Item", saved) is { } sf
            ? $"{sf.DisplayName}{(SkillFood.AffectsSkill(sf, entity) ? "" : " (no bonus here)")}" : saved;
        opts.Add(new CalcOptionDto("food", "Food",
            [Choice("none", "No food"), .. foods.Select(f => new ObjectRefDto(f.Id, "Item", Label(f), lk.Ref("Item", f.Id).Icon))],
            opt, $"As in game: {savedName}"));

        // The in-game food only works while the bank has some; a food picked here is a what-if.
        if (opt is null && foodId is not null && bank is not null && bank.GetValueOrDefault(foodId) <= 0) foodId = null;
        return (SkillFood.With(mods, foodId is null ? null : lk.Data.Get("Item", foodId), entity), foodId);
    }

    private static string Plural(string name) => name.EndsWith('s') ? name : name.EndsWith("Box") ? name + "es" : name + "s";
}
