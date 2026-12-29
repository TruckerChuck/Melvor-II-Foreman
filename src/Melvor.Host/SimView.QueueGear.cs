using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host.GameQueue;

namespace Melvor.Host;

/// <summary>
/// A monster a plan fights, to find the gear for. Style, Stance: only those count (a guild task that names them). MinHit: only hits of at least that
/// much count. Trains: it is fought for this skill's XP, not for kills. Kills: about how many, for whether arrows and runes last.
/// </summary>
public sealed record QueueGearAskDto(string Id, string? Style = null, string? Stance = null, int? MinHit = null, string? Trains = null, double Kills = 0);

/// <summary>
/// What to fight a monster in. Worn: with what you have on (Fits: that counts for what was asked). Best, BestSet: the best set you can put on, from the
/// bank and what you wear (null: yours is about as good, or nothing else is safe). Rate: per hour, the kills or the skill's XP; Net: with the time to
/// make the food, arrows and runes it uses counted in.
/// </summary>
public sealed record QueueGearDto(string Id, QueueFightDto Worn, bool Fits, double WornRate, double WornNet, QueueFightDto? Best = null, QueueOutfitDto? BestSet = null, double BestRate = 0, double BestNet = 0);

/// <summary>The gear for a plan's fights, and what you wear now.</summary>
public sealed record QueueGearsDto(QueueOutfitDto Worn, IReadOnlyList<QueueGearDto> Fights);

internal sealed partial class SimView
{
    private readonly Dictionary<string, (string Key, QueueGearDto Gear)> _gear = new(StringComparer.Ordinal);

    /// <summary>The gear for each of a plan's fights.</summary>
    public QueueGearsDto QueueGears(IReadOnlyList<QueueGearAskDto> asked) => new(WornOutfit(), asked.Take(100).Select(a => GearFor(a, null)).OfType<QueueGearDto>().ToList());

    /// <summary>
    /// The gear for one monster (null: there is no such fight). masterId: as this master's task. Kept until your levels, food or gear change.
    /// </summary>
    internal QueueGearDto? GearFor(QueueGearAskDto ask, string? masterId)
    {
        string id = GameData.Qualify("MelvorBase", ask.Id);
        if (Data.Get("Enemy", id) is not { } enemy || FightArea(State, id) is not { } area) return null;
        bool open = Unlocked(State, area) && Meets(enemy), onTask = masterId is not null;
        var with = Bare(onTask);
        var have = CanWear();
        string key = $"{Known(with, have)}|{open}", asks = $"{id}|{ask.Style}|{ask.Stance}|{ask.MinHit}|{ask.Trains}|{Math.Ceiling(Math.Log2(1 + ask.Kills))}|{masterId}";
        lock (_setsGate) if (_gear.TryGetValue(asks, out var known) && known.Key == key) return known.Gear;

        QueueFightDto Fight(QueueOutfitDto? set) => QueueOne("enemy", enemy, area, open, set, onTask);
        double Rate(QueueFightDto f, QueueOutfitDto? set) => ask.Trains is not { } skill ? f.KillsPerHour
            : open && Tried(enemy, area, onTask, Bare(onTask, set)) is { } fight ? fight.XpBySkill.GetValueOrDefault(skill) : 0;
        double Net(QueueFightDto f, QueueOutfitDto? set) => Rate(f, set) / (1 + MakingHours(f, enemy, area, onTask, set));

        var worn = Fight(null);
        bool fits = Counts(ask, with, enemy, area);
        double wornNet = worn.Ok && fits ? Net(worn, null) : 0;
        var answer = new QueueGearDto(id, worn, fits, Rate(worn, null), wornNet);
        if (open && with.Food is not null)
        {
            var objective = new TrainingObjective([ask.Trains ?? TrainingObjective.Hitpoints]) { HealedPerHour = Foods?.Get().Rows.FirstOrDefault(f => f.Item.Id == with.Food)?.HpPerHour };
            // The set, when it's safe, counts for what was asked, and what it uses up lasts or can be made.
            (QueueFightDto Fight, double Net)? Works(QueueOutfitDto set) =>
                Counts(ask, Bare(onTask, set), enemy, area) && Fight(set) is { Ok: true } f && Lasts(f, enemy, area, onTask, set, ask.Kills) ? (f, Net(f, set)) : null;
            (QueueOutfitDto Set, QueueFightDto Fight, double Net)? best = null;
            string? style = ask.Style ?? (ask.Stance is { } s ? ActionCtx.Str(Data.Get("AttackStance", s)?.Json ?? default, "CombatStyle") : null);
            // The best arrows can be the ones you have a handful of: without those too, for the ones that last.
            var left = new Dictionary<string, long>(have, StringComparer.Ordinal);
            for (int round = 0; round < 3; round++)
            {
                var few = new HashSet<string>(StringComparer.Ordinal);
                foreach (var set in SetsFor([(enemy, area)], left, objective, masterId, round == 0 ? style : "MelvorBase:Ranged", ask.Stance, ask.MinHit))
                {
                    if (Works(set) is { } found && found.Net > (best?.Net ?? wornNet * WorthIt)) best = (set, found.Fight, found.Net);
                    if (set.Gear.FirstOrDefault(g => g.Stack) is { Id: { } ammo } && Fight(set) is { Ok: true } f && f.Uses?.FirstOrDefault(u => u.Item.Id == ammo) is { } use
                        && use.Have < use.PerHour * Hours(f, ask.Kills)) few.Add(ammo);
                }
                if (few.Count == 0) break;
                foreach (string ammo in few) left.Remove(ammo);
            }
            if (best is { } b)
            {
                // Hits of at least so much: what the search found, because the kills don't say how often it does.
                if (ask.MinHit is null) b = OnlyWhatHelps(b.Set, b.Fight, b.Net, with.Loadout.Equipment, have, Works);
                if (b.Net >= wornNet * WorthIt && !Same(b.Set, with)) answer = answer with { Best = b.Fight, BestSet = b.Set, BestRate = Rate(b.Fight, b.Set), BestNet = b.Net };
            }
        }
        lock (_setsGate)
        {
            if (_gear.Count > 400) _gear.Clear();
            _gear[asks] = (key, answer);
        }
        return answer;

        static bool Same(QueueOutfitDto set, CombatView.Resolved with) =>
            set.Stance == with.Loadout.StanceId && set.Gear.All(g => g.Id == with.Loadout.Equipment.GetValueOrDefault(g.Slot));
    }

    /// <summary>What a search depends on: your levels, your food, what you wear and what you could.</summary>
    private string Known(CombatView.Resolved with, IReadOnlyDictionary<string, long> have) => string.Join("|", System.Text.Json.JsonSerializer.Serialize(with.Levels), with.Food, with.Loadout.StanceId, with.Loadout.SpellId,
        string.Join(",", with.Loadout.Equipment.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value)),
        // A few arrows more or less don't matter, running out of them does.
        string.Join(",", have.Where(kv => IsGear(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}:{(kv.Value < 10 ? kv.Value : 10 * (long)Math.Log2(kv.Value))}")));

    /// <summary>A fight in this counts for what was asked: its style and stance, the skill it trains, and hits that are big enough.</summary>
    private bool Counts(QueueGearAskDto ask, CombatView.Resolved with, GameObject enemy, GameObject area)
    {
        string? stance = with.Loadout.StanceId;
        if (ask.Stance is not null && stance != ask.Stance) return false;
        if (ask.Style is not null && ActionCtx.Str(Data.Get("AttackStance", stance ?? "")?.Json ?? default, "CombatStyle") != ask.Style) return false;
        if (ask.Trains is { } skill && !new TrainingObjective([skill]).Allows(Data, stance ?? "")) return false;
        return ask.MinHit is not { } big || CombatFight.Fight(Data, enemy, with.Levels, with.Loadout, with.Mods, area, 0) is { } f && f.EnemyHp >= big && f.PlayerMaxDamage >= big;
    }

    /// <summary>What an hour of the fight uses up: food, arrows and runes.</summary>
    private IEnumerable<(string Item, double PerHour)> Uses(QueueFightDto f, GameObject enemy, GameObject area, bool onTask, QueueOutfitDto? set)
    {
        var with = Bare(onTask, set);
        if (with.Food is { } food && f.FoodPerHour > 0) yield return (food, f.FoodPerHour);
        foreach (var u in Tried(enemy, area, onTask, with)?.Row.Used ?? [])
            if (u.Item.Id != with.Food && u.PerHour > 0) yield return (u.Item.Id, u.PerHour);
    }

    /// <summary>Hours it takes to make what an hour of the fight uses up.</summary>
    private double MakingHours(QueueFightDto f, GameObject enemy, GameObject area, bool onTask, QueueOutfitDto? set) =>
        Uses(f, enemy, area, onTask, set).Sum(u => u.PerHour * (Foods?.UnitHours(u.Item) ?? 0));

    /// <summary>
    /// The gear there is (bank, worn, saved outfits; two of a ring count) and the food that's picked, for what's searched with it to be kept until that
    /// changes. Not how many arrows, or every fight would be a change.
    /// </summary>
    internal string GearKey()
    {
        var have = CanWear();
        foreach (var slot in (save?.Current?.ReadEquipment()?.Loadouts.Values ?? []).SelectMany(l => l))
            if (slot.ItemId is not null && !slot.IsOccupied) have[slot.ItemId] = have.GetValueOrDefault(slot.ItemId) + 1;
        return save?.Current?.ReadSelectedFood(CombatFight.Entity) + ":" + string.Join(",", have.Where(kv => IsGear(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}{(kv.Value > 1 && !IsAmmo(kv.Key) ? "*2" : "")}"));
    }

    private static double Hours(QueueFightDto f, double kills) => Math.Min(SetHours, kills > 0 && f.KillsPerHour > 0 ? kills / f.KillsPerHour : SetHours);

    /// <summary>What it uses up and you can't make is there for all of it, or for a night.</summary>
    private bool Lasts(QueueFightDto f, GameObject enemy, GameObject area, bool onTask, QueueOutfitDto? set, double kills)
    {
        double hours = Hours(f, kills);
        var have = CanWear();
        return Uses(f, enemy, area, onTask, set).All(u => u.Item == Bare(onTask, set).Food || Foods?.UnitHours(u.Item) is not null || have.GetValueOrDefault(u.Item) >= u.PerHour * hours);
    }
}
