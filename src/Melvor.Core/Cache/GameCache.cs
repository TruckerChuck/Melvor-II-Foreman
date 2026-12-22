using System.Text.Json;
using Melvor.Core.Extraction;

namespace Melvor.Core.Cache;

/// <summary>Contents of cache/lock.json: what the cache was built from.</summary>
public sealed record VersionLock(
    string GameVersion,
    long ExeSize,
    DateTime ExeLastWriteUtc,
    int ExtractorVersion,
    DateTime ExtractedAtUtc);

public enum CacheStatus { UpToDate, Rebuilt }

/// <summary>
/// The tool's own copy of game data and icons. Rebuilt on first launch or when the game exe or the
/// extractor changes (PLAN.md "Key concept").
/// </summary>
public sealed class GameCache(string root)
{
    /// <summary>Bump whenever extraction output changes shape, to force a rebuild.</summary>
    public const int ExtractorVersion = 2;

    public string Root { get; } = Path.GetFullPath(root);
    public string DataDir => Path.Combine(Root, "data");
    public string IconsDir => Path.Combine(Root, "icons");
    public string LockPath => Path.Combine(Root, "lock.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>%LOCALAPPDATA%\MelvorIIForeman\cache, or next to the exe in portable mode.</summary>
    public static string DefaultRoot(bool portable, string? exeDir = null)
    {
        string baseDir = portable
            ? exeDir ?? AppContext.BaseDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MelvorIIForeman");
        return Path.Combine(baseDir, "cache");
    }

    public VersionLock? ReadLock()
    {
        try
        {
            return File.Exists(LockPath) ? JsonSerializer.Deserialize<VersionLock>(File.ReadAllText(LockPath)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Cheap check without opening the pack: exe size + mtime + extractor version.</summary>
    public bool IsCurrent(string gameDir)
    {
        var lk = ReadLock();
        string? binary = GameExtractor.FindBinary(gameDir);
        if (binary is null) return false;
        var exe = new FileInfo(binary);
        return lk is not null && exe.Exists
            && lk.ExtractorVersion == ExtractorVersion
            && lk.ExeSize == exe.Length
            && lk.ExeLastWriteUtc == exe.LastWriteTimeUtc
            && Directory.Exists(DataDir);
    }

    /// <summary>Rebuilds the cache when needed. Extracts into a temp folder and swaps it in.</summary>
    public (CacheStatus Status, VersionLock Lock) EnsureUpToDate(string gameDir, bool icons = true, CancellationToken ct = default)
    {
        if (IsCurrent(gameDir))
            return (CacheStatus.UpToDate, ReadLock()!);

        string binary = GameExtractor.FindBinary(gameDir)
            ?? throw new FileNotFoundException($"{GameExtractor.BinaryName} not found in {gameDir}.");
        var exe = new FileInfo(binary);

        string parent = Path.GetDirectoryName(Root)!;
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, $".cache-staging-{Guid.NewGuid():N}");
        try
        {
            var result = GameExtractor.Extract(gameDir, staging, icons, ct);
            var lk = new VersionLock(result.GameVersion, exe.Length, exe.LastWriteTimeUtc, ExtractorVersion, DateTime.UtcNow);
            File.WriteAllText(Path.Combine(staging, "lock.json"), JsonSerializer.Serialize(lk, JsonOptions));

            string old = Root + $".old-{Guid.NewGuid():N}";
            if (Directory.Exists(Root)) Directory.Move(Root, old);
            Directory.Move(staging, Root);
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
            return (CacheStatus.Rebuilt, lk);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }
}
