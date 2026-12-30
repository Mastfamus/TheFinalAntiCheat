#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // Exiled (RPC 4) = Host -> All ejection result (non-host clients never send this)
    internal sealed class ExiledHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.Exiled;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal Exiled RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
