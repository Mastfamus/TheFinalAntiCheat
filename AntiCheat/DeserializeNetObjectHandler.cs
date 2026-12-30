#nullable enable
using System;
using Hazel;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class DeserializeNetObjectHandler : SecureRPCHandler
    {
        internal override byte GameDataTag => (byte)1;

        private const float MeetingGraceSeconds = 3.5f;
        private static float meetingFirstSeenAt = -1f;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return true;

            try
            {
                if (MeetingHud.Instance == null)
                {
                    meetingFirstSeenAt = -1f;
                    return true;
                }

                // Only flag during active discussion/voting (not during intro cutscene or meeting close transition)
                var state = MeetingHud.Instance.state;
                if (state != MeetingHud.MeetingStates.Discussion &&
                    state != MeetingHud.MeetingStates.NotVoted &&
                    state != MeetingHud.MeetingStates.Voted)
                {
                    return true;
                }

                if (meetingFirstSeenAt < 0f) meetingFirstSeenAt = Time.time;
                if (Time.time - meetingFirstSeenAt < MeetingGraceSeconds) return true;
                if (!ExpertManagerPlugin.IsInActiveGameplayRound) return true;

                uint netId = reader.ReadPackedUInt32();

                var targetPlayer = FACPlayerLookup.FindPlayerByTransformNetId(netId);
                if (targetPlayer == null || targetPlayer.AmOwner || targetPlayer.Data == null) return true;

                // Use Violation (Heuristic) instead of forceban: true so UDP lag spikes never permaban innocent players,
                // while still dropping the movement packet (return false).
                Violation(targetPlayer, "Attempting to move during open voting scene", FACViolationTier.Heuristic);
                return false;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Deserialize]: {ex.Message}");
            }

            return true;
        }
    }
}
