#nullable enable
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SetTasks (RPC 29) = Host -> All task list assignment (non-host clients never send this)
    internal sealed class SetTasksHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.SetTasks;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            return Violation(sender!, "Illegal SetTasks RPC sent by non-host client", FACViolationTier.Provable);
        }
    }
}
