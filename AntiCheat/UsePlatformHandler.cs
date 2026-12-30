#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // UsePlatform (RPC 32) = Airship moving platform (living players on Airship only)
    internal sealed class UsePlatformHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.UsePlatform;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            if (!GameState.AirshipIsActive)
                return Violation(player, "UsePlatform sent on a map other than Airship", FACViolationTier.Provable);

            if (player.Data.IsDead)
                return Violation(player, "Dead player attempted to use the Airship platform", FACViolationTier.Provable);

            if (GameState.IsMeeting || GameState.IsLobby)
                return Violation(player, "UsePlatform sent during a meeting or lobby", FACViolationTier.Heuristic);

            return true;
        }
    }
}
