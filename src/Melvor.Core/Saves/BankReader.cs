namespace Melvor.Core.Saves;

public static class BankReader
{
    public const string BankEntity = "MelvorBase:Bank";
    public const string InventoryComponent = "Inventory";
    public const string WalletComponent = "Wallet";

    /// <summary>Currency id → amount (CurrencyWalletComponent.WriteTo: count × (amount, id)). Prayer points are here too.</summary>
    public static Dictionary<string, long> ReadWallet(this SaveFile save)
    {
        var amounts = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!save.HasComponent(BankEntity, WalletComponent)) return amounts;
        using var r = save.OpenComponent(BankEntity, WalletComponent);
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            long amount = r.ReadInt64();
            amounts[r.ReadString()] = amount;
        }
        return amounts;
    }

    /// <summary>
    /// Item id → total quantity in the bank (BankInventoryComponent.ReadFrom → tabs →
    /// StackableInventory.ReadFrom). The placeholder flag only means "keep the slot when it reaches
    /// 0" (StackableInventory removes a stack at MinStackQuantity unless IsPlaceholder); the quantity
    /// is always real, so it is counted as-is.
    /// </summary>
    public static Dictionary<string, long> ReadBank(this SaveFile save, string componentId = InventoryComponent)
    {
        using var r = save.OpenComponent(BankEntity, componentId);
        r.ReadInt32(); // DefaultNewItemTab
        int tabs = r.ReadInt32();
        var totals = new Dictionary<string, long>(StringComparer.Ordinal);
        for (int t = 0; t < tabs; t++)
        {
            // StackableInventory.ReadFrom
            r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); // MaxStacks, MinStackQuantity, MaxStackQuantity
            r.ReadBoolean(); r.ReadBoolean();            // AllowStackCombining, AllowSameItemStacks
            int stacks = r.ReadInt32();
            for (int s = 0; s < stacks; s++)
            {
                int quantity = r.ReadInt32();
                r.ReadBoolean(); // IsPlaceholder
                if (save.Version >= SaveFile.VersionAlpha0_4_4) r.ReadBoolean(); // IsLocked
                string item = r.ReadString();
                totals[item] = totals.GetValueOrDefault(item) + quantity;
            }
            // BankTabInventory.ReadFrom: label, associated tags (Alpha0_8_0+), then an optional
            // tab icon item (Alpha0_11_7+: bool hasIcon, item id)
            r.ReadString();
            int tags = r.ReadInt32();
            for (int i = 0; i < tags; i++) { r.ReadBoolean(); r.ReadBoolean(); r.ReadString(); }
            if (save.Version >= SaveFile.VersionAlpha0_11_7 && r.ReadBoolean()) r.ReadString(); // IconItem
        }
        return totals;
    }
}
