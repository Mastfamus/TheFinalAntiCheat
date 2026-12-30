#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{

// ============================================================================
    //  THE FAC PHYSICS SHIELD (v4.0.0): anti-noclip
    //
    //  Why v3.0.0 collected samples but could still never report anybody ("0 wall crossings seen"):
    //    1. THICK WALLS WERE INVISIBLE. A crossing only counted when BOTH ends of a 0.05 s step were in free space (a ray between two points crosses a
    //       thin wall once). A wall collider has a thickness: a noclipper walking through it (about 0.12 units per step) puts one or more samples INSIDE
    //       the collider, and every sample that touched the inside was skipped, so only a wall thinner than one step could ever be counted.
    //       Now the last sample that was in FREE space is the anchor: while the player is inside a solid the anchor stays put, and the moment he comes out
    //       the other side the segment anchor -> exit point is tested (and then confirmed 0.5 s later, as before).
    //    2. THE "HELD BACK BY A WALL" EVIDENCE WAS PERMANENTLY OFF. It read CustomNetworkTransform.targetSyncPosition, which the 2026.9.29 interop does not have
    //       (the /apiscan snapshot lists lastPosition, lastPosSent, incomingPosQueue, tempSnapPosition ...): the summary said "network position NOT available".
    //       The game now keeps the positions it received in incomingPosQueue and the remote copy walks towards the HEAD of that queue. When this client's copy
    //       collides with the wall, the head stays behind the wall while the copy is pressed against it and the queue backs up. That head (Queue.Count / Queue.Peek,
    //       read by name, nothing is dequeued) is the "network position" now. The old targetSyncPosition member is still tried first for older interops.
    //    3. A JUMP THROUGH A WALL WAS SWALLOWED. A step longer than 1.5 units is a teleport (spawn, snap, vent exit) and only re-bases. A copy that was held back by a
    //       wall is snapped by the game across it once the queue is too long, and that snap is exactly such a step. A jump that comes right after a held-back
    //       episode and whose line crosses a wall is now counted.
    //    4. NOTHING TOLD US WHETHER THE WALL TEST SEES WALLS AT ALL. On the first judged sample of every round a self-test casts 8 long rays from the local
    //       player (PhysicsHelpers.AnythingBetween and Physics2D.Linecast side by side). If the game's helper sees nothing while Linecast does, the shield
    //       switches to Linecast by itself and says so. The round summary prints the result.
    //  Also new: a remote player whose CustomNetworkTransform is paused (ladder, vent, Fungle zipline: scripted movement that can pass over cliffs) is never judged.
    //
    //  What it does (every client watches every other player; only the HOST punishes, everybody else just gets the alert):
    //    * Wall test = the GAME'S OWN helper PhysicsHelpers.AnythingBetween(from, to, mask, useTriggers: false), the call the game uses for kill range and
    //      vision (mask = layers "Ship" + "Objects"). If that call throws (or the self-test shows it blind), Physics2D.Linecast takes over.
    //    * Evidence 1, CROSSING: the player's feet point (GetTruePosition, 20 samples per second) went from free space, possibly through the inside of a solid
    //      collider (at most MaxInsideSeconds), to free space again with a wall between the two free points. It only counts as a strike when the player is STILL on
    //      the far side half a second later (a wall that is crossed and bounced back from, e.g. a sync overshoot, is not a violation).
    //    * Evidence 2, HELD BACK: the next position the network gave this player lies behind a wall relative to his copy, and the queue is backing up, for
    //      BlockedSeconds. One strike per episode.
    //    * 3 strikes inside 20 s = NotifyCheat (alarm + HUD alert + log) and, on the host, ExpertManagerPlugin.PunishPlayer (a KICK: immune list, PassiveMode,
    //      logging are handled there).
    //    * A sample is never judged while the player is in a vent, on a ladder / moving platform, shapeshifting, in a custom animation, paused, in a meeting or
    //      cutscene, a ghost, or right after any of those / a teleport.
    //    * Nothing is silent: exceptions are printed once, every strike is printed, and at the end of a match one summary line says how many samples / crossings /
    //      held-back episodes / reports there were. "0 samples" means the shield never ran, "samples but 0 crossings" with a failed self-test means the walls are
    //      not being hit by the test, "samples but 0 crossings" with a passed self-test means nobody walked through a wall.
    //  Switches: cfg "BlockNoclip", /toggle ac, PassiveMode (host punishment only). Client-only: nothing is sent, no RPC of any kind leaves this file.
    // ============================================================================
    [HarmonyPatch]
    public static class TheFACPhysicsShield
    {
     
       
        private sealed class WalkState
        {
            public int OwnerId;
            public Vector2 LastPosition;
            public bool HasPosition;
            public float NextSample;
            public float IgnoreUntil;

            public Vector2 LastFree;
            public bool HasFree;
            public float InsideSince = -1f;

            public bool HasPending;
            public float LastSampleAt;
            public int SpeedStreak;
            public int SpeedStrikes;

            public Vector2 PendingFrom;
            public float PendingAt;

            public float BlockedSince = -1f;
            public bool BlockedStruck;

            public float WindowStart;
            public int Strikes;
            public float LastAlert = -100f;
        }

        private static readonly Dictionary<byte, WalkState> states = new Dictionary<byte, WalkState>();
        private static readonly HashSet<string> warned = new HashSet<string>();

        private const float SampleSeconds = 0.05f;
        private const float MaxStepForCheck = 1.5f;
        private const float MinStepForCheck = 0.01f;
        private const float ConfirmAfterSeconds = 0.45f;
        private const float MaxInsideSeconds = 3.0f;
        private const int StrikesNeeded = 3;
        private const float StrikeWindowSeconds = 20f;
        private const float SettleAfterSpecialStateSeconds = 3.0f;
        private const float SettleAfterTeleportSeconds = 0.5f;
        private const float AlertCooldownSeconds = 10f;
        private const float BlockedMinGap = 0.25f;
        private const float BlockedSeconds = 0.45f;

        private const int SelfTestRays = 8;
        private const float SelfTestDistance = 60f;
        private const float InsideProbeDepth = 0.03f;

        private static int wallMask = -1;
        private static bool helperBroken;
        private static bool selfTestDone;
        private static string selfTestResult = "not run";

        private static int statSamples;
        private static int statInside;
        private static int statTeleports;
        private static int statPausedSkips;
        private static int statCrossings;
        private static int statConfirmed;
        private static int statBlocked;
        private static int statSnapped;
        private static int statReports;
        private static int statQueuePeak;
        private const float JoinSpawnGraceSeconds = 3.0f;


        private static void Log(string message) => System.Console.WriteLine("[The FAC Physics]: " + message);

        private static void Warn(string key, string message)
        {
            lock (warned)
            {
                if (!warned.Add(key)) return;
            }
            Log(message);
        }

        private static int ResolveWallMask()
        {
            if (wallMask >= 0) return wallMask;

            wallMask = FACIl2Cpp.GetLayerMask("Ship", "Objects");
            if (wallMask == 0)
                Log("the physics layers 'Ship' / 'Objects' were not found: anti-noclip shield is OFF.");
            else
                Log($"anti-noclip armed: wall mask {wallMask}, {StrikesNeeded} violations within {StrikeWindowSeconds:0} s = report.");
            return wallMask;
        }

        private static bool WallBetweenLinecast(Vector2 from, Vector2 to, int mask)
        {
            RaycastHit2D hit = Physics2D.Linecast(from, to, mask);
            return hit.collider != null && !hit.collider.isTrigger;
        }

        private static bool WallBetween(Vector2 from, Vector2 to, int mask)
        {
            if (!helperBroken)
            {
                try
                {
                    return PhysicsHelpers.AnythingBetween(from, to, mask, false);
                }
                catch (Exception ex)
                {
                    helperBroken = true;
                    Warn("helper", "PhysicsHelpers.AnythingBetween failed (" + ex.Message + "), using Physics2D.Linecast.");
                }
            }
            return WallBetweenLinecast(from, to, mask);
        }

        private static bool InsideSolid(Vector2 point, int mask)
        {
            return WallBetween(point, point + new Vector2(0.0001f, 0f), mask);
        }

        private static void RunSelfTestOnce(int mask)
        {
            if (selfTestDone) return;
            var local = PlayerControl.LocalPlayer;
            if (local == null) return;
            selfTestDone = true;

            try
            {
                Vector2 origin = local.GetTruePosition();
                int helperHits = 0, lineHits = 0, probes = 0, probeInside = 0;
                bool helperThrew = false;

                for (int i = 0; i < SelfTestRays; i++)
                {
                    float angle = i * (Mathf.PI * 2f / SelfTestRays);
                    Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    Vector2 target = origin + direction * SelfTestDistance;

                    try { if (PhysicsHelpers.AnythingBetween(origin, target, mask, false)) helperHits++; }
                    catch { helperThrew = true; }

                    RaycastHit2D hit = Physics2D.Linecast(origin, target, mask);
                    if (hit.collider != null && !hit.collider.isTrigger)
                    {
                        lineHits++;
                        probes++;
                        if (InsideSolid(hit.point + direction * InsideProbeDepth, mask)) probeInside++;
                    }
                }

                if (helperThrew || (helperHits == 0 && lineHits > 0))
                    helperBroken = true;

                selfTestResult = $"{(helperBroken ? lineHits : helperHits)}/{SelfTestRays} rays hit a wall, {probeInside}/{probes} probes inside solid";
                Log("self-test: " + selfTestResult + ", wall test: " + (helperBroken ? "Physics2D.Linecast" : "PhysicsHelpers.AnythingBetween") + ".");
            }
            catch (Exception ex)
            {
                selfTestResult = "failed: " + ex.Message;
            }
        }

        private static readonly string[] ZiplineFlagNames = { "onZipline", "OnZipline", "inZipline", "isOnZipline", "usingZipline" };
        private static PropertyInfo[]? ziplineFlags;

        private static bool OnZipline(PlayerControl player)
        {
            try
            {
                if (ziplineFlags == null)
                {
                    var found = new List<PropertyInfo>();
                    foreach (string name in ZiplineFlagNames)
                    {
                        PropertyInfo? property = typeof(PlayerControl).GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (property != null && property.CanRead && property.PropertyType == typeof(bool)) found.Add(property);
                    }
                    ziplineFlags = found.ToArray();
                }

                foreach (PropertyInfo property in ziplineFlags)
                {
                    if (property.GetValue(player, null) is bool active && active) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool NetTransformPaused(PlayerControl player)
        {
            try
            {
                var net = player.NetTransform;
                return net != null && net.isPaused;
            }
            catch { return false; }
        }

        private static bool InSpecialState(PlayerControl player)
        {
            if (player.inVent || player.walkingToVent || player.onLadder || player.inMovingPlat || player.shapeshifting) return true;

            try
            {
                var physics = player.MyPhysics;
                if (physics != null && physics.DoingCustomAnimation) return true;
            }
            catch { }

            if (NetTransformPaused(player))
            {
                statPausedSkips++;
                return true;
            }

            return OnZipline(player);
        }

        private static void Rebase(WalkState state, float now, float settleSeconds)
        {
            state.HasPosition = false;
            state.HasFree = false;
            state.InsideSince = -1f;
            state.HasPending = false;
            state.BlockedSince = -1f;
            state.BlockedStruck = false;
            state.IgnoreUntil = Math.Max(state.IgnoreUntil, now + settleSeconds);
        }

        /// <summary>
        /// Directly reads CustomNetworkTransform.lastPosition and incomingPosQueue.Count using native 2026.12.1 IL2CPP properties
        /// (avoids broken reflection unboxing on Il2CppSystem.Collections.Generic.Queue&lt;Vector2&gt;).
        /// </summary>
        private static bool TryReadNetworkPoint(PlayerControl player, out Vector2 point, out int queued)
        {
            point = default;
            queued = 0;

            try
            {
                var net = player.NetTransform;
                if (net == null) return false;

                var q = net.incomingPosQueue;
                queued = q != null ? q.Count : 0;
                if (queued > statQueuePeak) statQueuePeak = queued;

                // In 2026.12.1, net.lastPosition holds the latest deserialized network position (even when the local Rigidbody2D is stuck on a wall)
                point = net.lastPosition;
                return point != Vector2.zero;
            }
            catch
            {
                return false;
            }
        }

                private static float GetExpectedMaxSpeed()
        {
            float speedMod = 1f;
            try
            {
                if (GameOptionsManager.Instance != null && GameOptionsManager.Instance.CurrentGameOptions != null)
                {
                    float mod = GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.PlayerSpeedMod);
                    if (mod > 0.1f) speedMod = mod;
                }
            }
            catch { }

            float sensitivity = Mathf.Clamp(ExpertManagerPlugin.SpeedHackSensitivity, 1.25f, 5.0f);
            return 2.5f * speedMod * sensitivity;
        }

        private static void CheckSpeedHack(PlayerControl player, WalkState state, float step, float dt, float now)
        {
            if (!ExpertManagerPlugin.KickOnSpeedHack || dt <= 0.01f) return;
            if (dt > 0.25f)
            {
                state.SpeedStreak = 0;
                return;
            }

            if (TryReadNetworkPoint(player, out _, out int queued) && queued > 2)
            {
                state.SpeedStreak = 0;
                return;
            }

            float speed = step / dt;
            float maxAllowed = GetExpectedMaxSpeed();
            if (speed > maxAllowed)
            {
                state.SpeedStreak++;
                if (state.SpeedStreak >= 8)
                {
                    state.SpeedStreak = 0;
                    state.SpeedStrikes++;
                    Log($"speed evidence {state.SpeedStrikes}/{StrikesNeeded}: {speed:0.0} u/s > {maxAllowed:0.0} u/s - {FACNotificationsManager.DescribeOffender(player)}");
                    if (state.SpeedStrikes >= StrikesNeeded)
                    {
                        state.SpeedStrikes = 0;
                        ReportNoclip(player, state, $"sustained speed hack ({speed:0.0} u/s > {maxAllowed:0.0} u/s)", now);
                    }
                }
            }
            else
            {
                state.SpeedStreak = 0;
            }
        }

        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.FixedUpdate))]
[HarmonyPostfix]
public static void OnFixedUpdate_Postfix(global::PlayerControl __instance)
{
    if (!TheFACMenuControls.AntiCheatActive || (!ExpertManagerPlugin.BlockNoclip && !ExpertManagerPlugin.KickOnSpeedHack)) return;
    if (__instance == null || __instance.AmOwner || __instance.Data == null) return;
    if (AmongUsPCMod.AntiCheat.FACStateValidationCore.IsModdedCompatibilityActive()) return;

    // Allow monitoring in both pre-game lobbies and active gameplay
    bool inLobby = GameState.IsLobby && LobbyBehaviour.Instance != null;
    if (!inLobby && !GameState.IsInGamePlay) return;

    try
    {
        float now = Time.realtimeSinceStartup;
        if (now < roundGraceUntil)
        {
            states.Clear();
            return;
        }

        byte playerId = __instance.PlayerId;

        if (__instance.Data.IsDead || __instance.Data.Disconnected)
        {
            states.Remove(playerId);
            return;
        }

          if (!states.TryGetValue(playerId, out WalkState? state) || state.OwnerId != __instance.OwnerId)
        {
            state = new WalkState
            {
                OwnerId = __instance.OwnerId,
                IgnoreUntil = now + JoinSpawnGraceSeconds
            };
            states[playerId] = state;
            return;
        }


        // GameState.IsInIntro is already excluded by IsInGamePlay, so only check meetings/exile/special states
        bool cutscene = GameState.IsMeeting || ExileController.Instance != null;
        if (cutscene || InSpecialState(__instance))
        {
            Rebase(state, now, SettleAfterSpecialStateSeconds);
            return;
        }

                if (now < state.NextSample) return;
                state.NextSample = now + SampleSeconds;

                Vector2 current = __instance.GetTruePosition();
                if (!state.HasPosition || now < state.IgnoreUntil)
                {
                    state.LastPosition = current;
                    state.LastSampleAt = now;
                    state.HasPosition = true;
                    state.HasFree = false;
                    state.InsideSince = -1f;
                    state.SpeedStreak = 0;
                    return;
                }

                int mask = ResolveWallMask();
                if (mask == 0) return;
                RunSelfTestOnce(mask);

                Vector2 last = state.LastPosition;
                float dt = now - state.LastSampleAt;
                state.LastPosition = current;
                state.LastSampleAt = now;
                statSamples++;

                float step = Vector2.Distance(last, current);
                if (step > MaxStepForCheck)
                {
                    statTeleports++;
                    bool jumpedThroughWall = !InsideSolid(last, mask) && !InsideSolid(current, mask) && WallBetween(last, current, mask);
                    Rebase(state, now, SettleAfterTeleportSeconds);
                    if (jumpedThroughWall && ExpertManagerPlugin.BlockNoclip)
                    {
                        statSnapped++;
                        AddStrike(__instance, state, now, "snapped across a solid wall");
                    }
                    return;
                }

                CheckSpeedHack(__instance, state, step, dt, now);

                if (!ExpertManagerPlugin.BlockNoclip) return;

                bool moved = step >= MinStepForCheck;
                bool needInsideTest = moved || state.HasPending || state.InsideSince >= 0f || !state.HasFree;
                bool insideNow = needInsideTest && InsideSolid(current, mask);

                if (state.HasPending && now - state.PendingAt >= ConfirmAfterSeconds)
                {
                    state.HasPending = false;
                    if (!insideNow && WallBetween(state.PendingFrom, current, mask))
                    {
                        statConfirmed++;
                        AddStrike(__instance, state, now, "crossed a solid wall and stayed on the other side");
                    }
                }

                if (insideNow)
                {
                    statInside++;
                    if (state.InsideSince < 0f) state.InsideSince = now;
                }
                else
                {
                    bool emerged = state.InsideSince >= 0f;
                    float insideFor = emerged ? now - state.InsideSince : 0f;
                    state.InsideSince = -1f;

                    if (state.HasFree && !state.HasPending && (emerged || moved) && (!emerged || insideFor <= MaxInsideSeconds)
                        && Vector2.Distance(state.LastFree, current) >= 0.35f
                        && WallBetween(state.LastFree, current, mask))
                    {
                        statCrossings++;
                        state.HasPending = true;
                        state.PendingFrom = state.LastFree;
                        state.PendingAt = now;
                    }

                    state.LastFree = current;
                    state.HasFree = true;
                }

                CheckBlocked(__instance, state, current, insideNow, now, mask);
            }
            catch (Exception ex)
            {
                Warn("tick-" + ex.GetType().Name, "the check threw " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void ClearBlocked(WalkState state)
        {
            state.BlockedSince = -1f;
            state.BlockedStruck = false;
        }

        private static void CheckBlocked(PlayerControl player, WalkState state, Vector2 current, bool insideNow, float now, int mask)
        {
            if (insideNow)
            {
                ClearBlocked(state);
                return;
            }

            if (!TryReadNetworkPoint(player, out Vector2 target, out _))
            {
                ClearBlocked(state);
                return;
            }

            Vector2 offset = current - (Vector2)player.transform.position;
            Vector2 networkPoint = target + offset;

            bool behindWall = Vector2.Distance(current, networkPoint) >= BlockedMinGap
                && !InsideSolid(networkPoint, mask)
                && WallBetween(current, networkPoint, mask);

            if (!behindWall)
            {
                ClearBlocked(state);
                return;
            }

            if (state.BlockedSince < 0f)
            {
                state.BlockedSince = now;
            }
            else if (!state.BlockedStruck && now - state.BlockedSince >= BlockedSeconds)
            {
                state.BlockedStruck = true;
                statBlocked++;
                AddStrike(player, state, now, "network position moved behind a solid wall while copy was blocked");
            }
        }

        private static void AddStrike(PlayerControl player, WalkState state, float now, string evidence)
        {
            if (now - state.WindowStart > StrikeWindowSeconds)
            {
                state.WindowStart = now;
                state.Strikes = 0;
            }
            state.Strikes++;

            Log($"noclip evidence {state.Strikes}/{StrikesNeeded}: {evidence} - {FACNotificationsManager.DescribeOffender(player)}");
            if (state.Strikes < StrikesNeeded) return;

            state.Strikes = 0;
            state.WindowStart = now;
            ReportNoclip(player, state, evidence, now);
        }

        private static void ReportNoclip(PlayerControl player, WalkState state, string evidence, float now)
        {
            if (now - state.LastAlert < AlertCooldownSeconds) return;
            state.LastAlert = now;
            statReports++;

            string reason = $"Noclip: {StrikesNeeded} wall violations within {StrikeWindowSeconds:0} s (last: {evidence})";
            Log($"{reason} - {FACNotificationsManager.DescribeOffender(player)}");

            FACNotificationsManager.NotifyCheat(player, reason, forceban: false);
                       if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost)
            {
                var client = FACPlayerLookup.FindClient(player);
                if (client != null) ExpertManagerPlugin.PunishPlayer(client, "[THE FAC PHYSICS SHIELD]: " + reason, 1);
                states.Remove(player.PlayerId);
            }
        }

        internal static bool RunTestCheatProbe(out string detail)
        {
            int mask = ResolveWallMask();
            if (mask == 0)
            {
                detail = "wallMask=0 (layers missing)";
                return false;
            }
            selfTestDone = false;
            RunSelfTestOnce(mask);
            detail = selfTestResult;
            return selfTestResult.Contains("rays hit a wall") && !selfTestResult.StartsWith("0/");
        }

        public static void FlushPhysicsMatrix()
        {
            if (statSamples == 0)
            {
                Log($"round summary: 0 samples ({statPausedSkips} skipped as paused). Check BlockNoclip setting and /toggle ac.");
            }
            else
            {
                Log($"round summary: {statSamples} samples ({statInside} inside, {statTeleports} snaps, {statPausedSkips} paused), "
                    + $"{statCrossings} crossings ({statConfirmed} confirmed), {statBlocked} behind-wall episodes, {statSnapped} wall snaps, {statReports} report(s); "
                    + $"wall test: {(helperBroken ? "Physics2D.Linecast" : "PhysicsHelpers.AnythingBetween")}; self-test: {selfTestResult}.");
            }

            states.Clear();
            selfTestDone = false;
            ResetCounters();
        }

        private static void ResetCounters()
        {
            statSamples = 0;
            statInside = 0;
            statTeleports = 0;
            statPausedSkips = 0;
            statCrossings = 0;
            statConfirmed = 0;
            statBlocked = 0;
            statSnapped = 0;
            statReports = 0;
            statQueuePeak = 0;
        }

       
private static float roundGraceUntil;

// Update OnRoundBegin (and also call on LobbyBehaviour.Start):
[HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
[HarmonyPostfix]
public static void OnRoundBegin()
{
    states.Clear();
    selfTestDone = false;
    ResetCounters();
    roundGraceUntil = Time.realtimeSinceStartup + 30f;
}

[HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
[HarmonyPostfix]
public static void OnLobbyBegin()
{
    states.Clear();
    selfTestDone = false;
    ResetCounters();
    roundGraceUntil = Time.realtimeSinceStartup + 10f;
}

    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameEnd))]
    public class FACPhysicsResetPatch
    {
        public static void Postfix()
        {
            TheFACPhysicsShield.FlushPhysicsMatrix();
        }
    }
}


