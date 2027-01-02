using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.Characters;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.MasteryGuild;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Core;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Thieving;
using GamesByMalcs.Melvor2.Localization;
using Godot;

namespace ForemanQueue;

/// <summary>
/// Does a plan's steps one after another, on the game's own tick, so it goes on while the game catches up on time away. It only ever
/// starts and stops actions, the way clicking them does: levels, materials and time are all the game's own.
/// Tick can come from another thread (time away is worked out in the background): everything is behind one lock, and nothing here
/// touches the screen. The other way round too: the window's thread only says what it wants, and it is done on the next tick. Stopping a
/// fight while the game is halfway through a tick of it on the other thread breaks that tick, and the game then never gets past loading.
/// </summary>
public sealed class Runner
{
    private readonly object _lock = new();
    private Game? _game;
    private Plan? _plan;
    private Progress _now = new();
    private Live? _live;
    private string _text = "";
    private string _state = "idle";
    /// <summary>Just started or loaded: the step at hand is begun again, whatever is going on in the game.</summary>
    private bool _fresh;

    /// <summary>How the step at hand hurts: the HP before, and the most one tick has taken.</summary>
    private int _hp, _worst;
    /// <summary>How often the step at hand was started again by itself.</summary>
    private int _again;
    /// <summary>A Slayer task was finished: the game may have gone on to another monster by itself.</summary>
    private bool _moved;
    /// <summary>Put the fight's set on again: another task came up, or there are more arrows now.</summary>
    private bool _redress;
    /// <summary>The set that was put on last.</summary>
    private Outfit? _on;
    /// <summary>What you had changed was put back for this fight.</summary>
    private bool _back;
    private int _look;
    private int _beat;
    /// <summary>What it left you doing when the plan was done.</summary>
    private Live? _after;
    /// <summary>What the window wants stopped: on the next tick, never in the middle of one.</summary>
    private Live? _stop;
    /// <summary>How far the step at hand is, worked out on the tick: the window can't look in the bank while the other thread fills it.</summary>
    private double _share;
    private int _measured, _beats;
    /// <summary>The game's time: now, or in the time away as far as it has got.</summary>
    private DateTime _clock = DateTime.UtcNow;
    /// <summary>How long a tick is, in milliseconds.</summary>
    private double _tick = 1000.0 / 60;

    /// <summary>The step at hand in the game: its skill, what to do, and the item it is for. Food: what the skill eats, for the skills that can hurt.</summary>
    private sealed record Live(GameEntity Entity, ActionComponent Skill, SkillActions Actions, object Target, ExperienceComponent? Xp, Item? Item, FoodComponent? Food, Step Step, List<ActiveMasteryGuildTask> Tasks)
    {
        public bool HasFood => Food?.SelectedFood is { } food && Food.Inventory.GetQuantity(food.Item) > 0;
        public bool On => Skill.IsStarted && Actions.IsOn(Target);
        public bool Ready => Actions.Ready(Target, Step);
        public string? Short => Actions.Short(Target, Step);
        /// <summary>How far its guild tasks are: 1 for one that is done.</summary>
        public List<double> Done => [.. Tasks.Select(t => t.IsComplete ? 1 : Math.Clamp(t.ActiveGoal?.ProgressPercent ?? t.ConditionGoal?.ProgressPercent ?? 0, 0, 0.999999))];
        public bool AllDone => Tasks.All(t => t.IsComplete);
        public double Have => Item is not null && Skill is IInventoryWalletComponent w ? w.Inventory.GetQuantity(Item) : 0;
    }

    /// <summary>Goes up with every change, for the panel.</summary>
    public int Version { get; private set; }

    // ---- the game ----

    public void Bind(Game game)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_game, game)) return;
            Unbind();
            if (typeof(Game).GetField("<TickingEntities>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic) is not { } field
                || field.GetValue(game) is not List<ITickingEntity> ticking)
                throw new InvalidOperationException("this game version works differently (no list of what ticks)");
            // A new list, not a change to the old one: the game may be going through it right now.
            field.SetValue(game, new List<ITickingEntity>(ticking) { new Ticker(this) });
            _game = game;
            _clock = game.LoadedSaveTimestamp.ToUniversalTime();
            if (typeof(Game).Assembly.GetType("GamesByMalcs.Melvor2.Core.Constants")?.GetField("TickInterval", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is IConvertible ms && ms.ToDouble(null) is >= 1 and <= 1000 and var tick) _tick = tick;
            Listen(true);
            Say("idle", "");
        }
    }

    public void Unbind()
    {
        lock (_lock)
        {
            Listen(false);
            (_game, _plan, _live, _after, _stop, _now, _share) = (null, null, null, null, null, new Progress(), 0);
            Say("idle", "");
        }
    }

    public bool Bound { get { lock (_lock) return _game is not null; } }

    // ---- the plan ----

    /// <summary>A new plan, or the one there was when the game last saved (<paramref name="from"/>).</summary>
    public void Load(Plan plan, Progress? from = null)
    {
        lock (_lock)
        {
            if (_game is null) return;
            StopOurs();
            _live = _after = null;
            _share = 0;
            _plan = plan;
            _now = from?.Copy() ?? new Progress { PlanId = plan.Id, Began = _clock };
            if (_now.At > plan.Steps.Count || _now.Jobs.Any(j => j.Step < 0 || j.Step >= plan.Steps.Count)) _now = new Progress { PlanId = plan.Id };
            if (from is null && plan.Start) Go();
            else if (_now.Running) { _fresh = true; _live = Find(plan.Steps.ElementAtOrDefault(_now.Jobs.LastOrDefault()?.Step ?? _now.At)); Say("running", ""); }
            else
            {
                if (_now.At >= plan.Steps.Count) _after = plan.Steps.Where(s => s.Fight is null).Select(Find).FirstOrDefault(l => l is { On: true });
                Say(_now.At >= plan.Steps.Count ? "done" : "paused", _now.At == 0 ? "Ready. Press Start." : "Paused.");
            }
        }
    }

    public void Go()
    {
        lock (_lock)
        {
            if (_plan is null || _game is null || _plan.Steps.Count == 0) return;
            if (_now.At >= _plan.Steps.Count) _now = new Progress { PlanId = _plan.Id, Began = _clock };
            _now.Running = _fresh = true;
            _now.Died = false;
            _after = null;
            Say("running", "");
        }
    }

    public void Pause(string why = "Paused.")
    {
        lock (_lock)
        {
            StopOurs();
            _now.Running = false;
            Say("paused", why);
        }
    }

    public void Skip()
    {
        lock (_lock)
        {
            if (_plan is null || _now.At >= _plan.Steps.Count) return;
            StopOurs();
            _now.Jobs.Clear();
            End("skipped");
            if (!_now.Running) Say(_now.At >= _plan.Steps.Count ? "done" : "paused", "Paused.");
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            StopOurs();
            (_plan, _live, _after, _now, _share) = (null, null, null, new Progress(), 0);
            Say("idle", "");
        }
    }

    /// <summary>Where it has got to, to be kept with a save the game just made.</summary>
    public (Plan Plan, Progress Progress)? Snapshot()
    {
        lock (_lock) return _plan is null ? null : (_plan, _now.Copy());
    }

    public Plan? Current { get { lock (_lock) return _plan; } }

    public Status Status()
    {
        lock (_lock)
        {
            return new Status { Character = _game?.CharacterName, PlanId = _plan?.Id, Title = _plan?.Title ?? "", State = _state, Text = _text, At = _now.At, Count = _plan?.Steps.Count(s => !s.Then) ?? 0, Then = _plan?.Steps.ElementAtOrDefault(_now.At) is { Then: true } then ? then.Name : null, Ended = [.. _now.Ended], Began = _now.Began, Times = [.. _now.Times], Notes = [.. _now.Notes], Share = _share };
        }
    }

    // ---- the tick ----

    internal void Tick()
    {
        lock (_lock)
        {
            _clock = Away ? _clock.AddMilliseconds(_tick) : DateTime.UtcNow;
            if (_stop is { } stop)
            {
                _stop = null;
                if (stop.On) stop.Skill.TryStop(true);
            }
            Turn();
            Measure();
        }
    }

    /// <summary>A few times a second, and whenever something changes.</summary>
    private void Measure()
    {
        if (_measured == Version && ++_beats % 15 != 0) return;
        _measured = Version;
        _share = _now.Jobs is [{ Begun: true } job, ..] && (_now.Jobs.Count == 1 ? _live : Find(_plan?.Steps[job.Step])) is { } live ? Math.Clamp(Share(job, live), 0, 1) : 0;
    }

    private void Turn()
    {
        if (!_now.Running && _after is not null) After();
        if (!_now.Running || _plan is null || _game is null) return;
        _now.Spent += _tick;
        if (TimeUp()) { MoveOn(); Begin(); return; }
        if (!_fresh && _now.Jobs.LastOrDefault() is { Begun: true } job)
        {
            if ((_live ??= Find(_plan.Steps[job.Step])) is not { } live) End("isn't in this game version");
            // Never on with what killed you: it would again.
            else if (_now.Died && live.Food is not null) { live.Skill.TryStop(true); End("you died"); }
            else if (live.On && Starving(live)) { live.Skill.TryStop(true); Out(job, live, "stopped before it killed you: out of food", live.Food?.SelectedFood?.Item.Id); }
            // Another Slayer task, and another set for it: on before it is fought.
            else if (_moved && Swaps(job, live)) { if (live.Skill.IsStarted) live.Skill.TryStop(true); _redress = true; Begin(); return; }
            // Other gear on: back into what the fight counts on, rather than leave it out and lose the night over a sword.
            else if (Changed(job, live)) { live.Skill.TryStop(true); Begin(); return; }
            else if (Unsafe(job, live) is { } why) { live.Skill.TryStop(true); Out(job, live, why, ((Fights)live.Actions).Gone); }
            else if (live.On && live.Short is { } gone && !Reached(job, live)) { live.Skill.TryStop(true); RanOut(job, live, gone); }
            else if (live.On && !Reached(job, live))
            {
                if (!ForNothing(job, live)) return;
                live.Skill.TryStop(true);
                End("stopped: it doesn't count for your guild task the way it's set up");
            }
            else if (live.On)
            {
                // The same thing goes on: no need to stop it and lose what's under way.
                if (Find(Next()) is not { } next || next.Skill != live.Skill || !live.Actions.Same(next.Target, live.Target) || !next.Ready) live.Skill.TryStop(true);
                End(null);
            }
            else if (_moved && live.Actions is Fights && !Reached(job, live) && Try(live)) { _moved = false; return; }
            // The last task is done, and with a master whose own switch for the next one is off, the old monster is still there to fight.
            else if (_moved && live.Actions is Fights && live.Skill.IsStarted && Reached(job, live)) { _moved = false; live.Skill.TryStop(true); End(null); }
            else if (_game.ActionManager.HasActiveAction) { _now.Running = false; Say("paused", "Paused: you started something else."); return; }
            else if (Reached(job, live)) End(null);
            else if (Try(live))
            {
                // It could go on, so it was stopped by hand. While you're away nobody can.
                if (Away && ++_again <= 20) return;
                live.Skill.TryStop(true);
                if (Away) { End("kept stopping"); _fresh = false; Begin(); return; }
                _now.Running = false;
                Say("paused", "Paused: you stopped it.");
                return;
            }
            else RanOut(job, live);
        }
        _fresh = false;
        Begin();
    }

    /// <summary>The thread the game is played on. Time away is worked out on another one: nobody is there to stop anything by hand.</summary>
    public int? PlayedOn { get; set; }
    private bool Away => PlayedOn is { } played && played != System.Environment.CurrentManagedThreadId;

    /// <summary>What comes after the job at hand.</summary>
    private Step? Next() => _plan?.Steps.ElementAtOrDefault(_now.Jobs.Count > 1 ? _now.Jobs[^2].Step : _now.At + 1);

    /// <summary>The line at hand has had all the hours it gets. Not when what it is doing is there just now: that counts.</summary>
    private bool TimeUp() => _plan!.Steps.ElementAtOrDefault(_now.At) is { Limit: > 0, Then: false, Group: { } group } step && group == _now.Group && _now.Spent >= step.Limit * 3_600_000
        && !(_now.Jobs is [{ Begun: true } job] && _live is { } live && Reached(job, live));

    /// <summary>Leaves the rest of that line for what it is: one drop that won't come doesn't take the whole night.</summary>
    private void MoveOn()
    {
        var line = _plan!.Steps[_now.At];
        if (_live is { Skill.IsStarted: true } live) live.Skill.TryStop(true);
        _fresh = false;
        _now.Jobs.Clear();
        while (_plan.Steps.ElementAtOrDefault(_now.At) is { Then: false } step && step.Group == line.Group)
            End(FormattableString.Invariant($"moved on after {line.Limit:0.#} h"));
    }

    /// <summary>Starts the first thing from here on that can be.</summary>
    private void Begin()
    {
        // Every turn starts something, ends a step or goes back for materials, and going back takes progress each time: this is only a guard.
        for (int guard = 0; guard < 2000 && _plan is not null && _now.At < _plan.Steps.Count; guard++)
        {
            if (_now.Jobs.Count == 0)
            {
                string? group = _plan.Steps[_now.At].Group;
                if (group is null || group != _now.Group) (_now.Group, _now.Spent) = (group, 0);
                else if (TimeUp()) { MoveOn(); continue; }
                _now.Jobs.Add(new Job { Step = _now.At });
            }
            var job = _now.Jobs[^1];
            _live = Find(_plan.Steps[job.Step]);
            if (_live is not { } live) { End("isn't in this game version"); continue; }
            if (_now.Died && live.Food is not null) { End("skipped, because you died"); continue; }
            bool first = !job.Begun;
            if (first) (job.Had, job.Xp, job.Actions, job.Begun, job.From, job.Seen, job.SeenAt) = (live.Have, live.Xp?.Xp ?? 0, 0, true, live.Done, live.Done.Sum(), 0);
            if (!live.Step.Bait) BaitOff();
            (_hp, _worst, _again) = (Health?.Current ?? 0, 0, 0);
            if (Reached(job, live)) { End(null); continue; }
            _moved = false;
            if (job.Refill) (_redress, job.Refill) = (true, false);
            if (live.Actions is Fights) Fights.Take((Fights.Target)live.Target, live.Step);
            if (live.Actions is Fights dresser && Dress(dresser, (Fights.Target)live.Target, live.Step, first) is { } naked) { End(naked); continue; }
            if (live.Actions is Fights fights && fights.Danger((Fights.Target)live.Target, live.Step, _plan) is { } why) { Out(job, live, why, fights.Gone); continue; }
            if (live.Actions is not Fights && Belts.Put(live.Entity, live.Skill, live.Step.Tools, _game!.Data.GetDataRegistryOutput<Item>()) is { } note) Note($"{live.Step.Name}: {note}");
            if (live.Short is { } gone) { if (live.On) live.Skill.TryStop(true); RanOut(job, live, gone); continue; }
            if (!live.Ready)
            {
                if (live.On) live.Skill.TryStop(true);
                if (live.Actions.Prepare(live.Target, live.Step)) _now.Baited = live.Step.Row;
            }
            if (live.On || Try(live)) { Say("running", Doing(live, job)); return; }
            if (live.Actions is Fights) { Out(job, live, "couldn't be started", ""); continue; }
            RanOut(job, live);
        }
        Finish();
    }

    /// <summary>
    /// The fight's own set on; or, when an earlier fight's is still on or you changed it, what the list was made with: Foreman only knows that you live
    /// through it in that. To fight in something else, send the list again with it on.
    /// </summary>
    private string? Dress(Fights fights, Fights.Target target, Step step, bool first)
    {
        bool again = _redress;
        _redress = false;
        var own = Fights.SetFor(target, step);
        if ((own ?? _plan!.Set) is not { } set) return null;
        bool changed = !fights.Wears(target, step, _plan!), ours = again || (own is null ? _now.Dressed : first);
        if (!changed && !ours) return null;
        if (_live is { Skill.IsStarted: true } live) live.Skill.TryStop(true);
        _back = changed && !ours;
        _now.Dressed = own is not null;
        _on = set;
        return fights.Dress(set, _game!.Data);
    }

    /// <summary>The task that came up is fought in something else than what is on.</summary>
    private bool Swaps(Job job, Live live) => live is { Actions: Fights fights, Step.Sets: not null } && !Reached(job, live)
        && (!ReferenceEquals(Fights.SetFor((Fights.Target)live.Target, live.Step) ?? _plan!.Set, _on) || !fights.Wears((Fights.Target)live.Target, live.Step, _plan!));

    /// <summary>A fight can't go on. When it's for want of something the list knows how to make (gone), more of that is made and it goes on after.</summary>
    private void Out(Job job, Live live, string why, string? gone)
    {
        if (gone is null || live.Actions is not Fights || _now.Died) { End(why); return; }
        int before = _now.Jobs.Count;
        RanOut(job, live, why, gone);
        // Back with more of it: arrows have to be put on.
        if (_now.Jobs.Count > before) job.Refill = true;
    }

    /// <summary>
    /// Out of materials: a plan counts averages, so the steps that get them do a little more, in proportion to what is left, and then this
    /// goes on. What there is least of comes first, and when that can't be had, nothing else is made for it. Not again when that got it nowhere.
    /// </summary>
    private void RanOut(Job job, Live live, string why = "ran out of materials", string? gone = null)
    {
        var step = _plan!.Steps[job.Step];
        var needs = step.Needs.Where(n => n >= 0 && n < job.Step).ToList();
        // One thing of several: only that is made.
        if (gone is { Length: > 0 }) needs = needs.Where(n => _plan.Steps[n].Item == gone).ToList();
        // A task that is only halfway is something done too.
        double did = job.Actions + (live.Actions is Fights f ? f.Part((Fights.Target)live.Target) : 0);
        // "Until it runs out" is done when it has: with more made each time it would never be. Nothing done at all is said, though.
        if (step.Stop == "out") { End(did > 0 ? null : why); return; }
        if (needs.Count == 0 || did <= job.Stuck || _now.Jobs.Count > 8)
        {
            bool nothing = live.Have <= job.Had;
            End(why);
            // What this was for goes on with what it has, or ends: more of its other materials is no use to it.
            int wants = _now.Jobs.FindLastIndex(j => _plan.Steps[j.Step].Needs.Contains(job.Step));
            if (nothing && wants >= 0) _now.Jobs.RemoveRange(wants + 1, _now.Jobs.Count - wants - 1);
            return;
        }
        job.Stuck = did;
        double part = Math.Clamp((1 - Share(job, live)) * job.Part * 1.1, 0.02, 1);
        double Stock(int need) => Find(_plan.Steps[need]) is { } n ? n.Have / Math.Max(1, _plan.Steps[need].Stop == "gain" ? _plan.Steps[need].Amount : _plan.Steps[need].Makes) : 0;
        foreach (int need in needs.OrderBy(Stock).Reverse()) _now.Jobs.Add(new Job { Step = need, Part = part });
        Version++;
    }

    private void End(string? why)
    {
        int step = _now.Jobs.Count > 0 ? _now.Jobs[^1].Step : _now.At;
        if (_now.Jobs.Count > 0) _now.Jobs.RemoveAt(_now.Jobs.Count - 1);
        _live = null;
        if (_now.Jobs.Count == 0)
        {
            _now.Ended.Add(why);
            _now.Times.Add(_clock);
            _now.At++;
        }
        if (why is not null) Log.Write($"{_plan?.Steps.ElementAtOrDefault(step)?.Name}: {why}");
        Version++;
    }

    private void Note(string text)
    {
        if (_now.Notes.Count < 20 && !_now.Notes.Contains(text)) _now.Notes.Add(text);
    }

    private void Finish()
    {
        _now.Jobs.Clear();
        _now.Running = false;
        _after = null;
        BaitOff();
        if (_plan is { KeepGoing: true })
            foreach (var step in Enumerable.Reverse(_plan.Steps).Where(s => s.Fight is null))
                if (Find(step) is { } live && !Hurts(live) && (live.On || Try(live))) { (_after, _hp, _worst) = (live, Health?.Current ?? 0, 0); Say("done", $"All done. Going on with {step.Name}."); return; }
        Say("done", "All done.");
    }

    // ---- staying alive ----

    private ICharacterHealth? Health => _fights?.Player.GlobalHealth;
    private CombatEntity? _combat;
    private CombatActionComponent? _fights;
    private ThievingActionComponent? _thieving;
    private AgilityActionComponent? _agility;
    private readonly List<(SkillActions Actions, EventHandler<EventArgs> Tell)> _counted = [];

    /// <summary>Dying costs an item, so a step that killed you is over, and so are the others that can hurt. And what counts in a fight.</summary>
    private void Listen(bool on)
    {
        if (!on)
        {
            if (_fights is not null) _fights.PlayerDied -= OnDied;
            if (_combat is not null)
            {
                _combat.Enemy.Killed -= OnKilled;
                _combat.Areas.DungeonCompleted -= OnRun;
                if (_combat.SlayerTasks is { } t) t.TaskCompleted -= OnTask;
                _combat = null;
            }
            foreach (var (actions, tell) in _counted) actions.Finished(tell, false);
            _counted.Clear();
            if (_thieving is not null) _thieving.Died -= OnDied;
            if (_agility is not null) _agility.Died -= OnDied;
            (_fights, _thieving, _agility) = (null, null, null);
            return;
        }
        _combat = _game!.Entities.GetAllObjects().OfType<CombatEntity>().FirstOrDefault();
        if (_combat is not null)
        {
            _combat.Enemy.Killed += OnKilled;
            _combat.Areas.DungeonCompleted += OnRun;
            if (_combat.SlayerTasks is { } tasks) tasks.TaskCompleted += OnTask;
        }
        foreach (var entity in _game!.Entities.GetAllObjects())
            foreach (var skill in entity.Components.Values.OfType<ActionComponent>())
                if (SkillActions.For(skill, entity) is { } actions and not Fights)
                {
                    // Not by the event's sender: some skills send it from a part of theirs.
                    EventHandler<EventArgs> tell = (_, e) => { if (actions.Counts(e)) OnFinished(skill); };
                    actions.Finished(tell, true);
                    _counted.Add((actions, tell));
                }
        foreach (var c in _game!.Entities.GetAllObjects().SelectMany(e => e.Components.Values))
            if (c is CombatActionComponent f) (_fights = f).PlayerDied += OnDied;
            else if (c is ThievingActionComponent t) (_thieving = t).Died += OnDied;
            else if (c is AgilityActionComponent a) (_agility = a).Died += OnDied;
    }

    private void OnDied(object? sender, PlayerDiedEventArgs e)
    {
        lock (_lock) if (_now.Running) _now.Died = true;
    }

    private void OnKilled(object? sender, EnemyKilledEventArgs e) => Count(t => t.Enemy is not null && ReferenceEquals(t.Enemy, e.Enemy));
    private void OnRun(object? sender, DungeonEventArgs e) => Count(t => ReferenceEquals(t.Dungeon, e.Dungeon));
    private void OnTask(object? sender, TaskCompletedEventArgs e)
    {
        lock (_lock) _moved = true;
        Count(t => t.Master is { } master && ReferenceEquals(master.Data, e.Master));
    }

    /// <summary>One more kill, run or task of the fight at hand.</summary>
    private void Count(Func<Fights.Target, bool> mine)
    {
        lock (_lock) if (_now is { Running: true, Jobs: [.., { Begun: true } job] } && _live is { Actions: Fights } live && mine((Fights.Target)live.Target)) job.Actions++;
    }

    /// <summary>It fights in something else than it counts on, and can change back.</summary>
    private bool Changed(Job job, Live live) =>
        live.Actions is Fights fights && ++_look % 30 == 0 && (Fights.SetFor((Fights.Target)live.Target, live.Step) ?? _plan!.Set) is not null && !fights.Wears((Fights.Target)live.Target, live.Step, _plan!) && !Reached(job, live);

    /// <summary>Why the fight at hand has to end (null: it doesn't). Looked at when something changes, and else twice a second.</summary>
    private string? Unsafe(Job job, Live live)
    {
        if (live.Actions is not Fights fights || (live.On && !_moved && ++_beat % 30 != 0) || Reached(job, live)) return null;
        if (fights.Danger((Fights.Target)live.Target, _plan!.Steps[job.Step], _plan) is { } why) return why;
        if (_moved && live.On) { _moved = false; Say("running", Doing(live, job)); }
        return null;
    }

    private string Doing(Live live, Job job)
    {
        var step = _plan!.Steps[job.Step];
        string now = live.Actions is Fights && Fights.Doing((Fights.Target)live.Target, step) is { } name ? $"Fighting {name}." + (_back ? " It put the list's gear back on. To fight in something else, put it on and send the list again." : "") : "";
        return _now.Jobs.Count > 1 ? $"A little more for {_plan.Steps[_now.At].Name}." : now;
    }

    /// <summary>
    /// It hurts, there is nothing left to eat, and what it has done at once so far, two or three times more, would kill. (With food the game
    /// eats by itself, and Foreman leaves out what hits too hard for that.)
    /// </summary>
    private bool Starving(Live live)
    {
        if (live.Food is null || Health is not { } health) return false;
        int before = _hp;
        _hp = health.Current;
        if (_hp >= before) return false;
        _worst = Math.Max(_worst, before - _hp);
        return _hp <= Math.Max(_worst * 2.5, health.Max * 0.25) && !live.HasFood;
    }

    /// <summary>The plan is done and it was left going on with this: not until it kills you.</summary>
    private void After()
    {
        if (_after is not { On: true } live) _after = null;
        else if (Starving(live)) { live.Skill.TryStop(true); Finish(); }
    }

    /// <summary>Not something to be left with when the plan is done: it hurts, and there is no food or it has killed before.</summary>
    /// <summary>The bait that was turned on for a step is yours again.</summary>
    private void BaitOff()
    {
        if (_now.Baited is not { } row) return;
        _now.Baited = null;
        if (_plan?.Steps.FirstOrDefault(s => s.Bait && s.Row == row) is { } step && Find(step) is { } live) live.Actions.BaitOff(live.Target);
    }

    private bool Hurts(Live live) => live.Food is not null && (_now.Died || !live.HasFood);

    private bool Try(Live live)
    {
        try { live.Actions.Start(live.Target); }
        catch (Exception e) { Log.Write($"couldn't start: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}"); }
        if (live.On) return true;
        // Some fall back to the recipe chosen before when this one can't be done: never leave the wrong one running.
        if (live.Skill.IsStarted) live.Skill.TryStop(true);
        return false;
    }

    /// <summary>Asked for by the window, or when a list is taken: see <see cref="_stop"/>.</summary>
    private void StopOurs()
    {
        if (_now.Running && _live is not null) _stop = _live;
    }

    /// <summary>
    /// How much of a job is done, 0 to 1. For guild tasks the game itself says when: "10 with bait" isn't ten catches, and "without failing" can
    /// take any number.
    /// </summary>
    private double Share(Job job, Live live)
    {
        if (live.Tasks.Count == 0 || job.Part < 1) return Counted(job, live);
        if (live.AllDone) return live.Step.OnlyTasks ? 1 : Counted(job, live);
        return Math.Clamp(live.Step.OnlyTasks ? live.Done.Select((d, i) => job.From.ElementAtOrDefault(i) is < 1 and var from ? (d - from) / (1 - from) : 1).Min() : Counted(job, live), 0, 0.999999);
    }

    /// <summary>Its guild tasks get nothing out of it, so it would go on for ever: the wrong attack style, say.</summary>
    private bool ForNothing(Job job, Live live)
    {
        if (live.Tasks.Count == 0 || live.Step.Tries <= 0 || job.Part < 1) return false;
        double done = live.Done.Sum();
        if (done > job.Seen + 1e-12) (job.Seen, job.SeenAt) = (done, job.Actions);
        return job.Actions - job.SeenAt >= live.Step.Tries && (live.Step.OnlyTasks || Counted(job, live) >= 1);
    }

    private double Counted(Job job, Live live)
    {
        var step = _plan!.Steps[job.Step];
        bool trains = step.Stop is "xp" or "level";
        double goal = Math.Max(1, Math.Ceiling((trains ? step.Makes : step.Amount) * job.Part - 1e-9));
        double made = (live.Have - job.Had) / goal;
        // A little more of a step that trains is for what it makes.
        if (trains && job.Part < 1) return step.Makes > 0 ? made : 1;
        double To(double xp) => live.Xp is null || live.Xp.Xp >= xp - 1e-6 ? 1 : (live.Xp.Xp - job.Xp) / Math.Max(1, xp - job.Xp);
        return step.Stop switch
        {
            "xp" => Math.Min(To(step.Amount), step.Makes > 0 ? made : 1),
            "level" => Math.Min(live.Xp is { } xp && xp.Level < (int)step.Amount ? Math.Min(To(xp.Table.GetXpForLevel((int)step.Amount)), 0.999999) : 1, step.Makes > 0 ? made : 1),
            "gain" => made,
            "actions" => (job.Actions + (live.Actions is Fights f ? f.Part((Fights.Target)live.Target) : 0)) / goal,
            _ => 0,
        };
    }

    private bool Reached(Job job, Live live) => Share(job, live) >= 1 - 1e-9;

    private Live? Find(Step? step)
    {
        if (step is null || _game is null || !_game.Entities.TryGetObjectById(step.Skill, out var entity)) return null;
        foreach (var skill in entity.Components.Values.OfType<ActionComponent>())
            if (SkillActions.For(skill, entity) is { } actions && actions.Find(step) is { } target)
            {
                Item? item = null;
                if (step.Item is { } id && !_game.Data.GetDataRegistryOutput<Item>().TryGetObjectById(id, out item)) return null;
                var trains = step.Trains is { } t && _game.Entities.TryGetObjectById(t, out var trained) ? trained : entity;
                return new Live(entity, skill, actions, target, (trains as ILeveledEntity<ExperienceComponent>)?.Experience, item, entity.Components.Values.OfType<FoodComponent>().FirstOrDefault(), step, Guild(step));
            }
        return null;
    }

    private List<ActiveMasteryGuildTask> Guild(Step step) => step.Tasks.Count == 0 ? [] :
        [.. _game!.Entities.GetAllObjects().SelectMany(e => e.Components.Values).OfType<MasteryGuildComponent>().SelectMany(g => g.ActiveTasks.Values).Where(t => step.Tasks.Contains(t.Task.Id))];

    /// <summary>One more finished: a whole item, lap or catch, the way Foreman counts them, not every step or try on the way there.</summary>
    private void OnFinished(ActionComponent skill)
    {
        lock (_lock) if (_now is { Running: true, Jobs: [.., { Begun: true } job] } && ReferenceEquals(skill, _live?.Skill)) job.Actions++;
    }

    private void Say(string state, string text)
    {
        (_state, _text) = (state, text);
        Version++;
    }

    /// <summary>Sits in the game's list of things that tick, and does nothing else.</summary>
    private sealed class Ticker(Runner runner) : ITickingEntity
    {
        private static readonly LocalizedString Label = new("Foreman Queue");
        public void Tick()
        {
            try { runner.Tick(); }
            catch (Exception e) { Log.Write($"stopped: {e}"); runner._now.Running = false; runner.Say("paused", "Stopped by an error (see the log)."); }
        }
        public LocalizedString DisplayName => Label;
        public string IconPath => "";
        public Texture2D Icon => null!;
        public Texture2D Background => null!;
        public bool RequiresAttention => false;
        public event EventHandler<ValueChangedEventArgs<bool>>? RequiresAttentionChanged { add { } remove { } }
        public GamesByMalcs.Melvor2.Entities.Views.BaseActiveEntityView? GetActiveView() => null;
        public void SelectCurrentAction() { }
        public string Id => "foreman:Queue";
        public DataNamespace Namespace => null!;
        public string LocalId => "Queue";
    }
}
