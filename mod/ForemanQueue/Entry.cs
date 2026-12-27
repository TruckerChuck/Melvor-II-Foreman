using System;
using System.Threading;
using System.Threading.Tasks;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Saves;
using Godot;

namespace ForemanQueue;

/// <summary>Finds the game once it is on screen, and follows which character is being played.</summary>
public static class Entry
{
    public const string Version = "1.1.2";
    public static void LogTo(string file) => Log.File = file;

    private static readonly Runner Queue = new();
    private static readonly Link Files = new(Queue, Link.DefaultFolder);
    private static IGameState? _playing;
    private static Main? _main;
    private static Panel? _panel;
    private static ulong _looked;

    /// <summary>The game's window isn't there yet: ask for a turn on its own thread until it is.</summary>
    internal static void Start()
    {
        Log.Write($"Foreman Queue {Version} started");
        Task.Run(async () =>
        {
            for (int i = 0; i < 1200 && _main is null; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
                Callable.From(Find).CallDeferred();
            }
            if (_main is null) Log.Write("the game's window never came up");
        });
    }

    private static void Find()
    {
        if (_main is not null || Engine.GetMainLoop() is not SceneTree { Root: { } root } tree) return;
        if (Search(root, 3) is not { } main || !main.IsNodeReady()) return;
        _main = main;
        Queue.PlayedOn = System.Environment.CurrentManagedThreadId;
        main.StateChanged += (_, e) => Guard(() => Changed(e.NewValue));
        SaveManager.LocalSaved += (_, _) => Guard(Files.Saved);
        tree.ProcessFrame += () => Guard(Frame);
        Guard(() => Changed(main.State));
        Log.Write("found the game");
    }

    private static Main? Search(Node node, int deep)
    {
        if (node is Main main) return main;
        if (deep > 0)
            foreach (var child in node.GetChildren())
                if (Search(child, deep - 1) is { } found) return found;
        return null;
    }

    private static void Changed(IApplicationState? state)
    {
        if (state is not IGameState { Game: { } game } playing)
        {
            if (_playing is not null) Files.Closed();
            _playing = null;
            return;
        }
        if (ReferenceEquals(_playing?.Game, game)) return;
        _playing = playing;
        if (game.IsSaveLoaded) Files.Loaded(game);
        // Right as the save is loaded, before the game works out the time you were away.
        else game.SaveLoaded += (_, _) => Guard(() => Files.Loaded(game));
    }

    private static void Frame()
    {
        _panel ??= new Panel(Queue, _main!.GetTree().Root, System.IO.Path.Combine(Link.DefaultFolder, "panel.json"));
        _panel.Refresh(_playing is not null);
        ulong now = Time.GetTicksMsec();
        if (now - _looked < 1000) return;
        _looked = now;
        Files.Look();
    }

    private static int _errors;

    /// <summary>Whatever goes wrong here stays here: the game goes on. After a few times the queue stops trying.</summary>
    private static void Guard(Action act)
    {
        if (_errors > 20) return;
        try { act(); }
        catch (Exception e)
        {
            Log.Write($"error: {e}");
            if (++_errors > 20) { Log.Write("too many errors: the queue is off until the next start"); Queue.Unbind(); }
        }
    }
}
