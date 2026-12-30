#nullable enable
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class SetNameHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)global::RpcCalls.SetName;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            // SetName is Host -> All; a remote client sending it mid-game or at all is a spoof attempt
            if (AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Started && MeetingHud.Instance == null)
            {
                uint sequenceId = reader.ReadUInt32();
                string proposedNewName = reader.ReadString();
                return Violation(player, $"Mid-game Name Spoofing Exploit Intercepted (Proposed: {proposedNewName})", FACViolationTier.Provable);
            }

            return VerifyCommandAuthority(player, CallId);
        }
    }
}
