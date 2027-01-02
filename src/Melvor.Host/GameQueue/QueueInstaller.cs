using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Melvor.Host.GameQueue;

/// <summary>
/// Puts the queue (mod/ForemanQueue, built into this app) into the game folder, and takes it out again. No file of the game is changed:
/// it adds override.cfg, a file the engine looks for, which names what to start, and one folder of its own beside the game's, with the queue and
/// a copy of the .NET files the game itself comes with. Taking it out deletes those two.
/// </summary>
internal sealed class QueueInstaller(string gameDir, byte[] queue)
{
    public const string Name = "ForemanQueue";
    private const string GameAssembly = "GamesByMalcs.Melvor2";
    private const string Override = "[dotnet]\n\nproject/assembly_name=\"" + Name + "\"\n";

    private string OverrideFile => Path.Combine(gameDir, "override.cfg");
    private string? GameData => Directory.Exists(gameDir)
        ? Directory.EnumerateDirectories(gameDir, $"data_{GameAssembly}_*").FirstOrDefault(d => File.Exists(Path.Combine(d, GameAssembly + ".dll"))) : null;
    private string Mine(string data) => Path.Combine(gameDir, Path.GetFileName(data).Replace(GameAssembly, Name, StringComparison.Ordinal));

    /// <summary>on: it starts with the game. off. updated: the game changed since, so it stays out until it's turned on again. old: this app brings a newer one that it needs. older: it brings a newer one, but this one does. other: another mod loader is there.</summary>
    public string State()
    {
        if (GameData is not { } data) return "missing";
        string mine = Path.Combine(Mine(data), Name + ".dll");
        bool added = File.Exists(mine);
        if (File.Exists(OverrideFile) && !File.ReadAllText(OverrideFile).Contains(Name, StringComparison.Ordinal)) return "other";
        if (!added) return "off";
        if (!string.Equals(Fingerprint(data), Known(data), StringComparison.OrdinalIgnoreCase)) return "updated";
        if (!File.Exists(OverrideFile)) return "off";
        byte[] there = File.ReadAllBytes(mine);
        return there.AsSpan().SequenceEqual(queue) ? "on" : VersionOf(there) >= Needed ? "older" : "old";
    }

    /// <summary>The version in the game folder (null: none).</summary>
    public Version? Installed => GameData is { } data && Path.Combine(Mine(data), Name + ".dll") is var f && File.Exists(f) ? VersionOf(File.ReadAllBytes(f)) : null;

    /// <summary>
    /// The first queue that understands all this app sends. Raise it when a step says something new. Before 1.2.2 a new list could stop the game
    /// halfway through a tick while it worked out time away, and it then hung on that screen; before 1.2.3 "30 times" counted every step of a craft
    /// and never a lap. Those take no more lists.
    /// </summary>
    internal static readonly Version Needed = new(1, 2, 4);

    /// <summary>What the queue calls itself (Entry.Version), read without running it. 0.0 when it doesn't say.</summary>
    internal static Version VersionOf(byte[] dll)
    {
        try
        {
            using var pe = new PEReader(new MemoryStream(dll));
            var md = pe.GetMetadataReader();
            foreach (var h in md.TypeDefinitions.Select(md.GetTypeDefinition).Where(t => md.StringComparer.Equals(t.Name, "Entry") && md.StringComparer.Equals(t.Namespace, Name)))
                foreach (var f in h.GetFields().Select(md.GetFieldDefinition).Where(f => md.StringComparer.Equals(f.Name, "Version") && !f.GetDefaultValue().IsNil))
                {
                    var c = md.GetConstant(f.GetDefaultValue());
                    if (c.TypeCode == ConstantTypeCode.String && Version.TryParse(md.GetBlobReader(c.Value).ReadConstant(c.TypeCode) as string, out var v)) return v;
                }
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException) { }
        return new Version(0, 0);
    }

    private (string Game, bool Has)? _belt;

    /// <summary>
    /// Whether this game version has the toolbelt the queue (1.4.0 and up) knows how to fill. It looks for that by name while it runs, and leaves the
    /// tools alone without it, so this is not one of the things it can't do without.
    /// </summary>
    public bool HasToolbelt()
    {
        if (GameData is not { } data) return false;
        string game = Fingerprint(data);
        if (_belt is { } known && known.Game == game) return known.Has;
        var have = Members(data);
        bool Is(string type, string member) => have.Any(t => (t.Key == type || t.Key.EndsWith("." + type, StringComparison.Ordinal)) && t.Value.Contains(member));
        bool has = Is("ToolbeltEquippingComponent", "EquipItem") && Is("ToolbeltComponent", "GetAvailableSlotsForItem");
        _belt = (game, has);
        return has;
    }

    private string? Known(string data) => Path.Combine(Mine(data), "game.sha256") is var f && File.Exists(f) ? File.ReadAllText(f).Trim() : null;

    private (string File, long Length, DateTime Written, string Hash)? _hashed;

    private string Fingerprint(string data)
    {
        var f = new FileInfo(Path.Combine(data, GameAssembly + ".dll"));
        if (_hashed is { } h && h.File == f.FullName && h.Length == f.Length && h.Written == f.LastWriteTimeUtc) return h.Hash;
        using var s = f.OpenRead();
        string hash = Convert.ToHexString(SHA256.HashData(s));
        _hashed = (f.FullName, f.Length, f.LastWriteTimeUtc, hash);
        return hash;
    }

    /// <summary>Null when done, else why not.</summary>
    public string? TurnOn()
    {
        try
        {
            if (GameData is not { } data) return "The game's folder has no .NET files where they should be.";
            if (State() == "other") return "Another mod loader is in the game folder (override.cfg). Only one can start the game: take that one out first.";
            if (Missing(data) is { Count: > 0 } missing) return $"This game version works differently, so the queue can't run in it yet ({string.Join(", ", missing.Take(3))}).";
            string mine = Mine(data);
            // While the game runs with it, it can't be replaced: say so before anything is touched.
            if (Path.Combine(mine, Name + ".dll") is var inUse && File.Exists(inUse)) using (File.Open(inUse, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            // Off while its files change, so a start in between is a plain one.
            File.Delete(OverrideFile);
            Directory.CreateDirectory(mine);
            foreach (var f in new DirectoryInfo(data).EnumerateFiles().Where(f => IsRuntime(f.Name)))
            {
                var to = new FileInfo(Path.Combine(mine, f.Name));
                if (!to.Exists || to.Length != f.Length || to.LastWriteTimeUtc != f.LastWriteTimeUtc) { f.CopyTo(to.FullName, true); File.SetLastWriteTimeUtc(to.FullName, f.LastWriteTimeUtc); }
            }
            File.Copy(Path.Combine(data, GameAssembly + ".runtimeconfig.json"), Path.Combine(mine, Name + ".runtimeconfig.json"), true);
            string dll = Path.Combine(mine, Name + ".dll");
            if (!File.Exists(dll) || !File.ReadAllBytes(dll).AsSpan().SequenceEqual(queue)) File.WriteAllBytes(dll, queue);
            File.WriteAllText(Path.Combine(mine, "game.sha256"), Fingerprint(data));
            File.WriteAllText(OverrideFile, Override);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't write to the game folder. Close the game and try again. ({e.Message})"; }
    }

    /// <summary>Null when done, else why not.</summary>
    public string? TurnOff()
    {
        try
        {
            if (File.Exists(OverrideFile) && File.ReadAllText(OverrideFile).Contains(Name, StringComparison.Ordinal)) File.Delete(OverrideFile);
            if (GameData is { } data && Directory.Exists(Mine(data))) Directory.Delete(Mine(data), true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(OverrideFile) ? $"Couldn't take it out of the game folder. ({e.Message})" : "It won't start with the game any more. Its files are in use: close the game and turn it off again to delete them.";
        }
    }

    /// <summary>The .NET files the game is shipped with, not the game's own or its libraries.</summary>
    internal static bool IsRuntime(string file) => file != "createdump.exe" && new[] { "System.", "Microsoft.", "mscor", "clr", "coreclr", "host", "netstandard", "WindowsBase", "msquic",
        "libSystem.", "libcoreclr", "libclr", "libhost", "libmscor", "libmsquic" }.Any(p => file.StartsWith(p, StringComparison.Ordinal)) && !file.EndsWith(".json", StringComparison.Ordinal);

    // ---- does it fit this game version? ----

    /// <summary>What the queue finds by name while it runs.</summary>
    private static readonly (string Type, string Member)[] ByName =
    [
        ("GodotPlugins.Game.Main", "InitializeFromGameProject"), ("GamesByMalcs.Melvor2.Game", "<TickingEntities>k__BackingField"), ("GamesByMalcs.Melvor2.Components.CraftingAction.CraftingActionComponent`2", "add_RecipeCreated"),
        ("GamesByMalcs.Melvor2.Components.CraftingAction.CraftingRecipeCreatedEventArgs`1", "get_IsSuccess"),
    ];

    /// <summary>Every type of the game and the engine, with its methods and fields.</summary>
    private static Dictionary<string, HashSet<string>> Members(string data)
    {
        var have = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string dll in new[] { GameAssembly, "GodotSharp" })
        {
            using var pe = new PEReader(File.OpenRead(Path.Combine(data, dll + ".dll")));
            var md = pe.GetMetadataReader();
            foreach (var h in md.TypeDefinitions)
            {
                var t = md.GetTypeDefinition(h);
                string name = NameOf(md, h);
                var members = have[name] = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in t.GetMethods()) members.Add($"{md.GetString(md.GetMethodDefinition(m).Name)}/{Parameters(md, md.GetMethodDefinition(m).Signature)}");
                foreach (var m in t.GetMethods()) members.Add(md.GetString(md.GetMethodDefinition(m).Name));
                foreach (var f in t.GetFields()) members.Add(md.GetString(md.GetFieldDefinition(f).Name));
            }
        }
        return have;
    }

    /// <summary>What the queue uses of the game and the engine that this version doesn't have (empty: it fits).</summary>
    internal IReadOnlyList<string> Missing(string data)
    {
        var have = Members(data);
        var missing = new List<string>();
        using var minePe = new PEReader(new MemoryStream(queue));
        var mine = minePe.GetMetadataReader();
        bool Theirs(TypeReferenceHandle h)
        {
            var scope = mine.GetTypeReference(h).ResolutionScope;
            return scope.Kind == HandleKind.TypeReference ? Theirs((TypeReferenceHandle)scope)
                : scope.Kind == HandleKind.AssemblyReference && mine.GetString(mine.GetAssemblyReference((AssemblyReferenceHandle)scope).Name) is GameAssembly or "GodotSharp";
        }
        foreach (var h in mine.TypeReferences)
            if (Theirs(h) && !have.ContainsKey(NameOf(mine, h))) missing.Add(NameOf(mine, h));
        foreach (var h in mine.MemberReferences)
        {
            var m = mine.GetMemberReference(h);
            if (m.Parent.Kind != HandleKind.TypeReference || !Theirs((TypeReferenceHandle)m.Parent)) continue;
            string type = NameOf(mine, (TypeReferenceHandle)m.Parent), name = mine.GetString(m.Name);
            if (!have.TryGetValue(type, out var members)) continue;
            string wanted = m.GetKind() == MemberReferenceKind.Method ? $"{name}/{Parameters(mine, m.Signature)}" : name;
            if (!members.Contains(wanted)) missing.Add($"{type[(type.LastIndexOf('.') + 1)..]}.{name}");
        }
        foreach (var (type, member) in ByName)
            if (!have.TryGetValue(type, out var members) || !members.Contains(member)) missing.Add($"{type[(type.LastIndexOf('.') + 1)..]}.{member}");
        return missing.Distinct().ToList();
    }

    private static int Parameters(MetadataReader md, BlobHandle signature)
    {
        var b = md.GetBlobReader(signature);
        var header = b.ReadSignatureHeader();
        if (header.IsGeneric) b.ReadCompressedInteger();
        return b.ReadCompressedInteger();
    }

    private static string NameOf(MetadataReader md, TypeDefinitionHandle h)
    {
        var t = md.GetTypeDefinition(h);
        return t.GetDeclaringType() is { IsNil: false } outer ? $"{NameOf(md, outer)}+{md.GetString(t.Name)}" : Full(md.GetString(t.Namespace), md.GetString(t.Name));
    }

    private static string NameOf(MetadataReader md, TypeReferenceHandle h)
    {
        var t = md.GetTypeReference(h);
        return t.ResolutionScope.Kind == HandleKind.TypeReference ? $"{NameOf(md, (TypeReferenceHandle)t.ResolutionScope)}+{md.GetString(t.Name)}" : Full(md.GetString(t.Namespace), md.GetString(t.Name));
    }

    private static string Full(string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";
}
