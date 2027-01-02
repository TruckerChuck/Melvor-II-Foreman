using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Host;
using Melvor.Host.GameQueue;

namespace Melvor.Core.Tests;

/// <summary>
/// A tiny game in the shape of the real one's data: a sword that stabs, a mallet that crushes and a bow, a monster in a shell (crush it), one in cloth
/// (stab it) and one that hits too hard, and a Slayer master who gives them. For what the queue wears, without anyone's game files.
/// </summary>
internal sealed class MadeUpGame : IDisposable
{
    private static object Stat(string stat, double value) => new { Stat = "MelvorBase:" + stat, Value = value };
    private static object Rating(int value) => new { DamageType = "MelvorBase:Normal", Value = value };

    private static object Gear(string id, string type, object[] stats, int power = 0, int protection = 0, string? weapon = null, string? ammo = null, string? needsAmmo = null, bool twoHands = false)
    {
        var caps = new Dictionary<string, object>
        {
            ["MelvorBase:Equipment"] = new
            {
                Type = "MelvorBase:" + type, AmmoType = ammo is null ? null : "MelvorBase:" + ammo, OccupiesSlots = twoHands ? new[] { "MelvorBase:Offhand" } : [],
                Stats = new { Stats = stats, PowerRatings = power > 0 ? new[] { Rating(power) } : [], ProtectionRatings = protection > 0 ? new[] { Rating(protection) } : [] },
            },
        };
        if (weapon is not null) caps["MelvorBase:Weapon"] = new { Type = "MelvorBase:" + weapon, DamageType = "MelvorBase:Normal", RequiredAmmoType = needsAmmo is null ? null : "MelvorBase:" + needsAmmo };
        return new { Id = id, DisplayName = id, Capabilities = caps };
    }

    private static object Monster(string id, int stabDefence, int crushDefence, int hitpoints = 20, int strength = 10, int attack = 20, string? drops = null, string? rarely = null) => new
    {
        Id = id, DisplayName = id, DamageType = "MelvorBase:Normal", Element = "MelvorBase:Neutral",
        Stances = new[] { new { Stance = "MelvorBase:Stab", Weight = 1.0 } },
        Levels = new[] { ("Attack", attack), ("Strength", strength), ("Defence", 30), ("Hitpoints", hitpoints), ("Ranged", 1), ("Magic", 1) }.Select(l => new { Key = "MelvorBase:" + l.Item1, Value = l.Item2 }).ToArray(),
        Stats = new
        {
            Stats = new[] { Stat("AttackInterval", 3000), Stat("StabDefence", stabDefence), Stat("CrushDefence", crushDefence), Stat("AccurateDefence", 200) },
            PowerRatings = new[] { Rating(100) }, ProtectionRatings = new[] { Rating(20) },
        },
        Drops = new
        {
            FixedItems = drops is null ? [] : new[] { new { Item = "MelvorBase:" + drops, MinQuantity = 1, MaxQuantity = 1 } },
            // One kill in fifty, and then one to three of it.
            ItemTables = rarely is null ? [] : new[] { new { Chance = 0.1, Table = new object[] { new { Item = "MelvorBase:" + rarely, MinQuantity = 1, MaxQuantity = 3, Weight = 1 }, new { Weight = 4 } } } },
        },
    };

    private static object Food(string id, int heals) => new { Id = id, DisplayName = id, Capabilities = new Dictionary<string, object> { ["MelvorBase:Food"] = new { BaseHealing = heals } } };
    private static object Catch(string id, int ms) => new { Id = id, DisplayName = id, BaseMinInterval = ms, BaseMaxInterval = ms, FishChance = 1.0, BaseExperience = 10, Level = 1, RandomProducts = new[] { new { Item = "MelvorBase:" + id, Weight = 1, MinQuantity = 1, MaxQuantity = 1 } } };
    private static object Make(string id, string from, int makes, int ms, int difficulty = 1) => new
    {
        Id = id, DisplayName = id, BaseInterval = ms, BaseExperience = 10, Level = 1, Steps = 1, Difficulty = difficulty,
        Products = new[] { new { Item = "MelvorBase:" + id, Quantity = makes, Chance = 1.0 } }, Ingredients = new { Items = new[] { new { Item = "MelvorBase:" + from, Quantity = 1 } } },
    };
    private static object Skill(string id, string[] recipes, params string[] belt) => new { Id = id, Recipes = recipes.Select(r => new { Id = "MelvorBase:" + r }).ToArray(), ToolbeltSlots = belt.Select(s => new { Id = "MelvorBase:" + s }).ToArray() };
    /// <summary>For Fletching's toolbelt. Uses: one goes with every craft.</summary>
    private static object Tool(string id, string slot, string stat, double value, bool uses = false) => new
    {
        Id = id, DisplayName = id,
        Capabilities = new Dictionary<string, object>
        {
            ["MelvorBase:Toolbelt"] = new
            {
                FitsInSlot = "MelvorBase:" + slot, CanEquipQuantity = uses, ConsumesOn = uses ? new[] { new { Type = "MelvorBase:ArtisanPerformStep", Data = new { Component = new { Entity = "MelvorBase:Fletching", Component = "Action" }, Chance = 1.0 } } } : [],
                Bonuses = new { Component = new[] { new { Stat = new { StatsType = "MelvorBase:ArtisanAction", Name = stat }, Value = value, LocalContext = new { Component = new { Entity = "MelvorBase:Fletching", Component = "Action" } } } } },
            },
        },
    };

    private static object Style(string id, string strength, string level) => new
    {
        Id = id, UsesSpells = false,
        AccuracyRatingLevels = new[] { new { Level = "MelvorBase:" + level, Ratio = 1.0 } }, EvasionLevels = new[] { new { Level = "MelvorBase:Defence", Ratio = 1.0 } },
        AttackIntervalStat = "MelvorBase:AttackInterval", MaxHitpointsLevel = "MelvorBase:Hitpoints",
        MaxHitFormula = new { Type = "MelvorBase:StrengthBonus", Data = new { Levels = new[] { new { Level = "MelvorBase:" + (level == "Ranged" ? "Ranged" : "Strength"), Ratio = 1.0 } }, StrengthBonusStat = "MelvorBase:" + strength } },
    };

    private static object Stance(string id, string style, params string[] trains) => new
    {
        Id = id, DisplayName = id, CombatStyle = "MelvorBase:" + style, AccuracyStat = $"MelvorBase:{id}Attack", EvasionStat = $"MelvorBase:{id}Defence",
        ExperienceGain = trains.Append("Hitpoints").Select(t => new { Component = new { Entity = "MelvorBase:" + t, Component = "Experience" }, ExperiencePerDamage = 0.2 }).ToArray(),
    };

    private static object Upgrade(string id, string stat, double value) => new
    {
        Id = id, DisplayName = id,
        Provides = new { Bonuses = new { Component = new[] { new { Stat = new { StatsType = "MelvorBase:RanchingAction", Name = stat }, LocalContext = new { Component = new { Entity = "MelvorBase:Ranching", Component = "Passive" } }, Value = value } } } },
    };

    public GameData Data { get; } = new();
    public SaveWatcher Save { get; }
    public ItemView Items { get; }
    public SimView Sim { get; }
    public FoodView Foods { get; }
    public QueueStock Stock { get; }
    public PlannerView Plans { get; }
    public NextView Next { get; }
    public Lookups Lookups { get; }

    public MadeUpGame(MadeUpSave save)
    {
        string[] levels = ["Attack", "Strength", "Defence", "Hitpoints", "Ranged", "Magic"];
        string[] stats = ["AttackInterval", "StabAttack", "StabDefence", "CrushAttack", "CrushDefence", "AccurateAttack", "AccurateDefence", "MeleeStrength", "RangedStrength"];
        string[] slots = ["Weapon", "Offhand", "Torso", "Ammo"];
        Data.AddPackage(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Namespace = "MelvorBase",
            Objects = new Dictionary<string, object>
            {
                ["CombatLevel"] = levels.Select(l => new { Id = l, Component = new { Entity = "MelvorBase:" + l, Component = "Experience" } }).ToArray(),
                ["CombatStat"] = stats.Select(s => new { Id = s, DisplayName = s, IsPercent = false, AllowNegative = true }).ToArray(),
                ["DamageType"] = new[] { new { Id = "Normal" } },
                ["CombatStyle"] = new[] { Style("Melee", "MeleeStrength", "Attack"), Style("Ranged", "RangedStrength", "Ranged") },
                ["AttackStance"] = new[] { Stance("Stab", "Melee", "Attack"), Stance("Crush", "Melee", "Strength"), Stance("Accurate", "Ranged", "Ranged") },
                ["WeaponType"] = new object[]
                {
                    new { Id = "Fists", Stances = new[] { "MelvorBase:Stab", "MelvorBase:Crush" } }, new { Id = "Sword", Stances = new[] { "MelvorBase:Stab" } },
                    new { Id = "Mallet", Stances = new[] { "MelvorBase:Crush" } }, new { Id = "Bow", Stances = new[] { "MelvorBase:Accurate" } },
                },
                ["EquipmentSlot"] = slots.Select(s => new { Id = s, DisplayName = s, FitsType = "MelvorBase:" + s }).ToArray(),
                ["Attack"] = new[] { new { Id = "Normal", Hits = new[] { new { Count = 1, Damage = new[] { new { Formula = new { Type = "MelvorBase:NormalDamage", Data = new { Percent = 1.0 } } } } } } } },
                ["Item"] = new object[]
                {
                    Gear("DefaultWeapon", "Weapon", [Stat("AttackInterval", 4000)], 1, weapon: "Fists"),
                    Gear("Sword", "Weapon", [Stat("AttackInterval", 3000), Stat("StabAttack", 60), Stat("MeleeStrength", 40)], 300, weapon: "Sword"),
                    Gear("Mallet", "Weapon", [Stat("AttackInterval", 3000), Stat("CrushAttack", 60), Stat("MeleeStrength", 40)], 300, weapon: "Mallet", twoHands: true),
                    Gear("Bow", "Weapon", [Stat("AttackInterval", 3000), Stat("AccurateAttack", 60), Stat("RangedStrength", 40)], 300, weapon: "Bow", needsAmmo: "Arrows", twoHands: true),
                    Gear("Arrow", "Ammo", [Stat("RangedStrength", 10)], ammo: "Arrows"),
                    Gear("Dart", "Ammo", [Stat("RangedStrength", 5)], ammo: "Arrows"),
                    // The best there is, and nothing gives it: only what you have.
                    Gear("Thorn", "Ammo", [Stat("RangedStrength", 60)], ammo: "Arrows"),
                    Gear("Shield", "Offhand", [Stat("StabDefence", 40)], protection: 60),
                    Gear("Plate", "Torso", [Stat("StabDefence", 60)], protection: 120),
                    Gear("Shirt", "Torso", [Stat("StabDefence", 5)], protection: 5),
                    Food("Fish", 100), Food("Eel", 200), Food("Bread", 100), Food("Carp", 120),
                    new { Id = "RawFish", DisplayName = "RawFish" }, new { Id = "RawEel", DisplayName = "RawEel" }, new { Id = "RawCarp", DisplayName = "RawCarp" }, new { Id = "Log", DisplayName = "Log", SellsFor = new { Currency = "MelvorBase:GoldPieces", Quantity = 100 } },
                    new { Id = "Gel", DisplayName = "Gel" }, new { Id = "Tusk", DisplayName = "Tusk" }, new { Id = "Gourd", DisplayName = "Gourd" },
                    Tool("Knife", "Tool", "PercentInterval", -0.1), Tool("SharpKnife", "Tool", "PercentInterval", -0.2), Tool("Brew", "Brew", "PercentInterval", -0.5, uses: true), Tool("Gloves", "Gloves", "PreservationChance", 0.2),
                },
                // An eel heals twice as much as a fish and takes four times as long to catch. Half the carp burn at level 50. Nobody bakes bread.
                ["FishingRecipe"] = new[] { Catch("RawFish", 4000), Catch("RawEel", 16000), Catch("RawCarp", 4000) },
                ["CookingRecipe"] = new[] { Make("Fish", "RawFish", 1, 3000), Make("Eel", "RawEel", 1, 3000), Make("Carp", "RawCarp", 1, 3000, 169) },
                ["ArtisanRecipe"] = new[] { Make("Arrow", "Log", 20, 2000) },
                ["WoodcuttingRecipe"] = Array.Empty<object>(),
                // A pen loses 1% an hour; a repair at 75% takes 100 logs.
                ["RanchingAnimal"] = new[] { new { Id = "Hen", DisplayName = "Hen", BaseExperience = 10, LifespanInterval = 360_000_000, BaseVariantInterval = 0 } },
                ["RanchingEnclosure"] = new[] { new { Id = "Pen", DisplayName = "Pen", AnimalLimit = 4, Animals = new[] { "MelvorBase:Hen" }, Costs = new { Items = new[] { new { Item = "MelvorBase:Log", Quantity = 4000 } } } } },
                ["ShopPurchase"] = new[] { Upgrade("SturdyPens", "EnclosureMaintenanceSkipChance", 0.25), Upgrade("SlowRot", "PercentMaintenanceInterval", 0.25) },
                ["EntityConfig"] = new[] { Skill("Fishing", ["RawFish", "RawEel", "RawCarp"]), Skill("Cooking", ["Fish", "Eel", "Carp"]), Skill("Fletching", ["Arrow"], "Tool", "Brew", "Gloves") },
                ["ToolbeltSlot"] = new[] { "Tool", "Brew", "Gloves" }.Select(s => new { Id = s, DisplayName = s, FitsType = "MelvorBase:" + s, UnlockRequirements = Array.Empty<object>() }).ToArray(),
                // Shell: crush it. Cloth: stab it. Ogre: one hit can kill whatever you wear.
                ["Enemy"] = new[] { Monster("Shell", 250, 0, drops: "Gel"), Monster("Cloth", 0, 250, rarely: "Gourd"), Monster("Ogre", 100, 100, 200, 900, 900, "Tusk") },
                ["CombatArea"] = new object[]
                {
                    new { Id = "Meadow", DisplayName = "Meadow", Enemies = new[] { "MelvorBase:Shell", "MelvorBase:Cloth" } },
                    new { Id = "Cave", DisplayName = "Cave", Enemies = new[] { "MelvorBase:Ogre" } },
                },
                ["SlayerMaster"] = new object[] { new { Id = "Ann", DisplayName = "Ann", Areas = new[] { "MelvorBase:Meadow" }, BaseTaskLength = 10 } },
            },
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        Save = save.Watch();
        var lk = new Lookups(Data, ReverseIndex.Build(Data));
        var items = new ItemView(lk, Save);
        var enemies = new EnemyView(lk, items, Save);
        var combat = new CombatView(lk, enemies, Save);
        var calc = new CalcView(lk, Save);
        items.Calc = calc;
        Items = items;
        Foods = new FoodView(lk, Save) { Combat = combat, Calc = calc, Items = items };
        Sim = new SimView(lk, Save, combat, enemies) { Calc = calc, Foods = Foods };
        calc.ToolbeltSlotsOf = Sim.ToolbeltSlotDtos;
        var mastery = new MasteryView(lk, Save, enemies);
        Lookups = lk;
        Plans = new PlannerView(lk, Save, calc, items, Sim, mastery, combat);
        Next = new NextView(lk, Save, calc, items, mastery, Plans) { Combat = combat };
        Stock = new QueueStock(Sim, Foods, Save, lk) { Plan = Plans.Make };
    }

    /// <summary>All combat levels 50, a sword on, fish picked.</summary>
    public static MadeUpSave With(Dictionary<string, int>? bank = null, Dictionary<string, (string, int)>? stored = null, Dictionary<string, (string, int)>? worn = null, Dictionary<string, (string, int, int)>? tasks = null, int fish = 1000, string food = "Fish",
        Dictionary<string, int>? bought = null, int hens = 0, Dictionary<string, (string, int)>? belt = null) => new()
    {
        Levels = new[] { "Attack", "Strength", "Defence", "Hitpoints", "Ranged", "Magic", "Slayer", "Fishing", "Cooking", "Fletching" }.ToDictionary(l => l, _ => 50),
        Bank = new Dictionary<string, int>(bank ?? []) { ["Fish"] = fish },
        Worn = worn ?? new() { ["Weapon"] = ("Sword", 1), ["Torso"] = ("Plate", 1) },
        Stored = stored ?? [], Food = food, Tasks = tasks ?? [], Bought = bought ?? [], Hens = hens, Toolbelts = belt is null ? [] : new() { ["Fletching"] = belt },
    };

    public void Dispose() { Save.Dispose(); Data.Dispose(); }
}
