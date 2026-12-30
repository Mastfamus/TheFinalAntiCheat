#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ClearVote (RPC 25) = Host -> All meeting vote reset (non-host clients never send this)
    internal sealed class ClearVoteHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.ClearVote;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal ClearVote RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
