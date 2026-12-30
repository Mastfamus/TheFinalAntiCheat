#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC BLACKSCREEN GUARD (v1.0.0): the safety net that saves the lobby
    //
    //  Problem: a round that never finishes loading leaves the host on a black screen while the other players time out and disconnect.
    //  What it does: while the HOST is in a started match it watches for a CRITICAL FAILURE and, when one is confirmed, runs the same vanilla end-of-match
    //  call as the /end command (FACHostActions.EndMatch -> GameManager.RpcEndGame), so everybody is sent back to the lobby instead of being lost.
    //
    //  A black screen can't be read from the game directly, so the guard watches what causes it and what it looks like from the host's side:
    //    1. SHIP NEVER LOADED   the match has been "Started" for ShipLoadTimeoutSeconds and ShipStatus does not exist.
    //    2. INTRO STUCK         the role-reveal cutscene has been on screen for IntroTimeoutSeconds (a normal intro takes about 10 s).
    //    3. NO LOCAL PLAYER     the ship exists but the host's own player object / data is missing for 15 s.
    //    4. MASS LEAVE          at least half of the players (and at least 2) dropped within 10 s during the first 90 s of the match.
    //  Any of them = critical failure. Nothing else triggers it: a normal match, a meeting, a lobby, a client, PassiveMode and free play are never touched.
    //
    //  Safety rules:
    //    * HOST only, online game only, never in PassiveMode (ending a match needs host authority).
    //    * Only the vanilla end-game call leaves the machine (the same one /end and the auto "end match" use). No custom RPC.
    //    * At most MaxAttempts tries per match, RetrySeconds apart, then it gives up and says so (it never loops).
    //    * Every trigger writes a diagnostic line (state of the ship / intro / local player / players) to the console and SecretMatchLogs.txt so the
    //      real cause of the black screen can be found from the log afterwards.
    //  cfg "9. Safety Net": AutoEndOnBlackscreen, ShipLoadTimeoutSeconds, IntroTimeoutSeconds.
    //  Other modules that detect a failure of their own can call ReportCriticalFailure("why").
    // ============================================================================
    internal static class FACBlackscreenGuard
    {
        private const string Section = "9. Safety Net";

        internal static ConfigEntry<bool>? Enabled;
        internal static ConfigEntry<int>? ShipLoadTimeoutSeconds;
        internal static ConfigEntry<int>? IntroTimeoutSeconds;

        private const float SampleSeconds = 0.5f;
        private const float LocalPlayerTimeoutSeconds = 15f;
        private const float StartupWindowSeconds = 90f;    // mass leave only counts this long after the match started
        private const float MassLeaveWindowSeconds = 10f;
        private const float RetrySeconds = 15f;
        private const int MaxAttempts = 3;

        private static float startedAt = -1f;
        private static float introSince = -1f;
        private static float noPlayerSince = -1f;
        private static float nextSample;
        private static float lastAttempt = -100f;
        private static int attempts;
        private static bool gaveUp;
        private static readonly Queue<KeyValuePair<float, int>> clientHistory = new Queue<KeyValuePair<float, int>>();

        internal static bool IsEnabled => Enabled == null || Enabled.Value;

        internal static void InitConfig(ConfigFile config)
        {
            if (config == null) return;
            Enabled = config.Bind(Section, "AutoEndOnBlackscreen", true, "True = when the host's round never finishes loading (black screen) the Anti-Cheat ends the match with the vanilla /end call so the lobby is saved. Host only, off in PassiveMode.");
            ShipLoadTimeoutSeconds = config.Bind(Section, "ShipLoadTimeoutSeconds", 15 , "Seconds a started match may go without a loaded ship before it counts as a black screen (10-120). Raise it for slow phones.");
            IntroTimeoutSeconds = config.Bind(Section, "IntroTimeoutSeconds", 30, "Seconds the role-reveal cutscene may stay on screen before it counts as stuck (15-120).");
        }

        private static float ShipTimeout => Mathf.Clamp(ShipLoadTimeoutSeconds != null ? ShipLoadTimeoutSeconds.Value : 30, 10, 120);
        private static float IntroTimeout => Mathf.Clamp(IntroTimeoutSeconds != null ? IntroTimeoutSeconds.Value : 30, 15, 120);

        private static void ResetWatch()
        {
            startedAt = -1f;
            introSince = -1f;
            noPlayerSince = -1f;
            attempts = 0;
            gaveUp = false;
            if (clientHistory.Count > 0) clientHistory.Clear();
        }

        // ------------------------------------------------------------------ the heartbeat (FACPluginTick, every frame; samples twice a second)
        private static float unfreezeGraceUntil = 0f;
       internal static void Tick()
{
    var client = AmongUsClient.Instance;
if (client == null || !client.AmHost || ExpertManagerPlugin.PassiveMode || !IsEnabled || !GameState.IsOnlineGame)
{
    ResetWatch();
    return;
}
    float now = Time.realtimeSinceStartup;

    // Alt-Tab / OS freeze recovery: give the network 5s to settle before judging blackscreens
    if (Time.unscaledDeltaTime > 1.5f)
    {
        unfreezeGraceUntil = now + 5f;
        introSince = -1f;
        noPlayerSince = -1f;
        clientHistory.Clear();
        return;
    }
    if (now < unfreezeGraceUntil) return;

    if (now < nextSample) return;
    nextSample = now + SampleSeconds;

    if (client.GameState != InnerNetClient.GameStates.Started || client.ClientId < 0)
{
    ResetWatch();
    return;
}

    if (startedAt < 0f)
    {
        startedAt = now;
        clientHistory.Clear();
    }
    float sinceStart = now - startedAt;

    bool shipLoaded = ShipStatus.Instance != null;
    bool introShowing = IntroCutscene.Instance != null;
    var local = PlayerControl.LocalPlayer;
    bool localReady = local != null && local.Data != null;

    string? failure = null;

    // 1) the ship never loaded
    if (!shipLoaded && sinceStart > ShipTimeout)
        failure = $"the ship was not loaded {sinceStart:0} s after the match started (limit {ShipTimeout:0} s)";

    // 2) the intro cutscene is stuck
    if (introShowing)
    {
        if (introSince < 0f) introSince = now;
        else if (failure == null && now - introSince > IntroTimeout)
            failure = $"the intro cutscene has been on screen for {now - introSince:0} s (limit {IntroTimeout:0} s)";
    }
    else
    {
        introSince = -1f;
    }

    // 3) the ship exists but the host's own player does not
    if (shipLoaded && !localReady)
    {
        if (noPlayerSince < 0f) noPlayerSince = now;
        else if (failure == null && now - noPlayerSince > LocalPlayerTimeoutSeconds)
            failure = $"the host's own player object has been missing for {now - noPlayerSince:0} s";
    }
    else
    {
        noPlayerSince = -1f;
    }

    // 4) half of the room left right after the start (skip if clients <= 1, because vanilla auto-ends empty rooms)
    int clients = 0;
    try { clients = client.allClients != null ? client.allClients.Count : 0; } catch { }
    clientHistory.Enqueue(new KeyValuePair<float, int>(now, clients));
    while (clientHistory.Count > 0 && now - clientHistory.Peek().Key > MassLeaveWindowSeconds) clientHistory.Dequeue();

    int peak = 0;
    foreach (var sample in clientHistory)
    {
        if (sample.Value > peak) peak = sample.Value;
    }
    int lost = peak - clients;
    if (failure == null && clients > 1 && sinceStart <= StartupWindowSeconds && lost >= 2 && lost * 2 >= peak)
        failure = $"{lost} of {peak} players left within {MassLeaveWindowSeconds:0} s of the match start";

    if (failure != null) TriggerSave(failure, now);
}

        /// <summary>Lets other modules report a failure they detected themselves (host only; the same limits and the same /end call apply).</summary>
        internal static void ReportCriticalFailure(string reason)
        {
            try
            {
                var client = AmongUsClient.Instance;
                if (client == null || !client.AmHost || ExpertManagerPlugin.PassiveMode || !IsEnabled || !GameState.IsOnlineGame) return;
                if (client.GameState != InnerNetClient.GameStates.Started) return;

                TriggerSave(string.IsNullOrWhiteSpace(reason) ? "critical failure reported by another module" : reason, Time.realtimeSinceStartup);
            }
            catch { }
        }

          // ------------------------------------------------------------------ the rescue
        private static void TriggerSave(string reason, float now)
        {
            if (gaveUp || now - lastAttempt < RetrySeconds) return;

            if (attempts >= MaxAttempts)
            {
                gaveUp = true;
                Log($"gave up after {MaxAttempts} attempts: the match is still running. Last failure: {reason}");
                return;
            }

            attempts++;
            lastAttempt = now;

            Log($"CRITICAL FAILURE ({attempts}/{MaxAttempts}): {reason}. State: {Describe()}");

            try { ExpertManagerPlugin.PlayReactorAlarm("cheat"); }
            catch { }

            if (GameManager.Instance == null)
            {
                Log("cannot recover or end the match: GameManager does not exist.");
                return;
            }

            // Stage 1 (Attempt 1): Try /fix first to unstick role-reveal / post-meeting blackscreens without killing the match
            if (attempts == 1)
            {
                try
                {
                    ExpertManagerPlugin.SendLocalCommandFeedback($"<color=#FFFF00>[THE FAC]: Blackscreen detected ({reason}). Running /fix recovery first...</color>");
                }
                catch { }

                try
                {
                    string fixResult = FACHostActions.Fix(null);
                    Log($"Attempt 1 ran FACHostActions.Fix(null): {fixResult}");
                    return;
                }
                catch (Exception ex)
                {
                    Log("Attempt 1 Fix(null) failed, falling back to EndMatch: " + ex.Message);
                }
            }

            // Stage 2 (Attempt 2+ or if Fix failed): Force-end the match via vanilla /end call to save the lobby
            try { ExpertManagerPlugin.SendLocalCommandFeedback($"<color=#FF5555>[THE FAC]: Critical failure persists ({reason}). Ending the match to save the lobby.</color>"); }
            catch { }

            try
            {
                // queued, not sent now: the chat is closed during a round, so it goes out when the lobby is back (dropped after 25 s otherwise)
                ExpertManagerPlugin.SendSteamChatMessage("[The FAC] A critical failure was detected (black screen).The game was force-ended");
                FACHostActions.EndMatch(); // the vanilla end-game call, the same one /end uses
            }
            catch (Exception ex)
            {
                Log("ending the match failed: " + ex.Message);
            }
        }

        private static string Describe()
        {
            var sb = new StringBuilder();
            try
            {
                var client = AmongUsClient.Instance;
                var local = PlayerControl.LocalPlayer;
                sb.Append($"gameState={(client != null ? client.GameState.ToString() : "?")}");
                sb.Append($" ship={(ShipStatus.Instance != null)} intro={(IntroCutscene.Instance != null)} meeting={(MeetingHud.Instance != null)}");
                sb.Append($" localPlayer={(local != null)} localData={(local != null && local.Data != null)}");
                sb.Append($" players={(PlayerControl.AllPlayerControls != null ? PlayerControl.AllPlayerControls.Count : 0)} clients={(client != null && client.allClients != null ? client.allClients.Count : 0)}");
                sb.Append($" mapId={GameState.GetActiveMapId} secondsSinceStart={(startedAt >= 0f ? Time.realtimeSinceStartup - startedAt : 0f):0}");
            }
            catch (Exception ex)
            {
                sb.Append("(state unreadable: " + ex.Message + ")");
            }
            return sb.ToString();
        }

        private static void Log(string message)
        {
            System.Console.WriteLine("[FAC SAFETY NET]: " + message);
            ExpertManagerPlugin.AppendRuntimeLog("[SafetyNet] " + message);
        }
    }
}
