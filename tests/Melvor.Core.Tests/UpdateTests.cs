using System.Net;
using System.Text;
using Melvor.Host;
using Melvor.Host.Updates;
using Xunit;

namespace Melvor.Core.Tests;

public class UpdateTests
{
    private const string Sha = "c227ca70903f195e7dc084e59fe841012081af14b1be00a5b548c0c29bc1b7e7";

    [Theory]
    [InlineData("v0.1.0", 0, 1, 0, null)]
    [InlineData("1.2.3", 1, 2, 3, null)]
    [InlineData("1.2", 1, 2, 0, null)]
    [InlineData("v2.0.0-beta.1", 2, 0, 0, "beta.1")]
    [InlineData("0.2.0+abc123", 0, 2, 0, null)]
    [InlineData("0.0.0-dev+abc123", 0, 0, 0, "dev")]
    public void ParsesTags(string tag, int major, int minor, int patch, string? pre)
    {
        Assert.Equal(new AppVersion(major, minor, patch, pre), AppVersion.Parse(tag));
    }

    // 1.10.2 went out as V1.10.2 first: the release was there, and nothing was ever built for it.
    [Theory]
    [InlineData("v1.10.3", true)]
    [InlineData("V1.10.3", true)]
    [InlineData("1.10.3", true)]
    [InlineData("old", false)]
    public void A_release_is_built_for_a_tag_however_its_v_is_written(string tag, bool built)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Melvor.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string on = File.ReadLines(Path.Combine(root.FullName, ".github", "workflows", "release.yml")).Single(l => l.TrimStart().StartsWith("tags:"));
        var patterns = System.Text.RegularExpressions.Regex.Matches(on, "\"([^\"]+)\"").Select(m => "^" + m.Groups[1].Value.Replace(".", "\\.").Replace("*", "[^/]*") + "$").ToList();
        Assert.Equal(built, patterns.Any(p => System.Text.RegularExpressions.Regex.IsMatch(tag, p)));
        if (!built) return;
        // And the version stamped on it is a number: the build refuses "V1.10.3".
        string strip = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(root.FullName, "tools", "publish.sh")), @"\$\{MELVOR_VERSION#([^}]+)\}").Groups[1].Value;
        Assert.Equal("1.10.3", System.Text.RegularExpressions.Regex.Replace(tag, "^" + strip, ""));
        Assert.Equal(new AppVersion(1, 10, 3, null), AppVersion.Parse(tag));
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.2.3.4")]
    [InlineData("1.x")]
    [InlineData("1.2.3-")]
    public void RejectsNonVersions(string tag) => Assert.Null(AppVersion.Parse(tag));

    [Theory]
    [InlineData("0.1.0", "0.2.0")]
    [InlineData("0.9.0", "0.10.0")]
    [InlineData("1.0.0-beta", "1.0.0")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.10")]
    [InlineData("1.0.0-alpha", "1.0.0-beta")]
    [InlineData("1.0.0-1", "1.0.0-alpha")]
    public void OrdersVersions(string older, string newer)
    {
        Assert.True(AppVersion.Parse(older)!.CompareTo(AppVersion.Parse(newer)) < 0);
        Assert.True(AppVersion.Parse(newer)!.CompareTo(AppVersion.Parse(older)) > 0);
    }

    [Fact]
    public void DevBuildsAreDev()
    {
        Assert.True(AppVersion.Parse("0.0.0-dev")!.IsDev);
        Assert.False(AppVersion.Parse("0.1.0")!.IsDev);
    }

    private static string Release(string tag, string? digest = "sha256:" + Sha, string asset = UpdateChecker.AssetName,
        string? url = null) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/{{UpdateChecker.Repo}}/releases/tag/{{tag}}",
          "body": "## What's Changed\n* Things",
          "published_at": "2026-12-02T22:01:24Z",
          "assets": [{
            "name": "{{asset}}",
            "size": 65696641,
            {{(digest is null ? "" : $"\"digest\": \"{digest}\",")}}
            "browser_download_url": "{{url ?? $"{UpdateChecker.DownloadPrefix}{tag}/{asset}"}}"
          }]
        }
        """;

    private sealed class FakeGitHub(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal($"/repos/{UpdateChecker.Repo}/releases/latest", request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond());
        }
    }

    private static (UpdateChecker, FakeGitHub) Checker(string? current, string json, bool canInstall = true,
        HttpStatusCode status = HttpStatusCode.OK, Func<DateTimeOffset>? now = null)
    {
        var fake = new FakeGitHub(() => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        var http = new HttpClient(fake) { BaseAddress = new Uri("https://api.github.com/") };
        return (new UpdateChecker(http, current, canInstall, now), fake);
    }

    [Fact]
    public async Task NewerReleaseCanBeInstalled()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0"));
        var info = await c.CheckAsync(force: false);
        Assert.True(info.Enabled);
        Assert.True(info.Available);
        Assert.True(info.CanAutoUpdate);
        Assert.Equal("0.2.0", info.Latest);
        Assert.Null(info.Error);
        Assert.Equal(new UpdatePlan("0.2.0", $"{UpdateChecker.DownloadPrefix}v0.2.0/{UpdateChecker.AssetName}", Sha, 65696641), c.Pending);
    }

    [Fact]
    public async Task SameOrOlderReleaseIsNotAnUpdate()
    {
        var (c, _) = Checker("0.2.0", Release("v0.2.0"));
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.False(info.CanAutoUpdate);
        Assert.Null(c.Pending);
        (c, _) = Checker("0.3.0", Release("v0.2.0"));
        Assert.False((await c.CheckAsync(false)).Available);
    }

    [Fact]
    public async Task NoDigestMeansReleasesPageOnly()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0", digest: null));
        var info = await c.CheckAsync(false);
        Assert.True(info.Available);
        Assert.False(info.CanAutoUpdate);
        Assert.Null(c.Pending);
    }

    // Published by hand, a release is out some minutes before its downloads are: it was offered, with a button that did nothing.
    [Fact]
    public async Task A_release_without_its_download_is_not_offered_yet()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0", asset: UpdateChecker.LinuxAssetName));
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.Null(info.Error);
    }

    [Fact]
    public async Task DownloadsOnlyFromThisRepo()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0", url: "https://example.com/Melvor-II-Foreman.exe"));
        Assert.False((await c.CheckAsync(false)).CanAutoUpdate);
        Assert.Null(c.Pending);
    }

    [Fact]
    public async Task HostsThatCantInstallOnlyLink()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0"), canInstall: false);
        var info = await c.CheckAsync(false);
        Assert.True(info.Available);
        Assert.False(info.CanAutoUpdate);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.0.0-dev")]
    public async Task DevBuildsNeverAskGitHub(string? current)
    {
        var (c, fake) = Checker(current, Release("v0.2.0"));
        var info = await c.CheckAsync(true);
        Assert.False(info.Enabled);
        Assert.False(info.Available);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task CachesUntilForcedOrStale()
    {
        var now = DateTimeOffset.Parse("2026-12-04T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var (c, fake) = Checker("0.1.0", Release("v0.2.0"), now: () => now);
        await c.CheckAsync(false);
        await c.CheckAsync(false);
        Assert.Equal(1, fake.Calls);
        await c.CheckAsync(true);
        Assert.Equal(2, fake.Calls);
        now += TimeSpan.FromHours(7);
        await c.CheckAsync(false);
        Assert.Equal(3, fake.Calls);
    }

    [Fact]
    public async Task RateLimitIsReportedNotThrown()
    {
        var (c, _) = Checker("0.1.0", "{}", status: HttpStatusCode.Forbidden);
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.Contains("rate limit", info.Error);
    }

    [Fact]
    public async Task NoReleaseYetIsNotAnError()
    {
        var (c, _) = Checker("0.1.0", "{}", status: HttpStatusCode.NotFound);
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.Null(info.Error);
    }

    // ---- installer (file swap) ----

    private static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "melvor-update-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void SwapKeepsTheOldExe()
    {
        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "App.exe");
            File.WriteAllText(exe, "old");
            File.WriteAllText(UpdateInstaller.NewPath(exe), "new");
            UpdateInstaller.Swap(exe);
            Assert.Equal("new", File.ReadAllText(exe));
            Assert.Equal("old", File.ReadAllText(UpdateInstaller.OldPath(exe)));
            Assert.False(File.Exists(UpdateInstaller.NewPath(exe)));

            UpdateInstaller.CleanupAfterStart(exe, []);
            Assert.False(File.Exists(UpdateInstaller.OldPath(exe)));
            Assert.Equal("new", File.ReadAllText(exe));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RollbackRestoresTheOldExe()
    {
        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "App.exe");
            File.WriteAllText(exe, "old");
            File.WriteAllText(UpdateInstaller.NewPath(exe), "new");
            UpdateInstaller.Swap(exe);
            UpdateInstaller.Rollback(exe); // e.g. the new exe would not start
            Assert.Equal("old", File.ReadAllText(exe));
            Assert.False(File.Exists(UpdateInstaller.OldPath(exe)));

            // Failed before the swap: only the download goes away.
            File.WriteAllText(UpdateInstaller.NewPath(exe), "bad");
            UpdateInstaller.Rollback(exe);
            Assert.Equal("old", File.ReadAllText(exe));
            Assert.False(File.Exists(UpdateInstaller.NewPath(exe)));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SwapWithoutDownloadLeavesExeAlone()
    {
        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "App.exe");
            File.WriteAllText(exe, "old");
            Assert.Throws<FileNotFoundException>(() => UpdateInstaller.Swap(exe));
            Assert.Equal("old", File.ReadAllText(exe));
            Assert.False(File.Exists(UpdateInstaller.OldPath(exe)));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task DownloadsAndVerifies()
    {
        string dir = TempDir();
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(new string('x', 200_000));
            string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
            var http = new HttpClient(new FakeDownload(payload));
            string dest = Path.Combine(dir, "App.exe.new");
            long last = 0;
            await UpdateInstaller.DownloadAsync(http, "https://example.test/App.exe", dest, (done, total) =>
            {
                Assert.True(done >= last);
                Assert.Equal(payload.Length, total);
                last = done;
            });
            Assert.Equal(payload.Length, last);
            Assert.True(UpdateInstaller.Verify(dest, sha));
            Assert.True(UpdateInstaller.Verify(dest, sha.ToUpperInvariant()));
            Assert.False(UpdateInstaller.Verify(dest, Sha));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---- Linux: the AppImage, installed by the running app ----

    [Fact]
    public async Task LinuxPicksTheAppImageAndInstallsInApp()
    {
        string json = $$"""
            {
              "tag_name": "v0.2.0", "assets": [
                { "name": "{{UpdateChecker.AssetName}}", "size": 1, "digest": "sha256:{{new string('a', 64)}}",
                  "browser_download_url": "{{UpdateChecker.DownloadPrefix}}v0.2.0/{{UpdateChecker.AssetName}}" },
                { "name": "{{UpdateChecker.LinuxAssetName}}", "size": 2, "digest": "sha256:{{Sha}}",
                  "browser_download_url": "{{UpdateChecker.DownloadPrefix}}v0.2.0/{{UpdateChecker.LinuxAssetName}}" }]
            }
            """;
        var fake = new FakeGitHub(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        var c = new UpdateChecker(new HttpClient(fake) { BaseAddress = new Uri("https://api.github.com/") }, "0.1.0", canInstall: true,
            assetName: UpdateChecker.LinuxAssetName, installMode: UpdateChecker.ModeInApp);
        var info = await c.CheckAsync(false);
        Assert.True(info.CanAutoUpdate);
        Assert.Equal(UpdateChecker.ModeInApp, info.InstallMode);
        Assert.Equal(new UpdatePlan("0.2.0", $"{UpdateChecker.DownloadPrefix}v0.2.0/{UpdateChecker.LinuxAssetName}", Sha, 2), c.Pending);

        // The Windows app installs its exe the same way; a host that can't install has no mode.
        var (win, _) = Checker("0.1.0", json);
        Assert.Equal(UpdateChecker.ModeInApp, (await win.CheckAsync(false)).InstallMode);
        Assert.EndsWith(UpdateChecker.AssetName, win.Pending!.DownloadUrl);
        var (cli, _) = Checker("0.1.0", json, canInstall: false);
        Assert.Null((await cli.CheckAsync(false)).InstallMode);
    }

    private static UpdatePlan PlanFor(byte[] payload) => new("0.2.0", $"{UpdateChecker.DownloadPrefix}v0.2.0/{UpdateChecker.LinuxAssetName}",
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload)), payload.Length);

    [Fact]
    public async Task InAppUpdateSwapsInTheVerifiedDownload()
    {
        string dir = TempDir();
        try
        {
            string app = Path.Combine(dir, "App.AppImage");
            File.WriteAllText(app, "old");
            byte[] payload = Encoding.UTF8.GetBytes(new string('n', 100_000));
            var job = new InAppUpdate(app, () => new HttpClient(new FakeDownload(payload)));
            bool installed = false;
            await job.RunAsync(PlanFor(payload), () => installed = true);
            Assert.True(installed);
            Assert.Equal("restarting", job.Progress.Phase);
            Assert.Equal(payload, File.ReadAllBytes(app));
            Assert.Equal("old", File.ReadAllText(UpdateInstaller.OldPath(app)));
            Assert.False(File.Exists(UpdateInstaller.NewPath(app)));
            if (!OperatingSystem.IsWindows())
                Assert.True(File.GetUnixFileMode(app).HasFlag(UnixFileMode.UserExecute));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Windows: the download is verified and left as .new; a helper swaps it once the app has exited.
    [Fact]
    public async Task InAppUpdateCanLeaveTheSwapToAHelper()
    {
        string dir = TempDir();
        try
        {
            string app = Path.Combine(dir, "App.exe");
            File.WriteAllText(app, "old");
            byte[] payload = Encoding.UTF8.GetBytes(new string('n', 50_000));
            var job = new InAppUpdate(app, () => new HttpClient(new FakeDownload(payload)), swapInPlace: false);
            bool installed = false;
            await job.RunAsync(PlanFor(payload), () => installed = true);
            Assert.True(installed);
            Assert.Equal("restarting", job.Progress.Phase);
            Assert.Equal("old", File.ReadAllText(app));
            Assert.Equal(payload, File.ReadAllBytes(UpdateInstaller.NewPath(app)));
            Assert.False(File.Exists(UpdateInstaller.OldPath(app)));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task InAppUpdateWithABadDownloadLeavesTheAppAlone()
    {
        string dir = TempDir();
        try
        {
            string app = Path.Combine(dir, "App.AppImage");
            File.WriteAllText(app, "old");
            byte[] payload = Encoding.UTF8.GetBytes("tampered");
            var job = new InAppUpdate(app, () => new HttpClient(new FakeDownload(payload)));
            bool installed = false;
            await job.RunAsync(PlanFor(Encoding.UTF8.GetBytes("genuine")) with { Size = payload.Length }, () => installed = true);
            Assert.False(installed);
            Assert.Equal("failed", job.Progress.Phase);
            Assert.Contains("SHA-256", job.Progress.Error);
            Assert.Equal("old", File.ReadAllText(app));
            Assert.False(File.Exists(UpdateInstaller.NewPath(app)));
            Assert.False(File.Exists(UpdateInstaller.OldPath(app)));
            // Only GitHub release downloads of this repo.
            Assert.NotNull(job.Start(PlanFor(payload) with { DownloadUrl = "https://example.test/App.AppImage" }, () => { }));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---- relaunch after the swap ----

    /// <summary>A stand-in for starting the app: a shell that runs <paramref name="script"/>, recording each start.</summary>
    private static Func<string, IEnumerable<string>, System.Diagnostics.Process> Shell(string script, List<string[]> starts) =>
        (file, args) =>
        {
            starts.Add(args.ToArray());
            var psi = new System.Diagnostics.ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
            return System.Diagnostics.Process.Start(psi)!;
        };

    private static string Swapped(string dir)
    {
        string app = Path.Combine(dir, "App.AppImage");
        File.WriteAllText(app, "old");
        File.WriteAllText(UpdateInstaller.NewPath(app), "new");
        UpdateInstaller.Swap(app);
        return app;
    }

    [Fact]
    public void RelaunchLeavesTheNewVersionOnceItIsUp()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = TempDir();
        try
        {
            string app = Swapped(dir);
            var starts = new List<string[]>();
            // The new version is up when .old is gone (Linux); here it removes it at once.
            string? error = UpdateRelaunch.Run(app, ["--portable"], _ => !File.Exists(UpdateInstaller.OldPath(app)),
                Shell($"rm '{UpdateInstaller.OldPath(app)}'; sleep 2", starts));
            Assert.Null(error);
            Assert.Equal("new", File.ReadAllText(app));
            Assert.Equal(["--portable", AppStartup.AfterUpdateFlag], Assert.Single(starts));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RelaunchPutsTheOldVersionBackWhenTheNewOneDies()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = TempDir();
        try
        {
            string app = Swapped(dir);
            var starts = new List<string[]>();
            string? error = UpdateRelaunch.Run(app, ["--portable"], _ => false, Shell("exit 3", starts));
            Assert.NotNull(error);
            Assert.Contains("exit code 3", error);
            Assert.Equal("old", File.ReadAllText(app));
            Assert.False(File.Exists(UpdateInstaller.OldPath(app)));
            // The new version with --after-update, then the restored one as it was started.
            Assert.Equal(2, starts.Count);
            Assert.Equal(["--portable"], starts[1]);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task CleanupAfterStartRemovesOldOnTheFirstTry()
    {
        string dir = TempDir();
        try
        {
            string app = Swapped(dir);
            await UpdateInstaller.CleanupAfterStartAsync(app, []).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(File.Exists(UpdateInstaller.OldPath(app)));
            Assert.Equal("new", File.ReadAllText(app));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private sealed class FakeDownload(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
    }
}
