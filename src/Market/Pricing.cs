using System;
using System.Linq;

namespace MarketSimulator.Market;

/// <summary>
/// Estimates what an item is worth to the simulated market. The same estimate drives asking prices,
/// the price suggestion in the listing panel, and how quickly simulated buyers take your listings.
/// </summary>
internal static class Pricing
{
    // LE.Data.BazaarItemRarity
    internal const int Normal = 0, Magic = 1, Rare = 2, Exalted = 3, Set = 4, Unique = 5, Legendary = 6;

    internal const long MinPrice = 100, MaxPrice = 2_000_000_000;

    /// <summary>The market's fair value, without random noise, before the price multiplier.</summary>
    internal static double FairValue(ItemFacts f)
    {
        double level = LevelFactor(f.LevelRequirement);
        double fp = 1 + f.ForgingPotential / 30.0;
        int t6 = f.Affixes.Count(a => a.Tier == 5), t7 = f.Affixes.Count(a => a.Tier >= 6);
        double affixQuality = f.Affixes.Aggregate(1.0, (q, a) => q * (1 + 0.12 * a.Tier) * Math.Sqrt(Desirability("affix", a.Id)));

        double value = f.Rarity switch
        {
            Normal => 250 * fp * Desirability("base", f.BaseType, f.SubType),
            Magic => 500 * fp * affixQuality,
            Rare => 1_500 * fp * affixQuality,
            Exalted => 9_000 * fp * affixQuality * Math.Pow(3, t6) * Math.Pow(14, t7),
            Set => 2_500 * Desirability("unique", f.UniqueId),
            Unique => UniqueValue(f),
            Legendary => UniqueValue(f) * 4 * affixQuality * Math.Pow(2.5, t6) * Math.Pow(8, t7),
            _ => 1_000,
        };

        if (f.Rarity is Normal or Magic or Rare or Exalted) value *= Desirability("base", f.BaseType, f.SubType);
        if (f.SealedPrimordial) value *= 3;
        if (f.Corrupted) value *= 0.85;
        return value * level;
    }

    private static double UniqueValue(ItemFacts f)
    {
        double v = 3_500 * Desirability("unique", f.UniqueId);
        // Each point of Legendary Potential multiplies the value, as it does online.
        if (f.LegendaryPotential > 0) v *= Math.Pow(5.5, Math.Min(f.LegendaryPotential, 4));
        if (f.WeaversWill > 0) v *= 1 + f.WeaversWill / 7.0;
        return v;
    }

    /// <summary>Low level items are worth little; level 100 gear is worth full price.</summary>
    private static double LevelFactor(int levelRequirement)
    {
        double t = Math.Clamp(levelRequirement, 1, 100) / 100.0;
        return 0.08 + 0.92 * t * t;
    }

    /// <summary>A stable, per-thing multiplier (about 0.25x to 6x) so some uniques, bases and affixes are always more wanted than others.</summary>
    internal static double Desirability(string kind, int id, int sub = 0)
    {
        uint h = Hash(kind, id, sub, MarketStore.Data.Seed);
        // Two uniform numbers make an approximately normal one, which gives a log-normal multiplier.
        double u1 = ((h & 0xFFFF) + 1) / 65537.0, u2 = ((h >> 16) + 1) / 65537.0;
        double normal = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        return Math.Exp(Math.Clamp(normal, -2.2, 2.2) * 0.8);
    }

    /// <summary>A random asking price for a simulated seller: fair value with seller-to-seller variation.</summary>
    internal static long AskingPrice(ItemFacts f, Random rng)
    {
        double normal = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
        return Round(FairValue(f) * Math.Exp(normal * 0.35) * Settings.PriceMultiplier);
    }

    /// <summary>What the listing panel suggests, and what simulated buyers consider fair.</summary>
    internal static long MarketValue(ItemFacts f) => Round(FairValue(f) * Settings.PriceMultiplier);

    /// <summary>Rounds to two significant figures, like people price things.</summary>
    internal static long Round(double price)
    {
        price = Math.Clamp(price, MinPrice, MaxPrice);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(price)) - 1);
        return Math.Clamp((long)(Math.Round(price / magnitude) * magnitude), MinPrice, MaxPrice);
    }

    private static uint Hash(string kind, int a, int b, int seed)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (char c in kind) h = (h ^ c) * 16777619;
            h = (h ^ (uint)a) * 16777619;
            h = (h ^ (uint)b) * 16777619;
            h = (h ^ (uint)seed) * 16777619;
            h ^= h >> 15; h *= 0x2c1b3c6d; h ^= h >> 12; h *= 0x297a2d39; h ^= h >> 15;
            return h;
        }
    }
}
