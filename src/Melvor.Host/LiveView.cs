using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// The Live & Stats workspace: what the save says the player is doing right now, the calculator row
/// for that one action, time to the next level, the pets (with the live drop odds) and the openable
/// items (times opened and the odds of having seen each of their drops).
/// </summary>
internal sealed class LiveView(Lookups lk, SaveWatcher? save)
{
    public CalcView? Calc { get; set; }
    public CombatView? Combat { get; set; }

    private GameData Data => lk.Data;

    public LiveDto? Get()
    {
        var current = save?.Current;
        if (current is null) return null;
        var header = current.Header;
        var state = new PlayerState(current, lk.Data);
        // Idle character: no activity, but the pet and openable collections still apply.
        if (string.IsNullOrEmpty(header.ActiveEntityName))
            return new LiveDto(null, "Idle", null, null, null, null, "idle", null, 0, 0, null, null, null,
                [], Pets(state, new Dictionary<string, double>()), null, Openables(current), null,
                Auroras.Live(lk, current, state, null), save?.WrittenAtUtc);

        var entityId = ResolveEntity(header.ActiveEntityName, header.ActiveEntityIcon);
        string entityName = entityId is null ? header.ActiveEntityName : Skills.Name(entityId);
        string kind = entityId == "MelvorBase:Combat" ? "combat" : entityId is not null ? "skill" : "other";

        CalcRowDto? activity = null;
        string? skillKey = null;
        double? xpPerHour = null;
        string? activityNote = null;
        string? actionId = null, actionIcon = StripRes(header.ActiveActionIcon);

        // XP per hour by skill entity: the active skill, or every skill a combat fight trains.
        var xpRates = new Dictionary<string, double>(StringComparer.Ordinal);
        List<LiveSkillXpDto>? skillXp = null;

        if (entityId == CombatFight.Entity && Combat is not null)
        {
            // The save's "active action" in combat is the enemy being fought.
            var fight = Combat.Live(header.ActiveActionName, StripRes(header.ActiveActionIcon));
            if (fight is null)
                activityNote = $"No rates: \"{header.ActiveActionName}\" isn't an enemy or a dungeon the combat calculator knows.";
            else
            {
                var row = fight.Row;
                actionId = row.Id;
                actionIcon = row.Icon ?? actionIcon;
                xpPerHour = row.Values.GetValueOrDefault("xp");
                var costs = new List<ItemRateDto>();
                if (fight.Food is { } food && fight.FoodPerHour > 0)
                    costs.Add(new ItemRateDto(lk.Ref("Item", food), fight.FoodPerHour, 1, 1, "eaten"));
                costs.AddRange(row.Used);
                if (row.Values.GetValueOrDefault("prayer") is { } pp and > 0)
                    costs.Add(new ItemRateDto(lk.Ref("Currency", "MelvorBase:PrayerPoints"), pp, 1, 1, "prayers"));
                // GP is a currency, so the All enemies drop list (items only) leaves it out.
                var gives = new List<ItemRateDto>();
                if (row.Values.GetValueOrDefault("gp") is { } gp and > 0)
                    gives.Add(new ItemRateDto(lk.Ref("Currency", "MelvorBase:GoldPieces"), gp, 1, 1, "drop"));
                gives.AddRange(row.Drops);
                activity = new CalcRowDto(row.Id, row.Name, row.Icon, row.Area, 0, null, true, row.Values, gives, costs,
                    row.Breakdown, Risk: row.Risk);
                foreach (var (skill, rate) in fight.XpBySkill) if (rate > 0) xpRates[skill] = rate;
                skillXp = xpRates.OrderByDescending(kv => kv.Value).Select(kv =>
                {
                    int lv = state.Level(kv.Key);
                    double have = state.Xp.GetValueOrDefault(kv.Key);
                    double toNext = Math.Max(0, ExperienceTable.XpForLevel(lv + 1) - have);
                    return new LiveSkillXpDto(kv.Key, Skills.Name(kv.Key), Skills.Icon(kv.Key), lv, have, kv.Value, toNext / kv.Value);
                }).ToList();
                if (row.Risk is "deadly") activityNote = "This fight can kill you at your current gear and food.";
            }
        }
        else if (entityId is not null && Calc is not null && Calc.SkillKey(entityId) is { } key)
        {
            skillKey = key;
            var table = Calc.Table(key, new Dictionary<string, string?>());
            activity = FindActivity(table, key, header.ActiveActionName, current);
            if (activity is not null)
            {
                xpPerHour = activity.Values.TryGetValue("xp", out var x) ? x : null;
                actionId = activity.Id;
                if (key == "astrology")
                    activityNote = NextNodeNote(activity);
            }
        }

        if (entityId is not null && entityId != CombatFight.Entity && xpPerHour is { } skillRate and > 0) xpRates[entityId] = skillRate;

        // Time to the next level from this activity's XP rate (combat: per skill, in SkillXp).
        int level = entityId is null ? 0 : state.Level(entityId);
        double xp = entityId is null ? 0 : state.Xp.GetValueOrDefault(entityId);
        double? hoursToNext = null;
        if (entityId is not null && entityId != CombatFight.Entity && xpPerHour is { } xph and > 0)
        {
            double toNext = ExperienceTable.XpForLevel(level + 1) - xp;
            hoursToNext = Math.Max(0, toNext) / xph;
        }

        return new LiveDto(
            entityId, entityName, StripRes(header.ActiveEntityIcon),
            actionId, header.ActiveActionName, actionIcon, kind,
            skillKey, level, xp, xpPerHour, hoursToNext, activityNote,
            Loadout(current, entityId), Pets(state, xpRates), activity, Openables(current), skillXp,
            Auroras.Live(lk, current, state, entityId), save?.WrittenAtUtc);
    }

    /// <summary>
    /// The calculator row for what the save says the player is doing. Agility is special: the save's
    /// "active action" is the course (CurrentDescription = the course), while the calculator rows are
    /// per path, so read the exact course + path from the agility Action component and match by id.
    /// </summary>
    private CalcRowDto? FindActivity(CalcTableDto? table, string key, string activeActionName, SaveFile save)
    {
        if (table is null) return null;
        if (key == "agility")
        {
            var (course, path) = save.ReadAgilityCurrentPath();
            if (course is not null && path is not null)
            {
                string full = $"{course}/{path}";
                var exact = table.Rows.FirstOrDefault(r => r.Id == full);
                if (exact is not null) return exact;
            }
            if (course is not null)
                return table.Rows.FirstOrDefault(r => r.Id.StartsWith(course + "/", StringComparison.Ordinal));
            return null;
        }
        return table.Rows.FirstOrDefault(r => NameMatches(r.Name, activeActionName)
            || r.Id.EndsWith(":" + activeActionName, StringComparison.Ordinal));
    }

    private static string? NextNodeNote(CalcRowDto row)
    {
        double? next = row.Values.TryGetValue("next", out var n) ? n : null;
        double? major = row.Values.TryGetValue("nextmajor", out var m) ? m : null;
        if (next is null && major is null) return null;
        var parts = new List<string>();
        if (next is { } a) parts.Add($"next node in {Hours(a)}");
        if (major is { } b) parts.Add($"next major in {Hours(b)}");
        return string.Join(" · ", parts);
    }

    private static string Hours(double h) => h < 1 ? $"{Math.Round(h * 60)} min" : h < 48 ? $"{h:0.#} h" : $"{h / 24:0.#} d";

    private IReadOnlyList<ObjectRefDto> Loadout(SaveFile save, string? entityId)
    {
        var list = new List<ObjectRefDto>();
        if (entityId == "MelvorBase:Combat")
        {
            if (save.ReadEquipment() is { } eq)
                // A two-handed weapon also stands in the slot it blocks.
                foreach (var s in eq.Slots.Where(s => s.ItemId is not null && !s.IsOccupied))
                    list.Add(lk.Ref("Item", s.ItemId!));
        }
        else if (entityId is not null && save.ReadToolbelts().TryGetValue(entityId, out var belt))
            foreach (var (_, v) in belt) list.Add(lk.Ref("Item", v.Item));
        return list;
    }

    /// <param name="xpRates">XP per hour by skill entity for what the player is doing now.</param>
    private IReadOnlyList<LivePetDto> Pets(PlayerState state, IReadOnlyDictionary<string, double> xpRates)
    {
        var result = new List<LivePetDto>();
        foreach (var pet in Data.OfType("Pet"))
        {
            bool obtained = state.Pets.Contains(pet.Id);
            var (triggerEntity, scaleFactor) = TriggerOf(pet.Json);

            // Drop odds per hour for the current activity (the pets of the skills being trained).
            double? perHour = null;
            if (!obtained && triggerEntity is not null && scaleFactor > 0
                && xpRates.TryGetValue(triggerEntity, out var xph) && xph > 0)
                perHour = xph / scaleFactor;

            // Cumulative odds at the player's current total XP in that skill: P(have) = 1 − e^(−X/SF).
            double? chanceHave = null, chanceMissing = null;
            if (triggerEntity is not null && scaleFactor > 0
                && state.Xp.TryGetValue(triggerEntity, out var totalXp) && totalXp >= 0)
            {
                chanceMissing = Math.Exp(-totalXp / scaleFactor);
                chanceHave = 1 - chanceMissing;
            }

            result.Add(new LivePetDto(pet.Id, pet.DisplayName ?? Skills.Name(pet.Id), pet.Icon, obtained, perHour,
                chanceHave, chanceMissing, pet.Json.TryGetProperty("Bonuses", out var b) ? lk.Lines(b) : []));
        }
        return result.OrderByDescending(p => p.Obtained).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Every openable item (chests, geodes, bird nests, survey findings…) with how many the player has
    /// opened and, per possible drop, the odds of having seen it by now. ItemOpeningComponent.OpenItem:
    /// each opening rolls the weighted DropTable once and grants every AlwaysDrops entry, so a drop with
    /// per-opening chance p has P(seen in n openings) = 1 − (1 − p)^n.
    /// </summary>
    private IReadOnlyList<LiveOpenableDto> Openables(SaveFile current)
    {
        var opened = current.ReadOpenedItems();
        var found = current.ReadFoundItems();
        var bank = save?.Bank;
        var result = new List<LiveOpenableDto>();
        foreach (var item in Data.OfType("Item"))
        {
            if (!item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != System.Text.Json.JsonValueKind.Object
                || !caps.TryGetProperty("MelvorBase:Openable", out _))
                continue;
            var edges = lk.Index.Outgoing(item.Id)
                .Where(e => e.SourceType == "Item" && e.Role.IsSource() && e.Path.Contains("Openable", StringComparison.Ordinal)
                    && e.TargetType is not null)
                .ToList();
            if (edges.Count == 0) continue;
            double n = opened.GetValueOrDefault(item.Id);

            // The same item can sit in the table more than once (different quantities): one roll, so
            // its per-opening chance is the sum of its entries' shares.
            var drops = edges
                .GroupBy(e => (Type: e.TargetType!, e.TargetId, Fixed: e.Path.Contains("AlwaysDrops", StringComparison.Ordinal)))
                .Select(g =>
                {
                    double p = g.Key.Fixed ? 1 : Math.Min(1, g.Sum(e => e.Chance ?? 0));
                    double? min = g.Min(e => e.Quantity ?? e.MinQuantity);
                    double? max = g.Max(e => e.Quantity ?? e.MaxQuantity ?? e.MinQuantity);
                    double avgQty = g.Sum(e => (e.Chance ?? 1) * ((e.Quantity ?? ((e.MinQuantity ?? 1) + (e.MaxQuantity ?? e.MinQuantity ?? 1)) / 2)))
                        / Math.Max(1e-12, g.Sum(e => e.Chance ?? 1));
                    double missing = n <= 0 ? 1 : Math.Pow(1 - p, n);
                    bool? isFound = g.Key.Type == "Item" ? found.Contains(g.Key.TargetId) : null;
                    return new LiveOpenableDropDto(lk.Ref(g.Key.Type, g.Key.TargetId), min, max == min ? null : max,
                        g.Key.Fixed ? null : p, g.Key.Fixed, isFound, n * p * avgQty, 1 - missing, missing);
                })
                .OrderByDescending(d => d.Fixed).ThenByDescending(d => d.Chance ?? 1)
                .ThenBy(d => d.Ref.Name, StringComparer.Ordinal)
                .ToList();

            result.Add(new LiveOpenableDto(item.Id, item.DisplayName ?? lk.NameOf(item.Id), item.Icon, n,
                bank?.GetValueOrDefault(item.Id) ?? 0, drops));
        }
        return result.OrderByDescending(o => o.Opened).ThenBy(o => o.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>The skill entity and scale factor a ChancePerExperience pet listens to, or (null, 0).</summary>
    private static (string? Entity, double ScaleFactor) TriggerOf(System.Text.Json.JsonElement pet)
    {
        if (pet.TryGetProperty("Trigger", out var trig) && trig.ValueKind == System.Text.Json.JsonValueKind.Object
            && trig.TryGetProperty("Data", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Object
            && d.TryGetProperty("Component", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
            && c.TryGetProperty("Entity", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String
            && d.TryGetProperty("ScaleFactor", out var sf) && sf.ValueKind == System.Text.Json.JsonValueKind.Number)
            return (e.GetString(), sf.GetDouble());
        return (null, 0);
    }

    private string? ResolveEntity(string name, string? icon)
    {
        icon = StripRes(icon);
        foreach (var cfg in Data.OfType(GameData.EntityConfigType))
        {
            if (Skills.Name(cfg.Id) == name || (icon is not null && Skills.Icon(cfg.Id) == icon)) return cfg.Id;
        }
        return null;
    }

    /// <summary>Icon path with the Godot "res://" prefix removed, as the icon cache keys it.</summary>
    internal static string? StripRes(string? icon) =>
        icon is not null && icon.StartsWith("res://", StringComparison.Ordinal) ? icon["res://".Length..] : icon;

    private static bool NameMatches(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
