using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record SimSkillDto(string Key, string Name, string Icon, int Level);

/// <summary>An item to choose, with how many the bank holds (null without a save).</summary>
public sealed record SimChoiceDto(ObjectRefDto Item, long? Owned);

/// <summary>An action to simulate. Hunting: the traps that fit, the preferred bait, whether trapless is possible.</summary>
public sealed record SimActionDto(string Id, string Name, string? Icon, string? Group, int LevelRequired, bool Unlocked,
    IReadOnlyList<SimChoiceDto>? Traps = null, ObjectRefDto? Bait = null, bool Trapless = false, string? DefaultTrap = null,
    IReadOnlyList<SlayerTaskDto>? SlayerTasks = null);

/// <summary>A toolbelt slot of the skill (game grid position): the save's item and every item that fits.</summary>
/// <summary>A toolbelt slot. Locked: what the save still needs to unlock it (a shop purchase…); null when open or no save.</summary>
public sealed record SimSlotDto(string Id, string Name, int X, int Y, ObjectRefDto? Current, IReadOnlyList<SimChoiceDto> Choices, int? Quantity = null,
    string? Locked = null);

/// <summary>A food: healing, how many you own, and its bonus in this skill (null: none).</summary>
public sealed record SimFoodDto(ObjectRefDto Item, int Healing, long Owned, string? Bonus);

public sealed record SimSetupDto(string Skill, string Name, string Icon, int Level, double Xp, bool TakesDamage,
    IReadOnlyList<SimActionDto> Actions, IReadOnlyList<SimSlotDto> Toolbelt, ObjectRefDto? SavedFood, IReadOnlyList<SimFoodDto> Foods);

/// <summary>A rare thing an action can give: expected per hour (calculator) and how many times the save has seen it.</summary>
public sealed record SimTargetDto(string Id, string Name, string? Icon, string Kind, double? PerHour, double? Found, int? InRun = null);

public sealed record SimRequest(
    string Action, Dictionary<string, string?>? Toolbelt, string? Food, long? FoodCount, string? Trap, bool Trapless, bool Bait,
    bool Unlimited, string StopKind, double StopValue, string? StopTarget, int? Seed, CombatRequest? Combat = null);

/// <summary>
/// One gained or spent thing. <paramref name="RanOutAt"/>: the hour the run used the last one (consumables that ran
/// out); <paramref name="PerHour"/> is then over the hours it lasted, not the whole run.
/// </summary>
public sealed record SimAmountDto(ObjectRefDto Item, double Total, double PerHour, double? Expected, double? RanOutAt = null)
{
    /// <summary>A spent row: per hour over the time it lasted when it ran out.</summary>
    public static SimAmountDto Spent(ObjectRefDto item, double total, double runHours, double? expected, IReadOnlyDictionary<string, double>? ranOut)
    {
        double? at = ranOut is not null && ranOut.TryGetValue(item.Id, out var t) ? t : null;
        double over = Math.Max(at is { } a && a < runHours ? a : runHours, 1e-9);
        return new SimAmountDto(item, total, total / over, expected, at);
    }
}

public sealed record SimCounterDto(string Name, double Total, double PerHour);

public sealed record SimLogDto(double Hours, string Kind, string Text, ObjectRefDto? Ref);

public sealed record SimResultDto(
    double Hours, long Actions, double XpGained, double XpPerHour, double? ExpectedXpPerHour, int StartLevel, int EndLevel,
    string StopReason, bool HitCap, double WallMs,
    IReadOnlyList<SimAmountDto> Gained, IReadOnlyList<SimAmountDto> Spent, IReadOnlyList<SimCounterDto> Counters,
    IReadOnlyList<SimLogDto> Log, IReadOnlyList<SimTargetDto> Targets, SurvivalDto? Survival, ObjectRefDto? Food, long? FoodAtStart);

/// <summary>
/// Per-tick simulators (Thieving, Hunting, Combat) fed by the save and a loadout chosen in the UI. Astrology has no
/// simulator (removed; see git tag archive/astrology-sim) but keeps its rare-things list for Live &amp; Stats → Astrology.
/// </summary>
internal sealed partial class SimView(Lookups lk, SaveWatcher? save, CombatView combat, EnemyView enemies)
{
    private static readonly (string Key, string Entity)[] SimSkills =
        [("thieving", Thieving.Entity), ("hunting", Hunting.Entity), ("astrology", Melvor.Calc.Astrology.Entity), ("combat", CombatFight.Entity)];

    private GameData Data => lk.Data;
    private PlayerState? State => Unlocks?.Current?.State ?? (save?.Current is { } s ? new PlayerState(s, lk.Data) : null);

    /// <summary>Quest-aware unlocks (set by the host), for "If I farm a bit".</summary>
    public Unlocks? Unlocks { get; set; }
    private IReadOnlyDictionary<string, long>? Bank => save?.Current is null ? null : save.Bank;

    public IReadOnlyList<SimSkillDto> List()
    {
        var state = State;
        // Combat has its own screen (Combat simulator); astrology only serves its rare-things list.
        return SimSkills.Where(s => s.Key is not ("combat" or "astrology"))
            .Select(s => new SimSkillDto(s.Key, Skills.Name(s.Entity), Skills.Icon(s.Entity), state?.Level(s.Entity) ?? 99)).ToList();
    }

    private static string? EntityOf(string key) => SimSkills.FirstOrDefault(s => s.Key == key).Entity;

    private ObjectRefDto Item(string id) => lk.Ref("Item", id);

    public SimSetupDto? Setup(string key)
    {
        if (key == "combat") return CombatSetup();
        if (key == "astrology" || EntityOf(key) is not { } entity) return null;
        var state = State;
        var bank = Bank;
        int level = state?.Level(entity) ?? 99;
        var actions = new List<SimActionDto>();
        switch (key)
        {
            case "thieving":
                foreach (var r in ActionCtx.Recipes(Data, lk.Skills, "ThievingRecipe", entity))
                {
                    string? cat = ActionCtx.Str(r.Json, "Category");
                    int lvl = ActionCtx.LevelRequired(r, entity);
                    actions.Add(new SimActionDto(r.Id, r.DisplayName ?? r.Id, r.Icon, cat is null ? null : Data.Get("ThievingLocation", cat)?.DisplayName,
                        lvl, level >= lvl && Met(state, r)));
                }
                break;
            case "hunting":
                foreach (var a in Data.OfType("HuntingAnimal"))
                {
                    var j = a.Json;
                    var traps = Hunting.TrapsOfType(Data, ActionCtx.Str(j, "TrapType"));
                    int lvl = ActionCtx.LevelRequired(a, entity);
                    string? loc = ActionCtx.Str(j, "Location");
                    actions.Add(new SimActionDto(a.Id, a.DisplayName ?? a.Id, a.Icon, loc is null ? null : Data.Get("HuntingLocation", loc)?.DisplayName,
                        lvl, level >= lvl && Met(state, a),
                        traps.Select(t => new SimChoiceDto(Item(t.Id), bank?.GetValueOrDefault(t.Id))).ToList(),
                        ActionCtx.Str(j, "PreferredBait") is { } b ? Item(b) : null,
                        j.TryGetProperty("EnableTrapless", out var et) && et.ValueKind == JsonValueKind.True
                            && (State is not { } now || !j.TryGetProperty("TraplessRequirements", out var tr) || now.AllMet(tr) != false),
                        Hunting.BestOwned(traps, bank)?.Id));
                }
                break;
        }

        var slots = ToolbeltSlotDtos(entity);
        var foods = new List<SimFoodDto>();
        if (key == "thieving") foods = FoodChoices(entity);
        string? savedFood = save?.Current?.ReadSelectedFood(entity);
        return new SimSetupDto(key, Skills.Name(entity), Skills.Icon(entity), level, state?.Xp.GetValueOrDefault(entity) ?? ExperienceTable.XpForLevel(99),
            key == "thieving", actions, slots, savedFood is null ? null : Item(savedFood), foods);
    }

    /// <summary>The skill's toolbelt slots (EntityConfig.ToolbeltSlots) and every item whose FitsInSlot is the slot's type.</summary>
    internal List<SimSlotDto> ToolbeltSlotDtos(string entity)
    {
        var bank = Bank;
        var saved = save?.Current?.ReadToolbelts().GetValueOrDefault(entity);
        var state = State;
        var slots = new List<SimSlotDto>();
        foreach (var (slotId, slot) in ToolbeltSlots(entity))
        {
            string? fits = ActionCtx.Str(slot.Json, "FitsType");
            var choices = Data.OfType("Item").Where(i => ToolbeltCap(i) is { } tb && ActionCtx.Str(tb, "FitsInSlot") == fits)
                .Select(i => new SimChoiceDto(Item(i.Id), bank?.GetValueOrDefault(i.Id))).ToList();
            var equipped = saved is not null && saved.TryGetValue(slotId, out var cur) ? cur : default;
            var current = equipped.Item is null ? null : Item(equipped.Item);
            var grid = slot.Json.TryGetProperty("GridPosition", out var gp) && gp.ValueKind == JsonValueKind.Object ? gp : default;
            int x = grid.ValueKind == JsonValueKind.Object ? (int)ActionCtx.Num(grid, "X") : 0, y = grid.ValueKind == JsonValueKind.Object ? (int)ActionCtx.Num(grid, "Y") : slots.Count;
            slots.Add(new SimSlotDto(slotId, slot.DisplayName ?? slotId, x, y, current, choices, equipped.Item is null ? null : equipped.Quantity,
                lk.SlotLocked(slot, state)));
        }
        return slots;
    }

    /// <summary>Every food (any heals with auto-eat); the ones with a bonus in this skill first.</summary>
    private List<SimFoodDto> FoodChoices(string entity)
    {
        var bank = Bank;
        var foods = new List<SimFoodDto>();
        {
            var mods = PlayerModifiers.Build(Data, save?.Current);
            foreach (var f in Data.OfType("Item").Where(i => SkillFood.Bonuses(i) is not null || FoodCap(i) is not null))
            {
                if (FoodCap(f) is null) continue;
                var (heal, _, _) = SurvivalInfo.FoodStats(mods, entity, f);
                string? bonus = SkillFood.AffectsSkill(f, entity) && SkillFood.Bonuses(f) is { } b && b.TryGetProperty("Modifiers", out var m)
                    ? string.Join(", ", lk.Effects.Bonuses(m).Select(l => l.Text)) : null;
                foods.Add(new SimFoodDto(Item(f.Id), heal, bank?.GetValueOrDefault(f.Id) ?? 0, bonus));
            }
            foods = foods.OrderByDescending(f => f.Bonus is not null).ThenByDescending(f => f.Owned > 0).ThenByDescending(f => f.Healing).ToList();
        }
        return foods;
    }

    private static bool Met(PlayerState? state, GameObject o)
    {
        if (state is null) return true;
        foreach (var k in new[] { "Requirements", "AccessRequirements", "SecondaryRequirements" })
            if (o.Json.TryGetProperty(k, out var r) && state.AllMet(r) == false) return false;
        if (o.Json.TryGetProperty("DisplayRequirements", out var d) && d.ValueKind == JsonValueKind.Array && state.AllMet(d) != true) return false;
        return true;
    }

    internal IEnumerable<(string Id, GameObject Slot)> ToolbeltSlots(string entity)
    {
        if (Data.Get(GameData.EntityConfigType, entity) is not { } cfg || !cfg.Json.TryGetProperty("ToolbeltSlots", out var ts)) yield break;
        foreach (var s in ts.EnumerateArray())
            if (ActionCtx.Str(s, "Id") is { } id && Data.Get("ToolbeltSlot", id) is { } slot) yield return (id, slot);
    }

    private static JsonElement? ToolbeltCap(GameObject i) =>
        i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Toolbelt", out var t) ? t : null;

    private static JsonElement? FoodCap(GameObject i) =>
        i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Food", out var f) ? f : null;

    /// <summary>The player's modifiers with the loadout's toolbelt and food.</summary>
    private (ModifierSet Mods, PlayerState? State) Loadout(string entity, SimRequest req, string? foodId)
    {
        var over = req.Toolbelt is null ? null
            : new Dictionary<string, IReadOnlyDictionary<string, string?>> { [entity] = req.Toolbelt.ToDictionary(kv => kv.Key, kv => string.IsNullOrEmpty(kv.Value) ? null : kv.Value) };
        var mods = PlayerModifiers.Build(Data, save?.Current, over);
        return (SkillFood.With(mods, foodId is null ? null : Data.Get("Item", foodId), entity), State);
    }

    /// <summary>
    /// Consumable tools of the loadout for this action. Quantity: the save's toolbelt count for an
    /// unchanged slot, else the bank's count; a tool you don't own (a what-if) or unlimited supplies: plenty.
    /// </summary>
    private IReadOnlyList<ToolUse> Tools(string entity, SimRequest req, ModifierSet mods, GameObject action)
    {
        var saved = save?.Current?.ReadToolbelts().GetValueOrDefault(entity) ?? new Dictionary<string, (string Item, int Quantity)>();
        var slots = new Dictionary<string, (string Item, int Quantity)>(saved, StringComparer.Ordinal);
        foreach (var (slot, item) in req.Toolbelt ?? [])
            if (string.IsNullOrEmpty(item)) slots.Remove(slot);
            else slots[slot] = (item, saved.TryGetValue(slot, out var had) && had.Item == item ? had.Quantity : (int)Math.Min(int.MaxValue, Bank?.GetValueOrDefault(item) ?? 0));
        const long Plenty = long.MaxValue / 4;
        return ToolbeltUse.For(Data, mods, entity, slots, action)
            .Select(t => t with { Quantity = req.Unlimited || t.Quantity <= 0 ? Plenty : t.Quantity }).ToList();
    }

    // ---------- Rare targets and history ----------

    /// <summary>Rare things of an action with the calculator's rates for the save as it is (no loadout changes).</summary>
    public IReadOnlyList<SimTargetDto> Targets(string key, string actionId)
    {
        if (key == "combat") return CombatTargets(actionId, null);
        if (EntityOf(key) is not { } entity) return [];
        var state = State;
        var mods = PlayerModifiers.Build(Data, save?.Current);
        string? food = save?.Current?.ReadSelectedFood(entity);
        if (food is not null && (Bank is null || Bank.GetValueOrDefault(food) > 0)) mods = SkillFood.With(mods, Data.Get("Item", food), entity);
        int level = state?.Level(entity) ?? 99;
        var rates = Expected(key, actionId, mods, state, level, HuntingSetup.Default).Rates;
        return Targets(key, actionId, rates);
    }

    /// <summary>Calculator rates per hour of everything an action gives (items, currencies, species, astrology events) and its XP per hour.</summary>
    private (Dictionary<string, double> Rates, double? XpPerHour) Expected(string key, string actionId, ModifierSet mods, PlayerState? state, int level, HuntingSetup hs)
    {
        var rates = new Dictionary<string, double>(StringComparer.Ordinal);
        switch (key)
        {
            case "thieving" when Data.Get("ThievingRecipe", actionId) is { } recipe:
            {
                var calc = Thieving.Calculate(Data, recipe, mods, level, RecipeRequirements.OtherThanLevel(state));
                foreach (var i in calc.Items) rates[i.ItemId] = rates.GetValueOrDefault(i.ItemId) + i.PerHour;
                if (calc.CurrencyId is { } cur) rates[cur] = calc.CurrencyPerHour;
                return (rates, calc.XpPerHour);
            }
            case "hunting" when Data.Get("HuntingAnimal", actionId) is { } animal:
            {
                var journal = save?.Current?.ReadHuntingJournal() ?? new Dictionary<string, (bool, double)>();
                var calc = Hunting.Calculate(Data, animal, mods, level, state, journal, Bank, hs);
                foreach (var i in calc.Items) rates[i.ItemId] = rates.GetValueOrDefault(i.ItemId) + i.PerHour;
                var st = calc.Stats!;
                double total = Math.Max(1e-9, st.Species.Sum(x => x.Weight));
                foreach (var (sid, w) in st.Species) rates[sid] = calc.CatchesPerHour * st.RareSpeciesChance * w / total;
                return (rates, calc.XpPerHour);
            }
            case "astrology" when Data.Get("AstrologyConstellation", actionId) is { } con:
            {
                var calc = Melvor.Calc.Astrology.Calculate(Data, con, mods, level, state, Melvor.Calc.Astrology.GlobalEvents(Data));
                foreach (var i in calc.Items) rates[i.ItemId] = rates.GetValueOrDefault(i.ItemId) + i.PerHour;
                foreach (var (id, rate) in AstrologyEventRates(calc)) rates[id] = rates.GetValueOrDefault(id) + rate;
                return (rates, calc.XpPerHour);
            }
        }
        return (rates, null);
    }

    private IReadOnlyList<SimTargetDto> Targets(string key, string actionId, IReadOnlyDictionary<string, double>? perHour)
    {
        var state = State;
        double Found(string statistic, string id) => state?.Stats.Get(statistic, id) ?? 0;
        var list = new List<SimTargetDto>();
        switch (key)
        {
            case "thieving" when Data.Get("ThievingRecipe", actionId) is { } r:
                foreach (var (table, kind) in new[] { ("RareDropTable", "rare drop"), ("CompletionDropTable", "completion drop") })
                    if (r.Json.TryGetProperty(table, out var t) && t.ValueKind == JsonValueKind.Array)
                        foreach (var x in t.EnumerateArray())
                            if (ActionCtx.Str(x, "Item") is { } item && list.All(l => l.Id != item))
                            {
                                var it = Item(item);
                                list.Add(new SimTargetDto(item, it.Name, it.Icon, kind, perHour?.GetValueOrDefault(item), Found(StatisticsReader.ItemFound, item)));
                            }
                list.Add(new SimTargetDto("death", "Death", null, "death", null, null));
                break;
            case "hunting" when Data.Get("HuntingAnimal", actionId) is { } a:
                if (a.Json.TryGetProperty("RareSpecies", out var rs) && rs.ValueKind == JsonValueKind.Array)
                    foreach (var w in rs.EnumerateArray())
                        if (ActionCtx.Str(w, "Species") is { } sid && Data.Get("HuntingAnimalSpecies", sid) is { } sp)
                        {
                            list.Add(new SimTargetDto(sid, sp.DisplayName ?? sid, sp.Icon, "rare species", perHour?.GetValueOrDefault(sid),
                                Found("MelvorBase:HuntingAnimalSpeciesTrapped", sid)));
                            if (sp.Json.TryGetProperty("ExtraProducts", out var ex))
                                foreach (var e in ex.EnumerateArray())
                                    if (ActionCtx.Str(e, "Item") is { } item && list.All(l => l.Id != item))
                                    {
                                        var it = Item(item);
                                        bool coll = e.TryGetProperty("IsCollectable", out var ic) && ic.ValueKind == JsonValueKind.True;
                                        list.Add(new SimTargetDto(item, it.Name, it.Icon, coll ? $"collectable ({sp.DisplayName})" : $"extra ({sp.DisplayName})",
                                            perHour?.GetValueOrDefault(item), Found(StatisticsReader.ItemFound, item)));
                                    }
                        }
                break;
            case "astrology" when Data.Get("AstrologyConstellation", actionId) is { } c:
            {
                var ids = Melvor.Calc.Astrology.GlobalEvents(Data)
                    .Concat(c.Json.TryGetProperty("Events", out var ev) ? ev.EnumerateArray().Select(x => x.GetString()).OfType<string>() : []);
                void AddEvent(string id, int depth)
                {
                    var e = Data.Get("AstrologyItemEvent", id) ?? Data.Get("AstrologyTableEvent", id) ?? Data.Get("AstrologyObservationEvent", id)
                        ?? Data.Get("AstrologyBonusesEvent", id);
                    if (e is null || depth > 8) return;
                    if (e.Type == "AstrologyTableEvent")
                    {
                        if (e.Json.TryGetProperty("Events", out var inner))
                            foreach (var x in inner.EnumerateArray()) if (ActionCtx.Str(x, "Event") is { } iid) AddEvent(iid, depth + 1);
                        return;
                    }
                    if (id.Contains("NothingObservation", StringComparison.Ordinal) || list.Any(l => l.Id == id)) return;
                    string kind = e.Type switch
                    {
                        "AstrologyItemEvent" => "sighting", "AstrologyBonusesEvent" => "rare event",
                        _ => e.Json.TryGetProperty("Requirements", out var rq) && rq.ValueKind == JsonValueKind.Array && rq.GetArrayLength() > 0 ? "quest observation" : "observation",
                    };
                    string name = e.Type == "AstrologyObservationEvent" ? ShortText(ActionCtx.Str(e.Json, "Observation") ?? e.DisplayName ?? id) : e.DisplayName ?? id;
                    list.Add(new SimTargetDto(id, name, null, kind, perHour?.GetValueOrDefault(id), Found("MelvorBase:AstrologyTimesEventObserved", id)));
                }
                foreach (var id in ids) AddEvent(id, 0);
                break;
            }
        }
        // The skill's aurora (timed rare event), rolled every minute of skilling.
        if (EntityOf(key) is { } ent && Data.Get(GameData.EntityConfigType, ent) is { } cfg && cfg.Json.TryGetProperty("GlobalTimedEvents", out var ge))
            foreach (var id in ge.EnumerateArray().Select(x => ActionCtx.Str(x, "Id")).OfType<string>())
                if (Data.Get("RareBonusesEvent", id) is { } ev)
                {
                    var mods = PlayerModifiers.Build(Data, save?.Current);
                    bool met = Auroras.RequirementsMet(Data, ev, mods.Guild, state);
                    list.Add(new SimTargetDto(id, ev.DisplayName ?? id, ev.Icon, met ? "aurora (60 s rolls)" : "aurora (needs Skilled Astrologer)",
                        met ? 60 * ActionCtx.Num(ev.Json, "Chance") : null, null));
                }
        return list;
    }

    private static string ShortText(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\[[^\]]*\]", "");
        return s.Length > 90 ? s[..87] + "…" : s;
    }

    // ---------- Run ----------

    public SimResultDto? Run(string key, SimRequest req)
    {
        if (key == "combat") return RunCombat(req);
        if (key == "astrology" || EntityOf(key) is not { } entity) return null;
        if (req.StopKind == "event" && (req.StopTarget is null || Targets(key, req.Action).FirstOrDefault(t => t.Id == req.StopTarget) is not { PerHour: > 0 } && req.StopTarget != "death"))
            throw new InvalidOperationException("That can't happen with this action (no chance of it here), so the simulation would never stop.");
        var clock = Stopwatch.StartNew();
        var bank = Bank;
        var stop = new SimStop(req.StopKind switch { "level" => StopKind.Level, "supplies" => StopKind.Supplies, "event" => StopKind.Event, _ => StopKind.Hours },
            Math.Max(0, req.StopValue), req.StopTarget);
        string? savedFood = save?.Current?.ReadSelectedFood(entity);
        string? foodId = req.Food switch { null or "" => savedFood, "none" => null, var f => f };
        var (mods, state) = Loadout(entity, req, foodId);
        double xp = state?.Xp.GetValueOrDefault(entity) ?? ExperienceTable.XpForLevel(99);
        int level = ExperienceTable.LevelFromXp(xp);
        string Name(string id) => Data.Get("Item", id)?.DisplayName ?? Skills.Name(id);

        SimResult result;
        Dictionary<string, double> expected = new(StringComparer.Ordinal);
        double? expectedXp = null;
        SurvivalInfo? survival = null;
        long? foodAtStart = null;
        switch (key)
        {
            case "thieving":
            {
                if (Data.Get("ThievingRecipe", req.Action) is not { } recipe) return null;
                var (aurora, auroraMods) = AuroraFor(entity, mods, state);
                var cache = new Dictionary<(int, bool), ThievingStats>();
                var otherReqs = RecipeRequirements.OtherThanLevel(state);
                ThievingStats At(int l, bool au) => cache.TryGetValue((l, au), out var s) ? s : cache[(l, au)] = Thieving.Calculate(Data, recipe, au ? auroraMods : mods, l, otherReqs).Stats!;
                (expected, expectedXp) = Expected(key, req.Action, mods, state, level, HuntingSetup.Default);
                survival = SurvivalInfo.For(mods, entity, state?.Level("MelvorBase:Hitpoints") ?? 10, foodId);
                SimFood? food = null;
                if (foodId is not null && Data.Get("Item", foodId) is { } fo && FoodCap(fo) is not null)
                {
                    long count = req.Unlimited ? long.MaxValue / 4 : req.FoodCount ?? bank?.GetValueOrDefault(foodId) ?? 0;
                    var (heal, limit, pres) = SurvivalInfo.FoodStats(mods, entity, fo);
                    food = new SimFood(foodId, count, heal, limit, pres);
                    foodAtStart = req.Unlimited ? null : count;
                }
                var toolbelt = PlayerModifiers.ApplyOverride(save?.Current?.ReadToolbelts() ?? new(), req.Toolbelt is null ? null
                        : new Dictionary<string, IReadOnlyDictionary<string, string?>> { [entity] = req.Toolbelt.ToDictionary(kv => kv.Key, kv => string.IsNullOrEmpty(kv.Value) ? null : kv.Value) })
                    .GetValueOrDefault(entity);
                var slots = ToolbeltSlots(entity).Select(s =>
                {
                    var eq = toolbelt is not null && toolbelt.TryGetValue(s.Id, out var e) ? e : default;
                    bool canQty = eq.Item is not null && Data.Get("Item", eq.Item) is { } it && ToolbeltCap(it) is { } tb
                        && tb.TryGetProperty("CanEquipQuantity", out var cq) && cq.ValueKind == JsonValueKind.True;
                    return new SimToolbeltSlot(s.Id, eq.Item, Math.Max(eq.Quantity, 1), canQty);
                }).ToList();
                var overrideNow = new Dictionary<string, string?>(req.Toolbelt ?? []);
                void Depleted(string slot)
                {
                    overrideNow[slot] = null;
                    mods = Loadout(entity, req with { Toolbelt = overrideNow }, foodId).Mods;
                    auroraMods = AuroraFor(entity, mods, state).WithBonuses;
                    cache.Clear();
                }
                result = new ThievingSim(recipe, At, xp, survival, food, slots, Name, stop, req.Seed).WithAurora(aurora)
                    .WithTools(Tools(entity, req, mods, recipe), Depleted, Name).Run();
                break;
            }
            case "hunting":
            {
                if (Data.Get("HuntingAnimal", req.Action) is not { } animal) return null;
                var journal = save?.Current?.ReadHuntingJournal() ?? new Dictionary<string, (bool, double)>();
                var entry = journal.TryGetValue(animal.Id, out var je) ? je : (false, 0.0);
                var trapType = ActionCtx.Str(animal.Json, "TrapType");
                var byType = new Dictionary<string, string>();
                if (req.Trap is { Length: > 0 } t && trapType is not null) byType[trapType] = t;
                var (aurora, auroraMods) = AuroraFor(entity, mods, state);
                var cache = new Dictionary<(int, int, bool, bool), HuntingStats>();
                HuntingStats At(int l, int jl, bool bait, bool au)
                {
                    if (cache.TryGetValue((l, jl, bait, au), out var s)) return s;
                    // Only the journal level matters for the stats.
                    var j2 = new Dictionary<string, (bool, double)>(journal) { [animal.Id] = (entry.Item1, MoreProgressReader.JournalXpFor(jl)) };
                    return cache[(l, jl, bait, au)] = Hunting.Calculate(Data, animal, au ? auroraMods : mods, l, state, j2, bank, new HuntingSetup(byType, req.Trapless, bait)).Stats!;
                }
                var hs = new HuntingSetup(byType, req.Trapless, req.Bait);
                (expected, expectedXp) = Expected(key, req.Action, mods, state, level, hs);
                var calc = Hunting.Calculate(Data, animal, mods, level, state, journal, bank, hs);
                var st = calc.Stats!;
                long Have(string? id) => id is null ? 0 : req.Unlimited ? long.MaxValue / 4 : bank?.GetValueOrDefault(id) ?? 0;
                result = new HuntingSim((l, jl, bait, au) => At(l, jl, bait && req.Bait, au), xp, entry.Item2, st.Trapless ? 0 : Have(st.TrapItem), req.Bait ? Have(st.BaitItem) : 0,
                    Name, sid =>
                    {
                        var sp = Data.Get("HuntingAnimalSpecies", sid);
                        var extras = sp is not null && sp.Json.TryGetProperty("ExtraProducts", out var ex)
                            ? ex.EnumerateArray().Select(e => (ActionCtx.Str(e, "Item") ?? "", (int)ActionCtx.Num(e, "Quantity"), ActionCtx.Num(e, "Chance"),
                                e.TryGetProperty("IsCollectable", out var ic) && ic.ValueKind == JsonValueKind.True)).ToList()
                            : new List<(string, int, double, bool)>();
                        return (sp?.DisplayName ?? sid, (IReadOnlyList<(string, int, double, bool)>)extras);
                    }, stop, req.Seed).WithAurora(aurora).WithTools(Tools(entity, req, mods, animal), slot =>
                    {
                        var overrideNow = new Dictionary<string, string?>(req.Toolbelt ?? []) { [slot] = null };
                        req = req with { Toolbelt = overrideNow };
                        mods = Loadout(entity, req, foodId).Mods;
                        auroraMods = AuroraFor(entity, mods, state).WithBonuses;
                        cache.Clear();
                    }, Name).Run();
                break;
            }
            default:
                return null;
        }

        double h = Math.Max(result.Hours, 1e-9);
        ObjectRefDto RefOf(string id) => Data.Get("Item", id) is not null ? Item(id) : Data.Get("Currency", id) is not null ? lk.Ref("Currency", id) : new ObjectRefDto(id, "Other", Skills.Name(id), null);
        var gained = result.Gained.Select(kv => new SimAmountDto(RefOf(kv.Key), kv.Value, kv.Value / h, expected.TryGetValue(kv.Key, out var e) ? e : null))
            .OrderByDescending(x => x.Item.Type == "Currency").ThenByDescending(x => x.Total).ToList();
        // Expected items that never dropped still show (0 so far).
        foreach (var (id, e) in expected)
            if (!result.Gained.ContainsKey(id) && Data.Get("Item", id) is not null && e > 0)
                gained.Add(new SimAmountDto(RefOf(id), 0, 0, e));
        var spent = result.Spent.Select(kv => SimAmountDto.Spent(RefOf(kv.Key), kv.Value, h, null, result.RanOut)).OrderByDescending(x => x.Total).ToList();
        var counters = result.Counters.Select(kv => new SimCounterDto(kv.Key, kv.Value, kv.Value / h)).ToList();
        var log = result.Log.Select(l => new SimLogDto(l.Hours, l.Kind, l.Text, Data.Get("Item", l.Id) is not null ? Item(l.Id) : null)).ToList();
        var targets = Targets(key, req.Action, expected).Select(t => t with { InRun = result.Occurrences.GetValueOrDefault(t.Id) }).ToList();
        return new SimResultDto(result.Hours, result.Actions, result.XpGained, result.XpGained / h, expectedXp, result.StartLevel, result.EndLevel,
            result.StopReason, result.HitCap, clock.Elapsed.TotalMilliseconds, gained, spent, counters, log,
            targets,
            survival is null ? null : new SurvivalDto(survival.MaxHp, survival.Threshold, survival.AutoEatHp, foodId is null ? null : Item(foodId)),
            foodId is null ? null : Item(foodId), foodAtStart);
    }

    /// <summary>
    /// The skill's timed rare event (EntityConfig.GlobalTimedEvents → RareBonusesEvent, e.g. Thieving
    /// Aurora) if its requirements are met, and the modifiers with its bonuses added.
    /// </summary>
    private (SimAurora? Aurora, ModifierSet WithBonuses) AuroraFor(string entity, ModifierSet mods, PlayerState? state)
    {
        if (Auroras.For(Data, entity) is not { } ev || !Auroras.RequirementsMet(Data, ev, mods.Guild, state)) return (null, mods);
        var with = new ModifierSet();
        with.AddEntries(mods);
        if (ev.Json.TryGetProperty("Bonuses", out var b)) with.Add(new ModifierSource("Aurora", ev.DisplayName ?? ev.Id), b);
        return (new SimAurora(ev.Id, ev.DisplayName ?? ev.Id, ActionCtx.Num(ev.Json, "Chance"), (int)ActionCtx.Num(ev.Json, "Charges")), with);
    }

    /// <summary>Per-hour rate of every leaf astrology event (table entries weighted), for the targets list.</summary>
    private Dictionary<string, double> AstrologyEventRates(AstrologyResult calc)
    {
        var rates = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(string id, double perHour, int depth)
        {
            if (depth > 8 || perHour <= 0) return;
            if (Data.Get("AstrologyTableEvent", id) is { } t && t.Json.TryGetProperty("Events", out var inner))
            {
                var list = inner.EnumerateArray().Select(x => (Id: ActionCtx.Str(x, "Event") ?? "", W: ActionCtx.Num(x, "Weight"))).ToList();
                double total = list.Sum(x => x.W);
                foreach (var (iid, w) in list) Add(iid, total > 0 ? perHour * w / total : 0, depth + 1);
                return;
            }
            rates[id] = rates.GetValueOrDefault(id) + perHour;
        }
        foreach (var e in calc.Stats!.Events.Where(e => e.RequirementsMet == true)) Add(e.Id, calc.StudiesPerHour * e.Chance, 0);
        return rates;
    }
}
