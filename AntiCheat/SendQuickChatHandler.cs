#nullable enable
using System;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SendQuickChat: same rule as SendChatHandler (heuristic, 5 s after a phase change), plus an empty payload (the real game always sends phrases).
    internal sealed class SendQuickChatHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SendQuickChat;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled(5f)) return true;
            PlayerControl player = sender!;

            try
            {
                if (reader.BytesRemaining == 0)
                    return Violation(player, "Quick chat message with an empty payload", FACViolationTier.Heuristic);

                bool liveRound = AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Started && global::MeetingHud.Instance == null;
                if (liveRound && !player.Data.IsDead)
                    return Violation(player, "Living player used quick chat during a live round", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC QuickChat Check]: {ex.Message}");
            }
            return true;
        }
    }
}