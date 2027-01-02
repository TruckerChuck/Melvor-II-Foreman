using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host.GameQueue;

/// <summary>A list to stock up for. Hours: what has to be made is made for at least this many hours of fighting (0: only for the list).</summary>
public sealed record QueueStockAskDto(IReadOnlyList<QueueStepDto> Steps, double Hours = QueueStock.Night);

/// <summary>
/// Something the fights of a list run out of. Food, or else arrows or runes; Need: what the fights use of it, Make: how many more to make, Lasts: hours
/// of those fights that it all does for then. For: the fights. Cannot: why it can't be made (null: it can). Worn: it is on you, where the bank's don't
/// go by themselves. Other: for food, a better one to pick in the game.
/// </summary>
public sealed record QueueShortDto(ObjectRefDto Item, bool Food, double Have, double Need, double Make, double Lasts, IReadOnlyList<string> For, string? Cannot = null, bool Worn = false, QueueCookDto? Other = null);

/// <summary>A food to make for the fights: from what is in the bank (FromBank), or caught first; Hours: for as much as the fights eat.</summary>
public sealed record QueueCookDto(ObjectRefDto Item, double Count, double Hours, bool FromBank);

/// <summary>What to make before a list, the goals that get it, and the steps those come to.</summary>
public sealed record QueueStockDto(IReadOnlyList<QueueShortDto> Short, IReadOnlyList<PlanGoalDto> Goals, IReadOnlyList<PlanStepDto> Steps, bool NoFood = false);

/// <summary>What a list's fights use up against what there is, and how to make the rest before they begin.</summary>
internal sealed class QueueStock(SimView sim, FoodView foods, SaveWatcher? save, Lookups lk)
{
    public const double Night = 8;
    /// <summary>More than the average, because a fight can take more than that.</summary>
    private const double Spare = 1.1;

    /// <summary>Makes these items (id, how many more) from the bank as it is: the planner's steps.</summary>
    public Func<IReadOnlyList<PlanGoalDto>, IReadOnlyList<PlanStepDto>>? Plan { get; init; }

    /// <summary>The queue in the game fills up the arrows you wear from the bank.</summary>
    public Func<bool> FillsUp { get; init; } = () => true;

    /// <summary>What a fight uses in the time it takes. Late: how many times longer it takes when its drop is unlucky.</summary>
    internal sealed record Use(string Fight, string Item, double PerHour, double Hours, double Have, double Late = 1);

    /// <summary>How many more of an item its fights need, and how many hours it lasts then (null: there's enough).</summary>
    internal static (double Need, double Make, double Lasts)? Lack(IReadOnlyList<Use> uses, double hours)
    {
        double time = uses.Sum(u => u.Hours), need = uses.Sum(u => u.PerHour * u.Hours), have = uses.Max(u => u.Have);
        if (time <= 0) return null;
        // One rare drop takes longer than its average in 1 fight out of 3, and up to 3 times as long: that much too, but no more hours of it than asked
        // for. They aren't all unlucky at once.
        double each = need / time, late = Math.Sqrt(uses.Sum(u => Math.Pow(u.PerHour * u.Hours * (u.Late - 1), 2)));
        double sure = Math.Max(need * Spare, Math.Min(need + late, need * Spare + each * hours));
        if (sure <= have) return null;
        // Running out anyway: enough for hours of it at once, so the next list has some too.
        double want = Math.Max(sure, each * hours);
        return (need, Math.Ceiling(want - have - 1e-6), want / each);
    }

    public QueueStockDto Check(QueueStockAskDto asked)
    {
        if (save?.Current is not { } file) return new([], [], []);
        double night = Math.Clamp(asked.Hours, 0, 24);
        string? picked = file.ReadSelectedFood("MelvorBase:Combat");
        var uses = new List<Use>();
        foreach (var s in asked.Steps.Where(s => s is { Fight: not null, Then: false }).Take(200))
        {
            if (sim.QueueFight(s.Fight!, s.Row, s.Set, s.Sets) is not { Uses: { Count: > 0 } used } f) continue;
            // As many as food allows: for a night.
            double hours = s.Stop == "out" ? night : sim.QueueHours(s, f);
            double late = s is { Stop: "gain", Fight: "enemy", Item: { } drop } ? sim.QueueLate(s.Row, drop, s.Amount) : 1;
            uses.AddRange(used.Select(u => new Use(s.Name, u.Item.Id, u.PerHour, hours, u.Have, late)));
        }
        var worn = (file.ReadEquipment()?.Slots ?? []).Where(s => s.ItemId is not null && !s.IsOccupied && s.Quantity > 0).GroupBy(s => s.ItemId!)
            .ToDictionary(g => g.Key, g => (double)g.Sum(s => s.Quantity), StringComparer.Ordinal);
        // An older queue leaves a quiver that's on as it is: the bank's arrows don't help a fight that begins with a few.
        if (!FillsUp()) uses = uses.Select(u => worn.TryGetValue(u.Item, out double on) && on < u.Have ? u with { Have = on } : u).ToList();
        var bank = save.Bank;
        var found = new List<QueueShortDto>();
        var goals = new List<PlanGoalDto>();
        foreach (var of in uses.GroupBy(u => u.Item, StringComparer.Ordinal))
        {
            if (Lack(of.ToList(), night) is not { } lack) continue;
            bool food = of.Key == picked;
            var item = lk.Ref("Item", of.Key);
            found.Add(new QueueShortDto(item, food, of.Max(u => u.Have), lack.Need, lack.Make, lack.Lasts, of.Select(u => u.Fight).Distinct().ToList(),
                null, worn.ContainsKey(of.Key), food ? Cook(of.Key, lack.Make) : null));
            goals.Add(new PlanGoalDto($"stock:{of.Key}", "item", Item: of.Key, Quantity: bank.GetValueOrDefault(of.Key) + lack.Make, UseBank: true, Label: item.Name));
        }
        bool none = picked is null && asked.Steps.Any(s => s.Fight is not null);
        // One that nothing gets, and that there isn't enough in the bank for, is left out and said.
        var steps = (goals.Count == 0 ? [] : Plan?.Invoke(goals) ?? []).Where(s => s.Hours > 0 || s.TotalHours > 0).ToList();
        for (int i = goals.Count - 1; i >= 0; i--)
            if (foods.UnitHours(found[i].Item.Id) is null && (steps.FirstOrDefault(s => s.GoalId == goals[i].Id) is not { } made || Lacks(made)))
            {
                steps.RemoveAll(s => s.GoalId == goals[i].Id);
                goals.RemoveAt(i);
                found[i] = found[i] with { Cannot = "You can't make it yet" };
            }
        return new QueueStockDto(found, goals, steps, none);

        static bool Lacks(PlanStepDto s) => s.Missing.Count > 0 || s.Children.Any(Lacks);
    }

    /// <summary>
    /// Another food for as much healing (null: the one that's picked is about as quick): one that the bank's own ingredients make enough of, or else the
    /// one that is quickest to catch and cook. The queue can't pick a food, so this is only for you to know.
    /// </summary>
    private QueueCookDto? Cook(string picked, double make)
    {
        var rows = foods.Get().Rows;
        if (rows.FirstOrDefault(r => r.Item.Id == picked) is not { Hp: > 0 } now) return null;
        double heals = make * now.Hp;
        double Count(FoodRowDto r) => Math.Ceiling(heals / r.Hp);
        double? FromBank(FoodRowDto r) => r.Bank is { CanMake: > 0 } b && b.InBank + b.CanMake >= Count(r) ? b.Hours * Math.Max(0, Count(r) - b.InBank) / b.CanMake
            : r.Bank is { } all && all.InBank >= Count(r) ? 0 : null;
        double own = FromBank(now) ?? (now.UnitHours is { } u ? u * make : double.PositiveInfinity);
        var ready = rows.Where(r => r.Hp > 0 && FromBank(r) is not null).OrderBy(r => FromBank(r)).FirstOrDefault();
        if (ready is not null && FromBank(now) is null && ready.Item.Id != picked && FromBank(ready) < own * 0.7) return new(ready.Item, Count(ready), FromBank(ready)!.Value, true);
        string[] fish = ["Fishing", "Cooking"];
        var caught = rows.Where(r => r is { Hp: > 0, UnitHours: > 0 } && r.Chain.Count > 0 && r.Chain.All(c => fish.Contains(c.Group) || c.Hours <= 0)).OrderByDescending(r => r.HpPerHour).FirstOrDefault();
        return caught is not null && caught.Item.Id != picked && FromBank(now) is null && caught.UnitHours * Count(caught) < own * 0.7 ? new(caught.Item, Count(caught), caught.UnitHours!.Value * Count(caught), false) : null;
    }
}
