#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC PLUGIN HEARTBEAT
    //
    //  ExpertManagerPlugin is a BasePlugin, not a MonoBehaviour: nothing in Unity ever called its Update(). That one fact explains
    //  several "never worked" symptoms: the local ban list was never enforced in a live lobby (RunActiveLobbyRadar), queued public
    //  chat (/sum, recaps, announcements) stalled after the first message, the jukebox never advanced and the lobby recap never ran.
    //  This is called once per frame from the coroutine in IL2CPPMainThreadDispatcher (it lives on AmongUsClient, which survives every scene).
    // ============================================================================
        internal static class FACPluginTick
    {
        private static readonly HashSet<string> reported = new HashSet<string>();

        internal static void Run()
        {
            using (FACPerformanceCore.Scope("PluginTick/Heartbeat"))
            {
                Guard("performance core", FACPerformanceCore.Tick);
                Guard("status overlay", FACStatusOverlay.Tick);
                Guard("plugin update", () => ExpertManagerPlugin.Instance?.Update());
                Guard("unlocker tick", FACUnlocker.Tick);
                Guard("mini-games tick", FACMiniGames.Tick);
                Guard("protocol frog tick", AmongUsPCMod.AntiCheat.FACProtocolFrog.Tick);
                Guard("lobby engine tint", FACLobbyEngines.Tick);
                Guard("plugin guard", FACPluginChecker.Tick);
                Guard("blackscreen guard", FACBlackscreenGuard.Tick);
                Guard("game modes", FACGameModes.Tick);
                Guard("game master", FACGameMaster.Tick);
                Guard("level kicker", TheFACLevelKicker.Tick);
                Guard("endgame summary", FACSummaryManager.TickEndGame);
            }
        }

        private static void Guard(string name, Action action)
        {
            using (FACPerformanceCore.Scope(name))
            {
                try { action(); }
                catch (Exception ex)
                {
                    string key = name + ex.GetType().Name + ex.Message;
                    lock (reported)
                    {
                        if (!reported.Add(key)) return;
                    }
                    System.Console.WriteLine($"[The FAC Heartbeat]: '{name}' threw {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }


    // ============================================================================
    //  steam_appid.txt (from EHR's AddSteamID)
    //  Steam's API only starts for a game that was not launched by Steam when this file sits next to the exe. It is what lets the
    //  Steam-side features work for Epic / itch / direct-exe users. EHR shows a popup; the FAC just logs it.
    // ============================================================================
    internal static class FACSteamAppId
    {
        private const string AmongUsAppId = "945360";

        // OFF: after the file was created the Steam API started for non-Steam builds and the host ended up with server bans.
        // The announcements no longer need Steam at all (they use the vanilla RpcSendChat). Set to true to get the old behaviour back,
        // and delete an existing steam_appid.txt from the game folder if you want the Steam API to stay asleep.
        private static readonly bool CreateAppIdFile = false; // static readonly (not const): a const false made the code after the early return "unreachable" (CS0162)

        internal static void EnsureAppIdFile()
        {
            if (!CreateAppIdFile) return;

            try
            {
                RuntimePlatform platform = Application.platform;
                if (platform == RuntimePlatform.Android || platform == RuntimePlatform.IPhonePlayer) return;

                string path = Path.Combine(Directory.GetCurrentDirectory(), "steam_appid.txt");
                if (File.Exists(path)) return;

                File.WriteAllText(path, AmongUsAppId);
                System.Console.WriteLine("[The FAC SteamID]: Created steam_appid.txt (" + AmongUsAppId + "). Restart the game once for the Steam API to pick it up.");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC SteamID]: Could not create steam_appid.txt: " + ex.Message);
            }
        }
    }

    // ============================================================================
    //  Mod stamp loader: show the vanilla "modded" stamp whenever the main menu scene loads.
    //  The stamp's picture is swapped for Modstamp.png by TheFACModManagerPatch (TheFACAssetEngine.cs).
    // ============================================================================
    internal static class FACModStampLoader
    {
        private static bool hooked;

        internal static void Initialize()
        {
            if (hooked) return;

            hooked = FACIl2Cpp.HookSceneLoaded(sceneName =>
            {
                if (sceneName == "MainMenu") ShowNow();
            });

            System.Console.WriteLine(hooked
                ? "[The FAC ModStamp]: Scene hook installed (the stamp shows on every main menu load)."
                : "[The FAC ModStamp]: Scene hook unavailable; the stamp is shown from the main menu patch instead.");
        }

        internal static void ShowNow()
        {
            try
            {
                if (global::ModManager.Instance != null) global::ModManager.Instance.ShowModStamp();
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC ModStamp]: ShowModStamp failed: " + ex.Message);
            }
        }
    }
}
