using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>
/// The Mastery workspace: per skill, the mastery guild task list with saved progress and completion,
/// the categories and their base points, and the ranks with their rewards and progress.
/// </summary>
internal sealed class MasteryView(Lookups lk, SaveWatcher? save, EnemyView enemies)
{
    private GameData Data => lk.Data;
    private ReverseIndex Index => lk.Index;

    public IReadOnlyList<MasterySkillDto> List()
    {
        var infos = Infos();
        return Entities()
            .OrderBy(e => Skills.Name(e.Id), StringComparer.Ordinal)
            .Select(e =>
            {
                infos.TryGetValue(e.Id, out var info);
                int ready = info?.Tasks.Count(t => Data.Get("MasteryGuildTask", t.TaskId) is { } task && Ready(task, t)) ?? 0;
                return new MasterySkillDto(
                    e.Id, Skills.Name(e.Id), Skills.Icon(e.Id),
                    info?.PointsMin ?? 0, info?.PointsMax ?? 0, TotalPoints(e),
                    info?.RankMin is { } r ? NameOf("MasteryGuildRank", r) : null,
                    info?.TasksDone ?? 0, info?.TasksUnknown ?? 0, info?.Tasks.Count ?? Ids(e, "MasteryGuildTasks").Count,
                    ready);
            })
            .ToList();
    }

    public MasteryDto? Detail(string skill)
    {
        var entity = Data.Get(GameData.EntityConfigType, skill);
        if (entity is null || !entity.Json.TryGetProperty("MasteryGuildTasks", out var tasks) || tasks.ValueKind != JsonValueKind.Array)
            return null;
        var infos = Infos();
        infos.TryGetValue(skill, out var info);
        var byTask = info?.Tasks.ToDictionary(t => t.TaskId, StringComparer.Ordinal) ?? new Dictionary<string, MasteryTaskInfo>(StringComparer.Ordinal);

        // Per enemy, whether it drops an item never found (shared by every task of this skill).
        var memo = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool hasUnfound(string enemy)
        {
            if (!memo.TryGetValue(enemy, out var v))
                memo[enemy] = v = save?.Current is not null && enemies.UnfoundLoot(enemy, save.Found).Count > 0;
            return v;
        }
        var categories = Ids(entity, "MasteryGuildCategories").Select(id => CategoryDto(entity, id, info)).ToList();
        var taskDtos = Ids(entity, "MasteryGuildTasks").Select(id => Data.Get("MasteryGuildTask", id))
            .OfType<GameObject>().Select(t => TaskDto(t, byTask.GetValueOrDefault(t.Id), hasUnfound)).ToList();
        var ranks = RankDtos(entity, info);
        var (current, currentMax, next, progress) = RankProgress(entity, info);

        return new MasteryDto(
            entity.Id, Skills.Name(entity.Id), Skills.Icon(entity.Id),
            categories, taskDtos, ranks,
            info?.PointsMin ?? 0, info?.PointsMax ?? 0, TotalPoints(entity),
            current, currentMax, next, progress,
            info?.TasksDone ?? 0, info?.TasksUnknown ?? 0, info?.Tasks.Count ?? taskDtos.Count,
            info?.UnknownConditions ?? []);
    }

    /// <summary>One task with its skill (entity id), as the Mastery list shows it; null when no skill has it.</summary>
    public (string Skill, MasteryTaskDto Task)? Task(string taskId)
    {
        foreach (var e in Entities())
            if (Ids(e, "MasteryGuildTasks").Contains(taskId))
                return Detail(e.Id)?.Tasks.FirstOrDefault(t => t.Id == taskId) is { } t ? (e.Id, t) : null;
        return null;
    }

    /// <summary>The skill (entity id) a task belongs to.</summary>
    public string? SkillOf(string taskId) => Entities().FirstOrDefault(e => Ids(e, "MasteryGuildTasks").Contains(taskId))?.Id;

    /// <summary>
    /// How far a rank is, by the name the Planner gives its goal ("Runecrafting guild: Apprentice Runecrafter"): the points you have for sure and those it
    /// needs. Null: no such rank, or no save.
    /// </summary>
    public (int Points, int Needed)? Rank(string? title)
    {
        if (title is null || Entities().FirstOrDefault(e => title.StartsWith(Skills.Name(e.Id) + RankTitle, StringComparison.Ordinal)) is not { } entity
            || !Infos().TryGetValue(entity.Id, out var info)) return null;
        string name = title[(Skills.Name(entity.Id).Length + RankTitle.Length)..];
        return RankDtos(entity, info).FirstOrDefault(r => r.Name == name) is { } rank ? (info.PointsMin, rank.PointsRequired) : null;
    }

    private const string RankTitle = " guild: ";

    /// <summary>What a rank goal still misses, in words (null: nothing, or it isn't one).</summary>
    public string? RankShort(string title) =>
        Rank(title) is var (points, needed) && points < needed ? $"{needed - points} guild point{(needed - points == 1 ? "" : "s")} short. Run it all in game does the rest" : null;

    /// <summary>Per-skill state from the save (via the SaveWatcher's cached task progress).</summary>
    private IReadOnlyDictionary<string, MasteryGuildInfo> Infos()
    {
        if (save?.Current is not { } current) return new Dictionary<string, MasteryGuildInfo>(StringComparer.Ordinal);
        return new MasteryGuild(Data).Analyze(save.Mastery, new PlayerState(current, lk.Data))
            .ToDictionary(g => g.Skill, StringComparer.Ordinal);
    }

    private IEnumerable<GameObject> Entities() =>
        Data.OfType(GameData.EntityConfigType)
            .Where(e => e.Json.TryGetProperty("MasteryGuildTasks", out var t) && t.ValueKind == JsonValueKind.Array);

    /// <summary>Total points for the skill: Σ category BasePoints over its tasks (independent of the save).</summary>
    private int TotalPoints(GameObject entity)
    {
        int total = 0;
        foreach (var task in Ids(entity, "MasteryGuildTasks").Select(id => Data.Get("MasteryGuildTask", id)).OfType<GameObject>())
            total += BasePoints(task);
        return total;
    }

    /// <summary>The task's points: its category's BasePoints (from the data, so it works without a save).</summary>
    private int BasePoints(GameObject task) =>
        task.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat
        && Data.Get("MasteryGuildCategory", cat) is { } category
        && category.Json.TryGetProperty("BasePoints", out var bp) ? bp.GetInt32() : 0;

    private MasteryCategoryDto CategoryDto(GameObject entity, string id, MasteryGuildInfo? info)
    {
        var cat = Data.Get("MasteryGuildCategory", id);
        int basePoints = 0;
        if (cat is not null && cat.Json.TryGetProperty("BasePoints", out var bp)) basePoints = bp.GetInt32();
        int taskCount = 0, done = 0;
        if (info is { } i)
        {
            foreach (var t in i.Tasks)
                if (t.CategoryId == id) { taskCount++; if (t.Complete == true) done++; }
        }
        else
        {
            taskCount = Ids(entity, "MasteryGuildTasks").Count(tid =>
                Data.Get("MasteryGuildTask", tid) is { } t && t.Json.TryGetProperty("Category", out var c) && c.GetString() == id);
        }
        return new MasteryCategoryDto(id, cat?.DisplayName ?? Skills.Name(id), cat?.Icon, basePoints, taskCount, done);
    }

    /// <summary>What the game data carries on every Woodcutting task instead of a description (0.11.9): the goal says more.</summary>
    private const string PlaceholderDescription = "This is a custom description for a custom task";

    private MasteryTaskDto TaskDto(GameObject task, MasteryTaskInfo? info, Func<string, bool> hasUnfound)
    {
        string? custom = task.Json.TryGetProperty("CustomDescription", out var cd) && cd.ValueKind == JsonValueKind.String ? cd.GetString() : null;
        if (custom == PlaceholderDescription) custom = null;
        var reqs = Requirements(task, info);
        string name = !string.IsNullOrEmpty(custom) ? Lookups.PlainText(custom)!
            : string.Join(" · ", reqs.Select(r => r.Label));
        string category = task.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? cat : "";
        string? icon = task.Icon is { Length: > 0 } i ? i : null;
        return new MasteryTaskDto(task.Id, name, icon,
            category.Length > 0 ? NameOf("MasteryGuildCategory", category) : "",
            info?.BasePoints ?? BasePoints(task), reqs, State(info),
            info?.GoalMax is > 1 ? info.GoalProgress : info?.ConditionProgress ?? info?.GoalProgress,
            info?.GoalMax is > 1 ? info.GoalMax : info?.ConditionMax ?? info?.GoalMax,
            Ready(task, info),
            EnemyGoal(task) is not null,
            EnemyGoal(task) is null || save?.Current is null ? 0 : EligibleEnemies(task).Count(e => hasUnfound(e.Id)),
            EquipNeeds(task, info));
    }

    /// <summary>
    /// The goal's data when it is a combat goal on enemies: it names an enemy (kill, damage, evade…)
    /// or narrows them with enemy-side conditions (level, style, armour…). Null otherwise.
    /// </summary>
    private static JsonElement? EnemyGoal(GameObject task)
    {
        if (!task.Json.TryGetProperty("Goal", out var goal) || goal.ValueKind != JsonValueKind.Object
            || !goal.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object) return null;
        if (!d.TryGetProperty("Component", out var comp) || Str(comp, "Entity") != "MelvorBase:Combat") return null;
        bool namesEnemy = Str(d, "Enemy") is not null;
        bool enemyConditions = d.TryGetProperty("Conditions", out var conds) && conds.ValueKind == JsonValueKind.Array
            && conds.EnumerateArray().Any(EnemyView.IsEnemyCondition);
        return namesEnemy || enemyConditions ? d : null;
    }

    /// <summary>Enemies a combat task can be done on: the one it names, else every fightable enemy matching its enemy conditions.</summary>
    private IEnumerable<GameObject> EligibleEnemies(GameObject task)
    {
        if (EnemyGoal(task) is not { } d) return [];
        if (Str(d, "Enemy") is { } id) return Data.Get("Enemy", id) is { } one ? [one] : [];
        var conds = d.TryGetProperty("Conditions", out var c) ? c : default;
        return Data.OfType("Enemy").Where(e => lk.Locations.AreasOf(e.Id).Count > 0 && enemies.MatchesEnemyConditions(e, conds));
    }

    /// <summary>
    /// What a task's goal counts ("CookRecipe", "RanchingAnimalStatistic"), the recipe it names, and whether it counts what
    /// comes out instead of the actions. Recipes of two skills and items can share an id (a teak tree to cut and one to grow).
    /// </summary>
    /// <summary>What a hunting task wants of a catch: with bait, or on the first try. The game counts no other.</summary>
    public (bool Bait, bool FirstTry) HuntingGoal(string? taskId) =>
        taskId is not null && Data.Get("MasteryGuildTask", taskId) is { } task && task.Json.TryGetProperty("Goal", out var goal) && goal.ValueKind == JsonValueKind.Object
            && Str(goal, "Type") == "MelvorBase:HuntingTrapAnimal" && goal.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object
            ? (Bool(d, "UsingBait"), Bool(d, "WithoutFail")) : default;

    public (string? Type, string? Recipe, bool CountsOutput, string? Item) GoalOf(string taskId)
    {
        if (Data.Get("MasteryGuildTask", taskId) is not { } task) return default;
        foreach (string key in new[] { "Goal", "ConditionGoal" })
            if (task.Json.TryGetProperty(key, out var goal) && goal.ValueKind == JsonValueKind.Object && Str(goal, "Type") is { } type)
            {
                bool has = goal.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object;
                // A brew makes several potions, and the game counts the potions.
                return (Skills.Name(type), has ? Str(d, "Recipe") : null,
                    Skills.Name(type).StartsWith("HerbloreBrewPotion", StringComparison.Ordinal) || has && d.TryGetProperty("UseOutputQuantity", out var o) && o.ValueKind == JsonValueKind.True,
                    has ? Str(d, "Item") : null);
            }
        return default;
    }

    /// <summary>What a "gain an item" task counts it from: a skill's calculator key ("fishing") or "combat". Null: not such a task.</summary>
    public string? GainedBy(string taskId)
    {
        const string Gained = "ItemGained";
        if (Data.Get("MasteryGuildTask", taskId) is not { } task) return null;
        foreach (string key in new[] { "Goal", "ConditionGoal" })
            if (task.Json.TryGetProperty(key, out var goal) && goal.ValueKind == JsonValueKind.Object && goal.TryGetProperty("Data", out var d)
                && d.ValueKind == JsonValueKind.Object && Str(d, "Statistic") is { } statistic && Skills.Name(statistic) is { } name && name.EndsWith(Gained, StringComparison.Ordinal))
                return name[..^Gained.Length].ToLowerInvariant();
        return null;
    }

    /// <summary>
    /// A combat task's kill or damage goal, as the planner can fight it: the eligible enemies (the one it names, else every
    /// fightable enemy matching its enemy-side conditions), your combat style and stance when it names them, and its other
    /// player-side conditions in words (a slayer task, prayers…), which the planner can't arrange. Null: not such a task.
    /// </summary>
    public CombatTaskGoal? CombatGoal(string taskId)
    {
        if (Data.Get("MasteryGuildTask", taskId) is not { } task || !task.Json.TryGetProperty("Goal", out var goal) || goal.ValueKind != JsonValueKind.Object
            || !goal.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object
            || !d.TryGetProperty("Component", out var comp) || Str(comp, "Entity") != "MelvorBase:Combat") return null;
        bool damage = Str(goal, "Type") == "MelvorBase:CombatDamageEnemy";
        bool evades = Str(goal, "Type") == "MelvorBase:CombatEvadeAttacks";
        int? minHit = Str(goal, "Type") == "MelvorBase:CombatSingleHitDamage" && Num(d, "MinDamage") is > 0 and var md ? (int)md : null;
        if (!damage && !evades && minHit is null && Str(goal, "Type") != "MelvorBase:CombatKillEnemy") return null;
        var conds = d.TryGetProperty("Conditions", out var c) && c.ValueKind == JsonValueKind.Array ? c : default;
        IEnumerable<GameObject> eligible = Str(d, "Enemy") is { } id ? (Data.Get("Enemy", id) is { } one ? [one] : [])
            : Data.OfType("Enemy").Where(e => lk.Locations.AreasOf(e.Id).Count > 0 && enemies.MatchesEnemyConditions(e, conds));
        // KillEnemyGoal's own PlayerCombatStyle / PlayerStance ("kill N enemies using Ranged"); conditions may narrow them too.
        string? style = Str(d, "PlayerCombatStyle"), stance = Str(d, "PlayerStance");
        var other = new List<string>();
        if (conds.ValueKind == JsonValueKind.Array)
            foreach (var cond in conds.EnumerateArray())
            {
                if (EnemyView.IsEnemyCondition(cond)) continue;
                var cd = cond.TryGetProperty("Data", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
                switch (Str(cond, "Type"))
                {
                    case "MelvorBase:CharacterUsingCombatStyle" when cd.ValueKind == JsonValueKind.Object: style = Str(cd, "Style"); break;
                    case "MelvorBase:CharacterUsingStance" when cd.ValueKind == JsonValueKind.Object: stance = Str(cd, "Stance"); break;
                    case "MelvorBase:FightingSlayerTask": other.Add("while on a slayer task"); break;
                    case "MelvorBase:TotalPrayerCostActive": other.Add("with prayers active"); break;
                    case { } t: other.Add(Skills.Name(t)); break;
                }
            }
        return new CombatTaskGoal(eligible.Select(e => e.Id).ToList(), style, stance, damage, other) { MinHit = minHit, Evades = evades };
    }

    /// <summary>The eligible-enemies table for a combat mastery task (null: no such task or not an enemy goal).</summary>
    public IReadOnlyList<EligibleEnemyDto>? TaskEnemies(string taskId)
    {
        if (Data.Get("MasteryGuildTask", taskId) is not { } task || EnemyGoal(task) is null) return null;
        var found = save?.Current is null ? null : save.Found;
        return EligibleEnemies(task).Select(e => enemies.Eligible(e, found))
            .OrderBy(e => e.CombatLevel).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Can be completed right now: not complete, its goal (if any) is done and its condition (if any)
    /// is met, and all that's left is an equip trigger for an item the bank already holds — the
    /// trigger fires on the equip event, so the player only has to equip it — and can: the item's
    /// equip requirements (levels…) are met (else see <see cref="EquipNeeds"/>). Gain/craft goals are
    /// never "ready" from the bank alone (the game counts what you gain, not what you hold).
    /// </summary>
    private bool Ready(GameObject task, MasteryTaskInfo? info) => BankedEquip(task, info) is { } item && EquipBlock(item) is null;

    /// <summary>
    /// What the item a task only needs equipped (and the bank holds) still needs before it can be equipped ("Defence
    /// level 60"); null when it can be equipped now, or the task isn't one of those.
    /// </summary>
    private string? EquipNeeds(GameObject task, MasteryTaskInfo? info) => BankedEquip(task, info) is { } item ? EquipBlock(item) : null;

    /// <summary>The item when all a task lacks is equipping one the bank holds (see <see cref="Ready"/>), else null.</summary>
    private string? BankedEquip(GameObject task, MasteryTaskInfo? info)
    {
        if (info is null || info.Complete == true || !info.HasTrigger || info.TriggerMet) return null;
        if (!info.GoalComplete || info.ConditionMet != true) return null;
        if (!task.Json.TryGetProperty("TriggerGoal", out var trig) || trig.ValueKind != JsonValueKind.Object) return null;
        if (!IsEquipTrigger(Str(trig, "Type"))) return null;
        var d = trig.TryGetProperty("Data", out var dd) ? dd : default;
        return Str(d, "Item") is { } item && Owned(item) > 0 ? item : null;
    }

    /// <summary>
    /// The item's equip requirements (as gear or on a toolbelt) the save doesn't meet, described ("Defence level 60");
    /// null when they are met (or unknown: no save).
    /// </summary>
    /// <param name="at">Another state to ask for, such as the save's at a higher level.</param>
    internal string? EquipBlock(string itemId, PlayerState? at = null)
    {
        if ((at ?? State()) is not { } state || Data.Get("Item", itemId) is not { } item
            || !item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object) return null;
        foreach (var cap in new[] { "MelvorBase:Equipment", "MelvorBase:Toolbelt" })
            if (caps.TryGetProperty(cap, out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("Requirements", out var rq) && rq.ValueKind == JsonValueKind.Array && rq.GetArrayLength() > 0
                && state.AllMet(rq) == false)
                return lk.Skills.DescribeRequirements(new GameObject(itemId, "Item", JsonDocument.Parse($"{{\"Requirements\":{rq.GetRawText()}}}").RootElement))
                    ?? "requirements not met";
        return null;
    }

    private sealed record StateCache(object Save, PlayerState State);

    /// <summary>Swapped whole (requests may read it at the same time).</summary>
    private StateCache? _state;

    /// <summary>The save's player state (levels, quests…), built once per save read.</summary>
    private PlayerState? State()
    {
        if (save?.Current is not { } current) return null;
        if (_state is { } s && ReferenceEquals(s.Save, current)) return s.State;
        var built = new PlayerState(current, lk.Data);
        _state = new StateCache(current, built);
        return built;
    }

    private static bool IsEquipTrigger(string? type) =>
        Skills.Name(type ?? "") is "EquipmentItemEquipped" or "ToolbeltItemEquipped";

    private long Owned(string item) => save?.Bank.GetValueOrDefault(item) ?? 0;

    private IReadOnlyList<MasteryRequirementDto> Requirements(GameObject task, MasteryTaskInfo? info)
    {
        var parts = new List<MasteryRequirementDto>();
        var j = task.Json;
        if (j.TryGetProperty("Goal", out var goal) && goal.ValueKind == JsonValueKind.Object)
            parts.Add(GoalPart(goal, info));
        if (j.TryGetProperty("ConditionGoal", out var cond) && cond.ValueKind == JsonValueKind.Object)
            parts.Add(ConditionPart(cond, info));
        if (j.TryGetProperty("TriggerGoal", out var trig) && trig.ValueKind == JsonValueKind.Object)
            parts.Add(TriggerPart(trig, info));
        return parts;
    }

    private MasteryRequirementDto GoalPart(JsonElement goal, MasteryTaskInfo? info)
    {
        string type = Str(goal, "Type") ?? "";
        var d = goal.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double? max = info?.GoalMax ?? (Num(d, "MaxProgress") > 1 ? Num(d, "MaxProgress") : null);
        double? qty = max is > 1 ? max : null;
        var (target, targetKey) = PrimaryRef(d);
        string verb = GoalVerb(type);
        // "Slay N Enemies" when the goal names no enemy (any enemy matching the conditions).
        if (target is null)
            verb += Skills.Name(type) switch
            {
                "CombatKillEnemy" or "CombatDamageEnemy" or "CombatEvadeAttacks" => " enemies",
                "WoodcuttingDamageTree" or "WoodcuttingInstantCut" => " trees",
                "RanchingPetAnimal" => " animals",
                "PreserveCookingItem" => " food",
                _ => "",
            };
        var extras = GoalExtras(d, targetKey);
        var conditions = GoalConditions(d);
        string? after = qty is { } q ? $"×{q:0.##}" : null;
        return Build("goal", verb, target, after, extras, conditions, qty, info?.GoalProgress, max, info?.GoalComplete);
    }

    private MasteryRequirementDto ConditionPart(JsonElement cond, MasteryTaskInfo? info)
    {
        string type = Str(cond, "Type") ?? "";
        var d = cond.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        var (target, _) = PrimaryRef(d);
        var (before, after) = Split(lk.Skills.DescribeRequirement(type, d), target);
        // "<Skill>ItemGained" item statistics: "Gain [Egg] ×500 (Ranching)".
        if (Skills.Name(type) == "ItemStatistic" && target is not null
            && Str(d, "Statistic") is { } stat && Skills.Name(stat) is var sn && sn.EndsWith("ItemGained", StringComparison.Ordinal))
            (before, after) = ("Gain", $"×{Num(d, "Value"):0.##}" + (sn.Length > 10 ? $" ({sn[..^10]})" : ""));
        double? max = info?.ConditionMax;
        return Build("condition", before, target, after, [], [], max is > 1 ? max : null,
            info?.ConditionProgress, max, info?.ConditionMet);
    }

    private MasteryRequirementDto TriggerPart(JsonElement trig, MasteryTaskInfo? info)
    {
        string type = Str(trig, "Type") ?? "";
        var d = trig.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        var (target, _) = PrimaryRef(d);
        var (before, after) = Skills.Name(type) switch
        {
            "EquipmentItemEquipped" when target is not null => ("Equip", null),
            "ToolbeltItemEquipped" when target is not null => ("Equip", "in toolbelt"),
            _ => Split(lk.Skills.DescribeRequirement(type, d), target),
        };
        return Build("trigger", before, target, after, [], [], null, null, null, info?.TriggerMet);
    }

    /// <summary>
    /// Builds a requirement from its pieces ("Craft" [Stone Gear] +[Melee Weapons] "×500"), with the
    /// readable label and how many of the item (or the item it jumps to) the bank holds.
    /// </summary>
    private MasteryRequirementDto Build(string kind, string? before, ObjectRefDto? target, string? after,
        IReadOnlyList<MasteryPartDto> extras, IReadOnlyList<MasteryPartDto> conditions,
        double? qty, double? progress, double? max, bool? met)
    {
        string label = Join(before, target?.Name, string.Join(" ", extras.Select(e => e.Label)), after);
        string? jump = Jump(target);
        string? bankItem = target?.Type == "Item" ? target.Id : jump;
        long? owned = bankItem is not null && save?.Current is not null ? Owned(bankItem) : null;
        return new MasteryRequirementDto(kind, label, target, qty, progress, max, met, jump,
            NullIfEmpty(before), NullIfEmpty(after), owned, extras, conditions);
    }

    /// <summary>Splits a description around the ref's name, so the UI can put a chip there.</summary>
    private static (string? Before, string? After) Split(string label, ObjectRefDto? target)
    {
        if (target is { } t && label.IndexOf(t.Name, StringComparison.Ordinal) is var at and >= 0)
            return (NullIfEmpty(label[..at].TrimEnd()), NullIfEmpty(label[(at + t.Name.Length)..].Trim()));
        return (label, null);
    }

    private MasteryPartDto PartOf(string? before, ObjectRefDto? target, string? after) =>
        new(Join(before, target?.Name, after), NullIfEmpty(before), target, NullIfEmpty(after), Jump(target));

    /// <summary>
    /// Everything else the goal's data narrows it to, after the main ref: other refs (a recipe category
    /// next to its subcategory, the location of a pickpocket target, the player's combat style…) and
    /// numeric/flag qualifiers (time limit, minimum hit, without failing…).
    /// </summary>
    private IReadOnlyList<MasteryPartDto> GoalExtras(JsonElement d, string? primaryKey)
    {
        var extras = new List<MasteryPartDto>();
        if (d.ValueKind != JsonValueKind.Object) return extras;
        foreach (var (key, type) in TargetKeys.Concat(QualifierKeys))
        {
            if (key == primaryKey || Str(d, key) is not { } id) continue;
            var r = Resolve(type, id);
            extras.Add(key switch
            {
                "Location" => PartOf("at", r, null),
                "Potency" => PartOf("at", r, null),
                "PlayerCombatStyle" => PartOf("using", r, "style"),
                "PlayerStance" => PartOf("using", r, "stance"),
                _ => PartOf(null, r, null),
            });
        }
        if (Num(d, "MinDamage") is > 0 and var dmg) extras.Add(PartOf($"≥ {dmg:0.##} damage", null, null));
        if (Num(d, "TimeMS") is > 0 and var ms) extras.Add(PartOf($"in under {Duration(ms)}", null, null));
        if (Bool(d, "WithoutFail")) extras.Add(PartOf("without failing", null, null));
        if (Bool(d, "UsingBait")) extras.Add(PartOf("with bait", null, null));
        return extras;
    }

    /// <summary>The goal's own conditions (enemy level, combat style, stance, slayer task…), as the game words them.</summary>
    private IReadOnlyList<MasteryPartDto> GoalConditions(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object || !d.TryGetProperty("Conditions", out var conds) || conds.ValueKind != JsonValueKind.Array)
            return [];
        var parts = new List<MasteryPartDto>();
        foreach (var c in conds.EnumerateArray())
        {
            string type = Str(c, "Type") ?? "";
            var cd = c.TryGetProperty("Data", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
            bool enemy = cd.ValueKind == JsonValueKind.Object && cd.TryGetProperty("Component", out var comp)
                && Str(comp, "Component") == "Enemy";
            string who = enemy ? "Enemy uses" : "You use";
            parts.Add(Skills.Name(type) switch
            {
                "EnemyCombatLevelCondition" => PartOf("Enemy level " + Range(cd, "MinCombatLevel", "MaxCombatLevel"), null, null),
                "CharacterUsingCombatStyle" when Str(cd, "Style") is { } st => PartOf(who, Resolve("CombatStyle", st), "style"),
                "CharacterUsingStance" when Str(cd, "Stance") is { } sn => PartOf(who, Resolve("AttackStance", sn), "stance"),
                "FightingSlayerTask" => PartOf("On a Slayer task", null, null),
                "TotalPrayerCostActive" => PartOf($"Active prayers cost ≥ {Num(cd, "MinBaseTotalCost"):0.##}",
                    Str(cd, "PrayerCurrency") is { } pc ? Resolve("Currency", pc) : null, null),
                "CharacterHasArmour" => PartOf("Armour " + Range(cd, "MinArmour", "MaxArmour"), null, null),
                "CharacterHasWard" => PartOf("Max ward " + Range(cd, "MinWard", "MaxWard"), null, null),
                _ => PartOf(lk.Skills.DescribeRequirement(type, cd), null, null),
            });
        }
        return parts;
    }

    /// <summary>"1–9", "25+" or "≤ 40" from optional min/max numbers.</summary>
    private static string Range(JsonElement d, string minKey, string maxKey)
    {
        double? min = Num(d, minKey) is > 0 and var a ? a : null;
        double? max = d.ValueKind == JsonValueKind.Object && d.TryGetProperty(maxKey, out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : null;
        return (min, max) switch
        {
            ({ } lo, { } hi) => $"{lo:0.##}–{hi:0.##}",
            ({ } lo, null) => $"{lo:0.##}+",
            (null, { } hi) => $"≤ {hi:0.##}",
            _ => "any",
        };
    }

    private static string Duration(double ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}" : $"{t.TotalSeconds:0.#}s";
    }

    private static string Join(params string?[] parts) =>
        string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static bool Bool(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    private IReadOnlyList<MasteryRankDto> RankDtos(GameObject entity, MasteryGuildInfo? info)
    {
        var ranks = OrderedRanks(entity);
        var bonuses = Ids(entity, "MasteryGuildBonuses").Select(id => Data.Get("MasteryGuildBonus", id)).OfType<GameObject>().ToList();
        int total = TotalPoints(entity);
        int points = info?.PointsMin ?? 0;
        return ranks.Select(r =>
        {
            double pct = r.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0;
            int required = (int)Math.Ceiling(total * pct);
            return new MasteryRankDto(r.Id, r.DisplayName ?? Skills.Name(r.Id), pct, required,
                points >= required, RankRewards(r.Id, bonuses));
        }).ToList();
    }

    /// <summary>Effect lines of the bonuses gated on this rank.</summary>
    private IReadOnlyList<EffectLineDto> RankRewards(string rankId, IReadOnlyList<GameObject> bonuses)
    {
        var lines = new List<EffectLineDto>();
        foreach (var b in bonuses)
        {
            if (!b.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
            bool gates = reqs.EnumerateArray().Any(r =>
                r.TryGetProperty("Data", out var rd) && rd.ValueKind == JsonValueKind.Object
                && rd.TryGetProperty("Rank", out var rank) && rank.GetString() == rankId);
            if (!gates) continue;
            if (b.Json.TryGetProperty("Rewards", out var rw) && rw.TryGetProperty("Bonuses", out var bon) && bon.ValueKind == JsonValueKind.Object)
                lines.AddRange(lk.Lines(bon));
        }
        return lines;
    }

    private (string? Current, string? CurrentMax, string? Next, double? Progress) RankProgress(GameObject entity, MasteryGuildInfo? info)
    {
        if (info is null) return (null, null, null, null);
        var ranks = OrderedRanks(entity);
        if (ranks.Count == 0) return (null, null, null, null);
        string? current = info.RankMin is { } r ? NameOf("MasteryGuildRank", r) : null;
        string? currentMax = info.RankMax is { } rm ? NameOf("MasteryGuildRank", rm) : null;
        int idx = ranks.FindIndex(r => r.Id == info.RankMax);
        if (idx < 0) idx = ranks.FindIndex(r => r.Id == info.RankMin);
        if (idx < 0) return (current, currentMax, null, null);
        if (idx + 1 >= ranks.Count) return (current, currentMax, null, 1); // at the top rank
        var nextRank = ranks[idx + 1];
        double curPts = PointsFor(ranks[idx], info.TotalPoints);
        double nextPts = PointsFor(nextRank, info.TotalPoints);
        double progress = nextPts > curPts ? Math.Clamp((info.PointsMin - curPts) / (nextPts - curPts), 0, 1) : 1;
        return (current, currentMax, nextRank.DisplayName ?? Skills.Name(nextRank.Id), progress);
    }

    private static double PointsFor(GameObject rank, int total) =>
        (int)Math.Ceiling(total * (rank.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0));

    private List<GameObject> OrderedRanks(GameObject entity) =>
        Ids(entity, "MasteryGuildRanks").Select(id => Data.Get("MasteryGuildRank", id)).OfType<GameObject>()
            .OrderBy(r => r.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0).ToList();

    /// <summary>
    /// Data keys that name an object, with the type to look it up as (null = whatever has that id), in
    /// the order the main ref is picked: a recipe category before its subcategory ("Stone Gear" +
    /// "Melee Weapons"), a pickpocket target type before its location ("NPCs" at "Lowtown District").
    /// </summary>
    private static readonly (string Key, string? Type)[] TargetKeys =
    [
        ("Item", "Item"), ("Enemy", "Enemy"), ("Dungeon", "Dungeon"), ("Recipe", null),
        ("Animal", null), ("Pet", "Pet"), ("PotionGroup", "HerblorePotionGroup"),
        ("Category", null), ("Subcategory", "RecipeSubcategory"), ("GoalCategory", "RecipeGoalCategory"),
        ("TargetType", "ThievingRecipeType"), ("Currency", "Currency"),
        ("Obstacle", "AgilityObstacle"), ("Constellation", "AstrologyConstellation"),
        ("Location", null), ("Technique", "AgilityTechnique"), ("Master", "SlayerMaster"),
        ("RecipeType", "ThievingRecipeType"), ("Species", "HuntingAnimalSpecies"), ("Course", "AgilityCourse"),
        ("Event", "AstrologyTimedEvent"), ("MajorNode", "AstrologyNode"), ("ShopPurchase", "ShopPurchase"),
        ("Quest", "Quest"), ("Effect", null), ("CombatEffect", null),
    ];

    /// <summary>Keys that qualify a goal but are never its main ref (how, not what).</summary>
    private static readonly (string Key, string? Type)[] QualifierKeys =
    [
        ("Potency", "HerblorePotionPotency"), ("PlayerCombatStyle", "CombatStyle"), ("PlayerStance", "AttackStance"),
    ];

    /// <summary>The main object the data names, and which key it came from.</summary>
    private (ObjectRefDto? Ref, string? Key) PrimaryRef(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object) return (null, null);
        foreach (var (key, type) in TargetKeys)
            if (Str(d, key) is { } id) return (Resolve(type, id), key);
        return (null, null);
    }

    private ObjectRefDto Resolve(string? type, string id) =>
        type is not null && Data.Get(type, id) is not null ? lk.Ref(type, id)
        : Data.ById(id).FirstOrDefault() is { } o ? lk.Ref(o.Type, id)
        : lk.Ref(type ?? "Unknown", id);

    /// <summary>Item a non-item ref (recipe, category…) produces, for bank comparison / Ctrl+click.</summary>
    private string? Jump(ObjectRefDto? r) =>
        r is { } x && x.Type is not ("Item" or "Enemy" or "Dungeon" or "CombatArea" or "Skill" or "Pet" or "Currency")
            ? Index.MainOutputOf(x.Type, x.Id)
            : null;

    private static string GoalVerb(string type) => Skills.Name(type) switch
    {
        "ArtisanCreateRecipe" => "Craft",
        "ArtisanCompleteStep" => "Complete steps",
        "CookRecipe" => "Cook",
        "FiremakingBurnRecipe" => "Burn",
        "MiningMineRock" => "Mine",
        "WoodcuttingCutTree" => "Cut",
        "WoodcuttingDamageTree" => "Damage",
        "WoodcuttingInstantCut" => "Instantly cut",
        "FishingFishRecipe" => "Fish",
        "FarmingHarvestRecipe" => "Harvest",
        "FarmingRecipeGrown" => "Grow",
        "HuntingTrapAnimal" => "Trap",
        "ActionGainItem" => "Gain",
        "ActionGainItemValue" => "Gain value",
        "ArtisanPreserveItem" => "Preserve",
        "PreserveCookingItem" => "Preserve",
        "PreserveHerbloreItem" => "Preserve",
        "CombatKillEnemy" => "Kill",
        "CombatKillEnemyTime" => "Kill",
        "CombatDamageEnemy" => "Damage",
        "HerbloreBrewPotionCategory" => "Brew",
        "HerbloreBrewPotionGroup" => "Brew",
        "RanchingPetAnimal" => "Pet",
        "ThievingPickpocketTargetType" => "Pickpocket",
        "ArtisanCreateRecipeGoalCategory" => "Craft",
        "ArtisanSkipStep" => "Skip steps",
        "HuntingTrapAnimalLocation" => "Trap animals",
        "CombatEvadeAttacks" => "Evade attacks from",
        "CombatSingleHitDamage" => "Hit for",
        "CombatHealFromAutoEat" => "Heal from auto-eat",
        "CombatStealHitpoints" => "Lifesteal",
        "CombatDamageDealtByEffect" => "Deal damage with",
        "CombatApplyEffect" => "Apply",
        "CombatDamageNegatedByWard" => "Negate damage with ward",
        "SpendPrayerCurrency" => "Spend",
        "MiningEarlyBreak" => "Break rocks early",
        _ => Skills.Humanize(type),
    };

    private static string State(MasteryTaskInfo? info) => info?.Complete switch
    {
        true => "Complete",
        null => "Unknown",
        false => (info.GoalProgress ?? 0) > 0 || (info.ConditionProgress ?? 0) > 0 ? "InProgress" : "NotStarted",
    };

    private string NameOf(string type, string id) => lk.NameOf(type, id);

    private static IReadOnlyList<string> Ids(GameObject entity, string key)
    {
        if (!entity.Json.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        return arr.EnumerateArray().Select(x => x.TryGetProperty("Id", out var id) ? id.GetString() : x.GetString())
            .OfType<string>().ToList();
    }

    private static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double Num(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}

/// <summary>
/// A combat mastery task's kill, damage or single-hit goal: see <see cref="MasteryView.CombatGoal"/>. <see cref="MinHit"/>:
/// the task counts hits of at least this much damage (Strength "deal at least X in a single hit"), not kills.
/// </summary>
public sealed record CombatTaskGoal(IReadOnlyList<string> Enemies, string? Style, string? Stance, bool Damage, IReadOnlyList<string> Unplanned)
{
    public int? MinHit { get; init; }
    public bool Evades { get; init; }
}
