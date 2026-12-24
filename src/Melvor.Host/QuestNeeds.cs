using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// What a quest step wants with an item. Kind: give (hand it in), get (gather or make it during the step), make (craft it),
/// use (it goes into For, which the step has you make), part (it goes into For, which you hand in), plant.
/// </summary>
internal sealed record QuestNeed(string Quest, string Name, string Step, string Item, double Quantity, string Kind, string? For = null);

/// <summary>A quest that wants an item, for the item's page. Text: "Hand in 25", "Goes into Abyssal Bar: 1"; Done: behind you.</summary>
public sealed record ItemQuestDto(ObjectRefDto Quest, string Text, bool Done);

/// <summary>Every item the quests want, also through the recipes only a quest opens. Worked out once from the game data.</summary>
internal sealed class QuestNeeds
{
    private static readonly Dictionary<string, string> RecipeOf = new(StringComparer.Ordinal)
    {
        ["ArtisanCreateRecipe"] = "ArtisanRecipe", ["FiremakingBurnRecipe"] = "FiremakingRecipe", ["FarmingPlantRecipe"] = "FarmingRecipe",
    };

    public IReadOnlyList<QuestNeed> All { get; }
    public ILookup<string, QuestNeed> ByItem { get; }

    public QuestNeeds(Lookups lk)
    {
        var all = new List<QuestNeed>();
        foreach (var q in new QuestPlanner(lk.Data, lk.Index, lk.Skills, lk.Locations).Registered())
            foreach (var step in Each(q.Json, "Steps"))
                foreach (var task in Each(step, "TasksInOrder"))
                {
                    void Add(string item, double n, string kind, string? made = null) =>
                        all.Add(new QuestNeed(q.Id, q.DisplayName ?? Skills.Name(q.Id), ActionCtx.Str(step, "Id") ?? "", item, n, kind, made));
                    // Made by a recipe that only the quest opens: its ingredients are for the quest too.
                    void Made(string item, double n, string kind)
                    {
                        if (lk.Index.SourcesOf(item).FirstOrDefault(e => IsQuestOnly(lk, e.SourceType, e.SourceId)) is { } e)
                            foreach (var (input, each) in Inputs(lk, e.SourceType, e.SourceId)) Add(input, each * n / Math.Max(1, e.Quantity ?? 1), kind, item);
                    }
                    if (task.TryGetProperty("Costs", out var costs))
                        foreach (var c in Each(costs, "Items"))
                            if (ActionCtx.Str(c, "Item") is { } item)
                            {
                                Add(item, ActionCtx.Num(c, "Quantity"), "give");
                                Made(item, ActionCtx.Num(c, "Quantity"), "part");
                            }
                    foreach (var goal in Each(task, "Goals"))
                    {
                        if (!goal.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object) continue;
                        double n = Math.Max(1, ActionCtx.Num(d, "MaxProgress"));
                        if (ActionCtx.Str(d, "Item") is { } gain)
                        {
                            Add(gain, n, "get");
                            Made(gain, n, "use");
                        }
                        else if (ActionCtx.Str(goal, "Type") is { } type && RecipeOf.GetValueOrDefault(Skills.Name(type)) is { } table && ActionCtx.Str(d, "Recipe") is { } recipe)
                        {
                            string? product = table == "FiremakingRecipe" ? null : lk.Index.MainOutputOf(table, recipe);
                            if (table == "ArtisanRecipe" && product is not null) Add(product, n, "make");
                            foreach (var (input, each) in Inputs(lk, table, recipe)) Add(input, each * n, table == "FarmingRecipe" ? "plant" : "use", product);
                        }
                        else if (ActionCtx.Str(d, "Animal") is { } animal)
                            foreach (var (input, each) in Inputs(lk, "HuntingAnimal", animal)) Add(input, each * n, "use");
                    }
                }
        All = all;
        ByItem = all.ToLookup(n => n.Item, StringComparer.Ordinal);
    }

    /// <summary>A recipe on a skill's Quests page: it's there only while a quest needs it, so it's no way to train.</summary>
    public static bool IsQuestOnly(Lookups lk, string type, string id) =>
        lk.Data.Get(type, id) is { } o && ActionCtx.Str(o.Json, "Category") == "MelvorBase:Quests";

    public static IEnumerable<(string Item, double Quantity)> Inputs(Lookups lk, string type, string id) =>
        lk.Index.InputsOf(type, id).Where(e => e.TargetType == "Item" && e.Role == EdgeRole.Consumes && e.Quantity > 0).Select(e => (e.TargetId, e.Quantity!.Value));

    /// <summary>True when the save is past the step.</summary>
    public static bool Done(IReadOnlyDictionary<string, QuestProgress>? progress, QuestNeed n) =>
        progress?.GetValueOrDefault(n.Quest) is { } at && (at.State is QuestState.Claimed or QuestState.Completed || at.Steps.GetValueOrDefault(n.Step) == QuestStepState.Complete);

    /// <summary>The quests that want an item, those still to do first.</summary>
    public IReadOnlyList<ItemQuestDto> For(string item, Lookups lk, IReadOnlyDictionary<string, QuestProgress>? progress) =>
        ByItem[item].Select(n => new ItemQuestDto(lk.Ref("Quest", n.Quest), Say(n, lk), Done(progress, n))).Distinct().OrderBy(q => q.Done).ToList();

    private static string Say(QuestNeed n, Lookups lk)
    {
        string many = n.Quantity.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        return n.Kind switch
        {
            "give" => $"Hand in {many}",
            "get" => $"Get {many} during the quest",
            "make" => $"Make {many}",
            "plant" => $"Plant {many}",
            _ => n.For is null ? $"Uses {many}" : $"{many} for {lk.NameOf("Item", n.For)}",
        };
    }

    private static IEnumerable<JsonElement> Each(JsonElement o, string list) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(list, out var l) && l.ValueKind == JsonValueKind.Array ? l.EnumerateArray() : [];
}
