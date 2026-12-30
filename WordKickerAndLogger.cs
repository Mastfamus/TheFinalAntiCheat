using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using Hazel;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  PolarNightShield (v2.0.0): the log helper only
    //
    //  The old HandleGameData prefix read `subReader.Tag` as the RPC call id and `parentReader.Tag` as the sender. For a GameData message those are
    //  the MESSAGE tag (5 / 6), so none of its checks could ever match (host-spoof ids 2/7/11/29/31, custom ids 101/119/250, illegal vent / angel RPCs):
    //  it protected nobody. It did cost something: on the host it copied a reader and ToArray()'d the whole player list for EVERY GameData packet
    //  (hundreds per second), which is allocation and GC for nothing.
    //  The real parsing (sub-messages -> netId -> call id -> owner) lives in FACGameDataGuard.Inspect, the one HandleGameData inspector now.
    // ============================================================================
    public static class PolarNightShield
    {
        private static readonly string logPath = Path.Combine(Application.persistentDataPath, "TheFAC_Data", "AdvancedCheatLogs.txt");

        public static void LogRpcInfo(string info, string tag = "AntiCheat")
        {
            try {
                string cleanInfo = Regex.Replace(info, "<[^>]*>", "").Replace("\n", " ").Replace("\r", " ").Trim();
                string logMark = $"{DateTime.Now:HH:mm} [The FAC][{tag}]: {cleanInfo}";
                File.AppendAllText(logPath, logMark + Environment.NewLine);
                System.Console.WriteLine($"[THE FAC-LOG][{tag}]: {cleanInfo}");
            } catch { }
        }
    }

    [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
    public static class SecureLobbyPrivacyGuardPatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            try
            {
                if (!ExpertManagerPlugin.AutoCloseRoomOnStart) return;
                if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
                {
                    AmongUsClient.Instance.ChangeGamePublic(false);
                    System.Console.WriteLine("[The FAC]: Room successfully locked to private state.");
                }
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine("[The FAC Warning]: Static privacy lock omitted: " + ex.Message);
            }
        }
    }

    // The old HudManager.Update "greyer" rewrote every other player's name each frame, fighting NameplateInfoPatch (which now owns all name text),
    // and keyed its mod labels by a bogus sender id. It is intentionally empty now.
    public static class FACNameplateGreyerPatch
    {
    }
}
