using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using Il2CppLE.Factions;
using Il2CppLE.Services.Bazaar;
using MarketSimulator.Market;
using UnityEngine;
using Random = System.Random;
using Il2CppNullableAffixEffectiveness = Il2CppSystem.Nullable<Il2Cpp.ItemList.AffixEffectiveness>;
using Il2CppNullableFaction = Il2CppSystem.Nullable<Il2CppLE.Factions.FactionID>;
using Il2CppNullableInt = Il2CppSystem.Nullable<int>;
using Il2CppNullableSpecialAffix = Il2CppSystem.Nullable<Il2Cpp.AffixList.SpecialAffixType>;

namespace MarketSimulator;

/// <summary>Everything the mod reads from, or changes in, the running game.</summary>
internal static class GameAccess
{
    // Values the game stores in ItemData.rarity. Normal, magic and rare count their affixes.
    private const int RarityNormal = 0, RarityMagic = 2, RarityRare = 4, RarityUnique = 7, RaritySet = 8;

    internal static Actor Player()
    {
        var player = PlayerFinder.getPlayerActor();
        if (player != null) return player;
        var actors = PlayerFinder.FindPlayerActors();
        return actors != null && actors.Length > 0 ? actors[0] : null;
    }

    internal static GoldTracker Gold()
    {
        var tracker = PlayerFinder.getLocalGoldTracker();
        if (tracker != null) return tracker;
        var player = Player();
        return player != null ? player.goldTracker : null;
    }

    internal static IFactionInfoProvider Factions() => PlayerFinder.GetFactionInfoProviderInSingleplayerOrOnClient();

    /// <summary>The player's Merchant's Guild faction, or null when they haven't joined.</summary>
    internal static Faction MerchantsGuild()
    {
        var factions = Factions();
        if (factions == null) return null;
        return factions.TryGetFaction(FactionID.MerchantsGuild, out var faction) && faction != null && faction.IsMember ? faction : null;
    }

    internal static int MerchantsGuildRank() => MerchantsGuild()?.Rank ?? 0;

    // --- Items -----------------------------------------------------------------------------------------

    internal static byte[] Serialize(ItemDataUnpacked item)
    {
        item.RefreshIDAndValues();
        return item.GetIDAsArray().ToArray();
    }

    internal static ItemDataUnpacked Deserialize(byte[] bytes) => new(bytes);

    internal static ItemFacts ReadFacts(ItemDataUnpacked item)
    {
        var facts = new ItemFacts
        {
            BaseType = item.itemType,
            SubType = item.subType,
            Rarity = (int)BazaarItemRarityHelper.GetBazaarItemRarity(item),
            UniqueId = item.uniqueID,
            LevelRequirement = item.LvlReq,
            ClassRequirement = (int)item.GetClassRequirement(),
            ForgingPotential = item.forgingPotential,
            LegendaryPotential = item.legendaryPotential,
            WeaversWill = item.weaversWill,
            Corrupted = item.corrupted,
            SealedPrimordial = item.hasSealedPrimordialAffix,
        };

        var stall = BazaarStallTypeExtensions.GetStallTypeForItem(item);
        facts.Stall = stall.HasValue ? (int)stall.Value : -1;

        var affixes = item.affixes;
        if (affixes != null)
        {
            for (int i = 0; i < affixes.Count; i++)
            {
                var a = affixes[i];
                if (a == null) continue;
                facts.Affixes.Add(new AffixFact
                {
                    Id = a.affixId,
                    Tier = a.affixTier,
                    Sealed = a.IsSealed,
                    Prefix = a.affixType == AffixList.AffixType.PREFIX,
                });
            }
        }

        try { facts.Name = item.FullName ?? ""; } catch { facts.Name = ""; }
        return facts;
    }

    /// <summary>The item in the Bazaar's "list an item" slot, with its container.</summary>
    internal static bool TryGetItemToList(out OneItemContainerFactionLimited container, out ItemData item)
    {
        item = null;
        container = ItemContainersManager.Instance != null ? ItemContainersManager.Instance.itemToList : null;
        return container != null && container.TryGetContentItemData(out item) && item != null;
    }

    /// <summary>Puts an item in the inventory. False when it doesn't fit; nothing is dropped on the ground.</summary>
    internal static bool GiveToInventory(ItemDataUnpacked item)
    {
        var containers = ItemContainersManager.Instance;
        var player = Player();
        if (containers == null || player == null) return false;
        return containers.attemptToPickupItem(item, player.position());
    }

    // --- Simulated stock -------------------------------------------------------------------------------

    private sealed record Candidate(int BaseType, int SubType, int UniqueId, bool IsSet, bool CanBeLegendary);

    private static Dictionary<int, List<Candidate>> _basesByType, _uniquesByType;

    /// <summary>Reads the game's item lists once. False until the game has loaded them.</summary>
    private static bool TryLoadCatalog()
    {
        if (_basesByType != null) return true;
        var items = ItemList.get();
        var uniques = UniqueList.get();
        if (items?.EquippableItems == null || uniques?.uniques == null) return false;

        var bases = new Dictionary<int, List<Candidate>>();
        foreach (var baseItem in items.EquippableItems)
        {
            if (baseItem?.subItems == null) continue;
            for (int i = 0; i < baseItem.subItems.Count; i++)
            {
                var sub = baseItem.subItems[i];
                // Legacy and undroppable subtypes can't be found in the world, so traders don't have them either.
                if (sub == null || sub.cannotDrop || sub.isLegacySubType) continue;
                Add(bases, baseItem.baseTypeID, new Candidate(baseItem.baseTypeID, sub.subTypeID, -1, false, false));
            }
        }

        var uniqueMap = new Dictionary<int, List<Candidate>>();
        for (int i = 0; i < uniques.uniques.Count; i++)
        {
            var u = uniques.uniques[i];
            if (u == null || u.subTypes == null || u.subTypes.Count == 0) continue;
            bool canBeLegendary = !u.isSetItem && u.legendaryType == UniqueList.LegendaryType.LegendaryPotential;
            Add(uniqueMap, u.baseType, new Candidate(u.baseType, u.subTypes[0], u.uniqueID, u.isSetItem, canBeLegendary));
        }

        _basesByType = bases;
        _uniquesByType = uniqueMap;
        Mod.Log.Msg($"Item catalog read: {bases.Values.Sum(l => l.Count)} bases, {uniqueMap.Values.Sum(l => l.Count)} uniques and sets.");
        return true;

        static void Add(Dictionary<int, List<Candidate>> map, int key, Candidate c)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Candidate>();
            list.Add(c);
        }
    }

    /// <summary>Rolls one item that belongs at this stall with the game's own generator. Null when the game isn't ready.</summary>
    internal static ItemDataUnpacked RollStallItem(BazaarStallType stall, Random rng)
    {
        var generator = GenerateItems.instance;
        if (generator == null || !TryLoadCatalog()) return null;

        var baseTypes = stall.GetStallBaseTypes();
        if (baseTypes == null || baseTypes.Length == 0) return null;
        int baseType = baseTypes[rng.Next(baseTypes.Length)];

        // Traders mostly sell endgame gear, with some levelling items mixed in.
        int ilvl = rng.NextDouble() < 0.75 ? rng.Next(70, 101) : rng.Next(10, 70);

        double roll = rng.NextDouble();
        _uniquesByType.TryGetValue(baseType, out var uniques);
        _basesByType.TryGetValue(baseType, out var bases);

        if (uniques != null && uniques.Count > 0 && roll < 0.38)
        {
            var u = uniques[rng.Next(uniques.Count)];
            // Legendary Potential is rarer the higher it is, like drops.
            int lp = u.CanBeLegendary ? WeightedPick(rng, 0.55, 0.25, 0.13, 0.05, 0.02) : 0;
            return Generate(generator, ilvl, u.BaseType, u.SubType, u.IsSet ? RaritySet : RarityUnique, u.UniqueId, false, lp);
        }

        if (bases == null || bases.Count == 0) return null;
        var b = bases[rng.Next(bases.Count)];
        if (roll < 0.70) return Generate(generator, ilvl, b.BaseType, b.SubType, RarityRare, -1, true, 0);
        if (roll < 0.92) return Generate(generator, ilvl, b.BaseType, b.SubType, RarityRare, -1, false, 0);
        if (roll < 0.97) return Generate(generator, ilvl, b.BaseType, b.SubType, RarityMagic, -1, false, 0);
        return Generate(generator, ilvl, b.BaseType, b.SubType, RarityNormal, -1, false, 0);
    }

    private static int WeightedPick(Random rng, params double[] weights)
    {
        double r = rng.NextDouble() * weights.Sum();
        for (int i = 0; i < weights.Length; i++)
        {
            if ((r -= weights[i]) <= 0) return i;
        }
        return 0;
    }

    private static ItemDataUnpacked Generate(GenerateItems generator, int ilvl, int baseType, int subType, int rarity, int uniqueId, bool exalted, int minLp)
    {
        // The Nullable parameters default to null in the signature, but the game's interop throws on null.
        // A new instance is the same as "no value".
        return generator.initialiseRandomItemData(
            giftable: false,
            ilvl: ilvl,
            requireClassCompatibility: false,
            baseType: baseType,
            subType: subType,
            rarity: rarity,
            uniqueID: uniqueId,
            forceExalted: exalted,
            minimumLegendaryPotential: minLp,
            factionID: new Il2CppNullableFaction(),
            replacementClassID: new Il2CppNullableInt(),
            corruption: new Il2CppNullableInt(),
            requiredSubTypeAffixEffectiveness: new Il2CppNullableAffixEffectiveness(),
            specialAffix: new Il2CppNullableSpecialAffix(),
            minSpecialAffixTier: new Il2CppNullableInt(),
            overrideLegendaryPotential: new Il2CppNullableInt());
    }

    internal static Vector3 PlayerPosition() => Player()?.position() ?? Vector3.zero;
}
