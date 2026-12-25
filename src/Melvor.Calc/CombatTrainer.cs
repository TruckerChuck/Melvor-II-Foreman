using System.Diagnostics;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>An enemy to consider for training, the area it is fought in and (Slayer) the masters that can give it as a task.</summary>
public sealed record TrainingTarget(GameObject Enemy, GameObject? Area, IReadOnlyList<string> Masters);

/// <summary>
/// <see cref="Template"/>: the loadout search to run on each enemy (slots, pins, levels, modifiers…; its enemy, area,
/// objective and slayer fields are replaced per enemy). <see cref="Simulate"/>: how many of the best screened enemies get
/// the full (simulated) search; <see cref="Top"/>: how many spots to return.
/// </summary>
public sealed record TrainingInput(OptimizerInput Template, TrainingObjective Objective, IReadOnlyList<TrainingTarget> Targets,
    int Simulate = 12, int Top = 5);

/// <summary>
/// One place to train: the enemy, its best loadout for the objective (simulated) and the runner-up, the objective's
/// XP per hour simulated and as screened by the formulas.
/// </summary>
public sealed record TrainingSpot(TrainingTarget Target, OptimizerCandidate Best, OptimizerCandidate? Alternative, double XpPerHour,
    double ScreenXpPerHour);

/// <summary>Phase: "screening" (formulas, every enemy kept) or "simulating" (the best ones); spots found so far, best first.</summary>
public sealed record TrainingProgress(string Phase, int Done, int Total, IReadOnlyList<TrainingSpot> Spots);

/// <summary>
/// <see cref="Considered"/>: enemies given; <see cref="Skipped"/>: dropped by the upper bound without a search;
/// <see cref="Screened"/>/<see cref="Simulated"/>: loadouts valued by the formulas / simulated, over every search.
/// </summary>
public sealed record TrainingResult(IReadOnlyList<TrainingSpot> Spots, int Considered, int Skipped, int Screened, int Simulated,
    double Ms, IReadOnlyList<string> Notes);

/// <summary>
/// "Where do I train this fastest": for each enemy the loadout finder (<see cref="CombatOptimizer"/>) ranks loadouts by
/// the objective's XP per hour. Three stages so it stays affordable:
/// <list type="number">
/// <item>an upper bound per enemy, instant: respawn-limited kills per hour (a kill takes at least the respawn) × the
/// most XP a kill can give (its HP and armour/ward × the best stance's XP per damage, Slayer XP; generous XP bonus
/// slack). Enemies are searched highest bound first, and one whose bound is under the <see cref="TrainingInput.Simulate"/>-th
/// best screened value so far is skipped: very low level enemies give too little XP per kill however fast they die;</item>
/// <item>the loadout search by the formulas only, per enemy;</item>
/// <item>the full search (with simulation) for the best <see cref="TrainingInput.Simulate"/> enemies.</item>
/// </list>
/// </summary>
public static class CombatTrainer
{
    /// <summary>Slack on the XP per kill bound for XP bonuses from gear the bound doesn't know.</summary>
    private const double BoundSlack = 1.6;
    /// <summary>With many enemies: how many (highest bound) get the full formula search first, for loadouts to value the rest with.</summary>
    private const int Seeds = 4;

    public static TrainingResult Run(TrainingInput input, Action<TrainingProgress>? progress = null, CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        var data = input.Template.Data;
        var obj = input.Objective;
        var notes = new List<string>();
        bool slayer = obj.Skills.Contains(TrainingObjective.Slayer);
        int screened = 0, simulated = 0, skipped = 0;
        int keep = Math.Max(1, input.Simulate);

        var stances = data.OfType("AttackStance").Where(s => obj.Allows(data, s.Id)).Select(s => s.Id).ToList();
        if (stances.Count == 0)
            return new TrainingResult([], input.Targets.Count, 0, 0, 0, clock.Elapsed.TotalMilliseconds,
                ["No stance trains all of the chosen skills together."]);

        // Stage 0: bounds + shared player pool (built once and reused across every enemy and probe).
        var pool = PreparedOptimizerPool.Build(input.Template);
        var fights = new System.Collections.Concurrent.ConcurrentDictionary<string, PreparedFight>(StringComparer.Ordinal);
        PreparedFight FightOf(TrainingTarget t) => fights.GetOrAdd($"{t.Enemy.Id}|{t.Area?.Id}", _ => PreparedFight.Build(data, t.Enemy, t.Area));
        double spawn = SpawnSeconds(input.Template.BaseMods);
        var order = input.Targets.Select(t => (Target: t, Bound: Bound(data, obj, stances, t, spawn)))
            .OrderByDescending(x => x.Bound).ToList();

        // Stage 1: the loadout search by the formulas, several enemies at once (outer-parallel, inner-serial to avoid
        // thread-pool oversubscription), highest bound first so the cut tightens early. With many enemies, only the
        // highest-bound few get it first; their best loadouts then value every other enemy directly via ScoreLoadout
        // (zero optimizer setup), and only the most promising of those get the full search.
        var scores = new List<(TrainingTarget Target, double Value)>();
        var refs = new List<ScreenedLoadout>();
        var cut = new SortedSet<(double V, int I)>();
        var gate = new Lock();
        int deep = Math.Max(2 * keep, 8);
        bool probe = order.Count > Seeds + deep;
        int total = probe ? Seeds + (order.Count - Seeds) + deep : order.Count, finished = 0;
        void Step() => progress?.Invoke(new TrainingProgress("screening", Interlocked.Increment(ref finished), total, []));
        progress?.Invoke(new TrainingProgress("screening", 0, total, []));
        var po = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Environment.ProcessorCount };

        void Screen(int i)
        {
            var (t, bound) = order[i];
            try
            {
                lock (gate)
                    if (cut.Count >= keep && bound < cut.Min.V) { skipped++; return; }
                OptimizerResult r;
                try { r = CombatOptimizer.Find(pool, FightOf(t), SearchOpts(input, t, simulate: false, maxParallelism: 1), cancel); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { return; }
                lock (gate)
                {
                    screened += r.Screened;
                    if (r.ScreenTop is { } top) refs.AddRange(top.Take(2));
                    if (r.ScreenBest <= 0) return;
                    scores.Add((t, r.ScreenBest));
                    cut.Add((r.ScreenBest, i));
                    if (cut.Count > keep) cut.Remove(cut.Min);
                }
            }
            finally { Step(); }
        }

        if (!probe) Parallel.For(0, order.Count, po, Screen);
        else
        {
            Parallel.For(0, Seeds, po, Screen);
            var seeds = refs.GroupBy(l => $"{l.Stance}|{l.Spell}|{string.Join(",", l.Slots.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value))}")
                .Select(g => g.First()).ToList();
            var estimate = new double[order.Count];
            Parallel.For(Seeds, order.Count, po, i =>
            {
                try
                {
                    var t = order[i].Target;
                    var fight = FightOf(t);
                    var (slayerTask, slayerTargets) = SlayerFor(input, t);
                    foreach (var l in seeds)
                    {
                        cancel.ThrowIfCancellationRequested();
                        double v = CombatOptimizer.ScoreLoadout(pool, fight, l, obj, slayerTask, slayerTargets, out int sc);
                        Interlocked.Add(ref screened, sc);
                        if (v > estimate[i]) estimate[i] = v;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { }
                finally { Step(); }
            });
            var next = Enumerable.Range(Seeds, order.Count - Seeds).OrderByDescending(i => estimate[i]).Take(deep).ToList();
            skipped += order.Count - Seeds - next.Count;
            Parallel.ForEach(next.OrderByDescending(i => order[i].Bound), po, Screen);
        }

        // Stage 2: simulate the best (reusing the same PreparedOptimizerPool and PreparedFight).
        var best = scores.OrderByDescending(s => s.Value).Take(keep).ToList();
        var spots = new List<TrainingSpot>();
        for (int i = 0; i < best.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(new TrainingProgress("simulating", i, best.Count, Ranked(spots, input.Top)));
            var (t, screen) = best[i];
            OptimizerResult r;
            try { r = CombatOptimizer.Find(pool, FightOf(t), SearchOpts(input, t, simulate: true, maxParallelism: null), cancel); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { continue; }
            screened += r.Screened;
            simulated += r.Simulated;
            if (r.Best.Count == 0) continue;
            spots.Add(new TrainingSpot(t, r.Best[0], r.Best.Count > 1 ? r.Best[1] : null, obj.Of(r.Best[0].Run), screen));
        }
        var ranked = Ranked(spots, input.Top);
        progress?.Invoke(new TrainingProgress("done", best.Count, best.Count, ranked));
        if (input.Targets.Count == 0)
            notes.Add(slayer ? "No enemy a Slayer master you unlocked can give as a task is open to you." : "No unlocked enemy to fight.");
        else if (ranked.Count == 0) notes.Add("No loadout could fight any of the enemies.");
        if (ranked.Count > 0 && ranked[0].Best.Run.DeathsPerHour > 0) notes.Add("Every spot found dies (a single hit can kill between auto-eats).");
        return new TrainingResult(ranked, input.Targets.Count, skipped, screened, simulated, clock.Elapsed.TotalMilliseconds, notes);
    }

    /// <summary>Deaths last, then the objective's XP per hour.</summary>
    private static List<TrainingSpot> Ranked(List<TrainingSpot> spots, int top) =>
        spots.OrderBy(s => s.Best.Run.DeathsPerHour > 0).ThenByDescending(s => s.XpPerHour).Take(top).ToList();

    /// <summary>The training loadout search on one target (simulated), e.g. again with some items left out; null when none fights it.</summary>
    public static OptimizerCandidate? Best(TrainingInput input, TrainingTarget t, CancellationToken cancel) =>
        CombatOptimizer.Find(For(input, t, simulate: true), cancel).Best.FirstOrDefault();

    private static (bool SlayerTask, IReadOnlyDictionary<string, IReadOnlyList<string>>? SlayerTargets) SlayerFor(TrainingInput input, TrainingTarget t)
    {
        var tpl = input.Template;
        bool isSlayer = input.Objective.Skills.Contains(TrainingObjective.Slayer);
        var targets = isSlayer && t.Masters.Count > 0
            ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [t.Enemy.Id] = [t.Masters[0]] }
            : tpl.SlayerTargets;
        return (tpl.SlayerTask && !isSlayer, targets);
    }

    private static OptimizerSearchOptions SearchOpts(TrainingInput input, TrainingTarget t, bool simulate, int? maxParallelism)
    {
        var tpl = input.Template;
        var (slayerTask, targets) = SlayerFor(input, t);
        return new OptimizerSearchOptions(tpl.Pinned, tpl.Start, tpl.Stance, tpl.Style,
            slayerTask, targets, input.Objective, simulate, tpl.BigHitAt,
            tpl.StartStance, tpl.StartSpell, tpl.FinalKills, tpl.FinalTop, MaxParallelism: maxParallelism);
    }

    private static OptimizerInput For(TrainingInput input, TrainingTarget t, bool simulate)
    {
        var tpl = input.Template;
        var (slayerTask, targets) = SlayerFor(input, t);
        return tpl with
        {
            Enemy = t.Enemy, Area = t.Area, Objective = input.Objective, Simulate = simulate,
            SlayerTask = slayerTask, SlayerTargets = targets,
        };
    }

    private static double SpawnSeconds(ModifierSet mods)
    {
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Action") };
        return Math.Max(3000 * (1 + mods.Query("MelvorBase:CombatAction", "PercentSpawnInterval", ctx).Total)
            + mods.Query("MelvorBase:CombatAction", "FlatSpawnInterval", ctx).Total, 250) / 1000;
    }

    /// <summary>
    /// The most XP per hour of the objective this enemy could give: a kill takes at least the respawn (gear can shorten
    /// it, so ¾ of it), × the most XP a kill gives (× <see cref="BoundSlack"/> for XP bonuses). Prayer XP has no cheap
    /// bound: with Prayer targeted every enemy is searched.
    /// </summary>
    internal static double Bound(GameData data, TrainingObjective obj, IReadOnlyList<string> stances, TrainingTarget t, double spawnSeconds)
    {
        if (obj.Skills.Contains(TrainingObjective.Prayer)) return double.PositiveInfinity;
        var empty = new ModifierSet();
        var est = CombatFight.EnemyBaseOf(t.Enemy).DominantStance;
        var e = CombatModel.ComputeFast(data, CombatFight.EnemySetup(t.Enemy, est, empty), onlyEvasionStance: est);
        double perDamage = 0;
        foreach (var st in stances)
        {
            if (data.Get("AttackStance", st) is not { } so || !so.Json.TryGetProperty("ExperienceGain", out var gains)) continue;
            double sum = 0;
            foreach (var g in gains.EnumerateArray())
                if (g.TryGetProperty("Component", out var c) && ActionCtx.Str(c, "Entity") is { } skill && obj.Skills.Contains(skill))
                    sum += ActionCtx.Num(g, "ExperiencePerDamage");
            perDamage = Math.Max(perDamage, sum);
        }
        double perKill = (e.MaxHitpoints + 4.0 * e.BaseArmour + 50.0 * e.BaseMaxWard) * perDamage;
        if (obj.Skills.Contains(TrainingObjective.Slayer) && t.Masters.Count > 0)
            perKill += 2 * ((e.BaseMaxHitpoints > 0 ? e.BaseMaxHitpoints : e.MaxHitpoints) / 8.0 + 4.0);
        return 3600 / Math.Max(0.75 * spawnSeconds, 0.1) * perKill * BoundSlack;
    }
}
