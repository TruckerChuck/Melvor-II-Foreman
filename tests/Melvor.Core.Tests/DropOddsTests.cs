using Melvor.Calc;
using Melvor.Core.Data;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>How long the first few of a drop take, when it comes several at a time.</summary>
[Collection(MadeUpGameGroup.Name)]
public class DropOddsTests
{
    private static DropOdds Odds(double chance, int min, int max) => new([new DropRoll(chance, min, max)]);

    [Fact]
    public void The_first_of_a_drop_takes_as_many_kills_however_many_it_brings()
    {
        // 1 to 3 at a time in one kill out of 615, so 2 on average: that is one in 308 by the rate, and twice as many kills for the first.
        var pumpkin = Odds(0.1 * 2 / 123, 1, 3);
        Assert.Equal(615, pumpkin.Kills(1), 1e-6);
        Assert.Equal(615, Odds(0.1 * 2 / 123, 1, 1).Kills(1), 1e-6);
        // A second drop when the first brought one (1 in 3); for three: after one, or after two.
        Assert.Equal(615 * 4 / 3.0, pumpkin.Kills(2), 1e-6);
        Assert.Equal(615 * 16 / 9.0, pumpkin.Kills(3), 1e-6);
        Assert.Equal(0, pumpkin.Kills(0));
        // A bit of one is one.
        Assert.Equal(pumpkin.Kills(1), pumpkin.Kills(0.3), 1e-9);
    }

    [Fact]
    public void Hundreds_of_it_take_what_the_rate_says()
    {
        Assert.Equal(1000, Odds(1, 1, 1).Kills(1000), 1e-6);
        Assert.InRange(Odds(0.01, 1, 3).Kills(2000) * 0.01 * 2 / 2000, 1, 1.01);
        // Doubled half the time: 3 a drop, and the first still takes as long.
        Assert.Equal(100, Odds(0.01, 1, 3).Kills(1, 0.03), 1e-6);
        Assert.InRange(Odds(0.01, 1, 3).Kills(3000, 0.03) * 0.03 / 3000, 1, 1.01);
    }

    [Theory]
    [InlineData(0.02, 1, 3, 1)]
    [InlineData(0.02, 1, 3, 7)]
    [InlineData(0.05, 2, 9, 12)]
    [InlineData(0.3, 1, 1, 4)]
    public void It_is_what_rolling_the_drops_comes_to(double chance, int min, int max, int amount)
    {
        var dice = new Random(7);
        const int Times = 20000;
        var took = new double[Times];
        for (int i = 0; i < Times; i++)
            for (int have = 0; have < amount; took[i]++)
                if (dice.NextDouble() < chance) have += dice.Next(min, max + 1);
        var odds = Odds(chance, min, max);
        Assert.InRange(odds.Kills(amount) / took.Average(), 0.98, 1.02);
        // All but about 1 in 20 are over by then.
        double late = odds.Kills(amount) * odds.Unlucky(amount);
        Assert.InRange(took.Count(t => t <= late) / (double)Times, 0.92, 0.98);
    }

    [Fact]
    public void Only_a_few_rare_drops_can_be_unlucky()
    {
        Assert.InRange(Odds(0.002, 1, 1).Unlucky(1), 2.9, 3.05);
        Assert.InRange(Odds(0.002, 1, 1).Unlucky(400), 1, 1.1);
        // What every kill gives has no luck in it.
        Assert.Equal(1, Odds(1, 1, 1).Unlucky(1));
    }

    [Fact]
    public void One_time_in_ten_it_takes_more_than_twice_the_average()
    {
        // One thing that comes at random: e^-2.3 is a tenth.
        Assert.Equal(Math.Log(10), Odds(0.001, 1, 1).Unlucky(1, sure: DropOdds.Mostly), 0.05);
        Assert.Equal(1.42, DropOdds.Slow(10, 1, DropOdds.Mostly), 0.01);
        Assert.Equal(1, DropOdds.Slow(10, 0, DropOdds.Mostly));
    }

    [Fact]
    public void A_monsters_drops_are_read_from_its_tables()
    {
        using var game = new MadeUpGame(MadeUpGame.With());
        GameObject Enemy(string id) => game.Data.Get("Enemy", "MelvorBase:" + id)!;
        var gourd = DropOdds.Of(Enemy("Cloth"), "MelvorBase:Gourd")!;
        Assert.Equal((0.02, 1, 3), (Math.Round(gourd.Chance, 9), gourd.Least, gourd.Most));
        Assert.Equal(1, DropOdds.Of(Enemy("Shell"), "MelvorBase:Gel")!.Chance);
        Assert.Null(DropOdds.Of(Enemy("Shell"), "MelvorBase:Gourd"));
    }
}
