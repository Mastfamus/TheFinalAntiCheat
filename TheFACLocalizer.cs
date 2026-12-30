#nullable enable
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using UnityEngine;

namespace AmongUsPCMod
{
    public static class TheFACLocalizer
    {
        private const string Section = "14. Localizer & Chat";
        private const int MaxCachedPacksInMemory = 2;

        internal static ConfigEntry<bool>? EnableIncomingTranslation;
        internal static ConfigEntry<bool>? EnableOutgoingTranslation;
        internal static ConfigEntry<bool>? TranslateAnnouncements;
        internal static ConfigEntry<string>? IncomingLanguage;
        internal static ConfigEntry<string>? OutgoingLanguage;
        internal static ConfigEntry<string>? TranslationProvider;

        private sealed class LanguagePack
        {
            public readonly string LanguageName;
            public readonly Dictionary<string, string> ByKey = new(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Forward = new(StringComparer.OrdinalIgnoreCase);
            public int MaxPhraseWords = 1;
            public long LastUsedTicks;

            public LanguagePack(string languageName)
            {
                LanguageName = languageName;
                LastUsedTicks = DateTime.UtcNow.Ticks;
            }
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<string, LanguagePack> ActivePacks = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex RichTextTags = new(@"<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex TagSplitter = new(@"(<[^>]+>)", RegexOptions.Compiled);
        private static readonly Regex WordTokenizer = new(@"[\p{L}\p{N}']+", RegexOptions.Compiled);

        private static bool _bypassOutgoingHook;

        public static void InitConfig(ConfigFile config)
        {
            if (config == null) return;

            EnableIncomingTranslation = config.Bind(
                Section,
                "EnableIncomingTranslation",
                false,
                "True = Translate incoming chat messages into your IncomingLanguage."
            );

            EnableOutgoingTranslation = config.Bind(
                Section,
                "EnableOutgoingTranslation",
                false,
                "True = Translate your outgoing chat messages into your OutgoingLanguage."
            );

            TranslateAnnouncements = config.Bind(
                Section,
                "TranslateAnnouncements",
                false,
                "True = Translate automated mod announcements (lobby rules, welcome messages, recaps) into OutgoingLanguage before sending."
            );

            IncomingLanguage = config.Bind(
                Section,
                "IncomingLanguage",
                "Auto",
                "Target language for incoming messages (Auto = game language, or English, Spanish, SpanishLATAM, French, German, Italian, Portuguese, Russian, Japanese, Korean, ChineseSimplified, ChineseTraditional, Dutch, Irish, Bisaya)."
            );

            OutgoingLanguage = config.Bind(
                Section,
                "OutgoingLanguage",
                "English",
                "Target language for outgoing messages and announcements (English, Spanish, SpanishLATAM, French, German, Italian, Portuguese, Russian, Japanese, Korean, ChineseSimplified, ChineseTraditional, Dutch, Irish, Bisaya)."
            );

            TranslationProvider = config.Bind(
                Section,
                "TranslationProvider",
                "MyMemory",
                "Provider for full sentences not yet in local XML: Google, MyMemory, Lingva or OfflineXML. I strongly suggest you don't bother putting google translate as the provider because it will fail the request due to detecting that this isn't from the browser and of course there are no detected cookies."
            );
        }

        /// <summary>Clears cached packs so updated XML files are loaded lazily the next time chat is translated.</summary>
        public static void LoadTranslationAssets()
        {
            lock (Sync)
            {
                ActivePacks.Clear();
            }
        }

        private static LanguagePack GetOrLoadPack(string languageName)
        {
            if (ActivePacks.TryGetValue(languageName, out LanguagePack? existing))
            {
                existing.LastUsedTicks = DateTime.UtcNow.Ticks;
                return existing;
            }

            // Evict least-recently-used pack if we already have 2 packs in memory
            while (ActivePacks.Count >= MaxCachedPacksInMemory)
            {
                string? oldestKey = null;
                long oldestTicks = long.MaxValue;
                foreach (var kvp in ActivePacks)
                {
                    if (kvp.Value.LastUsedTicks < oldestTicks)
                    {
                        oldestTicks = kvp.Value.LastUsedTicks;
                        oldestKey = kvp.Key;
                    }
                }
                if (oldestKey != null) ActivePacks.Remove(oldestKey);
                else break;
            }

            var pack = new LanguagePack(languageName);
            string folder = ExpertManagerPlugin.FAC_TranslationsFolder;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                ParseXmlInto(Path.Combine(folder, languageName + ".xml"), pack.ByKey);
                ParseXmlInto(Path.Combine(folder, languageName + ".learned.xml"), pack.ByKey);

                // Build reverse/forward lookup against English + any learned companion XML
                var sourceByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.Equals(languageName, "English", StringComparison.OrdinalIgnoreCase))
                {
                    ParseXmlInto(Path.Combine(folder, "English.xml"), sourceByKey);
                    ParseXmlInto(Path.Combine(folder, "English.learned.xml"), sourceByKey);
                }

                // Also index any other *.learned.xml files so incoming foreign messages map directly
                if (Directory.Exists(folder))
                {
                    foreach (string learnedFile in Directory.GetFiles(folder, "*.learned.xml"))
                    {
                        string fileLang = Path.GetFileNameWithoutExtension(learnedFile);
                        if (fileLang.EndsWith(".learned", StringComparison.OrdinalIgnoreCase))
                            fileLang = fileLang.Substring(0, fileLang.Length - ".learned".Length);

                        if (!string.Equals(fileLang, languageName, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(fileLang, "English", StringComparison.OrdinalIgnoreCase))
                        {
                            ParseXmlInto(learnedFile, sourceByKey);
                        }
                    }
                }

                foreach (var entry in sourceByKey)
                {
                    if (pack.ByKey.TryGetValue(entry.Key, out string? targetText))
                    {
                        AddForwardMapping(pack, entry.Value, targetText);
                    }
                }
            }

            ActivePacks[languageName] = pack;
            return pack;
        }

        private static void AddForwardMapping(LanguagePack pack, string sourceText, string targetText)
        {
            string normSource = Normalize(sourceText);
            if (normSource.Length == 0 || pack.Forward.ContainsKey(normSource)) return;

            pack.Forward[normSource] = targetText;
            int wordCount = CountWords(normSource);
            if (wordCount > pack.MaxPhraseWords && wordCount <= 12)
                pack.MaxPhraseWords = wordCount;
        }

        private static int CountWords(string normalized)
        {
            int count = 1;
            for (int i = 0; i < normalized.Length; i++)
            {
                if (normalized[i] == ' ') count++;
            }
            return count;
        }

        private static void ParseXmlInto(string path, Dictionary<string, string> destination)
        {
            if (!File.Exists(path)) return;
            try
            {
                XDocument doc = XDocument.Load(path);
                if (doc.Root == null) return;

                foreach (XElement el in doc.Root.Elements())
                {
                    string tag = el.Name.LocalName;
                    if (!string.Equals(tag, "translation", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(tag, "string", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string? key = el.Attribute("name")?.Value;
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(el.Value))
                    {
                        destination[key.Trim()] = el.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[The FAC Localizer]: Failed parsing '{Path.GetFileName(path)}': {ex.Message}");
            }
        }

        internal static void RegisterLiveLearnedPair(string sourceLang, string targetLang, string sourceText, string targetText)
        {
            lock (Sync)
            {
                string key = FACOnlineTranslator.BuildDeterministicKey(sourceText);

                if (ActivePacks.TryGetValue(targetLang, out LanguagePack? dstPack))
                {
                    dstPack.ByKey[key] = targetText;
                    AddForwardMapping(dstPack, sourceText, targetText);
                }

                if (ActivePacks.TryGetValue(sourceLang, out LanguagePack? srcPack))
                {
                    srcPack.ByKey[key] = sourceText;
                    AddForwardMapping(srcPack, targetText, sourceText);
                }
            }
        }

        private static string Normalize(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            return Regex.Replace(input.Trim(), @"\s+", " ").ToLowerInvariant();
        }

        // Fast O(N) token-window lookup — zero compiled regexes, zero RAM bloat
        private static string ApplyPack(string chatText, LanguagePack pack, out bool fullExactMatch)
        {
            fullExactMatch = false;
            if (pack.Forward.Count == 0) return chatText;

            string lookupText = Normalize(RichTextTags.Replace(chatText, string.Empty));
            if (lookupText.Length == 0) return chatText;

            if (pack.Forward.TryGetValue(lookupText, out string? translated))
            {
                fullExactMatch = true;
                Match openingColor = Regex.Match(chatText, @"^\s*(<color=[^>]+>)", RegexOptions.IgnoreCase);
                Match closingColor = Regex.Match(chatText, @"(</color>)\s*$", RegexOptions.IgnoreCase);
                return openingColor.Success && closingColor.Success
                    ? openingColor.Value + translated + closingColor.Value
                    : translated;
            }

            string[] pieces = TagSplitter.Split(chatText);
            bool changed = false;

            for (int i = 0; i < pieces.Length; i++)
            {
                string piece = pieces[i];
                if (piece.Length == 0 || piece[0] == '<') continue;

                MatchCollection tokens = WordTokenizer.Matches(piece);
                if (tokens.Count == 0) continue;

                var sb = new StringBuilder(piece.Length + 16);
                int cursor = 0;
                int t = 0;

                while (t < tokens.Count)
                {
                    int maxSpan = Math.Min(pack.MaxPhraseWords, tokens.Count - t);
                    bool matchedSpan = false;

                    for (int span = maxSpan; span >= 1; span--)
                    {
                        var phraseBuilder = new StringBuilder();
                        for (int k = 0; k < span; k++)
                        {
                            if (k > 0) phraseBuilder.Append(' ');
                            phraseBuilder.Append(tokens[t + k].Value.ToLowerInvariant());
                        }

                        if (pack.Forward.TryGetValue(phraseBuilder.ToString(), out string? replacement))
                        {
                            int startIdx = tokens[t].Index;
                            int endIdx = tokens[t + span - 1].Index + tokens[t + span - 1].Length;

                            sb.Append(piece, cursor, startIdx - cursor);
                            sb.Append(replacement);
                            cursor = endIdx;
                            t += span;
                            changed = true;
                            matchedSpan = true;
                            break;
                        }
                    }

                    if (!matchedSpan) t++;
                }

                if (cursor > 0)
                {
                    sb.Append(piece, cursor, piece.Length - cursor);
                    pieces[i] = sb.ToString();
                }
            }

            return changed ? string.Concat(pieces) : chatText;
        }

        private static bool IsIncomingOn => EnableIncomingTranslation != null && EnableIncomingTranslation.Value;
        private static bool IsOutgoingOn => EnableOutgoingTranslation != null && EnableOutgoingTranslation.Value;
        private static bool IsAnnouncementsOn => TranslateAnnouncements != null && TranslateAnnouncements.Value;

        private static string ResolveIncomingLanguage()
        {
            string cfg = IncomingLanguage != null ? IncomingLanguage.Value.Trim() : "Auto";
            if (!string.IsNullOrWhiteSpace(cfg) && !string.Equals(cfg, "Auto", StringComparison.OrdinalIgnoreCase))
                return cfg;

            try
            {
                if (TranslationController.Instance != null && TranslationController.Instance.currentLanguage != null)
                    return TranslationController.Instance.currentLanguage.languageID.ToString();
            }
            catch { }

            return "English";
        }

        private static string ResolveOutgoingLanguage()
        {
            string cfg = OutgoingLanguage != null ? OutgoingLanguage.Value.Trim() : "English";
            return string.IsNullOrWhiteSpace(cfg) ? "English" : cfg;
        }

        private static string ResolveProvider()
        {
            string cfg = TranslationProvider != null ? TranslationProvider.Value.Trim() : "Google";
            return string.IsNullOrWhiteSpace(cfg) ? "Google" : cfg;
        }

        public static string GetText(string key, string fallback = "")
        {
            if (string.IsNullOrWhiteSpace(key)) return fallback;

            string lang = ResolveIncomingLanguage();
            lock (Sync)
            {
                LanguagePack pack = GetOrLoadPack(lang);
                if (pack.ByKey.TryGetValue(key.Trim(), out string? localized) && !string.IsNullOrWhiteSpace(localized))
                    return localized;

                if (!string.Equals(lang, "English", StringComparison.OrdinalIgnoreCase))
                {
                    LanguagePack engPack = GetOrLoadPack("English");
                    if (engPack.ByKey.TryGetValue(key.Trim(), out string? engText) && !string.IsNullOrWhiteSpace(engText))
                        return engText;
                }
            }

            return fallback;
        }

        // =====================================================================
        // ANNOUNCEMENT TRANSLATION HOOK (Called from SendSteamChatMessage)
        // =====================================================================
        internal static bool TryQueueTranslatedAnnouncement(string rawMessage, Action<string> enqueuePrepared)
        {
            if (!IsAnnouncementsOn || string.IsNullOrWhiteSpace(rawMessage)) return false;

            string outLang = ResolveOutgoingLanguage();
            if (string.Equals(outLang, "English", StringComparison.OrdinalIgnoreCase)) return false;

            string provider = ResolveProvider();
            string clean = RichTextTags.Replace(rawMessage, string.Empty).Trim();
            if (clean.Length == 0) return false;

            bool fullMatch = false;
            lock (Sync)
            {
                LanguagePack pack = GetOrLoadPack(outLang);
                string localResult = ApplyPack(clean, pack, out fullMatch);
                if (fullMatch || string.Equals(provider, "OfflineXML", StringComparison.OrdinalIgnoreCase))
                {
                    enqueuePrepared(localResult);
                    return true;
                }
            }

            MonoBehaviour? host = PlayerControl.LocalPlayer != null
                ? (MonoBehaviour)PlayerControl.LocalPlayer
                : FACIl2Cpp.TryGetHud();

            if (host == null) return false;

            // When no translation can be delivered (request failed, same text came back) the plain announcement is queued instead of being lost.
            // A false return means nothing was queued here, so the caller sends the announcement the normal way.
            return FACOnlineTranslator.TranslateAndSaveToXmlAsync(host, provider, "English", outLang, clean,
                translated => enqueuePrepared(translated),
                () => enqueuePrepared(clean));
        }

        // =====================================================================
        // OUTGOING PLAYER CHAT PATCH
        // =====================================================================
        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.RpcSendChat))]
        [HarmonyPrefix]
        public static bool TranslateOutgoingChat(global::PlayerControl __instance, [HarmonyArgument(0)] ref string chatText)
        {
            if (_bypassOutgoingHook) return true;
            if (__instance == null || !__instance.AmOwner) return true;
            if (ExpertManagerPlugin.IsAutomatedChatSend) return true;

            if (!IsOutgoingOn || string.IsNullOrWhiteSpace(chatText)) return true;
            if (chatText.TrimStart().StartsWith("/", StringComparison.Ordinal)) return true;

            string outLang = ResolveOutgoingLanguage();
            string provider = ResolveProvider();
            bool fullMatch = false;

            lock (Sync)
            {
                LanguagePack pack = GetOrLoadPack(outLang);
                string localResult = ApplyPack(chatText, pack, out fullMatch);
                if (fullMatch || string.Equals(provider, "OfflineXML", StringComparison.OrdinalIgnoreCase))
                {
                    chatText = localResult;
                    return true;
                }
            }

            string original = chatText;
            string sourceLang = ResolveIncomingLanguage();
            global::PlayerControl player = __instance;

            // The vanilla send is skipped only while a translation request is really running. If it cannot be queued, or later fails or
            // returns the same text, the original message is sent as typed, so a chat message is never silently swallowed.
            bool queued = FACOnlineTranslator.TranslateAndSaveToXmlAsync(player, provider, sourceLang, outLang, original,
                translated => SendOutgoingChat(player, translated),
                () => SendOutgoingChat(player, original));

            return !queued;
        }

        // Vanilla RpcSendChat, with this file's own outgoing hook switched off so the text is not translated a second time.
        private static void SendOutgoingChat(global::PlayerControl? player, string text)
        {
            if (player == null || string.IsNullOrWhiteSpace(text)) return;

            _bypassOutgoingHook = true;
            try
            {
                player.RpcSendChat(text);
            }
            finally
            {
                _bypassOutgoingHook = false;
            }
        }

        // =====================================================================
        // INCOMING CHAT PATCH
        // =====================================================================
        [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
        [HarmonyPrefix]
        public static void TranslateIncomingChatPrefix(
            global::ChatController __instance,
            [HarmonyArgument(0)] global::PlayerControl sourcePlayer,
            [HarmonyArgument(1)] ref string chatText)
        {
            if (ExpertManagerPlugin.IsLocalFeedbackSend || ExpertManagerPlugin.IsAutomatedChatSend) return;
            if (sourcePlayer != null && sourcePlayer.AmOwner && IsOutgoingOn) return;

            if (!IsIncomingOn || string.IsNullOrWhiteSpace(chatText)) return;
            if (chatText.TrimStart().StartsWith("/", StringComparison.Ordinal)) return;

            string inLang = ResolveIncomingLanguage();
            bool fullMatch = false;

            lock (Sync)
            {
                LanguagePack pack = GetOrLoadPack(inLang);
                chatText = ApplyPack(chatText, pack, out fullMatch);
            }

            string provider = ResolveProvider();
            if (!fullMatch && !string.Equals(provider, "OfflineXML", StringComparison.OrdinalIgnoreCase) && __instance != null)
            {
                string rawIncoming = RichTextTags.Replace(chatText, string.Empty).Trim();
                string senderName = sourcePlayer != null && sourcePlayer.Data != null ? sourcePlayer.Data.PlayerName : "Player";
                string assumedSourceLang = ResolveOutgoingLanguage();

                FACOnlineTranslator.TranslateAndSaveToXmlAsync(__instance, provider, assumedSourceLang, inLang, rawIncoming, translated =>
                {
                    if (__instance == null) return;
                    ExpertManagerPlugin.SendLocalCommandFeedback($"<color=#87CEFA>[Translated - {senderName}]:</color> {translated}");
                });
            }
        }
    }

    internal static class FACOnlineTranslator
    {
        private static readonly HttpClient Client = CreateClient();
        private static readonly HashSet<string> InFlight = new(StringComparer.Ordinal);
        private static readonly object FileLock = new();

        private static string LearnedDir => ExpertManagerPlugin.FAC_TranslationsFolder;

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            if (OperatingSystem.IsAndroid())
                handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;

            var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
            return http;
        }

        /// <summary>
        /// Starts a translation. Returns true when a request was queued: then exactly one of the callbacks follows, onTranslated with the
        /// translation or onNoTranslation (optional) when none could be delivered (network error, bad answer, same text back).
        /// Returns false when nothing was queued (empty or too long text, the same text already in flight), and no callback follows.
        /// </summary>
        internal static bool TranslateAndSaveToXmlAsync(
            MonoBehaviour host,
            string provider,
            string sourceLangName,
            string targetLangName,
            string rawText,
            Action<string> onTranslated,
            Action? onNoTranslation = null)
        {
            if (host == null || string.IsNullOrWhiteSpace(rawText)) return false;

            string clean = rawText.Trim();
            if (clean.Length == 0 || clean.Length > 500) return false;

            string targetIso = MapToIsoCode(targetLangName);
            string flightKey = $"{provider}|{targetIso}|{clean}";

            lock (FileLock)
            {
                if (!InFlight.Add(flightKey)) return false;
            }

            try
            {
                FACIl2Cpp.Run(host, CoTranslateAndPersist(provider, sourceLangName, targetLangName, targetIso, clean, flightKey, onTranslated, onNoTranslation));
            }
            catch (Exception ex)
            {
                lock (FileLock) InFlight.Remove(flightKey);
                LogTranslateFailure(provider, ex);
                return false;
            }

            return true;
        }

        private static IEnumerator CoTranslateAndPersist(
            string provider,
            string sourceLangName,
            string targetLangName,
            string targetIso,
            string cleanText,
            string flightKey,
            Action<string> onTranslated,
            Action? onNoTranslation)
        {
            // Building the request can throw straight away (bad URL, disposed client), outside of the task, and a coroutine must not let
            // that escape. There is no yield inside this try, so it can have a catch.
            Task<string>? task = null;
            try
            {
                string url = BuildProviderUrl(provider, targetIso, cleanText);
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
                    task = Client.GetStringAsync(uri);
                else
                    LogTranslateFailure(provider, new UriFormatException("the request URL is invalid: " + url));
            }
            catch (Exception ex)
            {
                LogTranslateFailure(provider, ex);
            }

            if (task != null)
            {
                while (!task.IsCompleted)
                    yield return null;
            }

            lock (FileLock) InFlight.Remove(flightKey);

            string? translated = null;
            if (task != null)
            {
                if (task.IsFaulted)
                {
                    LogTranslateFailure(provider, task.Exception?.GetBaseException());
                }
                else if (task.IsCanceled)
                {
                    LogTranslateFailure(provider, null);
                }
                else
                {
                    string? parsed = ParseProviderResponse(provider, task.Result);
                    if (!string.IsNullOrWhiteSpace(parsed)) translated = parsed.Trim();
                }
            }

            if (translated == null || string.Equals(translated, cleanText, StringComparison.OrdinalIgnoreCase))
            {
                try { onNoTranslation?.Invoke(); } catch (Exception ex) { System.Console.WriteLine($"[The FAC Localizer]: fallback failed: {ex.Message}"); }
                yield break;
            }

            SavePairToLocalXml(sourceLangName, targetLangName, cleanText, translated);

            try { onTranslated(translated); } catch { }
        }

        // One console line per 30 s at most, so a dead network does not flood the log on every chat message.
        private static long _nextFailureLogTick;

        private static void LogTranslateFailure(string provider, Exception? ex)
        {
            long now = Environment.TickCount64;
            if (now < _nextFailureLogTick) return;
            _nextFailureLogTick = now + 30000;

            System.Console.WriteLine($"[The FAC Localizer]: '{provider}' translation failed: {ex?.Message ?? "the request timed out or was cancelled"} (further failures are logged at most every 30 s).");
        }

        private static void SavePairToLocalXml(string sourceLang, string targetLang, string sourceText, string targetText)
        {
            try
            {
                string dir = LearnedDir;
                if (string.IsNullOrWhiteSpace(dir)) return;

                Directory.CreateDirectory(dir);
                string entryKey = BuildDeterministicKey(sourceText);

                UpsertXmlEntry(Path.Combine(dir, $"{sourceLang}.learned.xml"), entryKey, sourceText);
                UpsertXmlEntry(Path.Combine(dir, $"{targetLang}.learned.xml"), entryKey, targetText);

                TheFACLocalizer.RegisterLiveLearnedPair(sourceLang, targetLang, sourceText, targetText);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[The FAC Localizer]: Failed saving learned translation XML: {ex.Message}");
            }
        }

        private static void UpsertXmlEntry(string filePath, string key, string value)
        {
            lock (FileLock)
            {
                XDocument doc;
                if (File.Exists(filePath))
                {
                    doc = XDocument.Load(filePath);
                    if (doc.Root == null)
                        doc = new XDocument(new XElement("resources"));
                }
                else
                {
                    doc = new XDocument(
                        new XDeclaration("1.0", "utf-8", null),
                        new XElement("resources"));
                }

                XElement? existing = doc.Root!.Elements()
                    .FirstOrDefault(e => string.Equals(e.Attribute("name")?.Value, key, StringComparison.Ordinal));

                if (existing != null)
                    existing.Value = value;
                else
                    doc.Root!.Add(new XElement("translation", new XAttribute("name", key), value));

                doc.Save(filePath);
            }
        }

        internal static string BuildDeterministicKey(string text)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text.Trim().ToLowerInvariant()));
            return "Chat_" + Convert.ToHexString(hash, 0, 6);
        }

        private static string BuildProviderUrl(string provider, string targetIso, string text)
        {
            string encoded = Uri.EscapeDataString(text);
            string target = Uri.EscapeDataString(targetIso);
            return provider.ToLowerInvariant() switch
            {
                // MyMemory: source language auto-detected, "|" sent escaped
                "mymemory" => "https://api.mymemory.translated.net/get?q=" + encoded + "&langpair=Autodetect%7C" + target,
                // Lingva (public instance): /api/v1/{source}/{target}/{text}
                "lingva"   => "https://lingva.ml/api/v1/auto/" + target + "/" + encoded,
                // Google's keyless web endpoint (the default provider)
                _          => "https://translate.googleapis.com/translate_a/single?client=dict-chrome-ex&sl=auto&tl=" + target + "&dt=t&q=" + encoded
            };
        }


        private static string? ParseProviderResponse(string provider, string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                switch (provider.ToLowerInvariant())
                {
                    case "mymemory":
                    {
                        // MyMemory answers with HTTP 200 even for errors (e.g. "PLEASE SELECT TWO DISTINCT LANGUAGES" with responseStatus 403);
                        // only responseStatus 200 is a real translation, anything else must never be shown or saved as a learned pair.
                        if (!Regex.IsMatch(json, "\"responseStatus\"\\s*:\\s*\"?200\"?\\s*[,}]")) return null;

                        Match m = Regex.Match(json, "\"translatedText\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
                        return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
                    }
                    case "lingva":
                    {
                        Match m = Regex.Match(json, "\"translation\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
                        return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
                    }
                    default:
                    {
                        MatchCollection matches = Regex.Matches(json, "\\[\\s*\"((?:\\\\.|[^\"\\\\])*)\"\\s*,\\s*\"(?:\\\\.|[^\"\\\\])*\"");
                        if (matches.Count == 0) return null;
                        var sb = new StringBuilder();
                        foreach (Match m in matches)
                            sb.Append(Regex.Unescape(m.Groups[1].Value));
                        return sb.ToString();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static string MapToIsoCode(string lang)
        {
            return lang.ToLowerInvariant() switch
            {
                "bisaya" => "ceb",
                "chinesesimplified" or "schinese" => "zh-CN",
                "chinesetraditional" or "tchinese" => "zh-TW",
                "dutch" => "nl",
                "english" => "en",
                "french" => "fr",
                "german" => "de",
                "irish" => "ga",
                "italian" => "it",
                "japanese" => "ja",
                "korean" => "ko",
                "portuguese" or "brazilian" => "pt",
                "russian" => "ru",
                "spanish" or "spanishlatam" => "es",
                _ => "en"
            };
        }
    }
}
