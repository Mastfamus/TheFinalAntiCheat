#nullable enable
using AmongUs.GameOptions;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CheckVanishHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckVanish;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsMeeting || GameState.IsLobby || GameState.IsInIntro || GameState.IsExilling)
                return Violation(player, "Phantom vanish request sent outside active gameplay", FACViolationTier.Provable);

            var role = player.Data?.Role;
            if (role == null || role.Role != RoleTypes.Phantom || !role.IsImpostor || player.Data!.IsDead)
                return Violation(player, "Vanish request from a player who is not a living Phantom", FACViolationTier.Provable);

            if (!Settled()) return true;

            if (player.inVent || player.inMovingPlat || player.onLadder)
                return Violation(player, "Vanish request while in a vent, on a ladder, or on a platform", FACViolationTier.Heuristic);

            return true;
        }
    }
}
