using System;
using MelonLoader;

namespace MarketSimulator;

/// <summary>Values live in UserData/MelonPreferences.cfg under [MarketSimulator], and the F6 menu edits them.</summary>
internal static class Settings
{
    private static MelonPreferences_Category _category;

    internal static MelonPreferences_Entry<bool> Enabled, ChargeFavor, ChargeListingTax, RequireRank;
    internal static MelonPreferences_Entry<int> ListingsPerStall;
    internal static MelonPreferences_Entry<float> PriceMultiplierEntry, MarketSpeedEntry, BuyerDemandEntry;

    /// <summary>Scales every price the simulated market asks for and suggests.</summary>
    internal static float PriceMultiplier => Math.Clamp(PriceMultiplierEntry.Value, 0.01f, 100f);

    /// <summary>Simulated market hours per real hour. Drives sales, price lowering and stock turnover.</summary>
    internal static float MarketSpeed => Math.Clamp(MarketSpeedEntry.Value, 0f, 1000f);

    /// <summary>How eagerly simulated buyers pick up your listings. 1 = a fairly priced item sells in about two market hours.</summary>
    internal static float BuyerDemand => Math.Clamp(BuyerDemandEntry.Value, 0f, 100f);

    internal static int StallSize => Math.Clamp(ListingsPerStall.Value, 5, 500);

    internal static void Load()
    {
        var c = _category = MelonPreferences.CreateCategory("MarketSimulator", "Market Simulator");

        Enabled = c.CreateEntry("Enabled", true, description: "Master switch. The mod never does anything in online play.");
        ListingsPerStall = c.CreateEntry("ListingsPerStall", 60, description: "How many simulated listings each Bazaar stall keeps in stock (5 to 500).");
        PriceMultiplierEntry = c.CreateEntry("PriceMultiplier", 1f, description: "Scales the prices of simulated listings and price suggestions. 1 = normal.");
        MarketSpeedEntry = c.CreateEntry("MarketSpeed", 6f, description: "Simulated market hours per real hour of play. Higher means your items sell, and stock changes, faster.");
        BuyerDemandEntry = c.CreateEntry("BuyerDemand", 1f, description: "How eagerly simulated buyers buy your listings. 0 = nobody buys, 1 = normal.");
        ChargeFavor = c.CreateEntry("ChargeFavor", true, description: "Buying, listing and unlisting cost Merchant's Guild favor, like online.");
        ChargeListingTax = c.CreateEntry("ChargeListingTax", true, description: "Sold items pay the Bazaar tax, like online.");
        RequireRank = c.CreateEntry("RequireRank", true, description: "Buying an item needs the same Merchant's Guild rank as online.");

        Save();
    }

    internal static void Save() => _category.SaveToFile(false);

    internal static void ResetToDefaults()
    {
        foreach (var entry in _category.Entries) entry.ResetToDefault();
    }
}
