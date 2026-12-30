using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Hazel;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod.AntiCheat
{
    // NOTE: this class lives in AmongUsPCMod.AntiCheat. ExpertManagerPlugin.cs(1020) refers to it as
    // AmongUsPCMod.FACStateValidationCore (CS0234). Either add `using AmongUsPCMod.AntiCheat;` there and
    // call it unqualified, or write AmongUsPCMod.AntiCheat.FACStateValidationCore.
    internal static class FACStateValidationCore
    {
      
      
        private static readonly Dictionary<int, float> lastRadarKick = new Dictionary<int, float>();

        internal static bool IsShieldActive =>
            PlayerControl.LocalPlayer != null &&
            PlayerControl.LocalPlayer.Data != null &&
            !PlayerControl.LocalPlayer.Data.IsIncomplete;

        // ---- state of the radar ------------------------------------------------------------------------------------------
        private const float DataSyncGraceSeconds = 6f;   // a joiner's name / friend code arrive a moment after the connection
        private static readonly Dictionary<int, float> firstSeenAt = new Dictionary<int, float>();

        private static readonly HashSet<string> denyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static DateTime denyNamesStamp = DateTime.MinValue;

        // Real friend codes look like "tidyowl#1234". Only a code that is PRESENT but malformed is suspicious: guests have no code at all.
        private static readonly Regex ValidFriendCode = new Regex(@"^[a-z0-9]{1,24}#[0-9]{1,8}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // friend code -> its 6-character community token (the radar runs every second: no SHA-256 per player per second)
        private static readonly Dictionary<string, string> friendCodeTokens = new Dictionary<string, string>();

        private static string FriendCodeToken(string friendCode)
        {
            if (!friendCodeTokens.TryGetValue(friendCode, out string token) || token == null)
            {
                token = FACMainMenuFriendsOverlay.Compute6DigitCryptographicToken(friendCode);
                if (friendCodeTokens.Count > 64) friendCodeTokens.Clear();
                friendCodeTokens[friendCode] = token;
            }
            return token;
        }

        // a name that shows nothing: empty, spaces, or only control / zero-width characters once the rich-text tags are gone
        private static bool IsBlankName(string name)
        {
            string visible = (name ?? string.Empty).RemoveHtmlTags();
            foreach (char c in visible)
            {
                if (!char.IsWhiteSpace(c) && !FACChatAntiCheat.IsCharacterIllegal(c)) return false;
            }
            return true;
        }

        // Platforms.Unknown is never sent by a real client. (Platform 112 = the Starlight client, a real value, so it never lands here.)
        private static bool HasUnknownPlatform(ClientData client)
        {
            try
            {
                var data = client.PlatformData;
                return data != null && data.Platform == Platforms.Unknown;
            }
            catch { return false; }
        }

        /// <summary>Re-reads DenyName.txt only when the file changed (one entry per line, "#" starts a comment).</summary>
        private static void RefreshDenyNames()
        {
            try
            {
                string path = ExpertManagerPlugin.denyNamePath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    denyNames.Clear();
                    return;
                }

                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (stamp == denyNamesStamp) return;
                denyNamesStamp = stamp;

                denyNames.Clear();
                foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string entry = rawLine.Trim();
                    if (entry.Length == 0 || entry.StartsWith("#", StringComparison.Ordinal)) continue;
                    denyNames.Add(entry);
                }
                System.Console.WriteLine($"[THE FAC RADAR]: DenyName.txt loaded ({denyNames.Count} entries).");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[THE FAC RADAR]: could not read DenyName.txt: " + ex.Message);
            }
        }

        /// <summary>Punishes through the single executor, but at most once per 5 s per connection (the radar runs every second).</summary>
        private static void PunishOnce(PlayerControl player, ClientData client, string reason, int category, float now)
        {
            if (lastRadarKick.TryGetValue(player.OwnerId, out float previous) && now - previous < 5f) return;
            lastRadarKick[player.OwnerId] = now;

            System.Console.WriteLine($"[THE FAC RADAR]: {reason} - {FACNotificationsManager.DescribeOffender(player)}");
            ExpertManagerPlugin.PunishPlayer(client, reason, category);
        }

        /// <summary>
        /// LIVE RADAR: runs once a second on the host (FACPluginTick -> ExpertManagerPlugin.Update).
        /// Everything that needs the player's NAME / FRIEND CODE lives here and not in a join hook, because when OnPlayerJoined fires the
        /// character (and with it the name and friend code) does not exist yet. That is why the DenyName list and the global EAC list never
        /// caught anyone at join time.
        /// </summary>
        internal static void RunActiveLobbyRadar()
        {
            if (!AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
            if (ExpertManagerPlugin.PassiveMode) return;
             FACStateValidationCore.IsModdedCompatibilityActive();
            try
            {
                RefreshDenyNames();

                // Anti-Hijack patch: finds two connections that claim one friend code BEFORE any immune skip below, so a borrowed friend code
                // can't keep an admin's immunity (see TheFACAntiHijack.cs; ExpertManagerPlugin.IsProtectedFromPunishment asks it)
                AmongUsPCMod.FACAccountHijackShield.Scan();

                float now = Time.realtimeSinceStartup;
                var currentPlayers = PlayerControl.AllPlayerControls.ToArray();
                var present = new HashSet<int>();

                foreach (var player in currentPlayers)
                {
                    if (player == null || player.Data == null || player.AmOwner) continue;

                    present.Add(player.OwnerId);
                    if (!firstSeenAt.ContainsKey(player.OwnerId)) firstSeenAt[player.OwnerId] = now;

                    string fCode = (player.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                    // FIX: real PUID instead of OwnerId.ToString() (the per-session client id)
                    string puid = FACPlayerLookup.GetPuid(player);

                    // staff / global operators on the immune list are never removed by any radar rule
                    if (ExpertManagerPlugin.IsProtectedFromPunishment(fCode, puid)) continue;

                    // ---- 1) local ban list (BanPlayers.txt) ----
                    // by friend code, or by PUID: the list stores a PUID TOKEN (third field of a line, see FACIdentityRegistry), never the raw id, so the joiner's PUID is turned
                    // into its token and compared with those. That is what catches a banned account that changed its name / friend code (or a menu that randomises it).
                    // (The raw-id check stays for the session-only block of a guest, see FACEmergencyLeaverGuard.)
                    bool listedByCode = fCode.Length > 0 && ExpertManagerPlugin.bannedPuidsAndCodes.Contains(fCode);
                    bool listedByPuid = !listedByCode && puid.Length > 0
                        && (ExpertManagerPlugin.bannedPuidsAndCodes.Contains(puid) || ExpertManagerPlugin.IsPuidTokenBanned(puid));
                    if (listedByCode || listedByPuid)
                    {
                        // the scan runs every second: don't re-kick the same connection while it is still disconnecting
                        if (lastRadarKick.TryGetValue(player.OwnerId, out float previousKick) && now - previousKick < 5f) continue;
                        lastRadarKick[player.OwnerId] = now;

                        string matchedBy = listedByCode ? "friend code" : "PUID token";
                        System.Console.WriteLine($"[THE FAC RADAR]: Instantly dropping blacklist match ({matchedBy}): {player.Data.PlayerName}");
                        ExpertManagerPlugin.AppendRuntimeLog($"[BanListMatch] by {matchedBy}: {FACNotificationsManager.DescribeOffender(player)}");

                        // a banned friend code seen with its PUID: put the token next to it (lines from older builds have none / a useless one)
                        if (listedByCode) ExpertManagerPlugin.EnsureBanTokenOnDisk(fCode, puid);

                        // KickPlayer takes a CLIENT id, not the 0..15 player slot
                        AmongUsClient.Instance.KickPlayer(player.OwnerId, true);
                        continue;
                    }

                    var client = FACPlayerLookup.FindClient(player);
                    if (client == null) continue;

                    // ---- 2) global EAC list (EAC.txt): has its own once-per-connection guard and punishes through PunishPlayer ----
                    EACAntiCheatPatch.EnforceForClient(client);

                    // the checks below read the name / friend code, so wait until they had time to arrive
                    if (now - firstSeenAt[player.OwnerId] < DataSyncGraceSeconds) continue;

                    // ---- 3) DenyName.txt (exact name, rich-text tags ignored, case-insensitive) ----
                    if (denyNames.Count > 0 && ExpertManagerPlugin.KickInvalidNames)
                    {
                        string cleanName = (player.Data.PlayerName ?? string.Empty).RemoveHtmlTags().Trim();
                        if (cleanName.Length > 0 && denyNames.Contains(cleanName))
                        {
                            PunishOnce(player, client, "Banned/Prohibited Username Profile Signature", 1, now);
                            continue;
                        }
                    }

                    // ---- 4) malformed friend code (cheat menus randomise them). Guests (no code) ----
                    if (ExpertManagerPlugin.KickInvalidFriendCodes && fCode.Length > 0  && !ValidFriendCode.IsMatch(fCode))
                    {
                        PunishOnce(player, client, "Invalid friend code format (randomised / spoofed account data)", 1, now);
                        continue;
                    }

                    // ---- 5) community block list (FAC_EncryptedThreats.txt) by FRIEND CODE.
                    //         GlobalBanBridge looks at the join packet, where the friend code does not exist yet (only the PUID token can match there),
                    //         so a blocked friend code was never caught. Kick only: the token is 24 bits, a collision must never cost anybody a ban. ----
                    if (fCode.Length > 0 && FACMainMenuFriendsOverlay.IsCryptographicTokenGloballyBlacklisted(FriendCodeToken(fCode)))
                    {
                        PunishOnce(player, client, "FAC Security: your identification profile matches an active global block.", 1, now);
                        continue;
                    }

                    // ---- 6) invisible / blank names (cfg KickInvisibleNames + BlockInvisibleNames, both were declared and never used) ----
                    if (ExpertManagerPlugin.BlockInvisibleNames && !player.Data.IsIncomplete && IsBlankName(player.Data.PlayerName))
                    {
                        PunishOnce(player, client, "Invisible / blank player name", 1, now);
                        continue;
                    }

                    // ---- 7) unknown platform token (cfg EnablePlatformSpoofCheck). The PlatformSpecificData.Deserialize hook runs before the client is in
                    //         allClients, so it could never find the client it belongs to; here the data is complete. Kick only. ----
                    if (ExpertManagerPlugin.EnablePlatformSpoofCheck && HasUnknownPlatform(client))
                    {
                        PunishOnce(player, client, "Unknown platform token (possible platform spoof)", 1, now);
                        continue;
                    }
                }

                // forget connections that are gone
                if (firstSeenAt.Count > present.Count)
                {
                    foreach (int gone in firstSeenAt.Keys.Where(id => !present.Contains(id)).ToList()) firstSeenAt.Remove(gone);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[THE FAC RADAR ERROR]: {ex.Message}");
            }
        }
/*
        /// <summary>
        /// CENTRAL RPC VALIDATOR & ANTI-HOST SPOOF matrix (Integrates into RpcInterceptor Patch)
        /// </summary>
        internal static bool ValidateIncomingRpcState(PlayerControl player, byte callId, MessageReader oldReader)
        {
            try
            {
                if (player == null || player.Data == null || !IsShieldActive) return true;
                if (!ExpertManagerPlugin.EnableStrictRpcValidation) return true;

                if (player.AmOwner && AmongUsClient.Instance.AmHost) return true;

                string pName = player.Data.PlayerName ?? "Unknown";
                string friendCode = (player.Data.FriendCode ?? "").Trim().ToLowerInvariant();
                string puid = FACPlayerLookup.GetPuid(player);

                // FIX: was `c.Id == player.PlayerId` (client id vs player slot). On official servers that
                // almost never matched, so this returned true here and the whole validator was a no-op.
                var clientData = FACPlayerLookup.FindClient(player);
                if (clientData == null) return true;

                // Admin check
                bool isVerifiedAdmin = false;
                lock (ExpertManagerPlugin.immuneLock)
                {
                    if (ExpertManagerPlugin.ImmunePlayersList != null &&
                        (ExpertManagerPlugin.ImmunePlayersList.Contains(friendCode) ||
                         (puid.Length > 0 && ExpertManagerPlugin.ImmunePlayersList.Contains(puid))))
                    {
                        isVerifiedAdmin = true;
                    }
                }

                // Anti-Host Spoof Shielding
                if (AmongUsClient.Instance.AmHost)
                {
                    if (clientData.Id != AmongUsClient.Instance.HostId)
                    {
                        if (callId == (byte)RpcCalls.SetTasks || !IsRpcIdTrusted(callId))
                        {
                            System.Console.WriteLine($"[THE FAC ANTI-SPOOF]: BLOCK! Threat '{pName}' attempted raw network spoofing on ID {callId}.");
                            ExpertManagerPlugin.PunishPlayer(clientData, $"Network Host-Spoof Exploit Attempt (RPC: {callId})", 1);
                            return false;
                        }
                    }
                }

                if (!IsRpcIdTrusted(callId) && !isVerifiedAdmin)
                {
                    System.Console.WriteLine($"[THE FAC STATE]: Unregistered RPC {callId} from {pName}. Nuking.");
                    ExpertManagerPlugin.PunishPlayer(clientData, $"Unregistered RPC ID {callId}", 1);
                    return false;
                }

                if (isVerifiedAdmin) return true; // Admins bypass lower restrictions

                // Client privilege checks
                if (callId is (byte)RpcCalls.SetTasks or (byte)RpcCalls.ExtendLobbyTimer or (byte)RpcCalls.CloseMeeting)
                {
                    System.Console.WriteLine($"[THE FAC STATE]: Malicious Host Privilege Injection by {pName} (RPC: {callId})");
                    ExpertManagerPlugin.PunishPlayer(clientData, $"Illegal Host Privilege Injection ({callId})", 1);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[THE FAC STATE ERROR]: Exception bypassed in validation tree: " + ex.Message);
                return true;
            }
        }
*/
        // Built once instead of enumerating the enums on every incoming RPC.
        // IMPORTANT: RpcCalls comes from your interop assembly. If that assembly is older than game v19.0.0,
        // the Influencer's new RPC id is missing here and legitimate players get "Unregistered RPC ... Nuking".
        private static readonly HashSet<byte> TrustedRpcIds = BuildTrustedRpcIds();

        private static HashSet<byte> BuildTrustedRpcIds()
        {
            var set = new HashSet<byte>();
            foreach (RpcCalls rpc in Enum.GetValues(typeof(RpcCalls))) set.Add((byte)rpc);
            //foreach (CustomRPC rpc in Enum.GetValues(typeof(CustomRPC))) set.Add((byte)rpc);
            return set;
        }

     private static int notifiedModdedLobbyId = -1;

    internal static bool IsModdedCompatibilityActive()
{
    FACCustomRoles.Ensure();

    // 1. Our own mod enabled Modded Protocol: doesn't relax the RPC validators silently 
    if (FACCustomRoles.EnableModdedProtocol != null && FACCustomRoles.EnableModdedProtocol.Value)
    {
        return false;
    }

    // 2. Joined someone else's modded lobby/server while our own setting was OFF: relax validators + notify user once
    bool isModdedEnv = !AmongUsPCMod.GameState.IsVanillaServer || AmongUsPCMod.GameState.IsModdedProtocol;
    if (!isModdedEnv) return false;

    int currentGameId = AmongUsClient.Instance != null ? AmongUsClient.Instance.GameId : 0;
    if (currentGameId != 0 && notifiedModdedLobbyId != currentGameId)
    {
        notifiedModdedLobbyId = currentGameId;
        ExpertManagerPlugin.SendLocalCommandFeedback(
            "<color=#00FFFF>[FAC Compatibility]: Modded lobby/protocol detected. RPC validators have been relaxed so you can play in peace.</color>");
             SoundManager.Instance.PlaySound(HudManager.Instance.TaskCompleteSound, false, 1.7f);
    }

    return true;
}

        private static bool IsRpcIdTrusted(byte rpcId)
	{
    if (TrustedRpcIds.Contains(rpcId)) return true;
    if (IsModdedCompatibilityActive() && rpcId >= 67) return true;
    return false;
	}
   }
}
