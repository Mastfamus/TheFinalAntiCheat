#nullable enable
using System;
using BepInEx.Configuration;
using System.Reflection;
using Hazel;
using UnityEngine;
using AmongUsPCMod.AntiCheat;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ANTI-SABOTAGE WALL (v2.0.0)
    //
    //  WHY THE OLD WALL NEVER WORKED
    //    * Nothing called it ("no caller yet" in /status).
    //    * It banned (category 0) on a heuristic whose actor comes from the packet, so a hacker could have framed anybody.
    //    * It took "the sabotage system id" without anything telling it where in the packet that id sits.
    //  Now FACGameDataGuard.InspectRpc calls it for every UpdateSystem and CloseDoorsOfType the host receives (host only, off in PassiveMode).
    //
    //  WHAT IT CATCHES (every check FAILS OPEN on anything it can't read; nothing is ever sent)
    //    UpdateSystem payload = [byte system][packed uint actorNetId][byte amount]. The actor is what the CLIENT wrote, a vanilla client writes itself.
    //      * SABOTAGE REQUEST (system = Sabotage, amount = the sabotage that is asked for):
    //          - actor is not a player object / is the HOST (the host never receives its own packets: forged)  -> dropped, alert only
    //          - actor is not on the impostor team                                                              -> dropped + Provable violation
    //            (DEAD impostors are fine: a ghost impostor keeps the sabotage menu in the vanilla game)
    //          - a meeting / intro / exile screen has been open for 3 s                                         -> dropped + heuristic violation
    //          - the asked system does not exist on this map                                                    -> dropped + Provable violation
    //          - the sabotage cooldown is still running or another sabotage is active (2 s of lag tolerance)   -> heuristic violation (dropped when enforced)
    //      * INJECTED START: amount 128 sent straight to Reactor / Laboratory / LifeSupp / Comms / Electrical / HeliSabotage / MushroomMixup skips the
    //        sabotage menu, its cooldown and its role check. The same rules as above apply to the actor.
    //    CloseDoorsOfType payload = [byte system] and NO actor: the sender can't be identified, so it is only ever dropped + alerted (never punished), when a
    //      meeting / intro / exile screen has been open for 3 s or when nobody on the impostor team is connected.
    //  Punishments go through FACRpcRouterRegistry.Report (cfg "12. RPC Handlers": Provable = kick, heuristic = alert only by default), the verdict funnel every
    //  validator uses, so staff are skipped by PunishPlayer exactly as everywhere else. The DROP never depends on rank.
    //  Hide & Seek / Shift & Seek (FACGameModes) keep their own sabotage rules; they run later, inside the game's own SabotageSystemType.UpdateSystem.
    // ============================================================================
    internal static class FACAntiSabotage
    {
        private const byte StartAmount = 128;              // "start this sabotage": only the host's SabotageSystemType sends it locally in the vanilla game
        private const float PhaseGraceSeconds = 5f;        // a meeting / intro / exile must have been open this long before a sabotage counts as illegal
        private const float CooldownToleranceSeconds = 5f; // the host's cooldown timer vs the sender's clock
        private const float RepeatSeconds = 2f;            // one violation report per player and kind every 2 s (every packet is still dropped / counted)
        private const float R1CooldownSeconds = 11f;       // Round 1 starts with a 10 s sabotage cooldown instead of 30 s
        private static float _lastCrisisStartedAt = -100f;
        private static SystemTypes _lastCrisisSystem = SystemTypes.Hallway;
        private const float CrisisDoubleClickGraceSeconds = 2.0f;


        private static int statDropped;
        private static int statFlagged;
         public static bool On(ConfigEntry<bool>? entry) => entry == null || entry.Value;
        // ------------------------------------------------------------------ entry points (FACGameDataGuard.InspectRpc)
        /// <summary>
        /// Every UpdateSystem RPC the host receives. <paramref name="sub"/> is positioned after the callId; a COPY is read here.
        /// True = let it through, false = drop it.
        /// </summary>
    internal static bool AllowUpdateSystem(MessageReader sub, Func<uint, PlayerControl?> resolveOwner)
        {
            if (!FACAccountHijackShield.SabotageWallActive && !FACRpcRouterRegistry.DryRunMode) return true;


            MessageReader? peek = null;
            try
            {
                peek = MessageReader.Get(sub);
                if (peek.BytesRemaining < 3) return true; // [system][actor...][amount]: not readable, not judged

                SystemTypes system = (SystemTypes)peek.ReadByte();
                uint actorNetId = peek.ReadPackedUInt32();
                if (peek.BytesRemaining < 1) return true;
                byte amount = peek.ReadByte();

                PlayerControl? actor = resolveOwner(actorNetId);
                return Judge(actor, actorNetId, system, amount);
            }
            catch
            {
                return true; // fail open: never drop or punish on a parse problem
            }
            finally
            {
                peek?.Recycle();
            }
        }

                /// <summary>CloseDoorsOfType (no actor in the packet). True = let it through, false = drop it.</summary>
        internal static bool AllowCloseDoors()
        {
            var ship = ShipStatus.Instance;
            if (ship == null) return true;

            // 1. Mira HQ has no doors at all; Hide & Seek has no door sabotage
            if (GameState.MiraHQIsActive || GameState.IsHideNSeek)
                return false;

            // 2. Nobody can close doors during a meeting / intro / exile screen, or if no impostor is in the lobby
            if (PhaseBlocksSabotage() || !ImpostorTeamConnected())
                return false;

            // 3. On Skeld and Dleks, doors share the global sabotage lock and cooldown with crisis sabotages
            if (GameState.SkeldIsActive || GameState.DleksIsActive)
            {
                if (FACRpcRouterRegistry.SettledFor(6f) &&
                    ship.Systems.TryGetValue(SystemTypes.Sabotage, out ISystemType sabotageSystem) &&
                    sabotageSystem != null)
                {
                    SabotageSystemType? sabotage = sabotageSystem.TryCast<SabotageSystemType>();
                    if (sabotage != null)
                    {
                        if (IsAnyCrisisSabotageActive(ship))
                            return false;

                        float limit = (FACEmergencyLeaverGuard.IsFirstRound ? R1CooldownSeconds : 0f) + CooldownToleranceSeconds;
                        if (sabotage.Timer > limit && sabotage.Timer < 28.0f)
                            return false;
                    }
                }
            }

            // 4. On Polus, Airship, and Fungle, doors are independent of crisis sabotages (Lights/Reactor/Comms/Mixup)
            return true;
        }

        /// <summary>
        /// The old public entry point, kept: the same judgement for a request whose actor is already known (<paramref name="sabotageSystemId"/> = the amount byte of a
        /// Sabotage UpdateSystem). True = fine, false = drop the packet.
        /// </summary>
                          internal static bool VerifyIncomingSabotageRequest(PlayerControl? sender, SystemTypes systemType, byte amount)
        {
            if (sender == null) return true;
            if (!FACAccountHijackShield.SabotageWallActive && !FACRpcRouterRegistry.DryRunMode) return true;
            if (sender.AmOwner) return true;
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return true;

            var data = sender.Data;
            if (data == null || data.Disconnected) return true;

            return Judge(sender, sender.NetId, systemType, amount);
        }


        // ------------------------------------------------------------------ the judge
        private static readonly SystemTypes[] CrisisSystems =
{
    SystemTypes.Reactor,
    SystemTypes.Laboratory,
    SystemTypes.LifeSupp,
    SystemTypes.Comms,
    SystemTypes.Electrical,
    SystemTypes.HeliSabotage,
    SystemTypes.MushroomMixupSabotage
};

private static bool IsSabotageSystem(SystemTypes system)
{
    for (int i = 0; i < CrisisSystems.Length; i++)
    {
        if (CrisisSystems[i] == system)
            return true;
    }
    return false;
}

private static bool IsAnyCrisisSabotageActive(ShipStatus ship)
{
    for (int i = 0; i < CrisisSystems.Length; i++)
    {
        if (ship.Systems.TryGetValue(CrisisSystems[i], out ISystemType sys) && sys != null)
        {
            IActivatable? activatable = sys.TryCast<IActivatable>();
            if (activatable != null && activatable.IsActive)
                return true;
        }
    }
    return false;
}


        private static bool PhaseBlocksSabotage()
        {
            bool screenOpen = global::MeetingHud.Instance != null || global::IntroCutscene.Instance != null || global::ExileController.Instance != null;

            // right after a phase change the host and the sender disagree for a moment: not judged then
            return screenOpen && FACRpcRouterRegistry.SettledFor(PhaseGraceSeconds);
        }

        private static bool ImpostorTeamConnected()
        {
            var players = PlayerControl.AllPlayerControls;
            if (players == null || players.Count == 0) return true; // nothing readable: fail open

            for (int i = 0; i < players.Count; i++)
            {
                PlayerControl? player = players[i];
                if (player == null || player.Data == null || player.Data.Disconnected || player.Data.Role == null) continue;
                if (player.Data.Role.IsImpostor) return true; // alive or dead: a ghost impostor can still sabotage
            }
            return false;
        }

       private static bool Judge(PlayerControl? actor, uint actorNetId, SystemTypes system, byte amount)
{
    bool isDoors = system == SystemTypes.Doors;
    bool request = system == SystemTypes.Sabotage;
    bool injected = !request && !isDoors && amount == StartAmount && IsSabotageSystem(system);
    if (!request && !injected && !isDoors) return true; // repairs, cameras, admin ...: not this wall's business

    var client = AmongUsClient.Instance;
    var ship = ShipStatus.Instance;
    if (client == null || ship == null || client.GameState != InnerNet.InnerNetClient.GameStates.Started) return true; // no ship to sabotage

        string what = isDoors
        ? $"door action ({amount & 0x3F})"
        : request
            ? $"sabotage request ({(SystemTypes)amount})"
            : $"direct {system} start packet (amount {StartAmount}, it skips the sabotage menu)";


    // ---- who claims to act?
    if (actor == null)
        return Dropped("actor-missing", $"A {what} names a player object that does not exist (net id {actorNetId}). Dropped. The sender cannot be identified.");

    if (actor.AmOwner)
        return Dropped("actor-host", $"A {what} arrived from the network claiming to be YOU. Dropped: the host never receives its own packets, so someone is acting as the host. The sender cannot be identified.");

        var data = actor.Data;
    if (data == null || data.Role == null) return true; // not synced yet: fail open

    // Clients (even impostors) NEVER send amount 128 directly to a crisis system; only the host does locally.
    if (injected)
        return Flag(actor, $"{what} sent directly from a remote client", FACViolationTier.Provable, true);

    // ---- 1. Handle SystemTypes.Doors first!
       // ---- 1. Handle SystemTypes.Doors first!
    if (isDoors)
    {
        if (GameState.SkeldIsActive || GameState.DleksIsActive || GameState.MiraHQIsActive)
            return Flag(actor, "door UpdateSystem on Skeld/Dleks/MiraHQ", FACViolationTier.Provable, true);

        // Bit 6 (0x40 = 64) = player opening a door via console/minigame (Polus/Airship/Fungle)
        if ((amount & 0x40) != 0)
            return !data.IsDead || Flag(actor, "dead player tried to open a door", FACViolationTier.Provable, true);

        if (GameState.IsHideNSeek)
            return Flag(actor, $"{what} in Hide & Seek", FACViolationTier.Provable, true);

        if (PhaseBlocksSabotage())
            return Flag(actor, $"{what} while a meeting / intro / exile screen was open", FACViolationTier.Heuristic, true);

        if (!data.Role.IsImpostor)
            return Flag(actor, $"{what} from a player who is not on the impostor team", FACViolationTier.Provable, true);

        if (data.IsDead && On(FACRpcRouterRegistry.DisableDeadSabotaging))
        {
            statDropped++;
            System.Console.WriteLine($"[FAC Anti-Sabotage]: Blocked dead impostor {data.PlayerName} from closing doors ({what}).");
            return false;
        }

        return true;
    }

    // ---- 2. States in which nobody can call a crisis sabotage
    if (GameState.IsHideNSeek)
        return Flag(actor, $"{what} in Hide & Seek, which has no sabotage", FACViolationTier.Provable, true);

    if (PhaseBlocksSabotage())
        return Flag(actor, $"{what} while a meeting / intro / exile screen was open", FACViolationTier.Heuristic, true);

    if (!data.Role.IsImpostor)
        return Flag(actor, $"{what} from a player who is not on the impostor team", FACViolationTier.Provable, true);

    if (data.IsDead && On(FACRpcRouterRegistry.DisableDeadSabotaging))
    {
        statDropped++;
        System.Console.WriteLine($"[FAC Anti-Sabotage]: Blocked dead impostor {data.PlayerName} from sabotaging ({what}).");
        return false;
    }

    // ---- 3. For actual Crisis Sabotages (Reactor, Lights, O2, Comms, Heli, Mixup):
    SystemTypes requestedCrisis = request ? (SystemTypes)amount : system;

    // Reject crises that do not exist on the active map (Reactor only exists on Skeld/Dleks/MiraHQ)
    bool invalidForMap =
        (requestedCrisis == SystemTypes.MushroomMixupSabotage && !GameState.FungleIsActive) ||
        (requestedCrisis == SystemTypes.LifeSupp && !(GameState.SkeldIsActive || GameState.DleksIsActive || GameState.MiraHQIsActive)) ||
        (requestedCrisis == SystemTypes.Laboratory && !GameState.PolusIsActive) ||
        (requestedCrisis == SystemTypes.Reactor && !(GameState.SkeldIsActive || GameState.DleksIsActive || GameState.MiraHQIsActive)) ||
        (requestedCrisis == SystemTypes.Electrical && GameState.FungleIsActive) ||
        (requestedCrisis == SystemTypes.HeliSabotage && !GameState.AirshipIsActive);

    if (invalidForMap)
        return Flag(actor, $"{what} does not exist on this map", FACViolationTier.Provable, true);

    // Crisis sabotages share SabotageSystemType.Timer on ALL maps (only Doors have per-room timers on Polus/Airship/Fungle)
    if (FACRpcRouterRegistry.SettledFor(6f) &&
        ship.Systems.TryGetValue(SystemTypes.Sabotage, out ISystemType sabotageSystem) &&
        sabotageSystem != null)
    {
        SabotageSystemType? sabotage = sabotageSystem.TryCast<SabotageSystemType>();
        if (sabotage != null)
        {
            if (IsAnyCrisisSabotageActive(ship))
            {
                if (requestedCrisis == _lastCrisisSystem &&
                    Time.realtimeSinceStartup - _lastCrisisStartedAt < CrisisDoubleClickGraceSeconds)
                    return true;

                return Flag(actor, $"{what} while another crisis sabotage is already running", FACViolationTier.Heuristic, true);
            }

            float limit = (FACEmergencyLeaverGuard.IsFirstRound ? R1CooldownSeconds : 0f) + CooldownToleranceSeconds;
            if (sabotage.Timer > limit && sabotage.Timer < 28.0f)
                return Flag(actor, $"{what} {sabotage.Timer:0.0} s before the sabotage cooldown ended", FACViolationTier.Heuristic, true);
        }
    }

    _lastCrisisStartedAt = Time.realtimeSinceStartup;
    _lastCrisisSystem = requestedCrisis;
    return true;
}

        // Read by name: a member this interop doesn't have simply answers "no" (nobody is flagged for it)
        private static bool ReadFlag(object target, string name)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                Type type = target.GetType();
                object? value = type.GetProperty(name, flags)?.GetValue(target, null) ?? type.GetField(name, flags)?.GetValue(target);
                return value is bool flag && flag;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ verdicts
        /// <summary>An attributable violation. Returns what to answer the guard: true = let the packet through, false = drop it.</summary>
        private static bool Flag(PlayerControl actor, string reason, FACViolationTier tier, bool dropAnyway)
        {
            statFlagged++;

            // what the verdict funnel would answer: allow while the tier is alert-only, drop when it enforces
            bool allow = tier == FACViolationTier.Provable ? !FACRpcRouterRegistry.EnforceProvable : !FACRpcRouterRegistry.EnforceHeuristic;

            string key = "sab|" + actor.PlayerId + "|" + (reason.Length > 48 ? reason.Substring(0, 48) : reason);
            if (FACAccountHijackShield.Due(key, RepeatSeconds))
                allow = FACRpcRouterRegistry.Report(actor, "[Anti-Invalid Sabotage]: " + reason, tier); // alarm + HUD line + log, a kick when the tier is enforced

            if (dropAnyway || !allow)
            {
                statDropped++;
                return false;
            }
            return true;
        }

        /// <summary>A packet nobody can be blamed for: dropped and alerted, never punished (the claimed owner could be an innocent).</summary>
        private static bool Dropped(string key, string message)
        {
            statDropped++;
            FACAccountHijackShield.Alert("sab-" + key, message, alarm: true);
            return false;
        }

        /// <summary>One line for /status.</summary>
        internal static string Describe(bool hostPowers)
        {
            bool on = hostPowers && FACAccountHijackShield.SabotageWallActive;
            string state = on ? "<color=#00FF00>ON</color>" : "<color=#FF5555>OFF</color>";
            if (!on) return state;

            return state + $"  ({statFlagged} violation(s), {statDropped} packet(s) dropped this session)";
        }
    }
}
