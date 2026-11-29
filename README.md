# Last Epoch Market Simulator

A MelonLoader mod for Last Epoch that makes the **Merchant's Guild Bazaar work in offline play**, backed by a simulated market. Built for Season 5 (Unity 6000.4.8, MelonLoader 0.7.3).

Offline, the game refuses to open the Bazaar ("The Bazaar is unavailable offline") and answers every Bazaar request with an error, because there is no trade server. This mod plays the part of that server on your machine:

- **Browse every stall.** Each stall is stocked with items rolled by the game's own item generator: rares, exalteds, uniques with Legendary Potential and sets. They're priced by a market model, so better rolls, T6/T7 affixes, Forging Potential and LP cost more.
- **Buy.** Buying costs gold and Merchant's Guild favor, and needs the same rank as online. Bought items go to your inventory with the Merchant's Guild tag, as they do online.
- **Sell.** List an item from the Bazaar's listing slot. Simulated buyers buy it over time; the closer your price is to market value, the sooner it sells. Automatic price lowering (hourly/daily/weekly, with a floor) works too.
- **Redeem** the gold from sold items (minus the Bazaar tax), or **unlist** to get an item back.
- **Price suggestions** in the listing panel come from the same market model.
- The search filters work: rarity, base and subtype, uniques, affixes with minimum tier, T6/T7 counts, Forging Potential, LP, Weaver's Will, level, class, price, open prefixes/suffixes, corrupted, primordial. So do sorting and paging.

The market keeps running while you play and catches up on time spent with the game closed (at real-time speed, up to a week), so you can list something, log off, and come back to sales. It is saved in `UserData/MarketSimulator/market.json` and shared by all your offline characters, like the online account-wide Bazaar.

Everything switches off if the game reports online play. Modifying the client is against Last Epoch's terms, so keep it offline.

## Using it

1. Join the Merchant's Guild. The game's own way (Nama, in the Bazaar in chapter 9) is the normal route. If that doesn't work offline, press **F6** and use **Join the Merchant's Guild**. As online, you can't be in the Circle of Fortune at the same time.
2. Open a stall in the Bazaar as usual, or press **F6**, pick a stall with `<` `>`, and click **Open the Bazaar** from anywhere.
3. Buy, list, redeem and unlist through the game's normal Bazaar screens.

The F6 menu also shows your rank and favor, your listings with each one's market value and chance to sell per market hour, and lifetime totals. **Restock all stalls** replaces all simulated stock with new items; your own listings are kept.

## Settings

Change them in the F6 menu, or in the `[MarketSimulator]` section of `...\steamapps\common\Last Epoch\UserData\MelonPreferences.cfg`.

| Setting | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Master switch |
| `ListingsPerStall` | `60` | How many simulated items each stall keeps in stock (5 to 500) |
| `PriceMultiplier` | `1` | Scales simulated prices and price suggestions |
| `MarketSpeed` | `6` | Simulated market hours per real hour of play. Higher makes sales, price lowering and stock turnover faster |
| `BuyerDemand` | `1` | How eagerly buyers take your listings. At 1, a fairly priced item sells in about two market hours on average. At 0, nothing sells |
| `ChargeFavor` | `true` | Buying, listing and unlisting cost favor, using the game's own costs |
| `ChargeListingTax` | `true` | Sales pay the game's Bazaar tax when redeemed |
| `RequireRank` | `true` | Buying needs the Merchant's Guild rank the game asks for online |

## Install

1. Install [MelonLoader](https://melonwiki.xyz) 0.7.x into Last Epoch and start the game once, so it generates its assemblies.
2. Put `MarketSimulator.dll` in `...\steamapps\common\Last Epoch\Mods`.

## Build

Needs the .NET 6+ SDK and the game, with MelonLoader started at least once.

```
dotnet build -c Release
```

The project finds the game in the usual Steam folders (Windows, Linux Steam and the Steam snap). Otherwise pass it in: `dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Last Epoch"`. The build copies the DLL into the game's `Mods` folder; add `-p:DeployToMods=false` to skip that.

## Checking that it works

`MelonLoader/Latest.log` shows `[patched]` for each hook at startup, or `[FAILED]` if a game update broke one. Each Bazaar operation logs a `[fired]` line the first time it runs, and every purchase, listing, sale, redeem and refusal is logged with its gold and favor.

## How it works

Notes for anyone updating this after a game patch:

- `BazaarClientService.SendBazaarRequest(type, bytes)` carries every Bazaar operation. Offline it checks `GameplayEnvironment.IsOnlinePlay` and returns `SERVICE_ERROR` without sending anything; the server-side handler (`PlayerSync.HandleBazaarRequest`) is empty in the client anyway. The mod prefixes that method and returns a finished `UniTask<BazaarResponse>` built from the simulated market. The payloads use the game's own serializers (`QueryItemsRequestData`, `QueryItemsResponse`, `ItemVersionPair`, `ListItemRequestRequestData`, `GetBazaarItemPricesResponse`), so the game's parsing, caching and UI run unchanged.
- `BazaarPanel.OnOpenWithArgs` reads the online flag's backing field directly and shows `Bazaar_StallError_Offline`. Offline, the mod runs the rest of that method itself: the Merchant's Guild membership and Solo Challenge checks, then `BazaarUI.Configure(stallType)`.
- Since there's no server, the mod does the server's side of each operation with the game's own APIs: it takes the item from `ItemContainersManager.itemToList`, adds bought or unlisted items to the inventory, changes gold through `GoldTracker`, and spends favor through `Faction.TrySpendFavor`. Fees come from the game: `BazaarItemRarityHelper.GetFavorBuyPrice` / `GetFavorListPrice` / `GetFavorUnlistPrice`, `BazaarConstants.GetBazaarListingTax`, and `MerchantsGuild.CanTrade` / `GetRequiredPurchaseRank`.
- Items are stored as the game's own item serialization (`ItemData.GetIDAsArray()`, read back with `new ItemDataUnpacked(bytes)`).

## Source layout

| File | Purpose |
| --- | --- |
| `src/BazaarPatches.cs` | The two Harmony patches |
| `src/Market/BazaarServer.cs` | Answers each Bazaar request type |
| `src/Market/QueryEngine.cs` | Search filters, sorting, paging |
| `src/Market/Pricing.cs` | Market value model |
| `src/Market/NpcMarket.cs` | Stocks stalls with generated items |
| `src/Market/MarketClock.cs` | Sales, price lowering, stock turnover over time |
| `src/Market/MarketStore.cs` | Saved market state |
| `src/GameAccess.cs` | Player, gold, faction, inventory and item generation access |
| `src/Menu.cs` | F6 menu |
