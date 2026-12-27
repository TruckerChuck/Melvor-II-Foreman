using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Saves;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>Checks against the real extracted game data. Skipped without a local cache.</summary>
public class GameDataTests(ITestOutputHelper output)
{
    [Fact]
    public void A_recipe_asks_what_its_category_asks()
    {
        using var gd = new GameData();
        gd.AddPackage(System.Text.Encoding.UTF8.GetBytes("""
            { "Namespace": "T", "Objects": {
              "RecipeCategory": [
                { "Id": "Astral", "Requirements": [ { "Type": "MelvorBase:AstrologyMajorNodeUnlocked", "Data": { "MajorNode": "T:HydenMajor2" } }, { "Type": "MelvorBase:Level", "Data": { "Level": 5 } } ] },
                { "Id": "Rings", "Requirements": [] } ],
              "AstrologyConstellation": [ { "Id": "Hyden", "DisplayName": "Hyden", "MajorNodes": [ "T:HydenMajor1", "T:HydenMajor2" ] } ],
              "AstrologyNode": [ { "Id": "HydenMajor2", "DisplayName": "Major 2" } ],
              "ArtisanRecipe": [
                { "Id": "AstralRing", "Category": "T:Astral", "Requirements": [ { "Type": "MelvorBase:Level", "Data": { "Level": 47 } } ] },
                { "Id": "AstralAmulet", "Category": "T:Astral" },
                { "Id": "Ring", "Category": "T:Rings", "Requirements": [ { "Type": "MelvorBase:Level", "Data": { "Level": 47 } } ] } ] } }
            """));
        string[] Asks(string id)
        {
            var o = gd.Get("ArtisanRecipe", "T:" + id)!;
            Assert.Same(o, gd.ById("T:" + id).Single());
            Assert.Contains(gd.OfType("ArtisanRecipe"), x => ReferenceEquals(x, o));
            return o.Json.GetProperty("Requirements").EnumerateArray().Select(r => r.GetProperty("Type").GetString()!).ToArray();
        }
        Assert.Equal(["MelvorBase:Level", "MelvorBase:AstrologyMajorNodeUnlocked"], Asks("AstralRing"));
        Assert.Equal(["MelvorBase:AstrologyMajorNodeUnlocked"], Asks("AstralAmulet"));
        Assert.Equal(["MelvorBase:Level"], Asks("Ring"));
    }

    [GameDataFact]
    public void Every_pattern_that_can_point_at_an_item_or_currency_is_classified()
    {
        var missing = ReverseIndex.IndexedTypes.SelectMany(t => TestEnv.Index.UnclassifiedPatterns(t)).Distinct().ToList();
        Assert.True(missing.Count == 0,
            "Classify these in RoleTableData.cs (new game content?):\n  " + string.Join("\n  ", missing));
    }

    [GameDataFact]
    public void Role_table_has_no_stale_entries()
    {
        var seen = TestEnv.Index.RawEdges.Select(e => e.Pattern).ToHashSet();
        var stale = RoleTable.Default.Entries.Keys.Where(k => !seen.Contains(k)).Order().ToList();
        Assert.True(stale.Count == 0, "Patterns no longer in the data (renamed?):\n  " + string.Join("\n  ", stale));
    }

    [GameDataFact]
    public void Classified_item_edges_resolve_to_real_items()
    {
        var bad = TestEnv.Index.Edges
            .Where(e => e.TargetType == "Item" && TestEnv.Data.Get("Item", e.TargetId) is null)
            .Select(e => $"{e.SourceType}|{e.Path} -> {e.TargetId}").Distinct().Take(20).ToList();
        Assert.True(bad.Count == 0, "Item edges pointing at non-items:\n  " + string.Join("\n  ", bad));
    }

    [GameDataFact]
    public void Drop_table_chance_matches_weights()
    {
        // Golbin's table (0.11.6): Stone 15, Shrimp 5, StoneHelmet 2, StoneSword 1; table Chance 1.
        var stone = TestEnv.Index.SourcesOf("MelvorBase:Stone").Single(e => e.SourceId == "MelvorBase:Golbin");
        Assert.Equal(15.0 / 23, stone.Chance!.Value, 6);
    }

    [GameDataFact]
    public void Production_cycles_are_listed()
    {
        // Not an assertion on the exact set: prints every cycle for review after game updates.
        foreach (var c in TestEnv.Index.Cycles)
            output.WriteLine($"cycle[{c.Count}]: {string.Join(" ", c)}");
        Assert.All(TestEnv.Index.Cycles, c => Assert.All(c, id => Assert.NotNull(TestEnv.Data.Get("Item", id))));
    }

    [SaveFact]
    public void Real_save_parses_and_bank_items_exist_in_data()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        Assert.InRange(save.Version, 28, SaveFile.NewestKnownVersion);
        var bank = save.ReadBank();
        Assert.NotEmpty(bank);
        var unknown = bank.Keys.Where(id => TestEnv.Data.Get("Item", id) is null).ToList();
        Assert.True(unknown.Count == 0, "Bank items missing from data: " + string.Join(", ", unknown));
    }
}

public class SkillAndStatisticsTests(ITestOutputHelper output)
{
    /// <summary>Source types that legitimately have no skill.</summary>
    private static readonly HashSet<string> SkilllessSources =
        ["Item", "ItemUpgrade", "ShopPurchase", "Quest", "SacrificialAnvilRewardMode"];

    /// <summary>
    /// Artisan recipes in 0.11.6 data that no skill lists in its EntityConfig Recipes (only the
    /// completion log mentions the item), so the game probably can't craft them yet. If this set
    /// changes, a patch enabled or added some: review how the UI should show them.
    /// </summary>
    internal static readonly HashSet<string> UnlistedRecipes =
    [
        "ArtisanRecipe:MelvorBase:BlackFangArrow", "ArtisanRecipe:MelvorBase:BlackFangBolts",
        "ArtisanRecipe:MelvorBase:BoneArrow", "ArtisanRecipe:MelvorBase:BoneBolts",
        "ArtisanRecipe:MelvorBase:DragonBoneArrow", "ArtisanRecipe:MelvorBase:DragonBoneBolts",
        "ArtisanRecipe:MelvorBase:SpectreArrow", "ArtisanRecipe:MelvorBase:ToragTrap",
    ];

    [GameDataFact]
    public void Every_item_source_has_a_skill_unless_it_is_skillless_by_nature()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var missing = TestEnv.Index.Edges
            .Where(e => e.TargetType == "Item" && e.Role.IsSource() && !SkilllessSources.Contains(e.SourceType))
            .Where(e => skills.SkillOf(e.SourceType, e.SourceId) is null)
            .Select(e => e.SourceType + ":" + e.SourceId).Distinct().Order().ToList();
        Assert.True(missing.ToHashSet().SetEquals(UnlistedRecipes),
            "Sources without a skill changed:\n  " + string.Join("\n  ", missing.Take(40)));
    }

    [GameDataFact]
    public void Level_requirements_are_described()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var recipe = TestEnv.Data.Get("ArtisanRecipe", "MelvorBase:StoneSword")!;
        Assert.Equal("Smithing 1", skills.DescribeRequirements(recipe));
        Assert.Equal("MelvorBase:Smithing", skills.SkillOf("ArtisanRecipe", "MelvorBase:StoneSword"));
        Assert.Equal("MelvorBase:Mining", skills.SkillOf("MiningRecipe", "MelvorBase:Stone"));
    }

    [SaveFact]
    public void Found_items_cover_everything_in_the_bank()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var found = save.ReadFoundItems();
        var bank = save.ReadBank().Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
        output.WriteLine($"found {found.Count}, in bank {bank.Count}");
        var notFound = bank.Where(id => !found.Contains(id)).ToList();
        Assert.True(notFound.Count == 0, "In bank but not found: " + string.Join(", ", notFound));
    }
}

/// <summary>The examples from reviewing the item detail screen (Plagueheart Amulet, Bone Arrow).</summary>
public class DetailFixTests
{
    private static Melvor.Core.Data.Skills Skills => new(TestEnv.Data, TestEnv.Index);

    [GameDataFact]
    public void Upgrades_carry_their_output_quantity_and_costs()
    {
        var bone = TestEnv.Index.SourcesOf("MelvorBase:BoneArrow").Single(e => e.SourceType == "ItemUpgrade");
        Assert.Equal(250, bone.Quantity);
        var costs = TestEnv.Index.InputsOf("ItemUpgrade", "MelvorBase:BoneArrows").ToDictionary(e => e.TargetId, e => e.Quantity);
        Assert.Equal(250, costs["MelvorBase:MithrilArrows"]);
        Assert.Equal(250, costs["MelvorBase:Feathers"]);
        Assert.Equal(1, costs["MelvorBase:Bone"]);

        var amulet = Assert.Single(TestEnv.Index.SourcesOf("MelvorBase:PlagueheartAmulet"));
        Assert.Equal(("ItemUpgrade", 1.0), (amulet.SourceType, amulet.Quantity!.Value));
        Assert.Equal("Upgrades", Skills.GroupOf("ItemUpgrade", "MelvorBase:PlagueheartAmulet")!.Value.Name);
        Assert.Equal("Openables", Skills.GroupOf("Item", "MelvorBase:Geode")!.Value.Name);
    }

    [GameDataFact]
    public void Shop_purchases_show_currency_price_and_all_requirements()
    {
        var price = Assert.Single(TestEnv.Index.InputsOf("ShopPurchase", "MelvorBase:BoneAmmoSupply"));
        Assert.Equal(("Currency", "MelvorBase:SlayerCoins", 20000.0), (price.TargetType!, price.TargetId, price.Quantity!.Value));
        Assert.Equal("Slayer 35, 15 tasks for Galan",
            Skills.DescribeRequirements(TestEnv.Data.Get("ShopPurchase", "MelvorBase:BoneAmmoSupply")!));

        var dragon = Assert.Single(TestEnv.Index.InputsOf("ShopPurchase", "MelvorBase:DragonBoneAmmoSupply"));
        Assert.Equal(80000, dragon.Quantity);
        Assert.Equal("Black Dragon's Lair completed ×5, 15 tasks for Telbran",
            Skills.DescribeRequirements(TestEnv.Data.Get("ShopPurchase", "MelvorBase:DragonBoneAmmoSupply")!));
    }

    [GameDataFact]
    public void Every_requirement_in_the_data_is_described_with_resolved_names()
    {
        var skills = Skills;
        var bad = TestEnv.Data.AllObjects
            .Select(o => (o, text: skills.DescribeRequirements(o)))
            .Where(x => x.text is not null && (x.text.Contains('?') || x.text.Contains("MelvorBase:")))
            .Select(x => $"{x.o.Type}:{x.o.Id} -> {x.text}").Take(20).ToList();
        Assert.True(bad.Count == 0, "Unresolved requirement text:\n  " + string.Join("\n  ", bad));
    }

    [GameDataFact]
    public void Unregistered_recipes_are_exactly_the_known_eight()
    {
        var found = Skills.UnregisteredRecipes().Select(x => $"{x.Type}:{x.Id}").ToHashSet();
        Assert.Equal(SkillAndStatisticsTests.UnlistedRecipes.Order(), found.Order());
    }
}
