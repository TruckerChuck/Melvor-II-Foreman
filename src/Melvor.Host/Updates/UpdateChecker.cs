using System.Net;
using System.Text.Json;

namespace Melvor.Host.Updates;

/// <summary>The release to update to: where the exe is and the SHA-256 GitHub recorded for it.</summary>
public sealed record UpdatePlan(string Version, string DownloadUrl, string Sha256, long Size);

/// <summary>
/// Asks GitHub for the latest release (<c>/releases/latest</c>: never a draft or pre-release) and compares it to
/// the running version. Unauthenticated: GitHub allows 60 calls an hour per IP, and the answer is cached.
/// </summary>
public sealed class UpdateChecker
{
    public const string Repo = "TruckerChuck/Melvor-II-Foreman";
    public const string AssetName = "Melvor-II-Foreman.exe";
    /// <summary>The Linux app's release asset.</summary>
    public const string LinuxAssetName = "MelvorIIForeman-x86_64.AppImage";
    /// <summary>Downloaded and installed by the running app, progress in its UI (<see cref="InAppUpdate"/>).</summary>
    public const string ModeInApp = "inApp";
    /// <summary>The only place an update may be downloaded from; the updater checks it again.</summary>
    public const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";
    public static readonly string ReleasesPage = $"https://github.com/{Repo}/releases";

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryErrorAfter = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly string _current;
    private readonly AppVersion? _currentVersion;
    private readonly bool _canInstall;
    private readonly string _asset;
    private readonly string? _installMode;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset At, UpdateInfoDto Info, UpdatePlan? Plan)? _cached;

    /// <param name="http">Client for api.github.com.</param>
    /// <param name="currentVersion">The running app's version; null (the CLI) or a dev build disables checks.</param>
    /// <param name="canInstall">Whether this host can update itself (the apps can, the CLI can't).</param>
    /// <param name="assetName">The release file this host installs: the exe, or the AppImage on Linux.</param>
    /// <param name="installMode">How it installs (<see cref="ModeInApp"/>); the UI words its dialog by it.</param>
    public UpdateChecker(HttpClient http, string? currentVersion, bool canInstall, Func<DateTimeOffset>? now = null,
        string assetName = AssetName, string? installMode = null)
    {
        _asset = assetName;
        _installMode = canInstall ? installMode ?? ModeInApp : null;
        _http = http;
        _current = currentVersion ?? "0.0.0-" + AppVersion.DevTag;
        _currentVersion = AppVersion.Parse(currentVersion);
        _canInstall = canInstall;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public string Current => _current;

    /// <summary>Checks are off for the CLI and for builds not made from a release tag.</summary>
    public bool Enabled => _currentVersion is { IsDev: false };

    public static HttpClient CreateHttpClient(string userAgentVersion)
    {
        var http = new HttpClient { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MelvorIIForeman/{userAgentVersion}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return http;
    }

    /// <summary>The plan for the last check's newer release, if there is one and it can be verified.</summary>
    public UpdatePlan? Pending => _cached?.Plan;

    public async Task<UpdateInfoDto> CheckAsync(bool force, CancellationToken ct = default)
    {
        if (!Enabled)
            return new UpdateInfoDto(_current, false, null, false, null, ReleasesPage, null, false, null, _installMode);
        await _gate.WaitAsync(ct);
        try
        {
            if (!force && _cached is { } c && _now() - c.At < (c.Info.Error is null ? CacheFor : RetryErrorAfter))
                return c.Info;
            var (info, plan) = await FetchAsync(ct);
            _cached = (_now(), info, plan);
            return info;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(UpdateInfoDto, UpdatePlan?)> FetchAsync(CancellationToken ct)
    {
        try
        {
            using var res = await _http.GetAsync($"repos/{Repo}/releases/latest", ct);
            if (res.StatusCode == HttpStatusCode.NotFound)
                return (Info(null, false, null, null, null, false, null), null);
            if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return (Info(null, false, null, null, null, false, "GitHub's rate limit for update checks was reached; try again later."), null);
            if (!res.IsSuccessStatusCode)
                return (Info(null, false, null, null, null, false, $"GitHub answered {(int)res.StatusCode}."), null);
            await using var body = await res.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            return Parse(doc.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return (Info(null, false, null, null, null, false, "Could not reach GitHub to check for updates."), null);
        }
    }

    internal (UpdateInfoDto, UpdatePlan?) Parse(JsonElement r)
    {
        string? tag = Str(r, "tag_name");
        var latest = AppVersion.Parse(tag);
        string url = Str(r, "html_url") ?? ReleasesPage;
        string? notes = Str(r, "body");
        string? published = Str(r, "published_at");
        if (latest is null)
            return (Info(tag, false, notes, url, published, false, $"The latest release's tag \"{tag}\" is not a version."), null);
        bool newer = latest.CompareTo(_currentVersion) > 0;

        UpdatePlan? plan = null;
        // A release is there minutes before its downloads are built: nothing to get yet.
        bool there = false;
        if (newer && r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                if (Str(a, "name") != _asset) continue;
                there = true;
                string? download = Str(a, "browser_download_url");
                string? digest = Str(a, "digest");
                long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
                // GitHub records "sha256:<hex>" for every uploaded asset; without it the download can't be verified.
                if (download is not null && download.StartsWith(DownloadPrefix, StringComparison.Ordinal)
                    && digest is not null && digest.StartsWith("sha256:", StringComparison.Ordinal)
                    && digest.Length == "sha256:".Length + 64)
                    plan = new UpdatePlan(latest.ToString(), download, digest["sha256:".Length..].ToLowerInvariant(), size);
                break;
            }
        return (Info(latest.ToString(), newer && there, notes, url, published, _canInstall && plan is not null, null), plan);
    }

    private UpdateInfoDto Info(string? latest, bool available, string? notes, string? url, string? published, bool canAuto, string? error) =>
        new(_current, true, latest, available, notes, url ?? ReleasesPage, published, canAuto, error, _installMode);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
