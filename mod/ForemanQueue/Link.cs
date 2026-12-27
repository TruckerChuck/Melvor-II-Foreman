using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Saves;

namespace ForemanQueue;

/// <summary>
/// The files between Melvor II Foreman and the queue, all in Foreman's own folder (never the game's saves):
/// queue.json is what Foreman sends, status.json what it reads back, and running-(character).json is the plan and where it had got to
/// at the game's last few saves, so a loaded save goes on from the right place.
/// </summary>
public sealed class Link(Runner runner, string folder)
{
    /// <summary>A save counts as the one a snapshot was made with when they are at most this far apart.</summary>
    private static readonly TimeSpan SameSave = TimeSpan.FromMinutes(2);
    private const int Kept = 6;

    /// <summary>The game can save from another thread than it is played on.</summary>
    private readonly object _gate = new();
    private readonly List<Progress> _snapshots = [];
    private DateTime _seen;
    private string? _taken;
    private Game? _game;
    private (int Version, DateTime At) _written;

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MelvorIIForeman", "queue");

    private string Sent => Path.Combine(folder, "queue.json");
    private string StatusFile => Path.Combine(folder, "status.json");

    private string RunningFile(Game game) =>
        Path.Combine(folder, $"running-{string.Concat((game.CharacterName ?? "").Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'))}.json");

    /// <summary>A save was loaded: carry on where the queue was when the game made it. Runs before the game works out time away.</summary>
    public void Loaded(Game game)
    {
        lock (_gate) LoadedNow(game);
    }

    private void LoadedNow(Game game)
    {
        _game = game;
        _snapshots.Clear();
        runner.Bind(game);
        if (Read(RunningFile(game), Json.Default.ListProgress) is { Count: > 0 } snapshots && Read(PlanFile(game), Json.Default.Plan) is { } plan)
        {
            _taken = plan.Id;
            var saved = game.LoadedSaveTimestamp.ToUniversalTime();
            var mine = snapshots.Where(s => s.PlanId == plan.Id).ToList();
            _snapshots.AddRange(mine);
            if (mine.Where(s => (s.Saved - saved).Duration() <= SameSave).OrderBy(s => (s.Saved - saved).Duration()).FirstOrDefault() is { } same) runner.Load(plan, same);
            else if (mine.LastOrDefault() is { } last)
            {
                // Another save than the ones it knows (an older backup, say): it doesn't start by itself.
                last = last.Copy();
                last.Running = false;
                runner.Load(plan, last);
            }
        }
        Take();
    }

    public void Closed()
    {
        lock (_gate) ClosedNow();
    }

    private void ClosedNow()
    {
        _game = null;
        runner.Unbind();
        WriteStatus();
    }

    /// <summary>The game wrote its save: keep where the queue is, together with it.</summary>
    public void Saved()
    {
        lock (_gate) SavedNow();
    }

    private void SavedNow()
    {
        if (_game is not { } game || runner.Snapshot() is not { } now) return;
        now.Progress.Saved = DateTime.UtcNow;
        _snapshots.RemoveAll(s => s.PlanId != now.Plan.Id);
        _snapshots.Add(now.Progress);
        if (_snapshots.Count > Kept) _snapshots.RemoveRange(0, _snapshots.Count - Kept);
        Write(PlanFile(game), now.Plan, Json.Default.Plan);
        Write(RunningFile(game), _snapshots, Json.Default.ListProgress);
    }

    private string PlanFile(Game game) => RunningFile(game).Replace("running-", "plan-", StringComparison.Ordinal);

    /// <summary>About once a second: anything new from Foreman, and tell it how things are.</summary>
    public void Look()
    {
        lock (_gate) LookNow();
    }

    private void LookNow()
    {
        Take();
        var status = runner.Version;
        if (status != _written.Version || DateTime.UtcNow - _written.At > TimeSpan.FromSeconds(5)) WriteStatus();
    }

    private void Take()
    {
        if (_game is null) return;
        try
        {
            var at = File.Exists(Sent) ? File.GetLastWriteTimeUtc(Sent) : default;
            if (at == _seen) return;
            _seen = at;
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        if (Read(Sent, Json.Default.Plan) is not { } plan || plan.Id == "" || plan.Id == _taken || !Sound(plan)) return;
        if (plan.Character is { } who && SaveId() is { } mine && !string.Equals(who, mine, StringComparison.OrdinalIgnoreCase)) return;
        _taken = plan.Id;
        _snapshots.Clear();
        if (plan.Steps.Count == 0) runner.Clear();
        else runner.Load(plan);
        Log.Write($"took \"{plan.Title}\", {plan.Steps.Count} steps");
    }

    /// <summary>Only what a plan can hold: it's a file, so it is checked before anything is done with it.</summary>
    private static bool Sound(Plan p) => p is { V: 1, Steps: { Count: <= 500 } } && p.Steps.All(s => s is { Skill.Length: > 0 and < 200, Row.Length: > 0 and < 200 }
        && s.Stop is "xp" or "level" or "gain" or "actions" or "out" && double.IsFinite(s.Amount) && s.Makes is >= 0 and < 1e15 && s.Amount is >= 0 and < 1e15 && (s.Stop != "gain" || s.Item is { Length: > 0 }) && s.Needs is { Count: <= 50 }
        && s.Fight is null or "enemy" or "dungeon" or "slayer" && s is { Safe.Count: <= 500, Risky.Count: <= 500 }) && p.Gear is { Count: <= 50 };

    /// <summary>The loaded save's id, as its file is named (null: this game version doesn't say).</summary>
    private static string? SaveId() =>
        typeof(SaveManager).GetProperty("ActiveSaveId", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) is Guid id && id != Guid.Empty ? id.ToString() : null;

    private void WriteStatus()
    {
        _written = (runner.Version, DateTime.UtcNow);
        var s = runner.Status();
        (s.Mod, s.Game, s.Written) = (Entry.Version, GamesByMalcs.Melvor2.Core.Constants.GameVersion, DateTime.UtcNow);
        if (_game is not null) s.Character = SaveId() ?? s.Character;
        Write(StatusFile, s, Json.Default.Status);
    }

    internal static T? Read<T>(string file, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 2_000_000) return null;
            return JsonSerializer.Deserialize(File.ReadAllText(file), type);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Log.Write($"couldn't read {Path.GetFileName(file)}: {e.Message}"); return null; }
    }

    /// <summary>Written beside it and then swapped in, so nobody ever reads half a file.</summary>
    internal static void Write<T>(string file, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(value, type));
            // Foreman, or a virus scanner, can have it open for a moment.
            for (int tries = 0; ; tries++)
                try { File.Move(file + ".new", file, true); break; }
                catch (Exception e) when (tries < 5 && e is (IOException or UnauthorizedAccessException)) { System.Threading.Thread.Sleep(3); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"couldn't write {Path.GetFileName(file)}: {e.Message}"); }
    }
}
