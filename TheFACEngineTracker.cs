#nullable enable
using System;
using System.Collections;
using System.Text;
using BepInEx.Unity.IL2CPP.Utils;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ENGINE TRACKER: HIGH-FPS BOOST & Thanks object
    // ============================================================================
    [HarmonyPatch]
    public static class TheFACEngineTracker
    {
        private static GameObject? trackerObj;
        private static TextMeshPro? trackerText;
        private static GameObject? chatThanksObj;
        private static string lastTrackerText = string.Empty;
        private static float fpsTimer = 0f;
        private static int fpsCounter = 0;
        private static int currentFpsOutput = 60;
        private static float lowFpsStartTime = -1f;
        private static float healthyFpsStartTime = -1f;
        private static bool localPerformanceModeActive = false;
        private static bool qualitySettingsCaptured = false;
        private static ShadowQuality originalShadows;
        private static int originalAntiAliasing;
        private static int originalVSyncCount;

        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Start))]
        [HarmonyPostfix]
        public static void HudManager_Start_Postfix(global::HudManager __instance)
        {
            if (__instance == null || __instance.transform == null) return;

            try
            {
                QualitySettings.vSyncCount = 0; 
                int monitorHz = (int)Math.Round(Screen.currentResolution.refreshRateRatio.value);
                Application.targetFrameRate = monitorHz > 60 ? monitorHz : 165;

                trackerObj = new GameObject("TheFAC_PerformanceTracker");
                trackerObj.transform.SetParent(__instance.transform, false);
                
                // cfg "InMatchStatusPosition": Bottom (default), Top or TopRight (the old place). The alignment is parsed BY NAME so a member that
                // this interop doesn't have can't break the build: an unknown name falls back to the old top-right placement.
                string where = (TheFACGameStartManager.InMatchStatusPosition != null ? TheFACGameStartManager.InMatchStatusPosition.Value : "Bottom").Trim();
                string edgeName = string.Equals(where, "Top", StringComparison.OrdinalIgnoreCase) ? "Top"
                                : string.Equals(where, "TopRight", StringComparison.OrdinalIgnoreCase) ? "RightTop" : "Bottom";
                AspectPosition.EdgeAlignments edge;
                if (!Enum.TryParse(edgeName, true, out edge))
                {
                    edgeName = "RightTop";
                    edge = AspectPosition.EdgeAlignments.RightTop;
                }
                bool topRight = edgeName == "RightTop";
                bool top = edgeName == "Top";

                var aspect = trackerObj.AddComponent<global::AspectPosition>();
                aspect.Alignment = edge;
                aspect.DistanceFromEdge = topRight ? new Vector3(0.5f, 0.9f, -5f) : top ? new Vector3(0f, 0.35f, -5f) : new Vector3(0f, 0.3f, -5f);
                // AspectPosition places itself in OnEnable, which already ran inside AddComponent: without this call the object stayed at the
                // centre of the HUD until the window was resized.
                try { aspect.GetType().GetMethod("AdjustPosition", Type.EmptyTypes)?.Invoke(aspect, null); } // by name: a renamed member can't break the build
                catch { }

                // A 3D TextMeshPro keeps a 20 x 5 default rect and lays its text out inside it. With Right alignment the text therefore ended
                // 10 units to the RIGHT of the screen edge: off screen, which is why the tracker never showed. The rect is small and its pivot is the
                // top-right corner now, so the text hangs from the AspectPosition point down and to the left.
                trackerText = trackerObj.AddComponent<TextMeshPro>();
                // one line (clock, ping, FPS, region): wide rect, no wrapping, the pivot sits on the edge the text hangs from
                trackerText.rectTransform.sizeDelta = new Vector2(10f, 0.6f);
                trackerText.rectTransform.pivot = topRight ? new Vector2(1f, 1f) : top ? new Vector2(0.5f, 1f) : new Vector2(0.5f, 0f);
                trackerText.fontSize = 2.2f;
                trackerText.alignment = topRight ? TextAlignmentOptions.TopRight : top ? TextAlignmentOptions.Top : TextAlignmentOptions.Bottom;
                trackerText.enableWordWrapping = false;
                trackerText.richText = true;
                trackerText.outlineColor = Color.black;
                trackerText.outlineWidth = 0.28f;
                lastTrackerText = "\u0001";

                // Per-frame refresh: a coroutine on the game's own HudManager (a custom MonoBehaviour can't be built here: no MonoBehaviour(IntPtr) ctor, CS1729)
                FACIl2Cpp.Run(__instance, CoTrackerLoop());
                IL2CPPMainThreadDispatcher.EnsurePump();

                if (__instance.Chat != null && __instance.Chat.gameObject != null)
                {
                    Transform? sendBtnTransform = __instance.Chat.transform.Find("SendButton") ?? 
                                                 __instance.Chat.transform.Find("Content/SendButton");

                    chatThanksObj = new GameObject("TheFAC_ChatThanksLabel");
                    chatThanksObj.transform.SetParent(__instance.Chat.transform, false);
                    chatThanksObj.transform.localPosition = new Vector3(1.95f, -1.6f, -1f);

                    var thanksTmp = chatThanksObj.GetComponent<TextMeshPro>();
                    if (thanksTmp == null) thanksTmp = chatThanksObj.AddComponent<TextMeshPro>();

                    thanksTmp.fontSize = 1.3f;
                    thanksTmp.fontStyle = FontStyles.Bold;
                    thanksTmp.alignment = TextAlignmentOptions.Center;
                    thanksTmp.outlineColor = Color.black;
                    thanksTmp.outlineWidth = 0.15f;

                    StringBuilder chatUiBuilder = new StringBuilder();
                    chatUiBuilder.Append("<color=#8A2BE2><b>Thanks for downloading and using The FAC!v1.2.0</b></color>\n");
                    chatUiBuilder.Append("by <color=#6b2fbb><i>Mastfamus</i></color>\n"); 
                    chatUiBuilder.Append("<color=#8A8A8A><size=70%>Engine Overclocked & Secured</size></color>");
                    thanksTmp.text = chatUiBuilder.ToString();

                    if (sendBtnTransform != null && sendBtnTransform.gameObject.activeInHierarchy)
                    {
                        chatThanksObj.transform.SetParent(sendBtnTransform, false);
                        chatThanksObj.transform.localPosition = new Vector3(0f, 0.75f, -1f); 
                    }
                    // FIX: Re-routed from .TextArea to the modern inner freeChatField subfield handles to solve CS1061
                    else if (__instance.Chat.freeChatField != null && __instance.Chat.freeChatField.textArea != null)
                    {
                        chatThanksObj.transform.SetParent(__instance.Chat.freeChatField.textArea.transform, false);
                        chatThanksObj.transform.localPosition = new Vector3(0f, -0.75f, -1f); 
                    }
                    chatThanksObj.SetActive(true);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[THE FAC PERFORMANCE]: the FPS / ping tracker could not be built: " + ex.Message);
            }
        }

        private static IEnumerator CoTrackerLoop()
        {
            while (true)
            {
                RefreshTrackerMetrics();
                yield return null;
            }
        }

        public static void RefreshTrackerMetrics()
        {
            if (trackerText == null || AmongUsClient.Instance == null) return;
            try
            {
                fpsCounter++;
                fpsTimer += Time.deltaTime;
                if (fpsTimer >= 1.0f)
                {
                    currentFpsOutput = fpsCounter;
                    fpsCounter = 0;
                    fpsTimer = 0f;
                    UpdateLocalPerformanceAssist();
                }

// the same status line as the lobby dashboard (clock, ping, FPS, region). In the lobby the dashboard under the Start button shows it: don't show it twice.
                string text = TheFACGameStartManager.IsDashboardVisible
                    ? string.Empty
                    : TheFACGameStartManager.BuildStatusLine(currentFpsOutput, AmongUsClient.Instance.InOnlineScene);
                if (text != lastTrackerText) // re-meshing a TMP text costs FPS: only when it changed
                {
                    lastTrackerText = text;
                    trackerText.SetText(text);
                }
            }
            catch { }
        }

        private static void UpdateLocalPerformanceAssist()
        {
            bool enabled = ExpertManagerPlugin.EnableFpsShocker != null && ExpertManagerPlugin.EnableFpsShocker.Value;
            if (!enabled)
            {
                RestoreLocalQualitySettings();
                lowFpsStartTime = -1f;
                healthyFpsStartTime = -1f;
                return;
            }

            float now = Time.unscaledTime;
            if (currentFpsOutput < 30)
            {
                healthyFpsStartTime = -1f;
                if (lowFpsStartTime < 0f) lowFpsStartTime = now;

                if (!localPerformanceModeActive && now - lowFpsStartTime >= 5f)
                {
                    if (!qualitySettingsCaptured)
                    {
                        originalShadows = QualitySettings.shadows;
                        originalAntiAliasing = QualitySettings.antiAliasing;
                        originalVSyncCount = QualitySettings.vSyncCount;
                        qualitySettingsCaptured = true;
                    }

                    QualitySettings.shadows = ShadowQuality.Disable;
                    QualitySettings.antiAliasing = 0;
                    QualitySettings.vSyncCount = 0;
                    localPerformanceModeActive = true;
                    System.Console.WriteLine("[THE FAC PERFORMANCE]: Local low-FPS assist enabled; no remote player state was changed.");
                }
            }
            else
            {
                lowFpsStartTime = -1f;
                if (!localPerformanceModeActive || currentFpsOutput < 45) return;

                if (healthyFpsStartTime < 0f) healthyFpsStartTime = now;
                if (now - healthyFpsStartTime >= 10f) RestoreLocalQualitySettings();
            }
        }

        private static void RestoreLocalQualitySettings()
        {
            if (!localPerformanceModeActive) return;

            try
            {
                if (qualitySettingsCaptured)
                {
                    QualitySettings.shadows = originalShadows;
                    QualitySettings.antiAliasing = originalAntiAliasing;
                    QualitySettings.vSyncCount = originalVSyncCount;
                }
            }
            catch { }

            localPerformanceModeActive = false;
            healthyFpsStartTime = -1f;
            System.Console.WriteLine("[THE FAC PERFORMANCE]: Restored local graphics settings after FPS recovered.");
        }
    }
}
