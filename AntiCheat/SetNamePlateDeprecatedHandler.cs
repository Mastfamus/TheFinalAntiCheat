#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers

{
 internal sealed class SetNamePlateDeprecatedHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetNamePlate_Deprecated;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Sent deprecated SetNamePlate RPC (cheat menu signature)", FACViolationTier.Provable);
    }
}