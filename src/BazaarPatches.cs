using System;
using System.Linq;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppLE.Services.Bazaar;
using Il2CppLE.UI.PanelSystem;
using MarketSimulator.Market;

namespace MarketSimulator;

/// <summary>
/// Offline, Bazaar requests go to the local "server", whose handler is empty, so they time out.
/// This hands them to the simulated market instead. Online play is never touched.
/// </summary>
[HarmonyPatch(typeof(PlayerSync), nameof(PlayerSync.SendBazaarRequest))]
internal static class SendBazaarRequestPatch
{
    private static bool Prefix(ushort requestId, BazaarRequestType requestType, Il2CppStructArray<byte> data)
    {
        if (!Mod.Active) return true;
        BazaarServer.Receive(requestId, requestType, data?.ToArray());
        return false;
    }
}

/// <summary>
/// The Bazaar panel refuses to open offline ("Bazaar_StallError_Offline") by reading the online flag
/// directly. Offline, this replaces the method with the same steps minus that check: Merchant's Guild
/// members get the Bazaar, anyone else gets the game's own "not aligned" message.
/// </summary>
[HarmonyPatch(typeof(BazaarPanel), nameof(BazaarPanel.OnOpenWithArgs))]
internal static class BazaarPanelOpenPatch
{
    private static bool Prefix(BazaarPanel __instance, BazaarPanelOpenData data)
    {
        if (!Mod.Active) return true;
        try
        {
            if (GameAccess.MerchantsGuild() == null)
            {
                Menu.Notify("Join the Merchant's Guild to use the Bazaar (F6 menu).");
                // The original shows the "not aligned" message and closes the panel, so it can handle this case itself.
                return true;
            }

            if (IsSoloChallenge())
            {
                Menu.Notify("Solo Challenge characters can't use the Bazaar.");
                return true;
            }

            BazaarServer.EnsureClientService();
            var stall = data != null ? data.StallType : new Il2CppSystem.Nullable<BazaarStallType>();
            __instance.BazaarUI.Configure(stall);
            Mod.FirstUse("BazaarPanel", "opened offline");
            return false;
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Opening the Bazaar offline failed, falling back to the game: {ex.GetBaseException().Message}");
            return true;
        }
    }

    private static bool IsSoloChallenge()
    {
        try
        {
            var tracker = GameAccess.Player()?.GetCharacterDataTracker();
            return tracker != null && tracker.getAnySoloChallenge();
        }
        catch
        {
            return false;
        }
    }
}
