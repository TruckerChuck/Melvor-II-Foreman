using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Shapes Core data + save state into the item API models.</summary>
internal sealed class ItemView(Lookups lk, SaveWatcher? save)
{
    /// <summary>Calculator rates for the acquisition tree (set by the host; null: no Phase 2 numbers).</summary>
    public CalcView? Calc { get; set; }

    /// <summary>Quest-aware unlocks (set by the host): ways behind quests you can finish are marked, not dropped.</summary>
    public Unlocks? Unlocks { get; set; }

    private const string ItemType = "Item";
    private ItemFacets? _facets;

    /// <summary>Advanced-search attributes (game data only, cached).</summary>
    public ItemFacets Facets => _facets ??= new ItemFacets(lk);
    private GameData Data => lk.Data;
    private Lookups Lk => lk;
    private ReverseIndex Index => lk.Index;
    private Skills Skills => lk.Skills;

    public ObjectRefDto Ref(string type, string id) => lk.Ref(type, id);

    /// <summary>
    /// Edge source objects. Upgrades have no name of their own in the data: they show as
    /// "Upgrade to …" with the upgraded item's icon.
    /// </summary>
    public ObjectRefDto SourceRef(string sourceType, string sourceId)
    {
        var r = Ref(sourceType, sourceId);
        if (sourceType == "ItemUpgrade" && Data.Get("ItemUpgrade", sourceId) is { } up
            && up.Json.TryGetProperty("UpgradedItem", out var u) && u.GetString() is { } upgraded)
        {
            var item = Ref(ItemType, upgraded);
            r = r with { Name = $"Upgrade to {item.Name}", Icon = item.Icon };
        }
        return r;
    }

    /// <summary>What one action of the source consumes; opening an item consumes the item itself.</summary>
    private IReadOnlyList<InputDto>? Inputs(IndexEdge e)
    {
        var list = Index.InputsOf(e.SourceType, e.SourceId)
            .Where(i => i.TargetType is ItemType or "Currency")
            .Select(i => new InputDto(Ref(i.TargetType!, i.TargetId), i.Quantity ?? i.MinQuantity, CostName(i.Cost)))
            .ToList();
        if (e.SourceType == ItemType && e.Path.Contains("Openable", StringComparison.Ordinal))
            list.Insert(0, new InputDto(Ref(ItemType, e.SourceId), 1, CostName(CostKind.PerAction)));
        return list.Count == 0 ? null : list;
    }

    private string? Unavailable(IndexEdge e) => lk.Locations.UnavailableReason(e.SourceType, e.SourceId);

    /// <summary>Ctrl+click target for items; enemies/areas are opened by their own type in the UI.</summary>
    private string? Jump(IndexEdge e) => e.SourceType switch
    {
        ItemType => e.SourceId,
        "Enemy" or "Dungeon" or "CombatArea" => null,
        _ => Index.MainOutputOf(e.SourceType, e.SourceId),
    };

    private Dictionary<string, List<string>>? _sourceGroups;

    /// <summary>
    /// Item → acquisition groups (skill / Combat / Bank / Shop / Quests), from available sources only,
    /// ordered like the tree ranks ways (crafted first, then rewards, then drops).
    /// </summary>
    private IReadOnlyList<string> SourceGroups(string itemId)
    {
        _sourceGroups ??= Data.OfType(ItemType).ToDictionary(i => i.Id, i => Index.SourcesOf(i.Id)
            .Where(e => lk.Locations.UnavailableReason(e.SourceType, e.SourceId) is null)
            .OrderBy(e => e.Role)
            .Select(e => Skills.GroupOf(e.SourceType, e.SourceId)?.Name)
            .OfType<string>().Distinct().ToList());
        return _sourceGroups.TryGetValue(itemId, out var g) ? g : [];
    }

    private long? Owned(string id) => save?.Current is null ? null : save.Bank.GetValueOrDefault(id);

    private bool? Found(string id) => save?.Current is null ? null : save.Found.Contains(id);

    private (SaveFile? Save, HashSet<string> Pets)? _pets;

    /// <summary>Pets the save has unlocked, cached per save read.</summary>
    private HashSet<string> UnlockedPets()
    {
        var current = save?.Current;
        if (_pets is { } p && ReferenceEquals(p.Save, current)) return p.Pets;
        var pets = current?.ReadUnlockedPets() ?? new HashSet<string>(StringComparer.Ordinal);
        _pets = (current, pets);
        return pets;
    }

    public ObjectRefDto? GroupRef(string sourceType, string sourceId) =>
        Skills.GroupOf(sourceType, sourceId) is { } g ? new ObjectRefDto(g.Id, "Skill", g.Name, g.Icon) : null;

    public string? Requirement(string sourceType, string sourceId) =>
        Data.Get(sourceType, sourceId) is { } src ? Skills.DescribeRequirements(src) : null;

    private static List<string> Tags(GameObject item)
    {
        var list = new List<string>();
        if (item.Json.TryGetProperty("BankTags", out var tags) && tags.ValueKind == JsonValueKind.Array)
            foreach (var t in tags.EnumerateArray())
                if (t.TryGetProperty("BankTag", out var tag) && tag.GetString() is { } s && !list.Contains(Skills.Name(s)))
                    list.Add(Skills.Name(s));
        return list;
    }

    private static string Category(GameObject item) => Tags(item).FirstOrDefault() ?? "Other";

    /// <summary>Acquisition groups with item counts and icons, for the filter chips.</summary>
    public IReadOnlyList<TagDto> AllTags()
    {
        var icons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in Index.Edges.Where(e => e.TargetType == ItemType && e.Role.IsSource()))
            if (Skills.GroupOf(e.SourceType, e.SourceId) is { } g) icons.TryAdd(g.Name, g.Icon);
        return Data.OfType(ItemType).SelectMany(i => SourceGroups(i.Id)).GroupBy(t => t)
            .Select(g => new TagDto(g.Key, g.Key, icons.GetValueOrDefault(g.Key, $"Assets/Icons/{g.Key}.png"), g.Count()))
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    private PriceDto? SellsFor(GameObject item)
    {
        if (!item.Json.TryGetProperty("SellsFor", out var p) || p.ValueKind != JsonValueKind.Object) return null;
        if (!p.TryGetProperty("Currency", out var c) || c.GetString() is not { } cur) return null;
        double amount = p.TryGetProperty("Quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetDouble() : 0;
        return new PriceDto(Ref("Currency", cur), amount);
    }

    public static string CostName(CostKind c) => c switch
    {
        CostKind.OneTime => "oneTime",
        CostKind.Upkeep => "upkeep",
        CostKind.Automation => "automation",
        _ => "perAction",
    };

    public ItemSummaryDto Summary(GameObject i) =>
        new(i.Id, ItemType, i.DisplayName ?? Skills.Name(i.Id), i.Icon, Category(i), SellsFor(i), Owned(i.Id), Found(i.Id), Tags(i), SourceGroups(i.Id),
            Facets: Facets.Of(i));

    /// <summary>A pet as an Items-DB entry: its own "Pets" source group, obtained from the save.</summary>
    public ItemSummaryDto PetSummary(GameObject pet) =>
        new(pet.Id, "Pet", pet.DisplayName ?? Skills.Name(pet.Id), pet.Icon, "Pets",
            null, null, UnlockedPets().Contains(pet.Id), [], ["Pets"],
            pet.Json.TryGetProperty("Trigger", out var t) ? lk.Effects.TriggerDescription(t) : null);

    public IReadOnlyList<ItemSummaryDto> Items() =>
        Data.OfType(ItemType).Select(Summary).Concat(Data.OfType("Pet").Select(PetSummary)).ToList();

    public ItemDetailDto? Detail(string id, string? type = null)
    {
        // Pets and items share ids ("Ash" is both a pet and a log); the requested type disambiguates.
        if (type == "Pet") return PetDetail(id);
        var i = Data.Get(ItemType, id);
        if (i is null) return PetDetail(id);
        string? desc = i.Json.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        var target = Ref(ItemType, id);
        IndexEdgeDto Dto(IndexEdge e) => new(e.Role.ToString().ToLowerInvariant(), SourceRef(e.SourceType, e.SourceId), target,
            GroupRef(e.SourceType, e.SourceId),
            e.Quantity ?? e.MinQuantity,
            e.Quantity is null && e.MaxQuantity is { } max && max != e.MinQuantity ? max : null,
            e.Chance, Requirement(e.SourceType, e.SourceId), e.Role.IsSource() ? Inputs(e) : null, Unavailable(e),
            lk.LocationsOf(e.SourceType, e.SourceId), Jump(e));
        var s = Summary(i);
        return new ItemDetailDto(id, ItemType, s.Name, s.Icon, s.Category, s.SellsFor, s.Owned, s.Found, Lookups.PlainText(desc),
            Index.SourcesOf(id).Select(Dto).OrderBy(x => x.Unavailable is not null).ToList(),
            Index.UsesOf(id).Select(Dto).ToList(),
            Index.CycleGroupOf(id),
            Equipment(i),
            Toolbelt(i),
            Contents(id),
            Food: Food(i),
            Quests: lk.QuestNeeds.ByItem.Contains(id) ? lk.QuestNeeds.For(id, lk, save?.Current?.ReadQuests()) : null);
    }

    /// <summary>Food capability: base healing, combat healing per food with the save's bonuses, and its food bonuses.</summary>
    public FoodDto? Food(GameObject item)
    {
        if (!item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object
            || !caps.TryGetProperty("MelvorBase:Food", out var f) || f.ValueKind != JsonValueKind.Object)
            return null;
        double baseHeal = f.TryGetProperty("BaseHealing", out var bh) && bh.ValueKind == JsonValueKind.Number ? bh.GetDouble() : 0;
        string? where = null;
        IReadOnlyList<EffectLineDto> effects = [];
        if (f.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
        {
            if (b.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("Entity", out var e)
                && e.GetString() is { } entity)
                where = Skills.Name(entity);
            if (b.TryGetProperty("Modifiers", out var m) && m.ValueKind == JsonValueKind.Object) effects = lk.Lines(m);
        }
        int? healing = null;
        if (save?.Current is { } current)
            healing = SurvivalInfo.FoodStats(PlayerModifiers.Build(Data, current), "MelvorBase:Combat", item).HealPerFood;
        return new FoodDto(baseHeal, healing, where, effects);
    }

    /// <summary>A pet's detail: what it does (its bonuses) and how it is obtained (its trigger).</summary>
    private ItemDetailDto? PetDetail(string id)
    {
        var pet = Data.Get("Pet", id);
        if (pet is null) return null;
        bool obtained = UnlockedPets().Contains(pet.Id);
        string? desc = pet.Json.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        var effects = pet.Json.TryGetProperty("Bonuses", out var b) ? lk.Lines(b) : [];
        string? how = pet.Json.TryGetProperty("Trigger", out var t) ? lk.Effects.TriggerDescription(t) : null;
        var s = PetSummary(pet);
        return new ItemDetailDto(id, "Pet", s.Name, s.Icon, s.Category, null, null, obtained, Lookups.PlainText(desc),
            [], [], null, null, null, null, new PetInfoDto(how, effects));
    }

    /// <summary>
    /// What opening the item gives. ItemOpeningComponent: per opening, one roll on the weighted
    /// DropTable plus every AlwaysDrops entry (the index's chance is weight ÷ total).
    /// </summary>
    private IReadOnlyList<DropDto>? Contents(string id)
    {
        var list = Index.Outgoing(id)
            .Where(e => e.SourceType == ItemType && e.Role.IsSource() && e.Path.Contains("Openable", StringComparison.Ordinal))
            .Select(e => new DropDto(Ref(e.TargetType!, e.TargetId), e.Quantity ?? e.MinQuantity, e.Quantity is null ? e.MaxQuantity : null,
                e.Chance, e.Path.Contains("AlwaysDrops", StringComparison.Ordinal), e.TargetType == ItemType ? Found(e.TargetId) : null))
            .OrderByDescending(d => d.Fixed).ThenByDescending(d => d.Chance ?? 1).ToList();
        return list.Count == 0 ? null : list;
    }

    /// <summary>Equipment capability: slot, requirement to equip, stats, effects, special attacks.</summary>
    public EquipmentDto? Equipment(GameObject item)
    {
        if (!item.Json.TryGetProperty("Capabilities", out var caps) || !caps.TryGetProperty("MelvorBase:Equipment", out var eq))
            return null;
        string slot = eq.TryGetProperty("Type", out var t) && t.GetString() is { } st ? st : "";
        var occupies = eq.TryGetProperty("OccupiesSlots", out var os) && os.ValueKind == JsonValueKind.Array
            ? os.EnumerateArray().Select(x => x.GetString()!).Where(x => x is not null).ToList() : [];
        var stats = eq.TryGetProperty("Stats", out var sb) ? lk.Stats(sb) : [];
        var effects = eq.TryGetProperty("Bonuses", out var b) ? lk.Lines(b) : [];
        var attacks = eq.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array
            ? at.EnumerateArray().Select(a => Attack(a)).Where(a => a is not null).Select(a => a!).ToList() : [];
        string? ammo = eq.TryGetProperty("AmmoType", out var am) && am.GetString() is { } ammoId ? lk.NameOf(ammoId) : null;
        // Requirements to equip live on the capability itself.
        var reqHolder = new GameObject(item.Id, "EquipmentCapability", eq);
        return new EquipmentDto(slot, slot.Length > 0 ? lk.NameOf("EquipmentType", slot) : "", occupies.Select(o => lk.NameOf("EquipmentSlot", o)).ToList(),
            Skills.DescribeRequirements(reqHolder), stats, effects, attacks, ammo);
    }

    /// <summary>Toolbelt capability (skill gear, potions, combat utilities): slot, requirement, bonuses, consumption.</summary>
    public ToolbeltDto? Toolbelt(GameObject item)
    {
        if (!item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object
            || !caps.TryGetProperty("MelvorBase:Toolbelt", out var tb) || tb.ValueKind != JsonValueKind.Object)
            return null;
        string slot = tb.TryGetProperty("FitsInSlot", out var f) && f.GetString() is { } fs ? fs : "";
        var effects = tb.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object ? lk.Lines(b) : [];
        bool stackable = tb.TryGetProperty("CanEquipQuantity", out var cq) && cq.ValueKind == JsonValueKind.True;
        var usedUp = new List<string>();
        if (tb.TryGetProperty("ConsumesOn", out var co) && co.ValueKind == JsonValueKind.Array)
            foreach (var t in co.EnumerateArray())
                if (UsedUp(t) is { } line) usedUp.Add(line);
        var reqHolder = new GameObject(item.Id, "ToolbeltCapability", tb);
        return new ToolbeltDto(slot, slot.Length > 0 ? lk.NameOf(slot) : "", Skills.DescribeRequirements(reqHolder), effects, stackable, usedUp);
    }

    /// <summary>One ConsumesOn trigger → "10% chance per item gained (Herblore)".</summary>
    private string? UsedUp(JsonElement trigger)
    {
        if (!trigger.TryGetProperty("Type", out var tt) || tt.GetString() is not { } type) return null;
        var d = trigger.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        string name = type[(type.IndexOf(':') + 1)..];
        string evt = name switch
        {
            "CharacterTurnEnded" => "turn",
            "GainExperience" => "XP gain",
            "ArtisanPerformStep" => "recipe step",
            "ArtisanCreateRecipe" => "item made",
            "CharacterAttacked" => "attack",
            "CharacterFightStarted" => "fight",
            "CookRecipe" => "dish cooked",
            "AgilityObstacleAttempted" => "obstacle attempt",
            "MiningMineRock" => "rock mined",
            "FarmingRecipeGrown" => "crop grown",
            "FarmingRecipePlanted" => "crop planted",
            "FarmingRecipeHarvested" => "harvest",
            "ThievingActionPerformed" => "thieving action",
            "ActionGainItem" => "item gained",
            "ActionGainCurrency" => "currency gained",
            "WoodcuttingDamageTree" => "tree hit",
            "WoodcuttingCutTree" => "tree cut",
            "FiremakingBurnRecipe" => "log burned",
            "FishingFishRecipe" => "fish caught",
            "AstrologyConstellationStudied" => "constellation studied",
            "FoodEaten" => "food eaten",
            "RanchingAnimalFed" => "animal fed",
            "EnemyKilled" => "kill",
            _ => Skills.Humanize(name).ToLowerInvariant(),
        };
        var parts = new List<string>();
        if (d.ValueKind == JsonValueKind.Object)
        {
            if (d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("Entity", out var en) && en.GetString() is { } entity)
                parts.Add(Skills.Name(entity));
            foreach (var key in new[] { "Recipe", "RecipeType", "Category", "Subcategory", "Enemy", "Currency", "Item", "Obstacle", "Constellation", "Animal" })
                if (d.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } vid)
                    parts.Add(lk.NameOf(vid));
            if (d.TryGetProperty("MinRecipeSteps", out var ms) && ms.ValueKind == JsonValueKind.Number)
                parts.Add($"recipes with {ms.GetInt32()}+ steps");
            if ((d.TryGetProperty("SuccessfulActionOnly", out var so) && so.ValueKind == JsonValueKind.True)
                || (d.TryGetProperty("MustBeSuccessful", out var mb) && mb.ValueKind == JsonValueKind.True))
                parts.Add("successful only");
            if (d.TryGetProperty("FailedActionOnly", out var fo) && fo.ValueKind == JsonValueKind.True) parts.Add("failed only");
        }
        double chance = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Chance", out var ch) && ch.ValueKind == JsonValueKind.Number ? ch.GetDouble() : 1;
        string head = chance >= 1 ? $"1 per {evt}" : $"{chance * 100:0.##}% chance per {evt}";
        return parts.Count == 0 ? head : $"{head} ({string.Join(", ", parts)})";
    }

    /// <summary>{ "Attack": id, "Chance": p } → name, chance, hits and on-hit effects.</summary>
    public AttackDto? Attack(JsonElement entry)
    {
        if (!entry.TryGetProperty("Attack", out var idEl) || idEl.GetString() is not { } id) return null;
        double? chance = entry.TryGetProperty("Chance", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null;
        var attack = Data.Get("Attack", id);
        var lines = new List<EffectLineDto>();
        if (attack is not null)
        {
            if (attack.Json.TryGetProperty("Hits", out var hits) && hits.ValueKind == JsonValueKind.Array)
                foreach (var h in hits.EnumerateArray())
                {
                    int count = h.TryGetProperty("Count", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 1;
                    double pct = h.TryGetProperty("Damage", out var dmg) && dmg.ValueKind == JsonValueKind.Array && dmg.GetArrayLength() > 0
                        && dmg[0].TryGetProperty("Formula", out var f) && f.TryGetProperty("Data", out var fd)
                        && fd.TryGetProperty("Percent", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 1;
                    lines.Add(new($"{count} hit{(count == 1 ? "" : "s")} × {pct * 100:0.##}% damage", []));
                }
            foreach (var key in new[] { "PreHitEffects", "OnHitEffects" })
                if (attack.Json.TryGetProperty(key, out var effs) && effs.ValueKind == JsonValueKind.Array)
                    foreach (var e in effs.EnumerateArray())
                    {
                        var l = Lookups.Line(lk.Effects.CombatEffectLine(e));
                        lines.Add(l with { Text = (key == "PreHitEffects" ? "Before hitting: " : "On hit: ") + l.Text });
                    }
        }
        return new AttackDto(id, attack?.DisplayName ?? Skills.Name(id), chance, lines);
    }

    /// <summary>Acquisition tree for an item, using the synced bank unless <paramref name="useBank"/> is false.</summary>
    public TreeNodeDto? Tree(string id, double quantity, int alternatives, int depth, bool useBank, bool quests, bool automation, bool group,
        bool onlyAvailable = false)
    {
        if (Data.Get(ItemType, id) is null) return null;
        var calc = Calc;
        var unlocks = Unlocks;
        RateEntry? RateOf(IndexEdge e) => calc?.Rate(e.SourceType, e.SourceId);
        // Open / after quests count as available (after quests is tagged); locked is hidden by "Only what I can do".
        (bool? Available, bool Quest) AccessOf(IndexEdge e)
        {
            var rate = RateOf(e);
            return unlocks?.Source(e, rate) switch
            {
                Access.Open => (true, false),
                Access.AfterQuests => (true, true),
                Access.Locked => (false, false),
                _ => (rate?.Unlocked, false),
            };
        }
        var root = AcquisitionTree.Build(Index, id, quantity, new TreeOptions
        {
            MaxAlternatives = Math.Clamp(alternatives, 1, 12),
            MaxDepth = Math.Clamp(depth, 1, 12),
            // Bank shown on every node; the tree always asks for the full amount (no pruning).
            Owned = save?.Current is not null ? save.Bank : null,
            PruneOwned = false,
            IsUnavailable = (t, sid) => lk.Locations.UnavailableReason(t, sid) is not null,
            IncludeQuests = quests,
            IncludeAutomation = automation,
            GroupOf = group ? (t, sid) => Skills.GroupOf(t, sid)?.Id : null,
            Personal = calc is null ? null : e => (AccessOf(e).Available,
                RateOf(e) is { } r && r.Gives.GetValueOrDefault(e.TargetId) is var ph && ph > 0 ? ph : null),
            CostOf = calc is null ? null : e => RateOf(e) is { Unlocked: true } r ? r.CostOf(e.TargetId) : null,
            OnlyAvailable = onlyAvailable && calc is not null,
        });
        var personal = calc is null ? null : Personalize(root, RateOf, AccessOf);
        return ToDto(root, id, personal);
    }

    /// <summary>The last few passes (the Food tab asks for two per request: from scratch and from the bank).</summary>
    private readonly List<(SaveFile? Save, string Prefs, UnitWaySet Set)> _unitWays = [];

    /// <summary>
    /// The fastest way to make one unit (see <see cref="UnitHoursFromScratch"/>): the action (SourceType, SourceId) or
    /// recipe (Recipe: its kind and name) that gives it, its own hours for one unit (0 for recipes), and what one unit takes
    /// of each per-action input item.
    /// </summary>
    public sealed record UnitWay(string SourceType, string SourceId, PlanRecipe? Recipe, double OwnHours, IReadOnlyDictionary<string, double> Inputs)
    {
        /// <summary>This way as a source preference (<see cref="WayKey"/>).</summary>
        public string Key => WayKey(SourceType, SourceId);
    }

    /// <summary>A source preference naming one action or recipe: <c>way:&lt;SourceType&gt;|&lt;SourceId&gt;</c>.</summary>
    public static string WayKey(string sourceType, string sourceId) => $"way:{sourceType}|{sourceId}";

    /// <summary>A source preference: the item is taken as given, no time and no inputs (like the Planner's whitelist).</summary>
    public const string FreeSource = "free";

    /// <summary>
    /// A source preference: the item is never made or got, it comes from the bank (<see cref="BankWay"/>): no time of its
    /// own, so the ways that need it still run; the Food tab's From bank caps it at the bank's stock.
    /// </summary>
    public const string NoneSource = "none";

    /// <summary>Separates alternatives in one preference, tried in order: "group:Shop &gt; MelvorBase:Cooking".</summary>
    public const string SourceOr = " > ";

    /// <summary>The way of a <see cref="FreeSource"/> item.</summary>
    public static readonly UnitWay FreeWay = new("Free", "", null, 0, new Dictionary<string, double>());

    /// <summary>Source type and id of the way "the save's pastures" (<see cref="UnitWays"/>'s pastures).</summary>
    public const string PasturesWay = "Pastures";

    /// <summary>The way of a <see cref="NoneSource"/> item: from the bank.</summary>
    public static readonly UnitWay BankWay = new("Bank", "", null, 0, new Dictionary<string, double>());

    /// <summary>One available way to get an item: the way, its hours for one unit (own + inputs'), and its display group's id.</summary>
    public sealed record WayOption(UnitWay Way, double Hours, string GroupId);

    /// <summary>
    /// A from-scratch pass (<see cref="UnitWays"/>): hours and way per item, the items whose preferred source had no
    /// available way (they took the fastest instead), and every available way of an item with its hours under the pass.
    /// </summary>
    public sealed class UnitWaySet
    {
        private readonly Solver _solver;
        internal UnitWaySet(Solver solver, IReadOnlyDictionary<string, double?> hours)
        {
            _solver = solver;
            Hours = hours;
        }

        public IReadOnlyDictionary<string, double?> Hours { get; }
        public IReadOnlyDictionary<string, UnitWay> Ways => _solver.Ways;
        public IReadOnlySet<string> Fallbacks => _solver.Fallbacks;
        public IReadOnlyList<WayOption> Options(string itemId) => _solver.Options(itemId);
    }

    /// <summary>
    /// Hours to produce one unit of each item from scratch (no bank), following its fastest available
    /// way through the chain: own work (1 ÷ rate) plus each per-action ingredient's own hours. Mirrors
    /// the acquisition tree's fastest-path pass. Items in a cycle or with no unlocked rate are null.
    /// </summary>
    public IReadOnlyDictionary<string, double?> UnitHoursFromScratch() => UnitWays(EmptyPrefs).Hours;

    /// <summary>The way each item's <see cref="UnitHoursFromScratch"/> takes (items without hours have none).</summary>
    public IReadOnlyDictionary<string, UnitWay> UnitWaysFromScratch() => UnitWays(EmptyPrefs).Ways;

    private static readonly IReadOnlyDictionary<string, string> EmptyPrefs = new Dictionary<string, string>();

    /// <summary>
    /// The from-scratch pass with source preferences: item id → a display group's id (a skill, e.g. MelvorBase:Cooking,
    /// or group:Shop / group:Openables / group:Upgrades), one way (<see cref="WayKey"/>), <see cref="FreeSource"/> or <see cref="NoneSource"/>;
    /// several joined by <see cref="SourceOr"/> are tried in order. A preferred item takes its fastest way that matches
    /// the first source that has one; when none has, it takes its fastest way and is listed in Fallbacks.
    /// The last few passes are kept until the save changes.
    /// </summary>
    /// <param name="pastures">
    /// Ranching from the save's pastures (<see cref="RanchPastures.GivesPerHour"/>, item → per hour, all pastures together)
    /// in place of one animal's rate: one way per item (<see cref="PasturesWay"/>), none for what no pasture gives.
    /// </param>
    public UnitWaySet UnitWays(IReadOnlyDictionary<string, string> prefs, IReadOnlyDictionary<string, double>? pastures = null)
    {
        var current = save?.Current;
        string sig = string.Join("\n", prefs.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value))
            + (pastures is null ? "" : "\npastures:" + string.Join(",", pastures.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + "=" + kv.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
        lock (_unitWays)
        {
            _unitWays.RemoveAll(u => !ReferenceEquals(u.Save, current));
            if (_unitWays.FirstOrDefault(u => u.Prefs == sig) is { Set: { } cached }) return cached;
        }
        var solver = new Solver(this, prefs, pastures);
        var hours = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var item in Data.OfType(ItemType)) hours[item.Id] = solver.Hours(item.Id);
        var set = new UnitWaySet(solver, hours);
        lock (_unitWays)
        {
            _unitWays.Add((current, sig, set));
            if (_unitWays.Count > 4) _unitWays.RemoveAt(0);
        }
        return set;
    }

    private static string RecipeSourceType(string kind) => kind switch
    {
        PlanRecipe.Shop => "ShopPurchase",
        PlanRecipe.Upgrade => "ItemUpgrade",
        _ => "Item",
    };

    /// <summary>The fastest-way pass behind <see cref="UnitWays"/>, memoised per item.</summary>
    internal sealed class Solver(ItemView view, IReadOnlyDictionary<string, string> prefs, IReadOnlyDictionary<string, double>? pastures)
    {
        private readonly CalcView? _calc = view.Calc;
        private readonly Melvor.Core.Progress.PlayerState? _state = view.Unlocks?.Current?.State;
        private readonly Dictionary<string, double?> _memo = new(StringComparer.Ordinal);
        private readonly Dictionary<string, UnitWay> _ways = new(StringComparer.Ordinal);
        private readonly HashSet<string> _onPath = new(StringComparer.Ordinal);
        private readonly HashSet<string> _fallbacks = new(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, UnitWay> Ways => _ways;
        public IReadOnlySet<string> Fallbacks => _fallbacks;

        public double? Hours(string itemId)
        {
            if (_memo.TryGetValue(itemId, out var known)) return known;
            if (!_onPath.Add(itemId)) return null; // cycle: can't resolve from scratch
            WayOption? pick;
            try { pick = Pick(itemId, Options(itemId)); }
            finally { _onPath.Remove(itemId); }
            if (pick is not null) _ways[itemId] = pick.Way;
            return _memo[itemId] = pick?.Hours;
        }

        /// <summary>The preferred source's fastest way, else (no preference, or none of its ways available) the fastest.</summary>
        private WayOption? Pick(string itemId, IReadOnlyList<WayOption> options)
        {
            if (prefs.TryGetValue(itemId, out var pref))
            {
                foreach (var source in pref.Split(SourceOr, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (source == FreeSource) return new WayOption(FreeWay, 0, FreeSource);
                    if (source == NoneSource) return new WayOption(BankWay, 0, NoneSource);
                    if (options.Where(o => o.GroupId == source || o.Way.Key == source).MinBy(o => o.Hours) is { } match) return match;
                }
                if (options.Count > 0) _fallbacks.Add(itemId);
            }
            return options.MinBy(o => o.Hours);
        }

        /// <summary>Every available way to get one unit of the item whose inputs all resolve, in data order.</summary>
        public IReadOnlyList<WayOption> Options(string itemId)
        {
            var lk = view.Lk;
            var options = new List<WayOption>();
            string Group(string type, string id) => lk.Skills.GroupOf(type, id)?.Id ?? type;
            foreach (var e in view.Index.SourcesOf(itemId))
            {
                if (!e.Role.IsSource()) continue;
                if (pastures is not null && e.SourceType == "RanchingAnimal") continue; // the pastures' way below
                if (lk.Locations.UnavailableReason(e.SourceType, e.SourceId) is not null) continue;
                if (_calc?.Rate(e.SourceType, e.SourceId) is not { Unlocked: true } rate) continue;
                double perHour = rate.Gives.GetValueOrDefault(itemId);
                if (perHour <= 0) continue;
                double per = AcquisitionTree.PerAction(e);
                if (per <= 0) continue;
                double total = 1 / perHour; // own work for one unit
                bool unknown = false;
                var inputs = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var input in view.Index.InputsOf(e.SourceType, e.SourceId))
                {
                    if (input.TargetType != "Item" || input.Cost != CostKind.PerAction) continue;
                    // As the calculator has it: what burns is spent for nothing, what is kept or doubled spends less.
                    double qty = rate.Takes.TryGetValue(input.TargetId!, out double spent) && spent >= 0 ? spent / perHour : (input.Quantity ?? input.MinQuantity ?? 1) / per;
                    if (Hours(input.TargetId!) is not { } inputHours) { unknown = true; break; }
                    total += qty * inputHours;
                    inputs[input.TargetId!] = inputs.GetValueOrDefault(input.TargetId!) + qty;
                }
                if (!unknown) options.Add(new(new UnitWay(e.SourceType, e.SourceId, null, 1 / perHour, inputs), total, Group(e.SourceType, e.SourceId)));
            }
            if (pastures?.GetValueOrDefault(itemId) is > 0 and var ph)
                options.Add(new(new UnitWay(PasturesWay, PasturesWay, null, 1 / ph, new Dictionary<string, double>()), 1 / ph, "MelvorBase:Ranching"));
            // Shop purchases (GP only), openables and upgrades: no time of their own, only their inputs'.
            foreach (var r in ItemRecipes.For(lk, itemId, _state))
            {
                if (!r.Available || r.Gives.GetValueOrDefault(itemId) is not (var per and > 0)) continue;
                double total = 0;
                bool unknown = false;
                var inputs = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var (input, q) in r.Costs)
                {
                    if (Hours(input) is not { } inputHours) { unknown = true; break; }
                    total += q / per * inputHours;
                    inputs[input] = inputs.GetValueOrDefault(input) + q / per;
                }
                if (unknown) continue;
                string type = RecipeSourceType(r.Kind), id = r.Key[(r.Key.IndexOf(':') + 1)..];
                options.Add(new(new UnitWay(type, id, r, 0, inputs), total, Group(type, id)));
            }
            return options;
        }
    }

    private sealed record Totals(double? Total, bool Partial);

    /// <summary>
    /// Phase 2 pass over a built tree: each action's own hours (amount ÷ rate) plus its inputs' totals;
    /// each item takes its fastest available way (scaled to the part the bank doesn't cover) and that
    /// way is marked best. Currencies cost no time; ways without a rate (shop, combat, quests) are unknown.
    /// </summary>
    private static Dictionary<string, TreePersonalDto> Personalize(TreeNode root, Func<IndexEdge, RateEntry?> rateOf,
        Func<IndexEdge, (bool? Available, bool Quest)> accessOf)
    {
        var result = new Dictionary<string, TreePersonalDto>(StringComparer.Ordinal);
        var unitHours = new Dictionary<string, Totals>(StringComparer.Ordinal); // per missing unit, for see-above links

        Totals Item(TreeNode n)
        {
            if (n.Kind is TreeNodeKind.More) return new(null, true);
            if (n.Type != "Item") return new(0, false);
            double missing = n.Satisfied ? 0 : Math.Max(0, n.Quantity - (n.Owned ?? 0));
            if (n.Kind == TreeNodeKind.Cycle) return Mark(n, missing <= 0 ? new(0, false) : new(null, true));
            if (n.Kind == TreeNodeKind.SeeAbove)
                return Mark(n, missing <= 0 ? new(0, false)
                    : unitHours.TryGetValue(n.Id, out var u) && u.Total is { } per ? new(per * missing, u.Partial) : new(null, true));

            TreeNode? best = null;
            Totals bestT = new(null, true);
            foreach (var c in n.Children.Where(c => c.Kind is TreeNodeKind.Action or TreeNodeKind.Group))
            {
                var t = Action(c, n);
                if (t.Total is not { } total || result[c.Key].Available == false) continue;
                if (bestT.Total is null || total < bestT.Total) { best = c; bestT = t; }
            }
            foreach (var c in n.Children.Where(c => c.Kind is TreeNodeKind.More)) Item(c);
            if (best is not null) result[best.Key] = result[best.Key] with { Best = true };
            // The fastest way is worked out for the full amount (the tree shows the full recipe); the item only
            // costs time for the part the bank doesn't cover.
            if (bestT.Total is { } full) unitHours.TryAdd(n.Id, new(full / Math.Max(n.Quantity, 1e-9), bestT.Partial));
            var mine = missing <= 0 ? new Totals(0, false)
                : bestT.Total is { } bt ? new Totals(bt * missing / Math.Max(n.Quantity, 1e-9), bestT.Partial) : bestT;
            return Mark(n, mine);
        }

        Totals Mark(TreeNode n, Totals t)
        {
            result[n.Key] = new TreePersonalDto(null, null, t.Total, t.Partial ? true : null, null, null, null, null, null);
            return t;
        }

        Totals Action(TreeNode a, TreeNode parent)
        {
            var rate = a.Via is null ? null : rateOf(a.Via);
            double? perHour = rate is not null && rate.Gives.GetValueOrDefault(parent.Id) is var ph && ph > 0 ? ph : null;
            double? own = perHour is { } p ? parent.Quantity / p : null;
            double inputs = 0;
            bool partial = false;
            foreach (var c in a.Children)
            {
                var t = Item(c);
                if (t.Total is { } v) inputs += v;
                partial |= t.Partial || t.Total is null;
            }
            double? total = own is { } o ? o + inputs : null;
            var (available, quest) = a.Via is null ? (rate?.Unlocked, false) : accessOf(a.Via);
            result[a.Key] = new TreePersonalDto(perHour, own, total, partial && total is not null ? true : null, available, null,
                rate?.Skill, rate?.RowId, quest ? true : null);
            return new(total, partial);
        }

        Item(root);
        return result;
    }

    private TreeNodeDto ToDto(TreeNode n, string parentItem, IReadOnlyDictionary<string, TreePersonalDto>? personal)
    {
        string childParent = n.Kind == TreeNodeKind.Item ? n.Id : parentItem;
        var children = n.Children.Count == 0 ? null : n.Children.Select(c => ToDto(c, childParent, personal)).ToList();
        return ToDtoInner(n, parentItem, children) with { Personal = personal?.GetValueOrDefault(n.Key) };
    }

    private TreeNodeDto ToDtoInner(TreeNode n, string parentItem, List<TreeNodeDto>? children)
    {
        IReadOnlyList<string>? Loc(TreeNode a) => a.Via is { } v ? lk.LocationsOf(v.SourceType, v.SourceId).FirstOrDefault() : null;
        return n.Kind switch
        {
            TreeNodeKind.Item => new("item", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null,
                n.Cost == CostKind.PerAction ? null : CostName(n.Cost), null, null, null, null, null, null, null, children, null, null),
            TreeNodeKind.Action or TreeNodeKind.Group => new(n.Kind == TreeNodeKind.Group ? "group" : "action", n.Key,
                SourceRef(n.Via!.SourceType, n.Via.SourceId), null, null, null, null,
                GroupRef(n.Via.SourceType, n.Via.SourceId), Requirement(n.Via.SourceType, n.Via.SourceId),
                n.Times, n.Approximate ? true : null, n.Once ? true : null,
                n.Kind == TreeNodeKind.Group ? n.Hidden : null, null, children, Loc(n), parentItem),
            TreeNodeKind.Cycle => new("cycle", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null, null, null, null, null, null, null, null, null, null, null, null),
            TreeNodeKind.SeeAbove => new("seeAbove", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null, null, null, null, null, null, null, null, null, null, null, null),
            _ => new("more", n.Key, null, null, null, null, null, null, null, null, null, null, n.Hidden, n.Reason, null, null, parentItem),
        };
    }
}
