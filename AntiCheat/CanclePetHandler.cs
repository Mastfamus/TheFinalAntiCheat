#nullable enable
using System;
using System.Collections.Generic;
using Hazel;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // CancelPet (RPC 50): vanilla RpcCancelPet() has 0 payload bytes.
    // Both BetterAmongUs (MyPhysics.NetId) and Final Suspect (PlayerControl.NetId) pack custom handshakes here.
    internal sealed class CancelPetHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CancelPet;

        private static readonly Dictionary<byte, Queue<float>> RecentCalls = new();

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (sender == null || sender.AmOwner) return true;

            // 1. Modded CancelPet handshake detection (0 bytes in vanilla; trailing payload = BAU or Final Suspect)
            if (reader != null && reader.BytesRemaining > 0)
            {
                int savedPos = reader.Position;
                string firstStr = "";
                string secondStr = "";
                string thirdStr = "";

                try
                {
                    firstStr = reader.ReadString();
                    if (reader.BytesRemaining > 0) secondStr = reader.ReadString();
                    if (reader.BytesRemaining > 0) thirdStr = reader.ReadString();
                }
                catch { }
                finally
                {
                    reader.Position = savedPos;
                }

                // Final Suspect writes: Version ("1.x.x"), "Commit(Branch)", ForkId ("FinalSuspect")
                if (!string.IsNullOrEmpty(firstStr) && Version.TryParse(firstStr, out _) &&
                    secondStr.Contains("(") && secondStr.Contains(")"))
                {
                    string modName = !string.IsNullOrWhiteSpace(thirdStr) ? thirdStr : "FinalSuspect";
                    TheFACRpcRadar.RecordPetHandshakeMod(sender, CallId, modName, $"VersionCheck[{firstStr} {secondStr}]");
                    return false;
                }

                // BetterAmongUs writes: BAU_CUSTOM_RPC_FLAG string + CustomRPC byte + DH key
                if (!string.IsNullOrEmpty(firstStr))
                {
                    TheFACRpcRadar.RecordPetHandshakeMod(sender, CallId, "BetterAmongUs", $"BAU[{firstStr}]");
                }
                return false;

            }

            // 2. Configurable vanilla CancelPet flood limiter (protects against 49/s CancelPet burst exploits)
            if (!ShouldJudge(sender))
                return sender.GetPet() != null;

            PlayerControl player = sender;

            float now = Time.realtimeSinceStartup;
            if (!RecentCalls.TryGetValue(player.PlayerId, out var times))
            {
                times = new Queue<float>();
                RecentCalls[player.PlayerId] = times;
            }

            while (times.Count > 0 && now - times.Peek() > 5f)
                times.Dequeue();

            times.Enqueue(now);

            int maxCalls = FACRpcRouterRegistry.CancelPetMaxCallsPer5s;
            if (times.Count > maxCalls)
            {
                times.Clear();
                return Violation(player, $"CancelPet RPC flood (>{maxCalls} calls in 5s)", FACViolationTier.Heuristic);
            }

            // 3. Guard vanilla PlayerPhysics.CancelPet() against NullReferenceException when no pet is spawned
            return player.GetPet() != null;
        }
    }
}
