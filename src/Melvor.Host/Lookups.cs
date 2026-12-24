using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Melvor.Core.Data;
using Melvor.Core.Index;

namespace Melvor.Host;

/// <summary>Shared, read-only helpers over the loaded data (built once per host).</summary>
internal sealed partial class Lookups(GameData data, ReverseIndex index)
{
    public GameData Data { get; } = data;
    public ReverseIndex Index { get; } = index;
    public Skills Skills { get; } = new(data, index);
    public EffectText Effects { get; } = new(data, data.PackageRoots);
    private Locations? _locations;
    public Locations Locations => _locations ??= new Locations(Data, Index, Skills);
    private QuestNeeds? _questNeeds;
    public QuestNeeds QuestNeeds => _questNeeds ??= new QuestNeeds(this);

    public ObjectRefDto Ref(string type, string id)
    {
        var o = Data.Get(type, id);
        return new ObjectRefDto(id, type, o?.DisplayName ?? Skills.Name(id), o?.Icon);
    }

    /// <summary>Name of the object of a known type; ids repeat across types ("Normal" is a damage type and a bonfire).</summary>
    /// <summary>
    /// What the save still needs to unlock an equipment or toolbelt slot (its UnlockRequirements, e.g. "Crafting
    /// level 150"), or null when it is unlocked, has no requirements, or there is no save.
    /// </summary>
    public string? SlotLocked(GameObject slot, Melvor.Core.Progress.PlayerState? state) =>
        state is not null && slot.Json.TryGetProperty("UnlockRequirements", out var u) && u.ValueKind == JsonValueKind.Array
            && state.AllMet(u) == false
            ? Skills.DescribeRequirements(slot) ?? "Locked" : null;

    public string NameOf(string type, string id) => Data.Get(type, id)?.DisplayName ?? NameOf(id);

    /// <summary>Name of any object with this id (types unknown), else the bare id.</summary>
    public string NameOf(string id) => Data.ById(id).Select(o => o.DisplayName).FirstOrDefault(n => n is not null) ?? Skills.Name(id);

    [GeneratedRegex(@"\[/?[a-zA-Z]+(=[^\]]*)?\]")]
    private static partial Regex BbCode();

    /// <summary>Game descriptions use BBCode ([b], [color=orange]); the UI shows plain text.</summary>
    public static string? PlainText(string? s) => s is null ? null : BbCode().Replace(s, "").Trim();

    /// <summary>Formats a combat stat value with its NumberFormat ("{0:N0}", "{0:P0}", "{0:intervaltime:}").</summary>
    public string FormatStat(string statId, double value)
    {
        string fmt = Data.Get("CombatStat", statId) is { } s && s.Json.TryGetProperty("NumberFormat", out var f) && f.GetString() is { } x ? x : "{0:N0}";
        var inv = CultureInfo.InvariantCulture;
        string sign = value > 0 ? "+" : "";
        if (fmt.Contains("intervaltime")) return (value / 1000).ToString("0.##", inv) + "s";
        if (fmt.Contains(":P")) return sign + (value * 100).ToString("0.##", inv) + "%";
        return sign + value.ToString("N0", inv);
    }

    public IReadOnlyList<StatDto> Stats(JsonElement statsBlock) =>
        statsBlock.ValueKind == JsonValueKind.Object && statsBlock.TryGetProperty("Stats", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray()
                .Where(s => s.TryGetProperty("Stat", out var id) && id.ValueKind == JsonValueKind.String && s.TryGetProperty("Value", out var v) && v.ValueKind == JsonValueKind.Number)
                .Select(s =>
                {
                    string id = s.GetProperty("Stat").GetString()!;
                    double v = s.GetProperty("Value").GetDouble();
                    var stat = Data.Get("CombatStat", id);
                    string category = stat is not null && stat.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? NameOf(cat) : "Other";
                    return new StatDto(id, stat?.DisplayName ?? Skills.Humanize(id), category, v, FormatStat(id, v));
                }).ToList()
            : [];

    public IReadOnlyList<IReadOnlyList<string>> LocationsOf(string sourceType, string sourceId) => Locations.PathsOf(sourceType, sourceId);

    public static EffectLineDto Line(EffectLine l) =>
        new(l.Text, l.Refs.Select(r => new EffectRefDto(r.Id, r.Name, r.Icon, r.Description, r.Positive)).ToList());

    public IReadOnlyList<EffectLineDto> Lines(System.Text.Json.JsonElement bonuses, bool sayWho = false) =>
        Effects.Bonuses(bonuses, sayWho).Select(Line).ToList();
}
