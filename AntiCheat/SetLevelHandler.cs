#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class SetLevelHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)global::RpcCalls.SetLevel;

        internal override bool HandleAntiCheatCancel(PlayerControl? sender, MessageReader reader)
        {
            // SetLevel can arrive late during vanilla account synchronization passes. 
            // Vanilla processing remains un-mutated to preserve public room visibility layouts.
            return true;
        }
    }
}
