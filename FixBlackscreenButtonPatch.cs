#nullable enable
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
    [HarmonyPatch(typeof(OptionsMenuBehaviour), nameof(OptionsMenuBehaviour.Start))]
    public static class FACFixBlackscreenButtonPatch
    {
        private static GameObject? _cachedButton;

        [HarmonyPostfix]
        public static void Postfix(OptionsMenuBehaviour __instance)
        {
            if (__instance == null) return;

            var existing = __instance.transform.Find("FAC_FixBlackscreenButton");
            if (existing != null)
            {
                _cachedButton = existing.gameObject;
                _cachedButton.SetActive(ShipStatus.Instance != null);
                return;
            }

            var template = __instance.GetComponentInChildren<ToggleButtonBehaviour>(true);
            if (template == null) return;

            // Parent directly to __instance.transform so it is always visible regardless of active tab
            var btn = UnityEngine.Object.Instantiate(template, __instance.transform);
            btn.name = "FAC_FixBlackscreenButton";
            btn.transform.localPosition = new Vector3(-3.79f, -1.93f, -15f);
            btn.transform.localScale = Vector3.one;

            // Remove translator so Among Us doesn't overwrite "FixBlackScreen"
            var translator = btn.GetComponentInChildren<TextTranslatorTMP>(true);
            if (translator != null) UnityEngine.Object.Destroy(translator);

            if (btn.Background != null)
            {
                btn.Background.color = new Color(0.54f, 0.17f, 0.89f, 1f);
            }

            if (btn.Text != null)
            {
                btn.Text.text = "FixBlackScreen";
                btn.Text.color = Color.red;
            }

            var passiveBtn = btn.GetComponent<PassiveButton>();
            if (passiveBtn != null)
            {
                FACIl2Cpp.SetClick(passiveBtn, () =>
                {
                    PreventSandboxBlackScreenPatch.RecoverLocalHostScreen();

                    if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost && ShipStatus.Instance != null)
                    {
                        FACHostActions.Fix(null);
                    }

                    __instance.Close();
                });
            }

            _cachedButton = btn.gameObject;
            _cachedButton.SetActive(ShipStatus.Instance != null);
        }

        internal static void SyncVisibility()
        {
            if (_cachedButton != null)
            {
                bool shouldShow = ShipStatus.Instance != null;
                if (_cachedButton.activeSelf != shouldShow)
                    _cachedButton.SetActive(shouldShow);
            }
        }
    }

    [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Update))]
    public static class FACFixBlackscreenButtonSyncPatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            FACFixBlackscreenButtonPatch.SyncVisibility();
        }
    }
}
