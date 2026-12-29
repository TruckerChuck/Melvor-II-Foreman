using Xunit;

namespace Melvor.Core.Tests;

/// <summary>What burns has to be caught too: the time from nothing, and what a bank's worth makes.</summary>
public class BurntFoodTests
{
    [Fact]
    public void What_burns_is_caught_again()
    {
        using var game = new MadeUpGame(MadeUpGame.With());
        // Nothing burns: 4 s to catch, 3 s to cook.
        Assert.Equal(7, game.Foods.UnitHours("MelvorBase:Fish")!.Value * 3600, 3);
        // Half of it burns: twice of both.
        Assert.Equal(14, game.Foods.UnitHours("MelvorBase:Carp")!.Value * 3600, 3);
    }

    [Fact]
    public void A_bank_cooks_as_many_as_do_not_burn()
    {
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["RawCarp"] = 100 }));
        Assert.Equal(50, game.Foods.Get().Rows.First(r => r.Item.Id == "MelvorBase:Carp").Bank!.CanMake, 1.0);
    }
}
