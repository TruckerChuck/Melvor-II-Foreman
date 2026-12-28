namespace Melvor.Calc.Planning;

/// <summary>XP a step gains in one skill, from the XP it starts at in the plan.</summary>
public sealed record ProgressXp(string Skill, double StartXp, double XpGained);

/// <summary>
/// One step of a computed plan, for progress: its path in the step tree ("0/2/1": goal 0's step, child 2, child 1), its
/// goal, the item it is about, its own hours, what it makes and spends itself (not its children) and the XP it gains.
/// </summary>
public sealed record ProgressNode(string Path, string GoalId, string? ItemId, double Hours,
    IReadOnlyDictionary<string, double> Produced, IReadOnlyDictionary<string, double> Consumed, IReadOnlyList<ProgressXp> Xp);

/// <summary>What the save held when the plan was computed: XP per skill, and the bank count of every item the plan touches.</summary>
public sealed record ProgressBaseline(IReadOnlyDictionary<string, double> Xp, IReadOnlyDictionary<string, double> Bank);

/// <summary>Share done (0–1) per node path that can be measured, and per goal (hours-weighted over its nodes).</summary>
public sealed record ProgressResult(IReadOnlyDictionary<string, double> Nodes, IReadOnlyDictionary<string, double> Goals);

/// <summary>
/// Live progress of a computed plan against its baseline, without planning again. A step that makes an item is measured
/// by the item: what was made since the baseline is the bank's gain plus what later steps have already spent of it
/// (their own progress × their inputs), so a step stays done when its output is used up; what was made goes to the
/// steps making that item in plan order (the first one fills before the next). A step that makes nothing it is about is
/// measured by XP since the XP it starts at in the plan.
/// </summary>
public static class PlanTracking
{
    /// <summary>The plan's steps as nodes, in the order they run (each step's children before it).</summary>
    public static IReadOnlyList<ProgressNode> Nodes(IReadOnlyList<PlanStep> steps)
    {
        var list = new List<ProgressNode>();
        void Walk(PlanStep s, string path)
        {
            for (int i = 0; i < s.Children.Count; i++) Walk(s.Children[i], $"{path}/{i}");
            list.Add(new ProgressNode(path, s.GoalId, s.ItemId, s.Hours,
                new Dictionary<string, double>(s.Produced, StringComparer.Ordinal), new Dictionary<string, double>(s.Consumed, StringComparer.Ordinal),
                s.Skills.Where(k => k.XpGained > 0).Select(k => new ProgressXp(k.Skill, k.StartXp, k.XpGained)).ToList()));
        }
        for (int i = 0; i < steps.Count; i++) Walk(steps[i], i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return list;
    }

    private static double Clamp01(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

    /// <param name="done">Goals known to be done: all their steps are, whatever the bank and the XP say.</param>
    public static ProgressResult Compute(IReadOnlyList<ProgressNode> nodes, ProgressBaseline baseline,
        IReadOnlyDictionary<string, double> xpNow, IReadOnlyDictionary<string, double> bankNow, IReadOnlySet<string>? done = null)
    {
        // Nodes measured by their item: they make it (a planned quantity > 0).
        var byItem = nodes.Where(n => n.ItemId is { } id && n.Produced.GetValueOrDefault(id) > 1e-9).ToList();
        var f = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var n in nodes)
            if (done?.Contains(n.GoalId) == true) f[n.Path] = 1;
            else if (XpFraction(n, xpNow) is { } x && !byItem.Contains(n)) f[n.Path] = x;
        // Item attribution depends on consumers' progress, which may depend on theirs: iterate to a fixed point (the
        // chain is a few levels deep; each round can only raise a share).
        var items = byItem.Select(n => n.ItemId!).Distinct(StringComparer.Ordinal).ToList();
        for (int round = 0; round < 12; round++)
        {
            bool changed = false;
            foreach (var item in items)
            {
                double spent = 0;
                foreach (var n in nodes)
                    if (n.Consumed.GetValueOrDefault(item) is var q and > 0 && f.TryGetValue(n.Path, out var share)) spent += q * share;
                double made = Math.Max(0, bankNow.GetValueOrDefault(item) - baseline.Bank.GetValueOrDefault(item) + spent);
                foreach (var n in byItem)
                {
                    if (n.ItemId != item) continue;
                    double planned = n.Produced[item];
                    double take = Math.Min(made, planned);
                    made -= take;
                    if (done?.Contains(n.GoalId) == true) continue;
                    double v = Clamp01(take / planned);
                    if (!f.TryGetValue(n.Path, out var old) || Math.Abs(old - v) > 1e-9)
                    {
                        f[n.Path] = v;
                        changed = true;
                    }
                }
            }
            if (!changed) break;
        }
        var goals = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var g in nodes.GroupBy(n => n.GoalId, StringComparer.Ordinal))
        {
            var measured = g.Where(n => f.ContainsKey(n.Path)).ToList();
            if (measured.Count == 0) continue;
            double hours = measured.Sum(n => n.Hours);
            goals[g.Key] = hours > 1e-12 ? measured.Sum(n => n.Hours * f[n.Path]) / hours : measured.Average(n => f[n.Path]);
        }
        return new ProgressResult(f, goals);
    }

    /// <summary>Lowest share over the skills a node levels: XP since its start in the plan over the XP it gains.</summary>
    private static double? XpFraction(ProgressNode n, IReadOnlyDictionary<string, double> xpNow)
    {
        double? low = null;
        foreach (var x in n.Xp)
        {
            if (x.XpGained <= 0) continue;
            double v = Clamp01((xpNow.GetValueOrDefault(x.Skill, x.StartXp) - x.StartXp) / x.XpGained);
            low = low is null ? v : Math.Min(low.Value, v);
        }
        return low;
    }
}
