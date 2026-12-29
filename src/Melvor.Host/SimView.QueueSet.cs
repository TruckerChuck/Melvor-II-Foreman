using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host.GameQueue;

namespace Melvor.Host;

/// <summary>
/// What to wear for a master's tasks: the set you have on (Worn) and the best single one you own (Best; null: yours is about as good), each with its
/// fight over everything the master gives, without prayers or potions. Net: kills an hour with the time it takes to make the food you eat counted in
/// (FoodHours: hours for one, from scratch). Each: another set for each monster it gives, by what that one is weak to (null: one set does as well),
/// with the fight over all of them in those, EachNet, and Tasks, what each is fought in.
/// </summary>
public sealed record QueueSetsDto(QueueFightDto Worn, QueueOutfitDto WornSet, double WornNet, QueueFightDto? Best, QueueOutfitDto? BestSet, double BestNet, ObjectRefDto? Food, double FoodHours,
    QueueFightDto? Each = null, double EachNet = 0, IReadOnlyList<QueueTaskSetDto>? Tasks = null);

/// <summary>What one monster of a master is fought in (Set null: what you wear), its kills an hour in that, and in what you wear.</summary>
public sealed record QueueTaskSetDto(ObjectRefDto Enemy, QueueOutfitDto? Set, double KillsPerHour, double WornKillsPerHour);

internal sealed partial class SimView
{
    public FoodView? Foods { get; set; }

    private readonly Dictionary<string, (string Key, QueueSetsDto Sets)> _sets = new(StringComparer.Ordinal);
    private readonly Lock _setsGate = new();
    /// <summary>A better set has to be this much better: less is only the simulation's noise, and not worth changing for.</summary>
    private const double WorthIt = 1.02, Same = 0.99;
    /// <summary>A set that shoots or casts has to last this long on the ammo and runes you have (or as long as the food of the one you wear).</summary>
    private const double SetHours = 8;

    /// <summary>What is in every slot you can use, as the save has it.</summary>
    private QueueOutfitDto WornOutfit()
    {
        var with = Bare(true);
        return Outfit(with.Loadout.Equipment, with.Loadout.StanceId, IsMagic(with.Loadout.StanceId) ? with.Loadout.SpellId : null);
    }

    private bool IsMagic(string? stance) => stance is not null && ActionCtx.Str(Data.Get("AttackStance", stance)?.Json ?? default, "CombatStyle") == "MelvorBase:Magic";

    private QueueOutfitDto Outfit(IReadOnlyDictionary<string, string> equipment, string? stance, string? spell)
    {
        var state = State;
        // A style the weapon doesn't have can't be picked in the game: the one the fight is worked out in instead.
        if (stance is not null && !CombatFight.Stances(Data, new CombatLoadout(equipment, null, null, [], null)).Contains(stance))
            stance = combat.Resolve(new CombatRequest(equipment.ToDictionary(StringComparer.Ordinal), stance, spell, [], null)).Loadout.StanceId;
        return new QueueOutfitDto(Data.OfType("EquipmentSlot").Where(s => state is null || lk.SlotLocked(s, state) is null).Select(s =>
        {
            string? id = equipment.GetValueOrDefault(s.Id);
            var item = id is null ? null : Item(id);
            return new QueueWornDto(s.Id, id, item?.Name ?? "", id is not null && IsAmmo(id), item?.Icon);
        }).ToList(), stance, spell, stance is null ? null : lk.Ref("AttackStance", stance).Name, spell is null ? null : lk.Ref("MagicSpell", spell).Name);
    }

    private bool IsAmmo(string id) => Data.Get("Item", id) is { } i && i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Equipment", out var e) && ActionCtx.Str(e, "AmmoType") is not null;

    /// <summary>What you can put on: in the bank or worn. What a saved loadout holds stays there.</summary>
    private Dictionary<string, long> CanWear()
    {
        var have = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (id, n) in Bank ?? new Dictionary<string, long>()) if (n > 0) have[id] = n;
        foreach (var s in save?.Current?.ReadEquipment()?.Slots ?? []) if (s.ItemId is not null && !s.IsOccupied) have[s.ItemId] = have.GetValueOrDefault(s.ItemId) + s.Quantity;
        return have;
    }

    /// <summary>Null: no such master. Kept until your levels, food or gear change.</summary>
    public QueueSetsDto? QueueSets(string masterId)
    {
        masterId = GameData.Qualify("MelvorBase", masterId);
        var mix = SlayerMix().FirstOrDefault(m => m.Master.Id == masterId);
        if (mix.Master is null) return null;
        var with = Bare(true);
        var have = CanWear();
        string key = Known(with, have) + "|" + string.Join(",", mix.Enemies.Select(e => e.Enemy.Id + e.Locked));
        lock (_setsGate) if (_sets.TryGetValue(masterId, out var known) && known.Key == key) return known.Sets;

        var food = with.Food is null ? null : Foods?.Get().Rows.FirstOrDefault(f => f.Item.Id == with.Food);
        double foodHours = food?.UnitHours ?? 0;
        double Net(QueueFightDto f) => f.KillsPerHour / (1 + f.FoodPerHour * foodHours);
        var worn = QueueMaster(mix, null);
        double wornNet = Net(worn);
        QueueFightDto? best = null;
        QueueOutfitDto? bestSet = null;
        double bestNet = wornNet * WorthIt;
        if (with.Food is not null)
            foreach (var set in SetsFor(mix, have, food?.HpPerHour))
            {
                var fight = QueueMaster(mix, set);
                // Never a set that's in more danger than the one you have on.
                if (!fight.Ok || fight.Foes!.Count(f => !f.Ok) > (worn.Ok ? worn.Foes!.Count(f => !f.Ok) : int.MaxValue)) continue;
                if (fight.LastsHours is { } lasts && fight.OutOf?.Id != with.Food && lasts < Math.Min(SetHours, worn.LastsHours ?? SetHours)) continue;
                if (Net(fight) > bestNet) (best, bestSet, bestNet) = (fight, set, Net(fight));
            }
        if (bestSet is not null)
        {
            (bestSet, best, bestNet) = OnlyWhatHelps(bestSet, best!, bestNet, with.Loadout.Equipment, have, kept =>
                QueueMaster(mix, kept) is { Ok: true } f && f.Foes!.Count(x => !x.Ok) <= best!.Foes!.Count(x => !x.Ok) ? (f, Net(f)) : null);
            if (Net(best!) < wornNet * WorthIt) (best, bestSet) = (null, null); else bestNet = Net(best!);
        }
        double one = best is null ? wornNet : bestNet;
        // And each monster in what beats that one best. A swap takes no time in the game, so any that helps does.
        var its = with.Food is null ? [] : mix.Enemies.Where(e => e.Locked is null).Select(e => GearFor(new QueueGearAskDto(e.Enemy.Id, Kills: 100), mix.Master.Id)).OfType<QueueGearDto>().ToList();
        var own = its.Where(g => g.BestSet is not null).ToDictionary(g => g.Id, g => g.BestSet!, StringComparer.Ordinal);
        var each = own.Count == 0 ? null : QueueMaster(mix, null, own);
        bool better = each is { Ok: true } && (Net(each) >= one * WorthIt || each.Foes!.Count(f => f.Ok) > (best ?? worn).Foes!.Count(f => f.Ok) || !(best ?? worn).Ok);
        var sets = new QueueSetsDto(worn, WornOutfit(), wornNet, best, bestSet, one, with.Food is null ? null : Item(with.Food), foodHours,
            better ? each : null, better ? Net(each!) : one, !better ? null : its.Select(g => new QueueTaskSetDto(lk.Ref("Enemy", g.Id) with { Icon = Data.Get("Enemy", g.Id)?.Icon }, g.BestSet, g.Best?.KillsPerHour ?? g.Worn.KillsPerHour, g.Worn.KillsPerHour)).ToList());
        lock (_setsGate) _sets[masterId] = (key, sets);
        return sets;
    }

    /// <summary>
    /// A set with only what makes a difference: a slot goes back to what you have on when that's about as good (an empty glove slot never is a gain).
    /// </summary>
    private (QueueOutfitDto Set, QueueFightDto Fight, double Net) OnlyWhatHelps(QueueOutfitDto set, QueueFightDto fight, double net, IReadOnlyDictionary<string, string> mine,
        IReadOnlyDictionary<string, long> have, Func<QueueOutfitDto, (QueueFightDto Fight, double Net)?> works)
    {
        foreach (var slot in set.Gear.Where(g => g.Id != mine.GetValueOrDefault(g.Slot) && mine.ContainsKey(g.Slot)).Select(g => g.Slot).ToList())
        {
            var gear = set.Gear.Where(g => g.Id is not null).ToDictionary(g => g.Slot, g => g.Id!, StringComparer.Ordinal);
            gear[slot] = mine[slot];
            if (gear.Values.GroupBy(id => id).Any(g => have.GetValueOrDefault(g.Key) < g.Count()) || Blocked(gear)) continue;
            var kept = Outfit(gear, set.Stance, set.Spell);
            if (works(kept) is not { } now || now.Net < net * Same) continue;
            (set, fight, net) = (kept, now.Fight, Math.Max(net, now.Net));
        }
        return (set, fight, net);
    }

    /// <summary>Something in the set needs a slot that something else is in (a two-handed sword and a shield).</summary>
    private bool Blocked(IReadOnlyDictionary<string, string> gear) => gear.Values.Any(id => Data.Get("Item", id) is { } i && i.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment") is var e
        && e.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array && o.EnumerateArray().Any(s => s.GetString() is { } slot && gear.ContainsKey(slot)));

    private bool IsGear(string id) => Data.Get("Item", id) is { } i && i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Equipment", out _);

    private IEnumerable<QueueOutfitDto> SetsFor((SlayerMaster Master, List<(GameObject Enemy, GameObject Area, string? Locked)> Enemies, List<string> Blocked) mix, Dictionary<string, long> have, double? hpPerHour) =>
        SetsFor(mix.Enemies.Where(e => e.Locked is null).Select(e => (e.Enemy, e.Area)).ToList(), have, new TrainingObjective([TrainingObjective.Slayer]) { HealedPerHour = hpPerHour }, mix.Master.Id);

    /// <summary>
    /// The best few of each style over the fights (one kill of each in turn), by the objective's XP an hour with the food counted in. The toolbelt
    /// stays as it is, and there are no prayers, potions or imbuements: they run out, and the queue doesn't pick them. masterId: they are its tasks.
    /// style, stance: only those. bigHitAt: by the hits of at least that much instead.
    /// </summary>
    private List<QueueOutfitDto> SetsFor(IReadOnlyList<(GameObject Enemy, GameObject Area)> fights, Dictionary<string, long> have, TrainingObjective objective, string? masterId = null,
        string? style = null, string? stance = null, int? bigHitAt = null)
    {
        if (fights.Count == 0) return [];
        var pins = LockedSlotPins();
        var belt = Bare(masterId is not null).Toolbelt;
        foreach (var (slot, _) in ToolbeltSlots(CombatFight.Entity)) pins[CombatOptimizer.ToolbeltPrefix + slot] = belt.GetValueOrDefault(slot);
        var input = PrepareOptimizer(new OptimizeRequest("", null, "owned", false, pins, null, null, null, "none", "none"), fights[0].Enemy, fights[0].Area).Input;
        input = input with { Copies = have, Slots = input.Slots.Select(s => s.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal) ? s : s with { Pool = s.Pool.Where(have.ContainsKey).ToList() }).ToList() };
        var pool = PreparedOptimizerPool.Build(input);
        var fight = PreparedFight.Build(Data, fights[0].Enemy, fights[0].Area, fights.Count == 1 ? null : fights.Select(f => new MixFight(f.Enemy, f.Area)).ToList());
        var targets = fights.ToDictionary(f => f.Enemy.Id, _ => (IReadOnlyList<string>)(masterId is null ? [] : [masterId]), StringComparer.Ordinal);
        var found = new List<QueueOutfitDto>();
        foreach (var one in new[] { "MelvorBase:Melee", "MelvorBase:Ranged", "MelvorBase:Magic" }.Where(x => style is null || x == style))
            try
            {
                var r = CombatOptimizer.Find(pool, fight, new OptimizerSearchOptions(input.Pinned, input.Start, Stance: stance, Style: one, SlayerTargets: masterId is null ? null : targets,
                    Objective: bigHitAt is null ? objective : null, BigHitAt: bigHitAt, StartStance: input.StartStance, StartSpell: input.StartSpell, FinalKills: 600, FinalTop: 4));
                found.AddRange(r.Best.Take(2).Select(b => Outfit(b.Equipment, b.Stance, IsMagic(b.Stance) ? b.Spell : null)));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        return found;
    }
}
