using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
    [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.FixedUpdate))]
    public static class FACLobbyRulesBlaster
    {
        private static int lastLobbyInstanceId;
        private static float lobbyStartedAt;
        private static bool inGameRulesSentThisLobby;

        private static int joinsSinceWelcome;
        private static int joinsSinceAllRules;
        private static float lastWelcomeAt = -999f;
        private static float lastAllRulesAt = -999f;

        private const float WelcomeCooldownSeconds = 15.0f;
        private const float AllRulesCooldownSeconds = 30.0f;

        internal static void OnPlayerJoinedLobby()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
            if (!AmongUsPCMod.GameState.IsLobby) return;

            float now = Time.realtimeSinceStartup;

            // 1. ShowWelcomeMessage: every 3 joins, 15s cooldown
            if (ExpertManagerPlugin.ShowWelcomeMessage != null && ExpertManagerPlugin.ShowWelcomeMessage.Value)
            {
                joinsSinceWelcome++;
                if (joinsSinceWelcome >= 3 && (now - lastWelcomeAt) >= WelcomeCooldownSeconds)
                {
                    joinsSinceWelcome = 0;
                    lastWelcomeAt = now;
                    string msg = ExpertManagerPlugin.WelcomeMessageText?.Value ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(msg))
                        ExpertManagerPlugin.SendSteamChatMessage(msg);
                }
            }

            // 2. AllTimeRulesBlasting: every 10 joins, 30s cooldown
            if (ExpertManagerPlugin.AllTimeRulesBlasting)
            {
                joinsSinceAllRules++;
                if (joinsSinceAllRules >= 10 && (now - lastAllRulesAt) >= AllRulesCooldownSeconds)
                {
                    joinsSinceAllRules = 0;
                    lastAllRulesAt = now;
                    string r1 = ExpertManagerPlugin.AllRules1Text?.Value ?? string.Empty;
                    string r2 = ExpertManagerPlugin.AllRules2Text?.Value ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(r1)) ExpertManagerPlugin.SendSteamChatMessage(r1);
                    if (!string.IsNullOrWhiteSpace(r2)) ExpertManagerPlugin.SendSteamChatMessage(r2);
                }
            }
        }

        [HarmonyPostfix]
        public static void Postfix(global::LobbyBehaviour __instance)
        {
            if (__instance == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

            int id = __instance.GetInstanceID();
            if (id != lastLobbyInstanceId)
            {
                lastLobbyInstanceId = id;
                lobbyStartedAt = Time.realtimeSinceStartup;
                inGameRulesSentThisLobby = false;
                joinsSinceWelcome = 0;
                joinsSinceAllRules = 0;
            }

            // 3. InGameRulesBlasting: trigger at 2 minutes (120s) remaining on the 10-minute (600s) lobby timer
            if (ExpertManagerPlugin.InGameRulesBlasting && !inGameRulesSentThisLobby)
            {
                if (Time.realtimeSinceStartup - lobbyStartedAt >= 480f)
                {
                    inGameRulesSentThisLobby = true;
                    string r1 = ExpertManagerPlugin.InGameRules1Text?.Value ?? string.Empty;
                    string r2 = ExpertManagerPlugin.InGameRules2Text?.Value ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(r1)) ExpertManagerPlugin.SendSteamChatMessage(r1);
                    if (!string.IsNullOrWhiteSpace(r2)) ExpertManagerPlugin.SendSteamChatMessage(r2);
                }
            }
        }
    }

    [HarmonyPatch(typeof(global::AmongUsClient), nameof(global::AmongUsClient.OnPlayerJoined))]
    public static class FACLobbyJoinCounterPatch
    {
        [HarmonyPostfix]
        public static void Postfix(InnerNet.ClientData data)
        {
            if (data == null || AmongUsClient.Instance == null || data.Id == AmongUsClient.Instance.ClientId) return;
            FACLobbyRulesBlaster.OnPlayerJoinedLobby();
        }
    }
}
