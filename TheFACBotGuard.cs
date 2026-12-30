#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC BOT GUARD (v1.0.0): lobby-disruption bots that join, leave the moment the host starts the game, rejoin and repeat
    //
    //  THE ATTACK
    //    The vanilla GameStartManager resets the start countdown whenever somebody disconnects while it runs (HandleDisconnect -> ResetStartState). A bot
    //    that sits in the lobby, leaves when the host presses Start and joins again therefore keeps the game from ever starting.
    //
    //  WHAT THIS FILE DOES (host only, one self-contained file, no other file needs a change)
    //    1. WATCH     Every join / leave of the lobby is followed (AmongUsClient.OnPlayerJoined / OnPlayerLeft). A leave counts as a STRIKE when it
    //                 happens while the start countdown runs (or in the 0.75 s after a countdown was reset, in case the game reset it first), or when
    //                 an account that came back leaves again within QuickLeaveSeconds. Leaves the host / the server caused (kick, ban, hacking ...) never count.
    //    2. FLAG      StrikesToFlag strikes of the SAME account (PUID, or friend code) inside 30 minutes = bot. The account is written to
    //                 FAC_BotBlocklist.txt (RAW PUID, as asked: these are bots, not people) and into the normal ban machinery
    //                 (ExpertManagerPlugin.AppendBanEntryToOurList for accounts that have a friend code, bannedPuidsAndCodes for the session).
    //    3. BLOCK     A blocklisted account that connects again is dropped at once, from the join hook and from a once-a-second scan of the connected
    //                 clients, through ExpertManagerPlugin.PunishPlayer (the single executor: immune list, PassiveMode, retry counter, SecretMatchLogs).
    //    4. LOG       Every flagged bot gets a full dossier in TheFAC_Data/FAC_BotLog.txt: all names, friend code, RAW PUID, platform (112 = Starlight),
    //                 level, colour, every client id it used, every visit with its stay time, leave reason and whether it left during the countdown.
    //                 Nothing about unflagged players ever touches the disk: the raw credentials of real people stay in RAM until somebody is flagged.
    //    5. WAVE      Bots that use a NEW account for every round never collect strikes. When WaveAccounts different accounts leave during the
    //                 countdown inside WaveWindowSeconds the guard reports a bot wave: every member is logged with its raw credentials, and the
    //                 log lists what they have in common (platform, level, colour, name prefix) so a fingerprint can be chosen from real data.
    //                 Wave members are only BANNED when cfg BanWaveParticipants is on (default off: a throw-away account never comes back anyway).
    //    6. RESTART   When a flagged bot (or a wave member) leaves during the countdown, or a blocklisted bot is dropped while it runs, the cancelled countdown
    //                 is begun again 1 s later with the same vanilla call /start uses (FACGameStartHelper.BeginCountdown), at most MaxCountdownRestarts
    //                 times per lobby. The host does not have to press Start over and over.
    //
    //  CLIENT-ONLY RULES: nothing custom leaves this file. The only things that reach the game / the server are KickPlayer (through PunishPlayer) and
    //  GameStartManager.ReallyBegin (through FACGameStartHelper.BeginCountdown): both are vanilla host calls. No chat line is sent to the lobby either;
    //  the host is told on its own screen (local feedback, rich text allowed).
    //
    //  PASSIVE MODE / NOT THE HOST: nothing runs when this client is not the host. In PassiveMode the guard still watches, flags and logs (that needs no
    //  authority) but never kicks, bans or restarts anything.
    //
    //  LIMITS: a host on the official servers cannot see a player's IP address, so it can not be logged. Everything the game does expose is logged.
    //  Platform 112 (Starlight) is logged as such; Starlight clients are NOT exempt, staff on ImmunePlayers.txt are.
    //
    //  FILES (TheFAC_Data, STAR_DATA_PATH on Android):
    //    FAC_BotLog.txt        human readable dossiers + wave reports + "rejoin blocked" lines (raw credentials)
    //    FAC_BotBlocklist.txt  one bot per line  puid=...|code=...|name=...|since=...|why=...   Re-read when the file changes: delete a line to unblock
    //                          somebody, or add a bare PUID / friend code on its own line to block by hand.
    // ============================================================================
    internal static class FACBotGuard
    {
        private const string Section = "18. Bot Guard";
        private const string LogFileName = "FAC_BotLog.txt";
        private const string BlocklistFileName = "FAC_BotBlocklist.txt";

        private const float StrikeMemorySeconds = 1800f;   // a strike older than this is forgotten
        private const float ResetWindowSeconds = 0.75f;    // a leave this soon after a countdown reset still counts as "during the countdown"
        private const float RestartDelaySeconds = 1.0f;    // lets the game finish its own reset before the countdown is begun again
        private const float EnforceRepeatSeconds = 5f;     // PunishPlayer counts every call as a retry: one call per connection per 5 s
        private const int MaxDossiers = 300;
        private const int MaxVisitsKept = 25;
        private const int MaxNamesKept = 8;

        // ------------------------------------------------------------------ cfg (bound lazily like FACTacticalConfig: no edit of ExpertManagerPlugin.Load needed)
        internal static ConfigEntry<bool>? Enabled;
        internal static ConfigEntry<int>? StrikesToFlag;
        internal static ConfigEntry<int>? QuickLeaveSeconds;
        internal static ConfigEntry<bool>? BanFlaggedBots;
        internal static ConfigEntry<bool>? AlsoWriteToBanList;
        internal static ConfigEntry<int>? WaveAccounts;
        internal static ConfigEntry<int>? WaveWindowSeconds;
        internal static ConfigEntry<bool>? BanWaveParticipants;
        internal static ConfigEntry<bool>? RestartCountdown;
        internal static ConfigEntry<int>? MaxCountdownRestarts;

        private static bool bound;

        internal static void InitConfig(ConfigFile config)
        {
            if (config == null || bound) return;

            Enabled = config.Bind(Section, "Enabled", true, "True = the Bot Guard watches who joins and leaves the lobby you host. Host only. PassiveMode keeps the watching and the log but stops every kick, ban and countdown restart.");
            StrikesToFlag = config.Bind(Section, "StrikesToFlag", 1, "Strikes (a leave during the start countdown, or a rejoin that leaves again within QuickLeaveSeconds) the SAME account may collect inside 30 minutes before it is flagged as a bot (1-5). 1 = flag on the very first leave during a countdown.");
            QuickLeaveSeconds = config.Bind(Section, "QuickLeaveSeconds", 10, "An account that came back and leaves again after fewer seconds than this gets a strike (3-60).");
            BanFlaggedBots = config.Bind(Section, "BanFlaggedBots", true, "True = a flagged bot that connects again is BANNED (the server keeps it out of this lobby). False = it is only kicked every time it comes back.");
            AlsoWriteToBanList = config.Bind(Section, "AlsoWriteToBanList", true, "True = a flagged bot that has a friend code is also written to BanPlayers.txt (the normal ban list, PUID stored as the usual token). The raw PUID always goes to FAC_BotBlocklist.txt.");
            WaveAccounts = config.Bind(Section, "WaveAccounts", 3, "This many DIFFERENT accounts leaving during the countdown within WaveWindowSeconds is reported as a bot wave (2-10). Catches bots that use a new account every round.");
            WaveWindowSeconds = config.Bind(Section, "WaveWindowSeconds", 300, "Window of the bot-wave check in seconds (60-1800).");
            BanWaveParticipants = config.Bind(Section, "BanWaveParticipants", false, "True = every account of a bot wave is also flagged (blocklisted + banned when it returns). Off by default: wave members are logged with their raw credentials only, because one honest player's rage quit must not become a ban.");
            RestartCountdown = config.Bind(Section, "RestartCountdown", true, "True = when a bot makes the countdown cancel, the countdown is begun again automatically (the same vanilla call /start makes).");
            MaxCountdownRestarts = config.Bind(Section, "MaxCountdownRestarts", 3, "Most automatic countdown restarts per lobby (0-10), so a long attack can never trap the host in a loop.");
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
                System.Console.WriteLine("[FAC BotGuard]: config binding failed: " + ex.Message);
            }
        }

        // an entry that is not bound yet counts as its default
        private static bool IsOn => Enabled == null || Enabled.Value;
        private static int StrikesNeeded => Mathf.Clamp(StrikesToFlag != null ? StrikesToFlag.Value : 2, 1, 5);
        private static float QuickLeave => Mathf.Clamp(QuickLeaveSeconds != null ? QuickLeaveSeconds.Value : 10, 3, 60);
        private static bool BanBots => BanFlaggedBots == null || BanFlaggedBots.Value;
        private static bool WriteBanList => AlsoWriteToBanList == null || AlsoWriteToBanList.Value;
        private static int WaveNeeded => Mathf.Clamp(WaveAccounts != null ? WaveAccounts.Value : 3, 2, 10);
        private static float WaveWindow => Mathf.Clamp(WaveWindowSeconds != null ? WaveWindowSeconds.Value : 300, 60, 1800);
        private static bool BanWave => BanWaveParticipants != null && BanWaveParticipants.Value;
        private static bool RestartWanted => RestartCountdown == null || RestartCountdown.Value;
        private static int MaxRestarts => Mathf.Clamp(MaxCountdownRestarts != null ? MaxCountdownRestarts.Value : 3, 0, 10);

        // ------------------------------------------------------------------ data
        private sealed class Credentials
        {
            public int ClientId = -1;
            public string Name = string.Empty;
            public string FriendCode = string.Empty;   // lower case
            public string Puid = string.Empty;         // RAW, lower case
            public string Platform = string.Empty;
            public long Level = -1;                    // PlayerLevel as the game stores it (the screen shows +1)
            public int ColorId = -1;

            public Credentials Copy() { return (Credentials)MemberwiseClone(); }
        }

        private sealed class Visit
        {
            public DateTime JoinedUtc = DateTime.MinValue;
            public DateTime LeftUtc;
            public float StaySeconds = -1f;
            public string Reason = string.Empty;
            public bool DuringCountdown;
            public int ClientId;
        }

        private sealed class ActiveVisit
        {
            public int ClientId;
            public float JoinedAt;
            public DateTime JoinedUtc;
            public bool Approximate;                   // seen by the scan, not by the join hook: its stay time is not known
            public Credentials Seen = new Credentials();
        }

        private sealed class Dossier
        {
            public string Puid = string.Empty;
            public string FriendCode = string.Empty;
            public readonly List<string> Names = new List<string>();
            public readonly HashSet<int> ClientIds = new HashSet<int>();
            public readonly List<Visit> Visits = new List<Visit>();
            public readonly List<KeyValuePair<float, string>> Strikes = new List<KeyValuePair<float, string>>();
            public string Platform = string.Empty;
            public long Level = -1;
            public int ColorId = -1;
            public bool Flagged;
            public float LastActivity;
        }

        private sealed class WaveEvent
        {
            public float Time;
            public string Key = string.Empty;
            public Dossier Who = null!;
            public Credentials Cred = null!;
        }

        private static readonly Dictionary<string, Dossier> byPuid = new Dictionary<string, Dossier>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Dossier> byCode = new Dictionary<string, Dossier>(StringComparer.Ordinal);
        private static readonly List<Dossier> dossiers = new List<Dossier>();
        private static readonly Dictionary<int, ActiveVisit> activeVisits = new Dictionary<int, ActiveVisit>();
        private static readonly Dictionary<int, float> lastEnforce = new Dictionary<int, float>();

        private static readonly List<WaveEvent> waveEvents = new List<WaveEvent>();
        private static readonly HashSet<string> waveLoggedKeys = new HashSet<string>(StringComparer.Ordinal);
        private static float waveActiveUntil = -1f;

        private static readonly HashSet<string> blockedPuids = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> blockedCodes = new HashSet<string>(StringComparer.Ordinal);
        private static bool blocklistLoaded;
        private static DateTime blocklistStamp = DateTime.MinValue;
        private static readonly object fileLock = new object();

        private static float countdownResetAt = -100f;
        private static float restartDueAt = -1f;
        private static int restartsThisLobby;
        private static bool restartCapLogged;
        private static int lobbyGameId;
        private static float nextTick;
        private static float nextScan;
        private static float nextBlocklistCheck;

        // leaves caused by a punishment or by the server are never a bot's own doing
        private static readonly HashSet<string> ServerImposed = new HashSet<string>(StringComparer.Ordinal)
        {
            "Kicked", "Banned", "Hacking", "InvalidName", "NotAuthorized", "InvalidGameOptions", "Sanctions", "ServerRequest", "ServerError",
            "TooManyRequests", "ConnectionLimit", "IncorrectGame", "IncorrectVersion", "MismatchedVersion", "NewConnection", "DuplicateConnectionDetected",
            "PlatformLock", "SelfPlatformLock", "PlatformUserBlock", "PlatformFailedToGetUserBlock", "PlatformParentalControlsBlock", "QuickchatLock" , "Error"
        };

        private static string LogPath => Path.Combine(ExpertManagerPlugin.FAC_DataFolder, LogFileName);
        private static string BlocklistPath => Path.Combine(ExpertManagerPlugin.FAC_DataFolder, BlocklistFileName);

        private static bool HostCanAct
        {
            get
            {
                var client = AmongUsClient.Instance;
                return client != null && client.AmHost && !ExpertManagerPlugin.PassiveMode;
            }
        }

        // ------------------------------------------------------------------ reading a connection
        private static string First(string? a, string? b)
        {
            return !string.IsNullOrWhiteSpace(a) ? a! : (b ?? string.Empty);
        }

        // Names of bots are evidence: an invisible / zero-width name must show up in the log, so illegal characters are written out as \uXXXX instead of being dropped.
        private static string Clean(string? text, int max)
        {
            string value = (text ?? string.Empty).RemoveHtmlTags();
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c == '|') sb.Append('/');
                else if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                else if (FACChatAntiCheat.IsCharacterIllegal(c)) sb.Append("\\u").Append(((int)c).ToString("X4"));
                else sb.Append(c);
            }

            string clean = sb.ToString().Trim();
            return clean.Length > max ? clean.Substring(0, max) : clean;
        }

        private static string PlatformLabel(Platforms platform)
        {
            int id = (int)platform;
            return id == 112 ? "Starlight (112)" : platform + " (" + id + ")";
        }

        private static Credentials Read(ClientData client)
        {
            var c = new Credentials();

            try { c.ClientId = client.Id; } catch { }
            try { c.Name = Clean(First(client.Character?.Data?.PlayerName, client.PlayerName), 60); } catch { }
            try { c.FriendCode = First(client.Character?.Data?.FriendCode, client.FriendCode).Trim().ToLowerInvariant(); } catch { }
            try { c.Puid = (Convert.ToString(client.ProductUserId) ?? string.Empty).Trim().ToLowerInvariant(); } catch { }
            try
            {
                var platformData = client.PlatformData;
                if (platformData != null) c.Platform = PlatformLabel(platformData.Platform);
            }
            catch { }
            try
            {
                uint level = client.PlayerLevel;
                if (level > 0) c.Level = level;
            }
            catch { }
            try { c.ColorId = client.ColorId; } catch { }

            return c;
        }

        // non-empty fields of "from" overwrite "into" (a name / friend code / PUID arrives a moment after the connection)
        private static void Absorb(Credentials into, Credentials from)
        {
            if (from.ClientId >= 0) into.ClientId = from.ClientId;
            if (from.Name.Length > 0) into.Name = from.Name;
            if (from.FriendCode.Length > 0) into.FriendCode = from.FriendCode;
            if (from.Puid.Length > 0) into.Puid = from.Puid;
            if (from.Platform.Length > 0) into.Platform = from.Platform;
            if (from.Level >= 0) into.Level = from.Level;
            if (from.ColorId >= 0) into.ColorId = from.ColorId;
        }

        private static string KeyOf(Credentials c)
        {
            if (c.Puid.Length > 0) return "p:" + c.Puid;
            if (c.FriendCode.Length > 0) return "c:" + c.FriendCode;
            return "n:" + c.Name.ToLowerInvariant();
        }

        private static string ReasonName(DisconnectReasons reason)
        {
            try { return reason.ToString(); }
            catch { return "Unknown"; }
        }

        // ------------------------------------------------------------------ dossiers
        private static Dossier GetOrCreate(Credentials c, float now)
        {
            Dossier? d = null;
            if (c.Puid.Length > 0) byPuid.TryGetValue(c.Puid, out d);
            if (d == null && c.FriendCode.Length > 0) byCode.TryGetValue(c.FriendCode, out d);

            if (d == null)
            {
                d = new Dossier { LastActivity = now };
                dossiers.Add(d); // an account with neither PUID nor friend code is kept here only: it can never be found again, it still counts for the wave check
                PruneDossiers();
            }

            if (d.Puid.Length == 0 && c.Puid.Length > 0) { d.Puid = c.Puid; byPuid[c.Puid] = d; }
            if (d.FriendCode.Length == 0 && c.FriendCode.Length > 0) { d.FriendCode = c.FriendCode; byCode[c.FriendCode] = d; }
            return d;
        }

        private static void PruneDossiers()
        {
            if (dossiers.Count <= MaxDossiers) return;

            var victims = dossiers.Where(x => !x.Flagged).OrderBy(x => x.LastActivity).Take(dossiers.Count - MaxDossiers).ToList();
            foreach (Dossier victim in victims)
            {
                dossiers.Remove(victim);
                if (victim.Puid.Length > 0) byPuid.Remove(victim.Puid);
                if (victim.FriendCode.Length > 0) byCode.Remove(victim.FriendCode);
            }
        }

        private static void Learn(Dossier d, Credentials c)
        {
            if (c.Name.Length > 0 && !d.Names.Contains(c.Name) && d.Names.Count < MaxNamesKept) d.Names.Add(c.Name);
            if (c.ClientId >= 0) d.ClientIds.Add(c.ClientId);
            if (c.Platform.Length > 0) d.Platform = c.Platform;
            if (c.Level >= 0) d.Level = c.Level;
            if (c.ColorId >= 0) d.ColorId = c.ColorId;
        }

        private static string DisplayName(Dossier d)
        {
            return d.Names.Count > 0 ? d.Names[0] : "(no name)";
        }

        // ------------------------------------------------------------------ entry points
        /// <summary>AmongUsClient.OnPlayerJoined postfix. Remembers the connection and drops it at once when it is a blocklisted bot.</summary>
        internal static void OnJoined(ClientData? data)
        {
            Ensure();
            var client = AmongUsClient.Instance;
            if (!IsOn || data == null || client == null || !client.AmHost || data.Id == client.ClientId) return;

            float now = Time.realtimeSinceStartup;
            LoadBlocklist(false);

            Credentials c = Read(data);
            TrackActive(c, now, approximate: false);
            if (IsBlocked(c)) EnforceBlocked(data, c, now, "join");
        }

        /// <summary>AmongUsClient.OnPlayerLeft prefix (the character still exists here). Judges the leave.</summary>
        internal static void OnLeft(ClientData? data, DisconnectReasons reason)
        {
            Ensure();
            var client = AmongUsClient.Instance;
            if (!IsOn || data == null || client == null || !client.AmHost || data.Id == client.ClientId) return;

            float now = Time.realtimeSinceStartup;
            Credentials fresh = Read(data);

            activeVisits.TryGetValue(fresh.ClientId, out ActiveVisit? visit);
            activeVisits.Remove(fresh.ClientId);

            Credentials cred = visit != null ? visit.Seen.Copy() : new Credentials();
            Absorb(cred, fresh);
            if (cred.Puid.Length == 0 && cred.FriendCode.Length == 0 && cred.Name.Length == 0) return;

            // staff / global operators are never judged, and what the host or the server did to a player is not the player's doing
            if (ExpertManagerPlugin.IsProtectedFromPunishment(cred.FriendCode, cred.Puid)) return;
            string reasonName = ReasonName(reason);
            if (ServerImposed.Contains(reasonName)) return;

            // only the lobby matters: leaving a running match is nothing this guard judges
            if (global::LobbyBehaviour.Instance == null || global::ShipStatus.Instance != null) return;

            bool duringCountdown = WasCountdown(now);
            float stay = visit != null && !visit.Approximate ? now - visit.JoinedAt : -1f;

            Dossier d = GetOrCreate(cred, now);
            Learn(d, cred);
            d.LastActivity = now;
            d.Visits.Add(new Visit
            {
                JoinedUtc = visit != null ? visit.JoinedUtc : DateTime.MinValue,
                LeftUtc = DateTime.UtcNow,
                StaySeconds = stay,
                Reason = reasonName,
                DuringCountdown = duringCountdown,
                ClientId = cred.ClientId
            });
            if (d.Visits.Count > MaxVisitsKept) d.Visits.RemoveAt(0);

            // ---- strikes
            string? strike = null;
            if (duringCountdown) strike = "left during the start countdown";
            else if (stay >= 0f && stay < QuickLeave && d.Visits.Count >= 2) strike = "rejoined and left again after only " + stay.ToString("0") + " s";

            if (strike != null) d.Strikes.Add(new KeyValuePair<float, string>(now, strike));
            d.Strikes.RemoveAll(s => now - s.Key > StrikeMemorySeconds);

            // ---- bot wave: different accounts, one leave each, all at the countdown
            bool waveActive = duringCountdown && NoteCountdownLeave(d, cred, now);

            // ---- the account itself
            if (!d.Flagged && d.Strikes.Count >= StrikesNeeded) Flag(d, cred, StrikeReason(d), now, alarm: true);

            if (duringCountdown && (d.Flagged || waveActive)) ScheduleRestart(now);
        }

        /// <summary>GameStartManager.ResetStartState prefix: remembers that a running countdown was just cancelled.</summary>
        internal static void NoteCountdownReset(GameStartManager? manager)
        {
            if (manager != null && manager.startState == GameStartManager.StartingStates.Countdown) countdownResetAt = Time.realtimeSinceStartup;
        }

        /// <summary>LobbyBehaviour.Start postfix (every return to the lobby, not only a new room).</summary>
        internal static void OnLobbyStart()
        {
            restartsThisLobby = 0;
            restartDueAt = -1f;
            restartCapLogged = false;

            var client = AmongUsClient.Instance;
            int gameId = client != null ? client.GameId : 0;
            if (gameId == lobbyGameId) return;

            // a different room: the connections, the wave and the rate limits belonged to the old one (dossiers and the blocklist stay)
            lobbyGameId = gameId;
            activeVisits.Clear();
            lastEnforce.Clear();
            waveEvents.Clear();
            waveLoggedKeys.Clear();
            waveActiveUntil = -1f;
        }

        /// <summary>GameStartManager.Update postfix (lobby, every frame): scan, blocklist reload and the deferred countdown restart.</summary>
        internal static void Tick(GameStartManager? manager)
        {
            var client = AmongUsClient.Instance;
            if (client == null || !client.AmHost || manager == null) return;

            Ensure();
            if (!IsOn) return;

            float now = Time.realtimeSinceStartup;
            if (now < nextTick) return;
            nextTick = now + 0.25f;

            if (now >= nextBlocklistCheck)
            {
                nextBlocklistCheck = now + 3f;
                LoadBlocklist(false);
            }

            if (now >= nextScan)
            {
                nextScan = now + 1f;
                ScanClients(now);
            }

            if (restartDueAt >= 0f && now >= restartDueAt)
            {
                restartDueAt = -1f;
                TryRestartCountdown(manager);
            }
        }

        // ------------------------------------------------------------------ connections
        private static void TrackActive(Credentials c, float now, bool approximate)
        {
            if (c.ClientId < 0) return;

            if (activeVisits.TryGetValue(c.ClientId, out ActiveVisit? visit) && visit != null)
            {
                Absorb(visit.Seen, c);
                return;
            }

            activeVisits[c.ClientId] = new ActiveVisit
            {
                ClientId = c.ClientId,
                JoinedAt = now,
                JoinedUtc = DateTime.UtcNow,
                Approximate = approximate,
                Seen = c.Copy()
            };
        }

        private static void ScanClients(float now)
        {
            try
            {
                var client = AmongUsClient.Instance;
                var all = client != null ? client.allClients : null;
                if (client == null || all == null) return;

                var present = new HashSet<int>();
                foreach (ClientData? data in all.ToArray())
                {
                    if (data == null || data.Id == client.ClientId) continue;

                    Credentials c = Read(data);
                    present.Add(c.ClientId);
                    TrackActive(c, now, approximate: true);
                    if (IsBlocked(c)) EnforceBlocked(data, c, now, "lobby scan");
                }

                // connections that vanished without OnPlayerLeft ever reaching us
                if (activeVisits.Count > present.Count)
                {
                    foreach (int id in activeVisits.Keys.Where(id => !present.Contains(id)).ToList()) activeVisits.Remove(id);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC BotGuard]: connection scan failed: " + ex.Message);
            }
        }

        private static bool IsBlocked(Credentials c)
        {
            return (c.Puid.Length > 0 && blockedPuids.Contains(c.Puid)) || (c.FriendCode.Length > 0 && blockedCodes.Contains(c.FriendCode));
        }

        private static bool CountdownRunning()
        {
            try
            {
                var manager = FACGameStartHelper.Manager();
                return manager != null && manager.startState == GameStartManager.StartingStates.Countdown;
            }
            catch { return false; }
        }

        private static bool WasCountdown(float now)
        {
            return CountdownRunning() || now - countdownResetAt < ResetWindowSeconds;
        }

        // ------------------------------------------------------------------ blocking a returning bot
        private static void EnforceBlocked(ClientData client, Credentials c, float now, string where)
        {
            if (!HostCanAct) return;
            if (lastEnforce.TryGetValue(c.ClientId, out float last) && now - last < EnforceRepeatSeconds) return;
            lastEnforce[c.ClientId] = now;
            if (lastEnforce.Count > 200) lastEnforce.Clear();

            // a staff member whose account ended up on the list by mistake is never dropped
            if (ExpertManagerPlugin.IsProtectedFromPunishment(c.FriendCode, c.Puid)) return;

            string line = "REJOIN BLOCKED (" + where + ") " + DateTime.UtcNow.ToString("HH:mm:ss") + "Z  client " + c.ClientId
                + "  name '" + c.Name + "'  friend code '" + (c.FriendCode.Length > 0 ? c.FriendCode : "-") + "'  PUID (RAW) '" + (c.Puid.Length > 0 ? c.Puid : "-")
                + "'  platform " + (c.Platform.Length > 0 ? c.Platform : "?") + "  level " + (c.Level >= 0 ? c.Level.ToString() : "?");
            AppendLog(line);
            System.Console.WriteLine("[FAC BotGuard]: " + line);

            // kicking a connection while the countdown runs makes the game cancel it: begin it again afterwards
            if (CountdownRunning()) ScheduleRestart(now);

            string reason = "[BOT GUARD]: identification profile matches a known lobby-disruption bot (" + where + ")";
            ExpertManagerPlugin.PunishPlayer(client, reason, BanBots ? 0 : 1);
        }

        // ------------------------------------------------------------------ flagging
        private static string StrikeReason(Dossier d)
        {
            return d.Strikes.Count + " strike(s) within " + (StrikeMemorySeconds / 60f).ToString("0") + " min: " + string.Join("; ", d.Strikes.Select(s => s.Value));
        }

        private static void Flag(Dossier d, Credentials cred, string why, float now, bool alarm)
        {
            if (d.Flagged) return;
            d.Flagged = true;
            Learn(d, cred);

            BlockIdentity(d, why);
            WriteBlock("BOT FLAGGED", d, why);

            // the normal ban machinery as well (the radar kicks listed accounts too): friend code -> BanPlayers.txt, a guest's raw PUID -> this session
            try
            {
                if (WriteBanList && d.FriendCode.Length > 0) ExpertManagerPlugin.AppendBanEntryToOurList(d.FriendCode, d.Puid, d.Names.Count > 0 ? d.Names[0] : "bot");
                else if (d.FriendCode.Length > 0 && !ExpertManagerPlugin.bannedPuidsAndCodes.Contains(d.FriendCode)) ExpertManagerPlugin.bannedPuidsAndCodes.Add(d.FriendCode);

                if (d.Puid.Length > 0 && !ExpertManagerPlugin.bannedPuidsAndCodes.Contains(d.Puid)) ExpertManagerPlugin.bannedPuidsAndCodes.Add(d.Puid);
            }
            catch { }

            // SecretMatchLogs.txt: no PUID here on purpose (AppendRuntimeLog masks it); the raw credentials are in FAC_BotLog.txt
            ExpertManagerPlugin.AppendRuntimeLog("[BotGuard] flagged '" + DisplayName(d) + "' FriendCode='" + d.FriendCode + "': " + why + ". Raw credentials: " + LogFileName);

            try
            {
                string code = d.FriendCode.Length > 0 ? d.FriendCode : "no friend code";
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FF5555><b>[FAC BOT GUARD]</b></color> flagged <color=#FFD700>" + DisplayName(d) + "</color> (" + code + "): " + why
                    + ". Credentials saved to " + LogFileName + "; it is " + (BanBots ? "banned" : "kicked") + " if it comes back.");
                if (alarm) ExpertManagerPlugin.PlayReactorAlarm("cheat");
            }
            catch { }
        }

        // ------------------------------------------------------------------ bot wave
        private static bool NoteCountdownLeave(Dossier d, Credentials cred, float now)
        {
            waveEvents.RemoveAll(e => now - e.Time > WaveWindow);
            waveEvents.Add(new WaveEvent { Time = now, Key = KeyOf(cred), Who = d, Cred = cred.Copy() });

            bool wasActive = now < waveActiveUntil;
            int distinct = waveEvents.Select(e => e.Key).Distinct().Count();
            if (!wasActive && distinct < WaveNeeded) return false;

            List<WaveEvent> members = waveEvents.GroupBy(e => e.Key).Select(g => g.Last()).ToList();

            if (!wasActive)
            {
                waveLoggedKeys.Clear();
                var names = members.Select(m => m.Cred.Name.ToLowerInvariant()).Where(n => n.Length > 0).ToList();
                string header = "######## BOT WAVE " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + "Z ########\n"
                    + members.Count + " different accounts left during the start countdown within " + WaveWindow.ToString("0") + " s (lobby: " + LobbyDescription() + ").\n"
                    + "Common traits -> platform: " + Top(members.Select(m => m.Cred.Platform))
                    + " | level: " + Top(members.Select(m => m.Cred.Level >= 0 ? m.Cred.Level.ToString() : string.Empty))
                    + " | colour id: " + Top(members.Select(m => m.Cred.ColorId >= 0 ? m.Cred.ColorId.ToString() : string.Empty))
                    + " | common name prefix: " + CommonPrefix(names);
                AppendLog("\n" + header);
                System.Console.WriteLine("[FAC BotGuard]: BOT WAVE: " + members.Count + " different accounts left during the start countdown. Details and raw credentials: " + LogFileName);
                ExpertManagerPlugin.AppendRuntimeLog("[BotGuard] bot wave: " + members.Count + " different accounts left during the countdown within " + WaveWindow.ToString("0") + " s. Raw credentials: " + LogFileName);
                try { ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FF5555><b>[FAC BOT GUARD]</b></color> bot wave: " + members.Count + " different accounts left during the countdown. The countdown is restarted automatically, details in " + LogFileName + "."); }
                catch { }
            }

            waveActiveUntil = now + WaveWindow;

            foreach (WaveEvent member in members)
            {
                if (!waveLoggedKeys.Add(member.Key)) continue;

                Learn(member.Who, member.Cred);
                WriteBlock("BOT WAVE MEMBER (unconfirmed)", member.Who, "one of " + members.Count + " different accounts that left during the countdown within " + WaveWindow.ToString("0") + " s");

                if (BanWave && !member.Who.Flagged) Flag(member.Who, member.Cred, "member of a bot wave (" + members.Count + " accounts left during the countdown)", now, alarm: false);
            }
            return true;
        }

        private static string Top(IEnumerable<string> values)
        {
            IEnumerable<string> groups = values.Where(v => v.Length > 0).GroupBy(v => v).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key + " x" + g.Count());
            string text = string.Join(", ", groups);
            return text.Length > 0 ? text : "-";
        }

        private static string CommonPrefix(List<string> names)
        {
            if (names.Count < 2) return "-";

            string prefix = names[0];
            foreach (string name in names)
            {
                int length = 0;
                while (length < prefix.Length && length < name.Length && prefix[length] == name[length]) length++;
                prefix = prefix.Substring(0, length);
                if (prefix.Length == 0) break;
            }
            return prefix.Length >= 3 ? "'" + prefix + "'" : "-";
        }

        // ------------------------------------------------------------------ countdown restart
        private static void ScheduleRestart(float now)
        {
            if (!RestartWanted || !HostCanAct) return;
            if (restartDueAt < 0f) restartDueAt = now + RestartDelaySeconds;
        }

        private static void TryRestartCountdown(GameStartManager manager)
        {
            try
            {
                if (!RestartWanted || !HostCanAct) return;
                if (manager.startState != GameStartManager.StartingStates.NotStarting) return; // already running again (the host pressed Start itself)
                if (global::ShipStatus.Instance != null || global::LobbyBehaviour.Instance == null) return;

                int max = MaxRestarts;
                if (restartsThisLobby >= max)
                {
                    if (!restartCapLogged)
                    {
                        restartCapLogged = true;
                        System.Console.WriteLine("[FAC BotGuard]: the countdown was cancelled again but the limit of " + max + " automatic restarts for this lobby is used up: press Start yourself.");
                        try { ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FFFF00>[FAC BOT GUARD]</color> the countdown was cancelled again; the limit of " + max + " automatic restarts is used up, press Start yourself."); }
                        catch { }
                    }
                    return;
                }

                restartsThisLobby++;
                if (FACGameStartHelper.BeginCountdown("[BOT GUARD] a bot cancelled the countdown: starting it again (" + restartsThisLobby + "/" + max + ")"))
                {
                    try { ExpertManagerPlugin.SendLocalCommandFeedback("<color=#00FFFF>[FAC BOT GUARD]</color> a bot cancelled the countdown: it was started again (" + restartsThisLobby + "/" + max + ")."); }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC BotGuard]: could not restart the countdown: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ the log (RAW credentials: these are bots)
        private static string LobbyDescription()
        {
            string code = "?", region = "?";
            int clients = 0;

            try
            {
                var client = AmongUsClient.Instance;
                if (client != null)
                {
                    if (client.GameId != 0) code = GameCode.IntToGameName(client.GameId);
                    clients = client.allClients != null ? client.allClients.Count : 0;
                }
            }
            catch { }

            try
            {
                if (ServerManager.Instance != null && ServerManager.Instance.CurrentRegion != null) region = ServerManager.Instance.CurrentRegion.Name;
            }
            catch { }

            return code + ", region " + region + ", " + clients + " client(s) connected";
        }

        private static void WriteBlock(string title, Dossier d, string why)
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("==== " + title + "   " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + "Z ====");
            sb.AppendLine("Why:                    " + why);
            sb.AppendLine("Lobby:                  " + LobbyDescription());
            sb.AppendLine("Name(s):                " + (d.Names.Count > 0 ? string.Join(", ", d.Names) : "(not synced)"));
            sb.AppendLine("Friend code:            " + (d.FriendCode.Length > 0 ? d.FriendCode : "(none: guest, or not synced)"));
            sb.AppendLine("PUID (RAW, NOT hashed): " + (d.Puid.Length > 0 ? d.Puid : "(not available)"));
            sb.AppendLine("Platform:               " + (d.Platform.Length > 0 ? d.Platform : "(not synced)"));
            sb.AppendLine("Level:                  " + (d.Level >= 0 ? d.Level + " (the game shows " + (d.Level + 1) + ")" : "(not synced)"));
            sb.AppendLine("Colour id:              " + (d.ColorId >= 0 ? d.ColorId.ToString() : "(not synced)"));
            sb.AppendLine("Client id(s):           " + (d.ClientIds.Count > 0 ? string.Join(", ", d.ClientIds.OrderBy(i => i)) : "?"));
            sb.AppendLine("Visits (" + d.Visits.Count + "):");

            for (int i = 0; i < d.Visits.Count; i++)
            {
                Visit v = d.Visits[i];
                string joined = v.JoinedUtc == DateTime.MinValue ? "?" : v.JoinedUtc.ToString("HH:mm:ss") + "Z";
                string stay = v.StaySeconds >= 0f ? v.StaySeconds.ToString("0") + " s" : "?";
                sb.AppendLine("  #" + (i + 1) + "  client " + v.ClientId + "  joined " + joined + "  left " + v.LeftUtc.ToString("HH:mm:ss") + "Z  stayed " + stay
                    + "  reason " + v.Reason + "  during the countdown: " + (v.DuringCountdown ? "YES" : "no"));
            }

            AppendLog(sb.ToString().TrimEnd());

            System.Console.WriteLine("[FAC BotGuard]: " + title + " name='" + (d.Names.Count > 0 ? string.Join(", ", d.Names) : "?") + "' friendcode='" + d.FriendCode
                + "' puid='" + d.Puid + "' platform=" + (d.Platform.Length > 0 ? d.Platform : "?") + " level=" + (d.Level >= 0 ? d.Level.ToString() : "?")
                + " client(s)=" + string.Join(",", d.ClientIds) + " | " + why);
        }

        private static void AppendLog(string text)
        {
            try
            {
                lock (fileLock)
                {
                    Directory.CreateDirectory(ExpertManagerPlugin.FAC_DataFolder);
                    File.AppendAllText(LogPath, text + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC BotGuard]: could not write " + LogFileName + ": " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ the blocklist file
        private static DateTime StampOf(string path)
        {
            try { return File.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        private static void LoadBlocklist(bool force)
        {
            try
            {
                string path = BlocklistPath;

                // the file is the source of truth: a deleted file means an empty list, and a new header is written so the format is explained
                if (!File.Exists(path))
                {
                    blockedPuids.Clear();
                    blockedCodes.Clear();

                    lock (fileLock)
                    {
                        Directory.CreateDirectory(ExpertManagerPlugin.FAC_DataFolder);
                        File.WriteAllText(path,
                            "# FAC_BotBlocklist.txt - accounts the Bot Guard drops when they connect (RAW PUIDs, these are bots)\n" +
                            "# One bot per line:  puid=<raw puid>|code=<friend code>|name=<name>|since=<utc>|why=<reason>\n" +
                            "# A bare PUID or friend code (it contains a '#') on its own line works too. Delete a line to unblock an account; the file is re-read when it changes.\n",
                            Encoding.UTF8);
                    }

                    blocklistLoaded = true;
                    blocklistStamp = StampOf(path);
                    return;
                }

                DateTime stamp = StampOf(path);
                if (blocklistLoaded && !force && stamp == blocklistStamp) return;

                var puids = new HashSet<string>(StringComparer.Ordinal);
                var codes = new HashSet<string>(StringComparer.Ordinal);

                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;

                    if (line.IndexOf('=') < 0)
                    {
                        string bare = line.ToLowerInvariant();
                        if (bare.Contains('#')) codes.Add(bare); else puids.Add(bare);
                        continue;
                    }

                    foreach (string field in line.Split('|'))
                    {
                        int equals = field.IndexOf('=');
                        if (equals <= 0) continue;

                        string key = field.Substring(0, equals).Trim().ToLowerInvariant();
                        string value = field.Substring(equals + 1).Trim().ToLowerInvariant();
                        if (value.Length == 0) continue;

                        if (key == "puid") puids.Add(value);
                        else if (key == "code") codes.Add(value);
                    }
                }

                blockedPuids.Clear();
                foreach (string p in puids) blockedPuids.Add(p);
                blockedCodes.Clear();
                foreach (string c in codes) blockedCodes.Add(c);

                blocklistLoaded = true;
                blocklistStamp = stamp;
                System.Console.WriteLine("[FAC BotGuard]: " + BlocklistFileName + " loaded: " + blockedPuids.Count + " PUID(s), " + blockedCodes.Count + " friend code(s).");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC BotGuard]: could not read " + BlocklistFileName + ": " + ex.Message);
            }
        }

        private static void BlockIdentity(Dossier d, string why)
        {
            LoadBlocklist(false); // makes sure the file and the sets exist before the new entry goes in

            bool changed = false;
            if (d.Puid.Length > 0) changed |= blockedPuids.Add(d.Puid);
            if (d.FriendCode.Length > 0) changed |= blockedCodes.Add(d.FriendCode);
            if (!changed) return;

            try
            {
                string line = "puid=" + d.Puid + "|code=" + d.FriendCode + "|name=" + Clean(d.Names.Count > 0 ? d.Names[0] : string.Empty, 40)
                    + "|since=" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss") + "Z|why=" + Clean(why, 120);

                lock (fileLock)
                {
                    File.AppendAllText(BlocklistPath, line + Environment.NewLine, Encoding.UTF8);
                }
                blocklistStamp = StampOf(BlocklistPath); // our own write is not a reason to reload
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC BotGuard]: could not save " + BlocklistFileName + " (the bot is still blocked for this session): " + ex.Message);
            }
        }
    }

    // ============================================================================
    //  The Harmony side of the Bot Guard. Every hook runs on every client but FACBotGuard only acts on the HOST; every hook is wrapped so that a problem
    //  here can never block the game. Several mods patch the same methods (OnPlayerJoined / OnPlayerLeft / ResetStartState / GameStartManager.Update):
    //  Harmony runs all of them, none of these hooks changes a result or skips an original.
    // ============================================================================
    [HarmonyPatch]
    internal static class FACBotGuardHooks
    {
        [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnPlayerJoined))]
        [HarmonyPostfix]
        public static void OnPlayerJoined_Postfix([HarmonyArgument(0)] ClientData data)
        {
            try { FACBotGuard.OnJoined(data); }
            catch { }
        }

        // a prefix: the leaving player's character (name, friend code) still exists here
        [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnPlayerLeft))]
        [HarmonyPrefix]
        public static void OnPlayerLeft_Prefix([HarmonyArgument(0)] ClientData data, [HarmonyArgument(1)] DisconnectReasons reason)
        {
            try { FACBotGuard.OnLeft(data, reason); }
            catch { }
        }

        [HarmonyPatch(typeof(global::GameStartManager), nameof(global::GameStartManager.ResetStartState))]
        [HarmonyPrefix]
        public static void ResetStartState_Prefix(global::GameStartManager __instance)
        {
            try { FACBotGuard.NoteCountdownReset(__instance); }
            catch { }
        }

        [HarmonyPatch(typeof(global::GameStartManager), nameof(global::GameStartManager.Update))]
        [HarmonyPostfix]
        public static void GameStartManager_Update_Postfix(global::GameStartManager __instance)
        {
            try { FACBotGuard.Tick(__instance); }
            catch { }
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void LobbyStart_Postfix()
        {
            try { FACBotGuard.OnLobbyStart(); }
            catch { }
        }
    }
}
