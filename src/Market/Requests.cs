using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MarketSimulator.Market;

/// <summary>
/// The game's search request, read from its JSON. Reading it through the interop object would garble
/// every optional (Nullable) field, so the JSON the game sends is parsed directly.
/// Example: {"page":1,"pageSize":20,"stallType":12,"ItemTypes":[13],"Sorting":1,"AffixFilters":[],"UniqueModifiers":[]}
/// </summary>
public sealed class SearchRequest
{
    public int? Page { get; set; }
    public int? PageSize { get; set; }
    public int? StallType { get; set; }
    public int[] ItemTypes { get; set; }
    public SubTypeFilter[] SubTypes { get; set; }
    public int? Rarity { get; set; }
    public int? Sorting { get; set; }
    public AffixFilter[] AffixFilters { get; set; }
    public int[] UniquesFilters { get; set; }
    public int? MinForgingPotential { get; set; }
    public int? MaxForgingPotential { get; set; }
    public int? MinWeaversWill { get; set; }
    public int? MaxWeaversWill { get; set; }
    public int? MinLegendaryPotential { get; set; }
    public int? MaxLegendaryPotential { get; set; }
    public int? MinOpenPrefixCount { get; set; }
    public int? MaxOpenPrefixCount { get; set; }
    public int? MinOpenSuffixCount { get; set; }
    public int? MaxOpenSuffixCount { get; set; }
    public long? MinGoldValue { get; set; }
    public long? MaxGoldValue { get; set; }
    public int? MinRequiredLevel { get; set; }
    public int? MaxRequiredLevel { get; set; }
    public int? ClassRequirement { get; set; }
    public bool? IsCorrupted { get; set; }
    public bool? IsPrimordial { get; set; }
    public int Tier6AffixCount { get; set; }
    public int Tier7AffixCount { get; set; }
    public int NonSealedTier6AffixCount { get; set; }
    public int NonSealedTier7AffixCount { get; set; }

    public sealed class SubTypeFilter
    {
        public int SubType { get; set; }
    }

    public sealed class AffixFilter
    {
        /// <summary>BazaarConstants.AffixFilterType.</summary>
        public int FilterType { get; set; }
        public int RequiredCount { get; set; }
        public AffixWanted[] Affixes { get; set; }
    }

    public sealed class AffixWanted
    {
        public int Id { get; set; }
        public int? MinTier { get; set; }
        public int? MinRoll { get; set; }
    }
}

/// <summary>The game's list-an-item request, read from its JSON for the same reason.</summary>
public sealed class ListRequest
{
    public long ListingPrice { get; set; }
    public int? LowerAmountType { get; set; }
    public long? LowerAmount { get; set; }
    public int? LowerFrequency { get; set; }
    public long? FloorPrice { get; set; }

    internal bool HasPriceLowering => LowerAmountType.HasValue && LowerAmount.HasValue && LowerFrequency.HasValue && LowerAmount.Value > 0;
}

internal static class Requests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        // Fields the mod doesn't use (e.g. implicit rolls) are skipped by default.
    };

    internal static T Parse<T>(byte[] data) where T : class
    {
        if (data == null || data.Length == 0) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(data, Options);
        }
        catch (Exception ex)
        {
            Mod.Log.Warning($"Couldn't read the {typeof(T).Name}: {ex.Message}. Request: {Text(data)}");
            return null;
        }
    }

    internal static string Text(byte[] data)
    {
        if (data == null) return "";
        string text = Encoding.UTF8.GetString(data);
        return text.Length > 400 ? text[..400] + "…" : text;
    }
}
