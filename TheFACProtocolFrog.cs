#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Hazel;
using UnityEngine;
using AmongUs.GameOptions;

namespace AmongUsPCMod.AntiCheat
{
    // ============================================================================
    //  PROTOCOL FROG (v3.0.0): the anti-camper
    //
    //  RULE 1 - cameras (unchanged): an ALIVE player may not open the security cameras ("1-No CAMS").
    //    The game announces the cameras with the vanilla UpdateSystem RPC for SystemTypes.Security (amount 1 = opened, 2 = closed). The host sees every
    //    one of those packets in FACGameDataGuard.InspectRpc, which calls ShouldDrop() below.
    //
    //  RULE 2 - mini-game time limit (new): nobody may stay in the Admin table, Vitals, the MiraHQ door log or the Fungle binoculars longer than
    //    cfg "MiniGameMaxSeconds" (7. Protocol Frog). Over the limit = kick, or ban when cfg "ProtocolFrogBan" is on.
    //
    //  RULE 3 - mini-game cooldown (new): after a player LEFT one of those mini-games they may not use any of them again for
    //    cfg "MiniGameCooldownSeconds". Using one inside the cooldown = kick, or ban when cfg "MiniGameCooldownBan" is on.
    //
    //  HOW THE HOST KNOWS WHO IS IN A MINI-GAME (nothing is ever sent, this is a client-only mod):
    //    * Admin table and Vitals are purely local in the vanilla game: no packet is sent when they open, so the host cannot hear about them.
    //      What it CAN see is where the player stands. A player who stands STILL within the console's usable distance for a moment is "in"
    //      the mini-game (a mini-game freezes the crewmate); the moment they move or walk away they have "left". The consoles are read from the
    //      loaded ship (MapConsole = admin table, SystemConsole classified by its mini-game: vitals / door log / binoculars).
    //    * On MiraHQ and Fungle the door log / the binoculars use the Security channel as well. There it is NOT a camera, so those packets are
    //      used as exact open / close signals for the timer instead of being punished as cameras.
    //
    //  WHAT IT CANNOT DO: "auto close the mini-game of a player who is in cooldown". Closing somebody else's mini-game needs an RPC or a movement
    //  command for another player's object; the server answers those with "Server > Client DC because Hacking" and the HOST is removed from the
    //  room (that is exactly what /fix [id] used to do). So the cooldown is enforced the only legal way: the action in cfg MiniGameCooldownBan.
    //
    //  Skipped always: ghosts, staff / global operators (IsProtectedFromPunishment), meetings, PassiveMode, non-host.
    //  Caveat (same as every GameData check): the acting netId of a packet is client supplied, a hostile client could name somebody else.
    // ============================================================================
    internal static class FACProtocolFrog
    {
        internal enum Device { Admin, Vitals, DoorLog, Binoculars }

        // ------------------------------------------------------------------ tuning
        private const byte CamerasInUse = 1;               // UpdateSystem amount while a player has the cameras open
        private const byte CamerasClosed = 2;
        private const float RepeatCooldownSeconds = 5f;    // the kick takes a moment: don't alert / punish the same player again meanwhile
        private const float SampleIntervalSeconds = 0.25f; // how often the positions are looked at
        private const float StillTolerance = 0.06f;        // moved less than this since the last sample = standing still
        private const float EnterStillSeconds = 0.75f;     // standing still this long inside a console's range = "in the mini-game"
        private const float RangeSlack = 0.2f;             // positions of remote players are interpolated: a little extra range
        private const float ViolationRepeatSeconds = 10f;

        private sealed class Spot
        {
            public Device Kind;
            public Vector2 Position;
            public float Radius;
            public string Label = "";
        }

        private sealed class Session
        {
            public Vector2 LastPosition;
            public bool HasPosition;
            public float StillSince = -1f;
            public bool InDevice;
            public bool FromSignal;          // opened by a Security packet (Mira / Fungle) instead of by standing at a console
            public Device Kind;
            public float EnteredAt;
            public bool OverTimeHandled;
            public float CooldownUntil;
            public bool WaitingToLeave;      // a cooldown violation was handled: ignore this player until they leave the console
            public float LastViolation = -100f;
        }

        private static readonly Dictionary<byte, float> lastHit = new Dictionary<byte, float>();
        private static readonly Dictionary<byte, Session> sessions = new Dictionary<byte, Session>();
        private static readonly List<Spot> spots = new List<Spot>();
        private static int spotsBuiltForShip;
        private static float nextSpotBuild;
        private static float nextSample;

        // ------------------------------------------------------------------ RULE 1 + signals: the UpdateSystem packet
        /// <summary>
        /// Called for every UpdateSystem RPC the host receives. <paramref name="sub"/> is positioned after the callId; a COPY is read here.
        /// True = illegal, drop the packet.
        /// </summary>
        internal static bool ShouldDrop(MessageReader sub, Func<uint, PlayerControl?> resolveOwner)
        {
            MessageReader? peek = null;
            try
            {
                peek = MessageReader.Get(sub);
                if (peek.ReadByte() != (byte)SystemTypes.Security) return false;

                PlayerControl? actor = resolveOwner(peek.ReadPackedUInt32());
                byte amount = peek.ReadByte();
                return Evaluate(actor, amount);
            }
            catch
            {
                return false; // fail open: never punish on a parse problem
            }
            finally
            {
                peek?.Recycle();
            }
        }

        private static bool Evaluate(PlayerControl? actor, byte amount)
        {
            if (!ExpertManagerPlugin.configProtocolFrog || ExpertManagerPlugin.PassiveMode) return false;
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return false;
            if (actor == null || actor.AmOwner || actor.Data == null) return false;
            if (ShipStatus.Instance == null || MeetingHud.Instance != null) return false;

            // MiraHQ's door log and the Fungle binoculars travel on the same Security channel but they are NOT cameras: they feed the timer
            if (GameState.MiraHQIsActive || GameState.FungleIsActive)
            {
                OnDeviceSignal(actor, amount, GameState.FungleIsActive ? Device.Binoculars : Device.DoorLog);
                return false;
            }

            if (amount != CamerasInUse) return false;                 // closing the cameras is fine
            if (actor.Data.IsDead) return false;                      // ghosts are skipped

            string friendCode = (actor.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
            if (ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, FACPlayerLookup.GetPuid(actor))) return false; // staff may look

            float now = Time.realtimeSinceStartup;
            if (lastHit.TryGetValue(actor.PlayerId, out float last) && now - last < RepeatCooldownSeconds) return true; // already handled, keep dropping
            lastHit[actor.PlayerId] = now;

            Punish(actor, "[PROTOCOL FROG]: alive player opened the security cameras", ExpertManagerPlugin.configProtocolFrogBan);
            return true;
        }

        // ------------------------------------------------------------------ shared: one place that reports and punishes
        private static void Punish(PlayerControl player, string reason, bool ban)
        {
            FACNotificationsManager.NotifyCheat(player, reason, forceban: false); // offender record + alarm + local HUD alert, no punishment yet

            var client = FACPlayerLookup.FindClient(player); // client id, not the 0..15 player slot
            if (client != null) ExpertManagerPlugin.PunishPlayer(client, reason, ban ? 0 : 1);
        }
        private static bool IsScientist(PlayerControl player)
{
    try
    {
        if (player.Data == null) return false;
        if (player.Data.RoleType == RoleTypes.Scientist) return true;
        return player.Data.Role != null && player.Data.Role.Role == RoleTypes.Scientist;
    }
    catch { return false; }
}


        private static bool IsStaff(PlayerControl player)
        {
            string friendCode = (player.Data != null ? player.Data.FriendCode ?? string.Empty : string.Empty).Trim().ToLowerInvariant();
            return ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, FACPlayerLookup.GetPuid(player));
        }

        private static bool KindEnabled(Device kind)
        {
            switch (kind)
            {
                case Device.Admin: return ExpertManagerPlugin.configFrogTrackAdmin;
                case Device.Vitals: return ExpertManagerPlugin.configFrogTrackVitals;
                case Device.DoorLog: return ExpertManagerPlugin.configFrogTrackDoorLog;
                case Device.Binoculars: return ExpertManagerPlugin.configFrogTrackBinoculars;
                default: return false;
            }
        }

        private static Session GetSession(byte playerId)
        {
            if (!sessions.TryGetValue(playerId, out Session? session))
            {
                session = new Session();
                sessions[playerId] = session;
            }
            return session;
        }

        // ------------------------------------------------------------------ RULES 2 + 3: enter / leave
        private static void Enter(PlayerControl player, Session session, Device kind, float now, float since, bool fromSignal)
        {
            if (session.InDevice || session.WaitingToLeave || !KindEnabled(kind)) return;

            float cooldown = ExpertManagerPlugin.configFrogCooldownSeconds;
            if (cooldown > 0f && now < session.CooldownUntil)
            {
                // RULE 3: back inside a mini-game while the cooldown is still running. (The mini-game cannot be closed from here, see the header.)
                session.WaitingToLeave = true;
                if (now - session.LastViolation >= ViolationRepeatSeconds)
                {
                    session.LastViolation = now;
                    if (!IsStaff(player))
                    {
                        Punish(player, $"[PROTOCOL FROG]: used the {kind} again during the mini-game cooldown ({session.CooldownUntil - now:0} s left)", ExpertManagerPlugin.configFrogCooldownBan);
                    }
                }
                return;
            }

            session.InDevice = true;
            session.FromSignal = fromSignal;
            session.Kind = kind;
            session.EnteredAt = since;
            session.OverTimeHandled = false;
        }

        private static void Leave(Session session, float now)
        {
            if (!session.InDevice) return;

            session.InDevice = false;
            session.FromSignal = false;
            session.OverTimeHandled = false;
            session.StillSince = -1f;

            float cooldown = ExpertManagerPlugin.configFrogCooldownSeconds;
            if (cooldown > 0f) session.CooldownUntil = now + cooldown;
        }

        // the exact open (1) / close (2) packet of the MiraHQ door log or the Fungle binoculars
        private static void OnDeviceSignal(PlayerControl actor, byte amount, Device kind)
        {
            if (actor.Data == null || actor.Data.IsDead) return;
            if (FACGameModes.RelaxCamperRules) return; // Hide & Seek / Shift & Seek: hiders stand still on purpose

            float now = Time.realtimeSinceStartup;
            Session session = GetSession(actor.PlayerId);

            if (amount == CamerasInUse)
            {
                Enter(actor, session, kind, now, now, fromSignal: true);
            }
            else if (amount == CamerasClosed)
            {
                Leave(session, now);
                session.WaitingToLeave = false;
            }
        }

        // ------------------------------------------------------------------ the heartbeat (FACPluginTick, every frame; samples 4 times a second)
        internal static void Tick()
        {
            var client = AmongUsClient.Instance;
            if (client == null || !client.AmHost || !ExpertManagerPlugin.configProtocolFrog || ExpertManagerPlugin.PassiveMode) return;

            // Hide & Seek / Shift & Seek: hiders legitimately stand still next to consoles for minutes, so the mini-game timer and cooldown rules
            // (RULES 2 + 3) stand down for the round. RULE 1 (an alive player opening the cameras) stays on.
            if (FACGameModes.RelaxCamperRules)
            {
                if (sessions.Count > 0) sessions.Clear();
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (now < nextSample) return;
            nextSample = now + SampleIntervalSeconds;

            // a live round only; meetings / cutscenes restart everything (everybody is teleported, nobody is "in" a mini-game afterwards)
            if (client.GameState != InnerNet.InnerNetClient.GameStates.Started || ShipStatus.Instance == null) return;
            if (MeetingHud.Instance != null || IntroCutscene.Instance != null || ExileController.Instance != null)
            {
                sessions.Clear();
                return;
            }

            EnsureSpots(now);

            var present = new HashSet<byte>();
            var players = PlayerControl.AllPlayerControls;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerControl? player = players[i];
                if (player == null || player.Data == null || player.AmOwner || player.Data.Disconnected) continue;

                byte id = player.PlayerId;
                present.Add(id);

                if (player.Data.IsDead)
                {
                    sessions.Remove(id);
                    continue;
                }

                SamplePlayer(player, GetSession(id), now);
            }

            // players that left the room
            if (sessions.Count > present.Count)
            {
                var gone = new List<byte>();
                foreach (byte id in sessions.Keys)
                {
                    if (!present.Contains(id)) gone.Add(id);
                }
                foreach (byte id in gone) sessions.Remove(id);
            }
        }

        private static void SamplePlayer(PlayerControl player, Session session, float now)
        {
            Vector2 position = player.GetTruePosition();
            bool moved = !session.HasPosition || Vector2.Distance(position, session.LastPosition) > StillTolerance;
            session.LastPosition = position;
            session.HasPosition = true;

            // vents / ladders / platforms move a player through the ship: they are never "standing at a console"
            if (player.inVent || player.walkingToVent || player.onLadder || player.inMovingPlat) moved = true;

            Spot? spot = moved ? null : FindSpot(position);
            // Scientists have a portable Vitals tablet; never count physical Vitals consoles against them

if (spot != null && spot.Kind == Device.Vitals && IsScientist(player))
{
    spot = null;
}

            if (session.InDevice)
            {
                // left = moved, or (no packet told us about it) no console in range any more
                if (moved || (!session.FromSignal && spot == null))
                {
                    Leave(session, now);
                }
                else if (!session.OverTimeHandled && now - session.EnteredAt > ExpertManagerPlugin.configFrogMaxSeconds)
                {
                    session.OverTimeHandled = true;
                    if (!IsStaff(player))
                    {
                        Punish(player, $"[PROTOCOL FROG]: stayed in the {session.Kind} for more than {ExpertManagerPlugin.configFrogMaxSeconds:0} s", ExpertManagerPlugin.configProtocolFrogBan);
                    }
                }
                return;
            }

            if (spot == null)
            {
                // away from every console: the player is free again
                session.StillSince = -1f;
                session.WaitingToLeave = false;
                return;
            }

            if (!KindEnabled(spot.Kind)) return;

            if (session.StillSince < 0f) session.StillSince = now;
            if (now - session.StillSince >= EnterStillSeconds)
            {
                Enter(player, session, spot.Kind, now, session.StillSince, fromSignal: false);
            }
        }

        private static Spot? FindSpot(Vector2 position)
        {
            Spot? best = null;
            float bestDistance = float.MaxValue;
            foreach (Spot spot in spots)
            {
                float distance = Vector2.Distance(position, spot.Position);
                if (distance <= spot.Radius + RangeSlack && distance < bestDistance)
                {
                    best = spot;
                    bestDistance = distance;
                }
            }
            return best;
        }

        // ------------------------------------------------------------------ the console list of the loaded ship
        private static void EnsureSpots(float now)
        {
            var ship = ShipStatus.Instance;
            if (ship == null) return;

            int shipId = ship.GetInstanceID();
            if (spotsBuiltForShip == shipId && spots.Count > 0) return;
            if (spotsBuiltForShip == shipId && now < nextSpotBuild) return; // nothing found yet: look again every 5 s

            spotsBuiltForShip = shipId;
            nextSpotBuild = now + 5f;
            spots.Clear();

            try
            {
                foreach (var console in FACIl2Cpp.GetChildren<MapConsole>(ship, true))
                {
                    if (console == null || !console.gameObject.activeInHierarchy) continue;
                    AddSpot(Device.Admin, console.transform.position, console.UsableDistance, "MapConsole " + console.gameObject.name);
                }

                var unknown = new List<string>();
                foreach (var console in FACIl2Cpp.GetChildren<SystemConsole>(ship, true))
                {
                    if (console == null || !console.gameObject.activeInHierarchy) continue;

                    string description = DescribeConsole(console);
                    Device? kind = Classify(description);
                    if (kind.HasValue) AddSpot(kind.Value, console.transform.position, console.UsableDistance, description);
                    else if (unknown.Count < 12) unknown.Add(description);
                }

                var log = new StringBuilder($"[FAC FROG]: watching {spots.Count} mini-game console(s) on this map:");
                foreach (Spot spot in spots) log.Append($"\n   {spot.Kind} at ({spot.Position.x:0.0}, {spot.Position.y:0.0}) range {spot.Radius:0.0}  <- {spot.Label}");
                if (unknown.Count > 0) log.Append("\n   other consoles (not watched): " + string.Join(" | ", unknown));
                System.Console.WriteLine(log.ToString());
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC FROG]: could not read the consoles of this map: " + ex.Message);
            }
        }

        private static void AddSpot(Device kind, Vector3 position, float usableDistance, string label)
        {
            Vector2 flat = new Vector2(position.x, position.y);

            // several consoles of the same kind on one spot (Polus has two admin tables ...): one is enough
            foreach (Spot other in spots)
            {
                if (other.Kind == kind && Vector2.Distance(other.Position, flat) < 0.5f) return;
            }

            spots.Add(new Spot
            {
                Kind = kind,
                Position = flat,
                Radius = Mathf.Clamp(usableDistance > 0.1f ? usableDistance : 1f, 0.5f, 3f),
                Label = label
            });
        }

        // the object's name + the mini-game it opens (the prefab's name and its class, "Name (ClassName)" is what Unity's ToString gives)
        private static string DescribeConsole(SystemConsole console)
        {
            string text = console.gameObject.name;
            try
            {
                var prefab = console.MinigamePrefab;
                if (prefab != null) text += " / " + prefab.name + " / " + prefab.ToString();
            }
            catch { }
            return text;
        }

        private static Device? Classify(string description)
        {
            string lower = description.ToLowerInvariant();

            if (lower.Contains("vital")) return Device.Vitals;
            if (lower.Contains("binocular") || lower.Contains("lookout")) return Device.Binoculars;
            if (lower.Contains("securitylog") || lower.Contains("doorlog") || lower.Contains("door log")) return Device.DoorLog;

            // the Fungle's cameras ARE the binoculars; everywhere else a surveillance mini-game is a camera and belongs to RULE 1
            if (lower.Contains("surveillance") || lower.Contains("camera"))
            {
                return GameState.FungleIsActive ? Device.Binoculars : (Device?)null;
            }

            return null;
        }

        internal static void Reset()
        {
            lastHit.Clear();
            sessions.Clear();
            spots.Clear();
            spotsBuiltForShip = 0;
        }
    }
}
