using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// The Quests workspace: every quest the game registers, its saved state, its steps in order and what
/// each needs (goals, item costs, conditions), plus whether it can be finished from here.
/// </summary>
internal sealed class QuestView(Lookups lk, SaveWatcher? save)
{
    private QuestPlanner Planner => Unlocks?.Planner ?? throw new InvalidOperationException("planner not wired");
    public Unlocks? Unlocks { get; set; }

    private GameData Data => lk.Data;
    private Skills Skills => lk.Skills;

    public IReadOnlyList<QuestDto> List()
    {
        var state = Unlocks?.Current?.State ?? (save?.Current is { } s ? new PlayerState(s, lk.Data) : null);
        var (completable, blocked) = state is null
            ? (new HashSet<string>(), new Dictionary<string, string>(StringComparer.Ordinal))
            : Planner.Plan(state);

        var list = new List<QuestDto>();
        foreach (var q in Planner.Registered().OrderBy(q => q.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? Name(cat) : "")
                 .ThenBy(q => IndexOf(q.Id)))
        {
            var progress = state?.Quests.GetValueOrDefault(q.Id);
            string questState = progress?.State.ToString() ?? QuestState.Unstarted.ToString();
            list.Add(new QuestDto(
                q.Id, q.DisplayName ?? Skills.Name(q.Id), q.Icon, Category(q), Lookups.PlainText(Description(q)),
                questState, Skills.DescribeRequirements(q), RequirementParts(q.Json), completable.Contains(q.Id),
                blocked.GetValueOrDefault(q.Id), Steps(q, progress)));
        }
        return list;
    }

    private int IndexOf(string questId)
    {
        int i = 0;
        foreach (var q in Planner.Registered())
        {
            if (q.Id == questId) return i;
            i++;
        }
        return int.MaxValue;
    }

    private string Category(GameObject q) => q.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? Name(cat) : "";

    private string? Description(GameObject q) => q.Json.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;

    private string Name(string id) => lk.NameOf(id);

    private IReadOnlyList<QuestStepDto> Steps(GameObject q, QuestProgress? progress)
    {
        var result = new List<QuestStepDto>();
        if (!q.Json.TryGetProperty("Steps", out var steps) || steps.ValueKind != JsonValueKind.Array) return result;
        int i = 0;
        foreach (var step in steps.EnumerateArray())
        {
            string stepId = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string desc = step.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? Lookups.PlainText(d.GetString() ?? "") ?? "" : "";
            var goals = new List<QuestPartDto>();
            if (step.TryGetProperty("TasksInOrder", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
                foreach (var task in tasks.EnumerateArray())
                    goals.AddRange(TaskLines(task));
            string stepState = progress is null ? "Inactive" : StepState(progress, stepId);
            result.Add(new QuestStepDto(stepId, desc, stepState, goals));
            i++;
        }
        return result;
    }

    /// <summary>The saved step state, with the active step shown while the quest is in progress.</summary>
    private static string StepState(QuestProgress progress, string stepId)
    {
        var st = progress.Steps.GetValueOrDefault(stepId);
        if (st == QuestStepState.Complete) return "Complete";
        if (progress.State == QuestState.Claimed || progress.State == QuestState.Completed) return "Complete";
        if (progress.State == QuestState.InProgress && st == QuestStepState.Active) return "Active";
        return "Inactive";
    }

    private IReadOnlyList<QuestPartDto> TaskLines(JsonElement task)
    {
        var lines = new List<QuestPartDto>();
        if (task.TryGetProperty("Goals", out var goals) && goals.ValueKind == JsonValueKind.Array)
            foreach (var g in goals.EnumerateArray())
                lines.Add(GoalLine(g));
        if (task.TryGetProperty("Costs", out var costs) && costs.ValueKind == JsonValueKind.Object
            && costs.TryGetProperty("Items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var c in items.EnumerateArray())
                if (Str(c, "Item") is { } item)
                    lines.Add(new QuestPartDto("Give", lk.Ref("Item", item), Num(c, "Quantity"), null));
        if (task.TryGetProperty("ConditionGoals", out var cg) && cg.ValueKind == JsonValueKind.Array && cg.GetArrayLength() > 0)
            lines.AddRange(Requirements(cg));
        return lines.Select(WithJump).ToList();
    }

    /// <summary>Goal data keys that name an object, with the type to look it up as (null = whatever has that id).</summary>
    private static readonly (string Key, string? Type)[] GoalTargets =
    [
        ("Item", "Item"), ("Enemy", "Enemy"), ("Dungeon", "Dungeon"), ("Recipe", null), ("Target", null),
        ("Animal", "HuntingAnimal"), ("Course", "AgilityCourse"), ("Event", "AstrologyTimedEvent"),
    ];

    private QuestPartDto GoalLine(JsonElement goal)
    {
        string type = Str(goal, "Type") ?? "";
        var d = goal.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double max = Num(d, "MaxProgress");
        double? qty = max > 1 ? max : null;
        ObjectRefDto? target = null;
        foreach (var (key, t) in GoalTargets)
            if (Str(d, key) is { } id) { target = RefOf(t, id); break; }
        return type switch
        {
            "MelvorBase:CombatKillEnemy" => new("Kill", target, qty, null),
            "MelvorBase:CompleteDungeon" => new("Complete", target, qty, null),
            "MelvorBase:ActionGainItem" => new("Get", target, qty, SkillOf(d) is { } s ? $"({s})" : null),
            _ => new(Verb(type), target, qty, null),
        };
    }

    /// <summary>What to do, in the words you'd use; a kind of goal that's new keeps the game's own name for it.</summary>
    private static string Verb(string type) => Skills.Name(type) switch
    {
        "MiningMineRock" => "Mine",
        "WoodcuttingCutTree" => "Cut",
        "FiremakingBurnRecipe" => "Burn",
        "FishingFishRecipe" => "Fish at",
        "CookRecipe" => "Cook",
        "ArtisanCreateRecipe" => "Make",
        "ThievingPickpocketTarget" => "Pickpocket",
        "HuntingTrapAnimal" => "Catch",
        "FarmingPlantRecipe" => "Plant",
        "FarmingHarvestRecipe" => "Harvest",
        "AgilityCompleteCourse" => "Complete",
        "AstrologyObserveEvent" => "Observe",
        _ => Skills.Humanize(type),
    };

    private ObjectRefDto RefOf(string? type, string id) =>
        type is not null && Data.Get(type, id) is not null ? lk.Ref(type, id)
        : Data.ById(id).FirstOrDefault() is { } o ? lk.Ref(o.Type, id)
        : lk.Ref(type ?? "Unknown", id);

    /// <summary>The quest's own requirements (all three requirement lists) as parts.</summary>
    private IReadOnlyList<QuestPartDto> RequirementParts(JsonElement json)
    {
        var parts = new List<QuestPartDto>();
        foreach (var key in new[] { "Requirements", "UnlockRequirements", "AccessRequirements" })
            if (json.TryGetProperty(key, out var reqs) && reqs.ValueKind == JsonValueKind.Array)
                parts.AddRange(Requirements(reqs));
        return parts;
    }

    /// <summary>
    /// Requirements whose subject is a game object become chips ("Kill [Enemy] ×10", "[Item] equipped");
    /// the rest fall back to the readable text.
    /// </summary>
    private IEnumerable<QuestPartDto> Requirements(JsonElement reqs)
    {
        foreach (var req in reqs.EnumerateArray())
        {
            if (Str(req, "Type") is not { } tag) continue;
            var d = req.TryGetProperty("Data", out var data) && data.ValueKind == JsonValueKind.Object ? data : default;
            bool or = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("IsOr", out var o) && o.ValueKind == JsonValueKind.True;
            double v = Num(d, "Value");
            double? count = v > 1 ? v : null;
            string? stat = Str(d, "Statistic");
            QuestPartDto? part = Melvor.Core.Data.Skills.Name(tag) switch
            {
                "Level" when SkillEntity(d) is { } skill => new(null, SkillRef(skill), null, $"level {Num(d, "Level"):0}"),
                "ShopPurchase" when Str(d, "ShopPurchase") is { } sp => new("Bought", RefOf("ShopPurchase", sp), Num(d, "Amount") > 1 ? Num(d, "Amount") : null, null),
                "ItemStatistic" when Str(d, "Item") is { } it && stat == "MelvorBase:BankItemFound" && v <= 1 => new("Found", RefOf("Item", it), null, null),
                "ItemStatistic" when Str(d, "Item") is { } it => new($"{Skills.Humanize(stat)}:", RefOf("Item", it), null, $"≥ {v:0.##}"),
                "QuestComplete" when Str(d, "Quest") is { } q => new("Completed quest", RefOf("Quest", q), null, null),
                "QuestStepActive" when Str(d, "Quest") is { } q => new("During quest", RefOf("Quest", q), null, $"(step {Num(d, "Step") + 1:0})"),
                "ToolbeltItemEquipped" when Str(d, "Item") is { } it => new(null, RefOf("Item", it), null, "in toolbelt"),
                "EquipmentItemEquipped" when Str(d, "Item") is { } it => new(null, RefOf("Item", it), null, "equipped"),
                "EnemyStatistic" when Str(d, "Enemy") is { } en => stat switch
                {
                    "MelvorBase:CombatEnemyKilled" => new("Kill", RefOf("Enemy", en), count, null),
                    "MelvorBase:EnemyTasksCompleted" => new($"{v:0.##} slayer tasks:", RefOf("Enemy", en), null, null),
                    _ => new($"{Skills.Humanize(stat)}:", RefOf("Enemy", en), null, $"≥ {v:0.##}"),
                },
                "DungeonStatistic" when Str(d, "Dungeon") is { } dg => stat == "MelvorBase:CombatDungeonCompleted"
                    ? new("Complete", RefOf("Dungeon", dg), count, null)
                    : new($"{Skills.Humanize(stat)}:", RefOf("Dungeon", dg), null, $"≥ {v:0.##}"),
                "FarmingRecipe" when Str(d, "Recipe") is { } r => new("Harvest", RefOf("FarmingRecipe", r), count, null),
                "AgilityCourseStatistic" when Str(d, "Course") is { } c => new("Complete", RefOf("AgilityCourse", c), count, null),
                "AstrologyEventStatistic" when Str(d, "Event") is { } e => new("Observe", RefOf("AstrologyTimedEvent", e), count, null),
                _ => null,
            };
            yield return WithJump((part ?? new QuestPartDto(Skills.DescribeRequirement(tag, d), null, null, null)) with { Or = or });
        }
    }

    /// <summary>A recipe or shop purchase chip opens the item it makes or sells.</summary>
    private QuestPartDto WithJump(QuestPartDto p) =>
        p.Ref is { } r && r.Type is not ("Item" or "Enemy" or "Dungeon" or "CombatArea" or "Skill" or "Quest") && lk.Index.MainOutputOf(r.Type, r.Id) is { } item
            ? p with { Jump = item }
            : p;

    private static string? SkillEntity(JsonElement d) =>
        d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object ? Str(c, "Entity") : null;

    private static ObjectRefDto SkillRef(string skill) =>
        new(skill, "Skill", Melvor.Core.Data.Skills.Name(skill), Melvor.Core.Data.Skills.Icon(skill));

    private string? SkillOf(JsonElement d)
    {
        if (d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object && Str(c, "Entity") is { } entity)
            return Skills.Name(entity);
        return null;
    }

    private static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double Num(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
