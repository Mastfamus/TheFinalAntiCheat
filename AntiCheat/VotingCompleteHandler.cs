#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
   // VotingComplete (RPC 23) = Host -> All voting tally broadcast
    internal sealed class VotingCompleteHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.VotingComplete;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Illegal VotingComplete RPC sent by non-host client", FACViolationTier.Provable);
    }
}
