// Fights as something to do: one monster, a dungeon again and again, or a Slayer master's tasks as they come.
using System.Linq;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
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

    /// <summary>
    /// Why it shouldn't go on (null: it can). Foreman works out which fights you live through, with what you wore then: so when you wear something
    /// else, when the arrows are gone, or when a task comes up that it didn't find safe, this is over.
    /// </summary>
    public string? Danger(Target t, Step step, Plan plan)
    {
        if (Locked(t) is { } locked) return locked;
        foreach (var gear in plan.Gear)
            if (!combat.Equipment.EquippedItems.Any(i => i.Id == gear.Id)) return gear.Stack ? $"out of {gear.Name}" : $"you took off {gear.Name}, so it isn't sure you'd live";
        if (combat.Player.GlobalHealth is { } hp && hp.Current * 2 < hp.Max && !(combat.Food.SelectedFood is { } food && combat.Food.Inventory.GetQuantity(food.Item) > 0))
            return "out of food";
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
