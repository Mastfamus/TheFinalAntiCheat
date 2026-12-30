#nullable enable
using System;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // CheckName = a client ASKS the host for a name. The mid-round check used to sit in HandleAntiCheatCancel, which nothing ever calls.
    // Heuristic tier, and only after the round has been stable for 8 s.
    internal sealed class CheckNameHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckName;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled(8f)) return true;
            PlayerControl player = sender!;

            try
            {
                if (AmongUsClient.Instance.GameState != InnerNetClient.GameStates.Started) return true;

                string proposed = reader.ReadString() ?? string.Empty;
                return Violation(player, $"Name change request during a live round ('{proposed.RemoveHtmlTags()}')", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Name Guard]: {ex.Message}");
            }
            return true;
        }
    }
}