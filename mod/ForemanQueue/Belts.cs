// A skill's toolbelt: its tools and potions on, before a step.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;

namespace ForemanQueue;

/// <summary>
/// Puts tools into their slots from the bank, as a click on them would: what was there goes back to the bank, and the game itself says no to what you
/// can't use yet. The game's names for it are looked up while it runs, so in a game version that calls them something else the toolbelt is left as it
/// is, and the queue goes on.
/// </summary>
internal static class Belts
{
    private const string Equipper = "ToolbeltEquippingComponent";

    /// <summary>Null when everything is on, else what isn't, in words.</summary>
    public static string? Put(GameEntity skill, ActionComponent action, IReadOnlyList<Worn> tools, IReadOnlyDataRegistry<Item> items)
    {
        if (tools.Count == 0) return null;
        try
        {
            if (skill.Components.Values.FirstOrDefault(c => Named(c.GetType(), Equipper)) is not { } equipper || Get(equipper, "Toolbelt") is not { } belt || action is not IInventoryWalletComponent bank)
                return "This game version has another toolbelt, so your tools stay as they are.";
            var not = tools.Where(t => t.Id is not null && !PutOne(equipper, belt, bank, t, items)).Select(t => t.Name).ToList();
            return not.Count == 0 ? null : $"{string.Join(", ", not)} didn't go on.";
        }
        catch (Exception e)
        {
            Log.Write($"toolbelt: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}");
            return "Your tools couldn't be changed.";
        }
    }

    private static bool PutOne(object equipper, object belt, IInventoryWalletComponent bank, Worn tool, IReadOnlyDataRegistry<Item> items)
    {
        if (!items.TryGetObjectById(tool.Id!, out var item)) return false;
        var slots = (Method(belt, "GetAvailableSlotsForItem", item)?.Invoke(belt, [item]) as IEnumerable)?.Cast<object>().Where(Open).ToList() ?? [];
        bool On(object slot) => ReferenceEquals(Get(Get(slot, "Equipped"), "Item"), item);
        int have = bank.Inventory.GetQuantity(item);
        // The one there is can be on already, also in another slot of the same kind.
        if (have <= 0 || (!tool.Stack && slots.Any(On))) return tool.Stack || slots.Any(On); // Potions get used up: that's what they are for.
        if ((slots.FirstOrDefault(On) ?? slots.FirstOrDefault(s => Get(Get(s, "Slot"), "Id") as string == tool.Slot) ?? slots.FirstOrDefault(s => Get(s, "Equipped") is null) ?? slots.FirstOrDefault()) is not { } to) return false;
        var slot = Get(to, "Slot")!;
        int many = tool.Stack ? have : 1;
        if (Method(equipper, "EquipItem", item, many, slot) is not { } equip) return false;
        equip.Invoke(equipper, [item, many, slot]);
        return On(to);
    }

    private static bool Open(object slot) => Get(Get(Get(slot, "Slot"), "UnlockRequirements"), "AreMet") is not false;

    private static bool Named(Type? type, string name)
    {
        for (; type is not null; type = type.BaseType) if (type.Name == name) return true;
        return false;
    }

    private static object? Get(object? of, string name)
    {
        if (of is null) return null;
        var type = of.GetType();
        return (type.GetProperties().FirstOrDefault(p => p.Name == name && p.GetIndexParameters().Length == 0)
            ?? type.GetInterfaces().SelectMany(i => i.GetProperties()).FirstOrDefault(p => p.Name == name && p.GetIndexParameters().Length == 0))?.GetValue(of);
    }

    private static MethodInfo? Method(object of, string name, params object[] with) => of.GetType().GetMethods().FirstOrDefault(m => m.Name == name && !m.IsGenericMethodDefinition
        && m.GetParameters() is var p && p.Length == with.Length && p.Zip(with).All(x => x.First.ParameterType.IsInstanceOfType(x.Second)));
}
