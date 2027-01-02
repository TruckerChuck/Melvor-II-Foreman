using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>A skill that gained XP, and its level before and now.</summary>
public sealed record ReportLevelDto(ObjectRefDto Skill, int From, int To, double Xp);

public sealed record ReportGainDto(ObjectRefDto Item, double Quantity);

/// <summary>
/// What changed in the save since a moment (UTC): skills trained, those with the most levels first, items found for the first time, and what the bank has
/// more of, worth the most first. Until: when the save that says so was written.
/// </summary>
public sealed record ReportDto(DateTime Since, DateTime Until, IReadOnlyList<ReportLevelDto> Levels, IReadOnlyList<ObjectRefDto> Found, IReadOnlyList<ReportGainDto> Gains);

/// <summary>
/// "While you were away". It remembers how the character was, in a file of the app's own, when a list was sent to the game or the last report was read, and
/// says what is different now.
/// </summary>
internal sealed class ReportView(Lookups lk, SaveWatcher? save, string folder)
{
    /// <summary>A character at one moment.</summary>
    internal sealed record Moment(DateTime At, Dictionary<string, double> Xp, Dictionary<string, long> Bank, List<string> Found);

    private const int Shown = 8;
    private readonly object _gate = new();
    private (string File, Moment Then)? _kept;

    /// <summary>Null: no save, or nothing to compare with yet (this one is remembered then).</summary>
    public ReportDto? Get()
    {
        lock (_gate)
        {
            if (Now() is not var (file, now)) return null;
            if (Then(file) is not { } then || then.At > now.At) { Keep(file, now); return null; }
            return Compare(then, now);
        }
    }

    /// <summary>From here on: you read it, or sent a new list.</summary>
    public void Mark()
    {
        lock (_gate)
            if (Now() is var (file, now)) Keep(file, now);
    }

    internal ReportDto Compare(Moment then, Moment now)
    {
        var levels = now.Xp.Select(x => (Skill: x.Key, Was: then.Xp.GetValueOrDefault(x.Key), Is: x.Value)).Where(x => x.Is - x.Was >= 1)
            .Select(x => new ReportLevelDto(new ObjectRefDto(x.Skill, "Skill", Skills.Name(x.Skill), Skills.Icon(x.Skill)), ExperienceTable.LevelFromXp(x.Was), ExperienceTable.LevelFromXp(x.Is), x.Is - x.Was))
            .OrderByDescending(l => l.To - l.From).ThenByDescending(l => l.Xp).ToList();
        var known = then.Found.ToHashSet(StringComparer.Ordinal);
        var found = now.Found.Where(i => !known.Contains(i) && lk.Data.Get("Item", i) is not null).Select(i => lk.Ref("Item", i)).OrderByDescending(i => MoneyView.SellGp(lk.Data, i.Id)).ToList();
        var isNew = found.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var gains = now.Bank.Select(b => (Item: b.Key, More: b.Value - then.Bank.GetValueOrDefault(b.Key))).Where(b => b.More > 0 && !isNew.Contains(b.Item) && lk.Data.Get("Item", b.Item) is not null)
            .OrderByDescending(b => b.More * MoneyView.SellGp(lk.Data, b.Item)).ThenByDescending(b => b.More).Take(Shown).Select(b => new ReportGainDto(lk.Ref("Item", b.Item), b.More)).ToList();
        return new ReportDto(then.At, now.At, levels, found, gains);
    }

    /// <summary>The save as it is now, and the file for its character.</summary>
    private (string File, Moment Now)? Now()
    {
        if (save?.Current is not { } s || save.WrittenAtUtc is not { } at) return null;
        string who = s.Header.Uuid is { } id && id != Guid.Empty ? id.ToString("N") : string.Concat((s.Header.CharacterName ?? "").Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
        return (Path.Combine(folder, $"since-{who}.json"), new Moment(at, new Dictionary<string, double>(s.ReadExperience(), StringComparer.Ordinal), new Dictionary<string, long>(save.Bank, StringComparer.Ordinal), [.. save.Found]));
    }

    private Moment? Then(string file)
    {
        if (_kept is { } k && k.File == file) return k.Then;
        try
        {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Moment>(File.ReadAllText(file)) is not { Xp: not null, Bank: not null, Found: not null } then) return null;
            _kept = (file, then);
            return then;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Keep(string file, Moment now)
    {
        _kept = (file, now);
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(now));
            File.Move(file + ".new", file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only for as long as the app is open, then */ }
    }
}
