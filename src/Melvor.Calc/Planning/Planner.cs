using Melvor.Core.Saves;

namespace Melvor.Calc.Planning;

/// <summary>
/// Works out an ordered plan of goals against the calculators, deterministically and piecewise: rates are recomputed
/// at every level boundary (and every unlock that comes with it), so a goal that levels a skill speeds itself up, and
/// later goals start from the XP and bank the earlier ones left.
/// </summary>
public sealed class Planner
{
    /// <summary>Highest level the planner aims for (the XP table's cap).</summary>
    public const int LevelCap = 120;
    private const int MaxSegments = 20_000;
    private const int MaxItemDepth = 8;
    /// <summary>Combat rates without a snapshot are re-searched every this many levels.</summary>
    private const int CombatRefreshLevels = 5;

    private readonly IPlanRates _rates;
    private readonly Dictionary<string, double> _xp;
    private readonly Dictionary<string, double> _bank;
    private readonly Dictionary<string, double> _startBank;
    private readonly Dictionary<string, double> _startXp;
    private readonly CancellationToken _cancel;
    private readonly PlanLists _lists;
    // The goal being solved's settings (its override, else the plan's: _planOvernight, _planFightSupplies).
    private bool _overnight;
    private bool _fightSupplies;
    private readonly bool _planOvernight;
    private readonly bool _planFightSupplies;
    /// <summary>Above 0 while getting a fight's supplies: no fight is planned inside them (keeps the search from exploding).</summary>
    private int _inFightSupplies;

    /// <summary>Hours since the plan started (timed work and waits so far): passive lanes have produced since 0.</summary>
    private double _clock;
    /// <summary>Passive lane → the plan hour until which it is already spoken for (what it grows or makes is promised).</summary>
    private readonly Dictionary<string, double> _laneBusy = new(StringComparer.Ordinal);
    /// <summary>What each passive lane (or passive level goal) did, for the report.</summary>
    private readonly Dictionary<string, LaneUse> _laneUse = new(StringComparer.Ordinal);

    private sealed class LaneUse(string name, string kind)
    {
        public string Name { get; } = name;
        public string Kind { get; } = kind;
        public double Hours, Waited;
        public Dictionary<string, double> Gave { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> Took { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> Xp { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Overnight friendly: what one more job (a switch of action, a sub-step to make) is worth when choosing.</summary>
    public const double SwitchHours = 0.5;

    /// <param name="overnight">
    /// Overnight friendly (WIP): fewer, longer jobs. A job switch counts as <see cref="SwitchHours"/> when choosing (not
    /// in the plan's hours): level goals keep their action unless switching saves more than that over the rest of the
    /// goal, and get their inputs in one batch up to the next switch; sources needing fewer jobs win.
    /// </param>
    public Planner(IPlanRates rates, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, double> bank, CancellationToken cancel = default,
        PlanLists? lists = null, bool overnight = false, bool fightSupplies = true, IReadOnlyDictionary<string, double>? techniqueXp = null)
    {
        _tech = new(techniqueXp ?? new Dictionary<string, double>(), StringComparer.Ordinal);
        _startTech = new(_tech, StringComparer.Ordinal);
        _rates = rates;
        _overnight = _planOvernight = overnight;
        _fightSupplies = _planFightSupplies = fightSupplies;
        _lists = lists ?? PlanLists.None;
        _xp = new(xp, StringComparer.Ordinal);
        _bank = new(bank, StringComparer.Ordinal);
        _startXp = new(xp, StringComparer.Ordinal);
        _startBank = new(bank, StringComparer.Ordinal);
        _cancel = cancel;
    }

    private Action<string, int, int>? _inner;

    /// <summary>Agility technique XP (technique entity id → XP), as the plan has it so far; course runs add to it.</summary>
    private readonly Dictionary<string, double> _tech;
    private readonly Dictionary<string, double> _startTech;

    /// <summary>Runs every goal in order; <paramref name="progress"/> follows the goals and any long search inside one.</summary>
    public PlanResult Run(IReadOnlyList<PlanGoal> goals, Action<PlanProgress>? progress = null)
    {
        var steps = new List<PlanStep>();
        _killGoals = goals.OfType<KillGoal>().ToList();
        foreach (var g in goals.OfType<ItemGoal>()) Want(g.ItemId, g.Quantity);
        for (int i = 0; i < goals.Count; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            if (goals[i] is ItemGoal ig) Want(ig.ItemId, -ig.Quantity);
            int at = i;
            _inner = progress is null ? null : (phase, done, total) => progress(new PlanProgress(at, goals.Count, phase, done, total));
            _overnight = goals[i].Overnight ?? _planOvernight;
            _fightSupplies = goals[i].FightSupplies ?? _planFightSupplies;
            steps.Add(Solve(goals[i]));
            progress?.Invoke(new PlanProgress(i + 1, goals.Count, "planning", 0, 0));
        }
        _inner = null;
        _overnight = _planOvernight;
        _fightSupplies = _planFightSupplies;

        var skills = _xp.Where(kv => kv.Value != _startXp.GetValueOrDefault(kv.Key))
            .Select(kv => new PlanSkillChange(kv.Key, Level(_startXp.GetValueOrDefault(kv.Key)), Level(kv.Value), kv.Value - _startXp.GetValueOrDefault(kv.Key),
                _startXp.GetValueOrDefault(kv.Key)))
            .OrderBy(s => s.Skill, StringComparer.Ordinal).ToList();
        var missing = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in steps) Collect(s, missing);
        var shopping = missing.Where(kv => kv.Value > 1e-3).OrderByDescending(kv => kv.Value)
            .Select(kv => new PlanShoppingLine(kv.Key, kv.Value, _rates.UnitHours(kv.Key))).ToList();
        var change = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var id in _bank.Keys.Union(_startBank.Keys))
        {
            double d = Math.Max(0, _bank.GetValueOrDefault(id)) - _startBank.GetValueOrDefault(id);
            if (Math.Abs(d) > 1e-9) change[id] = d;
        }
        var notes = new List<string>
        {
            "Expected values: rates are recomputed at every level up; modifiers that come from levels (if any) stay as in the save.",
            "Skilling toolbelt consumables (potions…) are inputs: each action is judged with them (made, or from the bank and toolbelt) and without them, and the faster in total time wins.",
            _fightSupplies
                ? "Fight supplies (food, ammo, runes, potions) are inputs: the bank's (and what is worn or on the toolbelt) first, then made or bought; what the enemy drops of them covers its own use, less one standard deviation. No fight is planned to get a fight's supplies."
                : "Fight supplies (food, ammo, runes, potions) the bank lacks go to the shopping list (fight supplies as steps is off); what the enemy drops of them covers its own use, less one standard deviation.",
            "Fight food: the bank's foods first (any that lasts at least an hour of the fight), the rest made as the food with the fewest hours per HP. When the bank has under an hour of a loadout's ammo, runes or potions, a loadout without them is searched too and the one sooner in total time (supplies made counted) is used.",
            "Shop purchases cost GP only (taken as free; see the total spent); purchases in other currencies aren't planned.",
        };
        if (_overnight)
            notes.Add($"Overnight friendly (WIP): fewer, longer jobs — each switch of action or extra sub-step counts as {SwitchHours:0.#} h when choosing, so the total can be a little longer.");
        var free = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in steps) CollectFree(s, free);
        var currencies = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in steps) CollectCurrencies(s, currencies);
        var passive = _laneUse.Select(kv => new PlanPassiveReport(kv.Key, kv.Value.Name, kv.Value.Kind, kv.Value.Hours, kv.Value.Waited,
            kv.Value.Gave, kv.Value.Took, kv.Value.Xp)).ToList();
        if (passive.Count > 0)
            notes.Add("Farming and Ranching run alongside the plan: plots and pastures produce from its start, so a step that takes their output only waits when they haven't made enough yet (see the Farming & Ranching section).");
        var techniques = _tech.Where(kv => kv.Value != _startTech.GetValueOrDefault(kv.Key))
            .Select(kv => new PlanSkillChange(kv.Key, TechniqueLevel(kv.Key, _startTech.GetValueOrDefault(kv.Key)), TechniqueLevel(kv.Key, kv.Value),
                kv.Value - _startTech.GetValueOrDefault(kv.Key), _startTech.GetValueOrDefault(kv.Key)))
            .OrderBy(s => s.Skill, StringComparer.Ordinal).ToList();
        return new PlanResult(steps, steps.Sum(s => s.TotalHours), skills, shopping, change, notes, free, currencies, passive, techniques);

        static void Collect(PlanStep s, Dictionary<string, double> into)
        {
            foreach (var (k, v) in s.Missing) into[k] = into.GetValueOrDefault(k) + v;
            foreach (var c in s.Children) Collect(c, into);
        }

        static void CollectFree(PlanStep s, Dictionary<string, double> into)
        {
            foreach (var (k, v) in s.Free) into[k] = into.GetValueOrDefault(k) + v;
            foreach (var c in s.Children) CollectFree(c, into);
        }

        static void CollectCurrencies(PlanStep s, Dictionary<string, double> into)
        {
            foreach (var (k, v) in s.Currencies) into[k] = into.GetValueOrDefault(k) + v;
            foreach (var c in s.Children) CollectCurrencies(c, into);
        }
    }

    private static int Level(double xp) => ExperienceTable.LevelFromXp(xp, LevelCap);

    private PlanStep Solve(PlanGoal goal) => WithSources(goal, () => goal switch
    {
        SkillLevelGoal g => g.UseBank ? ExpandMissing(SolveLevel(g)) : FromScratch(() => ExpandMissing(SolveLevel(g))),
        ActionGoal g => g.UseBank ? ExpandMissing(SolveAction(g)) : FromScratch(() => ExpandMissing(SolveAction(g))),
        ItemGoal { From: { } from } g => g.UseBank ? SolveItem(g.Id, g.ItemId, g.Quantity, false, 0, [], from) : FromScratch(() => SolveItem(g.Id, g.ItemId, g.Quantity, false, 0, [], from)),
        ItemGoal g => g.UseBank ? SolveItem(g.Id, g.ItemId, g.Quantity, true, 0, []) : FromScratch(() => SolveItem(g.Id, g.ItemId, g.Quantity, false, 0, [])),
        CombatLevelGoal g => SolveCombat(g),
        TechniqueGoal g => g.UseBank ? ExpandMissing(SolveTechnique(g)) : FromScratch(() => ExpandMissing(SolveTechnique(g))),
        KillGoal g => SolveKill(g),
        NoteGoal g => new PlanStep { GoalId = g.Id, Title = g.Text },
        _ => throw new ArgumentException($"Unknown goal {goal.GetType().Name}"),
    });

    /// <summary>
    /// A level or action step's missing inputs as sub-steps (made, fought for, or got outside the plan, as an item
    /// goal's are). The step has already spent them, so what a sub-step gets goes to it, not to the bank.
    /// </summary>
    private PlanStep ExpandMissing(PlanStep step)
    {
        foreach (var (input, q) in step.Missing.OrderByDescending(kv => kv.Value).ToList())
        {
            if (q <= 1e-9) continue;
            step.Children.Add(SolveItem(step.GoalId, input, q, false, 1, []));
            step.Missing.Remove(input);
            _bank[input] = Math.Max(0, _bank.GetValueOrDefault(input) - q);
        }
        if (step.Children.Count > 0)
            step.Notes.Add("Inputs the bank lacked are planned as sub-steps (from the step's own rates).");
        return step;
    }

    /// <summary>
    /// Solves with the bank hidden (an item goal without "count bank": the whole chain from scratch); what it makes
    /// and leaves over joins the bank afterwards.
    /// </summary>
    private PlanStep FromScratch(Func<PlanStep> solve)
    {
        var kept = new Dictionary<string, double>(_bank, StringComparer.Ordinal);
        _bank.Clear();
        try { return solve(); }
        finally
        {
            foreach (var (id, q) in kept) _bank[id] = _bank.GetValueOrDefault(id) + q;
        }
    }

    /// <summary>Source key: get the item outside the plan (bought, or by hand), so it goes on the shopping list.</summary>
    public const string BuySource = "buy";

    private IReadOnlyDictionary<string, string>? _sources;
    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? _options;

    private PlanStep WithSources(PlanGoal goal, Func<PlanStep> solve)
    {
        _sources = goal.Sources;
        _options = goal.Options;
        try { return solve(); }
        finally { _sources = null; _options = null; }
    }

    /// <summary>
    /// A skill's rows at the plan's levels, with the current goal's options for that calculator; rows the blacklist
    /// rules out (<see cref="PlanLists.Bans"/>) are left out.
    /// </summary>
    private IReadOnlyList<PlanRow> Rows(string skillKey)
    {
        var rows = AllRows(skillKey);
        return _lists.Banned.Count == 0 ? rows : rows.Where(r => !_lists.Bans(r)).ToList();
    }

    /// <summary>Every row of the skill, the blacklisted ones too.</summary>
    private IReadOnlyList<PlanRow> AllRows(string skillKey) =>
        _rates.Rows(skillKey, skillKey == "agility" && _tech.Count > 0 ? WithTechniques() : _xp, _options?.GetValueOrDefault(skillKey));

    /// <summary>Skill XP and technique XP together: Agility's rows depend on technique levels (obstacle difficulty).</summary>
    private Dictionary<string, double> WithTechniques()
    {
        var all = new Dictionary<string, double>(_xp, StringComparer.Ordinal);
        foreach (var (k, v) in _tech) all[k] = v;
        return all;
    }

    private int TechniqueLevel(string id, double xp) =>
        Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(xp, _rates.Technique(id)?.Cap ?? 1);

    // ---- the piecewise loop -------------------------------------------------------------------------------------

    /// <summary>What a run of one skill stops on: an XP total, an action count, or a quantity of an item made.</summary>
    private abstract record Stop
    {
        public sealed record Xp(double Total) : Stop;
        public sealed record Actions(double Count, Func<PlanRow, double> PerHour) : Stop;
        public sealed record Made(string ItemId, double Quantity) : Stop;
        public sealed record Technique(string Id, double Total) : Stop;
    }

    /// <summary>
    /// Runs a skill from the planner's XP until <paramref name="stop"/>, picking a row at each level with
    /// <paramref name="pick"/> (null: stuck). Items gained go to the bank, items spent come out of it.
    /// <paramref name="inputsFor"/> (a goal id): inputs the bank lacks are got as the step goes, a level at a time, as
    /// merged sub-steps — their XP to this skill counts towards the stop — and each stretch is tagged as run on the
    /// bank's own stock or on inputs got for it. Null (an item recipe, whose inputs were got first): what the bank
    /// lacks is Missing.
    /// </summary>
    private void RunSkill(PlanStep step, string skillKey, Stop stop, Func<IReadOnlyList<PlanRow>, PlanRow?, PlanRow?> pick, string? inputsFor = null)
    {
        string? entity = _rates.SkillEntity(skillKey);
        if (entity is null)
        {
            step.Reached = false;
            step.Notes.Add($"Unknown skill \"{skillKey}\".");
            return;
        }
        double startXp = _xp.GetValueOrDefault(entity);
        double done = 0;
        double target = stop switch
        {
            Stop.Xp x => x.Total,
            Stop.Actions a => a.Count,
            Stop.Made m => m.Quantity,
            Stop.Technique t => t.Total,
            _ => 0,
        };
        // Inputs sub-steps got for this step and not spent yet (they sit in the bank).
        var pending = new Dictionary<string, double>(StringComparer.Ordinal);
        PlanRow? last = null;
        double Left() => stop switch
        {
            Stop.Xp => target - _xp.GetValueOrDefault(entity),
            Stop.Technique t => target - _tech.GetValueOrDefault(t.Id),
            _ => target - done,
        };
        double Eps() => 1e-9 * Math.Max(1, Math.Abs(target));
        for (int guard = 0; Left() > Eps(); guard++)
        {
            _cancel.ThrowIfCancellationRequested();
            if (guard > MaxSegments)
            {
                step.Reached = false;
                step.Notes.Add("Stopped: too many steps.");
                break;
            }
            double xp = _xp.GetValueOrDefault(entity);
            int level = Level(xp);
            // A rounding sliver under the next level is that level (else the stretch to it is ~0 hours, forever).
            if (level < LevelCap && ExperienceTable.XpForLevel(level + 1) is var boundary && boundary - xp <= 1e-9 * boundary)
            {
                _xp[entity] = xp = boundary;
                level = Level(xp);
            }
            // The same for a technique level (its rows change with it: obstacle difficulty).
            double techNext = double.PositiveInfinity;
            if (stop is Stop.Technique st)
            {
                double tx = _tech.GetValueOrDefault(st.Id);
                int tl = TechniqueLevel(st.Id, tx);
                if (tl < (_rates.Technique(st.Id)?.Cap ?? 1))
                {
                    techNext = Melvor.Core.Saves.MoreProgressReader.TechniqueXpFor(tl + 1);
                    if (techNext - tx <= 1e-9 * techNext) { _tech[st.Id] = techNext; continue; }
                }
            }
            var row = pick(Rows(skillKey), last);
            last = row;
            if (row is null)
            {
                step.Reached = false;
                step.Notes.Add($"No usable {skillKey} action at level {level}.");
                break;
            }
            double rate = stop switch
            {
                Stop.Xp => row.XpPerHour,
                Stop.Actions a => a.PerHour(row),
                Stop.Made m => row.Gives.GetValueOrDefault(m.ItemId),
                Stop.Technique t => row.Progress?.GetValueOrDefault(t.Id) ?? 0,
                _ => 0,
            };
            if (!(rate > 0) || !double.IsFinite(rate))
            {
                step.Reached = false;
                step.Notes.Add($"{row.Name} makes no progress at level {level}.");
                break;
            }
            double hours = Left() / rate;
            bool levelUp = false;
            double nextXp = level < LevelCap ? ExperienceTable.XpForLevel(level + 1) : double.PositiveInfinity;
            if (level < LevelCap && row.XpPerHour > 0)
            {
                double toNext = (nextXp - xp) / row.XpPerHour;
                if (toNext < hours)
                {
                    hours = Math.Max(0, toNext);
                    levelUp = true;
                }
            }
            bool techUp = false;
            if (stop is Stop.Technique tq && double.IsFinite(techNext))
            {
                double toTech = (techNext - _tech.GetValueOrDefault(tq.Id)) / rate;
                if (toTech < hours) { hours = Math.Max(0, toTech); techUp = true; levelUp = false; }
            }
            bool? bankInputs = null;
            var inputs = row.Costs.Where(kv => kv.Value > 0 && !_lists.Free.Contains(kv.Key)).ToList();
            if (inputsFor is not null && inputs.Count > 0)
            {
                // The bank's own stock first, then what sub-steps got for this step; when both are out, get more.
                double own = inputs.Min(kv => Math.Max(0, Math.Max(0, _bank.GetValueOrDefault(kv.Key)) - pending.GetValueOrDefault(kv.Key)) / kv.Value);
                double all = inputs.Min(kv => Math.Max(0, _bank.GetValueOrDefault(kv.Key)) / kv.Value);
                double floor = 1e-7 * Math.Max(hours, 1e-3);
                if (own > floor) bankInputs = true;
                else if (all > floor) bankInputs = false;
                if (bankInputs is { } fromOwn)
                {
                    double cap = fromOwn ? own : all;
                    if (cap < hours * (1 - 1e-9)) { hours = cap; levelUp = false; techUp = false; }
                    if (!fromOwn)
                        foreach (var (id, perHour) in inputs)
                            if (pending.TryGetValue(id, out var p)) pending[id] = Math.Max(0, p - perHour * hours);
                }
                else
                {
                    // Nothing in hand: get the inputs for the rest of this level (or the stop). Inputs made in this
                    // skill give it XP too: the row runs less (row XP + their XP per row hour reaches the level or
                    // the goal), so the goal isn't overshot and no inputs are left over when the next level picks
                    // another action (issue 5: Adamantite Bars left over when Smithing switched to Ironsteel Bars).
                    double h = hours;
                    if (stop is Stop.Xp)
                    {
                        double inputXp = inputs.Sum(kv => kv.Value * SkillXpPerUnit(kv.Key, entity, 0));
                        h = Math.Min(hours, (Math.Min(nextXp, target) - xp) / (row.XpPerHour + inputXp));
                    }
                    h = Math.Max(h, hours * 1e-3);
                    // Overnight friendly: one batch for every level this action stays picked (or the whole count).
                    var want = inputs.ToDictionary(kv => kv.Key, kv => kv.Value * h, StringComparer.Ordinal);
                    if (_overnight)
                        want = stop is Stop.Xp ? BatchInputs(skillKey, entity, row, pick, target)
                            : inputs.ToDictionary(kv => kv.Key, kv => kv.Value * Left() / rate, StringComparer.Ordinal);
                    bool got = false;
                    foreach (var (id, perHour) in inputs.OrderByDescending(kv => kv.Value))
                    {
                        double q = Math.Max(want.GetValueOrDefault(id), perHour * h) - Math.Max(0, _bank.GetValueOrDefault(id));
                        if (q <= 1e-9) continue;
                        double before = Math.Max(0, _bank.GetValueOrDefault(id));
                        MergeChild(step, SolveItem(inputsFor, id, q, false, 1, []));
                        double gained = Math.Max(0, Math.Max(0, _bank.GetValueOrDefault(id)) - before);
                        pending[id] = pending.GetValueOrDefault(id) + gained;
                        got |= gained > 1e-9;
                    }
                    if (got) continue;
                    // Nothing came in (a sliver of a stretch): run it as is, what the bank lacks is Missing.
                    bankInputs = false;
                }
            }
            else if (inputs.Count > 0) bankInputs = inputs.All(kv => _bank.GetValueOrDefault(kv.Key) >= kv.Value * hours - 1e-9);
            done += rate * hours;
            double newXp = xp + row.XpPerHour * hours;
            if (levelUp) newXp = Math.Max(newXp, nextXp);
            // Land exactly on the stop so rounding never leaves the goal a sliver short (level 89.99… for 90).
            if (stop is Stop.Xp && Math.Abs(target - newXp) <= 1e-7 * Math.Max(1, target)) newXp = Math.Max(newXp, target);
            _xp[entity] = newXp;
            Apply(step, row, hours);
            if (techUp && stop is Stop.Technique tu) _tech[tu.Id] = Math.Max(_tech.GetValueOrDefault(tu.Id), techNext);
            if (stop is Stop.Technique tt && Math.Abs(target - _tech.GetValueOrDefault(tt.Id)) <= 1e-7 * Math.Max(1, target))
                _tech[tt.Id] = Math.Max(_tech.GetValueOrDefault(tt.Id), target);
            AddSegment(step, new PlanSegment(skillKey, row.RowId, row.Name, level, Level(newXp), row.XpPerHour, hours, row.ActionsPerHour * hours,
                bankInputs, row.Variant, Times(PlanSegment.Plus(row.Gives, row.Earns)!, hours), Times(row.Costs, hours), SwitchReason(step, skillKey, row, level, xp, bankInputs)) { LevelRequired = row.LevelRequired, Kept = row.Kept, ToXp = newXp });
        }
        double endXp = _xp.GetValueOrDefault(entity);
        if (endXp != startXp) AddSkill(step, entity, startXp, endXp);
        if (inputsFor is not null && step.Segments.Any(x => x.BankInputs == true) && step.Segments.Any(x => x.BankInputs == false))
        {
            double bankHours = step.Segments.Where(x => x.BankInputs == true).Sum(x => x.Hours);
            step.Notes.RemoveAll(n => n.StartsWith(BankLasts, StringComparison.Ordinal));
            if (bankHours >= 0.01) step.Notes.Add($"{BankLasts} {bankHours:0.##} h; after that the inputs are got as sub-steps.");
        }
    }

    /// <summary>
    /// Overnight friendly: the inputs <paramref name="row"/> needs for every level from here on that the pick keeps it
    /// (up to the stop), each level's stretch shortened by the XP its inputs give this skill.
    /// </summary>
    private Dictionary<string, double> BatchInputs(string skillKey, string entity, PlanRow row, Func<IReadOnlyList<PlanRow>, PlanRow?, PlanRow?> pick,
        double target)
    {
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        double start = _xp.GetValueOrDefault(entity);
        double at = start;
        try
        {
            for (int guard = 0; at < target - 1e-9 * Math.Max(1, target) && guard <= LevelCap; guard++)
            {
                int lv = Level(at);
                _xp[entity] = at;
                var r = at == start ? row : pick(Rows(skillKey), row);
                if (r is null || r.RowId != row.RowId || r.Variant != row.Variant || !(r.XpPerHour > 0)) break;
                double end = Math.Min(target, lv < LevelCap ? ExperienceTable.XpForLevel(lv + 1) : target);
                var costs = r.Costs.Where(kv => kv.Value > 0 && !_lists.Free.Contains(kv.Key)).ToList();
                double inputXp = costs.Sum(kv => kv.Value * SkillXpPerUnit(kv.Key, entity, 0));
                double hours = (end - at) / (r.XpPerHour + inputXp);
                foreach (var (id, perHour) in costs) totals[id] = totals.GetValueOrDefault(id) + perHour * hours;
                at = end;
            }
        }
        finally { _xp[entity] = start; }
        return totals;
    }

    /// <summary>
    /// XP to <paramref name="entity"/> from getting one of an item the way the planner would (its source and that
    /// source's inputs, a few levels deep): bars smelted for a smithing goal level Smithing too.
    /// </summary>
    private double SkillXpPerUnit(string itemId, string entity, int depth)
    {
        if (depth > 3 || _lists.Free.Contains(itemId)) return 0;
        string key = itemId + "|" + entity + "|" + string.Join(",", _xp.Values.Select(v => Level(v)));
        if (_xpPerUnit.TryGetValue(key, out var known)) return known;
        _xpPerUnit[key] = 0; // a cycle counts nothing
        // Priced as a large batch: inputs made for a step are what the bank lacks (and per-job costs spread thin).
        var ways = Ways(itemId, 1e6, combat: false);
        var pick = Pick(itemId, ways, out _);
        double xp = 0;
        if (pick is not null && ways.Rows.FirstOrDefault(r => r.Option.Key == pick.Key) is { Row: not null } w && w.Row.Gives.GetValueOrDefault(itemId) is var g and > 0)
        {
            if (_rates.SkillEntity(w.Skill) == entity) xp += w.Row.XpPerHour / g;
            foreach (var (c, perHour) in w.Row.Costs) xp += perHour / g * SkillXpPerUnit(c, entity, depth + 1);
        }
        else if (pick is not null && ways.Recipes.FirstOrDefault(r => r.Option.Key == pick.Key).Recipe is { } rec && rec.Gives.GetValueOrDefault(itemId) is var rg and > 0)
            foreach (var (c, q) in rec.Costs) xp += q / rg * SkillXpPerUnit(c, entity, depth + 1);
        return _xpPerUnit[key] = xp;
    }

    private readonly Dictionary<string, double> _xpPerUnit = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds a sub-step, merged into an earlier one for the same item and source (a level goal gets its inputs a level
    /// at a time: one "Dawnsteel Bar" sub-step, not twenty).
    /// </summary>
    private static void MergeChild(PlanStep parent, PlanStep child)
    {
        var into = parent.Children.FirstOrDefault(c => c.ItemId is not null && c.ItemId == child.ItemId && c.Source == child.Source);
        if (into is null)
        {
            parent.Children.Add(child);
            return;
        }
        into.Hours += child.Hours;
        into.Quantity += child.Quantity;
        int x = into.Title.LastIndexOf(" × ", StringComparison.Ordinal);
        if (x > 0) into.Title = $"{into.Title[..x]} × {Math.Ceiling(into.Quantity - 1e-9):N0}";
        into.Reached &= child.Reached;
        into.Kills += child.Kills;
        // Same row and setup: one segment over the levels both span (sub-steps run at many points of the parent).
        foreach (var seg in child.Segments)
        {
            int i = into.Segments.FindIndex(x => x.Skill == seg.Skill && x.RowId == seg.RowId && x.Variant == seg.Variant && x.BankInputs == seg.BankInputs);
            if (i < 0) { into.Segments.Add(seg); continue; }
            var a = into.Segments[i];
            double hours = a.Hours + seg.Hours;
            into.Segments[i] = a with
            {
                FromLevel = Math.Min(a.FromLevel, seg.FromLevel), ToLevel = Math.Max(a.ToLevel, seg.ToLevel), ToXp = Math.Max(a.ToXp, seg.ToXp), Hours = hours, Actions = a.Actions + seg.Actions,
                Gives = PlanSegment.Plus(a.Gives, seg.Gives), Costs = PlanSegment.Plus(a.Costs, seg.Costs),
                XpPerHour = hours > 0 ? (a.XpPerHour * a.Hours + seg.XpPerHour * seg.Hours) / hours : seg.XpPerHour,
            };
        }
        foreach (var k in child.Skills)
        {
            int i = into.Skills.FindIndex(s => s.Skill == k.Skill);
            if (i < 0) into.Skills.Add(k);
            else into.Skills[i] = into.Skills[i] with { ToLevel = k.ToLevel, XpGained = into.Skills[i].XpGained + k.XpGained };
        }
        Sum(into.Consumed, child.Consumed);
        Sum(into.Produced, child.Produced);
        Sum(into.Missing, child.Missing);
        Sum(into.FromBank, child.FromBank);
        Sum(into.Free, child.Free);
        Sum(into.Currencies, child.Currencies);
        foreach (var n in child.Notes) if (!into.Notes.Contains(n)) into.Notes.Add(n);
        foreach (var c in child.Children) MergeChild(into, c);

        static void Sum(Dictionary<string, double> a, Dictionary<string, double> b)
        {
            foreach (var (k, v) in b) a[k] = a.GetValueOrDefault(k) + v;
        }
    }

    /// <summary>Items gained and spent over <paramref name="hours"/> of a row, through the bank (untimed: a recipe's uses, no hours).</summary>
    private void Apply(PlanStep step, PlanRow row, double hours, bool timed = true)
    {
        if (timed)
        {
            step.Hours += hours;
            _clock += hours;
        }
        if (row.Lanes is { Count: > 0 } lanes && timed && hours > 0)
        {
            // A passive level goal: its plots and pastures are busy until now; what it gives and takes goes to the report.
            foreach (var lane in lanes) _laneBusy[lane] = Math.Max(_laneBusy.GetValueOrDefault(lane), _clock);
            var use = Use(row.RowId, row.Name, lanes[0].StartsWith(PlanPassive.Ranch, StringComparison.Ordinal) ? PlanPassive.Ranch : PlanPassive.Farm);
            use.Hours += hours;
            foreach (var (id, perHour) in row.Gives) use.Gave[id] = use.Gave.GetValueOrDefault(id) + perHour * hours;
            foreach (var (id, perHour) in row.Costs) use.Took[id] = use.Took.GetValueOrDefault(id) + perHour * hours;
        }
        if (row.Progress is { } progress && hours > 0)
            foreach (var (id, perHour) in progress) _tech[id] = _tech.GetValueOrDefault(id) + perHour * hours;
        foreach (var (id, perHour) in row.Gives)
        {
            double q = perHour * hours;
            if (q <= 0) continue;
            step.Produced[id] = step.Produced.GetValueOrDefault(id) + q;
            _bank[id] = _bank.GetValueOrDefault(id) + q;
        }
        // Currencies earned (prayer points, GP) show as made; no step spends them, so they stay out of the bank.
        if (row.Earns is { } earns)
            foreach (var (id, perHour) in earns)
                if (perHour * hours is var q and > 0) step.Produced[id] = step.Produced.GetValueOrDefault(id) + q;
        foreach (var (id, perHour) in row.Costs)
        {
            double q = perHour * hours;
            if (q <= 0) continue;
            if (_lists.Free.Contains(id))
            {
                step.Free[id] = step.Free.GetValueOrDefault(id) + q;
                continue;
            }
            step.Consumed[id] = step.Consumed.GetValueOrDefault(id) + q;
            double have = Math.Max(0, _bank.GetValueOrDefault(id));
            double take = Math.Min(have, q);
            _bank[id] = have - take;
            if (take > 0) step.FromBank[id] = step.FromBank.GetValueOrDefault(id) + take;
            if (q - take > 1e-9) step.Missing[id] = step.Missing.GetValueOrDefault(id) + (q - take);
        }
    }

    /// <summary>Adds a segment, merged into the previous one when it is the same row and setup (levels just extend).</summary>
    /// <summary>A row's rates per hour over <paramref name="hours"/> (positive quantities only).</summary>
    private static Dictionary<string, double> Times(IReadOnlyDictionary<string, double> perHour, double hours) =>
        perHour.Where(kv => kv.Value > 0 && kv.Value * hours > 0).ToDictionary(kv => kv.Key, kv => kv.Value * hours, StringComparer.Ordinal);

    /// <summary>
    /// Why a stretch of <paramref name="row"/> at <paramref name="level"/> follows the step's last one of the same skill (null:
    /// the first, or the same setup going on): it unlocks at this level, the bank's inputs ran out, the toolbelt's
    /// consumables pay (or not) from here, the bank stock the last stretch ran on won't take it another level, or it is simply faster in total
    /// time from here.
    /// </summary>
    private string? SwitchReason(PlanStep step, string skillKey, PlanRow row, int level, double xp, bool? bankInputs)
    {
        if (step.Segments.Count == 0 || step.Segments[^1] is not { } prev || prev.Skill != skillKey) return null;
        // The last stretch ran on the bank's stock, and what is left of it won't take that action to the next level: that,
        // not speed, ends it.
        var gone = new List<string>();
        if (prev.BankInputs == true && prev.RowId != row.RowId && prev.Hours > 0 && prev.XpPerHour > 0 && level < LevelCap)
        {
            double hoursToNext = Math.Max(0, ExperienceTable.XpForLevel(level + 1) - xp) / prev.XpPerHour;
            foreach (var (id, q) in prev.Costs ?? new Dictionary<string, double>())
                if (!_lists.Free.Contains(id) && _bank.GetValueOrDefault(id) < Math.Max(1, q / prev.Hours * hoursToNext * (1 - 1e-9)))
                    gone.Add(_rates.ItemName(id));
        }
        bool unlocks = prev.RowId != row.RowId && row.LevelRequired == level && level > prev.FromLevel;
        if (gone.Count > 0 && !unlocks) return $"The bank's {string.Join(", ", gone)} runs short for another level";
        if (prev.RowId == row.RowId)
        {
            if (prev.Variant != row.Variant)
                return row.Variant == PlanRow.NoPotion ? $"Without the toolbelt's consumables from level {level}: faster in total time"
                    : $"With the toolbelt's consumables from level {level}: faster in total time";
            return prev.BankInputs == true && bankInputs == false ? "The bank's inputs ran out: the rest are got first" : null;
        }
        return unlocks ? $"{row.Name} unlocks at level {level}"
            : $"Faster in total time from level {level}";
    }

    private static void AddSegment(PlanStep step, PlanSegment seg)
    {
        // A sliver (under one action) joins its neighbour of the same row whatever its inputs came from.
        if (step.Segments.Count > 0 && step.Segments[^1] is var last && last.Skill == seg.Skill && last.RowId == seg.RowId
            && last.Variant == seg.Variant && (last.BankInputs == seg.BankInputs || last.Actions < 1 || seg.Actions < 1))
        {
            double hours = last.Hours + seg.Hours;
            double xpRate = hours > 0 ? (last.XpPerHour * last.Hours + seg.XpPerHour * seg.Hours) / hours : seg.XpPerHour;
            step.Segments[^1] = last with
            {
                ToLevel = seg.ToLevel, ToXp = seg.ToXp, Hours = hours, XpPerHour = xpRate, Actions = last.Actions + seg.Actions,
                BankInputs = last.Actions >= seg.Actions ? last.BankInputs : seg.BankInputs,
                Gives = PlanSegment.Plus(last.Gives, seg.Gives), Costs = PlanSegment.Plus(last.Costs, seg.Costs),
            };
        }
        else step.Segments.Add(seg);
    }

    private static void AddSkill(PlanStep step, string entity, double from, double to)
    {
        int i = step.Skills.FindIndex(s => s.Skill == entity);
        if (i < 0) step.Skills.Add(new PlanSkillChange(entity, Level(from), Level(to), to - from, from));
        else step.Skills[i] = step.Skills[i] with { ToLevel = Level(to), XpGained = step.Skills[i].XpGained + (to - from) };
    }

    // ---- goals --------------------------------------------------------------------------------------------------

    private const string BankLasts = "The bank's inputs last";

    private PlanStep SolveLevel(SkillLevelGoal g)
    {
        int target = Math.Clamp(g.Target, 1, LevelCap);
        var step = new PlanStep { GoalId = g.Id, Title = $"{_rates.SkillName(g.Skill)} → level {target}", Skill = g.Skill };
        string? entity = _rates.SkillEntity(g.Skill);
        if (entity is not null && Level(_xp.GetValueOrDefault(entity)) >= target)
        {
            step.Notes.Add("Already at or above this level.");
            return step;
        }
        var chosen = g.Rows.ToHashSet(StringComparer.Ordinal);
        if (g.Method == LevelMethod.Chosen && chosen.Count == 0)
        {
            step.Reached = false;
            step.Notes.Add("No action chosen.");
            return step;
        }
        double goalXp = ExperienceTable.XpForLevel(target);
        // The calculators' own way first, stretch by stretch; whatever it leaves (or the blacklist rules out) is picked level by level.
        if (g.Method == LevelMethod.Fastest && entity is not null && !_overnight && _sources is null or { Count: 0 } && _options is null or { Count: 0 })
            foreach (var leg in _rates.Route(g.Skill, _xp.GetValueOrDefault(entity), target, _bank))
            {
                if (Math.Min(goalXp, leg.ToXp) is var until && until <= _xp.GetValueOrDefault(entity)) continue;
                RunSkill(step, g.Skill, new Stop.Xp(until), (rows, prev) => Best(rows, prev, leg.RowId) ?? Best(rows, prev), g.Id);
                if (!step.Reached) break;
            }
        if (step.Reached) RunSkill(step, g.Skill, new Stop.Xp(goalXp), (rows, prev) => Best(rows, prev), g.Id);
        var variants = step.Segments.Where(x => x.Variant == PlanRow.NoPotion).Select(x => x.Name).Distinct().ToList();
        if (variants.Count > 0) step.Notes.Add($"{Names(variants)}: faster in total time without the toolbelt's consumables (potions, tools…) than with them (made or from the bank).");
        return step;

        PlanRow? Best(IReadOnlyList<PlanRow> rows, PlanRow? prev, string? only = null)
        {
            double Score(PlanRow r) => g.Method is LevelMethod.Fastest or LevelMethod.SelfSufficient ? SelfSufficientScore(r, entity, goalXp) : r.XpPerHour;
            // With and without the toolbelt's consumables: the setup that needs them must win clearly.
            var bare = rows.Where(r => r.Variant == PlanRow.NoPotion).Select(r => r.RowId).ToHashSet(StringComparer.Ordinal);
            var scored = rows.Where(r => r.Unlocked && r.XpPerHour > 0 && (g.Method != LevelMethod.Chosen || chosen.Contains(r.RowId)) && (only is null || r.RowId == only))
                .Select(r => (Row: r, Score: Score(r) / (r.Variant is null && bare.Contains(r.RowId) ? ConsumableMargin : 1)))
                .Where(x => x.Score > 0).ToList();
            var best = scored.Count == 0 ? default : scored.MaxBy(x => x.Score);
            // Overnight friendly: keep the action unless switching saves more than a switch is worth over the rest of the goal.
            if (_overnight && prev is not null && best.Row is not null && entity is not null
                && scored.FirstOrDefault(x => x.Row.RowId == prev.RowId && x.Row.Variant == prev.Variant) is { Row: not null } keep && keep.Row != best.Row)
            {
                double rest = goalXp - _xp.GetValueOrDefault(entity);
                if (rest / keep.Score - rest / best.Score < SwitchHours) return keep.Row;
            }
            return best.Row;
        }
    }

    /// <summary>
    /// XP per hour of total time over this level: the row's XP plus the XP to this skill from getting the
    /// inputs the bank (as the plan has it) doesn't cover, over the row's time plus the hours to get those inputs from
    /// scratch. Inputs the bank covers cost nothing.
    /// </summary>
    /// <remarks>An input the planner has no way to get rules the row out, unless the bank covers the stretch.</remarks>
    private double SelfSufficientScore(PlanRow r, string? entity, double goalXp)
    {
        if (entity is null) return r.XpPerHour;
        double xp = _xp.GetValueOrDefault(entity);
        int level = Level(xp);
        // Judged over the whole level (not the sliver left of it), so the pick doesn't flip at every level's tail.
        double span = Math.Min(goalXp, level < LevelCap ? ExperienceTable.XpForLevel(level + 1) : goalXp) - ExperienceTable.XpForLevel(level);
        double stretch = Math.Max(1e-6, Math.Max(span, Math.Min(goalXp, xp + 1) - xp) / r.XpPerHour);
        var (extra, inputXp) = InputCost(r, stretch, entity);
        if (!double.IsFinite(extra)) return 0;
        // Overnight friendly: each input to make is one more job, spread over the rest of the goal on this action.
        if (_overnight && r.Costs.Any(kv => kv.Value > 0 && !_lists.Free.Contains(kv.Key) && _bank.GetValueOrDefault(kv.Key) < kv.Value * stretch))
        {
            double restHours = Math.Max(stretch, (goalXp - xp) / r.XpPerHour);
            int jobs = r.Costs.Count(kv => kv.Value > 0 && !_lists.Free.Contains(kv.Key) && _bank.GetValueOrDefault(kv.Key) < kv.Value * stretch);
            extra += jobs * SwitchHours / restHours;
        }
        return (r.XpPerHour + inputXp) / (1 + extra);
    }

    /// <summary>
    /// Per hour of a row over a stretch of <paramref name="stretch"/> hours: the hours to get the inputs the bank doesn't
    /// cover (+∞ when one can't be got), and the XP to <paramref name="entity"/> getting them gives.
    /// </summary>
    private (double Hours, double Xp) InputCost(PlanRow r, double stretch, string? entity)
    {
        double extra = 0, inputXp = 0;
        foreach (var (id, perHour) in r.Costs)
        {
            if (perHour <= 0 || _lists.Free.Contains(id)) continue;
            double need = perHour * stretch;
            double shortFraction = Math.Max(0, need - Math.Max(0, _bank.GetValueOrDefault(id))) / need;
            if (shortFraction <= 1e-9) continue;
            if (_rates.UnitHours(id) is not { } h || !double.IsFinite(h)) return (double.PositiveInfinity, 0);
            extra += perHour * shortFraction * h;
            if (entity is not null) inputXp += perHour * shortFraction * SkillXpPerUnit(id, entity, 0);
        }
        return (extra, inputXp);
    }

    /// <summary>
    /// An Agility technique to a level: course runs (whichever gives the technique the most XP per hour of total time, its
    /// inputs counted), re-picked at every Agility and technique level.
    /// </summary>
    private PlanStep SolveTechnique(TechniqueGoal g)
    {
        var info = _rates.Technique(g.Technique);
        string name = info?.Name ?? g.Technique;
        var step = new PlanStep { GoalId = g.Id, Title = $"{name} technique → level {g.Target}", Skill = "agility" };
        if (info is not { } t)
        {
            step.Reached = false;
            step.Notes.Add($"Unknown Agility technique \"{g.Technique}\".");
            return step;
        }
        int target = Math.Clamp(g.Target, 1, t.Cap);
        if (target < g.Target) step.Notes.Add($"{name} stops at level {t.Cap}.");
        double from = _tech.GetValueOrDefault(g.Technique);
        double want = Melvor.Core.Saves.MoreProgressReader.TechniqueXpFor(target);
        if (from >= want - 1e-9)
        {
            step.Notes.Add($"Already {name} {TechniqueLevel(g.Technique, from)}.");
            return step;
        }
        RunSkill(step, "agility", new Stop.Technique(g.Technique, want), (rows, last) =>
        {
            double Rate(PlanRow r) => r.Progress?.GetValueOrDefault(g.Technique) ?? 0;
            var usable = rows.Where(r => r.Unlocked && Rate(r) > 0)
                .Select(r => (Row: r, Cost: InputCost(r, 1, null).Hours)).Where(x => double.IsFinite(x.Cost)).ToList();
            if (usable.Count == 0) return null;
            // Technique XP per hour of total time (inputs made count); a setup with consumables must be 5 % faster to win.
            double Score((PlanRow Row, double Cost) x) => Rate(x.Row) / (1 + x.Cost) * (x.Row.Costs.Count > 0 ? 1 / 1.05 : 1);
            var best = usable.MaxBy(Score);
            // Overnight friendly: keep the action while it is within the switch allowance.
            if (_overnight && last is not null && usable.FirstOrDefault(x => x.Row.RowId == last.RowId && x.Row.Variant == last.Variant) is { Row: not null } keep
                && Score(keep) >= Score(best) * 0.95) return keep.Row;
            return best.Row;
        }, g.Id);
        double to = _tech.GetValueOrDefault(g.Technique);
        int fromLevel = TechniqueLevel(g.Technique, from), toLevel = TechniqueLevel(g.Technique, to);
        step.Notes.Insert(0, $"{name} technique {fromLevel} → {toLevel} ({to - from:N0} technique XP).");
        if (step.Segments.Count == 0 && step.Reached)
        {
            step.Reached = false;
            step.Notes.Add($"No unlocked course trains {name}: courses that give technique XP have obstacles of that technique.");
        }
        return step;
    }

    private PlanStep SolveAction(ActionGoal g)
    {
        var ids = g.Rows.ToHashSet(StringComparer.Ordinal);
        var step = new PlanStep { GoalId = g.Id, Title = $"{string.Join(" / ", g.Rows)} × {g.Count:N0}", Skill = g.Skill, RowId = g.Rows.Count == 1 ? g.Rows[0] : null };
        var names = new List<string>();
        RunSkill(step, g.Skill, new Stop.Actions(Math.Max(0, g.Count), g.PerHour), (rows, _) =>
        {
            var mine = rows.Where(r => ids.Contains(r.RowId)).ToList();
            if (names.Count == 0) names.AddRange(mine.Select(r => r.Name));
            // What counts per hour of total time (a potion that speeds the action up but takes longer to make loses).
            return mine.Where(r => r.Unlocked && g.PerHour(r) > 0)
                .Select(r => (Row: r, Cost: InputCost(r, 1, null).Hours))
                .OrderBy(x => double.IsFinite(x.Cost) ? 0 : 1).ThenByDescending(x => g.PerHour(x.Row) / (1 + (double.IsFinite(x.Cost) ? x.Cost : 0)))
                .Select(x => x.Row).FirstOrDefault();
        }, g.Id);
        if (names.Count == 0)
        {
            var banned = AllRows(g.Skill).Where(r => ids.Contains(r.RowId)).ToList();
            if (banned.Count > 0)
            {
                step.Reached = false;
                step.Notes.Add($"{Names(banned.Select(r => r.Name))}: uses or makes a blacklisted item — remove it from the blacklist to plan it.");
                return Retitle(step, $"{Names(banned.Select(r => r.Name))} × {g.Count:N0}");
            }
            step.Notes.Add($"Action not found in {_rates.SkillName(g.Skill)}.");
            return step;
        }
        if (!step.Reached) step.Notes.Add(names.Count == 1 ? $"{names[0]} isn't unlocked yet — add a level goal before it." : "None of these is unlocked yet — add a level goal before it.");
        string what = names.Count == 1 ? names[0] : names.Count <= 3 ? string.Join(" / ", names) : $"any of {names.Count} {_rates.SkillName(g.Skill)} actions";
        return Retitle(step, $"{what} × {g.Count:N0}");
    }

    private static PlanStep Retitle(PlanStep s, string title)
    {
        var copy = new PlanStep { GoalId = s.GoalId, Title = title, Hours = s.Hours, Reached = s.Reached, ItemId = s.ItemId, Skill = s.Skill, RowId = s.RowId, CombatSpot = s.CombatSpot, Enemy = s.Enemy, Kills = s.Kills, FightLoadout = s.FightLoadout, Source = s.Source, Quantity = s.Quantity };
        copy.Segments.AddRange(s.Segments);
        copy.Skills.AddRange(s.Skills);
        foreach (var (k, v) in s.Consumed) copy.Consumed[k] = v;
        foreach (var (k, v) in s.Produced) copy.Produced[k] = v;
        foreach (var (k, v) in s.Missing) copy.Missing[k] = v;
        foreach (var (k, v) in s.FromBank) copy.FromBank[k] = v;
        copy.Notes.AddRange(s.Notes);
        copy.Children.AddRange(s.Children);
        copy.DroppedBy.AddRange(s.DroppedBy);
        copy.Sources.AddRange(s.Sources);
        foreach (var (k, v) in s.Free) copy.Free[k] = v;
        foreach (var (k, v) in s.Currencies) copy.Currencies[k] = v;
        return copy;
    }

    /// <summary>Every way to get an item, with the option each makes (see <see cref="PlanStep.Sources"/>).</summary>
    private sealed record ItemWays(List<(PlanSourceOption Option, string Skill, PlanRow Row)> Rows,
        List<(PlanSourceOption Option, PlanCombatSource Fight)> Fights, List<(PlanSourceOption Option, PlanRecipe Recipe)> Recipes,
        List<(PlanSourceOption Option, PlanPassive Passive)> Passives)
    {
        public IEnumerable<PlanSourceOption> All => Rows.Select(r => r.Option).Concat(Fights.Select(f => f.Option)).Concat(Recipes.Select(r => r.Option))
            .Concat(Passives.Select(p => p.Option))
            .OrderByDescending(o => o.Available).ThenBy(o => o.HoursPerUnit ?? double.PositiveInfinity).ThenByDescending(o => o.PerHour);

        /// <summary>Those whose key starts with <paramref name="from"/>.</summary>
        public ItemWays Only(string from)
        {
            bool Fits(PlanSourceOption o) => o.Key.StartsWith(from, StringComparison.Ordinal);
            return new([.. Rows.Where(r => Fits(r.Option))], [.. Fights.Where(f => Fits(f.Option))], [.. Recipes.Where(r => Fits(r.Option))], [.. Passives.Where(p => Fits(p.Option))]);
        }
    }

    /// <summary>
    /// Items the plan will still ask for: item goals not planned yet and inputs not got yet (item id → quantity). A row that
    /// makes several items is credited for the others this covers (<see cref="CoProductCredit"/>).
    /// </summary>
    private readonly Dictionary<string, double> _wanted = new(StringComparer.Ordinal);

    private void Want(string itemId, double q)
    {
        double v = _wanted.GetValueOrDefault(itemId) + q;
        if (v > 1e-9) _wanted[itemId] = v;
        else _wanted.Remove(itemId);
    }

    /// <summary>What of an item the plan still wants beyond the bank.</summary>
    private double Outstanding(string itemId) => Math.Max(0, _wanted.GetValueOrDefault(itemId) - Math.Max(0, _bank.GetValueOrDefault(itemId)));

    /// <summary>
    /// Hours per unit of <paramref name="itemId"/> a row saves by also making other items the plan still wants (a Steam Rune
    /// Pack's Water Runes when Fire Runes are being got and Water Runes are wanted later): each such item per unit (up to
    /// what is wanted, over <paramref name="need"/> units) times its own hours per unit from scratch.
    /// </summary>
    private double CoProductCredit(PlanRow row, string itemId, double rate, double need)
    {
        double credit = 0;
        foreach (var (y, perHour) in row.Gives)
        {
            if (y == itemId || !(perHour > 0) || row.Costs.ContainsKey(y) || _lists.Free.Contains(y) || _lists.Banned.Contains(y)) continue;
            double wanted = Outstanding(y);
            if (wanted <= 1e-9 || _rates.UnitHours(y) is not { } h || !double.IsFinite(h) || h <= 0) continue;
            credit += Math.Min(perHour / rate, wanted / Math.Max(need, 1e-9)) * h;
        }
        return credit;
    }

    /// <summary>A row with the toolbelt's consumables is taken over the same row without them only when this much faster.</summary>
    private const double ConsumableMargin = 1.05;

    /// <summary>Drops under this chance per open get a warning: expected values hide the variance.</summary>
    private const double RareChance = 0.01;

    /// <summary>
    /// Every way to get <paramref name="need"/> of an item at the plan's levels: calculator rows (the setup — with or
    /// without the toolbelt's consumables — that is faster in total time), enemies that drop it (<paramref name="combat"/>)
    /// and shop purchases, openables and upgrades. Each option's hours per unit counts its inputs' hours from scratch for
    /// the part the bank doesn't cover. <paramref name="from"/>: only those whose key starts with this (null: any).
    /// </summary>
    private ItemWays Ways(string itemId, double need, bool combat = true, IReadOnlySet<string>? visiting = null, string? from = null)
    {
        var rows = new List<(PlanSourceOption, string, PlanRow)>();
        var fights = new List<(PlanSourceOption, PlanCombatSource)>();
        var recipes = new List<(PlanSourceOption, PlanRecipe)>();
        foreach (var p in _rates.Producers(itemId))
        {
            (PlanRow Row, double Hours, double Judged)? best = null;
            foreach (var r0 in Rows(p.Skill).Where(r => r.RowId == p.RowId))
            {
                double rate = r0.Gives.GetValueOrDefault(itemId);
                // A setup that spends an item already on this chain (a chisel to make the chisel) can't be used.
                double h = rate > 0 && (visiting is null || !r0.Costs.Keys.Any(visiting.Contains))
                    ? UnitCost(1 / rate, r0.Costs.Select(kv => (kv.Key, kv.Value / rate)), need) : double.PositiveInfinity;
                // Other items it makes that the plan still wants count for their own hours saved.
                if (double.IsFinite(h)) h = Math.Max(0, h - CoProductCredit(r0, itemId, rate, need));
                // Toolbelt consumables must earn their place: a setup that needs them wins only when clearly faster
                // (a deep chain of tools for a hair of speed isn't worth planning).
                double judged = r0.Variant is null ? h * ConsumableMargin : h;
                if (best is null || judged < best.Value.Judged) best = (r0, h, judged);
            }
            if (best is not { } b) continue;
            double perHour = b.Row.Gives.GetValueOrDefault(itemId);
            rows.Add((new PlanSourceOption($"row:{p.Skill}/{p.RowId}", b.Row.Name, p.Skill, perHour, b.Row.Unlocked && perHour > 0,
                Finite(b.Hours)), p.Skill, b.Row));
        }
        if (combat)
            foreach (var src in _rates.CombatSources(itemId, _inner, _cancel).Where(f => f.Gives.ContainsKey(itemId)))
                fights.Add(FightWay(src, itemId, need));
        foreach (var rec in _rates.Recipes(itemId, _xp))
        {
            if (_lists.Banned.Overlaps(rec.Costs.Keys)) continue;
            double per = rec.Gives.GetValueOrDefault(itemId);
            if (per <= 0) continue;
            string? note = rec.Why;
            bool available = rec.Available;
            if (available && rec.MaxUses is { } max && max * per < need - 1e-9)
            {
                available = false;
                note = $"buy limit: {max * per:N0} left";
            }
            double h = UnitCost(0, rec.Costs.Select(kv => (kv.Key, kv.Value / per)), need);
            if (note is null && rec.Kind == PlanRecipe.Open && rec.Chances.GetValueOrDefault(itemId, 1) < RareChance)
                note = $"{rec.Chances[itemId]:P2} per open: expected values hide the variance";
            // What one item takes from it (items and currencies), for the source list.
            var takes = rec.Costs.Concat(rec.Currencies).Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value / per, StringComparer.Ordinal);
            recipes.Add((new PlanSourceOption(rec.Key, rec.Name, null, 0, available, Finite(h), note, takes), rec));
        }
        var passives = new List<(PlanSourceOption, PlanPassive)>();
        foreach (var p in _rates.Passives(itemId, _xp))
        {
            if (_lists.Banned.Overlaps(p.Costs.Keys)) continue;
            double rate = p.Gives.GetValueOrDefault(itemId);
            bool usable = p.Available && rate > 0;
            double h = double.PositiveInfinity;
            string? note = p.Note;
            if (usable)
            {
                double wait = PassiveWait(p, need / rate, need, rate);
                h = UnitCost(wait / Math.Max(need, 1e-9), p.Costs.Select(kv => (kv.Key, kv.Value / rate)), need);
                note ??= wait > 1e-6 ? $"waits {wait:0.#} h for it" : "ready without waiting";
            }
            passives.Add((new PlanSourceOption(PassivePrefix + p.Key, p.Name, null, rate, usable, Finite(h), note), p));
        }
        var ways = new ItemWays(rows, fights, recipes, passives);
        if (from is not null) ways = ways.Only(from);
        InBestGear(ways, itemId, need);
        return ways;
    }

    private static double? Finite(double h) => double.IsFinite(h) ? h : null;

    /// <summary>A fight as a way to get the item: the loadout as searched or its stocked variant (supplies the bank has), the one with fewer hours, supplies made counted.</summary>
    private (PlanSourceOption Option, PlanCombatSource Fight) FightWay(PlanCombatSource src, string itemId, double need)
    {
        (PlanCombatSource F, double H)? pick = null;
        foreach (var f in Variants(src).Where(f => f.Gives.ContainsKey(itemId)))
        {
            double all = f.HoursFor(itemId, need);
            double h = double.IsFinite(all) ? UnitCost(all / need, FightSupplies(Fed(f, all), all).Select(x => (x.Id, x.Need / need)), need) : double.PositiveInfinity;
            if (pick is null || h < pick.Value.H) pick = (f, h);
        }
        var (best, hours) = pick!.Value;
        double perHour = best.Gives[itemId];
        bool won = perHour > 0, untried = !won && best.Loadout is null;
        return (new PlanSourceOption($"enemy:{best.EnemyId}", best.Name, null, perHour, won, Finite(hours),
            won ? null : untried ? "you can't win it in what you're wearing: pick it to use the best gear you own" : "even the best gear you own can't win it", Untried: untried), best);
    }

    /// <summary>How many fights for an item get a search for gear; twice as many when none of them can be won.</summary>
    private const int BestGearTried = 4;

    /// <summary>
    /// Fights that what you wear can't win are judged in the best gear you own, as the game's queue puts that on: the one you
    /// chose, and the likeliest few when nothing else gives the item. The others stay <see cref="PlanSourceOption.Untried"/>.
    /// </summary>
    private void InBestGear(ItemWays ways, string itemId, double need)
    {
        var fights = ways.Fights;
        string? chosen = _sources?.GetValueOrDefault(itemId);
        if (chosen == BuySource) return;
        Try(fights.FindIndex(f => f.Option.Key == chosen));
        if (ways.All.Any(o => o.Available)) return;
        for (int i = 0, tried = 0; i < fights.Count && (tried < BestGearTried || tried < 2 * BestGearTried && !fights.Any(f => f.Option.Available)); i++)
            if (Try(i)) tried++;

        bool Try(int i)
        {
            if (i < 0 || !fights[i].Option.Untried || _rates.BestFight(fights[i].Fight.EnemyId, _inner, _cancel) is not { } found || !found.Gives.ContainsKey(itemId)) return false;
            fights[i] = FightWay(found with { WornCannot = true, Stocked = found.Stocked is { } s ? s with { WornCannot = true } : null }, itemId, need);
            return true;
        }
    }

    /// <summary>
    /// Hours per unit: <paramref name="own"/> plus each input per unit times its hours from scratch, for the part of
    /// <paramref name="need"/> units the bank doesn't cover (whitelisted inputs free; +∞ when one can't be got).
    /// </summary>
    /// <remarks>Overnight friendly: the source's own job (a timed action, <paramref name="own"/> &gt; 0) and each input to get add
    /// <see cref="SwitchHours"/> over the <paramref name="need"/> units.</remarks>
    private double UnitCost(double own, IEnumerable<(string Id, double PerUnit)> inputs, double need)
    {
        double total = own;
        int jobs = own > 0 ? 1 : 0;
        foreach (var (id, perUnit) in inputs)
        {
            if (perUnit <= 0 || _lists.Free.Contains(id)) continue;
            if (_lists.Banned.Contains(id)) return double.PositiveInfinity;
            double q = perUnit * Math.Max(need, 1e-9);
            double shortFraction = Math.Max(0, q - Math.Max(0, _bank.GetValueOrDefault(id))) / q;
            if (shortFraction <= 1e-9) continue;
            double h = GetHours(id, q * shortFraction);
            if (!double.IsFinite(h)) return double.PositiveInfinity;
            total += perUnit * shortFraction * h;
            jobs++;
        }
        if (_overnight) total += jobs * SwitchHours / Math.Max(need, 1e-9);
        return total;
    }

    /// <summary>How deep <see cref="GetHours"/> looks for a crop or an animal's product under what is made of it (dough, its flour, the wheat).</summary>
    private const int GrownDepth = 3;

    /// <summary>
    /// Hours per unit to get <paramref name="q"/> of an input: from scratch, or, for what only grows on a plot or comes from an animal
    /// (or is made of that), the wait for it. +∞: it can't be got.
    /// </summary>
    private double GetHours(string id, double q, int depth = 0)
    {
        if (_rates.UnitHours(id) is { } h && double.IsFinite(h)) return h;
        double best = double.PositiveInfinity;
        if (!(q > 1e-9) || _lists.Banned.Contains(id)) return best;
        foreach (var p in _rates.Passives(id, _xp))
            if (p.Available && p.Gives.GetValueOrDefault(id) is > 0 and var rate && !_lists.Banned.Overlaps(p.Costs.Keys))
                best = Math.Min(best, PassiveWait(p, q / rate, q, rate) / q);
        if (depth >= GrownDepth) return best;
        foreach (var p in _rates.Producers(id))
            foreach (var r in Rows(p.Skill).Where(r => r.RowId == p.RowId && r.Unlocked))
            {
                if (r.Gives.GetValueOrDefault(id) is not (> 0 and var rate)) continue;
                double each = 1 / rate;
                foreach (var (input, perHour) in r.Costs)
                    if (!_lists.Free.Contains(input) && perHour / rate * q - Math.Max(0, _bank.GetValueOrDefault(input)) is > 1e-9 and var shortBy)
                        each += shortBy / q * GetHours(input, shortBy, depth + 1);
                best = Math.Min(best, each);
            }
        return best;
    }

    /// <summary>
    /// The way to take: your choice for the item when it is usable (<paramref name="note"/> says why not otherwise), else
    /// the available way with the fewest hours per unit (inputs counted), then the most per hour.
    /// </summary>
    private PlanSourceOption? Pick(string itemId, ItemWays ways, out string? note)
    {
        note = null;
        var all = ways.All.ToList();
        if (_sources?.GetValueOrDefault(itemId) is { } want && want != BuySource)
        {
            var mine = all.FirstOrDefault(o => o.Key == want);
            if (mine is { Available: true }) return mine;
            note = mine is null ? "The source you chose doesn't give this any more: using the fastest."
                : $"{mine.Name} (your choice) isn't available{(mine.Note is { } why ? $" ({why})" : " at your levels or gear")}: using the fastest.";
        }
        return all.Where(o => o.Available).OrderBy(o => o.HoursPerUnit ?? double.PositiveInfinity).ThenByDescending(o => o.PerHour).FirstOrDefault();
    }

    /// <summary>
    /// Gets an item: from the bank (when allowed), then by the way with the fewest hours per unit at the current levels
    /// (a calculator row, an enemy, a shop purchase, an openable or an upgrade), after first getting its inputs the same
    /// way (up to <see cref="MaxItemDepth"/> deep). Items with no way go to the shopping list.
    /// </summary>
    /// <param name="from">Only sources whose key starts with this (null: any).</param>
    private PlanStep SolveItem(string goalId, string itemId, double quantity, bool useBank, int depth, HashSet<string> visiting, string? from = null)
    {
        var step = new PlanStep { GoalId = goalId, Title = $"{_rates.ItemName(itemId)} × {Math.Ceiling(quantity - 1e-9):N0}", ItemId = itemId, Quantity = quantity };
        double need = Math.Max(0, quantity);
        if (_lists.Free.Contains(itemId))
        {
            // Whitelisted: always there, as many as wanted; the bank keeps what it has.
            if (need > 1e-9) step.Free[itemId] = need;
            step.Notes.Add("Whitelisted: taken as free.");
            return step;
        }
        if (_lists.Banned.Contains(itemId))
        {
            if (useBank && Math.Min(Math.Max(0, _bank.GetValueOrDefault(itemId)), need) is var owned and > 0)
            {
                step.FromBank[itemId] = owned;
                need -= owned;
            }
            if (need <= 1e-9) return step;
            GetOutside(step, itemId, need);
            step.Reached = false;
            step.Notes.Add("Blacklisted: the planner doesn't get it — remove it from the blacklist to plan it.");
            return step;
        }
        if (useBank)
        {
            // What is owned already counts (and stays in the bank: an item goal is "have N").
            double have = Math.Max(0, _bank.GetValueOrDefault(itemId));
            double covered = Math.Min(have, need);
            if (covered > 0)
            {
                step.FromBank[itemId] = covered;
                need -= covered;
            }
        }
        if (need <= 1e-9) return step;

        bool blocked = depth >= MaxItemDepth || visiting.Contains(itemId);
        var ways = blocked ? new ItemWays([], [], [], []) : Ways(itemId, need, combat: _inFightSupplies == 0, visiting: visiting, from: from);
        if (!blocked)
        {
            step.DroppedBy.AddRange(ways.Fights.Select(f => f.Fight.EnemyId));
            step.Sources.AddRange(ways.All);
        }

        if (_sources?.GetValueOrDefault(itemId) == BuySource && !blocked)
        {
            step.Source = BuySource;
            GetOutside(step, itemId, need);
            step.Notes.Add("Got outside the plan (your choice): on the shopping list.");
            return step;
        }
        string? pickNote = null;
        var pick = blocked ? null : Pick(itemId, ways, out pickNote);
        if (pickNote is not null) step.Notes.Add(pickNote);
        if (pick is not null && ways.Fights.FirstOrDefault(f => f.Option.Key == pick.Key).Fight is { } fight)
        {
            step.Source = pick.Key;
            visiting.Add(itemId);
            try { Fight(step, fight, fight.HoursFor(itemId, need), goalId, depth, visiting, (itemId, need)); }
            finally { visiting.Remove(itemId); }
            return step;
        }
        if (pick is not null && ways.Passives.FirstOrDefault(r => r.Option.Key == pick.Key).Passive is { } passive)
        {
            step.Source = pick.Key;
            visiting.Add(itemId);
            try { UsePassive(step, passive, itemId, need, goalId, depth, visiting); }
            finally { visiting.Remove(itemId); }
            return step;
        }
        if (pick is not null && ways.Recipes.FirstOrDefault(r => r.Option.Key == pick.Key).Recipe is { } recipe)
        {
            step.Source = pick.Key;
            visiting.Add(itemId);
            try { UseRecipe(step, recipe, itemId, need, goalId, depth, visiting); }
            finally { visiting.Remove(itemId); }
            if (pick.Note is not null) step.Notes.Add($"{recipe.Name}: {pick.Note}.");
            return step;
        }
        (string Skill, PlanRow Row)? best = pick is null ? null : ways.Rows.Where(r => r.Option.Key == pick.Key).Select(r => (r.Skill, r.Row)).FirstOrDefault();
        if (best is null)
        {
            GetOutside(step, itemId, need);
            step.Reached = false;
            var fights = ways.Fights;
            step.Notes.Add(depth >= MaxItemDepth ? "Too deep: bought or gathered outside the plan."
                : visiting.Contains(itemId) ? "Made from itself: get it outside the plan."
                : fights.Count > 0
                    ? fights.All(f => f.Fight.Loadout is not null)
                        ? $"Dropped by {Names(fights.Select(f => f.Fight.Name))}, but even the best loadout you own kills none there."
                        : fights.Any(f => f.Fight.Loadout is not null)
                        ? $"Dropped by {Names(fights.Select(f => f.Fight.Name))}, but even the best gear you own doesn't win against "
                          + $"{Names(fights.Where(f => f.Fight.Loadout is not null).Select(f => f.Fight.Name))}: pick another of them to look for gear for it."
                        : $"Dropped by {Names(fights.Select(f => f.Fight.Name))}, but your current combat gear "
                          + "kills none there (no ammo or runes?): find the best loadout, or fix it in the Combat sim."
                : ways.Recipes.Count > 0 ? $"{Names(ways.Recipes.Select(r => r.Option.Name + (r.Option.Note is { } n ? $" ({n})" : "")))}: not usable now."
                : ways.Passives.Count > 0 ? $"Not from your plots or pastures as they are: {Names(ways.Passives.Select(p => p.Option.Note ?? p.Option.Name))}."
                : "No skilling action, enemy, shop purchase or openable you can use gives this: see the acquisition tree.");
            return step;
        }
        step.Source = pick!.Key;
        var (skill, row) = best.Value;
        visiting.Add(itemId);
        try
        {
            var extras = CoProducts(row, itemId, need);
            // Inputs first, for the amount the current rates need (more preservation later only leaves some over).
            double perUnitHours = 1 / row.Gives[itemId];
            GetInputs(step, goalId, row.Costs.Select(kv => (kv.Key, kv.Value * perUnitHours * need)), depth, visiting);
            // The made items go to the bank (RunSkill), for the step that needed them or for later goals.
            RunSkill(step, skill, new Stop.Made(itemId, need), (rows, _) =>
                rows.FirstOrDefault(r => r.RowId == row.RowId && r.Variant == row.Variant && r.Unlocked) is { } r && r.Gives.GetValueOrDefault(itemId) > 0 ? r : null);
            if (row.Variant == PlanRow.NoPotion) step.Notes.Add("Faster in total time without the toolbelt's consumables (potions, tools…).");
            bool chosen = _sources?.GetValueOrDefault(itemId) == pick.Key;
            foreach (var (y, made, wanted) in extras)
            {
                if (wanted > 1e-9)
                    step.Notes.Add($"Also makes about {made:N0} {_rates.ItemName(y)}: to the bank, for later goals and inputs that still need {wanted:N0}.");
                else if (chosen && made >= 0.1 * need)
                    step.Notes.Add($"Also makes about {made:N0} {_rates.ItemName(y)}, which no later goal needs (an earlier goal may have made its own: "
                        + "put this goal first to use them).");
            }
        }
        finally { visiting.Remove(itemId); }
        return step;
    }

    /// <summary>The other items <paramref name="need"/> units of a row's item make (an input it spends is left out), with what the plan still wants of each.</summary>
    private List<(string Id, double Made, double Wanted)> CoProducts(PlanRow row, string itemId, double need)
    {
        double rate = row.Gives.GetValueOrDefault(itemId);
        var list = new List<(string, double, double)>();
        if (!(rate > 0)) return list;
        foreach (var (y, perHour) in row.Gives)
        {
            if (y == itemId || !(perHour > 0) || row.Costs.ContainsKey(y)) continue;
            double made = perHour / rate * need;
            if (made >= 1) list.Add((y, made, Outstanding(y)));
        }
        return list;
    }

    /// <summary>
    /// Gets each input the bank lacks as a sub-step. Each is set aside once planned (bank or made), so a later input's
    /// chain can't spend it (a Net's String taking the String made for the Trap); they go back to the bank at the end,
    /// just before the step uses them.
    /// </summary>
    private void GetInputs(PlanStep step, string goalId, IEnumerable<(string Id, double Quantity)> inputs, int depth, HashSet<string> visiting)
    {
        var reserved = new Dictionary<string, double>(StringComparer.Ordinal);
        // Every input is wanted until got: one's row can then be credited for making another (see CoProductCredit).
        var list = inputs.Where(x => x.Quantity > 0 && !_lists.Free.Contains(x.Id)).ToList();
        foreach (var (input, q) in list) Want(input, q);
        foreach (var (input, q) in list)
        {
            Want(input, -q);
            double inBank = Math.Max(0, _bank.GetValueOrDefault(input));
            if (q - inBank > 1e-9)
            {
                step.Children.Add(SolveItem(goalId, input, q - inBank, false, depth + 1, visiting));
                inBank = Math.Max(0, _bank.GetValueOrDefault(input));
            }
            double take = Math.Min(q, inBank);
            reserved[input] = reserved.GetValueOrDefault(input) + take;
            _bank[input] = inBank - take;
        }
        foreach (var (input, q) in reserved) _bank[input] = _bank.GetValueOrDefault(input) + q;
    }

    /// <summary>
    /// Buys, opens or upgrades until <paramref name="need"/> of the item: inputs first (an openable is got like any item),
    /// then every use's expected outputs go to the bank (other drops too) and its costs come out. No time of its own;
    /// GP spent is counted.
    /// </summary>
    private void UseRecipe(PlanStep step, PlanRecipe r, string itemId, double need, string goalId, int depth, HashSet<string> visiting)
    {
        double uses = need / r.Gives[itemId];
        GetInputs(step, goalId, r.Costs.Select(kv => (kv.Key, kv.Value * uses)), depth, visiting);
        Apply(step, new PlanRow(r.Key, r.Name, true, 0, 0, 1, r.Gives, r.Costs), uses, timed: false);
        foreach (var (c, q) in r.Currencies) step.Currencies[c] = step.Currencies.GetValueOrDefault(c) + q * uses;
        step.Notes.Add(r.Kind switch
        {
            PlanRecipe.Shop => $"{r.Name}: bought (no time; GP taken as free).",
            PlanRecipe.Open => $"{r.Name}: no time; expected drops, the other items go to the bank.",
            _ => $"{r.Name}: no time.",
        });
    }

    /// <summary>Source key prefix of a passive producer (<see cref="PlanPassive.Key"/>).</summary>
    public const string PassivePrefix = "passive:";

    /// <summary>
    /// Hours a step would wait for <paramref name="laneHours"/> of the lane: it starts where the lane is free (from the plan's
    /// start), after the time to get the inputs the bank lacks (seeds: got first thing, so the plots run from then), and waits
    /// for whatever isn't done by now.
    /// </summary>
    private double PassiveWait(PlanPassive p, double laneHours, double need, double rate)
    {
        double inputs = 0;
        foreach (var (id, perHour) in p.Costs)
        {
            if (perHour <= 0 || _lists.Free.Contains(id)) continue;
            double shortBy = perHour / rate * need - Math.Max(0, _bank.GetValueOrDefault(id));
            if (shortBy > 1e-9) inputs += shortBy * (_rates.UnitHours(id) ?? 0);
        }
        double start = Math.Max(_laneBusy.GetValueOrDefault(p.Lane), inputs);
        return Math.Max(0, start + laneHours - _clock);
    }

    private LaneUse Use(string key, string name, string kind)
    {
        if (!_laneUse.TryGetValue(key, out var u)) _laneUse[key] = u = new LaneUse(name, kind);
        return u;
    }

    /// <summary>
    /// Takes <paramref name="need"/> of the item from a passive lane: its inputs first (seeds, compost, animal food), then
    /// the lane grows or makes it from where it is free (the plan's start, or now if inputs had to be got); the step waits
    /// only for what isn't ready by now. Its XP goes to the plan; the lane is spoken for until then.
    /// </summary>
    private void UsePassive(PlanStep step, PlanPassive p, string itemId, double need, string goalId, int depth, HashSet<string> visiting)
    {
        double rate = p.Gives[itemId];
        double laneHours = need / rate;
        int before = step.Children.Count;
        GetInputs(step, goalId, p.Costs.Select(kv => (kv.Key, kv.Value * laneHours)), depth, visiting);
        // Inputs it had to get (seeds) are best got first thing in the plan: the lane then runs from when they're done.
        double inputHours = step.Children.Skip(before).Sum(c => c.TotalHours);
        double start = Math.Max(_laneBusy.GetValueOrDefault(p.Lane), inputHours);
        if (inputHours > 1e-9)
            step.Notes.Add($"Get its inputs first thing in the plan ({inputHours:0.#} h, before the first step) so {p.LaneName} runs from then.");
        double end = start + laneHours;
        _laneBusy[p.Lane] = end;
        double wait = Math.Max(0, end - _clock);
        step.Lane = p.Lane;
        var use = Use(p.Lane, p.LaneName, p.Kind);
        if (wait > 1e-9)
        {
            step.Hours += wait;
            step.Wait += wait;
            _clock += wait;
            use.Waited += wait;
            step.Notes.Add($"Waits {wait:0.#} h for {p.LaneName} to finish it (it runs alongside the plan from hour {start:0.#}).");
        }
        else step.Notes.Add($"{p.LaneName}: grown or made alongside the earlier steps (hours {start:0.#}–{end:0.#} of the plan), no wait.");
        var row = new PlanRow(PassivePrefix + p.Key, p.Name, true, 0, p.XpPerHour, 0, p.Gives, p.Costs);
        Apply(step, row, laneHours, timed: false);
        use.Hours += laneHours;
        foreach (var (id, perHour) in p.Gives) use.Gave[id] = use.Gave.GetValueOrDefault(id) + perHour * laneHours;
        foreach (var (id, perHour) in p.Costs) use.Took[id] = use.Took.GetValueOrDefault(id) + perHour * laneHours;
        if (p.XpPerHour > 0)
        {
            double from = _xp.GetValueOrDefault(p.Skill), gained = p.XpPerHour * laneHours;
            _xp[p.Skill] = from + gained;
            AddSkill(step, p.Skill, from, from + gained);
            use.Xp[p.Skill] = use.Xp.GetValueOrDefault(p.Skill) + gained;
        }
    }

    /// <summary>
    /// Fights the enemy for <paramref name="hours"/>: its supplies first (sub-steps, unless fight supplies are off), then its
    /// drops, uses and XP through the plan. <paramref name="want"/>: the drop it is fought for; it ends when there are that many.
    /// </summary>
    private void Fight(PlanStep step, PlanCombatSource f, double hours, string goalId, int depth, HashSet<string> visiting, (string Id, double Need)? want = null)
    {
        if (f.BankSupplies)
            step.Notes.Add("Loadout without the ammo, runes or potions the bank is short of: sooner than making them for the fastest loadout.");
        f = Fed(f, hours);
        FoodNote(step, f);
        step.Enemy = f.EnemyId;
        step.FightLoadout = f.Loadout;
        step.Kills += f.KillsPerHour * hours;
        var supplies = FightSupplies(f, hours);
        foreach (var x in supplies.Where(x => x.SelfFed > 0.5))
            step.Notes.Add($"Self-feeding: {f.Name} drops {_rates.ItemName(x.Id)} it uses; {x.SelfFed:N0} of the {x.Use:N0} used are counted as covered (expected drops less one standard deviation).");
        if (_fightSupplies)
        {
            _inFightSupplies++;
            try { GetInputs(step, goalId, supplies.Select(x => (x.Id, x.Need)), depth, visiting); }
            finally { _inFightSupplies--; }
        }
        var gives = f.Gives;
        if (want is { } w && f.Odds?.GetValueOrDefault(w.Id) is { } odds)
        {
            // The last drop can bring more than are left to get. That's luck: nothing later counts on it.
            if (gives.GetValueOrDefault(w.Id) * hours > w.Need) gives = new Dictionary<string, double>(gives, StringComparer.Ordinal) { [w.Id] = w.Need / hours };
            if (odds.Most > 1 && w.Need < odds.Most)
                step.Notes.Add($"{f.Name} drops {(odds.Least < odds.Most ? $"{odds.Least:N0} to {odds.Most:N0}" : $"{odds.Most:N0}")} {_rates.ItemName(w.Id)} at a time, so you can end up with more than you asked for.");
        }
        Apply(step, new PlanRow("enemy:" + f.EnemyId, f.Name, true, 0, f.XpPerHour.Values.Sum(), f.KillsPerHour, gives, f.Costs), hours);
        foreach (var (skill, perHour) in f.XpPerHour)
        {
            if (perHour <= 0) continue;
            double from = _xp.GetValueOrDefault(skill);
            _xp[skill] = from + perHour * hours;
            AddSkill(step, skill, from, _xp[skill]);
        }
        step.Notes.Add(f.Loadout is null ? "Fight rates with your current gear and levels (they don't change as levels rise)."
            : (f.WornCannot ? "What you're wearing can't win this fight. " : "") + "Fight rates with the best loadout you own for this enemy, at your current levels (they don't change as levels rise).");
    }

    /// <summary>A fight and its stocked variant (<see cref="PlanCombatSource.Stocked"/>), when it has one.</summary>
    private static IEnumerable<PlanCombatSource> Variants(PlanCombatSource f) => f.Stocked is { } s ? [f, s] : [f];

    /// <summary>The fight with its food picked (<see cref="FoodMix"/>) for <paramref name="hours"/> of it, as costs.</summary>
    private PlanCombatSource Fed(PlanCombatSource f, double hours)
    {
        if (f.FoodHp is not { PerHour: > 0 } need || !(hours > 0)) return f;
        var costs = new Dictionary<string, double>(f.Costs, StringComparer.Ordinal);
        foreach (var (id, q) in FoodMix(need, need.PerHour * hours, hours)) costs[id] = costs.GetValueOrDefault(id) + q / hours;
        return f with { Costs = costs, FoodHp = null };
    }

    /// <summary>Which food a fight eats (when it eats any).</summary>
    private void FoodNote(PlanStep step, PlanCombatSource fed)
    {
        var foods = _rates.Foods().Select(x => x.ItemId).ToHashSet(StringComparer.Ordinal);
        var eaten = fed.Costs.Keys.Where(foods.Contains).Select(_rates.ItemName).ToList();
        if (eaten.Count > 0) step.Notes.Add($"Food: {string.Join(", ", eaten)} (the bank's food first, any that lasts an hour or more; the rest made as the food with the fewest hours per HP).");
    }

    /// <summary>
    /// Items to eat for <paramref name="hp"/> HP over <paramref name="hours"/>: a whitelisted food when there is one; else the
    /// bank's foods, biggest stock first, each only when it lasts at least an hour of the fight or covers what is left (no
    /// switching food every few minutes); the rest made as the food with the fewest hours per HP (the fight's own food when
    /// none can be made).
    /// </summary>
    private Dictionary<string, double> FoodMix(PlanFoodNeed need, double hp, double hours)
    {
        var mix = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!(hp > 0)) return mix;
        var foods = _rates.Foods().Where(x => x.Hp > 0 && double.IsFinite(x.Hp) && !_lists.Banned.Contains(x.ItemId)).ToList();
        if (foods.Where(x => _lists.Free.Contains(x.ItemId)).MaxBy(x => x.Hp) is { } free)
        {
            mix[free.ItemId] = hp / free.Hp;
            return mix;
        }
        double left = hp, hourHp = hp / Math.Max(hours, 1e-9);
        foreach (var (food, stock) in foods.Select(x => (x, Math.Max(0, _bank.GetValueOrDefault(x.ItemId)) * x.Hp)).Where(t => t.Item2 > 0)
                     .OrderByDescending(t => t.Item2))
        {
            if (left <= 1e-9) break;
            if (stock < Math.Min(left, hourHp) * (1 - 1e-9)) continue;
            double take = Math.Min(stock, left);
            mix[food.ItemId] = mix.GetValueOrDefault(food.ItemId) + take / food.Hp;
            left -= take;
        }
        if (left <= 1e-9) return mix;
        var make = foods.Select(x => (Food: x, H: _rates.UnitHours(x.ItemId))).Where(t => t.H is { } h && double.IsFinite(h) && h >= 0)
            .OrderBy(t => t.H!.Value / t.Food.Hp).Select(t => t.Food).FirstOrDefault();
        (string Id, double Hp)? pick = make is not null ? (make.ItemId, make.Hp)
            : need.Food is { } own && need.FoodItemHp > 0 && !_lists.Banned.Contains(own) ? (own, need.FoodItemHp) : null;
        if (pick is { } p) mix[p.Id] = mix.GetValueOrDefault(p.Id) + left / p.Hp;
        return mix;
    }

    /// <summary>
    /// What <paramref name="hours"/> of the fight use, and the part to get: an item the enemy also drops covers its own use
    /// up to the expected drops less one standard deviation (drop counts taken as Poisson: SD = √expected).
    /// </summary>
    internal static List<(string Id, double Use, double SelfFed, double Need)> FightSupplies(PlanCombatSource f, double hours)
    {
        var list = new List<(string, double, double, double)>();
        foreach (var (id, perHour) in f.Costs)
        {
            double use = perHour * hours;
            if (!(use > 0)) continue;
            double dropped = Math.Max(0, f.Gives.GetValueOrDefault(id)) * hours;
            double fed = Math.Min(use, Math.Max(0, dropped - Math.Sqrt(dropped)));
            list.Add((id, use, fed, use - fed));
        }
        return list;
    }

    /// <summary>
    /// A combat mastery task's kills (or damage): the eligible enemy that gets it done in the fewest hours, its supplies
    /// counted, with the best loadout you own for the task's style and stance.
    /// </summary>
    private static string KillWhat(KillGoal g) =>
        g.Evades ? $"{g.Count:N0} evades" : g.MinHit is { } mh ? $"{g.Count:N0} hits of ≥ {mh:N0}" : g.Damage ? $"{g.Count:N0} damage" : $"{g.Count:N0} kills";

    private static string KillTitle(KillGoal g) => g.Label is { } l ? $"{l} ({KillWhat(g)})" : $"Fight: {KillWhat(g)}";

    private PlanStep SolveKill(KillGoal g)
    {
        var step = new PlanStep { GoalId = g.Id, Title = KillTitle(g) };
        if (g.Count <= 0) return step;
        if (SharedFight(g, step)) return step;
        var fights = g.Enemies.Count == 0 ? [] : _rates.TaskFights(g.Enemies, g.Style, g.Stance, g.Damage, _inner, _cancel, g.MinHit);
        PlanCombatSource? best = null;
        double bestHours = double.PositiveInfinity, bestJudged = double.PositiveInfinity;
        foreach (var f in fights.SelectMany(Variants))
        {
            // Per kill: 1 kill, its HP of damage, or (single hit / evades) the big hits or misses a kill brings on average.
            double perKill = g.Evades ? (f.KillsPerHour > 0 ? f.EvadesPerHour / f.KillsPerHour : 0)
                : g.MinHit is not null ? (f.KillsPerHour > 0 ? f.BigHitsPerHour / f.KillsPerHour : 0) : g.Damage ? f.Hitpoints : 1;
            if (!(f.KillsPerHour > 0) || !(perKill > 0)) continue;
            double kills = g.Count / perKill, hours = kills / f.KillsPerHour;
            double judged = UnitCost(1 / f.KillsPerHour, FightSupplies(Fed(f, hours), hours).Select(x => (x.Id, x.Need / kills)), kills) * kills;
            // A supply with no known way to get it judges +∞: the fight still counts (that supply goes to the shopping list),
            // the fastest of such fights winning.
            if (best is null || judged < bestJudged || (judged == bestJudged && hours < bestHours)) (best, bestHours, bestJudged) = (f, hours, judged);
        }
        if (best is null)
        {
            step.Reached = false;
            step.Notes.Add(g.Enemies.Count == 0 ? "No enemy in an area you can enter fits this task."
                : g.MinHit is { } need ? $"No loadout you own hits any eligible enemy you can reach for {need:N0}+ damage{StyleText(g)}."
                : g.Evades ? $"No eligible enemy you can reach attacks you and misses with the best loadout you own{StyleText(g)}."
                : $"None of the eligible enemies you can reach is killed with the best loadout you own{StyleText(g)}.");
            return step;
        }
        // A goal named after its one enemy (added by hand) already says which.
        bool named = g.Enemies.Count == 1 && g.Label == best.Name;
        if (!named) step.Title = $"{step.Title}: {best.Name}";
        if (fights.Count > 1)
            step.Notes.Add($"{best.Name}: the fastest of {fights.Count} likely enemies searched (of {g.Enemies.Count} eligible){StyleText(g)}.");
        else if (!named || StyleText(g).Length > 0)
            step.Notes.Add(named ? $"Fought{StyleText(g)}." : $"{best.Name}{StyleText(g)}.");
        Fight(step, best, bestHours, g.Id, 0, []);
        return step;

    }

    private static string StyleText(KillGoal g) => StyleText(g.Style, g.Stance);

    private static string StyleText(string? style, string? stance) =>
        style is null && stance is null ? "" : $" ({string.Join(", ", new[] { style, stance }.OfType<string>().Select(Short))} only)";

    private static string Short(string id) => id[(id.IndexOf(':') + 1)..];

    // ---- concurrent combat goals ----

    private IReadOnlyList<KillGoal> _killGoals = [];
    private CombatPlan? _combat;
    private bool _combatTried;
    /// <summary>Why the plan's combat goals were not planned together (they were searched together, separate fights won).</summary>
    private string? _combatNote;
    private readonly Dictionary<string, PlanCombatSource> _combatFights = new(StringComparer.Ordinal);

    /// <summary>Most compatible-goal searches (beyond one per goal) when several combat goals are planned together.</summary>
    private const int JointSearches = 6;

    /// <summary>
    /// A kill goal that shares fights with the plan's other combat goals: its step gets the fight blocks of the joint
    /// schedule (<see cref="CombatSchedule"/>) that advance it; a block's hours go to the first goal in plan order it
    /// advances, the others list it without hours. False: planned on its own (fewer than two combat goals, or no fight
    /// advances two of them).
    /// </summary>
    private bool SharedFight(KillGoal g, PlanStep step)
    {
        if (!_combatTried)
        {
            _combatTried = true;
            _combat = ScheduleCombat();
        }
        if (_combat is null)
        {
            if (_combatNote is { } note) step.Notes.Add(note);
            return false;
        }
        var blocks = _combat.Blocks.Where(b => b.Advances.ContainsKey(g.Id)).ToList();
        if (blocks.Count == 0) return false;
        var order = _killGoals.Select((k, i) => (k.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var byId = _killGoals.ToDictionary(k => k.Id, StringComparer.Ordinal);
        foreach (var b in blocks)
        {
            var f = _combatFights[b.Config.Key];
            string owner = b.Advances.Keys.OrderBy(id => order.GetValueOrDefault(id, int.MaxValue)).First();
            var target = blocks.Count == 1 ? step : new PlanStep { GoalId = g.Id, Title = $"Fight {f.Name}{StyleText(b.Config.Style, b.Config.Stance)}" };
            if (owner == g.Id) Fight(target, f, b.Hours, g.Id, 0, []);
            else
            {
                target.Enemy = f.EnemyId;
                target.FightLoadout = f.Loadout;
                target.Kills += f.KillsPerHour * b.Hours;
                target.Notes.Add($"Fought once, as part of \"{KillTitle(byId[owner])}\": this goal advances in the same fight, so it adds no time here.");
            }
            foreach (var (id, amount) in b.Advances) target.Advances[id] = amount;
            if (b.Advances.Count > 1)
                target.Notes.Add("One fight for several goals: " + string.Join("; ", b.Advances.Select(kv =>
                    $"{(byId.TryGetValue(kv.Key, out var k) ? k.Label ?? KillWhat(k) : kv.Key)}: {kv.Value:N0} {(byId.TryGetValue(kv.Key, out var m) ? m.Measure : "")}")) + ".");
            if (blocks.Count == 1) step.Title = $"{step.Title}: {f.Name}";
            else step.Children.Add(target);
        }
        step.Notes.Add($"Planned together with the plan's other combat goals{StyleText(g)}: the fights chosen meet every goal's count in the least total time.");
        return true;
    }

    private CombatTarget Target(KillGoal k) =>
        new(k.Id, k.Count, k.Measure, k.Enemies.ToHashSet(StringComparer.Ordinal), k.Style, k.Stance, k.MinHit);

    private static bool Compatible(KillGoal a, KillGoal b) =>
        (a.Style is null || b.Style is null || a.Style == b.Style)
        && (a.Stance is null || b.Stance is null || a.Stance == b.Stance)
        && (a.MinHit is null || b.MinHit is null || a.MinHit == b.MinHit);

    /// <summary>
    /// The joint schedule of the plan's kill goals: fights searched per goal and per largest set of compatible goals
    /// (style, stance and single-hit threshold agree, an enemy in common), then <see cref="CombatSchedule.Solve"/>. Null
    /// when fewer than two goals or no fight advances two of them.
    /// </summary>
    private CombatPlan? ScheduleCombat()
    {
        var kills = _killGoals.Where(k => k.Count > 0 && k.Enemies.Count > 0).ToList();
        if (kills.Count < 2) return null;
        var searches = kills.Select(k => (Enemies: (IReadOnlyList<string>)k.Enemies, k.Style, k.Stance, k.MinHit, k.Damage)).ToList();
        foreach (var group in CompatibleGroups(kills).Take(JointSearches))
        {
            var enemies = group.Select(k => (IEnumerable<string>)k.Enemies).Aggregate((a, b) => a.Intersect(b, StringComparer.Ordinal)).ToList();
            searches.Add((enemies, group.Select(k => k.Style).FirstOrDefault(s => s is not null), group.Select(k => k.Stance).FirstOrDefault(s => s is not null),
                group.Select(k => k.MinHit).FirstOrDefault(m => m is not null), group.Any(k => k.Damage)));
        }
        var configs = new Dictionary<string, CombatConfig>(StringComparer.Ordinal);
        foreach (var s in searches)
            foreach (var f in _rates.TaskFights(s.Enemies, s.Style, s.Stance, s.Damage, _inner, _cancel, s.MinHit))
            {
                if (BestVariant(f) is not var (v, factor)) continue;
                string key = $"{v.EnemyId}|{s.Style}|{s.Stance}|{s.MinHit}|{v.Loadout}";
                if (configs.ContainsKey(key)) continue;
                configs[key] = new CombatConfig(key, v.EnemyId, s.Style, s.Stance, s.MinHit, v.KillsPerHour, v.KillsPerHour * v.Hitpoints,
                    v.BigHitsPerHour, v.EvadesPerHour, factor);
                _combatFights[key] = v;
            }
        var targets = kills.Select(Target).ToList();
        var plan = CombatSchedule.Solve(targets, configs.Values.ToList());
        if (plan.Blocks.Any(b => b.Advances.Count > 1)) return plan;
        int joint = configs.Values.Count(c => targets.Count(t => CombatSchedule.Rate(c, t) > 0) > 1);
        _combatNote = joint > 0
            ? $"Fights that count for several of the plan's combat goals at once were searched too ({joint} found): separate fights are sooner here."
            : "No fight you can do counts for two of the plan's combat goals at once (enemy, style and stance don't overlap), so each has its own.";
        return null;
    }

    /// <summary>Largest sets (2+) of pairwise compatible kill goals with an enemy in common, largest first.</summary>
    private static List<List<KillGoal>> CompatibleGroups(List<KillGoal> kills)
    {
        int n = Math.Min(kills.Count, 10);
        var sets = new List<int>();
        for (int mask = 1; mask < 1 << n; mask++)
        {
            if (int.PopCount(mask) < 2) continue;
            var members = Enumerable.Range(0, n).Where(i => (mask & 1 << i) != 0).Select(i => kills[i]).ToList();
            bool ok = true;
            for (int i = 0; i < members.Count && ok; i++)
                for (int j = i + 1; j < members.Count && ok; j++)
                    ok = Compatible(members[i], members[j]);
            if (!ok || !members.Select(k => (IEnumerable<string>)k.Enemies).Aggregate((a, b) => a.Intersect(b, StringComparer.Ordinal)).Any()) continue;
            sets.Add(mask);
        }
        return sets.Where(m => !sets.Any(o => o != m && (o & m) == m)).OrderByDescending(int.PopCount)
            .Select(m => Enumerable.Range(0, n).Where(i => (m & 1 << i) != 0).Select(i => kills[i]).ToList()).ToList();
    }

    /// <summary>
    /// A fight's variant (<see cref="Variants"/>) with the fewest hours a kill counting its supplies made, and its raw
    /// rate over that (the scheduler's <see cref="CombatConfig.Factor"/>); null when it kills nothing.
    /// </summary>
    private (PlanCombatSource Fight, double Factor)? BestVariant(PlanCombatSource f)
    {
        (PlanCombatSource, double)? best = null;
        double bestJudged = double.PositiveInfinity;
        foreach (var v in Variants(f))
        {
            if (!(v.KillsPerHour > 0)) continue;
            double perKill = 1 / v.KillsPerHour;
            double judged = UnitCost(perKill, FightSupplies(Fed(v, 1), 1).Select(x => (x.Id, x.Need / v.KillsPerHour)), v.KillsPerHour);
            double factor = double.IsFinite(judged) && judged > 0 ? Math.Min(1, perKill / judged) : 1e-3;
            if (best is null || judged < bestJudged) (best, bestJudged) = ((v, factor), judged);
        }
        return best;
    }

    /// <summary>
    /// An item got outside the plan (shopping list): it is in the bank afterwards, so the step that needed it takes it
    /// from there instead of counting it missing a second time.
    /// </summary>
    private void GetOutside(PlanStep step, string itemId, double q)
    {
        step.Missing[itemId] = step.Missing.GetValueOrDefault(itemId) + q;
        _bank[itemId] = Math.Max(0, _bank.GetValueOrDefault(itemId)) + q;
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return string.Join(", ", list.Take(3)) + (list.Count > 3 ? "…" : "");
    }

    /// <summary>
    /// A training spot or its stocked variant (<see cref="PlanCombatSpot.Stocked"/>: consumables the bank has): the one that
    /// reaches the goal sooner, supplies made counted.
    /// </summary>
    private PlanCombatSpot Stocked(PlanStep step, PlanCombatSpot spot, IReadOnlyList<string> skills, double goalXp)
    {
        if (spot.Stocked is not { } alt) return spot;
        double need = skills.Sum(k => Math.Max(0, goalXp - _xp.GetValueOrDefault(k)));
        if (!(need > 0)) return spot;
        double Judge(PlanCombatSpot x)
        {
            double xps = skills.Sum(k => x.XpPerHour.GetValueOrDefault(k));
            if (!(xps > 0)) return double.PositiveInfinity;
            double hours = need / xps;
            var empty = new Dictionary<string, double>();
            var f = Fed(new PlanCombatSource("", "", 0, empty, x.Gives ?? empty, x.Costs ?? empty, FoodHp: x.FoodHp), hours);
            return UnitCost(1 / xps, FightSupplies(f, hours).Select(t => (t.Id, t.Need / need)), need);
        }
        double a = Judge(spot), b = Judge(alt);
        if (!(b < a)) return spot;
        string Names(PlanCombatSpot x) => string.Join(", ", (x.Costs ?? new Dictionary<string, double>()).Keys.Select(_rates.ItemName));
        string note = $"Trained with supplies the bank has ({Names(alt)}) rather than the fastest loadout's ({Names(spot)}): sooner counting the supplies to make.";
        if (!step.Notes.Contains(note)) step.Notes.Add(note);
        return alt;
    }

    private PlanStep SolveCombat(CombatLevelGoal g)
    {
        int target = Math.Clamp(g.Target, 1, LevelCap);
        var step = new PlanStep { GoalId = g.Id, Title = g.Label ?? $"Combat → level {target}" };
        if (g.Skills.Count == 0)
        {
            step.Reached = false;
            step.Notes.Add("No combat skill chosen.");
            return step;
        }
        var start = _xp.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var rates = g.XpPerHour;
        PlanCombatSpot? current = null;
        // The spots' drops and supplies (food, ammo, runes…) over the whole goal.
        var dropped = new Dictionary<string, double>(StringComparer.Ordinal);
        var used = new Dictionary<string, double>(StringComparer.Ordinal);
        double foodHp = 0, spentHours = 0;
        PlanFoodNeed? foodOf = null;
        int refreshAt = -1;
        double goalXp = ExperienceTable.XpForLevel(target);
        for (int guard = 0; guard < MaxSegments; guard++)
        {
            _cancel.ThrowIfCancellationRequested();
            var behind = g.Skills.Where(s => _xp.GetValueOrDefault(s) < goalXp).ToList();
            if (behind.Count == 0) break;
            int lowest = behind.Min(s => Level(_xp.GetValueOrDefault(s)));
            if (g.XpPerHour is null && (rates is null || lowest >= refreshAt))
            {
                var spot = _rates.CombatXpPerHour(g.Skills, _xp, _inner, _cancel);
                if (spot is not null) spot = Stocked(step, spot, g.Skills, goalXp);
                current = spot;
                rates = spot?.XpPerHour;
                step.CombatSpot = spot?.Key ?? step.CombatSpot;
                refreshAt = lowest + CombatRefreshLevels;
                if (rates is null)
                {
                    step.Reached = false;
                    step.Notes.Add("No training spot found for these skills.");
                    break;
                }
            }
            // Next stop: the first level boundary among the skills still training (or their goal).
            double hours = double.PositiveInfinity;
            foreach (var s in behind)
            {
                double r = rates!.GetValueOrDefault(s);
                if (r <= 0) continue;
                double xp = _xp.GetValueOrDefault(s);
                double next = Math.Min(goalXp, ExperienceTable.XpForLevel(Math.Min(LevelCap, Level(xp) + 1)));
                if (next <= xp) next = goalXp;
                hours = Math.Min(hours, (next - xp) / r);
            }
            if (double.IsInfinity(hours))
            {
                step.Reached = false;
                step.Notes.Add($"The training spot gives no XP to {string.Join(", ", behind)}.");
                break;
            }
            foreach (var (s, r) in rates!)
            {
                double xp = _xp.GetValueOrDefault(s) + r * hours;
                // Land exactly on boundaries so rounding never leaves a sliver to the next one.
                if (behind.Contains(s))
                {
                    double next = ExperienceTable.XpForLevel(Math.Min(LevelCap, Level(_xp.GetValueOrDefault(s)) + 1));
                    if (Math.Abs(xp - next) < 1e-6 * Math.Max(1, next)) xp = Math.Max(xp, next);
                    if (Math.Abs(xp - goalXp) < 1e-6 * Math.Max(1, goalXp)) xp = Math.Max(xp, goalXp);
                }
                _xp[s] = xp;
            }
            foreach (var (id, perHour) in current?.Gives ?? new Dictionary<string, double>()) dropped[id] = dropped.GetValueOrDefault(id) + perHour * hours;
            foreach (var (id, perHour) in current?.Costs ?? new Dictionary<string, double>()) used[id] = used.GetValueOrDefault(id) + perHour * hours;
            if (current?.FoodHp is { PerHour: > 0 } fh) { foodHp += fh.PerHour * hours; foodOf ??= fh; }
            spentHours += hours;
            step.Hours += hours;
            _clock += hours;
        }
        if (foodOf is not null && foodHp > 0)
        {
            foreach (var (id, q) in FoodMix(foodOf, foodHp, spentHours)) used[id] = used.GetValueOrDefault(id) + q;
            FoodNote(step, new PlanCombatSource("", "", 0, new Dictionary<string, double>(), dropped, used));
        }
        if (dropped.Count > 0 || used.Count > 0)
        {
            // Totals as one hour's rates: self-feeding, then supplies got (or listed to buy), then the bank change.
            var whole = new PlanCombatSource("", step.Title, 0, new Dictionary<string, double>(), dropped, used);
            var supplies = FightSupplies(whole, 1);
            foreach (var x in supplies.Where(x => x.SelfFed > 0.5))
                step.Notes.Add($"Self-feeding: the training spot drops {_rates.ItemName(x.Id)} it uses; {x.SelfFed:N0} of the {x.Use:N0} used are counted as covered (expected drops less one standard deviation).");
            if (_fightSupplies)
            {
                _inFightSupplies++;
                try { GetInputs(step, g.Id, supplies.Select(x => (x.Id, x.Need)), 0, []); }
                finally { _inFightSupplies--; }
            }
            Apply(step, new PlanRow("combat:" + g.Id, step.Title, true, 0, 0, 0, dropped, used), 1, timed: false);
        }
        foreach (var (s, xp) in _xp)
            if (xp != start.GetValueOrDefault(s)) AddSkill(step, s, start.GetValueOrDefault(s), xp);
        if (g.XpPerHour is not null) step.Notes.Add("Rates from the training spot as computed (they don't change as levels rise); its food, ammo and runes aren't counted.");
        return step;
    }
}
