#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SetRole (RPC 44) = Host -> All role assignment (non-host clients never send this)
    internal sealed class SetRoleHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetRole;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal SetRole RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
