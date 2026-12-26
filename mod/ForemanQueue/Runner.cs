using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Core;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.EventBus;
using GamesByMalcs.Melvor2.Localization;
using Godot;

namespace ForemanQueue;

/// <summary>
/// Does a plan's steps one after another, on the game's own tick, so it goes on while the game catches up on time away. It only ever
/// starts and stops actions, the way clicking them does: levels, materials and time are all the game's own.
/// Tick can come from another thread (time away is worked out in the background): everything is behind one lock, and nothing here
/// touches the screen.
/// </summary>
public sealed class Runner
{
    private readonly object _lock = new();
    private Game? _game;
    private EventChannel<ActionPerformedEventArgs>? _performed;
    private Plan? _plan;
    private Progress _now = new();
    private Live? _live;
    private string _text = "";
    private string _state = "idle";
    /// <summary>Just started or loaded: the step at hand is begun again, whatever is going on in the game.</summary>
    private bool _fresh;

    /// <summary>The step at hand in the game: its skill, what to do, and the item it is for.</summary>
    private sealed record Live(ActionComponent Skill, SkillActions Actions, object Target, ExperienceComponent? Xp, Item? Item)
    {
        public bool On => Skill.IsStarted && ReferenceEquals(Actions.Current, Target);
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
            if (typeof(Game).GetProperty("EventBus", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(game) is not GameEventBus bus)
                throw new InvalidOperationException("this game version works differently (no action events)");
            // A new list, not a change to the old one: the game may be going through it right now.
            field.SetValue(game, new List<ITickingEntity>(ticking) { new Ticker(this) });
            (_performed = bus.ActionPerformed).Subscribe(OnPerformed);
            _game = game;
            Say("idle", "");
        }
    }

    public void Unbind()
    {
        lock (_lock)
        {
            _performed?.Unsubscribe(OnPerformed);
            (_performed, _game, _plan, _live, _now) = (null, null, null, null, new Progress());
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
            _live = null;
            _plan = plan;
            _now = from?.Copy() ?? new Progress { PlanId = plan.Id };
            if (_now.At > plan.Steps.Count || _now.Jobs.Any(j => j.Step < 0 || j.Step >= plan.Steps.Count)) _now = new Progress { PlanId = plan.Id };
            if (from is null && plan.Start) Go();
            else if (_now.Running) { _fresh = true; _live = Find(plan.Steps.ElementAtOrDefault(_now.Jobs.LastOrDefault()?.Step ?? _now.At)); Say("running", ""); }
            else Say(_now.At >= plan.Steps.Count ? "done" : "paused", _now.At == 0 ? "Ready. Press Start." : "Paused.");
        }
    }

    public void Go()
    {
        lock (_lock)
        {
            if (_plan is null || _game is null || _plan.Steps.Count == 0) return;
            if (_now.At >= _plan.Steps.Count) _now = new Progress { PlanId = _plan.Id };
            _now.Running = _fresh = true;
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
            (_plan, _live, _now) = (null, null, new Progress());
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
            var s = new Status { Character = _game?.CharacterName, PlanId = _plan?.Id, Title = _plan?.Title ?? "", State = _state, Text = _text, At = _now.At, Count = _plan?.Steps.Count ?? 0, Ended = [.. _now.Ended] };
            if (_now.Jobs is [{ Begun: true } job, ..] && (_now.Jobs.Count == 1 ? _live : Find(_plan?.Steps[job.Step])) is { } live) s.Share = Math.Clamp(Share(job, live), 0, 1);
            return s;
        }
    }

    // ---- the tick ----

    internal void Tick()
    {
        lock (_lock)
        {
            if (!_now.Running || _plan is null || _game is null) return;
            if (!_fresh && _now.Jobs.LastOrDefault() is { Begun: true } job)
            {
                if ((_live ??= Find(_plan.Steps[job.Step])) is not { } live) End("isn't in this game version");
                else if (live.On)
                {
                    if (!Reached(job, live)) return;
                    // The same thing goes on: no need to stop it and lose what's under way.
                    if (Find(Next()) is not { } next || !ReferenceEquals(next.Target, live.Target)) live.Skill.TryStop(true);
                    End(null);
                }
                else if (_game.ActionManager.HasActiveAction) { _now.Running = false; Say("paused", "Paused: you started something else."); return; }
                else if (Reached(job, live)) End(null);
                else if (Try(live))
                {
                    // It could go on, so it was stopped by hand. While you're away nobody can.
                    if (Away) return;
                    live.Skill.TryStop(true);
                    _now.Running = false;
                    Say("paused", "Paused: you stopped it.");
                    return;
                }
                else RanOut(job, live);
            }
            _fresh = false;
            Begin();
        }
    }

    /// <summary>The thread the game is played on. Time away is worked out on another one: nobody is there to stop anything by hand.</summary>
    public int? PlayedOn { get; set; }
    private bool Away => PlayedOn is { } played && played != System.Environment.CurrentManagedThreadId;

    /// <summary>What comes after the job at hand.</summary>
    private Step? Next() => _plan?.Steps.ElementAtOrDefault(_now.Jobs.Count > 1 ? _now.Jobs[^2].Step : _now.At + 1);

    /// <summary>Starts the first thing from here on that can be.</summary>
    private void Begin()
    {
        // Every turn starts something, ends a step or goes back for materials, and going back takes progress each time: this is only a guard.
        for (int guard = 0; guard < 2000 && _plan is not null && _now.At < _plan.Steps.Count; guard++)
        {
            if (_now.Jobs.Count == 0) _now.Jobs.Add(new Job { Step = _now.At });
            var job = _now.Jobs[^1];
            _live = Find(_plan.Steps[job.Step]);
            if (_live is not { } live) { End("isn't in this game version"); continue; }
            if (!job.Begun) (job.Had, job.Xp, job.Actions, job.Begun) = (live.Have, live.Xp?.Xp ?? 0, 0, true);
            if (Reached(job, live)) { End(null); continue; }
            if (live.On || Try(live)) { Say("running", _now.Jobs.Count > 1 ? $"A little more for {_plan.Steps[_now.At].Name}." : ""); return; }
            RanOut(job, live);
        }
        Finish();
    }

    /// <summary>
    /// Out of materials: a plan counts averages, so the steps that get them do a little more, in proportion to what is left, and then this
    /// goes on. Not again when that got it nowhere.
    /// </summary>
    private void RanOut(Job job, Live live)
    {
        var step = _plan!.Steps[job.Step];
        double done = Share(job, live);
        if (step.Needs.Count == 0 || done <= job.Stuck + 1e-9 || _now.Jobs.Count > 8) { End("ran out of materials"); return; }
        job.Stuck = done;
        double part = Math.Clamp((1 - done) * job.Part * 1.1, 0.02, 1);
        foreach (int need in Enumerable.Reverse(step.Needs))
            if (need >= 0 && need < job.Step) _now.Jobs.Add(new Job { Step = need, Part = part });
        if (ReferenceEquals(_now.Jobs[^1], job)) End("ran out of materials");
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
            _now.At++;
        }
        if (why is not null) Log.Write($"{_plan?.Steps.ElementAtOrDefault(step)?.Name}: {why}");
        Version++;
    }

    private void Finish()
    {
        _now.Jobs.Clear();
        _now.Running = false;
        if (_plan is { KeepGoing: true })
            foreach (var step in Enumerable.Reverse(_plan.Steps))
                if (Find(step) is { } live && (live.On || Try(live))) { Say("done", $"All done. Going on with {step.Name}."); return; }
        Say("done", "All done.");
    }

    private bool Try(Live live)
    {
        try { live.Actions.Start(live.Target); }
        catch (Exception e) { Log.Write($"couldn't start: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}"); }
        if (live.On) return true;
        // Some fall back to the recipe chosen before when this one can't be done: never leave the wrong one running.
        if (live.Skill.IsStarted) live.Skill.TryStop(true);
        return false;
    }

    private void StopOurs()
    {
        if (_now.Running && _live is { On: true } live) live.Skill.TryStop(true);
    }

    /// <summary>How much of a job is done, 0 to 1.</summary>
    private double Share(Job job, Live live)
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
            "actions" => job.Actions / goal,
            _ => 0,
        };
    }

    private bool Reached(Job job, Live live) => Share(job, live) >= 1 - 1e-9;

    private Live? Find(Step? step)
    {
        if (step is null || _game is null || !_game.Entities.TryGetObjectById(step.Skill, out var entity)) return null;
        foreach (var skill in entity.Components.Values.OfType<ActionComponent>())
            if (SkillActions.For(skill) is { } actions && actions.Find(step.Row) is { } target)
            {
                Item? item = null;
                if (step.Item is { } id && !_game.Data.GetDataRegistryOutput<Item>().TryGetObjectById(id, out item)) return null;
                return new Live(skill, actions, target, (entity as ILeveledEntity<ExperienceComponent>)?.Experience, item);
            }
        return null;
    }

    private void OnPerformed(object? sender, ActionPerformedEventArgs e)
    {
        if (e.IsSubAction) return;
        lock (_lock) if (_now is { Running: true, Jobs: [.., { Begun: true } job] } && ReferenceEquals(sender, _live?.Skill)) job.Actions++;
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
