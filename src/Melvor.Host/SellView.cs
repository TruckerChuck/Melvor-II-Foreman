using System.Globalization;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Something in the bank to sell: how many (what you still need is held back), the gold for them, why, and what else is worth
/// knowing (what it sells for cooked). BackHours and GoldHours: to get them again, and to earn that gold the best way you have.
/// </summary>
public sealed record SellItemDto(ObjectRefDto Item, double Quantity, double Owned, double Gold, string Why, string? Note, double? BackHours, double? GoldHours);

/// <summary>What something is still needed for: Kind is quest, make, build, guild or use; Quantity: how many of it (null: no set number).</summary>
public sealed record KeepReasonDto(string Kind, string Text, double? Quantity);

/// <summary>Something to hold on to: how many, what they'd sell for, and what for.</summary>
public sealed record KeepItemDto(ObjectRefDto Item, double Quantity, double Owned, double Gold, IReadOnlyList<KeepReasonDto> Why, double? BackHours, double? GoldHours);

/// <summary>Sell or keep: the bank, sorted into what you're done with and what you still need. BestGp: what BestRow earns you an hour.</summary>
public sealed record SellDto(double Gold, double BestGp, string? BestRow, IReadOnlyList<SellItemDto> Sell, IReadOnlyList<LaterItemDto> Later, IReadOnlyList<KeepItemDto> Keep);

/// <summary>Something nothing in the game uses yet: early access may still give it a use, so it isn't on the sell list.</summary>
public sealed record LaterItemDto(ObjectRefDto Item, double Quantity, double Gold);

/// <summary>
/// "Sell or keep". An item is held back for what you haven't done yet: unfinished quests and guild tasks, things you never made,
/// upgrades you haven't bought or built. The rest of the stack is worth keeping only for something you'd still do with it (a
/// quick way to train, food, runes…) and only if getting it again takes longer than earning the gold it sells for.
/// </summary>
internal sealed partial class NextView
{
    private (SaveFile Save, SellDto Dto)? _sell;

    /// <summary>Null without a save. Worked out once per save read.</summary>
    public SellDto? SellOrKeep()
    {
        if (save?.Current is not { } current || calc.State is not { } state) return null;
        lock (_gate)
        {
            if (_sell is { } c && ReferenceEquals(c.Save, current)) return c.Dto;
            var dto = PassFor(current, state).SellOrKeep(current);
            _sell = (current, dto);
            return dto;
        }
    }

    private sealed partial class Pass
    {
        private const double StillGood = 0.9;     // an action this close to your best XP an hour is still one you'd do
        private const double TooLittle = 2500;    // gold: not worth splitting a stack you still need some of
        private const double SameEffort = 1.25;   // getting it back may take this much longer than earning the gold
        private const int DeepestWant = 12;

        private static readonly HashSet<string> Makes = new(StringComparer.Ordinal) { "ArtisanRecipe", "CookingRecipe", "HerbloreRecipe", "FiremakingRecipe", "GrainMillRecipe" };

        private static string N(double q) => Math.Ceiling(q - 1e-6).ToString("N0", CultureInfo.InvariantCulture);

        private static JsonElement? Cap(GameObject? i, string name) =>
            i is not null && i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("MelvorBase:" + name, out var t) && t.ValueKind == JsonValueKind.Object ? t : null;

        private static IEnumerable<JsonElement> Each(JsonElement o, string list) =>
            o.ValueKind == JsonValueKind.Object && o.TryGetProperty(list, out var l) && l.ValueKind == JsonValueKind.Array ? l.EnumerateArray() : [];

        private static IEnumerable<(string Item, double Quantity)> CostItems(JsonElement o, string key = "Costs") =>
            o.TryGetProperty(key, out var c) ? Each(c, "Items").Select(i => (ActionCtx.Str(i, "Item") ?? "", ActionCtx.Num(i, "Quantity"))).Where(i => i.Item2 > 0) : [];

        private bool Found(string item) => v.save!.Found.Contains(item) || bank.GetValueOrDefault(item) > 0;

        // ---------- what's still needed, with a number ----------

        private readonly Dictionary<string, double> needed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<(string Kind, string Text), double>> neededFor = new(StringComparer.Ordinal);

        /// <summary>Counts something you still need; what the bank is short of is needed as its materials instead.</summary>
        private void Want(string item, double quantity, string kind, string text, int depth = 0)
        {
            if (quantity <= 1e-9 || depth > DeepestWant) return;
            double before = needed.GetValueOrDefault(item), have = InBank(item);
            needed[item] = before + quantity;
            if (!neededFor.TryGetValue(item, out var why)) neededFor[item] = why = [];
            why[(kind, text)] = why.GetValueOrDefault((kind, text)) + quantity;
            double missing = Math.Max(0, before + quantity - have) - Math.Max(0, before - have);
            if (missing > 1e-9)
                foreach (var (input, each) in Materials(item)) Want(input, missing * each, kind, text, depth + 1);
        }

        private readonly Dictionary<string, IReadOnlyDictionary<string, double>> materials = new(StringComparer.Ordinal);

        /// <summary>What one of an item is made of: the way you'd make it, else its first recipe, even when stealing it is quicker (none: it's only gathered or dropped).</summary>
        private IReadOnlyDictionary<string, double> Materials(string item)
        {
            if (materials.TryGetValue(item, out var known)) return known;
            if (SafeWay(item) is { Inputs.Count: > 0 } way) return materials[item] = way.Inputs;
            var made = lk.Index.SourcesOf(item).FirstOrDefault(e => Makes.Contains(e.SourceType) && e.SourceType != "FiremakingRecipe" && (e.Chance ?? 1) >= 1);
            return materials[item] = made is null ? new Dictionary<string, double>()
                : Inputs(made.SourceType, made.SourceId).GroupBy(i => i.Item).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity) / Math.Max(1, made.Quantity ?? 1), StringComparer.Ordinal);
        }

        private IEnumerable<(string Item, double Quantity)> Inputs(string type, string id) => QuestNeeds.Inputs(lk, type, id);

        private void WantQuests(SaveFile current)
        {
            var progress = current.ReadQuests();
            foreach (var quest in lk.QuestNeeds.All.Where(n => !QuestNeeds.Done(progress, n)).GroupBy(n => n.Quest))
            {
                // What the quest has you make or gather counts towards what it takes later on.
                var made = quest.Where(n => n.Kind is "get" or "make").GroupBy(n => n.Item).ToDictionary(g => g.Key, g => g.Sum(n => n.Quantity), StringComparer.Ordinal);
                var known = quest.Select(n => n.For).OfType<string>().ToHashSet(StringComparer.Ordinal);
                var takes = quest.Where(n => n.Kind is "give" or "use" or "plant").Select(n => (n.Item, n.Quantity))
                    .Concat(quest.Where(n => n.Kind is "get" && !known.Contains(n.Item)).SelectMany(n => Materials(n.Item).Select(m => (Item: m.Key, Quantity: n.Quantity * m.Value))));
                foreach (var t in takes.GroupBy(t => t.Item)) Want(t.Key, t.Sum(x => x.Quantity) - made.GetValueOrDefault(t.Key), "quest", quest.First().Name);
            }
        }

        private void WantGuild()
        {
            foreach (var skill in v.mastery.List())
            {
                // Tasks for the same recipe count the same thing: the longest one covers the others.
                var most = new Dictionary<string, (double Left, string Name, bool Output)>(StringComparer.Ordinal);
                foreach (var t in v.mastery.Detail(skill.Id)?.Tasks.Where(t => t.State != "Complete") ?? [])
                {
                    if (lk.Data.Get("MasteryGuildTask", t.Id) is not { } task) continue;
                    if (task.Json.TryGetProperty("TriggerGoal", out var tg) && tg.ValueKind == JsonValueKind.Object && tg.TryGetProperty("Data", out var td)
                        && td.ValueKind == JsonValueKind.Object && ActionCtx.Str(td, "Item") is { } wear)
                    {
                        if (InBank(wear) > 0) Want(wear, 1, "guild", $"Equip it once: {t.Points} {Skills.Name(skill.Id)} guild {(t.Points == 1 ? "point" : "points")}");
                        continue;
                    }
                    if (v.mastery.GoalOf(t.Id) is not { Recipe: { } recipe } goal || goal.Type is not ("ArtisanCreateRecipe" or "CookRecipe" or "FiremakingBurnRecipe")) continue;
                    double left = (t.Max ?? 0) - (t.Progress ?? 0);
                    if (left > most.GetValueOrDefault(recipe).Left) most[recipe] = (left, t.Name, goal.CountsOutput);
                }
                foreach (var (recipe, m) in most)
                    foreach (string type in Makes)
                        foreach (var (input, each) in Inputs(type, recipe).ToList())
                            Want(input, m.Left * each / (m.Output ? Math.Max(1, OutputOf(type, recipe)) : 1), "guild", $"{Skills.Name(skill.Id)} guild task: {m.Name}");
            }
        }

        private double OutputOf(string type, string id) => lk.Index.MainOutputOf(type, id) is { } item
            ? lk.Index.SourcesOf(item).FirstOrDefault(e => e.SourceType == type && e.SourceId == id)?.Quantity ?? 1 : 1;

        private bool Open(string type, string id) => lk.Locations.UnavailableReason(type, id) is null;

        /// <summary>One of everything you never made, and every upgrade you haven't bought or built.</summary>
        private void WantNew(SaveFile current)
        {
            foreach (string type in Makes)
                foreach (var r in lk.Data.OfType(type))
                {
                    // Quest-only recipes are the quests' business.
                    if (type is "FiremakingRecipe" or "GrainMillRecipe" || QuestNeeds.IsQuestOnly(lk, type, r.Id) || !Open(type, r.Id)
                        || lk.Index.MainOutputOf(type, r.Id) is not { } product || Found(product)) continue;
                    foreach (var (input, n) in Inputs(type, r.Id).ToList()) Want(input, n, "make", $"Never made: {lk.NameOf("Item", product)}");
                }
            foreach (var u in lk.Data.OfType("ItemUpgrade"))
                if (ActionCtx.Str(u.Json, "UpgradedItem") is { } better && !Found(better) && Open("ItemUpgrade", u.Id))
                    foreach (var (input, n) in CostItems(u.Json)) Want(input, n, "build", $"Upgrade: {lk.NameOf("Item", better)}");
            foreach (var p in lk.Data.OfType("ShopPurchase"))
            {
                double limit = ActionCtx.Num(p.Json, "DefaultBuyLimit"), bought = state.ShopPurchases.GetValueOrDefault(p.Id);
                if (!Open("ShopPurchase", p.Id)) continue;
                bool gives = p.Json.TryGetProperty("Provides", out var prov) && Each(prov, "Items").Any();
                if (limit > 0 ? bought >= limit : !gives || Each(prov, "Items").All(i => Found(ActionCtx.Str(i, "Item") ?? ""))) continue;
                foreach (var (input, n) in CostItems(p.Json)) Want(input, n * Math.Max(1, limit - bought), "build", $"Shop: {p.DisplayName ?? Skills.Name(p.Id)}");
            }
            WantRanch(current);
        }

        /// <summary>The next pens up from each one you have, one line of pens for each kind you never built, and upgrades a pen is missing.</summary>
        private void WantRanch(SaveFile current)
        {
            var lands = current.ReadRanching().Where(l => l.Purchased).ToList();
            var pens = lk.Data.OfType("RanchingEnclosure").ToDictionary(p => p.Id, StringComparer.Ordinal);
            var built = new HashSet<string>(StringComparer.Ordinal);
            foreach (var land in lands.Where(l => l.Enclosure is not null))
            {
                // Everything on the line below it was paid for on the way up.
                foreach (var p in pens.Values.Where(p => Line(p.Id).Contains(land.Enclosure!))) built.Add(p.Id);
                foreach (string next in Line(land.Enclosure!).Skip(1)) Build(next);
            }
            var bases = pens.Keys.Except(pens.Values.Select(p => ActionCtx.Str(p.Json, "UpgradesTo")).OfType<string>());
            foreach (string first in bases.Where(b => !built.Contains(b)))
                foreach (string pen in Line(first)) Build(pen);
            foreach (var u in lk.Data.OfType("RanchingEnclosureUpgrade"))
                foreach (var (input, n) in CostItems(u.Json))
                    Want(input, n * lands.Count(l => l.Enclosure is not null && !l.Upgrades.Contains(u.Id)), "build", $"Ranch: {u.DisplayName ?? Skills.Name(u.Id)}");

            void Build(string pen)
            {
                if (pens.GetValueOrDefault(pen) is { } p && Open("RanchingEnclosure", pen))
                    foreach (var (input, n) in CostItems(p.Json)) Want(input, n, "build", $"Ranch: {p.DisplayName ?? Skills.Name(p.Id)}");
            }
            List<string> Line(string from)
            {
                var line = new List<string>();
                for (string? at = from; at is not null && !line.Contains(at) && pens.TryGetValue(at, out var p); at = ActionCtx.Str(p.Json, "UpgradesTo")) line.Add(at);
                return line;
            }
        }

        // ---------- what you'd still use more of ----------

        private readonly Dictionary<string, string> live = new(StringComparer.Ordinal);

        /// <summary>
        /// Finds every item you'd still use without a set number: for training that's about as fast as your best or opens later, as
        /// food, runes and the like, and whatever such things are made of.
        /// </summary>
        private void FindLive(SaveFile current, HashSet<string> worn)
        {
            var animals = current.ReadRanching().SelectMany(l => l.Animals).Select(a => a.Animal).ToHashSet(StringComparer.Ordinal);
            foreach (var item in lk.Data.OfType("Item"))
                if (lk.Index.UsesOf(item.Id).Select(e => Use(e, animals)).FirstOrDefault(u => u is not null) is { } why) live[item.Id] = why;
                else if (worn.Contains(item.Id) && Inherent(item) is not null) live[item.Id] = "You're using these";
            // What makes something you'd use is of use too. Old arrows and food you have lying around don't count: they keep only themselves.
            var gives = lk.Index.Edges.Where(e => e.TargetType == "Item" && e.Role.IsSource() && (e.SourceType == "HuntingAnimal" || (Makes.Contains(e.SourceType) && e.SourceType != "FiremakingRecipe"
                    && !QuestNeeds.IsQuestOnly(lk, e.SourceType, e.SourceId)))).ToLookup(e => (e.SourceType, e.SourceId), e => e.TargetId);
            var makers = lk.Data.OfType("Item").SelectMany(i => lk.Index.UsesOf(i.Id).SelectMany(e => gives[(e.SourceType, e.SourceId)]).Select(p => (Item: i.Id, Product: p))).Distinct().ToList();
            for (bool more = true; more;)
            {
                more = false;
                foreach (var (item, product) in makers)
                    if (!live.ContainsKey(item) && live.ContainsKey(product!)) more = live.TryAdd(item, $"Makes {lk.NameOf("Item", product!)}");
            }
            foreach (var item in lk.Data.OfType("Item"))
                if (!live.ContainsKey(item.Id) && Inherent(item) is { } own) live[item.Id] = own;
        }

        private static string? Inherent(GameObject item)
        {
            if (Cap(item, "Food") is { } food) return $"Food: heals {ActionCtx.Num(food, "BaseHealing"):0}";
            if (Cap(item, "Openable") is not null) return "Open it instead";
            if (Cap(item, "Bury") is not null) return "Bury it for Prayer";
            if (Cap(item, "Compost") is not null) return "Compost for your farm";
            if (Cap(item, "FishingBait") is not null) return "Fishing bait";
            if (Cap(item, "HuntingTrap") is not null) return "Traps for Hunting";
            if (Cap(item, "Equipment") is { } e && ActionCtx.Str(e, "CanEquipQuantity") is null && e.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == JsonValueKind.True) return "You use these up in fights";
            if (Cap(item, "Toolbelt") is { } t && t.TryGetProperty("CanEquipQuantity", out var u) && u.ValueKind == JsonValueKind.True) return "You use these up from your toolbelt";
            return null;
        }

        private readonly Dictionary<(string, int), double> bestAt = [];

        private double BestAt(string key, string entity, int level) => level <= Level(entity) ? Now(key).Xp
            : bestAt.TryGetValue((key, level), out double xp) ? xp : bestAt[(key, level)] = Best(TableAt(key, entity, level)).Xp;

        private string? Use(IndexEdge e, HashSet<string> animals)
        {
            string name = lk.NameOf(e.SourceType, e.SourceId);
            switch (e.SourceType)
            {
                case "ArtisanRecipe" or "CookingRecipe" or "HerbloreRecipe" or "FiremakingRecipe" or "HuntingAnimal":
                    if (lk.Skills.SkillOf(e.SourceType, e.SourceId) is not { } skill || calc.SkillKey(skill) is not { } key || Level(skill) >= MaxLevel
                        || QuestNeeds.IsQuestOnly(lk, e.SourceType, e.SourceId)
                        || Table(key)?.Rows.FirstOrDefault(r => r.Id == e.SourceId)?.LevelRequired is not { } opens) return null;
                    // Against the best you'd have by the time it opens, not the best you have today.
                    int then = Math.Max(opens, Level(skill));
                    if (TableAt(key, skill, then)?.Rows.FirstOrDefault(r => r.Id == e.SourceId) is not { } row || NextMath.Value(row, "xp") < BestAt(key, skill, then) * StillGood) return null;
                    return row.LevelRequired > Level(skill) ? $"{Skills.Name(skill)} at level {row.LevelRequired}: {name}" : $"Trains {Skills.Name(skill)} about as fast as you can: {name}";
                case "FarmingRecipe": return $"Plant it: {name}";
                case "MagicSpell" or "Imbuement": return $"Runes for {name}";
                case "RanchingAnimal": return animals.Contains(e.SourceId) ? $"Your ranch: {name}" : $"For your ranch later: {name}";
                // These need a set number, counted above; and a pen, upgrade, quest or purchase you have doesn't need it again.
                case "Quest" or "ItemUpgrade" or "ShopPurchase" or "RanchingEnclosure" or "RanchingEnclosureUpgrade" or "GrainMillRecipe": return null;
                default: return $"Needed for {name}";
            }
        }

        // ---------- gear ----------

        private Dictionary<string, double> Stats(JsonElement eq)
        {
            var all = new Dictionary<string, double>(StringComparer.Ordinal);
            if (!eq.TryGetProperty("Stats", out var s) || s.ValueKind != JsonValueKind.Object) return all;
            foreach (var x in Each(s, "Stats"))
                if (ActionCtx.Str(x, "Stat") is { } stat) all[stat] = (stat == "MelvorBase:AttackInterval" ? -1 : 1) * ActionCtx.Num(x, "Value");
            foreach (var p in s.EnumerateObject().Where(p => p.Name != "Stats"))
                if (p.Value.ValueKind == JsonValueKind.Number) all[p.Name] = p.Value.GetDouble();
                else if (p.Value.ValueKind == JsonValueKind.Array)
                    foreach (var x in p.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
                        all[p.Name + string.Concat(x.EnumerateObject().Where(k => k.Value.ValueKind == JsonValueKind.String).Select(k => k.Value.GetString()))] = ActionCtx.Num(x, "Value");
            return all;
        }

        private static string Raw(JsonElement o, string key) => o.TryGetProperty(key, out var x) && x.ValueKind is not (JsonValueKind.Null or JsonValueKind.False) && !(x.ValueKind == JsonValueKind.Array && x.GetArrayLength() == 0) ? x.GetRawText() : "";

        /// <summary>True when b goes in the same place, does everything a does and nothing worse, and you can wear it.</summary>
        private bool Outdoes(string b, string a)
        {
            if (a == b || lk.Data.Get("Item", a) is not { } low || lk.Data.Get("Item", b) is not { } high || v.mastery.EquipBlock(b) is not null) return false;
            if (Cap(low, "Equipment") is { } x && Cap(high, "Equipment") is { } y)
            {
                if (new[] { "Type", "OccupiesSlots", "AmmoType" }.Any(k => Raw(x, k) != Raw(y, k)) || Raw(x, "Bonuses") != "" || Raw(x, "Attacks") != "" ) return false;
                if ((Cap(low, "Weapon")?.GetRawText() ?? "") != (Cap(high, "Weapon")?.GetRawText() ?? "")) return false;
                var (s, t) = (Stats(x), Stats(y));
                return s.Keys.Union(t.Keys).All(k => t.GetValueOrDefault(k) >= s.GetValueOrDefault(k));
            }
            if (Cap(low, "Toolbelt") is { } p && Cap(high, "Toolbelt") is { } q)
            {
                if (Raw(p, "FitsInSlot") != Raw(q, "FitsInSlot")) return false;
                var (s, t) = (Bonuses(p), Bonuses(q));
                return s is not null && t is not null && s.All(k => t.TryGetValue(k.Key, out double n) && Math.Sign(n) == Math.Sign(k.Value) && Math.Abs(n) >= Math.Abs(k.Value));
            }
            return false;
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

        private double Heals(string item) => Cap(lk.Data.Get("Item", item), "Food") is { } food ? ActionCtx.Num(food, "BaseHealing") : 0;

        private double? healing;

        /// <summary>The most healing you can cook in an hour from nothing, fishing and all.</summary>
        private double Healing() => healing ??= (Table("cooking")?.Rows ?? []).Where(NextMath.LeaveRunning)
            .Select(r => (Hp: Heals(lk.Index.MainOutputOf("CookingRecipe", r.Id) ?? "") * OutputOf("CookingRecipe", r.Id) * NextMath.ActionsPerHour(r), Wait: NextMath.MaterialHours(r, new Stock(_ => 0, SafeWay))))
            .Where(r => r.Wait is not null).Select(r => r.Hp / (1 + r.Wait!.Value)).DefaultIfEmpty(0).Max();

        /// <summary>
        /// What getting a stack again costs you, in hours: less what else comes with it on the way (fish for eels and you sell the sharks
        /// too). Null: there's no quick, safe way.
        /// </summary>
        private double? Back(string item, double quantity, double rate)
        {
            // Food is worth its healing: that much of whatever you cook fastest does as well.
            if (Heals(item) is > 0 and var hp && Healing() is > 0 and var perHour)
                return Math.Min(quantity * hp / perHour, new Stock(_ => 0, SafeWay).Hours([(item, quantity)]) ?? double.MaxValue);
            if (new Stock(_ => 0, SafeWay).Hours([(item, quantity)]) is not { } hours) return null;
            if (rate <= 0 || SafeSource(item) is not { } from) return hours;
            // From the shop: earning what it costs is the time it takes.
            if (from.Type == "ShopPurchase" && lk.Data.Get(from.Type, from.Id) is { } p && p.Json.TryGetProperty("Costs", out var c))
                return hours + quantity / Math.Max(1, OutputOf(from.Type, from.Id)) * Each(c, "Currencies").Where(x => ActionCtx.Str(x, "Currency") == "MelvorBase:GoldPieces").Sum(x => ActionCtx.Num(x, "Quantity")) / rate;
            if (from.Way.Inputs.Count > 0) return hours;
            foreach (var (key, _) in CalcView.SkillKeys.Where(k => calc.SourceType(k.Key) == from.Type && !Passive(k.Key)))
                if (Table(key)?.Rows.FirstOrDefault(r => r.Id == from.Id) is { } row)
                    return hours * Math.Clamp(1 - (NextMath.Profit(row, v.Sell) - v.Sell(item) / from.Way.Hours) / rate, 0, 1);
            return hours;
        }

        // ---------- the bank, sorted ----------

        public SellDto SellOrKeep(SaveFile current)
        {
            WantQuests(current);
            WantGuild();
            WantNew(current);

            var gold = CalcView.SkillKeys.Where(s => !Passive(s.Key)).Select(s => Now(s.Key)).Where(b => b.GpRow is not null).MaxBy(b => b.Gp);
            double rate = gold?.Gp ?? 0;
            var gear = current.ReadEquipment();
            var worn = (gear?.Slots ?? []).Concat(gear?.Loadouts.Values.SelectMany(l => l) ?? []).Select(s => s.ItemId).OfType<string>()
                .Concat(current.ReadToolbelts().Values.SelectMany(t => t.Values).Select(t => t.Item)).ToHashSet(StringComparer.Ordinal);
            FindLive(current, worn);
            var mine = worn.Concat(bank.Where(b => b.Value > 0).Select(b => b.Key)).ToHashSet(StringComparer.Ordinal);

            var running = Running();
            var sell = new List<SellItemDto>();
            var keep = new List<KeepItemDto>();
            var later = new List<LaterItemDto>();
            foreach (var (id, count) in bank.Where(b => b.Value > 0))
            {
                if (lk.Data.Get("Item", id) is not { } item || v.Sell(id) is not (> 0 and var price)) continue;
                var why = neededFor.GetValueOrDefault(id)?.OrderBy(r => r.Key.Kind == "quest" ? 0 : 1).ThenByDescending(r => r.Value)
                    .Select(r => new KeepReasonDto(r.Key.Kind, r.Key.Text, Math.Ceiling(r.Value - 1e-6))).ToList() ?? [];
                double held = Math.Min(count, Math.Ceiling(needed.GetValueOrDefault(id) - 1e-6)), spare = count - held;
                string? reason = null, use = running.Contains(id) ? "You're using these right now" : live.GetValueOrDefault(id);
                double? back = null, earn = rate > 0 ? count * price / rate : null;
                bool quest = why.Any(w => w.Kind == "quest"), gearLike = (Cap(item, "Equipment") ?? Cap(item, "Toolbelt")) is not null && Inherent(item) is null;

                if (gearLike)
                {
                    // Gear: one is enough, and none when something you own does it all and better.
                    if (spare > 0 && mine.FirstOrDefault(b => Outdoes(b, id)) is { } better) reason = $"Your {lk.NameOf("Item", better)} does it all, and better";
                    else if (worn.Contains(id)) reason = "You're wearing one";
                    else if (held == 0)
                    {
                        why.Add(new KeepReasonDto("use", "Nothing you own beats it in everything", 1));
                        (held, spare, reason) = (1, spare - 1, "You only need one");
                    }
                    else reason = held == 1 ? "You only need one" : $"You only need {N(held)}";
                }
                else if (use is null && spare > 0)
                    reason = held > 0 ? $"More than you still need ({N(held)})" : lk.Index.UsesOf(id).Any() ? Done(id) : "Nothing in the game uses it right now";

                // What you'd need or use again anyway: sell it only when it's as quick to get back as the gold is to earn.
                if (!gearLike && !quest && (use is not null || held > 0) && !running.Contains(id) && Back(id, count, rate) is { } hours)
                {
                    back = hours;
                    if (count * price >= TooLittle && hours <= earn * SameEffort) (held, spare, reason) = (0, count, "You can get them back as fast as you'd earn the gold");
                }
                if (use is not null && spare > 0 && !gearLike && held < count && reason is null)
                {
                    why.Add(new KeepReasonDto("use", use, null));
                    (held, spare) = (count, 0);
                }
                // Not worth splitting a stack over.
                if (held > 0 && spare > 0 && spare * price < TooLittle) (held, spare) = (count, 0);
                var chip = lk.Ref("Item", id);
                // Nothing to spend it on yet, but the game is still in early access.
                if (held == 0 && use is null && !gearLike && !lk.Index.UsesOf(id).Any(e => Open(e.SourceType, e.SourceId)))
                {
                    later.Add(new LaterItemDto(chip, count, count * price));
                    continue;
                }
                if (spare > 0) sell.Add(new SellItemDto(chip, spare, count, spare * price, reason ?? "Nothing in the game uses it right now", Cooked(id, price), back, earn));
                if (held > 0) keep.Add(new KeepItemDto(chip, held, count, held * price, why, back, earn));
            }
            return new SellDto(sell.Sum(s => s.Gold), rate, gold?.GpRow?.Name, sell.OrderByDescending(s => s.Gold).ToList(), later.OrderByDescending(x => x.Gold).ToList(), keep.OrderByDescending(k => k.Gold).ToList());
        }

        /// <summary>What the action you're doing right now uses up.</summary>
        private HashSet<string> Running() =>
            v.Doing?.Invoke() is { Entity: { } entity, Action: { } action } && calc.SkillKey(entity) is { } key && calc.SourceType(key) is { } type
                ? Inputs(type, action).Select(i => i.Item).ToHashSet(StringComparer.Ordinal) : [];

        /// <summary>Why everything an item is used for is behind you: what it was mostly for.</summary>
        private string Done(string item)
        {
            var uses = lk.Index.UsesOf(item).ToList();
            foreach (var e in uses.Where(e => e.SourceType is "FiremakingRecipe" or "CookingRecipe" or "ArtisanRecipe" or "HerbloreRecipe" or "HuntingAnimal"))
                if (lk.Skills.SkillOf(e.SourceType, e.SourceId) is { } skill && calc.SkillKey(skill) is { } key)
                    return Level(skill) >= MaxLevel ? $"You've made what it's for, and {Skills.Name(skill)} is maxed"
                        : Now(key).XpRow is { } best ? $"You've made what it's for, and {best.Name} trains {Skills.Name(skill)} faster" : "You've made everything it's for";
            return uses.All(e => e.SourceType == "Quest") ? "Only for a quest you've finished" : "You have everything it's for";
        }

        /// <summary>What a fish or cut of meat sells for once it's cooked, when cooking is all that's done to it.</summary>
        private string? Cooked(string item, double price)
        {
            foreach (var e in lk.Index.UsesOf(item).Where(e => e.SourceType == "CookingRecipe"))
                if (Inputs(e.SourceType, e.SourceId).Select(i => i.Item).Distinct().Count() == 1 && lk.Index.MainOutputOf(e.SourceType, e.SourceId) is { } cooked && v.Sell(cooked) is > 0 and var then)
                {
                    int level = Table("cooking")?.Rows.FirstOrDefault(r => r.Id == e.SourceId)?.LevelRequired ?? 1;
                    double each = then * OutputOf(e.SourceType, e.SourceId) / Math.Max(1, e.Quantity ?? 1);
                    string needs = level > Level("MelvorBase:Cooking") ? $", and it takes Cooking {level}" : "";
                    return each <= price ? $"Raw pays more: {N(price)} each, {N(each)} cooked" : $"Cooked, they sell for {N(each)} instead of {N(price)}{needs}";
                }
            return null;
        }
    }
}
