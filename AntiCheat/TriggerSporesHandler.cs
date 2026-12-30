#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // TriggerSpores (RPC 53) = Broadcast when a Fungle spore mushroom pops
    internal sealed class TriggerSporesHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.TriggerSpores;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (!GameState.FungleIsActive)
                return Violation(player, "TriggerSpores RPC sent on a map other than The Fungle", FACViolationTier.Provable);

            if (GameState.IsMeeting || GameState.IsLobby || GameState.IsInIntro || GameState.IsExilling)
                return Violation(player, "TriggerSpores RPC sent outside active gameplay", FACViolationTier.Provable);

            if (player.Data == null || player.Data.IsDead)
                return Violation(player, "Dead player triggered a fungal spore", FACViolationTier.Provable);

            if (!Settled()) return true;

            if (player.inVent)
                return Violation(player, "Player triggered a fungal spore while inside a vent", FACViolationTier.Heuristic);

            return true;
        }
    }
}
