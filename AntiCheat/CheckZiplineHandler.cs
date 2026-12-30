#nullable enable
using System;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // CheckZipline (RPC 51) = Client -> Host zipline request on The Fungle
    internal sealed class CheckZiplineHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckZipline;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (!GameState.FungleIsActive)
                    return Violation(player, "CheckZipline sent on a map other than The Fungle", FACViolationTier.Provable);

                if (player.Data.IsDead)
                    return Violation(player, "Dead player attempted to use the zipline", FACViolationTier.Provable);

                if (GameState.IsMeeting || GameState.IsLobby)
                    return Violation(player, "CheckZipline sent during a meeting or lobby", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Zipline Check]: {ex.Message}");
            }
            return true;
        }
    }
}
