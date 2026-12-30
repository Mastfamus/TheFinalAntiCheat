using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using InnerNet;
using AmongUs.GameOptions;

namespace AmongUsPCMod
{
    // ============================================================================
    // THE FAC VISUAL RADAR
    // ============================================================================
    public static class TheFACVisualRadar
    {
        // Platform colors
        private static readonly Dictionary<Platforms, string> PlatformColorMap = new()
        {
            { Platforms.StandaloneEpicPC, "#905CDA" },
            { Platforms.StandaloneSteamPC, "#4391CD" },
            { Platforms.StandaloneMac, "#afafaa" },
            { Platforms.StandaloneWin10, "#0078d4" },
            { Platforms.StandaloneItch, "#E35F5F" },
            { Platforms.IPhone, "#afafaa" },
            { Platforms.Android, "#1EA21A" },
            { Platforms.Xbox, "#07ff00" },
            { Platforms.Playstation, "#0014b4" },
            { Platforms.Unknown, "#fcfcfc" }
        };

        public static string GetPlatformNameWithColor(Platforms platform, string rawName)
        {
            if (platform == Platforms.Switch)
                return "<color=#00B2FF>Nintendo</color><color=#ff0000>Switch</color>";


            string hexColor = PlatformColorMap.TryGetValue(platform, out string code) ? code : "A9A9A9";
            string cleanName = rawName.Replace("Standalone", "");
            return $"<color=#{hexColor}>[{cleanName}]</color>";
        }

        public static string DetectKnownModPresence(string joinedText)
        {
            string lowered = joinedText ?? string.Empty;
            string[] knownMarkers = new[]
            {
                "finalsuspect", "betteramongus", "crewlink", "aunlocker", "glance",
                "neonmenu", "hydramenu", "elysium", "emm", "sickomenu", "malummenu",
                "yumenu", "killnetwork", "com.sinai.unityexplorer", "sicko", "fabmenu",
                "neoncheat", "aum_user", "malum", "hypermenu", "crewcore", "suite",
                "impostormod", "amongus-hack", "tenkaimenu", "modmenu"
            };

            for (int i = 0; i < knownMarkers.Length; i++)
            {
                if (lowered.Contains(knownMarkers[i])) return knownMarkers[i];
            }
            return string.Empty;
        }

        public static void ExecuteFACRadarLogic()
        {
            if (!AmongUsPCMod.TheFACMenuControls.VisualRadarActive) return;
            if (PlayerControl.LocalPlayer == null || PlayerControl.LocalPlayer.Data == null || PlayerControl.LocalPlayer.cosmetics == null) return;

            try
            {
                var nameTextObj = PlayerControl.LocalPlayer.cosmetics.nameText;
                if (nameTextObj == null) return;

                var client = AmongUsClient.Instance?.allClients?.ToArray().FirstOrDefault(c => c != null && c.Character != null && c.Character.PlayerId == PlayerControl.LocalPlayer.PlayerId);
                uint level = (uint)AmongUsPCMod.ExpertManagerPlugin.GetPlayerLevel(PlayerControl.LocalPlayer);
                byte id = PlayerControl.LocalPlayer.PlayerId;
                
                string fCode = (client != null && client.FriendCode != null) ? client.FriendCode : "N/A";
                
                Platforms currentPlatform = (client != null && client.PlatformData != null) ? client.PlatformData.Platform : Platforms.Unknown;
                string rawPlatformStr = currentPlatform.ToString();

                bool hasModDetected = false;
                string modNameText = "";
                Color outlineColor = Color.white;

                // Priority 1: Check Live Network Detections inside the thread-safe RPC cache
                lock (TheFACRpcRadar.ActiveDetectedHackerMenus)
                {
                    if (TheFACRpcRadar.ActiveDetectedHackerMenus.TryGetValue(PlayerControl.LocalPlayer.PlayerId, out string cheatMenuName))
                    {
                        hasModDetected = true;
                        if (cheatMenuName.Contains("AUM")) modNameText = "<color=#FF0055> [AUM CHEAT] </color>\n";
                        else if (cheatMenuName.Contains("Sicko")) modNameText = "<color=#FF0000> [SICKO USER] </color>\n";
                        else if (cheatMenuName.Contains("KillNetwork")) modNameText = "<color=#B22222> [NET CRASHER] </color>\n";
                        else if (cheatMenuName.Contains("Tenkai")) modNameText = "<color=#FF4500> [TENKAI] </color>\n";
                        else if (cheatMenuName.Contains("FabMenu")) modNameText = "<color=#FF3333> [FAB MENU] </color>\n";
                        else modNameText = $"<color=#FF0000> [HACKER: {cheatMenuName}] </color>\n";
                        outlineColor = Color.red;
                    }
                }

                // Priority 2: If the network layer is clear, scan standard text fingerprint data
                if (!hasModDetected)
                {
                    string scanFingerprint = (PlayerControl.LocalPlayer.name + " " + fCode).ToLowerInvariant();
                    string detectedSignature = DetectKnownModPresence(scanFingerprint);

                    if (string.IsNullOrEmpty(detectedSignature) || (fCode == "" && level == 1))
                    {
                        detectedSignature = "betteramongus";
                    }

                    if (!string.IsNullOrEmpty(detectedSignature))
                    {
                        hasModDetected = true;
                        switch (detectedSignature)
                        {
                            case "finalsuspect":
                                modNameText = "<color=#8A2BE2>[Final Suspect]</color>\n";
                                outlineColor = new Color(0.54f, 0.17f, 0.89f);
                                break;
                            case "betteramongus":
                                modNameText = "<color=#00FF00>[BetterUser]</color>\n";
                                outlineColor = Color.green;
                                break;
                            case "crewlink":
                                modNameText = "<color=#FFFF00>[CrewLink Voice]</color>\n";
                                outlineColor = Color.yellow;
                                break;
                            case "com.sinai.unityexplorer":
                                modNameText = "<color=#FF8C00>[UnityExplorer]</color>\n";
                                outlineColor = new Color(1f, 0.55f, 0f);
                                break;
                            default:
                                modNameText = $"<color=#00FFFF>Modded ({detectedSignature})></color>\n";
                                outlineColor = Color.cyan;
                                break;
                        }
                    }
                }

                // 1. INJECT MOD/CHEAT DISPLAY PLATE DIRECTLY ABOVE ID AND LEVEL 
                string topText = "";
                if (hasModDetected) topText += modNameText;
                topText += $"<color=#8A2BE2><font=\"LiberationSans SDF\">ID: {id} | LVL: {level}</font></color>\n";

                nameTextObj.text = topText + nameTextObj.text;

                // 2. RENDER STYLED PLATFORMS AND SYSTEM PREFABS UNDERFOOT
                GameObject bottomTextObj = new GameObject("TheFAC_BottomPlate");
                bottomTextObj.transform.SetParent(PlayerControl.LocalPlayer.transform);
                bottomTextObj.transform.localPosition = new Vector3(0f, -0.9f, -0.1f);
                bottomTextObj.transform.localScale = new Vector3(0.5f, 0.5f, 1f);

                var tmp = bottomTextObj.AddComponent<TextMeshPro>();
                tmp.fontSize = 4f;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.outlineColor = Color.black;
                tmp.outlineWidth = 0.25f;
                
                string coloredPlatformTag = GetPlatformNameWithColor(currentPlatform, rawPlatformStr);
                tmp.text = $"<color=#1EAOEB><font=\"LiberationSans SDF\">{coloredPlatformTag} | {fCode}</font></color>";

                if (PlayerControl.LocalPlayer.GetComponent<SpriteRenderer>())
                {
                    PlayerControl.LocalPlayer.GetComponent<SpriteRenderer>().material.SetColor("_OutlineColor", outlineColor);
                }
            }
            catch { }

            try
            {
                bool isLocalDead = PlayerControl.LocalPlayer.Data != null && PlayerControl.LocalPlayer.Data.IsDead;
                bool isGuardianAngel = PlayerControl.LocalPlayer.Data != null && 
                                       PlayerControl.LocalPlayer.Data.RoleType == RoleTypes.GuardianAngel;

                if (!isLocalDead || isGuardianAngel) return;

                uint level = (uint)AmongUsPCMod.ExpertManagerPlugin.GetPlayerLevel(PlayerControl.LocalPlayer);

                if (PlayerControl.LocalPlayer.cosmetics != null && PlayerControl.LocalPlayer.cosmetics.nameText != null && PlayerControl.LocalPlayer.Data != null)
                {
                    PlayerControl.LocalPlayer.cosmetics.nameText.SetText($"{PlayerControl.LocalPlayer.Data.PlayerName} <color=#8A2BE2>[Lvl {level}]</color> <color=#FF0000>[XYZ: {(int)PlayerControl.LocalPlayer.transform.position.x},{(int)PlayerControl.LocalPlayer.transform.position.y}]</color>");
                    }
                    }
            catch { }
         }
   }
}