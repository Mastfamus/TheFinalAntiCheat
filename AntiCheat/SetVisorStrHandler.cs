#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class SetVisorStrHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetVisorStr;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || CheckCosmeticRateLimit(sender!, "visor");
    }
}
