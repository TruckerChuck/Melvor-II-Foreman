using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host.GameQueue;

/// <summary>
/// Food a list runs out of, one per food. Skill: what eats it when it's gone ("Fights" for combat); Food null: that skill has none picked, or none left.
/// Need: what the whole list eats of it. Step: where it runs out, After: how many hours into it. Tight: it should just do, but a drop that takes
/// longer than usual would empty it. Other: a food in your bank that lasts (null: none does).
/// </summary>
public sealed record QueueFoodDto(string Skill, ObjectRefDto? Food, double Have, double Need, string Step, double After, bool Tight, QueueFoodPickDto? Other);

/// <summary>Longer: hours more than with the food picked now, which can have a bonus for the skill.</summary>
public sealed record QueueFoodPickDto(ObjectRefDto Food, double Have, double Need, double Longer);

/// <summary>What a list eats against what is in the bank.</summary>
internal sealed class QueueFood(CalcView calc, SimView sim, SaveWatcher? save, Lookups lk)
{
    /// <summary>A step that eats. Luck: how much of it more when its drops take longer than usual. All: until the food is gone, whatever there is.</summary>
    internal sealed record Meal(string Skill, string Step, string Food, double PerHour, double Hours, double Luck = 0, bool All = false);

    /// <summary>Where a food runs out. Have: with what the list makes of it on the way.</summary>
    internal sealed record Gone(Meal At, double After, double Have, double Need, bool Tight);

    /// <summary>The steps in order. Made: steps that make food instead (they take no hours here).</summary>
    internal static IReadOnlyList<Gone> Count(IReadOnlyList<(Meal? Eats, (string Item, double Amount)? Makes)> steps, IReadOnlyDictionary<string, long> bank)
    {
        var gone = new List<Gone>();
        foreach (string food in steps.Select(s => s.Eats?.Food).OfType<string>().Distinct())
        {
            double left = bank.GetValueOrDefault(food), have = left, need = 0, luck = 0;
            (Meal At, double After)? empty = null;
            Meal? last = null;
            foreach (var (eats, makes) in steps)
            {
                if (makes is { } m && m.Item == food) { left += m.Amount; have += m.Amount; }
                if (eats?.Food != food) continue;
                // It was asked to go on until this is gone: nothing left for the steps after it.
                if (eats.All) { left = 0; continue; }
                double eaten = eats.PerHour * eats.Hours;
                need += eaten;
                luck = Math.Max(luck, eaten * eats.Luck);
                if (empty is null && eaten > left) empty = (eats, eats.PerHour > 0 ? left / eats.PerHour : 0);
                left = Math.Max(0, left - eaten);
                last = eats;
            }
            if (empty is { } e) gone.Add(new Gone(e.At, e.After, have, need, false));
            else if (last is not null && luck > left) gone.Add(new Gone(last, last.Hours, have, need, true));
        }
        return gone;
    }

    /// <summary>A few drops can take much longer than their average; hundreds hardly. About 4 times in 5 it's done within this much more.</summary>
    internal static double Luck(string stop, double amount) => stop == "gain" ? Math.Max(0.05, 0.6 / Math.Sqrt(Math.Max(1, amount))) : 0.05;

    private const string Combat = "MelvorBase:Combat";

    /// <summary>started: how far the first step is already (0 to 1).</summary>
    public IReadOnlyList<QueueFoodDto> Check(IReadOnlyList<QueueStepDto> asked, double started = 0)
    {
        if (save?.Current is not { } file) return [];
        var bank = save.Bank;
        var tables = new Dictionary<(string Key, string? Food), Dictionary<string, CalcRowDto>>();
        Dictionary<string, CalcRowDto> Rows(string key, string? food)
        {
            if (!tables.TryGetValue((key, food), out var rows))
                tables[(key, food)] = rows = (calc.Table(key, food is null ? new Dictionary<string, string?>() : new Dictionary<string, string?> { ["eat"] = food })?.Rows ?? []).ToDictionary(r => r.Id, StringComparer.Ordinal);
            return rows;
        }
        string Name(string entity) => entity == Combat ? "Fights" : Skills.Name(entity);
        // A fight for a drop: as unlucky as the stock for it allows for.
        double Late(QueueStepDto s) => s is { Fight: "enemy", Item: { } drop } ? Math.Max(0.05, sim.QueueLate(s.Row, drop, s.Amount) - 1) : 0.05;
        string? Picked(string entity) => file.ReadSelectedFood(entity);

        // The steps that can hurt, with what they'd eat.
        var steps = asked.Where(s => !s.Then).Take(500).Select((s, i) =>
        {
            string? key = s.Fight is not null ? null : CalcView.SkillKeys.FirstOrDefault(k => k.Key == s.Skill || k.Entity == s.Skill).Key;
            string entity = s.Fight is not null ? Combat : key is null ? s.Skill : CalcView.SkillKeys.First(k => k.Key == key).Entity;
            double part = i == 0 ? 1 - Math.Clamp(started, 0, 1) : 1;
            return (Step: s, Key: key, Entity: entity, Part: part);
        }).ToList();
        var none = new List<QueueFoodDto>();
        var line = new List<(Meal? Eats, (string, double)? Makes)>();
        foreach (var (s, key, entity, part) in steps)
        {
            (string, double)? makes = s is { Stop: "gain", Item: { } item } && s.Fight is null ? (GameData.Qualify("MelvorBase", item), s.Amount * part) : null;
            Meal? eats = null;
            if (s.Fight is { } kind)
            {
                if (Picked(Combat) is { } food && sim.QueueFight(kind, s.Row, s.Set, s.Sets) is { FoodPerHour: > 0 } f)
                    eats = new Meal("Fights", s.Name, food, f.FoodPerHour, sim.QueueHours(s, f) * part, s.Stop == "actions" && kind == "slayer" ? 0.6 / Math.Sqrt(Math.Max(1, s.Amount)) : s.Stop == "gain" ? Late(s) : 0.05, s.Stop == "out");
            }
            else if (key is "thieving" or "agility" && Rows(key, null).GetValueOrDefault(s.Row) is { } row && row.Values.GetValueOrDefault("damage") is > 0)
            {
                if (Picked(entity) is { } food && bank.GetValueOrDefault(food) > 0 && row.Values.GetValueOrDefault("food") is { } perHour)
                    eats = new Meal(Name(entity), s.Name, food, perHour, s.Hours * part, Luck(s.Stop, s.Amount), s.Stop == "out");
                // Without food it isn't started at all: the first time it comes up is enough to say so.
                else if (none.All(n => n.Skill != Name(entity)))
                    none.Add(new QueueFoodDto(Name(entity), Picked(entity) is { } empty ? lk.Ref("Item", empty) : null, 0, 0, s.Name, 0, false, Better(entity, null)));
            }
            line.Add((eats, makes));
        }
        return [.. none, .. Count(line, bank).Select(g => new QueueFoodDto(g.At.Skill, lk.Ref("Item", g.At.Food), g.Have, g.Need, g.At.Step, g.After, g.Tight,
            Better(steps.First(s => s.Step.Name == g.At.Step && Name(s.Entity) == g.At.Skill).Entity, g.At.Food)))];

        // The food in the bank that lasts for everything this skill does in the list, and costs the least time; then the one there is most of.
        QueueFoodPickDto? Better(string entity, string? now)
        {
            var own = steps.Where(s => s.Entity == entity && s.Step.Stop != "out").ToList();
            double Heal(string id) => lk.Data.Get("Item", id) is { } f ? SurvivalInfo.FoodStats(new ModifierSet(), entity, f).HealPerFood : 1;
            // What another skill, or a fight, has picked is better left for that.
            var taken = CalcView.SkillKeys.Select(k => k.Entity).Append(Combat).Where(e => e != entity).Select(Picked).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var picks = new List<(string Id, double Have, double Need, double Longer)>();
            foreach (var (id, have) in bank)
            {
                if (id == now || have <= 0 || lk.Data.Get("Item", id) is not { } f || !Heals(f)) continue;
                double need = 0, longer = 0;
                foreach (var s in own)
                {
                    double luck = 1 + (s.Step is { Fight: not null, Stop: "gain" } ? Late(s.Step) : Luck(s.Step.Stop, s.Step.Amount));
                    if (s.Step.Fight is { } kind)
                    {
                        if (now is null || sim.QueueFight(kind, s.Step.Row, s.Step.Set, s.Step.Sets) is not { } fight) continue;
                        need += fight.FoodPerHour * sim.QueueHours(s.Step, fight) * s.Part * luck * Heal(now) / Heal(id);
                    }
                    else if (Rows(s.Key!, id).GetValueOrDefault(s.Step.Row) is { } row && row.Values.GetValueOrDefault("food") is { } perHour)
                    {
                        double was = Rows(s.Key!, null).GetValueOrDefault(s.Step.Row)?.Values.GetValueOrDefault("xp") ?? 0, xp = row.Values.GetValueOrDefault("xp") ?? 0;
                        double hours = s.Step.Hours * s.Part * (was > 0 && xp > 0 ? was / xp : 1);
                        need += perHour * hours * luck;
                        longer += hours - s.Step.Hours * s.Part;
                    }
                }
                // What another skill in the list eats of it isn't there for this one.
                double others = line.Where(l => l.Eats is { } e && e.Food == id && e.Skill != Name(entity)).Sum(l => l.Eats!.PerHour * l.Eats.Hours);
                if (need > 0 && need <= have - others) picks.Add((id, have, need, Math.Max(0, longer)));
            }
            var best = picks.OrderBy(p => Math.Round(p.Longer, 1)).ThenBy(p => taken.Contains(p.Id)).ThenByDescending(p => p.Have / p.Need).FirstOrDefault();
            return best.Id is null ? null : new QueueFoodPickDto(lk.Ref("Item", best.Id), best.Have, best.Need, best.Longer);
        }
    }

    private static bool Heals(GameObject item) => item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Food", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.Object && ActionCtx.Num(f, "BaseHealing") > 0;
}
