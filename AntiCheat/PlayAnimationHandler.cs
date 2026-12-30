#nullable enable
using System;
using AmongUs.GameOptions;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // PlayAnimation (RPC 0) = Client -> All visual task animation (Weapons, Trash, Shields)
    internal sealed class PlayAnimationHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.PlayAnimation;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (GameState.IsMeeting || GameState.IsLobby)
                    return Violation(player, "PlayAnimation sent during a meeting or lobby", FACViolationTier.Heuristic);

                if (player.Data.Role != null && player.Data.Role.IsImpostor)
                    return Violation(player, "Impostor sent visual task PlayAnimation RPC", FACViolationTier.Provable);

                bool visualTasksOn = GameOptionsManager.Instance != null &&
                                     GameOptionsManager.Instance.CurrentGameOptions != null &&
                                     GameOptionsManager.Instance.CurrentGameOptions.GetBool(BoolOptionNames.VisualTasks);

                // If Visual Tasks are OFF, no legitimate player (alive or dead) sends PlayAnimation
                if (!visualTasksOn)
                    return Violation(player, "PlayAnimation sent while Visual Tasks are disabled", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC PlayAnimation Check]: {ex.Message}");
            }
            return true;
        }
    }
}
