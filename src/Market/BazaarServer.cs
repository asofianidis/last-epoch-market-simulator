using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
/// Stands in for the online Bazaar server. Offline, the game still sends Bazaar requests, but nothing
/// answers them (the server handler in the client is empty). The patch on PlayerSync.SendBazaarRequest hands
/// each request here instead, and the answer goes back through BazaarClientService.HandleBazaarResponse,
/// exactly where a real server answer would arrive. All the game's own UI code then runs unchanged.
/// </summary>
internal static class BazaarServer
{
    private sealed record Response(ushort RequestId, BazaarResponseType Type, byte[] Data);

    private static readonly Queue<Response> Pending = new();
    private static readonly Random Rng = new();

    /// <summary>Called by the patch. The answer waits a frame, because the game registers the request just after sending it.</summary>
    internal static void Receive(ushort requestId, BazaarRequestType type, byte[] data)
    {
        Response response;
        try
        {
            response = Handle(requestId, type, data ?? Array.Empty<byte>());
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Bazaar {type} failed: {ex}");
            response = Fail(requestId, BazaarOperationError.SERVICE_ERROR);
        }
        Pending.Enqueue(response);
    }

    /// <summary>Runs every frame from OnUpdate.</summary>
    internal static void DeliverPendingResponses()
    {
        if (Pending.Count == 0) return;
        var service = EnsureClientService();
        while (Pending.Count > 0)
        {
            var r = Pending.Dequeue();
            if (service == null)
            {
                Mod.Log.Warning($"Bazaar response {r.RequestId} dropped: no Bazaar client service.");
                continue;
            }
            try { service.HandleBazaarResponse(r.RequestId, r.Type, r.Data); }
            catch (Exception ex) { Mod.Log.Error($"Delivering Bazaar response {r.RequestId} failed: {ex.GetBaseException().Message}"); }
        }
        MarketStore.SaveIfDirty();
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

    private static Response Handle(ushort id, BazaarRequestType type, byte[] data)
    {
        Mod.FirstUse("Bazaar." + type, $"{data.Length} bytes");
        return type switch
        {
            BazaarRequestType.GET_ITEMS => QueryMarket(id, data),
            BazaarRequestType.GET_PLAYER_ITEMS => QueryPlayer(id, data, l => l.State == (int)BazaarItemState.Unsold),
            BazaarRequestType.GET_PLAYER_ITEMS_SOLD => QueryPlayer(id, data, l => l.State is (int)BazaarItemState.Sold or (int)BazaarItemState.Redeemed),
            BazaarRequestType.GET_PLAYER_ITEMS_REDEEMABLE_ONLY => QueryPlayer(id, data, l => l.State == (int)BazaarItemState.Sold),
            BazaarRequestType.LIST_ITEM => List(id, data),
            BazaarRequestType.BUY_ITEM => Buy(id, data),
            BazaarRequestType.UNLIST_ITEM => Unlist(id, data),
            BazaarRequestType.REDEEM_LISTING => Redeem(id, data),
            BazaarRequestType.GET_ITEM_PRICES => Prices(id),
            _ => Fail(id, BazaarOperationError.SERVICE_ERROR),
        };
    }

    // --- Queries -------------------------------------------------------------------------------------

    private static Response QueryMarket(ushort id, byte[] data)
    {
        var q = data.Length > 0 ? QueryItemsRequestData.FromByteArray(data) : null;
        if (q == null) return Fail(id, BazaarOperationError.SERVICE_ERROR);

        if (q.stallType != null && q.stallType.HasValue) NpcMarket.Restock(q.stallType.Value);

        // Your own listings show in the market too, as they do online.
        var page = QueryEngine.Run(MarketStore.Data.Listings.Where(l => l.State == (int)BazaarItemState.Unsold), q);
        return Ok(id, Pack(page));
    }

    private static Response QueryPlayer(ushort id, byte[] data, Func<StoredListing, bool> which)
    {
        var q = data.Length > 0 ? QueryItemsRequestData.FromByteArray(data) : new QueryItemsRequestData(new Il2CppSystem.Nullable<int>(), new Il2CppSystem.Nullable<BazaarStallType>(), 100);
        var page = QueryEngine.Run(MarketStore.Player.Where(which), q);
        return Ok(id, Pack(page));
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

    private static Response List(ushort id, byte[] data)
    {
        var request = ListItemRequestRequestData.FromByteArray(data);
        if (request == null) return Fail(id, BazaarOperationError.LISTING_FAILED_GENERIC);

        var mg = GameAccess.MerchantsGuild();
        if (mg == null) return Fail(id, BazaarOperationError.NOT_A_MEMBER);
        if (!GameAccess.TryGetItemToList(out var container, out var item)) return Fail(id, BazaarOperationError.NO_ITEM_TO_LIST);
        if (request.listingPrice <= 0) return Fail(id, BazaarOperationError.ITEM_PRICE_BELOW_ZERO);
        if (request.listingPrice < BazaarConstants.MIN_BAZAAR_LISTING_PRICE || request.listingPrice > BazaarConstants.MAX_BAZAAR_LISTING_PRICE)
            return Fail(id, BazaarOperationError.LISTING_FAILED_GENERIC);
        if (item.IsItemExcludedFromTradingAndGifting || item.AlwaysUntradeable) return Fail(id, BazaarOperationError.LISTING_FAILED_FORBIDDEN_ITEM);

        int favor = Settings.ChargeFavor.Value ? BazaarItemRarityHelper.GetFavorListPrice(item) : 0;
        if (favor > 0 && !mg.CanAffordFavorCost(favor)) return Fail(id, BazaarOperationError.NOT_ENOUGH_FAVOR);

        var unpacked = item.getAsUnpacked();
        var facts = GameAccess.ReadFacts(unpacked);
        byte[] bytes = GameAccess.Serialize(unpacked);

        // Take the item first: if that fails nothing has been charged.
        container.Clear();
        if (container.HasContent()) return Fail(id, BazaarOperationError.LISTING_FAILED_GENERIC);
        if (favor > 0) mg.TrySpendFavor(favor, true);

        var listing = new StoredListing
        {
            Id = System.Guid.NewGuid(),
            Version = System.Guid.NewGuid(),
            Item = Convert.ToBase64String(bytes),
            Facts = facts,
            Price = request.listingPrice,
            OriginalPrice = request.listingPrice,
            FavorBuyCost = BazaarItemRarityHelper.GetFavorBuyPrice(unpacked),
            PlayerOwned = true,
            State = (int)BazaarItemState.Unsold,
            ListedAtUnix = MarketStore.NowUnix,
            ListedAtMarketHour = MarketStore.Data.MarketHour,
        };

        if (request.HasAllPriceLoweringParameters() && request.IsLoweringRequestValid())
        {
            listing.LowerType = (int)request.LowerAmountType.Value;
            listing.LowerAmount = request.LowerAmount.Value;
            listing.LowerFrequency = (int)request.LowerFrequency.Value;
            listing.FloorPrice = BazaarConstants.ClampFloorPrice(request.listingPrice, request.FloorPrice.Value);
        }

        MarketStore.Data.Listings.Add(listing);
        MarketStore.MarkDirty();
        Mod.Log.Msg($"Listed {facts.Name} for {listing.Price:N0} gold (fair value about {Pricing.MarketValue(facts):N0}), {favor} favor.");
        return Ok(id);
    }

    private static Response Unlist(ushort id, byte[] data)
    {
        var pair = ItemVersionPair.FromByteArray(data);
        var listing = pair != null ? MarketStore.Find(System.Guid.Parse(pair.Id.ToString())) : null;
        if (listing == null || !listing.PlayerOwned) return Fail(id, BazaarOperationError.SERVICE_ERROR);
        if (listing.State != (int)BazaarItemState.Unsold) return Fail(id, BazaarOperationError.UNLIST_ALREADY_SOLD);

        var item = GameAccess.Deserialize(listing.ItemBytes);
        var mg = GameAccess.MerchantsGuild();
        int favor = Settings.ChargeFavor.Value ? BazaarItemRarityHelper.GetFavorUnlistPrice(item) : 0;
        if (favor > 0 && (mg == null || !mg.CanAffordFavorCost(favor))) return Fail(id, BazaarOperationError.NOT_ENOUGH_FAVOR);

        if (!GameAccess.GiveToInventory(item)) return Fail(id, BazaarOperationError.NO_FREE_SPACE);
        if (favor > 0) mg.TrySpendFavor(favor, false);

        MarketStore.Remove(listing);
        Mod.Log.Msg($"Unlisted {listing.Facts.Name}; it is back in your inventory.");
        return Ok(id);
    }

    private static Response Redeem(ushort id, byte[] data)
    {
        var pair = ItemVersionPair.FromByteArray(data);
        var listing = pair != null ? MarketStore.Find(System.Guid.Parse(pair.Id.ToString())) : null;
        if (listing == null || !listing.PlayerOwned) return Fail(id, BazaarOperationError.SERVICE_ERROR);
        if (listing.State == (int)BazaarItemState.Redeemed) return Fail(id, BazaarOperationError.ALREADY_REDEEMED);
        if (listing.State != (int)BazaarItemState.Sold) return Fail(id, BazaarOperationError.NOT_SOLD);

        var gold = GameAccess.Gold();
        if (gold == null) return Fail(id, BazaarOperationError.SERVICE_ERROR);

        long tax = Settings.ChargeListingTax.Value ? BazaarConstants.GetBazaarListingTax(listing.SoldForGold) : 0;
        long payout = Math.Max(0, listing.SoldForGold - tax);
        if ((long)gold.value + payout > int.MaxValue) return Fail(id, BazaarOperationError.TOO_MUCH_GOLD_TO_REDEEM);

        gold.modifyGold((int)payout);
        listing.State = (int)BazaarItemState.Redeemed;
        MarketStore.Data.LifetimeGoldEarned += payout;
        MarketStore.MarkDirty();
        Mod.Log.Msg($"Redeemed {payout:N0} gold for {listing.Facts.Name} (tax {tax:N0}).");
        return Ok(id);
    }

    // --- Buying --------------------------------------------------------------------------------------

    private static Response Buy(ushort id, byte[] data)
    {
        var pair = ItemVersionPair.FromByteArray(data);
        var listing = pair != null ? MarketStore.Find(System.Guid.Parse(pair.Id.ToString())) : null;
        if (listing == null || listing.State != (int)BazaarItemState.Unsold) return Fail(id, BazaarOperationError.BUY_ALREADY_SOLD);
        if (listing.PlayerOwned) return Fail(id, BazaarOperationError.SERVICE_ERROR);

        var mg = GameAccess.MerchantsGuild();
        if (mg == null) return Fail(id, BazaarOperationError.NOT_A_MEMBER);

        var item = GameAccess.Deserialize(listing.ItemBytes);
        if (Settings.RequireRank.Value && !MerchantsGuild.CanTrade(item, mg.Rank)) return Fail(id, BazaarOperationError.RANK_TOO_LOW);

        var gold = GameAccess.Gold();
        if (gold == null) return Fail(id, BazaarOperationError.SERVICE_ERROR);
        if (listing.Price > int.MaxValue || !gold.CanAfford((int)listing.Price)) return Fail(id, BazaarOperationError.NOT_ENOUGH_GOLD);

        int favor = Settings.ChargeFavor.Value ? listing.FavorBuyCost : 0;
        if (pair.TokenInsteadOfFavor) favor = 0;
        if (favor > 0 && !mg.CanAffordFavorCost(favor)) return Fail(id, BazaarOperationError.NOT_ENOUGH_FAVOR);

        // Bought items carry the Merchant's Guild tag, as they do online.
        item.requiredFaction = FactionID.MerchantsGuild;
        item.factionRankRequirement = MerchantsGuild.GetRequiredPurchaseRank(item);
        item.RefreshIDAndValues();

        if (!GameAccess.GiveToInventory(item)) return Fail(id, BazaarOperationError.NO_FREE_SPACE);
        gold.modifyGold(-(int)listing.Price);
        if (favor > 0) mg.TrySpendFavor(favor, true);

        MarketStore.Remove(listing);
        MarketStore.Data.LifetimeGoldSpent += listing.Price;
        MarketStore.Data.LifetimeItemsBought++;
        Mod.Log.Msg($"Bought {listing.Facts.Name} for {listing.Price:N0} gold and {favor} favor.");
        return Ok(id);
    }

    // --- Price suggestion ----------------------------------------------------------------------------

    private static Response Prices(ushort id)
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
        return Ok(id, response.PackData().ToArray());
    }

    // --- Helpers -------------------------------------------------------------------------------------

    private static Response Ok(ushort id, byte[] data = null) => new(id, BazaarResponseType.SUCCESS, data ?? Array.Empty<byte>());

    private static Response Fail(ushort id, BazaarOperationError error)
    {
        // The game's own helper builds the failure payload, so the UI reads the error correctly.
        var failed = BazaarResponse.OperationFailedResponse(error);
        Mod.Log.Msg($"Bazaar request {id} refused: {error}.");
        return new Response(id, failed.ResponseType, failed.Data?.ToArray() ?? Array.Empty<byte>());
    }

    internal static Il2CppSystem.Guid Guid(System.Guid g) => Il2CppSystem.Guid.Parse(g.ToString());
}
