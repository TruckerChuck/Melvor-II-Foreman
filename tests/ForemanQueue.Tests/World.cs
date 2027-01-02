using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.Inventories;
using GamesByMalcs.Melvor2.Components.ItemEquipping;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Components.Toolbelt;
using GamesByMalcs.Melvor2.Components.ToolbeltEquipping;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;

namespace ForemanQueue;

/// <summary>As in Skills.cs, which knows every skill of the game: here fights, and a skill that makes things.</summary>
internal abstract class SkillActions
{
    public virtual object? Find(Step step) => null;
    public abstract object? Current { get; }
    public abstract void Start(object target);
    public virtual bool IsOn(object target) => Equals(Current, target);
    public virtual bool Same(object a, object b) => Equals(a, b);
    public virtual bool Ready(object target, Step step) => true;
    public virtual bool Prepare(object target, Step step) => false;
    public virtual string? Short(object target, Step step) => null;
    public virtual void BaitOff(object target) { }
    public virtual void Finished(EventHandler<EventArgs> tell, bool on) { }
    public virtual bool Counts(EventArgs e) => true;
    public static SkillActions? For(ActionComponent c, GameEntity entity) => c switch { CombatActionComponent => new Fights((CombatEntity)entity), Maker m => new Making(m), _ => null };

    private sealed class Making(Maker m) : SkillActions
    {
        public override object? Find(Step step) => step.Row;
        public override object? Current => m.Makes;
        public override void Start(object target) { m.Makes = (string)target; m.TryStart(); }
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) m.Made += tell; else m.Made -= tell; }
    }
}

internal static class Entry { public const string Version = "test"; }

internal sealed class Maker : ActionComponent
{
    public string? Makes { get; set; }
    public event EventHandler<EventArgs>? Made;
    public void Make(Item item) { Inventory.Add(item, 10); Made?.Invoke(this, EventArgs.Empty); }
}

/// <summary>A few monsters, a master, a bank and a kitchen, going a tick at a time: every shot takes an arrow, every fifth kill a fish.</summary>
internal sealed class World
{
    public Game Game { get; } = new();
    public Runner Runner { get; } = new();
    public CombatEntity Combat { get; }
    public TrackableInventory Bank { get; } = new();
    public DataRegistry<Item> Items { get; } = new();
    /// <summary>What each kill was made in: monster, weapon and stance.</summary>
    public List<string> Kills { get; } = [];
    /// <summary>What a monster drops: that many of it, every so many kills.</summary>
    public Dictionary<string, (string Item, int Count, int Every)> Drops { get; } = [];
    private readonly Dictionary<string, int> _killed = [];
    /// <summary>The kitchen's toolbelt: a potion and two tools.</summary>
    public ToolbeltComponent Belt { get; } = new();
    public Dictionary<string, GameComponent> Kitchen { get; }
    public string Tools => string.Join(" ", Belt.All.Select(s => s.Equipped is { } e ? $"{e.Item.Id}{(s.Quantity > 1 ? s.Quantity : "")}" : "-"));
    private readonly Maker _maker;
    private readonly Dictionary<string, Enemy> _enemies = new[] { "Shell", "Cloth", "Wisp" }.ToDictionary(e => e, e => new Enemy { Id = e });
    private readonly SlayerMaster _ann = new() { Id = "Ann" };

    public World(params (string Enemy, int Length)[] tasks)
    {
        var slots = new DataRegistry<EquipmentSlot>();
        foreach (string s in new[] { "Weapon", "Ammo" }) slots.All[s] = new() { Id = s };
        foreach (string i in new[] { "Sword", "Mallet", "Bow", "Arrow", "Fish", "Pumpkin", "Gel", "Map", "Brew", "Tonic", "Knife", "Spoon" }) Items.All[i] = new() { Id = i };
        var stances = new DataRegistry<AttackStance>();
        foreach (string s in new[] { "Stab", "Crush", "Accurate" }) stances.All[s] = new() { Id = s };
        Game.Data.Registries[typeof(EquipmentSlot)] = slots;
        Game.Data.Registries[typeof(Item)] = Items;
        Game.Data.Registries[typeof(AttackStance)] = stances;
        var player = new GamesByMalcs.Melvor2.Components.Characters.PlayerComponent();
        var action = new CombatActionComponent(player) { Inventory = Bank };
        var gear = new EquipmentComponent();
        var food = new GamesByMalcs.Melvor2.Components.CombatFood.CombatFoodComponent { Inventory = Bank };
        Combat = new CombatEntity
        {
            Id = "Combat", Player = player, Action = action, Equipment = gear, Food = food, ItemEquipping = new ItemEquippingComponent(gear, Bank) { Inventory = Bank },
            Components = new(new Dictionary<string, GameComponent> { ["Action"] = action, ["Food"] = food }),
        };
        foreach (var s in slots.All.Values) Combat.Equipment.Slots[s] = new(s);
        foreach (var (weapon, stance) in new[] { ("Sword", "Stab"), ("Mallet", "Crush"), ("Bow", "Accurate") }) Combat.Equipment.Weapons[Items.All[weapon]] = new() { Id = weapon, Stances = [stance] };
        var meadow = new CombatArea { Id = "Meadow", Enemies = new(_enemies.Values.ToList()) };
        Combat.Areas.All[meadow] = new(meadow);
        Combat.SlayerTasks!.All[_ann] = new(_ann, meadow, new(tasks.Select(t => (_enemies[t.Enemy], t.Length))));
        _maker = new Maker { Inventory = Bank };
        Game.Entities.All["Combat"] = Combat;
        foreach (var (slot, fits) in new[] { ("Potion", "Potion"), ("Tool1", "Tool"), ("Tool2", "Tool") }) Belt.All.Add(new(new ToolbeltSlot { Id = slot, Fits = fits }));
        foreach (var (tool, kind) in new[] { ("Brew", "Potion"), ("Tonic", "Potion"), ("Knife", "Tool"), ("Spoon", "Tool") }) Belt.Kinds[Items.All[tool]] = kind;
        Kitchen = new() { ["Action"] = _maker, ["ToolbeltEquipping"] = new ToolbeltEquippingComponent(Belt, Bank) { Inventory = Bank } };
        Game.Entities.All["Cooking"] = new GameEntity { Id = "Cooking", Components = new(Kitchen) };
        Runner.PlayedOn = Environment.CurrentManagedThreadId;
        Runner.Bind(Game);
    }

    public void Have(string item, int n) => Bank.Add(Items.All[item], n);
    public int Count(string item) => Bank.GetQuantity(Items.All[item]) + Combat.Equipment.GetEquippedQuantity(Items.All[item]);
    public void Wear(string slot, string item, int n) { var s = Combat.Equipment.Slots.First(x => x.Key.Id == slot).Value; (s.Item, s.Quantity) = (Items.All[item], n); }
    public void Eat(string item) => Combat.Food.SelectedFood = new(Items.All[item]);

    public void Run(int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            Game.Tick();
            if (_maker.IsStarted) _maker.Make(Items.All[_maker.Makes!]);
            if (Combat.Action.IsStarted && Combat.Areas.SelectedEnemy is { } enemy) Hit(enemy);
        }
    }

    private void Hit(Enemy enemy)
    {
        var worn = Combat.Equipment.Slots.ToDictionary(s => s.Key.Id, s => s.Value);
        string weapon = worn["Weapon"].Item?.Id ?? "Fists";
        if (weapon == "Bow")
        {
            if (worn["Ammo"].Item is null) return;
            if (--worn["Ammo"].Quantity == 0) worn["Ammo"].Item = null;
        }
        var type = Combat.Equipment.CurrentWeapon.Weapon.Type;
        Kills.Add($"{enemy.Id}:{weapon}:{(type is null ? "" : Combat.Player.GetSelectedStance(type)?.Id)}");
        if (Combat.Food.SelectedFood is { } food && Kills.Count % 5 == 0)
        {
            if (Bank.GetQuantity(food.Item) > 0) { Bank.Add(food.Item, -1); Combat.Player.GlobalHealth.Current = 1000; }
            else Combat.Player.GlobalHealth.Current -= 150;
        }
        int killed = _killed[enemy.Id] = _killed.GetValueOrDefault(enemy.Id) + 1;
        if (Drops.TryGetValue(enemy.Id, out var drop) && killed % drop.Every == 0) Bank.Add(Items.All[drop.Item], drop.Count);
        Combat.Enemy.Kill(enemy);
        var ann = Combat.SlayerTasks!.All[_ann];
        if (!ReferenceEquals(ann.CurrentTask, enemy) || !ann.Count()) return;
        // The game goes on with the next task by itself.
        ann.StartInitialTask();
        if (ann.CurrentTask is { } next) Combat.Areas.SelectEnemy(ann.GetCurrentTaskArea(next)!, next); else Combat.Action.TryStop(true);
        Combat.SlayerTasks.Complete(_ann);
    }
}
