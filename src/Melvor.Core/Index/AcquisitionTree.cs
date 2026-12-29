namespace Melvor.Core.Index;

public enum TreeNodeKind { Item, Action, Cycle, SeeAbove, More, Group }

public sealed record TreeOptions
{
    /// <summary>Ways to obtain shown per item; the rest collapse into one "More" node.</summary>
    public int MaxAlternatives { get; init; } = 4;
    /// <summary>Item levels below the root before expansion stops.</summary>
    public int MaxDepth { get; init; } = 6;
    /// <summary>Hard cap on nodes in the whole tree.</summary>
    public int MaxNodes { get; init; } = 400;
    /// <summary>Bank contents, shown on item nodes (and used for pruning when <see cref="PruneOwned"/>).</summary>
    public IReadOnlyDictionary<string, long>? Owned { get; init; }
    /// <summary>Stop at items you own enough of and only ask for the shortfall. Off: the full recipe, with owned counts shown.</summary>
    public bool PruneOwned { get; init; } = true;
    /// <summary>Sources the game can't use (e.g. unregistered recipes); they are skipped.</summary>
    public Func<string, string, bool>? IsUnavailable { get; init; }
    /// <summary>Quest rewards as ways to get items (once per character).</summary>
    public bool IncludeQuests { get; init; } = true;
    /// <summary>Show optional automation fees (Farming's Wine) as inputs.</summary>
    public bool IncludeAutomation { get; init; }
    /// <summary>
    /// Group key of a source (skill, Bank, Shop…). When set, an item's ways are collapsed per group:
    /// one Group node showing the best way, with the group's size for the UI to list the rest.
    /// </summary>
    public Func<string, string, string?>? GroupOf { get; init; }
    /// <summary>
    /// The player's view of a way (Phase 2 calculators): can they do it now, and how many of the item
    /// it gives per hour. Ways are ordered available-with-a-rate first (fastest first), then other
    /// available ways, then locked ones; null keeps the data order.
    /// </summary>
    public Func<IndexEdge, (bool? Available, double? PerHour)>? Personal { get; init; }
    /// <summary>
    /// What one of the item costs the player along a way: how many actions, and how much of each input (what burns is spent
    /// for nothing; what is kept or doubled spends less). Null: as the recipe says.
    /// </summary>
    public Func<IndexEdge, PerItemCost?>? CostOf { get; init; }
    /// <summary>Leave out ways the player can't do yet (needs <see cref="Personal"/>).</summary>
    public bool OnlyAvailable { get; init; }
}

/// <summary>What one of an item costs along a way: actions (null: as the recipe says) and inputs by id.</summary>
public sealed record PerItemCost(double? Actions, IReadOnlyDictionary<string, double> Inputs);

public sealed class TreeNode
{
    public required TreeNodeKind Kind { get; init; }
    public required string Key { get; init; }
    /// <summary>Item/Currency for item-like nodes; the source type for actions.</summary>
    public string Type { get; init; } = "";
    public string Id { get; init; } = "";
    /// <summary>Amount needed (item nodes).</summary>
    public double Quantity { get; init; }
    public long? Owned { get; init; }
    /// <summary>Owned covers the need: not expanded.</summary>
    public bool Satisfied { get; init; }
    /// <summary>Times the action must be done (expected value for chance-based results).</summary>
    public double? Times { get; init; }
    /// <summary>Chance or quantity range involved: numbers are expected values.</summary>
    public bool Approximate { get; init; }
    /// <summary>Input paid once / as upkeep rather than per action (item nodes under an action).</summary>
    public CostKind Cost { get; init; }
    /// <summary>Action can only be done once (quests): Times is 1 whatever the need.</summary>
    public bool Once { get; init; }
    /// <summary>The source edge an action node stands for.</summary>
    public IndexEdge? Via { get; init; }
    /// <summary>More nodes: alternatives left out (0 when cut by a limit). Group nodes: ways in the group.</summary>
    public int Hidden { get; init; }
    /// <summary>Group nodes: the group key (skill id, or "group:Bank" …).</summary>
    public string? Group { get; init; }
    public string? Reason { get; init; }
    public List<TreeNode> Children { get; } = [];
}

/// <summary>
/// "How do I get X" tree over the reverse index. Recursion depth is bounded by
/// <see cref="TreeOptions.MaxDepth"/>; loops can't recurse because an item already on the current
/// path becomes a Cycle leaf, and an item expanded elsewhere becomes a SeeAbove leaf.
/// </summary>
public static class AcquisitionTree
{
    public static TreeNode Build(ReverseIndex index, string itemId, double quantity, TreeOptions? options = null)
    {
        var b = new Builder(index, options ?? new TreeOptions());
        return b.Item("Item", itemId, Math.Max(quantity, 1), "r", depth: 0);
    }

    /// <summary>Expected amount of the item one action yields.</summary>
    public static double PerAction(IndexEdge e)
    {
        double q = e.Quantity ?? (e.MinQuantity is { } lo ? (lo + (e.MaxQuantity ?? lo)) / 2 : 1);
        return q * (e.Chance ?? 1);
    }

    /// <summary>Sources that can be done only once per character.</summary>
    private static readonly HashSet<string> OnceOnly = ["Quest"];

    private static bool IsApproximate(IndexEdge e) =>
        e.Chance is < 1 || (e.Quantity is null && e.MinQuantity is { } lo && e.MaxQuantity is { } hi && hi != lo);

    /// <summary>Order of alternatives: crafted, then fixed rewards/upgrades/purchases, then drops by chance.</summary>
    private static (int, double) Rank(IndexEdge e) => (e.Role switch
    {
        EdgeRole.Produces => 0,
        EdgeRole.Rewards => 1,
        _ => 2,
    }, -PerAction(e));

    private sealed class Builder(ReverseIndex index, TreeOptions o)
    {
        private int PersonalTier(IndexEdge e)
        {
            if (o.Personal is null) return 0;
            var (available, perHour) = o.Personal(e);
            return available == false ? 2 : perHour is > 0 ? 0 : 1;
        }

        private readonly HashSet<string> _path = new(StringComparer.Ordinal);
        private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
        private int _nodes;

        public TreeNode Item(string type, string id, double quantity, string key, int depth, CostKind cost = CostKind.PerAction)
        {
            _nodes++;
            long? owned = type == "Item" && o.Owned is not null ? o.Owned.GetValueOrDefault(id) : null;
            bool satisfied = owned is { } have && have >= quantity;
            if (type != "Item")
                return new TreeNode { Kind = TreeNodeKind.Item, Key = key, Type = type, Id = id, Quantity = quantity, Cost = cost };
            if (_path.Contains(id))
                return new TreeNode { Kind = TreeNodeKind.Cycle, Key = key, Type = type, Id = id, Quantity = quantity, Cost = cost, Owned = owned, Satisfied = satisfied };
            if (_expanded.Contains(id))
                return new TreeNode { Kind = TreeNodeKind.SeeAbove, Key = key, Type = type, Id = id, Quantity = quantity, Cost = cost, Owned = owned, Satisfied = satisfied };

            var node = new TreeNode
            {
                Kind = TreeNodeKind.Item, Key = key, Type = type, Id = id, Quantity = quantity, Owned = owned, Satisfied = satisfied, Cost = cost,
            };
            if (satisfied && o.PruneOwned) return node;
            if (depth >= o.MaxDepth || _nodes >= o.MaxNodes)
            {
                node.Children.Add(new TreeNode { Kind = TreeNodeKind.More, Key = key + "/limit", Reason = depth >= o.MaxDepth ? "depth limit" : "size limit" });
                return node;
            }

            double needed = o.PruneOwned ? quantity - (owned ?? 0) : quantity;
            _expanded.Add(id);
            _path.Add(id);
            try
            {
                // One action node per source object (a source can yield the item through several tables).
                var sources = index.SourcesOf(id)
                    .Where(e => o.IsUnavailable?.Invoke(e.SourceType, e.SourceId) != true)
                    .Where(e => o.IncludeQuests || !OnceOnly.Contains(e.SourceType))
                    .Where(e => !o.OnlyAvailable || o.Personal?.Invoke(e).Available != false)
                    .GroupBy(e => (e.SourceType, e.SourceId))
                    .Select(g => g.MaxBy(PerAction)!)
                    .OrderBy(PersonalTier)
                    .ThenByDescending(e => o.Personal?.Invoke(e).PerHour ?? 0)
                    .ThenBy(Rank)
                    .ToList();
                // Collapse per group (skill / Bank / Shop): the best way stands for the group.
                var groups = o.GroupOf is null
                    ? sources.Select(e => (Key: (string?)null, Ways: new List<IndexEdge> { e })).ToList()
                    : sources.GroupBy(e => o.GroupOf(e.SourceType, e.SourceId) ?? $"{e.SourceType}:{e.SourceId}")
                        .Select(g => (Key: (string?)g.Key, Ways: g.ToList())).ToList(); // GroupBy keeps rank order
                int shown = 0;
                foreach (var (groupKey, ways) in groups)
                {
                    if (shown == o.MaxAlternatives || _nodes >= o.MaxNodes) break;
                    var action = Action(ways[0], id, needed, $"{key}/{shown}", depth);
                    node.Children.Add(ways.Count == 1 ? action : AsGroup(action, groupKey!, ways.Count));
                    shown++;
                }
                if (groups.Count > shown)
                    node.Children.Add(new TreeNode
                    {
                        Kind = TreeNodeKind.More, Key = key + "/more",
                        Hidden = groups.Skip(shown).Sum(g => g.Ways.Count), Reason = "more ways",
                    });
            }
            finally
            {
                _path.Remove(id);
            }
            return node;
        }

        /// <summary>A group node carries its best action's numbers and inputs.</summary>
        private static TreeNode AsGroup(TreeNode best, string group, int count)
        {
            var g = new TreeNode
            {
                Kind = TreeNodeKind.Group, Key = best.Key, Type = best.Type, Id = best.Id, Times = best.Times,
                Approximate = best.Approximate, Once = best.Once, Via = best.Via, Hidden = count, Group = group,
            };
            g.Children.AddRange(best.Children);
            return g;
        }

        private TreeNode Action(IndexEdge e, string itemId, double needed, string key, int depth)
        {
            _nodes++;
            double per = PerAction(e);
            bool approx = IsApproximate(e);
            bool once = OnceOnly.Contains(e.SourceType);
            // Fixed-output actions can't be done a fraction of a time; chance-based ones are expected values.
            double times = once ? 1 : per <= 0 ? 0 : approx ? needed / per : Math.Ceiling(needed / per - 1e-9);
            var mine = once || per <= 0 ? null : o.CostOf?.Invoke(e);
            if (mine?.Actions is { } each && Math.Abs(each * per - 1) > 1e-6)
            {
                times = needed * each;
                approx = true;
            }
            var node = new TreeNode
            {
                Kind = TreeNodeKind.Action, Key = key, Type = e.SourceType, Id = e.SourceId,
                Times = times, Approximate = approx, Via = e, Once = once,
            };
            var inputs = index.InputsOf(e.SourceType, e.SourceId)
                .Where(i => i.TargetType is "Item" or "Currency")
                .Where(i => o.IncludeAutomation || i.Cost != CostKind.Automation)
                .Select(i => (Type: i.TargetType!, i.TargetId, Per: i.Quantity ?? i.MinQuantity ?? 1, i.Cost))
                .ToList();
            // Opening a chest/geode consumes the item itself.
            if (e.SourceType == "Item" && e.Path.Contains("Openable", StringComparison.Ordinal))
                inputs.Insert(0, ("Item", e.SourceId, 1, CostKind.PerAction));
            int n = 0;
            foreach (var (type, id, per1, cost) in inputs)
            {
                // Only per-action costs scale with the number of actions.
                double q = cost != CostKind.PerAction ? per1
                    : Math.Ceiling((mine is not null && mine.Inputs.TryGetValue(id, out double spent) ? needed * spent : per1 * times) - 1e-6);
                node.Children.Add(Item(type, id, q, $"{key}/{n++}", depth + 1, cost));
            }
            return node;
        }
    }
}
