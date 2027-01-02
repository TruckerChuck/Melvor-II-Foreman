using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Melvor.Core.Extraction;
using Melvor.Host;

namespace Melvor.Core.Tests;

public sealed class GamePathsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("melvor-paths-").FullName;
    private string Settings => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Dir(params string[] parts)
    {
        string d = Path.Combine([_dir, .. parts]);
        Directory.CreateDirectory(d);
        return d;
    }

    private string GameDir(string name)
    {
        string d = Dir(name);
        File.WriteAllBytes(Path.Combine(d, GameExtractor.ExeName), []);
        return d;
    }

    private static void Save(string folder, string uuid) => File.WriteAllBytes(Path.Combine(folder, $"save_{uuid}.sav"), []);

    [Fact]
    public void Saves_are_found_from_any_of_the_usual_folder_levels()
    {
        string saves = Dir("Melvor Idle 2", "steam", "7656", "saves");
        Save(saves, "aaa");
        File.WriteAllBytes(Path.Combine(saves, "save_aaa.bak"), []);
        Dir("Melvor Idle 2", "steam", "7656", "save_backups");

        foreach (string level in new[] { "Melvor Idle 2", Path.Combine("Melvor Idle 2", "steam"),
                     Path.Combine("Melvor Idle 2", "steam", "7656"), Path.Combine("Melvor Idle 2", "steam", "7656", "saves") })
        {
            var found = GameLocator.FindSaves(Path.Combine(_dir, level));
            Assert.Equal(["save_aaa.sav"], found.Select(f => f.Name));
        }
        Assert.Empty(GameLocator.FindSaves(Path.Combine(_dir, "missing")));
        Assert.Empty(GameLocator.FindSaves(null));
    }

    [Fact]
    public void Game_folder_can_be_given_as_the_folder_or_its_exe()
    {
        string game = GameDir("Melvor Idle 2");
        Assert.Equal(game, GameLocator.NormalizeGameDir(game));
        Assert.Equal(game, GameLocator.NormalizeGameDir($"\"{game}{Path.DirectorySeparatorChar}\""));
        Assert.Equal(game, GameLocator.NormalizeGameDir(Path.Combine(game, GameExtractor.ExeName)));
        Assert.Null(GameLocator.NormalizeGameDir(Dir("elsewhere")));
        Assert.Null(GameLocator.NormalizeGameDir(" "));
    }

    [Fact]
    public void Game_is_found_in_a_library_listed_by_steam()
    {
        string steam = Dir("Steam", "steamapps");
        string library = Path.Combine(_dir, "Library");
        string game = Dir("Library", "steamapps", "common", GameLocator.InstallFolderName);
        File.WriteAllBytes(Path.Combine(game, GameExtractor.ExeName), []);
        File.WriteAllText(Path.Combine(steam, "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{library.Replace(@"\", @"\\")}\"\n\t}}\n}}\n");

        Assert.Equal(game, GameLocator.FindGameDir([null, Path.Combine(_dir, "nope"), Path.Combine(_dir, "Steam")]));
        Assert.Null(GameLocator.FindGameDir([Path.Combine(_dir, "nope")]));
    }

    [Fact]
    public void Custom_folders_win_and_blank_means_automatic()
    {
        string detected = GameDir("detected");
        string custom = GameDir("custom");
        string saves = Dir("saves");
        var paths = new GamePaths(new SettingsFile(Settings), () => detected, Path.Combine(_dir, "default"));
        Assert.Equal(detected, paths.GameDir);
        Assert.Equal(Path.Combine(_dir, "default"), paths.SaveDir);

        Assert.Null(paths.Set(custom, saves));
        Assert.Equal(custom, paths.GameDir);
        Assert.Equal(saves, paths.SaveDir);
        // Remembered across restarts.
        var reloaded = new GamePaths(new SettingsFile(Settings), () => null, "x");
        Assert.Equal(custom, reloaded.GameDir);
        Assert.Equal(saves, reloaded.SaveDir);

        Assert.Null(paths.Set(" ", null));
        Assert.Equal(detected, paths.GameDir);
        Assert.Null(paths.CustomGameDir);
    }

    [Fact]
    public void Folders_that_do_not_work_are_refused_and_nothing_changes()
    {
        string custom = GameDir("custom");
        var paths = new GamePaths(new SettingsFile(Settings), () => null, "x");
        Assert.Null(paths.Set(custom, null));

        Assert.Contains(GameExtractor.BinaryName, paths.Set(Dir("no-game"), null));
        Assert.Contains("doesn't exist", paths.Set(custom, Path.Combine(_dir, "missing")));
        Assert.Equal(custom, paths.GameDir);
        Assert.Null(paths.CustomSaveDir);
    }

    [Fact]
    public void A_game_folder_that_lost_the_game_falls_back_and_explains()
    {
        string custom = GameDir("custom");
        var paths = new GamePaths(new SettingsFile(Settings), () => null, "x");
        Assert.Null(paths.Set(custom, null));
        Assert.Null(paths.GameDirProblem());
        File.Delete(Path.Combine(custom, GameExtractor.ExeName));
        Assert.Null(paths.GameDir);
        Assert.Contains(custom, paths.GameDirProblem());
    }

    [Fact]
    public void Save_choice_and_folders_share_one_settings_file()
    {
        string saves = Dir("saves");
        Save(saves, "aaa");
        var settings = new SettingsFile(Settings);
        var paths = new GamePaths(settings, () => null, "x");
        Assert.Null(paths.Set(null, saves));
        var selection = new SaveSelection(paths.ListSaves, settings); // the only save: selected and saved
        Assert.Equal("aaa", selection.SelectedId);

        var stored = ToolSettings.Load(Settings);
        Assert.Equal("aaa", stored.SelectedSaveId);
        Assert.Equal(saves, stored.SaveDir);
    }

    [Theory]
    [InlineData(false)] // not found at all
    [InlineData(true)]  // found, but its data can't be read
    public async Task Without_readable_game_data_the_host_starts_in_setup_mode(bool brokenGame)
    {
        string? game = brokenGame ? GameDir("broken") : null;
        int port = FreePort();
        var paths = new GamePaths(new SettingsFile(Settings), () => game, Dir("saves"));
        await using var app = ToolHost.Build(new ToolHostOptions
        {
            GameDir = paths.GameDir,
            CacheRoot = Path.Combine(_dir, "cache"),
            Paths = paths,
            ListSaves = paths.ListSaves,
            Port = port,
        });
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        var status = await http.GetFromJsonAsync<JsonElement>("/api/status");
        Assert.Equal("setup", status.GetProperty("state").GetString());
        Assert.False(string.IsNullOrEmpty(status.GetProperty("message").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/items")).StatusCode);

        var dto = await http.GetFromJsonAsync<JsonElement>("/api/paths");
        Assert.Equal(brokenGame, dto.GetProperty("gameDirFound").GetBoolean());
        Assert.Equal(brokenGame, dto.GetProperty("restartNeeded").GetBoolean());
        Assert.False(dto.GetProperty("canRestart").GetBoolean());

        var bad = await http.PutAsJsonAsync("/api/paths", new { gameDir = Dir("no-game"), saveDir = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        string good = GameDir("good");
        var ok = await http.PutAsJsonAsync("/api/paths", new { gameDir = good, saveDir = (string?)null });
        ok.EnsureSuccessStatusCode();
        var after = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(good, after.GetProperty("gameDirCustom").GetString());
        Assert.True(after.GetProperty("restartNeeded").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/api/restart", null)).StatusCode);
        await app.StopAsync();
    }

    // The goals are kept by the address the window opens. Opened again right after closing it, or a second time, the app took any other free port, and the
    // Planner was empty.
    [Fact]
    public async Task The_window_keeps_its_address_and_opens_once()
    {
        int port = FreePort();
        using (var closing = new TcpListener(IPAddress.Loopback, port))
        {
            closing.Start();
            // Just closed: it is waited for.
            _ = Task.Run(async () => { await Task.Delay(600); closing.Stop(); });
            Assert.Equal(port, AppStartup.AppPort(TimeSpan.FromSeconds(5), port));
        }
        using (var other = new TcpListener(IPAddress.Loopback, port))
        {
            // Another program's: the next one, and that again the next time.
            other.Start();
            int next = AppStartup.AppPort(TimeSpan.Zero, port);
            Assert.InRange(next, port + 1, port + 3);
            Assert.Equal(next, AppStartup.AppPort(TimeSpan.Zero, port));
        }
        Assert.False(AppStartup.IsOpen(port));
        var paths = new GamePaths(new SettingsFile(Settings), () => null, Dir("saves"));
        await using var app = ToolHost.Build(new ToolHostOptions { CacheRoot = Path.Combine(_dir, "cache"), Paths = paths, Port = port });
        await app.StartAsync();
        Assert.True(AppStartup.IsOpen(port));
        await app.StopAsync();
        Assert.False(AppStartup.IsOpen(port));
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
}
