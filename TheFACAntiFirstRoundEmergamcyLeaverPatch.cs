#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC EMERGENCY LEAVER GUARD (v1.0.0): first-round emergency meeting + leaving on purpose = ban
    //
    //  The rule (host only, not in PassiveMode, cfg "1. Core Anti-Cheat Shield": BanFirstRoundEmergencyLeavers / EmergencyCallWindowSeconds /
    //  EmergencyLeaveWindowSeconds):
    //    * a player presses the EMERGENCY BUTTON in the FIRST meeting of a match, within EmergencyCallWindowSeconds (20 s) of the moment the round became
    //      playable (the role-reveal intro ended), AND
    //    * that same player leaves with DisconnectReasons.IntentionalLeaving (the Leave button) within EmergencyLeaveWindowSeconds (180 s) of calling it.
    //  A kick, a ban, a timeout or a crash is never "ragequitting", so only "Disconectreasons.ExitGame" counts. Body reports do not count: only the button.
    //
    //  The player has already gone when the leave arrives, so "ban" means: the friend code goes into BanPlayers.txt (ExpertManagerPlugin.
    //  AppendBanEntryToOurList, which the lobby radar enforces on every future join). A guest has no friend code: the PUID is blocked for this session only
    //  (raw PUIDs are never written to disk). Staff / global operators are never banned (IsProtectedFromPunishment).
    //
    //  Hooks (all vanilla methods, nothing is sent):
    //    PlayerControl.ReportDeadBody     host: who pressed the button (target == null) and when
    //    MeetingHud.Start                 confirms that the meeting really opened (a refused button press never opens one) and counts the meetings
    //    IntroCutscene.OnDestroy          the round is playable from here
    //    MeetingHud.Close                 time since the last meeting ended (FACRoundClock, used by the mid-round chat rule)
    //    ExpertManagerPlugin.AntiFirstRoundEmergencyLeaverPatch (OnPlayerLeft prefix) calls OnPlayerLeaving
    // ============================================================================
    [HarmonyPatch]
    internal static class FACEmergencyLeaverGuard
    {
        private const float PendingConfirmSeconds = 10f;   // the meeting must open this soon after the button press
        private const float IntroFallbackSeconds = 10f;    // when the intro hook did not fire: the round is playable this long after the ship began

        private static readonly Dictionary<int, float> callers = new Dictionary<int, float>(); // client id -> when the first-round emergency meeting was called
        private static float shipBeganAt = -1f;
        private static float playableSince = -1f;
        private static int meetingsThisMatch;
        private static int pendingClientId = -1;
        private static float pendingAt = -100f;
        private static float meetingEndedAt = -1000f;

        private static bool RuleActive
        {
            get
            {
                var client = AmongUsClient.Instance;
                return client != null && client.AmHost && !ExpertManagerPlugin.PassiveMode && ExpertManagerPlugin.BanFirstRoundEmergencyLeavers;
            }
        }
       internal static bool IsFirstRound => meetingsThisMatch == 0;
        private static void ResetMatch()
        {
            callers.Clear();
            meetingsThisMatch = 0;
            pendingClientId = -1;
            pendingAt = -100f;
            playableSince = -1f;
            meetingEndedAt = -1000f;
        }

        /// <summary>Seconds since the last meeting closed (a large number when none has). Chat that arrives right after a meeting is latency, not cheating.</summary>
        internal static float SecondsSinceMeetingEnded()
        {
            return Time.realtimeSinceStartup - meetingEndedAt;
        }

        private static float RoundPlayableAt()
        {
            if (playableSince >= 0f) return playableSince;
            return shipBeganAt >= 0f ? shipBeganAt + IntroFallbackSeconds : -1f;
        }

        // ------------------------------------------------------------------ hooks
        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void OnShipBegin()
        {
            ResetMatch();
            shipBeganAt = Time.realtimeSinceStartup;
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart()
        {
            ResetMatch();
            shipBeganAt = -1f;
        }

        [HarmonyPatch(typeof(global::IntroCutscene), nameof(global::IntroCutscene.OnDestroy))]
        [HarmonyPostfix]
        public static void OnIntroOver()
        {
            playableSince = Time.realtimeSinceStartup;
        }

        // Runs on the host for a remote player's request. The method is looked up by NAME: if a game update renames it only this guard goes quiet
        // (it then never records anybody, so it can never ban anybody); /apiscan lists it as MISSING.
        [HarmonyPatch(typeof(global::PlayerControl), "ReportDeadBody")]
        [HarmonyPrefix]
        public static void ReportDeadBody_Prefix(global::PlayerControl __instance, [HarmonyArgument(0)] global::NetworkedPlayerInfo target)
        {
            try
            {
                if (!RuleActive || __instance == null || __instance.AmOwner) return;
                if (target != null) return;              // a body report: only the emergency BUTTON counts
                if (meetingsThisMatch != 0) return;      // not the first meeting of this match

                float playable = RoundPlayableAt();
                if (playable < 0f) return;

                float now = Time.realtimeSinceStartup;
                if (now - playable > ExpertManagerPlugin.EmergencyCallWindowSeconds) return;

                pendingClientId = __instance.OwnerId;
                pendingAt = now;
            }
            catch { }
        }

        [HarmonyPatch(typeof(global::MeetingHud), nameof(global::MeetingHud.Start))]
        [HarmonyPostfix]
        public static void OnMeetingStart()
        {
            try
            {
                meetingsThisMatch++;

                int caller = pendingClientId;
                float pressedAt = pendingAt;
                pendingClientId = -1;

                if (meetingsThisMatch != 1 || caller < 0) return;

                float now = Time.realtimeSinceStartup;
                if (now - pressedAt > PendingConfirmSeconds) return;

                callers[caller] = now;
                float playable = RoundPlayableAt();
                System.Console.WriteLine($"[FAC EmergencyLeaver]: client {caller} pressed the emergency button {(playable >= 0f ? (pressedAt - playable).ToString("0") : "?")} s into the first round. A Leave within {ExpertManagerPlugin.EmergencyLeaveWindowSeconds:0} s is banned.");
                ExpertManagerPlugin.SendLocalCommandFeedback($"[FAC EmergencyLeaver]: client {caller} pressed the emergency button {(playable >= 0f ? (pressedAt - playable).ToString("0") : "?")} s into the first round. A Leave within {ExpertManagerPlugin.EmergencyLeaveWindowSeconds:0} s is banned.");
            }
            catch { }
        }

        [HarmonyPatch(typeof(global::MeetingHud), nameof(global::MeetingHud.Close))]
        [HarmonyPostfix]
        public static void OnMeetingClosed()
        {
            meetingEndedAt = Time.realtimeSinceStartup;
        }
        
        // ------------------------------------------------------------------ the verdict (called from the OnPlayerLeft prefix, host only)
        internal static void OnPlayerLeaving(ClientData data, DisconnectReasons reason)
        {
            try
            {
                if (data == null || callers.Count == 0 || !RuleActive) return;
                if (!callers.TryGetValue(data.Id, out float calledAt)) return;
                callers.Remove(data.Id);

                // only a leave the player chose themselves (the Leave button)
                if (reason != DisconnectReasons.ExitGame ) return;

                var client = AmongUsClient.Instance;
                if (client == null || data.Id == client.ClientId) return;
                if (client.GameState != InnerNetClient.GameStates.Started) return;

                float afterCall = Time.realtimeSinceStartup - calledAt;
                if (afterCall > ExpertManagerPlugin.EmergencyLeaveWindowSeconds) return;

                string name = (data.Character?.Data?.PlayerName ?? data.PlayerName ?? "?").RemoveHtmlTags().Trim();
        if (name.Length == 0) name = "?";
        string friendCode = (data.Character?.Data?.FriendCode ?? data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();

        string puid = FACPlayerLookup.GetPuid(data.Character);
        if (string.IsNullOrEmpty(puid))
            puid = (Convert.ToString(data.ProductUserId) ?? string.Empty).Trim().ToLowerInvariant();

        if (ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, puid))
        {
            System.Console.WriteLine($"[FAC EmergencyLeaver]: '{name}' qualifies but is on the immune list / a global operator: not banned.");
            return;
        }

        if (friendCode.Length > 0 || puid.Length >= 16)
        {
            ExpertManagerPlugin.AppendBanEntryToOurList(friendCode, puid, name);
        }

        string summary = $"first-round emergency meeting, then an intentional leave {afterCall:0} s later";
        System.Console.WriteLine($"[FAC EmergencyLeaver]: BANNED '{name}' ({(friendCode.Length > 0 ? friendCode : "guest, PUID vault ban")}): {summary}.");
        ExpertManagerPlugin.AppendRuntimeLog($"[EmergencyLeaverBan] Name='{name}' FriendCode='{friendCode}' PUID='{puid}' {summary}");

        if (data.Character != null && data.Character.Data != null)
            FACNotificationsManager.NotifyCheat(data.Character, "Emergency meeting in the first round and then left on purpose (banned)", forceban: false);

        ExpertManagerPlugin.SendSteamChatMessage($"FAC: {name} was banned for calling an emergency meeting in the first round and then leaving.");
    }
    catch (Exception ex)
    {
        System.Console.WriteLine("[FAC EmergencyLeaver]: verdict failed: " + ex.Message);
    }
  }
 }
}