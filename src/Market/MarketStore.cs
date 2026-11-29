using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MelonLoader.Utils;

namespace MarketSimulator.Market;

/// <summary>One affix as the Bazaar filters see it. Tier is 0-based, so T7 is 6.</summary>
public sealed class AffixFact
{
    public int Id { get; set; }
    public int Tier { get; set; }
    public bool Sealed { get; set; }
    public bool Prefix { get; set; }
}

/// <summary>The searchable and priceable facts of an item, read once from the game so queries don't unpack items.</summary>
public sealed class ItemFacts
{
    public int BaseType { get; set; }
    public int SubType { get; set; }
    /// <summary>LE.Data.BazaarItemRarity.</summary>
    public int Rarity { get; set; }
    public int UniqueId { get; set; }
    public int LevelRequirement { get; set; }
    public int ClassRequirement { get; set; }
    public int ForgingPotential { get; set; }
    public int LegendaryPotential { get; set; }
    public int WeaversWill { get; set; }
    public bool Corrupted { get; set; }
    public bool SealedPrimordial { get; set; }
    /// <summary>BazaarStallType, or -1 when the game has no stall for the item.</summary>
    public int Stall { get; set; } = -1;
    public List<AffixFact> Affixes { get; set; } = new();
    public string Name { get; set; } = "";
}

/// <summary>A listing, simulated or the player's own. Times are real unix seconds; MarketHour is the simulated clock.</summary>
public sealed class StoredListing
{
    public Guid Id { get; set; }
    public Guid Version { get; set; }
    public string Item { get; set; } = "";
    public ItemFacts Facts { get; set; } = new();
    public long Price { get; set; }
    public int FavorBuyCost { get; set; }
    public bool PlayerOwned { get; set; }
    /// <summary>LE.Data.BazaarItemState.</summary>
    public int State { get; set; } = 1;
    public long ListedAtUnix { get; set; }
    public double ListedAtMarketHour { get; set; }
    public long? SoldAtUnix { get; set; }
    public long SoldForGold { get; set; }
    /// <summary>Set once the gold for a redeemed sale has actually been added to the player.</summary>
    public bool PaidOut { get; set; }

    // Automatic price lowering, set by the player when listing.
    public int? LowerType { get; set; }
    public long? LowerAmount { get; set; }
    public int? LowerFrequency { get; set; }
    public long? FloorPrice { get; set; }
    public long OriginalPrice { get; set; }
    public double? LastLoweredAtMarketHour { get; set; }
    public long? LastLoweredAtUnix { get; set; }

    internal byte[] ItemBytes => Convert.FromBase64String(Item);
}

public sealed class MarketData
{
    public int Version { get; set; } = 1;
    public double MarketHour { get; set; }
    public long LastSavedUnix { get; set; }
    public int Seed { get; set; } = Environment.TickCount;
    public List<StoredListing> Listings { get; set; } = new();
    public long LifetimeGoldEarned { get; set; }
    public long LifetimeGoldSpent { get; set; }
    public int LifetimeItemsSold { get; set; }
    public int LifetimeItemsBought { get; set; }
}

/// <summary>The whole simulated market, saved as JSON in UserData/MarketSimulator. Shared by all offline characters, like the online account-wide Bazaar.</summary>
internal static class MarketStore
{
    // Time spent with the game closed still counts, at real-time speed, up to a week.
    private const double MaxCatchUpHours = 24 * 7;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static bool _dirty;

    internal static MarketData Data { get; private set; } = new();

    /// <summary>Market hours that passed while the game was closed, applied once when offline play starts.</summary>
    internal static double PendingCatchUpHours { get; set; }

    private static string FilePath => Path.Combine(MelonEnvironment.UserDataDirectory, "MarketSimulator", "market.json");

    internal static IEnumerable<StoredListing> Npc => Data.Listings.Where(l => !l.PlayerOwned);
    internal static IEnumerable<StoredListing> Player => Data.Listings.Where(l => l.PlayerOwned);

    internal static long NowUnix => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    internal static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                Data = JsonSerializer.Deserialize<MarketData>(File.ReadAllText(FilePath), Json) ?? new MarketData();
                double away = Math.Clamp((NowUnix - Data.LastSavedUnix) / 3600.0, 0, MaxCatchUpHours);
                PendingCatchUpHours = away;

                // A redeem whose gold never arrived (the game closed or crashed first) can be redeemed again.
                foreach (var l in Data.Listings.Where(l => l.PlayerOwned && l.State == 4 && !l.PaidOut))
                {
                    l.State = 2;
                    Mod.Log.Msg($"{l.Facts.Name}: its gold was never paid out, so it can be redeemed again.");
                }
                Mod.Log.Msg($"Market loaded: {Data.Listings.Count} listings ({Player.Count()} yours), {away:0.#} market hours passed while the game was closed.");
            }
            else Mod.Log.Msg("No saved market yet; stalls fill when first opened.");
        }
        catch (Exception ex)
        {
            // Keep the broken file for inspection rather than overwriting it.
            string backup = FilePath + ".broken-" + NowUnix;
            try { File.Copy(FilePath, backup); } catch { }
            Mod.Log.Error($"Market file could not be read and was set aside as {Path.GetFileName(backup)}: {ex.Message}");
            Data = new MarketData();
        }
    }

    internal static void MarkDirty() => _dirty = true;

    internal static void SaveIfDirty()
    {
        if (_dirty) Save();
    }

    internal static void Save()
    {
        try
        {
            Data.LastSavedUnix = NowUnix;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Data, Json));
            File.Move(temp, FilePath, true);
            _dirty = false;
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Market save failed: {ex.Message}");
        }
    }

    internal static StoredListing Find(Guid id) => Data.Listings.FirstOrDefault(l => l.Id == id);

    internal static void Remove(StoredListing listing)
    {
        Data.Listings.Remove(listing);
        MarkDirty();
    }

    /// <summary>Deletes all simulated listings so the stalls restock with new items. Player listings are kept.</summary>
    internal static void ClearNpcListings()
    {
        Data.Listings.RemoveAll(l => !l.PlayerOwned);
        Save();
    }
}
