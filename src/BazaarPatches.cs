using System;
using System.Linq;
using HarmonyLib;
using Il2Cpp;
using Il2CppCysharp.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppLE.Services.Bazaar;
using Il2CppLE.UI.PanelSystem;
using MarketSimulator.Market;

namespace MarketSimulator;

/// <summary>
/// Offline, BazaarClientService.SendBazaarRequest checks the online flag and immediately answers every
/// request with SERVICE_ERROR. This answers from the simulated market instead, as an already-finished task.
/// Online play is never touched.
/// </summary>
[HarmonyPatch(typeof(BazaarClientService), nameof(BazaarClientService.SendBazaarRequest))]
internal static class SendBazaarRequestPatch
{
    private static bool Prefix(BazaarRequestType requestType, Il2CppStructArray<byte> data, ref UniTask<BazaarResponse> __result)
    {
        if (!Mod.Active) return true;
        __result = new UniTask<BazaarResponse>(BazaarServer.Answer(requestType, data?.ToArray()));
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
