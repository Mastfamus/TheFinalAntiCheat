#nullable enable
using System;
using System.Collections.Generic;
using HarmonyLib;
using Hazel;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ============================================================================
    //  VOTE KICK EXPLOIT SHIELD (v2.0.0)
    //
    //  What was wrong before:
    //    * The handler was registered on RpcCalls.Exiled (a host -> client RPC with no target byte), it read a single byte as "the target" and it was
    //      dormant, so nothing in the mod ever looked at a vote-kick.
    //    * It blamed `sender`, but the vote RPC has no sender: it goes to the shared VoteBanSystem object, not to a PlayerControl, and the router is never
    //      fed that object's packets.
    //
    //  How the vanilla vote-kick works (from the type dump of VoteBanSystem, game 2026.9.29):
    //    CmdAddVote(clientId)             the voter asks. The host calls AddVote(own id, clientId) directly, a client sends the vote RPC to the host.
    //    HandleRpc(callId, reader)        on the host: reads [int srcClient][int clientId] and calls AddVote(srcClient, clientId).
    //    AddVote(srcClient, clientId)     stores the vote in Votes and (host) removes the player once enough different clients voted.
    //  The `srcClient` inside the packet is supplied by the VOTER. Nothing proves it is the real sender, so a cheat menu can send three forged votes with
    //  three different names and get any player (an admin, a friend) kicked.
    //
    //  What this file does (host only, not in PassiveMode, cfg 5. Advanced Interceptions -> EnableVoteKickProtection):
    //    * A Harmony prefix on VoteBanSystem.AddVote judges every vote that reaches the host and answers "no" (returns false) for the ones that can't be real:
    //        - a vote while a match is running (vote-kick only exists in the lobby)
    //        - a voter that is not in the lobby, a vote against yourself, a vote against the host
    //        - a vote against an admin / global operator (ImmunePlayers.txt, same protection PunishPlayer gives)
    //        - one voter casting more than a few votes, or voting against several different players, in a short time (a bot)
    //        - votes of DIFFERENT voters on one target arriving faster than humans can click (the forged burst of a menu)
    //      Three of those in 10 s lock vote-kicking for 45 s (the host's own votes still work).
    //    * Nobody is kicked or banned for a vote: the sender of the packet can't be identified (the name in it may belong to an innocent player), so the
    //      host gets a local alert + a log line instead. The vote is simply dropped, which is all a vanilla host can do about it.
    //    * Self-check: if a remote vote reaches HandleRpc and AddVote's prefix did NOT run for it (the game compiled AddVote into HandleRpc),
    //      the guard says so in the console and judges the votes in HandleRpc from then on (it reads the same two ints from a COPY of the reader).
    //
    //  Client-only rules: nothing is sent. The only thing this does is make the host's own AddVote / HandleRpc return early.
    //  The old VoteKickHandler stays as a dormant stub because FACRpcRouterRegistry still constructs it.
    // ============================================================================
    internal sealed class VoteKickHandler : SecureRPCHandler
    {
        internal override byte CallId => FACVoteKickGuard.AddVoteCallId;

        // The real guard is the Harmony patch in FACVoteKickPatches below: the vote packet has no PlayerControl sender, so the router can't carry it.
        internal override bool IsDormant => true;
    }

    internal static class FACVoteKickGuard
    {
        // ---- tuning
        private const float RateWindowSeconds = 10f;
        private const int MaxVotesPerSourceInWindow = 4;
        private const float TargetMemorySeconds = 60f;
        private const int MaxTargetsPerSource = 2;
        private const float MinGapBetweenVotersSeconds = 0.6f;
        private const int StrikesBeforeLockdown = 3;
        private const float StrikeMemorySeconds = 10f;
        private const float LockdownSeconds = 45f;
        private const float NoticeSpacingSeconds = 4f;
        private const float LogSpacingSeconds = 2f;
        private const int VotesNeededToKick = 3;
        private const byte FallbackAddVoteCallId = 26; // RpcCalls.AddVote in every game version so far (older interops don't have the enum member)

        private sealed class SourceState
        {
            public float WindowStart;
            public int WindowCount;
            public readonly Dictionary<int, float> Targets = new Dictionary<int, float>(); // target client id -> last vote time
        }

        private sealed class TargetState
        {
            public float LastVoteAt = -100f;
            public int LastVoter;
            public readonly HashSet<int> Voters = new HashSet<int>();
        }

        private enum HookState { Unknown, Works, Failed }

        private static readonly Dictionary<int, SourceState> sources = new Dictionary<int, SourceState>();
        private static readonly Dictionary<int, TargetState> targets = new Dictionary<int, TargetState>();
        private static readonly Dictionary<string, float> noticeTimes = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> lastLogAt = new Dictionary<string, float>();
        private static readonly Dictionary<string, int> suppressedLogs = new Dictionary<string, int>();
        private static readonly HashSet<string> warned = new HashSet<string>();

        private static int strikes;
        private static float lastStrikeAt = -100f;
        private static float lockedUntil;

        private static HookState hook = HookState.Unknown;
        private static int addVoteHits;

        // ------------------------------------------------------------------ the RPC id
        private static byte addVoteCallId;
        private static bool addVoteResolved;

        /// <summary>RpcCalls.AddVote when this interop has it, otherwise 26.</summary>
        internal static byte AddVoteCallId
        {
            get
            {
                if (addVoteResolved) return addVoteCallId;

                addVoteResolved = true;
                addVoteCallId = FallbackAddVoteCallId;
                try
                {
                    foreach (string name in Enum.GetNames(typeof(RpcCalls)))
                    {
                        if (!string.Equals(name, "AddVote", StringComparison.OrdinalIgnoreCase)) continue;
                        addVoteCallId = Convert.ToByte(Enum.Parse(typeof(RpcCalls), name));
                        break;
                    }
                }
                catch { }
                return addVoteCallId;
            }
        }

        internal static int AddVoteHits => addVoteHits;

        private static bool Enforcing
        {
            get
            {
                var client = AmongUsClient.Instance;
                return client != null && client.AmHost && !ExpertManagerPlugin.PassiveMode && ExpertManagerPlugin.EnableVoteKickProtection;
            }
        }

        // ------------------------------------------------------------------ entry points (called by FACVoteKickPatches)
        internal static void NoteAddVoteRan()
        {
            addVoteHits++;
        }

        /// <summary>true = let the vote through to the game, false = drop it. Never throws: a failure lets the vote through.</summary>
        internal static bool Allow(int srcClient, int targetClient, VoteBanSystem? voteBanSystem = null)
        {
            if (!Enforcing) return true;

            try
            {
                return Evaluate(srcClient, targetClient, voteBanSystem);
            }

            catch (Exception ex)
            {
                Warn("evaluate-" + ex.GetType().Name, "the vote check failed, the vote was let through: " + ex.Message);
                return true;
            }
        }

        /// <summary>HandleRpc prefix: only judges the vote itself when AddVote's prefix has been seen NOT to run (see OnRpcDone).</summary>
        internal static bool OnRpcArrived(byte callId, MessageReader? reader)
        {
            if (hook != HookState.Failed || callId != AddVoteCallId || reader == null || !Enforcing) return true;

            if (!TryPeekVote(reader, out int src, out int target))
            {
                Warn("peek", "a vote packet could not be read in HandleRpc, it was let through.");
                return true;
            }
            return Allow(src, target);
        }

        /// <summary>HandleRpc postfix: the first remote vote tells whether the AddVote prefix really runs in this game build.</summary>
        internal static void OnRpcDone(byte callId, int hitsBefore)
        {
            if (hook != HookState.Unknown || callId != AddVoteCallId) return;

            var client = AmongUsClient.Instance;
            if (client == null || !client.AmHost) return;

            if (addVoteHits != hitsBefore)
            {
                hook = HookState.Works;
                LogNow("self-check passed: the AddVote hook sees remote votes.");
                return;
            }

            hook = HookState.Failed;
            LogNow("self-check FAILED: a remote vote reached HandleRpc but AddVote's prefix did not run (the game inlined it). Votes are judged in HandleRpc from now on; this one was not checked.");
            Notice("hook", "The vote-kick guard had to switch to its fallback hook (the first vote was not checked).", false);
        }

        internal static void Reset()
        {
            sources.Clear();
            targets.Clear();
            noticeTimes.Clear();
            strikes = 0;
            lockedUntil = 0f;
        }

        internal static void Forget(int clientId)
        {
            sources.Remove(clientId);
            targets.Remove(clientId);
        }

        // ------------------------------------------------------------------ the judge
                // ------------------------------------------------------------------ the judge
        private static bool Evaluate(int srcClient, int targetClient, VoteBanSystem? voteBanSystem = null)
        {
            var client = AmongUsClient.Instance;
            if (client == null) return true;

            bool isHostVote = srcClient == client.ClientId;
            float now = Time.realtimeSinceStartup;
            ClientData? src = TheFACDataManager.GetClientDataFromId(srcClient);
            ClientData? target = TheFACDataManager.GetClientDataFromId(targetClient);
            string who = Describe(src, srcClient) + " -> " + Describe(target, targetClient);

            if (!isHostVote)
            {
                if (now < lockedUntil) return Reject(who, "vote-kicking is locked down after an attack", false, now, quiet: true);

                if (!GameState.IsMeeting)
                    return Reject(who, "vote-kick only exists during a meeting", true, now);

                if (src == null) return Reject(who, "the voting client is not in this lobby (forged source)", true, now);
                if (srcClient == targetClient) return Reject(who, "a client voted against itself", true, now);
                if (target == null) return Reject(who, "the target already left", false, now, quiet: true);
                if (targetClient == client.ClientId || targetClient == client.HostId) return Reject(who, "the host cannot be vote-kicked", true, now);
                if (IsProtected(target)) return Reject(who, "the target is an admin / global operator and can't be vote-kicked", false, now);

                // ---- one voter, too many votes / too many different targets
                SourceState source = GetSource(srcClient);
                if (now - source.WindowStart > RateWindowSeconds)
                {
                    source.WindowStart = now;
                    source.WindowCount = 0;
                }
                source.WindowCount++;
                if (source.WindowCount > MaxVotesPerSourceInWindow)
                    return Reject(who, $"more than {MaxVotesPerSourceInWindow} votes from one client within {RateWindowSeconds:0} s", true, now);

                PruneTargets(source, now);
                if (!source.Targets.ContainsKey(targetClient) && source.Targets.Count >= MaxTargetsPerSource)
                    return Reject(who, "one client voted against too many different players", true, now);

                // ---- votes of different voters on one target, faster than people can click
                TargetState tgtCheck = GetTarget(targetClient);
                if (tgtCheck.LastVoter != srcClient && now - tgtCheck.LastVoteAt < MinGapBetweenVotersSeconds)
                    return Reject(who, "votes from different clients arrived faster than people can click", true, now);

                source.Targets[targetClient] = now;
            }

            // ---- accepted (both non-host validated votes and host's own votes log here)
            TargetState tgt = GetTarget(targetClient);
            tgt.LastVoteAt = now;
            tgt.LastVoter = srcClient;

            if (tgt.Voters.Add(srcClient))
            {
                int currentVotes = tgt.Voters.Count;
                int maxVotes = VotesNeededToKick;

                if (voteBanSystem != null && voteBanSystem.Votes != null && voteBanSystem.Votes.TryGetValue(targetClient, out var votes) && votes != null)
                {
                    int nonZero = 0;
                    for (int i = 0; i < votes.Length; i++)
                    {
                        if (votes[i] != 0) nonZero++;
                    }
                    // AddVote_Prefix runs BEFORE AddVote writes this vote into votes[], so add 1
                    currentVotes = nonZero + 1;
                    maxVotes = votes.Length > 0 ? votes.Length : VotesNeededToKick;
                }

                string voterName = DescribeNameOnly(src, srcClient);
                string targetName = DescribeNameOnly(target, targetClient);
                string msg = $"<color=#FF8800><b>[Vote-Kick]:</b></color> {voterName} voted to kick {targetName} <color=#6F6F6F>(</color><color=#FFFFFF>{currentVotes}</color><color=#6F6F6F>/</color><color=#FFFFFF>{maxVotes}</color><color=#6F6F6F>)</color>";

                ExpertManagerPlugin.SendLocalCommandFeedback(msg);
                LogNow($"vote-kick: {Describe(src, srcClient)} -> {Describe(target, targetClient)} ({currentVotes}/{maxVotes})");
            }
            return true;
        }

        private static bool Reject(string who, string reason, bool strike, float now, bool quiet = false)
        {
            if (!quiet)
            {
                Log(reason, $"dropped a vote ({who}): {reason}. Names come from the packet and are not verified.");
                Notice("drop", $"Dropped a suspicious vote-kick ({who}): {reason}. (The names come from the packet and may be forged.)", false);
            }

            if (strike) AddStrike(reason, now);
            return false;
        }

        private static void AddStrike(string reason, float now)
        {
            if (now - lastStrikeAt > StrikeMemorySeconds) strikes = 0;
            lastStrikeAt = now;
            strikes++;

            if (strikes < StrikesBeforeLockdown || now < lockedUntil) return;

            strikes = 0;
            lockedUntil = now + LockdownSeconds;
            LogNow($"LOCKDOWN: {StrikesBeforeLockdown} bad votes in {StrikeMemorySeconds:0} s (last: {reason}). Votes from other clients are dropped for {LockdownSeconds:0} s.");
            Notice("lockdown", $"Vote-kick attack detected, votes from other players are ignored for {LockdownSeconds:0} s (your own votes still work).", true);
        }

        private static bool IsProtected(ClientData target)
        {
            try
            {
                string friendCode = (target.Character?.Data?.FriendCode ?? target.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                string puid = (Convert.ToString(target.ProductUserId) ?? string.Empty).Trim().ToLowerInvariant();
                return ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, puid) || (target.Character != null && FACAdminProxyEngine.IsVip(target.Character));
            }
            catch { return false; }
        }

        private static string Describe(ClientData? data, int id)
        {
            if (data == null) return "client " + id + " (not in the lobby)";

            string name = "?";
            try
            {
                string? raw = data.Character != null && data.Character.Data != null ? data.Character.Data.PlayerName : null;
                name = (raw ?? data.PlayerName ?? "?").RemoveHtmlTags().Trim();
            }
            catch { }
            return (name.Length > 0 ? name : "?") + " (client " + id + ")";
        }

          private static string DescribeNameOnly(ClientData? data, int id)
        {
            if (data == null) return $"Client {id}";
            try
            {
                string? raw = data.Character != null && data.Character.Data != null ? data.Character.Data.PlayerName : null;
                string name = (raw ?? data.PlayerName ?? "?").RemoveHtmlTags().Trim();
                return name.Length > 0 ? name : $"Client {id}";
            }
            catch { return $"Client {id}"; }
        }


        private static SourceState GetSource(int clientId)
        {
            if (!sources.TryGetValue(clientId, out SourceState? source))
            {
                source = new SourceState();
                sources[clientId] = source;
            }
            return source;
        }

        private static TargetState GetTarget(int clientId)
        {
            if (!targets.TryGetValue(clientId, out TargetState? target))
            {
                target = new TargetState();
                targets[clientId] = target;
            }
            return target;
        }

        private static void PruneTargets(SourceState source, float now)
        {
            if (source.Targets.Count == 0) return;

            List<int>? old = null;
            foreach (var pair in source.Targets)
            {
                if (now - pair.Value > TargetMemorySeconds) (old ??= new List<int>()).Add(pair.Key);
            }
            if (old == null) return;
            foreach (int id in old) source.Targets.Remove(id);
        }

        // The vote RPC payload is [int srcClient][int clientId] (what CmdAddVote writes); read from a COPY, the game's own reader is never consumed
        private static bool TryPeekVote(MessageReader reader, out int srcClient, out int targetClient)
        {
            srcClient = 0;
            targetClient = 0;

            MessageReader? copy = null;
            try
            {
                copy = MessageReader.Get(reader);
                if (copy.BytesRemaining < 8) return false;

                srcClient = copy.ReadInt32();
                targetClient = copy.ReadInt32();
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                copy?.Recycle();
            }
        }

        // ------------------------------------------------------------------ reporting (local only, nothing is sent)
        private static void LogNow(string message)
        {
            System.Console.WriteLine("[FAC VoteKick]: " + message);
            ExpertManagerPlugin.AppendRuntimeLog("[VoteKick] " + message);
        }

        // a flood of forged votes must not flood the console and SecretMatchLogs.txt: one line per kind of problem every few seconds
        private static void Log(string key, string message)
        {
            float now = Time.realtimeSinceStartup;
            if (lastLogAt.TryGetValue(key, out float last) && now - last < LogSpacingSeconds)
            {
                suppressedLogs[key] = (suppressedLogs.TryGetValue(key, out int count) ? count : 0) + 1;
                return;
            }

            lastLogAt[key] = now;
            if (suppressedLogs.TryGetValue(key, out int skipped) && skipped > 0)
            {
                message += $" (+{skipped} more like this)";
                suppressedLogs[key] = 0;
            }
            LogNow(message);
        }

        private static void Warn(string key, string message)
        {
            if (!warned.Add(key)) return;
            LogNow(message);
        }

        /// <summary>Host HUD line (local chat, rich text is fine here), at most one per key every few seconds. The alarm goes through the notifications hub.</summary>
        private static void Notice(string key, string message, bool alarm)
        {
            float now = Time.realtimeSinceStartup;
            if (noticeTimes.TryGetValue(key, out float last) && now - last < NoticeSpacingSeconds) return;
            noticeTimes[key] = now;

            ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FF8800><b>[FAC]:</b></color>" + message);
            if (alarm) ExpertManagerPlugin.PlayReactorAlarm("cheat");
        }
    }

    // ============================================================================
    //  The hooks (picked up by PatchAllIsolated like every other patch class)
    // ============================================================================
    [HarmonyPatch]
    internal static class FACVoteKickPatches
    {
        // Every vote that reaches the host ends up here: the host's own CmdAddVote and (through HandleRpc) the votes of the other clients.
        [HarmonyPatch(typeof(global::VoteBanSystem), "AddVote", typeof(int), typeof(int))]
        [HarmonyPrefix]
        public static bool AddVote_Prefix(global::VoteBanSystem __instance, [HarmonyArgument(0)] int srcClient, [HarmonyArgument(1)] int clientId)
        {
            FACVoteKickGuard.NoteAddVoteRan();
            return FACVoteKickGuard.Allow(srcClient, clientId, __instance);
        }


        // Self-check + fallback (see FACVoteKickGuard.OnRpcDone / OnRpcArrived)
        [HarmonyPatch(typeof(global::VoteBanSystem), nameof(global::VoteBanSystem.HandleRpc))]
        [HarmonyPrefix]
        public static bool HandleRpc_Prefix([HarmonyArgument(0)] byte callId, [HarmonyArgument(1)] MessageReader reader, out int __state)
        {
            __state = FACVoteKickGuard.AddVoteHits;
            return FACVoteKickGuard.OnRpcArrived(callId, reader);
        }

        [HarmonyPatch(typeof(global::VoteBanSystem), nameof(global::VoteBanSystem.HandleRpc))]
        [HarmonyPostfix]
        public static void HandleRpc_Postfix([HarmonyArgument(0)] byte callId, int __state)
        {
            FACVoteKickGuard.OnRpcDone(callId, __state);
        }

        // Fresh state for every lobby
        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart()
        {
            FACVoteKickGuard.Reset();
        }

        [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
        [HarmonyPostfix]
        public static void OnPlayerLeft([HarmonyArgument(0)] ClientData data)
        {
            if (data != null) FACVoteKickGuard.Forget(data.Id);
        }
    }
}
