using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Care given to each animal: the first <paramref name="Treats"/> treats in the animal's list, petting
/// (animals that want pets), and the number of the same animal in the enclosure (pack bonuses).
/// <paramref name="Hunger"/>, <paramref name="Safety"/>, <paramref name="Satisfaction"/>: the save's own values (an animal in a
/// pasture), used for happiness as they are instead of the care assumed (satisfaction then already holds treats, pets, pack).
/// </summary>
public sealed record RanchingCare(int Treats, bool Pet, int PackSize, double? Hunger = null, double? Safety = null, double? Satisfaction = null)
{
    public static readonly RanchingCare Basic = new(0, false, 1);
    public static readonly RanchingCare Full = new(int.MaxValue, true, int.MaxValue);
    public override string ToString() =>
        $"{(Treats == 0 ? "no treats" : Treats == int.MaxValue ? "all treats" : $"{Treats} treat{(Treats > 1 ? "s" : "")}")}, {(Pet ? "petted" : "not petted")}, "
        + (PackSize == int.MaxValue ? "full pack" : $"{PackSize} in enclosure");
}

public sealed record RanchingResult(
    string AnimalId, string Name, string? Icon, int LevelRequired, bool Unlocked,
    double Happiness, double LifespanHours, double ChildHours, double XpPerHour, double XpPerLife,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<IngredientRate> Costs, IReadOnlyList<StatBreakdown> Breakdown);

/// <summary>
/// Ranching, ported from RanchingPassiveComponent / ActiveRanchingAnimal (0.11.6), per animal. Every hour
/// (product timer, fixed 1 h) an animal gives each product × happiness (× 2 doubling) and XP × happiness.
/// Happiness = 0.3·hunger + 0.3·safety + 0.4·satisfaction + flat; satisfaction = 0.5 (fed) + 0.4 (safe)
/// + treats + petting (0.04) + pack bonuses. Care option: Basic = fed and maintained; Full = also every
/// treat, petted and the largest pack bonus. An animal is a Child (its variant's bonuses) for the
/// base-variant interval, then a weighted adult variant, until its lifespan ends; rates average over a life.
/// Not modelled: sickness (0.025% per hour), breeding. What an enclosure's repairs take is the Planner's
/// (<see cref="HoursPerWear"/>).
/// </summary>
public static class Ranching
{
    public const string Entity = "MelvorBase:Ranching";
    private const string StatsType = "MelvorBase:RanchingAction";
    private const double HourMs = 3_600_000;

    public static IReadOnlyList<RanchingResult> All(GameData data, ModifierSet mods, int level, RanchingCare care) =>
        data.OfType("RanchingAnimal").Select(a => Calculate(data, a, mods, level, care)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    /// <summary>
    /// Hours an enclosure with animals in it takes to lose 1%, on average: the maintenance timer (1 h, lengthened by
    /// PercentMaintenanceInterval) over the share of times that EnclosureMaintenanceSkipChance does not skip. Infinite: it never wears.
    /// </summary>
    public static double HoursPerWear(ModifierSet mods)
    {
        var a = new ActionCtx(mods, Entity, StatsType, "Passive");
        double interval = Math.Floor((HourMs + a.Q("FlatMaintenanceInterval").Total) * (1 + a.Q("PercentMaintenanceInterval").Total));
        return interval / HourMs / (1 - Math.Clamp(a.Q("EnclosureMaintenanceSkipChance").Total, 0, 1));
    }

    private sealed record Phase(double Weight, double Happiness, double Xp, Dictionary<string, double> Products, double Doubling);

    public static RanchingResult Calculate(GameData data, GameObject animal, ModifierSet baseMods, int level, RanchingCare care)
    {
        var j = animal.Json;
        var a0 = new ActionCtx(baseMods, Entity, StatsType, "Passive", ("Animal", animal.Id));

        double Interval(string baseKey, string stat)
        {
            var f = a0.Q($"Flat{stat}");
            var p = a0.Q($"Percent{stat}");
            return Math.Floor((ActionCtx.Num(j, baseKey) + f.Total) * (1 + p.Total));
        }
        double life = Interval("LifespanInterval", "LifespanInterval");
        double child = Math.Min(life, Interval("BaseVariantInterval", "BaseVariantInterval"));

        double satisfaction = care.Satisfaction ?? 0.9;
        double hunger = care.Hunger ?? 1, safety = care.Safety ?? 1;
        if (care.Satisfaction is null && j.TryGetProperty("Treats", out var tr) && tr.ValueKind == JsonValueKind.Array)
            satisfaction += tr.EnumerateArray().Take(care.Treats).Sum(t => ActionCtx.Num(t, "Satisfaction"));
        if (care.Satisfaction is null && care.Pet && j.TryGetProperty("RequiresPets", out var rp) && rp.ValueKind == JsonValueKind.True) satisfaction += 0.04;
        if (care.Satisfaction is null && j.TryGetProperty("PackSatisfactionBonuses", out var pk) && pk.ValueKind == JsonValueKind.Array)
            satisfaction += pk.EnumerateArray().Where(x => care.PackSize >= ActionCtx.Num(x, "AnimalCount")).Sum(x => ActionCtx.Num(x, "Satisfaction"));

        Phase Evaluate(GameObject? variant, double weight)
        {
            var mods = baseMods;
            if (variant is not null && variant.Json.TryGetProperty("SelfBonuses", out var sb) && sb.ValueKind == JsonValueKind.Array)
            {
                mods = new ModifierSet();
                mods.AddEntries(baseMods);
                mods.Add(new ModifierSource("Variant", variant.DisplayName ?? variant.Id), sb);
            }
            var a = new ActionCtx(mods, Entity, StatsType, "Passive", ("Animal", animal.Id));
            var flatHappy = a.Q("FlatHappiness");
            double happiness = Math.Max(0, 0.3 * hunger + 0.3 * safety + satisfaction * 0.4 + flatHappy.Total);
            var flatQ = a.Q("FlatProductQuantity");
            var pctQ = a.Q("PercentProductQuantity");
            var products = new Dictionary<string, double>();
            if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
                foreach (var p in ps.EnumerateArray())
                {
                    string item = p.GetProperty("Item").GetString()!;
                    products[item] = Math.Max(0, (ActionCtx.Num(p, "Quantity") + flatQ.Total) * (1 + pctQ.Total)) * happiness;
                }
            return new Phase(weight, happiness, a.Xp(ActionCtx.Num(j, "BaseExperience")) * happiness, products, Math.Clamp(a.Q("DoublingChance").Total, 0, 1));
        }

        var phases = new List<Phase>();
        string? childVariant = ActionCtx.Str(j, "BaseVariant");
        if (life > 0) phases.Add(Evaluate(childVariant is null ? null : data.Get("RanchingAnimalVariant", childVariant), child / life));
        if (j.TryGetProperty("Variants", out var vs) && vs.ValueKind == JsonValueKind.Array && life > 0)
        {
            double total = vs.EnumerateArray().Sum(v => ActionCtx.Num(v, "Weight"));
            foreach (var v in vs.EnumerateArray())
                if (total > 0 && ActionCtx.Str(v, "Variant") is { } vid)
                    phases.Add(Evaluate(data.Get("RanchingAnimalVariant", vid), (life - child) / life * ActionCtx.Num(v, "Weight") / total));
        }

        // Adult (most common variant) breakdown for the stats panel.
        var a1 = new ActionCtx(baseMods, Entity, StatsType, "Passive", ("Animal", animal.Id));
        var happy = a1.Q("FlatHappiness");
        double adultHappiness = Math.Max(0, 0.3 * hunger + 0.3 * safety + satisfaction * 0.4 + happy.Total);
        a1.Add("Happiness", adultHappiness, $"0.3 × fed {hunger:0.##} + 0.3 × safe {safety:0.##} + 0.4 × satisfaction {satisfaction:0.##} + flat ({care})", ("FlatHappiness", happy));
        a1.Add("Life", life / HourMs, $"child {child / HourMs:0.#} h, then a weighted adult variant",
            ("FlatLifespanInterval", a1.Q("FlatLifespanInterval")), ("PercentLifespanInterval", a1.Q("PercentLifespanInterval")),
            ("FlatBaseVariantInterval", a1.Q("FlatBaseVariantInterval")), ("PercentBaseVariantInterval", a1.Q("PercentBaseVariantInterval")));
        a1.Add("Products", adultHappiness, "each product × happiness per hour, doubling applies",
            ("FlatProductQuantity", a1.Q("FlatProductQuantity")), ("PercentProductQuantity", a1.Q("PercentProductQuantity")), ("DoublingChance", a1.Q("DoublingChance")));
        double baseXp = a1.Xp(ActionCtx.Num(j, "BaseExperience"));

        double xpPerHour = phases.Sum(p => p.Weight * p.Xp);
        double lifeHours = life / HourMs;
        double xpPerLife = xpPerHour * lifeHours + baseXp; // + the XP for adding the animal
        var items = new Dictionary<string, double>();
        foreach (var p in phases)
            foreach (var (item, q) in p.Products)
                items[item] = items.GetValueOrDefault(item) + p.Weight * q * (1 + p.Doubling);

        var costs = new List<IngredientRate>();
        var foodKeep = a1.Q("FoodPreservationChance");
        var flatEat = a1.Q("FlatEatsQuantity");
        var pctEat = a1.Q("PercentEatsQuantity");
        var flatFood = a1.Q("FlatFoodConsumptionterval");
        var pctFood = a1.Q("PercentFoodConsumptionInterval");
        double foodInterval = Math.Floor((HourMs + flatFood.Total) * (1 + pctFood.Total));
        a1.Add("Food", foodInterval / HourMs, $"eats every {foodInterval / 60000:0} min, kept {Math.Clamp(foodKeep.Total, 0, 1):P0}",
            ("FoodPreservationChance", foodKeep), ("FlatEatsQuantity", flatEat), ("PercentEatsQuantity", pctEat), ("PercentFoodConsumptionInterval", pctFood));
        if (j.TryGetProperty("Eats", out var eats) && eats.ValueKind == JsonValueKind.Array && foodInterval > 0)
            foreach (var e in eats.EnumerateArray())
            {
                double q = Math.Max(1, (int)((ActionCtx.Num(e, "Quantity") + flatEat.Total) * (1 + pctEat.Total))) * (1 - Math.Clamp(foodKeep.Total, 0, 1));
                costs.Add(new IngredientRate(e.GetProperty("Item").GetString()!, "Item", q, q * HourMs / foodInterval));
            }
        if (j.TryGetProperty("Treats", out var treats) && treats.ValueKind == JsonValueKind.Array)
            foreach (var t in treats.EnumerateArray().Take(care.Treats))
            {
                double q = ActionCtx.Num(t, "Quantity");
                costs.Add(new IngredientRate(t.GetProperty("Item").GetString()!, "Item", q, q / 24));
            }
        if (lifeHours > 0 && j.TryGetProperty("PurchaseCosts", out var pc) && pc.ValueKind == JsonValueKind.Object)
        {
            if (pc.TryGetProperty("Items", out var pi))
                foreach (var x in pi.EnumerateArray())
                    costs.Add(new IngredientRate(x.GetProperty("Item").GetString()!, "Item", ActionCtx.Num(x, "Quantity"), ActionCtx.Num(x, "Quantity") / lifeHours));
            if (pc.TryGetProperty("Currencies", out var pcur))
                foreach (var x in pcur.EnumerateArray())
                    costs.Add(new IngredientRate(x.GetProperty("Currency").GetString()!, "Currency", ActionCtx.Num(x, "Quantity"), ActionCtx.Num(x, "Quantity") / lifeHours));
        }

        int lvl = ActionCtx.LevelRequired(animal, Entity);
        return new RanchingResult(animal.Id, animal.DisplayName ?? animal.Id, animal.Icon, lvl, level >= lvl, adultHappiness,
            lifeHours, child / HourMs, xpPerHour + (lifeHours > 0 ? baseXp / lifeHours : 0), xpPerLife,
            items.Select(kv => new ItemRate(kv.Key, kv.Value, 1, 0, "per hour (life average)")).ToList(), costs, a1.Breakdown);
    }
}
