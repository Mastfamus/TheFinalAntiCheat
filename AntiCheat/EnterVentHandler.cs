#nullable enable
using System;
using Hazel;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class EnterVentHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.EnterVent;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (GameState.IsMeeting || GameState.IsLobby)
                    return Violation(player, "Entered a vent during a meeting or lobby", FACViolationTier.Provable);

                var role = player.Data.Role;
                bool mayVent = role != null && (role.CanVent || role.IsImpostor || role.Role == RoleTypes.Engineer);
                if (!mayVent)
                    return Violation(player, "Entered a vent without a role that can vent", FACViolationTier.Heuristic);

                if (player.Data.IsDead)
                    return Violation(player, "A dead player entered a vent", FACViolationTier.Heuristic);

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
