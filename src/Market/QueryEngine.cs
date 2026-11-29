using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppLE.Services.Bazaar;
using Il2CppLE.UI.Bazaar;

namespace MarketSimulator.Market;

/// <summary>Applies the Bazaar's search filters, sorting and paging to the stored listings.</summary>
internal static class QueryEngine
{
    // Rares and exalteds have two prefix and two suffix slots.
    private const int AffixSlotsPerSide = 2;

    /// <summary>
    /// Whether the game counts pages from 0 or 1. A new search always asks for the first page, so seeing
    /// a request for page 0 means pages are 0-based.
    /// </summary>
    private static int _firstPage = 1;

    internal sealed record Page(List<StoredListing> Items, int CurrentPage, int TotalPages, int TotalListings);

    /// <param name="stalls">The stalls being browsed, or null for no stall filter.</param>
    internal static Page Run(IEnumerable<StoredListing> source, QueryItemsRequestData q, ICollection<int> stalls = null)
    {
        var filtered = source.Where(l => (stalls == null || stalls.Contains(l.Facts.Stall)) && Matches(l, q));

        var sorting = q.Sorting;
        filtered = (sorting != null && sorting.HasValue ? sorting.Value : SortingSelection.NEWEST_FIRST) switch
        {
            SortingSelection.GOLD_LOW_FIRST => filtered.OrderBy(l => l.Price).ThenByDescending(l => l.ListedAtUnix),
            SortingSelection.GOLD_HIGH_FIRST => filtered.OrderByDescending(l => l.Price).ThenByDescending(l => l.ListedAtUnix),
            _ => filtered.OrderByDescending(l => l.ListedAtUnix),
        };

        var all = filtered.ToList();
        int pageSize = q.pageSize != null && q.pageSize.HasValue && q.pageSize.Value > 0 ? q.pageSize.Value : 21;
        int requested = q.page != null && q.page.HasValue ? q.page.Value : _firstPage;
        if (requested == 0) _firstPage = 0;

        int totalPages = Math.Max(1, (all.Count + pageSize - 1) / pageSize);
        int index = Math.Clamp(requested - _firstPage, 0, totalPages - 1);
        var items = all.Skip(index * pageSize).Take(pageSize).ToList();
        return new Page(items, index + _firstPage, totalPages, all.Count);
    }

    private static bool Matches(StoredListing l, QueryItemsRequestData q)
    {
        var f = l.Facts;

        var itemTypes = q.ItemTypes;
        if (itemTypes != null && itemTypes.Length > 0 && !itemTypes.Contains(f.BaseType)) return false;

        var subTypes = q.SubTypes;
        if (subTypes != null && subTypes.Length > 0)
        {
            bool any = false;
            for (int i = 0; i < subTypes.Length && !any; i++) any = subTypes[i] != null && subTypes[i].subType == f.SubType;
            if (!any) return false;
        }

        if (Has(q.Rarity, out var rarity) && f.Rarity != (int)rarity) return false;

        var uniques = q.UniquesFilters;
        if (uniques != null && uniques.Length > 0 && !uniques.Contains((ushort)f.UniqueId)) return false;

        if (!InRange(f.ForgingPotential, q.MinForgingPotential, q.MaxForgingPotential)) return false;
        if (!InRange(f.WeaversWill, q.MinWeaversWill, q.MaxWeaversWill)) return false;
        if (!InRange(f.LegendaryPotential, q.MinLegendaryPotential, q.MaxLegendaryPotential)) return false;
        if (!InRange(f.LevelRequirement, q.MinRequiredLevel, q.MaxRequiredLevel)) return false;
        if (!InRange(l.Price, q.MinGoldValue, q.MaxGoldValue)) return false;

        int openPrefixes = Math.Max(0, AffixSlotsPerSide - f.Affixes.Count(a => a.Prefix && !a.Sealed));
        int openSuffixes = Math.Max(0, AffixSlotsPerSide - f.Affixes.Count(a => !a.Prefix && !a.Sealed));
        if (!InRange(openPrefixes, q.MinOpenPrefixCount, q.MaxOpenPrefixCount)) return false;
        if (!InRange(openSuffixes, q.MinOpenSuffixCount, q.MaxOpenSuffixCount)) return false;

        // An item with no class requirement suits every class.
        if (Has(q.ClassRequirement, out var cls) && (int)cls != 0 && f.ClassRequirement != 0 && (f.ClassRequirement & (int)cls) == 0) return false;

        if (Has(q.IsCorrupted, out var corrupted) && f.Corrupted != corrupted) return false;
        if (Has(q.IsPrimordial, out var primordial) && f.SealedPrimordial != primordial) return false;

        if (f.Affixes.Count(a => a.Tier >= 5) < q.Tier6AffixCount) return false;
        if (f.Affixes.Count(a => a.Tier >= 6) < q.Tier7AffixCount) return false;
        if (f.Affixes.Count(a => a.Tier >= 5 && !a.Sealed) < q.NonSealedTier6AffixCount) return false;
        if (f.Affixes.Count(a => a.Tier >= 6 && !a.Sealed) < q.NonSealedTier7AffixCount) return false;

        var affixFilters = q.AffixFilters;
        if (affixFilters != null)
        {
            for (int i = 0; i < affixFilters.Length; i++)
            {
                if (affixFilters[i] != null && !MatchesAffixFilter(f, affixFilters[i])) return false;
            }
        }

        return true;
    }

    private static bool MatchesAffixFilter(ItemFacts f, QueryItemsRequestData.AffixFilter filter)
    {
        var wanted = filter.affixes;
        if (wanted == null || wanted.Length == 0) return true;

        var matched = new List<AffixFact>();
        for (int i = 0; i < wanted.Length; i++)
        {
            var w = wanted[i];
            if (w == null) continue;
            // The filter's tier is the displayed tier (T1 = 1); stored tiers are 0-based.
            int minTier = Has(w.minTier, out var t) ? t : 0;
            var hit = f.Affixes.FirstOrDefault(a => a.Id == w.id && a.Tier + 1 >= minTier);
            if (hit != null) matched.Add(hit);
        }

        int required = Math.Max(1, filter.RequiredCount);
        return filter.FilterType switch
        {
            BazaarConstants.AffixFilterType.RequireAll => matched.Count >= wanted.Count(w => w != null),
            BazaarConstants.AffixFilterType.RequireXOf => matched.Count >= required,
            BazaarConstants.AffixFilterType.RequireXSealedOf => matched.Count(a => a.Sealed) >= required,
            BazaarConstants.AffixFilterType.RequireXNonSealedOf => matched.Count(a => !a.Sealed) >= required,
            BazaarConstants.AffixFilterType.RequireXPrefixes => matched.Count(a => a.Prefix) >= required,
            BazaarConstants.AffixFilterType.RequireXSuffixes => matched.Count(a => !a.Prefix) >= required,
            _ => matched.Count >= required,
        };
    }

    private static bool Has<T>(Il2CppSystem.Nullable<T> value, out T result) where T : new()
    {
        if (value != null && value.HasValue)
        {
            result = value.Value;
            return true;
        }
        result = default;
        return false;
    }

    private static bool InRange<T>(long value, Il2CppSystem.Nullable<T> min, Il2CppSystem.Nullable<T> max) where T : new()
    {
        if (Has(min, out var lo) && value < Convert.ToInt64(lo)) return false;
        if (Has(max, out var hi) && value > Convert.ToInt64(hi)) return false;
        return true;
    }
}
