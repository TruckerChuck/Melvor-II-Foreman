using System.IO.Compression;
using System.Text;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>A save written the way the game does, with only what a test needs, so tests of what depends on one need nobody's save.</summary>
public sealed class MadeUpSave
{
    public Dictionary<string, int> Levels { get; init; } = [];
    public Dictionary<string, int> Bank { get; init; } = [];
    /// <summary>Slot → item, and how many (arrows).</summary>
    public Dictionary<string, (string Item, int Quantity)> Worn { get; init; } = [];
    public Dictionary<string, (string Item, int Quantity)> Stored { get; init; } = [];
    public Dictionary<string, string> Stances { get; init; } = [];
    public string? Food { get; init; }
    public string? Spell { get; init; }
    /// <summary>Prayer slot → the prayer on in it.</summary>
    public Dictionary<string, string> Prayers { get; init; } = [];
    /// <summary>Skill → toolbelt slot → item, and how many (potions).</summary>
    public Dictionary<string, Dictionary<string, (string Item, int Quantity)>> Toolbelts { get; init; } = [];
    /// <summary>Shop purchase → how many.</summary>
    public Dictionary<string, int> Bought { get; init; } = [];
    public List<string> Pets { get; init; } = [];
    /// <summary>How many hens stand in a pen on the first field.</summary>
    public int Hens { get; init; }
    /// <summary>Master → its task: monster, length, progress.</summary>
    public Dictionary<string, (string Enemy, int Length, int Progress)> Tasks { get; init; } = [];

    private static string Q(string id) => id.Contains(':') ? id : "MelvorBase:" + id;
    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8)) write(w);
        return ms.ToArray();
    }
    private static void Region(BinaryWriter w, byte[] region) { w.Write(region.Length); w.Write(region); }
    private static void Maybe(BinaryWriter w, string? id) { w.Write(id is not null); if (id is not null) w.Write(Q(id)); }

    private static void Slots(BinaryWriter w, Dictionary<string, (string Item, int Quantity)> slots)
    {
        w.Write(slots.Count);
        foreach (var (slot, (item, quantity)) in slots)
        {
            w.Write(Q(slot));
            Region(w, Bytes(r => { r.Write(quantity); r.Write(false); Maybe(r, item); }));
        }
    }

    public SaveFile Read() => SaveFile.Parse(Raw());

    public void WriteTo(string path)
    {
        using var file = File.Create(path);
        using var brotli = new BrotliStream(file, CompressionLevel.Fastest);
        brotli.Write(Raw());
    }

    /// <summary>In a file of its own, read by a watcher that a test can hand to the views.</summary>
    public SaveWatcher Watch()
    {
        string path = Path.Combine(Path.GetTempPath(), $"made-up-{Guid.NewGuid():N}.sav");
        WriteTo(path);
        var watch = new SaveWatcher(() => path, TimeSpan.FromHours(1));
        for (int i = 0; i < 200 && watch.Current is null && watch.Error is null; i++) { watch.Poll(); Thread.Sleep(5); }
        File.Delete(path);
        return watch.Current is null ? throw new InvalidOperationException(watch.Error ?? "not read") : watch;
    }

    private byte[] Raw()
    {
        var entities = new Dictionary<string, Dictionary<string, byte[]>>();
        Dictionary<string, byte[]> Of(string entity) => entities.TryGetValue(Q(entity), out var c) ? c : entities[Q(entity)] = [];
        foreach (var (skill, level) in Levels) Of(skill)["Experience"] = Bytes(w => w.Write((double)ExperienceTable.XpForLevel(level)));
        Of("Bank")["Inventory"] = Bytes(w =>
        {
            w.Write(0); w.Write(1);
            w.Write(0); w.Write(0); w.Write(0); w.Write(false); w.Write(false);
            w.Write(Bank.Count);
            foreach (var (item, quantity) in Bank) { w.Write(quantity); w.Write(false); w.Write(false); w.Write(Q(item)); }
            w.Write("Bank"); w.Write(0); w.Write(false);
        });
        Of("Combat")["Equipment"] = Bytes(w =>
        {
            Slots(w, Worn);
            w.Write(Stored.Count > 0 ? 1 : 0);
            if (Stored.Count > 0) { w.Write("Stored"); Region(w, Bytes(r => Slots(r, Stored))); }
        });
        Of("Combat")["Player"] = Bytes(w => { w.Write(Stances.Count); foreach (var (type, stance) in Stances) { w.Write(Q(type)); w.Write(Q(stance)); } });
        Of("Combat")["Food"] = Bytes(w => Maybe(w, Food));
        Of("Combat")["MagicSpells"] = Bytes(w => { Maybe(w, Spell); Maybe(w, null); Maybe(w, null); });
        Of("Combat")["Prayer"] = Bytes(w => { w.Write(Prayers.Count); foreach (var (slot, prayer) in Prayers) { w.Write(Q(slot)); Region(w, Bytes(r => Maybe(r, prayer))); } });
        foreach (var (skill, slots) in Toolbelts)
            Of(skill)["Toolbelt"] = Bytes(w => { w.Write(slots.Count); foreach (var (slot, (item, quantity)) in slots) { w.Write(Q(slot)); Region(w, Bytes(r => { r.Write(quantity); Maybe(r, item); })); } });
        Of("Shop")["Shop"] = Bytes(w =>
        {
            w.Write(false); w.Write(false); w.Write(false); w.Write(0); w.Write(0);
            w.Write(Bought.Count);
            foreach (var (purchase, quantity) in Bought) { w.Write(quantity); w.Write(Q(purchase)); }
        });
        Of("Skilling")["Pets"] = Bytes(w => { w.Write(Pets.Count); foreach (var pet in Pets) { w.Write(Q(pet)); Region(w, Bytes(r => r.Write(true))); } });
        if (Hens > 0)
            Of("Ranching")["Passive"] = Bytes(w =>
            {
                static void Queued(BinaryWriter q) { q.Write(false); q.Write(0); q.Write(0); q.Write(0L); q.Write(0); }
                for (int t = 0; t < 4; t++) { w.Write(false); w.Write(0); w.Write(0); w.Write(0); }
                for (int t = 0; t < 9; t++) w.Write(false);
                w.Write(0L); w.Write(1); w.Write(Q("Field"));
                Region(w, Bytes(l =>
                {
                    l.Write(true); l.Write(true); l.Write(Q("Pen"));
                    Region(l, Bytes(e =>
                    {
                        Queued(e); e.Write(1.0); e.Write(Hens);
                        for (int i = 0; i < Hens; i++)
                        {
                            e.Write(Q("Hen"));
                            Region(e, Bytes(a => { a.Write(false); a.Write(1.0); a.Write(1.0); a.Write(0.9); a.Write(false); a.Write(0); a.Write(""); a.Write(0); a.Write(1000.0); a.Write(0.0); }));
                        }
                        e.Write(0); Queued(e); e.Write(0);
                    }));
                }));
            });
        Of("Slayer")["Tasks"] = Bytes(w =>
        {
            w.Write(Tasks.Count);
            foreach (var (master, (enemy, length, progress)) in Tasks)
            {
                w.Write(Q(master));
                Region(w, Bytes(r => { Maybe(r, enemy); r.Write(length); r.Write(progress); r.Write(false); r.Write(true); r.Write(0); }));
            }
        });
        return Bytes(w =>
        {
            w.Write(SaveFile.NewestKnownVersion);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard"); w.Write(DateTime.UtcNow.ToBinary());
            for (int i = 0; i < 4; i++) w.Write("");
            w.Write(0); w.Write(0L); w.Write(0L); w.Write(false);
            w.Write(entities.Count);
            foreach (var (entity, components) in entities)
            {
                w.Write(entity);
                Region(w, Bytes(r => { r.Write(components.Count); foreach (var (id, bytes) in components) { r.Write(id); Region(r, bytes); } }));
            }
        });
    }
}
