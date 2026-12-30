#nullable enable
using System;
using Hazel;
using InnerNet;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class SetScannerHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)global::RpcCalls.SetScanner;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (AmongUsClient.Instance.GameState != InnerNetClient.GameStates.Started || MeetingHud.Instance != null)
                    return true;

                bool visualTasksOn = GameOptionsManager.Instance != null &&
                                     GameOptionsManager.Instance.CurrentGameOptions != null &&
                                     GameOptionsManager.Instance.CurrentGameOptions.GetBool(BoolOptionNames.VisualTasks);

                if (!visualTasksOn)
                    return Violation(player, "Forcing MedBay Scan graphics while Visual Tasks are disabled", FACViolationTier.Provable);

                // Ghosts WITH SubmitScan CAN legitimately send SetScanner to queue the scanner!
                bool isImpostor = player.Data.Role != null && player.Data.Role.IsImpostor;
                if (isImpostor || !HasSubmitScanTask(player))
                {
                    string reason = isImpostor
                        ? "Impostor executing MedBay Scan animation"
                        : "Crewmate executing MedBay Scan without SubmitScan task";
                    return Violation(player, reason, FACViolationTier.Provable);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Scanner Check]: {ex.Message}");
            }

            return true;
        }

        private static bool HasSubmitScanTask(PlayerControl sender)
        {
            try
            {
                var infos = sender.Data != null ? sender.Data.Tasks : null;
                if (infos == null || infos.Count == 0 || ShipStatus.Instance == null) return true;

                bool unresolved = false;
                foreach (var info in infos.ToArray())
                {
                    if (info == null) continue;
                    var taskObj = ShipStatus.Instance.GetTaskById((byte)info.TypeId);
                    if (taskObj == null) { unresolved = true; continue; }
                    if (taskObj.TaskType == TaskTypes.SubmitScan) return true;
                }
                return unresolved;
            }
            catch
            {
                return true;
            }
        }
    }
}
