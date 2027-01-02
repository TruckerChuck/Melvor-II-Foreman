using Melvor.Host.GameQueue;

namespace Melvor.Host;

/// <summary>The steps of a list, and what may go on for them: every tool and potion, or only what doesn't get used up.</summary>
public sealed record QueueToolsAskDto(IReadOnlyList<QueueStepDto> Steps, bool Potions = true);

/// <summary>Something the queue would put on that isn't on now. Count: how many of one that gets used up, and Lasts: the hours that is (null: more than the step takes).</summary>
public sealed record QueueToolDto(ObjectRefDto Item, ObjectRefDto? Replaces, double? Count = null, double? Lasts = null);

/// <summary>For the step at Index: what to send along with it (Tools), what of that is new, and its hours with it on.</summary>
public sealed record QueueStepToolsDto(int Index, IReadOnlyList<QueueWornDto> Tools, IReadOnlyList<QueueToolDto> New, double Hours);

internal sealed partial class NextView
{
    /// <summary>
    /// The best of what you own for each skill's toolbelt, for what each step is for: a step for an item is measured by how many of those an hour it
    /// brings, one for a level by its XP. Steps that nothing helps aren't in it. Empty without a save.
    /// </summary>
    public IReadOnlyList<QueueStepToolsDto> ToolsFor(QueueToolsAskDto asked)
    {
        if (save?.Current is not { } current || calc.State is not { } state || asked.Steps is not { Count: > 0 and <= 500 }) return [];
        lock (_gate) return PassFor(current, state).ToolsFor(asked);
    }

    private sealed partial class Pass
    {
        private const double Better = 1.001;

        /// <summary>A toolbelt filled for one row: what is in each slot, and the row with it.</summary>
        private sealed record Belt(IReadOnlyDictionary<string, (string Item, bool Stack)> On, CalcRowDto Row, IReadOnlyDictionary<string, string?> Options);

        private readonly Dictionary<string, Belt?> belts = new(StringComparer.Ordinal);

        public IReadOnlyList<QueueStepToolsDto> ToolsFor(QueueToolsAskDto asked)
        {
            var steps = asked.Steps;
            // What the list makes, or needs to have at its end, stays in the bank. So does what it uses up as a material.
            var hands = new HashSet<string>(steps.Select(s => s.Item).OfType<string>(), StringComparer.Ordinal);
            foreach (var s in steps.Where(s => s.Fight is null))
                if (RowOf(s) is { } r) hands.UnionWith(NextMath.Spends(r).Select(c => c.Item));
            var spent = new Dictionary<string, double>(StringComparer.Ordinal);
            var found = new List<QueueStepToolsDto>();
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                if (s.Fight is not null || Passive(s.Skill) || CalcView.SkillKeys.FirstOrDefault(k => k.Key == s.Skill).Entity is not { } entity || RowOf(s) is not { } now) continue;
                var slots = calc.ToolbeltSlotsOf?.Invoke(entity) ?? [];
                var wearing = slots.Where(x => x.Current is not null).ToDictionary(x => x.Id, x => (Item: x.Current!, Count: (double)(x.Quantity ?? 1)), StringComparer.Ordinal);
                double Count(string item) => bank.GetValueOrDefault(item) + wearing.Values.Where(w => w.Item.Id == item).Sum(w => w.Count) - spent.GetValueOrDefault(item);
                var measure = Measure(s);
                var without = new HashSet<string>(hands, StringComparer.Ordinal);
                without.UnionWith(spent.Keys.Where(k => Count(k) < 1));
                string key = $"{s.Skill}|{s.Row}|{s.Stop}|{s.Item}|{asked.Potions}|{string.Join(",", without.Order(StringComparer.Ordinal))}";
                if (!belts.TryGetValue(key, out var best)) belts[key] = best = BestBelt(s.Skill, s.Row, now, slots, measure, asked.Potions, without);
                if (best is null) continue;

                // Without the ones that get used up, for when they are.
                var stacks = best.On.Where(o => o.Value.Stack).ToList();
                double rate = measure(best.Row), plain = rate;
                double? lasts = null;
                var counts = new Dictionary<string, (double Count, double? Lasts)>(StringComparer.Ordinal);
                foreach (var (_, (item, _)) in stacks)
                {
                    double uses = NextMath.UsesOf(best.Row, item), have = Count(item);
                    double? of = uses > 0 ? have / uses : null;
                    counts[item] = (have, of);
                    if (of is { } h && !(lasts <= h)) lasts = h;
                }
                double was = measure(now), work = s.Hours * was;
                double hours = was > 0 && rate > 0 ? work / rate : s.Hours;
                if (lasts is { } l && l < hours && was > 0)
                {
                    var options = best.Options.ToDictionary(o => o.Key, o => stacks.Any(x => "tb:" + x.Key == o.Key) ? null : o.Value, StringComparer.Ordinal);
                    foreach (var (slot, _) in stacks) options["tb:" + slot] = null;
                    plain = calc.Table(s.Skill, options)?.Rows.FirstOrDefault(r => r.Id == s.Row) is { } bare ? measure(bare) : was;
                    hours = plain > 0 ? l + Math.Max(0, work - rate * l) / plain : hours;
                }
                foreach (var (_, (item, _)) in stacks)
                    spent[item] = spent.GetValueOrDefault(item) + Math.Min(Count(item), NextMath.UsesOf(best.Row, item) * hours);

                var on = wearing.Values.Select(w => w.Item.Id).ToHashSet(StringComparer.Ordinal);
                found.Add(new QueueStepToolsDto(i,
                    best.On.Select(o => (o.Key, o.Value.Stack, Ref: lk.Ref("Item", o.Value.Item))).Select(o => new QueueWornDto(o.Key, o.Ref.Id, o.Ref.Name ?? o.Ref.Id, o.Stack, o.Ref.Icon)).ToList(),
                    best.On.Where(o => !on.Contains(o.Value.Item)).Select(o => new QueueToolDto(lk.Ref("Item", o.Value.Item), wearing.TryGetValue(o.Key, out var had) ? had.Item : null,
                        o.Value.Stack ? counts[o.Value.Item].Count : null, o.Value.Stack && counts[o.Value.Item].Lasts is { } x && x < hours ? x : null)).ToList(),
                    hours));
            }
            return found;
        }

        private CalcRowDto? RowOf(QueueStepDto s) => Table(s.Skill)?.Rows.FirstOrDefault(r => r.Id == s.Row);

        /// <summary>What a step gets done in an hour, in what it counts.</summary>
        private Func<CalcRowDto, double> Measure(QueueStepDto s) => r =>
        {
            double rate = s.Stop switch
            {
                "gain" when s.Item is { } item && NextMath.Makes(r, item) is > 0 and var made => made,
                "xp" or "level" => NextMath.Value(r, "xp"),
                "out" => NextMath.Profit(r, v.Sell) is > 0 and var profit ? profit : NextMath.Value(r, "xp"),
                _ => NextMath.ActionsPerHour(r),
            };
            return NextMath.MaterialHours(r, new Stock(InBank, SafeWay, Crafts)) is { } wait ? rate / (1 + wait) : rate;
        };

        /// <summary>
        /// Slot after slot, the one that gets the most done. Between two that do the same, the one that brings more XP and gold, or spends less on it. One that would let you die, or that the row can't be done with, is out. Null: nothing to wear helps.
        /// </summary>
        private Belt? BestBelt(string key, string row, CalcRowDto now, IReadOnlyList<SimSlotDto> slots, Func<CalcRowDto, double> measure, bool potions, IReadOnlySet<string> without)
        {
            var on = new Dictionary<string, (string Item, bool Stack)>(StringComparer.Ordinal);
            var options = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var s in slots.Where(s => s is { Locked: null, Current: not null })) on[s.Id] = (s.Current!.Id, Stacks(s.Current.Id));
            var best = now;
            double Each(CalcRowDto r) => NextMath.ActionsPerHour(r) is > 0 and var n ? NextMath.Spends(r).Sum(c => c.PerHour) / n : 0;
            double Extra(CalcRowDto r) => (NextMath.Value(now, "xp") is > 0 and var xp ? NextMath.Value(r, "xp") / xp : 0) + (NextMath.Profit(now, v.Sell) is > 0 and var gp ? NextMath.Profit(r, v.Sell) / gp : 0)
                + (Each(now) is > 0 and var each ? 2 - Each(r) / each : 0);
            foreach (var slot in slots.Where(s => s.Locked is null))
            {
                string option = "tb:" + slot.Id;
                foreach (var c in slot.Choices)
                {
                    string id = c.Item.Id;
                    if (bank.GetValueOrDefault(id) <= 0 || without.Contains(id) || on.Values.Any(o => o.Item == id) || ToolbeltCap(lk.Data.Get("Item", id)) is not { } tb
                        || !tb.TryGetProperty("Bonuses", out var b) || b.ValueKind != System.Text.Json.JsonValueKind.Object || (!potions && UsedUp(tb)) || v.mastery.EquipBlock(id) is not null) continue;
                    var had = options.TryGetValue(option, out var before) ? (true, before) : (false, null);
                    options[option] = id;
                    if (calc.Table(key, options)?.Rows.FirstOrDefault(r => r.Id == row) is { } with && (with.Unlocked || !now.Unlocked) && (with.Risk != "deadly" || now.Risk == "deadly")
                        && (measure(with), measure(best)) is var (a, was) && (a > was * Better || (a >= was / Better && Extra(with) > Extra(best) * Better)))
                    {
                        best = with;
                        on[slot.Id] = (id, UsedUp(tb));
                    }
                    else if (had.Item1) options[option] = had.before;
                    else options.Remove(option);
                }
            }
            return on.Count == 0 ? null : new Belt(on, best, options);

            bool Stacks(string item) => ToolbeltCap(lk.Data.Get("Item", item)) is { } tb && UsedUp(tb);
        }
    }
}
