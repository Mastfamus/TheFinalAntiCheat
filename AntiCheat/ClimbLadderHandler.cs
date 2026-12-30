#nullable enable
using System;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class ClimbLadderHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.ClimbLadder;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (!GameState.AirshipIsActive && !GameState.FungleIsActive)
                    return Violation(player, "ClimbLadder sent on a map with no ladders", FACViolationTier.Provable);

                if (player.Data.IsDead)
                    return Violation(player, "Dead player attempted to climb a ladder", FACViolationTier.Provable);

                if (GameState.IsMeeting || GameState.IsLobby)
                    return Violation(player, "ClimbLadder sent during a meeting or lobby", FACViolationTier.Heuristic);

                MarkTransitionState(player.PlayerId);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Ladder Check]: {ex.Message}");
            }
            return true;
        }
    }
}
