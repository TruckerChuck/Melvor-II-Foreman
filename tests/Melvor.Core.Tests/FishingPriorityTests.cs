using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class FishingPriorityTests
{
    private static byte[] Region(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) body(w);
        return ms.ToArray();
    }

    /// <summary>A save whose only entity is Fishing, with one component.</summary>
    private static SaveFile Save(string component, byte[] content)
    {
        byte[] raw = Region(w =>
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write("Fishing"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1);
            byte[] body = Region(e => { e.Write(1); e.Write(component); e.Write(content.Length); e.Write(content); });
            w.Write(FishingReader.FishingEntity); w.Write(body.Length); w.Write(body);
            w.Write(new byte[16]);
        });
        return SaveFile.Parse(raw);
    }

    [Fact]
    public void Reads_the_bait_in_use()
    {
        Assert.Equal("MelvorBase:GlowfinBait", Save("BaitComponent", Region(w => { w.Write(true); w.Write("MelvorBase:GlowfinBait"); })).ReadFishingBait());
        Assert.Null(Save("BaitComponent", Region(w => w.Write(false))).ReadFishingBait());
        Assert.Null(Save("Action", Region(w => w.Write(false))).ReadFishingBait());
    }

    [Fact]
    public void Reads_priority_fish_per_recipe()
    {
        byte[] action = Region(w =>
        {
            w.Write(false);                                   // IsStarted
            w.Write(false); w.Write(0); w.Write(0); w.Write(0); // ActionTimer
            w.Write(true); w.Write("MelvorBase:CalmShallowsLocation");
            w.Write(false);
            w.Write(1); w.Write("MelvorBase:ShallowShores");
            byte[] loc = Region(l => l.Write(false)); w.Write(loc.Length); w.Write(loc);
            w.Write(2);
            foreach (var (recipe, fish) in new[] { ("MelvorBase:CalmShallows", (string?)"MelvorBase:RawSardine"), ("MelvorBase:ShimmeringDepths", null) })
            {
                w.Write(recipe);
                byte[] r = Region(x => { x.Write(fish is not null); if (fish is not null) x.Write(fish); });
                w.Write(r.Length); w.Write(r);
            }
        });
        var prio = Save("Action", action).ReadFishingPriorities();
        Assert.Equal(new Dictionary<string, string> { ["MelvorBase:CalmShallows"] = "MelvorBase:RawSardine" }, prio);
    }

    private static FishingResult Calm(string? priority) =>
        Fishing.Calculate(TestEnv.Data, TestEnv.Data.Get("FishingRecipe", "MelvorBase:CalmShallows")!, new ModifierSet(), 120, priority);

    private static double Chance(FishingResult r, string item) => r.Items.Where(i => i.ItemId == item).Sum(i => i.Chance);

    [GameDataFact]
    public void Priority_fish_is_a_pre_roll_before_the_normal_roll()
    {
        // Calm Shallows: fish chance 0.8, Sardine and Shrimp weight 1 each, no reroll.
        var none = Calm(null);
        Assert.Equal(0.4, Chance(none, "MelvorBase:RawSardine"), 9);
        Assert.Equal(0.2, Chance(none, "MelvorBase:Junk"), 9);

        var sardine = Calm("MelvorBase:RawSardine");
        Assert.Equal("MelvorBase:RawSardine", sardine.PriorityItem);
        Assert.Equal(0.4 + 0.6 * 0.8 * 0.5, Chance(sardine, "MelvorBase:RawSardine"), 9);
        Assert.Equal(0.6 * 0.4, Chance(sardine, "MelvorBase:RawShrimp"), 9);
        Assert.Equal(0.6 * 0.2, Chance(sardine, "MelvorBase:Junk"), 9);
        Assert.Equal(1 - 0.12, sardine.FishChance, 9);

        // A fish the spot doesn't have is ignored.
        Assert.Null(Calm("MelvorBase:RawGlowfin").PriorityItem);
    }
}
