using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppEHG.Multiplayer;
using MarketSimulator;
using MarketSimulator.Market;
using MelonLoader;

[assembly: MelonInfo(typeof(Mod), "Market Simulator", "0.1.0", "asofianidis")]
[assembly: MelonGame("Eleventh Hour Games", "Last Epoch")]
[assembly: HarmonyDontPatchAll]

namespace MarketSimulator;

public sealed class Mod : MelonMod
{
    private static readonly HashSet<string> Fired = new();
    private static bool? _lastOffline;

    /// <summary>True only when the game itself reports offline play. Anything unexpected means off, so online play is never touched.</summary>
    internal static bool Active
    {
        get
        {
            try { return Settings.Enabled.Value && !GameplayEnvironment.IsOnlinePlay; }
            catch { return false; }
        }
    }

    internal static MelonLogger.Instance Log => Melon<Mod>.Logger;

    /// <summary>Logs a hook's first use, which shows from the log which features really run in game.</summary>
    internal static void FirstUse(string hook, string detail)
    {
        if (Fired.Add(hook)) Log.Msg($"[fired] {hook}: {detail}");
    }

    public override void OnInitializeMelon()
    {
        Settings.Load();
        MarketStore.Load();

        int ok = 0, failed = 0;
        foreach (var type in typeof(Mod).Assembly.GetTypes())
        {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
            try
            {
                HarmonyInstance.CreateClassProcessor(type).Patch();
                LoggerInstance.Msg($"[patched] {type.Name}");
                ok++;
            }
            catch (Exception ex)
            {
                // One broken hook (e.g. after a game update) only loses that feature.
                LoggerInstance.Warning($"[FAILED] {type.Name}: {ex.GetBaseException().Message}");
                failed++;
            }
        }
        LoggerInstance.Msg($"Ready: {ok} patches applied, {failed} failed. Press F6 in game for the market menu.");
    }

    public override void OnSceneWasLoaded(int buildIndex, string sceneName)
    {
        try
        {
            bool offline = !GameplayEnvironment.IsOnlinePlay;
            if (_lastOffline != offline)
            {
                _lastOffline = offline;
                LoggerInstance.Msg(offline ? "Offline play: the simulated Bazaar is ON." : "Online play detected: the simulated Bazaar is OFF.");
            }
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning($"Scene check failed: {ex.GetBaseException().Message}");
        }
    }

    public override void OnUpdate()
    {
        Diagnostics.FrameTick();
        Deferred.Run();
        MarketClock.Update();
        Menu.Update();
    }

    public override void OnGUI() => Menu.Draw();

    public override void OnApplicationQuit() => MarketStore.Save();
}
