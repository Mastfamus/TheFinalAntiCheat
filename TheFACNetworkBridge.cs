#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Hazel;
using InnerNet;
using UnityEngine;
using TMPro;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Utils;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC NETWORK BRIDGE: TWO-PART WELCOME, GLOBAL RADAR & TOP TEXTS (v15.0.0)
    // ============================================================================
    [HarmonyPatch]
    public static class TheFACNetworkBridge
    {
        private static GameObject? facLoadingTextObject;
        private static TextMeshProUGUI? facLoadingTextComponent;
        private static float facLoadingTextCycleTime = 0f;
        private static int facLoadingTextIndex = 0;

        // Памет на The FAC за жива класификация на всички модове в реално време
        public static Dictionary<byte, string> DetectedModdedPlayers = new Dictionary<byte, string>();

        private static string[] facLoadingLines = new string[] {
            "<color=#00FFFF>[The FAC]: Hello human. Welcome to the matrix...§k§k</color>",
            "<color=#FFD700>[System]: Radar has detected an unknown RPC channel...</color>",
            "<color=#00FF00>[Tip]: Type /fix (ID) in chat to try and fix blackscreened players.</color>",
            "<color=#FF0000>[The FAC Core]: RPC validators:</color> <color=#00FF00>Online</color>, <color=#FF0000>Anti-bot&exploit protections:</color> <color=#00FF00>online</color>... <color=#FF0000>All system checks passed. All Anti-Cheat sheilds are <color=#00FF00>online</color>!",
            "<color=#8A2BE2>[The FAC]: Stealth Module Cloaking Active.</color>",
            "<color=#00FF00>[The FAC Core]: Anti-Hijack Shield is on&ready to protect your host rights.</color>",
            "<color=#8A2BE2>[Tip]: Have block fortegreen on at all times to reduce blackscreens!</color>",
            "<color=#8A2BE2>[The FAC]: During extreme network stress or lobby start(if the config is on) the room will auto-private itself.</color>",
            "<color=#00FFFF>[The FAC Alert]: Cheat menu detected! Canceling all RPC packets from that user.</color>",
            "<color=#00FFFF>[§k§k§kErrᓭᒷᓵ∷ᒷℸ4ᓭᒷᓵ∷ᒷℸ04ᓭᒷᓵ∷ᒷℸ]: Hello thereᓭᒷᓵ∷ᒷℸ little bean, muhahahaᓭᒷᓵ∷ᒷℸ..§k§k§k. Did you know that §km§kd that you're §k§k§k§k§k§kplaying with has some secrets that are me§k§kant to be hidden?§k§k ERROR: Contain§k§k§kment breach detec§k§kted. Evacuate!§k ᓭᒷᓵ∷ᒷℸᓭᒷᓵ∷ᒷℸᓭᒷᓵ∷ᒷℸ</color>"
        };

        // ----------------------------------------------------------------
        // (Removed: the HandleGameData "global RPC classification scanner". It read `subReader.Tag` as the RPC call id and `parentReader.Tag` as the
        //  sender, but for a GameData message both are the MESSAGE tag (5 / 6): no branch could ever match, DetectedModdedPlayers stayed empty, and it
        //  copied a reader for every packet. Mod / cheat-menu detection is done by TheFACRpcRadar (PlayerControl.HandleRpc), which sees the real call id.)
        // ----------------------------------------------------------------

        // ----------------------------------------------------------------
        // PATCH 2: WELCOME MESSAGE - one big message, shown ONLY to the host in the local chat (nothing is sent to the other players,
        // so it can't be delayed by the chat queue or counted as spam)
        //
        // Why it never appeared: AmongUsClient.OnGameJoined fires BEFORE the host's own PlayerControl exists, and the old postfix started with
        // "if (PlayerControl.LocalPlayer == null ...) return;", so the coroutine that waits for the chat was never even started.
        // Now OnGameJoined and the lobby start both ask for the welcome, a "once per game id" guard keeps it single, and the coroutine itself waits
        // (up to 40 s) for everything it needs: the host role, the local player and the chat.
        // ----------------------------------------------------------------
        private static int welcomedGameId = -1;
        private static bool welcomeRunning;

        [HarmonyPatch(typeof(global::AmongUsClient), "OnGameJoined")]
        [HarmonyPostfix]
        public static void Postfix()
        {
            TryStartWelcome("OnGameJoined");
        }

        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void LobbyStart_Postfix()
        {
            TryStartWelcome("lobby start");
        }

        private static void TryStartWelcome(string source)
        {
            try
            {
                var client = AmongUsClient.Instance;
                if (client == null || welcomeRunning) return;

                int gameId = client.GameId;
                if (gameId != 0 && gameId == welcomedGameId) return; // this game already got its welcome

                welcomeRunning = true;
                if (!FACIl2Cpp.Run(client, CoShowLocalWelcomeMessage()))
                {
                    welcomeRunning = false;
                    System.Console.WriteLine("[The FAC Welcome]: coroutines are unavailable, the welcome message was skipped.");
                }
                else if (ExpertManagerPlugin.ShowDebugLogs)
                {
                    System.Console.WriteLine($"[The FAC Welcome]: waiting for the lobby chat (asked by {source}).");
                }
            }
            catch (Exception ex)
            {
                welcomeRunning = false;
                System.Console.WriteLine("[The FAC Welcome]: could not start: " + ex.Message);
            }
        }

        private const string WelcomeMessage =
            "Welcome general to <color=#6b2fbb>The Final Anti-Cheat</color>, a <i>client-only</i> mod made with lots of host weapons and a very powerful " +
            "<color=#8A2BE2>Anti-Cheat</color> to help YOU protect your lobbies.\n" +
            "Check the cfg file to configure the mod , everything is inside it; I strongly suggest you keep most of the Anti-Cheat protections on. " +
            "Type /commands to view all available commands.\n You can also add Admins and VIps to help you out! To add an Admin open the ImmunePlayers.txt file inside the mod folder (TheFAC_Data) and add the user's friend code for vips do the same but inside the VipPlayers.txt file" +
            "Tip: if your lobby (or other lobbies) is getting overrun by cheaters, turn InstaBanPopularCheats <color=#09E84D>ON</color> it bans most cheat menus on Handshake(when a user with it joins)!";

        private static IEnumerator CoShowLocalWelcomeMessage()
        {
            bool shown = false;
            try
            {
                // wait until the chat can show a line and we know whether this client is the host
                float waited = 0f;
                bool ready = false;
                while (waited < 40f)
                {
                    var client = AmongUsClient.Instance;
                    if (client == null) yield break;

                    var hud = FACIl2Cpp.TryGetHud(); // never HudManager.Instance: that CREATES an empty HudManager when none exists
                    if (client.AmHost && PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.Data != null &&
                        hud != null && hud.Chat != null && global::LobbyBehaviour.Instance != null)
                    {
                        ready = true;
                        break;
                    }

                    yield return new WaitForSeconds(0.5f);
                    waited += 0.5f;
                }

                if (!ready)
                {
                    System.Console.WriteLine("[The FAC Welcome]: skipped (not the host, or the lobby chat never became available).");
                    yield break;
                }

                // a few seconds after the lobby appeared, so the line is not buried under the loading noise
                yield return new WaitForSeconds(3.0f);
                if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || PlayerControl.LocalPlayer == null) yield break;

                ExpertManagerPlugin.SendLocalCommandFeedback(WelcomeMessage);
                welcomedGameId = AmongUsClient.Instance.GameId;
                shown = true;
                System.Console.WriteLine("[The FAC Welcome]: welcome message shown to the host.");
            }
            finally
            {
                welcomeRunning = false;
                if (!shown && ExpertManagerPlugin.ShowDebugLogs) System.Console.WriteLine("[The FAC Welcome]: finished without showing the message.");
            }
        }

       // ----------------------------------------------------------------
        //  FLOATING TIPS ON LOADING & TRANSITION SCREENS (Self-contained)
        // ----------------------------------------------------------------
        [HarmonyPatch(typeof(global::AmongUsClient), "Update")]
        [HarmonyPostfix]
        public static void AmongUsClientUpdate_Postfix()
        {
            UpdateLoadingTipOverlay();
        }

        private static bool IsInTransitionOrLoading()
        {
            try
            {
                var hud = FACIl2Cpp.TryGetHud();
                if (hud != null && hud.GameLoadAnimation != null && hud.GameLoadAnimation.activeInHierarchy)
                    return true;
            }
            catch { }

            if (GameState.IsNotJoined) return false;
            if (GameState.IsInGamePlay) return false;

            // Intro cutscene / map load transition
            if (GameState.IsInIntro) return true;

            // Joining/connecting to an online lobby before players spawn
            if (GameState.IsOnlineGame && !GameState.InGame) return true;

            // Transitioning from lobby into a match before ShipStatus finishes loading
            if (GameState.InGame && !GameState.IsLobby && !GameState.IsShip && !GameState.IsEnded) return true;

            return false;
        }

        internal static void UpdateLoadingTipOverlay()
        {
            try
            {
                if (!IsInTransitionOrLoading())
                {
                    if (facLoadingTextObject != null && facLoadingTextObject.activeSelf)
                        facLoadingTextObject.SetActive(false);
                    return;
                }

                EnsureLoadingOverlay();
                if (facLoadingTextObject == null || facLoadingTextComponent == null) return;

                if (facLoadingTextComponent.font == null)
                {
                    TMP_FontAsset? lateFont = FindBestTmpFont();
                    if (lateFont != null)
                    {
                        facLoadingTextComponent.font = lateFont;
                        try { facLoadingTextComponent.ForceMeshUpdate(); } catch { }
                    }
                }
            

                if (!facLoadingTextObject.activeSelf)
                {
                    facLoadingTextObject.SetActive(true);
                    AdvanceTipLine();
                }
                else if (Time.unscaledTime >= facLoadingTextCycleTime)
                {
                    AdvanceTipLine();
                }
            }
            catch { }
        }

               private static void AdvanceTipLine()
        {
            if (facLoadingTextComponent == null || facLoadingLines.Length == 0) return;
            facLoadingTextIndex = (facLoadingTextIndex + 1) % facLoadingLines.Length;
            facLoadingTextCycleTime = Time.unscaledTime + 3.8f;
            facLoadingTextComponent.text = facLoadingLines[facLoadingTextIndex];
            try { facLoadingTextComponent.ForceMeshUpdate(); } catch { }
        }

        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.HideGameLoader))]
        [HarmonyPostfix]
        public static void HideGameLoader_Postfix()
        {
            if (facLoadingTextObject != null && facLoadingTextObject.activeSelf)
                facLoadingTextObject.SetActive(false);
        }

        private static TMP_FontAsset? FindBestTmpFont()
        {
            var existingTmps = FACIl2Cpp.FindAllLoaded<TMP_Text>();
            for (int i = 0; i < existingTmps.Count; i++)
            {
                if (existingTmps[i] != null && existingTmps[i].font != null)
                    return existingTmps[i].font;
            }

            try
            {
                if (TMP_Settings.defaultFontAsset != null)
                    return TMP_Settings.defaultFontAsset;
            }
            catch { }

            var fonts = FACIl2Cpp.FindAllLoaded<TMP_FontAsset>();
            return fonts.Count > 0 ? fonts[0] : null;
        }

        private static void EnsureLoadingOverlay()
        {
            if (facLoadingTextObject != null && facLoadingTextComponent != null) return;

            TMP_FontAsset? validFont = FindBestTmpFont();
            var canvasObj = new GameObject("TheFAC_LoadingTipCanvas");
            UnityEngine.Object.DontDestroyOnLoad(canvasObj);

            var facLoadingCanvas = canvasObj.AddComponent<Canvas>();
            facLoadingCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            facLoadingCanvas.sortingOrder = 32767;

            facLoadingTextObject = new GameObject("TheFAC_TopLoadingOverlay");
            facLoadingTextObject.transform.SetParent(canvasObj.transform, false);

            var rect = facLoadingTextObject.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 1f);
            rect.anchorMax = new Vector2(0.5f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -35f);
            rect.sizeDelta = new Vector2(1100f, 60f);

            facLoadingTextObject.AddComponent<CanvasRenderer>();
            facLoadingTextComponent = facLoadingTextObject.AddComponent<TextMeshProUGUI>();
            if (validFont != null) facLoadingTextComponent.font = validFont;
            facLoadingTextComponent.alignment = TextAlignmentOptions.Center;
            facLoadingTextComponent.fontSize = 22f;
            facLoadingTextComponent.enableWordWrapping = true;
            facLoadingTextComponent.color = Color.white;
            facLoadingTextComponent.text = facLoadingLines[0];
            try { facLoadingTextComponent.ForceMeshUpdate(); } catch { }
        }
    }
}