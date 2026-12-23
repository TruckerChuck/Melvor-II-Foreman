using Melvor.Calc;

namespace Melvor.Host;

/// <summary>A skill's best rows right now: XP and profit an hour, counting the time to get their materials.</summary>
internal sealed record BestRates(CalcRowDto? XpRow, double Xp, CalcRowDto? GpRow, double Gp)
{
    public static readonly BestRates None = new(null, 0, null, 0);

    /// <summary>How much better <paramref name="after"/> is, as shares (0.1 = 10% more).</summary>
    public static (double Xp, double Gp) Gain(BestRates before, BestRates after) =>
        (before.Xp > 0 ? after.Xp / before.Xp - 1 : 0, before.Gp > 0 ? after.Gp / before.Gp - 1 : 0);
}

/// <summary>A task that can be timed: its points, hours, and the activity it shares with others (null: none).</summary>
internal sealed record TimedTask<T>(T Task, int Points, double Hours, string? Activity);

/// <summary>A task that grows by itself: its hours with every plot of its kind on it, and the plot hours it takes (Kind null: it needs no plot).</summary>
internal sealed record GrowingTask<T>(T Task, int Points, double Hours, string? Kind, double PlotHours, int Plots);

/// <summary>
/// The arithmetic behind "What next" and "While you're away", on calculator rows alone (no save, no game data), so it can
/// be tested on its own.
/// </summary>
internal static class NextMath
{
    /// <summary>Toolbelt consumables a row spends carry this note (see CalcView.WithTools).</summary>
    private const string ToolNote = "toolbelt";

    public static bool IsTool(ItemRateDto cost) => cost.When.StartsWith(ToolNote, StringComparison.Ordinal);

    /// <summary>Can be done now and left running: unlocked, and not something that can kill you while you're away.</summary>
    public static bool LeaveRunning(CalcRowDto r) => r.Unlocked && r.Risk != "deadly";

    public static double Value(CalcRowDto r, string key) =>
        r.Values.TryGetValue(key, out var v) && v is { } d && double.IsFinite(d) ? d : 0;

    /// <summary>Actions finished per hour (crafts, course runs, else XP per hour ÷ XP per action), like the Planner counts them.</summary>
    public static double ActionsPerHour(CalcRowDto r)
    {
        double per = CalcView.XpPerAction(r);
        return Value(r, "crafts") is > 0 and var c ? c : Value(r, "runs") is > 0 and var n ? n : per > 0 ? Value(r, "xp") / per : 0;
    }

    /// <summary>
    /// Hours to get what one hour of the row spends, beyond what the bank holds; null when something it needs can't be had.
    /// Toolbelt consumables don't count: without them the action still runs.
    /// </summary>
    public static double? MaterialHours(CalcRowDto r, Func<string, double> bank, Func<string, double?> unitHours)
    {
        double hours = 0;
        foreach (var c in r.Costs.Where(c => c.Item.Type == "Item" && c.PerHour > 0 && !IsTool(c)).GroupBy(c => c.Item.Id))
        {
            double need = c.Sum(x => x.PerHour), missing = need - bank(c.Key);
            if (missing <= 0) continue;
            if (unitHours(c.Key) is not { } unit || !double.IsFinite(unit)) return null;
            hours += missing * unit;
        }
        return hours;
    }

    /// <summary>GP an hour after the sell value of everything it spends, toolbelt consumables included.</summary>
    public static double Profit(CalcRowDto r, Func<string, double> sell) =>
        MoneyView.RawGp(r) + r.Items.Where(i => i.Item.Type == "Item" && double.IsFinite(i.PerHour)).Sum(i => sell(i.Item.Id) * i.PerHour)
            - r.Costs.Where(c => c.Item.Type == "Item" && double.IsFinite(c.PerHour)).Sum(c => sell(c.Item.Id) * c.PerHour);

    public static BestRates Best(IEnumerable<CalcRowDto> rows, Func<string, double> bank, Func<string, double?> unitHours, Func<string, double> sell)
    {
        var best = BestRates.None;
        foreach (var r in rows.Where(LeaveRunning))
        {
            if (MaterialHours(r, bank, unitHours) is not { } wait) continue;
            double xp = Value(r, "xp") / (1 + wait), gp = Profit(r, sell) / (1 + wait);
            if (xp > best.Xp) best = best with { XpRow = r, Xp = xp };
            if (gp > best.Gp) best = best with { GpRow = r, Gp = gp };
        }
        return best;
    }

    /// <summary>
    /// The cheapest timed tasks worth <paramref name="needed"/> points (null: they don't add up to it). Tasks of one activity
    /// count together, "cut 1,000 oaks" finishing "cut 200 oaks" on the way, so each costs only what it adds.
    /// </summary>
    public static (double Hours, List<T> Tasks)? ToRank<T>(IReadOnlyList<TimedTask<T>> tasks, int needed)
    {
        if (needed <= 0) return null;
        var left = tasks.ToList();
        var spent = new Dictionary<string, double>(StringComparer.Ordinal);
        var picked = new List<TimedTask<T>>();
        double hours = 0;
        int points = 0;
        double Extra(TimedTask<T> t) => Math.Max(0, t.Hours - (t.Activity is null ? 0 : spent.GetValueOrDefault(t.Activity)));
        while (points < needed)
        {
            var next = left.Where(t => t.Points > 0).OrderBy(t => Extra(t) / t.Points).ThenBy(t => t.Hours).FirstOrDefault();
            if (next is null) return null;
            hours += Extra(next);
            if (next.Activity is not null) spent[next.Activity] = Math.Max(spent.GetValueOrDefault(next.Activity), next.Hours);
            points += next.Points;
            picked.Add(next);
            left.Remove(next);
        }
        return (hours, picked.OrderBy(t => t.Hours).Select(t => t.Task).ToList());
    }

    /// <summary>
    /// The same for tasks that grow side by side in plots: the ones done soonest until they give enough points. They take as
    /// long as the slowest of them, or as long as the busiest kind of plot needs for all of its tasks.
    /// </summary>
    public static (double Hours, List<T> Tasks)? ToRankGrowing<T>(IReadOnlyList<GrowingTask<T>> tasks, int needed)
    {
        if (needed <= 0) return null;
        var picked = new List<GrowingTask<T>>();
        int points = 0;
        foreach (var t in tasks.Where(t => t.Points > 0).OrderBy(t => t.Hours).ThenByDescending(t => t.Points))
        {
            if (points >= needed) break;
            points += t.Points;
            picked.Add(t);
        }
        if (points < needed) return null;
        double busiest = picked.Where(t => t.Kind is not null && t.Plots > 0).GroupBy(t => t.Kind).Select(g => g.Sum(t => t.PlotHours / t.Plots)).DefaultIfEmpty(0).Max();
        return (Math.Max(busiest, picked.Max(t => t.Hours)), picked.Select(t => t.Task).ToList());
    }

    /// <summary>Hours to harvest a crop some times: whole growing cycles, on every plot of its kind.</summary>
    public static double GrowHours(double harvests, double perCycle, double cycleHours, int plots) =>
        Math.Ceiling(harvests / (Math.Max(1, perCycle) * plots)) * cycleHours;

    /// <summary>What a row does over some hours, level by level, stopping when the bank runs out of something it spends.</summary>
    internal sealed record Run(double Hours, double Xp, int FromLevel, int ToLevel, IReadOnlyDictionary<string, double> Made, string? OutOf, bool Deadly);

    /// <param name="rowAt">The row at a level (its rates can change as you level); null stops the run.</param>
    public static Run Project(Func<int, CalcRowDto?> rowAt, double hours, int level, double xp, Func<int, double> xpFor, Func<string, double> bank, int cap = 99)
    {
        double t = 0, gained = 0;
        int at = level;
        string? outOf = null;
        bool deadly = false;
        var made = new Dictionary<string, double>(StringComparer.Ordinal);
        var used = new Dictionary<string, double>(StringComparer.Ordinal);
        while (t < hours - 1e-9 && outOf is null)
        {
            if (rowAt(at) is not { } r) break;
            deadly |= r.Risk == "deadly";
            double perHour = Value(r, "xp"), dt = hours - t;
            if (at < cap && perHour > 0) dt = Math.Min(dt, Math.Max(1e-6, (xpFor(at + 1) - xp - gained) / perHour));
            foreach (var c in r.Costs.Where(c => c.Item.Type == "Item" && c.PerHour > 0 && !IsTool(c)))
            {
                double lasts = Math.Max(0, bank(c.Item.Id) - used.GetValueOrDefault(c.Item.Id)) / c.PerHour;
                if (lasts < dt) (dt, outOf) = (lasts, c.Item.Id);
            }
            foreach (var c in r.Costs.Where(c => c.Item.Type == "Item" && c.PerHour > 0 && !IsTool(c)))
                used[c.Item.Id] = used.GetValueOrDefault(c.Item.Id) + c.PerHour * dt;
            foreach (var i in r.Items.Where(i => double.IsFinite(i.PerHour)))
                made[i.Item.Id] = made.GetValueOrDefault(i.Item.Id) + i.PerHour * dt;
            gained += perHour * dt;
            t += dt;
            while (at < cap && xp + gained >= xpFor(at + 1) - 0.5) at++;
        }
        return new Run(t, gained, level, at, made, outOf, deadly);
    }
}
