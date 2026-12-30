#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Hazel;
using InnerNet;

namespace AmongUsPCMod
{
    // ============================================================================
    //  ADAPTIVE RPC RADAR & SELF-LEARNING HEURISTIC FIREWALL 
    //
    //  v4.0.0:
    //    * CRASH FIX: LegitimateModSignatures listed key 151 twice. A collection initializer calls Dictionary.Add, so the duplicate threw inside the
    //      static initializer: every access to TheFACRpcRadar (the HandleRpc postfix, ResetSession, the visual radar's ActiveDetectedHackerMenus lookup)
    //      threw a TypeInitializationException and the radar never ran.
    //    * 151 / 152 are BetterAmongUs (SendSecretToPlayer / CheckSecretHashFromPlayer): they are no longer exempt from the radar, they ARE the BAU mod
    //      signature now. A player who sends one is recorded as a BAU user (GetDetectedModName) and is never punished or learned from.
    //    * The "unverified" cheat-menu table is gone (none of its ids could be confirmed). Unknown channels are the job of the self-learning part:
    //        - every unknown custom channel a player uses is remembered per player;
    //        - when that player is punished (PunishPlayer -> MineAndBlacklistThreatSignature) the channels are printed to the console and to
    //          SecretMatchLogs.txt with a guess of the menu (name / friend code markers) and the reason of the punishment;
    //        - once OffendersRequiredToLearn DIFFERENT accounts used the same channel it is written to FAC_LearnedSignatures.txt as
    //          "<id> # <menu guess> (punished for: ...) | learned <date> | accounts: n" and raises an alert from then on.
    //    * The learned list could never be read back: lines are written as "<id> # comment" but were parsed with byte.TryParse on the whole line.
    //    * The "different accounts" counter was wiped on every new lobby, so a channel could only be learned inside ONE lobby. It now lives as long as
    //      the game runs.
    //    * Punishments that are not exploits (chat word, level, name, friend code, EAC list) never teach the radar anything.
    //    * A legit mod channel is logged once per player and mod instead of raising an alert every 5 seconds.
    //  v5.0.0:
    //    * WHAT THE HOST COULD NOT SEE: the labels this radar collects (ActiveDetectedHackerMenus / ActiveDetectedMods) were only ever read for ONE mod
    //      (BetterAmongUs) by the nameplate and never for a flagged cheat menu, and for a cheat menu the alert was skipped (the old code returned right after
    //      the kick). Now GetNameplateTag() hands the nameplate a ready tag for every kind of finding, and a flagged menu is ALWAYS announced through
    //      FACNotificationsManager.NotifyCheat (alarm + HUD line + offender record) BEFORE the kick removes the player.
    //    * The radar no longer depends on the batch surviving: FACGameDataGuard.InspectRpc calls ObserveFromGameData for every RPC before any shield may
    //      drop the batch (recognition only, the kick still comes from the HandleRpc postfix). With PassiveMode on the guard stands down and the
    //      postfix alone feeds the radar, which is why the tag looked fine there.
    //    * The labels used to be wiped on EVERY LobbyBehaviour.Start, i.e. also when the same room came back to the lobby after a match. BetterAmongUs
    //      announces itself once, so its tag was gone for the rest of the session. Labels now belong to the CONNECTION (OwnerId) that earned them:
    //      they survive the return to the lobby, die with the player, and a slot that is re-used can never inherit them.
    //    * An alert that says "dropped" is only printed when PunishPlayer really acted (host, PassiveMode off).
    //  Client-only: nothing in here sends anything. The radar only looks at RPCs the host receives.
    // ============================================================================
    [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.HandleRpc))]
    public static class TheFACRpcRadar
    {
        /// <summary>Player slot -> cheat menu name, or "CallID_n" while the menu is not identified yet. Read by TheFACVisualRadar.</summary>
        public static readonly Dictionary<byte, string> ActiveDetectedHackerMenus = new Dictionary<byte, string>();

        /// <summary>Player slot -> legit mod family ("BetterAmongUs", "EHR", ...), see GetDetectedModName.</summary>
        public static readonly Dictionary<byte, string> ActiveDetectedMods = new Dictionary<byte, string>();

        // every UNKNOWN custom channel a player used (the material the self-learning part works with)
        private static readonly Dictionary<byte, HashSet<byte>> PlayerCustomCalls = new Dictionary<byte, HashSet<byte>>();

        // call id -> label ("<menu guess> (punished for: ...)"), restored from FAC_LearnedSignatures.txt at start
        private static readonly Dictionary<byte, string> LearnedCheatCallIds = new Dictionary<byte, string>();
        private static string LearnedSignaturesPath = "";

        // Legit mod channels: never punished, never learned from. 102/116/117/131 come from a real EHR (Endless Host Roles) log: a modded CLIENT (not only
        // the host) sends VersionCheck, and the host sends the Sync* ones. 151/152 are BetterAmongUs. The rest of this table is unverified, but it only ever EXEMPTS.
        private static readonly Dictionary<byte, (string Mod, string Channel)> LegitimateModSignatures = new Dictionary<byte, (string Mod, string Channel)>
        {
            { 100, ("HostUtility", "Wandering pixels host utility mod hook") },
            { 102, ("EHR", "VersionCheck") },
            { 104, ("HostUtility", "Wandering pixel's host utility mod PromotePlayerRPC(used for giving mod/cohost premissions from that mod)") },
            { 116, ("EHR", "SyncAllPlayerNames") },
            { 117, ("EHR", "SyncAllClientRealNames") },
            { 131, ("EHR", "RequestCommandProcessing") },
            { 150, ("BetterAmongUs","BAU modded support hooks(normal)") },
            { 151, ("BetterAmongUs", "SendSecretToPlayer") },
            { 152, ("BetterAmongUs", "CheckSecretHashFromPlayer") },
            { 203, ("Project Lotus", "Project Lotus")},
          };

        // KICK-ELIGIBLE (needs InstaBanPopularCheats): the ids your own files agree on - this radar, TheFACSecureHandler.CheatMenuRPC, the old
        // "DDoS" counter and the handshake interceptors all treat them as cheat channels.
        // NOTE: TheFACFeatureReport and FACGameDataGuard.CheatChannelIds say 85 / 119 / 164 / 250 while this table has 101 instead of 85 (101 sits next to
        // EHR's VersionCheck 102, which is why FACGameDataGuard left it out). Left exactly as it was: confirm which one is right before changing it.
        private static readonly Dictionary<byte, string> PopularCheatSignatures = new Dictionary<byte, string>
        {
            { 101, "SickoMenu" },//These have been verified but MalumMenu has no RPC Channel
            { 119, "KillNetwork chat exploit" },
            { 164, "Sicko Menu Cheat" },
            { 168, "Sicko Menu" },
            { 121, "ChocooMenu (Cheat)" },
         // { unchecked((byte)520), "YuMenu" },
            { 85, "AmongUsMenu" },
            { 202, "ModMenuCrew" },
            { 201, "ModMenuCrew" },
            { 146, "AuraMenu" },
            { 250, "KillNetwork Disconnect Exploit" }
        };

        // Ids at or below this are never classified, alerted on, recorded or learned. It is the highest id in the interop's RpcCalls enum, but never lower
        // than 67 (an interop older than the game misses that update's new RPCs).
        private const byte VanillaCeilingFloor = 67;
        private static readonly byte ProtectedCeiling = ComputeProtectedCeiling();

        private static byte ComputeProtectedCeiling()
        {
            byte highest = 0;
            try
            {
                foreach (RpcCalls rpc in Enum.GetValues(typeof(RpcCalls)))
                {
                    byte value = (byte)rpc;
                    if (value > highest) highest = value;
                }
            }
            catch { }
            return Math.Max(highest, VanillaCeilingFloor);
        }

        // 151 / 152 are NOT exempt any more: they are BetterAmongUs' channels and are handled as a mod signature (LegitimateModSignatures).
        private static bool IsProtectedId(byte callId) => callId <= ProtectedCeiling;

        /// <summary>
        /// A call id is only written to FAC_LearnedSignatures.txt after this many DIFFERENT accounts were punished while using it (cfg
        /// "LearnedSignatureAccounts"): one punished user (or one troll) can't blacklist a legit mod's channel.
        /// </summary>
        public static int OffendersRequiredToLearn { get; set; } = 3;

        // call id -> friend codes of the punished accounts that used it. NOT cleared per lobby: a cheat menu is usually met in several lobbies.
        private static readonly Dictionary<byte, HashSet<string>> LearnCandidates = new Dictionary<byte, HashSet<string>>();
        private static readonly Dictionary<int, float> lastNoticeTimes = new Dictionary<int, float>();

        // slot -> the CLIENT id (OwnerId) of the connection the labels above were recorded for. A label is only shown while that same connection still sits in
        // the slot: a re-used slot can never inherit it (Red was flagged in slot 5 and left, Blue joins slot 5: Blue MUST NOT get the "HACKER" / mod tag), and
        // the labels can survive the return to the lobby after a match (see ResetSession).
        private static readonly Dictionary<byte, int> DetectedOwners = new Dictionary<byte, int>();
        private static int sessionGameId = int.MinValue;

        /// <summary>
        /// A lobby started (LobbyBehaviour.Start: a NEW room, but also the SAME room coming back to the lobby after a match).
        /// New room (or unknown room): every label goes. Same room: only the labels of connections that are gone / replaced are dropped, so a player who
        /// announced a mod once (BetterAmongUs does) keeps the tag for the rest of the session. The learning encounters are always kept.
        /// </summary>
        public static void ResetSession()
        {
            int gameId = 0;
            try { gameId = AmongUsClient.Instance != null ? AmongUsClient.Instance.GameId : 0; }
            catch { }

            bool newRoom = gameId == 0 || gameId != sessionGameId;
            sessionGameId = gameId;

            if (newRoom)
            {
                lock (ActiveDetectedHackerMenus) { ActiveDetectedHackerMenus.Clear(); }
                lock (ActiveDetectedMods) { ActiveDetectedMods.Clear(); }
                lock (PlayerCustomCalls) { PlayerCustomCalls.Clear(); }
                lock (DetectedOwners) { DetectedOwners.Clear(); }
            }
            else
            {
                PruneStale();
            }
            lastNoticeTimes.Clear();
        }

        // drops the labels of every slot whose connection left or was replaced
        private static void PruneStale()
        {
            var live = new Dictionary<byte, int>();
            try
            {
                var players = global::PlayerControl.AllPlayerControls;
                if (players != null)
                {
                    for (int i = 0; i < players.Count; i++)
                    {
                        var p = players[i];
                        if (p != null) live[p.PlayerId] = p.OwnerId;
                    }
                }
            }
            catch { }

            var stale = new List<byte>();
            lock (DetectedOwners)
            {
                foreach (var pair in DetectedOwners)
                {
                    if (!live.TryGetValue(pair.Key, out int owner) || owner != pair.Value) stale.Add(pair.Key);
                }
            }
            foreach (byte slot in stale) ForgetPlayer(slot);
        }
         
         /// <summary>
        /// Both BetterAmongUs (on PlayerPhysics.NetId) and Final Suspect (on PlayerControl.NetId) piggyback
        /// their custom handshake on RpcCalls.CancelPet (which normally carries 0 bytes).
        /// </summary>
                     internal static void RecordPetHandshakeMod(global::PlayerControl? player, byte callId, string modName, string detail)
        {
            if (player == null || player.AmOwner) return;
            if (!GameState.IsHost && !GameState.InGame) return;

            try
            {
                byte slot = player.PlayerId;
                EnsureOwner(player);

                // Never let a generic BetterAmongUs fallback overwrite an explicit FinalSuspect version check
                lock (ActiveDetectedMods)
                {
                    if (ActiveDetectedMods.TryGetValue(slot, out string? existing) &&
                        string.Equals(existing, "FinalSuspect", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(modName, "BetterAmongUs", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                RecordLegitMod(player, slot, modName, detail, callId);
                if (SoundManager.Instance != null && HudManager.Instance != null)
                    SoundManager.Instance.PlaySound(HudManager.Instance.TaskCompleteSound, false, 1.7f);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC RADAR ERROR]: " + ex.Message);
            }
        }


        

        /// <summary>A player left: their slot's labels must not be inherited by the next joiner.</summary>
        public static void ForgetPlayer(byte slot)
        {
            lock (ActiveDetectedHackerMenus) { ActiveDetectedHackerMenus.Remove(slot); }
            lock (ActiveDetectedMods) { ActiveDetectedMods.Remove(slot); }
            lock (PlayerCustomCalls) { PlayerCustomCalls.Remove(slot); }
            lock (DetectedOwners) { DetectedOwners.Remove(slot); }
            foreach (int key in lastNoticeTimes.Keys.Where(k => (k >> 8) == slot).ToList()) lastNoticeTimes.Remove(key);
        }

        // Called before anything is recorded for a player: when another connection sits in the slot now, the old labels are thrown away first.
        private static void EnsureOwner(global::PlayerControl player)
        {
            byte slot = player.PlayerId;
            int owner = player.OwnerId;

            int known = 0;
            bool had;
            lock (DetectedOwners) { had = DetectedOwners.TryGetValue(slot, out known); }
            if (had && known != owner) ForgetPlayer(slot);

            lock (DetectedOwners) { DetectedOwners[slot] = owner; }
        }

        // True while the connection the labels of this slot were recorded for still sits in the slot.
        private static bool OwnerStillMatches(byte slot)
        {
            int recorded;
            lock (DetectedOwners)
            {
                if (!DetectedOwners.TryGetValue(slot, out recorded)) return false;
            }

            try
            {
                var players = global::PlayerControl.AllPlayerControls;
                if (players == null) return false;
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p != null && p.PlayerId == slot) return p.OwnerId == recorded;
                }
            }
            catch { }
            return false;
        }

        /// <summary>The legit mod this slot's player was seen using ("BetterAmongUs", "EHR", ...), or "".</summary>
        public static string GetDetectedModName(byte slot)
        {
            if (!OwnerStillMatches(slot)) return string.Empty;

            lock (ActiveDetectedMods)
            {
                return ActiveDetectedMods.TryGetValue(slot, out string? mod) && mod != null ? mod : string.Empty;
            }
        }
 
      private static bool IsHostUtilityUser(byte slot)
        {
            return string.Equals(GetDetectedModName(slot), "HostUtility", StringComparison.Ordinal);
        }


        /// <summary>The cheat menu this slot's player was flagged for ("SickoMenu", "Auto-Learned: ...", or "CallID_n" while it is not identified), or "".</summary>
        public static string GetDetectedHackerMenu(byte slot)
        {
            if (!OwnerStillMatches(slot)) return string.Empty;

            lock (ActiveDetectedHackerMenus)
            {
                return ActiveDetectedHackerMenus.TryGetValue(slot, out string? menu) && menu != null ? menu : string.Empty;
            }
        }

        /// <summary>
        /// The ready-made nameplate tag (rich text, trailing space, LOCAL display only) for what the radar found on this slot's player, or "".
        /// Order: a named cheat menu, then a recognised legit mod, then an unidentified custom channel (a modded client nobody has classified yet).
        /// Read by NameplateInfoPatch.DetectModTag (VisualAndTactics.cs).
        /// </summary>
        public static string GetNameplateTag(byte slot)
        {
            string menu = GetDetectedHackerMenu(slot);
            bool placeholder = menu.StartsWith("CallID_", StringComparison.Ordinal);
            if (menu.Length > 0 && !placeholder) return "<color=#FF0000>[HACKER: " + ShortMenuName(menu) + "]</color> ";

            string mod = GetDetectedModName(slot);
            if (mod.Length > 0) return "<color=" + ModColor(mod) + ">[" + mod + "]</color> ";

            if (placeholder) return "<color=#FFA500>[Modded: RPC " + menu.Substring(7) + "]</color> ";
            return string.Empty;
        }

        // colours of the "5. Visual Guide (Color Legend)" cfg section
               private static string ModColor(string mod)
        {
            switch (mod)
            {
                case "BetterAmongUs": return "#00FF00";
                case "FinalSuspect": return "#FF00FF";
                case "HostUtility": return "#DB1D1D";
                case "EHR": return "#0000FF";
                case "CrewLink":
                case "BetterCrewLink": return "#FFFF00";
                case "AUnlocker": return "#FFA500";
                default: return "#1E90FF";
            }
        }


        // "Auto-Learned: sickomenu (punished for: ...)" -> "sickomenu"; short enough for a nameplate, no rich text can get through
        private static string ShortMenuName(string menu)
        {
            string text = menu;
            const string learned = "Auto-Learned: ";
            if (text.StartsWith(learned, StringComparison.Ordinal)) text = text.Substring(learned.Length);

            int cut = text.IndexOf(" (punished", StringComparison.Ordinal);
            if (cut > 0) text = text.Substring(0, cut);

            text = text.Replace("<", string.Empty).Replace(">", string.Empty).Trim();
            if (text.Length == 0) text = "unknown";
            return text.Length > 24 ? text.Substring(0, 24) : text;
        }

        static TheFACRpcRadar()
        {
            try
            {
                System.Console.WriteLine($"[FAC RADAR]: radar ignores RPC ids <= {ProtectedCeiling} (highest id in the interop's RpcCalls enum, floor {VanillaCeilingFloor}).");
                LearnedSignaturesPath = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "FAC_LearnedSignatures.txt");

                if (!File.Exists(LearnedSignaturesPath))
                {
                    File.WriteAllText(LearnedSignaturesPath,
                        "# THE FAC RPC CHANNEL BLACKLIST\n" +
                        "# One channel per line: <call id> # <menu the offender used> | learned <date> | accounts: <n>\n" +
                        "# Contains RPC channels that have been used by flagged cheaters. Delete a line ONLY if a LEGIT mod was blacklisted by mistake!\n\n", Encoding.UTF8);
                    return;
                }

                int restored = 0;
                foreach (string rawLine in File.ReadAllLines(LearnedSignaturesPath, Encoding.UTF8))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;

                    int hash = line.IndexOf('#');
                    string head = (hash > 0 ? line.Substring(0, hash) : line).Trim();
                    string label = hash > 0 ? line.Substring(hash + 1).Trim() : "restored from file";

                    if (!byte.TryParse(head, out byte savedId) || IsProtectedId(savedId) || LegitimateModSignatures.ContainsKey(savedId)) continue;

                    LearnedCheatCallIds[savedId] = label;
                    restored++;
                }
                System.Console.WriteLine($"[FAC CORE]: Restored {restored} auto-learned cheat channel(s) from disk.");
            }
            catch { }
        }

        private static bool TryGetLearned(byte callId, out string label)
        {
            lock (LearnedCheatCallIds)
            {
                if (LearnedCheatCallIds.TryGetValue(callId, out string? found) && found != null) { label = found; return true; }
            }
            label = string.Empty;
            return false;
        }

        // ------------------------------------------------ the radar (host only)
        [HarmonyPostfix]
        public static void Postfix(global::PlayerControl __instance, [HarmonyArgument(0)] byte callId)
        {
            Observe(__instance, callId, allowPunish: true, source: "HandleRpc");
        }

        /// <summary>
        /// FACGameDataGuard.InspectRpc calls this for every RPC of an incoming batch BEFORE any shield may drop the batch. Recognition only (the mod / cheat
        /// menu is recorded and announced); the kick stays with the HandleRpc postfix. Never throws.
        /// </summary>
        internal static void ObserveFromGameData(global::PlayerControl? player, byte callId)
        {
            Observe(player, callId, allowPunish: false, source: "GameData guard");
        }

        private static void Observe(global::PlayerControl? player, byte callId, bool allowPunish, string source)
        {
            if (player == null || player.AmOwner || !GameState.IsHost) return;

            // vanilla ids (see ProtectedCeiling) are never classified, alerted on or learned
            if (IsProtectedId(callId)) return;

            try
            {
                byte slot = player.PlayerId;
                EnsureOwner(player);

                // ---- 0) HostUtility handshake isolation:
                // HostUtility sends RPC 100 on join, then uses 101 (SyncSettings), 102 (KickPlayer), and 104 (PromotePlayer),
                // which collide with SickoMenu (101) and EHR VersionCheck (102). Once 100 is seen for this connection,
                // keep the player locked as HostUtility and never falsely flag 101/102/104 as SickoMenu or EHR.
                if (callId == 100)
                {
                    RecordLegitMod(player, slot, "HostUtility", "Handshake", callId);
                    return;
                }

                if (IsHostUtilityUser(slot) && (callId == 101 || callId == 102 || callId == 104))
                {
                    return;
                }

                // ---- 1) legit mod channel (BetterAmongUs 151 / 152, EHR, CrewLink ...): note the mod once, never punish, never learn
                if (LegitimateModSignatures.TryGetValue(callId, out (string Mod, string Channel) legit))
                {
                    RecordLegitMod(player, slot, legit.Mod, legit.Channel, callId);
                    return;
                }


                string menuName;
                bool isMaliciousThreat;
                bool knownCheat = false;

                if (PopularCheatSignatures.TryGetValue(callId, out string? cheatMenu) && cheatMenu != null)
                {
                    menuName = cheatMenu;
                    isMaliciousThreat = true;
                    knownCheat = true;
                    RecordHackerMenu(slot, menuName);
                }
                else if (TryGetLearned(callId, out string learnedLabel))
                {
                    // learned ids raise an alert; they only kick when AutoBanLearnedSignatures is on
                    menuName = "Auto-Learned: " + learnedLabel;
                    isMaliciousThreat = ExpertManagerPlugin.AutoBanLearnedSignatures;
                    RecordHackerMenu(slot, menuName);
                }
                else
                {
                    // unknown channel are remembered for the self-learning part (see MineAndBlacklistThreatSignature)
                    menuName = "Unclassified Custom Channel Signature";
                    isMaliciousThreat = false;
                    NoteCustomCall(slot, callId);
                }

                // ---- alert FIRST (once per player + channel every 5 s): the host must see WHICH menu it was before the kick removes the player
                AnnounceDetection(player, slot, callId, menuName, knownCheat, source);

                // ---- automated connection drop for blacklisted signatures (host only, never in PassiveMode: PunishPlayer would not act there either)
                if (isMaliciousThreat && allowPunish && !ExpertManagerPlugin.PassiveMode && ExpertManagerPlugin.InstaBanPopularCheats)
                {
                    var clientData = FACPlayerLookup.FindClient(player);
                    if (clientData != null)
                    {
                        System.Console.WriteLine($"[FAC BAN]: Instantly dropped cheater client connection using blacklisted signature CallID: {callId} ({menuName}).");
                        ExpertManagerPlugin.PunishPlayer(clientData, $"FAC RPC Radar: Custom Channel Signature Blacklisted ({menuName} Index {callId})", 1);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC RADAR ERROR]: " + ex.Message);
            }
        }

        // A known cheat menu goes through the notifications hub (alarm + HUD line + offender record, exactly like every other detection of the mod).
        // Learned / unclassified channels only get the plain local line: they may belong to a legit mod, so no alarm.
        private static void AnnounceDetection(global::PlayerControl player, byte slot, byte callId, string menuName, bool knownCheat, string source)
        {
            int noticeKey = (slot << 8) | callId;
            float now = Time.time;
            if (lastNoticeTimes.TryGetValue(noticeKey, out float lastNotice) && now - lastNotice < 5f) return;
            lastNoticeTimes[noticeKey] = now;

            string playerName = player.Data?.PlayerName ?? "Unknown";
            string securityAlertNotice = $"Player {playerName} (ID {slot}) transmitting on custom CallID {callId}: [{menuName}].";

            System.Console.WriteLine($"[FAC RADAR]: {securityAlertNotice} (seen by {source})");
            ExpertManagerPlugin.AppendRuntimeLog($"[RPC RADAR ALARM] {securityAlertNotice}");

            if (knownCheat && FACNotificationsManager.NotifyCheat(player, $"cheat menu {menuName} (RPC channel {callId})", forceban: false)) return;

            ExpertManagerPlugin.SendLocalCommandFeedback($"<color=#FF5500><b>[FAC RPC DETECT]:</b> {securityAlertNotice}</color>");
        }

        // ------------------------------- bookkeeping
        private static void RecordLegitMod(global::PlayerControl player, byte slot, string mod, string channel, byte callId)
        {
            bool first;
            lock (ActiveDetectedMods)
            {
                first = !ActiveDetectedMods.TryGetValue(slot, out string? previous) || previous != mod;
                ActiveDetectedMods[slot] = mod;
            }

            if (!first) return;
            string name = player.Data != null ? (player.Data.PlayerName ?? "?") : player.name;
             string friendCode = player.Data != null ? (player.Data.FriendCode ?? "") : "";
            string note = $"{mod} user detected (channel {callId} = {channel}): {name} {friendCode}";
            System.Console.WriteLine("[FAC MOD]: " + note);
            ExpertManagerPlugin.AppendRuntimeLog("[ModDetected] " + note);
            ExpertManagerPlugin.SendLocalCommandFeedback($"<color=#FF5500><b>[FAC RPC DETECT]:</b> {note}</color>");
        }

        // a named menu always replaces the "CallID_n" placeholder of an unidentified one
        private static void RecordHackerMenu(byte slot, string menuName)
        {
            lock (ActiveDetectedHackerMenus)
            {
                if (!ActiveDetectedHackerMenus.TryGetValue(slot, out string? existing) || existing == null || existing.StartsWith("CallID_", StringComparison.Ordinal))
                    ActiveDetectedHackerMenus[slot] = menuName;
            }
        }

        private static void NoteCustomCall(byte slot, byte callId)
        {
            lock (PlayerCustomCalls)
            {
                if (!PlayerCustomCalls.TryGetValue(slot, out HashSet<byte>? used))
                {
                    used = new HashSet<byte>();
                    PlayerCustomCalls[slot] = used;
                }
                used.Add(callId);
            }

            lock (ActiveDetectedHackerMenus)
            {
                if (!ActiveDetectedHackerMenus.ContainsKey(slot)) ActiveDetectedHackerMenus[slot] = $"CallID_{callId}";
            }
        }

        // ------------------------------------------------------------------ self-learning
        private static readonly string[] NonExploitReasonMarkers =
        {
            "word", "username", "friend code", "level", "eac list", "identification profile", "chat message", "game mode"
        };

        // A kick for a chat word, a name, a level ... says nothing about the RPC channels the player happened to use
        private static bool IsNonExploitReason(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return false;
            string lower = reason.ToLowerInvariant();
            foreach (string marker in NonExploitReasonMarkers)
            {
                if (lower.Contains(marker)) return true;
            }
            return false;
        }

        private static string GetOffenderKey(byte playerSlot)
        {
            try
            {
                var info = GameData.Instance != null ? GameData.Instance.GetPlayerById(playerSlot) : null;
                return (info?.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
            }
            catch { return string.Empty; }
        }

        private static global::PlayerControl? FindPlayer(byte slot)
        {
            try { return PlayerControl.AllPlayerControls.ToArray().FirstOrDefault(p => p != null && p.PlayerId == slot); }
            catch { return null; }
        }

        // A guess, not a proof: the name / friend code / object name of the offender checked against the known menu markers
        private static string GuessMenuName(global::PlayerControl? player)
        {
            try
            {
                if (player == null || player.Data == null) return "unidentified menu";

                string haystack = ((player.Data.PlayerName ?? string.Empty) + " " + (player.Data.FriendCode ?? string.Empty) + " " + (player.name ?? string.Empty)).ToLowerInvariant();
                string marker = TheFACVisualRadar.DetectKnownModPresence(haystack);
                return marker.Length > 0 ? marker : "unidentified menu";
            }
            catch { return "unidentified menu"; }
        }

        /// <summary>
        /// Called by ExpertManagerPlugin.PunishPlayer (the single executor) BEFORE the kick / ban, with the player SLOT and the reason of the punishment.
        /// Prints every unknown channel the offender used (console + SecretMatchLogs.txt) and teaches the radar once enough different accounts agree.
        /// The second parameter is the punishment reason (the parameter name is kept for existing callers).
        /// </summary>
        public static void MineAndBlacklistThreatSignature(byte offenderPlayerId, string knownCheatMenuName = "Unknown Exploit Layer")
        {
            try
            {
                string reason = knownCheatMenuName ?? string.Empty;
                if (IsNonExploitReason(reason)) return;

                var channels = new HashSet<byte>();
                lock (PlayerCustomCalls)
                {
                    if (PlayerCustomCalls.TryGetValue(offenderPlayerId, out HashSet<byte>? used)) channels.UnionWith(used);
                }

                // re-enforce the exclusions here too: vanilla ids, legit mods and the already known menus are never "learned"
                channels.RemoveWhere(id => IsProtectedId(id) || LegitimateModSignatures.ContainsKey(id) || PopularCheatSignatures.ContainsKey(id));
                if (channels.Count == 0) return;

                string menu = GuessMenuName(FindPlayer(offenderPlayerId));
                string channelList = string.Join(", ", channels.OrderBy(id => id));
                string label = $"{menu} (punished for: {reason})".Replace('\r', ' ').Replace('\n', ' ');

                string sighting = $"punished player (slot {offenderPlayerId}) used unknown custom RPC channel(s) {channelList}; menu guess: {menu}; reason: {reason}";
                System.Console.WriteLine("[FAC LEARN]: " + sighting);
                ExpertManagerPlugin.AppendRuntimeLog("[LearnSighting] " + sighting);

                string offenderKey = GetOffenderKey(offenderPlayerId);
                if (offenderKey.Length == 0)
                {
                    System.Console.WriteLine("[FAC LEARN]: no friend code (guest), so the sighting can't be corroborated; it stays in the log only.");
                    return;
                }

                foreach (byte id in channels) CommitCandidate(id, offenderKey, label);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Miner Error]: Extraction loop failed: {ex.Message}");
            }
        }

        private static void CommitCandidate(byte callId, string offenderKey, string label)
        {
            int required = Math.Max(1, OffendersRequiredToLearn);
            int accounts;

            lock (LearnCandidates)
            {
                if (!LearnCandidates.TryGetValue(callId, out HashSet<string>? offenders))
                {
                    offenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    LearnCandidates[callId] = offenders;
                }
                offenders.Add(offenderKey);
                accounts = offenders.Count;
            }

            if (accounts < required)
            {
                System.Console.WriteLine($"[FAC LEARN]: channel {callId} seen from {accounts}/{required} punished account(s); not blacklisted yet.");
                return;
            }

            lock (LearnedCheatCallIds)
            {
                if (LearnedCheatCallIds.ContainsKey(callId)) return;
                LearnedCheatCallIds[callId] = label;
            }

            try
            {
                if (!string.IsNullOrEmpty(LearnedSignaturesPath))
                {
                    File.AppendAllText(LearnedSignaturesPath, $"{callId} # {label} | learned {DateTime.UtcNow:yyyy-MM-dd} | accounts: {accounts}" + Environment.NewLine, Encoding.UTF8);
                }
                System.Console.WriteLine($"[FAC CORE]: SUCCESS! Learned new threat signature CallID [{callId}] = {label}. It raises an alert from now on (and kicks when AutoBanLearnedSignatures is on).");
                ExpertManagerPlugin.AppendRuntimeLog($"[LearnedSignature] CallID {callId} = {label} (accounts: {accounts})");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Miner Error]: could not write FAC_LearnedSignatures.txt: {ex.Message}");
            }
        }
    }
             // BetterAmongUs / Final Suspect piggyback on RpcCalls.CancelPet
    [HarmonyPatch(typeof(global::PlayerPhysics), nameof(global::PlayerPhysics.HandleRpc))]
    internal static class FACPlayerPhysicsPetHandshakePatch
    {
        [HarmonyPrefix]
        public static bool Prefix(
            global::PlayerPhysics __instance,
            [HarmonyArgument(0)] byte callId,
            [HarmonyArgument(1)] MessageReader reader)
        {
            if (callId != (byte)RpcCalls.Pet && callId != (byte)RpcCalls.CancelPet)
                return true;

            try
            {
                var player = __instance != null ? __instance.myPlayer : null;

                // Only CancelPet (50) carries BAU / Final Suspect handshakes; never classify Pet (49) as BAU
                if (callId == (byte)RpcCalls.CancelPet && player != null && reader != null && reader.BytesRemaining > 0)
                {
                    int savedPos = reader.Position;
                    string firstStr = "";
                    string secondStr = "";
                    string thirdStr = "";

                    try
                    {
                        firstStr = reader.ReadString();
                        if (reader.BytesRemaining > 0) secondStr = reader.ReadString();
                        if (reader.BytesRemaining > 0) thirdStr = reader.ReadString();
                    }
                    catch { }
                    finally
                    {
                        reader.Position = savedPos;
                    }

                    // Final Suspect writes: Version ("1.x.x"), "Commit(Branch)", ForkId ("FinalSuspect")
                    if (!string.IsNullOrEmpty(firstStr) &&
                        Version.TryParse(firstStr, out _) &&
                        secondStr.Contains("(") &&
                        secondStr.Contains(")"))
                    {
                        string modName = !string.IsNullOrWhiteSpace(thirdStr) ? thirdStr : "FinalSuspect";
                        TheFACRpcRadar.RecordPetHandshakeMod(player, callId, modName, $"VersionCheck[{firstStr} {secondStr}]");
                    }
                    else if (!string.IsNullOrEmpty(firstStr))
                    {
                        // BetterAmongUs writes: BAU_CUSTOM_RPC_FLAG string + CustomRPC byte + DH key
                        TheFACRpcRadar.RecordPetHandshakeMod(player, callId, "BetterAmongUs", $"BAU[{firstStr}]");
                    }
                }

                // Prevent vanilla PlayerPhysics.CancelPet() NullReferenceException when no pet is equipped
                if (player == null || player.GetPet() == null)
                    return false;
            }
            catch { }

            return true;
        }
    }
}