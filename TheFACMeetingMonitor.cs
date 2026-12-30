#nullable enable
using System;
using System.Collections.Generic;
using HarmonyLib;
using InnerNet;

namespace AmongUsPCMod
{
    // ============================================================================
    //  MEETING DC MONITOR (v2.0.0)
    //
    //  The old version was a chain of ~45 "if (reason == DisconnectReasons.X)" blocks. Several of them were broken C# (a missing ")" after the condition,
    //  "isconnectReasons.IntentionalLeaving", a "<color#A31818>" tag without "="), and "||" cannot be used to join enum values at all.
    //  Now one table keyed by the NAME of the reason: no operators on the enum, and a member that this interop does not have is simply never matched
    //  (it can't break the build). Same texts as before; the notice shown to the player and the label in the voting screen come from the same row.
    // ============================================================================
    [HarmonyPatch]
    public static class TheFACMeetingMonitor
    {
        private sealed class Row
        {
            public string Notice = "";       // "<name> <notice>" in the HUD notifier
            public string Label = "";        // replaces the name in the voting screen ("" = leave the name alone)
            public string LabelColor = "";   // hex without '#'
        }

        private static Row R(string notice, string label = "", string color = "") => new Row { Notice = notice, Label = label, LabelColor = color };

        private static readonly Dictionary<string, Row> Table = new Dictionary<string, Row>(StringComparer.Ordinal)
        {
            { "Error", R("due to an error.", "DCD due to an error", "C51111") },
            { "ClientTimeout", R("'s client stopped receiving packets from the server and timed out locally!", "DCD due to an error", "C51111") },
            { "ErrorAuthNonceFailure", R("dcd due auth handshake failing while verifying login credentials!", "Auth handshake failure", "C51111") },
            { "InternalPlayerMissing", R("dcd due to an internal backend error where the player's session record disappeared mid-routing!", "DCD due to an error", "C51111") },
            { "ServerError", R("dcd due to a SERVER error!", "DCD due to a server error", "C51111") },
            { "Banned", R("was banned by the FAC or Admin!", "Banned by The FAC", "FF0000") },
            { "Hacking", R("was banned for hacking!", "Cheater", "FF0000") },
            { "InvalidName", R("was banned for having an invalid name!", "Cheater", "FF0000") },
            { "TooManyRequests", R("sent too many packets to the server in a short amount of time! Could be a Distributed Denial-of-Service attack!", "Spammer", "FF0000") },
            { "Sanctions", R("'s account has an active global suspension or ban from Innersloth moderation!", "Banned by Innersloth! Facing sanctions", "FF0000") },
            { "NotAuthorized", R("'s auth failed!", "Cheater", "FF0000") },
            { "InvalidGameOptions", R("has illegal gameoptions!", "Cheater", "FF0000") },
            { "ExitGame", R("left the game intentionally!", "Disconnected", "8A8A8A") },
            { "Destroy", R("'s netowork object(their character) was destroyed or torn down during a scene transition!", "Internal InnerNet object error", "FF0000") },
            { "FocusLost", R("'s game lost focus or was suspended for long enough to drop the heartbeat packet and dc them!", "Disconnected", "8A8A8A") },
            { "FocusLostBackground", R("put among us in the background which suspended network activity and dcd the client!", "Disconnected", "8A8A8A") },
            { "GameFull", R("can't join bc the lobby is full!", "Disconnected", "8A8A8A") },
            { "GameNotFound", R("couldn't find the game they were looking for!", "Disconnected", "8A8A8A") },
            { "GameStarted", R("couldn't join bc the game started.", "Disconnected", "8A8A8A") },
            { "IntentionalLeaving", R("has been timed out by the matchmaking servers!", "Matchmaking timeout", "A31818") },
            { "InternalConnectionToken", R("has expired Auth!", "Auth Expired", "FCD81C") },
            { "DuplicateConnectionDetected", R("has a duplicate login detected!", "Duplicate login Error", "1C32FC") },
            { "NewConnection", R("dcd due to duplicate login request!", "Duplicate login Error", "1C32FC") },
            { "Unknown", R("was dcd but the server could not identify the cause (unknown error)!", "Unknown Error", "8A8A8A") },
            { "ServerRequest", R("has been dcd from the Innersloth servers! Could be a hacker's manipulations!", "DCD per server's request", "58FC1C") },
            { "ConnectionLimit", R("hit the max connection limit! The server or host rejected the connection because too many connections came from the same IP address!", "Cheater", "FF0000") },
            { "IncorrectGame", R("tried to join an invalid lobby or incompatible protocol!") },
            { "IncorrectVersion", R("dcd due to version missmatch!") },
            { "MismatchedVersion", R("dcd due to having a different version then the host!") },
            { "InternalNonceFailure", R("got their encryption breached! Server dcd them to save the lobby from hacker hijacks!", "Encryption breach", "FF0000") },
            { "Kicked", R("was kicked!", "Kicked by the FAC or Admins" ,"FF0000") },
            { "LobbyInactivity", R("dcd due to the lobby timer expiring.") },
            { "MatchmakerFull", R("was dcd because the matchmaking queue itself hit maximum capacity!") },
            { "MatchmakerInactivity", R("dcd due to not interacting with the matchmaker for a few minutes!") },
            { "NoServersAvailable", R("dcd due to the matchmaking region not having any open game instances available to host a new room!") },
            { "PlatformFailedToGetUserBlock", R("'s platform failed to send the user's Blocked Players list! The game throws this error as a safety precaution.") },
            { "PlatformLock", R("'s account platform has been restricted or the user's multiplayer capabilities have been temporarily suspended.") },
            { "PlatformParentalControlsBlock", R("has parental controls on the device or account blocking multiplayer access!") },
            { "PlatformUserBlock", R("dcd due to having blocked someone at the platform level in the lobby.") },
            { "QuickchatLock", R("has QuickChat ONLY (no free chat) which means they can't join.") },
            { "QuickmatchDisabled", R("has got the automated Quick Match matchmaking system turned off. This usually happens if the game detects an unresolved regional network restriction, or if the account is facing a temporary matchmaking timeout.") },
            { "SelfPlatformLock", R("'s own console/platform settings restrict multiplayer feature.") },
            { "ServerFull", R("tried to join but the PHYSICAL server has reached maximum capacity!", "Server overload", "8A8A8A") },
            { "ServerNotFound", R("could not resolve or reach to the server destination!", "Server routing error", "8A8A8A") },
            { "TooManyGame", R("dcd due to the matchmaking system hitting it's cap on active lobbies for that node or user.") },
        };

        private static Row Lookup(DisconnectReasons reason)
        {
            string key;
            try { key = reason.ToString(); }
            catch { key = "Unknown"; }

            return Table.TryGetValue(key, out Row? row) && row != null ? row : R("left the game.");
        }

        [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnPlayerLeft))]
        [HarmonyPostfix]
        public static void OnPlayerLeft_Postfix(global::AmongUsClient __instance, global::InnerNet.ClientData data, global::DisconnectReasons reason)
        {
            if (data == null || data.Character == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.InOnlineScene) return;

            try
            {
                string pName = data.Character.Data != null ? data.Character.Data.PlayerName : "?";
                Row row = Lookup(reason);

                if (global::HudManager.Instance != null && global::HudManager.Instance.Notifier != null)
                {
                    // local HUD line: rich text is fine here, nothing goes over the network
                    global::HudManager.Instance.Notifier.AddDisconnectMessage($"<color=#1B8FE3>{pName} {row.Notice}</color>");
                   
                }
                
                if (row.Label.Length == 0) return;

                var meeting = global::MeetingHud.Instance;
                if (meeting == null || meeting.playerStates == null) return;

                for (int i = 0; i < meeting.playerStates.Length; i++)
                {
                    var state = meeting.playerStates[i];
                    if (state == null || state.PlayerId != data.Character.PlayerId) continue;

                    state.NameText.SetText($"<color=#{row.LabelColor}>{row.Label}</color>");
                    break;
                }
            }
            catch { }
        }
    }
}