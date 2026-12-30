#nullable enable
using System;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CastVoteHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CastVote;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (!GameState.IsMeeting || MeetingHud.Instance == null)
                    return Violation(player, "Sent CastVote outside of an active meeting", FACViolationTier.Provable);

                if (player.Data.IsDead)
                    return Violation(player, "Dead player attempted to cast a vote", FACViolationTier.Provable);

                byte voterId = reader.ReadByte();
                byte suspectPlayerId = reader.ReadByte();

                if (voterId != player.PlayerId)
                    return Violation(player, $"Spoofed voter ID ({voterId} != {player.PlayerId})", FACViolationTier.Provable);

                // 253 = Skip, 254 = None/Abstain; otherwise must match an existing PlayerId
                bool validSuspect = suspectPlayerId == 253 || suspectPlayerId == 254;
                if (!validSuspect && GameData.Instance != null)
                {
                    foreach (var p in GameData.Instance.AllPlayers)
                    {
                        if (p != null && p.PlayerId == suspectPlayerId)
                        {
                            validSuspect = true;
                            break;
                        }
                    }
                }

                if (!validSuspect)
                    return Violation(player, $"Cast vote for non-existent suspect ID {suspectPlayerId}", FACViolationTier.Provable);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Vote Check]: {ex.Message}");
            }
            return true;
        }
    }
}
