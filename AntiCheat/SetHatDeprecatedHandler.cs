#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class SetHatDeprecatedHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetHat_Deprecated;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Sent deprecated SetHat RPC (cheat menu signature)", FACViolationTier.Provable);
    }
}