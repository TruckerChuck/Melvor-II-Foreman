namespace Melvor.Host;

/// <summary>
/// A guild task for <see cref="RankMath"/>. Counts: how much an hour of a row adds to the Count it has left. Level: it's done at
/// that level. Neither: it takes Hours of its own, doing How, shared with other tasks of the same Activity (null: with none).
/// </summary>
internal sealed record RankTask<T>(T Task, int Points, double Count = 0, Func<CalcRowDto, double>? Counts = null, int Level = 0,
    double Hours = 0, string? How = null, string? Activity = null);

/// <summary>
/// A task of a plan: the hours it adds, doing How, from Level on. Along: it takes nothing of its own, what the other tasks and the
/// training do is enough. In a plan they come in an order in which these hours are right. Row: what it does for RowHours (null: nothing
/// of the skill's own), for the Left of its count that the steps before it didn't do.
/// </summary>
internal sealed record RankStep<T>(T Task, double Hours, string? How, int Level, bool Along, CalcRowDto? Row = null, double RowHours = 0, double Left = 0);

/// <summary>The way to a guild rank. TrainTo: the level to train to for some of its tasks (null: none), which takes TrainHours.</summary>
internal sealed record RankPlan<T>(double Hours, int? TrainTo, double TrainHours, IReadOnlyList<RankStep<T>> Steps);

/// <summary>Which guild tasks bring a rank soonest, on calculator rows alone (like <see cref="NextMath"/>).</summary>
internal static class RankMath
{
    /// <summary>
    /// The quickest tasks worth <paramref name="needed"/> points (null: they don't add up to it). It looks at what's open now and at
    /// what each level further on opens, as long as getting there could still pay. What one task makes counts for the others too, its
    /// XP counts toward the levels, and the bank is only spent once.
    /// </summary>
    /// <param name="rowsAt">Every row at a level, as for <see cref="NextMath.Route"/>.</param>
    /// <param name="stock">A fresh bank for each try.</param>
    /// <param name="first">What has to be made before a row can be done, as for <see cref="NextMath.Route"/>.</param>
    public static RankPlan<T>? Plan<T>(IReadOnlyList<RankTask<T>> tasks, int needed, Func<int, IReadOnlyList<CalcRowDto>> rowsAt, int level, double xp,
        Func<int, double> xpFor, Func<Stock> stock, Func<CalcRowDto, (string Item, double Count)?>? first = null, int max = 99)
    {
        if (needed <= 0) return null;
        RankPlan<T>? best = null;
        var levels = rowsAt(level).Where(r => tasks.Any(t => t.Counts?.Invoke(r) > 0)).Select(r => r.LevelRequired).Concat(tasks.Select(t => t.Level))
            .Where(l => l > level && l <= max).Distinct().Order();
        foreach (int at in levels.Prepend(level))
        {
            if (at > level)
            {
                var way = NextMath.Route(rowsAt, level, xp, at, xpFor, stock(), first: first);
                if (way.Stuck is not null || way.Hours >= (best?.Hours ?? double.PositiveInfinity)) break;
            }
            if (new Choice<T>(tasks, needed, rowsAt, at, level, xp, xpFor, stock, first, max).Best() is { } plan && plan.Hours < (best?.Hours ?? double.PositiveInfinity)) best = plan;
        }
        return best;
    }

    /// <summary>The hours put into each row, the bank they leave, and what that comes to.</summary>
    private sealed class Work(Stock stock, IReadOnlyDictionary<string, CalcRowDto> rows, Func<CalcRowDto, (string Item, double Count)?>? first)
    {
        public Stock Stock { get; } = stock;
        public Dictionary<string, double> Hours { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> Shared { get; } = new(StringComparer.Ordinal);
        public double Total { get; set; }

        public double Made(string item) => Hours.Sum(h => h.Value * NextMath.Makes(rows[h.Key], item));

        /// <summary>The hours of doing a row for some hours, with getting its materials and what has to be made first (null: it can't be).</summary>
        public double? Do(CalcRowDto row, double hours, bool take)
        {
            double sum = 0;
            if (first?.Invoke(row) is { } need && need.Count - Made(need.Item) is > 1e-9 and var missing)
            {
                if (NextMath.MakerOf(rows.Values, need.Item) is not { } maker) return null;
                double making = missing / NextMath.Makes(maker, need.Item);
                if (NextMath.WithMaterials(maker, making, Stock, take) is not { } before) return null;
                sum = before;
                if (take) Hours[maker.Id] = Hours.GetValueOrDefault(maker.Id) + making;
            }
            if (NextMath.WithMaterials(row, hours, Stock, take) is not { } doing) return null;
            if (take) Hours[row.Id] = Hours.GetValueOrDefault(row.Id) + hours;
            return sum + doing;
        }
    }

    /// <summary>The best choice of tasks for someone who would train to a level for them.</summary>
    private sealed class Choice<T>(IReadOnlyList<RankTask<T>> tasks, int needed, Func<int, IReadOnlyList<CalcRowDto>> rowsAt, int at, int level, double xp,
        Func<int, double> xpFor, Func<Stock> stock, Func<CalcRowDto, (string Item, double Count)?>? first, int max)
    {
        private readonly Dictionary<string, CalcRowDto> rows = rowsAt(at).Where(NextMath.LeaveRunning).DistinctBy(r => r.Id).ToDictionary(r => r.Id, StringComparer.Ordinal);

        private sealed record Option(RankTask<T> Task, IReadOnlyDictionary<string, double> PerHour);

        public RankPlan<T>? Best()
        {
            var left = tasks.Where(t => t.Points > 0 && t.Level <= at).Select(t => new Option(t, t.Counts is not { } counts ? new Dictionary<string, double>()
                : rows.Values.Select(r => (r.Id, PerHour: counts(r))).Where(r => r.PerHour > 0).ToDictionary(r => r.Id, r => r.PerHour, StringComparer.Ordinal))).ToList();
            var work = new Work(stock(), rows, first);
            var picked = new List<Option>();
            int points = 0;
            while (points < needed)
            {
                (Option Option, double Each)? next = null;
                foreach (var o in left)
                    if (Extra(work, o, take: false) is { } extra && (next is not { } n || extra.Hours / o.Task.Points < n.Each)) next = (o, extra.Hours / o.Task.Points);
                if (next is not { } pick) return null;
                Extra(work, pick.Option, take: true);
                points += pick.Option.Task.Points;
                picked.Add(pick.Option);
                left.Remove(pick.Option);
            }
            var plan = Settle(picked);
            // A task picked early can turn out not to be needed for the points.
            foreach (var step in plan?.Steps.OrderByDescending(s => s.Hours).ToList() ?? [])
            {
                var option = picked.First(o => ReferenceEquals(o.Task.Task, step.Task));
                if (points - option.Task.Points < needed || Settle(picked.Where(o => o != option).ToList()) is not { } less || less.Hours > plan!.Hours + 1e-9) continue;
                (plan, points) = (less, points - option.Task.Points);
                picked.Remove(option);
            }
            return plan;
        }

        /// <summary>What a task adds to the work so far (null: it can't be done).</summary>
        private (double Hours, CalcRowDto? Row, double Left)? Extra(Work work, Option o, bool take)
        {
            double extra = 0, missing = 0;
            CalcRowDto? row = null;
            if (o.Task.Counts is not null)
            {
                missing = o.Task.Count - o.PerHour.Sum(p => work.Hours.GetValueOrDefault(p.Key) * p.Value);
                if (missing <= 1e-6 * Math.Max(1, o.Task.Count)) return (0, null, 0);
                extra = double.PositiveInfinity;
                foreach (var (id, perHour) in o.PerHour)
                    if (work.Do(rows[id], missing / perHour, take: false) is { } hours && hours < extra) (extra, row) = (hours, rows[id]);
                if (row is null) return null;
                if (take) work.Do(row, missing / o.PerHour[row.Id], take: true);
            }
            else if (o.Task.Level == 0)
            {
                extra = Math.Max(0, o.Task.Hours - (o.Task.Activity is null ? 0 : work.Shared.GetValueOrDefault(o.Task.Activity)));
                if (take && o.Task.Activity is { } activity) work.Shared[activity] = Math.Max(work.Shared.GetValueOrDefault(activity), o.Task.Hours);
            }
            if (take) work.Total += extra;
            return (extra, row, missing);
        }

        /// <summary>These tasks in a good order, the choosy ones first ("a Fishing Potion" before "any potion"), and the training between them.</summary>
        private RankPlan<T>? Settle(IReadOnlyList<Option> picked)
        {
            var work = new Work(stock(), rows, first);
            var steps = new List<(RankStep<T> Step, int After, bool PartDone)>();
            foreach (var o in picked.OrderBy(o => o.PerHour.Count).ThenBy(o => o.Task.Count).ThenBy(o => o.Task.Hours))
            {
                // Its hours are only right once the tasks that do part of it are done, so it's listed after them.
                var before = work.Hours.Keys.Where(o.PerHour.ContainsKey).Select(id => rows[id].LevelRequired).ToList();
                if (Extra(work, o, take: true) is not { } extra) return null;
                int opens = Math.Max(o.Task.Level, extra.Row?.LevelRequired ?? 0);
                steps.Add((new RankStep<T>(o.Task.Task, extra.Hours, extra.Row?.Name ?? o.Task.How, opens, o.Task.Level > 0 || (o.Task.Counts is not null && extra.Row is null),
                    extra.Row, extra.Row is { } r ? extra.Left / o.PerHour[r.Id] : 0, extra.Left),
                    before.Append(opens).Append(level).Max(), before.Count > 0));
            }
            int now = level, goal = picked.Select(o => o.Task.Level).DefaultIfEmpty(0).Max();
            int? trainTo = null;
            double have = xp, training = 0;
            var pending = work.Hours.Select(h => (Row: rows[h.Key], Hours: h.Value)).ToList();
            while (pending.Count > 0 || goal > now)
            {
                have += pending.Where(p => p.Row.LevelRequired <= now).Sum(p => p.Hours * NextMath.Value(p.Row, "xp"));
                bool did = pending.RemoveAll(p => p.Row.LevelRequired <= now) > 0;
                while (now < max && have >= xpFor(now + 1)) now++;
                if (did || (pending.Count == 0 && goal <= now)) continue;
                int next = pending.Count > 0 ? pending.Min(p => p.Row.LevelRequired) : goal;
                var way = NextMath.Route(rowsAt, now, have, next, xpFor, work.Stock, first: r => first?.Invoke(r) is { } f ? (f.Item, f.Count - work.Made(f.Item)) : null);
                if (way.Stuck is not null) return null;
                training += way.Hours;
                (now, have, trainTo) = (next, xpFor(next), next);
            }
            return new RankPlan<T>(work.Total + training, trainTo, training,
                steps.OrderBy(s => s.After).ThenBy(s => s.PartDone).ThenBy(s => s.PartDone ? 0 : s.Step.Hours).Select(s => s.Step).ToList());
        }
    }
}
