#nullable enable
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Hazel;
using InnerNet;
using UnityEngine;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    internal sealed class UpdateSystemHandler : SecureRPCHandler
    {
        internal static bool EnforceMatrixPunishments = false;
        private const float SwitchBoxMaxDistance = 4.5f;

        public static bool On(ConfigEntry<bool>? entry) => entry == null || entry.Value;
        internal override byte CallId => (byte)RpcCalls.UpdateSystem;

        private readonly Dictionary<SystemTypes, Func<PlayerControl, ISystemType, byte, bool>> SabotageVerificationMatrix;

        public UpdateSystemHandler()
        {
            SabotageVerificationMatrix = new Dictionary<SystemTypes, Func<PlayerControl, ISystemType, byte, bool>>
            {
                { SystemTypes.Sabotage,              (sender, system, count) => EnforceGlobalSabotageAuthority(sender, system) },
                { SystemTypes.Electrical,            (sender, system, count) => EnforceBreakerSwitchProximity(sender, system, count) },
                { SystemTypes.Reactor,               (sender, system, count) => EnforceReactorAuthority(sender) },
                { SystemTypes.Laboratory,            (sender, system, count) => EnforceLaboratoryAuthority(sender) },
                { SystemTypes.LifeSupp,              (sender, system, count) => EnforceLifeSuppAuthority(sender) },
                { SystemTypes.Comms,                 (sender, system, count) => EnforceLivingPlayerOnly(sender) },
                { SystemTypes.MushroomMixupSabotage, (sender, system, count) => EnforceFungleMushroomAuthority(sender) },
                { SystemTypes.GapRoom,               (sender, system, count) => EnforceLivingPlayerOnly(sender) },
                { SystemTypes.Doors, (sender, system, count) => EnforceDoorSabotageAuthority(sender, system, count) },
            };
        }

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender)) return true;
            PlayerControl player = sender!;

            try
            {
                if (AmongUsClient.Instance.GameState != InnerNetClient.GameStates.Started || ShipStatus.Instance == null) return true;

                SystemTypes systemType = (SystemTypes)reader.ReadByte();
                reader.ReadPackedUInt32(); // acting PlayerControl netId
                byte count = reader.ReadByte();

                var options = GameOptionsManager.Instance?.CurrentGameOptions;
                                if (systemType == SystemTypes.Sabotage)
                {
                    SystemTypes requestedCrisis = (SystemTypes)count;
                    bool invalidForMap =
                        (requestedCrisis == SystemTypes.MushroomMixupSabotage && !GameState.FungleIsActive) ||
                        (requestedCrisis == SystemTypes.LifeSupp && !(GameState.SkeldIsActive || GameState.DleksIsActive || GameState.MiraHQIsActive)) ||
                        (requestedCrisis == SystemTypes.Laboratory && !GameState.PolusIsActive) ||
                        (requestedCrisis == SystemTypes.Reactor && GameState.PolusIsActive) ||
                        (requestedCrisis == SystemTypes.HeliSabotage && !GameState.AirshipIsActive);

                    if (invalidForMap)
                        return Violation(player, $"Map Hijack: injected {requestedCrisis} sabotage into an incompatible map", FACViolationTier.Provable);
                }

                if (ShipStatus.Instance.Systems != null &&
                    ShipStatus.Instance.Systems.TryGetValue(systemType, out ISystemType system) &&
                    system != null &&
                    SabotageVerificationMatrix.TryGetValue(systemType, out var validator))
                {
                    if (!validator(player, system, count))
                    {
                        string alertInfo = $"Fake System Update / Remote Tamper Exploit on {systemType} (Payload: {count})";

                        // If DisableDeadSabotaging is ON and a dead impostor tried to sabotage, always drop the sabotage packet
                        bool isBlockedDeadSabotage = On(AmongUsPCMod.AntiCheat.FACRpcRouterRegistry.DisableDeadSabotaging) &&
                                                     player.Data != null &&
                                                     player.Data.IsDead &&
                                                     player.Data.Role != null &&
                                                     player.Data.Role.IsImpostor &&
                                                     (systemType == SystemTypes.Sabotage || systemType == SystemTypes.MushroomMixupSabotage);

                       if (isBlockedDeadSabotage)
                        {
                            System.Console.WriteLine($"[FAC SABOTAGE SHIELD]: Blocked dead impostor {player.Data?.PlayerName} from sabotaging ({systemType}).");
                            return false;
                        }

                        if (!EnforceMatrixPunishments)
                        {
                            ExpertManagerPlugin.SendLocalCommandFeedback($"[FAC SABOTAGE MATRIX - LOG ONLY]: {player.Data?.PlayerName}: {alertInfo}");
                            return true;
                        }

                        return Violation(player, alertInfo, FACViolationTier.Heuristic);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC SABOTAGE MATRIX ERROR]: {ex.Message}");
            }
            return true;
        }

        private static bool EnforceGlobalSabotageAuthority(PlayerControl sender, ISystemType? system)
        {
            var data = sender.Data;
            if (data == null || data.Role == null) return false;
            if (!data.Role.IsImpostor) return false;
            if (data.IsDead && On(AmongUsPCMod.AntiCheat.FACRpcRouterRegistry.DisableDeadSabotaging)) return false;

           bool globalCooldownApplies = GameState.SkeldIsActive || GameState.DleksIsActive || GameState.MiraHQIsActive;
if (globalCooldownApplies && FACRpcRouterRegistry.SettledFor(6f))
{
    var sabotage = system?.TryCast<SabotageSystemType>();
    if (sabotage != null && sabotage.Timer > 2.5f && sabotage.Timer < 29.5f)
        return false;
}

            return true;
        }
        private static bool EnforceDoorSabotageAuthority(PlayerControl sender, ISystemType system, byte count)
{
    var data = sender.Data;
    if (data == null || data.Role == null) return false;

    // 1. Skeld, Dleks, and Mira HQ never use UpdateSystem for SystemTypes.Doors
    if (GameState.SkeldIsActive || GameState.DleksIsActive || GameState.MiraHQIsActive)
        return false;

     // 2. Bit 6 (0x40 = 64) = player opening a door via console/minigame (Polus/Airship/Fungle)
    //    Any living player can open a door; dead players cannot.
    if ((count & 0x40) != 0)
        return !data.IsDead;

    // 3. Closing doors (count < 128): must be an Impostor
    if (!data.Role.IsImpostor)
        return false;

    if (data.IsDead && On(FACRpcRouterRegistry.DisableDeadSabotaging))
        return false;

    SystemTypes targetRoom = (SystemTypes)count;

    // 4. Check individual room door cooldown (30s vanilla cooldown on Polus, Airship, Fungle)
    //    Allow a 2.0s latency buffer (timer > 2.0f) so a player clicking right as the icon finishes isn't false-flagged.
    if (FACRpcRouterRegistry.SettledFor(6f))
    {
        // Polus & Fungle use DoorsSystemType
        var doorsSystem = system.TryCast<DoorsSystemType>();
        if (doorsSystem != null && doorsSystem.timers != null && doorsSystem.timers.ContainsKey(targetRoom))
        {
            float remaining = doorsSystem.timers[targetRoom];
            if (remaining > 2.0f && remaining <= 30.0f)
                return false;
        }

        // Airship uses AutoDoorsSystemType
        var autoDoorsSystem = system.TryCast<AutoDoorsSystemType>();
        if (autoDoorsSystem != null)
        {
            float remaining = autoDoorsSystem.GetTimer(targetRoom);
            if (remaining > 2.0f && remaining <= 30.0f)
                return false;
        }
    }

    return true;
}

        private static bool EnforceBreakerSwitchProximity(PlayerControl sender, ISystemType system, byte count)
        {
            var data = sender.Data;
            if (data == null || data.IsDead) return false;

            var switchSystem = system.TryCast<SwitchSystem>();
            if (switchSystem == null) return true;

            // Fail open if lights just finished fixing on the same frame
            if (!switchSystem.IsActive) return true;

            // Bit 7 (128) is sabotage activation, not a normal switch flip (switches 0..4 are 1, 2, 4, 8, 16)
            if ((count & 128) != 0) return false;

            if (ShipStatus.Instance == null) return true;

            Vector2 senderPos = sender.transform.position;
            bool foundConsole = false;
            float nearest = float.MaxValue;
            foreach (var console in ShipStatus.Instance.AllConsoles)
            {
                if (console == null || console.Room != SystemTypes.Electrical) continue;
                foundConsole = true;
                float d = Vector2.Distance(senderPos, console.transform.position);
                if (d < nearest) nearest = d;
            }

            if (!foundConsole) return true;
            return nearest <= SwitchBoxMaxDistance;
        }

        private static bool EnforceReactorAuthority(PlayerControl sender)
        {
            var data = sender.Data;
            if (data == null || data.IsDead) return false;
            // Polus uses SystemTypes.Laboratory for Seismic Stabilizers, not SystemTypes.Reactor
            return !GameState.PolusIsActive;
        }

        private static bool EnforceLaboratoryAuthority(PlayerControl sender)
        {
            var data = sender.Data;
            if (data == null || data.IsDead) return false;
            // SystemTypes.Laboratory (Seismic Stabilizers) exists only on Polus
            return GameState.PolusIsActive;
        }

        private static bool EnforceLifeSuppAuthority(PlayerControl sender)
        {
            var data = sender.Data;
            if (data == null || data.IsDead) return false;
            // O2 (LifeSupp) exists only on The Skeld and Mira HQ
            return GameState.SkeldIsActive || GameState.MiraHQIsActive || GameState.DleksIsActive;
        }

        private static bool EnforceLivingPlayerOnly(PlayerControl sender)
        {
            var data = sender.Data;
            return data != null && !data.IsDead;
        }

        private static bool EnforceFungleMushroomAuthority(PlayerControl sender)
        {
            var data = sender.Data;
            if (data == null || data.Role == null) return false;
            if (!data.Role.IsImpostor) return false;
            if (data.IsDead && On(AmongUsPCMod.AntiCheat.FACRpcRouterRegistry.DisableDeadSabotaging)) return false;
            return true;
        }
    }
}
