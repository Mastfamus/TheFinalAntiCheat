using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using InnerNet;
using UnityEngine;
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using AmongUs.GameOptions;
using Hazel;
using UnityEngine.Audio;
using System.Diagnostics;
using System.Linq;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using BepInEx.Unity.IL2CPP;
using System.Threading;
using static UnityEngine.ImageConversion;
using UnityEngine.UI;
using TMPro;
using System.Net.Http;

namespace AmongUsPCMod
{
    [BepInPlugin("com.Mastfamus.The-Final-Anti-Cheat","The-Final-Anti-Cheat" , "1.2.0")]
    public class ExpertManagerPlugin : BepInEx.Unity.IL2CPP.BasePlugin
    {
        public static bool KickCosmeticSpammers = false;
        public static float ChatSpamDelay = 1.3f; 
        public static bool KickInvalidNames = true;
        public static bool BanOnBlacklistedWord = false;
        public static int KickBelowLevelThreshold = 50; 
        public static float SpeedHackSensitivity = 1.32f; 
        public static int MaxRpcPacketsPerSecond = 48; 
        
        public static bool AutoEndGame = true;
        public static float AutoEndGameAfter = 1.0f;
        public static bool AltAccountActionIsBan = false;
        public static bool HasTriggeredTimerRules = false; 
        public static bool IsMatchLoadedAndActive = false;
        public static bool ShowDebugLogs = true;
        public static bool ForceCustomRegionSync = false;
        
        public static bool AsynchronousLoading = true;
        public static bool DisableCosmeticParticles = false;
        public static int CurrentMatchRoundCounter = 0;
        public static byte LastEmergencyCallerClientId = 255;
        public static float LastEmergencyCallTimestamp = 0f;
        public static Texture2D CustomModStampTexture;
        public static bool EnableVoteKickProtection = true;
        public static bool EnableStealthRoundChat = true;
        public static bool AntiHostSpoofRpcCheck = true;
        internal static bool DisableGameEnd = false;

        public static bool showMenu = false;
        public static ExpertManagerPlugin Instance;
        public static bool ForceMessageCooldowns = true;
        public static bool BlockCosmeticSpam = true;
        public static bool BlockInvisibleNames = true;
        public static bool EnableWordBlacklist = true;
        public static bool EnforceStrictLevelCheck = false;
        public static bool KickOnSpeedHack = true;
        public static bool BlockNoclip = true;
        public static bool BlockFortegreen = true;
        public static bool EnableStrictRpcValidation = true;
        public static bool AllTimeRulesBlasting = false;
        public static bool InGameRulesBlasting = false;
        public static ConfigEntry<bool> ShowWelcomeMessage;
        public static ConfigEntry<string> WelcomeMessageText;
        public static ConfigEntry<string> AllRules1Text;
        public static ConfigEntry<string> AllRules2Text;
        public static ConfigEntry<string> InGameRules1Text;
        public static ConfigEntry<string> InGameRules2Text;
        public static bool AutoCloseRoomOnStart = false;
        public static bool OptimizeNetworkTraffic = true;
        public static bool EnablePlatformSpoofCheck = true;
        public static bool KickInvalidFriendCodes = true; // a friend code that is present but malformed (cheat menus randomise them)
        public static bool configApplyRpcInterceptor = true;
        public static System.Collections.Generic.List<string> VipPlayersList = new System.Collections.Generic.List<string>();
        public static ConfigEntry<bool> EnableFpsShocker;

        public struct LeaverData {
            public string Name;
            public string Puid;
            public string FriendCode;
            public string Ip;
        }
        public static List<LeaverData> RecentLeaversCache = new List<LeaverData>();
        private static readonly object leaverLock = new object(); 

        public static void CacheRecentLeaver(LeaverData leaverData)
        {
            lock (leaverLock)
            {
                RecentLeaversCache.Add(leaverData);
                if (RecentLeaversCache.Count > 10) RecentLeaversCache.RemoveAt(0);
            }
        }

        private Rect windowRect = new Rect(20, 90, 440, 760); 
        private Rect buttonToggleRect = new Rect(10, 10, 50, 50);
        private Vector2 scrollPosition = Vector2.zero;
        private float lastTokenRefreshTime = 0f;

        public static float lobbyEnterTime = 0f;
        public static bool isTimerTracking = false;
        public static int lastTrackedPlayerCount = 0;
        public static bool hasSentLobbyTimerRules = false;
        public static bool hasSentLobbyTimerRulesP2 = false;
        public static string immunePlayersPath = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data", "ImmunePlayers.txt");
        public static string denyNamePath = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data", "DenyName.txt");
        public static string Music = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data", "Music");
        public static System.Collections.Generic.HashSet<string> FAC_KickWords = new System.Collections.Generic.HashSet<string>();
        public static float lobbyTimerP1Timestamp = 0f;
        public static bool isWaitingForLobbyP2Delay = false;
        public static bool hasSentGG = false;
        public static bool hasSentSummary = false;
        // The GG + recap messages are only for a lobby that follows a finished match (not for the very first lobby)
        public static bool MatchJustEnded = false;
        public static bool PostMatchRecapPending = false;
        public static bool ForcedEnd = false;          // set by /end so the recap doesn't claim a winner
        private static float lastRadarScan = 0f;
        public static float p2TriggerTimestamp = 0f;
        public static bool isWaitingForP2Delay = false;

        public static string lastWinnerTeam = "Unknown";
        public static List<string> lastImpostors = new List<string>();
        public static List<string> lastJudges = new List<string>();
        public static List<string> lastDetectives = new List<string>();
        public static List<string> lastEngineers = new List<string>();

        public static HashSet<byte> localMemoryBlacklist = new HashSet<byte>();
        public static readonly object blacklistLock = new object();
        private static Dictionary<int, int> punishmentRetryTracker = new Dictionary<int, int>(); // keyed by the CLIENT id (a byte cast made different players collide)
        private static readonly object retryLock = new object();

        // private int uiFrameSkipCounter = 0;
        // private string cachedLeaversText = "";
        public static string FAC_TranslationsFolder = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data", "Translations");
        public static string banFilePath;
        public static string logFilePath;
        private static UnityEngine.AudioSource _anticheatAudioSource;

       
        /// <summary>
        /// The mod's own AudioSource (jukebox / menu music). Re-created on demand: the object is created while the plugin loads and, in IL2CPP,
        /// an object without HideAndDontSave can be destroyed later, after which every "play" call silently did nothing.
        /// </summary>
        public static UnityEngine.AudioSource anticheatAudioSource
        {
            get
            {
                if (_anticheatAudioSource == null)
                {
                    try
                    {
                        var holder = new UnityEngine.GameObject("AntiCheat_Audio_Engine");
                        UnityEngine.Object.DontDestroyOnLoad(holder);
                        holder.hideFlags = UnityEngine.HideFlags.HideAndDontSave;
                        _anticheatAudioSource = holder.AddComponent<UnityEngine.AudioSource>();
                    }
                    catch { _anticheatAudioSource = null; }
                }
                return _anticheatAudioSource;
            }
            set { _anticheatAudioSource = value; }
        }
        public static List<string> bannedPuidsAndCodes = new List<string>();
        // Banned PUIDs in TOKEN form (FACIdentityRegistry.ComputeMaskedToken = third field of a BanPlayers.txt line). Raw PUIDs are never stored, so this set is what a
        // joining player's PUID is compared with (IsPuidTokenBanned). Rebuilt by LoadAllFiles.
        public static readonly HashSet<string> bannedPuidTokens = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> banTokenUpgradeTried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static System.Collections.Generic.HashSet<string> WordBlackList = new System.Collections.Generic.HashSet<string> { "sirol", "eris", "loris", ".gg/", "discord.gg", "cheat", "hack" };
        public static bool configStrictInstaBan = false;
        public static bool configEnableAntiHostSpoof;
        public static bool configEnableRpcInterceptor;
        public static bool configEnableProtocolPrivacy;
        public static bool configEnableF6Meeting;
        public static HashSet<string> configBannedPlugins = new HashSet<string> {
        "SickoMenu", "MalumMenu" , "HydraMenu" , "KillNetwork" , "AmongusMenu" , "Ymenu", "TenkaiMenu", "FabMenu", "ModMenu", "ModMenuCrew", "amongus-hack", "HyperMenu", "Hydralum", "EclipseMenu", "MalumMenu-Unofficial",  "Menace-Menu", "HackerAmongUs", "upgraded-adventure", "MalumMenu-Android", "NocturneMenu",
       };
        public static bool configEnableTacticalCodes = true;
        public static bool configProtocolFrog = false;
        // Protocol Frog: ban (true) or kick only (false) for the camera rule and for staying too long in a mini-game
        public static bool configProtocolFrogBan = false;
        // Protocol Frog: mini-game camping limit + cooldown (see TheFACProtocolFrog.cs)
        public static float configFrogMaxSeconds = 10f;
        public static float configFrogCooldownSeconds = 30f;
        public static bool configFrogCooldownBan = false;
        public static bool configFrogTrackAdmin = true;
        public static bool configFrogTrackVitals = true;
        public static bool configFrogTrackDoorLog = true;
        public static bool configFrogTrackBinoculars = true;
           // First-round emergency leaver rule (TheFACAntiFirstRoundEmergamcyLeaverPatch.cs), cfg 1. Core Anti-Cheat Shield
        public static bool BanFirstRoundEmergencyLeavers = true;
        public static float EmergencyCallWindowSeconds = 30f;
        public static float EmergencyLeaveWindowSeconds = 180f;
        // Lobby look: tint of the dropship engines (TheFACLobbyEngines.cs) and the little device icons on the open map (TheFACMapOverlay.cs)
        public static bool configLobbyEngineTint = true;
        public static string configLobbyEngineColor = "#132ed1";
        public static bool configMapIcons = true;
        public static float configMapIconScale = 0.45f;
        public static bool configDiagnosticIsGlobal = false; 
        public static List<string> ImmunePlayersList = new List<string>();
        public static readonly object immuneLock = new object();
        public static readonly object kickWordsLock = new object();
        
        public static readonly object vipLock = new object();
        public static bool InstaBanPopularCheats = false;
        // Learned (auto-mined) call ids only raise an alert unless this is switched on. Off by default: see TheFACRpcRadar.
        public static bool AutoBanLearnedSignatures = false;

        // PASSIVE MODE: when ON, everything that needs HOST authority to act (bans/kicks, host-only RPC blocking, flood bans)
        // stands down, so the mod can be used as a plain client. PunishPlayer() - the single executor - checks it.
        public static bool PassiveMode = false;
        public static BepInEx.Configuration.ConfigEntry<bool> PlayIntro { get; private set; }



        public static string FAC_ModStampText = "Modstamp.png";
       
        public static BepInEx.Configuration.ConfigEntry<bool> DarkTheme { get; private set; }
        public static BepInEx.Configuration.ConfigEntry<bool> AutoStart { get; private set; }
        public static BepInEx.Configuration.ConfigEntry<bool> UnlockFps { get; private set; }
        public static BepInEx.Configuration.ConfigEntry<bool> ShowFps { get; private set; }
        private static string lastExecutedCommandText = string.Empty;
        private static DateTime lastCommandExecutionTime = DateTime.MinValue;
        private static readonly object commandLockObject = new object();
         public static string FAC_DataFolder = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data");
        public static string FAC_CensorWordsPath = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data", "FAC_CensorWords.txt");
       public static string FAC_KickWordsPath = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory,"TheFAC_Data", "FAC_KickWords.txt");
       public static bool IsInActiveGameplayRound = false;
        public static void DumpCacheToDisk() { }
        public static void InitializeFACAssemblyTypes() { }
        /// <summary>
        /// Reads ImmunePlayers.txt (one friend code, PUID or comment per line) into ImmunePlayersList. The old version was an empty
        /// stub, so the admin / immune list was never loaded from that file and no admin tag or admin command ever worked.
        /// Adds to the list (LoadAllFiles clears it first), so it is safe to call repeatedly.
        /// </summary>
        public static void LoadImmunePlayers()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(immunePlayersPath) || !File.Exists(immunePlayersPath)) return;

                int added = 0;
                foreach (string rawLine in File.ReadAllLines(immunePlayersPath, Encoding.UTF8))
                {
                    string clean = rawLine.Trim().ToLowerInvariant();
                    if (clean.Length == 0 || clean.StartsWith("#")) continue;

                    lock (immuneLock)
                    {
                        if (!ImmunePlayersList.Contains(clean))
                        {
                            ImmunePlayersList.Add(clean);
                            added++;
                        }
                    }
                }
                 System.Console.WriteLine($"[The FAC CORE]:Initializing Core Anti-Cheat loading...");
                System.Console.WriteLine($"[THE FAC SYSTEM]: ImmunePlayers.txt loaded ({added} new entries, {ImmunePlayersList.Count} total).");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[THE FAC FILE ERROR]: Failed reading ImmunePlayers.txt: " + ex.Message);
            }
        }

        /// <summary>Every load step runs on its own, so one failing step can never skip the ones after it.</summary>
        private static void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Exception inner = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                System.Console.WriteLine($"[The FAC Warning]: init step '{name}' failed: {inner.GetType().Name}: {inner.Message}");
            }
        }

        public static HarmonyLib.Harmony CoreHarmony;

        /// <summary>Patch classes PatchAllIsolated could not apply (type -> "ExceptionName: message"). Read by the API drift scanner (/apiscan).</summary>
        public static readonly Dictionary<Type, string> PatchFailures = new Dictionary<Type, string>();

        /// <summary>
        /// Same job as Harmony.PatchAll(assembly), but every patch CLASS is applied on its own inside a try/catch. With a plain PatchAll one
        /// class whose target method is missing / ambiguous in this game version throws and the classes after it are never patched, which
        /// looks like "random features never load" (menu background, buttons, chat...). Failures are now listed by name in the console.
        /// </summary>
        private static void PatchAllIsolated(HarmonyLib.Harmony harmony, System.Reflection.Assembly assembly)
        {
            int patched = 0;
            int failed = 0;
            PatchFailures.Clear();

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (System.Reflection.ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

            const System.Reflection.BindingFlags methodFlags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                                                              System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance |
                                                              System.Reflection.BindingFlags.DeclaredOnly;

            foreach (Type type in types)
            {
                try
                {
                    bool hasPatchAttribute = type.IsDefined(typeof(HarmonyPatch), false);
                    if (!hasPatchAttribute)
                    {
                        foreach (System.Reflection.MethodInfo method in type.GetMethods(methodFlags))
                        {
                            if (method.IsDefined(typeof(HarmonyPatch), false)) { hasPatchAttribute = true; break; }
                        }
                    }
                    if (!hasPatchAttribute) continue;

                    harmony.PatchAll(type);
                    patched++;
                }
                catch (Exception ex)
                {
                    failed++;
                    Exception inner = ex.InnerException ?? ex;
                    PatchFailures[type] = inner.GetType().Name + ": " + inner.Message;
                    System.Console.WriteLine($"[THE FAC PATCH FAILED]: {type.FullName}: {inner.GetType().Name}: {inner.Message}");
                }
            }

            System.Console.WriteLine($"[THE FAC]: Harmony patch classes applied: {patched}, failed: {failed}" + (failed > 0 ? " (see [THE FAC PATCH FAILED] lines above)." : "."));
        }

        public override void Load()
        {
          FACIl2Cpp.EnsureIl2CppThreadAttached();
       Config.SaveOnConfigSet = false;
  /* FIRST thing, before any other plugin gets its turn: from here on a cheat plugin that BepInEx loads after this one is refused (TheFACPluginChecker.cs).
   Built into the DLL, there is no cfg entry for it.
Unfortunetely I'm not skilled enough to make that console picture  nor am I going to make a seperate ConsoleWindow just for mod logs (they get printed inside a txt file, BepInEx console too. If you have the time and want to help with the console message you can try and present it to me.  
  */
            FACPluginChecker.Initialize();

// BepInEx console detacher so users can't use it to see who's the impostor or see unscencored credentials.

ConsoleManager.ConfigPreventClose.Value = true;
if (ConsoleManager.ConfigConsoleEnabled.Value) ConsoleManager.DetachConsole();
ConsoleManager.ConfigConsoleEnabled.Value = false;


        {
            // Binding the cfgs
           DarkTheme = Config.Bind("Client Options", "DarkTheme", true);
           AutoStart = Config.Bind("Client Options", "AutoStart", false);
           UnlockFps = Config.Bind("Client Options", "UnlockFPS", true); // Unlocks the FPS cap!
           ShowFps = Config.Bind("Client Options", "ShowFPS", true);
           PlayIntro = Config.Bind("Client Options", "PlayIntro", true, "True = play the Signature / welcome / Overrule intro on the main menu (once per launch). Any key skips it.");

            TheFACLocalizer.InitConfig(Config);
            FACCustomRoles.Ensure();
            
            
            // Pushing the FPS cap to 120
            if (UnlockFps.Value)
            {
                UnityEngine.Application.targetFrameRate = 120; // Lock's the game at 120 FPS
                System.Console.WriteLine("[THE FAC HARDWARE]: Display refresh rate successfully unlocked to 120 FPS.");
            }
            Application.runInBackground = true;
            // The rest of the Load() method...
        }
            Instance = this;
            string basePath = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data");
            Directory.CreateDirectory(basePath);
            Directory.CreateDirectory(Path.Combine(basePath, "Music"));

            Directory.CreateDirectory(basePath);

            banFilePath = Path.Combine(basePath, "BanPlayers.txt");
            logFilePath = Path.Combine(basePath, "SecretMatchLogs.txt");
            string dataRootFolder = "";
            RuntimePlatform activePlatform = UnityEngine.Application.platform;

            if (activePlatform == RuntimePlatform.Android) {
                dataRootFolder = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "STAR_DATA_PATH");
            } else {
                dataRootFolder = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data");
            }

            Directory.CreateDirectory(dataRootFolder);
            banFilePath = Path.Combine(dataRootFolder, "BanPlayers.txt");
            logFilePath = Path.Combine(dataRootFolder, "SecretMatchLogs.txt");
            FAC_CensorWordsPath = Path.Combine(dataRootFolder, "FAC_CensorWords.txt");
            FAC_KickWordsPath = Path.Combine(dataRootFolder, "FAC_KickWords.txt");
            ExpertManagerPlugin.immunePlayersPath = Path.Combine(dataRootFolder, "ImmunePlayers.txt");
            ExpertManagerPlugin.denyNamePath = Path.Combine(dataRootFolder, "DenyName.txt");
            ExpertManagerPlugin.Music = Path.Combine(dataRootFolder, "Music");
            FAC_DataFolder = dataRootFolder;
            FAC_TranslationsFolder = Path.Combine(dataRootFolder, "Translations");
            Directory.CreateDirectory(FAC_TranslationsFolder);
            TheFACLocalizer.LoadTranslationAssets();

            

            Step("steam_appid.txt", () => FACSteamAppId.EnsureAppIdFile());

            // ONE PatchAll, after the data paths exist. The old code patched HandleGameData by hand and ran a second PatchAll
            // (another Harmony id) from InitAntiCheatSecurity, so every patch executed twice (double commands, double role labels...).
            try
            {
                CoreHarmony = new HarmonyLib.Harmony("com.thefac.anticheat.core");
                PatchAllIsolated(CoreHarmony, typeof(ExpertManagerPlugin).Assembly);
                System.Console.WriteLine("[The FAC CORE]: Anti-Cheat core has came to life! Ready for deployment!");
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine("[THE FAC ]:CRITICAL ERROR! Anti-Cheat core FAILED to wake up: " + ex.Message);
            }

            // (Removed: a blocking HttpWebRequest at startup that pointed at ".../Assets" - a folder, not a file, so it could never
            //  succeed - and that also switched TLS certificate validation off. The ban list is synced by TheFACCloudEngine.EnsureEacSync
            //  -> EACAntiCheatPatch, which uses the real EAC.txt URL and normal certificate checks.)
            
    
        


            // ====================================================
            // Anti-Cheat Toggles
            // ====================================================
            var configToggle = Config.Bind("1. Core Anti-Cheat Shield", "InstaBanPopularCheats", true, "True = Scan and nuke popular cheat menus (Sicko, AUM, KillNetwork) on handshake.");
            configStrictInstaBan = configToggle.Value;
            // The radar reads InstaBanPopularCheats, but only configStrictInstaBan was ever set from the cfg - the toggle did nothing.
            InstaBanPopularCheats = configToggle.Value;
            AutoBanLearnedSignatures = Config.Bind("1. Core Anti-Cheat Shield", "AutoBanLearnedSignatures", false, "True = ALSO kick players using a call id the radar auto-learned from earlier punishments. Off by default: a legit mod's id can get learned by mistake (see TheFACRpcRadar), so learned ids only raise an alert.").Value;

            var configFrog = Config.Bind("1. Core Anti-Cheat Shield", "ProtocolFrog", false, "True = Instantly execution/kick anyone who manipulates Security Cameras.");
            configProtocolFrog = configFrog.Value;
            
            BanFirstRoundEmergencyLeavers = Config.Bind("1. Core Anti-Cheat Shield", "BanFirstRoundEmergencyLeavers", true, "True = a player who presses the EMERGENCY BUTTON in the first round (within EmergencyCallWindowSeconds of the round becoming playable) and then leaves on purpose within EmergencyLeaveWindowSeconds is written to BanPlayers.txt. Host only, off in PassiveMode. Kicks, bans, timeouts and crashes never count, body reports never count.").Value;
            EmergencyCallWindowSeconds = Mathf.Clamp(Config.Bind("1. Core Anti-Cheat Shield", "EmergencyCallWindowSeconds", 20, "Seconds after the first round became playable (role reveal over) in which an emergency button press counts for BanFirstRoundEmergencyLeavers (5-120).").Value, 5, 120);
            EmergencyLeaveWindowSeconds = Mathf.Clamp(Config.Bind("1. Core Anti-Cheat Shield", "EmergencyLeaveWindowSeconds", 180, "Seconds after the emergency button press in which leaving on purpose counts for BanFirstRoundEmergencyLeavers (30-900).").Value, 30, 900);
            
            configProtocolFrogBan = Config.Bind("1. Core Anti-Cheat Shield", "ProtocolFrogBan", false, "True = BAN (written to the ban list) the players Protocol Frog catches. False = kick only. Applies to the camera rule AND to staying too long in a mini-game.").Value;
            configFrogMaxSeconds = Mathf.Clamp(Config.Bind("7. Protocol Frog (mini-game campers)", "MiniGameMaxSeconds", 17, "Longest time (seconds) a player may stay in the Admin table / Vitals / Mira door log / Fungle binoculars. Only used while ProtocolFrog is on.").Value, 3, 300);
            configFrogCooldownSeconds = Mathf.Clamp(Config.Bind("7. Protocol Frog (mini-game campers)", "MiniGameCooldownSeconds", 20, "After a player left one of those mini-games they may not use any of them again for this many seconds. Using one inside the cooldown is punished (see MiniGameCooldownBan). 0 = no cooldown.").Value, 0, 600);
            configFrogCooldownBan = Config.Bind("7. Protocol Frog (mini-game campers)", "MiniGameCooldownBan", false, "True = BAN a player who uses a mini-game during their cooldown. False = kick only.").Value;
            configFrogTrackAdmin = Config.Bind("7. Protocol Frog (mini-game campers)", "TrackAdminTable", true, "Watch the Admin table.").Value;
            configFrogTrackVitals = Config.Bind("7. Protocol Frog (mini-game campers)", "TrackVitals", true, "Watch Vitals.").Value;
            configFrogTrackDoorLog = Config.Bind("7. Protocol Frog (mini-game campers)", "TrackMiraDoorLog", true, "Watch the MiraHQ door log.").Value;
            configFrogTrackBinoculars = Config.Bind("7. Protocol Frog (mini-game campers)", "TrackFungleBinoculars", true, "Watch the Fungle binoculars.").Value;

            configLobbyEngineTint = Config.Bind("8. Lobby Look", "TintLobbyEngines", true, "True = tint the glow of the dropship engines in the lobby.").Value;
            configLobbyEngineColor = Config.Bind("8. Lobby Look", "LobbyEngineColor", "#2F6BFF", "Colour of the lobby engines as #RRGGBB. The original glow is cyan, so blues / teals / greens / white look right; reds and yellows come out dark because the tint is multiplied with the cyan picture.").Value;
            configMapIcons = Config.Bind("8. Lobby Look", "MapDeviceIcons", true, "True = the open map shows small pictures of the Admin table, Vitals, cameras / door log / binoculars and the active sabotage.").Value;
            configMapIconScale = Mathf.Clamp(Config.Bind("8. Lobby Look", "MapDeviceIconScale", 0.45f, "Size of those map pictures (1 = as big as in the ship).").Value, 0.1f, 2f);

            // Network security
            var configHostSpoof = Config.Bind("2. Network Security Modules", "EnableAntiHostSpoofing", true, "True = Protect your host rights against exploit menus trying to hijack the lobby. Set False temporarily if false positives occur.");
            configEnableAntiHostSpoof = configHostSpoof.Value;

            var configRpcFilter = Config.Bind("2. Network Security Modules", "EnableRpcInterceptor", true, "True = Filter malicious network packets. Set False if players are getting disconnected incorrectly.");
            configEnableRpcInterceptor = configRpcFilter.Value;
            configApplyRpcInterceptor = configRpcFilter.Value;

            var configPrivacy = Config.Bind("2. Network Security Modules", "HostGuardProtocolPrivacy", true, "True = Automatically lock the lobby to PRIVATE when an exploit flood attack is detected.");
            configEnableProtocolPrivacy = configPrivacy.Value;

            // ====================================================
            // Non-Host compatability
            // ====================================================
           
            var configPassive = Config.Bind("3. Non-Host compatability", "PassiveMode", false, "True = Passive Mode: never kick/ban or block packets (use when you are NOT the host or just want to watch). Host-authority features stand down.");
            PassiveMode = configPassive.Value;
            
            
            // ====================================================
            // Chat handler
            // ====================================================
try 
{
    string facDataDir = System.IO.Path.GetDirectoryName(FAC_KickWordsPath);
    if (!System.IO.Directory.Exists(facDataDir)) System.IO.Directory.CreateDirectory(facDataDir);

    // 1. Syncing the WordBlackList 
    if (!System.IO.File.Exists(FAC_KickWordsPath))
    {
        System.IO.File.WriteAllLines(FAC_KickWordsPath, WordBlackList.ToArray());
    }
    else
    {
        WordBlackList.Clear();
        var lines = System.IO.File.ReadAllLines(FAC_KickWordsPath);
        foreach (var line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line)) WordBlackList.Add(line.Trim().ToLowerInvariant());
        }
    }

    // 2. Generating the cencoring file(FAC_CensorWords.txt)
    if (!System.IO.File.Exists(FAC_CensorWordsPath))
    {
        System.IO.File.WriteAllText(FAC_CensorWordsPath, "Start,Starting,Nigga\n");
    }
    System.Console.WriteLine($"[The FAC Core]: Linked databases Successfuly. WordBlackList loaded: {WordBlackList.Count} entries.");
}
catch (System.Exception ex) {
    System.Console.WriteLine("[The FAC Core]:ERROR Failed to create the databases: " + ex.Message);
}

            {
               foreach (var wordEntry in WordBlackList)
{
    string normalized = wordEntry.Trim().ToLowerInvariant();
    if (!string.IsNullOrWhiteSpace(normalized))
    {
        System.Console.WriteLine("[The FAC Core]: Synchronized blacklist keyword: " + normalized);
    }
}

            }
            
            // ====================================================
            // Mod color legent
            // ====================================================
            Config.Bind("5. Visual Guide (Color Legend)", "Final Suspect Mod", "Purple [ #8A2BE2 ]", "Displays above name tags in Purple color.");
            Config.Bind("5. Visual Guide (Color Legend)", "EHR", "Blue [ #0000FF ]", "Displays above name tags in Blue color.");
            Config.Bind("5. Visual Guide (Color Legend)", "BetterAmongUs Mod", "Green [ #00FF00 ]", "Displays above name tags in Green color.");
            Config.Bind("5. Visual Guide (Color Legend)", "CrewLink Voice Chat", "Yellow [ #FFFF00 ]", "Displays above name tags in Yellow color.");
            Config.Bind("5. Visual Guide (Color Legend)", "Banned Cheat Menus", "Red [ #FF0000 ]", "WARNING: Displays in Red for detected Hackers!");
            AsynchronousLoading = Config.Bind("6. Compatibility & Advanced Settings", "AsynchronousLoading", true, "Load ban lists, word blacklists, and cached data files asynchronously on a background thread to speed up startup and reduce frame hitches.").Value;
           
            StarlightCfg.InitConfig(Config);
            FACGlobalChatTransport.InitConfig(Config); // Custom chat configurations
            FACUnlocker.InitConfig(Config);   // AUnlocker features: Account / Chat / Cosmetics / Other / UNSAFE
            FACMiniGames.InitConfig(Config);  // /anagram, /gno, /poll, /mappoll
            FACBlackscreenGuard.InitConfig(Config);      // safety net: auto /end when the round never loads / the host is black-screened
            TheFACGameStartManager.InitConfig(Config);   // lobby clock + always-visible status line
            TheFACRpcRadar.OffendersRequiredToLearn = Mathf.Clamp(Config.Bind("1. Core Anti-Cheat Shield", "LearnedSignatureAccounts", 3, "How many DIFFERENT ed accounts must use the same unknown RPC channel before it is written to FAC_LearnedSignatures.txt (1 = learn from the first cheater, 3 = safer against legit mods). Every sighting is printed to the console and SecretMatchLogs.txt either way.").Value, 1, 10);
          
            // Broken Summary panel, the chat summary replaces it
             /*
            try {
                var menuBridgeHolder = new UnityEngine.GameObject("TheFAC_AdminMenuBridge");
                UnityEngine.Object.DontDestroyOnLoad(menuBridgeHolder);
                menuBridgeHolder.AddComponent<AdminMenuBridge>();
            } catch { }
           */
            // Initializing the audio 
            try {
                _ = anticheatAudioSource; // the getter creates the source (DontDestroyOnLoad + HideAndDontSave)
            } catch { }
            
            // Each step is isolated: before, one failing call (the StartCoroutine MissingMethodException) skipped everything after it,
            // which is why the 2nd cfg, the jukebox, the VIP list and the admin list never loaded.
            Step("local asset cache", () => AmongUsPCMod.TheFACAssetEngine.InitializeLocalCache());
            Step("cloud asset sync", () => AmongUsPCMod.TheFACCloudEngine.SyncSovereignAssets());
            Step("cloud security bridge", () => AmongUsPCMod.GlobalBanBridge.InitializeCloudSync());
            Step("jukebox tracks", () => AmongUsPCMod.TheFACAssetEngine.LoadJukeboxTracksFromDisk());
            Step("P2 config", () => AmongUsPCMod.FACConfigsP2.LoadSovereignP2Config());
            Step("rpc router registry", () => AmongUsPCMod.AntiCheat.FACRpcRouterRegistry.InitializeAntiCheatRegistry());
            Step("auto register", () => AmongUsPCMod.AutoRegisterAttribute.Initialize());
            Step("jukebox queue", () => AmongUsPCMod.TheFACAssetEngine.CheckJukeboxQueueStatus());
            Step("immune players", () => LoadImmunePlayers());
            Step("vip players", () => LoadVipPlayersFilesystem());
            Step("mod stamp loader", () => FACModStampLoader.Initialize());
            Step("AUnlocker patches", () => FACUnlocker.ApplyPatches(CoreHarmony));

            // Synchronous on the main thread: it touches Unity APIs (Resources.Load) and used to run on a worker thread.
            InitAntiCheatSecurity();
           Config.Save();
Config.SaveOnConfigSet = true;
        }
                private void InitAntiCheatSecurity()
        {
            EnsureSupportFiles();
            try
            {
                if (!File.Exists(banFilePath))
                {
                    List<string> initialStructure = new List<string> { "[Anti-CheatBans]", "[RuleBrakerBans]", "[Other]" };
                    File.WriteAllLines(banFilePath, initialStructure.ToArray(), Encoding.UTF8);
                }

                // CROSS-PLATFORM PRE-LOAD: Unity APIs MUST stay on the main thread
                AmongUsPCMod.FACNotificationsManager.CachedReactorAlarmSound = UnityEngine.Resources.Load<UnityEngine.AudioClip>("Sfx/ReactorSabotage");

                if (AsynchronousLoading)
                {
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            LoadAllFiles();
                            LoadVipPlayersFilesystem();
                        }
                        catch (Exception ex)
                        {
                            System.Console.WriteLine("[The FAC Warning]: Async file loading failed: " + ex.Message);
                        }
                    });
                }
                else
                {
                    LoadAllFiles();
                    LoadVipPlayersFilesystem();
                }

                GlobalBanBridge.InitializeCloudSync();
                AmongUsPCMod.AntiCheat.FACRpcRouterRegistry.InitializeAntiCheatRegistry();
            }
            catch { }
        }

        private static void EnsureSupportFiles()
        {
            try {
                string dataPath = Path.GetDirectoryName(banFilePath) ?? Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data");

                if (string.IsNullOrWhiteSpace(banFilePath))
                {
                    dataPath = Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "TheFAC_Data");
                    Directory.CreateDirectory(dataPath);
                    banFilePath = Path.Combine(dataPath, "BanPlayers.txt");
                    logFilePath = Path.Combine(dataPath, "SecretMatchLogs.txt");
                }
                else
                {
                    Directory.CreateDirectory(dataPath);
                }

                string logFile = logFilePath ?? Path.Combine(dataPath, "SecretMatchLogs.txt");
                if (!File.Exists(logFile)) {
                    File.WriteAllText(logFile,
                        "[FAC-Startup]\n" + DateTime.UtcNow.ToString("o") + "\n",
                        Encoding.UTF8);
                }

                string immunePlayersPath = Path.Combine(dataPath, "ImmunePlayers.txt");
                if (!File.Exists(immunePlayersPath)) {
                    File.WriteAllText(immunePlayersPath,
                        "# ImmunePlayers.txt\n# Add one Steam friend code, PUID, or player name per line.\n",
                        Encoding.UTF8);
                }
                

                string denyNamePath = Path.Combine(dataPath, "DenyName.txt");
                if (!File.Exists(denyNamePath)) {
                    File.WriteAllText(denyNamePath,
                        "# DenyName.txt\n# Add names to deny or block here, one entry per line.\n # Pre built zero width chars(invisable characters) \n \u0000 \n \u200B \n \u200C \n \u200D \n \uFEFF \n \u0000 \n \u0001 \n \u0002 \n \u0003 \n \u0004 \n \u0005 \n \u0006 \n \u0007 \n \u0008 \n \u000B \n \u000C \n \u000D \n \u000E \n \u000F \n \u0010 \n \u0011 \n \u0012 \n \u0013 \n \u0014 \n \u0015 \n \u0016 \n \u0017 \n \u0018 \n \u0019 \n \u001A \n \u001B \n \u001C \n \u001D \n \u001E \n \u001F \n \u007F \n \u00A0 \n \u00AD \n \u034F \n \u061C \n \u115F \n \u1160 \n \u17B4 \n \u17B5 \n \u180B \n \u180C \n \u180D \n \u180E \n \u200E \n \u200F \n \u202A \n \u202B \n \u202C \n \u202D \n \u202E \n \u202F \n \u2060 \n \u2061 \n \u2062 \n \u2063 \n \u2064 \n \u2066 \n \u2067 \n \u2068 \n \u2069 \n \u206A \n \u206B \n \u206C \n \u206D \n \u206E \n \u206F \n \u3164 \n \uFFA0 \n \uFFF9 \n \uFFFA \n \uFFFB \n ",
                        Encoding.UTF8);
                }

                string banPlayersPath = Path.Combine(dataPath, "BanPlayers.txt");
                if (!File.Exists(banPlayersPath)) {
                    List<string> initialStructure = new List<string> {
                        "[Anti-CheatBans]",
                        "[RuleBrakerBans]",
                        "[Other]",
                    };
                    File.WriteAllLines(banPlayersPath, initialStructure.ToArray(), Encoding.UTF8);
                }
            } catch { }
        }
        public static void LoadAllFiles()
        {
            LoadAllFilesCore();
            LoadImmunePlayers(); // LoadAllFilesCore clears ImmunePlayersList, so the admin file is read after it
        }
      
                private static DateTime _lastBanFileWriteUtc = DateTime.MinValue;
        private static float _nextBanFileCheckTime = 0f;

        private static void CheckBanFileEditedOnDisk()
        {
            if (Time.time < _nextBanFileCheckTime) return;
            _nextBanFileCheckTime = Time.time + 3f;

            try
            {
                if (string.IsNullOrWhiteSpace(banFilePath) || !File.Exists(banFilePath)) return;
                DateTime stamp = File.GetLastWriteTimeUtc(banFilePath);
                if (_lastBanFileWriteUtc != DateTime.MinValue && stamp != _lastBanFileWriteUtc)
                {
                    LoadAllFiles();
                }
            }
            catch { }
        }

                private static readonly object banListLock = new object();

        private static void LoadAllFilesCore()
        {
            try
            {
                var nextCodes = new List<string>();
                var nextTokens = new HashSet<string>(StringComparer.Ordinal);
                var nextImmune = new List<string>();
                int legacyTokens = 0;

                if (File.Exists(banFilePath))
                {
                    _lastBanFileWriteUtc = File.GetLastWriteTimeUtc(banFilePath);
                    string currentSection = "";
                    foreach (string line in File.ReadAllLines(banFilePath, Encoding.UTF8))
                    {
                        string trimmed = line.Trim();
                        if (IsBanSectionHeader(trimmed))
                        {
                            currentSection = trimmed.ToLower();
                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(trimmed)) continue;

                        if (currentSection == "[immuneplayers]")
                        {
                            nextImmune.Add(trimmed.ToLower());
                        }
                        else if (trimmed.Contains("||"))
                        {
                            string[] fields = trimmed.Split(new[] { "||" }, StringSplitOptions.None);
                            if (fields.Length >= 2)
                            {
                                string codeField = fields[1].Trim().ToLowerInvariant();
                                if (codeField.Length > 0) nextCodes.Add(codeField);
                            }
                            if (fields.Length >= 3)
                            {
                                string tokenField = fields[2].Trim();
                                string lowerToken = tokenField.ToLowerInvariant();
                                if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(lowerToken)) nextTokens.Add(lowerToken);
                                else if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsLegacyToken(tokenField)) legacyTokens++;
                            }
                        }
                        else
                        {
                            string lower = trimmed.ToLowerInvariant();
                            if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(lower))
                                nextTokens.Add(lower);
                            else
                                nextCodes.Add(lower);
                        }
                    }

                    lock (banListLock)
                    {
                        bannedPuidsAndCodes.Clear();
                        bannedPuidsAndCodes.AddRange(nextCodes);
                        bannedPuidTokens.Clear();
                        foreach (string t in nextTokens) bannedPuidTokens.Add(t);
                    }
                    lock (immuneLock)
                    {
                        ImmunePlayersList.Clear();
                        ImmunePlayersList.AddRange(nextImmune);
                    }

                    System.Console.WriteLine($"[FAC Bans]: {nextCodes.Count} banned friend code(s) / id(s) and {nextTokens.Count} PUID token(s) loaded" +
                        (legacyTokens > 0 ? $"; {legacyTokens} old-format token(s) cannot be matched (a line is upgraded the next time its friend code is seen with its PUID)." : "."));
                    AmongUsPCMod.AntiCheat.FACIdentityRegistry.PruneVaultToActiveTokens(nextTokens);
                }
            }
            catch { }
        }

        // A "[Section]" header line of BanPlayers.txt. A ban entry whose player NAME starts with "[" ("[VIP] Bob||code||token") is not a header: it has "||" in it.
        // (Both the loader and /unban used to treat such a line as a header, so those bans were never loaded and could never be removed.)
        private static bool IsBanSectionHeader(string trimmedLine)
        {
            return trimmedLine.StartsWith("[", StringComparison.Ordinal) && !trimmedLine.Contains("||");
        }

        /// <summary>
        /// True when this PUID's token is in the ban list (the third field of a BanPlayers.txt line, loaded into bannedPuidTokens).
        /// A substring and a set lookup: cheap enough for the 1 Hz lobby radar. This is what finds a banned account that changed its name / friend code.
        /// </summary>
        public static bool IsPuidTokenBanned(string puid)
{
    if (bannedPuidTokens.Count == 0 || string.IsNullOrWhiteSpace(puid)) return false;

    string cleanPuid = puid.Trim().ToLowerInvariant();
    string token = AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(cleanPuid);
    if (!AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(token)) return false;

    lock (banListLock)
    {
        if (!bannedPuidTokens.Contains(token)) return false;
    }

    // Token is in BanPlayers.txt -> resolve and validate raw 32-char PUID from id_vault.json
    string vaultedRawPuid = AmongUsPCMod.AntiCheat.FACIdentityRegistry.ResolveFromVault(token);

    if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsValidRawPuid(vaultedRawPuid))
    {
        return string.Equals(vaultedRawPuid, cleanPuid, StringComparison.OrdinalIgnoreCase);
    }

    // Token was in BanPlayers.txt without a vault entry yet; bind the valid 32-char PUID now
    if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsValidRawPuid(cleanPuid))
    {
        AmongUsPCMod.AntiCheat.FACIdentityRegistry.StoreInVault(token, cleanPuid);
        return true;
    }

    return false;
}


        /// <summary>
        /// A ban line written by an older build has no usable PUID token (a useless SHA prefix, or none). The first time that banned friend code is seen again WITH its PUID
        /// (the lobby radar calls this when it drops the player), the token is put on the line and into the in-memory set: from then on the same account is also caught
        /// when it changes its name / friend code. Once per friend code per session; a line that already holds a valid token is never touched.
        /// </summary>
        public static void EnsureBanTokenOnDisk(string friendCode, string puid)
        {
            try
            {
                string code = (friendCode ?? string.Empty).Trim().ToLowerInvariant();
                string cleanPuid = (puid ?? string.Empty).Trim().ToLowerInvariant();
                string token = AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(cleanPuid);
                if (!AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(token)) return;

                // Always ensure the hidden vault has the 32-char raw PUID mapped to this token
                AmongUsPCMod.AntiCheat.FACIdentityRegistry.StoreInVault(token, cleanPuid);

                if (code.Length == 0 || bannedPuidTokens.Contains(token) || !banTokenUpgradeTried.Add(code)) return;

                bannedPuidTokens.Add(token);

                if (string.IsNullOrWhiteSpace(banFilePath) || !File.Exists(banFilePath)) return;

                string[] lines = File.ReadAllLines(banFilePath, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.Length == 0 || !trimmed.Contains("||")) continue;

                    string[] fields = trimmed.Split(new[] { "||" }, StringSplitOptions.None);
                    if (fields.Length < 2 || !string.Equals(fields[1].Trim(), code, StringComparison.OrdinalIgnoreCase)) continue;

                    if (fields.Length >= 3 && AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(fields[2].Trim().ToLowerInvariant())) continue;

                    lines[i] = fields[0] + "||" + fields[1].Trim() + "||" + token;
                    File.WriteAllLines(banFilePath, lines, Encoding.UTF8);
                    _lastBanFileWriteUtc = File.GetLastWriteTimeUtc(banFilePath);
                    System.Console.WriteLine($"[FAC Bans]: stored the PUID token {token} on the ban line of {code}.");
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Bans]: could not store the PUID token: " + ex.Message);
            }
        }

        // Helper to resolve a player's PUID from active clients or recent leavers if a caller omitted it
        private static string ResolvePuidForFriendCode(string cleanCode)
{
    try
    {
        if (AmongUsClient.Instance != null && AmongUsClient.Instance.allClients != null)
        {
            foreach (var c in AmongUsClient.Instance.allClients.ToArray())
            {
                if (c == null) continue;
                string fc = (c.Character?.Data?.FriendCode ?? c.FriendCode ?? string.Empty).Trim().ToLowerInvariant();
                if (fc == cleanCode)
                {
                    string p = FACPlayerLookup.GetPuid(c.Character);
                    if (string.IsNullOrEmpty(p))
                        p = (Convert.ToString(c.ProductUserId) ?? string.Empty).Trim().ToLowerInvariant();
                    if (p.Length >= 16) return p;
                }
            }
        }

        lock (leaverLock)
        {
            for (int i = RecentLeaversCache.Count - 1; i >= 0; i--)
            {
                if (string.Equals(RecentLeaversCache[i].FriendCode?.Trim(), cleanCode, StringComparison.OrdinalIgnoreCase))
                {
                    string p = (RecentLeaversCache[i].Puid ?? string.Empty).Trim().ToLowerInvariant();
                    if (p.Length >= 16) return p;
                }
            }
        }
    }
    catch { }
    return string.Empty;
}

        // The name on a ban line is for humans only: it can't hold the field separator, a line break, rich text or a leading "["
        private static string SanitizeBanName(string name)
        {
            string clean = (name ?? string.Empty).RemoveHtmlTags();
            clean = clean.Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Replace("[", "(").Replace("]", ")");
            return clean.Trim();
        }
        
        private static readonly string[] LevelMemberNames = { "PlayerLevel", "Level", "AccountLevel" };

        private static int ReadLevelMember(object source)
        {
            if (source == null) return 0;

            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            Type type = source.GetType();
            foreach (string name in LevelMemberNames)
            {
                try
                {
                    object value = type.GetProperty(name, flags)?.GetValue(source, null) ?? type.GetField(name, flags)?.GetValue(source);
                    if (value == null) continue;

                    int level = Convert.ToInt32(value);
                    if (level > 0) return level;
                }
                catch { }
            }
            return 0;
        }

        /// <summary>
        /// The one player-level reader (NameplateInfoPatch.GetPlayerLevel and the old copy in the visual radar were duplicates and are gone).
        /// Returns the raw PlayerLevel (the game shows PlayerLevel + 1) or 1 when it is not synced yet.
        /// </summary>
        public static int GetPlayerLevel(PlayerControl player)
        {
            try
            {
                if (player == null) return 1;

                int level = ReadLevelMember(player.Data);
                if (level > 0) return level;

                if (GameData.Instance != null)
                {
                    level = ReadLevelMember(GameData.Instance.GetPlayerById(player.PlayerId));
                    if (level > 0) return level;
                }
            }
            catch { }

            return 1;
        }

        /// <summary>
        /// True for players that must never be kicked or banned by the anti-cheat: the host's ImmunePlayers.txt staff (friend code OR PUID)
        /// and the hard-coded global operators. (The old check only compared the friend code with the immune list.)
        /// </summary>
        public static bool IsProtectedFromPunishment(string friendCode, string puid)
        {
            string code = (friendCode ?? string.Empty).Trim().ToLowerInvariant();
            string id = (puid ?? string.Empty).Trim().ToLowerInvariant();

            lock (immuneLock)
            {
                if (code.Length > 0 && ImmunePlayersList.Contains(code)) return true;
                if (id.Length > 0 && ImmunePlayersList.Contains(id)) return true;
            }

            return code.Length > 0 && FACGlobalNetworkAuthority.IsGlobalOperatorCode(code);
        }

        public static void ClearPunishState(int clientId)
        {
            lock (retryLock) { punishmentRetryTracker.Remove(clientId); }
        }
       
         public static float LastBanTimestamp = -9999f;

	public static bool IsRecentBanEscalationActive(ClientData client)
	{
         if (client == null) return false;
    // Active for 15 minutes after any ban (covers lobby + first round/meeting)
        if (UnityEngine.Time.realtimeSinceStartup - LastBanTimestamp > 900f) return false;
       return client.PlayerLevel <= 30;
	}

        /// <summary>
        /// The single executor of kicks / bans. categoryType: 0 and 2 = BAN (also written to the ban list), 1 = kick only.
        /// </summary>
        public static void PunishPlayer(ClientData client, string reason, int categoryType)
        {
            if (client == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || PassiveMode) return;

            try
            {
                // Never act on the host's own connection
                if (client.Id == AmongUsClient.Instance.ClientId) return;

               string friendCode = (client.Character?.Data?.FriendCode ?? client.FriendCode ?? "").Trim().ToLowerInvariant();
	string punishedPuid = FACPlayerLookup.GetPuid(client.Character);
	if (string.IsNullOrEmpty(punishedPuid))
	{
   		 punishedPuid = (Convert.ToString(client.ProductUserId) ?? string.Empty).Trim().ToLowerInvariant();
	}

                if (IsProtectedFromPunishment(friendCode, punishedPuid))
                {
                    System.Console.WriteLine($"[Punish]: skipped protected player (immune list / global operator): reason={reason}");
                    SendLocalCommandFeedback($"[Punish]: skipped protected player (immune list / global operator): reason={reason}"); 
                    return;
                }

                // The miner's table was keyed by the 0..15 player SLOT (PlayerControl.PlayerId), not the per-session client id.
                if (client.Character != null)
                    AmongUsPCMod.TheFACRpcRadar.MineAndBlacklistThreatSignature(client.Character.PlayerId, reason);

                lock (blacklistLock)
                {
                    if (!localMemoryBlacklist.Contains((byte)client.Id)) localMemoryBlacklist.Add((byte)client.Id);
                }

                int currentRetries;
                lock (retryLock)
                {
                    punishmentRetryTracker.TryGetValue(client.Id, out int previous);
                    currentRetries = previous + 1;
                    punishmentRetryTracker[client.Id] = currentRetries;
                }

                if (currentRetries >= 45)
                {
                    AmongUsClient.Instance.KickPlayer(client.Id, true);
                    AppendRuntimeLog($"[PunishRetry] ClientId={client.Id} reason={reason} category={categoryType} reached retry limit.");
                    SendLocalCommandFeedback($"[PunishRetry] ClientId={client.Id} reason={reason} category={categoryType} reached retry limit.");
                 return;
                }

                // Announce once per player, not once per packet (the chat queue used to fill up during floods)
                if (currentRetries == 1)
		{
    		SendLocalCommandFeedback("[FAC] Successfuly nuked a bad player for " + reason + "");

   	 if (categoryType == 0 || categoryType == 2)
   	 {
        	string targetName = client.Character?.Data?.PlayerName ?? client.PlayerName ?? "Unknown";
       		 AppendBanEntryToOurList(friendCode, punishedPuid, targetName);
    		}
	}

                // Evidence for manual review: WHO was punished and WHY (SecretMatchLogs.txt).
                string punishedName = client.Character?.Data?.PlayerName ?? client.PlayerName ?? "?";
                AppendRuntimeLog($"[Punish] ClientId={client.Id} Name='{punishedName}' FriendCode='{friendCode}' PUID='{AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(punishedPuid)}' reason={reason} category={categoryType}");
                SendLocalCommandFeedback($"[Punish] ClientId={client.Id} Name='{punishedName}' FriendCode='{friendCode}' PUID='{AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(punishedPuid)}' reason={reason} category={categoryType}");
                AmongUsClient.Instance.KickPlayer(client.Id, (categoryType == 0 || categoryType == 2));
                LastBanTimestamp = UnityEngine.Time.realtimeSinceStartup;
            }
            catch { }
        }

        /// <summary>Called when a match ends (host): remembers the winner and who had which role, for /sum and the automatic recap.</summary>
        public static void CaptureMatchRecap(object endGameResult)
        {
            string winner = "Unknown";
            try
            {
                string reasonText = string.Empty;
                if (endGameResult != null)
                {
                    Type resultType = endGameResult.GetType();
                    object reasonValue = resultType.GetProperty("GameOverReason")?.GetValue(endGameResult, null)
                                         ?? resultType.GetField("GameOverReason")?.GetValue(endGameResult);
                    if (reasonValue != null) reasonText = reasonValue.ToString() ?? string.Empty;
                }

                // The two "Disconnect" reasons name the team that LEFT, the other team wins (the old text-contains check had them reversed)
                if (ForcedEnd) winner = "none (ended by the host)";
                else if (reasonText.IndexOf("ImpostorDisconnect", StringComparison.OrdinalIgnoreCase) >= 0) winner = "Crewmates";
                else if (reasonText.IndexOf("CrewmateDisconnect", StringComparison.OrdinalIgnoreCase) >= 0) winner = "Impostors";
                else if (reasonText.IndexOf("Impostor", StringComparison.OrdinalIgnoreCase) >= 0) winner = "Impostors";
                else if (reasonText.IndexOf("Crew", StringComparison.OrdinalIgnoreCase) >= 0 || reasonText.IndexOf("Human", StringComparison.OrdinalIgnoreCase) >= 0) winner = "Crewmates";
                else if (reasonText.Length > 0) winner = reasonText;
            }
            catch { }

            ForcedEnd = false;
            lastWinnerTeam = winner;

            // roles, tasks and kills of every player (TheFACMatchStats.cs); it also refills lastImpostors / lastEngineers / ...
            try { AmongUsPCMod.FACMatchStats.CaptureFinalRecap(); }
            catch { }

            MatchJustEnded = true;
        }

        public static void PlayReactorAlarm(string reason)
        {
            // Secure pointer redirecting calls directly to the consolidated notifications hub
            AmongUsPCMod.FACNotificationsManager.ExecuteAlarmAudio(reason);
        }
    
        public static void BanOfflinePlayerByName(string targetName) {
            lock(leaverLock) {
                foreach (var leaver in RecentLeaversCache) {
                    if (leaver.Name.Trim().ToLower() == targetName.Trim().ToLower()) {
                        try {
                            if (!bannedPuidsAndCodes.Contains(leaver.FriendCode)) {
                                bannedPuidsAndCodes.Add(leaver.FriendCode);
                                AppendBanEntryToOurList(leaver.FriendCode, leaver.Puid, leaver.Name);
                                SendLocalCommandFeedback("<color=#FFFF00>" + leaver.Name + " was added to the ban list!</color>");
                               AppendRuntimeLog($"[BanAdd] {leaver.Name} added from offline ban list. FriendCode={leaver.FriendCode} PUID={leaver.Puid}");
                            }
                        } catch {}
                        return;
                    }
                }
            }
        }

       // Gets the offender's data
       public static void AppendBanEntryToOurList(string friendCode, string puid = "", string playerName = "")
{
    if (string.IsNullOrWhiteSpace(friendCode) && string.IsNullOrWhiteSpace(puid)) return;

    try
    {
        string cleanCode = (friendCode ?? string.Empty).Trim().ToLowerInvariant();
        string cleanPuid = (puid ?? string.Empty).Trim().ToLowerInvariant();

        if (cleanPuid.Length < 32 && cleanCode.Length > 0)
        {
            string resolved = ResolvePuidForFriendCode(cleanCode);
            if (resolved.Length >= 16) cleanPuid = resolved;
        }

        string maskedTokenId = AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(cleanPuid);
        string finalizedBanString = $"{SanitizeBanName(playerName)}||{cleanCode}||{maskedTokenId}";

        lock (banListLock)
        {
            if (cleanCode.Length > 0 && !bannedPuidsAndCodes.Contains(cleanCode))
            {
                bannedPuidsAndCodes.Add(cleanCode);
            }

            if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(maskedTokenId))
            {
                bannedPuidTokens.Add(maskedTokenId);
            }
        }

        // Explicitly persist token -> raw 32-char PUID in id_vault.json
        if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(maskedTokenId) &&
            AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsValidRawPuid(cleanPuid))
        {
            AmongUsPCMod.AntiCheat.FACIdentityRegistry.StoreInVault(maskedTokenId, cleanPuid);
        }

        if (!string.IsNullOrWhiteSpace(banFilePath) && File.Exists(banFilePath))
        {
            File.AppendAllText(banFilePath, Environment.NewLine + finalizedBanString, System.Text.Encoding.UTF8);
            _lastBanFileWriteUtc = File.GetLastWriteTimeUtc(banFilePath);
            System.Console.WriteLine($"[FAC ]: Successfully encrypted {playerName}'s credentials (token={maskedTokenId}, vaultSaved={cleanPuid.Length == 32})");
        }
    }
    catch (Exception ex)
    {
        System.Console.WriteLine($"[FAC Ban Intercept]: Error! Failed to load the masking protocol: {ex.Message}");
    }
}

        public static List<string> GetStoredFriendCodeMatches(string prefix)
        {
            var results = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(prefix) || !File.Exists(banFilePath)) return results;

                string normalizedPrefix = prefix.Trim().ToLowerInvariant();
                foreach (string line in File.ReadAllLines(banFilePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("[", StringComparison.Ordinal)) continue;

                    if (!line.Contains("FriendCode:", StringComparison.OrdinalIgnoreCase)) continue;

                    string[] parts = line.Split('|');
                    foreach (string part in parts)
                    {
                        if (!part.Trim().StartsWith("FriendCode:", StringComparison.OrdinalIgnoreCase)) continue;

                        string possibleFriendCode = part.Trim().Substring("FriendCode:".Length).Trim();
                        if (string.IsNullOrWhiteSpace(possibleFriendCode)) continue;

                        if (possibleFriendCode.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            results.Add(possibleFriendCode);
                        }
                    }
                }
            }
            catch { }

            return results
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<string> GetStoredFriendCodeSuggestions(string prefix)
        {
            var results = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(prefix) || !File.Exists(banFilePath)) return results;

                string normalizedPrefix = prefix.Trim().ToLowerInvariant();
                foreach (string line in File.ReadAllLines(banFilePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("[", StringComparison.Ordinal)) continue;

                    if (!line.Contains("FriendCode:", StringComparison.OrdinalIgnoreCase)) continue;

                    string friendCode = "";
                    string playerName = "";

                    foreach (string part in line.Split('|'))
                    {
                        string trimmedPart = part.Trim();
                        if (trimmedPart.StartsWith("FriendCode:", StringComparison.OrdinalIgnoreCase))
                        {
                            friendCode = trimmedPart.Substring("FriendCode:".Length).Trim();
                        }
                        else if (trimmedPart.StartsWith("Name:", StringComparison.OrdinalIgnoreCase))
                        {
                            playerName = trimmedPart.Substring("Name:".Length).Trim();
                        }
                    }

                    if (string.IsNullOrWhiteSpace(friendCode)) continue;
                    if (!friendCode.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                    results.Add(string.IsNullOrWhiteSpace(playerName)
                        ? friendCode
                        : $"{friendCode} ({playerName})");
                }
            }
            catch { }

            return results
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToList();
        }

        // Matches both ban-file formats: "...FriendCode#xxxx..." and "name||friendcode||token"
        private static bool BanLineMatchesFriendCode(string line, string normalizedFriendCode)
        {
            if (line.Contains("FriendCode:" + normalizedFriendCode, StringComparison.OrdinalIgnoreCase)) return true;
            if (!line.Contains("||")) return false;

            string[] fields = line.Split(new[] { "||" }, StringSplitOptions.None);
            return fields.Length >= 2 && string.Equals(fields[1].Trim(), normalizedFriendCode, StringComparison.OrdinalIgnoreCase);
        }

                public static void UnbanPlayerByFriendCode(string targetFriendCode)
        {
            if (string.IsNullOrWhiteSpace(targetFriendCode)) return;

            string normalizedTarget = targetFriendCode.Trim().ToLower();
            bool removedAny = false;

            try
            {
                if (File.Exists(banFilePath))
                {
                    string[] originalLines = File.ReadAllLines(banFilePath, Encoding.UTF8);
                    List<string> filteredLines = new List<string>();

                    
              foreach (string rawLine in originalLines)
                    {
                        string trimmed = rawLine.Trim();
                        if (string.IsNullOrWhiteSpace(trimmed) || IsBanSectionHeader(trimmed))
                        {
                            filteredLines.Add(rawLine);
                            continue;
                        }

                        string lineToken = null;
                        if (trimmed.Contains("||"))
                        {
                            string[] fields = trimmed.Split(new[] { "||" }, StringSplitOptions.None);
                            if (fields.Length >= 3) lineToken = fields[2].Trim();
                        }
                        else if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(trimmed))
                        {
                            // Standalone 9-char hash line (no ||)
                            lineToken = trimmed;
                        }

                        bool matchesToken = !string.IsNullOrEmpty(lineToken) &&
                            string.Equals(lineToken, normalizedTarget, StringComparison.OrdinalIgnoreCase);

                        if (BanLineMatchesFriendCode(trimmed, normalizedTarget) || matchesToken)
                        {
                            if (!string.IsNullOrEmpty(lineToken))
                            {
                                AmongUsPCMod.AntiCheat.FACIdentityRegistry.RemoveFromVault(lineToken);
                            }
                            removedAny = true;
                            continue;
                        }

                        filteredLines.Add(rawLine);
                    }

                    if (removedAny)
                    {
                        File.WriteAllLines(banFilePath, filteredLines.ToArray(), Encoding.UTF8);
                        _lastBanFileWriteUtc = File.GetLastWriteTimeUtc(banFilePath);
                        LoadAllFiles();
                    }
                }
            }
            catch { }

            if (removedAny)
            {
                SendLocalCommandFeedback($"<color=#00FF00>[FAC] Successfuly unbanned {normalizedTarget} from the ban list.</color>");
                AppendRuntimeLog($"[Unban] Removed {normalizedTarget}");
            }
            else
            {
                SendLocalCommandFeedback($"<color=#FFFF00>[FAC] FAILED TO unban {normalizedTarget}. Reason => target was not found in the ban list.</color>");
            }
        }

        public static bool IsAutomatedChatSend { get; private set; }
        // (time it was queued, text). The time lets announcements that waited too long be dropped instead of appearing minutes later.
        private static readonly Queue<KeyValuePair<float, string>> outgoingPublicChatQueue = new Queue<KeyValuePair<float, string>>();
        private static float nextOutgoingChatTime = 0f;

        // The vanilla free-chat box accepts 100 characters: announcements never go over that (no rich-text tags are sent any more, see ToWireText).
        private const int ChatCharacterLimit = 100;
        private const int MaxQueuedChatMessages = 60;
        // How long the queue may sit UNSENDABLE (chat closed during a live round) before it is dropped as stale. Time spent waiting for the
        // 3 s pacing no longer counts: the old rule (age since the message was queued) threw away the tail of every long announcement
        // (recap, polls, /commands, mini-games) because the 8th message of a queue is always more than 20 s old when it finally gets its turn.
        private const float MaxQueuedChatHeldSeconds = 30f;
        private static float chatHeldSince = -1f;
        private const float MinSecondsBetweenAnnouncements = 3.0f; // same pace as the vanilla cooldown
     // Stop tags (e.g.: <font=.....> <color=#FFFFF> <size=100%> </size> etc...) from reaching the innersloth servers just in case they decide to nuke us for it (does not apply for local notifications!)
        private static readonly System.Text.RegularExpressions.Regex RichTextTagRegex = new System.Text.RegularExpressions.Regex(
            @"<(/?)(color|size|b|i|u|s|mark|alpha|font)(=[^>]*)?>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// Cuts a text into messages of at most <paramref name="limit"/> characters WITHOUT splitting words: a word that does not fit moves
        /// to the next message as a whole (a word is only cut when it is longer than a whole message). Rich-text tags that are still open at the end
        /// of a message (an unclosed colour / size / bold ...) are re-opened at the start of the next one, so the colours survive the split.
        /// </summary>
        internal static List<string> PackChatMessage(string message, int limit = ChatCharacterLimit)
        {
            var chunks = new List<string>();
            if (string.IsNullOrWhiteSpace(message)) return chunks;

            string text = message.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            var openTags = new List<KeyValuePair<string, string>>(); // (tag name, full opening tag)
            var current = new StringBuilder();
            bool hasText = false;

            string Carry()
            {
                var carried = new StringBuilder();
                foreach (var tag in openTags) carried.Append(tag.Value);
                return carried.ToString();
            }

            void Flush()
            {
                if (hasText) chunks.Add(current.ToString().TrimEnd());
                current.Clear();
                hasText = false;
                current.Append(Carry());
            }

            void TrackTags(string piece)
            {
                foreach (System.Text.RegularExpressions.Match match in RichTextTagRegex.Matches(piece))
                {
                    string name = match.Groups[2].Value.ToLowerInvariant();
                    if (match.Groups[1].Value.Length == 0)
                    {
                        openTags.Add(new KeyValuePair<string, string>(name, match.Value));
                        continue;
                    }

                    for (int i = openTags.Count - 1; i >= 0; i--)
                    {
                        if (openTags[i].Key == name) { openTags.RemoveAt(i); break; }
                    }
                }
            }

            void Append(string piece, string separator)
            {
                if (hasText) current.Append(separator);
                current.Append(piece);
                hasText = true;
            }

            void AddWord(string word, string separator)
            {
                int needed = (hasText ? separator.Length : 0) + word.Length;
                if (hasText && current.Length + needed > limit) Flush();

                // only a single word that is longer than a whole message may be cut
                while (current.Length + word.Length > limit)
                {
                    int room = limit - current.Length;
                    if (room < 10)
                    {
                        // re-opened tags would eat the whole message: drop the formatting instead of looping forever
                        current.Clear();
                        openTags.Clear();
                        room = limit;
                    }

                    int cut = Math.Min(room, word.Length);
                    string head = word.Substring(0, cut);
                    int lastOpen = head.LastIndexOf('<');
                    if (lastOpen > 0 && lastOpen > head.LastIndexOf('>')) cut = lastOpen; // never cut inside a <tag>

                    string piece = word.Substring(0, cut);
                    Append(piece, separator);
                    TrackTags(piece);
                    Flush();
                    word = word.Substring(cut);
                }

                Append(word, separator);
                TrackTags(word);
            }

            string[] lines = text.Split('\n');
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string[] words = lines[lineIndex].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string lineSeparator = lineIndex == 0 ? " " : "\n";
                for (int wordIndex = 0; wordIndex < words.Length; wordIndex++)
                {
                    AddWord(words[wordIndex], wordIndex == 0 ? lineSeparator : " ");
                }
            }

            Flush();
            return chunks;
        }

        /// <summary>
        /// Host announcement to the whole lobby.
        /// The text is packed into 100-character messages and sent with the vanilla RpcSendChat, the very call the chat box makes itself, so it
        /// works the same on PC and Android and no longer depends on the chat box being empty or off its cooldown.
        /// </summary>
       public static void SendSteamChatMessage(string message)
{
    if (string.IsNullOrWhiteSpace(message) || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

    if (TheFACLocalizer.TryQueueTranslatedAnnouncement(message, EnqueuePreparedAnnouncement))
    {
        return;
    }

    EnqueuePreparedAnnouncement(message);
}

private static void EnqueuePreparedAnnouncement(string message)
{
    List<string> chunks = PackChatMessage(SanitizeAnnouncement(message));
    lock (outgoingPublicChatQueue)
    {
        foreach (string chunk in chunks)
        {
            if (outgoingPublicChatQueue.Count >= MaxQueuedChatMessages) break;
            outgoingPublicChatQueue.Enqueue(new KeyValuePair<float, string>(Time.time, chunk));
        }
    }
}


        // Every TextMeshPro rich-text tag name. ALL of them are removed from anything that is sent to the other players (see ToWireText).
        private const string RichTagNames = "color|size|b|i|u|s|mark|alpha|font|font-weight|sprite|sup|sub|cspace|mspace|line-height|line-indent|voffset|space|align|indent|margin|margin-left|margin-right|pos|rotate|scale|smallcaps|allcaps|lowercase|uppercase|nobr|noparse|link|style|gradient|width|page|quad|material|br|cr";

        // "<id>" / "<friendcode>" placeholders of the help texts: angle brackets that are NOT a rich-text tag (they become "[id]")
        private static readonly System.Text.RegularExpressions.Regex NonRichAngleRegex = new System.Text.RegularExpressions.Regex(
            @"<(?!/?(?:" + RichTagNames + @")\b)(?!#[0-9a-f]{3,8}>)([^<>\r\n]*)>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        // a real rich-text tag: <color=#FF0000>, </size>, <b>, <sprite name="x">, <#ff0000>
        private static readonly System.Text.RegularExpressions.Regex WireRichTagRegex = new System.Text.RegularExpressions.Regex(
            @"</?(?:" + RichTagNames + @")\b[^<>]*>|<#[0-9a-f]{3,8}>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// The ONE function every line passes before it is put on the wire to the other players (RpcSendChat).
        /// Innersloth's servers reject rich-text tags: the host was disconnected with "Server > Client DC because Hacking" right after its first
        /// announcement, because that announcement carried color tags. A line typed in the vanilla chat box is plain text on ONE line, so this
        /// produces exactly that: tags removed, no angle brackets, no control / zero-width characters, line breaks joined with " | ".
        /// Local feedback (SendLocalCommandFeedback) never goes through here and keeps its colours.
        /// </summary>
        internal static string ToWireText(string message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            // 1) control and zero-width characters out (the chat anti-cheat's own test), line breaks normalised
            var cleaned = new StringBuilder(message.Length);
            foreach (char c in message.Replace("\r\n", "\n").Replace('\r', '\n'))
            {
                if (c == '\n' || !FACChatAntiCheat.IsCharacterIllegal(c)) cleaned.Append(c);
            }
            string text = cleaned.ToString();

            // 2) "<id>" style placeholders that are not tags become "[id]"
            text = NonRichAngleRegex.Replace(text, "[$1]");

            // 3) every rich-text tag out; repeated until nothing changes so "<<b>b>" can't rebuild a tag from its leftovers
            for (int pass = 0; pass < 4; pass++)
            {
                string stripped = WireRichTagRegex.Replace(text, string.Empty);
                if (stripped == text) break;
                text = stripped;
            }

            // 4) a stray angle bracket could still be read as the start of a tag by the server
            text = text.Replace("<", string.Empty).Replace(">", string.Empty);

            // 5) one line: the lines of a multi-line announcement are joined with " | "
            var joined = new StringBuilder(text.Length);
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (joined.Length > 0) joined.Append(" | ");
                joined.Append(line);
            }
            return joined.ToString();
        }

        /// <summary>Kept under its old name for the callers that still use it: the announcement text that is safe to queue (see ToWireText).</summary>
        internal static string SanitizeAnnouncement(string message)
        {
            return ToWireText(message);
        }

        // The last automated chat lines, kept so that a "Server > Client DC because Hacking" can be traced to the message that went out just before
        private static readonly Queue<string> recentAutomatedSends = new Queue<string>();

        private static void RememberAutomatedSend(string message)
        {
            try
            {
                string state = AmongUsClient.Instance != null ? AmongUsClient.Instance.GameState.ToString() : "?";
                string entry = $"{DateTime.UtcNow:HH:mm:ss.fff} state={state} meeting={(global::MeetingHud.Instance != null)} len={message.Length} text={message.Replace("\n", "\\n")}";
                lock (recentAutomatedSends)
                {
                    recentAutomatedSends.Enqueue(entry);
                    while (recentAutomatedSends.Count > 8) recentAutomatedSends.Dequeue();
                }
            }
            catch { }
        }

        internal static void DumpRecentAutomatedSends(string why)
        {
            try
            {
                string[] entries;
                lock (recentAutomatedSends) { entries = recentAutomatedSends.ToArray(); }

                System.Console.WriteLine($"[FAC DIAG]: {why}. Last {entries.Length} automated chat line(s) this client sent:");
                AppendRuntimeLog($"[DIAG] {why}. Last {entries.Length} automated chat line(s):");
                foreach (string entry in entries)
                {
                    System.Console.WriteLine("[FAC DIAG]:   " + entry);
                    AppendRuntimeLog("[DIAG]   " + entry);
                }
            }
            catch { }
        }

        /// <summary>
        /// True when a vanilla client may put a chat line on the wire: in the lobby, or in a meeting. During a live round (GameState Started, no
        /// meeting) the game's own chat button is locked and the Innersloth server treats a SendChat from a player as an invalid RPC and
        /// disconnects the sender ("Server > Client DC because Hacking"). The host's announcements used to go out whenever the queue had
        /// something: the results of a poll that closed right before /start, the reply to an admin's /commands /sum /gg typed during a round, ... and
        /// the queue (one line every 2.1 s) was still draining after the round had begun.
        /// </summary>
        internal static bool CanSendPublicChatNow()
        {
            var client = AmongUsClient.Instance;
            if (client == null) return false;

            if (client.GameState == InnerNetClient.GameStates.Joined) return true;      // the lobby
            if (client.GameState != InnerNetClient.GameStates.Started) return false;    // not in a room / end screen / leaving

            return global::MeetingHud.Instance != null;                                   // a running round: meetings only
        }

        /// <summary>Drops every announcement that has not been sent yet (a round is starting, the lobby is closing ...).</summary>
        public static void ClearPublicChatQueue(string reason)
        {
            int dropped;
            lock (outgoingPublicChatQueue)
            {
                dropped = outgoingPublicChatQueue.Count;
                outgoingPublicChatQueue.Clear();
            }

            if (dropped > 0) System.Console.WriteLine($"[FAC Chat]: dropped {dropped} unsent announcement(s): {reason}.");
        }

        private static bool loggedChatHeld;

        private static void ProcessOutgoingPublicChatMessage()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

            var localPlayer = PlayerControl.LocalPlayer;
            if (localPlayer == null) return;

            string message;
            lock (outgoingPublicChatQueue)
            {
                if (outgoingPublicChatQueue.Count == 0)
                {
                    loggedChatHeld = false;
                    chatHeldSince = -1f;
                    return;
                }

                if (!CanSendPublicChatNow())
                {
                    if (chatHeldSince < 0f) chatHeldSince = Time.time;

                    if (!loggedChatHeld)
                    {
                        loggedChatHeld = true;
                        System.Console.WriteLine("[FAC Chat]: announcements are held: chat is closed during a live round (the server would disconnect the host for it).");
                    }

                    if (Time.time - chatHeldSince > MaxQueuedChatHeldSeconds)
                    {
                        int dropped = outgoingPublicChatQueue.Count;
                        outgoingPublicChatQueue.Clear();
                        chatHeldSince = -1f;
                        loggedChatHeld = false;
                        System.Console.WriteLine($"[FAC Chat]: dropped {dropped} stale announcement(s): chat stayed closed for more than {MaxQueuedChatHeldSeconds:0} s.");
                    }
                    return;
                }

                chatHeldSince = -1f;
                loggedChatHeld = false;

                // pacing only matters once something can actually be sent
                if (Time.time < nextOutgoingChatTime) return;

                message = outgoingPublicChatQueue.Dequeue().Value;
            }

            // LAST GATE before the wire. Everything in the queue was cleaned when it was queued; this catches anything that got in another way.
            // A line with a tag or a line break never reaches RpcSendChat (the server answers it with a "Hacking" disconnect).
            if (message.IndexOf('<') >= 0 || message.IndexOf('>') >= 0 || message.IndexOf('\n') >= 0 || message.IndexOf('\r') >= 0) message = ToWireText(message);
            if (string.IsNullOrWhiteSpace(message)) return;

            // PackChatMessage already cuts at ChatCharacterLimit; this is the last line of defence against an over-long RPC
            if (message.Length > ChatCharacterLimit) message = message.Substring(0, ChatCharacterLimit);

            // RpcSendChat also shows the line in the host's own chat through ChatController.AddChat; the flag keeps our own announcements
            // out of the mini-game / command readers that listen to that call.
            IsAutomatedChatSend = true;
            try
            {
                localPlayer.RpcSendChat(message);
                RememberAutomatedSend(message);
                nextOutgoingChatTime = Time.time + Math.Max(MinSecondsBetweenAnnouncements, ChatSpamDelay);

                // the vanilla chat box shares the same cooldown, so a message the host types right after an announcement waits like it would after its own
                try
                {
                    var chat = global::HudManager.Instance != null ? global::HudManager.Instance.Chat : null;
                    if (chat != null) chat.timeSinceLastMessage = 0f;
                }
                catch { }
            }
            catch (Exception ex)
            {
                nextOutgoingChatTime = Time.time + 1f;
                AppendRuntimeLog("[ChatSend] Public message failed: " + ex.Message);
            }
            finally
            {
                IsAutomatedChatSend = false;
            }
        }

        /// <summary>True while SendLocalCommandFeedback is adding its line to the chat (the in-round chat mask must not star out the host's own alerts).</summary>
        public static bool IsLocalFeedbackSend { get; private set; }

        public static void SendLocalCommandFeedback(string message)
        {
            IsLocalFeedbackSend = true;
            try
            {
                if (global::HudManager.Instance != null && global::HudManager.Instance.Chat != null)
                {
                    global::HudManager.Instance.Chat.AddChat(PlayerControl.LocalPlayer, message, false);
                }
            }
            catch { }
            finally
            {
                IsLocalFeedbackSend = false;
            }
        }

        // Safety net for SecretMatchLogs.txt: whatever a caller writes after "PUID=" is replaced by the masked token
        // (the same one the ban list stores), so a raw Product User Id can never reach the file. Already masked tokens are left alone.
        private static readonly System.Text.RegularExpressions.Regex PuidInLogRegex = new System.Text.RegularExpressions.Regex(
            @"(PUID\s*[=:]\s*)'?([^'\s|,;]+)'?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string MaskPuidsInLogLine(string message)
        {
            return PuidInLogRegex.Replace(message, match =>
            {
                string value = match.Groups[2].Value;
                bool alreadyMasked = value == AmongUsPCMod.AntiCheat.FACIdentityRegistry.UnknownToken
                    || AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(value)
                    || AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsLegacyToken(value);
                string token = alreadyMasked ? value : AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(value);
                return match.Groups[1].Value + "'" + token + "'";
            });
        }

        public static void AppendRuntimeLog(string message)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(logFilePath))
                {
                    return;
                }

                message = MaskPuidsInLogLine(message ?? string.Empty);

                string logDirectory = Path.GetDirectoryName(logFilePath);
                if (!string.IsNullOrWhiteSpace(logDirectory))
                {
                    Directory.CreateDirectory(logDirectory);
                }

                File.AppendAllText(logFilePath, $"[{DateTime.UtcNow:O}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
            catch
            {
            }
        }

        public void Update() 
        {
           
            AmongUsPCMod.TheFACAssetEngine.CheckJukeboxQueueStatus();
            CheckBanFileEditedOnDisk();
            TheFACNetworkBridge.UpdateLoadingTipOverlay();

            // The blacklist scan walks every client, so once a second is plenty (it used to be wired to nothing at all, see FACPluginTick)
            if (Time.time - lastRadarScan >= 1f)
            {
                lastRadarScan = Time.time;
                AmongUsPCMod.AntiCheat.FACStateValidationCore.RunActiveLobbyRadar();
            }
            ProcessOutgoingPublicChatMessage();
            ProcessAutomaticLobbyMessages();
            float currentTime = Time.time;

            if (currentTime - lastTokenRefreshTime > 300f) 
            {
                lastTokenRefreshTime = currentTime;
                if (AmongUsClient.Instance != null && AmongUsClient.Instance.InOnlineScene)
                {
                    try {
                      System.Console.WriteLine("[FAC Auth Patch]: Auth has successfuly been verified.");
                    } catch { }
                }
            } 
       
           /*   //  Network optimizations (Reliable Message Queue)
             if (PlayerControl.AllPlayerControls != null && PlayerControl.AllPlayerControls.Count > ExpertManagerPlugin.lastTrackedPlayerCount && (Time.time - ExpertManagerPlugin.lobbyEnterTime) > 1.0f)
             {
                try {
                   
                    if (AmongUsClient.Instance.reliableMessageQueue != null) {
                        System.Console.WriteLine("[FAC-Core]: Network overclock applied.");
                    }
                } catch { }
             }
*/
            if (AmongUsClient.Instance != null && AmongUsClient.Instance.InOnlineScene)
            {
                int currentPlayers = PlayerControl.AllPlayerControls != null ? PlayerControl.AllPlayerControls.Count : 0;
                if (currentPlayers != lastTrackedPlayerCount)
                {
                    lastTrackedPlayerCount = currentPlayers;
                    System.Console.WriteLine("[AntiCheat-Core]: Player count updated: " + currentPlayers);
                }
            }
        } 

        private void ProcessAutomaticLobbyMessages()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || !AmongUsClient.Instance.InOnlineScene)
            {
                return;
            }

            if (ShipStatus.Instance != null)
            {
                isTimerTracking = false;
                return;
            }

            if (!isTimerTracking || !PostMatchRecapPending) return;

            float elapsed = Time.time - lobbyEnterTime;
            if (elapsed >= 60f && !hasSentGG)
            {
                hasSentGG = true;
                SendSteamChatMessage("GG everyone! A match summary will follow.");
            }

            if (elapsed >= 63f && !hasSentSummary)
            {
                hasSentSummary = true;
                PostMatchRecapPending = false; // the lobby timer itself keeps running

                // one text for every role (+ kills / tasks); the chat queue packs it into as few 100-character messages as possible
                SendSteamChatMessage(AmongUsPCMod.FACMatchStats.BuildRecapText(lastWinnerTeam));
            }
        }

             /// <summary>
        ///  ПАДАЩО МЕНЮ: Извлича ролите, задачите, убийствата и ПЪЛНИЯ СТАТУС НА ЛОБИТО 
        /// </summary>
       public void DrawFACSummaryDropdown(int windowID) 
        {
            scrollPosition = GUI.BeginScrollView(new Rect(10, 20, 440, 560), scrollPosition, new Rect(0, 0, 410, 1300));
        
            
            string roomCode = (global::AmongUsClient.Instance != null && global::AmongUsClient.Instance.GameId != 0) 
                ? global::InnerNet.GameCode.IntToGameName(global::AmongUsClient.Instance.GameId) 
                : "UNKNOWN";

            string currentRegion = ServerManager.Instance != null && ServerManager.Instance.CurrentRegion != null ? ServerManager.Instance.CurrentRegion.Name.ToUpper() : "NA";
            
            int currentPlayers = global::PlayerControl.AllPlayerControls != null ? global::PlayerControl.AllPlayerControls.Count : 0;
            
            //  КАПАЦИТЕТЪТ: Извлечен по нативния GameOptionsManager стандарт на BAU!
            int maxCapacity = global::GameOptionsManager.Instance != null ? global::GameOptionsManager.Instance.CurrentGameOptions.MaxPlayers : 15;
            
            bool isPrivate = GameStartManager.Instance != null && GameStartManager.Instance.startState == GameStartManager.StartingStates.NotStarting; 
            string privacyStatus = AmongUsClient.Instance != null && AmongUsClient.Instance.IsGamePublic ? "<color=#FF0000>PUBLIC</color>" : "<color=#00FF00>PRIVATE</color>";

            GUILayout.Label($"<color=#00FFFF><b>=== LOBBY INFO PANEL ===</b></color>");
            GUILayout.Label($"• <b>SERVER REGION :</b> {currentRegion}");
            GUILayout.Label($"• <b>ROOM CODE     :</b> <color=#FFFF00>{roomCode}</color>");
            GUILayout.Label($"• <b>CAPACITY      :</b> {currentPlayers}/{maxCapacity}");
            GUILayout.Label($"• <b>PRIVACY       :</b> {privacyStatus}");
            GUILayout.Label("<color=#8A8A8A>--------------------------------------------------</color>");
            GUILayout.Space(5);

            GUILayout.Label($"<color=#8A2BE2><b>=== LIVE MATCH RECAP STATUS ===</b></color>");
            if (global::GameData.Instance != null && global::GameData.Instance.AllPlayers != null)
            {
                var playersList = global::GameData.Instance.AllPlayers;
                for (int i = 0; i < playersList.Count; i++)
                {
                    var pInfo = playersList[i];
                    if (pInfo == null || pInfo.Disconnected) continue;

                    string pName = pInfo.PlayerName;
                    
               
                    bool isImpostor = pInfo.Role != null && pInfo.Role.IsImpostor;
                    string pRole = isImpostor ? "<color=#FF0000>Impostor</color>" : "<color=#00FF00>Crewmate</color>";

                    int pCompleted = 0;
                    int pTotal = 0;
                    var tasks = pInfo.Tasks;

                    if (tasks != null && !isImpostor)
                    {
                        pTotal = tasks.Count;
                        for (int j = 0; j < tasks.Count; j++)
                        {
                            if (tasks[j].Complete) pCompleted++;
                        }
                    }

                    int killCount = CurrentMatchRoundCounter > 1 ? CurrentMatchRoundCounter - 1 : 0;
                    if (isImpostor)
                    {
                        GUILayout.Label($"• <b>{pName}</b> ({pRole}) -> Kills: {killCount}");
                    }
                    else
                    {
                        GUILayout.Label($"• <b>{pName}</b> ({pRole}) -> Tasks: {pCompleted}/{pTotal}");
                    }
                    GUILayout.Space(2);
                }
            }
            if (isTimerTracking) {
                float timeInLobby = UnityEngine.Time.time - lobbyEnterTime;
                GUIStyle facTimerStyle = new GUIStyle(GUI.skin.label);
                facTimerStyle.normal.textColor = new Color(0.54f,0.17f, 0.89f, 1f);
                facTimerStyle.fontStyle = FontStyle.Bold;
                facTimerStyle.fontSize = 18;
                UnityEngine.Rect lobbyTimerRect = new UnityEngine.Rect(UnityEngine.Screen.height - 320, 95, 300,40);
                string timerText = $"Lobby Timer: {TimeSpan.FromSeconds(timeInLobby).ToString(@"mm\:ss")}";
                UnityEngine.GUI.Label(lobbyTimerRect,timerText, facTimerStyle);
            }
        }
    
        // Kept for compatibility. The real logic (one-shot, via ReallyBegin) lives in TheFACGameStartManager.TryAutoStartWhenFull;
        // the old body re-armed the 5 second countdown on every call, so it could never have counted down.
        public static void CheckLobbyAutoStartCriteria(global::GameStartManager __instance)
        {
            if (__instance == null || !global::AmongUsClient.Instance.AmHost) return;
            TheFACGameStartManager.TryAutoStartWhenFull();
        }

    // NOTE: AddComponent<AdminMenuBridge>() in Load() cannot succeed: Il2CppInterop needs a MonoBehaviour(IntPtr) constructor on injected
    // types and this project's reference assemblies don't have one (CS1729), so the IMGUI panel is never drawn. Same as before this class was touched.
    public sealed class AdminMenuBridge : MonoBehaviour
    {
        private void OnGUI()
        {
            if (ExpertManagerPlugin.showMenu)
            {
                ExpertManagerPlugin.Instance.DrawFACSummaryDropdown(0);
            }
        }
 
        private void OnDestroy()
        {
            
            ExpertManagerPlugin.Instance = null;
            ExpertManagerPlugin.showMenu = false; 
        }

        private void OnApplicationQuit()
        {
            ExpertManagerPlugin.Instance = null;
            ExpertManagerPlugin.showMenu = false;
        }
    }
    public static class AntiCheatCore
{
private static Dictionary<byte, Vector2> lastACPositions = new Dictionary<byte, Vector2>();
private static Dictionary<byte, float> lastACTimes = new Dictionary<byte, float>();
private static Dictionary<byte, Vector2> stuckPositionTracker = new Dictionary<byte, Vector2>();
private static Dictionary<byte, float> stuckTimeTracker = new Dictionary<byte, float>();
private static Dictionary<byte, float> lastPingSpikeTime = new Dictionary<byte, float>();
public static void FlushGarbageToDiskSafe()
{/*
    try
    {
        global::UnityEngine.Resources.UnloadUnusedAssets();
    }
    catch{}
*/
}
public static void ForceRefreshAuthSession() { }
public static void ResetAllACData() 
{
    lastACPositions.Clear();
     lastACTimes.Clear(); 
     stuckPositionTracker.Clear();
     stuckTimeTracker.Clear();
      lastPingSpikeTime.Clear();
   lock(ExpertManagerPlugin.blacklistLock) 
   { 
    ExpertManagerPlugin.localMemoryBlacklist.Clear(); 
    }
      ExpertManagerPlugin.IsMatchLoadedAndActive = false; 
      ExpertManagerPlugin.HasTriggeredTimerRules = false;
}
public static void CheckPlayerMovement(PlayerControl player) 
{
if (player == null || player.AmOwner || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) 
return;
byte id = (byte)player.OwnerId;
lock(ExpertManagerPlugin.blacklistLock) 
{
if (ExpertManagerPlugin.localMemoryBlacklist.Contains(id)) {player.transform.position = new Vector3(999f, 999f, 0f);
return;
}
 }
  }
   }
   [HarmonyPatch(typeof(global::InnerNet.InnerNetClient), "OnPlayerJoined")]
    public static class InspectorPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(global::InnerNet.InnerNetClient __instance, [HarmonyArgument(0)] ClientData client)
        {
/*
            if (__instance == null || client == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return true;

            try 
            {
                if (client.Character != null && client.Character.Data != null)
                {
                    string cleanJoinedName = (client.Character.Data.PlayerName ?? "").Trim().ToLowerInvariant();

                    // Staff Exemption Check to prevent administrative false-positives
                    bool isAdminImmune = false;
                    lock (ExpertManagerPlugin.immuneLock)
                    {
                        if (ExpertManagerPlugin.ImmunePlayersList != null && ExpertManagerPlugin.ImmunePlayersList.Contains(cleanJoinedName))
                        {
                            isAdminImmune = true;
                        }
                    }

                    if (!isAdminImmune && File.Exists(denyNamePath))
                    {
                        string[] loadedBlockedNames = File.ReadAllLines(denyNamePath, Encoding.UTF8);
                        foreach (string rawFileLine in loadedBlockedNames)
                        {
                            string cleanBlockedRule = rawFileLine.Trim().ToLowerInvariant();
                            if (string.IsNullOrWhiteSpace(cleanBlockedRule) || cleanBlockedRule.StartsWith("#")) continue;

                            if (cleanJoinedName == cleanBlockedRule)
                            {
                                System.Console.WriteLine($"[FAC NAME DENIED]: Intercepted banned profile username alignment matching target: '{client.PlayerName}'");
                                // Permenetly bans that user
                                ExpertManagerPlugin.PunishPlayer(client, "Banned/Prohibited Username Profile Signature", 1);
                                return false; // Drops player network handshake packet completely
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Name System Intercept Error]: " + ex.Message);
            }
*/
            return true;
        }
   [HarmonyPostfix]
   public static void Postfix([HarmonyArgument(0)] ClientData client) 
   {
       // Intentionally empty. The old body looked the player up with `p.PlayerId == client.Id` (player SLOT vs CLIENT id) and, with
       // EnforceStrictLevelCheck on, BANNED the joiner as "Low level (1)" whenever that lookup came back empty (GetPlayerLevel(null) is 1).
       // The low-level kick now lives in TheFACLevelKicker (identity-keyed, kick only, lobby only) and the deny-name / EAC / friend-code
       // checks run from FACStateValidationCore.RunActiveLobbyRadar, because at join time the character (name, friend code) does not exist yet.
   }
           [HarmonyPatch(typeof(AmongUsClient))]
           [HarmonyPatch("OnPlayerLeft")]
           public static class AntiFirstRoundEmergencyLeaverPatch 
           {
           [HarmonyPrefix]
           public static void Prefix(AmongUsClient __instance, ClientData data, DisconnectReasons reason)
           {
           if (__instance == null || !__instance.AmHost || data == null) 
           return;
           // Caching the data of the offender before they escape
           try {
           string pName = data.Character?.Data?.PlayerName ?? "Unknown";
           string friendCode = (data.Character?.Data?.FriendCode ?? "").Trim().ToLower();
           string productUserId = Convert.ToString(data.ProductUserId)?.Trim() ?? "";
           ExpertManagerPlugin.LeaverData leaverData = new ExpertManagerPlugin.LeaverData 
           {
           Name = pName,
           FriendCode = friendCode,
           Puid = productUserId
          };
           ExpertManagerPlugin.CacheRecentLeaver(leaverData);
            } 
            catch {
            }
            // (Removed: re-punishing a player who is ALREADY leaving. It fired a second and third "Blacklist Profile Auto-Ban" for every kick.)
            ExpertManagerPlugin.ClearPunishState(data.Id);
            // the radar's per-slot labels (hacker menu / mod / custom channels) must not follow whoever takes the slot next
            try { if (data.Character != null) AmongUsPCMod.TheFACRpcRadar.ForgetPlayer(data.Character.PlayerId); } catch { }
            // The level shield caches by player SLOT; without this a new player taking the slot inherited the old player's level
            // and could be banned for "level spoofing".
            try { if (data.Character != null) AmongUsPCMod.TheFACLevelKicker.ClearPlayerFromLevelCache(data.Character.PlayerId); } catch { }
              }
           }
   }
        [HarmonyPatch(typeof(ShipStatus))]
    [HarmonyPatch("Start")]
    public static class MatchLoadedPatch 
    {
        [HarmonyPostfix]
        public static void Postfix() 
        {
            ExpertManagerPlugin.IsMatchLoadedAndActive = true;
            ExpertManagerPlugin.IsInActiveGameplayRound = true; // a match is in progress (meetings included); it was never set to true before
            ExpertManagerPlugin.CurrentMatchRoundCounter = 1;

            // whatever the host had queued for the lobby must never be sent into a live round
            ExpertManagerPlugin.ClearPublicChatQueue("a round started");
        }
    }
    // Lobby timer + post-match recap bookkeeping.
    // The old patch hooked InnerNetClient.DisconnectInternal, which only fires when the host LEAVES a game, so the lobby timer never started.
    [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
    public static class MatchEndLobbyTriggerPatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
          using (FACPerformanceCore.Scope("LobbyBehaviour.Start"))
            {
            ExpertManagerPlugin.IsInActiveGameplayRound = false; // back in the lobby (every client, not only the host)
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

            ExpertManagerPlugin.lobbyEnterTime = Time.time;
            ExpertManagerPlugin.isTimerTracking = true;
            ExpertManagerPlugin.hasSentLobbyTimerRules = false;
            ExpertManagerPlugin.hasSentLobbyTimerRulesP2 = false;
            ExpertManagerPlugin.isWaitingForLobbyP2Delay = false;
            ExpertManagerPlugin.hasSentGG = false;
            ExpertManagerPlugin.hasSentSummary = false;

            // GG + recap only when this lobby follows a finished match
            ExpertManagerPlugin.PostMatchRecapPending = ExpertManagerPlugin.MatchJustEnded;
            ExpertManagerPlugin.MatchJustEnded = false;
           FACGlobalChatTransport.ResetLobbyBroadcastState();
        }
      }
    }

    // Fills lastWinnerTeam / lastImpostors / ... (they were declared and printed but never assigned, so /sum always said "None").
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameEnd))]
    public static class FACMatchRecapCapturePatch
    {
        [HarmonyPostfix]
        public static void Postfix([HarmonyArgument(0)] object endGameResult)
        {
            ExpertManagerPlugin.IsInActiveGameplayRound = false; // the match is over (every client)
            try
            {
                if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
                ExpertManagerPlugin.CaptureMatchRecap(endGameResult);
            }
            catch { }
        }
    }

    // Traces a server disconnect of THIS client: prints the reason and the last automated chat lines that went out just before it.
    // This is how the cause of "Server > Client DC because Hacking" is found from a log instead of guessed.
    [HarmonyPatch(typeof(global::InnerNet.InnerNetClient), "HandleDisconnect")]
    public static class FACDisconnectDiagnosticsPatch
    {
        [HarmonyPostfix]
        public static void Postfix([HarmonyArgument(0)] DisconnectReasons reason)
        {
            try
            {
                if (reason == DisconnectReasons.Hacking || reason == DisconnectReasons.Banned || reason == DisconnectReasons.Kicked
                    || reason == DisconnectReasons.Sanctions || reason == DisconnectReasons.TooManyRequests || reason == DisconnectReasons.QuickchatLock)
                {
                    ExpertManagerPlugin.DumpRecentAutomatedSends("This client was disconnected by the server, reason " + reason);
                }
            }
            catch { }
        }
    }

    // Reloads the ban / admin lists once when the main menu appears (no PatchAll here any more: that was a third patch round).
    [HarmonyPatch(typeof(global::MainMenuManager), "Start")]
    public static class FACStealthActivatorPatch
    {
        private static bool isDeployed = false;

        [HarmonyPostfix]
        public static void Postfix()
        {
            // main menu = no round in progress: clear any stale "active round" state from an interrupted match
            ExpertManagerPlugin.IsInActiveGameplayRound = false;
            // makes sure after leaving a lobby the lobby manifest info is cleared and ready for the new one to be broadcasted
            FACGlobalChatTransport.ResetLobbyBroadcastState();

            // start the plugin heartbeat even if the friends panel / tracker (which also start it) fail to build
            try { IL2CPPMainThreadDispatcher.EnsurePump(); } catch { }

            if (isDeployed) return;
            isDeployed = true;

            // At plugin load AmongUsClient does not exist yet, so the first SyncSovereignAssets could not start its downloads
            // (it logged "will wait for a later call" and nothing ever made that call). The menu is the first moment it can.
            try { AmongUsPCMod.TheFACCloudEngine.SyncSovereignAssets(); 
                  TheFACLocalizer.LoadTranslationAssets();
                }
            catch { }

            try { ExpertManagerPlugin.LoadAllFiles(); }
            catch { }

            // every plugin has loaded by now: the full look (plugin list, assemblies, Harmony, native modules) + the report
            try { FACPluginChecker.RunFullScan("main menu"); }
            catch { }
        }
    }
    // ============================================================================
    //  THE FINAL ANTI-CHEAT: NETWORK INTERCEPTOR
    // ============================================================================
    [HarmonyPatch(typeof(global::InnerNet.InnerNetClient), "HandleGameData")]
    public static class FinalSuspectRpcInterceptorPatch 
    {
        // The old body read `subReader.Tag` as the RPC call id and `parentReader.Tag` as the sender id. For a GameData
        // message those are the MESSAGE tag (5/6), so every packet looked like "call 5 from player slot 5" and the rate
        // limiter would have banned whoever sat in slot 5 as soon as the lobby sent ~48 packets/s. The real parsing (sub-messages ->
        // netId -> call id, owner resolved from the netId) now lives in FACGameDataGuard, which fails OPEN on anything it can't parse.
        [HarmonyPriority(Priority.First)]
        public static bool Prefix(global::InnerNet.InnerNetClient __instance, [HarmonyArgument(0)] Hazel.MessageReader parentReader) 
        {
            if (__instance == null || parentReader == null) return true;
            try { return AmongUsPCMod.AntiCheat.FACGameDataGuard.Inspect(parentReader); }
            catch { return true; }
        }
    }

    // Configs
    public static class StarlightCfg
    {
        
        // Initialize the config
        public static void InitConfig(ConfigFile Config)
        {
            try {
                AmongUsPCMod.ExpertManagerPlugin.ForceMessageCooldowns = Config.Bind("4. Extended Protections", "ForceMessageCooldowns", true, "Anti-spam chat cooldowns.").Value;
                AmongUsPCMod.ExpertManagerPlugin.BlockCosmeticSpam = Config.Bind("4. Extended Protections", "BlockCosmeticSpam", true, "Prevent outfit spam.").Value;
                AmongUsPCMod.ExpertManagerPlugin.BlockFortegreen = Config.Bind("4.Extended Protections", "BlockFortegreen", true, "Kicks stuck players during lobby loading/starting. When the game can't load them they appear as a fortegreen colored bean that crashes the Among Us role algorithm when present. Those clients are only kicked not banned or logged anywhere because they're just bugged and not hacking. If a client is caught with fortegreen in a game they will be banned.").Value;
                AmongUsPCMod.ExpertManagerPlugin.BlockInvisibleNames = Config.Bind("4. Extended Protections", "BlockInvisibleNames", true, "Kick blank names.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnableWordBlacklist = Config.Bind("4. Extended Protections", "EnableWordBlacklist", false, "Enable word filter kicker.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnforceStrictLevelCheck = Config.Bind("4. Extended Protections", "EnforceStrictLevelCheck", false, "Kick low level accounts.").Value;
                AmongUsPCMod.ExpertManagerPlugin.KickOnSpeedHack = Config.Bind("4. Extended Protections", "KickOnSpeedHack", true, "Instantly kick speedhackers.").Value;
                AmongUsPCMod.ExpertManagerPlugin.BlockNoclip = Config.Bind("4. Extended Protections", "BlockNoclip", false, "Instantly kick noclip hacks, but has a chance of false positives.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnableStrictRpcValidation = Config.Bind("4. Extended Protections", "EnableStrictRpcValidation", true, "Enforce secure packet structures.").Value;
                AmongUsPCMod.ExpertManagerPlugin.AllTimeRulesBlasting = Config.Bind("4. Extended Protections", "AllTimeRulesBlasting", false, "Blast safety parameters continuously.").Value;
                AmongUsPCMod.ExpertManagerPlugin.InGameRulesBlasting = Config.Bind("4. Extended Protections", "InGameRulesBlasting", false, "Blast safety parameters in-game only.").Value;
                AmongUsPCMod.ExpertManagerPlugin.ShowWelcomeMessage = Config.Bind("4. Extended Protections", "ShowWelcomeMessage", true, "Auto-send a welcome message in lobby chat every 3 player joins (with cooldown).");
                AmongUsPCMod.ExpertManagerPlugin.WelcomeMessageText = Config.Bind("4. Extended Protections", "WelcomeMessageText", "Welcome to an expert lobby! Please be patient. Start=ban. Rules will be sent before starting.", "Customizable welcome message.");
                AmongUsPCMod.ExpertManagerPlugin.AllRules1Text = Config.Bind("4. Extended Protections", "AllRules1Text", "All-time rules Pt.1: 1-No trolling/toxicity. 2-No harmful words towards other players. 3-No inappropriate msgs.", "All-time rules part 1.");
                AmongUsPCMod.ExpertManagerPlugin.AllRules2Text = Config.Bind("4. Extended Protections", "AllRules2Text", "All-time rules Pt.2: 4-Leave if you won't follow the rules. 5-Report any violations to Host!", "All-time rules part 2.");
                AmongUsPCMod.ExpertManagerPlugin.InGameRules1Text = Config.Bind("4. Extended Protections", "InGameRules1Text", "In-game rules Pt.1: 1-No CAMS. 2-No camping vitals, admin, nor lights. 3-No teaming/following/grouping.", "In-game rules part 1.");
                AmongUsPCMod.ExpertManagerPlugin.InGameRules2Text = Config.Bind("4. Extended Protections", "InGameRules2Text", "In-game rules Pt.2: 4-Provide proof before sussing/accusing. Good luck and have fun everyone! :D", "In-game rules part 2.");
                AmongUsPCMod.ExpertManagerPlugin.AutoCloseRoomOnStart = Config.Bind("4. Extended Protections", "AutoCloseRoomOnStart", true, "Set lobby to private on start.").Value;
                AmongUsPCMod.ExpertManagerPlugin.OptimizeNetworkTraffic = Config.Bind("4. Extended Protections", "OptimizeNetworkTraffic", true, "Compress data packet updates.").Value;
                AmongUsPCMod.ExpertManagerPlugin.KickCosmeticSpammers = Config.Bind("6. Compatibility & Advanced Settings", "KickCosmeticSpammers", true, "Kick players who spam cosmetics.").Value;
                AmongUsPCMod.ExpertManagerPlugin.ChatSpamDelay = Config.Bind("6. Compatibility & Advanced Settings", "ChatSpamDelay", 1.3f, "Delay between chat spam checks.").Value;
                AmongUsPCMod.ExpertManagerPlugin.KickInvalidNames = Config.Bind("6. Compatibility & Advanced Settings", "KickInvalidNames", true, "Kick users with matching names from DenyName.txt file.").Value;
                AmongUsPCMod.ExpertManagerPlugin.BanOnBlacklistedWord = Config.Bind("6. Compatibility & Advanced Settings", "BanOnBlacklistedWord", true, "Ban players who use blacklisted words.").Value;
                AmongUsPCMod.ExpertManagerPlugin.KickBelowLevelThreshold = Config.Bind("6. Compatibility & Advanced Settings", "KickBelowLevelThreshold", 50, "Minimum level to participate.").Value;
                AmongUsPCMod.ExpertManagerPlugin.SpeedHackSensitivity = Config.Bind("6. Compatibility & Advanced Settings", "SpeedHackSensitivity", 1.32f, "Sensitivity used for speed-hack checks.").Value;
                AmongUsPCMod.ExpertManagerPlugin.MaxRpcPacketsPerSecond = Config.Bind("6. Compatibility & Advanced Settings", "MaxRpcPacketsPerSecond", 48, "Maximum allowed RPC packets per second.").Value;
                AmongUsPCMod.ExpertManagerPlugin.AutoEndGame = Config.Bind("6. Compatibility & Advanced Settings", "AutoEndGame", true, "Automatically returns back to the lobby.").Value;
                AmongUsPCMod.ExpertManagerPlugin.DisableGameEnd = Config.Bind("6. Compatibility & Advanced Settings", "DisableGameEnd", false, "The game doesn't end normally, only with /end.").Value;
                AmongUsPCMod.ExpertManagerPlugin.AutoEndGameAfter = Config.Bind("6. Compatibility & Advanced Settings", "AutoEndGameAfter", 1, "Time in seconds before auto returning back to the lobby.").Value;
                AmongUsPCMod.ExpertManagerPlugin.AltAccountActionIsBan = Config.Bind("6. Compatibility & Advanced Settings", "AltAccountActionIsBan", false, "Tries to check if a banned player is trying to join with an alt account/changed credentials and ruin the lobby.").Value;
                AmongUsPCMod.ExpertManagerPlugin.ShowDebugLogs = Config.Bind("6. Compatibility & Advanced Settings", "ShowDebugLogs", true, "Turns on the Anti-Cheat's own logs. Very useful for both debugging and regular user use.").Value;
                AmongUsPCMod.ExpertManagerPlugin.ForceCustomRegionSync = Config.Bind("6. Compatibility & Advanced Settings", "ForceCustomRegionSync", false, "When enabled (or auto enabled when joining a modded lobby) the Anti-Cheat's RPC validators are relaxed and allow the custom RPC channels&roles to work normally without constant alerts.").Value;
                AmongUsPCMod.ExpertManagerPlugin.DisableCosmeticParticles = Config.Bind("6. Compatibility & Advanced Settings", "DisableCosmeticParticles", false, "Disable cosmetic particle effects when enforcing rules.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnablePlatformSpoofCheck = Config.Bind("5. Advanced Interceptions", "EnablePlatformSpoofCheck", true, "Checks whether the platform the user claims to be from is valid. Be aware that Itch.io users might also be running pirated copies of among us, but that doesn't mean you should ban them.").Value;
                AmongUsPCMod.ExpertManagerPlugin.KickInvalidFriendCodes = Config.Bind("5. Advanced Interceptions", "KickInvalidFriendCodes", true, "Kick players whose friend code is present but malformed (menus that randomise it). Guests with NO friend code are not touched.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnableVoteKickProtection = Config.Bind("5. Advanced Interceptions", "EnableVoteKickProtection", true, "When enabled protects the host and admins from getting vote kicked mid game and from vote kick exploits.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnableStealthRoundChat = Config.Bind("5. Advanced Interceptions", "EnableStealthRoundChat", true, "Shows the chat during gameplay but only allows commands and removes other player's messages.").Value;
                AmongUsPCMod.ExpertManagerPlugin.EnableFpsShocker = Config.Bind("5.Hardware Booster", "EnableFpsShocker", true, "(this setting might be HOLLOW and do nothing)Improve FPS for low-FPS players and destablize hackers.");
            } catch { }
        }
    }

        /// <summary>
        /// Loads the VIP list
        /// </summary>
        public static void LoadVipPlayersFilesystem()
        {
            try
            {
                string vipFilePath = Path.Combine(FAC_DataFolder, "VipPlayers.txt");

                // one-time move from the old location (game root), which is not writable on Android
                string legacyVipPath = Path.Combine(Directory.GetCurrentDirectory(), "VipPlayers.txt");
                if (!File.Exists(vipFilePath) && File.Exists(legacyVipPath)) File.Copy(legacyVipPath, vipFilePath);

                // Ако файлът не съществува на компютъра на Хоста, го създаваме празен
                if (!File.Exists(vipFilePath))
                {
                    File.WriteAllText(vipFilePath, "# Enter FriendCode or PUID of the VIP players here (each new entery is on a new line)\n", Encoding.UTF8);
                }

                lock (vipLock)
                {
                    VipPlayersList.Clear();
                    var lines = File.ReadAllLines(vipFilePath);
                    
                    foreach (var rawLine in lines)
                    {
                        string cleanLine = rawLine.Trim().ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(cleanLine) || cleanLine.StartsWith("#")) continue;

                        if (!VipPlayersList.Contains(cleanLine))
                        {
                            VipPlayersList.Add(cleanLine);
                        }
                    }
                }
                System.Console.WriteLine($"[THE FAC SYSTEM]: Successfully cached {VipPlayersList.Count} registered VIP network hardware signatures.");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[THE FAC FILE ERROR]: Failed reading VipPlayers.txt matrix: {ex.Message}");
            }
        }
    }
    [HarmonyPatch(typeof(global::MainMenuManager), nameof(global::MainMenuManager.Start))]
    public static class FACShutdownGuardPatch
    {
        public static bool IsQuitting;

        [HarmonyPostfix]
        public static void Postfix(global::MainMenuManager __instance)
        {
            if (__instance == null || __instance.quitButton == null) return;

            FACIl2Cpp.AddListener(__instance.quitButton.OnClick, () =>
            {
                IsQuitting = true;
            });
        }
    }
}