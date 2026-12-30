#nullable enable
using System.Linq;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class CloseDoorsOfTypeHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CloseDoorsOfType;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (AmongUsClient.Instance == null || AmongUsClient.Instance.GameState != InnerNetClient.GameStates.Started)
                return true;

            if (ShipStatus.Instance == null)
                return true;

            // Read the target room SystemTypes byte from the CloseDoorsOfType(SystemTypes) payload
            SystemTypes roomType = SystemTypes.Hallway;
            if (reader.BytesRemaining >= 1)
            {
                roomType = (SystemTypes)reader.ReadByte();
            }

            // 1. Mira HQ has no doors; Hide & Seek has no door sabotage
            if (GameState.MiraHQIsActive || GameState.IsHideNSeek)
                return false;

            // 2. Verify at least one eligible Impostor exists in the lobby who can close doors.
            // Because ShipStatus.RpcCloseDoorsOfType is sent on ShipStatus (no sender netId in packet),
            // we must NOT attribute a shared ShipStatus packet to a random crewmate in the same GameData batch.
            bool disableDeadSab = FACRpcRouterRegistry.DisableDeadSabotaging != null && FACRpcRouterRegistry.DisableDeadSabotaging.Value;
            bool hasEligibleImpostor = PlayerControl.AllPlayerControls.ToArray().Any(p =>
                p != null &&
                p.Data != null &&
                !p.Data.Disconnected &&
                p.Data.Role != null &&
                p.Data.Role.IsImpostor &&
                (!p.Data.IsDead || !disableDeadSab));

            if (!hasEligibleImpostor)
            {
                // Drop illegal door close silently (no impostor could have sent this)
                return false;
            }

            // 3. Only punish a specific player if the RPC was sent directly on their PlayerControl NetId
            // (a vanilla client ALWAYS sends CloseDoorsOfType on ShipStatus.NetId, never on PlayerControl.NetId)
            if (sender != null && ShouldJudge(sender))
            {
                if (sender.Data?.Role == null || !sender.Data.Role.IsImpostor)
                    return Violation(sender, $"Spoofed CloseDoorsOfType ({roomType}) on non-impostor PlayerControl", FACViolationTier.Provable);
            }

            // 4. Phase / active crisis / cooldown check from FACAntiSabotage
            if (!FACAntiSabotage.AllowCloseDoors())
            {
                return false;
            }

            return true;
        }
    }
}
