using System;
using System.Linq;
using HarmonyLib;
using Il2Cpp;
using Il2CppCysharp.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppLE.Services.Bazaar;
using Il2CppLE.UI.Bazaar;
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
        Diagnostics.Step("answer handed back to the game");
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
        string step = "membership";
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

            step = "service";
            BazaarServer.EnsureClientService();

            step = "stall";
            // Read from memory: the interop property garbles Nullable values (see Interop).
            int? requested = Interop.ReadNullableField<int>(data, "<StallType>k__BackingField");
            var stall = requested.HasValue
                ? new Il2CppSystem.Nullable<BazaarStallType>((BazaarStallType)requested.Value)
                : new Il2CppSystem.Nullable<BazaarStallType>();

            step = "ui";
            var ui = __instance.BazaarUI ?? __instance.GetComponentInChildren<BazaarUI>(true);
            if (ui == null)
            {
                Mod.Log.Error("Opening the Bazaar offline failed: the panel has no Bazaar UI yet.");
                return true;
            }

            step = "gold";
            BazaarUiGoldPatch.EnsureGoldTracker(ui);

            step = "configure";
            ui.Configure(stall);
            Mod.FirstUse("BazaarPanel", "opened offline");
            Mod.Log.Msg($"Bazaar opened offline at {(requested.HasValue ? ((BazaarStallType)requested.Value).ToString() : "no stall")}.");
            return false;
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Opening the Bazaar offline failed at step '{step}', falling back to the game: {ex}");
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

/// <summary>
/// Online, the Bazaar UI is given the player's gold tracker during network player setup; offline it never
/// is, so every listing crashed while checking whether you can afford it (ListingUI.UpdateGoldAndFavorText)
/// and the stalls showed nothing. This hands it the local player's tracker before the UI subscribes to it.
/// </summary>
[HarmonyPatch(typeof(BazaarUI), nameof(BazaarUI.OnEnable))]
internal static class BazaarUiGoldPatch
{
    private static void Prefix(BazaarUI __instance)
    {
        if (Mod.Active) EnsureGoldTracker(__instance);
    }

    internal static void EnsureGoldTracker(BazaarUI ui)
    {
        try
        {
            if (ui == null || ui.GoldTracker != null) return;
            var gold = GameAccess.Gold();
            if (gold == null)
            {
                Mod.Log.Warning("The Bazaar has no gold tracker and the player's wasn't found; listings may not show.");
                return;
            }
            ui.GoldTracker = gold;
            Mod.FirstUse("BazaarGoldTracker", "gave the Bazaar UI the player's gold tracker");
        }
        catch (Exception ex)
        {
            Mod.Log.Error($"Setting the Bazaar's gold tracker failed: {ex.GetBaseException().Message}");
        }
    }
}

/// <summary>
/// After a redeem, the game refreshes the "items sold" counter, and offline that refresh crashes the game
/// natively, even when moved to a later frame (the log stops inside BazaarItemsToRedeemUI.ForceUpdate both
/// times). The counter isn't needed to redeem, so offline it is skipped. Online play is unchanged.
/// </summary>
[HarmonyPatch(typeof(BazaarItemsToRedeemUI), nameof(BazaarItemsToRedeemUI.ForceUpdate))]
internal static class SkipRedeemCounterPatch
{
    private static bool Prefix()
    {
        if (!Mod.Active) return true;
        Mod.FirstUse("SkipRedeemCounter", "skipped the sold-items counter refresh, which crashes offline");
        return false;
    }
}
