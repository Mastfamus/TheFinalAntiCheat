#nullable enable
using Hazel;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // QueueOverruleVotes (RPC 66) = Client -> Host Judge ability during meetings
    internal sealed class QueueOverruleVotesHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.QueueOverruleVotes;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled(2f)) return true;
            PlayerControl player = sender!;

            if (!GameState.IsMeeting || MeetingHud.Instance == null)
                return Violation(player, "Sent QueueOverruleVotes outside of an active meeting", FACViolationTier.Provable);

            var role = player.Data.Role;
            if (role == null || role.Role != RoleTypes.Judge || player.Data.IsDead)
                return Violation(player, "QueueOverruleVotes sent by a player who is not a living Judge", FACViolationTier.Provable);

            return true;
        }
    }
}
