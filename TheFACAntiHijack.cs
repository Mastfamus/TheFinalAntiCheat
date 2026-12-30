#nullable enable
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using InnerNet;
using UnityEngine;
using AmongUsPCMod.AntiCheat;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ACCOUNT HIJACK SHIELD (v3.0.0): nobody controls another player, whatever rank they hold
    //
    //  v3.0.0 - WHY IT RAISED FALSE HIJACK ALERTS (mixed packets, "the host received its own RPC", innocent players flagged on modded servers)
    //    1. ECHOES. Some modded / custom servers send the host's own broadcast back to the host. Every host-only RPC the host itself had just sent
    //       (SetName, SetColor, MurderPlayer ...) then arrived "from the network", was judged as forged, and the owner of the object it named
    //       (an innocent player) was kicked. The same echoed batch also looked like one message that "controls several players".
    //       Now every RPC this client sends is remembered for a few seconds (a passive hook on InnerNetClient.StartRpcImmediately: nothing is sent,
    //       nothing is changed) and a packet that matches one of them is our own echo: it is ignored.
    //    2. THE "OWNER" IS ONLY A CLAIM. GameData has no sender field. The official Innersloth servers refuse packets for objects the sender does not own,
    //       so there the owner of the object IS the sender. A modded / custom server does not check that, so a packet naming player X may come from
    //       anybody (or from the server itself): blaming X let a hacker frame X. On a non-official server nobody is blamed and nobody is kicked any more
    //       for a host-only RPC; Provable ones are dropped and logged, the rest are only logged (cfg DropHostRpcsOnModdedServers).
    //    3. HOST CHANGE. Packets of the previous host can still be in flight when this client becomes the host: a short grace window (OnBecomeHost).
    //    4. MIXED-OWNER MESSAGES. "One GameData message = one client" is not true behind a relay or a modded server. The drop is now opt-in under a NEW cfg
    //       key (DropMixedOwnerPacketsStrict, off): the old key kept a stale "true" in existing .cfg files. Echoes never count.
    //    5. IDENTITY LEDGER. Only friend codes in the real format (name#digits) are compared (servers without real auth hand out placeholder codes), and the
    //       host's own token is its real PUID, so the host's second device on the same account is a duplicate login, not an impostor.
    //  Client-only: nothing in this file is ever sent over the network. The only hooks are observers.
    //
    //  WHAT IT DOES (host only, off in PassiveMode and in Free Play, cfg "14. Hijack & Sabotage Shields")
    //    1. IDENTITY LEDGER (Scan, once a second from the lobby radar): every connected player's friend code is compared with the PUID that came with it.
    //       Two connections that claim the same friend code with different PUIDs cannot both be honest. A friend code is only a CLAIM on a server that
    //       does not verify it, and ImmunePlayers.txt / VipPlayers.txt / the global operators are all matched by friend code, so a spoofed code used to
    //       hand a hacker admin commands AND immunity. Now the claimants that are not pinned lose that borrowed authority (IsIdentityRevoked is asked by
    //       IsVerifiedAdmin, IsVip, GetLocalStaffTag and ExpertManagerPlugin.IsProtectedFromPunishment), and a claimant that does not match a PINNED one is kicked.
    //         PINNED = the host itself, or a connection whose raw PUID is written in ImmunePlayers.txt / VipPlayers.txt (a PUID can't be spoofed).
    //         The kick is a KICK on purpose: a ban would write the REAL owner's friend code into BanPlayers.txt.
    //    2. HOST-AUTHORITY RPCs: SetName, SetColor, SetRole, MurderPlayer ... are only ever sent by the host (a client sends the Check* request and the host
    //       answers with these). One that reaches the host from the network is dropped, whoever's object it names and whatever rank that player has.
    //       Official server: the owner of the named object is blamed (the server proved it is the sender). Modded server: see v3.0.0 point 2.
    //    3. MIXED-OWNER MESSAGES (opt-in): a message that carries packets for two different players is dropped.
    // ============================================================================
    [HarmonyPatch]
    internal static class FACAccountHijackShield
    {
        private const string Section = "14. Hijack & Sabotage Shields";
        private const float DefaultAlertSpacing = 5f;
        private const byte RpcFlag = 2;

        /// <summary>"The caller did not tell the net id": the echo check is then skipped (never matches).</summary>
        internal const uint UnknownNetId = uint.MaxValue;

        private const float HostGraceSeconds = 5f;      // after OnBecomeHost: packets of the previous host may still be in flight
        private const float EchoWindowSeconds = 10f;    // how long an RPC this client sent can still come back as an echo
        private const int MaxRememberedSends = 96;

        // ------------------------------------------------------------------ cfg (bound lazily like FACTacticalConfig; an entry that is not bound yet counts as ON)
        internal static ConfigEntry<bool>? EnableShield;
        internal static ConfigEntry<bool>? DropMixedOwnerPackets;   // field name kept, the cfg KEY is new (DropMixedOwnerPacketsStrict): an old "true" in the .cfg no longer applies
        internal static ConfigEntry<bool>? DropHostRpcsOnModdedServers;
        internal static ConfigEntry<bool>? EnableSabotageWall;
        private static bool bound;

        private static void Ensure()
        {
            if (bound) return;

            try
            {
                var plugin = ExpertManagerPlugin.Instance;
                if (plugin == null) return;

                ConfigFile config = plugin.Config;
                EnableShield = config.Bind(Section, "EnableAntiHijack", true, "True = the Hijack Shield runs: spoofed friend codes lose their borrowed admin / immunity, host-only RPCs that reach the host from the network are dropped. Host only, off in PassiveMode.");
                DropMixedOwnerPackets = config.Bind(Section, "DropMixedOwnerPacketsStrict", false, "True = a GameData message that carries packets for two different players' objects is dropped. OFF by default: relays and modded servers legitimately merge messages, so this can drop honest traffic. Our own echoes never count.");
                DropHostRpcsOnModdedServers = config.Bind(Section, "DropHostRpcsOnModdedServers", false, "True = on a modded / custom server a host-only RPC that reaches the host (and is not our own echo) is dropped and logged. Nobody is kicked on a modded server: the server does not prove who the sender is. False = only logged. Official servers always drop and blame the sender.");
                EnableSabotageWall = config.Bind(Section, "EnableAntiSabotage", true, "True = the Anti-Sabotage wall runs: sabotage from non-impostors, injected sabotage start packets, sabotage in a meeting, doors with no impostor. Host only, off in PassiveMode.");
                bound = true;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC HIJACK]: config binding failed: " + ex.Message);
            }
        }

        private static bool On(ConfigEntry<bool>? entry) => entry == null || entry.Value;

        private static bool HostReady
        {
            get
            {
                var client = AmongUsClient.Instance;
                return client != null && client.AmHost && !ExpertManagerPlugin.PassiveMode && !GameState.IsFreePlay;
            }
        }

        internal static bool Active
        {
            get
            {
                Ensure();
                return HostReady && On(EnableShield);
            }
        }

        /// <summary>The Anti-Sabotage wall shares this file's cfg section.</summary>
        internal static bool SabotageWallActive
        {
            get
            {
                Ensure();
                return HostReady && On(EnableSabotageWall);
            }
        }

        /// <summary>
        /// True only on the official Innersloth regions, where the server refuses packets for objects the sender does not own (so the owner of the object a
        /// packet names IS its sender) and never echoes the host's messages back. Anything else (custom region, LAN, unknown) counts as modded: never blame on a guess.
        /// </summary>
        private static bool OnOfficialServer()
        {
            try { return GameState.IsVanillaServer; }
            catch { return false; }
        }

        // ------------------------------------------------------------------ alerts (local only: console + SecretMatchLogs.txt + host HUD line, nothing is sent)
        private static readonly Dictionary<string, float> lastAt = new Dictionary<string, float>();
        private static int statPacketsDropped;
        private static int statIdentityKicks;
        private static int statEchoesIgnored;

        /// <summary>True at most once per <paramref name="spacing"/> seconds for a key (a flood of forged packets must not flood the log).</summary>
        internal static bool Due(string key, float spacing)
        {
            float now = Time.realtimeSinceStartup;
            if (lastAt.TryGetValue(key, out float last) && now - last < spacing) return false;

            lastAt[key] = now;
            if (lastAt.Count > 300)
            {
                var stale = new List<string>();
                foreach (var pair in lastAt)
                {
                    if (now - pair.Value > 120f) stale.Add(pair.Key);
                }
                foreach (string key2 in stale) lastAt.Remove(key2);
            }
            return true;
        }

        /// <summary>An alert about a packet nobody can be blamed for. Rich text is fine: the line is shown locally only.</summary>
        internal static void Alert(string key, string message, bool alarm, float spacing = DefaultAlertSpacing)
        {
            if (!Due("alert|" + key, spacing)) return;

            try
            {
                System.Console.WriteLine("[FAC HIJACK]: " + message);
                ExpertManagerPlugin.AppendRuntimeLog("[Hijack] " + message);
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FF8800><b>[FAC]:</b></color> " + message);
                if (alarm) ExpertManagerPlugin.PlayReactorAlarm("cheat");
            }
            catch { }
        }

        /// <summary>A finding that can not be told from a server / echo: console + SecretMatchLogs.txt only, the HUD line only while ShowDebugLogs is on. No alarm.</summary>
        internal static void LogQuiet(string key, string message, float spacing = 30f)
        {
            if (!Due("quiet|" + key, spacing)) return;

            try
            {
                System.Console.WriteLine("[FAC HIJACK]: " + message);
                ExpertManagerPlugin.AppendRuntimeLog("[Hijack] " + message);
                if (ExpertManagerPlugin.ShowDebugLogs) ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FF8800><b>[FAC]:</b></color> " + message);
            }
            catch { }
        }

        private static string NameOf(PlayerControl? player)
        {
            try { return player != null && player.Data != null ? (player.Data.PlayerName ?? "?").RemoveHtmlTags().Trim() : "?"; }
            catch { return "?"; }
        }

        // ============================================================================ what THIS client sent itself (echo detection)
        private struct OwnSend
        {
            public uint NetId;
            public byte CallId;
            public float At;
        }

        private static readonly List<OwnSend> ownSends = new List<OwnSend>();
        private static float hostSinceAt = -1000f;

        /// <summary>Called by the StartRpcImmediately observer for every RPC this client puts on the wire. Only remembers, never sends or changes anything.</summary>
        internal static void RememberOwnSend(uint netId, byte callId)
        {
            float now = Time.realtimeSinceStartup;
            lock (ownSends)
            {
                while (ownSends.Count > 0 && now - ownSends[0].At > EchoWindowSeconds) ownSends.RemoveAt(0);
                if (ownSends.Count >= MaxRememberedSends) ownSends.RemoveAt(0);
                ownSends.Add(new OwnSend { NetId = netId, CallId = callId, At = now });
            }
        }

        /// <summary>True when this exact (object, RPC) was sent by this client a moment ago: the packet that arrived is the server handing our own message back.</summary>
        internal static bool IsOwnEcho(uint netId, byte callId, bool consume)
        {
            if (netId == UnknownNetId) return false;

            float now = Time.realtimeSinceStartup;
            lock (ownSends)
            {
                for (int i = 0; i < ownSends.Count; i++)
                {
                    OwnSend send = ownSends[i];
                    if (send.NetId != netId || send.CallId != callId || now - send.At > EchoWindowSeconds) continue;

                    if (consume) ownSends.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        /// <summary>AmongUsClient.OnBecomeHost: the previous host's last packets may still arrive for a moment.</summary>
        internal static void NoteBecameHost()
        {
            hostSinceAt = Time.realtimeSinceStartup;
        }

        // ============================================================================ 1) identity ledger
        // Real friend codes look like "tidyowl#1234". Servers without real auth hand out placeholders: those are not a claim of anybody's account.
        private static readonly Regex ValidFriendCode = new Regex(@"^[a-z0-9]{1,24}#[0-9]{1,8}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private sealed class Claim
        {
            public PlayerControl Player = null!;
            public ClientData? Client;
            public string Code = string.Empty;
            public string Token = string.Empty;
            public bool Pinned;
        }

        // "friendcode|token" of every claimant that lost its borrowed authority. Swapped whole by Scan (readers are on the main thread, nothing is mutated in place).
        private static HashSet<string> revoked = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<int, float> lastIdentityKick = new Dictionary<int, float>();
        private static float nextScan;

        /// <summary>
        /// True when this (friend code, PUID) pair is a claimant of a friend code that another, different account is also claiming, and neither a PUID
        /// pin nor the host vouches for it. Such a pair has NO admin / VIP / immunity. Cheap: an empty set answers at once.
        /// </summary>
        internal static bool IsIdentityRevoked(string? friendCode, string? puid)
        {
            HashSet<string> set = revoked;
            if (set.Count == 0) return false;

            string code = (friendCode ?? string.Empty).Trim().ToLowerInvariant();
            if (code.Length == 0) return false;

            return set.Contains(code + "|" + FACIdentityRegistry.ComputeMaskedToken(puid));
        }

        // A staff list line that is a raw PUID pins that connection: a PUID is checked by the server, a friend code may only be a claim
        private static bool IsPinnedPuid(string rawPuid)
        {
            if (rawPuid.Length == 0) return false;

            lock (ExpertManagerPlugin.immuneLock)
            {
                if (ExpertManagerPlugin.ImmunePlayersList.Contains(rawPuid)) return true;
            }
            lock (ExpertManagerPlugin.vipLock)
            {
                var vip = ExpertManagerPlugin.VipPlayersList;
                if (vip != null && vip.Contains(rawPuid)) return true;
            }
            return false;
        }

        // The host's own token: its real PUID when it can be read, so the host's second device on the SAME account (same PUID) is a duplicate login and
        // not an impostor. "host-self" never equals a real token: anybody else wearing the host's friend code is a conflict.
        private static string HostToken()
        {
            try
            {
                if (EOSManager.InstanceExists)
                {
                    string puid = (EOSManager.Instance.ProductUserId ?? string.Empty).Trim().ToLowerInvariant();
                    string token = FACIdentityRegistry.ComputeMaskedToken(puid);
                    if (FACIdentityRegistry.IsMaskedToken(token)) return token;
                }
            }
            catch { }
            return "host-self";
        }

        /// <summary>Once a second (FACStateValidationCore.RunActiveLobbyRadar, before any immune skip). Recomputes the conflicts from the live connections: no state to leak.</summary>
        internal static void Scan()
        {
            if (!Active)
            {
                if (revoked.Count > 0) revoked = new HashSet<string>(StringComparer.Ordinal);
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (now < nextScan) return;
            nextScan = now + 0.9f;

            try
            {
                var players = PlayerControl.AllPlayerControls;
                if (players == null) return;

                string hostToken = HostToken();
                var byCode = new Dictionary<string, List<Claim>>(StringComparer.Ordinal);
                for (int i = 0; i < players.Count; i++)
                {
                    PlayerControl? player = players[i];
                    if (player == null || player.Data == null || player.Data.Disconnected) continue;

                    string code = (player.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                    if (code.Length == 0 || !ValidFriendCode.IsMatch(code)) continue; // a guest or a placeholder code: nothing is claimed

                    var claim = new Claim { Player = player, Code = code };
                    if (player.AmOwner)
                    {
                        claim.Token = hostToken;
                        claim.Pinned = true;
                    }
                    else
                    {
                        ClientData? client = FACPlayerLookup.FindClient(player);
                        if (client == null) continue;

                        string rawPuid = (Convert.ToString(client.ProductUserId) ?? string.Empty).Trim().ToLowerInvariant();
                        string token = FACIdentityRegistry.ComputeMaskedToken(rawPuid);
                        if (!FACIdentityRegistry.IsMaskedToken(token)) continue; // no usable PUID: can't compare, fail open

                        claim.Client = client;
                        claim.Token = token;
                        claim.Pinned = IsPinnedPuid(rawPuid);
                    }

                    if (!byCode.TryGetValue(code, out List<Claim>? list))
                    {
                        list = new List<Claim>();
                        byCode[code] = list;
                    }
                    list.Add(claim);
                }

                var fresh = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in byCode)
                {
                    List<Claim> list = pair.Value;
                    if (list.Count < 2 || DistinctTokens(list) < 2) continue; // one account on two connections is a duplicate login, not a spoof

                    foreach (Claim claim in list)
                    {
                        if (!claim.Pinned) fresh.Add(pair.Key + "|" + claim.Token);
                    }

                    ReportConflict(pair.Key, list, now);
                }
                revoked = fresh;

                if (lastIdentityKick.Count > 0)
                {
                    var old = new List<int>();
                    foreach (var pair in lastIdentityKick)
                    {
                        if (now - pair.Value > 60f) old.Add(pair.Key);
                    }
                    foreach (int id in old) lastIdentityKick.Remove(id);
                }
            }
            catch (Exception ex)
            {
                if (Due("scan-fault", 60f)) System.Console.WriteLine("[FAC HIJACK]: identity scan failed, nothing was changed: " + ex.Message);
            }
        }

        private static int DistinctTokens(List<Claim> list)
        {
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            foreach (Claim claim in list) tokens.Add(claim.Token);
            return tokens.Count;
        }

        private static void ReportConflict(string code, List<Claim> list, float now)
        {
            var names = new List<string>();
            var trustedTokens = new List<string>();
            foreach (Claim claim in list)
            {
                names.Add(NameOf(claim.Player) + (claim.Pinned ? " (verified)" : string.Empty));
                if (claim.Pinned && !trustedTokens.Contains(claim.Token)) trustedTokens.Add(claim.Token);
            }

            // the alarm only on the official servers: on a modded server the PUIDs / friend codes are less reliable (a reconnect with a new PUID while the old
            // connection is still listed looks exactly like this), so it stays a plain alert there
            Alert("conflict|" + code,
                $"Identity conflict: {list.Count} connections claim the friend code {code} with different accounts ({string.Join(", ", names)}). " +
                "A friend code is only a claim: admin / VIP / immunity given by it is suspended for every claimant that is not verified by the host or by a PUID line in ImmunePlayers.txt / VipPlayers.txt.",
                alarm: OnOfficialServer(), spacing: 60f);

            // exactly one verified account: every claimant with another account is a proven spoofer of it
            if (trustedTokens.Count != 1) return;

            string trusted = trustedTokens[0];
            foreach (Claim claim in list)
            {
                if (claim.Pinned || claim.Token == trusted || claim.Client == null) continue;
                KickImpersonator(claim, now);
            }
        }

        private static void KickImpersonator(Claim claim, float now)
        {
            if (lastIdentityKick.TryGetValue(claim.Client!.Id, out float last) && now - last < 10f) return;
            lastIdentityKick[claim.Client.Id] = now;
            statIdentityKicks++;

            // the wording keeps "friend code" in it: TheFACRpcRadar's self-learning ignores that kind of reason
            string reason = $"[THE FAC Anti-Hijack] <color=#DB2525>ALERT!!</color> Someone is trying to log-in as '{claim.Code}' friend code which already has a verified account on it! All ranks&immunity from that friend code are <b><color=#DB2525>REVOKED</b></color> UNTIL the real owner is proven by PUID or the host.";
            FACNotificationsManager.NotifyCheat(claim.Player, reason, forceban: false); // alarm + HUD line + offender record, no punishment yet

            // PunishPlayer still skips staff, but the revoked claim is no longer immune (ExpertManagerPlugin.IsProtectedFromPunishment asks IsIdentityRevoked).
            // category 1 = KICK: a ban would put the REAL owner's friend code into BanPlayers.txt
            ExpertManagerPlugin.PunishPlayer(claim.Client, reason, 1);
        }

        // ============================================================================ 3) mixed-owner messages (opt-in)
        private static readonly List<PlayerControl> batchOwners = new List<PlayerControl>();
        private static bool batchActive;
        private static bool batchMixedWatch;

        /// <summary>Start of one GameData message (FACGameDataGuard.Inspect).</summary>
        internal static void BeginBatch()
        {
            batchOwners.Clear();
            batchActive = Active;
            batchMixedWatch = batchActive && On(DropMixedOwnerPackets);
        }

        /// <summary>
        /// One Data / Rpc sub-message of that message and the player that owns the object it is for (null for shared objects). <paramref name="netId"/> is only used
        /// to recognise our own echoes; leave it out and nothing is recognised (the old 3 argument call still works).
        /// </summary>
        internal static void ObserveOwner(PlayerControl? owner, byte tag, byte callId, uint netId = UnknownNetId)
        {
            if (!batchMixedWatch || owner == null || owner.AmOwner) return;

            // our own broadcast coming back names many players' objects, but it is not a forged message
            if (tag == RpcFlag && IsOwnEcho(netId, callId, consume: false)) return;

            for (int i = 0; i < batchOwners.Count; i++)
            {
                if (batchOwners[i].PlayerId == owner.PlayerId) return;
            }
            if (batchOwners.Count < 8) batchOwners.Add(owner);
        }

        /// <summary>End of the message. True = let it through, false = drop the whole message (only when DropMixedOwnerPacketsStrict is on).</summary>
        internal static bool EndBatch()
        {
            if (!batchActive) return true;

            try
            {
                if (batchMixedWatch && batchOwners.Count >= 2)
                {
                    var names = new List<string>();
                    foreach (PlayerControl owner in batchOwners) names.Add(NameOf(owner));

                    statPacketsDropped++;
                    Alert("mixed|" + string.Join("|", names),
                        $"One message carried packets for {batchOwners.Count} different players' objects ({string.Join(", ", names)}) and was dropped (DropMixedOwnerPacketsStrict is ON). " +
                        "The sender can not be identified, and a relay or modded server can merge honest messages like this.",
                        alarm: false, spacing: 30f);
                    return false;
                }
            }
            catch { }
            finally
            {
                batchOwners.Clear();
            }

            return true;
        }

        // ============================================================================ 2) host-authority RPCs
        // RPCs a vanilla CLIENT never sends to the host: the client sends the Check* request and the host answers with these. Names are resolved against the
        // game's RpcCalls enum at runtime, so a member this interop doesn't have is simply not in the table. The ids the GameData guard already answers itself
        // (SyncSettings, SetTasks, ExtendLobbyTimer, CloseMeeting) never get here.
        // Provable = already declared host-only by FACRpcRouterRegistry.IsHostOnlyRpc. The rest only alert unless cfg "12. RPC Handlers" enforces heuristic violations.
        private static Dictionary<byte, FACViolationTier>? hostRpcTiers;
        private static Dictionary<byte, string>? hostRpcNames;

        private static void AddHostRpc(string name, FACViolationTier tier)
        {
            if (!Enum.TryParse(name, out RpcCalls rpc)) return;

            byte id = (byte)rpc;
            hostRpcTiers![id] = tier;
            hostRpcNames![id] = name;
        }

        private static void BuildHostRpcTable()
        {
            hostRpcTiers = new Dictionary<byte, FACViolationTier>();
            hostRpcNames = new Dictionary<byte, string>();
            // Provable => Immediate action is done (a kick a ban) , Heuristic => Alert only(mainly), could do stricter validation once there haven't been any false bans
            AddHostRpc("SyncSettings", FACViolationTier.Provable); // check
            AddHostRpc("SetInfected", FACViolationTier.Provable); // check
            AddHostRpc("SetTasks", FACViolationTier.Provable); // check
           // AddHostRpc("SetName", FACViolationTier.Heuristic); // may cause false positives
            AddHostRpc("SetColor", FACViolationTier.Heuristic); // check
            AddHostRpc("SetRole", FACViolationTier.Provable); // check
            AddHostRpc("Exiled", FACViolationTier.Provable); // check
            AddHostRpc("StartMeeting", FACViolationTier.Provable); // check
            AddHostRpc("VotingComplete", FACViolationTier.Provable); // check
            AddHostRpc("ClearVote", FACViolationTier.Provable); // check
            AddHostRpc("CloseMeeting", FACViolationTier.Provable); // check
            AddHostRpc("ExtendLobbyTimer", FACViolationTier.Provable); // check
            AddHostRpc("SetStartCounter", FACViolationTier.Provable); // check
            AddHostRpc("SendChatNote", FACViolationTier.Provable); // check
         
        }

        /// <summary>True when this RPC id only the host ever sends AND the shield is running.</summary>
        internal static bool IsHostAuthorityRpc(byte callId)
        {
            if (!batchActive) return false;

            if (hostRpcTiers == null) BuildHostRpcTable();
            return hostRpcTiers!.ContainsKey(callId);
        }

        /// <summary>
        /// A host-authority RPC reached the host from the network. True = let it through, false = drop it. <paramref name="netId"/> is the net id of the object the
        /// packet is for (FACGameDataGuard.InspectRpc has it): without it our own echoes can not be recognised.
        /// </summary>
        internal static bool JudgeHostAuthorityRpc(PlayerControl? owner, byte callId, uint netId = UnknownNetId)
        {
            try
            {
              /* if (FACRpcRouterRegistry.DryRunMode)
            return false;
             */
                string name = hostRpcNames != null && hostRpcNames.TryGetValue(callId, out string? known) ? known : "RPC " + callId;
                FACViolationTier tier = hostRpcTiers != null && hostRpcTiers.TryGetValue(callId, out FACViolationTier found) ? found : FACViolationTier.Heuristic;

                // the previous host's last packets, right after this client became the host
                if (Time.realtimeSinceStartup - hostSinceAt < HostGraceSeconds)
                {
                    LogQuiet("grace|" + callId, $"{name} reached the host within {HostGraceSeconds:0} s of becoming host: let through (in-flight packet of the previous host).", 60f);
                    return true;
                }

                return OnOfficialServer()
                    ? JudgeOnOfficialServer(owner, callId, name, tier)
                    : JudgeOnModdedServer(owner, callId, netId, name, tier);
            }
            catch
            {
                return true; // fail open: never drop or punish on our own bug
            }
        }

        // Official Innersloth server: it refuses packets for objects the sender does not own and never echoes the host, so the owner of the named
        // object IS the sender, and a host-only RPC that arrives is forged by definition.
        private static bool JudgeOnOfficialServer(PlayerControl? owner, byte callId, string name, FACViolationTier tier)
        {
            statPacketsDropped++;

            if (owner == null)
            {
                Alert("hostrpc-shared|" + callId, $"A client sent an RPC only the host ever sends({name}), to a shared object(usually another player). Dropped the packet. The sender couldn't be identified.", alarm: true);
            }
            else if (owner.AmOwner)
            {
                Alert("hostrpc-self|" + callId, $"Someone is actively trying to spoof their client to be the host, {name} arrived from the network for YOUR OWN player object. {name} was dropped immediately. The sender couldn't be identified.", alarm: true);
            }
            else if (Due("hostrpc|" + owner.PlayerId + "|" + callId, 2f))
            {
                FACRpcRouterRegistry.Report(owner, $"[HIJACK SHIELD]: {name} sent by a client (an RPC only the host ever sends)", tier);
            }

            return false;
        }

        // Modded / custom server (or LAN): it may echo the host's own messages back, merge messages, or send RPCs itself, and it does not prove who sent a packet.
        // So: our own echo is ignored, nobody is blamed or kicked, and only a Provable host-only RPC is dropped (logged quietly).
        private static bool JudgeOnModdedServer(PlayerControl? owner, byte callId, uint netId, string name, FACViolationTier tier)
        {
            if (IsOwnEcho(netId, callId, consume: true))
            {
                statEchoesIgnored++;
                return true;
            }

            string claimed = owner == null ? "a shared object" : owner.AmOwner ? "the host's own object" : NameOf(owner) + "'s object";

            if (tier != FACViolationTier.Provable || !On(DropHostRpcsOnModdedServers))
            {
                LogQuiet("modded-allow|" + callId, $"{name} for {claimed} reached the host on a modded server and is not our own echo: it can be the server or a plugin, so it was let through and nobody is blamed.");
                return true;
            }

            statPacketsDropped++;
            LogQuiet("modded-drop|" + callId, $"{name} for {claimed} reached the host on a modded server and is not our own echo: dropped. This server does not prove who the sender is, so nobody is blamed or kicked.");
            return false;
        }

        // ============================================================================ plumbing
        internal static void ResetTransient()
        {
            lastAt.Clear();
            lastIdentityKick.Clear();
            batchOwners.Clear();
            batchActive = false;
            batchMixedWatch = false;
            lock (ownSends) { ownSends.Clear(); }
        }

        /// <summary>One line for /status.</summary>
        internal static string Describe(bool hostPowers)
        {
            Ensure();
            bool on = hostPowers && On(EnableShield);
            string state = on ? "<color=#00FF00>ON</color>" : "<color=#FF5555>OFF</color>";
            if (!on) return state;

            return state + $"  ({statPacketsDropped} packet(s) dropped, {statEchoesIgnored} own echo(es) ignored, {revoked.Count} identity claim(s) suspended, {statIdentityKicks} impersonator kick(s) this session)";
        }

        // A new lobby = new round of players: the throttles and the half-read message start clean (the identity conflicts are recomputed every second)
        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart()
        {
            ResetTransient();
        }
    }

    // ----------------------------------------------------------------------------
    //  Observers for the shield (picked up by PatchAllIsolated like every other patch class). They only READ what the game does: nothing is sent or changed.
    //  If one of the targets ever goes missing in a game update, only that observer is lost: without the send observer our own echoes are not recognised
    //  (the shield then stays quiet about modded servers), without the host observer the host-change grace window is not applied. /apiscan lists the missing one.
    // ----------------------------------------------------------------------------

    // Every RPC this client puts on the wire (InnerNetClient::StartRpcImmediately(UInt32, Byte, SendOption, Int32) in the 2026.9.29 snapshot)
    [HarmonyPatch(typeof(global::InnerNet.InnerNetClient), nameof(global::InnerNet.InnerNetClient.StartRpcImmediately))]
    internal static class FACHijackOwnSendHook
    {
        [HarmonyPrefix]
        public static void Prefix([HarmonyArgument(0)] uint targetNetId, [HarmonyArgument(1)] byte callId)
        {
            try
            {
                var client = AmongUsClient.Instance;
                if (client == null || !client.AmHost) return; // only a host can see its own echo

                FACAccountHijackShield.RememberOwnSend(targetNetId, callId);
            }
            catch { }
        }
    }

    // This client became the host (the old host left): its last packets may still be on their way
    [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnBecomeHost))]
    internal static class FACHijackHostChangeHook
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            try { FACAccountHijackShield.NoteBecameHost(); }
            catch { }
        }
    }
}
