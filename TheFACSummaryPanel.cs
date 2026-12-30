#nullable enable
using HarmonyLib;
using UnityEngine;
using TMPro;
using System.Text;
using System.Collections.Generic;
using System.Collections;
using System.Linq;
using System;
using AmongUs.GameOptions;

namespace AmongUsPCMod
{
    [HarmonyPatch]
    public static class FACSummaryManager
    {
      
        public static GameObject? SummaryUIContainer;
        public static GameObject? ToggleButtonInstance;
        public static bool IsPanelExplicitlyHidden = false;
        public static bool ForceShowViaEmergencyEnd = false;
        public static bool ShowSummaryInLobbyRequested = false;
        private static readonly HashSet<int> scheduledAutoEndScenes = new HashSet<int>();
        private static string lastSummaryText = string.Empty;
        private static float nextLobbyButtonSearchTime = 0f;

        private static EndGameManager? activeEndGameManager;
        private static readonly Vector2 EndToggleHitSize = new Vector2(2.4f, 0.55f);

        // =========================================================================
        //  LOBBY SUMMARY PANEL (UNCHANGED)
        // =========================================================================
          public static void RenderOrUpdateSummaryPanel(HudManager hud)
        {
            if (!hud) return;
            if (activeEndGameManager) return; // Unity lifetime check handles destroyed EndGameManager

            bool isEndScreen = ForceShowViaEmergencyEnd;
            if (!isEndScreen && (AmongUsClient.Instance == null || !AmongUsClient.Instance.InOnlineScene)) return;


            bool isLobby = ShipStatus.Instance == null && !isEndScreen &&
                           AmongUsClient.Instance != null &&
                           AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started;

            if (!isEndScreen && !isLobby)
            {
                if (SummaryUIContainer != null || ToggleButtonInstance != null) DestroySummaryUI();
                return;
            }

            if (isLobby && ToggleButtonInstance == null && Time.unscaledTime >= nextLobbyButtonSearchTime)
            {
                nextLobbyButtonSearchTime = Time.unscaledTime + 1.0f;
                CreateLobbyToggleButton(hud);
            }

            bool shouldShowPanel = isEndScreen
                ? !IsPanelExplicitlyHidden
                : (ShowSummaryInLobbyRequested && !IsPanelExplicitlyHidden);

            if (!shouldShowPanel)
            {
                if (SummaryUIContainer != null && SummaryUIContainer.activeSelf)
                    SummaryUIContainer.SetActive(false);
                return;
            }

            if (SummaryUIContainer == null)
            {
                CreateSummaryPanelObject(hud.transform, null);
            }

            if (SummaryUIContainer != null)
            {
                if (!SummaryUIContainer.activeSelf) SummaryUIContainer.SetActive(true);
                var tmProComponent = SummaryUIContainer.GetComponent<TextMeshPro>();
                if (tmProComponent != null)
                {
                    string summary = BuildSummaryText();
                    if (summary != lastSummaryText)
                    {
                        lastSummaryText = summary;
                        tmProComponent.text = summary;
                    }
                }
            }
        }

        private static void CreateLobbyToggleButton(HudManager hud)
        {
            GameObject? baseButtonObj = null;
            if (hud.Chat != null && hud.Chat.chatButton != null)
                baseButtonObj = hud.Chat.chatButton.gameObject;
            else if (hud.MapButton != null)
                baseButtonObj = hud.MapButton.gameObject;

            if (baseButtonObj == null) return;

            ToggleButtonInstance = UnityEngine.Object.Instantiate(baseButtonObj, hud.transform);
            ToggleButtonInstance.name = "FAC_SummaryToggleButton";

            var aspect = ToggleButtonInstance.GetComponent<AspectPosition>();
            if (aspect != null) UnityEngine.Object.Destroy(aspect);

            var camera = hud.UICamera != null ? hud.UICamera : Camera.main;
            if (camera != null)
            {
                ToggleButtonInstance.transform.position = AspectPosition.ComputeWorldPosition(
                    camera,
                    AspectPosition.EdgeAlignments.LeftTop,
                    new Vector3(0.65f, 0.45f, -10f)
                );
            }
            else
            {
                ToggleButtonInstance.transform.localPosition = new Vector3(-4.2f, 2.55f, -10f);
            }

            ToggleButtonInstance.transform.localScale = new Vector3(0.65f, 0.65f, 1f);
            ToggleButtonInstance.SetActive(true);

            var passiveBtn = ToggleButtonInstance.GetComponent<PassiveButton>();
            if (passiveBtn != null)
            {
                FACIl2Cpp.SetClick(passiveBtn, () =>
                {
                    if (!ShowSummaryInLobbyRequested)
                    {
                        ShowSummaryInLobbyRequested = true;
                        IsPanelExplicitlyHidden = false;
                    }
                    else
                    {
                        IsPanelExplicitlyHidden = !IsPanelExplicitlyHidden;
                    }
                });
            }
        }

        // =========================================================================
        //  END-GAME SUMMARY PANEL (DRIVEN BY FACPluginTick, NO PER-FRAME REBUILDS)
        // =========================================================================
        internal static void TickEndGame()
        {
            if (activeEndGameManager == null) return;

            // 1. Build toggle pill + summary panel ONCE if missing (never rebuilds text every frame)
            if (ToggleButtonInstance == null)
            {
                CreateEndGameTogglePill(activeEndGameManager.transform);
            }

            if (SummaryUIContainer == null)
            {
                CreateSummaryPanelObject(activeEndGameManager.transform, activeEndGameManager);
                var tmp = SummaryUIContainer != null ? SummaryUIContainer.GetComponent<TextMeshPro>() : null;
                if (tmp != null)
                {
                    lastSummaryText = BuildSummaryText();
                    tmp.text = lastSummaryText;
                }
                if (SummaryUIContainer != null)
                    SummaryUIContainer.SetActive(!IsPanelExplicitlyHidden);
            }

            // 2. Lightweight input check only (desktop click + Android single-tap on [Summary] + 3-finger tap)
            HandleEndGameTouchAndClick();
        }

        private static void CreateEndGameTogglePill(Transform parent)
        {
            ToggleButtonInstance = new GameObject("FAC_EndSummaryTogglePill");
            ToggleButtonInstance.transform.SetParent(parent, false);
            ToggleButtonInstance.SetActive(true);

            var tmp = ToggleButtonInstance.AddComponent<TextMeshPro>();
            tmp.rectTransform.sizeDelta = EndToggleHitSize;
            tmp.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            tmp.fontSize = 1.65f;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.richText = true;
            tmp.outlineColor = Color.black;
            tmp.outlineWidth = 0.2f;
            tmp.text = "<color=#8A2BE2><b>[Summary]</b></color>";

            var rend = tmp.GetComponent<Renderer>();
            if (rend != null) rend.sortingOrder = 5006;

            Camera? cam = Camera.main;
            if (cam != null)
            {
                ToggleButtonInstance.transform.position = AspectPosition.ComputeWorldPosition(
                    cam,
                    AspectPosition.EdgeAlignments.LeftTop,
                    new Vector3(1.15f, 0.42f, -15f)
                );
            }
            else
            {
                ToggleButtonInstance.transform.localPosition = new Vector3(-4.1f, 2.58f, -15f);
            }
        }

        private static void ToggleEndGamePanelVisibility()
        {
            IsPanelExplicitlyHidden = !IsPanelExplicitlyHidden;
            if (SummaryUIContainer != null)
                SummaryUIContainer.SetActive(!IsPanelExplicitlyHidden);
        }

        private static bool TryGetPointerDown(out Vector3 screenPosition)
        {
            screenPosition = Vector3.zero;
            try
            {
                if (Input.GetMouseButtonDown(0))
                {
                    screenPosition = Input.mousePosition;
                    return true;
                }
                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch touch = Input.GetTouch(i);
                    if (touch.phase == TouchPhase.Began)
                    {
                        screenPosition = touch.position;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void HandleEndGameTouchAndClick()
        {
            try
            {
                // 3-finger touch gesture (same as custom chat UI on Android)
                if (Input.touchCount == 3 && Input.GetTouch(2).phase == TouchPhase.Began)
                {
                    ToggleEndGamePanelVisibility();
                    return;
                }

                if (ToggleButtonInstance == null) return;
                if (!TryGetPointerDown(out Vector3 pointer)) return;

                Camera? cam = Camera.main;
                if (cam == null) return;

                Vector3 world = cam.ScreenToWorldPoint(pointer);
                Vector3 center = ToggleButtonInstance.transform.position;
                if (Mathf.Abs(world.x - center.x) <= EndToggleHitSize.x * 0.5f &&
                    Mathf.Abs(world.y - center.y) <= EndToggleHitSize.y * 0.5f)
                {
                    ToggleEndGamePanelVisibility();
                }
            }
            catch { }
        }

        // =========================================================================
        //  SHARED PANEL CREATION & TEXT BUILDER
        // =========================================================================
        private static void CreateSummaryPanelObject(Transform panelParent, EndGameManager? endGameManager)
        {
            SummaryUIContainer = new GameObject("FAC_SummaryPanel (TMP)");
            SummaryUIContainer.transform.SetParent(panelParent, false);
            SummaryUIContainer.SetActive(true);

            lastSummaryText = string.Empty;

            float topOffset = endGameManager != null ? 0.85f : 1.05f;
            float zOffset = endGameManager != null ? -15f : -10f;
            HudManager? hud = FACIl2Cpp.TryGetHud();
		Camera? camera = (hud != null && hud.UICamera != null)
    		? hud.UICamera
   		 : Camera.main;


            if (camera != null)
            {
                SummaryUIContainer.transform.position = AspectPosition.ComputeWorldPosition(
                    camera,
                    AspectPosition.EdgeAlignments.LeftTop,
                    new Vector3(0.35f, topOffset, zOffset)
                );
            }
            else
            {
                SummaryUIContainer.transform.localPosition = new Vector3(-4.8f, 2.0f, zOffset);
            }

            SummaryUIContainer.transform.localScale = Vector3.one;

            var textMesh = SummaryUIContainer.AddComponent<TextMeshPro>();
            textMesh.rectTransform.pivot = new Vector2(0f, 1f);
            textMesh.rectTransform.sizeDelta = new Vector2(8.5f, 6.0f);
            textMesh.autoSizeTextContainer = false;
            textMesh.enableAutoSizing = false;
            textMesh.alignment = TextAlignmentOptions.TopLeft;
            textMesh.enableWordWrapping = false;
            textMesh.richText = true;
            textMesh.color = Color.white;
            textMesh.fontSize = 1.65f;
            textMesh.lineSpacing = -5f;
            textMesh.outlineColor = Color.black;
            textMesh.outlineWidth = 0.2f;

            try
            {
                Renderer? textRenderer = textMesh.GetComponent<Renderer>();
                if (textRenderer != null) textRenderer.sortingOrder = 5005;
            }
            catch { }
        }

        public static void ShowSummaryInLobby()
        {
            ShowSummaryInLobbyRequested = true;
            IsPanelExplicitlyHidden = false;
            var hud = FACIl2Cpp.TryGetHud();
            if (hud != null) RenderOrUpdateSummaryPanel(hud);
        }

        public static string BuildSummaryText()
        {
            StringBuilder sb = new StringBuilder();
            if (AmongUsClient.Instance == null) return "Summary is not available outside an online session.";

            string roomCode = "UNKNOWN";
	if (GameStartManager.InstanceExists && GameStartManager.Instance.RoomCode() != null)
	{
    roomCode = GameStartManager.Instance.RoomCode();
	}
	else if (AmongUsClient.Instance != null && AmongUsClient.Instance.GameId != 0)
	{
  	  roomCode = InnerNet.GameCode.IntToGameName(AmongUsClient.Instance.GameId) ?? "UNKNOWN";
	}

            string regionName = (ServerManager.Instance != null && ServerManager.Instance.CurrentRegion != null)
                ? ServerManager.Instance.CurrentRegion.Name.ToUpper()
                : "UNKNOWN";

            sb.AppendLine("<color=#8A2BE2><b>[Game Summary]</b></color>");
            sb.AppendLine($"<size=90%>REGION: <color=#00FFFF>{regionName}</color> | CODE: <color=#FFFF00>{roomCode}</color></size>");
            sb.AppendLine("<color=#8A8A8A>---------------------------------------</color>");

            List<FACMatchStats.PlayerStat> stats = FACMatchStats.GetPanelStats();
            FACMatchStats.SortForPanel(stats);

            int totalKills = 0;
            foreach (FACMatchStats.PlayerStat stat in stats)
            {
                totalKills += stat.Kills;

                string counter = stat.ImpostorTeam
                    ? $"<color=#FF1919>Kill(s):{stat.Kills}</color>"
                    : $"<color=#00FF99>Task(s):{stat.TasksDone}/{stat.TasksTotal}</color>";
                string dead = stat.Dead ? " <color=#8A8A8A>(dead)</color>" : string.Empty;

                sb.AppendLine($"{stat.Name} - <color={FACMatchStats.RoleColor(stat)}>{FACMatchStats.RoleName(stat)}</color> {counter}{dead}");
            }

            if (stats.Count == 0) sb.AppendLine("<color=#8A8A8A>No player data yet.</color>");
            else sb.AppendLine($"<color=#8A8A8A>Total kills: {totalKills}</color>");

            return sb.ToString();
        }

        public static void DestroySummaryUI()
        {
            if (SummaryUIContainer != null) { UnityEngine.Object.Destroy(SummaryUIContainer); SummaryUIContainer = null; }
            if (ToggleButtonInstance != null) { UnityEngine.Object.Destroy(ToggleButtonInstance); ToggleButtonInstance = null; }
            lastSummaryText = string.Empty;
        }

        public static void TriggerEmergencyAutoEndVisibility(HudManager hud)
        {
            ForceShowViaEmergencyEnd = true;
            RenderOrUpdateSummaryPanel(hud);
        }

        [HarmonyPatch(typeof(HudManager), nameof(HudManager.Update))]
        [HarmonyPostfix]
        public static void HudManager_Update_Postfix(HudManager __instance)
        {
            RenderOrUpdateSummaryPanel(__instance);
        }

        [HarmonyPatch(typeof(EndGameManager), nameof(EndGameManager.SetEverythingUp))]
        [HarmonyPostfix]
        public static void EndGameManager_SetEverythingUp_Postfix(EndGameManager __instance)
        {
            activeEndGameManager = __instance;
            FACMatchStats.CaptureFinalRecap();
            DestroySummaryUI();
            ForceShowViaEmergencyEnd = true;
            IsPanelExplicitlyHidden = false;

            if (ExpertManagerPlugin.AutoEndGame && AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost
                && __instance != null && scheduledAutoEndScenes.Add(__instance.GetInstanceID()))
            {
                bool started = FACIl2Cpp.Run(__instance, AutoContinueAfterDelay(__instance));
                System.Console.WriteLine($"[FAC AUTO-END]: end screen reached, auto-return {(started ? "scheduled in " + Mathf.Clamp(ExpertManagerPlugin.AutoEndGameAfter, 0f, 600f).ToString("0") + " s" : "could NOT be scheduled (coroutine start failed)")}.");
            }
        }

        private static readonly string[] ReturnTokens = { "playagain", "play again", "return to lobby", "returntolobby", "back to lobby", "continue", "return" };
        private static readonly string[] NeverClickTokens = { "menu", "exit", "quit", "leave", "settings", "options", "chat" };

                private static IEnumerator AutoContinueAfterDelay(EndGameManager endGameManager)
        {
            float delay = Mathf.Clamp(ExpertManagerPlugin.AutoEndGameAfter, 0f, 600f);
            if (delay > 0f) yield return new WaitForSeconds(delay);

            float waited = 0f;
            bool dumped = false;
            while (waited < 40f)
            {
                if (LobbyBehaviour.Instance != null)
                {
                    ForceShowViaEmergencyEnd = false;
                    activeEndGameManager = null;
                    DestroySummaryUI();
                    yield break;
                }

                if (endGameManager == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost)
                    yield break;

                if (TryReturnToLobby(endGameManager, waited >= 10f && !dumped, out bool listed))
                {
                    // Stage 1 succeeded (Continue -> XP/Stats screen).
                    // Wait 3.0s for the XP/Stats screen to settle, then press Play Again.
                    yield return new WaitForSeconds(5.0f);

                    float stage2Waited = 0f;
                    while (stage2Waited < 10f)
                    {
                        if (LobbyBehaviour.Instance != null) break;
                        if (endGameManager == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) yield break;

                        if (TryReturnToLobby(endGameManager, false, out _))
                        {
                            System.Console.WriteLine("[FAC AUTO-END]: 2nd stage (Play Again) triggered after 3.0s XP/stats delay.");
                            break;
                        }

                        yield return new WaitForSeconds(0.5f);
                        stage2Waited += 0.5f;
                    }

                    ForceShowViaEmergencyEnd = false;
                    activeEndGameManager = null;
                    DestroySummaryUI();
                    yield break;
                }

                if (listed) dumped = true;
                yield return new WaitForSeconds(1f);
                waited += 1f;
            }

            System.Console.WriteLine("[FAC AUTO-END]: gave up after 40 s: no Play Again / Return button and no navigation call worked; the end screen was left unchanged.");
        }

        private static string ButtonLabel(PassiveButton button)
        {
            string label = string.Empty;
            try
            {
                foreach (var text in FACIl2Cpp.GetChildren<TMP_Text>(button, true))
                {
                    if (text != null && !string.IsNullOrWhiteSpace(text.text)) { label = text.text.Trim(); break; }
                }
            }
            catch { }
            return label;
        }

        private static bool ContainsAny(string haystack, string[] tokens)
        {
            foreach (string token in tokens)
            {
                if (haystack.Contains(token)) return true;
            }
            return false;
        }

        private static bool TryReturnToLobby(EndGameManager manager, bool listButtons, out bool listed)
        {
            listed = false;

            try
            {
                PassiveButton? best = null;
                int bestRank = int.MaxValue;
                var seen = new List<string>();

                foreach (PassiveButton button in FACIl2Cpp.FindAllLoaded<PassiveButton>())
                {
                    try
                    {
                        if (button == null || !button.gameObject.activeInHierarchy) continue;

                        string name = (button.name ?? string.Empty).ToLowerInvariant();
                        string label = ButtonLabel(button).ToLowerInvariant();
                        string both = name + " " + label;
                        if (listButtons) seen.Add($"'{button.name}' ('{label}')");

                        if (ContainsAny(both, NeverClickTokens)) continue;

                        for (int rank = 0; rank < ReturnTokens.Length && rank < bestRank; rank++)
                        {
                            if (!both.Contains(ReturnTokens[rank])) continue;
                            best = button;
                            bestRank = rank;
                            break;
                        }
                    }
                    catch { }
                }

                if (listButtons)
                {
                    listed = true;
                    System.Console.WriteLine("[FAC AUTO-END]: visible buttons: " + (seen.Count > 0 ? string.Join(", ", seen.Take(25)) : "none"));
                }

                if (best != null)
                {
                    best.OnClick?.Invoke();
                    System.Console.WriteLine($"[FAC AUTO-END]: clicked '{best.name}' (matched \"{ReturnTokens[bestRank]}\").");
                    return true;
                }

                object? navigation = ReadMember(manager, "Navigation", "navigation");
                if (navigation != null && InvokeParameterless(navigation, "NextGame"))
                {
                    System.Console.WriteLine("[FAC AUTO-END]: no button found, used EndGameManager.Navigation.NextGame().");
                    return true;
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC AUTO-END]: search failed: " + ex.Message);
            }

            return false;
        }

        private static object? ReadMember(object target, params string[] names)
        {
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            Type type = target.GetType();
            foreach (string name in names)
            {
                try
                {
                    object? value = type.GetProperty(name, all)?.GetValue(target, null) ?? type.GetField(name, all)?.GetValue(target);
                    if (value != null) return value;
                }
                catch { }
            }
            return null;
        }

        private static bool InvokeParameterless(object target, string methodName)
        {
            try
            {
                var method = target.GetType().GetMethod(methodName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (method == null) return false;
                method.Invoke(target, null);
                return true;
            }
            catch { return false; }
        }

       [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameEnd))]
        [HarmonyPrefix]
        public static void OnGameEndCleanup()
        {
            activeEndGameManager = null;
            DestroySummaryUI();
        }


        [HarmonyPatch(typeof(LobbyBehaviour), nameof(LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyReturned()
        {
            activeEndGameManager = null;
            DestroySummaryUI();
            ForceShowViaEmergencyEnd = false;
            IsPanelExplicitlyHidden = false;
            scheduledAutoEndScenes.Clear();
            ShowSummaryInLobbyRequested = false;
        }
        [HarmonyPatch]
internal static class FACHudSingletonGuard
{
    [HarmonyPatch(typeof(HudManager), nameof(HudManager.Start))]
    [HarmonyPrefix]
    public static bool HudManager_Start_Prefix(HudManager __instance)
    {
        if (__instance == null) return false;
        // A real HudManager prefab always has UICamera assigned; an auto-created DestroyableSingleton has null fields
        if (__instance.UICamera == null)
        {
           System.Console.WriteLine("[FAC SINGLETON TRACE] Ghost HudManager created by:\n" + Environment.StackTrace);
            UnityEngine.Object.Destroy(__instance.gameObject);
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(HudManager), nameof(HudManager.Update))]
    [HarmonyPrefix]
    public static bool HudManager_Update_Prefix(HudManager __instance)
    {
        if (__instance == null || __instance.UICamera == null)
        {
            if (__instance != null) UnityEngine.Object.Destroy(__instance.gameObject);
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Start))]
    [HarmonyPrefix]
    public static bool GameStartManager_Start_Prefix(GameStartManager __instance)
    {
        if (__instance == null) return false;
        if (__instance.StartButton == null)
        {
             System.Console.WriteLine("[FAC SINGLETON TRACE] Ghost GameStartManager created by:\n" + Environment.StackTrace);
            UnityEngine.Object.Destroy(__instance.gameObject);
            return false;
        }
        return true;
      }
    }
  }
}
