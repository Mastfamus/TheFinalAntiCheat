#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // StartMeeting (RPC 14) = Host -> All meeting start (clients send ReportDeadBody = 11)
    internal sealed class StartMeetingHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.StartMeeting;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Illegal StartMeeting RPC sent by non-host client", FACViolationTier.Provable);
    }
}