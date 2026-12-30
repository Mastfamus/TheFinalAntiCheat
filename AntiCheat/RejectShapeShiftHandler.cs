#nullable enable
using AmongUs.GameOptions;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class RejectShapeshiftHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.RejectShapeshift;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            var role = player.Data?.Role;
            if (role == null || role.Role != RoleTypes.Shapeshifter || !role.IsImpostor || player.Data!.IsDead)
                return Violation(player, "RejectShapeshift RPC from a player who is not a living Shapeshifter", FACViolationTier.Provable);

            return true;
        }
    }
}
