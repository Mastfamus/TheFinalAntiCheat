#nullable enable
using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ANTI-PLATFORM SPOOF SHIELD
    // ============================================================================
    [HarmonyPatch(typeof(global::PlatformSpecificData), nameof(global::PlatformSpecificData.Deserialize))]
    public static class TheFACPlatformSpoofShield
    {
        [HarmonyPostfix]
        public static void Postfix(global::PlatformSpecificData __instance)
        {
            if (__instance == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            if (ExpertManagerPlugin.PassiveMode || !ExpertManagerPlugin.EnablePlatformSpoofCheck) return;

            FACIl2Cpp.Run(AmongUsClient.Instance, CoVerifyPlatformData(__instance));
        }

        private static IEnumerator CoVerifyPlatformData(global::PlatformSpecificData data)
        {
            // Wait so ClientData.Character and PlatformData are fully linked
            yield return new WaitForSeconds(3.5f);

            try
            {
                if (data == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) yield break;
                if (ExpertManagerPlugin.PassiveMode || !ExpertManagerPlugin.EnablePlatformSpoofCheck) yield break;
                if (AmongUsClient.Instance.allClients == null) yield break;

                ClientData? clientData = null;
                foreach (var cd in AmongUsClient.Instance.allClients)
                {
                    if (cd != null && cd.PlatformData == data)
                    {
                        clientData = cd;
                        break;
                    }
                }

                if (clientData == null || clientData.Character == null || clientData.Character.Data == null) yield break;

                string pName = clientData.Character.Data.PlayerName ?? "Hacker";

                // Skip Starlight clients (CustomPlatforms.Starlight = 112)
                if (data.Platform == (Platforms)112 || data.Platform.ToString().ToLowerInvariant().Contains("112"))
                {
                    yield break;
                }

                // 1. Check Xbox / Windows Store players for invalid platform ID length (must be 10..16 digits)
                if (data.Platform == Platforms.StandaloneWin10 || data.Platform == Platforms.Xbox)
                {
                    int len = data.XboxPlatformId.ToString().Length;
                    if (len < 10 || len > 16)
                    {
                        System.Console.WriteLine($"[THE FAC SECURITY]: Platform Spoof Match! Invalid Xbox/Win10 ID '{data.XboxPlatformId}' on '{pName}'.");
                        ExpertManagerPlugin.PunishPlayer(clientData, $"Platform spoof detected (invalid Xbox/Win10 ID length: {len})", 0);
                        yield break;
                    }
                }

                // 2. Check PlayStation players for invalid platform ID length (must be 14..20 digits)
                if (data.Platform == Platforms.Playstation)
                {
                    int len = data.PsnPlatformId.ToString().Length;
                    if (len < 14 || len > 20)
                    {
                        System.Console.WriteLine($"[THE FAC SECURITY]: Platform Spoof Match! Invalid PSN ID '{data.PsnPlatformId}' on '{pName}'.");
                        ExpertManagerPlugin.PunishPlayer(clientData, $"Platform spoof detected (invalid PSN ID length: {len})", 0);
                        yield break;
                    }
                }

                // 3. Check for Unknown or undefined platform values
                if (data.Platform == Platforms.Unknown || !Enum.IsDefined(typeof(Platforms), data.Platform))
                {
                    System.Console.WriteLine($"[THE FAC SECURITY]: Platform Spoof Match! Unknown/Undefined Platform '{data.Platform}' on '{pName}'.");
                    ExpertManagerPlugin.PunishPlayer(clientData, $"Platform spoof detected (unknown platform: {data.Platform})", 0);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[THE FAC SECURITY]: Platform check error: {ex.Message}");
            }
        }
    }
}
