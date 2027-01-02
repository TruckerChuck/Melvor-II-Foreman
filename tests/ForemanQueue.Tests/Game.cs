// A stand-in for the game: only the names the queue uses (as listed in the built ForemanQueue.dll), doing just enough to run a list of steps.
#pragma warning disable CS0067, CA1822
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using GamesByMalcs.Melvor2.Components;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.Characters;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatFood;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.Inventories;
using GamesByMalcs.Melvor2.Components.ItemEquipping;
using GamesByMalcs.Melvor2.Components.MagicSpells;
using GamesByMalcs.Melvor2.Components.SlayerTasks;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Localization;

namespace Godot { public class Texture2D; }

namespace GamesByMalcs.Melvor2.Core
{
    public class ValueChangedEventArgs<T> : EventArgs;
    public static class Constants { public const string GameVersion = "test"; public const double TickInterval = 1000; }
}

namespace GamesByMalcs.Melvor2.Localization
{
    public class LocalizedString(string text) { public override string ToString() => text; }
}

namespace GamesByMalcs.Melvor2.Conditions { public class ConditionGroup { public bool AreMet { get; set; } = true; } }

namespace GamesByMalcs.Melvor2.Data
{
    public class DataNamespace;
    public class NamespacedObject { public string Id { get; init; } = ""; }
    public interface IReadOnlyDataRegistry<T> { bool TryGetObjectById(string id, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T found); }
    public class DataRegistry<T> : IReadOnlyDataRegistry<T>
    {
        public Dictionary<string, T> All { get; } = [];
        public IEnumerable<T> GetAllObjects() => All.Values;
        public bool TryGetObjectById(string id, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T found) => All.TryGetValue(id, out found);
    }
    public class DataManager
    {
        public Dictionary<Type, object> Registries { get; } = [];
        public IReadOnlyDataRegistry<T> GetDataRegistryOutput<T>() => (IReadOnlyDataRegistry<T>)Registries[typeof(T)];
    }
}

namespace GamesByMalcs.Melvor2.Data.Items { public class Item : NamespacedObject; }

namespace GamesByMalcs.Melvor2.Entities
{
    public interface ITickingEntity { void Tick(); }
    public class GameEntity : NamespacedObject { public ReadOnlyDictionary<string, GameComponent> Components { get; init; } = new(new Dictionary<string, GameComponent>()); }
    public interface ILeveledEntity<out T> { T Experience { get; } }
}
namespace GamesByMalcs.Melvor2.Entities.Views { public class BaseActiveEntityView; }

namespace GamesByMalcs.Melvor2.Entities.Agility { public class AgilityActionComponent : ActionComponent { public event EventHandler<PlayerDiedEventArgs>? Died; } }
namespace GamesByMalcs.Melvor2.Entities.Thieving { public class ThievingActionComponent : ActionComponent { public event EventHandler<PlayerDiedEventArgs>? Died; } }

namespace GamesByMalcs.Melvor2.Components
{
    public class GameComponent;
}

namespace GamesByMalcs.Melvor2.Components.Actions
{
    public class ActionComponent : GameComponent, IInventoryWalletComponent
    {
        public TrackableInventory Inventory { get; init; } = new();
        public bool IsStarted { get; set; }
        public Func<bool>? Can { get; set; }
        public bool TryStart() => IsStarted = Can?.Invoke() != false;
        public bool TryStop(bool force) { IsStarted = false; return true; }
    }
    public interface IInventoryWalletComponent { TrackableInventory Inventory { get; } }
    public class ActiveActionManager(Func<bool> any) { public bool HasActiveAction => any(); }
}

namespace GamesByMalcs.Melvor2.Components.Inventories
{
    public interface IInventory { int GetQuantity(Item item); }
    public class TrackableInventory : IInventory
    {
        public Dictionary<Item, int> All { get; } = [];
        public int GetQuantity(Item item) => All.GetValueOrDefault(item);
        public void Add(Item item, int n) { if ((All[item] = GetQuantity(item) + n) == 0) All.Remove(item); }
    }
}

namespace GamesByMalcs.Melvor2.Components.Experience
{
    public interface IExperienceTable { double GetXpForLevel(int level); }
    public class ExperienceComponent : GameComponent { public double Xp { get; set; } public int Level => (int)(Xp / 100) + 1; public IExperienceTable Table { get; } = new Plain(); private sealed class Plain : IExperienceTable { public double GetXpForLevel(int level) => (level - 1) * 100; } }
}

namespace GamesByMalcs.Melvor2.Components.MasteryGuild
{
    public class MasteryGuildTask : NamespacedObject;
    public class Goal { public double ProgressPercent => 0; }
    public class ActiveMasteryGuildTask { public MasteryGuildTask Task { get; init; } = new(); public bool IsComplete => false; public Goal? ActiveGoal => null; public Goal? ConditionGoal => null; }
    public class MasteryGuildComponent : GameComponent { public IReadOnlyDictionary<MasteryGuildTask, ActiveMasteryGuildTask> ActiveTasks { get; } = new Dictionary<MasteryGuildTask, ActiveMasteryGuildTask>(); }
}

namespace GamesByMalcs.Melvor2.Components.Characters
{
    public interface ICharacterHealth { int Current { get; } int Max { get; } }
    public class CharacterHealth : ICharacterHealth { public int Current { get; set; } = 1000; public int Max => 1000; }
    public class PlayerComponent : GameComponent
    {
        public CharacterHealth GlobalHealth { get; } = new();
        public Dictionary<WeaponType, AttackStance> Stances { get; } = [];
        public void SetSelectedStance(WeaponType type, AttackStance stance) { if (type.Stances.Contains(stance.Id)) Stances[type] = stance; }
        public AttackStance? GetSelectedStance(WeaponType type) => Stances.GetValueOrDefault(type);
    }
    public class EnemyKilledEventArgs(Enemy enemy) : EnemyEventArgs(enemy);
    public class EnemyComponent : GameComponent { public event EventHandler<EnemyKilledEventArgs>? Killed; public void Kill(Enemy e) => Killed?.Invoke(this, new(e)); }
}

namespace GamesByMalcs.Melvor2.Components.CombatFood
{
    public class FoodItem(Item item) { public Item Item => item; }
    public class FoodComponent : GameComponent { public FoodItem? SelectedFood { get; set; } public TrackableInventory Inventory { get; init; } = new(); }
    public class CombatFoodComponent : FoodComponent;
}

namespace GamesByMalcs.Melvor2.Components.Equipment
{
    public class EquipmentSlot : NamespacedObject;
    public class WeaponType : NamespacedObject { public string[] Stances { get; init; } = []; }
    public class WeaponCapability { public WeaponType? Type { get; init; } }
    public class EquipmentItem(Item item) { public Item Item => item; }
    public interface IActiveEquipmentSlot { EquipmentSlot Slot { get; } EquipmentItem? Equipped { get; } bool IsEmpty { get; } bool IsOccupied { get; } }
    public class Slot(EquipmentSlot slot) : IActiveEquipmentSlot
    {
        EquipmentSlot IActiveEquipmentSlot.Slot => slot;
        public Item? Item { get; set; }
        public int Quantity { get; set; }
        public EquipmentItem? Equipped => Item is null ? null : new(Item);
        public bool IsEmpty => Item is null;
        public bool IsOccupied => false;
    }
    public class EquipmentComponent : GameComponent
    {
        public Dictionary<EquipmentSlot, Slot> Slots { get; } = [];
        public Dictionary<Item, WeaponType> Weapons { get; } = [];
        public IEnumerable<Item> EquippedItems => Slots.Values.Select(s => s.Item).OfType<Item>();
        public int GetEquippedQuantity(Item item) => Slots.Values.Where(s => s.Item == item).Sum(s => s.Quantity);
        public bool TryGetActiveSlot(EquipmentSlot slot, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out IActiveEquipmentSlot active) { bool there = Slots.TryGetValue(slot, out var s); active = s; return there; }
        public EquippedWeapon CurrentWeapon => new() { Weapon = new() { Type = EquippedItems.Select(i => Weapons.GetValueOrDefault(i)).FirstOrDefault(t => t is not null) } };
        public class EquippedWeapon { public WeaponCapability Weapon { get; init; } = new(); }
    }
}

namespace GamesByMalcs.Melvor2.Components.ItemEquipping
{
    public class BaseEquippingComponent : GameComponent { public IInventory Inventory { get; init; } = null!; }
    public class ItemEquippingComponent(EquipmentComponent gear, TrackableInventory bank) : BaseEquippingComponent
    {
        public int Changes { get; private set; }
        public void UnequipSlot(EquipmentSlot slot) { var s = gear.Slots[slot]; if (s.Item is null) return; bank.Add(s.Item, s.Quantity); (s.Item, s.Quantity) = (null, 0); Changes++; }
        public void EquipItem(Item item, int n, EquipmentSlot slot) { UnequipSlot(slot); bank.Add(item, -n); (gear.Slots[slot].Item, gear.Slots[slot].Quantity) = (item, n); Changes++; }
    }
}

// The toolbelt: these names aren't in the queue's DLL, which looks them up. They are the ones two other mods for this game use.
namespace GamesByMalcs.Melvor2.Components.Toolbelt
{
    public class ToolbeltSlot : NamespacedObject { public string Fits { get; init; } = ""; public ConditionGroup UnlockRequirements { get; } = new(); }
    public class ToolbeltItem(Item item) { public Item Item => item; }
    public interface IActiveToolbeltSlot { ToolbeltSlot Slot { get; } ToolbeltItem? Equipped { get; } int Quantity { get; } }
    public class ActiveToolbeltSlot(ToolbeltSlot slot) : IActiveToolbeltSlot { ToolbeltSlot IActiveToolbeltSlot.Slot => slot; public ToolbeltSlot Of => slot; public ToolbeltItem? Equipped { get; set; } public int Quantity { get; set; } }
    public class ToolbeltComponent : GameComponent
    {
        public List<ActiveToolbeltSlot> All { get; } = [];
        public Dictionary<Item, string> Kinds { get; } = [];
        public List<IActiveToolbeltSlot> GetAvailableSlotsForItem(Item item) => [.. All.Where(s => s.Of.Fits == Kinds.GetValueOrDefault(item))];
    }
}
namespace GamesByMalcs.Melvor2.Components.ToolbeltEquipping
{
    using GamesByMalcs.Melvor2.Components.Toolbelt;
    public class ToolbeltEquippingComponent(ToolbeltComponent belt, TrackableInventory bank) : BaseEquippingComponent
    {
        public ToolbeltComponent Toolbelt => belt;
        public void EquipItem(Item item, int n, ToolbeltSlot slot)
        {
            var s = belt.All.Single(x => x.Of == slot);
            if (!slot.UnlockRequirements.AreMet) return;
            if (s.Equipped is { } old && old.Item != item) { bank.Add(old.Item, s.Quantity); s.Quantity = 0; }
            bank.Add(item, -n);
            (s.Equipped, s.Quantity) = (new(item), s.Quantity + n);
        }
    }
}

namespace GamesByMalcs.Melvor2.Components.MagicSpells
{
    public class MagicSpell : NamespacedObject;
    public class ActiveMagicSpell { public bool IsSelected => false; }
    public class MagicSpellsComponent : GameComponent { public IReadOnlyDictionary<MagicSpell, ActiveMagicSpell> ActiveSpells { get; } = new Dictionary<MagicSpell, ActiveMagicSpell>(); public void SelectSpell(MagicSpell spell) { } }
}

namespace GamesByMalcs.Melvor2.Components.CombatAreas
{
    public class BaseCombatArea : NamespacedObject { public ConditionGroup? UnlockRequirements { get; init; } }
    public class CombatArea : BaseCombatArea { public ReadOnlyCollection<Enemy> Enemies { get; init; } = new([]); }
    public class Dungeon : BaseCombatArea;
    public class ActiveCombatArea(BaseCombatArea area) { public BaseCombatArea Area => area; }
    public class DungeonEventArgs(Dungeon d) : EventArgs { public Dungeon Dungeon => d; }
    public class CombatAreasComponent : GameComponent
    {
        public Dictionary<BaseCombatArea, ActiveCombatArea> All { get; } = [];
        public IReadOnlyDictionary<BaseCombatArea, ActiveCombatArea> ActiveAreas => All;
        public ActiveCombatArea? CurrentArea { get; private set; }
        public Enemy? SelectedEnemy { get; private set; }
        public int CurrentProgress => 0;
        public int MaxProgress => 0;
        public event EventHandler<DungeonEventArgs>? DungeonCompleted;
        public void SelectDungeon(Dungeon d) => CurrentArea = All[d];
        public void SelectEnemy(CombatArea a, Enemy e) => (CurrentArea, SelectedEnemy) = (All[a], e);
    }
}

namespace GamesByMalcs.Melvor2.Components.SlayerTasks
{
    public class SlayerMaster : NamespacedObject { public ConditionGroup? UnlockRequirements { get; init; } }
    public class TaskCompletedEventArgs(SlayerMaster m) : EventArgs { public SlayerMaster Master => m; }
    public class ActiveSlayerMaster(SlayerMaster master, CombatArea area, Queue<(Enemy, int)> tasks)
    {
        public SlayerMaster Data => master;
        public Enemy? CurrentTask { get; private set; }
        public int TaskProgress { get; private set; }
        public int TaskLength { get; private set; }
        public CombatArea? GetCurrentTaskArea(Enemy e) => area.Enemies.Contains(e) ? area : null;
        public void StartInitialTask() { (CurrentTask, TaskLength) = tasks.TryDequeue(out var t) ? (t.Item1, t.Item2) : (null, 0); TaskProgress = 0; }
        /// <summary>True: that was the last one of the task.</summary>
        public bool Count() { if (++TaskProgress < TaskLength) return false; CurrentTask = null; return true; }
    }
    public class SlayerTasksComponent : GameComponent
    {
        public Dictionary<SlayerMaster, ActiveSlayerMaster> All { get; } = [];
        public IReadOnlyDictionary<SlayerMaster, ActiveSlayerMaster> ActiveMasters => All;
        public event EventHandler<TaskCompletedEventArgs>? TaskCompleted;
        public void Complete(SlayerMaster m) => TaskCompleted?.Invoke(this, new(m));
    }
}

namespace GamesByMalcs.Melvor2.Entities.Combat
{
    public class AttackStance : NamespacedObject { public LocalizedString DisplayName => new(Id); }
    public class Enemy : NamespacedObject { public ConditionGroup? Requirements { get; init; } }
    public class EnemyEventArgs(Enemy enemy) : EventArgs { public Enemy Enemy => enemy; }
    public class PlayerDiedEventArgs : EventArgs;
    public class CombatActionComponent(PlayerComponent player) : ActionComponent { public PlayerComponent Player => player; public event EventHandler<PlayerDiedEventArgs>? PlayerDied; public void Die() => PlayerDied?.Invoke(this, new()); }
    public class CombatEntity : GameEntity
    {
        public CombatAreasComponent Areas { get; } = new();
        public SlayerTasksComponent? SlayerTasks { get; } = new();
        public EquipmentComponent Equipment { get; init; } = new();
        public PlayerComponent Player { get; init; } = new();
        public EnemyComponent Enemy { get; } = new();
        public MagicSpellsComponent MagicSpells { get; } = new();
        public CombatFoodComponent Food { get; init; } = null!;
        public ItemEquippingComponent ItemEquipping { get; init; } = null!;
        public CombatActionComponent Action { get; init; } = null!;
    }
}

namespace GamesByMalcs.Melvor2
{
    public class Game
    {
        private List<ITickingEntity> TickingEntities { get; set; } = [];
        public DataRegistry<GameEntity> Entities { get; } = new();
        public DataManager Data { get; } = new();
        public string CharacterName { get; set; } = "Test";
        public DateTime LoadedSaveTimestamp { get; set; } = DateTime.UtcNow;
        public ActiveActionManager ActionManager { get; }
        public Game() => ActionManager = new(() => Entities.GetAllObjects().SelectMany(e => e.Components.Values).OfType<ActionComponent>().Any(a => a.IsStarted));
        public void Tick() { foreach (var t in TickingEntities) t.Tick(); }
    }
}

namespace GamesByMalcs.Melvor2.Saves { public static class SaveManager { public static Guid ActiveSaveId { get; set; } } }
