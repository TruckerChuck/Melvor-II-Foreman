using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Calc;

/// <summary>One way a kill gives an item: how often, and from how many to how many at once.</summary>
public readonly record struct DropRoll(double Chance, int Min, int Max);

/// <summary>
/// How an enemy gives one item. A rate per hour is right for hundreds of it, not for the first few: 1 to 3 at a time comes half as often as 1 at a time
/// at the same rate, so the first one takes twice as long as the rate says, and it can bring more than was asked for.
/// </summary>
public sealed record DropOdds(IReadOnlyList<DropRoll> Rolls)
{
    /// <summary>A kill that gives any.</summary>
    public double Chance { get; } = 1 - Rolls.Aggregate(1.0, (none, r) => none * (1 - r.Chance));

    /// <summary>How many a kill gives on average, before anything that doubles it.</summary>
    public double Mean { get; } = Rolls.Sum(r => r.Chance * (r.Min + r.Max) / 2.0);

    public int Least { get; } = Rolls.Min(r => r.Min);
    public int Most { get; } = Rolls.Max(r => r.Max);

    /// <summary>What an enemy's own drops say about the item (null: it doesn't drop it).</summary>
    public static DropOdds? Of(GameObject enemy, string itemId)
    {
        if (!enemy.Json.TryGetProperty("Drops", out var d) || d.ValueKind != JsonValueKind.Object) return null;
        var rolls = new List<DropRoll>();
        void Add(JsonElement x, double chance)
        {
            if (ActionCtx.Str(x, "Item") != itemId || !(chance > 0)) return;
            int min = Math.Max(1, (int)ActionCtx.Num(x, "MinQuantity"));
            rolls.Add(new DropRoll(Math.Min(1, chance), min, Math.Max(min, (int)ActionCtx.Num(x, "MaxQuantity"))));
        }
        if (d.TryGetProperty("FixedItems", out var fixedItems) && fixedItems.ValueKind == JsonValueKind.Array)
            foreach (var x in fixedItems.EnumerateArray()) Add(x, 1);
        if (d.TryGetProperty("ItemTables", out var tables) && tables.ValueKind == JsonValueKind.Array)
            foreach (var t in tables.EnumerateArray())
            {
                if (!t.TryGetProperty("Table", out var table) || table.ValueKind != JsonValueKind.Array) continue;
                double total = table.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
                if (total > 0) foreach (var x in table.EnumerateArray()) Add(x, ActionCtx.Num(t, "Chance") * ActionCtx.Num(x, "Weight") / total);
            }
        return rolls.Count == 0 ? null : new DropOdds(rolls);
    }

    /// <summary>
    /// Kills it takes on average until there are <paramref name="amount"/> of it. perKill: how many a kill really gives, which is more than
    /// <see cref="Mean"/> when drops can double (0: not known).
    /// </summary>
    public double Kills(double amount, double perKill = 0)
    {
        int wanted = (int)Math.Min(int.MaxValue / 2, Math.Ceiling(amount - 1e-6));
        if (wanted <= 0) return 0;
        double mean = perKill > 0 ? perKill : Mean;
        // From a few drops on, each of them takes as long as the average says.
        int far = Math.Min(wanted, 4 * Most + 32);
        double doubled = Math.Clamp(mean / Mean - 1, 0, 1), all = Rolls.Sum(r => r.Chance);
        var ways = Rolls.SelectMany(r => new[] { (Part: r.Chance / all * (1 - doubled), r.Min, r.Max), (Part: r.Chance / all * doubled, Min: 2 * r.Min, Max: 2 * r.Max) })
            .Where(w => w.Part > 0).ToList();
        // drops[n]: how many times it has to drop for n of them; sums: of all below.
        var drops = new double[far + 1];
        var sums = new double[far + 2];
        for (int n = 1; n <= far; n++)
        {
            double more = 1;
            foreach (var (part, min, max) in ways)
                // What is left after a drop of min to max: n - max to n - min, where nothing is left to get at 0 and below.
                if (n - min > 0) more += part * (sums[n - min + 1] - sums[Math.Max(0, n - max)]) / (max - min + 1);
            drops[n] = more;
            sums[n + 1] = sums[n] + more;
        }
        return drops[far] / Chance + (wanted - far) / mean;
    }

    /// <summary>
    /// How many times longer than the average it takes when it goes badly: 19 times in 20 it's done by then. 3 for one rare drop, hardly more than 1
    /// for hundreds of them, or for what every kill gives.
    /// </summary>
    public double Unlucky(double amount, double perKill = 0, double sure = Sure) => Slow(Kills(amount, perKill) * Chance, 1 - Chance, sure);

    /// <summary>The same for anything that takes so many drops, each with so much of a chance to miss.</summary>
    public static double Slow(double drops, double misses, double sure) => misses <= 1e-9 || drops <= 0 ? 1 : Late(drops / misses, sure);

    /// <summary>How sure: over by then 19 times in 20 (<see cref="Sure"/>), or 9 in 10 (<see cref="Mostly"/>).</summary>
    public const double Sure = 1.645, Mostly = 1.2816;

    /// <summary>The time until the n-th of something that comes at random, against its average (Wilson and Hilferty's rule for a gamma distribution).</summary>
    internal static double Late(double n, double sure)
    {
        double a = 1 / (9 * Math.Max(1, n));
        return Math.Max(1, Math.Pow(1 - a + sure * Math.Sqrt(a), 3));
    }
}
