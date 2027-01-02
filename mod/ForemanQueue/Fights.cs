// Fights as something to do: one monster, a dungeon again and again, or a Slayer master's tasks as they come.
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Combat;

namespace ForemanQueue;

/// <summary>
/// The game goes on with a fight by itself: the same monster, the dungeon from the start, the next Slayer task when the master's own switch for
/// that is on. So this picks the fight, sees to it that it's still the right one, and says when it shouldn't go on.
/// </summary>
internal sealed class Fights(CombatEntity combat) : SkillActions
{
    /// <summary>A monster in its area, a dungeon, or a master (whatever the task is).</summary>
    public sealed record Target(CombatArea? Area = null, Enemy? Enemy = null, Dungeon? Dungeon = null, ActiveSlayerMaster? Master = null);

    public override object? Current => null;

    public override object? Find(Step step) => step.Fight switch
    {
        "enemy" => combat.Areas.ActiveAreas.Keys.OfType<CombatArea>().Where(a => step.Area is null || a.Id == step.Area)
            .SelectMany(a => a.Enemies.Where(e => e.Id == step.Row).Select(e => new Target(a, e))).OrderByDescending(t => Open(t.Area!)).FirstOrDefault(),
        "dungeon" => combat.Areas.ActiveAreas.Keys.OfType<Dungeon>().FirstOrDefault(d => d.Id == step.Row) is { } d ? new Target(Dungeon: d) : null,
        "slayer" => combat.SlayerTasks?.ActiveMasters.Values.FirstOrDefault(m => m.Data.Id == step.Row) is { } m ? new Target(Master: m) : null,
        _ => null,
    };

    private static bool Open(BaseCombatArea area) => area.UnlockRequirements?.AreMet != false;
    private static bool Open(Enemy enemy) => enemy.Requirements?.AreMet != false;

    public override bool IsOn(object target)
    {
        var (t, now) = ((Target)target, combat.Areas.CurrentArea?.Area);
        if (t.Dungeon is not null) return ReferenceEquals(now, t.Dungeon);
        if (now is not CombatArea || combat.Areas.SelectedEnemy is not { } enemy) return false;
        return t.Master is { } master ? ReferenceEquals(enemy, master.CurrentTask) : ReferenceEquals(enemy, t.Enemy) && ReferenceEquals(now, t.Area);
    }

    public override bool Same(object a, object b) => Equals(a, b);

    /// <summary>Only what a click could do: nothing in an area, or with a master, that isn't open to you.</summary>
    public override void Start(object target)
    {
        var t = (Target)target;
        if (Locked(t) is not null) return;
        if (t.Dungeon is { } dungeon) combat.Areas.SelectDungeon(dungeon);
        else if (t.Master is { } master)
        {
            if (master.CurrentTask is null) master.StartInitialTask();
            if (Locked(t) is not null || master.CurrentTask is not { } task || master.GetCurrentTaskArea(task) is not { } area) return;
            combat.Areas.SelectEnemy(area, task);
        }
        else combat.Areas.SelectEnemy(t.Area!, t.Enemy!);
        if (!combat.Action.IsStarted) combat.Action.TryStart();
    }

    /// <summary>Why it can't be fought at all (null: it can).</summary>
    public static string? Locked(Target t)
    {
        const string Closed = "isn't unlocked";
        if (t.Dungeon is { } dungeon) return Open(dungeon) ? null : Closed;
        if (t.Master is not { } master) return Open(t.Area!) && Open(t.Enemy!) ? null : Closed;
        if (master.Data.UnlockRequirements?.AreMet == false) return Closed;
        if (master.CurrentTask is not { } task) return null;
        return master.GetCurrentTaskArea(task) is { } area && Open(area) && Open(task) ? null : "the task is somewhere that isn't unlocked";
    }

    /// <summary>The fight's own set (null: it's fought in what the list was made with): for a master, the one for the monster it gives now.</summary>
    public static Outfit? SetFor(Target t, Step step) => t.Master?.CurrentTask is { } task && step.Sets?.GetValueOrDefault(task.Id) is { } its ? its : step.Set;

    /// <summary>With a set for each monster, the task has to be known before one is put on: the first one is taken, as Start would.</summary>
    public static void Take(Target t, Step step)
    {
        if (step.Sets is not null && t.Master is { CurrentTask: null } master && Locked(t) is null) master.StartInitialTask();
    }

    /// <summary>
    /// Puts a set on the way you would: into each slot from the bank, what was there back into the bank, then the attack style and the spell. Only
    /// what you own and can wear goes on, because the game itself does it. Null when it's all on, else what isn't.
    /// </summary>
    public string? Dress(Outfit set, DataManager data)
    {
        var slots = data.GetDataRegistryOutput<EquipmentSlot>();
        var items = data.GetDataRegistryOutput<Item>();
        IActiveEquipmentSlot? In(Worn w) => slots.TryGetObjectById(w.Slot, out var slot) && combat.Equipment.TryGetActiveSlot(slot, out var active) ? active : null;
        bool Is(Worn w) => In(w) is { } now ? w.Id is null ? now.IsEmpty || now.IsOccupied : !now.IsOccupied && now.Equipped?.Item.Id == w.Id : w.Id is null;
        // Arrows are on when none of them are left in the bank: what was made since goes on too.
        bool Full(Worn w) => Is(w) && !(w is { Stack: true, Id: { } id } && items.TryGetObjectById(id, out var item) && combat.ItemEquipping.Inventory.GetQuantity(item) > 0);
        // Nothing is touched when a part of it is gone: sold, or made into something better.
        foreach (var need in set.Gear.Where(w => w.Id is not null).GroupBy(w => w.Id!))
            if (!items.TryGetObjectById(need.Key, out var item) || combat.ItemEquipping.Inventory.GetQuantity(item) + combat.Equipment.GetEquippedQuantity(item) < need.Count())
                return $"you don't have {need.First().Name} any more";
        // Off first: a ring that goes to the other finger has to be in the bank.
        foreach (var w in set.Gear.Where(w => !Full(w)))
            if (In(w) is { IsEmpty: false, IsOccupied: false } now) combat.ItemEquipping.UnequipSlot(now.Slot);
        foreach (var w in set.Gear.Where(w => w.Id is not null && !Full(w)))
            if (In(w) is { } to && items.TryGetObjectById(w.Id!, out var item) && combat.ItemEquipping.Inventory.GetQuantity(item) is > 0 and var have)
                combat.ItemEquipping.EquipItem(item, w.Stack ? have : 1, to.Slot);
        if (set.Gear.FirstOrDefault(w => !Is(w)) is { } not) return not.Id is null ? "couldn't take everything off that isn't in the set" : $"couldn't put on {not.Name}";
        if (set.Stance is { } style && data.GetDataRegistryOutput<AttackStance>().TryGetObjectById(style, out var stance) && combat.Equipment.CurrentWeapon.Weapon.Type is { } type)
        {
            combat.Player.SetSelectedStance(type, stance);
            if (!ReferenceEquals(combat.Player.GetSelectedStance(type), stance)) return $"couldn't pick {stance.DisplayName}";
        }
        if (set.Spell is { } spell)
        {
            var (pick, state) = combat.MagicSpells.ActiveSpells.FirstOrDefault(s => s.Key.Id == spell);
            if (pick is null) return "couldn't pick its spell";
            if (!state.IsSelected) combat.MagicSpells.SelectSpell(pick);
        }
        return null;
    }

    /// <summary>What the fight counts on wearing: its own set, or what the list was made with.</summary>
    private static IEnumerable<Named> Wanted(Target t, Step step, Plan plan) =>
        SetFor(t, step) is { } set ? set.Gear.Where(w => w.Id is not null).Select(w => new Named { Id = w.Id!, Name = w.Name, Stack = w.Stack }) : plan.Gear;

    private bool Has(Named gear) => combat.Equipment.EquippedItems.Any(i => i.Id == gear.Id);

    /// <summary>All of that is on, but for arrows that ran out.</summary>
    public bool Wears(Target t, Step step, Plan plan) => Wanted(t, step, plan).All(g => g.Stack || Has(g));

    /// <summary>What Danger last found used up: an item, or "" for something it can't name.</summary>
    public string? Gone { get; private set; }

    /// <summary>
    /// Why it shouldn't go on (null: it can). Foreman works out which fights you live through, with what you wore then: so when you wear something
    /// else, when the arrows are gone, or when a task comes up that it didn't find safe, this is over.
    /// </summary>
    public string? Danger(Target t, Step step, Plan plan)
    {
        Gone = null;
        if (Locked(t) is { } locked) return locked;
        foreach (var gear in Wanted(t, step, plan))
            if (!Has(gear)) return (Gone = gear.Stack ? gear.Id : null) is not null ? $"out of {gear.Name}" : $"you took off {gear.Name}, so it isn't sure you'd live";
        if (combat.Player.GlobalHealth is { } hp && hp.Current * 2 < hp.Max && !(combat.Food.SelectedFood is { } food && combat.Food.Inventory.GetQuantity(food.Item) > 0))
        {
            Gone = combat.Food.SelectedFood?.Item.Id ?? "";
            return "out of food";
        }
        if (t.Master?.CurrentTask is not { } task || step.Safe.Any(s => s.Id == task.Id)) return null;
        return step.Risky.FirstOrDefault(r => r.Id == task.Id) is { } risky ? $"the next task is {risky.Name}, which could kill you" : "the next task isn't one that was checked";
    }

    /// <summary>What it is fighting, for a master.</summary>
    public static string? Doing(Target t, Step step) => t.Master?.CurrentTask is { } task && step.Safe.FirstOrDefault(s => s.Id == task.Id) is { } now ? now.Name : null;

    /// <summary>How far it is with the task or the run at hand, 0 to 1.</summary>
    public double Part(Target t)
    {
        var (done, of) = t.Master is { } m ? (m.TaskProgress, m.TaskLength) : t.Dungeon is not null && IsOn(t) ? (combat.Areas.CurrentProgress, combat.Areas.MaxProgress) : (0, 0);
        return of > 0 ? System.Math.Clamp((double)done / of, 0, 0.99) : 0;
    }
}
