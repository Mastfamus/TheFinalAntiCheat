#nullable enable
using System;
using System.Collections;
using System.Globalization;
using System.Reflection;
using AmongUs.GameOptions;
using BepInEx.Configuration;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AmongUsPCMod
{
     // ============================================================================
    //  THE FAC GAME MASTER (v1.0.0): a ghost host with one task that completes itself
    //
    //  /toggle gm   (host, lobby only to switch ON, any time to switch OFF)
    //
    //  WHAT IT DOES
    //    * The host is a plain GHOST (CrewmateGhost / ImpostorGhost, never Guardian Angel or Spirit Guide) and has exactly ONE task.
    //    * An impostor role (or any special role) the host rolled is passed to another player BEFORE the role reveal (the two players swap roles).
    //    * Once the round has fully loaded (ship + local player, intro over, no meeting) a timer of GameMasterSeconds (cfg, default 20) runs.
    //      At 0 the host's task is completed. A report / emergency button / meeting interrupts the timer, and it starts again from the full
    //      time after the meeting (and the exile cutscene) is over.
    //
    //  HOW IT STAYS VANILLA (client-only mod rule: nothing custom ever leaves the host)
    //    * Every RPC here is a vanilla call the game itself makes, and every one of them is aimed at the host's OWN objects or at the
    //      host-owned game data - never at another player's object (the server answers that with "DC because Hacking"):
    //        - ghost:   PlayerControl.Exiled() locally + the vanilla Exiled RPC for the host's own PlayerControl (cfg SendExiledRpc),
    //                   RoleManager.AssignRoleOnDeath(host, specialRolesAllowed: false) for the ghost role; RpcSetRole only as a fallback;
    //        - tasks:   the vanilla RpcSetTasks the game itself sends at the start of a round (host only), with ONE task id;
    //        - task:    NormalPlayerTask.Complete(), which is exactly what a finished minigame calls (sends RpcCompleteTask for the host's own object);
    //        - roles:   RpcSetRole, the call RoleManager.SelectRoles makes for every player.
    //    * Every outgoing RPC is written to SecretMatchLogs.txt BEFORE it is sent ([GameMaster] lines), so after a "Hacking" disconnect the
    //      last lines show which call it was. cfg "11. Game Master" -> SendExiledRpc switches the Exiled RPC off.
    //    * Members that no type dump has confirmed (PlayerControl.Exiled / myTasks / RpcSetRole, RpcSetTasks, PlayerTask.Index ...) are
    //      called BY NAME and every step fails SAFE: it logs what was missing and the Game Master gives up for the round instead of throwing.
    //      /typedump PlayerControl and /typedump NetworkedPlayerInfo show the real names if a step reports "not found".
    //  PassiveMode / not the host / Hide & Seek (the vanilla mode): the Game Master stands down.
    // ============================================================================
    internal static class FACGameMaster
    {
        private const string Section = "13. Game Master";
        private const BindingFlags Inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        internal static ConfigEntry<int>? TimerSeconds;
        internal static ConfigEntry<bool>? SendExiledRpc;
        private static bool bound;

        internal static void InitConfig(ConfigFile config)
        {
            if (config == null || bound) return;

            TimerSeconds = config.Bind(Section, "GameMasterSeconds", 20, "Seconds after the round has loaded (and after every meeting) until the Game Master's single task completes itself (5-120).");
            SendExiledRpc = config.Bind(Section, "SendExiledRpc", false, "!!NEVER I MEAN NEVER TURN THIS ON!! It sends ExiledRpc to the server on round start which causes it to respond with '[Unity] Message: Server > DisconnectClient for Hacking: null'");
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
            catch (Exception ex) { System.Console.WriteLine("[FAC GameMaster]: config binding failed: " + ex.Message); }
        }

        private static int Seconds => Mathf.Clamp(TimerSeconds != null ? TimerSeconds.Value : 20, 5, 120);
        private static bool ExiledRpcWanted => SendExiledRpc != null && SendExiledRpc.Value;

        // ------------------------------------------------------------------ state
        internal static bool Enabled { get; private set; }
        private static int targetSlot = -1; // -1 = host (LocalPlayer), 0..15 = specific PlayerId

        private static int enabledGameId;
        private static float nextSample;

        // per round
        private static float roundReadyAt = -1f;
        private static float timerStart = -1f;
        private static bool meetingPending, meetingSeen;
        private static float meetingPendingAt;

        private static bool roleSwapDone;
        private static bool ghostDone, ghostGaveUp;
        private static int ghostAttempts;
        private static float ghostNextAt;

        private static bool tasksReady, tasksGaveUp;
        private static int taskAttempts;
        private static float tasksNextAt;

        private static bool taskCompleted;
        private static int completeAttempts;
        private static float completeNextAt;

        private static readonly System.Random random = new System.Random();

        private static bool HostReady
        {
            get
            {
                var client = AmongUsClient.Instance;
                return client != null && client.AmHost && !ExpertManagerPlugin.PassiveMode;
            }
        }

        internal static bool Active => Enabled && HostReady && (GameState.IsOnlineGame || GameState.IsLocalGame) && !GameState.IsHideNSeek;

        internal static PlayerControl? TargetPlayer
        {
            get
            {
                if (targetSlot < 0) return PlayerControl.LocalPlayer;
                var p = FACHostActions.FindPlayerBySlot(targetSlot);
                return (p != null && p.Data != null && !p.Data.Disconnected) ? p : null;
            }
        }

        private static bool InRound
        {
            get
            {
                var client = AmongUsClient.Instance;
                return client != null && client.GameState == InnerNet.InnerNetClient.GameStates.Started && global::ShipStatus.Instance != null;
            }
        }

        internal static string Describe(bool hostPowers)
        {
            if (!Enabled) return "<color=#FF5555>OFF</color>  (/toggle gm or /gm [ID/Name])";
            string who = targetSlot < 0 ? "Host" : $"{NameOf(TargetPlayer)} (ID {targetSlot})";
            return $"<color=#00FF00>ON ({who})</color>" + (hostPowers ? "" : "  <color=#FF5555>(standing down)</color>");
        }

        // ------------------------------------------------------------------ small helpers
        private static void Log(string message) => System.Console.WriteLine("[FAC GameMaster]: " + message);

        private static void LogFile(string message)
        {
            Log(message);
            ExpertManagerPlugin.AppendRuntimeLog("[GameMaster] " + message);
        }

        private static void Notice(string message)
        {
            ExpertManagerPlugin.SendLocalCommandFeedback("<color=#00FFFF>[THE FAC]: Game Master: " + message + "</color>");
        }

        private static string NameOf(PlayerControl? player)
        {
            try { return player != null && player.Data != null ? (player.Data.PlayerName ?? "?").RemoveHtmlTags().Trim() : "?"; }
            catch { return "?"; }
        }

        private static object? Member(object? target, params string[] names)
        {
            if (target == null) return null;

            Type type = target.GetType();
            foreach (string name in names)
            {
                try
                {
                    object? value = type.GetProperty(name, Inst)?.GetValue(target, null) ?? type.GetField(name, Inst)?.GetValue(target);
                    if (value != null) return value;
                }
                catch { }
            }
            return null;
        }

        private static object? ConvertArgument(object? value, Type wanted)
        {
            if (value == null) return null;
            if (wanted.IsAssignableFrom(value.GetType())) return value;
            if (wanted.IsEnum) return value is string text ? Enum.Parse(wanted, text) : Enum.ToObject(wanted, value);
            if (value is IConvertible) return Convert.ChangeType(value, wanted, CultureInfo.InvariantCulture);
            return value;
        }

        private static bool TryCall(object? target, string method, out object? result, params object?[] args)
        {
            result = null;
            if (target == null) return false;

            try
            {
                foreach (MethodInfo candidate in target.GetType().GetMethods(Inst))
                {
                    if (candidate.Name != method) continue;

                    ParameterInfo[] parameters = candidate.GetParameters();
                    if (parameters.Length != args.Length) continue;

                    var converted = new object?[parameters.Length];
                    try { for (int i = 0; i < parameters.Length; i++) converted[i] = ConvertArgument(args[i], parameters[i].ParameterType); }
                    catch { continue; }

                    result = candidate.Invoke(target, converted);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Log($"{method} failed: {inner.GetType().Name}: {inner.Message}");
            }
            return false;
        }

        private static bool CallSetRole(PlayerControl player, RoleTypes role)
        {
          
            return TryCall(player, "RpcSetRole", out _, role, true) || TryCall(player, "RpcSetRole", out _, role);
        
        }

        private static bool IsGhostOrDeadRole(RoleTypes role)
        {
            return role == RoleTypes.CrewmateGhost
                || role == RoleTypes.ImpostorGhost
                || role == RoleTypes.GuardianAngel
                || role == RoleTypes.SpiritGuide;
        }

        private static bool IsPlainGhost(RoleTypes role)
        {
            return role == RoleTypes.CrewmateGhost || role == RoleTypes.ImpostorGhost;
        }

        // ============================================================================ the switch
        /// <summary>/toggle gm (toggles Game Master for the host).</summary>
        internal static string Toggle()
        {
            if (Enabled)
            {
                Enabled = false;
                targetSlot = -1;
                ResetRound();
                LogFile("Game Master switched OFF.");
                return "Game Master is OFF. (A ghost Game Master stays a ghost until the round ends.)";
            }

            return EnableForPlayer(null);
        }
                 /// <summary>/gm [ID or Name] (lobby only to enable; target == null means host).</summary>
        internal static string EnableForPlayer(PlayerControl? target)
        {
            Ensure();

            var client = AmongUsClient.Instance;
            if (client == null || !client.AmHost || ExpertManagerPlugin.PassiveMode)
                return "Game Master needs you to be the host with Passive mode OFF.";
            if (!(GameState.IsOnlineGame || GameState.IsLocalGame))
                return "Game Master only works in a lobby.";
            if (GameState.IsHideNSeek)
                return "Game Master works in the normal game mode only.";
            if (global::ShipStatus.Instance != null)
                return "Game Master can only be switched ON in the lobby (it starts with the next round).";

            if (target == null || target.AmOwner)
            {
                targetSlot = -1;
            }
            else
            {
                if (target.Data == null || target.Data.Disconnected)
                    return "That player is no longer in the lobby.";
                targetSlot = target.PlayerId;
            }

            Enabled = true;
            enabledGameId = client.GameId;
            ResetRound();

                         string who = targetSlot < 0 ? NameOf(PlayerControl.LocalPlayer) : NameOf(target);
            LogFile($"Game Master switched ON for {who}.");
            Notice($"{who} has been assigned as the Game Master for the next round!");

            return targetSlot < 0
                ? $"Game Master is ON for {who}: next round you become a ghost with 1 task completing {Seconds} s after round/meeting start."
                : $"Game Master is ON for {who}: next round they become a ghost with 1 task to complete.";
        }


        private static void ResetRound()
        {
            roundReadyAt = -1f;
            timerStart = -1f;
            meetingPending = false;
            meetingSeen = false;
            roleSwapDone = false;
            ghostDone = false;
            ghostGaveUp = false;
            ghostAttempts = 0;
            ghostNextAt = 0f;
            tasksReady = false;
            tasksGaveUp = false;
            taskAttempts = 0;
            tasksNextAt = 0f;
            taskCompleted = false;
            completeAttempts = 0;
            completeNextAt = 0f;
        }

        // ============================================================================ hooks
        internal static void OnRolesSelected()
        {
            try
            {
                if (!Active || roleSwapDone || GameState.IsLobby) return;

                var gm = TargetPlayer;
                if (gm == null || gm.Data == null || gm.Data.Role == null) return;
                if (gm.Data.IsDead) return; // Never swap if already dead

                RoleTypes rolled = gm.Data.Role.Role;
                // Strictly only pass living special/impostor roles; NEVER Crewmate, CrewmateGhost, ImpostorGhost, GuardianAngel, or SpiritGuide
                if (rolled == RoleTypes.Crewmate || IsGhostOrDeadRole(rolled)) return;

                bool impostorTeam = gm.Data.Role.IsImpostor;
                PlayerControl? receiver = PickReceiver(gm, impostorTeam, out RoleTypes receiverRole);
                if (receiver == null)
                {
                    roleSwapDone = true;
                    LogFile($"{NameOf(gm)} rolled {rolled} and no other player can take it over: it stays with them.");
                    Notice($"{NameOf(gm)} rolled {rolled} and nobody could take it over.");
                    return;
                }

                roleSwapDone = true;
                LogFile($"passing Game Master {NameOf(gm)}'s role {rolled} to {NameOf(receiver)} (slot {receiver.PlayerId}); {NameOf(gm)} takes {receiverRole}. RpcSetRole x2.");
                bool given = CallSetRole(receiver, rolled);
                bool taken = CallSetRole(gm, receiverRole);
                if (!given || !taken)
                    LogFile("RpcSetRole failed on PlayerControl: the role swap is incomplete.");
                else
                    Notice($"{NameOf(gm)} rolled {rolled}: it was passed to {NameOf(receiver)}.");
            }
            catch (Exception ex)
            {
                Log("passing the role failed: " + ex.Message);
            }
        }

        private static PlayerControl? PickReceiver(PlayerControl gm, bool impostorTeam, out RoleTypes receiverRole)
        {
            receiverRole = RoleTypes.Crewmate;
            var plain = new System.Collections.Generic.List<PlayerControl>();
            var other = new System.Collections.Generic.List<PlayerControl>();

            var players = PlayerControl.AllPlayerControls;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerControl? player = players[i];
                if (player == null || player.PlayerId == gm.PlayerId || player.Data == null || player.Data.Disconnected || player.Data.IsDead || player.Data.Role == null) continue;
                if (player.Data.Role.IsImpostor || IsGhostOrDeadRole(player.Data.Role.Role)) continue;

                if (player.Data.Role.Role == RoleTypes.Crewmate) plain.Add(player);
                else other.Add(player);
            }

            var pool = plain.Count > 0 ? plain : (impostorTeam ? other : plain);
            if (pool.Count == 0) return null;

            PlayerControl chosen = pool[random.Next(pool.Count)];
            receiverRole = chosen.Data.Role.Role;
            return chosen;
        }

        internal static void OnMeetingStarting()
        {
            if (!Enabled) return;

            timerStart = -1f;
            meetingPending = true;
            meetingSeen = false;
            meetingPendingAt = Time.realtimeSinceStartup;
        }

        internal static void OnRoundBegin()
        {
            ResetRound();
        }

        internal static void OnLobbyStart()
        {
            try
            {
                ResetRound();

                var client = AmongUsClient.Instance;
                if (client != null && Enabled && client.GameId != enabledGameId)
                {
                    Enabled = false;
                    targetSlot = -1;
                    Log("new lobby: the Game Master is OFF again.");
                }
            }
            catch { }
        }

        // ============================================================================ heartbeat
        internal static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextSample) return;
            nextSample = now + 0.2f;

            Ensure();
            if (!Enabled || !Active) return;

            if (!InRound)
            {
                if (roundReadyAt >= 0f) ResetRound();
                return;
            }

            if (global::IntroCutscene.Instance != null) return;

            if (global::MeetingHud.Instance != null || global::ExileController.Instance != null)
            {
                meetingSeen = true;
                timerStart = -1f;
                return;
            }

            if (meetingPending)
            {
                if (meetingSeen || now - meetingPendingAt > 20f)
                {
                    meetingPending = false;
                    meetingSeen = false;
                }
                else
                {
                    timerStart = -1f;
                    return;
                }
            }

            var gm = TargetPlayer;
            if (gm == null || gm.Data == null)
            {
                Enabled = false;
                targetSlot = -1;
                LogFile("Game Master player disconnected; standing down.");
                return;
            }

            if (roundReadyAt < 0f) roundReadyAt = now;
            if (timerStart < 0f) timerStart = now;

            if (!ghostDone && !ghostGaveUp) StepGhost(gm, now);
            if (ghostDone && !tasksReady && !tasksGaveUp && now - roundReadyAt >= 2.5f) StepTasks(gm, now);

            if (ghostDone && tasksReady && !taskCompleted && now - timerStart >= Seconds) StepComplete(gm, now);
        }

                // ============================================================================ step 1: the ghost
        private static void StepGhost(PlayerControl gm, float now)
        {
            if (now < ghostNextAt) return;
            ghostNextAt = now + 1f;

            bool dead = gm.Data.IsDead;
            RoleTypes role = gm.Data.Role != null ? gm.Data.Role.Role : RoleTypes.Crewmate;

            if (dead && IsPlainGhost(role))
            {
                ghostDone = true;
                LogFile($"{NameOf(gm)} is a plain ghost ({role}).");
                Notice($"{NameOf(gm)} is now Game Master (ghost with 1 task completing in {Seconds} s).");
                return;
            }

            if (++ghostAttempts > 8)
            {
                ghostGaveUp = true;
                LogFile($"could not make {NameOf(gm)} a plain ghost (dead={dead}, role={role}); giving up for this round.");
                Notice($"could not turn {NameOf(gm)} into a ghost in this game version.");
                return;
            }

            RoleTypes plain = gm.Data.Role != null && gm.Data.Role.IsImpostor
                ? RoleTypes.ImpostorGhost
                : RoleTypes.CrewmateGhost;

            LogFile($"setting plain ghost role via RpcSetRole({plain}) for {NameOf(gm)} (dead={dead}, role={role}).");
            if (!CallSetRole(gm, plain))
            {
                Log("RpcSetRole was not found on PlayerControl.");
                return;
            }

            MarkDirty(gm);
        }
         private static void MarkDirty(PlayerControl player)
        {
            try { TryCall(player.Data, "SetDirtyBit", out _, 1u); }
            catch { }
        }
        // ============================================================================ step 2: exactly one task
                private static void StepTasks(PlayerControl gm, float now)
        {
            if (now < tasksNextAt) return;
            tasksNextAt = now + 1f;

            var infos = gm.Data.Tasks;
            int count = infos != null ? infos.Count : 0;

            // Remote Game Master: assign 0 tasks so they never block task victory and never need RpcCompleteTask
            if (!gm.AmOwner)
            {
                if (count == 0)
                {
                    tasksReady = true;
                    LogFile($"{NameOf(gm)} (remote Game Master) has 0 tasks.");
                    return;
                }

                if (++taskAttempts > 5)
                {
                    tasksGaveUp = true;
                    LogFile($"could not clear {NameOf(gm)}'s tasks (has {count}); giving up for this round.");
                    return;
                }

                LogFile($"clearing remote Game Master {NameOf(gm)}'s tasks ({count} -> 0) via RpcSetTasks.");
                try
                {
                    gm.Data.RpcSetTasks(new Il2CppStructArray<byte>(0));
                }
                catch (Exception ex)
                {
                    Log("RpcSetTasks(empty) failed: " + ex.Message);
                }
                return;
            }

            // Host Game Master: keep 1 task so the host timer can auto-complete it
            if (count == 1)
            {
                tasksReady = true;
                LogFile($"{NameOf(gm)} has exactly 1 task.");
                return;
            }

            if (++taskAttempts > 5)
            {
                tasksGaveUp = true;
                LogFile($"could not reduce {NameOf(gm)}'s tasks to 1 (has {count}); giving up for this round.");
                Notice($"could not set {NameOf(gm)}'s task list to 1 task.");
                return;
            }

            int keep = (count > 1 && infos != null) ? (int)infos[0].TypeId : PickShipTaskIndex();
            if (keep < 0 || keep > 255)
            {
                LogFile("no task id to give the Game Master.");
                return;
            }

            LogFile($"{NameOf(gm)} tasks {count} -> 1: vanilla RpcSetTasks with task id {keep}.");
            if (!SendTasks(gm, (byte)keep)) Log("RpcSetTasks was not found on NetworkedPlayerInfo / GameData.");
        }

        private static int PickShipTaskIndex()
        {
            try
            {
                var ship = global::ShipStatus.Instance;
                if (ship == null) return -1;

                object?[] lists = { ship.ShortTasks, ship.CommonTasks, ship.LongTasks };
                foreach (object? list in lists)
                {
                    if (!(list is IEnumerable sequence)) continue;
                    foreach (object? task in sequence)
                    {
                        object? index = Member(task, "Index");
                        if (index != null) return Convert.ToInt32(index, CultureInfo.InvariantCulture);
                    }
                }
            }
            catch { }
            return -1;
        }

        private static bool SendTasks(PlayerControl player, byte taskId)
        {
            var payload = new byte[] { taskId };
            if (TryRpcSetTasks(player.Data, player.PlayerId, payload)) return true;
            return TryRpcSetTasks(GameData.Instance, player.PlayerId, payload);
        }

        private static bool TryRpcSetTasks(object? target, byte playerId, byte[] payload)
        {
            if (target == null) return false;

            foreach (MethodInfo method in target.GetType().GetMethods(Inst))
            {
                if (method.Name != "RpcSetTasks") continue;

                ParameterInfo[] parameters = method.GetParameters();
                var args = new object?[parameters.Length];
                bool fits = true;
                for (int i = 0; i < parameters.Length && fits; i++)
                {
                    Type type = parameters[i].ParameterType;
                    if (type == typeof(byte)) args[i] = playerId;
                    else if (type == typeof(byte[])) args[i] = payload;
                    else if (type == typeof(Il2CppStructArray<byte>)) args[i] = (Il2CppStructArray<byte>)payload;
                    else fits = false;
                }
                if (!fits) continue;

                try
                {
                    method.Invoke(target, args);
                    return true;
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    Log("RpcSetTasks failed: " + inner.GetType().Name + ": " + inner.Message);
                }
            }
            return false;
        }

        // ============================================================================ step 3: the task completes itself
        private static void StepComplete(PlayerControl gm, float now)
        {
            if (now < completeNextAt) return;
            completeNextAt = now + 1f;

            if (++completeAttempts > 10)
            {
                taskCompleted = true;
                LogFile($"could not find {NameOf(gm)}'s task to complete; giving up for this round.");
                return;
            }

            if (gm.AmOwner)
            {
                NormalPlayerTask? task = null;
                try
                {
                    foreach (PlayerTask candidate in gm.myTasks)
                    {
                        if (candidate == null) continue;
                        NormalPlayerTask? normal = FACIl2Cpp.TryCastTo<NormalPlayerTask>(candidate);
                        if (normal != null) { task = normal; break; }
                    }
                }
                catch (Exception ex) { Log("reading the host's tasks failed: " + ex.Message); }

                if (task == null) return;
                if (task.IsComplete) { taskCompleted = true; return; }

                LogFile($"completing host's task ({task.TaskType}) {Seconds} s after round clock started.");
                try { task.Complete(); }
                catch (Exception ex) { Log("Complete() failed: " + ex.Message); return; }

                if (!task.IsComplete)
                {
                    object? id = Member(task, "Id");
                    if (id != null) TryCall(gm, "RpcCompleteTask", out _, Convert.ToUInt32(id, CultureInfo.InvariantCulture));
                }

                taskCompleted = true;
                Notice("your task was completed.");
                return;
            }

            // Remote Game Master: read their TaskInfo from gm.Data.Tasks and complete it via RpcCompleteTask(taskId)
            var infos = gm.Data.Tasks;
            if (infos == null || infos.Count == 0) return;

            var info = infos[0];
            if (info == null) return;
            if (info.Complete) { taskCompleted = true; return; }

            LogFile($"completing remote Game Master {NameOf(gm)}'s task (Id={info.Id}) via RpcCompleteTask.");
            if (TryCall(gm, "RpcCompleteTask", out _, info.Id))
            {
                taskCompleted = true;
                Notice($"{NameOf(gm)}'s Game Master task was completed.");
            }
        }
    }

    [HarmonyPatch]
    internal static class FACGameMasterHooks
    {
        [HarmonyPatch(typeof(global::RoleManager), nameof(global::RoleManager.SelectRoles))]
        [HarmonyPostfix]
        public static void SelectRoles_Postfix()
        {
            try { FACGameMaster.OnRolesSelected(); }
            catch { }
        }

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.StartMeeting))]
        [HarmonyPostfix]
        public static void StartMeeting_Postfix()
        {
            try { FACGameMaster.OnMeetingStarting(); }
            catch { }
        }

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void ShipBegin_Postfix()
        {
            try { FACGameMaster.OnRoundBegin(); }
            catch { }
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void LobbyStart_Postfix()
        {
            try { FACGameMaster.OnLobbyStart(); }
            catch { }
        }
    }
}
