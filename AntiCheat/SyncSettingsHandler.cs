#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
   // SyncSettings (RPC 2) = Host -> All game options sync
    internal sealed class SyncSettingsHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SyncSettings;
        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
            => !ShouldJudge(sender) || Violation(sender!, "Illegal SyncSettings RPC sent by non-host client", FACViolationTier.Provable);
    }
}
