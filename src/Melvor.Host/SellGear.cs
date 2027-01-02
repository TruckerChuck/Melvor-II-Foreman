using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;

namespace Melvor.Host;

/// <summary>Whether one piece of gear does all that another does, from the game's own numbers: for what Sell or keep calls done with.</summary>
internal static class SellGear
{
    /// <summary>
    /// True when high goes in the same places as low, does everything it does and nothing worse. Something you wear that is also a tool, or the other way
    /// round, is compared as both: a mask that's better on a toolbelt is no better hat.
    /// </summary>
    internal static bool Covers(GameObject high, GameObject low)
    {
        var (worn, tool) = (Cap(low, "Equipment"), Cap(low, "Toolbelt"));
        return (worn is not null || tool is not null)
            && (worn is not { } x || (Cap(high, "Equipment") is { } y && Worn(high, low, y, x)))
            && (tool is not { } p || (Cap(high, "Toolbelt") is { } q && Tool(q, p)));
    }

    /// <summary>The sets it is a part of: each of their pieces counts toward their bonus.</summary>
    internal static IEnumerable<string> Sets(GameData data, string item) =>
        data.OfType("EquipmentSetBonus").Where(s => s.Json.TryGetProperty("Items", out var all) && all.ValueKind == JsonValueKind.Array
            && all.EnumerateArray().Any(i => i.ValueKind == JsonValueKind.String && i.GetString() == item)).Select(s => s.Id);

    private static bool Worn(GameObject high, GameObject low, JsonElement y, JsonElement x)
    {
        if (new[] { "Type", "OccupiesSlots", "AmmoType" }.Any(k => Raw(x, k) != Raw(y, k)) || Raw(x, "Bonuses") != "" || Raw(x, "Attacks") != "") return false;
        if ((Cap(low, "Weapon")?.GetRawText() ?? "") != (Cap(high, "Weapon")?.GetRawText() ?? "")) return false;
        var (s, t) = (Stats(x), Stats(y));
        return s.Keys.Union(t.Keys).All(k => t.GetValueOrDefault(k) >= s.GetValueOrDefault(k));
    }

    private static bool Tool(JsonElement q, JsonElement p)
    {
        if (Raw(p, "FitsInSlot") != Raw(q, "FitsInSlot")) return false;
        var (s, t) = (Bonuses(p), Bonuses(q));
        return s is not null && t is not null && s.All(k => t.TryGetValue(k.Key, out double n) && Math.Sign(n) == Math.Sign(k.Value) && Math.Abs(n) >= Math.Abs(k.Value));
    }

    private static JsonElement? Cap(GameObject i, string name) =>
        i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:" + name, out var t) && t.ValueKind == JsonValueKind.Object ? t : null;

    private static string Raw(JsonElement o, string key) => o.TryGetProperty(key, out var x) && x.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)
        && !(x.ValueKind == JsonValueKind.Array && x.GetArrayLength() == 0) ? x.GetRawText() : "";

    private static Dictionary<string, double> Stats(JsonElement eq)
    {
        var all = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!eq.TryGetProperty("Stats", out var s) || s.ValueKind != JsonValueKind.Object) return all;
        if (s.TryGetProperty("Stats", out var own) && own.ValueKind == JsonValueKind.Array)
            foreach (var x in own.EnumerateArray())
                if (ActionCtx.Str(x, "Stat") is { } stat) all[stat] = (stat == "MelvorBase:AttackInterval" ? -1 : 1) * ActionCtx.Num(x, "Value");
        foreach (var p in s.EnumerateObject().Where(p => p.Name != "Stats"))
            if (p.Value.ValueKind == JsonValueKind.Number) all[p.Name] = p.Value.GetDouble();
            else if (p.Value.ValueKind == JsonValueKind.Array)
                foreach (var x in p.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
                    all[p.Name + string.Concat(x.EnumerateObject().Where(k => k.Value.ValueKind == JsonValueKind.String).Select(k => k.Value.GetString()))] = ActionCtx.Num(x, "Value");
        return all;
    }

    /// <summary>A toolbelt item's bonuses: what each changes and for what, and by how much.</summary>
    private static Dictionary<string, double>? Bonuses(JsonElement tb)
    {
        var all = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!tb.TryGetProperty("Bonuses", out var b) || b.ValueKind != JsonValueKind.Object) return null;
        foreach (var group in b.EnumerateObject().Where(g => g.Value.ValueKind == JsonValueKind.Array))
            foreach (var x in group.Value.EnumerateArray())
            {
                string key = group.Name + string.Concat(x.EnumerateObject().Where(k => k.Name != "Value").Select(k => k.Name + k.Value.GetRawText()));
                all[key] = all.GetValueOrDefault(key) + ActionCtx.Num(x, "Value");
            }
        return all;
    }
}
