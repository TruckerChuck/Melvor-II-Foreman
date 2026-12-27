using System.Text.Json;
using Melvor.Core.Index;

namespace Melvor.Core.Data;

/// <summary>
/// Which skill an action/source object belongs to, plus readable requirements.
/// Most skills list their recipes in EntityConfig ("Recipes": [{ "Id": … }]); the rest are known by
/// source type. Skill pages have no display name or icon in the data: names come from the id,
/// icons from Assets/Icons/&lt;Skill&gt;.png.
/// </summary>
public sealed class Skills
{
    private static readonly Dictionary<string, string> TypeDefaults = new(StringComparer.Ordinal)
    {
        ["Enemy"] = "MelvorBase:Combat",
        ["Dungeon"] = "MelvorBase:Combat",
        ["CombatArea"] = "MelvorBase:Combat",
        ["MagicSpell"] = "MelvorBase:Magic",
        ["HuntingAnimal"] = "MelvorBase:Hunting",
        ["HuntingAnimalSpecies"] = "MelvorBase:Hunting",
        ["RanchingAnimal"] = "MelvorBase:Ranching",
        ["RanchingEnclosure"] = "MelvorBase:Ranching",
        ["RanchingEnclosureUpgrade"] = "MelvorBase:Ranching",
        ["AgilityCourse"] = "MelvorBase:Agility",
        ["AgilityCoursePath"] = "MelvorBase:Agility",
        ["AstrologyItemEvent"] = "MelvorBase:Astrology",
        ["AstralOfferingsRewardMode"] = "MelvorBase:Astrology",
        ["FiremakingEvent"] = "MelvorBase:Firemaking",
        ["GrainMillRecipe"] = "MelvorBase:Farming",
        ["ThievingRecipe"] = "MelvorBase:Thieving",
    };

    private readonly Dictionary<(string Type, string Id), string> _bySource = [];
    private readonly HashSet<string> _listedTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _shopListed = new(StringComparer.Ordinal);
    private readonly GameData _data;

    public Skills(GameData data, ReverseIndex index)
    {
        _data = data;
        // EntityConfig|Recipes[].Id: the id alone is ambiguous across types, so take the recipe type
        // that all of a skill's listed ids share (e.g. Smithing → ArtisanRecipe).
        foreach (var g in index.RawEdges
                     .Where(e => e.SourceType == GameData.EntityConfigType && e.Path == "Recipes[].Id")
                     .GroupBy(e => e.SourceId))
        {
            var shared = g.Select(e => e.TargetTypes.Where(t => t.EndsWith("Recipe", StringComparison.Ordinal)).ToHashSet())
                .Aggregate((a, b) => { a.IntersectWith(b); return a; });
            if (shared.Count != 1) continue;
            string type = shared.Single();
            _listedTypes.Add(type);
            foreach (var e in g) _bySource.TryAdd((type, e.TargetId), g.Key);
        }
        // ShopEntityConfig.Purchases: what the shop sells; other ShopPurchase objects (old Cowhide, tools…) never show.
        foreach (var e in index.RawEdges.Where(e => e.SourceType == GameData.EntityConfigType && e.Path == "Purchases[].Id"))
            _shopListed.Add(e.TargetId);
    }

    /// <summary>A shop purchase the data holds but no shop lists (ShopEntityConfig.Purchases), so the game never offers it.</summary>
    public bool IsUnsold(string sourceType, string sourceId) =>
        sourceType == "ShopPurchase" && _shopListed.Count > 0 && !_shopListed.Contains(sourceId);

    public string? SkillOf(string sourceType, string sourceId) =>
        _bySource.TryGetValue((sourceType, sourceId), out var s) ? s : TypeDefaults.GetValueOrDefault(sourceType);

    /// <summary>Display group for sources that have no skill: where in the game the action lives.</summary>
    private static readonly Dictionary<string, (string Name, string Icon)> SkilllessGroups = new(StringComparer.Ordinal)
    {
        ["ItemUpgrade"] = ("Upgrades", "Assets/Icons/upgrade.png"),
        ["Item"] = ("Openables", "Assets/Icons/Bank.png"), // opening chests, geodes, survey findings
        ["ShopPurchase"] = ("Shop", "Assets/Icons/Shop.png"),
        ["Quest"] = ("Quests", "Assets/Icons/Quests.png"),
    };

    /// <summary>Skill, or the non-skill place the action lives (Bank, Shop, Quests); null if unknown.</summary>
    public (string Id, string Name, string Icon)? GroupOf(string sourceType, string sourceId)
    {
        if (SkillOf(sourceType, sourceId) is { } skill) return (skill, Name(skill), Icon(skill));
        return SkilllessGroups.TryGetValue(sourceType, out var g) ? ($"group:{g.Name}", g.Name, g.Icon) : null;
    }

    /// <summary>
    /// True for a recipe whose type is normally registered through a skill's EntityConfig Recipes
    /// list but that no skill lists. The game builds a skill's recipes only from that list
    /// (e.g. BeastcraftingEntityConfig), so such a recipe can't be done in this version.
    /// </summary>
    public bool IsUnregistered(string sourceType, string sourceId) =>
        _listedTypes.Contains(sourceType) && !_bySource.ContainsKey((sourceType, sourceId));

    public IEnumerable<(string Type, string Id)> UnregisteredRecipes() =>
        _listedTypes.SelectMany(t => _data.OfType(t).Select(o => (t, o.Id))).Where(x => IsUnregistered(x.t, x.Id));

    public static string Name(string skillId) => skillId[(skillId.IndexOf(':') + 1)..];

    /// <summary>The skill's icon (Defence's file is the only one with a size suffix).</summary>
    public static string Icon(string skillId) => Name(skillId) == "Defence" ? "Assets/Icons/Defence_64.png" : $"Assets/Icons/{Name(skillId)}.png";

    /// <summary>"Hyden " for its major nodes, which are all called "Major 1", "Major 2"….</summary>
    private string Constellation(string? majorNode) =>
        _data.OfType("AstrologyConstellation").FirstOrDefault(c => majorNode is not null && c.Json.TryGetProperty("MajorNodes", out var n) && n.ValueKind == JsonValueKind.Array
            && n.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String ? x.GetString() == majorNode : x.GetRawText().Contains($"\"{majorNode}\"", StringComparison.Ordinal)))
            is { DisplayName: { } name } ? name + " " : "";

    private static readonly string[] RequirementKeys = ["Requirements", "UnlockRequirements", "AccessRequirements"];

    /// <summary>
    /// Readable requirements of an action, e.g. "Slayer 35, 15 tasks for Galan". Covers every
    /// requirement type in the 0.11.6 data; unknown types fall back to their humanized tag.
    /// </summary>
    public string? DescribeRequirements(GameObject source)
    {
        var text = new System.Text.StringBuilder();
        foreach (var key in RequirementKeys)
        {
            if (!source.Json.TryGetProperty(key, out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
            foreach (var req in reqs.EnumerateArray())
            {
                if (req.ValueKind != JsonValueKind.Object || !req.TryGetProperty("Type", out var t) || t.GetString() is not { } tag)
                    continue;
                var d = req.TryGetProperty("Data", out var data) && data.ValueKind == JsonValueKind.Object ? data : default;
                string part = DescribeRequirement(tag, d);
                bool isOr = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("IsOr", out var o) && o.ValueKind == JsonValueKind.True;
                if (text.Length > 0) text.Append(isOr ? " or " : ", ");
                text.Append(part);
            }
        }
        return text.Length == 0 ? null : text.ToString();
    }

    /// <summary>
    /// Skill level requirements (Type "Level") of a holder's Requirements / UnlockRequirements /
    /// AccessRequirements, as (skill entity, level). Other requirement types are skipped.
    /// </summary>
    public static IReadOnlyList<(string Skill, int Level)> LevelRequirements(JsonElement holder)
    {
        var list = new List<(string, int)>();
        if (holder.ValueKind != JsonValueKind.Object) return list;
        foreach (var key in RequirementKeys)
        {
            if (!holder.TryGetProperty(key, out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
            foreach (var req in reqs.EnumerateArray())
            {
                if (req.ValueKind != JsonValueKind.Object || !req.TryGetProperty("Type", out var t) || t.GetString() is not { } tag
                    || Name(tag) != "Level" || !req.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object) continue;
                if (d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
                    && c.TryGetProperty("Entity", out var e) && e.GetString() is { } skill
                    && d.TryGetProperty("Level", out var l) && l.ValueKind == JsonValueKind.Number)
                    list.Add((skill, (int)l.GetDouble()));
            }
        }
        return list;
    }

    /// <summary>One requirement (its Type tag and Data block) as readable text.</summary>
    public string DescribeRequirement(string tag, JsonElement d)
    {
        string? Str(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        double? Num(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        string? Entity() => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("Entity", out var e) ? e.GetString() : null;
        string N(string? id, string type) => id is null ? "?" : NameOf(type, id);
        string V() => Num("Value") is { } v ? v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "?";

        string shortTag = Name(tag);
        return shortTag switch
        {
            "Level" => $"{(Entity() is { } s ? Name(s) : "Level")} {Num("Level"):0}",
            "ShopPurchase" => Num("Amount") is > 1 and var a ? $"Bought {N(Str("ShopPurchase"), "ShopPurchase")} ×{a:0}" : $"Bought {N(Str("ShopPurchase"), "ShopPurchase")}",
            "MasteryGuildRank" => $"{(Entity() is { } s ? Name(s) + " " : "")}guild rank {N(Str("Rank"), "MasteryGuildRank")}",
            "ItemStatistic" => Str("Statistic") == "MelvorBase:BankItemFound" && Num("Value") is null or 1
                ? $"Found {N(Str("Item"), "Item")}"
                : $"{Humanize(Str("Statistic"))}: {N(Str("Item"), "Item")} ≥ {V()}",
            "QuestComplete" => $"Completed quest {N(Str("Quest"), "Quest")}",
            "QuestStepActive" => $"During quest {N(Str("Quest"), "Quest")} (step {Num("Step") + 1:0})",
            "ToolbeltItemEquipped" => $"{N(Str("Item"), "Item")} in toolbelt",
            "EquipmentItemEquipped" => $"{N(Str("Item"), "Item")} equipped",
            "EnemyStatistic" => Str("Statistic") switch
            {
                "MelvorBase:CombatEnemyKilled" => $"Kill {N(Str("Enemy"), "Enemy")} ×{V()}",
                "MelvorBase:EnemyTasksCompleted" => $"{V()} slayer tasks: {N(Str("Enemy"), "Enemy")}",
                _ => $"{Humanize(Str("Statistic"))}: {N(Str("Enemy"), "Enemy")} ≥ {V()}",
            },
            "DungeonStatistic" => Str("Statistic") == "MelvorBase:CombatDungeonCompleted"
                ? $"{N(Str("Dungeon"), "Dungeon")} completed ×{V()}"
                : $"{Humanize(Str("Statistic"))}: {N(Str("Dungeon"), "Dungeon")} ≥ {V()}",
            "SlayerMasterStatistic" => Str("Statistic") == "MelvorBase:SlayerMasterTasksCompleted"
                ? $"{V()} tasks for {N(Str("Master"), "SlayerMaster")}"
                : $"{Humanize(Str("Statistic"))}: {N(Str("Master"), "SlayerMaster")} ≥ {V()}",
            "AgilityTechniqueLevel" => $"{N(Str("Technique"), "AgilityTechnique")} technique {Num("Level"):0}",
            "AstrologyMajorNodeUnlocked" => $"{Constellation(Str("MajorNode"))}{N(Str("MajorNode"), "AstrologyNode")} in Astrology",
            "AstrologyEventStatistic" => $"Observed {N(Str("Event"), "AstrologyTimedEvent")} ×{V()}",
            "HuntingAnimalSpecies" => $"Trapped {N(Str("Species"), "HuntingAnimalSpecies")} ×{V()}",
            "HuntingAnimalStatistic" => $"{Humanize(Str("Statistic"))}: {N(Str("Animal"), "HuntingAnimal")} ≥ {V()}",
            "AgilityCourseStatistic" => $"{N(Str("Course"), "AgilityCourse")} completed ×{V()}",
            "CurrencyStatistic" => $"{Humanize(Str("Statistic"))}: {N(Str("Currency"), "Currency")} ≥ {V()}",
            "FarmingRecipe" => $"Harvested {N(Str("Recipe"), "FarmingRecipe")} ×{V()}",
            "CharacterUsingCombatStyle" => $"Using {Name(Str("Style") ?? "?")} combat style",
            "AstrologyMinorNodeUnlockCount" => $"Unlock {Num("Count"):0} minor nodes in {N(Str("Constellation"), "AstrologyConstellation")}",
            "AstrologyMajorNodeUnlockCount" => $"Unlock {Num("Count"):0} major nodes in {N(Str("Constellation"), "AstrologyConstellation")}",
            "ValueStatistic" => Str("Statistic") switch
            {
                "MelvorBase:AstrologyTotalMajorNodesUnlocked" => $"Unlock {V()} major nodes in total",
                "MelvorBase:AstrologyTotalMinorNodesUnlocked" => $"Unlock {V()} minor nodes in total",
                _ => $"{Humanize(Str("Statistic"))} ≥ {V()}",
            },
            "PetUnlocked" => $"Unlock pet {N(Str("Pet"), "Pet")}",
            "HuntingMaxLevelAnimals" => $"{Num("Count"):0} animals at journal level {Num("Level"):0}",
            "HuntingUniqueRareSpeciesFound" => $"Find {Num("Count"):0} unique rare species",
            "HuntingUniqueCollectablesFound" => $"Find {Num("Count"):0} unique collectables",
            "AgilityNumTechniquesLevel" => $"{Num("NumTechniques"):0} techniques at level {Num("Level"):0}",
            "AgilityShortcutsCreated" => $"Create {Num("Count"):0} shortcuts",
            "RanchingAnimalStatistic" => $"{Humanize(Str("Statistic"))}: {N(Str("Animal"), "RanchingAnimal")} ≥ {V()}",
            "RanchingSameAnimalCount" => $"Have {Num("MinimumCount"):0} {N(Str("Animal"), "RanchingAnimal")}"
                + (d.TryGetProperty("SameEnclosure", out var se) && se.ValueKind == JsonValueKind.True ? " in one enclosure" : ""),
            _ => Humanize(tag),
        };
    }

    /// <summary>Display name of an object; falls back to any type with that id, then the bare id.</summary>
    private string NameOf(string type, string id) =>
        _data.Get(type, id)?.DisplayName ?? _data.ById(id).Select(o => o.DisplayName).FirstOrDefault(n => n is not null) ?? Name(id);

    /// <summary>"MelvorBase:SlayerMasterTasksCompleted" → "Slayer master tasks completed".</summary>
    public static string Humanize(string? id)
    {
        if (id is null) return "?";
        string s = Name(id);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
            sb.Append(sb.Length == 0 ? s[i] : char.ToLowerInvariant(s[i]));
        }
        return sb.ToString();
    }
}
