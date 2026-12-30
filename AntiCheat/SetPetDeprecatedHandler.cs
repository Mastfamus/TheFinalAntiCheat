#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{

 internal sealed class SetPetDeprecatedHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetPet_Deprecated;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Sent deprecated SetPet RPC (cheat menu signature)", FACViolationTier.Provable);
    }
}