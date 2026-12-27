using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record AwayItemDto(ObjectRefDto Item, double Quantity);

/// <summary>A skill's levels over the time away (combat trains several).</summary>
public sealed record AwaySkillDto(ObjectRefDto Skill, int FromLevel, int ToLevel, double Xp);

/// <summary>
/// What you're doing now, left running. Hours: how long it lasts (less than asked when OutOf runs out first); Deadly: it can
/// kill you, which stops it; Note: why there is no estimate. For a fight, OutOfHave and OutOfNeed: how many you have of what runs out
/// and how many the whole time takes (Worn: the ammo you're wearing, not the bank), and PrayerHours: how long the prayer points last
/// when that's less (the fight goes on without them).
/// </summary>
public sealed record AwayNowDto(string Name, string? Icon, string Activity, double Hours, double? Kills, IReadOnlyList<AwaySkillDto> Skills,
    IReadOnlyList<AwayItemDto> Items, ObjectRefDto? OutOf, bool Deadly, string? Note = null, double? Runs = null,
    double? OutOfHave = null, double? OutOfNeed = null, bool Worn = false, double? PrayerHours = null);

/// <summary>Something to leave running: what it brings over the whole time, how long your materials last, and how often it is done in an hour.</summary>
public sealed record AwayRowDto(string Id, string Name, string? Icon, ObjectRefDto Skill, string SkillKey, int LevelRequired, double Hours, bool RunsOut, double Xp, double Gp, double ActionsPerHour);

public sealed record AwayDto(double Hours, AwayNowDto? Now, IReadOnlyList<AwayRowDto> Best);

/// <summary>"While you're away": the current activity projected over some hours, and what would do most in that time.</summary>
internal sealed class AwayView(Lookups lk, SaveWatcher? save, CalcView calc, LiveView live)
{
    /// <summary>The most the game catches up on when you open it again.</summary>
    public const double MaxHours = 24;
    private const int Shown = 12;
    private const int ItemsShown = 8;
    private static readonly IReadOnlyDictionary<string, string?> None = new Dictionary<string, string?>();

    private static ObjectRefDto SkillRef(string entity) => new(entity, "Skill", Skills.Name(entity), Skills.Icon(entity));

    /// <param name="skill">Calculator key to rank by its XP; null ranks everything by GP.</param>
    public AwayDto? Get(double hours, string? skill)
    {
        if (save?.Current is null || calc.State is null) return null;
        hours = Math.Clamp(double.IsFinite(hours) ? hours : 0, 0, MaxHours);
        return new AwayDto(hours, Now(hours), Best(hours, skill));
    }

    private double Bank(string item) => save?.Bank.GetValueOrDefault(item) ?? 0;

    /// <summary>How much of a currency you have; no limit when the save can't say.</summary>
    private double Wallet(string currency)
    {
        try { return save?.Current?.ReadWallet() is { Count: > 0 } w ? w.GetValueOrDefault(currency) : double.PositiveInfinity; }
        catch (Exception e) when (e is IOException or InvalidDataException) { return double.PositiveInfinity; }
    }

    private AwayNowDto? Now(double hours)
    {
        if (live.Get() is not { Kind: not "idle" } l) return null;
        string name = l.ActionName ?? l.EntityName;
        AwayNowDto Without(string why) => new(name, l.ActionIcon ?? l.EntityIcon, l.EntityName, 0, null, [], [], null, false, why);
        if (l.Activity is not { } row) return Without("The calculators don't cover what you're doing, so there is no estimate.");
        if (l.Skill is "farming" or "ranching") return Without($"{l.EntityName} runs on its own timers, so there is no estimate.");
        if (l.Kind == "combat") return Fight(l, row, hours);
        if (l.Skill is not { } key || l.EntityId is not { } entity || calc.State is not { } state) return Without("There is no estimate for this.");

        var rows = new Dictionary<int, CalcRowDto?>();
        CalcRowDto? At(int level)
        {
            if (rows.TryGetValue(level, out var r)) return r;
            if (level <= l.Level) return rows[level] = row;
            var who = state.With(xp: new Dictionary<string, double>(state.Xp, StringComparer.Ordinal) { [entity] = ExperienceTable.XpForLevel(level) });
            return rows[level] = calc.Table(key, None, who)?.Rows.FirstOrDefault(x => x.Id == row.Id) ?? row;
        }
        var run = NextMath.Project(At, hours, l.Level, l.Xp, ExperienceTable.XpForLevel, Bank);
        return new AwayNowDto(name, l.ActionIcon ?? l.EntityIcon, l.EntityName, run.Hours, null,
            [new AwaySkillDto(SkillRef(entity), run.FromLevel, run.ToLevel, run.Xp)], Made(row, run.Made),
            run.OutOf is null ? null : lk.Ref("Item", run.OutOf), run.Deadly);
    }

    private AwayNowDto Fight(LiveDto l, CalcRowDto row, double hours)
    {
        // A fight stops without food, or without ammo: the stack you're wearing, which the bank doesn't show and doesn't fill up. It goes on
        // without prayer points or potions.
        var worn = (save?.Current?.ReadEquipment()?.Slots ?? []).Where(s => s.ItemId is not null && !s.IsOccupied)
            .GroupBy(s => s.ItemId!).ToDictionary(g => g.Key, g => (double)g.Sum(s => s.Quantity), StringComparer.Ordinal);
        bool Ammo(ItemRateDto c) => c.When == "used" && worn.ContainsKey(c.Item.Id);
        var limit = row.Costs.Where(c => c.PerHour > 0 && (c.When == "eaten" || Ammo(c)))
            .Select(c => (Cost: c, Have: Ammo(c) ? worn[c.Item.Id] : Bank(c.Item.Id))).OrderBy(c => c.Have / c.Cost.PerHour).FirstOrDefault();
        double lasts = limit.Cost is null ? hours : Math.Min(hours, limit.Have / limit.Cost.PerHour);
        bool stops = limit.Cost is not null && lasts < hours - 1e-6;
        double? prayers = row.Costs.FirstOrDefault(c => c.When == "prayers" && c.PerHour > 0) is { } p && Wallet(p.Item.Id) / p.PerHour is var h && h < lasts - 1e-6 ? h : null;
        var skills = (l.SkillXp ?? []).Select(s => new AwaySkillDto(SkillRef(s.Entity), s.Level,
            Math.Max(s.Level, ExperienceTable.LevelFromXp(s.Xp + s.XpPerHour * lasts, 99)), s.XpPerHour * lasts)).ToList();
        return new AwayNowDto(l.ActionName ?? l.EntityName, l.ActionIcon ?? l.EntityIcon, l.EntityName, lasts, NextMath.Value(row, "kills") * lasts, skills,
            Made(row, row.Items.Where(i => double.IsFinite(i.PerHour)).GroupBy(i => i.Item.Id).ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour) * lasts, StringComparer.Ordinal)),
            stops ? limit.Cost!.Item : null, row.Risk == "deadly", Runs: row.Values.ContainsKey("runs") ? NextMath.Value(row, "runs") * lasts : null,
            OutOfHave: stops ? limit.Have : null, OutOfNeed: stops ? limit.Cost!.PerHour * hours : null, Worn: stops && Ammo(limit.Cost!), PrayerHours: prayers);
    }

    /// <summary>What it made, the most valuable first.</summary>
    private List<AwayItemDto> Made(CalcRowDto row, IReadOnlyDictionary<string, double> made)
    {
        var refs = row.Items.GroupBy(i => i.Item.Id).ToDictionary(g => g.Key, g => g.First().Item, StringComparer.Ordinal);
        return made.Where(kv => kv.Value >= 0.5 && refs.ContainsKey(kv.Key))
            .OrderByDescending(kv => kv.Value * (kv.Key == MoneyView.GoldPieces ? 1 : MoneyView.SellGp(lk.Data, kv.Key)))
            .Take(ItemsShown).Select(kv => new AwayItemDto(refs[kv.Key], kv.Value)).ToList();
    }

    private List<AwayRowDto> Best(double hours, string? skill)
    {
        var list = new List<AwayRowDto>();
        foreach (var (key, entity) in CalcView.SkillKeys.Where(s => s.Key is not ("farming" or "ranching") && (skill is null || s.Key == skill)))
            foreach (var r in calc.Table(key, None)?.Rows.Where(NextMath.LeaveRunning) ?? [])
            {
                double lasts = r.Costs.Where(c => c.Item.Type == "Item" && c.PerHour > 0 && !NextMath.IsTool(c)).GroupBy(c => c.Item.Id)
                    .Select(g => Bank(g.Key) / g.Sum(c => c.PerHour)).DefaultIfEmpty(hours).Min();
                double runs = Math.Min(hours, lasts);
                if (runs < 0.05) continue;
                list.Add(new AwayRowDto(r.Id, r.Name, r.Icon, SkillRef(entity), key, r.LevelRequired, runs, runs < hours - 0.01,
                    NextMath.Value(r, "xp") * runs, NextMath.Profit(r, i => MoneyView.SellGp(lk.Data, i)) * runs, NextMath.ActionsPerHour(r)));
            }
        return list.OrderByDescending(x => skill is null ? x.Gp : x.Xp).Take(Shown).ToList();
    }
}
