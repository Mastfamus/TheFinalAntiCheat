#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SendChatNote (RPC 16) = Host -> All "I voted" notification banner (non-host clients never send this)
    internal sealed class SendChatNoteHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SendChatNote;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal SendChatNote RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
