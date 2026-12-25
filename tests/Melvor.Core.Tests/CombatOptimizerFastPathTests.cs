using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>
/// Self-contained equivalence and regression tests for the combat optimizer fast path and shared pool.
/// Runs without extracted game data.
/// </summary>
public class CombatOptimizerFastPathTests
{
    private static GameData BuildSyntheticGameData(int weaponCount = 15, int itemsPerSlot = 12, int enemyCount = 40)
    {
        var items = new List<object>();

        // Default unarmed weapon
        items.Add(new
        {
            Id = "DefaultWeapon",
            DisplayName = "Unarmed",
            Capabilities = new Dictionary<string, object>
            {
                ["MelvorBase:Equipment"] = new
                {
                    Type = "MelvorBase:Weapon",
                    Stats = new
                    {
                        Stats = new object[]
                        {
                            new { Stat = "MelvorBase:AttackInterval", Value = 2400.0 },
                            new { Stat = "MelvorBase:SlashAttack", Value = 1.0 },
                            new { Stat = "MelvorBase:MeleeStrength", Value = 1.0 },
                        },
                        PowerRatings = new object[] { new { DamageType = "MelvorBase:Normal", Value = 1 } },
                        ProtectionRatings = Array.Empty<object>(),
                    },
                },
                ["MelvorBase:Weapon"] = new { Type = "MelvorBase:Sword", DamageType = "MelvorBase:Normal" },
            },
        });

        // Weapons across Melee, Ranged, Magic
        for (int i = 0; i < weaponCount; i++)
        {
            int kind = i % 3;
            int tier = i / 3 + 1;
            if (kind == 0) // Melee sword
            {
                items.Add(new
                {
                    Id = $"Sword{i}",
                    DisplayName = $"Sword {i}",
                    Capabilities = new Dictionary<string, object>
                    {
                        ["MelvorBase:Equipment"] = new
                        {
                            Type = "MelvorBase:Weapon",
                            Stats = new
                            {
                                Stats = new object[]
                                {
                                    new { Stat = "MelvorBase:AttackInterval", Value = 2800.0 - tier * 100 },
                                    new { Stat = "MelvorBase:SlashAttack", Value = 15.0 + tier * 18 },
                                    new { Stat = "MelvorBase:StabAttack", Value = 10.0 + tier * 14 },
                                    new { Stat = "MelvorBase:MeleeStrength", Value = 12.0 + tier * 15 },
                                },
                                PowerRatings = new object[] { new { DamageType = "MelvorBase:Normal", Value = 10 + tier * 12 } },
                                ProtectionRatings = Array.Empty<object>(),
                            },
                            Bonuses = i % 2 == 0 ? new
                            {
                                Component = new object[]
                                {
                                    new
                                    {
                                        Stat = new { StatsType = "MelvorBase:Character", Name = "PercentMaxHit" },
                                        Value = 0.01 * tier,
                                        LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } },
                                        Condition = new { Type = "MelvorBase:FightingSlayerTask", Data = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } },
                                    },
                                },
                            } : null,
                        },
                        ["MelvorBase:Weapon"] = new { Type = "MelvorBase:Sword", DamageType = "MelvorBase:Normal" },
                    },
                });
            }
            else if (kind == 1) // Ranged bow
            {
                items.Add(new
                {
                    Id = $"Bow{i}",
                    DisplayName = $"Bow {i}",
                    Capabilities = new Dictionary<string, object>
                    {
                        ["MelvorBase:Equipment"] = new
                        {
                            Type = "MelvorBase:Weapon",
                            OccupiesSlots = new[] { "MelvorBase:Offhand" },
                            Stats = new
                            {
                                Stats = new object[]
                                {
                                    new { Stat = "MelvorBase:AttackInterval", Value = 2500.0 - tier * 80 },
                                    new { Stat = "MelvorBase:RangedAttack", Value = 18.0 + tier * 16 },
                                    new { Stat = "MelvorBase:RangedStrength", Value = 10.0 + tier * 12 },
                                },
                                PowerRatings = new object[] { new { DamageType = "MelvorBase:Normal", Value = 10 + tier * 10 } },
                                ProtectionRatings = Array.Empty<object>(),
                            },
                        },
                        ["MelvorBase:Weapon"] = new { Type = "MelvorBase:Bow", DamageType = "MelvorBase:Normal", RequiredAmmoType = "MelvorBase:Arrow" },
                    },
                });
            }
            else // Magic staff
            {
                items.Add(new
                {
                    Id = $"Staff{i}",
                    DisplayName = $"Staff {i}",
                    Capabilities = new Dictionary<string, object>
                    {
                        ["MelvorBase:Equipment"] = new
                        {
                            Type = "MelvorBase:Weapon",
                            Stats = new
                            {
                                Stats = new object[]
                                {
                                    new { Stat = "MelvorBase:AttackInterval", Value = 2600.0 - tier * 60 },
                                    new { Stat = "MelvorBase:MagicAttack", Value = 20.0 + tier * 17 },
                                    new { Stat = "MelvorBase:MagicDamage", Value = 0.04 * tier },
                                },
                                PowerRatings = new object[] { new { DamageType = "MelvorBase:Fire", Value = 12 + tier * 11 } },
                                ProtectionRatings = Array.Empty<object>(),
                            },
                        },
                        ["MelvorBase:Weapon"] = new
                        {
                            Type = "MelvorBase:Staff",
                            DamageType = "MelvorBase:Fire",
                            Elements = new[] { "MelvorBase:Fire", "MelvorBase:Water" },
                        },
                    },
                });
            }
        }

        // Ammo
        for (int i = 0; i < 4; i++)
        {
            items.Add(new
            {
                Id = $"Arrow{i}",
                DisplayName = $"Arrow {i}",
                Capabilities = new Dictionary<string, object>
                {
                    ["MelvorBase:Equipment"] = new
                    {
                        Type = "MelvorBase:Ammo",
                        AmmoType = "MelvorBase:Arrow",
                        Stats = new
                        {
                            Stats = new object[]
                            {
                                new { Stat = "MelvorBase:RangedStrength", Value = 8.0 + i * 10 },
                                new { Stat = "MelvorBase:RangedAttack", Value = 5.0 + i * 6 },
                            },
                            PowerRatings = Array.Empty<object>(),
                            ProtectionRatings = Array.Empty<object>(),
                        },
                    },
                },
            });
        }

        // Armor & accessory slots
        string[] gearSlots = ["Helmet", "Torso", "Legs", "Gloves", "Boots", "Cape", "Amulet", "Ring", "Offhand"];
        foreach (var sl in gearSlots)
        {
            for (int i = 0; i < itemsPerSlot; i++)
            {
                int style = i % 3;
                int tier = i / 3 + 1;
                var statList = new List<object>
                {
                    new { Stat = "MelvorBase:Armour", Value = 2.0 + tier * 3 },
                    new { Stat = "MelvorBase:SlashEvasion", Value = 8.0 + tier * 8 },
                    new { Stat = "MelvorBase:RangedEvasion", Value = 8.0 + tier * 7 },
                    new { Stat = "MelvorBase:MagicEvasion", Value = 8.0 + tier * 7 },
                };
                if (style == 0)
                {
                    statList.Add(new { Stat = "MelvorBase:SlashAttack", Value = 3.0 + tier * 5 });
                    statList.Add(new { Stat = "MelvorBase:MeleeStrength", Value = 2.0 + tier * 4 });
                }
                else if (style == 1)
                {
                    statList.Add(new { Stat = "MelvorBase:RangedAttack", Value = 3.0 + tier * 5 });
                    statList.Add(new { Stat = "MelvorBase:RangedStrength", Value = 2.0 + tier * 4 });
                }
                else
                {
                    statList.Add(new { Stat = "MelvorBase:MagicAttack", Value = 4.0 + tier * 5 });
                    statList.Add(new { Stat = "MelvorBase:MagicDamage", Value = 0.01 * tier });
                }

                object? bonuses = null;
                if (i == itemsPerSlot - 1 && sl is "Offhand" or "Ring")
                {
                    bonuses = new
                    {
                        Component = new object[]
                        {
                            new
                            {
                                Stat = new { StatsType = "MelvorBase:Character", Name = "FlatLight" },
                                Value = 25.0,
                                LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } },
                            },
                        },
                    };
                }
                else if (i % 4 == 0)
                {
                    bonuses = new
                    {
                        Component = new object[]
                        {
                            new
                            {
                                Stat = new { StatsType = "MelvorBase:Character", Name = "PercentAccuracyRating" },
                                Value = 0.01 * tier,
                                LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } },
                                Condition = new
                                {
                                    Type = "MelvorBase:CharacterUsingCombatStyle",
                                    Data = new
                                    {
                                        Component = new { Entity = "MelvorBase:Combat", Component = "Player" },
                                        Style = style == 0 ? "MelvorBase:Melee" : style == 1 ? "MelvorBase:Ranged" : "MelvorBase:Magic",
                                    },
                                },
                            },
                        },
                    };
                }

                items.Add(new
                {
                    Id = $"{sl}{i}",
                    DisplayName = $"{sl} {i}",
                    Capabilities = new Dictionary<string, object>
                    {
                        ["MelvorBase:Equipment"] = new
                        {
                            Type = $"MelvorBase:{sl}",
                            Stats = new
                            {
                                Stats = statList,
                                PowerRatings = new object[] { new { DamageType = "MelvorBase:Normal", Value = tier * 4 } },
                                ProtectionRatings = new object[]
                                {
                                    new { DamageType = "MelvorBase:Normal", Value = 5 + tier * 6 },
                                    new { DamageType = "MelvorBase:Fire", Value = 4 + tier * 5 },
                                },
                            },
                            Bonuses = bonuses,
                        },
                    },
                });
            }
        }

        // Toolbelt items (mix of consumable and non-consumable)
        for (int i = 0; i < 6; i++)
        {
            bool consumable = i % 2 == 1;
            items.Add(new
            {
                Id = $"Utility{i}",
                DisplayName = $"Utility {i}",
                Capabilities = new Dictionary<string, object>
                {
                    ["MelvorBase:Toolbelt"] = new
                    {
                        FitsInSlot = "MelvorBase:CombatUtility",
                        ConsumesOn = consumable ? new object[] { new { Type = "MelvorBase:OnAttack" } } : Array.Empty<object>(),
                        Bonuses = new
                        {
                            Component = new object[]
                            {
                                new
                                {
                                    Stat = new { StatsType = "MelvorBase:Character", Name = i % 3 == 0 ? "PercentMaxHit" : "FlatCriticalHitChance" },
                                    Value = 0.02 + 0.01 * i,
                                    LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } },
                                },
                            },
                        },
                    },
                },
            });
        }

        // Enemies
        var enemies = new List<object>();
        for (int i = 0; i < enemyCount; i++)
        {
            int lv = 15 + i * 3;
            string stance = (i % 3) switch { 0 => "MelvorBase:Slash", 1 => "MelvorBase:Rapid", _ => "MelvorBase:Offensive" };
            string dt = i % 3 == 2 ? "MelvorBase:Fire" : "MelvorBase:Normal";
            string el = i % 3 == 2 ? "MelvorBase:Fire" : "MelvorBase:Neutral";
            enemies.Add(new
            {
                Id = $"Enemy{i}",
                DisplayName = $"Enemy {i}",
                Element = el,
                DamageType = dt,
                Stances = new object[] { new { Stance = stance, Weight = 1.0 } },
                Levels = new object[]
                {
                    new { Key = "MelvorBase:Attack", Value = lv },
                    new { Key = "MelvorBase:Strength", Value = lv },
                    new { Key = "MelvorBase:Defence", Value = lv },
                    new { Key = "MelvorBase:Hitpoints", Value = 20 + i * 4 },
                    new { Key = "MelvorBase:Ranged", Value = lv },
                    new { Key = "MelvorBase:Magic", Value = lv },
                },
                Stats = new
                {
                    Stats = new object[]
                    {
                        new { Stat = "MelvorBase:AttackInterval", Value = 2600.0 },
                        new { Stat = "MelvorBase:SlashAttack", Value = lv * 1.5 },
                        new { Stat = "MelvorBase:RangedAttack", Value = lv * 1.5 },
                        new { Stat = "MelvorBase:MagicAttack", Value = lv * 1.5 },
                        new { Stat = "MelvorBase:MeleeStrength", Value = lv * 0.8 },
                        new { Stat = "MelvorBase:RangedStrength", Value = lv * 0.8 },
                        new { Stat = "MelvorBase:SpellMaxHit", Value = 15.0 + lv * 1.2 },
                        new { Stat = "MelvorBase:SlashEvasion", Value = lv * 1.4 },
                        new { Stat = "MelvorBase:RangedEvasion", Value = lv * 1.4 },
                        new { Stat = "MelvorBase:MagicEvasion", Value = lv * 1.4 },
                        new { Stat = "MelvorBase:Armour", Value = i % 4 == 0 ? 12.0 : 0.0 },
                        new { Stat = "MelvorBase:MaxWard", Value = i % 5 == 0 ? 4.0 : 0.0 },
                    },
                    PowerRatings = new object[] { new { DamageType = dt, Value = 10 + lv } },
                    ProtectionRatings = new object[]
                    {
                        new { DamageType = "MelvorBase:Normal", Value = 10 + lv },
                        new { DamageType = "MelvorBase:Fire", Value = 8 + lv },
                    },
                },
            });
        }

        var pkg = new
        {
            Namespace = "MelvorBase",
            Objects = new Dictionary<string, object>
            {
                ["CombatLevel"] = new object[]
                {
                    new { Id = "Attack" }, new { Id = "Strength" }, new { Id = "Defence" },
                    new { Id = "Hitpoints" }, new { Id = "Ranged" }, new { Id = "Magic" },
                },
                ["CombatStat"] = new object[]
                {
                    new { Id = "SlashAttack", DisplayName = "Slash Attack", IsPercent = false, AllowNegative = true },
                    new { Id = "StabAttack", DisplayName = "Stab Attack", IsPercent = false, AllowNegative = true },
                    new { Id = "RangedAttack", DisplayName = "Ranged Attack", IsPercent = false, AllowNegative = true },
                    new { Id = "MagicAttack", DisplayName = "Magic Attack", IsPercent = false, AllowNegative = true },
                    new { Id = "SlashEvasion", DisplayName = "Slash Evasion", IsPercent = false, AllowNegative = true },
                    new { Id = "RangedEvasion", DisplayName = "Ranged Evasion", IsPercent = false, AllowNegative = true },
                    new { Id = "MagicEvasion", DisplayName = "Magic Evasion", IsPercent = false, AllowNegative = true },
                    new { Id = "MeleeStrength", DisplayName = "Melee Strength", IsPercent = false, AllowNegative = true },
                    new { Id = "RangedStrength", DisplayName = "Ranged Strength", IsPercent = false, AllowNegative = true },
                    new { Id = "MagicDamage", DisplayName = "Magic Damage", IsPercent = true, AllowNegative = true },
                    new { Id = "SpellMaxHit", DisplayName = "Spell Max Hit", IsPercent = false, AllowNegative = false },
                    new { Id = "AttackInterval", DisplayName = "Attack Interval", IsPercent = false, AllowNegative = false },
                    new { Id = "Armour", DisplayName = "Armour", IsPercent = false, AllowNegative = false },
                    new { Id = "MaxWard", DisplayName = "Max Ward", IsPercent = false, AllowNegative = false },
                    new { Id = "Lifesteal", DisplayName = "Lifesteal", IsPercent = true, AllowNegative = false },
                },
                ["DamageType"] = new object[] { new { Id = "Normal" }, new { Id = "Fire" }, new { Id = "Water" } },
                ["CombatStyle"] = new object[]
                {
                    new
                    {
                        Id = "Melee", UsesSpells = false,
                        AccuracyRatingLevels = new object[] { new { Level = "MelvorBase:Attack", Ratio = 1.0 } },
                        EvasionLevels = new object[] { new { Level = "MelvorBase:Defence", Ratio = 1.0 } },
                        AttackIntervalStat = "MelvorBase:AttackInterval", MaxHitpointsLevel = "MelvorBase:Hitpoints",
                        MaxWardStat = "MelvorBase:MaxWard", ArmourStat = "MelvorBase:Armour", LifestealStat = "MelvorBase:Lifesteal",
                        MaxHitFormula = new
                        {
                            Type = "MelvorBase:StrengthBonus",
                            Data = new
                            {
                                Levels = new object[] { new { Level = "MelvorBase:Strength", Ratio = 1.0 } },
                                StrengthBonusStat = "MelvorBase:MeleeStrength",
                            },
                        },
                    },
                    new
                    {
                        Id = "Ranged", UsesSpells = false,
                        AccuracyRatingLevels = new object[] { new { Level = "MelvorBase:Ranged", Ratio = 1.0 } },
                        EvasionLevels = new object[] { new { Level = "MelvorBase:Defence", Ratio = 0.7 }, new { Level = "MelvorBase:Ranged", Ratio = 0.3 } },
                        AttackIntervalStat = "MelvorBase:AttackInterval", MaxHitpointsLevel = "MelvorBase:Hitpoints",
                        MaxWardStat = "MelvorBase:MaxWard", ArmourStat = "MelvorBase:Armour", LifestealStat = "MelvorBase:Lifesteal",
                        MaxHitFormula = new
                        {
                            Type = "MelvorBase:StrengthBonus",
                            Data = new
                            {
                                Levels = new object[] { new { Level = "MelvorBase:Ranged", Ratio = 1.0 } },
                                StrengthBonusStat = "MelvorBase:RangedStrength",
                            },
                        },
                    },
                    new
                    {
                        Id = "Magic", UsesSpells = true,
                        AccuracyRatingLevels = new object[] { new { Level = "MelvorBase:Magic", Ratio = 1.0 } },
                        EvasionLevels = new object[] { new { Level = "MelvorBase:Defence", Ratio = 0.7 }, new { Level = "MelvorBase:Magic", Ratio = 0.3 } },
                        AttackIntervalStat = "MelvorBase:AttackInterval", MaxHitpointsLevel = "MelvorBase:Hitpoints",
                        MaxWardStat = "MelvorBase:MaxWard", ArmourStat = "MelvorBase:Armour", LifestealStat = "MelvorBase:Lifesteal",
                        MaxHitFormula = new
                        {
                            Type = "MelvorBase:DamageBonus",
                            Data = new
                            {
                                Levels = new object[] { new { Level = "MelvorBase:Magic", Ratio = 1.0 } },
                                MaxHitStat = "MelvorBase:SpellMaxHit",
                                DamageBonusStat = "MelvorBase:MagicDamage",
                            },
                        },
                    },
                },
                ["AttackStance"] = new object[]
                {
                    new
                    {
                        Id = "Slash", CombatStyle = "MelvorBase:Melee", AccuracyStat = "MelvorBase:SlashAttack", EvasionStat = "MelvorBase:SlashEvasion",
                        ExperienceGain = new object[]
                        {
                            new { Component = new { Entity = "MelvorBase:Attack", Component = "Experience" }, ExperiencePerDamage = 0.4 },
                            new { Component = new { Entity = "MelvorBase:Strength", Component = "Experience" }, ExperiencePerDamage = 0.4 },
                            new { Component = new { Entity = "MelvorBase:Hitpoints", Component = "Experience" }, ExperiencePerDamage = 0.133 },
                        },
                    },
                    new
                    {
                        Id = "Stab", CombatStyle = "MelvorBase:Melee", AccuracyStat = "MelvorBase:StabAttack", EvasionStat = "MelvorBase:SlashEvasion",
                        ExperienceGain = new object[]
                        {
                            new { Component = new { Entity = "MelvorBase:Attack", Component = "Experience" }, ExperiencePerDamage = 0.8 },
                            new { Component = new { Entity = "MelvorBase:Hitpoints", Component = "Experience" }, ExperiencePerDamage = 0.133 },
                        },
                    },
                    new
                    {
                        Id = "Block", CombatStyle = "MelvorBase:Melee", AccuracyStat = "MelvorBase:SlashAttack", EvasionStat = "MelvorBase:SlashEvasion",
                        ExperienceGain = new object[]
                        {
                            new { Component = new { Entity = "MelvorBase:Defence", Component = "Experience" }, ExperiencePerDamage = 0.8 },
                            new { Component = new { Entity = "MelvorBase:Hitpoints", Component = "Experience" }, ExperiencePerDamage = 0.133 },
                        },
                    },
                    new
                    {
                        Id = "Rapid", CombatStyle = "MelvorBase:Ranged", AccuracyStat = "MelvorBase:RangedAttack", EvasionStat = "MelvorBase:RangedEvasion",
                        ExperienceGain = new object[]
                        {
                            new { Component = new { Entity = "MelvorBase:Ranged", Component = "Experience" }, ExperiencePerDamage = 0.8 },
                            new { Component = new { Entity = "MelvorBase:Hitpoints", Component = "Experience" }, ExperiencePerDamage = 0.133 },
                        },
                    },
                    new
                    {
                        Id = "Offensive", CombatStyle = "MelvorBase:Magic", AccuracyStat = "MelvorBase:MagicAttack", EvasionStat = "MelvorBase:MagicEvasion",
                        ExperienceGain = new object[]
                        {
                            new { Component = new { Entity = "MelvorBase:Magic", Component = "Experience" }, ExperiencePerDamage = 0.8 },
                            new { Component = new { Entity = "MelvorBase:Hitpoints", Component = "Experience" }, ExperiencePerDamage = 0.133 },
                        },
                    },
                },
                ["WeaponType"] = new object[]
                {
                    new { Id = "Sword", Stances = new[] { "MelvorBase:Slash", "MelvorBase:Stab", "MelvorBase:Block" } },
                    new { Id = "Bow", Stances = new[] { "MelvorBase:Rapid" } },
                    new { Id = "Staff", Stances = new[] { "MelvorBase:Offensive" } },
                },
                ["MagicSpell"] = new object[]
                {
                    new
                    {
                        Id = "FireBolt", Element = "MelvorBase:Fire",
                        Stats = new { Stats = new object[] { new { Stat = "MelvorBase:SpellMaxHit", Value = 140.0 } } },
                    },
                    new
                    {
                        Id = "WaterCrush", Element = "MelvorBase:Water",
                        Stats = new { Stats = new object[] { new { Stat = "MelvorBase:SpellMaxHit", Value = 155.0 } } },
                    },
                },
                ["Attack"] = new object[]
                {
                    new { Id = "Normal", Hits = new object[] { new { Count = 1, Damage = new object[] { new { Formula = new { Type = "MelvorBase:NormalDamage", Data = new { Percent = 1.0 } } } } } } },
                },
                ["CombatTriangleBonus"] = new object[]
                {
                    new
                    {
                        Id = "MeleeVsRanged", PlayerStyle = "MelvorBase:Melee", EnemyStyle = "MelvorBase:Ranged",
                        Bonuses = new
                        {
                            Component = new object[]
                            {
                                new { Stat = new { StatsType = "MelvorBase:Character", Name = "MaxHitCombatTriangle" }, Value = 0.1, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } },
                            },
                        },
                    },
                },
                ["ElementalBonus"] = new object[]
                {
                    new
                    {
                        Id = "WaterVsFire", PlayerElement = "MelvorBase:Water", EnemyElement = "MelvorBase:Fire",
                        Bonuses = new
                        {
                            Component = new object[]
                            {
                                new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentDamageDealt" }, Value = 0.15, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } },
                            },
                        },
                    },
                },
                ["EquipmentSetBonus"] = new object[]
                {
                    new
                    {
                        Id = "KnightSet", DisplayName = "Knight Set",
                        Items = new[] { "MelvorBase:Helmet0", "MelvorBase:Torso0", "MelvorBase:Legs0" },
                        Bonuses = new object[]
                        {
                            new
                            {
                                ItemCount = 2,
                                Modifiers = new
                                {
                                    Component = new object[]
                                    {
                                        new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentMaxHit" }, Value = 0.05, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } },
                                    },
                                },
                            },
                        },
                    },
                },
                ["Prayer"] = new object[]
                {
                    new
                    {
                        Id = "Sharp", DisplayName = "Sharp", FitsInSlot = "MelvorBase:CombatPrayer", Cost = new { Quantity = 2 },
                        Bonuses = new { Component = new object[] { new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentAccuracyRating" }, Value = 0.10, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } } } },
                    },
                    new
                    {
                        Id = "Might", DisplayName = "Might", FitsInSlot = "MelvorBase:CombatPrayer", Cost = new { Quantity = 3 },
                        Bonuses = new { Component = new object[] { new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentMaxHit" }, Value = 0.10, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } } } },
                    },
                    new
                    {
                        Id = "Aegis", DisplayName = "Aegis", FitsInSlot = "MelvorBase:CombatPrayer", Cost = new { Quantity = 2 },
                        Bonuses = new { Component = new object[] { new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentDamageTaken" }, Value = -0.08, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } } } },
                    },
                },
                ["Imbuement"] = new object[]
                {
                    new
                    {
                        Id = "FlameImb", DisplayName = "Flame", Element = "MelvorBase:Fire",
                        Bonuses = new { Component = new object[] { new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentMaxHit" }, Value = 0.06, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } } } },
                    },
                },
                ["CombatArea"] = new object[]
                {
                    new { Id = "NormalArea", DisplayName = "Normal Area", Category = "MelvorBase:CombatAreas", Darkness = 0 },
                    new { Id = "DarkArea", DisplayName = "Dark Area", Category = "MelvorBase:SlayerZones", Darkness = 25 },
                },
                ["Item"] = items,
                ["Enemy"] = enemies,
            },
        };

        var gd = new GameData();
        gd.AddPackage(JsonSerializer.SerializeToUtf8Bytes(pkg));
        return gd;
    }

    private static (OptimizerInput Template, List<TrainingTarget> Targets) BuildWorkload(GameData data)
    {
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 80, StringComparer.Ordinal);
        var slots = new List<OptimizerSlot>();
        string[] gearSlotDefs = ["Weapon", "Helmet", "Torso", "Legs", "Gloves", "Boots", "Cape", "Amulet", "Offhand", "Ammo"];
        foreach (var sl in gearSlotDefs)
        {
            string type = $"MelvorBase:{sl}";
            var pool = data.OfType("Item").Where(i => i.Id != "MelvorBase:DefaultWeapon"
                && i.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Equipment", out var eq)
                && ActionCtx.Str(eq, "Type") == type).Select(i => i.Id).ToList();
            slots.Add(new OptimizerSlot(type, type, pool));
        }
        var rings = data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c)
            && c.TryGetProperty("MelvorBase:Equipment", out var eq) && ActionCtx.Str(eq, "Type") == "MelvorBase:Ring")
            .Select(i => i.Id).ToList();
        slots.Add(new OptimizerSlot("MelvorBase:RingSlot1", "MelvorBase:Ring", rings));
        slots.Add(new OptimizerSlot("MelvorBase:RingSlot2", "MelvorBase:Ring", rings));

        var utilPool = data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c)
            && c.TryGetProperty("MelvorBase:Toolbelt", out _)).Select(i => i.Id).ToList();
        slots.Add(new OptimizerSlot(CombatOptimizer.ToolbeltPrefix + "MelvorBase:CombatUtility1", "MelvorBase:CombatUtility", utilPool));
        slots.Add(new OptimizerSlot(CombatOptimizer.ToolbeltPrefix + "MelvorBase:CombatUtility2", "MelvorBase:CombatUtility", utilPool));

        var prayers = data.OfType("Prayer").Select(p => p.Id).ToList();
        slots.Add(new OptimizerSlot(CombatOptimizer.PrayerPrefix + "0", "MelvorBase:CombatPrayer", prayers));
        slots.Add(new OptimizerSlot(CombatOptimizer.PrayerPrefix + "1", "MelvorBase:CombatPrayer", prayers));
        slots.Add(new OptimizerSlot(CombatOptimizer.ImbuementKey, "MelvorBase:Imbuement", data.OfType("Imbuement").Select(i => i.Id).ToList()));

        var normalArea = data.Get("CombatArea", "MelvorBase:NormalArea")!;
        var darkArea = data.Get("CombatArea", "MelvorBase:DarkArea")!;
        var enemies = data.OfType("Enemy").ToList();
        var targets = enemies.Select((e, idx) => new TrainingTarget(e, idx % 5 == 0 ? darkArea : normalArea, ["MelvorBase:Kuren"])).ToList();
        var spells = data.OfType("MagicSpell").Select(s => s.Id).ToList();
        var tpl = new OptimizerInput(data, levels, new ModifierSet(), targets[0].Enemy, targets[0].Area, slots,
            new Dictionary<string, string?>(), new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:Sword0" },
            null, null, null, spells);
        return (tpl, targets);
    }

    [Fact]
    public void QueryTotal_matches_Query_across_small_and_indexed_sets()
    {
        foreach (int extra in new[] { 0, 80 })
        {
            var m = new ModifierSet();
            for (int i = 0; i < extra; i++)
                m.Add(new ModifierSource("Pad", $"P{i}"), JsonDocument.Parse(
                    $$"""{ "Component": [{ "Stat": { "StatsType": "MelvorBase:Character", "Name": "PadStat{{i}}" }, "Value": 1 }] }""").RootElement);
            m.Add(new ModifierSource("Test", "Mix"), JsonDocument.Parse("""
                {
                  "Global": [{ "StatGroup": "GlobalPercentXpGained", "Value": 0.05 }],
                  "Component": [
                    { "Stat": { "StatsType": "MelvorBase:Experience", "Name": "PercentXPGained" }, "Value": 0.10,
                      "LocalContext": { "Component": { "Entity": "MelvorBase:Attack", "Component": "Experience" } },
                      "FromContext": { "AttackStance": "MelvorBase:Slash" } },
                    { "Stat": { "StatsType": "MelvorBase:Experience", "Name": "PercentXPGained" }, "Value": 0.25,
                      "LocalContext": { "Component": { "Entity": "MelvorBase:Attack", "Component": "Experience" } },
                      "Condition": { "Type": "MelvorBase:FightingSlayerTask", "Data": {} } },
                    { "Stat": { "StatsType": "MelvorBase:Character", "Name": "PercentMaxHit" }, "Value": 0.12,
                      "LocalContext": { "Component": { "Entity": "MelvorBase:Combat", "Component": "Player" } } }
                  ]
                }
                """).RootElement);

            var xpCtx = new HashSet<string> { ModifierSet.ComponentKey("MelvorBase:Attack", "Experience") };
            var from = new HashSet<string> { "AttackStance=MelvorBase:Slash" };
            var pCtx = new HashSet<string> { ModifierSet.ComponentKey("MelvorBase:Combat", "Player") };

            // Unresolved condition stays excluded in both Query and QueryTotal.
            Assert.Equal(m.Query("MelvorBase:Experience", "PercentXPGained", xpCtx, from, "GlobalPercentXpGained").Total,
                m.QueryTotal("MelvorBase:Experience", "PercentXPGained", xpCtx, from, "GlobalPercentXpGained"), 12);
            Assert.Equal(m.Query("MelvorBase:Character", "PercentMaxHit", pCtx).Total,
                m.QueryTotal("MelvorBase:Character", "PercentMaxHit", pCtx), 12);

            // Inline resolution matches ResolveConditions.
            var resolvedA = m.ResolveConditions(_ => true);
            var resolvedB = new ModifierSet();
            resolvedB.AddEntriesResolved(m, _ => true);
            Assert.Equal(resolvedA.Query("MelvorBase:Experience", "PercentXPGained", xpCtx, from, "GlobalPercentXpGained").Total,
                resolvedB.QueryTotal("MelvorBase:Experience", "PercentXPGained", xpCtx, from, "GlobalPercentXpGained"), 12);
        }
    }

    [Fact]
    public void ComputeFast_and_MeanHitDamage_match_full_methods_exactly()
    {
        using var data = BuildSyntheticGameData();
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 85, StringComparer.Ordinal);
        var darkArea = data.Get("CombatArea", "MelvorBase:DarkArea")!;
        var enemies = data.OfType("Enemy").Take(6).ToList();

        var loadouts = new[]
        {
            new CombatLoadout(new Dictionary<string, string>
            {
                ["MelvorBase:Weapon"] = "MelvorBase:Sword0", ["MelvorBase:Helmet"] = "MelvorBase:Helmet0",
                ["MelvorBase:Torso"] = "MelvorBase:Torso0", ["MelvorBase:Offhand"] = "MelvorBase:Offhand11",
            }, "MelvorBase:Slash", null, ["MelvorBase:Sharp", "MelvorBase:Might"], null, SlayerTask: true),
            new CombatLoadout(new Dictionary<string, string>
            {
                ["MelvorBase:Weapon"] = "MelvorBase:Bow1", ["MelvorBase:Ammo"] = "MelvorBase:Arrow3",
                ["MelvorBase:RingSlot1"] = "MelvorBase:Ring11",
            }, "MelvorBase:Rapid", null, ["MelvorBase:Aegis"], null),
            new CombatLoadout(new Dictionary<string, string>
            {
                ["MelvorBase:Weapon"] = "MelvorBase:Staff2", ["MelvorBase:Torso"] = "MelvorBase:Torso2",
            }, "MelvorBase:Offensive", "MelvorBase:WaterCrush", ["MelvorBase:Sharp"], null),
        };

        foreach (var l in loadouts)
        foreach (var enemy in enemies)
        {
            var mods = new ModifierSet();
            PlayerModifiers.AddEquipment(data, mods, l.Equipment.Values.ToHashSet());
            var fm = CombatFight.FightModifiers(data, mods, l, enemy, darkArea, "MelvorBase:FlameImb");
            var est = CombatFight.EnemyStances(enemy).MaxBy(x => x.Weight).Stance;
            var pSetup = CombatFight.PlayerSetup(data, levels, l, fm, 25);
            var eSetup = CombatFight.EnemySetup(enemy, est, fm);

            var fullP = CombatModel.Compute(data, pSetup);
            var fastP = CombatModel.ComputeFast(data, pSetup, onlyEvasionStance: est,
                onlyPowerType: pSetup.DamageTypeId, onlyProtectionType: eSetup.DamageTypeId);
            var fullE = CombatModel.Compute(data, eSetup);
            var fastE = CombatModel.ComputeFast(data, eSetup, onlyEvasionStance: pSetup.StanceId,
                onlyPowerType: eSetup.DamageTypeId, onlyProtectionType: pSetup.DamageTypeId);

            Assert.Equal(fullP.AccuracyRating, fastP.AccuracyRating);
            Assert.Equal(fullP.EvasionRatings[est], fastP.EvasionRatings[est]);
            Assert.Equal(fullP.MaxHit, fastP.MaxHit);
            Assert.Equal(fullP.MinHit, fastP.MinHit);
            Assert.Equal(fullP.AttackInterval, fastP.AttackInterval);
            Assert.Equal(fullP.MaxHitpoints, fastP.MaxHitpoints);
            Assert.Equal(fullP.Armour, fastP.Armour);
            Assert.Equal(fullP.MaxWard, fastP.MaxWard);
            Assert.Equal(fullP.DarknessPenalty, fastP.DarknessPenalty);
            Assert.Equal(fullP.Power[pSetup.DamageTypeId], fastP.Power[pSetup.DamageTypeId]);
            Assert.Equal(fullP.Protection[eSetup.DamageTypeId], fastP.Protection[eSetup.DamageTypeId]);

            Assert.Equal(CombatModel.HitChance(fullP, fullE, fm), CombatModel.HitChance(fastP, fastE, fm), 12);
            Assert.Equal(CombatModel.HitChance(fullE, fullP, fm), CombatModel.HitChance(fastE, fastP, fm), 12);
            double factorP = CombatModel.DamageFactor(fullP, fullE, fm, pSetup.DamageTypeId);
            Assert.Equal(factorP, CombatModel.DamageFactor(fastP, fastE, fm, pSetup.DamageTypeId), 12);
            double factorE = CombatModel.DamageFactor(fullE, fullP, fm, eSetup.DamageTypeId);
            Assert.Equal(factorE, CombatModel.DamageFactor(fastE, fastP, fm, eSetup.DamageTypeId), 12);

            var (fullMean, _) = CombatModel.HitDamage(fullE.MinHit, fullE.MaxHit, fullE.CritChance, fullE.CritMultiplier,
                fullP.DamageNegationChance, factorE, fullP.Armour);
            double fastMean = CombatModel.MeanHitDamage(fastE.MinHit, fastE.MaxHit, fastE.CritChance, fastE.CritMultiplier,
                fastP.DamageNegationChance, factorE, fastP.Armour);
            Assert.Equal(fullMean, fastMean, 12);
        }
    }

    [Fact]
    public void PreparedPool_ScoreLoadout_and_consumable_filter_match_Find()
    {
        using var data = BuildSyntheticGameData(weaponCount: 6, itemsPerSlot: 6, enemyCount: 8);
        var (tpl, targets) = BuildWorkload(data);
        var obj = new TrainingObjective(["MelvorBase:Attack"]);

        var pool = PreparedOptimizerPool.Build(tpl);
        var fight = PreparedFight.Build(data, targets[0].Enemy, targets[0].Area);
        var screened = CombatOptimizer.Find(tpl with { Objective = obj, Simulate = false });
        Assert.NotNull(screened.ScreenTop);
        var top = screened.ScreenTop![0];

        // ScoreLoadout must match Find with every slot pinned to top.
        double direct = CombatOptimizer.ScoreLoadout(pool, fight, top, obj, slayerTask: false, slayerTargets: null, out int cnt);
        Assert.Equal(1, cnt);
        var pins = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var s in tpl.Slots) pins[s.SlotId] = top.Slots.GetValueOrDefault(s.SlotId);
        foreach (var (k, v) in top.Slots) pins[k] = v;
        if (!pins.ContainsKey("MelvorBase:Weapon")) pins["MelvorBase:Weapon"] = null;
        var pinned = CombatOptimizer.Find(tpl with
        {
            Pinned = pins, Stance = top.Stance, Spells = top.Spell is null ? [] : [top.Spell],
            Start = new Dictionary<string, string>(), Objective = obj, Simulate = false,
        });
        Assert.Equal(pinned.ScreenBest, direct, 9);

        // ExcludeConsumableToolbelt on shared pool must match pre-filtered Slots in Find.
        var nonConsSlots = tpl.Slots.Select(s => s.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal)
            ? s with { Pool = s.Pool.Where(id => !CombatOptimizer.IsConsumableToolbelt(data, id)).ToList() } : s).ToList();
        var unpooled = CombatOptimizer.Find(tpl with { Slots = nonConsSlots, Style = "MelvorBase:Melee", Simulate = false });
        var pooled = CombatOptimizer.Find(pool, fight, new OptimizerSearchOptions(
            tpl.Pinned, tpl.Start, Style: "MelvorBase:Melee", Simulate: false, ExcludeConsumableToolbelt: true, MaxParallelism: 1));
        Assert.Equal(unpooled.ScreenBest, pooled.ScreenBest, 9);
    }

    [Fact]
    public void Shared_pool_and_fight_match_unpooled_mix_and_trainer_probe()
    {
        using var data = BuildSyntheticGameData(weaponCount: 6, itemsPerSlot: 5, enemyCount: 16);
        var (tpl, targets) = BuildWorkload(data);

        // 1. Pooled Slayer mix (style + prayers off + consumables off) matches unpooled Find exactly.
        var mix = targets.Take(4).Select(t => new MixFight(t.Enemy, t.Area)).ToList();
        var slayerTargets = mix.ToDictionary(m => m.Enemy.Id, _ => (IReadOnlyList<string>)["MelvorBase:Kuren"], StringComparer.Ordinal);
        var slayerObj = new TrainingObjective([TrainingObjective.Slayer]);
        var pins = new Dictionary<string, string?>
        {
            [CombatOptimizer.PrayerPrefix + "0"] = null,
            [CombatOptimizer.PrayerPrefix + "1"] = null,
        };
        var nonConsSlots = tpl.Slots.Select(s => s.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal)
            ? s with { Pool = s.Pool.Where(id => !CombatOptimizer.IsConsumableToolbelt(data, id)).ToList() } : s).ToList();

        var unpooled = CombatOptimizer.Find(tpl with
        {
            Slots = nonConsSlots, Pinned = pins, Style = "MelvorBase:Magic",
            Objective = slayerObj, SlayerTargets = slayerTargets, Mix = mix, Simulate = false,
        });
        var sharedPool = PreparedOptimizerPool.Build(tpl);
        var sharedFight = PreparedFight.Build(data, mix[0].Enemy, mix[0].Area, mix);
        var pooled = CombatOptimizer.Find(sharedPool, sharedFight, new OptimizerSearchOptions(
            pins, tpl.Start, Style: "MelvorBase:Magic", SlayerTargets: slayerTargets,
            Objective: slayerObj, Simulate: false, ExcludeConsumableToolbelt: true, MaxParallelism: 1));
        Assert.True(unpooled.ScreenBest > 0);
        Assert.Equal(unpooled.ScreenBest, pooled.ScreenBest, 9);

        // 2. CombatTrainer with probe enabled (> Seeds + deep enemies) completes cleanly and returns ranked spots.
        var trained = CombatTrainer.Run(new TrainingInput(tpl, new TrainingObjective(["MelvorBase:Attack"]), targets, Simulate: 2, Top: 2));
        Assert.Equal(2, trained.Spots.Count);
        Assert.True(trained.Spots[0].XpPerHour >= trained.Spots[1].XpPerHour);
        Assert.True(trained.Skipped > 0);
    }
}
