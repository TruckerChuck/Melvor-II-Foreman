using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;

namespace Melvor.Host;

/// <summary>
/// The Money making workspace: every unlocked way to make GP per hour, split into raw currency
/// (Thieving, combat drops) and selling (items × their shop price), plus a full-chain figure that
/// counts the whole production path from the very beginning. Revenue only — nothing is subtracted
/// for what you spend or use along the way, and the bank is not required.
/// </summary>
internal sealed class MoneyView(Lookups lk)
{
    public CalcView? Calc { get; set; }
    public CombatView? Combat { get; set; }
    public ItemView? Items { get; set; }

    private GameData Data => lk.Data;
    internal const string GoldPieces = "MelvorBase:GoldPieces";

    public MoneyDto Get()
    {
        var rows = new List<MoneyRowDto>();
        // Full-chain hours per unit (from scratch, no bank) for every item, computed once per save.
        var unitHours = Items?.UnitHoursFromScratch() ?? new Dictionary<string, double?>();

        // Skilling calculators: raw currency (Thieving), items × sell price, and the full chain.
        if (Calc is not null)
            foreach (var skill in Calc.List())
            {
                var table = Calc.Table(skill.Key, new Dictionary<string, string?>());
                if (table is null) continue;
                foreach (var r in table.Rows.Where(r => r.Unlocked))
                {
                    double raw = RawGp(r);
                    double sell = r.Items.Sum(i => SellGp(i.Item.Id) * i.PerHour);
                    double chain = ChainGp(skill.Key, r, sell, unitHours);
                    if (raw <= 0 && sell <= 0 && chain <= 0) continue;
                    var sells = Sells(r.Items);
                    rows.Add(new MoneyRowDto(r.Id, r.Name, r.Icon, skill.Name, skill.Icon, r.Group, raw, sell, chain,
                        sells.FirstOrDefault()?.Item, sells, r.Risk));
                }
            }

        // Combat: the current loadout's GP and item drops per enemy (drops have no crafting chain).
        if (Combat is not null)
            try
            {
                var combat = Combat.Compute(new CombatRequest(null, null, null, null, null));
                foreach (var e in combat.Enemies)
                {
                    double raw = e.Values.TryGetValue("gp", out var gp) ? gp ?? 0 : 0;
                    double sell = e.Drops.Sum(d => SellGp(d.Item.Id) * d.PerHour);
                    if (raw <= 0 && sell <= 0) continue;
                    rows.Add(new MoneyRowDto(e.Id, e.Name, e.Icon, "Combat", Melvor.Core.Data.Skills.Icon("MelvorBase:Attack"), e.Area,
                        raw, sell, sell, lk.Ref("Enemy", e.Id), Sells(e.Drops), e.Risk));
                }
            }
            catch { /* combat needs a save; skip when there isn't one */ }

        return new MoneyDto(rows);
    }

    /// <summary>
    /// Raw GP/h of a calculator row. A row's "gp" column is "currency per hour" of whatever currency the
    /// action pays — Blessed logs in Firemaking pay Prayer Points, not GP — so when the row lists its
    /// currency rewards only Gold Pieces count. Rows without a currency entry (Fishing's junk → GP) keep
    /// their "gp" value, which is GP by construction.
    /// </summary>
    internal static double RawGp(CalcRowDto r)
    {
        var currencies = r.Items.Where(i => i.Item.Type == "Currency").ToList();
        if (currencies.Count > 0)
            return currencies.Where(i => i.Item.Id == GoldPieces).Sum(i => i.PerHour);
        return r.Values.TryGetValue("gp", out var gp) ? gp ?? 0 : 0;
    }

    /// <summary>
    /// Full-chain sell GP/h. Actions that consume items (crafting) are slowed by their whole production
    /// path: each product's price ÷ the hours to make one from scratch. Gathering and drops have no
    /// item inputs, so their chain is just their direct sell rate.
    /// </summary>
    private double ChainGp(string skillKey, CalcRowDto r, double sell, IReadOnlyDictionary<string, double?> unitHours)
    {
        string sourceId = r.Id.IndexOf('/') is var slash and > 0 ? r.Id[(slash + 1)..] : r.Id;
        bool hasInputs = Calc?.SourceType(skillKey) is { } sourceType
            && lk.Index.InputsOf(sourceType, sourceId).Any(i => i.TargetType == "Item" && i.Cost == CostKind.PerAction);
        if (!hasInputs) return sell;
        double total = 0;
        foreach (var p in r.Items)
        {
            double price = SellGp(p.Item.Id);
            if (price <= 0) continue;
            if (unitHours.TryGetValue(p.Item.Id, out var h) && h is { } hours and > 0)
                total += price / hours;
        }
        return total;
    }

    /// <summary>Items that sell for GP, merged by item, most GP per hour first.</summary>
    private List<MoneyItemDto> Sells(IEnumerable<ItemRateDto> rates) =>
        rates.Where(x => x.Item.Id != GoldPieces && double.IsFinite(x.PerHour))
            .GroupBy(x => x.Item.Id)
            .Select(g => new MoneyItemDto(g.First().Item, g.Sum(x => x.PerHour), SellGp(g.Key) * g.Sum(x => x.PerHour)))
            .Where(x => x.GpPerHour > 0)
            .OrderByDescending(x => x.GpPerHour)
            .ToList();

    /// <summary>The GP a shop pays for one item (only Gold Pieces; other currencies don't count).</summary>
    private double SellGp(string itemId) => SellGp(Data, itemId);

    /// <summary>The GP a shop pays for one item (only Gold Pieces; other currencies don't count).</summary>
    internal static double SellGp(GameData data, string itemId)
    {
        if (data.Get("Item", itemId) is not { } item
            || !item.Json.TryGetProperty("SellsFor", out var p) || p.ValueKind != JsonValueKind.Object) return 0;
        if (!p.TryGetProperty("Currency", out var c) || c.GetString() != GoldPieces) return 0;
        return p.TryGetProperty("Quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetDouble() : 0;
    }
}
