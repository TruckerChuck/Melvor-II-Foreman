using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using ForemanQueue;

// The engine starts the assembly that override.cfg names by calling this very method. It hands over to the game's own one, so the game
// starts exactly as it always does (whatever engine version made it), and then the queue is started beside it.
namespace GodotPlugins.Game
{
    internal static class Main
    {
        [UnmanagedCallersOnly(EntryPoint = "godotsharp_game_main_init")]
        private static byte InitializeFromGameProject(nint godot, nint callbacksOut, nint callbacksIn, int callbacksSize) =>
            Boot.Run(godot, callbacksOut, callbacksIn, callbacksSize);
    }
}

namespace ForemanQueue
{
    internal static class Boot
    {
        private const string GameAssembly = "GamesByMalcs.Melvor2";

        /// <summary>Nothing of the game or the engine may be mentioned here: they can only be found once Resolving is set.</summary>
        public static unsafe byte Run(nint godot, nint callbacksOut, nint callbacksIn, int callbacksSize)
        {
            string mine = Path.GetDirectoryName(typeof(Boot).Assembly.Location)!;
            string root = Path.GetDirectoryName(mine)!;
            string data = Directory.EnumerateDirectories(root, $"data_{GameAssembly}_*").First(d => File.Exists(Path.Combine(d, GameAssembly + ".dll")));
            string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MelvorIIForeman", "queue", "log.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.WriteAllText(log, "");
                Log.File = log;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            var context = AssemblyLoadContext.GetLoadContext(typeof(Boot).Assembly)!;
            context.Resolving += (c, name) => Path.Combine(data, name.Name + ".dll") is var file && File.Exists(file) ? c.LoadFromAssemblyPath(file) : null;
            context.ResolvingUnmanagedDll += (_, name) => new[] { name, name + ".dll", name + ".so", "lib" + name + ".so" }.Select(n => Path.Combine(data, n))
                .Where(File.Exists).Select(NativeLibrary.Load).FirstOrDefault();
            string dll = Path.Combine(data, GameAssembly + ".dll");
            // Looked at first: should an updated game not start this way, its next start is a plain one.
            string? why = "the game's version couldn't be read";
            try { why = Changed(mine, root, dll); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var game = context.LoadFromAssemblyPath(dll);
            var start = game.GetType("GodotPlugins.Game.Main", true)!.GetMethod("InitializeFromGameProject", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            byte ok = ((delegate* unmanaged<nint, nint, nint, int, byte>)start.MethodHandle.GetFunctionPointer())(godot, callbacksOut, callbacksIn, callbacksSize);

            // From here on the game runs, whatever becomes of the queue.
            try
            {
                if (ok == 0) Log.Write("the game didn't start");
                else if (why is not null) Log.Write(why);
                else Entry.Start();
            }
            catch (Exception e) { Log.Write($"the queue didn't start: {e}"); }
            return ok;
        }

        /// <summary>
        /// Melvor II Foreman leaves the fingerprint of the game version it checked the queue against. Another one: the game was updated, so
        /// the queue stays out of the way, and out of the next start too, until Foreman has checked it again.
        /// </summary>
        private static string? Changed(string mine, string root, string dll)
        {
            string known = Path.Combine(mine, "game.sha256");
            using var file = File.OpenRead(dll);
            string now = Convert.ToHexString(SHA256.HashData(file));
            if (File.Exists(known) && string.Equals(File.ReadAllText(known).Trim(), now, StringComparison.OrdinalIgnoreCase)) return null;
            try { File.Delete(Path.Combine(root, "override.cfg")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return "the game was updated: the queue is off until Melvor II Foreman has checked it";
        }
    }
}
