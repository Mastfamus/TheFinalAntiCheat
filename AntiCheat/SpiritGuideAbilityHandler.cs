#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Hazel;
using InnerNet;
using UnityEngine;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ============================================================================
    //  INFLUENCER/SPIRIT GUIDE PACKET SCANNER(v16.0.0)
    // ============================================================================
    internal sealed class SpiritGuideAbilityHandler : SecureRPCHandler
    {
        // Maps to the native vanilla photo/ghost clue hint RPC call channel
        internal override byte CallId => (byte)global::RpcCalls.SpiritGuideMessage;

        // The Influencer ability's real RPC id has been verified by the UpdateAPI scan logs
        internal override bool IsDormant => false;

        // Tracks timestamps per player to enforce server-side cooldown rules against flood menus
        private static readonly Dictionary<byte, float> LastAbilityExecutionTimestamps = new();

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
           // if (!VerifyCommandAuthority(sender, CallId)) return false;
            if (sender == null || sender.Data == null || AmongUsClient.Instance == null) return true;
            if (sender.AmOwner) return true; // Local host client bypasses checks

            try
            {
                byte senderId = sender.PlayerId;
                bool isDead = sender.Data.IsDead;
                RoleTypes currentRole = sender.Data.Role != null ? sender.Data.Role.Role : RoleTypes.Crewmate;

                //  SHIELD 1: THE TARGET CONDITIONS RULE
                // The interop predates v19.0.0 and has no RoleTypes.SpiritGuide member: RoleHelper resolves the role BY NAME at runtime.
                // Fail OPEN when the role is unknown to this interop, so a lookup gap can never ban a legit Influencer.
                if (!RoleHelper.InfluencerRole.HasValue) return true;

                // Ghost hints / photos are strictly blocked unless the sender is DEAD and IS a SpiritGuide/Influencer (a GA is never one)
                if (!isDead || !RoleHelper.IsInfluencer(currentRole) || GameState.IsLobby || GameState.IsMeeting)
                {
                   return Violation(sender, $"Illegal Ghost Clue Injection (Role/State mismatch: {currentRole})", FACViolationTier.Provable);
               }

               float now = Time.time;
               if (LastAbilityExecutionTimestamps.TryGetValue(senderId, out float lastTime) && now - lastTime < 10.0f)
          {
           return Violation(sender, "Influencer ability cooldown bypass exploit detected!", FACViolationTier.Heuristic);
          }

                // Lock down the verified timestamp to memory
                LastAbilityExecutionTimestamps[senderId] = now;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Influencer Handler Exception]: {ex.Message}");
            }

            return true;
        }

        public static void FlushPlayerFromCooldownCache(byte playerId)
        {
            LastAbilityExecutionTimestamps.Remove(playerId);
        }
    }
}
