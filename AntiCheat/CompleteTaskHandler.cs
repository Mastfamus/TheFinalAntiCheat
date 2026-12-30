#nullable enable
using System;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // CompleteTask (RPC 1) = Client -> Host task completion report. Impostors only have fake tasks and never send this RPC.
    internal sealed class CompleteTaskHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CompleteTask;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (GameState.IsMeeting || GameState.IsLobby)
                    return Violation(player, "Sent CompleteTask during a meeting or lobby", FACViolationTier.Heuristic);

                if (player.Data.Role != null && player.Data.Role.IsImpostor)
                    return Violation(player, "Impostor sent a CompleteTask RPC", FACViolationTier.Provable);

                uint index = reader.ReadPackedUInt32();
                var tasks = player.Data.Tasks;
                int taskCount = tasks != null ? tasks.Count : 0;

                if (taskCount > 0 && index >= (uint)taskCount)
                    return Violation(player, $"Completed a task that does not exist (index {index}, player has {taskCount})", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC CompleteTask Check]: {ex.Message}");
            }
            return true;
        }
    }
}
