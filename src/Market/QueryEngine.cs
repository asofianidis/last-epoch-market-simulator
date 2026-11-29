using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketSimulator.Market;

/// <summary>Applies the Bazaar's search filters, sorting and paging to the stored listings.</summary>
internal static class QueryEngine
{
    // Rares and exalteds have two prefix and two suffix slots.
    private const int AffixSlotsPerSide = 2;

    // LE.UI.Bazaar.SortingSelection
    private const int GoldLowFirst = 1, GoldHighFirst = 2;

    // BazaarConstants.AffixFilterType
    private const int RequireAll = 0, RequireXOf = 1, RequireXSealedOf = 2, RequireXNonSealedOf = 3, RequireXPrefixes = 4, RequireXSuffixes = 5;

    /// <summary>
    /// Whether the game counts pages from 0 or 1. A new search always asks for the first page, so seeing
    /// a request for page 0 means pages are 0-based. (The searches seen so far start at 1.)
    /// </summary>
    private static int _firstPage = 1;

    internal sealed record Page(List<StoredListing> Items, int CurrentPage, int TotalPages, int TotalListings);

    /// <param name="stalls">The stalls being browsed, or null for no stall filter.</param>
    internal static Page Run(IEnumerable<StoredListing> source, SearchRequest q, ICollection<int> stalls = null)
    {
        var filtered = source.Where(l => (stalls == null || stalls.Contains(l.Facts.Stall)) && Matches(l, q));

        filtered = q.Sorting switch
        {
            GoldLowFirst => filtered.OrderBy(l => l.Price).ThenByDescending(l => l.ListedAtUnix),
            GoldHighFirst => filtered.OrderByDescending(l => l.Price).ThenByDescending(l => l.ListedAtUnix),
            _ => filtered.OrderByDescending(l => l.ListedAtUnix),
        };

        var all = filtered.ToList();
        int pageSize = q.PageSize is > 0 ? q.PageSize.Value : 20;
        int requested = q.Page ?? _firstPage;
        if (requested == 0) _firstPage = 0;

        int totalPages = Math.Max(1, (all.Count + pageSize - 1) / pageSize);
        int index = Math.Clamp(requested - _firstPage, 0, totalPages - 1);
        var items = all.Skip(index * pageSize).Take(pageSize).ToList();
        return new Page(items, index + _firstPage, totalPages, all.Count);
    }

    private static bool Matches(StoredListing l, SearchRequest q)
    {
        var f = l.Facts;

        if (q.ItemTypes is { Length: > 0 } && !q.ItemTypes.Contains(f.BaseType)) return false;
        if (q.SubTypes is { Length: > 0 } && !q.SubTypes.Any(s => s != null && s.SubType == f.SubType)) return false;
        if (q.Rarity.HasValue && f.Rarity != q.Rarity.Value) return false;
        if (q.UniquesFilters is { Length: > 0 } && !q.UniquesFilters.Contains(f.UniqueId)) return false;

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
        if (q.ClassRequirement is int cls && cls != 0 && f.ClassRequirement != 0 && (f.ClassRequirement & cls) == 0) return false;

        if (q.IsCorrupted.HasValue && f.Corrupted != q.IsCorrupted.Value) return false;
        if (q.IsPrimordial.HasValue && f.SealedPrimordial != q.IsPrimordial.Value) return false;

        if (f.Affixes.Count(a => a.Tier >= 5) < q.Tier6AffixCount) return false;
        if (f.Affixes.Count(a => a.Tier >= 6) < q.Tier7AffixCount) return false;
        if (f.Affixes.Count(a => a.Tier >= 5 && !a.Sealed) < q.NonSealedTier6AffixCount) return false;
        if (f.Affixes.Count(a => a.Tier >= 6 && !a.Sealed) < q.NonSealedTier7AffixCount) return false;

        if (q.AffixFilters != null && q.AffixFilters.Any(filter => filter != null && !MatchesAffixFilter(f, filter))) return false;

        return true;
    }

    private static bool MatchesAffixFilter(ItemFacts f, SearchRequest.AffixFilter filter)
    {
        var wanted = filter.Affixes?.Where(w => w != null).ToList();
        if (wanted == null || wanted.Count == 0) return true;

        var matched = new List<AffixFact>();
        foreach (var w in wanted)
        {
            // The filter's tier is the displayed tier (T1 = 1); stored tiers are 0-based.
            int minTier = w.MinTier ?? 0;
            var hit = f.Affixes.FirstOrDefault(a => a.Id == w.Id && a.Tier + 1 >= minTier);
            if (hit != null) matched.Add(hit);
        }

        int required = Math.Max(1, filter.RequiredCount);
        return filter.FilterType switch
        {
            RequireAll => matched.Count >= wanted.Count,
            RequireXOf => matched.Count >= required,
            RequireXSealedOf => matched.Count(a => a.Sealed) >= required,
            RequireXNonSealedOf => matched.Count(a => !a.Sealed) >= required,
            RequireXPrefixes => matched.Count(a => a.Prefix) >= required,
            RequireXSuffixes => matched.Count(a => !a.Prefix) >= required,
            _ => matched.Count >= required,
        };
    }

    private static bool InRange(long value, long? min, long? max) =>
        (!min.HasValue || value >= min.Value) && (!max.HasValue || value <= max.Value);
}
