#nullable enable
using System;
using System.Linq;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class FACReportDeadBodyHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.ReportDeadBody;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            // SHIELD 1: PRE-GAME LOBBY EXPLOIT FILTER
            if (AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Joined)
                return Violation(player, "Tried to report a body inside the lobby", FACViolationTier.Provable);

            // Ignore simultaneous kill + report race within 1.5s of phase/death transition
            if (!Settled(1.5f)) return true;

            // SHIELD 2: DEAD PLAYER REPORT EXPLOIT (Ghosts cannot report bodies or press the Emergency Button)
            if (player.Data.IsDead)
                return Violation(player, "Tried to report/call a meeting while dead", FACViolationTier.Heuristic);

            // SHIELD 3: RUNTIME STATE LATENCY FILTER (silently drop delayed packets)
            if (MeetingHud.Instance != null || player.inVent || player.shapeshifting)
                return false;

            // SHIELD 4: BODY VERIFICATION (255 / byte.MaxValue = Emergency Button)
            if (reader.BytesRemaining > 0)
            {
                try
                {
                    byte deadPlayerId = reader.ReadByte();
                    if (deadPlayerId == byte.MaxValue) return true; // Emergency button

                    var targetedDeadPlayer = PlayerControl.AllPlayerControls.ToArray()
                        .FirstOrDefault(p => p != null && p.PlayerId == deadPlayerId);

                    if (targetedDeadPlayer != null && targetedDeadPlayer.Data != null)
                    {
                        if (!targetedDeadPlayer.Data.IsDead)
                            return Violation(player, "Ghost Body Report Exploit (target is alive)", FACViolationTier.Provable);

                        if (targetedDeadPlayer.PlayerId == player.PlayerId)
                            return Violation(player, "Tried to report their own body", FACViolationTier.Provable);
                    }
                }
                catch (Exception ex)
                {
                    System.Console.WriteLine($"[FAC Report Check]: {ex.Message}");
                }
            }

            return true;
        }
    }
}
