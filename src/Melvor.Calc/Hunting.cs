using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>
/// Hunting options: the trap item to use per trap type (missing → the best one in the bank, else the
/// basic one), trapless where the animal allows it and it's unlocked, and the preferred bait.
/// </summary>
public sealed record HuntingSetup(IReadOnlyDictionary<string, string> TrapByType, bool Trapless, bool Bait)
{
    /// <summary>Trapless wherever it is open (it beats most traps and costs none), the best trap you own elsewhere, no bait.</summary>
    public static readonly HuntingSetup Default = new(new Dictionary<string, string>(), true, false);
}

public sealed record HuntingResult(
    string AnimalId, string Name, string? Icon, string? Location, int LevelRequired, bool Unlocked,
    string Method, string? TrapTypeId, string? TrapItemId, double SecondsPerCatch, double TrapSuccess, double TrackSuccess, double StepsPerHunt, double SizeMultiplier,
    int JournalLevel, double RareSpeciesChance, double XpPerCatch, double CatchesPerHour, double XpPerHour,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<IngredientRate> Costs, IReadOnlyList<StatBreakdown> Breakdown, HuntingStats? Stats = null);

/// <summary>One product roll: item, modified quantity, chance.</summary>
public sealed record ProductRoll(string Item, int Quantity, double Chance);

/// <summary>Per-step stats of one hunting animal with the chosen trap/bait (for the simulator).</summary>
public sealed record HuntingStats(
    double SurveyMs, double TrackMinMs, double TrackMaxMs, double TrapMinMs, double TrapMaxMs,
    double TrackChance, int StepsMin, int StepsMax, double SkipStep, bool Discovered, int JournalLevel,
    double TrapBase, double TrapFlat, double TrapIncreased, double FailFlat, double FailIncreased, double FailDoubling, double FailPreservation,
    double Reattempt, double RareSpeciesChance, double Doubling, double Preservation, double XpPerCatch,
    double JournalTrackXp, double JournalTrapXp,
    IReadOnlyList<ProductRoll> Products, IReadOnlyList<ProductRoll> SurveyProducts,
    IReadOnlyList<(string Species, double Weight)> Species, string? TrapItem, string? BaitItem, bool Trapless);

/// <summary>
/// Hunting, ported from HuntingActionComponent / ActiveHuntingAnimal / HuntingActionStats (0.11.6).
/// A hunt: surveys (Survey interval each) until the tracking roll succeeds (always on the 3rd);
/// tracking steps (uniform min..max, random interval each, a skip moves two while more than one is
/// left); trap attempts (random interval) succeeding with the trapping chance; a failed attempt spends
/// the trap (unless preserved) and bait, then retries at once (reattempt chance) or tracks the minimum
/// steps again. A catch gives products and XP × the size multiplier (average 0.9 + journal level / 100),
/// doubled products on a rare species plus its extra products. Trap and bait are calculator options.
/// Journal level bonuses apply to the animal; trap fail bonuses stack once per failed attempt and reset
/// on a catch (solved exactly over the attempt number). Surveying gives no XP or insights: HuntingLocation's
/// BaseSurveyingExperience and BaseInsightsChance are data-only (unused by the game in 0.11.7 and 0.11.8).
/// </summary>
public static class Hunting
{
    public const string Entity = "MelvorBase:Hunting";
    private const string StatsType = "MelvorBase:HuntingAction";

    public static IReadOnlyList<HuntingResult> All(GameData data, Skills skills, ModifierSet mods, int level, PlayerState? state,
        IReadOnlyDictionary<string, (bool Discovered, double Xp)> journal, IReadOnlyDictionary<string, long>? bank, HuntingSetup setup) =>
        data.OfType("HuntingAnimal").Select(a => Calculate(data, a, mods, level, state, journal, bank, setup))
            .OrderBy(r => r.LevelRequired).ToList();

    public static HuntingResult Calculate(GameData data, GameObject animal, ModifierSet baseMods, int level, PlayerState? state,
        IReadOnlyDictionary<string, (bool Discovered, double Xp)> journal, IReadOnlyDictionary<string, long>? bank, HuntingSetup setup)
    {
        bool useBait = setup.Bait;
        var j = animal.Json;
        string? location = ActionCtx.Str(j, "Location"), tool = ActionCtx.Str(j, "Tool"), trapType = ActionCtx.Str(j, "TrapType");

        // Options: trap (or trapless) and preferred bait add their bonuses for this animal.
        var mods = new ModifierSet();
        mods.AddEntries(baseMods);
        string method;
        string? trapItem = null;
        bool traplessOk = j.TryGetProperty("EnableTrapless", out var et) && et.ValueKind == JsonValueKind.True
            && (state is null || !j.TryGetProperty("TraplessRequirements", out var tr) || state.AllMet(tr) != false);
        JsonElement? failBonuses = null;
        if (setup.Trapless && traplessOk)
        {
            method = "Trapless";
            if (j.TryGetProperty("TraplessBonuses", out var tb)) mods.Add(new ModifierSource("Trapless", animal.DisplayName ?? animal.Id), tb);
        }
        else
        {
            var traps = TrapsOfType(data, trapType);
            GameObject? pick = trapType is not null && setup.TrapByType.TryGetValue(trapType, out var chosen) ? traps.FirstOrDefault(t => t.Id == chosen) : null;
            pick ??= BestOwned(traps, bank);
            trapItem = pick?.Id;
            method = pick?.DisplayName ?? "No trap";
            if (pick is not null && Trap(pick) is { } tcap)
            {
                if (tcap.TryGetProperty("TrapBonuses", out var tbon) && tbon.ValueKind == JsonValueKind.Array)
                    mods.Add(new ModifierSource("Trap", pick.DisplayName ?? pick.Id), tbon);
                if (tcap.TryGetProperty("FailBonuses", out var fb) && fb.ValueKind == JsonValueKind.Array && fb.GetArrayLength() > 0) failBonuses = fb;
            }
        }
        string? baitItem = useBait ? ActionCtx.Str(j, "PreferredBait") : null;
        if (baitItem is not null && j.TryGetProperty("BaitModifierTemplate", out var bt) && bt.ValueKind == JsonValueKind.Array)
            mods.Add(new ModifierSource("Bait", data.Get("Item", baitItem)?.DisplayName ?? baitItem), bt);

        // Journal level bonuses (HuntingJournalBonus, every tier up to this animal's journal level), for this animal only.
        int journalCap = j.TryGetProperty("LogToJournal", out var ltj) && ltj.ValueKind == JsonValueKind.False ? 1 : Melvor.Core.Saves.MoreProgressReader.JournalLevelCap;
        int journalLevel = Melvor.Core.Saves.MoreProgressReader.JournalLevel(journal.TryGetValue(animal.Id, out var jEntry) ? jEntry.Xp : 0, journalCap);
        foreach (var jb in data.OfType("HuntingJournalBonus"))
            if (ActionCtx.Num(jb.Json, "UnlockLevel") is var ul && ul <= journalLevel
                && jb.Json.TryGetProperty("JournalModifierTemplate", out var jt) && jt.ValueKind == JsonValueKind.Array)
                mods.Add(new ModifierSource("Journal", $"{animal.DisplayName} level {ul:0}"), jt);

        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Animal", animal.Id), ("Location", location), ("Tool", tool), ("TrapType", trapType));

        (double Min, double Max, ModifierTotal[] Parts) Range(string what, string baseMin, string baseMax)
        {
            var f = a.Q($"Flat{what}Interval", "GlobalFlatActionInterval");
            var fmin = a.Q($"FlatMin{what}Interval");
            var fmax = a.Q($"FlatMax{what}Interval");
            var p = a.Q($"Percent{what}Interval", "GlobalPercentActionInterval");
            var pmin = a.Q($"PercentMin{what}Interval");
            var pmax = a.Q($"PercentMax{what}Interval");
            double lo = Math.Floor((ActionCtx.Num(j, baseMin) + fmin.Total + f.Total) * (1 + pmin.Total + p.Total));
            double hi = Math.Floor((ActionCtx.Num(j, baseMax) + fmax.Total + f.Total) * (1 + pmax.Total + p.Total));
            if (hi < lo) hi = lo;
            return (lo, hi, [f, fmin, fmax, p, pmin, pmax]);
        }
        var track = Range("Tracking", "BaseMinTrackInterval", "BaseMaxTrackInterval");
        var trapR = Range("Trapping", "BaseMinTrapInterval", "BaseMaxTrapInterval");
        double trackI = (track.Min + track.Max) / 2, trapI = (trapR.Min + trapR.Max) / 2;
        a.Add("Tracking interval", trackI, $"uniform {track.Min}–{track.Max} ms", ("FlatTrackingInterval", track.Parts[0]), ("PercentTrackingInterval", track.Parts[3]));
        a.Add("Trapping interval", trapI, $"uniform {trapR.Min}–{trapR.Max} ms", ("FlatTrappingInterval", trapR.Parts[0]), ("PercentTrappingInterval", trapR.Parts[3]));

        var flatSurvey = a.Q("FlatSurveyInterval");
        var pctSurvey = a.Q("PercentSurveyInterval");
        double baseSurvey = location is not null && data.Get("HuntingLocation", location) is { } loc ? ActionCtx.Num(loc.Json, "BaseSurveyInterval") : 0;
        double survey = Math.Floor((baseSurvey + flatSurvey.Total) * (1 + pctSurvey.Total));

        var flatTrack = a.Q("FlatTrackingSuccessChance");
        var incTrack = a.Q("IncreasedTrackingSuccessChance");
        double bt0 = ActionCtx.Num(j, "BaseTrackSuccessChance");
        double t = Math.Clamp(bt0 + flatTrack.Total + bt0 * incTrack.Total, 0, 1);
        double surveys = 1 + (1 - t) + (1 - t) * (1 - t); // the 3rd survey always finds tracks
        a.Add("Surveys per hunt", surveys, $"tracking chance {t:P1} per survey of {survey} ms, 3rd always succeeds",
            ("FlatTrackingSuccessChance", flatTrack), ("IncreasedTrackingSuccessChance", incTrack), ("FlatSurveyInterval", flatSurvey), ("PercentSurveyInterval", pctSurvey));

        var stepsAll = a.Q("FlatTrackingSteps");
        var stepsMin = a.Q("FlatMinTrackingSteps");
        var stepsMax = a.Q("FlatMaxTrackingSteps");
        var skip = a.Q("SkipTrackingStepChance");
        int sMin = (int)Math.Floor(ActionCtx.Num(j, "BaseMinTrackingSteps") + stepsMin.Total + stepsAll.Total);
        int sMax = (int)Math.Floor(ActionCtx.Num(j, "BaseMaxTrackingSteps") + stepsMax.Total + stepsAll.Total);
        if (sMax < sMin) sMax = sMin;
        sMin = Math.Max(1, sMin);
        sMax = Math.Max(sMin, sMax);
        var (discovered, jxp) = journal.TryGetValue(animal.Id, out var je) ? je : (false, 0.0);
        double sk = Math.Clamp(skip.Total, 0, 1);
        double steps = discovered
            ? Enumerable.Range(sMin, sMax - sMin + 1).Average(n => Artisan.StepsDp(n, sk))
            : Artisan.StepsDp(sMax * 4, sk); // undiscovered: max × 4 steps (ResetTracking)
        a.Add("Tracking steps", steps, discovered ? $"uniform {sMin}–{sMax}, skip {sk:P0}" : $"not in journal yet: {sMax} × 4 steps",
            ("FlatTrackingSteps", stepsAll), ("FlatMinTrackingSteps", stepsMin), ("FlatMaxTrackingSteps", stepsMax), ("SkipTrackingStepChance", skip));

        var flatTrap = a.Q("FlatTrappingSuccessChance");
        var incTrap = a.Q("IncreasedTrappingSuccessChance");
        var reattempt = a.Q("TrappingReattemptChance");
        var doubling = a.Q("DoublingChance");
        var pres = a.Q("PreservationChance");
        // Trap fail bonuses: added once per consecutive failed attempt (AddOrUpdate × TrapFailCount), cleared on a catch.
        double dFlat = 0, dInc = 0, dDbl = 0, dPres = 0;
        if (failBonuses is { } fbs)
        {
            var fm = new ModifierSet();
            fm.Add(new ModifierSource("Trap fail bonus", method), fbs);
            var fa = new ActionCtx(fm, Entity, StatsType, "Action", ("Animal", animal.Id), ("Location", location), ("Tool", tool), ("TrapType", trapType));
            dFlat = fa.Q("FlatTrappingSuccessChance").Total; dInc = fa.Q("IncreasedTrappingSuccessChance").Total;
            dDbl = fa.Q("DoublingChance").Total; dPres = fa.Q("PreservationChance").Total;
        }
        double bp = ActionCtx.Num(j, "BaseTrapSuccessChance");
        double p = Math.Clamp(bp + flatTrap.Total + bp * incTrap.Total, 0.0001, 1);
        // Attempt k (k − 1 fails so far): chance p_k; reaching it has probability S_(k-1) = Π (1 − p_i).
        double attempts = 0, trapsSpent = 0, dbl = 0, reach = 1;
        for (int k = 1; k <= 10_000 && reach > 1e-12; k++)
        {
            double pk = Math.Clamp(bp + flatTrap.Total + (k - 1) * dFlat + bp * (incTrap.Total + (k - 1) * dInc), 0.0001, 1);
            attempts += reach;
            trapsSpent += reach * (1 - Math.Clamp(pres.Total + (k - 1) * dPres, 0, 1));
            dbl += reach * pk * Math.Clamp(doubling.Total + (k - 1) * dDbl, 0, 1);
            reach *= 1 - pk;
        }
        double retrack = (attempts - 1) * (1 - Math.Clamp(reattempt.Total, 0, 1)) * Artisan.StepsDp(sMin, sk) * trackI;
        a.Add("Trap attempts per catch", attempts,
            $"trapping chance {p:P1}{(dFlat != 0 || dInc != 0 ? $", +{dFlat + bp * dInc:P1} per failed attempt until a catch" : "")}; a failed attempt re-tracks {sMin} steps unless reattempted",
            ("FlatTrappingSuccessChance", flatTrap), ("IncreasedTrappingSuccessChance", incTrap), ("TrappingReattemptChance", reattempt));

        double cycleMs = surveys * survey + steps * trackI + attempts * trapI + retrack;
        double catches = cycleMs > 0 ? 3_600_000 / cycleMs : 0;

        int jl = journalLevel;
        double size = 0.9 + jl / 100.0;
        var flatRare = a.Q("FlatRareSpeciesChance");
        var incRare = a.Q("IncreasedRareSpeciesChance");
        double br = ActionCtx.Num(j, "BaseRareSpeciesChance");
        bool hasSpecies = j.TryGetProperty("RareSpecies", out var rs) && rs.ValueKind == JsonValueKind.Array && rs.GetArrayLength() > 0;
        double rare = hasSpecies ? Math.Clamp(br + flatRare.Total + br * incRare.Total, 0, 1) : 0;
        a.Add("Per catch", size, $"products and XP × size {size:0.00} (journal level {jl}); rare species {rare:P2} doubles products",
            ("DoublingChance", doubling), ("FlatRareSpeciesChance", flatRare), ("IncreasedRareSpeciesChance", incRare), ("PreservationChance", pres));
        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience")) * size;

        var items = new List<ItemRate>();
        if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var pr in ps.EnumerateArray())
            {
                string item = pr.GetProperty("Item").GetString()!;
                double fq = a.QWith("FlatProductQuantity", ("Item", item)).Total, pq = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                int q = Math.Max(1, (int)((ActionCtx.Num(pr, "Quantity") + fq) * (1 + pq)));
                double ch = pr.TryGetProperty("Chance", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : 1;
                // OnAnimalTrapped: floor(max(1, q × size) × 2 if doubled × 2 if rare species), size random per catch.
                double perCatch = (1 - dbl) * (1 - rare) * ExpectedCatchQuantity(q, jl, 1) + (dbl * (1 - rare) + (1 - dbl) * rare) * ExpectedCatchQuantity(q, jl, 2)
                    + dbl * rare * ExpectedCatchQuantity(q, jl, 4);
                items.Add(new ItemRate(item, catches * ch * perCatch, ch, q, "per catch"));
            }
        if (hasSpecies)
        {
            double total = rs.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
            foreach (var w in rs.EnumerateArray())
                if (ActionCtx.Str(w, "Species") is { } sid && data.Get("HuntingAnimalSpecies", sid) is { } sp
                    && sp.Json.TryGetProperty("ExtraProducts", out var ex))
                    foreach (var e in ex.EnumerateArray())
                    {
                        double share = total > 0 ? ActionCtx.Num(w, "Weight") / total : 0;
                        double ch = rare * share * ActionCtx.Num(e, "Chance");
                        items.Add(new ItemRate(e.GetProperty("Item").GetString()!, catches * ch * ActionCtx.Num(e, "Quantity") * (1 + dbl), ch, (int)ActionCtx.Num(e, "Quantity"), $"rare {sp.DisplayName}"));
                    }
        }
        // Survey products: at most one per hunt (dropping one turns them off until the next catch).
        if (j.TryGetProperty("SurveyingProducts", out var sps) && sps.ValueKind == JsonValueKind.Array && sps.GetArrayLength() > 0)
        {
            var list = sps.EnumerateArray().Select(x => (Item: x.GetProperty("Item").GetString()!, Chance: ActionCtx.Num(x, "Chance"), Qty: ActionCtx.Num(x, "Quantity"))).ToList();
            double q = 1 - list.Aggregate(1.0, (acc, x) => acc * (1 - x.Chance));
            double perHunt = 1 - Math.Pow(1 - q, surveys);
            double sum = list.Sum(x => x.Chance);
            foreach (var (item, chance, qty) in list)
                items.Add(new ItemRate(item, catches * perHunt * (sum > 0 ? chance / sum : 0) * qty * (1 + dbl), chance, (int)qty, "while surveying"));
        }

        var costs = new List<IngredientRate>();
        if (trapItem is not null)
        {
            double perCatch = trapsSpent;
            costs.Add(new IngredientRate(trapItem, "Item", perCatch, perCatch * catches));
        }
        if (baitItem is not null) costs.Add(new IngredientRate(baitItem, "Item", attempts, attempts * catches));

        var productRolls = new List<ProductRoll>();
        if (j.TryGetProperty("Products", out var ps2) && ps2.ValueKind == JsonValueKind.Array)
            foreach (var pr in ps2.EnumerateArray())
            {
                string item = pr.GetProperty("Item").GetString()!;
                double fq = a.QWith("FlatProductQuantity", ("Item", item)).Total, pq = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                productRolls.Add(new ProductRoll(item, Math.Max(1, (int)((ActionCtx.Num(pr, "Quantity") + fq) * (1 + pq))),
                    pr.TryGetProperty("Chance", out var c2) && c2.ValueKind == JsonValueKind.Number ? c2.GetDouble() : 1));
            }
        var surveyRolls = new List<ProductRoll>();
        if (j.TryGetProperty("SurveyingProducts", out var sp2) && sp2.ValueKind == JsonValueKind.Array)
            foreach (var pr in sp2.EnumerateArray())
            {
                string item = pr.GetProperty("Item").GetString()!;
                double fq = a.QWith("FlatProductQuantity", ("Item", item)).Total, pq = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                surveyRolls.Add(new ProductRoll(item, Math.Max(1, (int)((ActionCtx.Num(pr, "Quantity") + fq) * (1 + pq))), ActionCtx.Num(pr, "Chance")));
            }
        var speciesW = hasSpecies
            ? rs.EnumerateArray().Select(x => (ActionCtx.Str(x, "Species") ?? "", ActionCtx.Num(x, "Weight"))).ToList()
            : new List<(string, double)>();
        var stats = new HuntingStats(survey, track.Min, track.Max, trapR.Min, trapR.Max, t, sMin, sMax, sk, discovered, jl,
            bp, flatTrap.Total, incTrap.Total, dFlat, dInc, dDbl, dPres, Math.Clamp(reattempt.Total, 0, 1), rare,
            doubling.Total, pres.Total, a.Xp(ActionCtx.Num(j, "BaseExperience")),
            ActionCtx.Num(j, "BaseJournalTrackingExperience"), ActionCtx.Num(j, "BaseJournalTrappingExperience"),
            productRolls, surveyRolls, speciesW, trapItem, baitItem, method == "Trapless");

        int lvl = ActionCtx.LevelRequired(animal, Entity);
        return new HuntingResult(animal.Id, animal.DisplayName ?? animal.Id, animal.Icon,
            location is null ? null : data.Get("HuntingLocation", location)?.DisplayName, lvl, level >= lvl,
            method, trapType, trapItem, cycleMs / 1000, p, t, steps, size, jl, rare, xp, catches, catches * xp, items, costs, a.Breakdown, stats);
    }

    private static JsonElement? Trap(GameObject item) =>
        item.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:HuntingTrap", out var t) ? t : null;

    /// <summary>
    /// Expected floor(max(1, q × size) × mult) for one catch. Size is the average of two rolls uniform in
    /// [0.5 + L/100, 1.3 + L/100] (HuntingAnimalJournalEntry.GenerateStatEntry), a triangular distribution.
    /// </summary>
    public static double ExpectedCatchQuantity(int q, int journalLevel, int mult)
    {
        const int n = 400;
        double a = 0.5 + journalLevel / 100.0, w = 0.8, sum = 0, weight = 0;
        for (int i = 0; i < n; i++)
        {
            double x = (i + 0.5) / n;                       // position in [0, 1] of the size range
            double density = x < 0.5 ? x : 1 - x;           // triangular, peak in the middle
            double size = a + w * x;
            sum += density * Math.Floor(Math.Max(1, q * size) * mult);
            weight += density;
        }
        return sum / weight;
    }

    /// <summary>Trap items of one trap type, in data order (basic first).</summary>
    public static IReadOnlyList<GameObject> TrapsOfType(GameData data, string? trapType) =>
        data.OfType("Item").Where(i => Trap(i) is { } t && ActionCtx.Str(t, "TrapType") == trapType).ToList();

    /// <summary>The best trap owned (by trapping-success bonus), else the weakest one of the type.</summary>
    public static GameObject? BestOwned(IReadOnlyList<GameObject> traps, IReadOnlyDictionary<string, long>? bank) =>
        traps.Where(t => bank is null || bank.GetValueOrDefault(t.Id) > 0).OrderByDescending(TrapScore).FirstOrDefault()
        ?? traps.OrderBy(TrapScore).FirstOrDefault();

    /// <summary>Trap quality: its trapping-success bonus (fail bonus counted at half), plus a little for any other bonus.</summary>
    private static double TrapScore(GameObject item)
    {
        if (Trap(item) is not { } t) return 0;
        double score = 0;
        foreach (var (key, weight) in new[] { ("TrapBonuses", 10.0), ("FailBonuses", 5.0) })
            if (t.TryGetProperty(key, out var b) && b.ValueKind == JsonValueKind.Array)
                foreach (var m in b.EnumerateArray())
                    score += m.TryGetProperty("Stat", out var s) && ActionCtx.Str(s, "Name") == "FlatTrappingSuccessChance" ? ActionCtx.Num(m, "Value") * weight : 0.01;
        return score;
    }
}
