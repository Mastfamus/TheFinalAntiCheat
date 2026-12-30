using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace AmongUsPCMod
{
    public static class FACChatAntiCheat
    {
        private static readonly HashSet<string> MemoryCensorCache = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool isCachePopulated = false;
        private static readonly Queue<float> InboundPacketTimestamps = new Queue<float>();
        private const int MaxPacketsPerWindow = 20;       // Max messages allowed...
        private const float FloodWindowDuration = 2.0f;  // ...within a rolling 2-second window

        /// <summary>
        /// Distributed P2P Rate-Limiting Guard. Defends against spam networks and script bots.
        /// </summary>
        public static bool TrackAndValidateInboundRate()
        {
            float rightNow = UnityEngine.Time.unscaledTime;
            lock (InboundPacketTimestamps)
            {
                // Purge outdated packet records from the sliding window pool
                while (InboundPacketTimestamps.Count > 0 && rightNow - InboundPacketTimestamps.Peek() > FloodWindowDuration)
                {
                    InboundPacketTimestamps.Dequeue();
                }

                // If packet density exceeds limits, drop execution frame to protect client threads
                if (InboundPacketTimestamps.Count >= MaxPacketsPerWindow)
                {
                    System.Console.WriteLine("[FAC FLOOD SHIELD]: Network packet dropped. Distributed flooding threshold reached.");
                    return false;
                }

                InboundPacketTimestamps.Enqueue(rightNow);
                return true;
            }
        }

        /// <summary>
        /// Detects if an individual keystroke character token is an invisible character.
        /// </summary>
        public static bool IsCharacterIllegal(char character)
        {
            // Intercept control characters, layout spacing bypasses, and zero-width injection footprints
            if (char.IsControl(character)) return true;
            if (character == '\u200B' || character == '\u200C' || character == '\u200D' || character == '\uFEFF' || character == '\u0000' || character == '\u0001' || character == '\u0002' || character == '\u0003' || character == '\u0004' || character == '\u0005' || character == '\u0006' || character == '\u0007' || character == '\u0008' || character == '\u000B' || character == '\u000C' || character == '\u000D' || character == '\u000E' || character == '\u000F' || character == '\u0010' || character == '\u0011' || character == '\u0012' || character == '\u0013' || character == '\u0014' || character == '\u0015' || character == '\u0016' || character == '\u0017' || character == '\u0018' || character == '\u0019' || character == '\u001A' || character == '\u001B' || character == '\u001C' || character == '\u001D' || character == '\u001E' || character == '\u001F' || character == '\u007F' || character == '\u00A0' || character == '\u00AD' || character == '\u034F' || character == '\u061C' || character == '\u115F' 
|| character == '\u1160' || character == '\u17B4' || character == '\u17B5' || character == '\u180B' || character == '\u180C' || character == '\u180D' || character == '\u180E' || character == '\u200E' || character == '\u200F' || character == '\u202A' || character == '\u202B' || character == '\u202C' || character == '\u202D' || character == '\u202E' || character == '\u202F' || character == '\u2060' || character == '\u2061' || character == '\u2062' || character == '\u2063' || character == '\u2064' || character == '\u2066' || character == '\u2067' || character == '\u2068' || character == '\u2069' || character == '\u206A' || character == '\u206B' || character == '\u206C' || character == '\u206D' || character == '\u206E' || character == '\u206F' || character == '\u3164' || character == '\uFFA0' || character == '\uFFF9' || character == '\uFFFA' || character == '\uFFFB') return true;
            return false;
        }

        /// <summary>
        /// Sanitizes text streams by purging invisible symbols and dangerous layout codes.
        /// </summary>
        public static string FilterInvisibleCharacters(string inputRawText)
        {
            if (string.IsNullOrEmpty(inputRawText)) return string.Empty;

            StringBuilder safeStringOutput = new StringBuilder(inputRawText.Length);
            foreach (char token in inputRawText)
            {
                if (!IsCharacterIllegal(token))
                {
                    safeStringOutput.Append(token);
                }
            }

            string processed = safeStringOutput.ToString().Trim();
            
            // Defend against memory bloat crashes: hard-cap network string lengths to 180 chars
            if (processed.Length > 180)
            {
                processed = processed.Substring(0, 175) + "...";
            }

            return processed;
        }

        // Pattern regex array to strip personal identifiable information (PII) and dates safely
        private static readonly List<Regex> PrivacyShieldPatterns = new List<Regex>
        {
            // 1. Contextual Dates (e.g., "20th of June", "June 20", "20.06.2026", "06/20/26")
            new Regex(@"\b\d{1,2}(st|nd|rd|th)?\s+(of\s+)?(january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|oct|nov|dec)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            new Regex(@"\b(january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|oct|nov|dec)\s+\d{1,2}(st|nd|rd|th)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            new Regex(@"\b\d{1,4}[\.\-/]\d{1,2}[\.\-/]\d{1,4}\b", RegexOptions.Compiled),

            // 2. Phone Numbers (Matches standard mobile/international lengths while ignoring short numbers < 7 digits)
            new Regex(@"\+?\b\d{1,3}[-.\s]?\(?\d{3}\)?[-.\s]?\d{3}[-.\s]?\d{4}\b", RegexOptions.Compiled),
            new Regex(@"\b\d{3}[-.\s]?\d{4,5}\b", RegexOptions.Compiled), // Catches basic 7-8 digit split logs

            // 3. IP Addresses (IPv4 Validation footprint)
            new Regex(@"\b(?:(?:25[0-5]|2[0-4][0-9]|[01]?[0-9][0-9]?)\.){3}(?:25[0-5]|2[0-4][0-9]|[01]?[0-9][0-9]?)\b", RegexOptions.Compiled),

            // 4. Email Protocols
            new Regex(@"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),

            // 5. Discord Server Invites / Malicious External Links
            new Regex(@"(discord\.(gg|io|me|li)|discordapp\.com\/invite)\/[a-zA-Z0-9]+", RegexOptions.IgnoreCase | RegexOptions.Compiled)
        };

        // One compiled pattern per censored word. A word made of letters / digits only matches as a WHOLE word (e.g. "app" does not touch "apple");
        // an entry with symbols in it (".gg/") is matched as plain text.
        private static readonly List<Regex> CensorPatterns = new List<Regex>();
        private static DateTime censorFileStamp = DateTime.MinValue;
        private static float nextCensorCheck = 0f;

        public static void ReloadCensorDatabase()
        {
            try
            {
                string targetPath = ExpertManagerPlugin.FAC_CensorWordsPath;

                var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                DateTime stamp = DateTime.MinValue;
                if (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath))
                {
                    stamp = File.GetLastWriteTimeUtc(targetPath);
                    foreach (string rawLine in File.ReadAllLines(targetPath, Encoding.UTF8))
                    {
                        // one word per line, but commas / semicolons are accepted too (the file used to be created as "a,b,c" on a single line)
                        foreach (string part in rawLine.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string clean = part.Trim().ToLowerInvariant();
                            if (clean.Length >= 2 && !clean.StartsWith("#")) words.Add(clean);
                        }
                    }
                }

                lock (MemoryCensorCache)
                {
                    MemoryCensorCache.Clear();
                    CensorPatterns.Clear();
                    foreach (string word in words)
                    {
                        MemoryCensorCache.Add(word);

                        bool wordLike = true;
                        foreach (char c in word)
                        {
                            if (!char.IsLetterOrDigit(c)) { wordLike = false; break; }
                        }

                        string escaped = Regex.Escape(word);
                        string pattern = wordLike ? @"(?<![\p{L}\p{N}])" + escaped + @"(?![\p{L}\p{N}])" : escaped;
                        CensorPatterns.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                    }
                }

                censorFileStamp = stamp;
                isCachePopulated = true;
            }
            catch { }
        }

        // The list is re-read when FAC_CensorWords.txt changes (checked every 3 s, so editing the file needs no restart)
        private static void EnsureCensorFresh()
        {
            float now = UnityEngine.Time.unscaledTime;
            if (isCachePopulated && now < nextCensorCheck) return;
            nextCensorCheck = now + 3f;

            try
            {
                string path = ExpertManagerPlugin.FAC_CensorWordsPath;
                DateTime stamp = !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (isCachePopulated && stamp == censorFileStamp) return;
            }
            catch { return; }

            ReloadCensorDatabase();
        }

        /// <summary>
        /// The ONE word censor of the mod (lobby, meetings, live round and the main-menu chat all use it): every censored word becomes *****.
        /// TheFACChatGuard used to run its own plain substring replace that re-read the file for every message and only worked in the lobby.
        /// </summary>
        public static string CensorWords(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

            EnsureCensorFresh();
            lock (MemoryCensorCache)
            {
                foreach (Regex pattern in CensorPatterns)
                {
                    text = pattern.Replace(text, match => new string('*', match.Length));
                }
            }
            return text;
        }

        public static string ScrubAndSanitizeChatPayload(string rawInput)
        {
            if (string.IsNullOrEmpty(rawInput)) return string.Empty;

            string runningBuffer = rawInput;

            // Phase 1: Apply the Privacy Shield Patterns (Scrub Dates & PII)
            foreach (Regex pattern in PrivacyShieldPatterns)
            {
                runningBuffer = pattern.Replace(runningBuffer, match => new string('*', match.Length));
            }

            // Phase 2: Word Boundary Censor (shared with the in-game chat, see CensorWords)
            runningBuffer = CensorWords(runningBuffer);

            // Phase 3: Structural Engine Armor (Prevent UI-crashing injection scripts)
            runningBuffer = ApplyEngineArmor(runningBuffer);

            return runningBuffer;
        }

        private static string ApplyEngineArmor(string textIn)
        {
            string lower = textIn.ToLowerInvariant();
            if (lower.Contains("<voffset") || lower.Contains("<space") || lower.Contains("<quad") || lower.Contains("align="))
            {
                return "<color=#FF0000>[DETECTED RICH TEXT TAGS WHICH CAN BREAK THE CHAT]</color>";
            }

            if (Regex.IsMatch(textIn, @"<size=\d{3,}%>") || Regex.IsMatch(textIn, @"<size=[3-9]\d+"))
            {
                return "<color=#FF0000>[ILLEGAL TEXT]</color>";
            }

            return textIn;
        }
    }
}
