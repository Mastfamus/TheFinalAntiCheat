#nullable enable
using System;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ============================================================================
    //  DESPAWN NETWORK OBJECT HANDLER (v1.0.3)
    //
    //  Changes:
    //   * GameDataTag 2 is RpcFlag. DespawnFlag is 5 (Data=1, Rpc=2, Spawn=4, Despawn=5, SceneChange=6, Ready=7).
    //     With tag 2 this handler was pointed at RPC traffic, not despawns.
    //   * No generic FindObjectByNetId<T>/TryCast (see DeserializeNetObjectHandler for why).
    //   * Blame goes to the SENDER of the despawn, not the victim. The old code force-banned the player
    //     being despawned, which lets an attacker get an innocent player banned.
    // ============================================================================
    internal sealed class DespawnNetObjectHandler : SecureRPCHandler
    {
        // GameDataTag.DespawnFlag
        internal override byte GameDataTag => (byte)5;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return true;

            try
            {
                uint netId = reader.ReadPackedUInt32();

                // Matches the PlayerControl, PlayerPhysics or CustomNetworkTransform with this netId.
                var victim = FACPlayerLookup.FindPlayerByNetId(netId);
                if (victim == null || victim.AmOwner) return true;

                string victimName = victim.Data != null ? victim.Data.PlayerName : "Unknown";

                if (sender != null && !sender.AmOwner)
                {
                    FACNotificationsManager.NotifyCheat(sender, $"Attempting to forcefully despawn {victimName}'s player objects", forceban: true);
                }
                else
                {
                    // The router couldn't attribute this message to a connection: block it, but don't punish anyone.
                    System.Console.WriteLine($"[FAC Interceptor]: Blocked despawn of {victimName}'s player objects (sender unknown).");
                }
                return false;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Despawn]: {ex.Message}");
            }

            return true;
        }
    }
}
