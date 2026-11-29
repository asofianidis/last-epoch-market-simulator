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
            string generator = GameAccess.Generator() == null ? "missing" : "found";
            Mod.Log.Warning($"Stall {stall}: only {added} of {missing} items could be rolled. " +
                $"{noItem} rolls gave no item (item generator {generator}), {wrongStall} belonged at another stall (last: {lastWrong}).");
        }
    }

    private const int NoItem = -2;
    // Background stocking gives up on a stall for a while after this many failed rolls in a row.
    private const int BackgroundMissLimit = 20;
    private const float BackgroundRetrySeconds = 30f;

    private static int _backgroundMisses;
    private static float _backgroundPausedUntil;
    private static bool? _loggedGenerator;

    /// <summary>
    /// Rolls one item per frame for the emptiest stall, whenever the game's item generator is available.
    /// Stalls then fill up wherever you play, even if the Bazaar scene has no generator of its own.
    /// </summary>
    internal static void PauseBackground() => _backgroundPausedUntil = UnityEngine.Time.unscaledTime + BackgroundRetrySeconds;

    internal static void BackgroundStock()
    {
        if (UnityEngine.Time.unscaledTime < _backgroundPausedUntil) return;

        bool available = GameAccess.Generator() != null;
        if (_loggedGenerator != available)
        {
            _loggedGenerator = available;
            Mod.Log.Msg(available ? "Item generator found: stocking the stalls in the background." : "No item generator in this scene; stalls are stocked when one is available.");
        }
        if (!available)
        {
            _backgroundPausedUntil = UnityEngine.Time.unscaledTime + 5f;
            return;
        }

        var counts = MarketStore.Npc.Where(l => l.State == (int)BazaarItemState.Unsold).GroupBy(l => l.Facts.Stall).ToDictionary(g => g.Key, g => g.Count());
        var stall = ((BazaarStallType[])Enum.GetValues(typeof(BazaarStallType)))
            .Select(s => (Stall: s, Count: counts.TryGetValue((int)s, out int c) ? c : 0))
            .Where(x => x.Count < Settings.StallSize)
            .OrderBy(x => x.Count)
            .Select(x => (BazaarStallType?)x.Stall)
            .FirstOrDefault();
        if (stall == null) return;

        var listing = TryCreate(stall.Value, out int rolledStall);
        if (listing == null)
        {
            if (++_backgroundMisses >= BackgroundMissLimit)
            {
                Mod.Log.Warning($"Background stocking paused: {BackgroundMissLimit} rolls in a row failed for {stall.Value} (last result: {(rolledStall == NoItem ? "no item" : "item for another stall")}).");
                _backgroundMisses = 0;
                _backgroundPausedUntil = UnityEngine.Time.unscaledTime + BackgroundRetrySeconds;
            }
            return;
        }

        _backgroundMisses = 0;
        MarketStore.Data.Listings.Add(listing);
        MarketStore.MarkDirty();
        Mod.FirstUse("BackgroundStock", $"first item rolled for {stall.Value}");
    }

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
