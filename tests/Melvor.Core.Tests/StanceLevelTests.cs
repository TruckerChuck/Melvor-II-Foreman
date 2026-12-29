using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>Block, Long-Range and Focused add 3 Defence levels while you fight in them.</summary>
public class StanceLevelTests
{
    private static GameData Data(string blockHas)
    {
        var d = new GameData();
        d.AddPackage(System.Text.Encoding.UTF8.GetBytes($$"""
            { "Namespace": "MelvorBase", "Objects": {
              "CombatLevel": [ { "Id": "Attack" }, { "Id": "Defence" }, { "Id": "Hitpoints" } ],
              "CombatStat": [ { "Id": "BlockAttack" }, { "Id": "BlockDefence" }, { "Id": "AttackInterval" } ],
              "DamageType": [ { "Id": "Normal" } ],
              "CombatStyle": [ { "Id": "Melee", "AccuracyRatingLevels": [ { "Level": "MelvorBase:Attack", "Ratio": 1 } ], "EvasionLevels": [ { "Level": "MelvorBase:Defence", "Ratio": 1 } ],
                "AttackIntervalStat": "MelvorBase:AttackInterval", "MaxHitpointsLevel": "MelvorBase:Hitpoints" } ],
              "AttackStance": [
                { "Id": "Stab", "CombatStyle": "MelvorBase:Melee", "AccuracyStat": "MelvorBase:BlockAttack", "EvasionStat": "MelvorBase:BlockDefence" },
                { "Id": "Block", "CombatStyle": "MelvorBase:Melee", "AccuracyStat": "MelvorBase:BlockAttack", "EvasionStat": "MelvorBase:BlockDefence", {{blockHas}} } ],
              "WeaponType": [ { "Id": "Fists", "Stances": [ "MelvorBase:Stab", "MelvorBase:Block" ] } ],
              "Item": [ { "Id": "DefaultWeapon", "Capabilities": { "MelvorBase:Weapon": { "Type": "MelvorBase:Fists" } } } ]
            } }
            """));
        return d;
    }

    private static int Evasion(GameData data, string stance)
    {
        var levels = new Dictionary<string, int> { ["MelvorBase:Attack"] = 50, ["MelvorBase:Defence"] = 50, ["MelvorBase:Hitpoints"] = 50 };
        var setup = CombatFight.PlayerSetup(data, levels, new CombatLoadout(new Dictionary<string, string>(), stance, null, [], null), new ModifierSet(), 0);
        return CombatModel.Compute(data, setup).EvasionRatings["MelvorBase:Stab"];
    }

    [Theory]
    [InlineData("""
        "Bonuses": { "Component": [ { "Stat": { "StatsType": "MelvorBase:Character", "Name": "FlatCombatLevel" }, "Value": 3, "LocalContext": { "CombatLevel": "MelvorBase:Defence" } } ] }
        """)]
    [InlineData("""
        "Modifiers": [ { "Stat": { "StatsType": "MelvorBase:Character", "Name": "FlatCombatLevel" }, "Value": 3, "LocalContext": { "CombatLevel": "MelvorBase:Defence" } } ]
        """)]
    [InlineData("""
        "LevelBonuses": [ { "Level": "MelvorBase:Defence", "Value": 3 } ]
        """)]
    public void A_stance_that_adds_levels_makes_you_harder_to_hit(string blockHas)
    {
        using var data = Data(blockHas);
        Assert.Equal((50 + 9) * 64, Evasion(data, "MelvorBase:Stab"));
        Assert.Equal((53 + 9) * 64, Evasion(data, "MelvorBase:Block"));
    }

    [GameDataFact]
    public void The_games_defensive_stances_add_three_defence()
    {
        foreach (string stance in new[] { "MelvorBase:Block", "MelvorBase:LongRange", "MelvorBase:Defensive" })
        {
            Assert.True(CombatMeta.Of(TestEnv.Data).Stances[stance].LevelBonuses.GetValueOrDefault("MelvorBase:Defence") == 3,
                $"{stance} should add 3 Defence; the game's file says: {TestEnv.Data.Get("AttackStance", stance)!.Json.GetRawText()}");
        }
    }
}
