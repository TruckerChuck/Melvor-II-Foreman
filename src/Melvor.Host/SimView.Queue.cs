using System.Collections.Concurrent;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host.GameQueue;

namespace Melvor.Host;

/// <summary>A fight for the queue in the game. Kind: "enemy", "dungeon" or "slayer" (Id: the master).</summary>
public sealed record QueueFightRefDto(string Kind, string Id);

/// <summary>A monster a master can give: Ok when you live through it with what you wear, else Why not.</summary>
public sealed record QueueFoeDto(ObjectRefDto Enemy, int CombatLevel, bool Ok, string? Why);

/// <summary>
/// Whether a fight can be left to the queue: Ok when you live through it with the gear you wear and the food you picked, without prayers and
/// potions (those run out), else Why not. Rates are per hour (GpPerHour: with what the drops sell for). MaxHit: the hardest hit, EatsAt: the HP
/// the game eats at. LastsHours: how long until OutOf, the food or the ammo, is gone (null: it isn't used up). Foes: for a master, what it can give,
/// and Task what it gives now. Uses: everything it uses up, by the hour.
/// </summary>
public sealed record QueueFightDto(string Kind, string Id, string Name, string? Icon, bool Ok, string? Why, double KillsPerHour = 0, double RunsPerHour = 0,
    double XpPerHour = 0, double SlayerXpPerHour = 0, double GpPerHour = 0, int MaxHit = 0, int EatsAt = 0, double? LastsHours = null, ObjectRefDto? OutOf = null, double FoodPerHour = 0,
    IReadOnlyList<QueueFoeDto>? Foes = null, string? Area = null, ObjectRefDto? Task = null, int TaskLeft = 0, IReadOnlyList<QueueUseDto>? Uses = null);

/// <summary>Something a fight uses up (food, arrows, runes), an hour, and how many there are for it.</summary>
public sealed record QueueUseDto(ObjectRefDto Item, double PerHour, double Have);

/// <summary>What a plan can go on with when it's done: what makes the most gold over Hours, the masters you unlocked, and the dungeons you live through.</summary>
public sealed record QueueThenDto(double Hours, IReadOnlyList<AwayRowDto> Money, IReadOnlyList<QueueFightDto> Slayer, IReadOnlyList<QueueFightDto> Dungeons);

internal sealed partial class SimView
{
    private readonly ConcurrentDictionary<(string Sig, string Fight), CombatView.LiveFight?> _queued = new();
    private readonly Queue<string> _queuedFor = new();
    private readonly Lock _queuedGate = new();

    /// <summary>What you wear, with nothing that runs out on its own: no prayers, no potions.</summary>
    private CombatView.Resolved Bare(bool onTask, QueueOutfitDto? set = null)
    {
        var potions = ToolbeltSlots(CombatFight.Entity).Where(s => ActionCtx.Str(s.Slot.Json, "FitsType") == PotionSlotType).ToDictionary(s => s.Id, _ => (string?)null, StringComparer.Ordinal);
        var worn = save?.Current?.ReadToolbelts().GetValueOrDefault(CombatFight.Entity)?.Where(s => s.Value.Quantity > 1).Select(s => s.Key) ?? [];
        foreach (var slot in worn) potions[slot] = null;
        var bare = combat.Resolve(new CombatRequest(set?.Gear.Where(g => g.Id is not null).ToDictionary(g => g.Slot, g => g.Id!), set?.Stance, set?.Spell, [], null,
            Imbuement: set is null ? null : "none", SlayerTask: onTask), potions);
        // The tasks there are now come and go: only "on task", for a master, counts.
        return bare with { SlayerTasks = new Dictionary<string, List<SlayerTask>>(), Loadout = bare.Loadout with { SlayerTargets = new Dictionary<string, IReadOnlyList<string>>() } };
    }

    /// <summary>One fight tried out; kept until your levels, gear or food change.</summary>
    private CombatView.LiveFight? Tried(GameObject target, GameObject? area, bool onTask, CombatView.Resolved with)
    {
        string signature = CombatView.Signature(new CombatRequest(null, null, null, null, null), with with { Loadout = with.Loadout with { SlayerTask = false } }, null);
        // A few sets at a time: what you wear, and the ones tried against it.
        lock (_queuedGate)
            if (!_queuedFor.Contains(signature))
            {
                _queuedFor.Enqueue(signature);
                if (_queuedFor.Count > 40) { string old = _queuedFor.Dequeue(); foreach (var k in _queued.Keys.Where(k => k.Sig == old)) _queued.TryRemove(k, out _); }
            }
        return _queued.GetOrAdd((signature, $"{target.Id}|{area?.Id}|{onTask}"), _ => combat.Try(target, area, with));
    }

    /// <summary>Why it isn't one to leave running (null: it is).</summary>
    private static string? Danger(CombatView.LiveFight? fight, CombatView.Resolved with, int eatsAt)
    {
        if (with.Food is null) return "Pick a food for fights in the game first";
        if (fight is null) return "Foreman can't work this one out";
        double Of(string key) => fight.Row.Values.GetValueOrDefault(key) ?? 0;
        if (Of("kills") <= 0 && Of("runs") <= 0) return "You can't beat it with what you're wearing";
        if (Of("deaths") > 0 || fight.Row.Risk == "deadly") return Of("maxhit") >= eatsAt ? $"It can kill you: it hits up to {Of("maxhit"):0}, and you eat at {eatsAt - 1} HP" : "It can kill you";
        return null;
    }

    public IReadOnlyList<QueueFightDto> QueueFights(IReadOnlyList<QueueFightRefDto> asked) => asked.Take(200).Select(f => QueueFight(f.Kind, f.Id, null)).OfType<QueueFightDto>().ToList();

    /// <summary>Null: there is no such fight.</summary>
    public QueueFightDto? QueueFight(string kind, string id, QueueOutfitDto? set) => QueueFight(kind, id, set, null);

    /// <summary>sets: for a master, what each of its monsters is fought in (one that isn't in it: set).</summary>
    public QueueFightDto? QueueFight(string kind, string id, QueueOutfitDto? set, IReadOnlyDictionary<string, QueueOutfitDto>? sets)
    {
        id = GameData.Qualify("MelvorBase", id);
        return kind switch
        {
            "slayer" => SlayerMix().FirstOrDefault(m => m.Master.Id == id) is { Master: not null } mix ? QueueMaster(mix, set, sets) : null,
            "dungeon" => Data.Get("Dungeon", id) is { } d ? QueueOne(kind, d, d, Unlocked(State, d), set) : null,
            "enemy" => Data.Get("Enemy", id) is { } e && FightArea(State, id) is { } area ? QueueOne(kind, e, area, Unlocked(State, area) && Meets(e), set) : null,
            _ => null,
        };
    }

    private bool Meets(GameObject enemy) =>
        State is not { } state || !enemy.Json.TryGetProperty("Requirements", out var rq) || rq.ValueKind != System.Text.Json.JsonValueKind.Array || state.AllMet(rq) != false;

    private QueueFightDto QueueOne(string kind, GameObject target, GameObject area, bool open, QueueOutfitDto? set = null, bool onTask = false)
    {
        var with = Bare(onTask, set);
        int eats = combat.EatsAt(with);
        var fight = open ? Tried(target, area, onTask, with) : null;
        string? why = !open ? "You haven't unlocked it" : Danger(fight, with, eats);
        string? icon = kind == "dungeon" ? DungeonEnemies(target).LastOrDefault()?.Icon ?? target.Icon : target.Icon;
        var dto = new QueueFightDto(kind, target.Id, target.DisplayName ?? target.Id, icon, why is null, why, EatsAt: eats, Area: kind == "enemy" ? area.Id : null);
        return fight is null ? dto : Rates(dto, [(fight, 1)], with, set is not null);
    }

    private QueueFightDto QueueMaster((SlayerMaster Master, List<(GameObject Enemy, GameObject Area, string? Locked)> Enemies, List<string> Blocked) mix, QueueOutfitDto? set,
        IReadOnlyDictionary<string, QueueOutfitDto>? sets = null)
    {
        var with = Bare(true, set);
        int eats = combat.EatsAt(with);
        // Each monster in its own set, where it has one.
        var own = mix.Enemies.Select(e => sets?.GetValueOrDefault(e.Enemy.Id) is { } its ? Bare(true, its) : with).ToList();
        var tried = new CombatView.LiveFight?[mix.Enemies.Count];
        Parallel.For(0, tried.Length, i => { if (mix.Enemies[i].Locked is null) tried[i] = Tried(mix.Enemies[i].Enemy, mix.Enemies[i].Area, true, own[i]); });
        var foes = mix.Enemies.Select((e, i) =>
        {
            string? why = e.Locked is { } l ? char.ToUpperInvariant(l[0]) + l[1..] : Danger(tried[i], own[i], combat.EatsAt(own[i]));
            return new QueueFoeDto(lk.Ref("Enemy", e.Enemy.Id) with { Icon = e.Enemy.Icon }, enemies.CombatLevel(e.Enemy), why is null, why);
        }).ToList();
        var task = (save?.Current?.ReadSlayerTasks() ?? []).FirstOrDefault(t => GameData.Qualify("MelvorBase", t.MasterId) == mix.Master.Id && t.EnemyId is not null);
        string? now = task?.EnemyId is { } id ? GameData.Qualify("MelvorBase", id) : null;
        var foe = foes.FirstOrDefault(f => f.Enemy.Id == now);
        string? why = with.Food is null ? "Pick a food for fights in the game first"
            : !foes.Any(f => f.Ok) ? $"Everything it can give you could kill you with {(sets is { Count: > 0 } ? "what you have" : "what you're wearing")}"
            : foe is { Ok: false } ? $"Your task is {foe.Enemy.Name}. {foe.Why}" : null;
        var dto = new QueueFightDto("slayer", mix.Master.Id, lk.Ref("SlayerMaster", mix.Master.Id).Name ?? mix.Master.Id, mix.Master.Icon, why is null, why, EatsAt: eats, Foes: foes,
            Task: now is null ? null : lk.Ref("Enemy", now), TaskLeft: task is null ? 0 : Math.Max(0, task.Length - task.Progress));
        // As many kills of each in the long run, so the time goes to the slow ones.
        var part = foes.Select((f, i) => (Foe: f, Fight: tried[i])).Where(x => x.Foe.Ok).Select(x => (x.Fight!, 1 / Math.Max(1e-6, x.Fight!.Row.Values.GetValueOrDefault("kills") ?? 0))).ToList();
        return part.Count == 0 ? dto : Rates(dto, part, with, set is not null || sets is { Count: > 0 });
    }

    /// <summary>The rates over fights that each take their share of the time, and what runs out first: food from the bank, ammo as worn.</summary>
    private QueueFightDto Rates(QueueFightDto dto, IReadOnlyList<(CombatView.LiveFight Fight, double Time)> parts, CombatView.Resolved with, bool set)
    {
        double all = parts.Sum(p => p.Time);
        double Of(Func<CombatView.LiveFight, double> rate) => parts.Sum(p => rate(p.Fight) * p.Time) / all;
        double Value(CombatView.LiveFight f, string key) => f.Row.Values.GetValueOrDefault(key) ?? 0;
        var bank = save?.Current is null ? null : save.Bank;
        var worn = (save?.Current?.ReadEquipment()?.Slots ?? []).Where(s => s.ItemId is not null && !s.IsOccupied).GroupBy(s => s.ItemId!)
            .ToDictionary(g => g.Key, g => (double)g.Sum(s => s.Quantity), StringComparer.Ordinal);
        // Ammo you wear isn't filled up from the bank. In a set the queue puts on, all of it goes on. Runes come from the bank.
        double Have(string item) => set || !worn.ContainsKey(item) ? worn.GetValueOrDefault(item) + (bank?.GetValueOrDefault(item) ?? 0) : worn[item];
        var used = parts.SelectMany(p => p.Fight.Row.Used.Select(u => (u.Item.Id, u.PerHour * p.Time / all))).GroupBy(x => x.Id)
            .Select(g => (Item: g.Key, PerHour: g.Sum(x => x.Item2))).Where(x => x.Item != with.Food && Data.Get("Item", x.Item) is not null).Select(x => (x.Item, x.PerHour, Have: Have(x.Item))).ToList();
        if (with.Food is { } food && Of(f => f.FoodPerHour) is > 0 and var eaten) used.Add((food, eaten, bank?.GetValueOrDefault(food) ?? 0));
        var first = used.Where(u => u.PerHour > 0).OrderBy(u => u.Have / u.PerHour).FirstOrDefault();
        return dto with
        {
            KillsPerHour = Of(f => Value(f, "kills")), RunsPerHour = Of(f => Value(f, "runs")), XpPerHour = Of(f => Value(f, "xp")),
            SlayerXpPerHour = Of(f => f.XpBySkill.GetValueOrDefault("MelvorBase:Slayer")),
            GpPerHour = Of(f => Value(f, "gp") + f.Row.Drops.Where(d => d.Item.Id != MoneyView.GoldPieces).Sum(d => d.PerHour * MoneyView.SellGp(Data, d.Item.Id))),
            MaxHit = (int)parts.Max(p => Value(p.Fight, "maxhit")),
            FoodPerHour = with.Food is null ? 0 : Of(f => f.FoodPerHour),
            LastsHours = first.Item is null ? null : first.Have / first.PerHour, OutOf = first.Item is null ? null : lk.Ref("Item", first.Item),
            Uses = used.Where(u => u.PerHour > 0).Select(u => new QueueUseDto(lk.Ref("Item", u.Item), u.PerHour, u.Have)).ToList(),
        };
    }

    /// <summary>About how long a fight's step takes. Slayer tasks: the average of what the master gives, by your Slayer level.</summary>
    internal double QueueHours(QueueStepDto step, QueueFightDto fight)
    {
        if (step.Hours > 0) return step.Hours;
        if (step.Stop == "level" && fight.SlayerXpPerHour > 0) return Math.Max(0, ExperienceTable.XpForLevel((int)step.Amount) - (State?.Xp.GetValueOrDefault(SlayerEntity) ?? 0)) / fight.SlayerXpPerHour;
        if (step.Stop != "actions" || fight.KillsPerHour <= 0) return 0;
        if (fight.Kind != "slayer") return fight.RunsPerHour > 0 ? step.Amount / fight.RunsPerHour : step.Amount / fight.KillsPerHour;
        int shortest = SlayerMix().FirstOrDefault(m => m.Master.Id == fight.Id).Master?.BaseTaskLength ?? 0;
        return step.Amount * (shortest + 1.5 * (State?.Level(SlayerEntity) ?? 1)) / fight.KillsPerHour;
    }

    /// <summary>How many times longer than its average a fight for a drop can take (see <see cref="DropOdds.Unlucky"/>).</summary>
    internal double QueueLate(string enemyId, string itemId, double amount) =>
        Data.Get("Enemy", GameData.Qualify("MelvorBase", enemyId)) is { } enemy && DropOdds.Of(enemy, GameData.Qualify("MelvorBase", itemId)) is { } odds ? odds.Unlucky(amount) : 1;

    private const string SlayerEntity = "MelvorBase:Slayer";

    /// <summary>What to go on with when a plan is done. Dungeons only the ones you live through; masters all you unlocked, with what they'd give.</summary>
    public QueueThenDto QueueThen(AwayView away, double hours)
    {
        var money = away.Get(hours, null)?.Best ?? [];
        // The best few, and at least one that never runs out: something always goes on.
        var shown = money.Take(6).ToList();
        if (shown.All(m => m.RunsOut) && money.FirstOrDefault(m => !m.RunsOut) is { } endless) shown.Add(endless);
        var masters = SlayerMix().Select(m => QueueMaster(m, null)).ToList();
        var dungeons = Data.OfType("Dungeon").Where(d => Unlocked(State, d)).ToList();
        var tried = new QueueFightDto[dungeons.Count];
        Parallel.For(0, tried.Length, i => tried[i] = QueueOne("dungeon", dungeons[i], dungeons[i], true));
        return new QueueThenDto(hours, shown, masters, tried.Where(d => d.Ok).OrderByDescending(d => d.GpPerHour).ToList());
    }

    /// <summary>A set the page asks for, as it is now: the names are looked up here. Null: you don't have all of it any more.</summary>
    public QueueOutfitDto? QueueOutfit(QueueOutfitDto? asked)
    {
        if (asked is null) return WornOutfit();
        var gear = asked.Gear.Where(g => g.Id is not null).ToDictionary(g => g.Slot, g => g.Id!, StringComparer.Ordinal);
        var have = CanWear();
        return gear.Values.GroupBy(id => id).Any(g => have.GetValueOrDefault(g.Key) < g.Count()) ? null : Outfit(gear, asked.Stance, asked.Spell);
    }

    /// <summary>What you wear now, for the queue to see that it's still so when it fights. Stack: used up, like arrows.</summary>
    public IReadOnlyList<(string Id, string Name, bool Stack)> QueueGear() =>
        (save?.Current?.ReadEquipment()?.Slots ?? []).Where(s => s.ItemId is not null && !s.IsOccupied).DistinctBy(s => s.ItemId)
        .Select(s => (s.ItemId!, lk.Ref("Item", s.ItemId!).Name ?? s.ItemId!, s.Quantity > 1)).ToList();
}
