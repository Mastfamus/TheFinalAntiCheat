#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC AUTH KEEPER (v1.0.0): the re-auth patch, for real this time
    //
    //  WHAT WAS WRONG
    //    ExpertManagerPlugin.Update printed "[FAC Auth Patch]: Auth has successfuly been verified." every 300 s and did nothing else: no login was
    //    refreshed, so the line was a lie. AntiCheatCore.ForceRefreshAuthSession() was an empty stub.
    //
    //  WHAT IT DOES NOW
    //    1. PERIODIC (any client, host or not): every RefreshIntervalSeconds (300) the game's own silent EOS login is run again, so the login the
    //       matchmaker / friends / store use stays fresh. It only runs OUTSIDE a lobby and a round (main menu). In a lobby or a round it stands
    //       down and stays "due", so the first moment you are back in the menu it refreshes.
    //    2. LOBBY START (host): when the Start button / /start / /startnow / the auto-start is used and the login is ABOUT TO EXPIRE, the countdown
    //       is not started (so it never runs), the login is refreshed, and when that is done the game is FORCE STARTED (FACGameStartHelper.StartNow).
    //       "About to expire" = the game's own expiry warning fired (EOSManager.authExpiredCallbackTriggered, the EOS notification that comes about
    //       10 minutes before the login runs out) OR the last refresh is older than StaleAfterMinutes. Nothing else ever refreshes inside a lobby.
    //       Press Start (it reads "Cancel" meanwhile), the C key or /cancel to abort the pending start.
    //
    //  HOW IT STAYS VANILLA (client-only mod rule)
    //    Nothing is sent by this file. The only call is the game's own EOSManager.LoginSilentlyImpl() (the silent login the game runs itself); the
    //    start goes through the existing FACGameStartHelper, i.e. the vanilla GameStartManager.ReallyBegin. EOSManager members are used BY NAME
    //    (confirmed by the 2026.9.29 type dump: LoginSilentlyImpl, authExpiredCallbackTriggered, silentLoginFailed, tryingToLogin, loginFlowFinished,
    //    UserIDToken) and every step FAILS SAFE: a missing member / a login that is busy / a guest account = no refresh and the start goes on normally.
    //    The refresh is never called while the game's own login flow is running, never for a guest / offline / temp account, never in a round.
    //    No token is ever written to a log: only "changed / unchanged".
    //
    //  cfg "20. Auth Refresh": Enabled, RefreshIntervalSeconds, StaleAfterMinutes, LobbyWaitSeconds. Bound lazily (like FACTacticalConfig).
    //  Driven by the plugin heartbeat (FACPluginTick -> Tick). Client-only, local only.
    // ============================================================================
    internal static class FACAuthKeeper
    {
        private const string Section = "20. Auth Refresh";
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        private const BindingFlags InstanceOnly = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const float ReattemptSeconds = 60f;   // a start right after a refresh attempt never refreshes again (no loop when a refresh failed)

        // ------------------------------------------------------------------ cfg
        internal static ConfigEntry<bool>? Enabled;
        internal static ConfigEntry<int>? RefreshIntervalSeconds;
        internal static ConfigEntry<int>? StaleAfterMinutes;
        internal static ConfigEntry<int>? LobbyWaitSeconds;
        private static bool bound;

        internal static void InitConfig(ConfigFile config)
        {
            if (config == null || bound) return;

            Enabled = config.Bind(Section, "Enabled", true, "True = the Anti-Cheat really refreshes the EOS login (periodically in the main menu, and before a lobby start when the login is about to expire). False = it never touches the login.");
            RefreshIntervalSeconds = config.Bind(Section, "RefreshIntervalSeconds", 300, "Seconds between two refreshes while you are in the main menu (60-3600). Never runs in a lobby or a round.");
            StaleAfterMinutes = config.Bind(Section, "StaleAfterMinutes", 30, "Lobby start only: a login whose last refresh is older than this counts as about to expire, even when the game's own expiry warning did not fire (5-180).");
            LobbyWaitSeconds = config.Bind(Section, "LobbyWaitSeconds", 15, "Lobby start only: the most seconds the start waits for the refresh to finish before the game is force started anyway (3-30).");
            bound = true;
        }

        private static void Ensure()
        {
            if (bound) return;

            try
            {
                var plugin = ExpertManagerPlugin.Instance;
                if (plugin != null) InitConfig(plugin.Config);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Auth]: config binding failed: " + ex.Message);
            }
        }

        private static bool On(ConfigEntry<bool>? entry) => entry == null || entry.Value;
        private static float Interval => Mathf.Clamp(RefreshIntervalSeconds != null ? RefreshIntervalSeconds.Value : 300, 60, 3600);
        private static float StaleSeconds => Mathf.Clamp(StaleAfterMinutes != null ? StaleAfterMinutes.Value : 30, 5, 180) * 60f;
        private static float WaitSeconds => Mathf.Clamp(LobbyWaitSeconds != null ? LobbyWaitSeconds.Value : 8, 3, 30);

        // ------------------------------------------------------------------ state
        private enum Stage { Idle, Waiting }

        private static Stage stage = Stage.Idle;
        private static float lastRefreshAt = -1f;      // the startup login counts as the first one; every finished attempt (good or bad) restarts the clock
        private static float lastAttemptAt = -1000f;
        private static float nextTickAt;
        private static float blockedUntil;
        private static float waitStartedAt;
        private static float nextPollAt;
        private static string tokenBefore = string.Empty;
        private static bool failedBefore;
        private static bool expiredFlagBefore;
        private static bool sawBusy;
        private static bool skipLogged;
        private static bool pendingStart;
        private static Type? eosType;
        private static readonly HashSet<string> warned = new HashSet<string>();

        /// <summary>True while a lobby start waits for the refresh (the Start button then reads "Cancel").</summary>
        internal static bool IsStartPending => pendingStart;

        // ------------------------------------------------------------------ small helpers
        private static void Log(string message)
        {
            System.Console.WriteLine("[FAC Auth]: " + message);
            ExpertManagerPlugin.AppendRuntimeLog("[Auth] " + message);
        }

        /// <summary>Local chat line for the host (rich text is fine here, nothing is sent). Silent when there is no chat yet.</summary>
        private static void Notice(string message)
        {
            try
            {
                if (FACIl2Cpp.TryGetHud() == null || PlayerControl.LocalPlayer == null) return;
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#00FFFF>[THE FAC]: " + message + "</color>");
            }
            catch { }
        }

        private static object? ReadMember(Type type, object? instance, string name)
        {
            try
            {
                PropertyInfo? property = type.GetProperty(name, Any);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                {
                    MethodInfo? getter = property.GetGetMethod(true);
                    return property.GetValue(getter != null && getter.IsStatic ? null : instance, null);
                }

                FieldInfo? field = type.GetField(name, Any);
                if (field != null) return field.GetValue(field.IsStatic ? null : instance);
            }
            catch { }
            return null;
        }

        private static bool? ReadBool(object? target, string name)
        {
            if (target == null) return null;
            object? value = ReadMember(target.GetType(), target, name);
            return value is bool flag ? flag : (bool?)null;
        }

        private static string ReadString(object? target, string name)
        {
            if (target == null) return string.Empty;
            return Convert.ToString(ReadMember(target.GetType(), target, name)) ?? string.Empty;
        }

        private static void WriteBool(object target, string name, bool value)
        {
            try
            {
                Type type = target.GetType();
                PropertyInfo? property = type.GetProperty(name, InstanceOnly);
                if (property != null && property.CanWrite && property.GetIndexParameters().Length == 0)
                {
                    property.SetValue(target, value, null);
                    return;
                }
                type.GetField(name, InstanceOnly)?.SetValue(target, value);
            }
            catch { }
        }

        // EOSManager is a DestroyableSingleton: reading Instance when none exists CREATES an empty one, so InstanceExists is asked first
        private static object? FindEos()
        {
            try
            {
                eosType ??= AccessTools.TypeByName("EOSManager");
                if (eosType == null) return null;

                object? exists = ReadMember(eosType, null, "InstanceExists");
                if (exists is bool present && !present) return null;
                return ReadMember(eosType, null, "Instance");
            }
            catch { return null; }
        }

        // A guest / offline / temp account has no full login to refresh. An unreadable status does not block (the login-flow checks decide).
        private static bool AccountIsLoggedIn()
        {
            try { return AmongUs.Data.DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.LoggedIn; }
            catch { return true; }
        }

        private static bool LobbyStillOpen()
        {
            var client = AmongUsClient.Instance;
            return client != null && client.AmHost && global::LobbyBehaviour.Instance != null && global::ShipStatus.Instance == null;
        }

        /// <summary>Main menu only. A lobby, a round, free play, a joining / hosting attempt: no refresh.</summary>
        private static bool CanRefreshOutsideLobby(out string why)
        {
            why = string.Empty;
            var client = AmongUsClient.Instance;
            if (client == null) { why = "no game client yet"; return false; }

            if (global::LobbyBehaviour.Instance != null) { why = "in a lobby (only refreshed when the start is pressed and the login is about to expire)"; return false; }
            if (global::ShipStatus.Instance != null || global::MeetingHud.Instance != null || global::IntroCutscene.Instance != null) { why = "in a round"; return false; }
            if (client.GameState != InnerNetClient.GameStates.NotJoined) { why = "in an online session"; return false; }
            if (ReadBool(client, "isConnecting") == true) { why = "joining / hosting a game right now"; return false; }
            return true;
        }

        private static void Block(float now, string why, float seconds)
        {
            blockedUntil = now + seconds;
            lastAttemptAt = now;
            if (warned.Add(why)) Log("not refreshing: " + why);
        }

        // ------------------------------------------------------------------ the heartbeat (FACPluginTick, every frame)
        internal static void Tick()
        {
            Ensure();

            if (!On(Enabled))
            {
                stage = Stage.Idle;
                if (pendingStart) ReleasePendingStart("the auth refresh was switched off");
                return;
            }

            float now = Time.realtimeSinceStartup;

            if (stage == Stage.Waiting)
            {
                PollRefresh(now);
                return;
            }

            if (pendingStart) ReleasePendingStart("no refresh is running any more"); // can't happen normally: pending always has a running refresh

            // the periodic part: once a second is plenty
            if (now < nextTickAt) return;
            nextTickAt = now + 1f;
            if (now < blockedUntil) return;

            object? eos = FindEos();
            if (eos == null) return;

            if (lastRefreshAt < 0f)
            {
                // the login of the game start counts as the first refresh
                if (ReadBool(eos, "loginFlowFinished") ?? false) lastRefreshAt = now;
                return;
            }

            if (now - lastRefreshAt < Interval) return;

            if (!CanRefreshOutsideLobby(out string why))
            {
                if (!skipLogged && ExpertManagerPlugin.ShowDebugLogs)
                {
                    skipLogged = true;
                    System.Console.WriteLine("[FAC Auth]: periodic refresh is due but skipped: " + why + ".");
                }
                return; // stays due: looked at again next second
            }

            BeginRefresh(eos, $"periodic, {Mathf.RoundToInt(now - lastRefreshAt)} s since the last refresh", now);
        }

        // ------------------------------------------------------------------ the refresh itself
        private static bool BeginRefresh(object eos, string reason, float now)
        {
            if (stage == Stage.Waiting) return true;

            if (!AccountIsLoggedIn())
            {
                Block(now, "the account is not fully logged in (guest / offline / temp account): there is no login to refresh", 300f);
                return false;
            }

            if (!(ReadBool(eos, "loginFlowFinished") ?? true) || (ReadBool(eos, "tryingToLogin") ?? false))
            {
                Block(now, "the game's own login flow is still running", 30f);
                return false;
            }

            MethodInfo? login = null;
            try { login = eos.GetType().GetMethod("LoginSilentlyImpl", InstanceOnly, null, Type.EmptyTypes, null); }
            catch { }
            if (login == null)
            {
                Block(now, "EOSManager.LoginSilentlyImpl() was not found in this game version (/typedump EOSManager shows the real names)", 600f);
                return false;
            }

            tokenBefore = ReadString(eos, "UserIDToken");
            failedBefore = ReadBool(eos, "silentLoginFailed") ?? false;
            expiredFlagBefore = ReadBool(eos, "authExpiredCallbackTriggered") ?? false;
            sawBusy = false;

            // the warning is answered by this refresh: cleared now, put back if the refresh fails (so the game's own handling still sees it)
            if (expiredFlagBefore) WriteBool(eos, "authExpiredCallbackTriggered", false);

            try
            {
                login.Invoke(eos, null);
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                if (expiredFlagBefore) WriteBool(eos, "authExpiredCallbackTriggered", true);
                Block(now, "LoginSilentlyImpl() threw " + inner.GetType().Name + ": " + inner.Message, 120f);
                return false;
            }

            stage = Stage.Waiting;
            waitStartedAt = now;
            nextPollAt = now + 0.25f;
            Log($"refreshing the EOS login ({reason}).");
            return true;
        }

        private static void PollRefresh(float now)
        {
            if (pendingStart && !LobbyStillOpen())
            {
                pendingStart = false;
                Log("the lobby closed while the refresh was running: the pending start was dropped.");
            }

            if (now < nextPollAt) return;
            nextPollAt = now + 0.25f;

            object? eos = FindEos();
            if (eos == null) { Finish(false, "EOSManager is gone", now); return; }

            float waited = now - waitStartedAt;
            bool busy = ReadBool(eos, "tryingToLogin") ?? false;
            if (busy) sawBusy = true;

            if (!failedBefore && (ReadBool(eos, "silentLoginFailed") ?? false)) { Finish(false, "the game reported a failed silent login", now); return; }

            string token = ReadString(eos, "UserIDToken");
            if (token.Length > 0 && !string.Equals(token, tokenBefore, StringComparison.Ordinal)) { Finish(true, "a new ID token was issued", now); return; }

            if (sawBusy && !busy && waited >= 1f) { Finish(true, "the login flow finished", now); return; }

            if (waited >= WaitSeconds) Finish(true, "no completion signal from the game within " + WaitSeconds.ToString("0") + " s, assuming the login went through", now);
        }

        private static void Finish(bool ok, string why, float now)
        {
            stage = Stage.Idle;
            lastAttemptAt = now;
            lastRefreshAt = now; // even a failed try restarts the clock: a broken refresh must not be retried every second
            skipLogged = false;

            if (!ok && expiredFlagBefore)
            {
                object? eos = FindEos();
                if (eos != null) WriteBool(eos, "authExpiredCallbackTriggered", true);
            }

            Log(ok ? "login refreshed: " + why + "." : "login refresh FAILED: " + why + ".");

            if (pendingStart)
            {
                Notice(ok ? "Auth refreshed. Starting the game now." : "The auth refresh failed (see the log). Starting the game anyway.");
                ReleasePendingStart(ok ? "refresh done" : "refresh failed");
            }
        }

        // ------------------------------------------------------------------ the lobby start
        private static bool AboutToExpire(object eos, float now, out string why)
        {
            why = string.Empty;

            if (ReadBool(eos, "authExpiredCallbackTriggered") == true)
            {
                why = "the game reported that the login is about to expire";
                return true;
            }

            if (lastRefreshAt >= 0f && now - lastRefreshAt >= StaleSeconds)
            {
                why = $"the login was last refreshed {Mathf.RoundToInt((now - lastRefreshAt) / 60f)} min ago";
                return true;
            }

            return false;
        }

        /// <summary>
        /// Called by FACReallyBeginPatch right before the countdown would begin (every start goes through there: Start button, Shift, /start, /startnow,
        /// auto-start, remote admins). True = the countdown is NOT started: the login is being refreshed and the game is force started afterwards.
        /// False = nothing to do, the countdown starts as usual.
        /// </summary>
        internal static bool InterceptStart(GameStartManager manager)
        {
            try
            {
                Ensure();
                if (!On(Enabled) || manager == null) return false;

                var client = AmongUsClient.Instance;
                if (client == null || !client.AmHost) return false;

                if (pendingStart) return true; // already waiting for the refresh (a repeated /start, the auto-start, ...)

                float now = Time.realtimeSinceStartup;

                if (stage == Stage.Waiting)
                {
                    // a refresh that began just before (main menu -> lobby): the start simply waits for it
                    pendingStart = true;
                    Notice("An auth refresh is still running: the game starts as soon as it is done (press Start again to cancel).");
                    return true;
                }

                if (now - lastAttemptAt < ReattemptSeconds) return false;

                object? eos = FindEos();
                if (eos == null) return false;
                if (!AboutToExpire(eos, now, out string why)) return false;
                if (!BeginRefresh(eos, why, now)) return false; // could not refresh: the start goes on normally

                pendingStart = true;
                Notice($"The login is about to expire ({why}). The countdown was stopped, refreshing the auth now; the game force starts when it is done. Press Start again (or C, or /cancel) to abort.");
                return true;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Auth]: start check failed, the start goes on normally: " + ex.Message);
                return false;
            }
        }

        /// <summary>The Start button doubles as Cancel while a start waits for the refresh. True = there was a pending start and it is cancelled now.</summary>
        internal static bool CancelPendingStart(string source)
        {
            if (!pendingStart) return false;

            pendingStart = false;
            Log($"the pending start was cancelled ({source}); the refresh itself keeps running.");
            Notice("Start cancelled (" + source + "). The auth refresh finishes in the background.");
            return true;
        }

        // FORCE START: the existing helper begins the countdown and finishes it at once. It goes through FACReallyBeginPatch again, which lets it through
        // (lastAttemptAt was just set), so this can never loop.
        private static void ReleasePendingStart(string reason)
        {
            pendingStart = false;

            try
            {
                if (!LobbyStillOpen())
                {
                    Log("the pending start was dropped (" + reason + "): the lobby is not open any more.");
                    return;
                }

                if (!FACGameStartHelper.StartNow()) Log("force start did not run (" + reason + "): the start manager is not ready, press Start again.");
                else Log("force start sent (" + reason + ").");
            }
            catch (Exception ex)
            {
                Log("force start failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ other callers (AntiCheatCore.ForceRefreshAuthSession)
        /// <summary>Starts a refresh now, with the same rules as the periodic one (main menu only). False when it did not start.</summary>
        internal static bool RequestRefresh(string source)
        {
            try
            {
                Ensure();
                if (!On(Enabled)) return false;

                object? eos = FindEos();
                if (eos == null) return false;

                if (!CanRefreshOutsideLobby(out string why))
                {
                    Log($"{source}: not refreshed, {why}.");
                    return false;
                }

                return BeginRefresh(eos, source, Time.realtimeSinceStartup);
            }
            catch { return false; }
        }
    }
}
