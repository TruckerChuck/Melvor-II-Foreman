using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Host;

internal static class RecipeRequirements
{
    /// <summary>
    /// A recipe's Requirements and DisplayRequirements other than skill levels, checked against the save (the
    /// level is checked by the calculator at the level it computes for). Unknown kinds count as met; no save: all met.
    /// </summary>
    public static Func<GameObject, bool> OtherThanLevel(PlayerState? state) => o =>
    {
        if (state is null) return true;
        foreach (var key in new[] { "Requirements", "DisplayRequirements" })
            if (o.Json.TryGetProperty(key, out var reqs) && reqs.ValueKind == JsonValueKind.Array)
                foreach (var r in reqs.EnumerateArray())
                    if (!(r.TryGetProperty("Type", out var t) && t.GetString() == "MelvorBase:Level") && state.Check(r) == false)
                        return false;
        return true;
    };

    /// <summary>
    /// What a recipe waits for besides its own skill's level: so many of an item made with the same skill ("Cooking Potion P1-A
    /// ×700" for its P2). Null: nothing, or something that can't simply be made.
    /// </summary>
    public static (string Item, double Count)? MadeFirst(GameObject recipe, string entity, PlayerState state)
    {
        if (!recipe.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array) return null;
        if (recipe.Json.TryGetProperty("DisplayRequirements", out var shown) && shown.ValueKind == JsonValueKind.Array && state.AllMet(shown) == false) return null;
        (string, double)? found = null;
        foreach (var r in reqs.EnumerateArray())
        {
            if (state.Check(r) != false || !r.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object) continue;
            if (ActionCtx.Str(r, "Type") == "MelvorBase:Level" && d.TryGetProperty("Component", out var of) && ActionCtx.Str(of, "Entity") == entity) continue;
            if (found is not null || ActionCtx.Str(r, "Type") != "MelvorBase:ItemStatistic" || ActionCtx.Str(d, "Statistic") != entity + "ItemGained"
                || ActionCtx.Str(d, "Item") is not { } item || state.Progress(r) is not { } progress) return null;
            found = (item, progress.Target - progress.Current);
        }
        return found;
    }
}
