#nullable enable
using AmongUs.GameOptions;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class StartAppearHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.StartAppear;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsLobby || GameState.IsInIntro)
                return Violation(player, "StartAppear RPC sent in lobby or intro", FACViolationTier.Provable);

            var role = player.Data?.Role;
            if (role == null || role.Role != RoleTypes.Phantom || !role.IsImpostor || player.Data!.IsDead)
                return Violation(player, "StartAppear RPC from a player who is not a living Phantom", FACViolationTier.Provable);

            return true;
        }
    }
}
