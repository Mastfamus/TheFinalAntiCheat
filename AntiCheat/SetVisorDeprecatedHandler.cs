#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers

{
internal sealed class SetVisorDeprecatedHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetVisor_Deprecated;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Sent deprecated SetVisor RPC (cheat menu signature)", FACViolationTier.Provable);
    }
}