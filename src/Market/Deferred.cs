using System;
using System.Collections.Generic;

namespace MarketSimulator.Market;

/// <summary>
/// Gold and favor changes from Bazaar operations, applied on the next frame.
///
/// Changing gold fires the gold tracker's events, and the Bazaar UI listens to them. Doing that inside
/// the game's request handling, before it has the response, re-entered the UI mid-operation; redeeming
/// a sale crashed the game right after the gold was paid. Applying the change a frame later, once the
/// game has finished with the response, is how an online server's update would arrive anyway.
/// </summary>
internal static class Deferred
{
    private sealed record Effect(string Description, Action Apply);

    private static readonly Queue<Effect> Pending = new();

    internal static void Enqueue(string description, Action apply) => Pending.Enqueue(new Effect(description, apply));

    /// <summary>Runs from OnUpdate.</summary>
    internal static void Run()
    {
        while (Pending.Count > 0)
        {
            var effect = Pending.Dequeue();
            // Logged before running, so if the game crashes the log shows which step did it.
            Mod.Log.Msg($"Applying: {effect.Description}…");
            try
            {
                effect.Apply();
                Mod.Log.Msg($"Applied: {effect.Description}.");
            }
            catch (Exception ex)
            {
                Mod.Log.Error($"Applying {effect.Description} failed: {ex}");
            }
        }
    }
}
