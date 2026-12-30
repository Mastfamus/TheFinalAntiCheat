using System;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace AmongUsPCMod
{
    [HarmonyPatch]
    public static class TheFACInGameUI
    {
        private static GameObject roleDescBtnObj = null;
        private static GameObject adminPanelBtnObj = null;

        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Start))]
        [HarmonyPostfix]
        public static void HudManager_Start_Postfix(global::HudManager __instance)
        {
            if (__instance == null || __instance.UseButton == null) return;

            try
            {
                System.Console.WriteLine("[The FAC UI]: Instantiating in-game utility button nodes next to action canvas...");
                GameObject baseTemplate = __instance.UseButton.gameObject;

                // БУТОН 1: [ ROLE ]
                roleDescBtnObj = UnityEngine.Object.Instantiate(baseTemplate, __instance.transform, false);
                roleDescBtnObj.name = "TheFAC_RoleDescriptionButton";
                roleDescBtnObj.transform.localPosition = new Vector3(5.2f, 1.2f, -1f);
                roleDescBtnObj.transform.localScale = new Vector3(0.45f, 0.45f, 1f);

                var roleSprite = roleDescBtnObj.GetComponent<SpriteRenderer>();
                if (roleSprite != null) roleSprite.color = new Color(0.54f, 0.17f, 0.89f, 1f);

                var roleText = roleDescBtnObj.GetComponentInChildren<TextMeshPro>();
                if (roleText != null) roleText.SetText("<color=#FFFFFF><b>ROLE</b></color>");

                var rolePassive = roleDescBtnObj.GetComponent<PassiveButton>();
                if (rolePassive != null)
                {
                    FACIl2Cpp.SetClick(rolePassive, () =>
                    {
                        string rDesc = BuildLocalRoleDescription();
                        AmongUsPCMod.ExpertManagerPlugin.SendLocalCommandFeedback(rDesc);
                    });
                }
 
                // БУТОН 2: [ PANEL ]
                adminPanelBtnObj = UnityEngine.Object.Instantiate(baseTemplate, __instance.transform, false);
                adminPanelBtnObj.name = "TheFAC_AdminPanelButton";
                adminPanelBtnObj.transform.localPosition = new Vector3(5.2f, 0.5f, -1f);
                adminPanelBtnObj.transform.localScale = new Vector3(0.45f, 0.45f, 1f);

                var panelSprite = adminPanelBtnObj.GetComponent<SpriteRenderer>();
                if (panelSprite != null) panelSprite.color = new Color(0.35f, 0.35f, 0.35f, 1f);

                var panelText = adminPanelBtnObj.GetComponentInChildren<TextMeshPro>();
                if (panelText != null) panelText.SetText("<color=#FFFFFF><b>PANEL</b></color>");

                var panelPassive = adminPanelBtnObj.GetComponent<PassiveButton>();
                if (panelPassive != null)
                {
                    // The IMGUI panel can't be drawn (no custom MonoBehaviour), so the PANEL button prints the live feature report instead.
                    FACIl2Cpp.SetClick(panelPassive, () =>
                    {
                        AmongUsPCMod.ExpertManagerPlugin.showMenu = !AmongUsPCMod.ExpertManagerPlugin.showMenu;
                        AmongUsPCMod.FACFeatureReport.ShowLocal();
                    });
                }

                roleDescBtnObj.SetActive(true);
                adminPanelBtnObj.SetActive(true);
            }
            catch { }
        }
          private static string BuildLocalRoleDescription()
        {
            try
            {
                var local = PlayerControl.LocalPlayer;
                var info = local != null ? local.Data : null;
                if (info == null)
                    return "[The FAC]: Role information is not available yet.";

                var roleBehaviour = info.Role;
                if (roleBehaviour != null)
                {
                    string roleTitle = !string.IsNullOrWhiteSpace(roleBehaviour.NiceName)
                        ? roleBehaviour.NiceName
                        : RoleHelper.GetRoleName(roleBehaviour.Role);

                    string hexColor = RoleHelper.GetRoleColorCode(roleBehaviour.Role);

                    // How To Play uses BlurbLong (with BlurbMed / Blurb as fallbacks)
                    string blurb = roleBehaviour.BlurbLong;
                    if (string.IsNullOrWhiteSpace(blurb)) blurb = roleBehaviour.BlurbMed;
                    if (string.IsNullOrWhiteSpace(blurb)) blurb = roleBehaviour.Blurb;
                   if (string.IsNullOrWhiteSpace(blurb)) blurb = roleBehaviour.Role.GetRoleInfoForVanilla(true);

                    if (!string.IsNullOrWhiteSpace(blurb))
                        return $"[The FAC] <color={hexColor}><b>{roleTitle}</b></color>: {blurb.Trim()}";
                }

                // Fallback if RoleBehaviour is not yet assigned (e.g., in lobby)
                var roleType = info.RoleType;
                string fallbackName = RoleHelper.GetRoleName(roleType);
                string fallbackColor = RoleHelper.GetRoleColorCode(roleType);
                string fallbackBlurb = roleType.GetRoleInfoForVanilla(true);

                if (!string.IsNullOrWhiteSpace(fallbackBlurb))
                    return $"[The FAC] <color={fallbackColor}><b>{fallbackName}</b></color>: {fallbackBlurb.Trim()}";

                return $"[The FAC]: You are currently in the lobby (<color={fallbackColor}><b>{fallbackName}</b></color>). Start a match to view your role's How To Play description.";
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[The FAC UI]: Failed to read role description: {ex.Message}");
                return "[The FAC]: Could not read your current role description.";
            }
        }
       
        // ---------------------------------------------------------------------------------------------------------
        //  CHAT OBJECT KEEP-ALIVE
        //  The old code re-activated the chat inside a postfix on ChatController.Update. Unity never calls Update on an INACTIVE object, so that
        //  line could only ever run while the chat was already active: it could never switch a hidden chat back on. HudManager.Update always runs,
        //  so the check lives there. It leaves the game's own hiding alone during cutscenes (intro, exile) and while a task minigame is open.
        // ---------------------------------------------------------------------------------------------------------
        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Update))]
        [HarmonyPostfix]
        public static void HudManager_Update_ChatKeepAlive(global::HudManager __instance)
        {
            try
            {
                if (__instance == null || __instance.Chat == null) return;

                var chatObject = __instance.Chat.gameObject;
                if (chatObject == null || chatObject.activeSelf) return;

                FACTacticalConfig.Ensure();
                if (!FACTacticalConfig.On(FACTacticalConfig.KeepChatOpenInRound)) return;

                if (PlayerControl.LocalPlayer == null || !(GameState.IsOnlineGame || GameState.IsLocalGame)) return;
                if (global::LobbyBehaviour.Instance == null && global::ShipStatus.Instance == null) return; // only inside a lobby / match
                if (global::IntroCutscene.Instance != null || global::ExileController.Instance != null) return;
                if (global::Minigame.Instance != null) return;

                chatObject.SetActive(true);
            }
            catch { }
        }

        /// <summary>True when the local player is ALIVE in a live round (no meeting): the one state where a plain chat message is not vanilla behaviour.</summary>
        internal static bool IsLiveRoundAliveLocal()
        {
            try
            {
                var local = PlayerControl.LocalPlayer;
                if (local == null || local.Data == null || local.Data.IsDead) return false;
                return global::ShipStatus.Instance != null && global::MeetingHud.Instance == null && global::LobbyBehaviour.Instance == null && !GameState.IsFreePlay;
            }
            catch { return false; }
        }

        // (Removed: ChatController_Update_Postfix. It re-wrote every chat bubble on every frame of a round and wrapped the text in ANOTHER
        //  <color> tag each time, so the text grew without limit, and it duplicated FACChatEnforcer (TheFACInGameCencorer.cs), which is the one
        //  in-round chat mask now.)
    }
}