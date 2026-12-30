#nullable enable
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP.Utils;
using HarmonyLib;
using InnerNet;
using UnityEngine;
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;

namespace AmongUsPCMod
{
    [HarmonyPatch]
    public static class TheFACAssetEngine
    {
        public static UnityEngine.Texture2D? CustomModStampTexture = null;
        public static UnityEngine.Texture2D? GavelCursorTexture = null;
        
        public static System.Collections.Generic.List<string> jukeboxPlaylist = new System.Collections.Generic.List<string>();
        public static int currentTrackIndex = 0;
        public static bool isMusicEnabled = true;
        public static bool forceSingleTrackLoop = false;
        private static bool isLoadingTrack = false;

        public static void InitializeLocalCache()
        {
            try
            {
                CustomModStampTexture = LoadFirstTextureFromFACData("Modstamp.png", "ModStamp.png");
                ExpertManagerPlugin.CustomModStampTexture = CustomModStampTexture;
                TheFACCloudEngine.CachedAuthorTexture = CustomModStampTexture; 
                
                if (CustomModStampTexture != null)
                {
                    System.Console.WriteLine("[The FAC AssetEngine]: Modstamp successfully cached via raw IL2CPP bytes.");

                    // NOT called here any more: this runs at plugin load, before the game's ModManager exists, and ModManager.Instance
                    // CREATES an empty one (no stamp object) whose ShowModStamp() threw a NullReferenceException (first error in LogOutput.log).
                    // The stamp is shown by FACModStampLoader (scene hook + main menu patch), which only touches an existing ModManager.
                }
                else
                {
                    System.Console.WriteLine("[The FAC AssetEngine]: No local Modstamp image found; skipping the stamp.");
                }

                GavelCursorTexture = LoadFirstTextureFromFACData("Gavelcursor.png", "GavelCursor.png", "GavelCursur.png");
                if (GavelCursorTexture != null)
                {
                    System.Console.WriteLine("[The FAC AssetEngine]: Gavel Cursor successfully cached via raw IL2CPP bytes.");
                    ApplyCustomCursorNow();
                }
                else
                {
                    System.Console.WriteLine("[The FAC AssetEngine]: No local cursor image found; keeping the game cursor.");
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC AssetEngine Error]: " + ex.Message);
            }
        }

        private static UnityEngine.Texture2D? LoadFirstTextureFromFACData(params string[] fileNames)
        {
            foreach (string fileName in fileNames)
            {
                string[] candidatePaths =
                {
                    Path.Combine(ExpertManagerPlugin.FAC_DataFolder, fileName),
                    Path.Combine(UnityEngine.Application.persistentDataPath, "TheFAC_Data", fileName)
                };

                foreach (string filePath in candidatePaths)
                {
                    try
                    {
                        if (!File.Exists(filePath)) continue;

                        byte[] rawBytes = File.ReadAllBytes(filePath);
                        UnityEngine.Texture2D texture = new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, false);
                       if (FACIl2Cpp.LoadImage(texture, rawBytes))
		  {
    			texture.filterMode = UnityEngine.FilterMode.Bilinear;
    			texture.wrapMode = UnityEngine.TextureWrapMode.Clamp;
    			texture.anisoLevel = 4;
    			texture.Apply(false, false);
    			texture.hideFlags = HideFlags.HideAndDontSave;
    			return texture;
			}


                        UnityEngine.Object.Destroy(texture);
                    }
                    catch (Exception ex)
                    {
                        System.Console.WriteLine($"[The FAC AssetEngine]: Skipping unreadable optional image '{filePath}': {ex.Message}");
                    }
                }
            }
            return null;
        }

        public static UnityEngine.Texture2D? LoadLocalTexture(string fileName)
        {
            return LoadFirstTextureFromFACData(fileName);
        }

        public static void ApplyCustomCursorNow()
        {
            try
            {
                RuntimePlatform platform = UnityEngine.Application.platform;
                if (platform == RuntimePlatform.WindowsPlayer || platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.LinuxPlayer)
                {
                    if (GavelCursorTexture != null)
                    {
                        UnityEngine.Cursor.SetCursor(GavelCursorTexture, UnityEngine.Vector2.zero, UnityEngine.CursorMode.Auto);
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------------------------------
        //  JUKEBOX + MENU MUSIC (v2.0)
        //
        //  Why it was silent:
        //    * every track was loaded with UnityWebRequestMultimedia, which does not work on this runtime (see TheFACAudioOverride.cs). Each load failed and the
        //      failure path pitched the vanilla music down instead, so it sounded "slowed" and never played the files.
        //    * the playlist only read TheFAC_Data/BackgroundMusic, a folder nobody created (the mod creates TheFAC_Data/Music).
        //    * TheFACLoadPatch.cs uses TheFACAssetEngine.SuppressJukebox, which did not exist (CS0117).
        //  Now: WAV files from BOTH folders are decoded on a worker thread (FACAudioOverride.DecodeWav), the clip is built on the main thread and
        //  played through the mod's own AudioSource. Client-only, nothing here touches the network.
        // ------------------------------------------------------------------------------------------
        /// <summary>Set by the boot intro while it plays: no track may start under it.</summary>
        public static bool SuppressJukebox;

        internal static ConfigEntry<bool>? PauseJukeboxInMatch;
        internal static ConfigEntry<int>? JukeboxVolumePercent;

        private static AudioClip? jukeboxClip;
        private static bool jukeboxStarted;
        private static bool pausedBySilence;
        private static float jukeboxRetryAt;
        private static int loadGeneration;
        private static readonly HashSet<string> badTracks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static void InitJukeboxConfig(ConfigFile config)
        {
            if (config == null) return;
            PauseJukeboxInMatch = config.Bind("Jukebox", "PauseDuringMatch",false, "True = the jukebox pauses while a ship is loaded (match, meeting, free play) and resumes in the lobby / menu.");
            JukeboxVolumePercent = config.Bind("Jukebox", "VolumePercent", 50, "0-100 = fixed jukebox volume. -1 = follow the game's own Music volume slider. Also: /music volume N.");
        }

        private static void EnsureJukeboxConfig()
        {
            if (PauseJukeboxInMatch != null && JukeboxVolumePercent != null) return;
            try { InitJukeboxConfig(ExpertManagerPlugin.Instance != null ? ExpertManagerPlugin.Instance.Config : null!); }
            catch { }
        }

        private static IEnumerable<string> JukeboxFolders()
        {
            yield return Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "BackgroundMusic");
            if (!string.IsNullOrWhiteSpace(ExpertManagerPlugin.Music)) yield return ExpertManagerPlugin.Music; // TheFAC_Data/Music is the folder the mod creates itself
        }

        /// <summary>(Re)reads every *.wav in TheFAC_Data/BackgroundMusic and TheFAC_Data/Music. Safe to call again at any time (/music reload).</summary>
        public static void LoadJukeboxTracksFromDisk()
        {
            try
            {
                var found = new List<string>();
                foreach (string folder in JukeboxFolders())
                {
                    try
                    {
                        Directory.CreateDirectory(folder);
                        found.AddRange(Directory.GetFiles(folder, "*.wav"));
                    }
                    catch (Exception ex)
                    {
                        System.Console.WriteLine($"[The FAC Jukebox]: could not read '{folder}': {ex.Message}");
                    }
                }

                string? current = currentTrackIndex >= 0 && currentTrackIndex < jukeboxPlaylist.Count ? jukeboxPlaylist[currentTrackIndex] : null;

                jukeboxPlaylist.Clear();
                jukeboxPlaylist.AddRange(found
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase));

                badTracks.RemoveWhere(path => !jukeboxPlaylist.Contains(path));
                currentTrackIndex = current != null ? Math.Max(0, jukeboxPlaylist.FindIndex(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase))) : 0;

                System.Console.WriteLine(jukeboxPlaylist.Count > 0
                    ? $"[The FAC Jukebox]: {jukeboxPlaylist.Count} track(s) found."
                    : $"[The FAC Jukebox]: no .wav tracks. Put WAV files in '{Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "BackgroundMusic")}' or '{ExpertManagerPlugin.Music}' (MP3/FLAC must be converted to WAV).");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC Jukebox]: playlist scan failed: " + ex.Message);
            }
        }

        public static void PlayNextJukeboxTrack()
        {
            TryPlayNextJukeboxTrack();
        }

        public static bool TryPlayNextJukeboxTrack()
        {
            if (jukeboxPlaylist.Count == 0 || !isMusicEnabled || isLoadingTrack || SuppressJukebox) return false;
            if (ExpertManagerPlugin.anticheatAudioSource == null) return false;

            // walk past tracks that could not be decoded
            int tried = 0;
            while (tried < jukeboxPlaylist.Count)
            {
                currentTrackIndex = WrapIndex(currentTrackIndex);
                if (!badTracks.Contains(jukeboxPlaylist[currentTrackIndex])) break;
                currentTrackIndex++;
                tried++;
            }

            if (tried >= jukeboxPlaylist.Count)
            {
                jukeboxRetryAt = Time.unscaledTime + 30f; // every file is unreadable: look again in 30 s (or after /music reload)
                return false;
            }

            return BeginPlayback(jukeboxPlaylist[currentTrackIndex], forceSingleTrackLoop, false);
        }

        private static int WrapIndex(int index)
        {
            int count = jukeboxPlaylist.Count;
            if (count == 0) return 0;
            index %= count;
            return index < 0 ? index + count : index;
        }

        // ---- decode on a worker thread, build + play on the main thread ----
        private static bool BeginPlayback(string path, bool loop, bool mainMenu)
        {
            if (isLoadingTrack) return false;
            isLoadingTrack = true;
            int generation = loadGeneration;

            try
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    FACAudioOverride.WavData? data = null;
                    string error = string.Empty;
                    try { data = FACAudioOverride.DecodeWav(path); }
                    catch (Exception ex) { error = ex.Message; }

                    IL2CPPMainThreadDispatcher.RunOnMainThread(() => FinishPlayback(path, data, error, loop, mainMenu, generation));
                });
                return true;
            }
            catch (Exception ex)
            {
                isLoadingTrack = false;
                System.Console.WriteLine("[The FAC Jukebox]: could not start the decoder: " + ex.Message);
                return false;
            }
        }

        private static void FinishPlayback(string path, FACAudioOverride.WavData? data, string error, bool loop, bool mainMenu, int generation)
        {
            try
            {
                string fileName = Path.GetFileName(path);

                                if (data == null)
                {
                    badTracks.Add(path);
                    System.Console.WriteLine($"[The FAC Jukebox]: '{fileName}' skipped: {(string.IsNullOrEmpty(error) ? "decode failed" : error)}");
                    if (!mainMenu) { currentTrackIndex++; jukeboxStarted = false; }
                    else mainMenuMusicActive = false;
                    return;
                }

                var source = ExpertManagerPlugin.anticheatAudioSource;
                if (generation != loadGeneration || !isMusicEnabled || source == null) return;

                AudioClip? clip = FACAudioOverride.BuildClip(data, "FAC_" + Path.GetFileNameWithoutExtension(path));
                if (clip == null)
                {
                    badTracks.Add(path);
                    if (!mainMenu) { currentTrackIndex++; jukeboxStarted = false; }
                    else mainMenuMusicActive = false;
                    return;
                }


                AudioClip? previous = jukeboxClip;
                StopVanillaMusic();

                source.Stop();
                source.clip = clip;
                source.loop = loop;
                source.volume = DesiredVolume();
                source.Play();

                jukeboxClip = clip;
                jukeboxStarted = !mainMenu;
                mainMenuMusicActive = mainMenu;
                pausedBySilence = false;
                jukeboxRetryAt = 0f;

                if (previous != null && previous != clip) UnityEngine.Object.Destroy(previous); // free the old track's RAM
                System.Console.WriteLine($"[The FAC Jukebox]: now playing {(mainMenu ? "main menu music" : $"#{currentTrackIndex + 1}")}: {fileName}");
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC Jukebox]: playback failed: " + ex.Message);
            }
            finally
            {
                isLoadingTrack = false;
            }
        }

                // the vanilla menu / lobby theme must not play under the jukebox
        public static void StopVanillaMusic()
        {
            try
            {
                if (SoundManager.Instance == null) return;
                SoundManager.Instance.StopNamedSound("MainBG");
                SoundManager.Instance.StopNamedSound("MapTheme");

          if (GameState.IsLobby || LobbyBehaviour.Instance != null)
                {
                    string mapThemeName = global::LobbyBehaviour.MAP_THEME_NAME;
                    if (!string.IsNullOrWhiteSpace(mapThemeName))
                        SoundManager.Instance.StopNamedSound(mapThemeName);

                    if (LobbyBehaviour.Instance != null && LobbyBehaviour.Instance.MapTheme != null)
                        SoundManager.Instance.StopSound(LobbyBehaviour.Instance.MapTheme);
                }

            }
            catch { }
        }


        /// <summary>True while the jukebox track is actually audible (used by CrossFadeSoundPatch to keep the vanilla themes quiet).</summary>
        internal static bool IsJukeboxAudible()
	{
   	  try
    		{
        	   if (!isMusicEnabled) return false;
        		if (mainMenuMusicActive && isLoadingTrack) return true; // Keep MainBG silent while MainMenuMusic.wav decodes
       		   var source = ExpertManagerPlugin.anticheatAudioSource;
             return (jukeboxStarted || mainMenuMusicActive) && source != null && source.isPlaying;
    		}
    		  catch { return false; }
	}


        // ---- volume: fixed (cfg / /music volume) or the game's own Music slider ----
        private static float cachedGameMusicVolume = 0.7f;
        private static float gameVolumeReadAt = -10f;

        private static float GameMusicVolume()
        {
            float now = Time.unscaledTime;
            if (now - gameVolumeReadAt < 1f) return cachedGameMusicVolume;
            gameVolumeReadAt = now;

            try
            {
                // AmongUs.Data.DataManager.Settings.Audio.MusicVolume, read by name so a renamed member can never break the build
                Type? dataManager = AccessTools.TypeByName("AmongUs.Data.DataManager");
                object? settings = ReadMember(dataManager, null, "Settings");
                object? audio = ReadMember(settings?.GetType(), settings, "Audio");
                object? volume = ReadMember(audio?.GetType(), audio, "MusicVolume");
                if (volume != null)
                {
                    float value = Convert.ToSingle(volume);
                    cachedGameMusicVolume = value > 1.5f ? value / 100f : value;
                }
            }
            catch { }
            return cachedGameMusicVolume;
        }

        private static object? ReadMember(Type? type, object? instance, string name)
        {
            if (type == null) return null;
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                                                         System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
            var property = type.GetProperty(name, flags);
            if (property != null) return property.GetValue(instance, null);
            return type.GetField(name, flags)?.GetValue(instance);
        }

        private static float DesiredVolume()
        {
            int percent = JukeboxVolumePercent != null ? JukeboxVolumePercent.Value : -1;
            return percent >= 0 ? Mathf.Clamp01(percent / 100f) : Mathf.Clamp01(GameMusicVolume());
        }

                // ---- when an ALREADY-PLAYING jukebox track must pause ----
        private static bool JukeboxMustBeSilent()
        {
            if (SuppressJukebox) return true;                                   // boot intro
            if (mainMenuMusicActive) return true;                               // main menu music is playing
            if (FACAudioOverride.MainMenuClipHandedToGame) return true;         // the game itself is playing MainMenuMusic.wav
            bool pauseInMatch = PauseJukeboxInMatch == null || PauseJukeboxInMatch.Value;
            return pauseInMatch && GameState.IsShip;                            // match / meeting / free play
        }

        // ---- block heavy WAV decoding / AudioClip.SetData during scene transitions ----
        private static bool IsSceneTransitioning()
        {
            if (GameState.IsInIntro) return true;
            if (GameState.IsOnlineGame && !GameState.IsNotJoined && !GameState.InGame) return true;
            if (GameState.InGame && !GameState.IsLobby && !GameState.IsShip && !GameState.IsEnded) return true;
            return false;
        }


        // ---- main menu music ----
        public const string MainMenuMusicFileName = "MainMenuMusic.wav";
        private static bool mainMenuMusicActive = false;

        /// <summary>
        /// Called when the boot intro is over. If MainMenuMusic.wav was handed to the game's own starter (FACAudioOverride) nothing else is needed.
        /// Otherwise: the file is played through the mod's AudioSource, or (no file / music off) the vanilla menu music is pitched down.
        /// </summary>
                public static bool StartMainMenuMusic(MonoBehaviour? host = null)
        {
            try
            {
                if (!isMusicEnabled)
                {
                    AudioPlayer.EnableDeepVanillaMusicPitch();
                    return false;
                }

                if (FACAudioOverride.MainMenuClipHandedToGame) return true;

                string path = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, MainMenuMusicFileName);
                if (File.Exists(path))
                {
                    if (isLoadingTrack || mainMenuMusicActive) return true;
                    if (BeginPlayback(path, true, true))
                    {
                        mainMenuMusicActive = true;
                        StopVanillaMusic();
                        return true;
                    }
                    return false;
                }

                AudioPlayer.EnableDeepVanillaMusicPitch();
                return false;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC Jukebox]: Main menu music failed, using vanilla music: " + ex.Message);
                AudioPlayer.EnableDeepVanillaMusicPitch();
                return false;
            }
        }


        public static void StopMainMenuMusic()
        {
            try
            {
                FACAudioOverride.MainMenuClipHandedToGame = false; // lobby / free play started: the jukebox may play again
                if (!mainMenuMusicActive) return;
                mainMenuMusicActive = false;

                var source = ExpertManagerPlugin.anticheatAudioSource;
                if (source != null)
                {
                    source.loop = forceSingleTrackLoop;
                    source.Stop();
                }
            }
            catch { }
        }

        // ---- commands (/music ...) ----
        public static void StopCustomMusic()
        {
            loadGeneration++; // a decode that is still running will not start playing
            try { var source = ExpertManagerPlugin.anticheatAudioSource; if (source != null) source.Stop(); } catch { }
            jukeboxStarted = false;
            pausedBySilence = false;
            mainMenuMusicActive = false;
        }

        public static void SetMusicEnabled(bool on)
        {
            isMusicEnabled = on;
            if (!on) StopCustomMusic();
        }

        public static string SkipTrack(int delta)
        {
            if (jukeboxPlaylist.Count == 0) return NoTracksMessage();
            if (isLoadingTrack) return "<color=#FFFF00>[JUKEBOX]: a track is still loading, try again in a second.</color>";

            isMusicEnabled = true;
            currentTrackIndex = WrapIndex(currentTrackIndex + delta);
            return TryPlayNextJukeboxTrack()
                ? "<color=#8A2BE2>[JUKEBOX]: loading #" + (currentTrackIndex + 1) + " " + Path.GetFileNameWithoutExtension(jukeboxPlaylist[currentTrackIndex]) + "</color>"
                : "<color=#FF5555>[JUKEBOX]: could not start that track (see the console).</color>";
        }

        public static string PlayTrackNumber(int number)
        {
            if (jukeboxPlaylist.Count == 0) return NoTracksMessage();
            if (number < 1 || number > jukeboxPlaylist.Count) return $"<color=#FF5555>[JUKEBOX]: pick a number from 1 to {jukeboxPlaylist.Count} (see /music list).</color>";

            badTracks.Remove(jukeboxPlaylist[number - 1]);
            return SkipTrack(number - 1 - currentTrackIndex);
        }

        public static string ReloadPlaylist()
        {
            badTracks.Clear();
            jukeboxRetryAt = 0f;
            LoadJukeboxTracksFromDisk();
            return jukeboxPlaylist.Count > 0
                ? $"<color=#00FF00>[JUKEBOX]: {jukeboxPlaylist.Count} track(s) loaded.</color>"
                : NoTracksMessage();
        }

        public static string DescribePlaylist()
        {
            if (jukeboxPlaylist.Count == 0) return NoTracksMessage();

            var sb = new StringBuilder("<color=#8A2BE2>[JUKEBOX] playlist:</color>");
            for (int i = 0; i < jukeboxPlaylist.Count; i++)
            {
                string name = Path.GetFileNameWithoutExtension(jukeboxPlaylist[i]);
                string bad = badTracks.Contains(jukeboxPlaylist[i]) ? " <color=#FF5555>(unreadable)</color>" : "";
                sb.Append("\n").Append(i == currentTrackIndex ? "> " : "  ").Append(i + 1).Append(") ").Append(name).Append(bad);
            }
            return sb.ToString();
        }

        public static string DescribeStatus()
        {
            int percent = JukeboxVolumePercent != null ? JukeboxVolumePercent.Value : -1;
            string volume = percent >= 0 ? percent + "%" : "game music slider (" + Mathf.RoundToInt(GameMusicVolume() * 100f) + "%)";
            string state = !isMusicEnabled ? "OFF" : IsJukeboxAudible() ? "playing" : isLoadingTrack ? "loading" : JukeboxMustBeSilent() ? "paused (menu music / match)" : "idle";
            return $"<color=#8A2BE2>[JUKEBOX]: {state}, {jukeboxPlaylist.Count} track(s), loop {(forceSingleTrackLoop ? "ON" : "off")}, volume {volume}. /music on|off|next|prev|list|reload|volume N|play N</color>";
        }

        public static string SetVolumePercent(string argument)
        {
            EnsureJukeboxConfig();
            if (JukeboxVolumePercent == null) return "<color=#FF5555>[JUKEBOX]: the config is not ready yet.</color>";

            if (argument == "auto") JukeboxVolumePercent.Value = -1;
            else if (int.TryParse(argument, out int value)) JukeboxVolumePercent.Value = Mathf.Clamp(value, 0, 100);
            else return "<color=#FF5555>[JUKEBOX]: use /music volume 0-100 or /music volume auto.</color>";

            return "<color=#00FF00>[JUKEBOX]: volume " + (JukeboxVolumePercent.Value >= 0 ? JukeboxVolumePercent.Value + "%" : "follows the game's music slider") + ".</color>";
        }

        private static string NoTracksMessage()
        {
            return "<color=#FF5555>[JUKEBOX]: no .wav tracks. Put WAV files in TheFAC_Data/BackgroundMusic (or TheFAC_Data/Music) and type /music reload.</color>";
        }

                // ---- the per-frame heartbeat (FACPluginTick -> CheckJukeboxQueueStatus) ----
        public static void CheckJukeboxQueueStatus()
        {
            var source = ExpertManagerPlugin.anticheatAudioSource;
            if (source == null || jukeboxPlaylist.Count == 0 || !isMusicEnabled) return;

            try
            {
                EnsureJukeboxConfig();

                // quiet only while the boot intro / menu music / (optional) match silence is active
                if (JukeboxMustBeSilent())
		{
   		 if (mainMenuMusicActive && isMusicEnabled)
      		  StopVanillaMusic();
    		if (source.isPlaying && jukeboxStarted) { source.Pause(); pausedBySilence = true; }
   		 return;
		}


                if (pausedBySilence)
                {
                    pausedBySilence = false;
                    source.UnPause();
                    return;
                }

                if (GameState.IsLobby)
                    StopVanillaMusic();

                float wanted = DesiredVolume();
                if (!Mathf.Approximately(source.volume, wanted)) source.volume = wanted;

                // Already-loaded track keeps playing seamlessly even during intro / map transitions
                if (source.isPlaying) return;

                // Only block decoding/building a NEW WAV clip while a scene transition is actively loading
                if (isLoadingTrack || IsSceneTransitioning() || Time.unscaledTime < jukeboxRetryAt) return;

                if (jukeboxStarted && !forceSingleTrackLoop) currentTrackIndex++;
                PlayNextJukeboxTrack();
            }
            catch (Exception ex)
            {
                jukeboxRetryAt = Time.unscaledTime + 10f;
                System.Console.WriteLine("[The FAC Jukebox]: heartbeat error: " + ex.Message);
            }
        }
    }

    // ============================================================================
    //  The main menu track must not keep looping once a lobby / free play starts
    // ============================================================================
        [HarmonyPatch]
    public static class TheFACMenuMusicLifecyclePatch
    {
        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart()
        {
            TheFACAssetEngine.StopMainMenuMusic();
            if (TheFACAssetEngine.isMusicEnabled && TheFACAssetEngine.jukeboxPlaylist.Count > 0)
                TheFACAssetEngine.StopVanillaMusic();
        }

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void OnShipBegin() => TheFACAssetEngine.StopMainMenuMusic();
    }


        // ============================================================================
    //  RELIABLE POSTFIX RE-WRITE MODSTAMP SYSTEM (v19.0.0+ IL2CPP SAFE + VANILLA BACKUP)
    // ============================================================================
    [HarmonyPatch(typeof(global::ModManager))]
    public static class TheFACModManagerPatch
    {
        private static Sprite? customStampSprite;
        private static Texture2D? customStampSource;
        private static bool stampWarned;

        private static SpriteRenderer? FindStampRenderer(global::ModManager manager)
        {
            // Direct property/field access first (fast & IL2CPP safe), then reflection fallback
            try
            {
                if (manager.ModStamp != null) return manager.ModStamp;
            }
            catch { }

            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            foreach (string memberName in new[] { "ModStamp", "modStamp", "Stamp" })
            {
                try
                {
                    Type managerType = manager.GetType();
                    object? value = managerType.GetField(memberName, flags)?.GetValue(manager) ?? managerType.GetProperty(memberName, flags)?.GetValue(manager, null);
                    if (value is SpriteRenderer found && found != null) return found;
                }
                catch { }
            }

            return manager.GetComponent<SpriteRenderer>() ?? manager.GetComponentInChildren<SpriteRenderer>();
        }

                [HarmonyPatch(nameof(global::ModManager.ShowModStamp))]
        [HarmonyPostfix]
        public static void ShowModStamp_Postfix(global::ModManager __instance)
        {
            try
            {
                if (__instance != null && TheFACAssetEngine.CustomModStampTexture != null)
                {
                    var renderer = FindStampRenderer(__instance);
                    if (renderer != null)
                    {
                        var customTex = TheFACAssetEngine.CustomModStampTexture;
                        if (customStampSprite == null || customStampSource != customTex)
                        {
                            float ppu = 100f;
                            if (renderer.sprite != null && renderer.sprite.bounds.size.x > 1f && renderer.sprite.bounds.size.y > 1f)
                            {
                                // Fit within BOTH width and height of the vanilla stamp so it never overlaps FRIENDS
                                float ppuX = customTex.width / renderer.sprite.bounds.size.x;
                                float ppuY = customTex.height / renderer.sprite.bounds.size.y;
                                ppu = Mathf.Max(ppuX, ppuY);
                            }

                            Sprite? created = FACIl2Cpp.CreateSprite(customTex, ppu);
                            if (created != null)
                            {
                                customStampSprite = created;
                                customStampSource = customTex;
                            }
                        }

                        if (customStampSprite != null)
                        {
                            renderer.sprite = customStampSprite;
                            renderer.color = Color.white; // Full opacity (vanilla ModStamp uses low alpha)
                            renderer.enabled = true;
                            if (!renderer.gameObject.activeSelf) renderer.gameObject.SetActive(true);
                            System.Console.WriteLine("[FAC Modstamp]: Successfully substituted custom Modstamp.png (vanilla backup intact).");
                        }
                    }
                    else if (!stampWarned)
                    {
                        stampWarned = true;
                        System.Console.WriteLine("[FAC Modstamp]: Vanilla stamp SpriteRenderer not found; keeping vanilla ModStamp as backup.");
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Modstamp Override Warning]: {ex.Message} — keeping vanilla ModStamp as backup.");
            }

            TheFACAssetEngine.ApplyCustomCursorNow();
        }
    }
}