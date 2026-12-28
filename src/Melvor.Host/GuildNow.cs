namespace Melvor.Host;

/// <summary>
/// The Planner's guild goals as the game has them now. A plan counts averages (57 Fire Wands for 18,500 GP of items) and what the bank gained; only the
/// game knows whether the task is done. For one look at the save: each skill's guild is read once.
/// </summary>
internal sealed class GuildNow(MasteryView mastery)
{
    private const string RankGroup = "rank:";
    private readonly Dictionary<string, MasteryDto?> _skills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _ranks = new(StringComparer.Ordinal);

    private MasteryDto? Guild(string skill) => _skills.TryGetValue(skill, out var d) ? d : _skills[skill] = mastery.Detail(skill);

    /// <summary>
    /// The guild task a goal is for, with its skill (entity id). A rank's goals from before 1.9.4 that count gold or ingredients kept don't have it, only
    /// its name.
    /// </summary>
    public (string Skill, MasteryTaskDto Task)? Task(PlanGoalDto g)
    {
        if (PlannerView.TaskOf(g) is { } id)
            return mastery.SkillOf(id) is { } skill && Guild(skill)?.Tasks.FirstOrDefault(t => t.Id == id) is { } task ? (skill, task) : null;
        return g.Kind == "action" && g.Label is { } name && RankSkill(g) is { } of && Guild(of)?.Tasks.Where(t => t.Name == name).ToList() is [var only] ? (of, only) : null;
    }

    /// <summary>Nothing is left of it: the game calls its task complete, or has given you the rank it is for.</summary>
    public bool Done(PlanGoalDto g) => g.Kind != "note" && (Task(g) is { Task.State: "Complete" } || Reached(g));

    /// <summary>Its rank is there. A target of your own in the same tab (another skill, an item) isn't done with that.</summary>
    private bool Reached(PlanGoalDto g)
    {
        if (RankSkill(g) is not { } skill || g.GroupLabel is not { } title || (Task(g) is null && (g.Kind != "level" || CalcView.SkillKeys.FirstOrDefault(k => k.Key == g.Skill).Entity != skill))) return false;
        return _ranks.TryGetValue(title, out bool there) ? there : _ranks[title] = mastery.Rank(title) is var (points, needed) && points >= needed;
    }

    private static string? RankSkill(PlanGoalDto g) => g.Group is { } group && group.StartsWith(RankGroup, StringComparison.Ordinal) ? group[RankGroup.Length..] : null;
}
