using System;
using System.Linq;
using Il2CppLE.Data;
using Il2CppLE.Services.Bazaar;
using UnityEngine;

namespace MarketSimulator.Market;

/// <summary>
/// Moves the simulated market forward: other buyers take simulated listings (the stalls restock when
/// browsed), simulated buyers buy your listings, and your automatic price lowering runs.
/// </summary>
internal static class MarketClock
{
    private const float TickSeconds = 5f;
    private const double SaveEveryMarketHours = 0.25;

    // A fairly priced listing has this chance per market hour to sell at demand 1, so about two hours on average.
    private const double FairSaleRatePerHour = 0.5;
    // Simulated stock turns over this fast: about 4% bought by other players per market hour.
    private const double NpcTurnoverPerHour = 0.04;
    // An item priced far under value still takes a little time to find a buyer.
    private const double MaxSaleRatePerHour = 6;
    // Bounds the price-lowering steps applied in one go after a long time away.
    private const int MaxLoweringStepsPerAdvance = 500;

    private static readonly System.Random Rng = new();
    private static float _sinceTick;
    private static double _lastSaveHour;

    internal static void Update()
    {
        if (!Mod.Active) return;

        // Stocking can run anywhere a generator exists, but the market's clock (sales and their
        // notifications) waits until a character is in the world, not the login or character screens.
        bool inWorld = Il2Cpp.PlayerFinder.getPlayerActor() != null;

        try { NpcMarket.BackgroundStock(); }
        catch (Exception ex)
        {
            Mod.Log.Error($"Background stocking failed, retrying in 30 seconds: {ex}");
            NpcMarket.PauseBackground();
        }

        if (!inWorld) return;

        if (MarketStore.PendingCatchUpHours > 0)
        {
            double away = MarketStore.PendingCatchUpHours;
            MarketStore.PendingCatchUpHours = 0;
            Advance(away);
        }

        _sinceTick += Time.unscaledDeltaTime;
        if (_sinceTick < TickSeconds) return;
        double hours = _sinceTick / 3600.0 * Settings.MarketSpeed;
        _sinceTick = 0;
        Advance(hours);
    }

    /// <summary>Runs the market forward by this many simulated hours.</summary>
    internal static void Advance(double hours)
    {
        if (hours <= 0) return;
        var data = MarketStore.Data;
        data.MarketHour += hours;

        bool changed = false;
        foreach (var l in data.Listings.ToList())
        {
            if (l.State != (int)BazaarItemState.Unsold) continue;

            if (l.PlayerOwned)
            {
                for (int i = 0; i < MaxLoweringStepsPerAdvance && LowerPrice(l); i++) changed = true;

                if (Rng.NextDouble() < 1 - Math.Exp(-SaleRate(l) * hours))
                {
                    l.State = (int)BazaarItemState.Sold;
                    l.SoldAtUnix = MarketStore.NowUnix;
                    l.SoldForGold = l.Price;
                    data.LifetimeItemsSold++;
                    changed = true;
                    Mod.Log.Msg($"Sold: {l.Facts.Name} for {l.Price:N0} gold. Redeem it in the Bazaar.");
                    Menu.Notify($"Sold {l.Facts.Name} for {l.Price:N0} gold. Redeem it in the Bazaar.");
                }
            }
            else if (Rng.NextDouble() < 1 - Math.Exp(-NpcTurnoverPerHour * hours))
            {
                data.Listings.Remove(l);
                changed = true;
            }
        }

        if (changed || data.MarketHour - _lastSaveHour > SaveEveryMarketHours)
        {
            _lastSaveHour = data.MarketHour;
            MarketStore.Save();
        }
    }

    /// <summary>Buyers come faster the better the deal: the rate grows with (fair value / price) to the power 2.5.</summary>
    internal static double SaleRate(StoredListing l)
    {
        double fair = Pricing.MarketValue(l.Facts);
        double ratio = fair / Math.Max(1, l.Price);
        return Math.Min(MaxSaleRatePerHour, FairSaleRatePerHour * Settings.BuyerDemand * Math.Pow(ratio, 2.5));
    }

    /// <summary>The listing's chance to sell within the next market hour, for the menu.</summary>
    internal static double ChancePerHour(StoredListing l) => 1 - Math.Exp(-SaleRate(l));

    /// <summary>Applies one step of the listing's automatic price lowering if one is due. False when nothing changed.</summary>
    private static bool LowerPrice(StoredListing l)
    {
        if (!l.LowerType.HasValue || !l.LowerAmount.HasValue || !l.LowerFrequency.HasValue) return false;
        double period = (CreateBazaarItemRequest.BazaarPriceLoweringFrequency)l.LowerFrequency.Value switch
        {
            CreateBazaarItemRequest.BazaarPriceLoweringFrequency.Hourly => 1,
            CreateBazaarItemRequest.BazaarPriceLoweringFrequency.Daily => 24,
            _ => 168,
        };
        double last = l.LastLoweredAtMarketHour ?? l.ListedAtMarketHour;
        if (MarketStore.Data.MarketHour - last < period) return false;

        long floor = Math.Max(l.FloorPrice ?? 0, BazaarConstants.MIN_BAZAAR_LISTING_PRICE);
        if (l.Price <= floor) return false;

        long step = l.LowerType.Value == (int)CreateBazaarItemRequest.BazaarPriceLoweringType.Percent
            ? BazaarConstants.GetFlatReductionAmountFromPercentage(l.OriginalPrice, (int)l.LowerAmount.Value)
            : l.LowerAmount.Value;
        l.Price = Math.Max(floor, l.Price - Math.Max(1, step));
        l.LastLoweredAtMarketHour = last + period;
        l.LastLoweredAtUnix = MarketStore.NowUnix;
        l.Version = Guid.NewGuid();
        return true;
    }
}
