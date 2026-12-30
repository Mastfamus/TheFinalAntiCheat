#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SetColor (RPC 8) = Host -> All color assignment (clients send CheckColor = 7, never SetColor)
    internal sealed class SetColorHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetColor;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || FACGameModes.Active) return true;
            return Violation(sender!, "Illegal SetColor RPC sent by non-host client", FACViolationTier.Heuristic);
        }
    }
}
