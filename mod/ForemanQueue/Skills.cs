// How each skill's action is found, started and recognised.
// Adapted from "Melvor Idle 2: Unofficial Action Queue" by andreg1 (MIT License, see LICENSE-andreg1.txt in this folder).
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2.Components;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.CraftingAction;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Cooking;
using GamesByMalcs.Melvor2.Entities.Fishing;
using GamesByMalcs.Melvor2.Entities.Hunting;
using GamesByMalcs.Melvor2.Entities.Mining;
using GamesByMalcs.Melvor2.Entities.Thieving;
using GamesByMalcs.Melvor2.Entities.Woodcutting;

namespace ForemanQueue;

/// <summary>A skill's actions: Find one by its data id, Current: the one being done, Start: do what clicking it does.</summary>
internal abstract class SkillActions
{
    public virtual object? Find(Step step) => Find(step.Row);
    protected virtual object? Find(string row) => null;
    public abstract object? Current { get; }
    public abstract void Start(object target);
    public virtual bool IsOn(object target) => ReferenceEquals(Current, target);
    public virtual bool Same(object a, object b) => ReferenceEquals(a, b);
    /// <summary>Whether what it uses (bait, a trap) is picked the way a step wants it.</summary>
    public virtual bool Ready(object target, Step step) => true;
    /// <summary>Picks it, like a click on its switches would. True: it turned the bait on.</summary>
    public virtual bool Prepare(object target, Step step) => false;
    /// <summary>What a step can't go on without and there is none of: the game would, but it wouldn't count.</summary>
    public virtual string? Short(object target, Step step) => null;
    public virtual void BaitOff(object target) { }
    /// <summary>
    /// Hears about each one that is finished (or no more). Not the game's ActionPerformed: that comes for every step of a craft, every try
    /// at an animal, and for each obstacle of a course but never for a lap.
    /// </summary>
    public virtual void Finished(EventHandler<EventArgs> tell, bool on) { }
    /// <summary>Whether that one counts: a rock that only took a hit doesn't, nor a brew that failed.</summary>
    public virtual bool Counts(EventArgs e) => true;

    public static SkillActions? For(ActionComponent c, GameEntity entity) => c switch
    {
        CombatActionComponent => entity is CombatEntity combat ? new Fights(combat) : null,
        WoodcuttingActionComponent w => new Woodcutting(w),
        MiningActionComponent m => new Mining(m),
        FishingActionComponent f => new Fishing(f),
        ThievingActionComponent t => new Thieving(t),
        AgilityActionComponent a => new Agility(a),
        HuntingActionComponent h => new Hunting(h),
        AstrologyActionComponent s => new Astrology(s),
        _ => Crafting.Base(c.GetType()) is not null ? new Crafting(c) : null,
    };

    private sealed class Woodcutting(WoodcuttingActionComponent c) : SkillActions
    {
        protected override object? Find(string row) => c.Trees.Values.FirstOrDefault(t => t.Recipe.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.TreeCut += tell.Invoke; else c.TreeCut -= tell.Invoke; }
        public override object? Current => c.CuttingTree;
        public override void Start(object t) => c.SelectTree((WoodcuttingTree)t);
    }

    private sealed class Mining(MiningActionComponent c) : SkillActions
    {
        protected override object? Find(string row) => c.Rocks.Values.FirstOrDefault(r => r.Recipe.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.RockMined += tell.Invoke; else c.RockMined -= tell.Invoke; }
        public override bool Counts(EventArgs e) => e is RockMinedEventArgs { WasBroken: true };
        public override object? Current => c.CurrentRock;
        public override void Start(object t) => c.SelectRock((MiningRock)t);
    }

    private sealed class Fishing(FishingActionComponent c) : SkillActions
    {
        protected override object? Find(string row) => c.Recipes.Values.FirstOrDefault(r => r.Recipe.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.RecipeFished += tell.Invoke; else c.RecipeFished -= tell.Invoke; }
        public override object? Current => c.CurrentRecipe;
        public override void Start(object t)
        {
            var recipe = (ActiveFishingRecipe)t;
            c.SetCurrentLocation(recipe.ActiveLocation);
            c.SelectRecipe(recipe);
        }
    }

    private sealed class Thieving(ThievingActionComponent c) : SkillActions
    {
        protected override object? Find(string row) => c.ActiveRecipes.Values.FirstOrDefault(r => r.Recipe.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.ThievingActionComplete += tell.Invoke; else c.ThievingActionComplete -= tell.Invoke; }
        public override object? Current => c.CurrentRecipe;
        public override void Start(object t) => c.TryStartActiveRecipe((ActiveThievingRecipe)t);
    }

    /// <summary>Rows are "course/path" in the calculators; a course alone is its first path.</summary>
    private sealed class Agility(AgilityActionComponent c) : SkillActions
    {
        protected override object? Find(string row)
        {
            int cut = row.IndexOf('/');
            string course = cut < 0 ? row : row[..cut], path = cut < 0 ? "" : row[(cut + 1)..];
            return c.Courses.Values.FirstOrDefault(x => x.Course.Id == course)?.ActivePaths.Values.FirstOrDefault(p => path == "" || p.Path.Id == path || p.Path.LocalId == path);
        }
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.CourseCompleted += tell.Invoke; else c.CourseCompleted -= tell.Invoke; }
        public override object? Current => c.CurrentPath;
        public override void Start(object t)
        {
            var path = (ActiveAgilityCoursePath)t;
            path.Course.SelectPath(path);
            c.SelectCourse(path.Course);
        }
    }

    private sealed class Hunting(HuntingActionComponent c) : SkillActions
    {
        protected override object? Find(string row) => c.Animals.Values.FirstOrDefault(a => a.Animal.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.AnimalTrapped += tell.Invoke; else c.AnimalTrapped -= tell.Invoke; }
        public override object? Current => c.CurrentAnimal;
        public override void Start(object t)
        {
            var animal = (ActiveHuntingAnimal)t;
            c.SelectLocation(animal.Location);
            c.SelectAnimal(animal);
            c.StartTracking();
        }
        private double Have(Item item) => c is IInventoryWalletComponent w ? w.Inventory.GetQuantity(item) : 0;
        public override bool Ready(object t, Step s)
        {
            var animal = (ActiveHuntingAnimal)t;
            return (!s.Bait || animal.UseBait) && (s.Trap is null ? animal.TraplessEnabled || !animal.Animal.EnableTrapless
                : !animal.TraplessEnabled && animal.SelectedTrap?.Id == s.Trap);
        }
        public override bool Prepare(object t, Step s)
        {
            var animal = (ActiveHuntingAnimal)t;
            // The game itself says no to trapless where it isn't unlocked.
            if (s.Trap is null) { if (!animal.TraplessEnabled) animal.EnableTrapless(); }
            else
            {
                if (animal.TraplessEnabled) animal.DisableTrapless();
                if (animal.SelectedTrap?.Id != s.Trap && animal.CompatibleTraps.FirstOrDefault(i => i.Id == s.Trap) is { } trap && Have(trap) > 0) animal.SelectTrap(trap);
            }
            if (!s.Bait || animal.UseBait) return false;
            animal.ToggleBaitUsage(true);
            return animal.UseBait;
        }
        /// <summary>Out of bait, the game hunts on without, and "with bait" doesn't count that.</summary>
        public override string? Short(object t, Step s) => s.Bait && ((ActiveHuntingAnimal)t).Animal.PreferredBait is { } bait && Have(bait) < 1 ? $"ran out of {bait.DisplayName}" : null;
        public override void BaitOff(object t) { if (((ActiveHuntingAnimal)t).UseBait) ((ActiveHuntingAnimal)t).ToggleBaitUsage(false); }
    }

    private sealed class Astrology(AstrologyActionComponent c) : SkillActions
    {
        protected override object? Find(string row) => c.ActiveConstellations.Values.FirstOrDefault(x => x.Constellation.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on) { if (on) c.ConstellationStudied += tell.Invoke; else c.ConstellationStudied -= tell.Invoke; }
        public override object? Current => c.StudiedConstellation;
        public override void Start(object t) => c.StudyConstellation((ActiveAstrologyConstellation)t);
    }

    /// <summary>Everything with recipes (the artisan skills, Cooking, Firemaking, Herblore): their types differ, so by name.</summary>
    private sealed class Crafting(ActionComponent c) : SkillActions
    {
        private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;
        private readonly Type type = c.GetType();

        public static Type? Base(Type? t)
        {
            for (; t is not null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(CraftingActionComponent<,>)) return t;
            return null;
        }

        protected override object? Find(string row) =>
            (type.GetProperty("ActiveRecipes", Public)?.GetValue(c) as IDictionary)?.Values.OfType<IActiveCraftingRecipe>().FirstOrDefault(r => r.Recipe.Id == row);
        public override void Finished(EventHandler<EventArgs> tell, bool on)
        {
            // The skills are types of their own, each with its own kind of event.
            var made = type.GetEvent("RecipeCreated", Public)!;
            var handler = Delegate.CreateDelegate(made.EventHandlerType!, tell.Target, tell.Method);
            if (on) made.AddEventHandler(c, handler); else made.RemoveEventHandler(c, handler);
        }
        private PropertyInfo? _success;
        /// <summary>Burnt food is still a cook, for the guild's tasks and for Foreman.</summary>
        public override bool Counts(EventArgs e) => c is CookingActionComponent || (_success ??= e.GetType().GetProperty("IsSuccess", Public))?.GetValue(e) is not false;
        public override object? Current => type.GetProperty("CreatingRecipe", Public)?.GetValue(c);
        public override void Start(object t)
        {
            type.GetMethods(Public).First(m => m.Name == "SelectRecipe" && m.GetParameters().Length == 1).Invoke(c, [t]);
            type.GetMethod("StartCreating", Public, Type.EmptyTypes)!.Invoke(c, null);
        }
    }
}
