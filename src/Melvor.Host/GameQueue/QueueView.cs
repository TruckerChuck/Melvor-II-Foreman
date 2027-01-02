using System.Text.Json;
using System.Text.Json.Serialization;
using Melvor.Core.Saves;

namespace Melvor.Host.GameQueue;

/// <summary>
/// One thing for the queue in the game to do. Skill: a calculator key; Row: its row; Stop: "xp" or "level" (Amount), "gain" (Amount more of Item in
/// the bank), "actions" (Amount times) or "out" (until the materials are out). Makes: with "xp", also that many of Item. Needs: the earlier steps
/// (by index) that get what this one uses. Until: the same in words. Fight: not a skill's row but a monster ("enemy"), a "dungeon" or a Slayer
/// master's tasks ("slayer"), whose id is Row; "actions" then counts kills, runs or tasks, and "level" is the level of the skill it Trains. Then: for
/// when the plan is done. Set: what the queue puts on for the fight (null: it's fought in what you wear). Goal: the Planner's goal it is for, to show the list by. Area, Safe and Risky are filled in here, from <see cref="QueueFightDto"/>.
/// Sets: for a master, what each of its monsters is fought in, by its id (one that isn't in it: Set).
/// Tasks: the guild tasks it is for: it goes on until the game calls them done (OnlyTasks: and no longer), unless Tries actions in a row did nothing for them.
/// Bait, Trap: for Hunting, only with the animal's bait, and with this trap (null: trapless where it's unlocked).
/// Group: the line of Foreman's list it belongs to; Limit: the hours all steps of that line get together before it moves on (0: as long as it takes).
/// Tools: what the queue puts on the skill's toolbelt first (see <see cref="NextView.ToolsFor"/>).
/// </summary>
public sealed record QueueStepDto(string Skill, string Row, string Name, string Stop, double Amount, string? Item = null, string? Until = null, double Hours = 0,
    double? Makes = null, IReadOnlyList<int>? Needs = null, string? Fight = null, string? Trains = null, bool Then = false,
    string? Area = null, IReadOnlyList<QueueNamedDto>? Safe = null, IReadOnlyList<QueueNamedDto>? Risky = null, string? Goal = null, QueueOutfitDto? Set = null,
    IReadOnlyList<string>? Tasks = null, bool OnlyTasks = false, int Tries = 0, bool Bait = false, string? Trap = null,
    IReadOnlyDictionary<string, QueueOutfitDto>? Sets = null, string? Group = null, double Limit = 0, IReadOnlyList<QueueWornDto>? Tools = null);

/// <summary>What to wear in a fight: every slot you can use (Id null: nothing), the attack style and the spell.</summary>
public sealed record QueueOutfitDto(IReadOnlyList<QueueWornDto> Gear, string? Stance, string? Spell, string? StanceName = null, string? SpellName = null);

/// <summary>Stack: used up (arrows).</summary>
public sealed record QueueWornDto(string Slot, string? Id, string Name = "", bool Stack = false, string? Icon = null);

/// <summary>Stack: worn, and used up (arrows).</summary>
public sealed record QueueNamedDto(string Id, string Name, bool Stack = false);

public sealed record QueueSendDto(string Title, IReadOnlyList<QueueStepDto> Steps, bool KeepGoing = true);

public sealed record QueuePowerDto(bool On);

/// <summary>
/// The queue in the game. State: see <see cref="QueueInstaller.State"/>, or "unsupported" (no game folder). Playing: the game is running with it now.
/// CanDress: the queue in the game can put a set on; CanSwap: another one for each Slayer task, and fill up the arrows you wear.
/// CanLimit: it can move on when a line has had its time; CanTools: it can put tools and potions on.
/// Doing: what it last said it does (null: nothing yet) and when, with Taken: whether that's the queue sent last. List: the queue sent last.
/// Clearing: it was cleared here, and the game doesn't know yet, because it isn't open.
/// </summary>
public sealed record QueueDto(string State, bool Playing, QueueDoingDto? Doing, QueueListDto? List = null, bool CanDress = false, bool CanSwap = false,
    bool CanLimit = false, bool CanTools = false, bool Clearing = false);

/// <summary>TookOff: gear a fight still to come counts on and that you no longer wear. PutsBack: the queue in the game puts it back on for that; an older one, or without all of it in the bank, leaves the fight out. Short: goals it is through with that the game doesn't call done, and what they miss.</summary>
public sealed record QueueListDto(string Title, IReadOnlyList<QueueLineDto> Steps, IReadOnlyList<string>? TookOff = null, bool PutsBack = false, IReadOnlyDictionary<string, string>? Short = null);

/// <summary>Feeds: a later step uses what this one gets, so that one's end says whether it was enough.</summary>
public sealed record QueueLineDto(string Name, string? Until, double Hours, string? Goal, bool Then, bool Feeds = false, string? Group = null, double Limit = 0);

/// <summary>Ended: of the steps behind it, why each ended early (null: it's done), and Times: when, by the game's time. Notes: what didn't go as the list says but stopped nothing.</summary>
public sealed record QueueDoingDto(string State, string Title, string Text, int At, int Count, double Share, string? Character, bool Taken, string? Then = null, IReadOnlyList<string?>? Ended = null, DateTime Written = default,
    DateTime? Began = null, IReadOnlyList<DateTime>? Times = null, IReadOnlyList<string>? Notes = null);

/// <summary>Sends plans to the queue in the game (queue.json) and reads how it is getting on (status.json), both in Foreman's own folder.</summary>
internal sealed class QueueView(string? gameDir, SaveWatcher? save, string folder)
{
    private readonly QueueInstaller? _installer = gameDir is not null && Built() is { } dll ? new QueueInstaller(gameDir, dll) : null;
    private readonly object _gate = new();
    /// <summary>Whether a fight can be left to the queue (null: no such fight), and what you wear.</summary>
    public Func<string, string, QueueOutfitDto?, IReadOnlyDictionary<string, QueueOutfitDto>?, QueueFightDto?>? Fight { get; init; }
    /// <summary>A set with everything looked up (null in: what you wear; null out: you don't have it all).</summary>
    public Func<QueueOutfitDto?, QueueOutfitDto?>? Set { get; init; }
    public Func<IReadOnlyList<(string Id, string Name, bool Stack)>>? Gear { get; init; }
    /// <summary>What a goal of the Planner, by its name, still misses for the game to call it done (null: nothing that's known of).</summary>
    public Func<string, string?>? Misses { get; init; }

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MelvorIIForeman", "queue");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The queue's DLL, built into the app (see mod/ForemanQueue/README.md).</summary>
    internal static byte[]? Built()
    {
        using var s = typeof(QueueView).Assembly.GetManifestResourceStream("Melvor.Host.ForemanQueue.dll");
        if (s is null) return null;
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    private sealed record Status(string? PlanId, string? Title, string? State, string? Text, int At, int Count, double Share, string? Character, DateTime Written, string? Then = null, IReadOnlyList<string?>? Ended = null,
        DateTime? Began = null, IReadOnlyList<DateTime>? Times = null, IReadOnlyList<string>? Notes = null);

    public QueueDto Get()
    {
        lock (_gate)
        {
            string state;
            try { state = _installer?.State() ?? "unsupported"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { state = "missing"; }
            var s = Read<Status>("status.json");
            bool playing = s is not null && DateTime.UtcNow - s.Written.ToUniversalTime() < TimeSpan.FromSeconds(15);
            var sent = Read<Sent>("queue.json");
            bool dress = state == "on" || (state == "older" && CanDress), swap = state is "on" or "older" && CanSwap, limit = state is "on" or "older" && CanLimit, tools = limit && CanTools;
            // Cleared: the game knows as soon as it is open.
            if (sent is { Steps.Count: 0 }) return new QueueDto(state, playing, null, null, dress, swap, limit, tools, s?.PlanId is not null);
            return new QueueDto(state, playing, s is { PlanId: { } id, State: { } doing }
                ? new QueueDoingDto(doing, s.Title ?? "", s.Text ?? "", s.At, s.Count, s.Share, s.Character, sent is null || sent.Id == id, s.Then, s.Ended, s.Written.ToUniversalTime(),
                    s.Began?.ToUniversalTime(), s.Times?.Select(t => t.ToUniversalTime()).ToList(), s.Notes)
                // The game never had a list, or has none now: this one waits for it.
                : sent is not null && (s is null || File.GetLastWriteTimeUtc(Path.Combine(folder, "queue.json")) > s.Written.ToUniversalTime()) ? new QueueDoingDto("idle", sent.Title, "", 0, 0, 0, null, false) : null,
                sent is null ? null : new QueueListDto(sent.Title, Lines(sent.Steps),
                    TookOff(sent, s?.PlanId == sent.Id ? s : null), sent.Set is not null && _installer?.Installed >= new Version(1, 2, 1) && Set?.Invoke(sent.Set) is not null, s?.PlanId == sent.Id ? Short(sent, s.At) : null), dress, swap, limit, tools);
        }
    }

    private static List<QueueLineDto> Lines(IReadOnlyList<QueueStepDto> steps)
    {
        var used = steps.SelectMany(s => s.Needs ?? []).ToHashSet();
        return steps.Select((x, i) => new QueueLineDto(x.Name, x.Until, x.Hours, x.Goal, x.Then, used.Contains(i), x.Group, x.Limit)).ToList();
    }

    private Dictionary<string, string>? Short(Sent sent, int at)
    {
        var through = sent.Steps.Take(at).Select(s => s.Goal).OfType<string>().Except(sent.Steps.Skip(at).Select(s => s.Goal).OfType<string>(), StringComparer.Ordinal)
            .Select(g => (Goal: g, Why: Misses?.Invoke(g))).Where(x => x.Why is not null).ToDictionary(x => x.Goal, x => x.Why!, StringComparer.Ordinal);
        return through.Count > 0 ? through : null;
    }

    /// <summary>What is left of the list sent last, and how far the first step of that is. Empty when there's none, or the game is done with it.</summary>
    public (IReadOnlyList<QueueStepDto> Steps, double Share) Left()
    {
        lock (_gate)
        {
            if (Read<Sent>("queue.json") is not { } sent) return ([], 0);
            var now = Read<Status>("status.json");
            if (now?.PlanId != sent.Id) return (sent.Steps, 0);
            return now.State is "running" or "paused" ? (sent.Steps.Skip(now.At).ToList(), now.Share) : ([], 0);
        }
    }

    /// <summary>What you took off since the list was sent, when a fight that has no set of its own is still to come. With a set on it's the queue that changed it.</summary>
    private List<string>? TookOff(Sent sent, Status? now)
    {
        int at = now is null ? 0 : now.Then is not null ? sent.Steps.Count : now.At;
        if (!sent.Steps.Skip(at).Any(s => s.Fight is not null && s.Set is null && s.Sets is null) || sent.Steps.Take(at + 1).Any(s => s.Set is not null || s.Sets is not null)) return null;
        var worn = Gear?.Invoke().Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        return worn is not { Count: > 0 } ? null : sent.Gear.Where(g => !g.Stack && !worn.Contains(g.Id)).Select(g => g.Name).ToList() is { Count: > 0 } off ? off : null;
    }

    /// <summary>Whether the queue in the game knows how to put a set on.</summary>
    private bool CanDress => _installer?.Installed is { } v && v >= new Version(1, 2, 0);

    /// <summary>Whether it can change sets between two Slayer tasks, and go back for food, arrows and runes in a fight.</summary>
    private bool CanSwap => _installer?.Installed is { } v && v >= new Version(1, 3, 0);

    /// <summary>Whether it can move on when a line of the list has had its time.</summary>
    private bool CanLimit => _installer?.Installed is { } v && v >= new Version(1, 4, 0);

    /// <summary>Whether it can fill a toolbelt, in this version of the game.</summary>
    private bool CanTools
    {
        get
        {
            try { return CanLimit && _installer!.HasToolbelt(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException) { return false; }
        }
    }

    /// <summary>Whether arrows from the bank go on with the ones you wear already (a queue that isn't there yet will be new).</summary>
    public bool FillsUp => _installer?.Installed is null || CanSwap;

    public string? Power(bool on)
    {
        lock (_gate)
        {
            if (_installer is null) return "The game's folder wasn't found.";
            return on ? _installer.TurnOn() : _installer.TurnOff();
        }
    }

    private const string CombatEntity = "MelvorBase:Combat";

    private sealed record Sent(int V, string Id, string Title, string? Character, bool Start, bool KeepGoing, IReadOnlyList<QueueStepDto> Steps, IReadOnlyList<QueueNamedDto> Gear, QueueOutfitDto? Set = null);

    /// <summary>Null when sent, else why not. The game takes it within a second, or when it is next started.</summary>
    public string? Send(QueueSendDto plan)
    {
        if (plan.Steps is not { Count: > 0 and <= 500 }) return "There's nothing in it the queue can do.";
        if (plan.Steps.Any(s => s.Limit != 0) && !CanLimit) return "The queue in your game can't keep to a time limit yet. Close the game and update it first.";
        if (plan.Steps.Any(s => !double.IsFinite(s.Limit) || s.Limit is < 0 or >= 1000)) return "That time limit can't be used.";
        bool tools = CanTools;
        var steps = new List<QueueStepDto>();
        foreach (var s in plan.Steps)
        {
            if (s.Fight is { } kind)
            {
                // Looked at again here: what the page showed can be from before you changed your gear.
                QueueOutfitDto? set = null;
                if (s.Set is not null)
                {
                    if (!CanDress) return "The queue in your game can't change your gear yet. Close the game and update it first.";
                    if ((set = Set?.Invoke(s.Set)) is null) return $"{s.Name}: you don't have all of that set any more.";
                }
                Dictionary<string, QueueOutfitDto>? sets = null;
                if (s.Sets is { Count: > 0 } each && kind == "slayer")
                {
                    if (!CanSwap) return "The queue in your game can't change your gear between two tasks yet. Close the game and update it first.";
                    sets = new Dictionary<string, QueueOutfitDto>(StringComparer.Ordinal);
                    foreach (var (enemy, its) in each)
                        if (Set?.Invoke(its) is { } all) sets[enemy] = all; else return $"{s.Name}: you don't have all of that gear any more.";
                }
                if (Fight?.Invoke(kind, s.Row, set, sets) is not { } fight) return $"The queue can't fight {s.Name}.";
                if (!fight.Ok) return $"{fight.Name}: {fight.Why}.";
                if (s.Stop is not ("actions" or "level" or "gain" or "out") || !double.IsFinite(s.Amount) || s.Amount < 0 || (s.Stop == "gain" && string.IsNullOrEmpty(s.Item))
                    || (s.Stop == "level" && string.IsNullOrEmpty(s.Trains))) return $"{s.Name} doesn't say when to stop.";
                steps.Add(s with { Skill = CombatEntity, Row = fight.Id, Area = fight.Area, Set = set, Sets = sets, Tools = null,
                    Safe = fight.Foes?.Where(f => f.Ok).Select(f => new QueueNamedDto(f.Enemy.Id, f.Enemy.Name ?? f.Enemy.Id)).ToList(),
                    Risky = fight.Foes?.Where(f => !f.Ok).Select(f => new QueueNamedDto(f.Enemy.Id, f.Enemy.Name ?? f.Enemy.Id)).ToList() });
                continue;
            }
            if (CalcView.SkillKeys.FirstOrDefault(k => k.Key == s.Skill).Entity is not { } entity || s.Skill is "farming" or "ranching") return $"The queue can't do {s.Name}.";
            if (s.Stop is not ("xp" or "level" or "gain" or "actions" or "out") || !double.IsFinite(s.Amount) || s.Amount < 0 || (s.Stop == "gain" && string.IsNullOrEmpty(s.Item))) return $"{s.Name} doesn't say when to stop.";
            steps.Add(s with { Skill = entity, Area = null, Safe = null, Risky = null, Trains = null, Set = null, Sets = null, Tools = tools ? s.Tools?.Where(t => !string.IsNullOrEmpty(t.Id)).Take(50).ToList() : null });
        }
        var gear = steps.Any(s => s.Fight is not null) ? Gear?.Invoke().Select(g => new QueueNamedDto(g.Id, g.Name, g.Stack)).ToList() ?? [] : [];
        return Write(plan.Title, plan.KeepGoing, steps, gear, steps.Any(s => s.Fight is not null) ? Set?.Invoke(null) : null);
    }

    /// <summary>Takes the list out of the game: nothing of it is done any more. Null when written, else why not.</summary>
    public string? Clear() => Write("", false, [], [], null);

    private string? Write(string title, bool keepGoing, IReadOnlyList<QueueStepDto> steps, IReadOnlyList<QueueNamedDto> gear, QueueOutfitDto? set)
    {
        lock (_gate)
            try
            {
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, "queue.json");
                File.WriteAllText(file + ".new", JsonSerializer.Serialize(new Sent(1, Guid.NewGuid().ToString("N"), title, save?.Current is { } c ? SaveId(c) : null, true, keepGoing, steps, gear, set), Json));
                File.Move(file + ".new", file, true);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't write the queue. ({e.Message})"; }
    }

    private static string? SaveId(SaveFile s) => s.Header.Uuid is { } id && id != Guid.Empty ? id.ToString() : null;

    private T? Read<T>(string name) where T : class
    {
        try
        {
            string file = Path.Combine(folder, name);
            return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
