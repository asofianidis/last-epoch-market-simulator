using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppLE.Data;
using Il2CppLE.Data.Responses;
using Il2CppLE.Factions;
using Il2CppLE.Services;
using Il2CppLE.Services.Bazaar;
using Il2CppListingList = Il2CppSystem.Collections.Generic.List<Il2CppLE.Services.Bazaar.ItemListingData>;
using Il2CppPriceList = Il2CppSystem.Collections.Generic.List<Il2CppLE.Data.BazaarItemPriceDto>;

namespace MarketSimulator.Market;

/// <summary>
/// Stands in for the online Bazaar server. Offline, BazaarClientService.SendBazaarRequest answers every
/// request with SERVICE_ERROR without sending it anywhere. The patch on that method hands the request here
/// instead and returns this answer, in the same format the real server uses, so all the game's own Bazaar
/// code (parsing, caching, UI) runs unchanged.
/// </summary>
internal static class BazaarServer
{
    private sealed record Response(BazaarResponseType Type, byte[] Data);

    private static readonly Random Rng = new();

    internal static BazaarResponse Answer(BazaarRequestType type, byte[] data)
    {
        Response response;
        try
        {
            response = Handle(type, data ?? Array.Empty<byte>());
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Bazaar {type} failed: {ex}");
            response = Fail(BazaarOperationError.SERVICE_ERROR);
        }
        MarketStore.SaveIfDirty();
        Diagnostics.Step($"server answered {response.Type}");
        return new BazaarResponse(response.Type, response.Data);
    }

    /// <summary>The game normally creates the service; this covers the case where offline mode skipped it.</summary>
    internal static BazaarClientService EnsureClientService()
    {
        var service = ServiceProvider.BazaarService;
        if (service != null) return service;
        try
        {
            service = new BazaarClientService();
            ServiceProvider._BazaarService = service;
            Mod.Log.Msg("Created the Bazaar client service, which offline mode had left out.");
            return service;
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Could not create the Bazaar client service: {ex.GetBaseException().Message}");
            return null;
        }
    }

    private static Response Handle(BazaarRequestType type, byte[] data)
    {
        Mod.FirstUse("Bazaar." + type, $"{data.Length} bytes");
        if (type is BazaarRequestType.REDEEM_LISTING or BazaarRequestType.BUY_ITEM or BazaarRequestType.UNLIST_ITEM or BazaarRequestType.LIST_ITEM)
            Diagnostics.Watch(type.ToString());
        return type switch
        {
            BazaarRequestType.GET_ITEMS => QueryMarket(data),
            BazaarRequestType.GET_PLAYER_ITEMS => QueryPlayer(data, l => l.State == (int)BazaarItemState.Unsold),
            BazaarRequestType.GET_PLAYER_ITEMS_SOLD => QueryPlayer(data, l => l.State is (int)BazaarItemState.Sold or (int)BazaarItemState.Redeemed),
            BazaarRequestType.GET_PLAYER_ITEMS_REDEEMABLE_ONLY => QueryPlayer(data, l => l.State == (int)BazaarItemState.Sold),
            BazaarRequestType.LIST_ITEM => List(data),
            BazaarRequestType.BUY_ITEM => Buy(data),
            BazaarRequestType.UNLIST_ITEM => Unlist(data),
            BazaarRequestType.REDEEM_LISTING => Redeem(data),
            BazaarRequestType.GET_ITEM_PRICES => Prices(),
            _ => Fail(BazaarOperationError.SERVICE_ERROR),
        };
    }

    // --- Queries -------------------------------------------------------------------------------------

    private static Response QueryMarket(byte[] data)
    {
        var q = Requests.Parse<SearchRequest>(data);
        if (q == null) return Fail(BazaarOperationError.SERVICE_ERROR);

        var stalls = TargetStalls(q);
        if (stalls != null)
        {
            foreach (int stall in stalls) NpcMarket.Restock((BazaarStallType)stall);
        }

        // Your own listings show in the market too, as they do online.
        var page = QueryEngine.Run(MarketStore.Data.Listings.Where(l => l.State == (int)BazaarItemState.Unsold), q, stalls);

        string stallText = stalls == null ? "any stall" : string.Join(",", stalls.Select(s => ((BazaarStallType)s).ToString()));
        if (_queriesLogged < QueriesToLog || page.TotalListings == 0)
        {
            _queriesLogged++;
            Mod.Log.Msg($"Search at {stallText}: {page.TotalListings} results. Request: {Requests.Text(data)}");
        }
        return Ok(Pack(page));
    }

    private const int QueriesToLog = 3;
    private static int _queriesLogged;

    /// <summary>
    /// The stalls a search is for: its stallType, or failing that, every stall selling the item types it asks for.
    /// Null means the search isn't tied to a stall.
    /// </summary>
    private static HashSet<int> TargetStalls(SearchRequest q)
    {
        if (q.StallType.HasValue) return new HashSet<int> { q.StallType.Value };
        if (q.ItemTypes is not { Length: > 0 }) return null;

        var wanted = q.ItemTypes.ToHashSet();
        var stalls = new HashSet<int>();
        foreach (BazaarStallType stall in Enum.GetValues(typeof(BazaarStallType)))
        {
            var baseTypes = stall.GetStallBaseTypes();
            if (baseTypes != null && baseTypes.Any(wanted.Contains)) stalls.Add((int)stall);
        }
        return stalls.Count > 0 ? stalls : null;
    }

    /// <summary>Your listings and sales are shown whole, newest first: only the page and sorting are used.</summary>
    private static Response QueryPlayer(byte[] data, Func<StoredListing, bool> which)
    {
        var parsed = Requests.Parse<SearchRequest>(data);
        var q = new SearchRequest { Page = parsed?.Page, PageSize = parsed?.PageSize, Sorting = parsed?.Sorting };
        var page = QueryEngine.Run(MarketStore.Player.Where(which), q);
        return Ok(Pack(page));
    }

    private static byte[] Pack(QueryEngine.Page page)
    {
        int rank = GameAccess.MerchantsGuildRank();
        var list = new Il2CppListingList();
        foreach (var l in page.Items) list.Add(ToListingData(l, rank));
        return new QueryItemsResponse(list, page.CurrentPage, page.TotalPages, page.TotalListings).PackData().ToArray();
    }

    private static ItemListingData ToListingData(StoredListing l, int rank)
    {
        bool tradeable = true;
        try
        {
            if (Settings.RequireRank.Value && !l.PlayerOwned) tradeable = MerchantsGuild.CanTrade(GameAccess.Deserialize(l.ItemBytes), rank);
        }
        catch { }

        ItemListingData.PriceLoweringData lowering = null;
        if (l.LowerType.HasValue && l.LowerAmount.HasValue && l.LowerFrequency.HasValue)
        {
            lowering = new ItemListingData.PriceLoweringData
            {
                LowerAmountType = (CreateBazaarItemRequest.BazaarPriceLoweringType)l.LowerType.Value,
                LowerAmount = l.LowerAmount.Value,
                LowerFrequency = (CreateBazaarItemRequest.BazaarPriceLoweringFrequency)l.LowerFrequency.Value,
                FloorPrice = l.FloorPrice ?? 0,
                OriginalGoldValue = l.OriginalPrice,
                LastLoweredAtUnixSecond = l.LastLoweredAtUnix.HasValue ? new Il2CppSystem.Nullable<long>(l.LastLoweredAtUnix.Value) : new Il2CppSystem.Nullable<long>(),
            };
        }

        long tax = Settings.ChargeListingTax.Value ? BazaarConstants.GetBazaarListingTax(l.Price) : 0;
        return new ItemListingData(
            Guid(l.Id), l.ItemBytes, l.Price, tax, Settings.ChargeFavor.Value ? l.FavorBuyCost : 0,
            (BazaarItemState)l.State, l.PlayerOwned, tradeable, l.ListedAtUnix, Guid(l.Version), lowering);
    }

    // --- Your listings -------------------------------------------------------------------------------

    private static Response List(byte[] data)
    {
        var request = Requests.Parse<ListRequest>(data);
        if (request == null) return Fail(BazaarOperationError.LISTING_FAILED_GENERIC);
        Mod.FirstUse("ListRequest", Requests.Text(data));

        var mg = GameAccess.MerchantsGuild();
        if (mg == null) return Fail(BazaarOperationError.NOT_A_MEMBER);
        if (!GameAccess.TryGetItemToList(out var container, out var item)) return Fail(BazaarOperationError.NO_ITEM_TO_LIST);
        if (request.ListingPrice <= 0) return Fail(BazaarOperationError.ITEM_PRICE_BELOW_ZERO);
        if (request.ListingPrice < BazaarConstants.MIN_BAZAAR_LISTING_PRICE || request.ListingPrice > BazaarConstants.MAX_BAZAAR_LISTING_PRICE)
            return Fail(BazaarOperationError.LISTING_FAILED_GENERIC);
        if (item.IsItemExcludedFromTradingAndGifting || item.AlwaysUntradeable) return Fail(BazaarOperationError.LISTING_FAILED_FORBIDDEN_ITEM);

        int favor = Settings.ChargeFavor.Value ? BazaarItemRarityHelper.GetFavorListPrice(item) : 0;
        if (favor > 0 && !mg.CanAffordFavorCost(favor)) return Fail(BazaarOperationError.NOT_ENOUGH_FAVOR);

        var unpacked = item.getAsUnpacked();
        var facts = GameAccess.ReadFacts(unpacked);
        byte[] bytes = GameAccess.Serialize(unpacked);

        // Take the item first: if that fails nothing has been charged.
        container.Clear();
        if (container.HasContent()) return Fail(BazaarOperationError.LISTING_FAILED_GENERIC);
        if (favor > 0) Deferred.Enqueue($"charge {favor} favor to list {facts.Name}", () => GameAccess.MerchantsGuild()?.TrySpendFavor(favor, true));

        var listing = new StoredListing
        {
            Id = System.Guid.NewGuid(),
            Version = System.Guid.NewGuid(),
            Item = Convert.ToBase64String(bytes),
            Facts = facts,
            Price = request.ListingPrice,
            OriginalPrice = request.ListingPrice,
            FavorBuyCost = BazaarItemRarityHelper.GetFavorBuyPrice(unpacked),
            PlayerOwned = true,
            State = (int)BazaarItemState.Unsold,
            ListedAtUnix = MarketStore.NowUnix,
            ListedAtMarketHour = MarketStore.Data.MarketHour,
        };

        if (request.HasPriceLowering)
        {
            listing.LowerType = request.LowerAmountType.Value;
            listing.LowerAmount = request.LowerAmount.Value;
            listing.LowerFrequency = request.LowerFrequency.Value;
            listing.FloorPrice = BazaarConstants.ClampFloorPrice(request.ListingPrice, request.FloorPrice ?? 0);
        }

        MarketStore.Data.Listings.Add(listing);
        MarketStore.MarkDirty();
        Mod.Log.Msg($"Listed {facts.Name} for {listing.Price:N0} gold (fair value about {Pricing.MarketValue(facts):N0}), {favor} favor.");
        return Ok();
    }

    private static Response Unlist(byte[] data)
    {
        var pair = ItemVersionPair.FromByteArray(data);
        var listing = pair != null ? MarketStore.Find(System.Guid.Parse(pair.Id.ToString())) : null;
        if (listing == null || !listing.PlayerOwned) return Fail(BazaarOperationError.SERVICE_ERROR);
        if (listing.State != (int)BazaarItemState.Unsold) return Fail(BazaarOperationError.UNLIST_ALREADY_SOLD);

        var item = GameAccess.Deserialize(listing.ItemBytes);
        var mg = GameAccess.MerchantsGuild();
        int favor = Settings.ChargeFavor.Value ? BazaarItemRarityHelper.GetFavorUnlistPrice(item) : 0;
        if (favor > 0 && (mg == null || !mg.CanAffordFavorCost(favor))) return Fail(BazaarOperationError.NOT_ENOUGH_FAVOR);

        if (!GameAccess.GiveToInventory(item)) return Fail(BazaarOperationError.NO_FREE_SPACE);
        if (favor > 0) Deferred.Enqueue($"charge {favor} favor to unlist {listing.Facts.Name}", () => GameAccess.MerchantsGuild()?.TrySpendFavor(favor, false));

        MarketStore.Remove(listing);
        Mod.Log.Msg($"Unlisted {listing.Facts.Name}; it is back in your inventory.");
        return Ok();
    }

    private static Response Redeem(byte[] data)
    {
        var pair = ItemVersionPair.FromByteArray(data);
        var listing = pair != null ? MarketStore.Find(System.Guid.Parse(pair.Id.ToString())) : null;
        if (listing == null || !listing.PlayerOwned) return Fail(BazaarOperationError.SERVICE_ERROR);
        var error = RedeemListing(listing);
        return error.HasValue ? Fail(error.Value) : Ok();
    }

    /// <summary>Pays out a sold listing. Shared by the Bazaar's redeem button and the F6 menu. Null on success.</summary>
    internal static BazaarOperationError? RedeemListing(StoredListing listing)
    {
        if (listing.State == (int)BazaarItemState.Redeemed) return BazaarOperationError.ALREADY_REDEEMED;
        if (listing.State != (int)BazaarItemState.Sold) return BazaarOperationError.NOT_SOLD;

        var gold = GameAccess.Gold();
        if (gold == null) return BazaarOperationError.SERVICE_ERROR;

        long tax = Settings.ChargeListingTax.Value ? BazaarConstants.GetBazaarListingTax(listing.SoldForGold) : 0;
        long payout = Math.Max(0, listing.SoldForGold - tax);
        if ((long)gold.value + payout > int.MaxValue) return BazaarOperationError.TOO_MUCH_GOLD_TO_REDEEM;

        int amount = (int)payout;
        Deferred.Enqueue($"pay {amount:N0} gold for {listing.Facts.Name}", () =>
        {
            var tracker = GameAccess.Gold();
            if (tracker == null) throw new InvalidOperationException("the player's gold tracker wasn't found");
            tracker.modifyGold(amount);
            listing.PaidOut = true;
            MarketStore.Save();
        });
        listing.State = (int)BazaarItemState.Redeemed;
        MarketStore.Data.LifetimeGoldEarned += payout;
        MarketStore.MarkDirty();
        Mod.Log.Msg($"Redeeming {payout:N0} gold for {listing.Facts.Name} (tax {tax:N0}).");
        return null;
    }

    /// <summary>Redeems every sold listing without going through the Bazaar screen. Returns a message for the menu.</summary>
    internal static string RedeemAll()
    {
        var sold = MarketStore.Player.Where(l => l.State == (int)BazaarItemState.Sold).ToList();
        if (sold.Count == 0) return "Nothing to redeem.";
        int done = 0;
        foreach (var l in sold)
        {
            var error = RedeemListing(l);
            if (error.HasValue) return $"Redeemed {done} of {sold.Count}; stopped: {error.Value}.";
            done++;
        }
        MarketStore.Save();
        return $"Redeemed {done} sold item(s); the gold arrives next frame.";
    }

    // --- Buying --------------------------------------------------------------------------------------

    private static Response Buy(byte[] data)
    {
        var pair = ItemVersionPair.FromByteArray(data);
        var listing = pair != null ? MarketStore.Find(System.Guid.Parse(pair.Id.ToString())) : null;
        if (listing == null || listing.State != (int)BazaarItemState.Unsold) return Fail(BazaarOperationError.BUY_ALREADY_SOLD);
        if (listing.PlayerOwned) return Fail(BazaarOperationError.SERVICE_ERROR);

        var mg = GameAccess.MerchantsGuild();
        if (mg == null) return Fail(BazaarOperationError.NOT_A_MEMBER);

        var item = GameAccess.Deserialize(listing.ItemBytes);
        if (Settings.RequireRank.Value && !MerchantsGuild.CanTrade(item, mg.Rank)) return Fail(BazaarOperationError.RANK_TOO_LOW);

        var gold = GameAccess.Gold();
        if (gold == null) return Fail(BazaarOperationError.SERVICE_ERROR);
        if (listing.Price > int.MaxValue || !gold.CanAfford((int)listing.Price)) return Fail(BazaarOperationError.NOT_ENOUGH_GOLD);

        int favor = Settings.ChargeFavor.Value ? listing.FavorBuyCost : 0;
        if (pair.TokenInsteadOfFavor) favor = 0;
        if (favor > 0 && !mg.CanAffordFavorCost(favor)) return Fail(BazaarOperationError.NOT_ENOUGH_FAVOR);

        // Bought items carry the Merchant's Guild tag, as they do online.
        item.requiredFaction = FactionID.MerchantsGuild;
        item.factionRankRequirement = MerchantsGuild.GetRequiredPurchaseRank(item);
        item.RefreshIDAndValues();

        if (!GameAccess.GiveToInventory(item)) return Fail(BazaarOperationError.NO_FREE_SPACE);
        int price = (int)listing.Price;
        Deferred.Enqueue($"charge {price:N0} gold and {favor} favor for {listing.Facts.Name}", () =>
        {
            GameAccess.Gold()?.modifyGold(-price);
            if (favor > 0) GameAccess.MerchantsGuild()?.TrySpendFavor(favor, true);
        });

        MarketStore.Remove(listing);
        MarketStore.Data.LifetimeGoldSpent += listing.Price;
        MarketStore.Data.LifetimeItemsBought++;
        Mod.Log.Msg($"Bought {listing.Facts.Name} for {listing.Price:N0} gold and {favor} favor.");
        return Ok();
    }

    // --- Price suggestion ----------------------------------------------------------------------------

    private static Response Prices()
    {
        var response = new GetBazaarItemPricesResponse { Prices = new Il2CppPriceList() };
        if (GameAccess.TryGetItemToList(out _, out var item))
        {
            var facts = GameAccess.ReadFacts(item.getAsUnpacked());
            long value = Pricing.MarketValue(facts);
            response.Prices.Add(new BazaarItemPriceDto
            {
                PricingKey = $"sim:{facts.BaseType}:{facts.SubType}:{facts.UniqueId}:{facts.Rarity}",
                KeyBreakdown = new PricingKeyBreakdown(),
                MarketValue = value,
                MinValue = Pricing.Round(value * 0.6),
                MaxValue = Pricing.Round(value * 1.6),
                SampleCount = 12 + Rng.Next(40),
                LastUpdated = Il2CppSystem.DateTimeOffset.UtcNow,
            });
        }
        return Ok(response.PackData().ToArray());
    }

    // --- Helpers -------------------------------------------------------------------------------------

    private static Response Ok(byte[] data = null) => new(BazaarResponseType.SUCCESS, data ?? Array.Empty<byte>());

    private static Response Fail(BazaarOperationError error)
    {
        // The game's own helper builds the failure payload, so the UI reads the error correctly.
        var failed = BazaarResponse.OperationFailedResponse(error);
        Mod.Log.Msg($"Bazaar request refused: {error}.");
        return new Response(failed.ResponseType, failed.Data?.ToArray() ?? Array.Empty<byte>());
    }

    internal static Il2CppSystem.Guid Guid(System.Guid g) => Il2CppSystem.Guid.Parse(g.ToString());
}
