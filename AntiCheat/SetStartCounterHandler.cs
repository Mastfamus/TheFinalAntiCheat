#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SetStartCounter (RPC 18) = Host -> All match countdown sync (non-host clients never send this)
    internal sealed class SetStartCounterHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetStartCounter;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal SetStartCounter RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
