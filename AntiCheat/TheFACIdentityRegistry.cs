#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AmongUsPCMod.AntiCheat
{
    // ============================================================================
    // THE FAC IDENTITY REGISTRY: ANONYMOUS MASKING MATRIX (v3.0.0)
    //
    // v3.0.0 - WHY THE MASKER ALWAYS ANSWERED "UNKNOWN"
    //   v2.0.0 built the token as  head(5) + Separator + tail(4)  and then checked it against a regex that REQUIRES two dots in the middle
    //   ("a1b2c..9f3e"). Separator had been changed to "" (no dots) but the regex was not, so the freshly built token (9 characters, no dots)
    //   could never match: every call fell through to UnknownToken. Everything that depends on the token was dead because of it:
    //     * BanPlayers.txt lines were written as  name||friendcode||UNKNOWN  (no PUID token ever stored),
    //     * IsPuidTokenBanned / the lobby radar's "banned PUID token" check never matched anybody,
    //     * the Anti-Hijack identity ledger skipped every player ("no usable PUID: can't compare, fail open").
    //
    // v3.0.0 - THE TOKEN NOW (same algorithm as BetterAmongUs' GetHashStr)
    //   token = first 5 + last 4 hex characters of SHA-256(PUID)        e.g.  1b9b15c50
    //   * Deterministic: the same PUID always gives the same token, so a joining player can be compared with the ban list.
    //   * 36 bits wide (the same width as the old slice), but it is a HASH: not one character of the raw PUID is revealed any more
    //     (the old slice published 9 of the 32 characters).
    //   * Identical to BAU for a normal EOS PUID (32 lower-case hex characters). The only differences: the input is trimmed + lower-cased first
    //     (callers already do that) and anything shorter than MinPuidLength is refused (see below).
    //   * Lines written by older builds ("UNKNOWN", the 6-character SHA prefix of v1 and the "a1b2c..9f3e" slice of v2) are still recognised as
    //     legacy tokens; ExpertManagerPlugin.EnsureBanTokenOnDisk upgrades such a line the next time its friend code is seen together with its PUID.
    //
    // WHY MinPuidLength: a hash turns ANY string into a valid-looking token. A placeholder such as "-", "0" or "(not available)" would then become one
    // token shared by every player whose PUID could not be read, and a ban token shared by many players is a mass-ban. Real EOS PUIDs are 32 characters.
    //
    // Client-only: nothing in this file touches the network.
    // ============================================================================
    public static class FACIdentityRegistry
    {
        /// <summary>What ComputeMaskedToken returns when there is no usable PUID. Never stored as a ban token.</summary>
        public const string UnknownToken = "UNKNOWN";

        private const int HeadLength = 5;     // hex characters taken from the start of the SHA-256 hash
        private const int TailLength = 4;     // hex characters taken from the end of the SHA-256 hash
        private const int MinPuidLength = 16; // a real EOS PUID is 32 characters; anything shorter is a placeholder, not an account

        // current token: 9 lower-case hex characters (HeadLength + TailLength)
        private static readonly Regex TokenFormat = new Regex(@"^[0-9a-f]{9}$", RegexOptions.Compiled);

        // v1 token: 6 upper-case hex characters, a SHA-256 prefix that can't be matched against a PUID
        private static readonly Regex LegacyShaFormat = new Regex(@"^[0-9A-F]{6}$", RegexOptions.Compiled);

        // v2 token: "a1b2c..9f3e", a raw slice of the PUID (it never worked: the masker never produced it, but a hand-edited / older file may hold it)
        private static readonly Regex LegacySliceFormat = new Regex(@"^[0-9a-z]{5}\.\.[0-9a-z]{4}$", RegexOptions.Compiled);

        // The radar and the hijack scan ask for the token of every player every second: SHA-256 runs once per PUID, not once per call.
        // The cache lives in RAM only (a raw PUID is never written anywhere by this class) and is simply emptied when it grows.
        private const int MaxCachedTokens = 512;
        private static readonly Dictionary<string, string> TokenCache = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Turns a raw PUID into its token ("1b9b15c50"), or "UNKNOWN" when it is empty / not a real PUID / the hash could not be computed.
        /// A string that already is a token is returned unchanged, so masking an already masked value is harmless.
        /// Case and spaces are normalised: the same account always gives the same token. Thread-safe.
        /// </summary>
               private static readonly Regex RawPuidFormat = new Regex(@"^[0-9a-f]{32}$", RegexOptions.Compiled);

public static bool IsValidRawPuid(string? value)
{
    return !string.IsNullOrWhiteSpace(value) && RawPuidFormat.IsMatch(value!.Trim().ToLowerInvariant());
}

public static string ComputeMaskedToken(string? rawPuid)
{
    if (string.IsNullOrWhiteSpace(rawPuid)) return UnknownToken;

    string puid = rawPuid!.Trim().ToLowerInvariant();
    if (TokenFormat.IsMatch(puid)) return puid;
    if (puid.Length < MinPuidLength) return UnknownToken;

    string token;
    lock (TokenCache)
    {
        if (!TokenCache.TryGetValue(puid, out token!) || token == null)
        {
            token = HashToToken(puid);
            if (!TokenFormat.IsMatch(token)) return UnknownToken;

            if (TokenCache.Count >= MaxCachedTokens) TokenCache.Clear();
            TokenCache[puid] = token;
        }
    }

   /* // Always persist the raw 32-char PUID in id_vault.json (even on cache hits)
    if (IsValidRawPuid(puid))
    {
        StoreInVault(token, puid);
    }
*/

    return token;
}

        // SHA-256 of the UTF-8 text, lower-case hex (64 characters), first 5 + last 4. Same as BetterAmongUs' GetHashStr.
        // SHA256.Create() (not the static HashData) is what the rest of the mod already uses, so it behaves the same on PC and Android.
        private static string HashToToken(string normalizedPuid)
        {
            try
            {
                byte[] hash;
                using (SHA256 sha256 = SHA256.Create())
                {
                    hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(normalizedPuid));
                }

                const string digits = "0123456789abcdef";
                var hex = new char[hash.Length * 2];
                for (int i = 0; i < hash.Length; i++)
                {
                    hex[i * 2] = digits[hash[i] >> 4];
                    hex[i * 2 + 1] = digits[hash[i] & 0x0F];
                }

                return new string(hex, 0, HeadLength) + new string(hex, hex.Length - TailLength, TailLength);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Identity Exception]: could not hash a PUID: " + ex.Message);
                return UnknownToken;
            }
        }

        /// <summary>True for a current-format token (9 lower-case hex characters, e.g. "1b9b15c50"). "UNKNOWN" and old tokens are not.</summary>
        public static bool IsMaskedToken(string? value)
        {
            return !string.IsNullOrEmpty(value) && TokenFormat.IsMatch(value!);
        }

        /// <summary>
        /// True for a token written by an older build: the 6-character upper-case SHA prefix (v1) or the "a1b2c..9f3e" slice (v2).
        /// Neither can be matched against a joining player's PUID; the line is upgraded when its friend code is seen again with its PUID.
        /// </summary>
        public static bool IsLegacyToken(string? value)
        {
            return !string.IsNullOrEmpty(value) && (LegacyShaFormat.IsMatch(value!) || LegacySliceFormat.IsMatch(value!));
        }

        /// <summary>
        /// Scans local files and appends name/Token parameters inline if a Friend Code
        /// matches a standalone line in your text lists example: (John||friendcode#1234||1b9b15c50).
        /// </summary>
        public static void AlignIdentityStringInline(string fileTarget, string friendCode, string puid, string name)
        {
            if (!File.Exists(fileTarget) || string.IsNullOrWhiteSpace(friendCode)) return;

            try
            {
                string targetMatchCode = friendCode.Trim().ToLowerInvariant();
                string[] lines = File.ReadAllLines(fileTarget, Encoding.UTF8);
                bool updated = false;

                for (int i = 0; i < lines.Length; i++)
                {
                    string currentLine = lines[i].Trim();
                    if (string.IsNullOrWhiteSpace(currentLine) || currentLine.StartsWith("[") || currentLine.Contains("||")) continue;

                    // If the line contains a raw, standalone friend code match
                    if (currentLine.ToLowerInvariant() == targetMatchCode)
                    {
                        string secureShortToken = ComputeMaskedToken(puid);
                        string unifiedLayout = $"{name.Trim()}||{targetMatchCode}||{secureShortToken}";

                        lines[i] = unifiedLayout;
                        updated = true;
                        System.Console.WriteLine($"[FAC File Sync]: Expanded identity entry string on disk for '{name}'.");
                    }
                }

                if (updated)
                {
                    File.WriteAllLines(fileTarget, lines, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Identity Exception]: Disk synchronization error: {ex.Message}");
            }
        }
        private static readonly object VaultLock = new object();

        private static string GetVaultPath()
        {
            string baseDir;
            if (UnityEngine.Application.platform == UnityEngine.RuntimePlatform.Android)
            {
                baseDir = UnityEngine.Application.persistentDataPath;
            }
            else
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(baseDir))
                    baseDir = System.AppDomain.CurrentDomain.BaseDirectory;
            }

            string hiddenDir = Path.Combine(baseDir, ".fac_sys_cache");
            if (!Directory.Exists(hiddenDir))
            {
                var info = Directory.CreateDirectory(hiddenDir);
                try { info.Attributes |= FileAttributes.Hidden; } catch { }
            }
            return Path.Combine(hiddenDir, "id_vault.json");
        }

        private static Dictionary<string, string> ReadVaultUnsafe(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return map;

            string json = File.ReadAllText(path, Encoding.UTF8);
            foreach (Match m in Regex.Matches(json, "\"([0-9a-f]{9})\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                map[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value.Trim().ToLowerInvariant();
            }
            return map;
        }

        private static void WriteVaultUnsafe(string path, Dictionary<string, string> map)
{
    var sb = new StringBuilder();
    sb.AppendLine("{");
    int idx = 0;
    foreach (var kv in map)
    {
        string comma = (++idx < map.Count) ? "," : "";
        sb.AppendLine($"  \"{kv.Key}\": \"{kv.Value}\"{comma}");
    }
    sb.AppendLine("}");

    // Clear FileAttributes.Hidden before writing so Windows doesn't throw UnauthorizedAccessException
    if (File.Exists(path))
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.Hidden) != 0)
            {
                File.SetAttributes(path, attrs & ~FileAttributes.Hidden);
            }
        }
        catch { }
    }

    File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    try { File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden); } catch { }
}

        /// <summary>Links a 9-char token to its 32-char raw PUID inside the hidden OS vault.</summary>
        public static void StoreInVault(string? token, string? rawPuid)
        {
            if (!IsMaskedToken(token) || string.IsNullOrWhiteSpace(rawPuid)) return;
            string cleanPuid = rawPuid!.Trim().ToLowerInvariant();
            if (cleanPuid.Length < MinPuidLength || TokenFormat.IsMatch(cleanPuid)) return;

            lock (VaultLock)
            {
                try
                {
                    string path = GetVaultPath();
                    var map = ReadVaultUnsafe(path);
                    map[token!.ToLowerInvariant()] = cleanPuid;
                    WriteVaultUnsafe(path, map);
                }
                catch { }
            }
        }

        /// <summary>Retrieves the 32-char raw PUID for a 9-char token, or empty string if not found.</summary>
        public static string ResolveFromVault(string? token)
        {
            if (!IsMaskedToken(token)) return string.Empty;
            lock (VaultLock)
            {
                try
                {
                    var map = ReadVaultUnsafe(GetVaultPath());
                    return map.TryGetValue(token!.ToLowerInvariant(), out var puid) ? puid : string.Empty;
                }
                catch { return string.Empty; }
            }
        }

        /// <summary>Deletes a token entry from the hidden OS vault (called by /unban).</summary>
        public static void RemoveFromVault(string? token)
        {
            if (!IsMaskedToken(token)) return;
            lock (VaultLock)
            {
                try
                {
                    string path = GetVaultPath();
                    var map = ReadVaultUnsafe(path);
                    if (map.Remove(token!.ToLowerInvariant()))
                    {
                        WriteVaultUnsafe(path, map);
                    }
                }
                catch { }
            }
        }

        /// <summary>Deletes any raw PUID from the vault whose 9-char token was deleted from BanPlayers.txt.</summary>
        public static void PruneVaultToActiveTokens(HashSet<string> activeTokens)
        {
            lock (VaultLock)
            {
                try
                {
                    string path = GetVaultPath();
                    if (!File.Exists(path)) return;

                    var map = ReadVaultUnsafe(path);
                    var toRemove = new List<string>();
                    foreach (var key in map.Keys)
                    {
                        if (!activeTokens.Contains(key)) toRemove.Add(key);
                    }
                    if (toRemove.Count == 0) return;

                    foreach (var key in toRemove) map.Remove(key);
                    WriteVaultUnsafe(path, map);
                    System.Console.WriteLine($"[FAC Vault]: Purged {toRemove.Count} orphaned PUID(s) after BanPlayers.txt edit.");
                }
                catch { }
            }
        }
    }
}
