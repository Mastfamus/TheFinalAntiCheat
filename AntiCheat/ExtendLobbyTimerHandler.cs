#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ExtendLobbyTimer (RPC 61) = Host -> All lobby timer extension (non-host clients never send this)
    internal sealed class ExtendLobbyTimerHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.ExtendLobbyTimer;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal ExtendLobbyTimer RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
