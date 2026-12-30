#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Hazel;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat
{
    // ============================================================================
    //  THE FAC GAMEDATA GUARD (v1.0.0) - host-side inspection of incoming GameData batches
    //
    //  Called from FinalSuspectRpcInterceptorPatch (Prefix on InnerNetClient.HandleGameData).
    //  Client-only mod rules: this file NEVER sends anything. The only things that leave the machine are vanilla calls the game
    //  already makes itself (KickPlayer via PunishPlayer, ChangeGamePublic, LogicOptions.SyncOptions).
    //
    //  What it does, per incoming batch (host only, not in PassiveMode):
    //    1. Walks the batch's sub-messages with a COPY of the reader (the game's reader is never consumed).
    //    2. Host-only RPCs (SyncSettings = map / lobby options, SetTasks, ExtendLobbyTimer, CloseMeeting) arriving at the host
    //       are illegal: the batch is dropped, the claimed owner is banned (credentials logged) and, for SyncSettings,
    //       the host re-asserts its real options with the vanilla SyncOptions().
    //    3. UpdateSystem is routed through UpdateSystemHandler (Fungle map-hijack check) with the acting player from the payload.
    //    4. Per-player RPC flood limiter + chat flood limiter: over the limit the batch is dropped; repeated offences (or an
    //       absurd rate) ban the player.
    //    5. Cheat-menu channel traffic (the old "DDoS" counter) locks the lobby to private when it spikes.
    //
    //  Safety rules:
    //    * FAIL OPEN: if a batch can't be parsed cleanly nobody is punished and the batch is let through. After a few bad
    //      parses in a row the scanner switches itself off and says so in the console.
    //    * An EMPTY batch (the game's reader has nothing left after the header) is not a parse failure: it is counted separately, let through,
    //      and never feeds the "switch itself off" counter. A batch whose COPY lost the read position while the game's own reader still has
    //      bytes IS a real failure and is reported with both readers' state (tag / length / position / remaining).
    //    * GameData has NO sender field. The only credentials available are those of the player who OWNS the netId the
    //      packet claims to come from. Normal cheat menus use their own netId, so this is right in practice, but a
    //      "puppet master" style hack could in theory blame someone else.
    //    * Staff in ImmunePlayers.txt are never banned (their packets are still dropped when illegal).
    // ============================================================================
    internal static class FACGameDataGuard
    {
     
      
        // ---- tuning ----
        private const float RateWindowSeconds = 1f;
        private const int HardFloodMultiplier = 5;          // > limit x 5 in one window = obvious bot: ban immediately
        private const int StrikesBeforeBan = 3;             // repeated offences inside StrikeMemorySeconds
        private const float StrikeMemorySeconds = 10f;
        private const int ChatBurstLimit = 5;               // vanilla chat cooldown is ~3s, so 5 in 5s is already generous
        private const float ChatWindowSeconds = 5f;
        private const float RebanCooldownSeconds = 5f;
        private const float ResyncCooldownSeconds = 3f;
        private const int CheatChannelStressLimit = 15;     // same numbers as the original "DDoS" counter
        private const float CheatChannelWindowSeconds = 3f;
        private const float StressResetSeconds = 15f;
        private const int MaxBadParses = 10;

        // GameData sub-message tags (Data=1, Rpc=2, Spawn=4, Despawn=5, SceneChange=6, Ready=7, ChangeSettings=8, XboxXuid=205)
        private const byte RpcFlag = 2;
        private const byte DataFlag = 1;
        private const byte SpawnFlag = 4;
        private static readonly HashSet<byte> KnownGameDataTags = new HashSet<byte> { 1, 2, 4, 5, 6, 7, 8, 205 };

        // Cheat-menu channels that spike the "lock the lobby" counter. Deliberately the SAME short list the radar kicks on (TheFACRpcRadar.PopularCheatSignatures):
        // 101 was left out because EHR - a legit mod - uses ids right next to it (VersionCheck = 102 in a real EHR log), so its traffic must never lock a lobby.
        private static readonly HashSet<byte> CheatChannelIds = new HashSet<byte> { 85, 119, 164, 250 };

        // RPCs only the HOST may ever send. A client sending one is illegal by definition. The ids come from the game's RpcCalls
        // enum in YOUR interop - turn on ShowDebugLogs once to print them and compare with the game (see LogIdTableOnce).
        private static readonly Dictionary<byte, string> HostOnlyRpcIds = new Dictionary<byte, string>
        {
            { (byte)RpcCalls.SyncSettings,      "SyncSettings (map / lobby options)" },
            { (byte)RpcCalls.SetTasks,          "SetTasks" },
            { (byte)RpcCalls.ExtendLobbyTimer,  "ExtendLobbyTimer" },
            { (byte)RpcCalls.CloseMeeting,      "CloseMeeting" },
            { (byte)RpcCalls.SetRole,           "SetRole" },
            { (byte)RpcCalls.SendChatNote,     "SendChatNote" }
        };

        private sealed class PlayerFlood
        {
            public float WindowStart;
            public int Count;
            public bool StruckThisWindow;
            public int Strikes;
            public float LastStrike = -100f;
            public bool Banned;
            public float BannedAt = -100f;
            public bool StaffCached;
            public float StaffCheckedAt = -100f;
            public readonly Queue<float> Chat = new Queue<float>();
        }

        private static readonly Dictionary<byte, PlayerFlood> Floods = new Dictionary<byte, PlayerFlood>();
        private static readonly Dictionary<uint, PlayerControl> OwnerCache = new Dictionary<uint, PlayerControl>();
        private static readonly HashSet<uint> NotPlayerOwned = new HashSet<uint>();
        private static float lastCacheClear = 0f;

        private static int badParses = 0;

        // Per-lobby statistics (printed by Reset when ShowDebugLogs is on): tells at a glance whether the guard really sees the traffic.
        private static int statBatches;
        private static int statEmpty;
        private static int statParsed;
        private static int statBad;
        private static int statDropped;

        // Why the batch that is being inspected right now would be dropped (filled by Drop, printed by ReportDroppedBatch). One sub-message that is judged illegal
        // drops the WHOLE batch, so every other RPC in it is lost too: the log has to say which sub-message did it.
        private static readonly List<string> batchDropReasons = new List<string>();
        private static readonly Dictionary<string, float> lastDropLogAt = new Dictionary<string, float>();
        private const float DropLogSpacingSeconds = 5f;
        private static readonly Dictionary<string, float> lastDebugAt = new Dictionary<string, float>();
        private static readonly Dictionary<string, int> suppressedDebug = new Dictionary<string, int>();
        private const float DebugLogSpacingSeconds = 5f;

        private static bool scannerDisabled = false;
        private static bool idTableLogged = false;
        private static float lastResync = -100f;

        private static int cheatChannelCount = 0;
        private static float cheatWindowStart = 0f;
        private static float lastCheatChannelTime = -100f;
        private static bool lobbyLockedByStress = false;
        
        internal static void ResetForTest()
      {
         scannerDisabled = false;
         badParses = 0;
         Floods.Clear();
      }


        /// <summary>true = let the batch through to the game, false = drop it.</summary>
        internal static bool Inspect(MessageReader parentReader)
        {
            if (scannerDisabled || parentReader == null) return true;

            var client = AmongUsClient.Instance;
            if (client == null || !client.AmHost || ExpertManagerPlugin.PassiveMode) return true;
            if (!ExpertManagerPlugin.configApplyRpcInterceptor) return true;

            LogIdTableOnce();
            statBatches++;

            // What the game's own reader holds BEFORE anything is copied. A batch with nothing in it (only the header the game already consumed)
            // has nothing to inspect: that is not a parse failure and must never count towards switching the scanner off.
            int parentRemaining = SafeRemaining(parentReader);
            if (parentRemaining == 0)
            {
                statEmpty++;
                DebugLog("empty", "GameData batch with no sub-message left to read (" + DescribeReader(parentReader) + "): nothing to inspect, let through.");
                return true;
            }

            MessageReader? scan = null;
            try
            {
                scan = MessageReader.Get(parentReader);

                // The parent has bytes but its copy has none: Hazel's Get(reader) did not keep the read position in this interop. That one IS a real
                // problem (the guard would be blind), so it is counted and named. Everything else about the copy is checked by the loop below.
                if (parentRemaining > 0 && scan.BytesRemaining <= 0)
                {
                    OnBadParse($"the copy of the reader lost its read position (parent: {DescribeReader(parentReader)}, copy: {DescribeReader(scan)})");
                    return true;
                }

                bool allow = true;
                int parsed = 0;
                string stopReason = "no sub-message was read";

                FACAccountHijackShield.BeginBatch(); // Anti-Hijack: which players' objects does this ONE message carry packets for?
                batchDropReasons.Clear();

                while (scan.BytesRemaining > 0 && parsed < 256)
                {
                    MessageReader? sub = null;
                    try
                    {
                        sub = scan.ReadMessage();
                        if (sub == null)
                        {
                            stopReason = "ReadMessage returned nothing";
                            break;
                        }

                        if (!KnownGameDataTags.Contains(sub.Tag))
                        {
                            OnBadParse($"unexpected sub-message tag {sub.Tag}");
                            return true; // fail open
                        }

                        parsed++;
                        if (sub.Tag == RpcFlag && !InspectRpc(sub)) allow = false;
                        else if (sub.Tag == DataFlag) ObserveDataOwner(sub);
                        else if (sub.Tag == SpawnFlag && !InspectSpawn(sub)) allow = false;
                    }
                    finally
                    {
                        sub?.Recycle();
                    }
                }

                if (parsed == 0)
                {
                    OnBadParse($"batch contained no readable sub-message ({stopReason}; {DescribeReader(parentReader)})");
                    return true;
                }

                statParsed++;
                badParses = 0;

                // Anti-Hijack: packets for the HOST's own player, or for two different players in one message, can't come from a vanilla client
                if (!FACAccountHijackShield.EndBatch())
                {
                    allow = false;
                    batchDropReasons.Add("mixed-owner message (Anti-Hijack strict mode)");
                }

                if (!allow) ReportDroppedBatch();

                return allow;
            }
            catch (Exception ex)
            {
                OnBadParse(ex.Message);
                return true; // fail open
            }
            finally
            {
                scan?.Recycle();
            }
        }
       private static bool InspectSpawn(MessageReader sub)
{
    try
    {
        uint spawnId = sub.ReadPackedUInt32();
        int ownerId = sub.ReadPackedInt32();
        // SpawnId 0..4 in AmongUsClient.SpawnableObjects are the ShipStatus map prefabs (Skeld, Mira, Polus, Airship, Fungle).
        // Only the host ever spawns a ShipStatus, and never mid-match on top of an existing map.
        if (spawnId <= 4)
        {
            PlayerControl? culprit = null;
            foreach (var p in PlayerControl.AllPlayerControls)
            {
                if (p != null && p.OwnerId == ownerId) { culprit = p; break; }
            }
            if (culprit != null && !culprit.AmOwner && !FACRpcRouterRegistry.DryRunMode)
            {
                AmongUsPCMod.TheFACDataManager.FastNukeExploiter(culprit, $"Illegal ShipStatus map spawn (SpawnId={spawnId}) — 2nd map stacking exploit");
            }
            return Drop(0, culprit, $"illegal ShipStatus map spawn (SpawnId={spawnId})");
        }
    }
    catch { }
    return true;
}

        // BytesRemaining of a reader, or -1 when it can't be read (a failed read never decides anything)
        private static int SafeRemaining(MessageReader reader)
        {
            try { return reader.BytesRemaining; }
            catch { return -1; }
        }

        // "tag 5, length 120, position 4, remaining 116" - Length / Position are read BY NAME (they are not used anywhere else in the mod, so a missing
        // member in this interop prints "n/a" instead of breaking the build).
        private static string DescribeReader(MessageReader reader)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                Type type = reader.GetType();

                string Read(string name)
                {
                    try
                    {
                        object? value = type.GetProperty(name, flags)?.GetValue(reader, null) ?? type.GetField(name, flags)?.GetValue(reader);
                        return value != null ? (Convert.ToString(value) ?? "?") : "n/a";
                    }
                    catch { return "n/a"; }
                }

                return $"tag {reader.Tag}, length {Read("Length")}, position {Read("Position")}, remaining {reader.BytesRemaining}";
            }
            catch
            {
                return "reader unreadable";
            }
        }

        // -------------------------------------------------------------------------------------------------
        // one RPC sub-message: [packed netId][byte callId][payload...]
        // -------------------------------------------------------------------------------------------------
        private static bool InspectRpc(MessageReader sub)
        {
            uint netId = sub.ReadPackedUInt32();
            byte callId = sub.ReadByte();
            float now = Time.realtimeSinceStartup;

            if (lobbyLockedByStress && now - lastCheatChannelTime > StressResetSeconds) lobbyLockedByStress = false;
            if (CheatChannelIds.Contains(callId)) CountCheatChannel(now);

            PlayerControl? owner = ResolveOwner(netId);
            FACAccountHijackShield.ObserveOwner(owner, RpcFlag, callId, netId);

            // The RPC radar recognises mods / cheat menus from the call id HERE, before any shield below can drop the batch (a dropped batch never reaches
            // PlayerControl.HandleRpc, so the radar's postfix would never see its RPCs). Recognition only: the kick stays with the postfix.
            try { TheFACRpcRadar.ObserveFromGameData(owner, callId); }
            catch { }

            // ---- host-only RPCs coming in from the network ----
            if (ExpertManagerPlugin.configEnableAntiHostSpoof && HostOnlyRpcIds.TryGetValue(callId, out string? label))
            {
                HandleHostOnlyRpc(owner, callId, label ?? "host-only RPC", now);
                return Drop(callId, owner, "host-only RPC " + (label ?? "?") + " reached the host from the network");
            }

            // ---- Anti-Hijack: the other RPCs only the host ever sends (SetName, SetColor, SetRole, MurderPlayer ...). Dropped whoever's object they name, whatever rank that player has ----
            if (FACAccountHijackShield.IsHostAuthorityRpc(callId) && !FACAccountHijackShield.JudgeHostAuthorityRpc(owner, callId, netId))
                return Drop(callId, owner, "host-authority RPC judged illegal by the Anti-Hijack shield");

            // ---- Protocol Frog: an ALIVE player opening the security cameras (UpdateSystem on SystemTypes.Security, amount 1) ----
            if (callId == (byte)RpcCalls.UpdateSystem && ExpertManagerPlugin.configProtocolFrog && !ExpertManagerPlugin.PassiveMode
                && FACProtocolFrog.ShouldDrop(sub, ResolveOwner))
                return Drop(callId, owner, "Protocol Frog (camera rule)");

              // ---- UpdateSystem: Fungle map-hijack check lives in UpdateSystemHandler; the acting player is in the payload ----
            if (ExpertManagerPlugin.EnableStrictRpcValidation)
            {
                PlayerControl? actor = owner;
                if (callId == (byte)RpcCalls.UpdateSystem)
                {
                    MessageReader peek = MessageReader.Get(sub);
                    try
                    {
                        byte sysType = peek.ReadByte();
                        actor = ResolveOwner(peek.ReadPackedUInt32());
                        if (sysType == (byte)SystemTypes.Ventilation && !Handlers.BootFromVentHandler.ValidateVentilationPayload(actor, peek))
                            return Drop(callId, owner, "Vent-Kick Exploit (SystemTypes.Ventilation)");
                    }
                    catch { }
                    finally { peek.Recycle(); }
                }

                bool isSharedAllowedRpc = callId == (byte)RpcCalls.CloseDoorsOfType;
                if ((actor != null || isSharedAllowedRpc) && !FACRpcRouterRegistry.IsHostOnlyRpc(callId))
                {
                    MessageReader routeCopy = MessageReader.Get(sub);
                    try
                    {
                        if (!FACRpcRouterRegistry.RouteIncomingNetworkMessage(callId, actor!, routeCopy))
                            return Drop(callId, owner, "RPC router validator (" + ((RpcCalls)callId) + ")");
                    }
                    finally { routeCopy.Recycle(); }
                }
            }

            // ---- Anti-Sabotage wall (after the router, so its Fungle map-hijack ban still runs first). UpdateSystem names its actor, CloseDoorsOfType names nobody ----
            if (callId == (byte)RpcCalls.UpdateSystem && !FACAntiSabotage.AllowUpdateSystem(sub, ResolveOwner)) return Drop(callId, owner, "Anti-Sabotage wall (UpdateSystem)");
            if (callId == (byte)RpcCalls.CloseDoorsOfType && !FACAntiSabotage.AllowCloseDoors()) return Drop(callId, owner, "Anti-Sabotage wall (CloseDoorsOfType)");


           
            // ---- flood limiter (only RPCs owned by a remote, non-staff player) ----
            if (owner != null && !owner.AmOwner)
            {
                var cfg = AmongUsPCMod.FACConfigsP2.DropInvalidNetworkPackets;
                if (cfg == null || cfg.Value)
                {
                    PlayerFlood flood = GetFlood(owner.PlayerId);
                    if (!IsStaffCached(owner, flood, now))
                    {
                        bool allowed = CountRpc(owner, flood, callId, now);
                        if (!allowed) Drop(callId, owner, "flood limiter (" + flood.Count + " RPC in the current second)");
                        return allowed;
                    }
                }
            }

            return true;
        }

        // Records why this sub-message makes the batch get dropped. Always returns false so it can be used as "return Drop(...)".
        private static bool Drop(byte callId, PlayerControl? owner, string why)
        {
            string who = "RPC " + callId + " (" + ((RpcCalls)callId).ToString() + ")" + (owner != null ? " on the object of slot " + owner.PlayerId : " on a shared object");
            if (batchDropReasons.Count < 6) batchDropReasons.Add(who + ": " + why);
            return false;
        }

        // One line per distinct reason every few seconds (a flood drops hundreds of batches a second). Console + SecretMatchLogs.txt.
        private static void ReportDroppedBatch()
        {
            statDropped++;
            if (batchDropReasons.Count == 0) batchDropReasons.Add("a shield dropped it without naming a reason");

            string text = string.Join("; ", batchDropReasons);
            string key = text.Length > 48 ? text.Substring(0, 48) : text;
            float now = Time.realtimeSinceStartup;
            if (lastDropLogAt.TryGetValue(key, out float last) && now - last < DropLogSpacingSeconds) return;

            if (lastDropLogAt.Count > 64) lastDropLogAt.Clear();
            lastDropLogAt[key] = now;
            Log("DROPPED a GameData batch (every other RPC packed into it is lost with it): " + text);
        }

        // A movement packet only carries its netId: that is all the Anti-Hijack batch check needs. Never allowed to count as a bad parse (own try / catch).
        private static void ObserveDataOwner(MessageReader sub)
        {
            try { FACAccountHijackShield.ObserveOwner(ResolveOwner(sub.ReadPackedUInt32()), DataFlag, 0); }
            catch { }
        }

        private static void HandleHostOnlyRpc(PlayerControl? owner, byte callId, string label, float now)
        {
            string rpcName = $"{label} [RPC {callId}]";

            if (owner == null)
            {
                Log($"Dropped host-only RPC {rpcName} aimed at a shared network object. Sender cannot be attributed (GameData has no sender field).");
            }
            else if (owner.AmOwner)
            {
                Log($"Dropped host-only RPC {rpcName} that claims to come from the HOST's own object: spoofed packet, real sender unknown.");
            }
            else if (IsStaff(owner))
            {
                Log($"Dropped host-only RPC {rpcName} from staff member {FACNotificationsManager.DescribeOffender(owner)} (staff are never banned).");
            }
            else
            {
                Log($"BLOCKED host-only RPC {rpcName} from a non-host client: {FACNotificationsManager.DescribeOffender(owner)}");
               if (!FACRpcRouterRegistry.DryRunMode)
             AmongUsPCMod.TheFACDataManager.FastNukeExploiter(owner, $"Host-only RPC {rpcName} sent by a non-host client");
               
              }

            // The packet already went through the relay to the other clients; the host can't stop that, but it CAN
            // re-broadcast the real options with the vanilla call so a fake map / options change gets overwritten.
            if (callId == (byte)RpcCalls.SyncSettings) ResyncHostOptions(now);
        }

        // -------------------------------------------------------------------------------------------------
        // flood limiter
        // -------------------------------------------------------------------------------------------------
        private static bool CountRpc(PlayerControl owner, PlayerFlood flood, byte callId, float now)
        {
            if (now - flood.WindowStart >= RateWindowSeconds)
            {
                flood.WindowStart = now;
                flood.Count = 0;
                flood.StruckThisWindow = false;
            }
            flood.Count++;

            bool allow = true;

                        if (callId == (byte)RpcCalls.SendChat)
            {
                if (ExpertManagerPlugin.ForceMessageCooldowns)
                {
                    float minDelay = Mathf.Clamp(ExpertManagerPlugin.ChatSpamDelay, 0.25f, 10f);
                    if (flood.Chat.Count > 0)
                    {
                        float elapsed = now - flood.Chat.Peek();
                        if (elapsed < minDelay)
                        {
                            allow = false;
                            AddStrike(owner, flood, now, $"Chat cooldown bypass ({elapsed:0.00}s < {minDelay:0.00}s)");
                        }
                        flood.Chat.Clear();
                    }
                    flood.Chat.Enqueue(now);
                }
                else
                {
                    while (flood.Chat.Count > 0 && now - flood.Chat.Peek() > ChatWindowSeconds) flood.Chat.Dequeue();
                    flood.Chat.Enqueue(now);
                    if (flood.Chat.Count > ChatBurstLimit)
                    {
                        flood.Chat.Clear();
                        allow = false;
                        AddStrike(owner, flood, now, $"Chat flood ({ChatBurstLimit}+ messages within {ChatWindowSeconds:0}s)");
                    }
                }
            }

            int limit = Math.Max(10, ExpertManagerPlugin.MaxRpcPacketsPerSecond);
            if (flood.Count > limit)
            {
                allow = false;
                if (flood.Count > limit * HardFloodMultiplier)
                {
                    Ban(owner, flood, now, $"RPC flood ({flood.Count}/s, limit {limit}/s)");
                }
                else if (!flood.StruckThisWindow)
                {
                    flood.StruckThisWindow = true;
                    AddStrike(owner, flood, now, $"RPC flood ({flood.Count}/s, limit {limit}/s)");
                }
            }

            return allow;
        }

                private static void AddStrike(PlayerControl owner, PlayerFlood flood, float now, string reason)
        {
            if (now - flood.LastStrike > StrikeMemorySeconds) flood.Strikes = 0;
            flood.LastStrike = now;
            flood.Strikes++;
            Log($"Flood strike {flood.Strikes}/{StrikesBeforeBan}: {reason} - {FACNotificationsManager.DescribeOffender(owner)}");
            if (flood.Strikes >= StrikesBeforeBan)
            {
                var client = FACPlayerLookup.FindClient(owner);
                if (client != null && ExpertManagerPlugin.AltAccountActionIsBan && ExpertManagerPlugin.IsRecentBanEscalationActive(client))
                {
                    Ban(owner, flood, now, $"Suspected alt flood after ban: {reason}");
                    return;
                }
                Ban(owner, flood, now, reason);
            }
        }


        private static void Ban(PlayerControl owner, PlayerFlood flood, float now, string reason)
        {
            if (FACRpcRouterRegistry.DryRunMode) return;
            if (flood.Banned && now - flood.BannedAt < RebanCooldownSeconds) return;
            flood.Banned = true;
            flood.BannedAt = now;
            Log($"BAN: {reason} - {FACNotificationsManager.DescribeOffender(owner)}");
            AmongUsPCMod.TheFACDataManager.FastNukeExploiter(owner, reason);
        }

        // -------------------------------------------------------------------------------------------------
        // cheat-menu channel spike -> lock the lobby (original behaviour of the "DDoS" counter, now actually reachable)
        // -------------------------------------------------------------------------------------------------
        private static void CountCheatChannel(float now)
        {
            lastCheatChannelTime = now;
            if (now - cheatWindowStart > CheatChannelWindowSeconds)
            {
                cheatWindowStart = now;
                cheatChannelCount = 0;
            }
            cheatChannelCount++;

            if (cheatChannelCount >= CheatChannelStressLimit && !lobbyLockedByStress)
            {
                lobbyLockedByStress = true;
                Log("CRITICAL NETWORK STRESS DETECTED (cheat-menu channel spike).");
                if (ExpertManagerPlugin.configEnableProtocolPrivacy)
                {
                    try
                    {
                        AmongUsClient.Instance.ChangeGamePublic(false); // vanilla call, same one SecureLobbyPrivacyGuardPatch uses
                        Log("Lobby locked to PRIVATE.");
                    }
                    catch (Exception ex) { Log("Could not lock the lobby: " + ex.Message); }
                }
            }
        }

        private static void ResyncHostOptions(float now)
        {
            if (now - lastResync < ResyncCooldownSeconds) return;
            lastResync = now;
            try
            {
                // Same vanilla host-side resync the /fix command already uses
                if (GameManager.Instance != null && GameManager.Instance.LogicOptions != null)
                {
                    GameManager.Instance.LogicOptions.SyncOptions();
                    Log("Re-synced the host's real game options after a blocked SyncSettings.");
                }
            }
            catch (Exception ex) { Log("Options re-sync failed: " + ex.Message); }
        }

        // -------------------------------------------------------------------------------------------------
        // helpers
        // -------------------------------------------------------------------------------------------------
        private static bool IsStaff(PlayerControl player)
        {
            try { return AmongUsPCMod.FACAdminProxyEngine.IsVerifiedAdmin(player); }
            catch { return false; }
        }

        // The admin lookup walks the client list, so it is cached per player for 5s instead of running for every packet of a flood
        private static bool IsStaffCached(PlayerControl player, PlayerFlood flood, float now)
        {
            if (now - flood.StaffCheckedAt > 5f)
            {
                flood.StaffCached = IsStaff(player);
                flood.StaffCheckedAt = now;
            }
            return flood.StaffCached;
        }

        private static PlayerFlood GetFlood(byte playerId)
        {
            if (!Floods.TryGetValue(playerId, out PlayerFlood? flood))
            {
                flood = new PlayerFlood();
                Floods[playerId] = flood;
            }
            return flood;
        }

        /// <summary>Owner of a PlayerControl / PlayerPhysics / CustomNetworkTransform netId, or null for shared objects (ShipStatus, GameManager, ...).</summary>
        private static PlayerControl? ResolveOwner(uint netId)
        {
            float now = Time.realtimeSinceStartup;
            if (now - lastCacheClear > 5f)
            {
                NotPlayerOwned.Clear();
                lastCacheClear = now;
            }

            if (OwnerCache.TryGetValue(netId, out PlayerControl? cached))
            {
                if (cached != null) return cached;
                OwnerCache.Remove(netId);
            }
            if (NotPlayerOwned.Contains(netId)) return null;

            PlayerControl? found = FACPlayerLookup.FindPlayerByNetId(netId);
            if (found != null) OwnerCache[netId] = found;
            else NotPlayerOwned.Add(netId);
            return found;
        }

        internal static void Reset()
        {
            // one line per lobby (debug only): how much traffic the guard saw and how much of it it could read
            if (ExpertManagerPlugin.ShowDebugLogs && statBatches > 0)
                System.Console.WriteLine($"[FAC GUARD]: last lobby: {statBatches} GameData batch(es), {statParsed} inspected, {statEmpty} empty (nothing to read), {statBad} unreadable, {statDropped} dropped.");

            statBatches = 0;
            statEmpty = 0;
            statParsed = 0;
            statBad = 0;
            statDropped = 0;
            lastDebugAt.Clear();
            suppressedDebug.Clear();

            FACProtocolFrog.Reset();
            Handlers.BootFromVentHandler.Reset();
            Floods.Clear();
            OwnerCache.Clear();
            NotPlayerOwned.Clear();
            cheatChannelCount = 0;
            lobbyLockedByStress = false;
        }

        // Debug line, at most one per kind every few seconds (a busy lobby sends hundreds of batches a second: a repeated line would flood the console)
        private static void DebugLog(string key, string message)
        {
            if (!ExpertManagerPlugin.ShowDebugLogs) return;

            float now = Time.realtimeSinceStartup;
            if (lastDebugAt.TryGetValue(key, out float last) && now - last < DebugLogSpacingSeconds)
            {
                suppressedDebug[key] = (suppressedDebug.TryGetValue(key, out int count) ? count : 0) + 1;
                return;
            }

            lastDebugAt[key] = now;
            if (suppressedDebug.TryGetValue(key, out int skipped) && skipped > 0)
            {
                message += $" (+{skipped} more like this)";
                suppressedDebug[key] = 0;
            }
            System.Console.WriteLine("[FAC GUARD]: " + message);
        }

        private static void OnBadParse(string why)
        {
            badParses++;
            statBad++;
            DebugLog("badparse", $"GameData parse problem ({badParses}/{MaxBadParses}): {why}");
            if (badParses >= MaxBadParses && !scannerDisabled)
            {
                scannerDisabled = true;
                System.Console.WriteLine("[FAC GUARD]: GameData scanner could not parse incoming batches and has switched itself OFF (nobody was punished). Last problem: " + why);
            }
        }

        private static void LogIdTableOnce()
        {
            if (idTableLogged || !ExpertManagerPlugin.ShowDebugLogs) return;
            idTableLogged = true;
            var sb = new System.Text.StringBuilder("[FAC GUARD]: host-only RPC ids in this interop:");
            foreach (var pair in HostOnlyRpcIds) sb.Append($" {pair.Value}={pair.Key};");
            //sb.Append($" UpdateSystem={(byte)RpcCalls.UpdateSystem}; SendChat={(byte)RpcCalls.SendChat};");
            System.Console.WriteLine(sb.ToString());
        }

        private static void Log(string message)
        {
            System.Console.WriteLine("[FAC GUARD]: " + message);
            ExpertManagerPlugin.AppendRuntimeLog("[GUARD] " + message);
        }
    }

    // Fresh state for every lobby
    [HarmonyPatch]
    internal static class FACGameDataGuardLifecycle
    {
        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart()
        {
            FACGameDataGuard.Reset();
            TheFACRpcRadar.ResetSession();
        }
    }
}
