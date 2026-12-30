#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using BepInEx;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC HIERARCHY MATRIX: LOCAL STAFF TAGS & AUTHORITY CHECKS 
    //
    //  Staff lists: ExpertManagerPlugin.ImmunePlayersList (admins, ImmunePlayers.txt) and ExpertManagerPlugin.VipPlayersList (VipPlayers.txt).
    //  File format: one entry per line (FriendCode, or PUID when there is no FriendCode), an optional "// note" after the entry.
    //  Nothing in this file touches the network.
    //
    //  WHY /removeadmin + /addadmin LOST THE TAG AFTER A RESTART:
    //   - /removeadmin removed the file lines case-insensitively (all of them) but the memory list only case-sensitively and only the FIRST match,
    //     so the memory list could still hold the code. /addadmin then saw "already on the list", added nothing and never wrote the file again:
    //     the tag worked until the restart and the entry was gone afterwards.
    //   - the memory list and the file are now always reconciled: removing clears every case variant from both, adding makes sure BOTH have it.
    //   - every lookup is case-insensitive, and the list is null-safe (a null admin list used to throw inside a try/catch and silently hide the tag).
    //   - EnsureStaffListsLoaded() merges the two files into the lists (comments stripped), so what this file writes is always read back
    //     by this file, whatever the startup loader does with the "// note" part or the file location.
    // ============================================================================
    public static class FACAdminTagsMatrix
    {
        // ------------------------------------------------------------------ list / file helpers
        private static readonly object mergeLock = new object();
        private static object? mergedAdminList;
        private static object? mergedVipList;

        /// <summary>Case-insensitive, null-safe lookup. Empty / placeholder keys never match (a placeholder PUID must not tag everybody).</summary>
        private static bool ListHas(IEnumerable<string>? list, string key)
        {
            if (list == null || !IsUsableKey(key)) return false;
            return list.Contains(key, StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsUsableKey(string? key)
        {
            return !string.IsNullOrWhiteSpace(key) && !string.Equals(key.Trim(), "UNKNOWN", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Friend codes are stored lowercase (the same way GetLocalStaffTag looks them up); a PUID keeps its case.</summary>
        private static string NormalizeKey(string entry)
        {
            string trimmed = entry.Trim();
            return trimmed.Contains('#') ? trimmed.ToLowerInvariant() : trimmed;
        }

        /// <summary>"abc#1234 // Name" -> "abc#1234"; a comment-only or empty line -> "".</summary>
        private static string ParseEntry(string line)
        {
            int commentIdx = line.IndexOf("//", StringComparison.Ordinal);
            return (commentIdx >= 0 ? line.Substring(0, commentIdx) : line).Trim();
        }

        private static List<string> ReadStaffFileEntries(string path)
        {
            var entries = new List<string>();
            if (!File.Exists(path)) return entries;

            foreach (string line in File.ReadAllLines(path))
            {
                string entry = ParseEntry(line);
                if (entry.Length > 0) entries.Add(entry);
            }
            return entries;
        }

        private static bool FileHasEntry(string path, string key)
        {
            return ReadStaffFileEntries(path).Contains(key, StringComparer.OrdinalIgnoreCase);
        }

        private static void AppendLineToFile(string path, string line)
        {
            bool needsNewline = false;
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path);
                needsNewline = existing.Length > 0 && !existing.EndsWith("\n", StringComparison.Ordinal);
            }
            File.AppendAllText(path, (needsNewline ? Environment.NewLine : string.Empty) + line + Environment.NewLine);
        }

        /// <summary>A player name as a file note: no rich text, no line breaks, not endless.</summary>
        private static string SanitizeForFile(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string clean = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", string.Empty);
            clean = clean.Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length > 40 ? clean.Substring(0, 40) : clean;
        }

        /// <summary>
        /// Merges ImmunePlayers.txt / VipPlayers.txt into the lists in memory (additive: entries already in a list are kept).
        /// Runs again only when a list object was replaced (e.g. the startup loader runs after the first call), so it costs two reference checks per call.
        /// </summary>
        internal static void EnsureStaffListsLoaded()
        {
            try
            {
                if (mergedAdminList != null && object.ReferenceEquals(mergedAdminList, ExpertManagerPlugin.ImmunePlayersList)
                    && mergedVipList != null && object.ReferenceEquals(mergedVipList, ExpertManagerPlugin.VipPlayersList))
                {
                    return;
                }

                lock (mergeLock)
                {
                    mergedAdminList = MergeStaffFile(true);
                    mergedVipList = MergeStaffFile(false);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC STAFF] Could not merge the staff lists: " + ex.Message);
            }
        }

        private static object MergeStaffFile(bool isAdmin)
        {
            object lockObj = isAdmin ? ExpertManagerPlugin.immuneLock : ExpertManagerPlugin.vipLock;
            string fileName = isAdmin ? "ImmunePlayers.txt" : "VipPlayers.txt";
            var fileEntries = new List<string>();

            try
            {
                string path = GetStaffFilePath(isAdmin);
                fileEntries = ReadStaffFileEntries(path);
                System.Console.WriteLine($"[FAC STAFF] {fileName}: {fileEntries.Count} entr{(fileEntries.Count == 1 ? "y" : "ies")} read from {Path.GetFullPath(path)}");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC STAFF] Could not read {fileName}: {ex.Message}");
            }

            lock (lockObj)
            {
                var list = isAdmin ? ExpertManagerPlugin.ImmunePlayersList : ExpertManagerPlugin.VipPlayersList;
                if (list == null)
                {
                    list = new List<string>();
                    if (isAdmin) ExpertManagerPlugin.ImmunePlayersList = list;
                    else ExpertManagerPlugin.VipPlayersList = list;
                }

                foreach (string entry in fileEntries)
                {
                    string key = NormalizeKey(entry);
                    if (IsUsableKey(key) && !ListHas(list, key)) list.Add(key);
                }

                return list;
            }
        }

        // ------------------------------------------------------------------ tags / authority
        /// <summary>
        /// "[Admin] " / "[VIP] " (already coloured, with a trailing space) for a player on the local admin / VIP list, otherwise "".
        /// Pure lookup: nothing is sent, nothing is renamed. Admin outranks VIP.
        /// </summary>
        internal static string GetLocalStaffTag(global::PlayerControl player)
        {
            try
            {
                if (player == null || player.Data == null) return string.Empty;

                EnsureStaffListsLoaded();

                string friendCode = (player.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                string puid = FACPlayerLookup.GetPuid(player);
                if (friendCode.Length == 0 && puid.Length == 0) return string.Empty;

                if (FACAccountHijackShield.IsIdentityRevoked(friendCode, puid))
                    return "<color=#FF0000><b>[SPOOFED ID]</b></color> ";

                lock (ExpertManagerPlugin.immuneLock)
                {
                    if (ListHas(ExpertManagerPlugin.ImmunePlayersList, friendCode) || ListHas(ExpertManagerPlugin.ImmunePlayersList, puid))
                    {
                        return "<color=#FF4D4D><b>[Admin]</b></color> ";
                    }
                }

                lock (ExpertManagerPlugin.vipLock)
                {
                    if (ListHas(ExpertManagerPlugin.VipPlayersList, friendCode) || ListHas(ExpertManagerPlugin.VipPlayersList, puid))
                    {
                        return "<color=#FFD700><b>[VIP]</b></color> ";
                    }
                }
            }
            catch { }

            return string.Empty;
        }

        /// <summary>
        /// Hierarchy ADMINs CANNOT BAN themselves, the host and other admins
        /// </summary>
        internal static bool ValidateAdminAuthorityOverTarget(PlayerControl adminSender, PlayerControl targetPlayer)
        {
            if (adminSender == null || targetPlayer == null) return false;
            if (adminSender.Data == null || targetPlayer.Data == null) return false;

            if (targetPlayer.AmOwner)
            {
                System.Console.WriteLine($"[FAC PROTECTION]: Blocked illegal attempt by Admin '{adminSender.Data.PlayerName}' to punish the Host!");
                return false;
            }

            if (adminSender.PlayerId == targetPlayer.PlayerId)
            {
                System.Console.WriteLine($"[FAC PROTECTION]: Admin '{adminSender.Data.PlayerName}' attempted to execute a command on themselves. Aborted.");
                return false;
            }

            EnsureStaffListsLoaded();

            string targetCode = (targetPlayer.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
            string targetPuid = FACPlayerLookup.GetPuid(targetPlayer);

            lock (ExpertManagerPlugin.immuneLock)
            {
                if (ListHas(ExpertManagerPlugin.ImmunePlayersList, targetCode) || ListHas(ExpertManagerPlugin.ImmunePlayersList, targetPuid))
                {
                    System.Console.WriteLine($"[FAC PROTECTION]: Blocked Admin cross-ban attempt against fellow Administrator '{targetPlayer.Data.PlayerName}'.");
                    return false;
                }
            }

            return true;
        }

        private static string GetStaffFilePath(bool isAdmin)
        {
            string baseDir = Path.Combine("TheFAC_Data");
            Directory.CreateDirectory(baseDir);
            return Path.Combine(baseDir, isAdmin ? "ImmunePlayers.txt" : "VipPlayers.txt");
        }

        // ------------------------------------------------------------------ /addadmin /addvip
        internal static string AddStaffEntry(string query, bool isAdmin)
        {
            string roleLabel = isAdmin ? "Admin" : "VIP";
            string fileName = isAdmin ? "ImmunePlayers.txt" : "VipPlayers.txt";
            string trimmed = (query ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                return $"Usage: /add{(isAdmin ? "admin" : "vip")} <id/friendcode>";

            EnsureStaffListsLoaded();

            var keysToAdd = new List<string>();
            string displayLabel = trimmed;

            // Only treat as an online player if numeric slot ID or doesn't look like a FriendCode (contains '#')
            PlayerControl? onlineTarget = null;
            if (int.TryParse(trimmed, out _) || !trimmed.Contains("#"))
            {
                onlineTarget = FACPlayerLookup.ResolvePlayer(trimmed, out _);
            }
            else
            {
                // Also check if an online player currently holds this exact FriendCode
                foreach (var p in PlayerControl.AllPlayerControls.ToArray())
                {
                    if (p?.Data != null && string.Equals(p.Data.FriendCode?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        onlineTarget = p;
                        break;
                    }
                }
            }

            if (onlineTarget != null && onlineTarget.Data != null)
            {
                if (onlineTarget.AmOwner)
                    return "You are already the Host.";

                string fc = (onlineTarget.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                string puid = FACPlayerLookup.GetPuid(onlineTarget);

                if (!IsUsableKey(fc) && !IsUsableKey(puid))
                    return $"{onlineTarget.Data.PlayerName} is a guest with no FriendCode or PUID and cannot be added.";

                if (IsUsableKey(fc)) keysToAdd.Add(fc);
                if (IsUsableKey(puid) && !keysToAdd.Contains(puid)) keysToAdd.Add(puid);

                displayLabel = IsUsableKey(fc)
                    ? $"{onlineTarget.Data.PlayerName} ({fc})"
                    : $"{onlineTarget.Data.PlayerName} ({puid})";
            }
            else
            {
                string typedKey = trimmed.ToLowerInvariant();
                if (!IsUsableKey(typedKey))
                    return $"'{trimmed}' is not a valid FriendCode or PUID.";
                keysToAdd.Add(typedKey);
            }

            // 1. memory: the player is on the list for this session (every key, FriendCode and PUID)
            object lockObj = isAdmin ? ExpertManagerPlugin.immuneLock : ExpertManagerPlugin.vipLock;
            bool addedToMemory = false;

            lock (lockObj)
            {
                var targetList = isAdmin ? ExpertManagerPlugin.ImmunePlayersList : ExpertManagerPlugin.VipPlayersList;
                if (targetList == null)
                {
                    targetList = new List<string>();
                    if (isAdmin) ExpertManagerPlugin.ImmunePlayersList = targetList;
                    else ExpertManagerPlugin.VipPlayersList = targetList;
                }

                foreach (string key in keysToAdd)
                {
                    if (!ListHas(targetList, key))
                    {
                        targetList.Add(key);
                        addedToMemory = true;
                    }
                }
            }

            // 2. file: checked on its OWN, never skipped because memory already had the player (memory and file can drift apart,
            //    which is exactly how an entry used to vanish at the next restart)
            bool wroteToFile = false;
            try
            {
                string path = GetStaffFilePath(isAdmin);
                string primaryEntry = keysToAdd[0];

                if (!FileHasEntry(path, primaryEntry))
                {
                    string note = SanitizeForFile(onlineTarget?.Data?.PlayerName);
                    AppendLineToFile(path, note.Length > 0 ? primaryEntry + " // " + note : primaryEntry);
                    wroteToFile = true;
                }

                System.Console.WriteLine($"[FAC STAFF] {roleLabel} add: memory={(addedToMemory ? "added" : "already there")}, file={(wroteToFile ? "written" : "already there")} ({Path.GetFullPath(path)})");
            }
            catch (Exception ex)
            {
                if (addedToMemory) RefreshAllLocalNameplates();
                return $"Added {displayLabel} as {roleLabel} in memory, but failed to write {fileName}: {ex.Message}";
            }

            if (!addedToMemory && !wroteToFile)
                return $"{displayLabel} is already on the {roleLabel} list.";

            RefreshAllLocalNameplates();

            if (addedToMemory && wroteToFile) return $"Added {displayLabel} as {roleLabel} and saved to {fileName}.";
            if (addedToMemory) return $"Added {displayLabel} as {roleLabel} (it was already in {fileName}).";
            return $"{displayLabel} was already active as {roleLabel} but missing from {fileName}: saved it now.";
        }

        // ------------------------------------------------------------------ /removeadmin /removevip
        internal static string RemoveStaffEntry(string query, bool isAdmin)
        {
            string roleLabel = isAdmin ? "Admin" : "VIP";
            string fileName = isAdmin ? "ImmunePlayers.txt" : "VipPlayers.txt";
            string trimmed = (query ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                return $"Usage: /remove{(isAdmin ? "admin" : "vip")} <id/friendcode>";

            EnsureStaffListsLoaded();

            var keysToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                trimmed.ToLowerInvariant()
            };
            string displayLabel = trimmed;

            PlayerControl? onlineTarget = null;
            if (int.TryParse(trimmed, out _) || !trimmed.Contains("#"))
            {
                onlineTarget = FACPlayerLookup.ResolvePlayer(trimmed, out _);
            }
            else
            {
                foreach (var p in PlayerControl.AllPlayerControls.ToArray())
                {
                    if (p?.Data != null && string.Equals(p.Data.FriendCode?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        onlineTarget = p;
                        break;
                    }
                }
            }

            if (onlineTarget != null && onlineTarget.Data != null)
            {
                string fc = (onlineTarget.Data.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                string puid = FACPlayerLookup.GetPuid(onlineTarget);
                if (IsUsableKey(fc)) keysToRemove.Add(fc);
                if (IsUsableKey(puid)) keysToRemove.Add(puid);
                displayLabel = IsUsableKey(fc)
                    ? $"{onlineTarget.Data.PlayerName} ({fc})"
                    : onlineTarget.Data.PlayerName;
            }

            object lockObj = isAdmin ? ExpertManagerPlugin.immuneLock : ExpertManagerPlugin.vipLock;
            bool removedAny = false;

            // memory: every stored spelling of the key, every duplicate (List.Remove alone is case-sensitive and removes only the first match)
            lock (lockObj)
            {
                var targetSet = isAdmin ? ExpertManagerPlugin.ImmunePlayersList : ExpertManagerPlugin.VipPlayersList;
                if (targetSet != null)
                {
                    foreach (string stored in targetSet.Where(k => keysToRemove.Contains(k)).ToList())
                    {
                        while (targetSet.Remove(stored))
                            removedAny = true;
                    }
                }
            }

            try
            {
                string path = GetStaffFilePath(isAdmin);
                if (File.Exists(path))
                {
                    bool fileChanged = false;
                    var remainingLines = new List<string>();
                    foreach (string line in File.ReadAllLines(path))
                    {
                        string entryPart = ParseEntry(line);

                        if (entryPart.Length > 0 && keysToRemove.Contains(entryPart))
                        {
                            removedAny = true;
                            fileChanged = true;
                            continue;
                        }
                        remainingLines.Add(line);
                    }

                    if (fileChanged) File.WriteAllLines(path, remainingLines);
                }
            }
            catch (Exception ex)
            {
                return $"Removed {displayLabel} from memory, but failed updating {fileName}: {ex.Message}";
            }

            if (!removedAny)
                return $"{displayLabel} was not found on the {roleLabel} list.";

            RefreshAllLocalNameplates();
            return $"Removed {displayLabel} from {roleLabel} list ({fileName}).";
        }

        /// <summary>
        /// Immediately re-renders local nameplates (lobby & meetings) without sending any RPC over the network.
        /// </summary>
        internal static void RefreshAllLocalNameplates()
        {
            try
            {
                if (PlayerControl.AllPlayerControls == null) return;
                foreach (var p in PlayerControl.AllPlayerControls.ToArray())
                {
                    if (p == null || p.Data == null) continue;
                    string baseName = p.Data.PlayerName ?? string.Empty;
                    string staffTag = GetLocalStaffTag(p);
                    if (p.cosmetics != null && p.cosmetics.nameText != null)
                    {
                        p.cosmetics.nameText.text = staffTag + baseName;
                    }
                }

                if (MeetingHud.Instance != null && MeetingHud.Instance.playerStates != null)
                {
                    foreach (var pva in MeetingHud.Instance.playerStates)
                    {
                        if (pva == null || pva.NameText == null) continue;
                        var p = FACHostActions.FindPlayerBySlot(pva.PlayerId);
                        if (p != null && p.Data != null)
                        {
                            pva.NameText.text = GetLocalStaffTag(p) + (p.Data.PlayerName ?? string.Empty);
                        }
                    }
                }
            }
            catch { }
        }
    }
}
