#nullable enable
using System;
using System.Text;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using System.IO;
using System.Linq;
using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace AmongUsPCMod
{
    // ============================================================================
    // THE FAC MAIN MENU CHAT 
    //
    //  Why the old panel "never loaded" (LogOutput.log showed it ticking: the [FAC Friends] line was printed):
    //    * Every text object was a 3D TextMeshPro with the DEFAULT 20 x 5 rect and the default Top-Left alignment. Such a text starts 10 units to the
    //      LEFT of its transform, so the whole panel sat off screen (the lobby dashboard works because it is centre aligned).
    //    * The background was a SpriteRenderer without a sprite: it draws nothing.
    //    * Input was sampled at ~30 Hz from a coroutine (WaitForSeconds(0.03)): Input.GetKeyDown / inputString only last one frame, so keys were lost.
    //    * The panel was meant to cover the whole left half of the screen, i.e. the vanilla left-hand buttons.
    //
    //  Now: explicit rect size + pivot on every text, a real (white sprite) background, input polled every frame, text only re-meshed when it changed,
    //  and the chat is a window the user opens: a small "FAC CHAT [F8]" tag sits at the top of the menu, click it or press F8 to open / close the window
    //  (Esc closes it). cfg "Main Menu - Chat": MenuChat, MenuChatStartOpen, MenuChatTagX, MenuChatTagY.
    //
    //  The window echoes what you type, writes CheatGroupMessages.txt and - only when cfg "Main Menu - Community Chat" is switched on - shares the
    //  chat with other FAC users through the Cloudflare relay (TheFACGlobalChatTransport.cs). That is an HTTPS call to the Worker: no game RPC.
    //  (Typing needs a keyboard: Input.inputString is what the game's own text boxes read.)
    // ============================================================================
    [HarmonyPatch(typeof(global::MainMenuManager), nameof(global::MainMenuManager.Start))]
    public static class FACMainMenuFriendsOverlay
    {
      
     
        internal const string Tag = "[FAC Friends]: ";
        private const int SortingBase = 4000;

        // ------------------------------------------------------------------ scene objects
        internal static GameObject? OverlayUIContainer;
        internal static MonoBehaviour? menuHost; // the game's own MainMenuManager: runs this panel's coroutine (no custom MonoBehaviour possible, see CoPresenceLoop)
        internal static GameObject? WindowObj;
        internal static GameObject? TagObj;
         private static GameObject? InputPlateObj;
        internal static TextMeshPro? TagText;
        internal static TextMeshPro? TitleText;
        internal static TextMeshPro? TabsText;
        internal static TextMeshPro? FriendsListDisplayArea; // the body
        internal static TextMeshPro? InputText;
        internal static Sprite? whiteSprite;
         private static TouchScreenKeyboard? mobileKeyboard;

        internal static readonly Vector2 WindowSize = new Vector2(6.4f, 4.3f);
        internal static readonly Vector2 TagSize = new Vector2(2.4f, 0.4f);

        internal static bool windowOpen;

        /// <summary>True while the chat window is open (the community relay polls faster then, see TheFACGlobalChatTransport.cs).</summary>
        public static bool IsChatWindowOpen => windowOpen;

        private static string lastBody = "\u0001";
        private static string lastInput = "\u0001";
        private static string lastTabs = "\u0001";
        private static float nextBodyRefresh;

        private static string TypedMessageBuffer = "";
        private static float LastMessageSentTimestamp = 0f;

        //  UI DISPLAY WINDOW CACHE (Tightly bounded to protect Android RAM loads)
        private static readonly List<string> LocalGroupChatHistory = new List<string>();

        private static string GroupMessagesLogPath = "";
        private static string BugReportsLogPath = "";
        private static string CommunityIntelligenceLogPath = "";

        public static readonly HashSet<string> VolatileNonFlushableModCache = new HashSet<string>();
        private static readonly Dictionary<string, HashSet<string>> CommunityConsensusReportTable = new Dictionary<string, HashSet<string>>();
        private static readonly HashSet<string> ManuallyAuthorizedAdminBlocks = new HashSet<string>();

        public enum ActiveUiTab { Chat, Bugs, CommunityReports }
        public static ActiveUiTab CurrentActiveTab = ActiveUiTab.Chat;

        // ------------------------------------------------------------------ cfg
        internal static ConfigEntry<bool>? menuChatEnabled;
        internal static ConfigEntry<bool>? menuChatStartOpen;
        internal static ConfigEntry<float>? menuChatTagX;
        internal static ConfigEntry<float>? menuChatTagY;

        private static void EnsureConfig()
        {
            if (menuChatEnabled != null) return;
            try
            {
                var config = ExpertManagerPlugin.Instance != null ? ExpertManagerPlugin.Instance.Config : null;
                if (config == null) return;

                const string section = "Main Menu - Chat";
                menuChatEnabled = config.Bind(section, "MenuChat", true, "True = show the FAC chat tag on the main menu.");
                menuChatStartOpen = config.Bind(section, "MenuChatStartOpen", false, "True = the chat window is already open when the menu appears. F8 or a click on the tag opens / closes it.");
                menuChatTagX = config.Bind(section, "MenuChatTagX", 0f, "Horizontal position of the chat tag in world units (0 = centre, the screen is about +-5.3 wide at 16:9).");
                menuChatTagY = config.Bind(section, "MenuChatTagY", 2.8f, "Vertical position of the chat tag in world units (0 = centre, the screen is about +-3 high).");
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "config binding failed: " + ex.Message); }
        }

        // ------------------------------------------------------------------ build
           internal static void ResetOverlayReferences()
{
    OverlayUIContainer = null;
    TagObj = null;
    WindowObj = null;
    TagText = null;
    TitleText = null;
    TabsText = null;
    FriendsListDisplayArea = null;
    InputText = null;
    InputPlateObj = null;
    windowOpen = false;
}
      internal sealed class OutgoingTrackEntry
        {
            public string MsgId = "";
            public string SenderName = "";
            public string Text = "";
            public string DmTarget = "";
            public HashSet<string> DeliveredPeers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public float LastSentTime;
        }

        private static readonly List<OutgoingTrackEntry> TrackedOutgoing = new List<OutgoingTrackEntry>();
        private static string PendingMessagesLogPath = "";
        private static string ActiveDmTargetUser = "";

        [HarmonyPostfix]
        public static void Postfix(global::MainMenuManager __instance)
        {
            if (__instance == null) return;
           
            try
            {    
                 ResetOverlayReferences();
                 FACChatLogger.Initialize(ExpertManagerPlugin.FAC_DataFolder);
                menuHost = __instance;
                IL2CPPMainThreadDispatcher.EnsurePump(); // main-thread queue used by the music panel (see TheFACAudioPlayer.cs)
                EnsureConfig();

                GroupMessagesLogPath = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "CheatGroupMessages.txt");
                BugReportsLogPath = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "FAC_BugReports.txt");
                CommunityIntelligenceLogPath = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "FAC_EncryptedThreats.txt");
                PendingMessagesLogPath = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "FAC_PendingMessages.txt");
                LoadPendingMessagesFromDisk();


                if (!File.Exists(GroupMessagesLogPath)) File.WriteAllText(GroupMessagesLogPath, "# GROUP CHAT\n\n", Encoding.UTF8);
                if (!File.Exists(BugReportsLogPath)) File.WriteAllText(BugReportsLogPath, "# BUG REPORTS\n\n", Encoding.UTF8);

                ReloadCryptographicCommunityBlocks();
                LoadChatWindowFromDiskLogs();

                if (menuChatEnabled != null && !menuChatEnabled.Value)
                {
                    System.Console.WriteLine(Tag + "MenuChat is switched off in the cfg: no chat tag is built.");
                    return;
                }

                BuildPanel();
                if (!FACIl2Cpp.Run(__instance, CoPresenceLoop()))
                    System.Console.WriteLine(Tag + "coroutines are unavailable: the menu chat cannot run.");

                // Community relay (TheFACGlobalChatTransport.cs): a poll loop on the same menu object. It idles while cfg Enabled / RelayUrl are not set,
                // a newer loop (menu reloaded) retires the older one, and it dies with the menu scene.
                FACGlobalChatTransport.EnsureRelayStarted(__instance);

                
            }
            catch (Exception ex)
            {
                System.Console.WriteLine(Tag + "building the menu chat failed: " + ex.Message);
            }
        }

        private static Sprite? GetWhiteSprite()
        {
            if (whiteSprite != null) return whiteSprite;
            try
            {
                Texture2D texture = Texture2D.whiteTexture; // 4 x 4: with 4 pixels per unit the sprite is exactly 1 x 1 world unit
                if (texture == null) return null;

                Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), texture.width);
                sprite.hideFlags = HideFlags.HideAndDontSave;
                whiteSprite = sprite;
                return sprite;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine(Tag + "no background sprite available: " + ex.Message);
                return null;
            }
        }

        private static SpriteRenderer? MakePlate(string name, Transform parent, Vector3 localPosition, Vector2 size, Color color, int sortingOrder)
        {
            try
            {
                var plate = new GameObject(name);
                plate.transform.SetParent(parent, false);
                plate.transform.localPosition = localPosition;
                plate.transform.localScale = new Vector3(size.x, size.y, 1f);

                var renderer = plate.AddComponent<SpriteRenderer>();
                renderer.sprite = GetWhiteSprite();
                renderer.color = color;
                renderer.sortingOrder = sortingOrder;
                return renderer;
            }
            catch { return null; }
        }

        // A 3D TextMeshPro keeps its 20 x 5 default rect unless told otherwise, and text is laid out INSIDE that rect around the pivot.
        // The pivot is therefore put on the corner the text is anchored to and the rect gets the size the text really needs.
        private static TextMeshPro MakeText(string name, Transform parent, Vector3 localPosition, float fontSize, TextAlignmentOptions alignment, Vector2 size, Vector2 pivot, int sortingOrder)
        {
            var textObject = new GameObject(name);
            textObject.transform.SetParent(parent, false);
            textObject.transform.localPosition = localPosition;

            var tmp = textObject.AddComponent<TextMeshPro>();
            tmp.rectTransform.sizeDelta = size;
            tmp.rectTransform.pivot = pivot;
            tmp.fontSize = fontSize;
            tmp.alignment = alignment;
            tmp.enableWordWrapping = true;
            tmp.richText = true;
            tmp.overflowMode = TextOverflowModes.Truncate; // never spill out of the window
            tmp.color = Color.white;
            tmp.text = string.Empty;

            try
            {
                Renderer? renderer = tmp.GetComponent<Renderer>();
                if (renderer != null) renderer.sortingOrder = sortingOrder;
            }
            catch { }
            return tmp;
        }

        internal static void BuildPanel()
        {
            OverlayUIContainer = new GameObject("FAC_MainMenu_FriendsPanel");
            OverlayUIContainer.transform.position = Vector3.zero;

            // ---- the tag that is always there ----
            float tagX = menuChatTagX != null ? menuChatTagX.Value : 0f;
            float tagY = menuChatTagY != null ? menuChatTagY.Value : 2.8f;

            TagObj = new GameObject("FAC_ChatTag");
            TagObj.transform.SetParent(OverlayUIContainer.transform, false);
            TagObj.transform.position = new Vector3(tagX, tagY, -8f);
            MakePlate("TagPlate", TagObj.transform, Vector3.zero, TagSize, new Color(0.06f, 0.02f, 0.12f, 0.88f), SortingBase - 2);
            TagText = MakeText("TagText", TagObj.transform, new Vector3(0f, 0f, -0.1f), 1.5f, TextAlignmentOptions.Center, TagSize, new Vector2(0.5f, 0.5f), SortingBase - 1);
            TagText.text = "<color=#A832D1><b>Chat.</b></color> <color=#8A8A8A>[F8]</color>";

            // ---- the window (closed until opened) ----
            WindowObj = new GameObject("FAC_ChatWindow");
            WindowObj.transform.SetParent(OverlayUIContainer.transform, false);
            WindowObj.transform.position = new Vector3(0f, 0f, -9f);

            float halfW = WindowSize.x * 0.5f;
            float halfH = WindowSize.y * 0.5f;
            float left = -halfW + 0.2f;
            float contentWidth = WindowSize.x - 0.4f;

            MakePlate("WindowBorder", WindowObj.transform, new Vector3(0f, 0f, 0.05f), WindowSize + new Vector2(0.08f, 0.08f), new Color(0.54f, 0.17f, 0.89f, 1f), SortingBase);
            MakePlate("WindowPlate", WindowObj.transform, Vector3.zero, WindowSize, new Color(0.06f, 0.02f, 0.12f, 0.97f), SortingBase + 1);

            TitleText = MakeText("Title", WindowObj.transform, new Vector3(left, halfH - 0.12f, -0.1f), 2.0f, TextAlignmentOptions.TopLeft, new Vector2(contentWidth * 0.62f, 0.4f), new Vector2(0f, 1f), SortingBase + 2);
            TitleText.text = "<color=#A832D1><b>Welcome to the FAC custom chat!</b></color>";

            var closeHint = MakeText("CloseHint", WindowObj.transform, new Vector3(halfW - 0.2f, halfH - 0.16f, -0.1f), 1.1f, TextAlignmentOptions.TopRight, new Vector2(contentWidth * 0.38f, 0.4f), new Vector2(1f, 1f), SortingBase + 2);
            closeHint.text = "<color=#8A8A8A>[F8] / Esc closes</color>";

            TabsText = MakeText("Tabs", WindowObj.transform, new Vector3(left, halfH - 0.52f, -0.1f), 1.25f, TextAlignmentOptions.TopLeft, new Vector2(contentWidth, 0.35f), new Vector2(0f, 1f), SortingBase + 2);

            FriendsListDisplayArea = MakeText("DisplaySheet", WindowObj.transform, new Vector3(left, halfH - 0.9f, -0.1f), 1.25f, TextAlignmentOptions.TopLeft, new Vector2(contentWidth, WindowSize.y - 1.65f), new Vector2(0f, 1f), SortingBase + 2);
            FriendsListDisplayArea.text = "Starting...";

            var inputPlate = MakePlate("InputPlate", WindowObj.transform, new Vector3(0f, -halfH + 0.3f, -0.05f), new Vector2(contentWidth, 0.42f), new Color(0.14f, 0.07f, 0.24f, 1f), SortingBase + 1);
            InputPlateObj = inputPlate != null ? inputPlate.gameObject : null;
            InputText = MakeText("ChatBoxInput", WindowObj.transform, new Vector3(left + 0.08f, -halfH + 0.47f, -0.1f), 1.4f, TextAlignmentOptions.TopLeft, new Vector2(contentWidth - 0.16f, 0.4f), new Vector2(0f, 1f), SortingBase + 2);

            windowOpen = menuChatStartOpen != null && menuChatStartOpen.Value;
            WindowObj.SetActive(windowOpen);
            lastBody = lastInput = lastTabs = "\u0001";

            System.Console.WriteLine(Tag + $"menu chat built: tag at ({tagX:0.##}, {tagY:0.##}), window {(windowOpen ? "open" : "closed (F8 or click the tag)")}.");
        }

        // ------------------------------------------------------------------ disk
          private static void LoadChatWindowFromDiskLogs()
        {
            try
            {
                if (!File.Exists(GroupMessagesLogPath)) return;

                var fileLines = File.ReadAllLines(GroupMessagesLogPath)
                    .Where(l => !l.StartsWith("#") && !string.IsNullOrWhiteSpace(l))
                    .ToList();

                var importantLines = fileLines
                    .Where(l => l.Contains("[IMPORTANT]"))
                    .TakeLast(6);

                var recentLines = fileLines
                    .Where(l => !l.Contains("[IMPORTANT]"))
                    .TakeLast(10);

                lock (LocalGroupChatHistory)
                {
                    LocalGroupChatHistory.Clear();
                    foreach (var rawLine in importantLines)
                    {
                        LocalGroupChatHistory.Add($"<color=#FFD700>[{DateTime.Now:yyyy-MM-dd HH:mm} IMPORTANT]</color> <color=#FF66FF>{StripTags(rawLine)}</color>");
                    }
                    foreach (var rawLine in recentLines)
                    {
                        LocalGroupChatHistory.Add($"<color=#8A8A8A>[{DateTime.Now:yyyy-MM-dd HH:mm}]</color> <color=#51F1F5> {StripTags(rawLine)}</color>");
                    }
                }
            }
            catch { }
        }
                 internal static bool IsLocalUserMatch(string targetUsername)
        {
            if (string.IsNullOrWhiteSpace(targetUsername)) return false;
            string localName = ResolveLocalChatName().Trim();
            string cleanTarget = targetUsername.Trim();
            return string.Equals(localName, cleanTarget, StringComparison.OrdinalIgnoreCase);
        }

        private static void SavePendingMessagesToDisk()
        {
            try
            {
                if (string.IsNullOrEmpty(PendingMessagesLogPath)) return;
                var sb = new StringBuilder();
                lock (TrackedOutgoing)
                {
                    foreach (var e in TrackedOutgoing)
                    {
                        if (e.DeliveredPeers.Count > 0) continue;
                        sb.Append(e.MsgId).Append('\t')
                          .Append(e.SenderName.Replace('\t', ' ').Replace('\n', ' ')).Append('\t')
                          .Append(e.DmTarget.Replace('\t', ' ').Replace('\n', ' ')).Append('\t')
                          .Append(e.Text.Replace('\t', ' ').Replace('\n', ' ')).Append('\n');
                    }
                }
                File.WriteAllText(PendingMessagesLogPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private static void LoadPendingMessagesFromDisk()
        {
            try
            {
                if (string.IsNullOrEmpty(PendingMessagesLogPath) || !File.Exists(PendingMessagesLogPath)) return;
                lock (TrackedOutgoing)
                {
                    TrackedOutgoing.Clear();
                    foreach (string line in File.ReadAllLines(PendingMessagesLogPath, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        string[] parts = line.Split('\t');
                        if (parts.Length < 4) continue;
                        TrackedOutgoing.Add(new OutgoingTrackEntry
                        {
                            MsgId = parts[0],
                            SenderName = parts[1],
                            DmTarget = parts[2],
                            Text = parts[3],
                            LastSentTime = 0f
                        });
                    }
                }
            }
            catch { }
        }

        internal static void MarkMessageDelivered(string msgId, string peerToken)
        {
            if (string.IsNullOrEmpty(msgId)) return;
            string peer = string.IsNullOrWhiteSpace(peerToken) ? "PEER" : peerToken.Trim().ToUpperInvariant();

            int newCount = 0;
            bool updated = false;

            lock (TrackedOutgoing)
            {
                for (int i = TrackedOutgoing.Count - 1; i >= 0; i--)
                {
                    if (TrackedOutgoing[i].MsgId == msgId)
                    {
                        if (TrackedOutgoing[i].DeliveredPeers.Add(peer))
                        {
                            updated = true;
                        }
                        newCount = TrackedOutgoing[i].DeliveredPeers.Count;
                        break;
                    }
                }
            }

            if (updated && newCount > 0)
            {
                SavePendingMessagesToDisk();
                string newBadge = newCount > 1
                    ? $"<link=\"ack:{msgId}\"><color=#00FF44> [✓{newCount}]</color></link>"
                    : $"<link=\"ack:{msgId}\"><color=#00FF44> [✓]</color></link>";

                lock (LocalGroupChatHistory)
                {
                    string linkPrefix = $"<link=\"ack:{msgId}\">";
                    const string linkSuffix = "</link>";
                    for (int i = 0; i < LocalGroupChatHistory.Count; i++)
                    {
                        int startIdx = LocalGroupChatHistory[i].IndexOf(linkPrefix, StringComparison.Ordinal);
                        if (startIdx >= 0)
                        {
                            int endIdx = LocalGroupChatHistory[i].IndexOf(linkSuffix, startIdx, StringComparison.Ordinal);
                            if (endIdx > startIdx)
                            {
                                LocalGroupChatHistory[i] =
                                    LocalGroupChatHistory[i].Substring(0, startIdx) +
                                    newBadge +
                                    LocalGroupChatHistory[i].Substring(endIdx + linkSuffix.Length);
                            }
                        }
                    }
                }
                nextBodyRefresh = 0f;
            }
        }

        internal static List<OutgoingTrackEntry> GetUndeliveredMessages(int maxCount = 3)
        {
            var result = new List<OutgoingTrackEntry>();
            lock (TrackedOutgoing)
            {
                for (int i = 0; i < TrackedOutgoing.Count; i++)
                {
                    if (TrackedOutgoing[i].DeliveredPeers.Count == 0)
                    {
                        result.Add(TrackedOutgoing[i]);
                        if (result.Count >= maxCount) break;
                    }
                }
            }
            return result;
        }

        private static void TrimHistoryPreservingImportant()
        {
            while (LocalGroupChatHistory.Count > 16)
            {
                int evictIndex = -1;
                for (int i = 0; i < LocalGroupChatHistory.Count; i++)
                {
                    string line = LocalGroupChatHistory[i];
                    bool isProtected = line.Contains("[IMPORTANT]") ||
                                       line.Contains("[SYSTEM]") ||
                                       line.Contains("[BUG REPORT]") ||
                                       line.Contains("[GLOBAL BAN]");
                    if (!isProtected)
                    {
                        evictIndex = i;
                        break;
                    }
                }

                // If all 16 slots are protected, evict the oldest line so memory stays strictly bounded
                if (evictIndex < 0) evictIndex = 0;
                LocalGroupChatHistory.RemoveAt(evictIndex);
            }
        }

        public static void HandleInboundImportantDM(string senderName, string messageContent)
        {
            try
            {
                string cleanSender = StripTags(senderName);
                string cleanMessage = StripTags(messageContent);

                FACChatLogger.AppendGroupLog("recv-dm", cleanSender, "[IMPORTANT] " + cleanMessage);
                try
                {
                    if (!string.IsNullOrEmpty(GroupMessagesLogPath))
                    {
                        File.AppendAllText(
                            GroupMessagesLogPath,
                            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [IMPORTANT] DM from {cleanSender}: {cleanMessage}{Environment.NewLine}",
                            Encoding.UTF8);
                    }
                }
                catch { }

                string timestampStr = $"<color=#8A8A8A>[{DateTime.Now:HH:mm:ss}]</color>";
                string formattedUIStr = $"{timestampStr} <color=#FFD700>[IMPORTANT]</color> <color=#FF66FF>DM from {cleanSender.ToUpperInvariant()}</color><color=#8A8A8A> -></color> <color=#FFFFFF>{cleanMessage}</color>";

                lock (LocalGroupChatHistory)
                {
                    LocalGroupChatHistory.Add(formattedUIStr);
                    TrimHistoryPreservingImportant();
                }
                nextBodyRefresh = 0f;
            }
            catch { }
        }
        private static string StripTags(string text)
        {
            return string.IsNullOrEmpty(text) ? string.Empty : Regex.Replace(text, "<[^>]*>", string.Empty);
        }
       
        // (Removed: LoadCensorWordsConfigurationOnMenuBoot + GlobalChatCensorList. A second copy of FAC_CensorWords.txt that was loaded here but never
        //  used; FACChatAntiCheat is the one censor engine and re-reads the file itself.)

        // ------------------------------------------------------------------ per-frame tick
        // Kept public: it is the old entry point. Runs EVERY frame now (input must be polled every frame), but only touches the meshes when the
        // text really changed.
        public static void TickPresenceScanEngine()
        {
            if (OverlayUIContainer == null || TagObj == null || WindowObj == null) return;

            try
            {
               bool allowedScene = AmongUsPCMod.GameState.IsLobby || AmongUsPCMod.GameState.IsNotJoined;
               if (!allowedScene)
              {
                   if (windowOpen) SetWindowOpen(false);
                   if (TagObj.activeSelf) TagObj.SetActive(false);
                   if (WindowObj.activeSelf) WindowObj.SetActive(false);
                    return;
                  }
                if (!TagObj.activeSelf) TagObj.SetActive(true);

                HandleToggleInput();

                if (WindowObj.activeSelf != windowOpen) WindowObj.SetActive(windowOpen);
                if (!windowOpen) return;

                HandleKeyboardMenuChatCapture();

                float now = Time.unscaledTime;
                if (now >= nextBodyRefresh)
                {
                    nextBodyRefresh = now + 0.25f;
                    RefreshBodyText();
                }
                RefreshInputLine();
            }
            catch { }
        }

        private static bool TryGetPointerDown(out Vector3 screenPosition)
        {
            screenPosition = Vector3.zero;
            try
            {
                if (Input.GetMouseButtonDown(0)) { screenPosition = Input.mousePosition; return true; }
                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch touch = Input.GetTouch(i);
                    if (touch.phase == TouchPhase.Began) { screenPosition = touch.position; return true; }
                }
            }
            catch { }
            return false;
        } 
           private static Camera? ResolveActiveUiCamera()
        {
            if (AmongUsPCMod.GameState.IsLobby && global::HudManager.Instance != null && global::HudManager.Instance.UICamera != null)
            {
                return global::HudManager.Instance.UICamera;
            }
            return Camera.main;
        }


        private static bool PointerHits(Transform area, Vector2 size, Vector3 screenPosition)
        {
            try
            {
                Camera? camera = ResolveActiveUiCamera();
                if (camera == null || area == null) return false;

                Vector3 world = camera.ScreenToWorldPoint(screenPosition);
                Vector3 center = area.position;
                return Mathf.Abs(world.x - center.x) <= size.x * 0.5f && Mathf.Abs(world.y - center.y) <= size.y * 0.5f;
            }
            catch { return false; }
        }

        private static void HandleToggleInput()
        {
            try
            {
                if (Input.GetKeyDown(KeyCode.F8)) { SetWindowOpen(!windowOpen); return; }
                if (windowOpen && Input.GetKeyDown(KeyCode.Escape)) { SetWindowOpen(false); return; }

                // 2. Second listener: Multi-finger touch gesture (3-finger tap toggles the window)
                if (Input.touchCount == 3 && Input.GetTouch(2).phase == TouchPhase.Began)
                {
                    SetWindowOpen(!windowOpen);
                    return;
                }

                if (TagObj != null && TryGetPointerDown(out Vector3 pointer))
                {
                    if (PointerHits(TagObj.transform, TagSize, pointer))
                    {
                        SetWindowOpen(!windowOpen);
                        return; // Add return here to finish early on click tags
                    }

                 if (windowOpen)
                    {
                        Vector2 inputSize = new Vector2(WindowSize.x - 0.4f, 0.42f);
                        if (InputPlateObj != null && PointerHits(InputPlateObj.transform, inputSize, pointer))
                        {
                            OpenMobileKeyboard();
                            return;
                        }
                        CheckAndTriggerAutoJoinOnLobbyClick(pointer);
                    }
                }
            }
            catch { }
        }

        private static void SetWindowOpen(bool open)
        {
            windowOpen = open;
            if (open)
            {
                nextBodyRefresh = 0f;
                lastBody = lastInput = lastTabs = "\u0001";
                FACGlobalChatTransport.RequestPollNow(); // catch up with the relay right away (it polls slowly while the window is closed)
            }
            if (!open && mobileKeyboard != null) { mobileKeyboard.active = false; mobileKeyboard = null; }
            System.Console.WriteLine(Tag + "chat window " + (open ? "opened." : "closed."));
        }
              private static void OpenMobileKeyboard()
        {
            if (!Application.isMobilePlatform) return;
            try
            {
                mobileKeyboard = TouchScreenKeyboard.Open(TypedMessageBuffer, TouchScreenKeyboardType.Default, false, false, false, false, "Type message...");
            }
            catch { }
        }

        // ------------------------------------------------------------------ window content
        private static void RefreshBodyText()
        {
            if (FriendsListDisplayArea == null) return;

            string tabs = BuildTabsLine();
            if (TabsText != null && tabs != lastTabs)
            {
                lastTabs = tabs;
                TabsText.text = tabs;
            }

            string body = BuildBodyText();
            if (body != lastBody)
            {
                lastBody = body;
                FriendsListDisplayArea.text = body;
            }
        }

        private static string BuildTabsLine()
        {
            string Mark(ActiveUiTab tab, string label) =>
                CurrentActiveTab == tab ? $"<color=#00FFFF><b>[{label}]</b></color>" : $"<color=#8A8A8A>{label}</color>";

            return Mark(ActiveUiTab.Chat, "Chat") + "   " + Mark(ActiveUiTab.Bugs, "Bugs (/bugs)") + "   " + Mark(ActiveUiTab.CommunityReports, "Reports (/community)") +
                   "   <color=#8A8A8A>/exit = main chat, /clear = clears the chat history</color>";
        }

        private static string BuildBodyText()
        {
            var sb = new StringBuilder();

            if (CurrentActiveTab == ActiveUiTab.Chat)
            {
                sb.AppendLine(FACGlobalChatTransport.StatusLine);

                int networkPeersCount = 0;
                foreach (string friendName in GetOnlineFriendNames())
                {
                    if (networkPeersCount++ >= 4) break;
                    sb.AppendLine($"<color=#00FF44>* {StripTags(friendName)} [friend online]</color>");
                }
                if (networkPeersCount == 0) sb.AppendLine("");

                lock (LocalGroupChatHistory)
                {
                    foreach (var pastMessage in LocalGroupChatHistory.Skip(Math.Max(0, LocalGroupChatHistory.Count - 16))) sb.AppendLine(pastMessage); // Max messages allowed on the screen before they get switched off to the log file
                }
            }
            else if (CurrentActiveTab == ActiveUiTab.Bugs)
            {
                sb.AppendLine("<color=#FFEA00>Type /bug [text] to log a bug (saved to FAC_BugReports.txt). Last entries:</color>");
                foreach (string line in ReadLastLines(BugReportsLogPath, 8)) sb.AppendLine("<color=#CCCCCC>" + StripTags(line) + "</color>");
            }
            else
            {
                int blocked;
                lock (CommunityConsensusReportTable) { blocked = CommunityConsensusReportTable.Count(pair => pair.Value.Count >= 3); }
                sb.AppendLine("<color=#00FFFF>Community threat tokens: " + blocked + " blocked, " + ManuallyAuthorizedAdminBlocks.Count + " admin-forced.</color>");
                sb.AppendLine("<color=#CCCCCC>Type /report [friend code or name] to report a player. Three different reporters block a token.</color>");
            }

            return sb.ToString();
        }

        private static IEnumerable<string> ReadLastLines(string path, int count)
        {
            var result = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return result;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8).Where(l => !l.StartsWith("#") && !string.IsNullOrWhiteSpace(l)).Reverse().Take(count).Reverse())
                {
                    result.Add(line.Length > 60 ? line.Substring(0, 60) : line);
                }
            }
            catch { }
            return result;
        }

                private static void RefreshInputLine()
        {
            if (InputText == null) return;

            string modeIndicator;
            if (CurrentActiveTab == ActiveUiTab.Bugs)
            {
                modeIndicator = "<color=#FFEA00>Bug input: </color>";
            }
            else if (CurrentActiveTab == ActiveUiTab.CommunityReports)
            {
                modeIndicator = "<color=#00FFFF>Report id: </color>";
            }
            else if (!string.IsNullOrEmpty(ActiveDmTargetUser))
            {
                modeIndicator = $"<color=#FF66FF>DM to {ActiveDmTargetUser} -> </color>";
            }
            else
            {
                modeIndicator = "<color=#A832D1>Group input: </color>";
            }

            bool cursorOn = ((int)(Time.unscaledTime * 2f) & 1) == 0;
            int charactersRemaining = 120 - TypedMessageBuffer.Length;
            string shown = TypedMessageBuffer.Length > 60 ? TypedMessageBuffer.Substring(TypedMessageBuffer.Length - 60) : TypedMessageBuffer;
            string line = $"{modeIndicator}<color=#FFFFFF>{shown}</color><color=#00FFFF>{(cursorOn ? "_" : " ")}</color> <color=#8A8A8A>({charactersRemaining})</color>";

            if (line != lastInput)
            {
                lastInput = line;
                InputText.text = line;
            }
        }

        private static void TryActivateDmPrefixFromBuffer()
        {
            if (CurrentActiveTab != ActiveUiTab.Chat || !string.IsNullOrEmpty(ActiveDmTargetUser)) return;
            if (!TypedMessageBuffer.StartsWith("/dm ", StringComparison.OrdinalIgnoreCase)) return;

            string rest = TypedMessageBuffer.Substring(4);
            int spaceIdx = rest.IndexOf(' ');
            if (spaceIdx > 0)
            {
                string target = rest.Substring(0, spaceIdx).Trim();
                if (!string.IsNullOrEmpty(target))
                {
                    ActiveDmTargetUser = target.Length > 20 ? target.Substring(0, 20) : target;
                    TypedMessageBuffer = rest.Substring(spaceIdx + 1);
                    lastInput = "\u0001";
                }
            }
        }

        // ------------------------------------------------------------------ typing
        private static void HandleKeyboardMenuChatCapture()
        {
            float rightNow = Time.unscaledTime;
            if (mobileKeyboard != null)
            {
                try
                {
                    string rawMobile = mobileKeyboard.text ?? string.Empty;
                    var cleanSb = new StringBuilder(rawMobile.Length);
                    foreach (char c in rawMobile)
                    {
                        if (c >= ' ' && c != '\u007F' && c != '<' && c != '>' && cleanSb.Length < 120)
                            cleanSb.Append(c);
                    }
                    TypedMessageBuffer = cleanSb.ToString();

                    if (string.IsNullOrEmpty(ActiveDmTargetUser))
                    {
                        TryActivateDmPrefixFromBuffer();
                        // Sync the native Android/iOS keyboard field so it doesn't re-inject "/dm <user> " on the next frame
                        if (!string.IsNullOrEmpty(ActiveDmTargetUser))
                        {
                            mobileKeyboard.text = TypedMessageBuffer;
                        }
                    }

                    if (mobileKeyboard.status == TouchScreenKeyboard.Status.Done)
                    {
                        if (!string.IsNullOrWhiteSpace(TypedMessageBuffer)) SubmitTypedLine(TypedMessageBuffer, rightNow);
                        TypedMessageBuffer = "";
                        mobileKeyboard = null;
                        return;
                    }
                    if (mobileKeyboard.status == TouchScreenKeyboard.Status.Canceled || mobileKeyboard.status == TouchScreenKeyboard.Status.LostFocus)
                    {
                        mobileKeyboard = null;
                    }
                }
                catch { mobileKeyboard = null; }
                return;
            }


            string typed;
            try { typed = Input.inputString; }
            catch { return; }
            if (string.IsNullOrEmpty(typed)) return;

          foreach (char characterToken in typed)
          {
                if (characterToken == '\b')
                {
                    if (TypedMessageBuffer.Length > 0)
                    {
                        TypedMessageBuffer = TypedMessageBuffer.Substring(0, TypedMessageBuffer.Length - 1);
                    }
                    else if (!string.IsNullOrEmpty(ActiveDmTargetUser))
                    {
                        ActiveDmTargetUser = "";
                        lastInput = "\u0001";
                    }
                }
                else if (characterToken == '\n' || characterToken == '\r')
                {
                    if (!string.IsNullOrWhiteSpace(TypedMessageBuffer)) SubmitTypedLine(TypedMessageBuffer, rightNow);
                    TypedMessageBuffer = "";
                    return;
                }
                else if (characterToken >= ' ' && characterToken != '\u007F' && characterToken != '<' && characterToken != '>')
                {
                    if (TypedMessageBuffer.Length < 120)
                    {
                        TypedMessageBuffer += characterToken;
                        TryActivateDmPrefixFromBuffer();
                    }
                }
            }
        }

        // In a lobby: the player's name. In the main menu there is no PlayerControl, so the saved profile name is read BY NAME
        // (AmongUs.Data.DataManager.Player.Customization.Name) and a member that this interop does not have can't break the build.
        private static string ResolveLocalChatName()
        {
            try
            {
                var local = PlayerControl.LocalPlayer;
                if (local != null && local.Data != null && !string.IsNullOrWhiteSpace(local.Data.PlayerName)) return local.Data.PlayerName;

                Type? dataManager = AccessTools.TypeByName("AmongUs.Data.DataManager");
                if (dataManager != null)
                {
                    object? player = ReadMember(dataManager, null, "Player");
                    object? customization = player != null ? ReadMember(player.GetType(), player, "Customization", "customization") : null;
                    object? name = customization != null ? ReadMember(customization.GetType(), customization, "Name", "name") : null;
                    string? text = Convert.ToString(name);
                    if (!string.IsNullOrWhiteSpace(text)) return text!;
                }
            }
            catch { }
            return "Player";
        }

        private static void SubmitTypedLine(string rawLine, float rightNow)
        {
            string sanitizedString = rawLine.Trim();
            string lowerCheck = sanitizedString.ToLowerInvariant();

            if (lowerCheck == "/bugs" || lowerCheck == "/bug") { CurrentActiveTab = ActiveUiTab.Bugs; return; }
            if (lowerCheck == "/community") { CurrentActiveTab = ActiveUiTab.CommunityReports; return; }
            if (lowerCheck == "/exit") { CurrentActiveTab = ActiveUiTab.Chat; ActiveDmTargetUser = ""; return; }
            if (lowerCheck == "/clear") { lock (LocalGroupChatHistory) { LocalGroupChatHistory.Clear(); } ActiveDmTargetUser = ""; return; }
            if (rightNow - LastMessageSentTimestamp < 1.5f) return; // flood guard

            string localPlayerName = ResolveLocalChatName();

            if (lowerCheck.StartsWith("/report "))
            {
                string rawReportTarget = sanitizedString.Substring(8).Trim();
                if (!string.IsNullOrWhiteSpace(rawReportTarget)) ProcessAdministrativeReportMacro(rawReportTarget, localPlayerName);
                LastMessageSentTimestamp = rightNow;
                return;
            }

            if (CurrentActiveTab == ActiveUiTab.Bugs)
            {
                if (lowerCheck.StartsWith("/bug "))
                {
                    string pureBugText = sanitizedString.Substring(5).Trim();
                    string bugLogLine = $"[{DateTime.Now:yyyy-MM-dd HH:mm}] By {localPlayerName}: {pureBugText}";
                    try { File.AppendAllText(BugReportsLogPath, bugLogLine + Environment.NewLine, Encoding.UTF8); } catch { }
                    LastMessageSentTimestamp = rightNow;
                }
            }
             else if (CurrentActiveTab == ActiveUiTab.Chat)
            {
                string dmTarget = ActiveDmTargetUser;
                ActiveDmTargetUser = "";

                sanitizedString = FACChatAntiCheat.ScrubAndSanitizeChatPayload(sanitizedString);
                var textChunks = SplitTextIntoSmartWordChunks(sanitizedString, 100);
                if (menuHost != null) FACIl2Cpp.Run(menuHost, CoQueueAndLogTextChunks(localPlayerName, textChunks, dmTarget));
                LastMessageSentTimestamp = rightNow;
            }


            nextBodyRefresh = 0f;
        }

        // ------------------------------------------------------------------ community blacklist (unchanged logic)
        private static void ProcessAdministrativeReportMacro(string rawTargetInput, string reporterHostName)
        {
            try
            {
                string target6DigitToken = Compute6DigitCryptographicToken(rawTargetInput);
                bool isSenderAuthoritativeAdmin = false;
                if (PlayerControl.LocalPlayer != null)
                {
                    isSenderAuthoritativeAdmin = FACGlobalNetworkAuthority.IsGlobalNetworkAdmin(PlayerControl.LocalPlayer);
                }

                lock (CommunityConsensusReportTable)
                {
                    if (!CommunityConsensusReportTable.ContainsKey(target6DigitToken)) CommunityConsensusReportTable[target6DigitToken] = new HashSet<string>();
                    CommunityConsensusReportTable[target6DigitToken].Add(reporterHostName.ToLowerInvariant());

                    if (isSenderAuthoritativeAdmin)
                    {
                        if (!ManuallyAuthorizedAdminBlocks.Contains(target6DigitToken))
                        {
                            ManuallyAuthorizedAdminBlocks.Add(target6DigitToken);
                            System.Console.WriteLine($"[FAC ADMIN OVERRIDE]: Forced pushed a global ban on this token: {target6DigitToken}");
                        }
                    }

                    int totalApprovals = CommunityConsensusReportTable[target6DigitToken].Count;
                    if (totalApprovals >= 3 || isSenderAuthoritativeAdmin)
                    {
                        if (File.Exists(CommunityIntelligenceLogPath))
                        {
                            var existingBans = File.ReadAllLines(CommunityIntelligenceLogPath);
                            if (!existingBans.Contains(target6DigitToken))
                            {
                                File.AppendAllText(CommunityIntelligenceLogPath, target6DigitToken + Environment.NewLine, Encoding.UTF8);
                                System.Console.WriteLine($"[FAC GLOBAL BLACKLIST]: Hard blocking token signature: {target6DigitToken}");
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public static string Compute6DigitCryptographicToken(string rawInput)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) return "ERR000";
            try
            {
                using (System.Security.Cryptography.SHA256 sha256 = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] inputBytes = Encoding.UTF8.GetBytes(rawInput.Trim().ToLowerInvariant());
                    byte[] hashBytes = sha256.ComputeHash(inputBytes);
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < 3; i++) sb.Append(hashBytes[i].ToString("X2"));
                    return sb.ToString();
                }
            }
            catch { return "ERR555"; }
        }

        private static void ReloadCryptographicCommunityBlocks()
        {
            try
            {
                if (!File.Exists(CommunityIntelligenceLogPath))
                {
                    File.WriteAllText(CommunityIntelligenceLogPath, "# CRYPTO BLACKLIST REGISTER\n", Encoding.UTF8);
                    return;
                }

                lock (CommunityConsensusReportTable)
                {
                    foreach (string line in File.ReadAllLines(CommunityIntelligenceLogPath))
                    {
                        string cleanToken = line.Trim().ToUpperInvariant();
                        if (cleanToken.Length == 6 && !cleanToken.StartsWith("#"))
                        {
                            if (!CommunityConsensusReportTable.ContainsKey(cleanToken))
                            {
                                CommunityConsensusReportTable[cleanToken] = new HashSet<string> { "global_sync_node_1", "global_sync_node_2", "global_sync_node_3" };
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public static bool IsCryptographicTokenGloballyBlacklisted(string encryptedToken)
        {
            if (ManuallyAuthorizedAdminBlocks.Contains(encryptedToken)) return true;
            lock (CommunityConsensusReportTable)
            {
                if (CommunityConsensusReportTable.TryGetValue(encryptedToken, out var hostsList)) return hostsList.Count >= 3;
            }
            return false;
        }

        // ------------------------------------------------------------------ chat echo
        private static List<string> SplitTextIntoSmartWordChunks(string str, int maxChunkSize)
        {
            var chunksList = new List<string>();
            if (string.IsNullOrEmpty(str)) return chunksList;

            string[] words = str.Split(' ');
            StringBuilder currentChunk = new StringBuilder();
            foreach (string word in words)
            {
                if (currentChunk.Length + word.Length + 1 > maxChunkSize)
                {
                    if (currentChunk.Length > 0)
                    {
                        chunksList.Add(currentChunk.ToString().TrimEnd());
                        currentChunk.Clear();
                    }

                    string trackingWord = word;
                    while (trackingWord.Length > maxChunkSize)
                    {
                        chunksList.Add(trackingWord.Substring(0, maxChunkSize));
                        trackingWord = trackingWord.Substring(maxChunkSize);
                    }
                    currentChunk.Append(trackingWord).Append(" ");
                }
                else currentChunk.Append(word).Append(" ");
            }
            if (currentChunk.Length > 0) chunksList.Add(currentChunk.ToString().TrimEnd());
            return chunksList;
        }

     // ============================================================================
     // HOOK 1: Inside Outbound Engine (CoQueueAndLogTextChunks)
     // ============================================================================
         private static IEnumerator CoQueueAndLogTextChunks(string senderName, List<string> textChunks, string dmTarget = "")
     {
         bool isDm = !string.IsNullOrEmpty(dmTarget);
         foreach (string individualChunk in textChunks)
         {
             string msgId = Guid.NewGuid().ToString("N").Substring(0, 8);
             string cleanName = StripTags(senderName).ToUpperInvariant();
             string cleanChunk = StripTags(individualChunk);
             string timestampStr = $"<color=#8A8A8A>[{DateTime.Now:HH:mm:ss}]</color>";
             string statusTag = $"<link=\"ack:{msgId}\"><color=#8A8A8A> [..]</color></link>";

             string formattedUIStr = isDm
                 ? $"{timestampStr} <color=#FFD700>[IMPORTANT]</color> <color=#FF66FF>DM to {dmTarget.ToUpperInvariant()}</color><color=#8A8A8A> -></color> <color=#FFFFFF>{cleanChunk}</color>{statusTag}"
                 : $"{timestampStr} <color=#A832D1>{cleanName}<color=#8A8A8A> -> <color=#00FFFF>{cleanChunk}{statusTag}";

             lock (TrackedOutgoing)
             {
                 TrackedOutgoing.Add(new OutgoingTrackEntry
                 {
                     MsgId = msgId,
                     SenderName = senderName,
                     Text = individualChunk,
                     DmTarget = dmTarget,
                     LastSentTime = Time.unscaledTime
                 });
                 if (TrackedOutgoing.Count > 25) TrackedOutgoing.RemoveAt(0);
             }
             SavePendingMessagesToDisk();

             lock (LocalGroupChatHistory)
             {
                 LocalGroupChatHistory.Add(formattedUIStr);
                 TrimHistoryPreservingImportant();
             }
             nextBodyRefresh = 0f;

             if (isDm)
             {
                 FACChatLogger.AppendGroupLog("sent-dm", senderName, $"[IMPORTANT -> {dmTarget}] {individualChunk}");
             }
             else
             {
                 FACChatLogger.AppendGroupLog("sent", senderName, individualChunk);
             }

             FACGlobalChatTransport.Enqueue(senderName, individualChunk, msgId, dmTarget);
             yield return new WaitForSeconds(2.0f);
         }
     }
        private static void BroadcastChunkOverEOSFriendsPipe(string senderName, string textContent)
        {
            // The community relay (TheFACGlobalChatTransport.cs, your Cloudflare Worker) is a plain HTTPS client that only runs in the main menu and does
            // nothing until cfg Enabled + RelayUrl are set. No game RPC and nothing of the Innersloth network is involved.
            FACGlobalChatTransport.Enqueue(senderName, textContent);
        }

        // ---------------------------------------------------------------------------------------------
        // Online friends, best effort. Looked up BY NAME in Assembly-CSharp (the EOS type used before does not exist in the
        // current interop). Result is cached for 2 seconds so the per-frame loop never does reflection per frame.
        // ---------------------------------------------------------------------------------------------
        private static float friendsCacheTime = -10f;
        private static List<string> friendsCache = new List<string>();
        private static Type? friendsServiceType = null;
        private static bool friendsLookupDone = false;

        private static Type? FindFriendsServiceType()
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != "Assembly-CSharp") continue;
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(x => x != null).ToArray()!; }
                catch { continue; }
                foreach (Type candidate in types)
                {
                    if (candidate.Name == "EOSFriendsService" || candidate.Name == "FriendsService") return candidate;
                }
            }
            return null;
        }

        private static object? ReadMember(Type type, object? instance, params string[] names)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            foreach (string name in names)
            {
                try
                {
                    object? value = type.GetProperty(name, all)?.GetValue(instance, null) ?? type.GetField(name, all)?.GetValue(instance);
                    if (value != null) return value;
                }
                catch { }
            }
            return null;
        }

        private static List<string> GetOnlineFriendNames()
        {
            float now = Time.unscaledTime;
            if (now - friendsCacheTime < 2f) return friendsCache;
            friendsCacheTime = now;

            var result = new List<string>();
            try
            {
                if (!friendsLookupDone)
                {
                    friendsLookupDone = true;
                    friendsServiceType = FindFriendsServiceType();
                    System.Console.WriteLine(friendsServiceType != null
                        ? $"[FAC Friends]: Using friends service type {friendsServiceType.FullName}"
                        : "[FAC Friends]: No friends-service type found in Assembly-CSharp; the peer list will stay empty.");
                }

                if (friendsServiceType != null)
                {
                    object? instance = ReadMember(friendsServiceType, null, "Instance");
                    object? list = instance != null ? ReadMember(friendsServiceType, instance, "Friends", "friends", "FriendsList") : null;
                    if (list is IEnumerable entries)
                    {
                        foreach (object? friend in entries)
                        {
                            if (friend == null) continue;
                            Type friendType = friend.GetType();
                            object? presence = ReadMember(friendType, friend, "PresenceState");
                            if (presence != null && Convert.ToInt32(presence) != 0) continue;
                            string? name = Convert.ToString(ReadMember(friendType, friend, "Name", "PlayerName", "DisplayName"));
                            if (!string.IsNullOrWhiteSpace(name)) result.Add(name);
                        }
                    }
                }
            }
            catch { }

            friendsCache = result;
            return result;
        }

        public static void HandleInboundEOSPacketPayload(string rawIncomingStream)
        {
            if (string.IsNullOrWhiteSpace(rawIncomingStream) || !rawIncomingStream.StartsWith("FAC_P2P|")) return;
            try
            {
                string[] parts = rawIncomingStream.Split('|');
             if (parts.Length < 3) return;
                string peerSenderName = StripTags(parts[1]);
                        bool isBrowser = string.Equals(peerSenderName, "The FAC Browser", StringComparison.OrdinalIgnoreCase);
             string peerMessageContent = isBrowser ? parts[2] : StripTags(parts[2]);

                FACChatLogger.AppendGroupLog("recv", peerSenderName, peerMessageContent);
             string timestampStr = $"<color=#8A8A8A>[{DateTime.Now:HH:mm:ss}]</color>";
              string formattedUIStr = $"{timestampStr} <color=#00FFFF>{peerSenderName.ToUpper()}</color><color=#8A8A8A> -></color> <color=#FFFFFF>{peerMessageContent}</color>";
          lock (LocalGroupChatHistory)
                {
    LocalGroupChatHistory.Add(formattedUIStr);
    TrimHistoryPreservingImportant();
             }
           nextBodyRefresh = 0f;
 
            }
            catch { }
        }
/*
        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Start))]
        [HarmonyPostfix]
        private static void HudManager_Postfix(global::HudManager __instance)
        {
            if (__instance == null) return;
      try
      {
       if (AmongUsPCMod.GameState.IsLobby == true)
         {

           if (menuChatEnabled != null && !menuChatEnabled.Value)
                {
                    System.Console.WriteLine(Tag + "MenuChat is switched off in the cfg: no chat tag is built.");
                    return;
                }

                BuildPanel();
                if (!FACIl2Cpp.Run(__instance, CoPresenceLoop()))
                    System.Console.WriteLine(Tag + "coroutines are unavailable: the menu chat cannot run.");

                // Community relay (TheFACGlobalChatTransport.cs): a poll loop on the same menu object. It idles while cfg Enabled / RelayUrl are not set,
                // a newer loop (menu reloaded) retires the older one, and it dies with the menu scene.
                FACGlobalChatTransport.EnsureRelayStarted();
                    System.Console.WriteLine(Tag + "coroutines are unavailable: the community relay cannot run.");

                if (!TagObj.activeSelf) TagObj.SetActive(true);

                HandleToggleInput();

                if (WindowObj.activeSelf != windowOpen) WindowObj.SetActive(windowOpen);
                if (!windowOpen) return;
              
                HandleKeyboardMenuChatCapture();

                float now = Time.unscaledTime;
                if (now >= nextBodyRefresh)
                {
                    nextBodyRefresh = now + 0.25f;
                    RefreshBodyText();
                }
                RefreshInputLine();
           }
       }
         catch (Exception ex) 
        {System.Console.WriteLine($"[The FAC] Custom chat build inside the lobby FAILED {ex.Message}");}
       }
 */
                private static void CheckAndTriggerAutoJoinOnLobbyClick(Vector3 clickScreenPosition)
        {
            try
            {
                if (!windowOpen || CurrentActiveTab != ActiveUiTab.Chat || FriendsListDisplayArea == null) return;

                Camera? camera = ResolveActiveUiCamera();
                if (camera == null) return;

                int linkIndex = TMP_TextUtilities.FindIntersectingLink(FriendsListDisplayArea, clickScreenPosition, camera);
                if (linkIndex < 0) return;

                TMP_LinkInfo linkInfo = FriendsListDisplayArea.textInfo.linkInfo[linkIndex];
                string linkId = linkInfo.GetLinkID().Trim();

                // 1. Click-to-retry handler on unconfirmed [..] badges
                if (linkId.StartsWith("ack:", StringComparison.OrdinalIgnoreCase))
                {
                    string msgId = linkId.Substring(4).Trim();
                    RetryOutgoingMessageById(msgId);
                    return;
                }

                // 2. Existing 6-letter lobby code auto-fill
                string roomCodeToken = linkId.ToUpperInvariant();
                if (roomCodeToken.Length == 6 && Regex.IsMatch(roomCodeToken, "^[A-Z]{6}$"))
                {
                    ExecuteNativeMatchmakerJoinSequence(roomCodeToken);
                }
            }
            catch { }
        }

        private static void RetryOutgoingMessageById(string msgId)
        {
            if (string.IsNullOrEmpty(msgId)) return;

            OutgoingTrackEntry? target = null;
            float now = Time.unscaledTime;

            lock (TrackedOutgoing)
            {
                for (int i = 0; i < TrackedOutgoing.Count; i++)
                {
                    if (TrackedOutgoing[i].MsgId == msgId)
                    {
                        if (TrackedOutgoing[i].DeliveredPeers.Count > 0) return; // Already delivered
                        if (now - TrackedOutgoing[i].LastSentTime < 3.0f) return; // Anti-spam cooldown
                        TrackedOutgoing[i].LastSentTime = now;
                        target = TrackedOutgoing[i];
                        break;
                    }
                }
            }

            if (target != null)
            {
                FACGlobalChatTransport.Enqueue(target.SenderName, target.Text, target.MsgId, target.DmTarget);
                nextBodyRefresh = 0f;
            }
        }

        
private static void ExecuteNativeMatchmakerJoinSequence(string targetedRoomCode)
{
    try
    {
        if (!AmongUsPCMod.GameState.IsNotJoined) return;
        var menuManager = menuHost as global::MainMenuManager;
        if (menuManager == null)
        {
            menuManager = UnityEngine.Object.FindObjectOfType<global::MainMenuManager>();
        }
        if (menuManager == null) return;

        menuManager.OpenEnterCodeMenu(true);

        if (menuManager.enterCodeContainer != null)
        {
            // Use TMP_Text (the unified base class) to avoid implicit conversion type collisions entirely
            TMPro.TMP_Text? enterCodeTextMesh = menuManager.enterCodeContainer.GetComponentInChildren<TMPro.TextMeshPro>();
            if (enterCodeTextMesh == null)
            {
                enterCodeTextMesh = menuManager.enterCodeContainer.GetComponentInChildren<TMPro.TextMeshProUGUI>();
            }

            if (enterCodeTextMesh != null)
            {
                enterCodeTextMesh.text = targetedRoomCode.ToUpperInvariant();
                TypedMessageBuffer = ""; 

                System.Console.WriteLine($"[FAC UI Macro]: Filled code '{targetedRoomCode}' into text container.");
                ExpertManagerPlugin.SendLocalCommandFeedback($"<color=#00FF44>[FAC Macro]: Filled code {targetedRoomCode}! Click the arrow button to connect.</color>");
                return;
            }
        }
    }
    catch (Exception ex)
    {
        System.Console.WriteLine("[FAC Join Macro Fault]: Intercepting UI elements failed: " + ex.Message);
    }
}

         
        // Replaces the old FACMenuPresenceLoopBridge MonoBehaviour: a custom MonoBehaviour needs a MonoBehaviour(IntPtr) constructor and this project's
        // reference assemblies don't have one (CS1729). A coroutine on the game's MainMenuManager ticks EVERY frame (the old 30 Hz sampling dropped
        // key presses) and ends with the menu scene.
        internal static IEnumerator CoPresenceLoop()
        {
            while (OverlayUIContainer != null)
            {
            // Explenation inside TheFACGlobalChatTransport.cs 
                if (FACShutdownGuardPatch.IsQuitting) yield break;
                TickPresenceScanEngine();
                yield return null;
            }
        }
    }
      public static class FACLobbyChatHooks
    {
        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Start))]
        [HarmonyPostfix]
        public static void HudManager_Postfix(global::HudManager __instance)
        {
            if (__instance == null) return;
            if (__instance == null || __instance.UICamera == null) return;
            if (FACMainMenuFriendsOverlay.menuChatEnabled != null && !FACMainMenuFriendsOverlay.menuChatEnabled.Value) return;

            try
            {
                FACMainMenuFriendsOverlay.ResetOverlayReferences();
                FACMainMenuFriendsOverlay.menuHost = __instance;
                FACMainMenuFriendsOverlay.BuildPanel();
                if (FACMainMenuFriendsOverlay.OverlayUIContainer != null)
                {
                    FACMainMenuFriendsOverlay.OverlayUIContainer.transform.SetParent(__instance.transform, false);
                    FACMainMenuFriendsOverlay.OverlayUIContainer.transform.localPosition = Vector3.zero;
                    int uiLayer = LayerMask.NameToLayer("UI");
                    if (uiLayer >= 0) SetLayerRecursively(FACMainMenuFriendsOverlay.OverlayUIContainer, uiLayer);
                }
         
            FACIl2Cpp.Run(__instance, FACMainMenuFriendsOverlay.CoPresenceLoop());
                FACGlobalChatTransport.EnsureRelayStarted(__instance);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine(FACMainMenuFriendsOverlay.Tag + "lobby chat build failed: " + ex.Message);
            }
        }

        private static void SetLayerRecursively(GameObject obj, int layer)
        {
            obj.layer = layer;
            for (int i = 0; i < obj.transform.childCount; i++)
            {
                SetLayerRecursively(obj.transform.GetChild(i).gameObject, layer);
            }
        }

        [HarmonyPatch(typeof(global::PlayerControl), nameof(global::PlayerControl.CanMove), MethodType.Getter)]
        [HarmonyPostfix]
        public static void PlayerControl_CanMove_Postfix(global::PlayerControl __instance, ref bool __result)
        {
            if (FACMainMenuFriendsOverlay.windowOpen)
            {
                __result = false;
            }
         }
    }
}
