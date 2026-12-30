#nullable enable
using System;
using Hazel;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CheckMurderHandler : SecureRPCHandler
    {
        private const float MaxPlausibleRange = 6.5f;

        internal override byte CallId => (byte)RpcCalls.CheckMurder;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsMeeting || GameState.IsLobby || GameState.IsInIntro || GameState.IsExilling)
                return Violation(player, "Kill request sent outside active gameplay", FACViolationTier.Provable);

            var role = player.Data?.Role;
            if (role == null || !role.IsImpostor || player.Data!.IsDead)
                return Violation(player, "Kill request from a non-Impostor or dead player", FACViolationTier.Provable);

            if (!Settled()) return true;

            try
            {
                if (player.inVent)
                    return Violation(player, "Impostor attempted to kill while inside a vent", FACViolationTier.Heuristic);

                var target = reader.ReadNetObject<PlayerControl>();
                if (target == null || target.Data == null)
                    return Violation(player, "Kill request targeting an invalid or null player", FACViolationTier.Heuristic);

                if (target.Data.Role != null && target.Data.Role.IsImpostor)
                    return Violation(player, "Impostor attempted to kill another Impostor", FACViolationTier.Heuristic);

                if (target.Data.IsDead)
                    return true;

                float dist = Vector2.Distance(player.GetTruePosition(), target.GetTruePosition());
                if (dist > MaxPlausibleRange)
                    return Violation(player, $"Implausible kill distance ({dist:F2}m)", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Murder Check]: {ex.Message}");
            }

            return true;
        }
    }
}
