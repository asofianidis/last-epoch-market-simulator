using System;
using System.Linq;
using Il2CppLE.Data;
using Il2CppLE.Services.Bazaar;

namespace MarketSimulator.Market;

/// <summary>The simulated sellers: keeps each stall stocked with items rolled by the game's own item generator.</summary>
internal static class NpcMarket
{
    // Rolling stops after this many misses in a row, e.g. if the game won't roll items for a stall.
    private const int MaxAttemptsPerItem = 6;

    private static readonly Random Rng = new();

    internal static int Count(BazaarStallType stall) =>
        MarketStore.Npc.Count(l => l.Facts.Stall == (int)stall && l.State == (int)BazaarItemState.Unsold);

    /// <summary>Tops a stall up to the configured size. Runs when the stall is browsed, on the game's main thread.</summary>
    internal static void Restock(BazaarStallType stall)
    {
        int missing = Settings.StallSize - Count(stall);
        if (missing <= 0) return;

        int added = 0, misses = 0, noItem = 0, wrongStall = 0;
        string lastWrong = "";
        while (added < missing && misses < missing * MaxAttemptsPerItem)
        {
            var listing = TryCreate(stall, out int rolledStall);
            if (listing == null)
            {
                misses++;
                if (rolledStall == NoItem) noItem++;
                else
                {
                    wrongStall++;
                    lastWrong = rolledStall >= 0 ? ((BazaarStallType)rolledStall).ToString() : "none";
                }
                continue;
            }
            MarketStore.Data.Listings.Add(listing);
            added++;
        }

        if (added > 0)
        {
            MarketStore.MarkDirty();
            Mod.FirstUse("Restock", $"{stall}: {added} new listings");
        }
        if (added < missing)
        {
            string generator = Il2Cpp.GenerateItems.instance == null ? "missing" : "found";
            Mod.Log.Warning($"Stall {stall}: only {added} of {missing} items could be rolled. " +
                $"{noItem} rolls gave no item (item generator {generator}), {wrongStall} belonged at another stall (last: {lastWrong}).");
        }
    }

    private const int NoItem = -2;

    private static StoredListing TryCreate(BazaarStallType stall, out int rolledStall)
    {
        rolledStall = NoItem;
        var item = GameAccess.RollStallItem(stall, Rng);
        if (item == null) return null;

        var facts = GameAccess.ReadFacts(item);
        rolledStall = facts.Stall;
        // The generator can roll something that belongs at a neighbouring stall, such as a generic idol.
        if (facts.Stall != (int)stall) return null;

        // Listed some time in the last two days, so "newest first" looks like a living market.
        double ageHours = Rng.NextDouble() * 48;
        return new StoredListing
        {
            Id = Guid.NewGuid(),
            Version = Guid.NewGuid(),
            Item = Convert.ToBase64String(GameAccess.Serialize(item)),
            Facts = facts,
            Price = Pricing.AskingPrice(facts, Rng),
            FavorBuyCost = BazaarItemRarityHelper.GetFavorBuyPrice(item),
            PlayerOwned = false,
            State = (int)BazaarItemState.Unsold,
            ListedAtUnix = MarketStore.NowUnix - (long)(ageHours * 3600 / Math.Max(Settings.MarketSpeed, 1)),
            ListedAtMarketHour = MarketStore.Data.MarketHour - ageHours,
        };
    }
}
