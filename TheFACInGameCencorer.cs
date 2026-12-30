#nullable enable
using HarmonyLib;
using UnityEngine;
using TMPro;
using InnerNet;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC IN-GAME CENSORER: LOCAL-ONLY MASKS THE CHAT DURING A LIVE ROUND SO THE MODDED CLIENT CAN'T CHEAT
    // ============================================================================
    [HarmonyPatch]
    public static class FACChatEnforcer
    {
        // Controls the local screen masking state
        public static bool IsLocalStealthChatActive = false;

        // --- ROUND MATCH LIFECYCLE MANAGEMENT ---

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void OnMatchRoundStart()
        {
            // Activated when the game starts
            IsLocalStealthChatActive = true;
            System.Console.WriteLine("[FAC Local Censor]: Match round started. Local stealth layout active.");
         // ExpertManagerPlugin.SendLocalCommandFeedback($"<size=1000%>ㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤ</size>");
        }

        [HarmonyPatch(typeof(global::MeetingHud), nameof(global::MeetingHud.Start))]
        [HarmonyPostfix]
        public static void OnMeetingCalled()
        {
            // Deactivated when a meeting is called
            IsLocalStealthChatActive = false;
            System.Console.WriteLine("[FAC Local Censor]: Meeting open. Hiding filters.");
        }

        [HarmonyPatch(typeof(global::MeetingHud), nameof(global::MeetingHud.Close))]
        [HarmonyPostfix]
        public static void OnMeetingClosed()
        {
            // Activated when the meeting ends (returns back to active gameplay)
            if (AmongUsClient.Instance != null && AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Started)
            {
                IsLocalStealthChatActive = true;
                ExpertManagerPlugin.SendLocalCommandFeedback($"<size=10000%>ㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤㅤ</size>");
                System.Console.WriteLine("[FAC Local Censor]: Meeting closed. Reactivating stealth filters.");
            }
        }

        [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnGameEnd))]
        [HarmonyPostfix]
        public static void OnMatchEnd()
        {
            // Deactivated when the game ends
            IsLocalStealthChatActive = false;
            System.Console.WriteLine("[FAC Local Censor]: Match round completed. Hiding local filters completely.");
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnReturnedToLobby()
        {
            IsLocalStealthChatActive = false;
        }

        // --- LOCAL DISPLAY OBFUSCATION CONTROLLERS ---
        //
        // WHY THE OLD MASK NEVER SHOWED: it was a postfix on ChatBubble.SetRight / SetLeft. ChatController.AddChat calls those BEFORE it calls
        // ChatBubble.SetText, so the stars were written first and the real message was written over them a moment later. The mask now runs
        // after SetText (and after SetCosmetics for the little bean).

        // The player whose line is being added right now (set by the AddChat prefix, so the bubble hooks know whose bubble it is)
        private static global::PlayerControl? currentChatSource;

        [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        public static void TrackChatSource([HarmonyArgument(0)] global::PlayerControl sourcePlayer)
        {
            currentChatSource = sourcePlayer;
        }

        [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
        [HarmonyPostfix]
        public static void ClearChatSource()
        {
            currentChatSource = null;
        }

        [HarmonyPatch(typeof(global::ChatBubble), nameof(global::ChatBubble.SetText))]
        [HarmonyPostfix]
        public static void MaskBubbleText(global::ChatBubble __instance)
        {
            if (!ShouldMask(__instance)) return;

            try
            {
                TMP_Text? textTMP = __instance.TextArea;
                if (textTMP != null && !textTMP.text.StartsWith("/"))
                {
                    int stringLen = Mathf.Clamp(textTMP.text.Length, 5, 15);
                    textTMP.text = new string('*', stringLen);
                    textTMP.color = new Color(0.54f, 0.54f, 0.54f, 1f); // muted grey text
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(global::ChatBubble), nameof(global::ChatBubble.SetCosmetics))]
        [HarmonyPostfix]
        public static void GreyOutBubbleBean(global::ChatBubble __instance)
        {
            if (!ShouldMask(__instance)) return;

            try
            {
                // the mini chat character next to the message becomes a plain grey bean: every sprite of it (body and cosmetics) is tinted grey
                Transform? iconNode = __instance.Player != null ? __instance.Player.transform : null;
                iconNode ??= __instance.transform.Find("PoolablePlayer") ?? __instance.transform.Find("Content/PoolablePlayer");
                if (iconNode == null) return;

                var greyBean = new Color(0.4f, 0.4f, 0.4f, 1f);
                foreach (var sprite in FACIl2Cpp.GetChildren<SpriteRenderer>(iconNode, true))
                {
                    if (sprite != null) sprite.color = greyBean;
                }
            }
            catch { }
        }

        // Only other players' lines during a live round are masked. The host's own alerts / announcements and your own messages stay readable
        // (the old mask also starred out the [FAC RPC DETECT] alerts the host needs to read during a round).
        private static bool ShouldMask(global::ChatBubble? bubble)
        {
            if (bubble == null || !IsLocalStealthChatActive || !ExpertManagerPlugin.EnableStealthRoundChat) return false; // cfg "EnableStealthRoundChat"
            if (ExpertManagerPlugin.IsLocalFeedbackSend || ExpertManagerPlugin.IsAutomatedChatSend) return false;

            var source = currentChatSource;
            return source != null && !source.AmOwner;
        }
    }
}
