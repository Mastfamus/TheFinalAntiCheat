#nullable enable
using System.Collections.Generic;
using HarmonyLib;
using Hazel;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ============================================================================
    //  VENT BOOT MECHANICS HANDLER: ANTI-VENT-KICK EXPLOIT
    // ============================================================================
    internal sealed class BootFromVentHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.BootFromVent;

        private const int MaxCallsInWindow = 3;
        private const float WindowSeconds = 30f;

        // Grace window (in seconds) after a phase change or task completion to prevent lag false-positives
        internal const float LagBufferSeconds = 3.0f;

        private static readonly Dictionary<byte, Queue<float>> IncomingCallHistory = new();
        private static float lastValidPhaseChangeTime = -999f;

        internal static void NotifyPhaseTransition()
        {
            lastValidPhaseChangeTime = Time.realtimeSinceStartup;
        }

        private static bool IsWithinLagBuffer()
        {
            return (Time.realtimeSinceStartup - lastValidPhaseChangeTime) <= LagBufferSeconds;
        }

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (GameState.IsLobby)
                return false;

            if (GameState.IsMeeting && !IsWithinLagBuffer())
                return false;

            if (!VerifyCommandAuthority(sender, CallId))
                return false;

            if (sender == null)
                return false;

            if (GameState.PolusIsActive || GameState.FungleIsActive)
            {
                string mapName = GameState.PolusIsActive ? "Polus" : "Fungle";
                FACRpcRouterRegistry.Report(
                    sender,
                    $"Vent-Kick Exploit: BootFromVent on invalid map ({mapName})",
                    FACViolationTier.Provable
                );
                return false;
            }

            float now = Time.realtimeSinceStartup;
            if (!IncomingCallHistory.TryGetValue(sender.PlayerId, out Queue<float>? timestamps))
            {
                timestamps = new Queue<float>();
                IncomingCallHistory[sender.PlayerId] = timestamps;
            }

            while (timestamps.Count > 0 && now - timestamps.Peek() > WindowSeconds)
            {
                timestamps.Dequeue();
            }

            timestamps.Enqueue(now);

            if (timestamps.Count > MaxCallsInWindow)
            {
                timestamps.Clear();
                FACRpcRouterRegistry.Report(
                    sender,
                    $"Vent-Kick Exploit: BootFromVent flood (>{MaxCallsInWindow} calls in {WindowSeconds:0}s)",
                    FACViolationTier.Provable
                );
                return false;
            }

            return true;
        }

        /// <summary>
        /// Validates incoming SystemTypes.Ventilation UpdateSystem payloads (the exact trigger used by the Vent-Kick Exploit).
        /// </summary>
        internal static bool ValidateVentilationPayload(PlayerControl? sender, MessageReader subReaderAfterNetId)
{
    if (sender == null || sender.AmOwner)
        return true;

    try
    {
        // Correct layout after [systemType][actingNetId]:
        // [ushort sequenceId][byte VentilationSystem.Operation][byte ventId]
        if (subReaderAfterNetId.BytesRemaining < 3)
            return true;

        ushort sequenceId = subReaderAfterNetId.ReadUInt16();
        var operation = (VentilationSystem.Operation)subReaderAfterNetId.ReadByte();

        if (operation == VentilationSystem.Operation.BootImpostors)
        {
            if (GameState.IsLobby || (GameState.IsMeeting && !IsWithinLagBuffer()) || GameState.PolusIsActive || GameState.FungleIsActive)
            {
                FACRpcRouterRegistry.Report(
                    sender,
                    "Vent-Kick Exploit: sent VentilationSystem.Operation.BootImpostors on invalid map/phase",
                    FACViolationTier.Provable
                );
                return false;
            }

                    bool hasCleanVentTask = false;
                    if (sender.Data != null && sender.Data.Tasks != null)
                    {
                        foreach (var task in sender.Data.Tasks)
                        {
                            if (task != null && task.TypeId == (uint)TaskTypes.VentCleaning)
                            {
                                hasCleanVentTask = true;
                                break;
                            }
                        }
                    }
                        System.Console.WriteLine($"[VENT TEST] Sender={sender.Data?.PlayerName} Op={operation} HasTask={hasCleanVentTask}");
                    if (!hasCleanVentTask)
                    {
                        FACRpcRouterRegistry.Report(
                            sender,
                            "Vent-Kick Exploit: sent BootImpostors without Clean Vent task",
                            FACViolationTier.Provable
                        );
                        return false;
                    }
                }
            }
            catch
            {
                // Fail open if packet layout differs
            }

            return true;
        }

        internal static void Reset()
        {
            IncomingCallHistory.Clear();
            lastValidPhaseChangeTime = -999f;
            OutgoingBootFromVentGuardPatch.Reset();
        }
    }

    // ============================================================================
    //  OUTGOING HOST GUARD: Stops the host's own client from broadcasting
    //  RpcBootFromVent spam (which teleports everyone onto vents & disconnects them).
    // ============================================================================
    [HarmonyPatch(typeof(global::PlayerPhysics), nameof(global::PlayerPhysics.RpcBootFromVent))]
    internal static class OutgoingBootFromVentGuardPatch
    {
        internal static bool AllowInternalModCall = false;
        private const int MaxHostCallsInWindow = 3;
        private const float WindowSeconds = 30f;

        private static readonly Dictionary<int, float> RecentVentTaskCache = new();
        private static readonly Queue<float> OutgoingTimestamps = new();

        [HarmonyPrefix]
        public static bool Prefix(global::PlayerPhysics __instance, int ventId)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                return true;
                
         if (AllowInternalModCall)
            {
                AllowInternalModCall = false;
                return true;
            }

            if (GameState.IsLobby || GameState.IsMeeting || GameState.PolusIsActive || GameState.FungleIsActive)
            {
                System.Console.WriteLine("[FAC GUARD]: Blocked outgoing host RpcBootFromVent (invalid phase or map).");
                return false;
            }

            float now = Time.realtimeSinceStartup;

            bool validVentTask = false;
            if (PlayerControl.AllPlayerControls != null)
            {
                foreach (PlayerControl player in PlayerControl.AllPlayerControls)
                {
                    if (player == null || player.Data == null || player.Data.IsDead)
                        continue;

                    if (player.MustCleanVent(ventId))
                    {
                        validVentTask = true;
                        RecentVentTaskCache[ventId] = now;
                        break;
                    }

                    if (player.Data.Tasks != null)
                    {
                        foreach (var task in player.Data.Tasks)
                        {
                            if (task != null && task.TypeId == (uint)TaskTypes.VentCleaning)
                            {
                                validVentTask = true;
                                RecentVentTaskCache[ventId] = now;
                                break;
                            }
                        }
                    }

                    if (validVentTask)
                        break;
                }
            }

            if (!validVentTask && RecentVentTaskCache.TryGetValue(ventId, out float lastSeen) && (now - lastSeen) <= BootFromVentHandler.LagBufferSeconds)
            {
                validVentTask = true;
            }

            if (!validVentTask)
            {
                System.Console.WriteLine($"[FAC GUARD]: Blocked outgoing host RpcBootFromVent(ventId={ventId}) — no player has Clean Vent for this vent.");
                return false;
            }

            while (OutgoingTimestamps.Count > 0 && now - OutgoingTimestamps.Peek() > WindowSeconds)
            {
                OutgoingTimestamps.Dequeue();
            }

            if (OutgoingTimestamps.Count >= MaxHostCallsInWindow)
            {
                System.Console.WriteLine($"[FAC GUARD]: Throttled outgoing host RpcBootFromVent flood (>{MaxHostCallsInWindow} in {WindowSeconds:0}s).");
                return false;
            }

            OutgoingTimestamps.Enqueue(now);
            return true;
        }

        internal static void Reset()
        {
            OutgoingTimestamps.Clear();
            RecentVentTaskCache.Clear();
        }
    }
}
