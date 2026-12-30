#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SnapTo (RPC 21) = Position snap (vents, ladders, platforms, meeting spawns)
    internal sealed class SnapToHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SnapTo;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled(4f)) return true;
            PlayerControl player = sender!;

            if (MeetingHud.Instance != null)
                return Violation(player, "SnapTo teleport packet sent during an active meeting", FACViolationTier.Heuristic);

            return true;
        }
    }
}
