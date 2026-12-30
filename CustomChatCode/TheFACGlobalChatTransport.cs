#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;
using HarmonyLib;
using UnityEngine.Networking;
using System.Linq;

namespace AmongUsPCMod
{
    internal static class FACGlobalChatTransport
    {
     
      
        private const string Section = "Main Menu - Community Chat";
        private const string DefaultRelayUrl = "https://fac-chat-relay.thefac.workers.dev";
        private const string DefaultChatKey = "TheFAC-community-chat";

        internal static ConfigEntry<bool>? Enabled;
        internal static ConfigEntry<string>? RelayUrl;
        internal static ConfigEntry<float>? PollSeconds;
        internal static ConfigEntry<float>? ClosedPollSeconds;
        internal static ConfigEntry<float>? InGamePollSeconds;
        internal static ConfigEntry<int>? MaxSendsPerMinute;
        internal static ConfigEntry<int>? MaxInboundKilobytesPerMinute;
        internal static ConfigEntry<string>? ChatKey;

        // New Feature Configuration Registers
        internal static ConfigEntry<bool>? ShareLobbyToModusers;
        internal static ConfigEntry<bool>? ShareLobbyToFriendsOnly;

        private const int MaxMessageChars = 120;
        private const int MaxNameChars = 20;
        private const int MaxBodyChars = 16 * 1024; 
        private const int MaxLinesPerPoll = 16;
        private const int MaxOutbox = 20;
        private static readonly HashSet<string> seenIncomingMsgIds = new HashSet<string>();
        private static readonly Dictionary<string, float> lastResendCheckByPeer = new Dictionary<string, float>();

        internal static string GetLocalTokenForOverlay() => LocalToken();


        private static readonly Queue<KeyValuePair<string, string>> outbox = new Queue<KeyValuePair<string, string>>();
        private static double bucket = 3.0;
        private static float bucketStamp = -1f;
        private static long cursor = -1;
     // private static int runId;
        private static int failures;
        private static float retryAt;
        private static float lastPollOkAt = -1000f;
        private static float inboundWindowStart = -100f;
        private static int inboundChars;
        private static volatile bool wakeRequested;
        private static bool bound;

  
        internal static string StatusLine { get; private set; } = "<color=#8A8A8A>relay: off</color>";

        internal static void InitConfig(ConfigFile config)
        {
            if (config == null || bound) return;

            Enabled = config.Bind(Section, "Enabled", false, "True = Allows communication with other mod users through the custom chat.");
            RelayUrl = config.Bind(Section, "RelayUrl", DefaultRelayUrl, "The server URL (Cloudflare Worker) endpoint.");
            PollSeconds = config.Bind(Section, "PollSeconds", 30f, "Seconds between polls when chat window is OPEN.");
            ClosedPollSeconds = config.Bind(Section, "ClosedPollSeconds", 40f, "Seconds between polls when chat window is CLOSED.");
            InGamePollSeconds = config.Bind(Section, "InGamePollSeconds", 240f, "Seconds between background polls during an active match (keeps local chat log synced).");
            MaxSendsPerMinute = config.Bind(Section, "MaxSendsPerMinute", 16, "Max outgoing message actions permitted per minute.");
            MaxInboundKilobytesPerMinute = config.Bind(Section, "MaxInboundKilobytesPerMinute", 64, "Data throttling window rule.");
            ChatKey = config.Bind(Section, "ChatKey", DefaultChatKey, "This is the chat's specific key. The global defult one is TheFAC-community-chat. You can change it and users that have the same ChatKey can communicate with you. Useful for making friend chats.");

            // Feature Hooks: Default state explicitly locked to false (OFF) to ensure privacy compliance
            ShareLobbyToModusers = config.Bind("Main Menu - Lobby Sharing API", "ShareLobbyToModusers", false, "True = Automatically publishes room code, room capacity, player count, host name ,game status to the custom chat.");
            ShareLobbyToFriendsOnly = config.Bind("Main Menu - Lobby Sharing API", "ShareLobbyToFriendsOnly", false, "True = Only send the lobby manifest (the data from ShareLobbyToModusers) to your custom ChatKey pool.");

            bound = true;
        }

        internal static void Ensure()
        {
            if (bound) return;
            try
            {
                var plugin = ExpertManagerPlugin.Instance;
                if (plugin != null) InitConfig(plugin.Config);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Community Chat]: config binding failed: " + ex.Message);
            }
        }

        private static bool IsEnabled(out string baseUrl)
        {
            baseUrl = string.Empty;
            Ensure();
            if (Enabled == null || !Enabled.Value || RelayUrl == null) return false;

            string url = (RelayUrl.Value ?? string.Empty).Trim().TrimEnd('/');
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.Length < 12 || url.IndexOfAny(new[] { ' ', '\t', '\n', '\r' }) >= 0) return false;

            baseUrl = url;
            return true;
        }

        internal static void RequestPollNow()
        {
            wakeRequested = true;
        }

        private static string Clean(string raw, int maxChars)
        {
            // INTERNAL API EXEMPTION ROUTING: Bypass standard string sizing if the protected internal marker matches
            if (raw != null && raw.StartsWith("_fac_internal_api_bypass_|", StringComparison.Ordinal))
            {
                return raw; 
            }

            string text = (raw ?? string.Empty).RemoveHtmlTags();            
            text = text.Replace("<", string.Empty).Replace(">", string.Empty); 
            text = FACChatAntiCheat.FilterInvisibleCharacters(text);        
            text = text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Replace('|', '/').Trim();
            return text.Length > maxChars ? text.Substring(0, maxChars) : text;
        }

        // ------------------------------------------------------------------ encryption engine
        // Every packet gets their own SHA-256/HMAC hash and AES-256 2nd encryption layer on top of HTTPS protocol
      private static byte[]? encKey;
private static byte[]? macKey;
private static string keyedFor = "\u0001";
private static byte[]? defaultEncKey;
private static byte[]? defaultMacKey;
private static bool warnedCrypto;

private static bool EnsureKeys(bool enforceGlobalDefault = false)
{
    if (enforceGlobalDefault)
    {
        if (defaultEncKey == null || defaultMacKey == null)
        {
            using var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(DefaultChatKey, Encoding.UTF8.GetBytes("TheFAC-community-chat-v1"), 10000, System.Security.Cryptography.HashAlgorithmName.SHA256);
            byte[] material = kdf.GetBytes(64);
            defaultEncKey = new byte[32]; defaultMacKey = new byte[32];
            Buffer.BlockCopy(material, 0, defaultEncKey, 0, 32);
            Buffer.BlockCopy(material, 32, defaultMacKey, 0, 32);
        }
        encKey = defaultEncKey;
        macKey = defaultMacKey;
        keyedFor = DefaultChatKey;
        return true;
    }

    string pass = ((ChatKey != null ? ChatKey.Value : DefaultChatKey) ?? string.Empty).Trim();
    if (pass.Length == 0)
    {
        encKey = null; macKey = null; keyedFor = string.Empty;
        return false;
    }

    if (encKey != null && macKey != null && string.Equals(pass, keyedFor, StringComparison.Ordinal)) return true;

    using (var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(pass, Encoding.UTF8.GetBytes("TheFAC-community-chat-v1"), 10000, System.Security.Cryptography.HashAlgorithmName.SHA256))
    {
        byte[] material = kdf.GetBytes(64);
        encKey = new byte[32]; macKey = new byte[32];
        Buffer.BlockCopy(material, 0, encKey, 0, 32);
        Buffer.BlockCopy(material, 32, macKey, 0, 32);
    }
    keyedFor = pass;
    return true;
}


        private static string ToBase64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[]? FromBase64Url(string text)
        {
            try
            {
                string padded = text.Replace('-', '+').Replace('_', '/');
                switch (padded.Length % 4)
                {
                    case 2: padded += "=="; break;
                    case 3: padded += "="; break;
                    case 1: return null;
                }
                return Convert.FromBase64String(padded);
            }
            catch { return null; }
        }

        private static string? Encode(string name, string text, bool enforceGlobalDefault = false)
        {
            string inner = name + "|" + text;
            try
            {
                if (!EnsureKeys(enforceGlobalDefault)) return "p1." + inner;

                byte[] plain = Encoding.UTF8.GetBytes(inner);
                byte[] iv = new byte[16];
                using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(iv);

                byte[] cipher;
                using (var aes = System.Security.Cryptography.Aes.Create())
                {
                    aes.Key = encKey!; aes.IV = iv;
                    aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                    aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                    using (var encryptor = aes.CreateEncryptor()) cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
                }

                byte[] blob = new byte[16 + cipher.Length + 32];
                Buffer.BlockCopy(iv, 0, blob, 0, 16);
                Buffer.BlockCopy(cipher, 0, blob, 16, cipher.Length);
                using (var hmac = new System.Security.Cryptography.HMACSHA256(macKey!))
                {
                    byte[] tag = hmac.ComputeHash(blob, 0, 16 + cipher.Length);
                    Buffer.BlockCopy(tag, 0, blob, 16 + cipher.Length, 32);
                }
                return "e1." + ToBase64Url(blob);
            }
            catch (Exception ex)
            {
                if (!warnedCrypto)
                {
                    warnedCrypto = true;
                    System.Console.WriteLine("[FAC Community Chat]: Encryption fault: " + ex.Message);
                }
                return null;
            }
        }

        private static bool TryDecode(string payload, out string name, out string text)
        {
            name = string.Empty; text = string.Empty;
            try
             {
         bool decrypted = EnsureKeys(enforceGlobalDefault: false);
          if (TryDecodeInner(payload, decrypted, out name, out text)) return true;
         decrypted = EnsureKeys(enforceGlobalDefault: true);
        return TryDecodeInner(payload, decrypted, out name, out text);
    }
           catch { return false; }
        }
                 private static bool TryDecodeInner(string payload, bool encrypted, out string name, out string text)
{
          name = string.Empty; text = string.Empty;
         if (payload.StartsWith("p1.", StringComparison.Ordinal))
      {
        if (encrypted) return false;
           string inner = payload.Substring(3);
          int bar = inner.IndexOf('|');
           if (bar < 1) return false;
               name = inner.Substring(0, bar); text = inner.Substring(bar + 1);
              return true;
                       }
                 if (payload.StartsWith("e1.", StringComparison.Ordinal))
           {
       if (!encrypted) return false;
      byte[]? blob = FromBase64Url(payload.Substring(3));
       if (blob == null || blob.Length < 64 || (blob.Length - 48) % 16 != 0) return false;
       int macStart = blob.Length - 32;
         byte[] expected;
         using (var hmac = new System.Security.Cryptography.HMACSHA256(macKey!)) expected = hmac.ComputeHash(blob, 0, macStart);
    int difference = 0;
         for (int i = 0; i < 32; i++) difference |= expected[i] ^ blob[macStart + i];
      if (difference != 0) return false;
    byte[] iv = new byte[16];
     Buffer.BlockCopy(blob, 0, iv, 0, 16);
      byte[] plain;
       using (var aes = System.Security.Cryptography.Aes.Create())
       {
       aes.Key = encKey!; aes.IV = iv;
        aes.Mode = System.Security.Cryptography.CipherMode.CBC;
    aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
       using (var decryptor = aes.CreateDecryptor()) plain = decryptor.TransformFinalBlock(blob, 16, macStart - 16);
       }
             string innerStr = Encoding.UTF8.GetString(plain);
                int barIdx = innerStr.IndexOf('|');
              if (barIdx < 1) return false;
                name = innerStr.Substring(0, barIdx); text = innerStr.Substring(barIdx + 1);
         return true;
        }
       return false;
     }
        internal static void Enqueue(string senderName, string text, string msgId = "", string dmTarget = "")
        {
            if (!IsEnabled(out _)) return;
            string name = Clean(senderName, MaxNameChars);
            string message = Clean(text, MaxMessageChars);
            if (name.Length == 0) name = "Player";
            if (message.Length == 0) return;

            if (!message.StartsWith("_fac_internal_api_bypass_|", StringComparison.Ordinal))
            {
                string id = string.IsNullOrEmpty(msgId) ? Guid.NewGuid().ToString("N").Substring(0, 8) : msgId;
                string cleanTarget = Clean(dmTarget, MaxNameChars).Replace(":", string.Empty);

                message = !string.IsNullOrEmpty(cleanTarget)
                    ? $"_fac_dm:{id}:{cleanTarget}|{message}"
                    : $"_fac_msg:{id}|{message}";
            }

            lock (outbox)
            {
                if (outbox.Count >= MaxOutbox) return;
                outbox.Enqueue(new KeyValuePair<string, string>(name, message));
            }
            RequestPollNow();
        }

        private static void EnqueueAck(string msgId)
        {
            if (string.IsNullOrEmpty(msgId) || !IsEnabled(out _)) return;
            string ackPayload = $"_fac_ack:{msgId}:{LocalToken()}";
            lock (outbox)
            {
                if (outbox.Count >= MaxOutbox) return;
                foreach (var item in outbox)
                {
                    if (item.Key == "ACK" && item.Value == ackPayload) return;
                }
                outbox.Enqueue(new KeyValuePair<string, string>("ACK", ackPayload));
            }
            // Intentionally omits RequestPollNow() so ACKs piggyback on the next scheduled poll
        }

        private static void TryResendUndeliveredToPeer(string peerToken)
        {
            if (string.IsNullOrEmpty(peerToken)) return;

            float now = Time.unscaledTime;
            if (lastResendCheckByPeer.TryGetValue(peerToken, out float lastCheck) && (now - lastCheck) < 30f)
                return;

            lastResendCheckByPeer[peerToken] = now;

            var pending = FACMainMenuFriendsOverlay.GetUndeliveredMessages(maxCount: 2);
            foreach (var entry in pending)
            {
                if ((now - entry.LastSentTime) < 15f) continue;

                string msgPrefix = $"_fac_msg:{entry.MsgId}|";
                string dmPrefix = $"_fac_dm:{entry.MsgId}:";
                bool alreadyQueued = false;
                lock (outbox)
                {
                    foreach (var item in outbox)
                    {
                        if (item.Value.StartsWith(msgPrefix, StringComparison.Ordinal) ||
                            item.Value.StartsWith(dmPrefix, StringComparison.Ordinal))
                        {
                            alreadyQueued = true;
                            break;
                        }
                    }
                }

                if (!alreadyQueued)
                {
                    entry.LastSentTime = now;
                    Enqueue(entry.SenderName, entry.Text, entry.MsgId, entry.DmTarget);
                    break; // At most 1 resend per check to stay within rate limits
                }
            }
        }
            private static KeyValuePair<string, string>? TakeOutgoing()
        {
            int perMinute = Mathf.Clamp(MaxSendsPerMinute != null ? MaxSendsPerMinute.Value : 16, 1, 30);
            float now = Time.unscaledTime;
            if (bucketStamp < 0f) bucketStamp = now;
            bucket = Math.Min(perMinute, bucket + (now - bucketStamp) * perMinute / 60.0);
            bucketStamp = now;
            if (bucket < 1.0) return null;
            lock (outbox)
            {
                if (outbox.Count == 0) return null;
                bucket -= 1.0;
                return outbox.Dequeue();
            }
        }

	private static string cachedFriendCode = string.Empty;
	private static string cachedFriendToken = string.Empty;
	private static string guestToken = string.Empty;
         private static string LocalToken()
          {
         string friendCode = string.Empty;
       try 
        {
         friendCode = FACGlobalNetworkAuthority.GetLocalFriendCode(); 
         }
           catch { }
         if (friendCode.Length > 0)
     {
     if (!string.Equals(friendCode, cachedFriendCode, StringComparison.Ordinal))
       {
        cachedFriendCode = friendCode;
         cachedFriendToken = FACMainMenuFriendsOverlay.Compute6DigitCryptographicToken(friendCode);
          }
       return cachedFriendToken;
          }
            if (guestToken.Length == 0) guestToken = "G" + UnityEngine.Random.Range(0, 0xFFFFF).ToString("X5");
         return guestToken;
            }
          private static float CurrentWaitSeconds()
      {
    bool inMatch = !AmongUsPCMod.GameState.IsNotJoined && !AmongUsPCMod.GameState.IsLobby;
    if (inMatch)
    {
        return Mathf.Clamp(InGamePollSeconds != null ? InGamePollSeconds.Value : 240f, 30f, 280f);
    }

    float open = Mathf.Clamp(PollSeconds != null ? PollSeconds.Value : 30f, 3f, 60f);
    if (FACMainMenuFriendsOverlay.IsChatWindowOpen) return open;
    float closed = Mathf.Clamp(ClosedPollSeconds != null ? ClosedPollSeconds.Value : 40f, 5f, 120f);
    return Mathf.Max(open, closed);
     }

// ------------------------------------------------------------------ execution clocks
private static int relayRunId;
private static MonoBehaviour? activeRelayHost;
private static float lastRelayHeartbeatTime = -999f;
private static float lastHttpRequestTime = -999f;
private const float MinRequestGapSeconds = 4.0f; // Minimum spacing between ANY two worker requests

internal static void EnsureRelayStarted(MonoBehaviour? preferredHost = null)
{
    try
    {
        MonoBehaviour? host = preferredHost;
        if (host == null && !AmongUsPCMod.GameState.IsNotJoined)
            host = global::AmongUsClient.Instance;
        if (host == null)
            host = UnityEngine.Object.FindObjectOfType<global::MainMenuManager>();
        if (host == null) return;

        // Restart ONLY if the previous host object was destroyed (scene change) OR heartbeat stalled > 15s
        bool hostChanged = activeRelayHost == null || activeRelayHost != host;
        bool stalled = (Time.realtimeSinceStartup - lastRelayHeartbeatTime) > 15.0f;
        if (!hostChanged && !stalled) return;

        int run = relayRunId + 1;
        if (FACIl2Cpp.Run(host, CoPollLoop(run)))
        {
            relayRunId = run;
            activeRelayHost = host;
            lastRelayHeartbeatTime = Time.realtimeSinceStartup;
        }
    }
    catch { }
}

private static int broadcastGameId = -1;
private static bool broadcastRunning;

internal static void ResetLobbyBroadcastState()
{
    broadcastGameId = -1;
    broadcastRunning = false;
}

internal static void TryStartLobbyBroadcast()
{
    try
    {
        var client = AmongUsClient.Instance;
        if (client == null || !client.AmHost) return;

        // Always attach relay to AmongUsClient (survives lobby <-> game transitions)
        EnsureRelayStarted(client);

        if (broadcastRunning) return;

        int gameId = client.GameId;
        if (gameId != 0 && gameId == broadcastGameId) return;

        broadcastRunning = true;
        if (!FACIl2Cpp.Run(client, CoLobbyBroadcastRoutine(gameId)))
        {
            broadcastRunning = false;
        }
    }
    catch
    {
        broadcastRunning = false;
    }
}

private static IEnumerator CoLobbyBroadcastRoutine(int targetGameId)
{
    try
    {
        float waited = 0f;
        bool ready = false;
        while (waited < 40f)
        {
            var client = AmongUsClient.Instance;
            if (client == null || !client.AmHost || client.GameId != targetGameId) yield break;

            var hud = FACIl2Cpp.TryGetHud();
            if (PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.Data != null &&
                hud != null && hud.Chat != null && global::LobbyBehaviour.Instance != null)
            {
                ready = true;
                break;
            }

            yield return new WaitForSeconds(0.5f);
            waited += 0.5f;
        }

        if (!ready) yield break;

        bool apiActive = ShareLobbyToModusers != null && ShareLobbyToModusers.Value;
        string infoText = apiActive
            ? "<color=#00FFFF>[FAC Lobby Sharing API]: Lobby initialized. Sending lobby manifest in 10 seconds...</color>"
            : "<color=#8A8A8A>[FAC API]: Lobby sharing is disabled by configuration.</color>";

        var currentHud = FACIl2Cpp.TryGetHud();
        if (SoundManager.Instance != null && currentHud != null && currentHud.TaskUpdateSound != null)
            SoundManager.Instance.PlaySound(currentHud.TaskUpdateSound, false, 1.7f);

        ExpertManagerPlugin.SendLocalCommandFeedback(infoText);

        if (!apiActive)
        {
            broadcastGameId = targetGameId;
            yield break;
        }

        // Wait 10 seconds so lobby setup finishes and any initial poll request clears first
        yield return new WaitForSeconds(10.0f);

        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost ||
            AmongUsClient.Instance.GameId != targetGameId || global::LobbyBehaviour.Instance == null)
            yield break;

        broadcastGameId = targetGameId;
        DispatchInternalLobbyBroadcastManifest();
    }
    finally
    {
        broadcastRunning = false;
    }
}

               private static void DispatchInternalLobbyBroadcastManifest()
        {
            try
            {
                var client = AmongUsClient.Instance;
                var manager = GameStartManager.InstanceExists ? GameStartManager.Instance : null;
	if (client == null || !client.AmHost || manager == null) return;


                string hostProfileName = (PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.Data != null) 
                    ? PlayerControl.LocalPlayer.Data.PlayerName : "Host";

                // Securely read the RoomCode extension string payload 
               string gameRoomCodeString = manager.RoomCode() ?? "UNKNOWN";
                
                if (string.IsNullOrEmpty(gameRoomCodeString) || gameRoomCodeString == "UNKNOWN") return;

                int connectedPlayerCount = GameData.Instance != null ? GameData.Instance.PlayerCount : 1;
                int lobbyMaxCapacity = manager != null ? manager.LastPlayerCount : 15;
                bool matchStarted = client.GameState == InnerNet.InnerNetClient.GameStates.Started;

                // FIXED
                string builtManifestString = $"_fac_internal_api_bypass_|<color=#FFD700>[Lobby Manifest]</color> <color=#00FFFF>{hostProfileName.ToUpperInvariant()}:</color> \n" +
                    $"Code: <link=\"{gameRoomCodeString}\"><color=#00FF44><b>{gameRoomCodeString}</b></color></link>" +
                    $"\n Status: <color=#CCCCCC>{(matchStarted ? "In Game" : "In Lobby")}</color> ({connectedPlayerCount}/15)";

                lock (outbox)
                {
                    if (outbox.Count < MaxOutbox)
                    {
                        outbox.Enqueue(new KeyValuePair<string, string>("SYSTEM", builtManifestString));
                    }
                }
                RequestPollNow();
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#00FF00>[FAC API Success]: Room manifest broadcasted successfully. You can disable it by turning ShareLobbyToModusers/ShareLobbyToFriendsOnly</color> <color=#FF3333><b>OFF</b></color>.");
                 var hudOk = FACIl2Cpp.TryGetHud();
                if (SoundManager.Instance != null && hudOk != null && hudOk.TaskCompleteSound != null)
                    SoundManager.Instance.PlaySound(hudOk.TaskCompleteSound, false, 1.7f);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC LOBBY API EXCEPTION]: Manifest compilation failure: " + ex.Message);
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FF3333>[FAC API Error]: Failed to construct/send lobby manifest safely.</color>");
                var hudErr = FACIl2Cpp.TryGetHud();
                if (SoundManager.Instance != null && hudErr != null && hudErr.TaskUpdateSound != null)
                    SoundManager.Instance.PlaySound(hudErr.TaskUpdateSound, false, 1.7f);
            }

        }

              internal static IEnumerator CoPollLoop(int myRun)
{           
        // When the user presses the "Quit" button on the main menu, FACShutdownGuardPatch flips the IsQuitting flag to true (IsQuitting = false --> IsQuitting = true). Which gets checked by both the custom chat overlay and the custom chat transport. That helps close the custom chat properly on game closing.
         if (AmongUsPCMod.FACShutdownGuardPatch.IsQuitting) yield break;
          // int myRun = ++runId;
           if (Time.unscaledTime - lastPollOkAt > 300f) cursor = -1;
         yield return new WaitForSeconds(2f);
        while (myRun == relayRunId)
{
         lastRelayHeartbeatTime = Time.realtimeSinceStartup;
        if (!IsEnabled(out string baseUrl))
{
        StatusLine = "<color=#8A8A8A>relay: off (cfg: Enabled + RelayUrl)";
             yield return new WaitForSeconds(5f);
                continue;
           }
            if (Time.unscaledTime < retryAt)
      {
                   yield return new WaitForSeconds(1f);
                             continue;
}

      float sinceLastHttp = Time.unscaledTime - lastHttpRequestTime;
	if (sinceLastHttp < MinRequestGapSeconds)
	{
    	yield return new WaitForSeconds(MinRequestGapSeconds - sinceLastHttp);
	}
	lastHttpRequestTime = Time.unscaledTime;
	wakeRequested = false;

        bool polledThisTick = false;
        KeyValuePair<string, string>? next = TakeOutgoing();

        if (next.HasValue)
        {
            string targetMessagePayload = next.Value.Value;
            bool isInternalBypassPayload = targetMessagePayload.StartsWith("_fac_internal_api_bypass_|", StringComparison.Ordinal);
            bool friendsOnlyConstraintActive = ShareLobbyToFriendsOnly != null && ShareLobbyToFriendsOnly.Value;
            bool enforceCommunityGlobalDefaultKeys = isInternalBypassPayload && !friendsOnlyConstraintActive;

            string? payload = Encode(next.Value.Key, targetMessagePayload, enforceCommunityGlobalDefaultKeys);
            if (payload != null)
            {
                string url = baseUrl + "/send?t=" + Uri.EscapeDataString(LocalToken())
                    + "&m=" + Uri.EscapeDataString(payload)
                    + "&since=" + cursor
                    + "&r=" + UnityEngine.Random.Range(0, int.MaxValue);

                UnityWebRequest send = UnityWebRequest.Get(url);
                Prepare(send);
                yield return send.SendWebRequest();

                // Reuse the response as a poll result if within download budget
                if (InboundBudgetLeft())
                {
                    HandlePoll(send);
                }
                else
                {
                    HandleSend(send);
                }
                polledThisTick = true;
            }
        }

        if (!polledThisTick)
        {
            if (InboundBudgetLeft())
            {
                UnityWebRequest poll = UnityWebRequest.Get(baseUrl + "/poll?since=" + cursor + "&r=" + UnityEngine.Random.Range(0, int.MaxValue));
                Prepare(poll);
                yield return poll.SendWebRequest();
                HandlePoll(poll);
            }
            else
            {
               
                StatusLine = "<color=#FFFF00>relay: download budget used up, resuming next minute";
            }
        }

             float interval = CurrentWaitSeconds();
            float waited = 0f;
             while (myRun == relayRunId && !wakeRequested && waited < interval)
     {
              lastRelayHeartbeatTime = Time.realtimeSinceStartup;
               yield return new WaitForSeconds(0.5f);
                waited += 0.5f;
          }
        }
       }
           private static void Prepare(UnityWebRequest request)
       {
         try
            {
              request.SetRequestHeader("User-Agent", "TheFAC-CustomChatRequest");
              request.SetRequestHeader("Accept", "text/plain");
              request.timeout = 10;
             }
             catch { }
       }
          private static void Fail(long httpCode, string error)
          {
           failures++;
            retryAt = Time.unscaledTime + Mathf.Min(60f, 2f * Mathf.Pow(2f, Mathf.Min(failures, 5)));
            StatusLine = "<color=#FF5555>relay: " + (httpCode == 429 ? "rate limited" : "unreachable") + ", retrying";
          if (failures <= 3) System.Console.WriteLine($"[FAC Community Chat]: relay request failed (HTTP {httpCode}): {error}");
        }
        private static void HandleSend(UnityWebRequest request)
{
try
{
if (request.result == UnityWebRequest.Result.Success) failures = 0;
else Fail(request.responseCode, request.error);
}
catch (Exception ex) { Fail(0, ex.Message); }
finally { FACIl2Cpp.SafeDispose(request); }
}
private static bool InboundBudgetLeft()
{
float now = Time.unscaledTime;
if (now - inboundWindowStart > 60f)
{
inboundWindowStart = now;
inboundChars = 0;
}
int capChars = Mathf.Clamp(MaxInboundKilobytesPerMinute != null ? MaxInboundKilobytesPerMinute.Value : 64, 8, 512) * 1024;
return inboundChars < capChars;
}
        private static void HandlePoll(UnityWebRequest request)
        {
            string body = string.Empty;
            bool ok = false; long code = 0; string error = string.Empty;
            try
            {
                ok = request.result == UnityWebRequest.Result.Success;
                code = request.responseCode;
                if (ok) body = request.downloadHandler.text ?? string.Empty; else error = request.error;
            }
            catch (Exception ex) { error = ex.Message; }
            FACIl2Cpp.SafeDispose(request);
            if (!ok) { Fail(code, error); return; }

            failures = 0;
            lastPollOkAt = Time.unscaledTime;
            if (body.Length > MaxBodyChars) body = body.Substring(0, MaxBodyChars);
            inboundChars += body.Length;

            long newCursor = cursor;
            string own = LocalToken();

            foreach (string rawLine in body.Replace("\r", string.Empty).Split('\n'))
            {
                if (rawLine.Length == 0) continue;
                if (rawLine.StartsWith("#", StringComparison.Ordinal))
                {
                    if (long.TryParse(rawLine.Substring(1), out long latest) && latest >= 0) newCursor = latest;
                    continue;
                }

                string[] fields = rawLine.Split('\t');
                if (fields.Length != 3 || !long.TryParse(fields[0], out long id)) continue;
                if (id > newCursor) newCursor = id;

                string token = fields[1].Trim().ToUpperInvariant();
                if (token.Length < 3 || token.Length > 12 || token == own) continue;
                if (FACMainMenuFriendsOverlay.IsCryptographicTokenGloballyBlacklisted(token)) continue;
                if (!FACChatAntiCheat.TrackAndValidateInboundRate()) continue;
                if (!TryDecode(fields[2], out string rawName, out string rawText)) continue;

                // 1. Handle incoming ACK packets silently (supports both "_fac_ack:<id>:<token>" and legacy "_fac_ack:<id>")
                if (rawName == "ACK" && rawText.StartsWith("_fac_ack:", StringComparison.Ordinal))
                {
                    string ackBody = rawText.Substring(9).Trim();
                    int colonIdx = ackBody.IndexOf(':');
                    string ackId = colonIdx > 0 ? ackBody.Substring(0, colonIdx) : ackBody;
                    string ackPeerToken = colonIdx > 0 ? ackBody.Substring(colonIdx + 1) : token;

                    FACMainMenuFriendsOverlay.MarkMessageDelivered(ackId, ackPeerToken);
                    TryResendUndeliveredToPeer(token);
                    continue;
                }

                // Peer activity in this ChatKey proves they are online -> trigger spaced resend if needed
                TryResendUndeliveredToPeer(token);

                string name;
                string text;
                bool isImportantDm = false;

                if (rawText.StartsWith("_fac_internal_api_bypass_", StringComparison.Ordinal))
                {
                    name = "The FAC Browser";
                    int splitIdx = rawText.IndexOf('|');
                    text = splitIdx >= 0 ? rawText.Substring(splitIdx + 1) : rawText;
                }
                else
                {
                    string incomingMsgId = string.Empty;
                    string dmTargetUser = string.Empty;
                    string bodyText = rawText;

                    if (rawText.StartsWith("_fac_dm:", StringComparison.Ordinal))
                    {
                        int pipeIdx = rawText.IndexOf('|');
                        if (pipeIdx > 8)
                        {
                            string header = rawText.Substring(8, pipeIdx - 8); // "<id>:<targetUser>"
                            int colonIdx = header.IndexOf(':');
                            if (colonIdx > 0)
                            {
                                incomingMsgId = header.Substring(0, colonIdx);
                                dmTargetUser = header.Substring(colonIdx + 1);
                                bodyText = rawText.Substring(pipeIdx + 1);
                            }
                        }
                    }
                    else if (rawText.StartsWith("_fac_msg:", StringComparison.Ordinal))
                    {
                        int pipeIdx = rawText.IndexOf('|');
                        if (pipeIdx > 9)
                        {
                            incomingMsgId = rawText.Substring(9, pipeIdx - 9);
                            bodyText = rawText.Substring(pipeIdx + 1);
                        }
                    }

                    // If this is a DM addressed to someone else, ignore it without ACKing
                    if (!string.IsNullOrEmpty(dmTargetUser))
                    {
                        if (!FACMainMenuFriendsOverlay.IsLocalUserMatch(dmTargetUser)) continue;
                        isImportantDm = true;
                    }

                    // Always ACK valid messages/DMs for us even if deduplicated (handles lost previous ACKs)
                    if (!string.IsNullOrEmpty(incomingMsgId))
                    {
                        EnqueueAck(incomingMsgId);
                        lock (seenIncomingMsgIds)
                        {
                            if (!seenIncomingMsgIds.Add(incomingMsgId)) continue;
                            if (seenIncomingMsgIds.Count > 200) seenIncomingMsgIds.Clear();
                        }
                    }

                    name = Clean(rawName, MaxNameChars);
                    text = FACChatAntiCheat.ScrubAndSanitizeChatPayload(Clean(bodyText, MaxMessageChars));
                }

                if (name.Length == 0 || text.Length == 0) continue;

                if (isImportantDm)
                {
                    FACMainMenuFriendsOverlay.HandleInboundImportantDM(name, text);
                }
                else
                {
                    FACMainMenuFriendsOverlay.HandleInboundEOSPacketPayload("FAC_P2P|" + name + "|" + text);
                }
            }

            cursor = newCursor;
            StatusLine = "<color=#00FF44>relay: online";
        }
      }

    [HarmonyPatch]
    public static class FACLobbyInitializationEventPatch
    {
        [HarmonyPatch(typeof(global::AmongUsClient), "OnGameJoined")]
        [HarmonyPostfix]
        public static void OnGameJoined_Postfix()
        {
            FACGlobalChatTransport.TryStartLobbyBroadcast();
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void LobbyStart_Postfix()
        {
            FACGlobalChatTransport.TryStartLobbyBroadcast();
        }
    }
}
