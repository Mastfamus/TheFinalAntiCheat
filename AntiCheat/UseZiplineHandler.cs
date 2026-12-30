#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // UseZipline (RPC 52) = Broadcast when a player rides a Fungle zipline
    internal sealed class UseZiplineHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.UseZipline;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (!GameState.FungleIsActive)
                return Violation(player, "UseZipline RPC sent on a map other than The Fungle", FACViolationTier.Provable);

            if (GameState.IsMeeting || GameState.IsLobby || GameState.IsInIntro || GameState.IsExilling)
                return Violation(player, "UseZipline RPC sent outside active gameplay", FACViolationTier.Provable);

            if (player.Data == null || player.Data.IsDead)
                return Violation(player, "Dead player attempted to use a zipline", FACViolationTier.Provable);

            if (!Settled()) return true;

            if (player.inVent)
                return Violation(player, "Player attempted to use a zipline while inside a vent", FACViolationTier.Heuristic);

            return true;
        }
    }
}
