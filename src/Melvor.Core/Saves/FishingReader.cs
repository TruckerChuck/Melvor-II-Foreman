using System.Text;

namespace Melvor.Core.Saves;

public static class FishingReader
{
    public const string FishingEntity = "MelvorBase:Fishing";

    /// <summary>
    /// Priority fish per fishing recipe: recipe id → item id. FishingActionComponent.WriteTo: bool IsStarted,
    /// TickTimer { bool, int, int, int }, bool hasLocation [location], bool hasRecipe [recipe], int locations ×
    /// { location, region }, int recipes × { recipe, region ActiveFishingRecipe { bool hasPriority [item] } }.
    /// Recipes without a priority are left out. A truncated layout yields what was read.
    /// </summary>
    public static Dictionary<string, string> ReadFishingPriorities(this SaveFile save)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!save.HasComponent(FishingEntity, "Action")) return result;
        try
        {
            using var r = save.OpenComponent(FishingEntity, "Action");
            r.ReadBoolean();                                 // ActionComponent.IsStarted
            r.ReadBoolean(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); // ActionTimer
            if (r.ReadBoolean()) r.ReadString();             // current location
            if (r.ReadBoolean()) r.ReadString();             // current recipe
            int locations = r.ReadInt32();
            for (int i = 0; i < locations; i++) { r.ReadString(); r.ReadBytes(r.ReadInt32()); }
            int recipes = r.ReadInt32();
            for (int i = 0; i < recipes; i++)
            {
                string recipe = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                using var x = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
                if (region.Length > 1 && x.ReadBoolean()) result[recipe] = x.ReadString();
            }
        }
        catch (EndOfStreamException) { /* keep what was read */ }
        return result;
    }

    /// <summary>The bait selected (null: none, or an old save). FishingBaitComponent.WriteTo: bool HasBait [item].</summary>
    public static string? ReadFishingBait(this SaveFile save)
    {
        if (!save.HasComponent(FishingEntity, "BaitComponent")) return null;
        try
        {
            using var r = save.OpenComponent(FishingEntity, "BaitComponent");
            return r.ReadBoolean() ? r.ReadString() : null;
        }
        catch (EndOfStreamException) { return null; }
    }
}
