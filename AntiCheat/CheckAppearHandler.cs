#nullable enable
using System;
using AmongUs.GameOptions;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CheckAppearHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckAppear;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsLobby || GameState.IsInIntro)
                return Violation(player, "Phantom appear request sent in lobby or intro", FACViolationTier.Provable);

            var role = player.Data?.Role;
            if (role == null || role.Role != RoleTypes.Phantom || !role.IsImpostor || player.Data!.IsDead)
                return Violation(player, "Appear request from a player who is not a living Phantom", FACViolationTier.Provable);

            if (!Settled()) return true;

            try
            {
                bool shouldAnimate = reader.ReadBoolean();
                if (!shouldAnimate && !IsInTransitionGrace(player))
                    return Violation(player, "Phantom sent un-animated CheckAppear outside transition grace", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Appear Check]: {ex.Message}");
            }

            return true;
        }
    }
}
