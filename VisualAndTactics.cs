using BepInEx;
using HarmonyLib;
using UnityEngine;
using System.Linq;
using System;
using System.IO;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using InnerNet;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using TMPro;
using AmongUs.GameOptions;
using AmongUs.Data;

namespace AmongUsPCMod
{
    // ============================================================================
    // Level, ID, friend code and platform nameplates plus protection against fortegreeen players/bugged ones
    // ============================================================================
        [HarmonyPatch(typeof(global::PlayerPhysics), nameof(global::PlayerPhysics.FixedUpdate))]
    public static class NameplateInfoPatch
    {
        private static float lastRefreshAll = 0f;
        private static readonly System.Collections.Generic.Dictionary<int, float> lastFortegreenPunish = new System.Collections.Generic.Dictionary<int, float>();

        // Size of the platform + friend-code line under a name, in percent of the normal name size (it was 24%, unreadable).
        private const int PlatformLineSizePercent = 75;
        private const int IdLineSizePercent = 80;

        /// <summary>
        /// Call right before starting a match (e.g., GameStartManager.BeginGame Prefix).
        /// When BlockFortegreen is enabled, cleanly kicks (without banning) any client stuck at ColorId 18 / blackscreen.
        /// </summary>
        public static int KickStuckFortegreenBeforeStart()
        {
            if (!ExpertManagerPlugin.BlockFortegreen || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return 0;

            int kickedCount = 0;
            try
            {
                var allPlayers = global::PlayerControl.AllPlayerControls;
                if (allPlayers == null) return 0;

                for (int i = 0; i < allPlayers.Count; i++)
                {
                    var p = allPlayers[i];
                    if (p == null || p.AmOwner || p.Data == null || p.Data.DefaultOutfit == null) continue;

                    var client = FACPlayerLookup.FindClient(p);
                    if (client == null) continue;

                    if (p.Data.DefaultOutfit.ColorId == 18 || !client.InScene)
                    {
                        System.Console.WriteLine($"[THE FAC]: Kicking stuck/blackscreen Fortegreen client (no ban): {p.Data.PlayerName} (ClientId={client.Id})");
                     ExpertManagerPlugin.SendLocalCommandFeedback($"[THE FAC]: Kicking stuck/blackscreen Fortegreen client (no ban): {p.Data.PlayerName} (ClientId={client.Id})");
                        AmongUsClient.Instance.KickPlayer(client.Id, false);
                        kickedCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[THE FAC Fortegreen Pre-Start Kick]: {ex.Message}");
            }
            return kickedCount;
        }

                // Live mid-game Fortegreen shift guard only (lobby blackscreen clients are handled cleanly on Start by KickInvalidColors)
        [HarmonyPostfix]
        public static void Postfix(global::PlayerPhysics __instance)
        {
            if (__instance == null || __instance.myPlayer == null || __instance.myPlayer.Data == null) return;
            if (!GameState.IsHost || !GameState.IsInGamePlay || GameState.IsLobby) return;
            if (ExpertManagerPlugin.PassiveMode) return;

            var playerControl = __instance.myPlayer;
            try
            {
                if (playerControl.AmOwner || playerControl.Data.DefaultOutfit == null || playerControl.Data.DefaultOutfit.ColorId != 18) return;

                float now = Time.realtimeSinceStartup;
                if (lastFortegreenPunish.TryGetValue(playerControl.OwnerId, out float last) && now - last < 5f) return;
                lastFortegreenPunish[playerControl.OwnerId] = now;

                var client = FACPlayerLookup.FindClient(playerControl);
                if (client == null) return;

                System.Console.WriteLine($"[THE FAC SECURITY]: Banned live mid-game Fortegreen exploit for Player ID: {playerControl.PlayerId}");
                ExpertManagerPlugin.PunishPlayer(client, "Live mid-game Fortegreen color shift exploit", 0);
            }
            catch { }
        }

        public static void RefreshAllNameplatesThrottled()
     {
    float now = Time.unscaledTime;
    float interval = ExpertManagerPlugin.OptimizeNetworkTraffic ? 0.8f : 0.4f;
    if (now - lastRefreshAll < interval) return;
    lastRefreshAll = now;
    RefreshAllNameplates();
     }


        public static void RefreshAllNameplates()
        {
            try {
                if (global::PlayerControl.AllPlayerControls == null) return;
                var currentList = global::PlayerControl.AllPlayerControls;
                for (int i = 0; i < currentList.Count; i++)
                {
                    var player = currentList[i];
                    if (player != null) ApplyDynamicVisuals(player);
                }
            } catch { }
        }

        // A live round = a ship is loaded, the lobby is gone and nobody called a meeting
        private static bool IsActiveRound()
        {
            return global::ShipStatus.Instance != null && global::MeetingHud.Instance == null && global::LobbyBehaviour.Instance == null;
        }

        // "[Role] T:3/10" / "[Role] K:2" line. Rebuilt from the live data on every refresh, so it can't stack.
        // ALIVE: only for yourself (and your fellow impostors). DEAD: for everybody (the ghost view). Local display only, nothing is sent.
        private static string BuildRoleLabel(global::PlayerControl player)
        {
            try
            {
                var local = global::PlayerControl.LocalPlayer;
                if (local == null || local.Data == null || player.Data == null || player.Data.Role == null) return "";

                FACTacticalConfig.Ensure();
                bool isMe = player.AmOwner;
                bool impostorPartner = !isMe && local.Data.Role != null && local.Data.Role.IsImpostor && player.Data.Role.IsImpostor;
                bool ghostView = local.Data.IsDead && FACTacticalConfig.On(FACTacticalConfig.GhostSeesEveryone);
                if (!isMe && !impostorPartner && !ghostView) return "";

                RoleTypes role = FACMatchStats.RoleToShow(player); // a dead player's own role reads as a ghost role: use the last alive one
                string label = $"<color={RoleHelper.GetRoleColorCode(role)}><b>[{RoleHelper.GetRoleName(role)}]</b></color>";
                string counter = FACTacticalConfig.On(FACTacticalConfig.ShowCounters) ? FACMatchStats.BuildCounter(player, role) : string.Empty;
                return counter.Length > 0 ? label + " " + counter + "\n" : label + "\n";
            }
            catch { return ""; }
        }

        private static void ApplyDynamicVisuals(global::PlayerControl playerControl)
        {
            if (playerControl == null || playerControl.Data == null || playerControl.cosmetics == null || playerControl.cosmetics.nameText == null) return;
            FACCosmeticParticleGuard.SweepPlayerParticles(playerControl);

            // remember every player's last ALIVE role (the ghost view needs it after they die)
            if (global::ShipStatus.Instance != null) FACMatchStats.Observe(playerControl);

            try {
         bool inActiveRound = IsActiveRound();
                var cosmetics = playerControl.cosmetics;
                var localPlayer = global::PlayerControl.LocalPlayer;
                string colorBlindLine = "";

                // Check if Colorblind Mode is enabled by inspecting the vanilla object BEFORE we hide it
                bool isColorBlindEnabled = false;
                if (cosmetics.colorBlindText != null && cosmetics.colorBlindText.gameObject.activeSelf)
                {
                    isColorBlindEnabled = true;
                }
                else if (localPlayer != null && localPlayer.cosmetics != null)
                {
                    isColorBlindEnabled = localPlayer.cosmetics.showColorBlindText || 
                                          (localPlayer.cosmetics.colorBlindText != null && localPlayer.cosmetics.colorBlindText.enabled);
                }

                if (cosmetics.colorBlindText != null)
                {
                    if (inActiveRound)
                    {
                        // Gameplay: Restore the vanilla colorblind object
                        if (cosmetics.colorBlindText.gameObject.activeSelf != isColorBlindEnabled)
                        {
                            cosmetics.colorBlindText.gameObject.SetActive(isColorBlindEnabled);
                        }
                    }
                    else
                    {
                        // Lobby / Meetings: Hide the vanilla object so it doesn't overlap
                        if (cosmetics.colorBlindText.gameObject.activeSelf)
                        {
                            cosmetics.colorBlindText.gameObject.SetActive(false);
                        }

                        if (isColorBlindEnabled)
                        {
                            // cosmetics.ColorId is a verified property on CosmeticsLayer in your 2026.12.1 dump
                            string colorStr = global::Palette.GetColorName(cosmetics.ColorId);
                            if (!string.IsNullOrWhiteSpace(colorStr))
                            {
                                colorBlindLine = $"\n<size={PlatformLineSizePercent}%><color=#FFFFFF>{colorStr}</color></size>";
                            }
                        }
                    }
                }
                string originalName = !string.IsNullOrWhiteSpace(playerControl.Data.PlayerName) ? playerControl.Data.PlayerName : playerControl.name;
                string displayText;

                if (IsActiveRound())
                {
                    // Live round: NO ids / levels / platforms / friend codes above anyone. Only your own role label.
                    displayText = BuildRoleLabel(playerControl) + originalName;
                }
                else
                {
                    // Lobby and meetings: full info
                    int playerId = (int)playerControl.PlayerId;
                    uint level = (uint)GetPlayerLevel(playerControl) + 1;
                    string modTag = DetectModTag(playerControl, originalName);
                    string friendCode = playerControl.Data.FriendCode ?? "No-Code";
                    
                   var clientData = FACPlayerLookup.FindClient(playerControl);
                   string rawPlatformName = (clientData != null && clientData.PlatformData != null) ? clientData.PlatformData.Platform.ToString() : "PC";
                    string platformTag = BuildPlatformTag(clientData, rawPlatformName, friendCode);

                    string staffTag = FACAdminTagsMatrix.GetLocalStaffTag(playerControl); // [Admin] / [VIP] from the local lists, drawn locally (no RPC)

                    displayText =
                        $"<size={IdLineSizePercent}%><color=#8A2BE2>ID: {playerId} | Lvl.{level}</color></size>\n" +
                        $"<size={PlatformLineSizePercent}%><b>{platformTag} <color=#3D9EFF>{friendCode}</color></b></size>\n" +                                                  
                        $"{staffTag}{modTag}{originalName}\n";
                       
                }

                // Only touch the text when it really changed (re-meshing TMP text every frame costs FPS)
                if (playerControl.cosmetics.nameText.text != displayText) playerControl.cosmetics.nameText.text = displayText;
            } catch  (Exception ex) {
            System.Console.WriteLine($"[THE FAC Nameplate Error]: {ex.Message}");
           }
        }

        private static string BuildPlatformTag(global::InnerNet.ClientData clientData, string rawPlatformName, string friendCode)
        {
            bool isStarlightClient = rawPlatformName.ToLowerInvariant().Contains("112");
            if (isStarlightClient) return "<color=#FBFF3D>Starlight</color>";

            switch (clientData?.PlatformData?.Platform)
            {
                case Platforms.StandaloneSteamPC: return "<color=#4391CD>Steam</color>";
                case Platforms.StandaloneEpicPC: return "<color=#905CDA>Epic</color>";
                case Platforms.StandaloneMac: return "<color=#afafaa>MacOS</color>";
                case Platforms.StandaloneItch: return "<color=#E35F5F>ItchIO</color>";
                case Platforms.Xbox: return "<color=#07ff00>Xbox</color>"; 
                case Platforms.StandaloneWin10: return "<color=#0078d4>MS Store</color>";
                case Platforms.Android: return "<color=#1EA21A>Android</color>";
                case Platforms.Switch: return "<color=#FF0000>Nintendo</color><color=#4391CD>Switch</color>";
                case Platforms.Playstation: return "<color=#0014b4>PlayStation</color>";
                case Platforms.IPhone: return "<color=#E35F5F>IOS</color>";
                default: return $"<color=#A9A9A9>[{rawPlatformName.Replace("Standalone", "")}]</color>";
            }
        }

        private static string DetectModTag(global::PlayerControl player, string originalName)
        {
            try {
                if (player == null || player.Data == null) return "";
                // What the RPC radar saw on the wire comes first (host only): a flagged cheat menu, then a recognised mod (BetterAmongUs, EHR, CrewLink ...),
                // then an unidentified custom channel. A name / friend code marker below only works when the player typed one.
                string radarTag = TheFACRpcRadar.GetNameplateTag(player.PlayerId);
                if (radarTag.Length > 0) return radarTag;

                string haystack = ((originalName ?? "") + " " + (player.Data.FriendCode ?? "") + " " + (player.name ?? "")).ToLowerInvariant();

                if (haystack.Contains("finalsuspect")) return "<color=#8A2BE2>[FinalSuspect]</color> ";
                if (haystack.Contains("ehr")) return "<color=#0000FF>[EHR]</color> ";
                if (haystack.Contains("betteramongus")) return "<color=#00FF00>[BetterAmongUs]</color> ";
                if (haystack.Contains("neonmenu") || haystack.Contains("hydramenu") || haystack.Contains("elysium") || haystack.Contains("emm") || haystack.Contains("sickomenu") || haystack.Contains("malummenu"))
                    return "<color=#FF0000>[HACKER]</color> ";
            } catch { }
            return "";
        }

        public static int GetPlayerLevel(global::PlayerControl player)
        {
            try {
                if (player == null || player.Data == null) return 1;
                var dataType = player.Data.GetType();
                string[] propertyNames = { "PlayerLevel", "AccountLevel" };

                foreach (var propertyName in propertyNames)
                {
                    var property = dataType.GetProperty(propertyName);
                    if (property != null)
                    {
                        object value = property.GetValue(player.Data, null);
                        if (value != null)
                        {
                            int level = Convert.ToInt32(value);
                            if (level > 0) return level;
                        }
                    }
                }
            } catch { }
            return 1;
        }
    }

    // ============================================================================
    // CHAT WORD GUARD (host): cheat-menu advertising and the kick-word list (FAC_KickWords.txt)
    //
    // Fixes: KickPlayer was given the 0..15 player SLOT instead of the CLIENT id (a no-op online), and plain substring matching
    // ("eris" inside "cherish"). It now goes through PunishPlayer (immune list, logging) and matches whole words.
    // "crash" / "freeze" no longer trigger an instant BAN: they are normal words in a lobby.
    // ============================================================================
    [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
    public static class ToxicChatHandler
    {
        private static System.DateTime lastMessageTime = System.DateTime.MinValue;

        // letters/digits only -> whole word; anything with symbols (".gg/") -> plain text match
        private static bool ContainsEntry(string message, string entry)
        {
            if (string.IsNullOrWhiteSpace(entry)) return false;

            bool wordLike = true;
            foreach (char c in entry)
            {
                if (!char.IsLetterOrDigit(c)) { wordLike = false; break; }
            }

            if (!wordLike) return message.Contains(entry);
            return System.Text.RegularExpressions.Regex.IsMatch(message, @"(?<![\p{L}\p{N}])" + System.Text.RegularExpressions.Regex.Escape(entry) + @"(?![\p{L}\p{N}])");
        }

        [HarmonyPrefix]
        public static bool Prefix(global::ChatController __instance, [HarmonyArgument(0)] global::PlayerControl sender, [HarmonyArgument(1)] ref string chatText)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || sender == null || sender.AmOwner) return true;
            if (ExpertManagerPlugin.PassiveMode) return true;
            if (string.IsNullOrWhiteSpace(chatText)) return true;
            if (chatText.TrimStart().StartsWith("/", StringComparison.Ordinal)) return true;

            try
            {
                var client = FACPlayerLookup.FindClient(sender);
                if (client == null) return true;

                string friendCode = (sender.Data != null ? sender.Data.FriendCode ?? "" : "").Trim().ToLowerInvariant();
                if (ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, FACPlayerLookup.GetPuid(sender)) || FACAdminProxyEngine.IsVip(sender)) return true; // staff may type anything

                string cleanMessage = chatText.Trim().ToLowerInvariant();
                bool isMeetingActive = global::MeetingHud.Instance != null;
                bool isCooldownOver = (System.DateTime.Now - lastMessageTime).TotalSeconds >= 3.0;

                if (ContainsEntry(cleanMessage, "killnetwork"))
                {
                    
                    ExpertManagerPlugin.PunishPlayer(client, "Chat message advertising a cheat menu (KillNetwork)", 0);
                   //ExpertManagerPlugin.PlayReactorAlarm("cheat");
                    return false;
                }

                if (!ExpertManagerPlugin.EnableWordBlacklist) return true; // cfg "EnableWordBlacklist"

            if (AmongUsPCMod.GameState.IsInGamePlay || AmongUsPCMod.GameState.IsMeeting) return true; // Don't run the wordkicker during gameplay
                foreach (string forbiddenWord in ExpertManagerPlugin.WordBlackList)
                {
                    if (!ContainsEntry(cleanMessage, forbiddenWord)) continue;

                   
                    bool isRevengeAlt = ExpertManagerPlugin.AltAccountActionIsBan && ExpertManagerPlugin.IsRecentBanEscalationActive(client);
                  int punishCategory = (ExpertManagerPlugin.BanOnBlacklistedWord || isRevengeAlt) ? 0 : 1;
             string reason = isRevengeAlt
          ? $"Suspected alt acc harassment after ban: blacklisted word ({forbiddenWord})"
           : $"Chat message containing a blacklisted word ({forbiddenWord})";
              ExpertManagerPlugin.PunishPlayer(client, reason, punishCategory);
                   // ExpertManagerPlugin.PlayReactorAlarm("hack");
                    
                }
            }
            catch { }
            return true;
        }
    }

                // ProtocolFrog moved to TheFACProtocolFrog.cs: the old patch hooked MapConsole.Use (the ADMIN table, not the cameras) and blamed
                // PlayerControl.LocalPlayer, i.e. the host itself, so it could never fire. The host now reads the vanilla UpdateSystem(Security)
                // packet in FACGameDataGuard instead.
                                [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Update))]
                                public static class LoadingScreenTextPatch
                                {
                                    [HarmonyPostfix]
                                    public static void Postfix(global::HudManager __instance)
                                    {
                                    if (__instance == null || AmongUsClient.Instance == null) return;
                                    try {
                                        NameplateInfoPatch.RefreshAllNameplatesThrottled();
#if !ANDROID && !UNITY_ANDROID
                                        if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F3)) 
                                        {
                                            string legendMessage = "<color=#00FFFF>========== Final Anti-Cheat Color Legend ==========\n" +
                                            "<color=#8A2BE2>[FinalSuspect] = Purple mod tag\n" +
                                            "<color=#0000FF>[EHR] = Blue EHR tag\n" +
                                            "<color=#00FF00>[BetterAmongUs] = Green mod tag\n" +
                                            "<color=#FFFF00>[CrewLink] = Yellow voice/chat tag\n" +
                                            "<color=#FFA500>[AUnlocker] = Orange unlocker tag\n" +
                                            "<color=#FF0000>[HACKER] = Red banned cheat menu tag\n" +
                                            "<color=#FF0000>[HostUtility] = Red tag too\n" +
                                            "<color=#00FFFF>===========================================";
                                            ExpertManagerPlugin.SendLocalCommandFeedback(legendMessage);
                                            ExpertManagerPlugin.SendLocalCommandFeedback("This legend is just a really old leftover template that I added. It might be accurate, the 100% accurate one is inside the settings!");
                                            }
                                            
#endif
                                   } catch { }
                          }
              }

    [HarmonyPatch]
    public static class FACCosmeticParticleGuard
    {
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.RawSetHat), new[] { typeof(string), typeof(int) })]
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.RawSetVisor), new[] { typeof(string), typeof(int) })]
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.RawSetSkin), new[] { typeof(string), typeof(int) })]
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.RawSetPet), new[] { typeof(string), typeof(int) })]
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.RawSetOutfit), new[] { typeof(global::NetworkedPlayerInfo.PlayerOutfit), typeof(PlayerOutfitType) })]

        [HarmonyPostfix]
        public static void OnCosmeticChanged(global::PlayerControl __instance)
        {
            if (!ExpertManagerPlugin.DisableCosmeticParticles || __instance == null) return;
            SweepPlayerParticles(__instance);
        }

        internal static void SweepPlayerParticles(global::PlayerControl player)
        {
            if (!ExpertManagerPlugin.DisableCosmeticParticles || player == null) return;
            try
            {
                if (player.cosmetics != null)
                {
                    DisableParticlesIn(player.cosmetics.gameObject);
                    if (player.cosmetics.currentPet != null)
                        DisableParticlesIn(player.cosmetics.currentPet.gameObject);
                }
                var pet = player.GetPet();
                if (pet != null)
                    DisableParticlesIn(pet.gameObject);
            }
            catch { }
        }

        internal static void DisableParticlesIn(GameObject root)
        {
            if (root == null) return;
            var systems = root.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                var ps = systems[i];
                if (ps == null) continue;
                if (ps.isPlaying || ps.emission.enabled)
                {
                    var emission = ps.emission;
                    emission.enabled = false;
                    var renderer = ps.GetComponent<ParticleSystemRenderer>();
                    if (renderer != null) renderer.enabled = false;
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }
        }
    }
}