#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;
using TMPro;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC GLOBAL CHAT: NETWORK-WIDE WORD SCRUBBER (v2.0.0 - FIXED)
    // ============================================================================
    [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
    public static class TheFACChatGuard
    {
        // Runs for EVERY line that is about to be shown: lobby, meeting and live round (the old version returned at once unless the lobby was
        // loaded, so nothing was ever censored during a match). The words come from FAC_CensorWords.txt through the one shared engine
        // (FACChatAntiCheat.CensorWords): whole words only, list re-read when the file changes, no file access per message.
        // Only what THIS client displays is changed: a client-only mod cannot edit a line that other players receive.
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        public static bool Prefix(global::ChatController __instance, global::PlayerControl sourcePlayer, ref string chatText)
        {
            if (AmongUsClient.Instance == null) return true;
            if (sourcePlayer == null || string.IsNullOrEmpty(chatText)) return true;
            if (ExpertManagerPlugin.IsLocalFeedbackSend || ExpertManagerPlugin.IsAutomatedChatSend) return true; // the host's own alerts / announcements
            if (chatText.TrimStart().StartsWith("/", StringComparison.Ordinal)) return true;

            try
            {
                string original = chatText;
                string censored = FACChatAntiCheat.CensorWords(original);

                if (!string.Equals(censored, original, StringComparison.Ordinal))
                {
                    chatText = censored;
                    System.Console.WriteLine($"[GLOBAL CENSOR] Censored a line from player slot {sourcePlayer.PlayerId}.");
                    ExpertManagerPlugin.AppendRuntimeLog($"[GLOBAL CENSOR LOG] Player {sourcePlayer.PlayerId}: {original}");
                }
            }
            catch { }
            return true;
        }
    }

    // ============================================================================
    //  GLOBAL DARK THEME CHAT CONTROLLER CONFIGURATION
    // ============================================================================
    [HarmonyPatch(typeof(global::ChatBubble), nameof(global::ChatBubble.SetName))]
    public static class TheFACChatThemePatch
    {
        [HarmonyPostfix]
        public static void Postfix(global::ChatBubble __instance)
        {
            if (__instance == null || __instance.Background == null) return;

            if (ExpertManagerPlugin.DarkTheme != null && ExpertManagerPlugin.DarkTheme.Value)
            {
                var chatPanel = __instance.GetComponentInParent<global::ChatController>();
                if (chatPanel != null && chatPanel.backgroundImage != null)
{
    chatPanel.backgroundImage.color = new Color(0.05f, 0.05f, 0.05f, 0.95f);
}


                __instance.Background.color = new UnityEngine.Color(0.12f, 0.12f, 0.12f, 1f);
                

                // The message text is __instance.TextArea. The old code looked for "the first TextMeshPro in the bubble", which is the
                // NAME label, so the real message stayed black on the now-black bubble.
                try
                {
                    if (__instance.TextArea != null) __instance.TextArea.color = Color.white;
                }
                catch { }
            }
        }
    } 
     [HarmonyPatch(typeof(global::FreeChatInputField))]
public static class TheFACFreeChatInputThemePatch
{
    private static readonly Color DarkBoxColor = new Color(0.10f, 0.10f, 0.10f, 0.98f);

    internal static void ApplyDarkInputTheme(global::FreeChatInputField field)
    {
        if (field == null) return;
        if (ExpertManagerPlugin.DarkTheme == null || !ExpertManagerPlugin.DarkTheme.Value) return;

        try
        {
            var renderers = FACIl2Cpp.GetChildren<SpriteRenderer>(field, true);
            for (int i = 0; i < renderers.Count; i++)
            {
                var sr = renderers[i];
                if (sr == null) continue;

                if (sr.name.IndexOf("Send", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sr.name.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                if (sr.color != DarkBoxColor)
                    sr.color = DarkBoxColor;
            }

            if (field.textArea != null)
            {
                var areaTmps = FACIl2Cpp.GetChildren<TextMeshPro>(field.textArea, true);
                for (int i = 0; i < areaTmps.Count; i++)
                {
                    if (areaTmps[i] != null && areaTmps[i].color != Color.white)
                        areaTmps[i].color = Color.white;
                }
            }

            if (field.charCountText != null)
            {
                field.charCountText.color = new Color(0.85f, 0.85f, 0.85f, 1f);
            }
        }
        catch { }
    }

    [HarmonyPatch(nameof(global::FreeChatInputField.Awake))]
    [HarmonyPatch(nameof(global::FreeChatInputField.UpdateState))]
    [HarmonyPatch(nameof(global::FreeChatInputField.OnFieldChanged))]
    [HarmonyPostfix]
    public static void Postfix(global::FreeChatInputField __instance) => ApplyDarkInputTheme(__instance);
}

[HarmonyPatch(typeof(global::PassiveButton))]
public static class TheFACFreeChatHoverThemePatch
{
    [HarmonyPatch(nameof(global::PassiveButton.ReceiveMouseOver))]
    [HarmonyPatch(nameof(global::PassiveButton.ReceiveMouseOut))]
    [HarmonyPatch(nameof(global::PassiveButton.SetPassiveButtonHoverStateActive))]
    [HarmonyPatch(nameof(global::PassiveButton.SetPassiveButtonHoverStateInactive))]
    [HarmonyPostfix]
    public static void Postfix(global::PassiveButton __instance)
    {
        if (__instance == null) return;
        var chatField = __instance.GetComponentInParent<global::FreeChatInputField>();
        if (chatField != null)
        {
            TheFACFreeChatInputThemePatch.ApplyDarkInputTheme(chatField);
        }
    }
  }
}
