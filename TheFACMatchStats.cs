#nullable enable
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using AmongUs.GameOptions;
using HarmonyLib;

namespace AmongUsPCMod
{

 // ============================================================================
    //  THE FAC MATCH STATS (v1.0.0): one place for "who had which role, how many kills, how many tasks"
    //
    //  Before this file the recap text was built three times (host /sum in Commands.cs, admin /sum in the admin proxy, the automatic recap in
    //  ExpertManagerPlugin) and only knew four roles. Now all of them call BuildRecapText / BuildRecapLines, and the summary panel calls
    //  BuildLiveStats, so every role (Impostor, Shapeshifter, Phantom, Viper, Crewmate, Scientist, Engineer, Noisemaker, Tracker, Detective,
    //  Judge, Guardian Angel, Influencer) and the kill / task counters show up everywhere.
    //
    //  Kills: PlayerControl.MurderPlayer runs on EVERY client when a kill happens, so the counter works for any client (host or not).
    //  A kill is only counted when the victim really is dead afterwards (a protected / failed attempt does not count) and only once per victim.
    //  Tasks: read live from GameData (the same data the vanilla task bar uses).
    //  Nothing here touches the network.
    // ============================================================================
  internal static class FACMatchStats
    {
        internal sealed class PlayerStat
        {
            public byte PlayerId;
            public string Name = "?";
            public RoleTypes Role;
            public bool ImpostorTeam;
            public bool Dead;
            public int Kills;
            public int TasksDone;
            public int TasksTotal;
        }

        private static readonly object statsLock = new object();
        private static readonly Dictionary<byte, int> kills = new Dictionary<byte, int>();
        private static readonly HashSet<byte> countedVictims = new HashSet<byte>();
        private static List<PlayerStat> lastRecap = new List<PlayerStat>();
        private static readonly Dictionary<byte, RoleTypes> lastAliveRole = new Dictionary<byte, RoleTypes>();
        private static readonly Dictionary<byte, (int done, int total)> lastTasks = new Dictionary<byte, (int done, int total)>();
        private static bool recapCapturedThisMatch = false;

        private static readonly Regex RichTextRegex = new Regex("<[^>]*>", RegexOptions.Compiled);

        private static readonly RoleTypes[] RoleOrder =
        {
            RoleTypes.Impostor, RoleTypes.Shapeshifter, RoleTypes.Phantom, RoleTypes.Viper,
            RoleTypes.Crewmate, RoleTypes.Scientist, RoleTypes.Engineer, RoleTypes.Noisemaker,
            RoleTypes.Tracker, RoleTypes.Detective, RoleTypes.Judge, RoleTypes.GuardianAngel
        };

        private static string Label(RoleTypes role)
        {
            if (RoleHelper.IsInfluencer(role)) return "Inf";
            switch (role)
            {
                case RoleTypes.Impostor: return "Imp(s)";
                case RoleTypes.Shapeshifter: return "SS";
                case RoleTypes.Phantom: return "Phantom";
                case RoleTypes.Viper: return "Viper";
                case RoleTypes.Crewmate: return "Crew";
                case RoleTypes.Scientist: return "Sci";
                case RoleTypes.Engineer: return "Eng";
                case RoleTypes.Noisemaker: return "NM";
                case RoleTypes.Tracker: return "Tracker";
                case RoleTypes.Detective: return "Det";
                case RoleTypes.Judge: return "Judge";
                case RoleTypes.GuardianAngel: return "GA";
                default: return role.ToString().ToUpperInvariant();
            }
        }

        private static RoleTypes Normalize(RoleTypes role)
        {
            if (role == RoleTypes.ImpostorGhost) return RoleTypes.Impostor;
            if (role == RoleTypes.CrewmateGhost) return RoleTypes.Crewmate;
            return role;
        }

        private static string CleanName(string? name)
        {
            string clean = RichTextRegex.Replace(name ?? "?", string.Empty).Trim();
            return clean.Length == 0 ? "?" : clean;
        }

        // ------------------------------------------------------------------ reset (ONLY when a new match begins!)
        internal static void ResetForNewMatch()
        {
            lock (statsLock)
            {
                kills.Clear();
                countedVictims.Clear();
                lastAliveRole.Clear();
                lastTasks.Clear();
                recapCapturedThisMatch = false;
            }
        }

        internal static void ResetKills() => ResetForNewMatch();
        internal static void ResetObserved() { }

        internal static int GetKills(byte playerId)
        {
            lock (statsLock)
            {
                return kills.TryGetValue(playerId, out int count) ? count : 0;
            }
        }

        internal static void OnMurder(PlayerControl? killer, PlayerControl? victim)
        {
            try
            {
                if (killer == null || victim == null || victim.Data == null || killer.PlayerId == victim.PlayerId) return;
                if (!victim.Data.IsDead) return;

                lock (statsLock)
                {
                    if (!countedVictims.Add(victim.PlayerId)) return;
                    kills[killer.PlayerId] = (kills.TryGetValue(killer.PlayerId, out int previous) ? previous : 0) + 1;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ live observation (roles + tasks)
        internal static void Observe(PlayerControl? player)
        {
            try
            {
                if (player == null || player.Data == null || player.Data.Disconnected) return;
                ObserveInfo(player.Data);
            }
            catch { }
        }

        internal static void ObserveAllLive()
        {
            try
            {
                var all = GameData.Instance != null ? GameData.Instance.AllPlayers : null;
                if (all == null) return;

                for (int i = 0; i < all.Count; i++)
                {
                    var info = all[i];
                    if (info != null && !info.Disconnected)
                    {
                        ObserveInfo(info);
                    }
                }
            }
            catch { }
        }

        private static void ObserveInfo(NetworkedPlayerInfo info)
        {
            if (!info.IsDead)
            {
                RoleTypes role = info.Role != null ? info.Role.Role : info.RoleType;
                if (!RoleHelper.IsGhost(role))
                {
                    lock (statsLock)
                    {
                        if (role != RoleTypes.Crewmate || !lastAliveRole.ContainsKey(info.PlayerId))
                        {
                            lastAliveRole[info.PlayerId] = role;
                        }
                    }
                }
            }
            else if (info.RoleWhenAlive.HasValue && !RoleHelper.IsGhost(info.RoleWhenAlive.Value))
            {
                RoleTypes aliveRole = Normalize(info.RoleWhenAlive.Value);
                lock (statsLock)
                {
                    if (aliveRole != RoleTypes.Crewmate || !lastAliveRole.ContainsKey(info.PlayerId))
                    {
                        lastAliveRole[info.PlayerId] = aliveRole;
                    }
                }
            }

            var tasks = info.Tasks;
            if (tasks != null && tasks.Count > 0)
            {
                int done = 0;
                int total = tasks.Count;
                for (int j = 0; j < total; j++)
                {
                    if (tasks[j] != null && tasks[j].Complete) done++;
                }
                lock (statsLock)
                {
                    lastTasks[info.PlayerId] = (done, total);
                }
            }
        }

        internal static void ObserveAssigned(byte playerId, RoleTypes role)
        {
            try
            {
                if (RoleHelper.IsGhost(role)) return;
                lock (statsLock) { lastAliveRole[playerId] = role; }
            }
            catch { }
        }

        private static bool IsImpostorSide(RoleTypes role)
        {
            return role == RoleTypes.Impostor || role == RoleTypes.Shapeshifter || role == RoleTypes.Phantom
                || role == RoleTypes.Viper || role == RoleTypes.ImpostorGhost
                || RoleHelper.IsImpostor(role);
        }

        private static RoleTypes ResolveRole(RoleTypes live, bool dead, bool liveImpostor, RoleTypes? remembered, RoleTypes? whenAlive, bool liveReliable)
        {
            RoleTypes current = Normalize(live);

            if (!dead && liveReliable)
            {
                return current;
            }

            RoleTypes? best = null;
            if (remembered.HasValue && !RoleHelper.IsGhost(remembered.Value)) best = remembered.Value;
            else if (dead && whenAlive.HasValue && !RoleHelper.IsGhost(whenAlive.Value)) best = Normalize(whenAlive.Value);

            if (best.HasValue)
            {
                if (liveImpostor && !IsImpostorSide(best.Value))
                {
                    return IsImpostorSide(current) ? current : RoleTypes.Impostor;
                }
                return best.Value;
            }

            return current;
        }

        private static RoleTypes? Remembered(byte playerId)
        {
            lock (statsLock)
            {
                return lastAliveRole.TryGetValue(playerId, out RoleTypes remembered) ? remembered : (RoleTypes?)null;
            }
        }

        private static (int done, int total) RememberedTasks(byte playerId)
        {
            lock (statsLock)
            {
                return lastTasks.TryGetValue(playerId, out var t) ? t : (0, 0);
            }
        }

        private static bool MatchIsRunning()
        {
           return GameState.IsShip && !GameState.IsLobby && !GameState.IsEnded;
        }

        private static List<PlayerStat> CurrentStats()
        {
            bool running = MatchIsRunning();
            if (running)
            {
                ObserveAllLive();
                return BuildLiveStats(true);
            }

            List<PlayerStat> frozen;
            lock (statsLock) { frozen = new List<PlayerStat>(lastRecap); }
            if (frozen.Count > 0) return frozen;

            return BuildLiveStats(false);
        }
         internal static List<PlayerStat> GetPanelStats() => CurrentStats();

        internal static RoleTypes RoleToShow(PlayerControl? player)
        {
            try
            {
                if (player == null || player.Data == null || player.Data.Role == null) return RoleTypes.Crewmate;
                Observe(player);

                var data = player.Data;
                RoleTypes? whenAlive = data.RoleWhenAlive.HasValue ? data.RoleWhenAlive.Value : (RoleTypes?)null;
                return ResolveRole(data.Role.Role, data.IsDead, data.Role.IsImpostor, Remembered(player.PlayerId), whenAlive, MatchIsRunning());
            }
            catch { return RoleTypes.Crewmate; }
        }

        internal static string BuildCounter(PlayerControl? player, RoleTypes role)
        {
            try
            {
                if (player == null || player.Data == null) return string.Empty;

                if (RoleHelper.IsImpostor(role))
                {
                    return $"<color=#FF1919>K:{GetKills(player.PlayerId)}</color>";
                }

                Observe(player);
                var (done, total) = RememberedTasks(player.PlayerId);
                return total > 0
                    ? $"<color=#00FF99>T:{done}/{total}</color>"
                    : string.Empty;
            }
            catch { return string.Empty; }
        }

        internal static List<PlayerStat> BuildLiveStats() => BuildLiveStats(MatchIsRunning());

        private static List<PlayerStat> BuildLiveStats(bool liveReliable)
        {
            var result = new List<PlayerStat>();
            try
            {
                var all = GameData.Instance != null ? GameData.Instance.AllPlayers : null;
                if (all == null) return result;

                for (int i = 0; i < all.Count; i++)
                {
                    var info = all[i];
                    if (info == null || info.Disconnected) continue;

                    RoleTypes liveRole = info.Role != null ? info.Role.Role : info.RoleType;
                    bool liveImpostor = info.Role != null ? info.Role.IsImpostor : IsImpostorSide(info.RoleType);
                    RoleTypes? whenAlive = info.RoleWhenAlive.HasValue ? info.RoleWhenAlive.Value : (RoleTypes?)null;

                    RoleTypes resolvedRole = ResolveRole(liveRole, info.IsDead, liveImpostor, Remembered(info.PlayerId), whenAlive, liveReliable);

                    int done = 0, total = 0;
                    var tasks = info.Tasks;
                    if (tasks != null && tasks.Count > 0)
                    {
                        total = tasks.Count;
                        for (int j = 0; j < total; j++)
                        {
                            if (tasks[j] != null && tasks[j].Complete) done++;
                        }
                    }
                    else
                    {
                        (done, total) = RememberedTasks(info.PlayerId);
                    }

                    var stat = new PlayerStat
                    {
                        PlayerId = info.PlayerId,
                        Name = CleanName(info.PlayerName),
                        Role = resolvedRole,
                        ImpostorTeam = IsImpostorSide(resolvedRole) || (liveReliable && liveImpostor),
                        Dead = info.IsDead,
                        Kills = GetKills(info.PlayerId),
                        TasksDone = done,
                        TasksTotal = total
                    };

                    result.Add(stat);
                }
            }
            catch { }
            return result;
        }

        internal static void CaptureFinalRecap()
        {
            lock (statsLock)
            {
                if (recapCapturedThisMatch && lastRecap.Count > 0) return;
            }

            if (MatchIsRunning())
            {
                ObserveAllLive();
            }

            List<PlayerStat> snapshot = BuildLiveStats(false);
            if (snapshot.Count == 0) return;

            lock (statsLock)
            {
                lastRecap = snapshot;
                recapCapturedThisMatch = true;
            }

            ExpertManagerPlugin.lastImpostors.Clear();
            ExpertManagerPlugin.lastEngineers.Clear();
            ExpertManagerPlugin.lastDetectives.Clear();
            ExpertManagerPlugin.lastJudges.Clear();
            foreach (PlayerStat stat in snapshot)
            {
                if (stat.ImpostorTeam) ExpertManagerPlugin.lastImpostors.Add(stat.Name);
                else if (stat.Role == RoleTypes.Engineer) ExpertManagerPlugin.lastEngineers.Add(stat.Name);
                else if (stat.Role == RoleTypes.Detective) ExpertManagerPlugin.lastDetectives.Add(stat.Name);
                else if (stat.Role == RoleTypes.Judge) ExpertManagerPlugin.lastJudges.Add(stat.Name);
            }
        }

        private static string Entry(PlayerStat stat)
        {
            return stat.ImpostorTeam
                ? $"{stat.Name} {stat.Kills}K"
                : $"{stat.Name} {stat.TasksDone}/{stat.TasksTotal}";
        }

        internal static List<string> BuildRecapLines(string winner)
        {
            List<PlayerStat> stats = CurrentStats();

            var lines = new List<string>
            {
                $"Winner: {winner}"
            };

            if (stats.Count == 0)
            {
                lines.Add("No player data is available yet.");
                return lines;
            }

            var shown = new HashSet<RoleTypes>();
            foreach (RoleTypes role in RoleOrder)
            {
                AddRoleLine(lines, stats, role, shown);
            }

            var unknown = new Dictionary<RoleTypes, List<PlayerStat>>();
            foreach (PlayerStat stat in stats)
            {
                if (shown.Contains(stat.Role)) continue;
                if (!unknown.TryGetValue(stat.Role, out List<PlayerStat>? list))
                {
                    list = new List<PlayerStat>();
                    unknown[stat.Role] = list;
                }
                list.Add(stat);
            }
            foreach (var pair in unknown)
            {
                lines.Add(Label(pair.Key) + ": " + string.Join(", ", pair.Value.ConvertAll(Entry)));
            }

            int totalKills = 0;
            foreach (PlayerStat stat in stats) totalKills += stat.Kills;
            lines.Add($"Total kills: {totalKills}");
            return lines;
        }

        private static void AddRoleLine(List<string> lines, List<PlayerStat> stats, RoleTypes role, HashSet<RoleTypes> shown)
        {
            var members = stats.FindAll(s => s.Role == role);
            if (members.Count == 0) return;

            shown.Add(role);
            lines.Add(Label(role) + ": " + string.Join(", ", members.ConvertAll(Entry)));
        }

        internal static string BuildRecapText(string winner)
        {
            return string.Join("\n", BuildRecapLines(winner));
        }

        internal static string RoleColor(PlayerStat stat) => RoleHelper.GetRoleColorCode(stat.Role);
        internal static string RoleName(PlayerStat stat) => RoleHelper.GetRoleName(stat.Role);

        internal static void SortForPanel(List<PlayerStat> stats)
        {
            stats.Sort((a, b) =>
            {
                int team = (b.ImpostorTeam ? 1 : 0).CompareTo(a.ImpostorTeam ? 1 : 0);
                if (team != 0) return team;
                int roleA = Array.IndexOf(RoleOrder, a.Role);
                int roleB = Array.IndexOf(RoleOrder, b.Role);
                if (roleA < 0) roleA = RoleOrder.Length;
                if (roleB < 0) roleB = RoleOrder.Length;
                int byRole = roleA.CompareTo(roleB);
                return byRole != 0 ? byRole : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }
    }

    // ----------------------------------------------------------------------------
    //  Hooks verified against FAC_ApiSnapshot_2026.12.1
    // ----------------------------------------------------------------------------
    [HarmonyPatch]
    internal static class FACMatchStatsPatches
    {
        // M PlayerControl::MurderPlayer(PlayerControl,MurderResultFlags):Void
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.MurderPlayer))]
        [HarmonyPostfix]
        public static void MurderPlayer_Postfix(global::PlayerControl __instance, [HarmonyArgument(0)] global::PlayerControl target)
        {
            FACMatchStats.OnMurder(__instance, target);
        }

        // M RoleManager::SetRole(PlayerControl,RoleTypes):Void
        [HarmonyPatch(typeof(global::RoleManager), nameof(global::RoleManager.SetRole))]
        [HarmonyPostfix]
        public static void RoleManagerSetRole_Postfix([HarmonyArgument(0)] global::PlayerControl targetPlayer, [HarmonyArgument(1)] RoleTypes roleType)
        {
            if (targetPlayer != null)
            {
                FACMatchStats.ObserveAssigned(targetPlayer.PlayerId, roleType);
                FACMatchStats.Observe(targetPlayer);
            }
        }

        // M GameData::CompleteTask(PlayerControl,UInt32):Void
        [HarmonyPatch(typeof(global::GameData), nameof(global::GameData.CompleteTask))]
        [HarmonyPostfix]
        public static void CompleteTask_Postfix([HarmonyArgument(0)] global::PlayerControl pc)
        {
            if (pc != null)
            {
                FACMatchStats.Observe(pc);
            }
        }

        // M ShipStatus::Begin():Void — Reset ONLY when a new ship/match actually begins
        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPrefix]
        public static void ShipBegin_Prefix()
        {
            FACMatchStats.ResetForNewMatch();
        }
               [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void ShipBegin_Postfix()
        {
            FACMatchStats.ObserveAllLive();
        }

        // M ShipStatus::FixedUpdate():Void — Keep roles and task counts synced continuously during the match
        private static int observeTickCounter = 0;

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.FixedUpdate))]
        [HarmonyPostfix]
        public static void ShipFixedUpdate_Postfix()
        {
            if (++observeTickCounter >= 30)
            {
                observeTickCounter = 0;
                FACMatchStats.ObserveAllLive();
            }
        }

        // M NetworkedPlayerInfo::OnGameEnd():Void — Snapshot BEFORE NetworkedPlayerInfo resets RoleType/Tasks
        [HarmonyPatch(typeof(global::NetworkedPlayerInfo), nameof(global::NetworkedPlayerInfo.OnGameEnd))]
        [HarmonyPrefix]
        public static void PlayerInfoOnGameEnd_Prefix()
        {
            FACMatchStats.CaptureFinalRecap();
        }

        // M AmongUsClient::OnGameEnd(EndGameResult):Void — Backup snapshot before game end flow
        [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnGameEnd))]
        [HarmonyPrefix]
        public static void ClientOnGameEnd_Prefix()
        {
            FACMatchStats.CaptureFinalRecap();
        }

        // M EndGameManager::Start():Void — Final fallback snapshot
        [HarmonyPatch(typeof(global::EndGameManager), nameof(global::EndGameManager.Start))]
        [HarmonyPrefix]
        public static void EndGameStart_Prefix()
        {
            FACMatchStats.CaptureFinalRecap();
        }
    }
}


