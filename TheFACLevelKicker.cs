using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
// ============================================================================
    // THE FAC LEVEL SHIELD (v20.0.0): IDENTITY-KEYED, NO MORE BANS FOR "LEVEL CHANGED"
    //
    // Why the old version banned honest players ("level changed from 68 to 438"):
    //   * it remembered the first level it saw per player SLOT (PlayerControl.PlayerId, 0..15). Slots are reused: when somebody leaves and
    //     somebody else takes the slot (or a slot is re-used after a match) the new account "changed its level" and was BANNED. The cache was only
    //     cleared when OnPlayerLeft still had a Character, which is not always the case.
    //   * a level that goes up after a match (XP) is also a legitimate "change".
    //
    // What it does now (host only, not in PassiveMode, throttled to 2 reads per second per player):
    //   * every cached state belongs to ONE identity = (client id, friend code). If either differs the state is thrown away and rebuilt,
    //     with a fresh join grace period. Everything is also wiped when a new lobby starts.
    //   * IMPOSSIBLE level (above MaxPlausibleLevel for 5 s in a row)  -> BAN.   A real account can't have that, and a stable read for 5 s means
    //     it is not a half-synced value.
    //   * LOW level (cfg "EnforceStrictLevelCheck", below "KickBelowLevelThreshold") for 5 s, lobby only -> KICK only (never a ban entry).
    //   * a level that merely CHANGES is logged and followed, never punished.
    //   Staff / immune players are skipped by ExpertManagerPlugin.PunishPlayer (the single executor).
    // ============================================================================
 [HarmonyPatch]
    public static class TheFACLevelKicker
    {
        private sealed class LevelState
        {
            public int OwnerId;
            public string FriendCode = "";
            public float FirstSeen;
            public long Level = -1;
            public float LowSince = -1f;
            public float ImpossibleSince = -1f;
        }

        private static readonly Dictionary<byte, LevelState> States = new Dictionary<byte, LevelState>();

        private const float JoinDataGraceSeconds = 2.0f;
        private const float ViolationStabilitySeconds = 3.0f;
        private const float TickIntervalSeconds = 0.5f;
        private const long MaxPlausibleLevel = 10000;

        private static float nextTickAt;
        private static bool loggedNativeReader;

        internal static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextTickAt) return;
            nextTickAt = now + TickIntervalSeconds;

            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || ExpertManagerPlugin.PassiveMode) return;

            var allPlayers = global::PlayerControl.AllPlayerControls;
            if (allPlayers == null || allPlayers.Count == 0) return;

            bool inLobby = GameState.IsLobby || LobbyBehaviour.Instance != null;

            for (int i = 0; i < allPlayers.Count; i++)
            {
                var player = allPlayers[i];
                if (player == null || player.AmOwner || player.Data == null || player.Data.Disconnected) continue;

                EvaluatePlayer(player, inLobby, now);
            }
        }

        private static void EvaluatePlayer(global::PlayerControl player, bool inLobby, float now)
        {
            try
            {
             if (FACAdminProxyEngine.IsVip(player)) return;
                LevelState state = GetState(player, now);
                if (now - state.FirstSeen < JoinDataGraceSeconds) return;

                // Exact same native property read used in ApplyDynamicVisuals (PlayerLevel is 0-indexed -> displayed = PlayerLevel + 1)
                uint rawLevel = player.Data.PlayerLevel;
                if (!loggedNativeReader)
                {
                    loggedNativeReader = true;
                    System.Console.WriteLine("[THE FAC LEVEL SHIELD]: reading the level from NetworkedPlayerInfo.PlayerLevel");
                }

                long level = rawLevel;
                long displayedLevel = level + 1;

                // ---- 1) Impossible level: always (lobby or match) ----
                if (displayedLevel > MaxPlausibleLevel)
                {
                    if (state.ImpossibleSince < 0f)
                    {
                        state.ImpossibleSince = now;
                        return;
                    }
                    if (now - state.ImpossibleSince < ViolationStabilitySeconds) return;

                    Enforce(player, $"Impossible account level ({displayedLevel})", 0);
                    return;
                }
                state.ImpossibleSince = -1f;

                if (!inLobby) return;

                // ---- 2) Level changed: information only ----
                if (state.Level >= 0 && state.Level != displayedLevel)
                {
                    string note = $"level of {FACNotificationsManager.DescribeOffender(player)} changed {state.Level} -> {displayedLevel} (information only, nobody is punished for this)";
                    System.Console.WriteLine("[THE FAC LEVEL SHIELD]: " + note);
                    ExpertManagerPlugin.AppendRuntimeLog("[LevelChange] " + note);
                }
                state.Level = displayedLevel;

                // ---- 3) Low level: kick only ----
                if (ExpertManagerPlugin.EnforceStrictLevelCheck && displayedLevel < ExpertManagerPlugin.KickBelowLevelThreshold)
                {
                    if (state.LowSince < 0f)
                    {
                        state.LowSince = now;
                        return;
                    }
                    if (now - state.LowSince < ViolationStabilitySeconds) return;

                    Enforce(player, $"Level too low ({displayedLevel}, minimum {ExpertManagerPlugin.KickBelowLevelThreshold})", 1);
                    return;
                }
                state.LowSince = -1f;
            }
            catch { }
        }

        private static LevelState GetState(global::PlayerControl player, float now)
        {
            byte slot = player.PlayerId;
            int ownerId = player.OwnerId;
            string friendCode = (player.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();

            if (States.TryGetValue(slot, out LevelState existing))
            {
                bool sameConnection = existing.OwnerId == ownerId;
                bool sameAccount = friendCode.Length == 0 || existing.FriendCode.Length == 0 || existing.FriendCode == friendCode;
                if (sameConnection && sameAccount)
                {
                    if (existing.FriendCode.Length == 0 && friendCode.Length > 0) existing.FriendCode = friendCode;
                    return existing;
                }
            }

            var fresh = new LevelState { OwnerId = ownerId, FriendCode = friendCode, FirstSeen = now };
            States[slot] = fresh;
            return fresh;
        }

        private static void Enforce(global::PlayerControl player, string reason, int category)
        {
            if (player == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

            var clientData = FACPlayerLookup.FindClient(player);
            if (clientData == null) return;

            States.Remove(player.PlayerId);
            System.Console.WriteLine($"[THE FAC LEVEL SHIELD]: {reason} - {FACNotificationsManager.DescribeOffender(player)}");
            ExpertManagerPlugin.PunishPlayer(clientData, $"[THE FAC LEVEL KICKER]: {reason}", category);
        }

        public static void ClearPlayerFromLevelCache(byte playerId)
        {
            States.Remove(playerId);
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart()
        {
            States.Clear();
        }
    }
}