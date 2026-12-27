using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host.GameQueue;

namespace Melvor.Host;

/// <summary>
/// What to wear for a master's tasks: the set you have on (Worn) and the best single one you own (Best; null: yours is about as good), each with its
/// fight over everything the master gives, without prayers or potions. Net: kills an hour with the time it takes to make the food you eat counted in
/// (FoodHours: hours for one, from scratch).
/// </summary>
public sealed record QueueSetsDto(QueueFightDto Worn, QueueOutfitDto WornSet, double WornNet, QueueFightDto? Best, QueueOutfitDto? BestSet, double BestNet, ObjectRefDto? Food, double FoodHours);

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
        string key = string.Join("|", JsonSerializer.Serialize(with.Levels), with.Food, with.Loadout.StanceId, with.Loadout.SpellId, string.Join(",", with.Loadout.Equipment.OrderBy(kv => kv.Key).Select(kv => kv.Value)),
            string.Join(",", mix.Enemies.Select(e => e.Enemy.Id + e.Locked)), string.Join(",", have.Keys.Where(IsGear).Order(StringComparer.Ordinal)));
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
        // Only what makes a difference: a slot goes back to what you have on when that's about as good (an empty glove slot never is a gain).
        if (bestSet is not null)
        {
            var mine = with.Loadout.Equipment;
            foreach (var slot in bestSet.Gear.Where(g => g.Id != mine.GetValueOrDefault(g.Slot) && mine.ContainsKey(g.Slot)).Select(g => g.Slot).ToList())
            {
                var gear = bestSet!.Gear.Where(g => g.Id is not null).ToDictionary(g => g.Slot, g => g.Id!, StringComparer.Ordinal);
                gear[slot] = mine[slot];
                if (gear.Values.GroupBy(id => id).Any(g => have.GetValueOrDefault(g.Key) < g.Count()) || Blocked(gear)) continue;
                var kept = Outfit(gear, bestSet.Stance, bestSet.Spell);
                var fight = QueueMaster(mix, kept);
                if (!fight.Ok || fight.Foes!.Count(f => !f.Ok) > best!.Foes!.Count(f => !f.Ok) || Net(fight) < bestNet * Same) continue;
                (best, bestSet, bestNet) = (fight, kept, Math.Max(bestNet, Net(fight)));
            }
            if (Net(best!) < wornNet * WorthIt) (best, bestSet) = (null, null); else bestNet = Net(best!);
        }
        var sets = new QueueSetsDto(worn, WornOutfit(), wornNet, best, bestSet, best is null ? wornNet : bestNet, with.Food is null ? null : Item(with.Food), foodHours);
        lock (_setsGate) _sets[masterId] = (key, sets);
        return sets;
    }

    /// <summary>Something in the set needs a slot that something else is in (a two-handed sword and a shield).</summary>
    private bool Blocked(IReadOnlyDictionary<string, string> gear) => gear.Values.Any(id => Data.Get("Item", id) is { } i && i.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment") is var e
        && e.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array && o.EnumerateArray().Any(s => s.GetString() is { } slot && gear.ContainsKey(slot)));

    private bool IsGear(string id) => Data.Get("Item", id) is { } i && i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Equipment", out _);

    /// <summary>
    /// The best few of each style over the whole mix, by Slayer XP an hour with the food counted in. The toolbelt stays as it is, and there are no
    /// prayers, potions or imbuements: they run out, and the queue doesn't pick them.
    /// </summary>
    private IEnumerable<QueueOutfitDto> SetsFor((SlayerMaster Master, List<(GameObject Enemy, GameObject Area, string? Locked)> Enemies, List<string> Blocked) mix, Dictionary<string, long> have, double? hpPerHour)
    {
        var fights = mix.Enemies.Where(e => e.Locked is null).ToList();
        if (fights.Count == 0) return [];
        var pins = LockedSlotPins();
        var belt = Bare(true).Toolbelt;
        foreach (var (slot, _) in ToolbeltSlots(CombatFight.Entity)) pins[CombatOptimizer.ToolbeltPrefix + slot] = belt.GetValueOrDefault(slot);
        var input = PrepareOptimizer(new OptimizeRequest("", null, "owned", false, pins, null, null, null, "none", "none"), fights[0].Enemy, fights[0].Area).Input;
        input = input with { Copies = have, Slots = input.Slots.Select(s => s.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal) ? s : s with { Pool = s.Pool.Where(have.ContainsKey).ToList() }).ToList() };
        var pool = PreparedOptimizerPool.Build(input);
        var fight = PreparedFight.Build(Data, fights[0].Enemy, fights[0].Area, fights.Select(f => new MixFight(f.Enemy, f.Area)).ToList());
        var targets = fights.ToDictionary(f => f.Enemy.Id, _ => (IReadOnlyList<string>)[mix.Master.Id], StringComparer.Ordinal);
        var objective = new TrainingObjective([TrainingObjective.Slayer]) { HealedPerHour = hpPerHour };
        var found = new List<QueueOutfitDto>();
        foreach (var style in new[] { "MelvorBase:Melee", "MelvorBase:Ranged", "MelvorBase:Magic" })
            try
            {
                var r = CombatOptimizer.Find(pool, fight, new OptimizerSearchOptions(input.Pinned, input.Start, Style: style, SlayerTargets: targets, Objective: objective,
                    StartStance: input.StartStance, StartSpell: input.StartSpell, FinalKills: 600, FinalTop: 4));
                found.AddRange(r.Best.Take(2).Select(b => Outfit(b.Equipment, b.Stance, IsMagic(b.Stance) ? b.Spell : null)));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        return found;
    }
}
