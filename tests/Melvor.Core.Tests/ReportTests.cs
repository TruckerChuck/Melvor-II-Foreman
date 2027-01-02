using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>"While you were away": what is different since a list was sent.</summary>
[Collection(MadeUpGameGroup.Name)]
public class ReportTests
{
    private static ReportView.Moment At(int hour, int fletching, Dictionary<string, long> bank, params string[] found) =>
        new(new DateTime(2027, 1, 2, hour, 0, 0, DateTimeKind.Utc), new() { ["MelvorBase:Fletching"] = ExperienceTable.XpForLevel(fletching), ["MelvorBase:Cooking"] = 500 }, bank, [.. found]);

    [Fact]
    public void It_says_levels_first_finds_and_what_the_bank_has_more_of()
    {
        using var game = new MadeUpGame(MadeUpGame.With());
        var report = new ReportView(game.Lookups, game.Save, "nowhere").Compare(
            At(0, 50, new() { ["MelvorBase:Log"] = 100, ["MelvorBase:Gel"] = 5 }, "MelvorBase:Log", "MelvorBase:Gel"),
            At(7, 53, new() { ["MelvorBase:Log"] = 40, ["MelvorBase:Gel"] = 25, ["MelvorBase:Gourd"] = 1 }, "MelvorBase:Log", "MelvorBase:Gel", "MelvorBase:Gourd"));
        var level = Assert.Single(report.Levels);
        Assert.Equal((50, 53), (level.From, level.To));
        Assert.Equal("Gourd", Assert.Single(report.Found).Name);
        // What is new isn't said twice, and what went isn't a gain.
        Assert.Equal(("Gel", 20), (Assert.Single(report.Gains).Item.Name, report.Gains[0].Quantity));
        Assert.Equal(7, (report.Until - report.Since).TotalHours);
    }

    [Fact]
    public void The_first_look_only_remembers()
    {
        string folder = Directory.CreateTempSubdirectory("foreman-report-").FullName;
        using var game = new MadeUpGame(MadeUpGame.With(new() { ["Log"] = 5 }));
        Assert.Null(new ReportView(game.Lookups, game.Save, folder).Get());
        Assert.Single(Directory.GetFiles(folder));
        // Another start of the app: it still knows.
        var again = new ReportView(game.Lookups, game.Save, folder).Get();
        Assert.Empty(again!.Levels);
        Assert.Empty(again.Gains);
        Directory.Delete(folder, true);
    }
}
