using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using Il2CppLE.Audio.Fmod;
using Il2CppLE.Haptics;
using Il2CppLE.UI.Bazaar;
using UnityEngine;

namespace MarketSimulator;

/// <summary>
/// Breadcrumbs for a crash that leaves no error behind. Redeeming a sale crashed the game natively right after
/// the simulated server answered, in game code that runs only after a redeem. For a few seconds after each
/// Bazaar operation, these log each step that game code takes, so the last line in the log before a crash
/// names the step that crashed. They log nothing the rest of the time.
/// </summary>
internal static class Diagnostics
{
    private const float WatchSeconds = 5f;

    private static float _watchUntil = -1f;
    private static string _operation = "";

    internal static void Watch(string operation)
    {
        _operation = operation;
        _watchUntil = Time.unscaledTime + WatchSeconds;
        _frameLogged = false;
    }

    private static bool _frameLogged;

    /// <summary>Runs from OnUpdate: shows the game got through the rest of the frame.</summary>
    internal static void FrameTick()
    {
        if (_frameLogged || Time.unscaledTime > _watchUntil) return;
        _frameLogged = true;
        Step("next frame reached");
    }

    internal static void Step(string step)
    {
        if (Time.unscaledTime > _watchUntil) return;
        Mod.Log.Msg($"[after {_operation}] {step}");
    }
}

[HarmonyPatch(typeof(BazaarItemsToRedeemUI), nameof(BazaarItemsToRedeemUI.ForceUpdate))]
internal static class TraceRedeemCounter
{
    private static void Prefix() => Diagnostics.Step("refreshing the sold-items counter");
}

[HarmonyPatch(typeof(ListingUI), nameof(ListingUI.GreyoutItem))]
internal static class TraceGreyout
{
    private static void Prefix(bool active) => Diagnostics.Step($"greying out the listing ({active})");
}

[HarmonyPatch(typeof(ListingsBlockView), nameof(ListingsBlockView.ShowLoadingIndicator))]
internal static class TraceLoadingBlock
{
    private static void Prefix(bool show) => Diagnostics.Step($"loading indicator {(show ? "on" : "off")} (block view)");
}

[HarmonyPatch(typeof(ListingsListView), nameof(ListingsListView.ShowLoadingIndicator))]
internal static class TraceLoadingList
{
    private static void Prefix(bool show) => Diagnostics.Step($"loading indicator {(show ? "on" : "off")} (list view)");
}

[HarmonyPatch]
internal static class TraceSound
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(AudioService), nameof(AudioService.PlayOneShot));
    private static void Prefix() => Diagnostics.Step("playing a sound");
    private static void Postfix() => Diagnostics.Step("sound played");
}

[HarmonyPatch]
internal static class TraceHaptics
{
    private static MethodBase TargetMethod() =>
        typeof(ControllerHapticsManager).GetMethods().First(m => m.Name == nameof(ControllerHapticsManager.Play) && m.GetParameters().Length == 3);
    private static void Prefix() => Diagnostics.Step("controller rumble");
    private static void Postfix() => Diagnostics.Step("controller rumble done");
}
