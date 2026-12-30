#nullable enable
using System;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CheckSporeHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckSpore;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            if (GameState.IsMeeting || GameState.IsLobby || GameState.IsInIntro || GameState.IsExilling)
                return Violation(player, "Spore trigger sent outside active gameplay", FACViolationTier.Provable);

            if (player.Data == null || player.Data.IsDead)
                return Violation(player, "Dead player attempted to trigger a fungal spore", FACViolationTier.Provable);

            try
            {
                if (!GameState.FungleIsActive)
                    return Violation(player, "Spore trigger RPC sent on a non-Fungle map", FACViolationTier.Provable);

                if (!Settled()) return true;

                if (player.inVent)
                    return Violation(player, "Player attempted to trigger a fungal spore while inside a vent", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Spore Check]: {ex.Message}");
            }

            return true;
        }
    }
}
