using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class SellGearTests
{
    private static object Equipment(int defence) => new { Type = "MelvorBase:Head", Stats = new { Stats = new[] { new { Stat = "MelvorBase:StabDefence", Value = defence } } } };
    private static object Toolbelt(string slot, string skill, double value) => new { FitsInSlot = "MelvorBase:" + slot, Bonuses = new { Component = new[] { new { Stat = skill, Value = value } } } };
    private static object Item(string id, object? equipment = null, object? toolbelt = null)
    {
        var caps = new Dictionary<string, object>();
        if (equipment is not null) caps["MelvorBase:Equipment"] = equipment;
        if (toolbelt is not null) caps["MelvorBase:Toolbelt"] = toolbelt;
        return new { Id = id, DisplayName = id, Capabilities = caps };
    }

    private static GameData Data()
    {
        var data = new GameData();
        data.AddPackage(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Namespace = "MelvorBase",
            Objects = new Dictionary<string, object>
            {
                ["Item"] = new[]
                {
                    Item("Cap", Equipment(5)), Item("Helmet", Equipment(20)), Item("Twin", Equipment(20)),
                    Item("Mask", toolbelt: Toolbelt("Head", "Stealth", 30)), Item("Hood", Equipment(5), Toolbelt("Head", "Stealth", 10)),
                    Item("Hat", Equipment(5), Toolbelt("Head", "Stealth", 40)),
                },
                ["EquipmentSetBonus"] = new[] { new { Id = "Wizard", Items = new[] { "MelvorBase:Cap" } } },
            },
        }));
        return data;
    }

    // Sell or keep said to sell a wizard's hat because a thief's mask was better: on the toolbelt it is, on your head it isn't worn at all.
    [Theory]
    [InlineData("Helmet", "Cap", true)]
    [InlineData("Cap", "Helmet", false)]
    [InlineData("Mask", "Hood", false)]
    [InlineData("Helmet", "Hood", false)]
    [InlineData("Hat", "Hood", true)]
    [InlineData("Hat", "Mask", true)]
    [InlineData("Helmet", "Mask", false)]
    public void Gear_that_is_also_a_tool_is_only_outdone_as_both(string high, string low, bool covers)
    {
        using var data = Data();
        Assert.Equal(covers, SellGear.Covers(data.Get("Item", "MelvorBase:" + high)!, data.Get("Item", "MelvorBase:" + low)!));
    }

    [Fact]
    public void A_piece_of_a_set_is_known_as_one()
    {
        using var data = Data();
        Assert.Equal(["MelvorBase:Wizard"], SellGear.Sets(data, "MelvorBase:Cap"));
        Assert.Empty(SellGear.Sets(data, "MelvorBase:Helmet"));
    }
}
