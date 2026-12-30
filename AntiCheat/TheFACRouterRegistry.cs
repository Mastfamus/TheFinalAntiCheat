#nullable enable
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Hazel;
using UnityEngine;
using AmongUsPCMod.AntiCheat.Handlers;

namespace AmongUsPCMod.AntiCheat
{
    /// <summary>How sure a validator is. Provable = a vanilla client can never produce this packet. Heuristic = it depends on timing / state the host may see late.</summary>
    internal enum FACViolationTier { Heuristic, Provable }

    // ============================================================================
    // THE FAC CORE REGISTRY MANAGEMENT CENTER (v3.0.0)
    //
    // Changes vs v2.1.0 (the dormant handlers are now live):
    //  * FACGameDataGuard routes EVERY registered handler (RPC ids and the two GameData tags), not only UpdateSystem. Handlers see a COPY of the
    //    reader, run inside a try/catch and FAIL OPEN: a handler bug can never drop a legit packet.
    //  * Handlers are VALIDATORS. They answer "legit / illegal"; the vanilla game still does the work (the old Check* handlers re-executed
    //    the kill / protect / shapeshift themselves and dropped the vanilla packet).
    //  * One verdict funnel (Report): alarm + HUD line + log always; a kick only when the tier is enforced (cfg "12. RPC Handlers"):
    //        EnforceProvableViolations   default TRUE   (host-only RPCs sent by a client, wrong role for a request, ...)
    //        EnforceHeuristicViolations  default FALSE  (range / timing / chat-in-round checks: alert only until a few test lobbies show no false alerts)
    //  * SettledFor(): no heuristic is judged for a few seconds after a phase change (round start, intro end, meeting open / close, exile), because
    //    the host sees those moments earlier than the clients, and a packet that was legit on the sender's screen looks illegal on the host's.
    //  * VoteKickHandler (dormant stub) is gone: the vote-kick guard is a Harmony hook on VoteBanSystem.AddVote (VoteKickHandler.cs).
    // ============================================================================
    public static class FACRpcRouterRegistry
    {
     
        private static readonly Dictionary<byte, SecureRPCHandler> HandlersTable = new();
        private static readonly Dictionary<byte, SecureRPCHandler> GameDataHandlersTable = new();
        private static readonly HashSet<string> faulted = new();
        public static bool IsLoaded { get; private set; } = false;
        private static int dormantCount = 0;

        // ------------------------------------------------------------------ cfg (bound lazily, same pattern as FACTacticalConfig)
        internal static ConfigEntry<bool>? EnforceProvableEntry;
        internal static ConfigEntry<bool>? EnforceHeuristicEntry;
        internal static ConfigEntry<bool>? DisableDeadSabotaging;
        internal static ConfigEntry<int>? CancelPetMaxCallsPer5sEntry;

        private static bool bound;

        private static void EnsureConfig()
        {
            if (bound) return;

            try
            {
                var plugin = ExpertManagerPlugin.Instance;
                if (plugin == null) return;
 
                const string section = "12. RPC Handlers";
                EnforceProvableEntry = plugin.Config.Bind(section, "EnforceProvableViolations", true, "True = a packet a vanilla client can never send (a host-only RPC from a client, a kill request from a non-impostor ...) kicks the sender. False = alert only.");
                EnforceHeuristicEntry = plugin.Config.Bind(section, "EnforceHeuristicViolations", false, "True = checks that depend on timing / positions (kill range, chat or vent use at a suspicious moment ...) kick the sender too. Off by default: they only raise an alert (alarm + chat line + SecretMatchLogs.txt) until you have seen a few lobbies without false alerts.");
                DisableDeadSabotaging = plugin.Config.Bind(section, "DisableDeadSabotaging", false, "True = Drop sabotage packets from dead impostors , false = Allow dead impostors to sabotage.");
                CancelPetMaxCallsPer5sEntry = plugin.Config.Bind(section, "CancelPetMaxCallsPer5sEntry", 15 , "The maximum limit of how many CancelPet RPC calls a client may send per 5 seconds. Turn up if there are false positives or down if the crashing bots come back. They send a burst of CancelPetRPC calls (49+ a second) which overloads the host&server.");
                bound = true;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC RPC GUARD]: config binding failed: " + ex.Message);
            }
        }

        internal static bool EnforceProvable { get { EnsureConfig(); return EnforceProvableEntry == null || EnforceProvableEntry.Value; } }
        internal static bool EnforceHeuristic { get { EnsureConfig(); return EnforceHeuristicEntry != null && EnforceHeuristicEntry.Value; } }
        internal static int CancelPetMaxCallsPer5s { get { EnsureConfig(); return CancelPetMaxCallsPer5sEntry != null ? CancelPetMaxCallsPer5sEntry.Value : 15; } }
        
        /// <summary>
        /// Modular Initializer: Safe allocation table mapping standalone handler instances.
        /// </summary>
        public static void InitializeAntiCheatRegistry()
        {
            if (IsLoaded) return;
            IsLoaded = true;

            System.Console.WriteLine("[FAC Core Registery]:Loading RPC Handler tree...");

            Register(new BootFromVentHandler());
            Register(new VotingCompleteHandler());
            Register(new CancelPetHandler());
            Register(new CastVoteHandler());
            Register(new CheckAppearHandler());
            Register(new CheckColorHandler());
            Register(new CheckMurderHandler());
            Register(new CheckNameHandler());
            Register(new CheckProtectHandler());
            Register(new CheckShapeshiftHandler());
            Register(new CheckSporeHandler());
            Register(new CheckVanishHandler());
            Register(new CheckZiplineHandler());
            Register(new UseZiplineHandler());
            Register(new ClearVoteHandler());
            Register(new ClimbLadderHandler());
            Register(new CloseDoorsOfTypeHandler());
            Register(new CompleteTaskHandler());
            Register(new DeserializeNetObjectHandler());
            Register(new DespawnNetObjectHandler());
            Register(new EnterVentHandler());
            Register(new ExiledHandler());
            Register(new ExitVentHandler());
            Register(new ExtendLobbyTimerHandler());
            Register(new MurderPlayerHandler());
            Register(new PetHandler());
            Register(new PlayAnimationHandler());
            Register(new ProtectPlayerHandler());
            Register(new RejectShapeshiftHandler());
            Register(new FACReportDeadBodyHandler());
            Register(new SendChatHandler());
            Register(new SyncSettingsHandler());
            Register(new SendChatNoteHandler());
            Register(new SendQuickChatHandler());
            Register(new SetColorHandler());
            Register(new SetHatStrHandler());
            Register(new SetLevelHandler());
            Register(new SetHatDeprecatedHandler());
            Register(new SetSkinDeprecatedHandler());
            Register(new SetPetDeprecatedHandler());
            Register(new SetVisorDeprecatedHandler());
            Register(new SetNamePlateDeprecatedHandler());
            Register(new SetNameHandler());
            Register(new SetRoleHandler());
            Register(new SetScannerHandler());
            Register(new SetStartCounterHandler());
            Register(new SetTasksHandler());
            Register(new SetVisorStrHandler());
            Register(new ShapeshiftHandler());
            Register(new SnapToHandler());
            Register(new StartAppearHandler());
            Register(new StartVanishHandler());
            Register(new StartMeetingHandler());
            Register(new TriggerSporesHandler());
            Register(new UsePlatformHandler());
            Register(new SpiritGuideAbilityHandler());
            Register(new QueueOverruleVotesHandler());
            Register(new UpdateSystemHandler());

            System.Console.WriteLine($"[FAC Core Registery]: {HandlersTable.Count} RPC handlers and {GameDataHandlersTable.Count} GameData handlers registered, {dormantCount} dormant. Violations: provable {(EnforceProvable ? "KICK" : "alert only")}, heuristic {(EnforceHeuristic ? "KICK" : "alert only")}.");
        }

        private static void Register(SecureRPCHandler handler)
        {
            string name = handler.GetType().Name;

            if (handler.IsDormant)
            {
                dormantCount++;
                System.Console.WriteLine($"[FAC Core Registery]: {name} is dormant (needs a verified RPC id / hook) and was not registered.");
                return;
            }

            bool hasRpcId = handler.CallId != byte.MaxValue;
            bool hasTag = handler.GameDataTag != byte.MaxValue;

            if (!hasRpcId && !hasTag)
            {
                System.Console.WriteLine($"[FAC Core Registery]: WARNING {name} defines neither CallId nor GameDataTag - it will never run.");
                return;
            }

            if (hasRpcId)
            {
                if (HandlersTable.TryGetValue(handler.CallId, out var existing))
                    System.Console.WriteLine($"[FAC Core Registery]: WARNING duplicate CallId {handler.CallId}: {name} was NOT registered ({existing.GetType().Name} already owns it).");
                else
                    HandlersTable.Add(handler.CallId, handler);
            }

            if (hasTag)
            {
                if (GameDataHandlersTable.TryGetValue(handler.GameDataTag, out var existing))
                    System.Console.WriteLine($"[FAC Core Registery]: WARNING duplicate GameDataTag {handler.GameDataTag}: {name} NOT registered ({existing.GetType().Name} already owns it).");
                else
                    GameDataHandlersTable.Add(handler.GameDataTag, handler);
            }
        }

        // ------------------------------------------------------------------ routing
        /// <summary>
        /// Main packet interceptor routing gate analyzing incoming RPC frames. True = let the packet through.
        /// The handler gets a COPY of the reader (the caller's reader is never consumed) and any handler fault lets the packet through.
        /// </summary>
        public static bool RouteIncomingNetworkMessage(byte callId, PlayerControl sender, MessageReader reader)
        {
            return Route(HandlersTable, callId, sender, reader);
        }
/*
        internal static bool IsHostBroadcastOnClientNetId(byte callId) => callId is
    (byte)RpcCalls.MurderPlayer or      // 12 (validate CheckMurder = 47 instead)
    (byte)RpcCalls.BootFromVent or      // 34
    (byte)RpcCalls.ProtectPlayer or     // 45 (validate CheckProtect = 48 instead)
    (byte)RpcCalls.Shapeshift or        // 46 (validate CheckShapeshift = 55 instead)
    (byte)RpcCalls.RejectShapeshift or  // 56
    (byte)RpcCalls.StartVanish or       // 63 (validate CheckVanish = 62 instead)
    (byte)RpcCalls.StartAppear;         // 65 (validate CheckAppear = 64 instead)
*/

        /// <summary>
        /// Routing gate for raw GameData messages (Data = 1, Despawn = 5, ...).
        /// `sender` may be null if the patch can't attribute the message to a connection (GameData has no sender field).
        /// </summary>
        public static bool RouteIncomingGameData(byte gameDataTag, PlayerControl? sender, MessageReader reader)
        {
            return Route(GameDataHandlersTable, gameDataTag, sender, reader);
        }

        private static bool Route(Dictionary<byte, SecureRPCHandler> table, byte key, PlayerControl? sender, MessageReader reader)
        {
            if (!table.TryGetValue(key, out SecureRPCHandler? handler)) return true;

            MessageReader? copy = null;
            try
            {
                copy = MessageReader.Get(reader);
                return handler.BetterHandle(sender, copy);
            }
            catch (Exception ex)
            {
                string id = handler.GetType().Name + ex.GetType().Name;
                if (faulted.Add(id)) System.Console.WriteLine($"[FAC RPC Handler]: {handler.GetType().Name} threw {ex.GetType().Name}: {ex.Message} (the packet was let through; printed once).");
                return true; // fail open: never punish or drop on our own bug
            }
            finally
            {
                copy?.Recycle();
            }
        }

        // ------------------------------------------------------------------ which RPCs only the host ever sends
        // The names are resolved against the game's own RpcCalls enum at runtime. ONLY ids a vanilla client never sends to the host belong here:
        // CheckMurder / CheckProtect (the requests) are client -> host, MurderPlayer / ProtectPlayer (the results) are host -> everybody.
        
private static readonly string[] HostOnlyNames = { "BootFromVent", "MurderPlayer", "ProtectPlayer" };
private static HashSet<byte>? hostOnlyIds;

internal static bool IsHostOnlyRpc(byte callId)
{
    if (hostOnlyIds == null)
    {
        var set = new HashSet<byte>();
        foreach (string name in HostOnlyNames)
        {
            if (Enum.TryParse(name, out RpcCalls rpc)) set.Add((byte)rpc);
        }
        hostOnlyIds = set;
    }
    return hostOnlyIds.Contains(callId);
}





        // ------------------------------------------------------------------ phase-change grace
        private static int lastSignature = -1;
        private static float lastChangeAt;

        /// <summary>Remembers when the game last changed phase (lobby / round / intro / meeting / exile). Cheap, called once per GameData batch.</summary>
        internal static void ObserveState()
        {
            int signature = 0;
            try
            {
                var client = AmongUsClient.Instance;
                signature = client != null ? (int)client.GameState : 0;
                if (global::MeetingHud.Instance != null) signature |= 1 << 8;
                if (global::IntroCutscene.Instance != null) signature |= 1 << 9;
                if (global::ExileController.Instance != null) signature |= 1 << 10;
                if (global::ShipStatus.Instance != null) signature |= 1 << 11;
                if (global::LobbyBehaviour.Instance != null) signature |= 1 << 12;
            }
            catch { }

            if (signature != lastSignature)
            {
                lastSignature = signature;
                lastChangeAt = Time.realtimeSinceStartup;
            }
        }

        /// <summary>True when the game has stayed in the same phase for at least this many seconds (so a state-dependent check can be trusted).</summary>
        internal static bool SettledFor(float seconds)
        {
            ObserveState();
            return Time.realtimeSinceStartup - lastChangeAt >= seconds;
        }

        // ------------------------------------------------------------------ the one verdict funnel
        /// <summary>
        /// Reports a violation. Alarm + local HUD line + offender record always (FACNotificationsManager); a kick only when the tier is enforced.
        /// Returns what BetterHandle should return: true = let the packet through, false = drop it.
        /// </summary>
        internal static bool DryRunMode = false;

         internal static bool Report(PlayerControl sender, string reason, FACViolationTier tier)
        {
    try
    {
        if (DryRunMode)
        {
            ExpertManagerPlugin.AppendRuntimeLog($"[RpcGuard DRY-RUN] ({tier}): {reason}");
            return false; // Always report "BLOCKED" to /testcheat without kicking the test player
        }

        if (FACStateValidationCore.IsModdedCompatibilityActive())
        {
            return true;
        }
                FACNotificationsManager.NotifyCheat(sender, reason, forceban: false);

                bool enforce = tier == FACViolationTier.Provable ? EnforceProvable : EnforceHeuristic;
                if (!enforce)
                {
                    ExpertManagerPlugin.AppendRuntimeLog($"[RpcGuard] alert only ({tier}): {reason} | {FACNotificationsManager.DescribeOffender(sender)}");
                    return true;
                }

                var client = FACPlayerLookup.FindClient(sender); // client id, not the 0..15 player slot
                if (client != null) ExpertManagerPlugin.PunishPlayer(client, "[THE FAC RPC Handlers]: " + reason, 1);
                return false;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC RPC GUARD]: reporting failed: " + ex.Message);
                return true;
            }
        }

        /// <summary>One line for /status.</summary>
        internal static string Describe(bool hostPowers)
        {
            string state = hostPowers ? "" : "  <color=#FF5555>(standing down)</color>";
            return $"{HandlersTable.Count} RPC + {GameDataHandlersTable.Count} GameData validators routed, {dormantCount} dormant. Provable violations: " +
                   (EnforceProvable ? "<color=#00FF00>KICK</color>" : "<color=#FFFF00>alert only</color>") + ", heuristic: " +
                   (EnforceHeuristic ? "<color=#00FF00>KICK</color>" : "<color=#FFFF00>alert only</color>") + state;
        }
    }
}
