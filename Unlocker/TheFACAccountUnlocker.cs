#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using AmongUs.Data.Player;
using AmongUs.GameOptions;
using BepInEx.Configuration;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ACCOUNT / CHAT / COSMETICS UNLOCKER  (the AUnlocker mod merged into the FAC, v1.0.0)
    //
    //  Config (BepInEx/config/com.Mastfamus.The-Final-Anti-Cheat.cfg) categories:
    //      Account    RemoveGuestStatus, RemoveMinorStatus, NoDisconnectPenalty
    //      Chat       ChatKeyboardShortcuts, AllowSymbols, HigherCharacterLimit, LowerChatCooldown, ChatHistoryLimit
    //      Cosmetics  UnlockAll, DontShowCosmeticsInGame
    //      Other      ButtonSize, ReloadConfigKeybind, DisableTelemetry, AprilFoolsMode, MoreLobbyInfo,
    //                 AlwaysShowLobbyTimer, ShowTaskPanelInMeetings
    //      UNSAFE     NoCharacterLimit, NoChatCooldown, NoOptionsLimits   (other anti-cheats WILL kick you for these)
    //  The old AUnlocker "FPS" key is not duplicated: the FAC already has Client Options -> UnlockFPS / ShowFPS.
    //
    //  SAFETY: every patch here is applied on its own, by name, inside a try/catch (ApplyPatches). A target that does not exist in this
    //  game version is skipped with one console line; it can never break the FAC's own PatchAll or the other unlocker features.
    //  All of it is client-side only: no RPC is created by this file. (RpcSyncSettings is only ever SKIPPED, in UNSAFE NoOptionsLimits.)
    // ============================================================================
    internal static class FACUnlocker
    {
        // ------------------------------------------------------------------ config entries
        // Account
        internal static ConfigEntry<bool>? UnlockGuest;
        internal static ConfigEntry<bool>? UnlockMinor;
        internal static ConfigEntry<bool>? RemovePenalty;
        // Chat
        internal static ConfigEntry<bool>? ChatKeyboardShortcuts;
        internal static ConfigEntry<bool>? AllowSymbols;
        internal static ConfigEntry<bool>? HigherCharacterLimit;
        internal static ConfigEntry<bool>? LowerChatCooldown;
        internal static ConfigEntry<int>? ChatHistoryLimit;
        // Cosmetics
        internal static ConfigEntry<bool>? UnlockCosmetics;
        internal static ConfigEntry<bool>? DontShowCosmeticsInGame;
        // Other
        internal static ConfigEntry<float>? ButtonSize;
        internal static ConfigEntry<KeyCode>? ReloadConfigKeybind;
        internal static ConfigEntry<bool>? DisableTelemetry;
        internal static ConfigEntry<string>? AprilFoolsMode;
        internal static ConfigEntry<bool>? MoreLobbyInfo;
        internal static ConfigEntry<bool>? AlwaysShowLobbyTimer;
        internal static ConfigEntry<bool>? ShowTaskPanelInMeetings;
        internal static ConfigEntry<bool>? LobbyListScroller;
        internal static ConfigEntry<bool>? LobbyListTopMask;
        // UNSAFE
        internal static ConfigEntry<bool>? NoCharacterLimit;
        internal static ConfigEntry<bool>? NoChatCooldown;
        internal static ConfigEntry<bool>? NoOptionsLimits;

        private static bool On(ConfigEntry<bool>? entry) => entry != null && entry.Value;
        private static bool IsAndroid => Application.platform == RuntimePlatform.Android;

        internal static void InitConfig(ConfigFile config)
        {
            // ---- Account
            UnlockGuest = config.Bind("Account", "RemoveGuestStatus", true, "Remove guest restrictions (no custom name, no free chat, no friend list).");
            UnlockMinor = config.Bind("Account", "RemoveMinorStatus", true, "Remove minor status and restrictions (no online play).");
            RemovePenalty = config.Bind("Account", "NoDisconnectPenalty", true, "Remove the penalty after disconnecting from too many lobbies.");

            // ---- Chat
            ChatKeyboardShortcuts = config.Bind("Chat", "ChatKeyboardShortcuts", true, "Use Ctrl+C, Ctrl+V and Ctrl+X to copy, paste and cut chat messages.");
            AllowSymbols = config.Bind("Chat", "AllowSymbols", true, "Be able to send symbols, URLs and email addresses.");
            HigherCharacterLimit = config.Bind("Chat", "HigherCharacterLimit", true, "Increase the character limit from 100 to 120.");
            LowerChatCooldown = config.Bind("Chat", "LowerChatCooldown", true, "Reduce the chat cooldown from 3 s to 2.1 s.");
            ChatHistoryLimit = config.Bind("Chat", "ChatHistoryLimit", 20, "The maximum amount of chat messages to keep in the chat history.Lower it if your device is strugglig.");

            // ---- Cosmetics
            UnlockCosmetics = config.Bind("Cosmetics", "UnlockAll", true, "Unlock all cosmetics (PC only).");
            DontShowCosmeticsInGame = config.Bind("Cosmetics", "DontShowCosmeticsInGame", false, "Don't show any cosmetics in-game (only client-side).");

            // ---- Other
            ButtonSize = config.Bind("Other", "ButtonSize", 1f, "Resize the in-game buttons (Use, Kill, Report, ...). Set to 1.0 to disable scaling.");
            ReloadConfigKeybind = config.Bind("Other", "ReloadConfigKeybind", KeyCode.F7, "The keyboard key used to reload the configuration file (AUnlocker used F6, which the FAC keeps for the meeting override).");
            DisableTelemetry = config.Bind("Other", "DisableTelemetry", true, "Prevent the game from collecting analytics and sending them to Innersloth (PC only, needs a restart).");
            AprilFoolsMode = config.Bind("Other", "AprilFoolsMode", "Disabled", "Enable April Fools mode (only client-side). Options: Disabled, Horse, Seeker, Long, LongHorse, Classic");
            MoreLobbyInfo = config.Bind("Other", "MoreLobbyInfo", true, "Show more information when finding a game: host name, lobby code, host platform and lobby age, plus the exact number of lobbies online.");
            AlwaysShowLobbyTimer = config.Bind("Other", "AlwaysShowLobbyTimer", true, "Always display the vanilla lobby timer in the bottom left corner (works only as host on official servers). AUnlocker had this off by default; the FAC advertises a lobby timer, so it is on.");
            ShowTaskPanelInMeetings = config.Bind("Other", "ShowTaskPanelInMeetings", true, "Show the task panel (the list of your tasks) during meetings.");
            LobbyListScroller = config.Bind("Other", "LobbyListScroller", true, "Make the find-a-game list scrollable and add 10 more lobby slots (needs MoreLobbyInfo). Turn it off to get the vanilla list back.");
            LobbyListTopMask = config.Bind("Other", "LobbyListTopMask", false, "Experimental: hide lobby rows that scroll above the list behind a black strip. Off = rows may overlap the title while scrolling. If the join buttons disappear with this on, leave it off.");

            // ---- UNSAFE
            NoCharacterLimit = config.Bind("UNSAFE", "NoCharacterLimit", false, "UNSAFE: other anti-cheats WILL kick you for this. No character limit in chat.");
            NoChatCooldown = config.Bind("UNSAFE", "NoChatCooldown", false, "UNSAFE: other anti-cheats WILL kick you for this. No 3 s cooldown between chat messages.");
            NoOptionsLimits = config.Bind("UNSAFE", "NoOptionsLimits", false, "UNSAFE: other anti-cheats WILL kick you for this. No limits on game host options (e.g. the number of impostors).");

            ApplyTelemetrySwitches();
        }

        // Analytics modules may not be referenced by this project, so the switches are set by name at runtime
        private static void ApplyTelemetrySwitches()
        {
            try
            {
                if (IsAndroid || !On(DisableTelemetry)) return;

                FACIl2Cpp.TrySetStatic("UnityEngine.Analytics.Analytics", "deviceStatsEnabled", false);
                FACIl2Cpp.TrySetStatic("UnityEngine.Analytics.Analytics", "enabled", false);
                FACIl2Cpp.TrySetStatic("UnityEngine.Analytics.Analytics", "initializeOnStartup", false);
                FACIl2Cpp.TrySetStatic("UnityEngine.Analytics.Analytics", "limitUserTracking", true);
                FACIl2Cpp.TrySetStatic("UnityEngine.CrashReportHandler.CrashReportHandler", "enableCaptureExceptions", false);
                FACIl2Cpp.TrySetStatic("UnityEngine.Analytics.PerformanceReporting", "enabled", false);
                System.Console.WriteLine("[FAC Unlocker]: Telemetry switches applied.");
            }
            catch { }
        }

        /// <summary>Called every frame by FACPluginTick: the "reload the config" key.</summary>
        internal static void Tick()
        {
            if (ReloadConfigKeybind == null || ExpertManagerPlugin.Instance == null) return;

            if (Input.GetKeyDown(ReloadConfigKeybind.Value))
            {
                ExpertManagerPlugin.Instance.Config.Reload();
                System.Console.WriteLine("[FAC Unlocker]: Configuration reloaded.");
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#00FF00>[THE FAC]: Config reloaded from disk.</color>");
            }
        }

        // ------------------------------------------------------------------ patch registration
        private static Type? T(string name) => AccessTools.TypeByName(name);

        private static MethodBase? Method(string typeName, string methodName, Type[]? parameters = null)
        {
            try
            {
                Type? type = T(typeName);
                return type == null ? null : AccessTools.Method(type, methodName, parameters);
            }
            catch { return null; }
        }

        private static MethodBase? Getter(string typeName, string propertyName)
        {
            try
            {
                Type? type = T(typeName);
                return type == null ? null : AccessTools.PropertyGetter(type, propertyName);
            }
            catch { return null; }
        }

        private static MethodBase? Setter(string typeName, string propertyName)
        {
            try
            {
                Type? type = T(typeName);
                return type == null ? null : AccessTools.PropertySetter(type, propertyName);
            }
            catch { return null; }
        }

        private static void Apply(Harmony harmony, string label, MethodBase? original, string? prefix, string? postfix)
        {
            if (original == null)
            {
                System.Console.WriteLine($"[FAC Unlocker]: '{label}' skipped (target not found in this game version).");
                return;
            }

            try
            {
                HarmonyMethod? pre = prefix == null ? null : new HarmonyMethod(typeof(FACUnlocker).GetMethod(prefix, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
                HarmonyMethod? post = postfix == null ? null : new HarmonyMethod(typeof(FACUnlocker).GetMethod(postfix, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
                harmony.Patch(original, pre, post);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Unlocker]: '{label}' could not be patched: {ex.Message}");
            }
        }

        internal static void ApplyPatches(Harmony harmony)
        {
            if (harmony == null) return;

            // ---- Account
            Apply(harmony, "EOS free chat", Method("EOSManager", "IsFreechatAllowed"), null, nameof(EOS_IsFreechatAllowed_Post));
            Apply(harmony, "EOS friends list", Method("EOSManager", "IsFriendsListAllowed"), null, nameof(EOS_IsFriendsListAllowed_Post));
            Apply(harmony, "custom name", Method("AmongUs.Data.Player.FullAccount", "CanSetCustomName"), nameof(FullAccount_CanSetCustomName_Pre), null);
            Apply(harmony, "minor status", Method("EOSManager", "IsMinorOrWaiting"), null, nameof(EOS_IsMinorOrWaiting_Post));
            Apply(harmony, "allowed online", Method("EOSManager", "IsAllowedOnline"), nameof(EOS_IsAllowedOnline_Pre), null);
            Apply(harmony, "can play online", Method("AccountManager", "CanPlayOnline"), null, nameof(AccountManager_CanPlayOnline_Post));
            Apply(harmony, "join game login status", Method("InnerNet.InnerNetClient", "JoinGame"), nameof(InnerNetClient_JoinGame_Pre), null);
            Apply(harmony, "disconnect penalty", Setter("AmongUs.Data.Player.PlayerBanData", "BanPoints"), nameof(PlayerBanData_BanPoints_Pre), null);

            // ---- Chat
            Apply(harmony, "chat update", Method("ChatController", "Update"), null, nameof(ChatController_Update_Post));
            Apply(harmony, "chat char count", Method("FreeChatInputField", "UpdateCharCount"), null, nameof(FreeChatInputField_UpdateCharCount_Post));
            Apply(harmony, "free chat send", Method("ChatController", "SendFreeChat"), nameof(ChatController_SendFreeChat_Pre), null);
            Apply(harmony, "chat history", Method("ChatController", "SendChat"), nameof(ChatController_SendChat_Pre), null);
            Apply(harmony, "textbox start", Method("TextBoxTMP", "Start"), null, nameof(TextBoxTMP_Start_Post));
            Apply(harmony, "chat awake", Method("ChatController", "Awake"), null, nameof(ChatController_Awake_Post));
            Apply(harmony, "textbox shortcuts", Method("TextBoxTMP", "Update"), null, nameof(TextBoxTMP_Update_Post));

            // ---- Cosmetics (the purchase / hat manager patches are PC only, as in AUnlocker)
            if (!IsAndroid)
            {
                Apply(harmony, "unlock cosmetics", Method("HatManager", "Initialize"), null, nameof(HatManager_Initialize_Post));
                Apply(harmony, "purchase check", Method("PlayerPurchasesData", "GetPurchase"), nameof(PlayerPurchasesData_GetPurchase_Pre), null);
            }
            Apply(harmony, "hide cosmetics", Method("PlayerControl", "FixedUpdate"), null, nameof(PlayerControl_FixedUpdate_Post));

            // ---- Options (UNSAFE)
            Apply(harmony, "number option +", Method("NumberOption", "Increase"), nameof(NumberOption_Increase_Pre), null);
            Apply(harmony, "number option -", Method("NumberOption", "Decrease"), nameof(NumberOption_Decrease_Pre), null);
            Apply(harmony, "number option range", Method("NumberOption", "Initialize"), null, nameof(NumberOption_Initialize_Post));
            Apply(harmony, "skip sync settings", Method("PlayerControl", "RpcSyncSettings"), nameof(PlayerControl_RpcSyncSettings_Pre), null);
            Apply(harmony, "impostor count clamp", Method("AmongUs.GameOptions.IGameOptionsExtensions", "GetAdjustedNumImpostors"), nameof(GetAdjustedNumImpostors_Pre), null);

            // ---- Other
            Apply(harmony, "body type", Getter("PlayerControl", "BodyType"), nameof(PlayerControl_BodyType_Pre), null);
            Apply(harmony, "set body type", Method("PlayerPhysics", "SetBodyType"), nameof(PlayerPhysics_SetBodyType_Pre), null);
            Apply(harmony, "long body awake", Method("LongBoiPlayerBody", "Awake"), nameof(LongBoi_Awake_Pre), null);
            Apply(harmony, "long body start", Method("LongBoiPlayerBody", "Start"), nameof(LongBoi_Start_Pre), null);
            Apply(harmony, "more lobby info", Method("GameContainer", "SetupGameInfo"), null, nameof(GameContainer_SetupGameInfo_Post));
            Apply(harmony, "lobby count", Method("FindAGameManager", "HandleList"), null, nameof(FindAGameManager_HandleList_Post));
            Apply(harmony, "lobby scroller", Method("FindAGameManager", "Start"), nameof(FindAGameManager_Start_Pre), null);
            Apply(harmony, "lobby refresh reset", Method("FindAGameManager", "RefreshList"), null, nameof(FindAGameManager_RefreshList_Post));
            Apply(harmony, "lobby room settings", Method("FindGameMoreInfoPopup", "SetupInfo"), null, nameof(FindGameMoreInfoPopup_SetupInfo_Post));
            Apply(harmony, "lobby cleanup", Method("FindAGameManager", "OnDestroy"), nameof(FindAGameManager_OnDestroy_Pre), null);

            


            Type? playerControl = T("PlayerControl");
            Type? roleBehaviour = T("RoleBehaviour");
            Type? hud = T("HudManager");
            MethodBase? setHudActive = null;
            try
            {
                if (hud != null && playerControl != null && roleBehaviour != null)
                    setHudActive = AccessTools.Method(hud, "SetHudActive", new[] { playerControl, roleBehaviour, typeof(bool) });
            }
            catch { setHudActive = null; }
            Apply(harmony, "task panel in meetings", setHudActive, null, nameof(HudManager_SetHudActive_Post));
            Apply(harmony, "task panel on meeting open", Method("HudManager", "OpenMeetingRoom"), null, nameof(HudManager_OpenMeetingRoom_Post));
            Apply(harmony, "button size", Method("HudManager", "Start"), null, nameof(HudManager_Start_Post));

            System.Console.WriteLine("[FAC Unlocker]: Account / Chat / Cosmetics / Other / UNSAFE patches registered.");
        }

        // ============================================================================ ACCOUNT
        public static void EOS_IsFreechatAllowed_Post(ref bool __result)
        {
            if (On(UnlockGuest)) __result = true;
        }

        public static void EOS_IsFriendsListAllowed_Post(ref bool __result)
        {
            if (On(UnlockGuest)) __result = true;
        }

        public static void FullAccount_CanSetCustomName_Pre(ref bool canSetName)
        {
            if (On(UnlockGuest)) canSetName = true;
        }

        public static void EOS_IsMinorOrWaiting_Post(ref bool __result)
        {
            if (On(UnlockMinor)) __result = false;
        }

        public static void EOS_IsAllowedOnline_Pre(ref bool canOnline)
        {
            if (On(UnlockMinor)) canOnline = true;
        }

        public static void AccountManager_CanPlayOnline_Post(ref bool __result)
        {
            if (On(UnlockMinor)) __result = true;
        }

        public static void InnerNetClient_JoinGame_Pre()
        {
            if (On(UnlockMinor)) AmongUs.Data.DataManager.Player.Account.LoginStatus = EOSManager.AccountLoginStatus.LoggedIn;
        }

        public static bool PlayerBanData_BanPoints_Pre(ref float value)
        {
            if (!On(RemovePenalty)) return true;
            if (AmongUsClient.Instance == null || AmongUsClient.Instance.NetworkMode != NetworkModes.OnlineGame) return true;

            value = 0f;
            return false;
        }

        // ============================================================================ CHAT
        private static readonly List<string> chatHistory = new List<string>();
        private static int historySelection = -1;
        private static string inProgressMessage = "";
        private static bool navigatingHistory;

        public static void ChatController_Update_Post(ChatController __instance)
        {
            if (__instance == null || __instance.freeChatField == null || __instance.freeChatField.textArea == null) return;

            // [UNSAFE] no chat cooldown
            if (On(NoChatCooldown))
            {
                __instance.timeSinceLastMessage = 3f;
            }
            else if (On(LowerChatCooldown))
            {
                if (__instance.timeSinceLastMessage < 0.9f) __instance.timeSinceLastMessage = 0.9f; // 3 s -> 2.1 s
            }

            // [UNSAFE] no character limit / 120 characters
            if (On(NoCharacterLimit))
            {
                __instance.freeChatField.textArea.characterLimit = int.MaxValue;
            }
            else if (On(HigherCharacterLimit))
            {
                __instance.freeChatField.textArea.characterLimit = 120; // above 120 other anti-cheats kick you
            }

            if (On(AllowSymbols))
            {
                __instance.freeChatField.textArea.AllowSymbols = true;
                __instance.freeChatField.textArea.AllowEmail = true;
                __instance.freeChatField.textArea.allowAllCharacters = true;
            }

            // Up / Down arrows walk through the messages you sent (only while the chat box is focused: the arrow keys also move your crewmate)
            bool typing = __instance.freeChatField.textArea.hasFocus;
            if (typing && Input.GetKeyDown(KeyCode.UpArrow) && chatHistory.Count > 0)
            {
                if (!navigatingHistory)
                {
                    inProgressMessage = __instance.freeChatField.textArea.text;
                    navigatingHistory = true;
                }

                if (historySelection == 0)
                {
                    SoundManager.Instance.PlaySound(__instance.warningSound, false);
                }
                else
                {
                    historySelection = Mathf.Clamp(--historySelection, 0, chatHistory.Count - 1);
                    __instance.freeChatField.textArea.SetText(chatHistory[historySelection]);
                }
            }

            if (typing && Input.GetKeyDown(KeyCode.DownArrow) && chatHistory.Count > 0)
            {
                historySelection++;
                if (historySelection < chatHistory.Count)
                {
                    __instance.freeChatField.textArea.SetText(chatHistory[historySelection]);
                }
                else
                {
                    __instance.freeChatField.textArea.SetText(inProgressMessage);
                    navigatingHistory = false;
                }
            }
        }

        public static void FreeChatInputField_UpdateCharCount_Post(FreeChatInputField __instance)
        {
            if (__instance == null || __instance.textArea == null) return;

            if (On(NoCharacterLimit))
            {
                int length = __instance.textArea.text.Length;
                __instance.charCountText.SetText($"{length}/{__instance.textArea.characterLimit}");
                __instance.charCountText.color = length < 1610612735 ? Color.black : (length < 2147483647 ? new Color(1f, 1f, 0f, 1f) : Color.red);
            }
            else if (On(HigherCharacterLimit))
            {
                int length = __instance.textArea.text.Length;
                __instance.charCountText.SetText($"{length}/{__instance.textArea.characterLimit}");
                __instance.charCountText.color = length < 90 ? Color.black : (length < 120 ? new Color(1f, 1f, 0f, 1f) : Color.red);
            }
        }

        // Remove the URL filtering when sending a chat message
        public static bool ChatController_SendFreeChat_Pre(ChatController __instance)
        {
            if (!On(AllowSymbols)) return true;

            string text = __instance.freeChatField.Text;

            // Innersloth's servers reject rich-text tags ("Server > Client DC because Hacking"): what leaves this client is plain text.
            // (AllowSymbols lets "<" and ">" into the box, so a typed <b> would otherwise reach the server.)
            text = ExpertManagerPlugin.ToWireText(text);
            if (string.IsNullOrWhiteSpace(text)) return false;

            PlayerControl.LocalPlayer.RpcSendChat(text); // the vanilla chat RPC, exactly what the game itself would send
            return false;
        }

        public static void ChatController_SendChat_Pre(ChatController __instance)
        {
            try
            {
                if (ExpertManagerPlugin.IsAutomatedChatSend) return; // the FAC's own announcements don't belong in your history

                string text = __instance.freeChatField.textArea.text;
                if (string.IsNullOrWhiteSpace(text)) return;

                if (chatHistory.LastOrDefault() != text) chatHistory.Add(text);
                historySelection = chatHistory.Count;
                navigatingHistory = false;
            }
            catch { }
        }

        public static void TextBoxTMP_Start_Post(TextBoxTMP __instance)
        {
            if (!On(AllowSymbols) || __instance == null) return;

            __instance.allowAllCharacters = true;
            __instance.AllowEmail = true;
            __instance.AllowSymbols = true;
        }

        public static void ChatController_Awake_Post(ChatController __instance)
        {
            try
            {
                if (ChatHistoryLimit == null || __instance == null) return;
                __instance.chatBubblePool.poolSize = ChatHistoryLimit.Value;
                __instance.chatBubblePool.ReclaimOldest(); // re-initialises the pool with the new size
            }
            catch { }
        }

        public static void TextBoxTMP_Update_Post(TextBoxTMP __instance)
        {
            if (!On(ChatKeyboardShortcuts) || __instance == null || !__instance.hasFocus) return;
            if (!Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl)) return;

            if (Input.GetKeyDown(KeyCode.C))
            {
                GUIUtility.systemCopyBuffer = __instance.text;
            }
            if (Input.GetKeyDown(KeyCode.V))
            {
                __instance.SetText(__instance.text + GUIUtility.systemCopyBuffer);
            }
            if (Input.GetKeyDown(KeyCode.X))
            {
                GUIUtility.systemCopyBuffer = __instance.text;
                __instance.SetText("");
            }
        }

        // ============================================================================ COSMETICS
        public static void HatManager_Initialize_Post(HatManager __instance)
        {
            if (!On(UnlockCosmetics) || __instance == null) return;

            foreach (var bundle in __instance.allBundles) { bundle.Free = true; }
            foreach (var featuredBundle in __instance.allFeaturedBundles) { featuredBundle.Free = true; }
            foreach (var featuredCube in __instance.allFeaturedCubes) { featuredCube.Free = true; }
            foreach (var featuredItem in __instance.allFeaturedItems) { featuredItem.Free = true; }
            foreach (var hat in __instance.allHats) { hat.Free = true; }
            foreach (var nameplate in __instance.allNamePlates) { nameplate.Free = true; }
            foreach (var pet in __instance.allPets) { pet.Free = true; }
            foreach (var skin in __instance.allSkins) { skin.Free = true; }
            foreach (var starBundle in __instance.allStarBundles) { starBundle.price = 0; }
            foreach (var visor in __instance.allVisors) { visor.Free = true; }
        }

        public static bool PlayerPurchasesData_GetPurchase_Pre(ref bool __result)
        {
            if (!On(UnlockCosmetics)) return true;
            __result = true;
            return false;
        }

        public static void PlayerControl_FixedUpdate_Post(PlayerControl __instance)
        {
            if (!On(DontShowCosmeticsInGame) || __instance == null) return;

            __instance.SetHat("", 0);
            __instance.SetSkin("", 0);
            __instance.SetVisor("", 0);
            __instance.SetNamePlate("");
            __instance.SetPet("", 0);
        }

        // ============================================================================ OPTIONS (UNSAFE)
        private static bool OptionIsProtected(NumberOption option)
        {
            return GameOptionsManager.Instance.CurrentGameOptions.GameMode != GameModes.HideNSeek &&
                   option.Title is StringNames.GameNumImpostors or StringNames.GamePlayerSpeed;
        }

        public static bool NumberOption_Increase_Pre(NumberOption __instance)
        {
            if (!On(NoOptionsLimits)) return true;
            if (OptionIsProtected(__instance)) return true;

            __instance.Value += __instance.Increment;
            __instance.UpdateValue();
            __instance.OnValueChanged.Invoke(__instance);
            __instance.AdjustButtonsActiveState();
            return false;
        }

        public static bool NumberOption_Decrease_Pre(NumberOption __instance)
        {
            if (!On(NoOptionsLimits)) return true;
            if (OptionIsProtected(__instance)) return true;

            __instance.Value -= __instance.Increment;
            __instance.UpdateValue();
            __instance.OnValueChanged.Invoke(__instance);
            __instance.AdjustButtonsActiveState();
            return false;
        }

        public static void NumberOption_Initialize_Post(NumberOption __instance)
        {
            if (!On(NoOptionsLimits)) return;
            if (OptionIsProtected(__instance)) return;

            __instance.ValidRange = new FloatRange(-999f, 999f);
        }

        // Out-of-range settings would get you kicked by the server-side check, so the sync RPC is skipped (never sent) while this is on
        public static bool PlayerControl_RpcSyncSettings_Pre()
        {
            return !On(NoOptionsLimits);
        }

        public static bool GetAdjustedNumImpostors_Pre(ref int __result)
        {
            if (!On(NoOptionsLimits)) return true;
            __result = GameOptionsManager.Instance.CurrentGameOptions.NumImpostors;
            return false;
        }
 // ============================================================================ OTHER
        private static string AprilMode => AprilFoolsMode != null ? AprilFoolsMode.Value : "Disabled";

        public static bool PlayerControl_BodyType_Pre(ref PlayerBodyTypes __result)
        {
            switch (AprilMode)
            {
                case "Horse": __result = PlayerBodyTypes.Horse; return false;
                case "Seeker": __result = PlayerBodyTypes.Seeker; return false;
                case "Long": __result = PlayerBodyTypes.Long; return false;
                case "LongHorse": __result = PlayerBodyTypes.LongSeeker; return false;
                case "Classic": __result = PlayerBodyTypes.Classic; return false;
                default: return true;
            }
        }

        public static void PlayerPhysics_SetBodyType_Pre(ref PlayerBodyTypes bodyType)
        {
            switch (AprilMode)
            {
                case "Horse": bodyType = PlayerBodyTypes.Horse; break;
                case "Seeker": bodyType = PlayerBodyTypes.Seeker; break;
                case "Long": bodyType = PlayerBodyTypes.Long; break;
                case "LongHorse": bodyType = PlayerBodyTypes.LongSeeker; break;
                case "Classic": bodyType = PlayerBodyTypes.Classic; break;
            }
        }

        // The two "long body" prefixes replace the game's own Awake/Start (they skip the ShouldLongAround() check), so they are only
        // active for the two long modes. AUnlocker ran them for every player in every mode.
        private static bool LongBodyModeActive => AprilMode == "Long" || AprilMode == "LongHorse";

        public static bool LongBoi_Awake_Pre(LongBoiPlayerBody __instance)
        {
            if (!LongBodyModeActive) return true;

            __instance.cosmeticLayer.OnSetBodyAsGhost += (Action)__instance.SetPoolableGhost;
            __instance.cosmeticLayer.OnColorChange += (Action<int>)__instance.SetHeightFromColor;
            __instance.cosmeticLayer.OnCosmeticSet += (Action<string, int, CosmeticsLayer.CosmeticKind>)__instance.OnCosmeticSet;
            return false;
        }

        public static bool LongBoi_Start_Pre(LongBoiPlayerBody __instance)
        {
            if (!LongBodyModeActive) return true;

            __instance.ShouldLongAround = true;
            if (__instance.hideCosmeticsQC) __instance.cosmeticLayer.SetHatVisorVisible(false);
            __instance.SetupNeckGrowth();
            if (__instance.isExiledPlayer)
            {
                var ship = ShipStatus.Instance;
                if (!ship || ship.Type != ShipStatus.MapType.Fungle)
                {
                    __instance.cosmeticLayer.AdjustCosmeticRotations(-17.75f);
                }
            }
            if (!__instance.isPoolablePlayer) __instance.cosmeticLayer.ValidateCosmetics();
            return false;
        }
// Show host name, lobby code, host platform and lobby age when finding a game
        public static void GameContainer_SetupGameInfo_Post(GameContainer __instance)
        {
            if (!On(MoreLobbyInfo) || __instance == null) return;

            var trueHostName = __instance.gameListing.TrueHostName;
            const string separator = "<#0000>000000000000000</color>"; // keeps the crewmate icon aligned

            var age = __instance.gameListing.Age;
            var lobbyTime = $"Age: {age / 60}:{(age % 60 < 10 ? "0" : "")}{age % 60}";

            var platformId = __instance.gameListing.Platform switch
            {
                Platforms.StandaloneEpicPC => "Epic",
                Platforms.StandaloneSteamPC => "Steam",
                Platforms.StandaloneMac => "Mac",
                Platforms.StandaloneWin10 => "Microsoft Store",
                Platforms.StandaloneItch => "Itch.io",
                Platforms.IPhone => "iPhone / iPad",
                Platforms.Android => "Android",
                Platforms.Switch => "Nintendo Switch",
                Platforms.Xbox => "Xbox",
                Platforms.Playstation => "PlayStation",
                (Platforms)112 => "Starlight",
                _ => "Unknown"
            };

            __instance.capacity.text = $"<size=40%>{separator}\n{trueHostName}\n{__instance.capacity.text}\n" +
                                       $"<#fb0>{GameCode.IntToGameName(__instance.gameListing.GameId)}</color>\n" +
                                       $"<#b0f>{platformId}</color>\n{lobbyTime}\n{separator}</size>";
        }

                
               public static void FindGameMoreInfoPopup_SetupInfo_Post(FindGameMoreInfoPopup __instance)
        {
            if (!On(MoreLobbyInfo) || __instance == null) return;

            _activeMoreInfoPopup = __instance;

            try
            {
                if (_roomSettingsBox == null || _roomSettingsBox.gameObject == null)
                {
                    if (AccountManager.Instance == null || AccountManager.Instance.genericInfoDisplayBox == null)
                        return;

                    _roomSettingsBox = UnityEngine.Object.Instantiate(AccountManager.Instance.genericInfoDisplayBox, __instance.transform);
                    _roomSettingsBox.enabled = false;
                    _roomSettingsBox.name = "FAC_SettingsInfo";

                    // Strip all buttons/selectables BEFORE SetActive(true) so ControllerManager never tracks this decorative box.
                    // NOTE: the generic Component.GetComponentsInChildren<T>(bool) is NOT callable here: the reference DLLs expose it as T[], but the
                    // game's Il2CppInterop assembly returns Il2CppArrayBase<T>, so it throws MissingMethodException at runtime. The FAC's own
                    // Il2Cpp helper (also used by ResizeUI) is the safe way to walk the children.
                    foreach (var btn in FACIl2Cpp.GetChildren<PassiveButton>(_roomSettingsBox, true))
                    {
                        // never destroy the box itself if a PassiveButton ever sits on its root object
                        if (btn == null || btn.gameObject == null || btn.gameObject == _roomSettingsBox.gameObject) continue;
                        UnityEngine.Object.Destroy(btn.gameObject);
                    }

                    Transform fill = _roomSettingsBox.transform.Find("Fill");
                    if (fill != null)
                        UnityEngine.Object.Destroy(fill.gameObject);

                    TransitionOpen transition = _roomSettingsBox.GetComponent<TransitionOpen>();
                    if (transition != null)
                        UnityEngine.Object.Destroy(transition);

                    if (_roomSettingsBox.bodyText != null)
                    {
                        _roomSettingsBox.bodyText.fontSizeMin = 1.35f;
                        _roomSettingsBox.bodyText.transform.localPosition = new Vector3(0f, 0.923f, 0f);
                    }

                    if (_roomSettingsBox.background != null)
                        _roomSettingsBox.background.transform.localScale = new Vector3(0.4f, 1f, 1f);

                    _roomSettingsBox.transform.localScale = new Vector3(0.8f, 0.8f, 1f);

                    var pos = _roomSettingsBox.gameObject.AddComponent<AspectPosition>();
                    pos.Alignment = AspectPosition.EdgeAlignments.RightBottom;
                    pos.DistanceFromEdge = new Vector3(0.9f, 1.3f, -10f);
                    pos.AdjustPosition();

                    _roomSettingsBox.gameObject.SetActive(true);
                }

                ShowAllLobbySettings();
            }
            catch (Exception ex)
            {
                _roomSettingsBox = null;
                System.Console.WriteLine($"[FAC FindGameMoreInfoPopup]: {ex.Message}");
            }
        }

        private static void ShowAllLobbySettings()
        {
            if (_activeMoreInfoPopup == null || _activeMoreInfoPopup.gameListing == null || _activeMoreInfoPopup.gameListing.Options == null)
                return;

            _roomSettingsSb.Clear();
            var options = _activeMoreInfoPopup.gameListing.Options;

            if (options.GameMode is GameModes.Normal or GameModes.NormalFools)
            {
                FormatLobbyOption(StringNames.GameNumImpostors, $"{options.NumImpostors}");
                if (options.TryGetFloat(FloatOptionNames.KillCooldown, out var killCd))
                    FormatLobbyOption(StringNames.GameKillCooldown, $"{killCd}s");
                if (options.TryGetFloat(FloatOptionNames.ImpostorLightMod, out var impLight))
                    FormatLobbyOption(StringNames.GameImpostorLight, $"{impLight}x");
                if (options.TryGetInt(Int32OptionNames.KillDistance, out var killDist))
                    FormatLobbyOption(StringNames.GameKillDistance, GetKillDistanceLabel(killDist));

                AddLobbyOptionBreak();

                if (options.TryGetFloat(FloatOptionNames.PlayerSpeedMod, out var speed))
                    FormatLobbyOption(StringNames.GamePlayerSpeed, $"{speed}x");
                if (options.TryGetFloat(FloatOptionNames.CrewLightMod, out var crewLight))
                    FormatLobbyOption(StringNames.GameCrewLight, $"{crewLight}x");

                AddLobbyOptionBreak();

                if (options.TryGetInt(Int32OptionNames.NumEmergencyMeetings, out var meetings))
                    FormatLobbyOption(StringNames.GameNumMeetings, $"{meetings}");
                if (options.TryGetInt(Int32OptionNames.EmergencyCooldown, out var emergencyCd))
                    FormatLobbyOption(StringNames.GameEmergencyCooldown, $"{emergencyCd}s");
                if (options.TryGetInt(Int32OptionNames.DiscussionTime, out var discussTime))
                    FormatLobbyOption(StringNames.GameDiscussTime, $"{discussTime}s");
                if (options.TryGetInt(Int32OptionNames.VotingTime, out var voteTime))
                    FormatLobbyOption(StringNames.GameVotingTime, $"{voteTime}s");
                if (options.TryGetBool(BoolOptionNames.AnonymousVotes, out var anonVotes))
                    FormatLobbyOption(StringNames.GameAnonymousVotes, FormatLobbyBool(anonVotes));
                if (options.TryGetBool(BoolOptionNames.ConfirmImpostor, out var confirmImp))
                    FormatLobbyOption(StringNames.GameConfirmImpostor, FormatLobbyBool(confirmImp));

                AddLobbyOptionBreak();

                if (options.TryGetInt(Int32OptionNames.TaskBarMode, out var taskBar))
                    FormatLobbyOption(StringNames.GameTaskBarMode, GetTaskBarModeLabel(taskBar));
                if (options.TryGetInt(Int32OptionNames.NumCommonTasks, out var commonTasks))
                    FormatLobbyOption(StringNames.GameCommonTasks, $"{commonTasks}");
                if (options.TryGetInt(Int32OptionNames.NumLongTasks, out var longTasks))
                    FormatLobbyOption(StringNames.GameLongTasks, $"{longTasks}");
                if (options.TryGetInt(Int32OptionNames.NumShortTasks, out var shortTasks))
                    FormatLobbyOption(StringNames.GameShortTasks, $"{shortTasks}");
                if (options.TryGetBool(BoolOptionNames.VisualTasks, out var visualTasks))
                    FormatLobbyOption(StringNames.GameVisualTasks, FormatLobbyBool(visualTasks));
            }
            else if (options.GameMode is GameModes.HideNSeek or GameModes.SeekFools)
            {
                if (options.TryGetFloat(FloatOptionNames.PlayerSpeedMod, out var speed))
                    FormatLobbyOption(StringNames.GamePlayerSpeed, $"{speed}x");
                if (options.TryGetFloat(FloatOptionNames.EscapeTime, out var escapeTime))
                    FormatLobbyOption(StringNames.EscapeTime, $"{escapeTime}s");
                if (options.TryGetFloat(FloatOptionNames.CrewLightMod, out var crewLight))
                    FormatLobbyOption(StringNames.GameCrewLight, $"{crewLight}x");
                if (options.TryGetInt(Int32OptionNames.CrewmateVentUses, out var ventUses))
                    FormatLobbyOption(StringNames.MaxVentUses, $"{ventUses}");
                if (options.TryGetBool(BoolOptionNames.UseFlashlight, out var useFlashlight))
                    FormatLobbyOption(StringNames.UseFlashlight, FormatLobbyBool(useFlashlight));
                if (options.TryGetFloat(FloatOptionNames.CrewmateTimeInVent, out var ventTime))
                    FormatLobbyOption(StringNames.MaxTimeInVent, $"{ventTime}s");
                if (options.TryGetFloat(FloatOptionNames.CrewmateFlashlightSize, out var crewFlashSize))
                    FormatLobbyOption(StringNames.CrewmateFlashlightSize, $"{crewFlashSize}x");
                if (options.TryGetBool(BoolOptionNames.ShowCrewmateNames, out var showNames))
                    FormatLobbyOption(StringNames.ShowCrewmateNames, FormatLobbyBool(showNames));

                AddLobbyOptionBreak();

                if (options.TryGetFloat(FloatOptionNames.ImpostorFlashlightSize, out var impFlashSize))
                    FormatLobbyOption(StringNames.ImpostorFlashlightSize, $"{impFlashSize}x");
                if (options.TryGetFloat(FloatOptionNames.ImpostorLightMod, out var impLight))
                    FormatLobbyOption(StringNames.GameImpostorLight, $"{impLight}x");

                AddLobbyOptionBreak();

                if (options.TryGetFloat(FloatOptionNames.FinalEscapeTime, out var finalTime))
                    FormatLobbyOption(StringNames.FinalEscapeTime, $"{finalTime}s");
                if (options.TryGetBool(BoolOptionNames.SeekerPings, out var seekerPings))
                    FormatLobbyOption(StringNames.SeekerPings, FormatLobbyBool(seekerPings));
                if (options.TryGetFloat(FloatOptionNames.SeekerFinalSpeed, out var finalSpeed))
                    FormatLobbyOption(StringNames.SeekerFinalSpeed, $"{finalSpeed}x");
                if (options.TryGetFloat(FloatOptionNames.MaxPingTime, out var maxPing))
                    FormatLobbyOption(StringNames.MaxPingTime, $"{maxPing}s");
                if (options.TryGetBool(BoolOptionNames.SeekerFinalMap, out var finalMap))
                    FormatLobbyOption(StringNames.SeekerFinalMap, FormatLobbyBool(finalMap));

                AddLobbyOptionBreak();

                if (options.TryGetInt(Int32OptionNames.NumCommonTasks, out var commonTasks))
                    FormatLobbyOption(StringNames.GameCommonTasks, $"{commonTasks}");
                if (options.TryGetInt(Int32OptionNames.NumLongTasks, out var longTasks))
                    FormatLobbyOption(StringNames.GameLongTasks, $"{longTasks}");
                if (options.TryGetInt(Int32OptionNames.NumShortTasks, out var shortTasks))
                    FormatLobbyOption(StringNames.GameShortTasks, $"{shortTasks}");
            }

            if (_roomSettingsBox != null && _roomSettingsBox.gameObject != null)
                _roomSettingsBox.SetText(_roomSettingsSb.ToString());
        }

               private static string GetLocalizedString(StringNames id)
        {
            if (TranslationController.Instance == null)
                return id.ToString();

            return TranslationController.Instance.GetString(id, Array.Empty<Il2CppSystem.Object>());
        }

        private static void FormatLobbyOption(StringNames optName, string value)
        {
            _roomSettingsSb.AppendLine($"{GetLocalizedString(optName)}<#989898>: <#CFCF00>{value}");
        }

        private static void AddLobbyOptionBreak()
        {
            _roomSettingsSb.AppendLine("<#999999>----------------------");
        }

        private static string FormatLobbyBool(bool value) => value ? "<#19FF00>On" : "<#FF000A>Off";

        private static string GetKillDistanceLabel(int value) => value switch
        {
            0 => GetLocalizedString(StringNames.SettingShort),
            1 => GetLocalizedString(StringNames.SettingMedium),
            2 => GetLocalizedString(StringNames.SettingLong),
            _ => string.Empty
        };

        private static string GetTaskBarModeLabel(int value) => value switch
        {
            0 => GetLocalizedString(StringNames.SettingNormalTaskMode),
            1 => GetLocalizedString(StringNames.SettingMeetingTaskMode),
            2 => GetLocalizedString(StringNames.SettingInvisibleTaskMode),
            _ => string.Empty
        };
                public static void FindAGameManager_OnDestroy_Pre()
        {
            try
            {
                if (ControllerManager.Instance != null)
                    ControllerManager.Instance.CloseOverlayMenu("FAC_SettingsInfo");
            }
            catch { }

            if (_roomSettingsBox != null && _roomSettingsBox.gameObject != null)
                UnityEngine.Object.Destroy(_roomSettingsBox.gameObject);

            _roomSettingsBox = null;
            _activeMoreInfoPopup = null;
            _findGameScroller = null;
        }


        private static Scroller? _findGameScroller;
        private static InfoTextBox? _roomSettingsBox;
        private static FindGameMoreInfoPopup? _activeMoreInfoPopup;
        private static readonly StringBuilder _roomSettingsSb = new();

        private const int ExtraFindGameSlots = 10;
        private const float FindGameRowStepY = 0.72f;
        private static float _measuredFindGameStepY = FindGameRowStepY;

        // 1x1 black PNG, used as the mask strip above the lobby list (loaded with LoadImage because SetPixel/Apply can be stripped)
        private static readonly byte[] BlackPixelPng =
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D,
            0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53, 0xDE, 0x00, 0x00, 0x00,
            0x0C, 0x49, 0x44, 0x41, 0x54, 0x08, 0xD7, 0x63, 0x60, 0x60, 0x60, 0x00,
            0x00, 0x00, 0x04, 0x00, 0x01, 0x27, 0x34, 0x27, 0x0A, 0x00, 0x00, 0x00,
            0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82
        };

   // UnityEngine.ImageConversion.LoadImage takes a managed byte[]')
       public static void FindAGameManager_Start_Pre(global::FindAGameManager __instance)
        {
            if (!On(MoreLobbyInfo) || !On(LobbyListScroller) || __instance == null || __instance.gameContainers == null || __instance.gameContainers.Length == 0)
                return;

            // The work lives in its own method on purpose: when a member it uses does not exist in this game build, the runtime throws
            // while that method is first compiled, which a try/catch inside the same method can never catch. A prefix that throws also
            // skips the vanilla Start (and the menu then dies with a NullReferenceException), so the catch has to be out here.
            try
            {
                SetupFindGameScroller(__instance);
            }
            catch (Exception ex)
            {
                _findGameScroller = null;
                System.Console.WriteLine($"[FAC FindAGame Scroller Start]: {ex.Message}");
            }
        }

        private const float FindGameRowDepthBehindMask = 25f;
        private const float FindGameMaskWidth = 15f;    // world units
        private const float FindGameMaskHeight = 2f;    // world units
        private static bool _findGameLayoutLogged;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void SetupFindGameScroller(global::FindAGameManager __instance)
        {
            var containers = __instance.gameContainers;
            var prefab = containers[containers.Length - 1];
            if (prefab == null || prefab.transform.parent == null) return;

            Transform parent = prefab.transform.parent;
            bool useMask = On(LobbyListTopMask);

            // 1. Optional top mask strip. It is cosmetic, so if it cannot be built the scroller below is still set up.
            if (useMask)
            {
                try
                {
                    BuildFindGameTopMask(parent);
                }
                catch (Exception ex)
                {
                    useMask = false;
                    System.Console.WriteLine($"[FAC FindAGame Scroller]: top mask skipped: {ex.Message}");
                }
            }

            // 2. Initialize scroller and expand gameContainers
            var listObj = new GameObject("FAC_GameListScroller");
            listObj.transform.SetParent(parent, false);

            _findGameScroller = listObj.AddComponent<Scroller>();
            _findGameScroller.Inner = listObj.transform;
            _findGameScroller.MouseMustBeOverToScroll = true;

            var box = parent.gameObject.GetComponent<BoxCollider2D>() ?? parent.gameObject.AddComponent<BoxCollider2D>();
            box.size = new Vector2(100f, 100f);
            _findGameScroller.ClickMask = box;
            _findGameScroller.ScrollWheelSpeed = 0.35f;
            _findGameScroller.SetYBoundsMin(0f);
            _findGameScroller.SetYBoundsMax(3.5f);
            _findGameScroller.allowY = true;

            // The rows keep the depth the game gave them. Only with the top mask are they pushed behind it, because the mask has to be
            // in front of a row to hide it (pushing every row far back is what made the join buttons vanish without testing it first).
            var expandedList = new List<GameContainer>(containers.Length + ExtraFindGameSlots);
            for (int i = 0; i < containers.Length; i++)
            {
                var con = containers[i];
                if (con == null) continue;
                con.transform.SetParent(listObj.transform, true);
                if (useMask)
                {
                    var pos = con.transform.position;
                    con.transform.position = new Vector3(pos.x, pos.y, FindGameRowDepthBehindMask);
                }
                expandedList.Add(con);
            }

            _measuredFindGameStepY = FindGameRowStepY;
            if (expandedList.Count >= 2)
            {
                float measured = Mathf.Abs(expandedList[expandedList.Count - 2].transform.position.y - expandedList[expandedList.Count - 1].transform.position.y);
                if (measured > 0.2f && measured < 2.0f) _measuredFindGameStepY = measured;
            }

            Vector3 basePos = prefab.transform.position;
            for (int i = 0; i < ExtraFindGameSlots; i++)
            {
                var clone = UnityEngine.Object.Instantiate(prefab, listObj.transform);
                clone.name = $"FAC_GameContainer_{expandedList.Count}";
                clone.transform.position = new Vector3(basePos.x, basePos.y - _measuredFindGameStepY * (i + 1), basePos.z);
                expandedList.Add(clone);
            }

            __instance.gameContainers = expandedList.ToArray();

            LogFindGameLayoutOnce(parent, prefab.transform, useMask);
        }

        private static void BuildFindGameTopMask(Transform parent)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            if (!TryLoadPng(texture, BlackPixelPng))
            {
                UnityEngine.Object.Destroy(texture);
                System.Console.WriteLine("[FAC FindAGame Scroller]: the black mask texture could not be loaded; the list scrolls without the top mask.");
                return;
            }
            texture.hideFlags = HideFlags.HideAndDontSave;

            Sprite? sprite = FACIl2Cpp.CreateSprite(texture, 1f);
            if (sprite == null)
            {
                UnityEngine.Object.Destroy(texture);
                return;
            }

            // Sized from the sprite's real world size, so it does not matter which pixels-per-unit CreateSprite used: a 1 unit sprite
            // scaled by 1500 x 200 would cover the whole screen.
            Vector3 spriteSize = sprite.bounds.size;
            Vector3 parentScale = parent.lossyScale;
            float worldW = spriteSize.x * parentScale.x;
            float worldH = spriteSize.y * parentScale.y;
            if (worldW < 0.0001f || worldH < 0.0001f)
            {
                UnityEngine.Object.Destroy(texture);
                System.Console.WriteLine("[FAC FindAGame Scroller]: the mask sprite has no size; the list scrolls without the top mask.");
                return;
            }

            var cutOffTop = new GameObject("FAC_CutOffTop");
            var renderer = cutOffTop.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;

            cutOffTop.transform.SetParent(parent, false);
            cutOffTop.transform.localPosition = new Vector3(0f, 3.05f, 1f);
            cutOffTop.transform.localScale = new Vector3(FindGameMaskWidth / worldW, FindGameMaskHeight / worldH, 1f);
        }

        // One-time dump of the lobby screen's layout (the siblings of the list and one lobby row with its children), so a layout problem
        // can be diagnosed from the log instead of guessed at.
        private static void LogFindGameLayoutOnce(Transform parent, Transform row, bool maskOn)
        {
            if (_findGameLayoutLogged) return;
            _findGameLayoutLogged = true;

            try
            {
                var sb = new StringBuilder();
                sb.Append("[FAC FindAGame Scroller]: layout (top mask ").Append(maskOn ? "on" : "off").Append("), list parent '").Append(parent.name).Append("', row z ").Append(F2(row.position.z));
                sb.Append("\n  siblings of the list:");
                AppendLayoutNode(sb, parent, 1, 0);
                sb.Append("\n  one lobby row:");
                AppendLayoutNode(sb, row, 1, 3);
                System.Console.WriteLine(sb.ToString());
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC FindAGame Scroller]: layout dump failed: " + ex.Message);
            }
        }

        private static string F2(float value) => value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

        private static void AppendLayoutNode(StringBuilder sb, Transform node, int depth, int maxDepth)
        {
            if (sb.Length > 4000) return;

            if (depth == 1 && maxDepth == 0)
            {
                // the siblings of the list: name, state and depth only
                for (int i = 0; i < node.childCount && i < 25; i++)
                {
                    Transform child = node.GetChild(i);
                    sb.Append("\n    ").Append(child.name).Append(" active=").Append(child.gameObject.activeSelf ? "1" : "0").Append(" z=").Append(F2(child.position.z));
                }
                return;
            }

            sb.Append("\n    ").Append(' ', (depth - 1) * 2).Append(node.name)
              .Append(" active=").Append(node.gameObject.activeSelf ? "1" : "0")
              .Append(" z=").Append(F2(node.position.z));

            Renderer? renderer = node.GetComponent<Renderer>();
            if (renderer != null)
                sb.Append(node.GetComponent<SpriteRenderer>() != null ? " sprite" : " renderer").Append(" order=").Append(renderer.sortingOrder).Append(renderer.enabled ? "" : " (disabled)");

            if (depth > maxDepth) return;
            for (int i = 0; i < node.childCount && i < 20; i++)
                AppendLayoutNode(sb, node.GetChild(i), depth + 1, maxDepth);
        }

        // UnityEngine.ImageConversion.LoadImage takes a managed byte[] in some builds and an Il2CppStructArray<byte> in others. Compiling the
        // call against one of them caused "MissingMethodException: LoadImage(Texture2D, Byte[])" on the other, so the overload is looked up
        // by its real parameter type at runtime and the argument is converted to whatever it asks for. Works the same on PC and Android.
        private static bool TryLoadPng(Texture2D texture, byte[] png)
        {
            try
            {
                Type? conversion = T("UnityEngine.ImageConversion");
                if (conversion == null || texture == null || png == null) return false;

                foreach (MethodInfo candidate in conversion.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (candidate.Name != "LoadImage" || candidate.ReturnType != typeof(bool)) continue;

                    ParameterInfo[] parameters = candidate.GetParameters();
                    if (parameters.Length != 2 || !parameters[0].ParameterType.IsInstanceOfType(texture)) continue;

                    object? data = ConvertToByteArrayArgument(parameters[1].ParameterType, png);
                    if (data == null) continue;

                    if (candidate.Invoke(null, new object?[] { texture, data }) is bool loaded && loaded)
                        return true;
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Unlocker]: LoadImage failed: " + ex.Message);
            }

            return false;
        }

        private static object? ConvertToByteArrayArgument(Type parameterType, byte[] data)
        {
            if (parameterType == typeof(byte[])) return data;

            // Il2CppStructArray<byte>: constructor taking byte[], otherwise its implicit conversion operator
            ConstructorInfo? ctor = parameterType.GetConstructor(new[] { typeof(byte[]) });
            if (ctor != null) return ctor.Invoke(new object[] { data });

            MethodInfo? implicitOperator = parameterType.GetMethod("op_Implicit", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(byte[]) }, null);
            return implicitOperator?.Invoke(null, new object[] { data });
        }

        // The exact number of lobbies online instead of "500+"
        public static void FindAGameManager_HandleList_Post(HttpMatchmakerManager.FindGamesListFilteredResponse response, FindAGameManager __instance)
        {
            if (!On(MoreLobbyInfo) || __instance == null || response == null) return;

            if (__instance.TotalText != null && response.Metadata != null)
                __instance.TotalText.text = response.Metadata.AllGamesCount.ToString();

            if (_findGameScroller == null || _findGameScroller.gameObject == null || _findGameScroller.Inner == null)
            {
                _findGameScroller = null;
                return;
            }

            if (__instance.gameContainers == null) return;

            try
            {
                int activeCount = 0;
                for (int i = 0; i < __instance.gameContainers.Length; i++)
                {
                    var container = __instance.gameContainers[i];
                    if (container != null && container.gameObject != null && container.gameObject.activeSelf)
                        activeCount++;
                }

                int overflowRows = Mathf.Max(0, activeCount - 5);
                float stepY = _measuredFindGameStepY > 0.01f ? _measuredFindGameStepY : FindGameRowStepY;
                _findGameScroller.SetYBoundsMax(overflowRows * stepY);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC FindAGame Scroller HandleList]: {ex.Message}");
                _findGameScroller = null;
            }
        }

        public static void FindAGameManager_RefreshList_Post()
        {
            if (_findGameScroller == null || _findGameScroller.gameObject == null || _findGameScroller.Inner == null)
            {
                _findGameScroller = null;
                return;
            }

            try
            {
                _findGameScroller.ScrollRelative(new Vector2(0f, -100f));
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC FindAGame Scroller RefreshList]: {ex.Message}");
                _findGameScroller = null;
            }
        }

        // ============================================================================ TASK PANEL IN MEETINGS
        // The vanilla meeting hides the whole HUD through HudManager.SetHudActive(false), which also switches the task panel off.
        // These two postfixes keep ONLY the task panel visible while a meeting is open (ShowTaskPanelInMeetings).
        // Local UI only: nothing is sent to the server, so it is safe on PC and Android and does not depend on PassiveMode.
        public static void HudManager_SetHudActive_Post(HudManager __instance)
        {
            ShowTaskPanelDuringMeeting(__instance);
        }

        // OpenMeetingRoom finishes after the meeting object exists, so this also covers the case where the game hides the HUD
        // before MeetingHud.Instance is set (in that case the SetHudActive postfix above would have seen no meeting yet).
        public static void HudManager_OpenMeetingRoom_Post(HudManager __instance)
        {
            ShowTaskPanelDuringMeeting(__instance);
        }

        private static void ShowTaskPanelDuringMeeting(HudManager? hud)
        {
            try
            {
                if (!On(ShowTaskPanelInMeetings) || hud == null) return;
                if (MeetingHud.Instance == null) return;       // only while a meeting is actually open
                if (ExileController.Instance != null) return;  // never on top of the ejection cutscene

                var panel = hud.TaskPanel;
                if (panel == null || panel.gameObject == null) return;

                GameObject panelObject = panel.gameObject;
                if (!panelObject.activeSelf) panelObject.SetActive(true);

                // If the panel sits inside the "TaskStuff" container and that container was switched off, bring back just that container.
                if (!panelObject.activeInHierarchy)
                {
                    GameObject? container = hud.TaskStuff;
                    if (container != null && !container.activeSelf && panel.transform.IsChildOf(container.transform))
                        container.SetActive(true);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Unlocker]: task panel in meetings failed: " + ex.Message);
            }
        }

        public static void HudManager_Start_Post()
        {
            try
            {
                if (ButtonSize == null || Mathf.Approximately(ButtonSize.Value, 1f)) return;
                ResizeUI(ButtonSize.Value);
                System.Console.WriteLine("[FAC Unlocker]: UI resized to " + ButtonSize.Value * 100 + "%");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Unlocker]: button resize failed: " + ex.Message);
            }
        }

        // https://github.com/AU-Avengers/TOU-Mira (HudManagerPatches) via AUnlocker
        private static void ResizeUI(float scaleFactor)
        {
            var hud = HudManager.Instance;
            if (hud == null) return;

            foreach (var button in FACIl2Cpp.GetChildren<ActionButton>(hud, true))
                button.gameObject.transform.localScale *= scaleFactor;

            Transform? buttons = hud.transform.Find("Buttons");
            if (buttons == null) return;

            foreach (var arrange in FACIl2Cpp.GetChildren<GridArrange>(buttons, true))
                arrange.CellSize = new Vector2(arrange.CellSize.x * scaleFactor, arrange.CellSize.y * scaleFactor);

            foreach (var aspect in FACIl2Cpp.GetChildren<AspectPosition>(buttons, true))
            {
                if (aspect.gameObject.transform.parent.name == "TopRight") continue;
                if (aspect.gameObject.transform.parent.transform.parent.name == "TopRight") continue;

                aspect.gameObject.SetActive(!aspect.isActiveAndEnabled);
                Vector3 distance = aspect.DistanceFromEdge;
                aspect.DistanceFromEdge = new Vector3(distance.x * scaleFactor, distance.y * scaleFactor, distance.z);
                aspect.gameObject.SetActive(!aspect.isActiveAndEnabled);
            }
        }
    }
}
       

        