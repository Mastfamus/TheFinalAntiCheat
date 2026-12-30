#nullable enable
using System;
using AmongUs.GameOptions;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class ProtectPlayerHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.ProtectPlayer;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsMeeting || GameState.IsLobby || GameState.IsInIntro || GameState.IsExilling)
                return Violation(player, "ProtectPlayer RPC sent outside active gameplay", FACViolationTier.Provable);

            var role = player.Data?.Role;
            if (role == null || role.Role != RoleTypes.GuardianAngel || !player.Data!.IsDead)
                return Violation(player, "ProtectPlayer RPC from a player who is not a dead Guardian Angel", FACViolationTier.Provable);

            if (!Settled()) return true;

            try
            {
                var target = reader.ReadNetObject<PlayerControl>();
                if (target == null || target.Data == null || target.Data.IsDead)
                    return Violation(player, "ProtectPlayer RPC targeting an invalid or dead player", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC ProtectPlayer Check]: {ex.Message}");
            }

            return true;
        }
    }
}
