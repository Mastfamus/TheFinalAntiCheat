#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers

{
internal sealed class SetSkinDeprecatedHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetSkin_Deprecated;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Sent deprecated SetSkin RPC (cheat menu signature)", FACViolationTier.Provable);
    }
}