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

/// <summary>A task that grows by itself: its hours with every plot of its kind on it, and the plot hours it takes (Kind null: it needs no plot).</summary>
internal sealed record GrowingTask<T>(T Task, int Points, double Hours, string? Kind, double PlotHours, int Plots);

/// <summary>How one of an item is made or got: its own hours, and what it takes of other items.</summary>
internal sealed record ItemWay(double Hours, IReadOnlyDictionary<string, double> Inputs)
{
    /// <summary>The action it is (its type and id), and what making one trains, when known.</summary>
    public (string Type, string Id)? From { get; init; }
    public (string Skill, double Xp)? Trains { get; init; }
}

/// <summary>
/// The bank, and how to get what it lacks. A shortfall is made from what the bank does hold, all the way down: spears from the
/// bars you have, and only then from ore. <paramref name="way"/> is the quickest starting from nothing; <paramref name="crafts"/>
/// are the recipes for it, for when you already hold everything one of them takes (dough you'd steal, but have the flour for).
/// </summary>
internal sealed class Stock(Func<string, double> bank, Func<string, ItemWay?> way, Func<string, IReadOnlyList<ItemWay>>? crafts = null)
{
    private const int Deepest = 12;
    private readonly Dictionary<string, double> left = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemWay> ways = new(StringComparer.Ordinal);

    /// <summary>The skill being trained: making materials with it brings its XP too (<see cref="Cost"/>).</summary>
    public string? Skill { get; init; }

    /// <summary>How an item was last got when it was taken (null: it came from the bank).</summary>
    public ItemWay? Used(string item) => ways.GetValueOrDefault(item);

    public double Have(string item) => left.TryGetValue(item, out double q) ? q : Math.Max(0, bank(item));

    /// <summary>What's made along the way joins the bank: bars smelted for their XP are there for the lanterns that come after.</summary>
    public void Put(string item, double quantity) => left[item] = Have(item) + quantity;

    /// <summary>Hours to have all of these, the bank first (null: something can't be had). Taking them leaves less for what comes after.</summary>
    public double? Hours(IEnumerable<(string Item, double Quantity)> wants, bool take = false) => Cost(wants, take)?.Hours;

    /// <summary>The same, with the XP that making them brings to <see cref="Skill"/>.</summary>
    public (double Hours, double Xp)? Cost(IEnumerable<(string Item, double Quantity)> wants, bool take = false)
    {
        var now = take ? left : new Dictionary<string, double>(left, StringComparer.Ordinal);
        double sum = 0, xp = 0;
        foreach (var (item, quantity) in wants)
        {
            if (Get(item, quantity, now, 0, take, ref xp) is not { } hours) return null;
            sum += hours;
        }
        return (sum, xp);
    }

    private double? Get(string item, double quantity, Dictionary<string, double> now, int depth, bool take, ref double xp)
    {
        double have = now.TryGetValue(item, out double q) ? q : Math.Max(0, bank(item)), used = Math.Min(have, quantity), rest = quantity - used;
        now[item] = have - used;
        if (rest <= 1e-6) return 0;
        ItemWay? ready = null;
        foreach (var c in crafts?.Invoke(item) ?? [])
            if (c.Hours < (ready?.Hours ?? double.PositiveInfinity) && c.Inputs.All(i => (now.TryGetValue(i.Key, out double left) ? left : Math.Max(0, bank(i.Key))) >= rest * i.Value)) ready = c;
        var usual = depth > Deepest ? null : way(item);
        if ((ready is not null && ready.Hours <= (usual?.Hours ?? double.PositiveInfinity) ? ready : usual) is not { } w || !double.IsFinite(w.Hours)) return null;
        double hours = rest * w.Hours;
        if (take && depth == 0) ways[item] = w;
        if (w.Trains is { } trains && trains.Skill == Skill) xp += rest * trains.Xp;
        foreach (var (input, each) in w.Inputs)
        {
            if (Get(input, rest * each, now, depth + 1, take, ref xp) is not { } more) return null;
            hours += more;
        }
        return hours;
    }
}

/// <summary>
/// The arithmetic behind "What next" and "While you're away", on calculator rows alone (no save, no game data), so it can
/// be tested on its own.
/// </summary>
internal static class NextMath
{
    /// <summary>Toolbelt consumables a row spends carry this note (see CalcView.WithTools).</summary>
    private const string ToolNote = "toolbelt";

    /// <summary>How many of a toolbelt item an hour of a row uses up.</summary>
    public static double UsesOf(CalcRowDto r, string tool) => r.Costs.Where(c => c.Item.Id == tool && IsTool(c) && double.IsFinite(c.PerHour)).Sum(c => c.PerHour);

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

    /// <summary>What an hour of the row spends of each item. Toolbelt consumables don't count: without them the action still runs.</summary>
    public static IEnumerable<(string Item, double PerHour)> Spends(CalcRowDto r) =>
        r.Costs.Where(c => c.Item.Type == "Item" && c.PerHour > 0 && double.IsFinite(c.PerHour) && !IsTool(c)).GroupBy(c => c.Item.Id).Select(g => (g.Key, g.Sum(c => c.PerHour)));

    /// <summary>Hours to get what one hour of the row spends, beyond what the bank holds; null when something it needs can't be had.</summary>
    public static double? MaterialHours(CalcRowDto r, Stock stock) => stock.Hours(Spends(r));

    /// <summary>Hours to do a row for some hours, with getting what the bank is short of for all of them (null: it can't be had).</summary>
    public static double? WithMaterials(CalcRowDto r, double hours, Stock stock, bool take = false) =>
        stock.Hours(Spends(r).Select(c => (c.Item, c.PerHour * hours)), take) is { } get ? hours + get : null;

    /// <summary>How many of an item an hour of the row makes.</summary>
    public static double Makes(CalcRowDto r, string item) => r.Items.Where(i => i.Item.Id == item && double.IsFinite(i.PerHour)).Sum(i => i.PerHour);

    /// <summary>How many of an ingredient (null: of any) an hour of the row uses without spending them.</summary>
    public static double Keeps(CalcRowDto r, string? item) => Value(r, "kept") is > 0 and < 1 and var kept
        ? Spends(r).Where(c => item is null || c.Item == item).Sum(c => c.PerHour) * kept / (1 - kept) : 0;

    /// <summary>What an hour of a row adds to a guild task no goal stands for: gold's worth of items, or ingredients kept (null: another kind of task).</summary>
    public static Func<CalcRowDto, double>? Uncounted(string? type, string? item, Func<string, double> sell) => type switch
    {
        "ActionGainItemValue" when item is null => r => r.Items.Where(i => i.Item.Type == "Item" && double.IsFinite(i.PerHour)).Sum(i => i.PerHour * sell(i.Item.Id)),
        "ArtisanPreserveItem" or "PreserveHerbloreItem" or "PreserveCookingItem" => r => Keeps(r, item),
        _ => null,
    };

    /// <summary>Tries for that many successes at a chance, with some to spare for bad luck (it's nearly always enough).</summary>
    public static double Tries(double successes, double chance) => successes / chance + 2 * Math.Sqrt(successes * (1 - chance)) / chance;

    /// <summary>The row that makes the most of an item in an hour (null: none can be left running).</summary>
    public static CalcRowDto? MakerOf(IEnumerable<CalcRowDto> rows, string item) => rows.Where(r => LeaveRunning(r) && Makes(r, item) > 0).MaxBy(r => Makes(r, item));

    /// <summary>GP an hour after the sell value of everything it spends, toolbelt consumables included.</summary>
    public static double Profit(CalcRowDto r, Func<string, double> sell) =>
        MoneyView.RawGp(r) + r.Items.Where(i => i.Item.Type == "Item" && double.IsFinite(i.PerHour)).Sum(i => sell(i.Item.Id) * i.PerHour)
            - r.Costs.Where(c => c.Item.Type == "Item" && double.IsFinite(c.PerHour)).Sum(c => sell(c.Item.Id) * c.PerHour);

    /// <param name="makes">A toolbelt item that gets used up and has to be made first: the time for what an hour uses counts too.</param>
    public static BestRates Best(IEnumerable<CalcRowDto> rows, Stock stock, Func<string, double> sell, string? makes = null)
    {
        var best = BestRates.None;
        foreach (var r in rows.Where(LeaveRunning))
        {
            if (MaterialHours(r, stock) is not { } wait) continue;
            if (makes is not null && UsesOf(r, makes) is > 0 and var uses)
            {
                if (stock.Hours([(makes, uses)]) is not { } making) continue;
                wait += making;
            }
            double xp = Value(r, "xp") / (1 + wait), gp = Profit(r, sell) / (1 + wait);
            if (xp > best.Xp) best = best with { XpRow = r, Xp = xp };
            if (gp > best.Gp) best = best with { GpRow = r, Gp = gp };
        }
        return best;
    }

    /// <summary>
    /// Tasks worth <paramref name="needed"/> points that grow side by side in plots: the ones done soonest. They take as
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

    /// <summary>One stretch of the way to a level: the row, how often, its own hours, and what to get for it first (item id → how many, the hours, and how).</summary>
    internal sealed record Leg(CalcRowDto Row, int From, int To, double Actions, double Hours, IReadOnlyDictionary<string, (double Quantity, double Hours, ItemWay? Way)> Get)
    {
        /// <summary>The skill's XP when the stretch ends (it can be part way through a level).</summary>
        public double ToXp { get; init; }

        public double GetHours => Get.Values.Sum(g => g.Hours);
    }

    /// <summary>The way to a level. Stuck: the level the bank gets you to, when nothing after it can be kept up (null: all the way).</summary>
    internal sealed record Way(IReadOnlyList<Leg> Legs, double Hours, double GetHours, int? Stuck);

    /// <summary>Changing what you do, or getting something first, counts as this much, so a way doesn't hop about to save a minute.</summary>
    private const double SwitchHours = 5.0 / 60;

    /// <summary>
    /// The fastest way to a level, unlock by unlock: the row that takes the least time per XP, with the time to get the
    /// materials the bank is short of, or only until one of them runs out when that's better. Nothing that can kill you.
    /// </summary>
    /// <param name="rowsAt">Every row at a level (rates and what's unlocked change as you level).</param>
    /// <param name="stock">The bank as it is now; what the way uses is taken out of it, and what it makes is put in.</param>
    /// <param name="doing">The row being done already: going on with it isn't a change.</param>
    /// <param name="first">What has to be made before a row can be done, and how many (a stronger potion opens after enough weaker ones).</param>
    public static Way Route(Func<int, IReadOnlyList<CalcRowDto>> rowsAt, int level, double xp, int to, Func<int, double> xpFor, Stock stock, string? doing = null,
        Func<CalcRowDto, (string Item, double Count)?>? first = null)
    {
        var made = new Dictionary<string, double>(StringComparer.Ordinal);
        var legs = new List<Leg>();
        string? prev = doing;
        for (int guard = 0; level < to && guard < 1000; guard++)
        {
            var rows = rowsAt(level);
            int until = rows.Select(r => r.LevelRequired).Where(l => l > level).Append(to).Min();
            double left = xpFor(until) - xp;
            (CalcRowDto Row, double Hours, bool Part, double Cost, CalcRowDto? Maker, double Making)? best = null;
            foreach (var r in rows.Where(LeaveRunning))
            {
                CalcRowDto? maker = null;
                double making = 0, before = 0;
                if (first?.Invoke(r) is { } need && need.Count - made.GetValueOrDefault(need.Item) is > 1e-6 and var missing)
                {
                    maker = MakerOf(rows, need.Item);
                    if (maker is null || WithMaterials(maker, making = missing / Makes(maker, need.Item), stock) is not { } getFirst) continue;
                    before = getFirst + SwitchHours;
                }
                double rate = Value(r, "xp");
                if (rate <= 0) continue;
                double hours = left / rate;
                int change = r.Id == prev ? 0 : 1;
                var spends = Spends(r).ToList();
                double? Cost(double h, int more) => stock.Cost(spends.Select(c => (c.Item, c.PerHour * h))) is { } get
                    ? (before + h + get.Hours + (change + more + spends.Count(c => c.PerHour * h - stock.Have(c.Item) > 1e-6)) * SwitchHours) / (h * rate + get.Xp) : null;
                // Making the materials can train the skill too: that much less of the row is needed.
                for (int i = 0; i < 4 && stock.Cost(spends.Select(c => (c.Item, c.PerHour * hours))) is { Xp: > 0 and var bonus }; i++) hours *= left / (hours * rate + bonus);
                Consider(r, hours, false, Cost(hours, 0));
                // Or only until one of its materials runs out, getting the rest: herbs you have thousands of, the essence as you go.
                foreach (double lasts in spends.Select(c => stock.Have(c.Item) / c.PerHour).Where(h => h < hours && h * ActionsPerHour(r) >= 1).Distinct().ToList())
                    Consider(r, lasts, true, Cost(lasts, 1));

                void Consider(CalcRowDto r, double hours, bool part, double? each)
                {
                    if (each is { } cost && double.IsFinite(cost) && (best is null || cost < best.Value.Cost)) best = (r, hours, part, cost, maker, making);
                }
            }
            if (best is not { } b) return Done(level);
            // What has to be made first comes first, then look again: it brings XP too.
            bool reaches = !b.Part;
            if (b.Maker is { } m)
            {
                double enough = Value(m, "xp") > 0 ? left / Value(m, "xp") : double.PositiveInfinity;
                b = b with { Row = m, Hours = Math.Min(b.Making, enough), Part = false };
                reaches = enough <= b.Making;
            }
            var fetch = new Dictionary<string, (double Quantity, double Hours, ItemWay? Way)>(StringComparer.Ordinal);
            double brought = 0;
            foreach (var (item, perHour) in Spends(b.Row).ToList())
            {
                double need = perHour * b.Hours, missing = need - stock.Have(item);
                var (hours, xpToo) = stock.Cost([(item, need)], take: true) ?? (0, 0);
                brought += xpToo;
                if (missing > 1e-6) fetch[item] = (missing, hours, stock.Used(item));
            }
            xp = reaches ? xpFor(until) : xp + b.Hours * Value(b.Row, "xp") + brought;
            foreach (var i in b.Row.Items.Where(i => i.PerHour > 0 && double.IsFinite(i.PerHour)))
            {
                made[i.Item.Id] = made.GetValueOrDefault(i.Item.Id) + i.PerHour * b.Hours;
                stock.Put(i.Item.Id, i.PerHour * b.Hours);
            }
            int from = level;
            while (level < to && xp >= xpFor(level + 1) - 1e-6) level++;
            double actions = ActionsPerHour(b.Row) * b.Hours;
            if (legs.Count > 0 && legs[^1] is var last && last.Row.Id == b.Row.Id)
            {
                var all = new Dictionary<string, (double Quantity, double Hours, ItemWay? Way)>(last.Get, StringComparer.Ordinal);
                foreach (var (item, g) in fetch) all[item] = (all.GetValueOrDefault(item).Quantity + g.Quantity, all.GetValueOrDefault(item).Hours + g.Hours, g.Way);
                legs[^1] = last with { To = level, ToXp = xp, Actions = last.Actions + actions, Hours = last.Hours + b.Hours, Get = all };
            }
            else legs.Add(new Leg(b.Row, from, level, actions, b.Hours, fetch) { ToXp = xp });
            prev = b.Row.Id;
        }
        return Done(null);

        Way Done(int? stuck) => new(legs, legs.Sum(l => l.Hours + l.GetHours), legs.Sum(l => l.GetHours), stuck);
    }

    /// <summary>
    /// The way to a level for someone in the middle of something: they carry on with it unless the fastest way is at least
    /// <see cref="SwitchHours"/> quicker by the level they'd stop at (what comes after is the same choice either way). Otherwise the advice flips as a level gets close and fewer actions are left,
    /// to save half a minute. Stays: that is why it doesn't start with what's fastest.
    /// </summary>
    /// <param name="stock">A fresh bank for each try.</param>
    public static (Way Way, bool Stays) RouteFrom(string? doing, Func<int, IReadOnlyList<CalcRowDto>> rowsAt, int level, double xp, int to, Func<int, double> xpFor, Func<Stock> stock,
        Func<CalcRowDto, (string Item, double Count)?>? first = null)
    {
        var fastest = Route(rowsAt, level, xp, to, xpFor, stock(), first: first);
        if (doing is null || fastest.Legs.Count == 0 || fastest.Legs[0].Row.Id == doing) return (fastest, false);
        var stay = Route(rowsAt, level, xp, to, xpFor, stock(), doing, first);
        if (stay.Legs.Count == 0 || stay.Legs[0].Row.Id != doing || (stay.Stuck ?? int.MaxValue) < (fastest.Stuck ?? int.MaxValue)) return (fastest, false);
        int stop = Math.Min(to, Math.Max(level + 1, stay.Legs[0].To));
        double slower = stop == to ? stay.Hours - fastest.Hours
            : Route(rowsAt, level, xp, stop, xpFor, stock(), doing, first).Hours - Route(rowsAt, level, xp, stop, xpFor, stock(), first: first).Hours;
        return slower < SwitchHours ? (stay, true) : (fastest, false);
    }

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
