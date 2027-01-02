using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Polls the newest save's modification time and re-reads it on change (read-only).
/// Polling, not FileSystemWatcher, so it also works across WSL's /mnt/c during development.
/// </summary>
public sealed class SaveWatcher : IDisposable
{
    private readonly Func<string?> _findSave;
    private readonly Timer _timer;
    private DateTime _lastWrite;
    private string? _lastPath;
    private int _busy;
    private int _failures;

    /// <summary>Consecutive failed reads of the same save before the error is reported (the game rewrites it constantly).</summary>
    public const int FailuresBeforeError = 3;

    public SaveFile? Current { get; private set; }
    public Dictionary<string, long> Bank { get; private set; } = [];
    /// <summary>Items the game counts as found (bank statistic BankItemFound &gt; 0).</summary>
    public HashSet<string> Found { get; private set; } = [];
    /// <summary>Mastery guild task progress per entity per task, read with the save on every poll.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>> Mastery { get; private set; }
        = new Dictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>>();
    public DateTime? ReadAtUtc { get; private set; }
    /// <summary>Last write time (UTC) of the save file currently loaded; the game rewrites it every few seconds.</summary>
    public DateTime? WrittenAtUtc => _lastWrite == default ? null : DateTime.SpecifyKind(_lastWrite, DateTimeKind.Utc);
    public string? Error { get; private set; }
    public bool Reading => _busy != 0;
    public event Action? Changed;

    public SaveWatcher(Func<string?> findSave, TimeSpan interval)
    {
        _findSave = findSave;
        _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, interval);
    }

    /// <summary>Path of the save currently loaded (null when none).</summary>
    public string? LoadedPath => _lastPath;

    public void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        string? path = null;
        try
        {
            path = _findSave();
            if (path is null)
            {
                if (_lastPath is not null || Current is not null)
                {
                    (Current, Bank, Found, Mastery, ReadAtUtc, Error, _lastPath) =
                        (null, [], [], new Dictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>>(), null, null, null);
                    Changed?.Invoke();
                }
                return;
            }
            var write = File.GetLastWriteTimeUtc(path);
            if (path == _lastPath && write == _lastWrite) return;
            var save = SaveFile.Load(path);
            var bank = save.ReadBank();
            var found = save.ReadFoundItems();
            var mastery = MasteryGuild.ReadAllTasks(save);
            (Bank, Found, Mastery, Current) = (bank, found, mastery, save);
            (_lastPath, _lastWrite, ReadAtUtc, Error, _failures) = (path, write, DateTime.UtcNow, null, 0);
            Changed?.Invoke();
        }
        // Anything at all: this runs on a timer, where an error nobody catches closes the whole app. Windows also says "access denied", not "in use", for
        // a save the game is just swapping.
        catch (Exception e)
        {
            if (path == _lastPath && Current is not null && ++_failures < FailuresBeforeError)
                return; // transient (mid-replace): keep the last good read silently, retry next poll
            Error = e.Message;
            if (path != _lastPath)
            {
                // Switched to a save we can't read: never keep showing the previous character.
                (Current, Bank, Found, Mastery, ReadAtUtc, _lastPath) =
                    (null, [], [], new Dictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>>(), null, path);
                _lastWrite = default;
                Changed?.Invoke();
            }
            // Same save: keep the last good read (the game may be mid-write); retried next poll.
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}
