using System.Text.Json;
using Melvor.Core.Cache;
using Melvor.Core.Data;
using Melvor.Core.Extraction;
using Melvor.Core.Index;
using Melvor.Host.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Melvor.Host;

public sealed class ToolHostOptions
{
    /// <summary>The game install to load data from. Null starts the setup mode (only the folder settings).</summary>
    public string? GameDir { get; init; }
    /// <summary>Where the queue in the game and the app leave each other files (null: the app's own folder; tests use another).</summary>
    public string? QueueFolder { get; init; }
    public required string CacheRoot { get; init; }
    /// <summary>
    /// The player's game/save folders (Settings → Game &amp; save folders). Null (the CLI): no folder settings, and
    /// a game folder that can't be read throws instead of starting the setup mode.
    /// </summary>
    public GamePaths? Paths { get; init; }
    /// <summary>Restarts the app (a new game folder is loaded at startup). Null when this host can't.</summary>
    public Action? Restart { get; init; }
    /// <summary>A native folder picker: (kind "game"/"saves", start folder) → the folder, or null if cancelled.</summary>
    public Func<string, string?, string?>? PickFolder { get; init; }
    /// <summary>All save files the user can pick from. Null disables save sync.</summary>
    public Func<IReadOnlyList<FileInfo>>? ListSaves { get; init; }
    /// <summary>settings.json (selected save, …). Defaults to next to the cache folder.</summary>
    public string? SettingsPath { get; init; }
    public int Port { get; init; } = 5177;
    /// <summary>Built React app; null in development (Vite dev server serves the UI).</summary>
    public IFileProvider? UiFiles { get; init; }
    public TimeSpan SavePollInterval { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>The app's version (stamped from the release tag). Null (the CLI) turns update checks off.</summary>
    public string? AppVersion { get; init; }
    /// <summary>
    /// Starts installing an update (<see cref="InAppUpdate"/>), which closes and restarts the app once done; returns an
    /// error to show instead, or null once started.
    /// Null when this host can't update itself (the CLI): the UI then only links to the releases page.
    /// </summary>
    public Func<UpdatePlan, string?>? StartUpdate { get; init; }
    /// <summary>GitHub API client for update checks; defaults to api.github.com.</summary>
    public HttpClient? UpdateHttp { get; init; }
    /// <summary>The release file this host installs (the exe by default; the AppImage on Linux).</summary>
    public string UpdateAsset { get; init; } = UpdateChecker.AssetName;
    /// <summary>
    /// The progress of the running update (<see cref="InAppUpdate.Progress"/>), for the UI to show.
    /// </summary>
    public Func<UpdateProgressDto>? UpdateProgress { get; init; }
}

/// <summary>
/// Local HTTP host: ensures the cache, loads data + reverse index, watches the save, and serves
/// /api/*, /icons/* and the UI. Binds to 127.0.0.1 only.
/// </summary>
public static class ToolHost
{
    public const string MissingArtwork = "Assets/Icons/missing_artwork.png";

    /// <summary>settings.json next to the cache folder (not inside it: the cache is replaced on every rebuild).</summary>
    public static string DefaultSettingsPath(string cacheRoot) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cacheRoot))!, "settings.json");

    public static WebApplication Build(ToolHostOptions o)
    {
        var settings = o.Paths?.Settings ?? new SettingsFile(o.SettingsPath ?? DefaultSettingsPath(o.CacheRoot));
        if (o.GameDir is null)
            return BuildSetup(o, settings, o.Paths?.GameDirProblem() ?? "No game folder was given.");
        var cache = new GameCache(o.CacheRoot);
        VersionLock versionLock;
        GameData data;
        try
        {
            (_, versionLock) = cache.EnsureUpToDate(o.GameDir);
            data = GameData.LoadDirectory(cache.DataDir);
        }
        catch (Exception e) when (o.Paths is not null
                                  && e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return BuildSetup(o, settings, $"Could not read the game data from {o.GameDir}: {e.Message}");
        }
        var index = ReverseIndex.Build(data);
        var selection = o.ListSaves is null ? null : new SaveSelection(o.ListSaves, settings);
        var watcher = selection is null ? null : new SaveWatcher(selection.SelectedPath, o.SavePollInterval);
        var help = Help(settings);
        var lookups = new Lookups(data, index);
        var view = new ItemView(lookups, watcher);
        var enemies = new EnemyView(lookups, view, watcher);
        var equipment = new EquipmentView(lookups, view, watcher);
        var calc = new CalcView(lookups, watcher);
        view.Calc = calc;
        var unlocks = new Unlocks(lookups, watcher);
        view.Unlocks = unlocks;
        equipment.Unlocks = unlocks;
        var quests = new QuestView(lookups, watcher) { Unlocks = unlocks };
        var combat = new CombatView(lookups, enemies, watcher);
        var live = new LiveView(lookups, watcher) { Calc = calc, Combat = combat };
        var sim = new SimView(lookups, watcher, combat, enemies) { Calc = calc, Unlocks = unlocks };
        calc.ToolbeltSlotsOf = sim.ToolbeltSlotDtos;
        var money = new MoneyView(lookups) { Calc = calc, Combat = combat, Items = view };
        var food = new FoodView(lookups, watcher) { Calc = calc, Combat = combat, Items = view };
        var mastery = new MasteryView(lookups, watcher, enemies);
        var astrology = new AstrologyView(lookups) { Calc = calc };
        var planner = new PlannerView(lookups, watcher, calc, view, sim, mastery, combat);
        var next = new NextView(lookups, watcher, calc, view, mastery, planner) { Combat = combat, Doing = () => live.Get() is { } l ? (l.EntityId, l.ActionId) : (null, null) };
        planner.Route = next.Legs;
        var away = new AwayView(lookups, watcher, calc, live);
        var updates = new UpdateChecker(o.UpdateHttp ?? UpdateChecker.CreateHttpClient(o.AppVersion ?? "dev"), o.AppVersion,
            canInstall: o.StartUpdate is not null, assetName: o.UpdateAsset,
            installMode: UpdateChecker.ModeInApp);

        var app = CreateApp(o);
        app.Lifetime.ApplicationStopping.Register(() => { watcher?.Dispose(); data.Dispose(); });

        var api = app.MapGroup("/api");
        MapHelp(api, help);
        MapPaths(api, o, o.GameDir);
        api.MapGet("/status", () => new SyncStatusDto(
            versionLock.GameVersion,
            watcher?.ReadAtUtc?.ToString("o"),
            watcher?.Current?.Header.CharacterName,
            StatusState(selection, watcher),
            watcher?.Error,
            selection?.SelectedId,
            NullIfEmpty(watcher?.Current?.Header.ActiveEntityName),
            NullIfEmpty(watcher?.Current?.Header.ActiveActionName),
            NullIfEmpty(LiveView.StripRes(watcher?.Current?.Header.ActiveActionIcon)),
            o.AppVersion,
            CombatStyleOrNull(combat)));
        // The queue in the game: whether it's on, what it does; turn it on or off; send it a plan.
        var queue = new GameQueue.QueueView(o.GameDir, watcher, o.QueueFolder ?? GameQueue.QueueView.DefaultFolder) { Fight = sim.QueueFight, Gear = sim.QueueGear, Set = sim.QueueOutfit, Misses = mastery.RankShort };
        sim.Foods = food;
        api.MapGet("/queue", () => queue.Get());
        api.MapPost("/queue/power", (GameQueue.QueuePowerDto req) => queue.Power(req.On) is { } error ? Results.BadRequest(new { error }) : Results.Ok(queue.Get()));
        // Whether fights can be left to the queue with what you wear, and what to go on with when a plan is done (best gold over ?hours=).
        api.MapPost("/queue/check", (List<QueueFightRefDto> req) => sim.QueueFights(req));
        // What to wear for each of a plan's fights.
        api.MapPost("/queue/gear", (List<QueueGearAskDto> req) => sim.QueueGears(req));
        // What to wear for a Slayer master's tasks: what you have on against the best single set you own.
        api.MapGet("/queue/sets", (string master) => sim.QueueSets(master) is { } s ? Results.Ok(s) : Results.NotFound());
        // Whether there's food enough for a list before it's sent, and for what is left of the one in the game.
        var eaten = new GameQueue.QueueFood(calc, sim, watcher, lookups);
        api.MapPost("/queue/food", (List<GameQueue.QueueStepDto> req) => eaten.Check(req));
        api.MapGet("/queue/food", () => queue.Left() is var (left, share) ? eaten.Check(left, share) : []);
        // The food, arrows and runes its fights run out of, and how to make them first.
        var stock = new GameQueue.QueueStock(sim, food, watcher, lookups) { Plan = planner.Make, FillsUp = () => queue.FillsUp };
        api.MapPost("/queue/stock", (GameQueue.QueueStockAskDto req) => stock.Check(req));
        // The best tools and potions you own for each step of a list.
        api.MapPost("/queue/tools", (QueueToolsAskDto req) => next.ToolsFor(req));
        api.MapPost("/queue/clear", () => queue.Clear() is { } error ? Results.BadRequest(new { error }) : Results.Ok(queue.Get()));
        api.MapGet("/queue/then", (double? hours) => sim.QueueThen(away, hours ?? 8));
        // What happened since the last list was sent, or since you last read this.
        var report = new ReportView(lookups, watcher, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.CacheRoot))!, "report"));
        api.MapGet("/report", () => report.Get() is { } r ? Results.Ok(r) : Results.NoContent());
        api.MapPost("/report/seen", () => { report.Mark(); return Results.NoContent(); });
        api.MapPost("/queue", (GameQueue.QueueSendDto req) =>
        {
            if (queue.Send(req) is { } error) return Results.BadRequest(new { error });
            report.Mark();
            return Results.Ok(queue.Get());
        });
        // Update check against GitHub's latest release (cached; ?force=true asks again). The UI calls it only while
        // the "Check for updates" setting is on, so with it off the app makes no request to GitHub.
        api.MapGet("/update", (bool? force, CancellationToken ct) => updates.CheckAsync(force ?? false, ct));
        api.MapGet("/update/progress", () =>
            o.UpdateProgress is { } p ? Results.Ok(p()) : Results.NotFound());
        api.MapPost("/update/apply", () =>
        {
            if (o.StartUpdate is null) return Results.BadRequest(new { error = "This build can't update itself." });
            if (updates.Pending is not { } plan) return Results.BadRequest(new { error = "No verified update is available." });
            return o.StartUpdate(plan) is { } error ? Results.BadRequest(new { error }) : Results.Accepted();
        });
        api.MapGet("/saves", () => selection is null
            ? new SaveListDto(null, [])
            : new SaveListDto(selection.SelectedId, selection.List().Select(SaveDto).ToList()));
        api.MapPut("/saves/selected", (SelectSaveRequest req) =>
        {
            if (selection is null || watcher is null) return Results.NotFound();
            if (!selection.Select(req.Id)) return Results.NotFound();
            watcher.Poll(); // load now instead of waiting for the next tick
            return Results.NoContent();
        });
        api.MapGet("/items", () => view.Items());
        api.MapGet("/item-stats", () => view.Facets.Stats());
        api.MapGet("/items/{id}", (string id, string? type) =>
            view.Detail(GameData.Qualify("MelvorBase", id), type) is { } d ? Results.Ok(d) : Results.NotFound());
        // ?qty=1&alternatives=4&depth=6&bank=true&quests=true&automation=false&group=true&available=false
        api.MapGet("/items/{id}/tree", (string id, double? qty, int? alternatives, int? depth, bool? bank, bool? quests, bool? automation, bool? group, bool? available) =>
            view.Tree(GameData.Qualify("MelvorBase", id), qty ?? 1, alternatives ?? 4, depth ?? 6, bank ?? true,
                quests ?? true, automation ?? false, group ?? true, available ?? false) is { } t
                ? Results.Ok(t) : Results.NotFound());
        api.MapGet("/enemies", () => enemies.List());
        api.MapGet("/areas", () => enemies.Areas());
        api.MapGet("/tags", () => view.AllTags());
        api.MapGet("/enemies/{id}", (string id) =>
            enemies.Detail(GameData.Qualify("MelvorBase", id)) is { } d ? Results.Ok(d) : Results.NotFound());
        api.MapGet("/equipment", () => equipment.State());
        api.MapGet("/calc", () => calc.List());
        api.MapGet("/quests", () => quests.List());
        api.MapGet("/live", () => live.Get());
        api.MapGet("/money", () => money.Get());
        // What next: the next goals from the save (gear, levels, guild ranks, shop); 404 without a save. Takes a few seconds.
        api.MapGet("/next", () => next.Get() is { } n ? Results.Ok(n) : Results.NotFound());
        // While you're away: the current activity over ?hours= (at most 24), and what to leave running (?skill= ranks by its XP, else GP).
        api.MapGet("/away", (double? hours, string? skill) =>
            away.Get(hours ?? 8, string.IsNullOrEmpty(skill) ? null : skill) is { } a ? Results.Ok(a) : Results.NotFound());
        api.MapGet("/food", () => food.Get());
        // The food list with the player's source list (Food → Sources); without one, the default list.
        api.MapPost("/food", (FoodRequestDto req) => food.Get(req.Sources, req.Groups));
        // The default source list (Defaults/food-sources.json expanded to items): seeds the player's list and resets it.
        api.MapGet("/food/sources/defaults", () => FoodSources.Defaults(lookups));
        api.MapGet("/mastery", () => mastery.List());
        api.MapGet("/astrology", () => astrology.List());
        // A constellation's rare things (sightings, observations, rare events, aurora): expected rate and the save's history.
        api.MapGet("/astrology/rare", (string constellation) => sim.Targets("astrology", GameData.Qualify("MelvorBase", constellation)));
        // Enemies a combat mastery task can be done on, with their never-found loot.
        api.MapGet("/mastery-task/enemies", (string task) =>
            mastery.TaskEnemies(GameData.Qualify("MelvorBase", task)) is { } list ? Results.Ok(list) : Results.NotFound());
        api.MapGet("/mastery/{skill}", (string skill) =>
            mastery.Detail(GameData.Qualify("MelvorBase", skill)) is { } d ? Results.Ok(d) : Results.NotFound());
        api.MapGet("/calc/{skill}", (string skill, HttpRequest req) =>
            calc.Table(skill, req.Query.ToDictionary(q => q.Key, q => (string?)q.Value.ToString())) is { } t ? Results.Ok(t) : Results.NotFound());

        // Sell or keep: the bank, sorted into what you're done with and what you still need; 404 without a save.
        api.MapGet("/sell", () => next.SellOrKeep() is { } s ? Results.Ok(s) : Results.NotFound());
        // The same, with what the Planner's goals take held back.
        api.MapPost("/sell", (SellRequestDto req) => next.SellOrKeep(req.Goals) is { } s ? Results.Ok(s) : Results.NotFound());

        // The fastest way from the save's XP to level ?to= of the skill, materials counted (404: no save, passive skill, or a level you have).
        api.MapGet("/calc/{skill}/route", (string skill, int to) => next.Route(skill, to) is { } r ? Results.Ok(r) : Results.NotFound());

        // Every item for each toolbelt slot of the skill: what it does and where to get it.
        api.MapGet("/calc/{skill}/gear", (string skill) => next.Gear(skill) is { } g ? Results.Ok(g) : Results.NotFound());

        api.MapPost("/combat/setup", (CombatRequest req) => combat.SetupFor(req));
        // The fight against every enemy (All enemies tab): a background job (one at a time), polled for progress and the result; DELETE cancels.
        api.MapPost("/combat/all", (CombatRequest req) => combat.StartAll(req));
        api.MapGet("/combat/all/{id}", (string id) => combat.AllStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/all/{id}", (string id) => combat.CancelAll(id) ? Results.NoContent() : Results.NotFound());
        // Best loadout and the combat simulation: background jobs (one of each at a time), polled for progress and the result; DELETE cancels.
        api.MapPost("/combat/optimize", (OptimizeRequest req) =>
        {
            try { return Results.Ok(sim.StartOptimize(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/optimize/{id}", (string id) => sim.OptimizeStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/optimize/{id}", (string id) => sim.CancelOptimize(id) ? Results.NoContent() : Results.NotFound());
        api.MapPost("/combat/sim", (SimRequest req) =>
        {
            try { return Results.Ok(sim.StartCombatSim(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/sim/{id}", (string id) => sim.CombatSimStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/sim/{id}", (string id) => sim.CancelCombatSim(id) ? Results.NoContent() : Results.NotFound());
        // Training spots: a background search (one at a time), polled for progress and partial results; DELETE cancels.
        api.MapPost("/combat/train", (TrainRequest req) =>
        {
            try { return Results.Ok(sim.StartTraining(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/train/{id}", (string id) => sim.TrainingStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/train/{id}", (string id) => sim.CancelTraining(id) ? Results.NoContent() : Results.NotFound());
        // Slayer masters: the unlocked masters and their enemies; per master, its best loadouts for its whole task mix as a
        // background job (one per master at a time), polled; DELETE cancels.
        api.MapGet("/combat/slayer/masters", () => sim.SlayerMastersList());
        api.MapPost("/combat/slayer", (SlayerMasterRequest req) =>
        {
            try { return Results.Ok(sim.StartSlayerMaster(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/slayer/{id}", (string id) => sim.SlayerMastersStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/slayer/{id}", (string id) => sim.CancelSlayerMasters(id) ? Results.NoContent() : Results.NotFound());
        // Planner: an ordered plan of goals worked out as a background job (one at a time), polled; DELETE cancels.
        api.MapPost("/plan", (PlanRequestDto req) =>
        {
            try { return Results.Ok(planner.Start(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/plan/{id}", (string id) => planner.Status(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/plan/{id}", (string id) => planner.Cancel(id) ? Results.NoContent() : Results.NotFound());
        // The current save's state of what a plan depends on (compare with its InputSignature to know whether to recompute).
        api.MapGet("/plan/inputs", (string? skills, bool? combat) =>
            planner.Inputs((skills ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), combat ?? false));
        // The current save's XP per skill, for the Planner's live progress bars.
        api.MapGet("/plan/progress", () => planner.Progress());
        // Live progress of a computed plan (its steps and baseline) against the current save: per step and per goal.
        api.MapPost("/plan/progress", (PlanTrackRequestDto req) => planner.Track(req));
        // The Planner's default whitelist (empty) and blacklist (geode pickaxes), for a first run.
        api.MapGet("/plan/lists/defaults", () => planner.DefaultLists());
        // The farming and ranching setup the plan can use (plots per category, composts, the save's pastures).
        api.MapGet("/plan/passive-setup", () => planner.PassiveSetupInfo());
        // A Mastery Guild task as plan goals (one per unfinished requirement).
        api.MapGet("/plan/mastery-task", (string task) =>
            planner.MasteryTask(GameData.Qualify("MelvorBase", task)) is { } t ? Results.Ok(t) : Results.NotFound());
        api.MapGet("/sim", () => sim.List());
        api.MapGet("/sim/{skill}", (string skill) => sim.Setup(skill) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapGet("/sim/{skill}/targets", (string skill, string action) => sim.Targets(skill, GameData.Qualify("MelvorBase", action)));
        api.MapPost("/sim/{skill}/run", (string skill, SimRequest req) =>
        {
            try
            {
                return sim.Run(skill, req with { Action = GameData.Qualify("MelvorBase", req.Action) }) is { } r ? Results.Ok(r) : Results.NotFound();
            }
            catch (InvalidOperationException e)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        // Icons: /icons/Assets/Items/Foo.webp from the cache; missing art falls back like the game does.
        var icons = new PhysicalFileProvider(cache.IconsDir);
        string fallback = "/" + GameExtractor.IconCachePath(MissingArtwork);
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/icons", out var rest)
                && !icons.GetFileInfo(rest.Value!).Exists)
                ctx.Request.Path = "/icons" + fallback;
            await next();
        });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = icons, RequestPath = "/icons" });

        ServeUi(app, o);
        return app;
    }

    /// <summary>
    /// Setup mode: the game folder is unknown or unreadable. Serves the UI with only the status (state "setup" and
    /// the problem) and the folder settings, so the player can point the app at the game and restart it.
    /// </summary>
    private static WebApplication BuildSetup(ToolHostOptions o, SettingsFile settings, string problem)
    {
        var app = CreateApp(o);
        var api = app.MapGroup("/api");
        MapHelp(api, Help(settings));
        MapPaths(api, o, null);
        api.MapGet("/status", () => new SyncStatusDto("", null, null, "setup", problem, null, AppVersion: o.AppVersion));
        ServeUi(app, o);
        return app;
    }

    private static WebApplication CreateApp(ToolHostOptions o)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{o.Port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(j =>
        {
            j.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            j.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
        });
        return builder.Build();
    }

    private static HelpOverrides Help(SettingsFile settings) =>
        new(new[] { Path.GetDirectoryName(Path.GetFullPath(settings.Path)), Path.GetDirectoryName(Environment.ProcessPath) }
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList());

    private static void MapHelp(RouteGroupBuilder api, HelpOverrides help) =>
        // A user's help.<lang>.json (overrides the Help mode's built-in text); 404 when there is none.
        api.MapGet("/help/{lang}", (string lang) =>
        {
            try { return help.Find(lang) is { } h ? Results.Ok(h) : Results.NotFound(); }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or IOException) { return Results.BadRequest(new { error = e.Message }); }
        });

    /// <summary>
    /// The game and save folders (404 without <see cref="ToolHostOptions.Paths"/>, i.e. in the CLI). A new save folder
    /// applies at once; a new game folder after POST /api/restart.
    /// </summary>
    private static void MapPaths(RouteGroupBuilder api, ToolHostOptions o, string? gameDirInUse)
    {
        api.MapGet("/paths", () => o.Paths is { } p ? Results.Ok(PathsDto(p, o, gameDirInUse)) : Results.NotFound());
        api.MapPut("/paths", (GamePathsRequest req) =>
        {
            if (o.Paths is not { } p) return Results.NotFound();
            return p.Set(req.GameDir, req.SaveDir) is { } error
                ? Results.BadRequest(new { error })
                : Results.Ok(PathsDto(p, o, gameDirInUse));
        });
        api.MapPost("/paths/browse", (BrowseFolderRequest req) =>
        {
            if (o.PickFolder is null) return Results.NotFound();
            if (req.Kind is not ("game" or "saves")) return Results.BadRequest(new { error = $"Unknown folder kind '{req.Kind}'." });
            return Results.Ok(new BrowseFolderDto(o.PickFolder(req.Kind, req.Start)));
        });
        api.MapPost("/restart", () =>
        {
            if (o.Restart is null) return Results.BadRequest(new { error = "This build can't restart itself: close it and start it again." });
            o.Restart();
            return Results.Accepted();
        });
    }

    private static GamePathsDto PathsDto(GamePaths p, ToolHostOptions o, string? gameDirInUse)
    {
        string? game = p.GameDir;
        bool restart = game is not null && !string.Equals(
            gameDirInUse is null ? null : Path.GetFullPath(gameDirInUse), Path.GetFullPath(game), StringComparison.OrdinalIgnoreCase);
        return new GamePathsDto(game, p.CustomGameDir, p.DetectedGameDir, gameDirInUse, game is not null,
            p.SaveDir, p.CustomSaveDir, p.DefaultSaveDir, p.ListSaves().Count,
            restart, o.Restart is not null, o.PickFolder is not null, p.GameDirProblem());
    }

    private static void ServeUi(WebApplication app, ToolHostOptions o)
    {
        if (o.UiFiles is not null)
        {
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = o.UiFiles });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = o.UiFiles });
        }
        else
        {
            app.MapGet("/", () => Results.Content(
                "<!doctype html><title>Melvor II Foreman</title><body style=\"font-family:sans-serif\">" +
                "<h1>UI not built</h1><p>Run <code>npm run build</code> in <code>ui/</code> and rebuild, " +
                "or use the Vite dev server. The API is up: <a href=\"/api/status\">/api/status</a>.</p>",
                "text/html"));
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    /// <summary>The save's combat style for the top bar cat; a save the readers can't follow just gives none.</summary>
    private static string? CombatStyleOrNull(CombatView combat)
    {
        try { return combat.CurrentStyle(); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string StatusState(SaveSelection? selection, SaveWatcher? watcher)
    {
        if (selection is null || watcher is null) return "noSave";
        if (selection.SelectedId is null) return "selectSave";
        if (watcher.Current is null) return watcher.Error is null ? "reading" : "error";
        return watcher.Error is null ? "synced" : "error";
    }

    private static SaveSummaryDto SaveDto(Melvor.Core.Saves.SaveInfo s) => new(
        s.Id, s.Header?.CharacterName, s.Header?.Gamemode,
        s.Header?.Timestamp.ToUniversalTime().ToString("o"), s.FileModifiedUtc.ToString("o"),
        s.Header?.TotalLevel, s.Header?.GP, s.Header?.IsDemo, s.Version,
        string.IsNullOrEmpty(s.Header?.ActiveActionName) ? null : s.Header!.ActiveActionName,
        string.IsNullOrEmpty(s.Header?.ActiveEntityName) ? null : s.Header!.ActiveEntityName,
        s.Error);
}
