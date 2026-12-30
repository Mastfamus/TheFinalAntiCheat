#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC Admin Engine
    // ============================================================================
    public static class FACAdminProxyEngine
    {
        [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
        [HarmonyPrefix]
        public static bool OnHostReceiveChat(global::ChatController __instance, [HarmonyArgument(0)] PlayerControl sender, [HarmonyArgument(1)] string chatText)
        {
            if (sender == null || string.IsNullOrWhiteSpace(chatText) || !IsSupportedAdminCommand(chatText)) return true;

            if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost && !sender.AmOwner)
            {
                return CheckAndExecuteAdminProxyCommand(sender, chatText);
            }

            return false;
        }

        // What a VIP may run: announcements only. Never kick / ban / unban / start / startnow / cancel / end / fix / id.
        private static readonly HashSet<string> VipAllowedCommands = new HashSet<string>
        {
            "/commands", "/gg", "/sum", "/rules1", "/rules2", "/allrules1", "/allrules2", "/id"
        };

        /// <summary>The canned rule texts (single source: the host's own /rules1 ... in Commands.cs uses the same wording). Null = not a rules command.</summary>
        internal static string? RulesText(string command)
        {
            switch (command)
            {
                case "/allrules1": return "All-time rules Pt.1: 1-No trolling/toxicity. 2-No harmful words towards other players. 3-No inappropriate msgs.";
                case "/allrules2": return "All-time rules Pt.2: 4-Leave if you won't follow the rules. 5-Report any violations to Host!";
                case "/rules1": return "In-game rules Pt.1: 1-No CAMS. 2-No camping vitals, admin, nor lights. 3-No teaming/following/grouping.";
                case "/rules2": return "In-game rules Pt.2: 4-Provide proof before susing/accusing. Good luck and have fun everyone! :D";
                default: return null;
            }
        }

        /// <summary>True when the player is on the VIP list (VipPlayers.txt: friend code or PUID).</summary>
        internal static bool IsVip(PlayerControl player)
        {
            if (player?.Data == null) return false;
             FACAdminTagsMatrix.EnsureStaffListsLoaded();
            string friendCode = (player.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
            string productUserId = GetProductUserId(player);
            if (FACAccountHijackShield.IsIdentityRevoked(friendCode, productUserId)) return false; // a borrowed friend code is no VIP
            lock (ExpertManagerPlugin.vipLock)
            {
                var list = ExpertManagerPlugin.VipPlayersList;
                if (list == null) return false;
                return (friendCode.Length > 0 && list.Contains(friendCode)) || (productUserId.Length > 0 && list.Contains(productUserId));
            }
        }
         private static string GetCommandPrefix()
       {
    string p = FACConfigsP2.CustomCommandPrefix != null ? FACConfigsP2.CustomCommandPrefix.Value : "/";
    return string.IsNullOrWhiteSpace(p) ? "/" : p.Trim();
       }

       private static string NormalizeToSlash(string text)
     {
    string trimmed = (text ?? string.Empty).Trim();
    string prefix = GetCommandPrefix();
    if (prefix != "/" && trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
    {
        return "/" + trimmed.Substring(prefix.Length);
    }
    return trimmed;
}
 
        internal static bool IsSupportedAdminCommand(string text)
        {
             string normalized = NormalizeToSlash(text);
             string[] parts = normalized.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0) return false;

            switch (parts[0].ToLowerInvariant())
            {
                case "/commands":
                case "/id":
                case "/ids":
                case "/start":
                case "/startnow":
                case "/end":
                case "/endgame":
                case "/kick":
                case "/ban":
                case "/unban":
                case "/fix":
                case "/cancel":
                case "/gg":
                case "/sum":
                case "/rules1":
                case "/rules2":
                case "/allrules1":
                case "/allrules2":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool TrySendAdminCommandToHost(PlayerControl sender, string command, out string failureReason)
        {
            failureReason = "Could not resolve the host connection.";
            if (sender == null || AmongUsClient.Instance == null || !IsSupportedAdminCommand(command)) return false;

            if (!TryGetHostClientId(AmongUsClient.Instance, out int hostClientId)) return false;
            if (hostClientId == AmongUsClient.Instance.ClientId)
            {
                failureReason = "This client is already the host.";
                return false;
            }

            try
            {
                var writer = AmongUsClient.Instance.StartRpcImmediately(
                    sender.NetId,
                    (byte)global::RpcCalls.SendChat,
                    Hazel.SendOption.Reliable,
                    hostClientId);
                writer.Write(command);
                AmongUsClient.Instance.FinishRpcImmediately(writer);
                failureReason = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                failureReason = "Host-directed game chat failed: " + ex.Message;
                return false;
            }
        }

        private static bool TryGetHostClientId(AmongUsClient client, out int hostClientId)
        {
            hostClientId = -1;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            foreach (string memberName in new[] { "HostId", "HostClientId", "hostId", "hostClientId" })
            {
                try
                {
                    object? value = client.GetType().GetProperty(memberName, flags)?.GetValue(client, null)
                        ?? client.GetType().GetField(memberName, flags)?.GetValue(client);
                    if (TryConvertClientId(value, out hostClientId)) return true;
                }
                catch { }
            }

            try
            {
                if (client.allClients != null)
                {
                    foreach (var candidate in client.allClients)
                    {
                        if (candidate == null) continue;

                        foreach (string hostFlagName in new[] { "IsHost", "Host", "isHost", "host", "AmHost" })
                        {
                            object? hostFlag = candidate.GetType().GetProperty(hostFlagName, flags)?.GetValue(candidate, null)
                                ?? candidate.GetType().GetField(hostFlagName, flags)?.GetValue(candidate);
                            if (hostFlag is bool isHost && isHost)
                            {
                                hostClientId = candidate.Id;
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool TryConvertClientId(object? value, out int clientId)
        {
            clientId = -1;
            if (value == null) return false;

            try
            {
                object? nestedId = value.GetType().GetProperty("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(value, null)
                    ?? value.GetType().GetField("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(value);
                clientId = Convert.ToInt32(nestedId ?? value);
                return clientId >= 0;
            }
            catch
            {
                return false;
            }
        }

        // ============================================================================
        //  ADMIN RANK HIERARCHY 
        // ============================================================================
        internal static bool CheckAndExecuteAdminProxyCommand(PlayerControl sender, string chatText)
        {
            if (sender == null || sender.Data == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return true;

            string rawText = NormalizeToSlash(chatText);
            string[] args = rawText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (args.Length == 0) return true;
            string lowerCmd = rawText.ToLowerInvariant();
            string baseCmd = args[0].ToLowerInvariant();

            // Two tiers: admins (ImmunePlayers.txt) may use everything, VIPs (VipPlayers.txt) only the harmless announcement commands.
            bool isAdmin = IsVerifiedAdmin(sender);
            bool isVip = !isAdmin && IsVip(sender);

            if (!isAdmin && !(isVip && VipAllowedCommands.Contains(baseCmd)))
            {
                // Say WHO was refused and why, so a wrong / missing ImmunePlayers.txt entry is easy to spot (the friend code is what the file needs)
                string offenderCode = (sender.Data.FriendCode ?? string.Empty).Trim();
                string why = isVip
                    ? "VIPs may only use: " + string.Join(" ", VipAllowedCommands.OrderBy(c => c))
                    : $"not on the admin list. To allow them put the friend code '{offenderCode}' on its own line in ImmunePlayers.txt";
                ExpertManagerPlugin.SendLocalCommandFeedback($"(FAC ADMIN): '{baseCmd}' from {sender.Data.PlayerName} refused: {why}.</color>");
                ExpertManagerPlugin.AppendRuntimeLog($"(AdminDenied) {baseCmd} {FACNotificationsManager.DescribeOffender(sender)} vip={isVip}");
                return false;
            }

            if (baseCmd == "/commands")
            {
                if (isAdmin)
                    ExpertManagerPlugin.SendSteamChatMessage("Admin cmds: /kick, /ban, /fix (id),/id, /start, /startnow, /end, /gg, /sum, /rules1, /rules2, /allrules1, /allrules2, /id, /poll, /mappoll), ");
                else
                    ExpertManagerPlugin.SendSteamChatMessage("VIP cmds: /gg, /sum, /rules1, /rules2, /allrules1, /allrules2, /id, /poll, /mappoll");
                return false;
            }
      // 63 189 192 
            if (baseCmd == "/start" || baseCmd == "/startnow")
            {
                if (ShipStatus.Instance != null) return false;

                // Same vanilla-only host logic as the host's own /start and /startnow (see TheFACGameStartManager.cs)
                if (baseCmd == "/startnow") FACGameStartHelper.StartNow();
                else FACGameStartHelper.BeginCountdown($"/start by admin {sender.Data.PlayerName}");
                return false;
            }
/*
            if (baseCmd == "/cancel")
            {
                FACGameStartHelper.CancelCountdown();
                return false;
            }
*/
            if (baseCmd == "/end" || baseCmd == "/endgame")
            {
                if (ShipStatus.Instance != null && GameManager.Instance != null)
                {
                    FACHostActions.EndMatch();
                }
                else
                {
                    ExpertManagerPlugin.SendSteamChatMessage("(ADMIN {sender.Data.PlayerName}): /end is only available during an active match.");
                }
                return false;
            }

            if (baseCmd == "/id" || baseCmd == "/ids")
{
    var batch = new List<string>();
    foreach (var p in PlayerControl.AllPlayerControls)
    {
        if (p == null) continue;
        string pName = p.Data != null ? p.Data.PlayerName : p.name;
        batch.Add($"{pName} -- {p.PlayerId}");

        // Keep at most 3 players per message so total digits never exceed 4-5 (avoids Innersloth's phone/IP digit filter)
        if (batch.Count == 3)
        {
            ExpertManagerPlugin.SendSteamChatMessage($"(Admin {sender.Data.PlayerName}) IDs: " + string.Join(", ", batch));
            batch.Clear();
        }
    }
    if (batch.Count > 0)
    {
        ExpertManagerPlugin.SendSteamChatMessage($"(Admin {sender.Data.PlayerName})IDs: " + string.Join(", ", batch));
    }
    return false;
}
if (baseCmd == "/kick" && args.Length > 1)
{
    string query = rawText.Substring(args[0].Length).Trim();
    var targetPlayer = FACPlayerLookup.ResolvePlayer(query, out string resolveError);
    if (targetPlayer == null || targetPlayer.Data == null)
    {
        ExpertManagerPlugin.SendSteamChatMessage($"(ADMIN {sender.Data.PlayerName}): {resolveError}");
        return false;
    }

    if (!FACAdminTagsMatrix.ValidateAdminAuthorityOverTarget(sender, targetPlayer)) return false;

    string targetName = targetPlayer.Data.PlayerName ?? "?";
    byte targetSlot = targetPlayer.PlayerId;
    AmongUsClient.Instance.KickPlayer(targetPlayer.OwnerId, false);
    ExpertManagerPlugin.SendSteamChatMessage($"(ADMIN): {sender.Data.PlayerName} kicked {targetName} (ID {targetSlot}).");
    return false;
}

if (baseCmd == "/ban" && args.Length > 1)
{
    string query = rawText.Substring(args[0].Length).Trim();
    var targetPlayer = FACPlayerLookup.ResolvePlayer(query, out string resolveError);
    if (targetPlayer == null || targetPlayer.Data == null)
    {
        ExpertManagerPlugin.SendSteamChatMessage($"(ADMIN {sender.Data.PlayerName}): {resolveError}");
        return false;
    }

    if (!FACAdminTagsMatrix.ValidateAdminAuthorityOverTarget(sender, targetPlayer)) return false;

    string targetName = targetPlayer.Data.PlayerName ?? "?";
    byte targetSlot = targetPlayer.PlayerId;
    string targetCode = (targetPlayer.Data.FriendCode ?? "").Trim().ToLowerInvariant();
    if (string.IsNullOrWhiteSpace(targetCode))
    {
        ExpertManagerPlugin.SendSteamChatMessage($"(ADMIN {sender.Data.PlayerName}): {targetName} has no friend code (guest), use /kick.");
        return false;
    }

    ExpertManagerPlugin.bannedPuidsAndCodes.Add(targetCode);
    ExpertManagerPlugin.AppendBanEntryToOurList(targetCode, GetProductUserId(targetPlayer), targetName);
    AmongUsClient.Instance.KickPlayer(targetPlayer.OwnerId, true);
    ExpertManagerPlugin.SendSteamChatMessage($"(ADMIN): {sender.Data.PlayerName} banned {targetName} (ID {targetSlot}).");
    return false;
}
/*
            if (baseCmd == "/unban" && args.Length > 1)
            {
                string targetFriendCode = rawText.Substring(args[0].Length).Trim();
                ExpertManagerPlugin.UnbanPlayerByFriendCode(targetFriendCode);
                return false;
            }
*/
            if (baseCmd == "/fix")
            {
                PlayerControl? target = null;
                if (args.Length > 1)
                {
                    if (!int.TryParse(args[1], out int fixId))
                    {
                        ExpertManagerPlugin.SendSteamChatMessage("(ADMIN): Use /fix or /fix (id).");
                        return false;
                    }

                    target = FACHostActions.FindPlayerBySlot(fixId);
                    if (target == null)
                    {
                        ExpertManagerPlugin.SendSteamChatMessage($"(ADMIN): Player ID {fixId} was not found.");
                        return false;
                    }
                }

                ExpertManagerPlugin.SendSteamChatMessage("(ADMIN): " + FACHostActions.Fix(target));
                return false;
            }

            if (baseCmd == "/gg")
            {
                ExpertManagerPlugin.SendSteamChatMessage("GG everyone! A summary of the game will be sent in a min.");
                return false;
            }

            string? rulesText = RulesText(baseCmd);
            if (rulesText != null)
            {
                ExpertManagerPlugin.SendSteamChatMessage(rulesText);
                return false;
            }

            if (baseCmd == "/sum")
            {
                // same builder as the host's own /sum and the automatic recap: every role, kills and tasks
                ExpertManagerPlugin.SendSteamChatMessage(FACMatchStats.BuildRecapText(ExpertManagerPlugin.lastWinnerTeam));
                return false;
            }

            return true;
        }

        // The one PUID reader (FACPlayerLookup resolves the connection through OwnerId first, then through the character's slot)
        private static string GetProductUserId(PlayerControl player)
        {
            return FACPlayerLookup.GetPuid(player);
        }

        internal static bool IsVerifiedAdmin(PlayerControl player)
        {
            if (player?.Data == null) return false;
            string friendCode = (player.Data.FriendCode ?? "").Trim().ToLowerInvariant();
            string productUserId = GetProductUserId(player);
            if (FACAccountHijackShield.IsIdentityRevoked(friendCode, productUserId)) return false; // a borrowed friend code is no admin
            lock (ExpertManagerPlugin.immuneLock)
            {
                return (!string.IsNullOrEmpty(friendCode) && ExpertManagerPlugin.ImmunePlayersList.Contains(friendCode))
                    || (!string.IsNullOrEmpty(productUserId) && ExpertManagerPlugin.ImmunePlayersList.Contains(productUserId));
            }
        }
    }

// ============================================================================
//  ANTI-BLACKSCREEN
//  The old FACPreIntroSafetySwitch hooked BeginGame and teleported every player to (0,0) while re-sending every role. Because the Start
//  button, Cancel and /startnow all call BeginGame, that "strapped" everyone to the middle of the dropship each time.
//  The real anti-blackscreen check (kick players whose color id is invalid before the match starts) now lives in
//  FACBeginGamePatch / FACGameStartHelper.KickInvalidColors in TheFACGameStartManager.cs and TheFACBlackscreenGuard.cs.
// ============================================================================
}
