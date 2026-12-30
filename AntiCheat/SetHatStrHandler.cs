#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class SetHatStrHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetHatStr;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || CheckCosmeticRateLimit(sender!, "hat");
    }
}
