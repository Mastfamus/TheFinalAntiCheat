#nullable enable
using System;
using Hazel;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class ExitVentHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.ExitVent;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                var role = player.Data.Role;
                bool mayVent = role != null && (role.CanVent || role.IsImpostor || role.Role == RoleTypes.Engineer);
                if (!mayVent)
                    return Violation(player, "Left a vent without a role that can vent", FACViolationTier.Heuristic);

                MarkTransitionState(player.PlayerId);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Vent Check]: {ex.Message}");
            }
            return true;
        }
    }
}
