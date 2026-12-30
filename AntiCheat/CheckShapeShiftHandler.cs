#nullable enable
using System;
using AmongUs.GameOptions;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CheckShapeshiftHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckShapeshift;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsLobby || GameState.IsInIntro)
                return Violation(player, "Shapeshift request sent in lobby or intro", FACViolationTier.Provable);

            var role = player.Data?.Role;
            if (role == null || role.Role != RoleTypes.Shapeshifter || !role.IsImpostor || player.Data!.IsDead)
                return Violation(player, "Shapeshift request from a player who is not a living Shapeshifter", FACViolationTier.Provable);

            if (!Settled()) return true;

            try
            {
                var target = reader.ReadNetObject<PlayerControl>();
                bool shouldAnimate = reader.ReadBoolean();

                if (target == null || target.Data == null)
                    return Violation(player, "Shapeshift request with a null or invalid target", FACViolationTier.Heuristic);

                if (target.PlayerId != player.PlayerId)
                {
                    if (GameState.IsMeeting || GameState.IsExilling)
                        return Violation(player, "Shapeshifted into another player during a meeting or exile", FACViolationTier.Provable);

                    if (player.inVent || player.inMovingPlat || player.onLadder)
                        return Violation(player, "Shapeshifted while in a vent, on a ladder, or on a platform", FACViolationTier.Heuristic);

                    if (!shouldAnimate && !IsInTransitionGrace(player))
                        return Violation(player, "Un-animated shapeshift outside transition grace", FACViolationTier.Heuristic);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Shapeshift Check]: {ex.Message}");
            }

            return true;
        }
    }
}
