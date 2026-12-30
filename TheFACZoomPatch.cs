#nullable enable
using System;
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ZOOM PATCH
    //
    //  Rules:
    //    * zoom is available in the lobby, and while you are dead inside a match (never during meetings, never while the map / chat is in use)
    //    * mouse wheel up = zoom in (down to the normal 3.0), wheel down = zoom OUT (up to 18.0)
    //    * touch screens: two-finger pinch
    //    * leaving a zoom-capable state snaps the camera back to 3.0 and restores the UI
    //
    //  The old module only allowed zooming out while orthographicSize < 3.0, which never happens, so zoom-out could never work.
    //  This is a HudManager.Update postfix: it is also protected from the postfix-chain problem (an exception in an earlier postfix
    //  used to abort this one), because everything below is wrapped in try/catch and the earlier broken postfixes are fixed.
    // ============================================================================
    [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Update))]
    public static class TheFACZoomModule
    {
        private const float DefaultSize = 3.0f;
        private const float MaxSize = 18.0f;

        private static bool resetButtons;
        private static bool wasZooming;
        private static Camera? mainCamera;

        private static bool CanZoomNow()
        {
            var local = PlayerControl.LocalPlayer;
            if (local == null || local.Data == null) return false;

            bool inShipAsGhost = GameState.IsShip && !GameState.IsMeeting && GameState.IsCanMove && local.Data.IsDead;
            bool inLobby = GameState.IsLobby && GameState.IsCanMove;
            return inShipAsGhost || inLobby;
        }

        private static bool CanZoomOutNow()
        {
            // Zooming OUT is only fair in the lobby, free play, or as a ghost
            return GameState.IsLobby || GameState.IsFreePlay || GameState.IsDead;
        }

        private static bool ChatHasFocus()
        {
            try
            {
                var chat = HudManager.Instance != null ? HudManager.Instance.Chat : null;
                var area = chat != null && chat.freeChatField != null ? chat.freeChatField.textArea : null;
                return area != null && area.hasFocus;
            }
            catch { return false; }
        }

        private static bool MapIsOpen()
        {
            try { return MapBehaviour.Instance != null && MapBehaviour.Instance.IsOpen; }
            catch { return false; }
        }

        [HarmonyPostfix]
        public static void Postfix(global::HudManager __instance)
        {
            try
            {
                if (__instance == null) return;
                if (mainCamera == null) mainCamera = Camera.main;
                if (mainCamera == null) return;

                if (CanZoomNow() && !ChatHasFocus())
                {
                    if (mainCamera.orthographicSize > DefaultSize) resetButtons = true;

                    if (Input.touchSupported && !MapIsOpen() && Input.touchCount == 2)
                    {
                        Touch touch0 = Input.GetTouch(0);
                        Touch touch1 = Input.GetTouch(1);

                        Vector2 previous0 = touch0.position - touch0.deltaPosition;
                        Vector2 previous1 = touch1.position - touch1.deltaPosition;

                        float previousDistance = (previous0 - previous1).magnitude;
                        float currentDistance = (touch0.position - touch1.position).magnitude;
                        float difference = currentDistance - previousDistance;

                        if (difference > 0f)
                        {
                            if (mainCamera.orthographicSize > DefaultSize) SetZoomSize(zoomOut: false);
                        }
                        else if (difference < 0f && CanZoomOutNow() && mainCamera.orthographicSize < MaxSize)
                        {
                            SetZoomSize(zoomOut: true);
                        }
                    }

                    float scroll = Input.mouseScrollDelta.y;
                    if (scroll > 0f)
                    {
                        if (mainCamera.orthographicSize > DefaultSize) SetZoomSize(zoomOut: false);
                    }
                    else if (scroll < 0f && CanZoomOutNow() && mainCamera.orthographicSize < MaxSize)
                    {
                        SetZoomSize(zoomOut: true);
                    }

                    wasZooming = true;
                }
                else if (wasZooming)
                {
                    wasZooming = false;
                    SetZoomSize(zoomOut: false, reset: true);
                }
            }
            catch { }
        }

        private static void SetZoomSize(bool zoomOut, bool reset = false)
        {
            var hud = HudManager.Instance;
            if (mainCamera == null || hud == null) return;

            if (reset)
            {
                ResetCamera(hud);
            }
            else
            {
                float factor = zoomOut ? 1.5f : 1f / 1.5f;
                mainCamera.orthographicSize *= factor;
                if (hud.UICamera != null) hud.UICamera.orthographicSize *= factor;

                if (mainCamera.orthographicSize < DefaultSize || (hud.UICamera != null && hud.UICamera.orthographicSize < DefaultSize))
                {
                    ResetCamera(hud);
                }
            }

            // The fog-of-war quad only makes sense inside a match, at normal zoom, while alive
            try
            {
                if (hud.ShadowQuad != null && GameState.IsShip)
                {
                    bool alive = PlayerControl.LocalPlayer != null && PlayerControl.LocalPlayer.Data != null && !PlayerControl.LocalPlayer.Data.IsDead;
                    hud.ShadowQuad.gameObject.SetActive((reset || Mathf.Approximately(mainCamera.orthographicSize, DefaultSize)) && alive);
                }
            }
            catch { }

            if (resetButtons)
            {
                resetButtons = false;
                ReflowHud();
            }
        }

        private static void ResetCamera(global::HudManager hud)
        {
            if (mainCamera != null) mainCamera.orthographicSize = DefaultSize;
            if (hud.UICamera != null) hud.UICamera.orthographicSize = DefaultSize;
            if (hud.Chat != null) hud.Chat.transform.localScale = Vector3.one;
            if (GameState.IsMeeting && MeetingHud.Instance != null) MeetingHud.Instance.transform.localScale = Vector3.one;
        }

        // Kept in its own method: if this one game call ever changes, only the HUD re-layout is lost, not the zoom
        private static void ReflowHud()
        {
            try { ResolutionManager.SetResolution(Screen.width, Screen.height, Screen.fullScreen); }
            catch { }
        }
    }
}
