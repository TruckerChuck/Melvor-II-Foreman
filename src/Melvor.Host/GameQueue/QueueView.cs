using System.Text.Json;
using System.Text.Json.Serialization;
using Melvor.Core.Saves;

namespace Melvor.Host.GameQueue;

/// <summary>
/// One thing for the queue in the game to do. Skill: a calculator key; Row: its row; Stop: "xp" or "level" (Amount), "gain" (Amount more of Item in
/// the bank), "actions" (Amount times) or "out" (until the materials are out). Makes: with "xp", also that many of Item. Needs: the earlier steps
/// (by index) that get what this one uses. Until: the same in words.
/// </summary>
public sealed record QueueStepDto(string Skill, string Row, string Name, string Stop, double Amount, string? Item = null, string? Until = null, double Hours = 0,
    double? Makes = null, IReadOnlyList<int>? Needs = null);

public sealed record QueueSendDto(string Title, IReadOnlyList<QueueStepDto> Steps, bool KeepGoing = true);

public sealed record QueuePowerDto(bool On);

/// <summary>
/// The queue in the game. State: see <see cref="QueueInstaller.State"/>, or "unsupported" (no game folder). Playing: the game is running with it now.
/// Doing: what it last said it does (null: nothing yet), with Planned: whether that's the queue sent last.
/// </summary>
public sealed record QueueDto(string State, bool Playing, QueueDoingDto? Doing);

public sealed record QueueDoingDto(string State, string Title, string Text, int At, int Count, double Share, string? Character, bool Taken);

/// <summary>Sends plans to the queue in the game (queue.json) and reads how it is getting on (status.json), both in Foreman's own folder.</summary>
internal sealed class QueueView(string? gameDir, SaveWatcher? save, string folder)
{
    private readonly QueueInstaller? _installer = gameDir is not null && Built() is { } dll ? new QueueInstaller(gameDir, dll) : null;
    private readonly object _gate = new();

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

    private sealed record Status(string? PlanId, string? Title, string? State, string? Text, int At, int Count, double Share, string? Character, DateTime Written);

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
            return new QueueDto(state, playing, s is { PlanId: { } id, State: { } doing }
                ? new QueueDoingDto(doing, s.Title ?? "", s.Text ?? "", s.At, s.Count, s.Share, s.Character, sent is null || sent.Id == id) : null);
        }
    }

    public string? Power(bool on)
    {
        lock (_gate)
        {
            if (_installer is null) return "The game's folder wasn't found.";
            return on ? _installer.TurnOn() : _installer.TurnOff();
        }
    }

    private sealed record Sent(int V, string Id, string Title, string? Character, bool Start, bool KeepGoing, IReadOnlyList<QueueStepDto> Steps);

    /// <summary>Null when sent, else why not. The game takes it within a second, or when it is next started.</summary>
    public string? Send(QueueSendDto plan)
    {
        if (plan.Steps is not { Count: > 0 and <= 500 }) return "There's nothing in it the queue can do.";
        var steps = new List<QueueStepDto>();
        foreach (var s in plan.Steps)
        {
            if (CalcView.SkillKeys.FirstOrDefault(k => k.Key == s.Skill).Entity is not { } entity || s.Skill is "farming" or "ranching") return $"The queue can't do {s.Name}.";
            if (s.Stop is not ("xp" or "level" or "gain" or "actions" or "out") || !double.IsFinite(s.Amount) || s.Amount < 0 || (s.Stop == "gain" && string.IsNullOrEmpty(s.Item))) return $"{s.Name} doesn't say when to stop.";
            steps.Add(s with { Skill = entity });
        }
        lock (_gate)
            try
            {
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, "queue.json");
                File.WriteAllText(file + ".new", JsonSerializer.Serialize(new Sent(1, Guid.NewGuid().ToString("N"), plan.Title, save?.Current is { } c ? SaveId(c) : null, true, plan.KeepGoing, steps), Json));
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
