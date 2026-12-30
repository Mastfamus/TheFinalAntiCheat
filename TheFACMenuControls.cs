using System;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC MENU CONTROLS (v17.0.0)
    //
    //  The old version injected loose TextMeshPro labels into OptionsMenuBehaviour at hard-coded positions. Without seeing the
    //  options-menu layout that produced the "random flying text" on the settings screen (and, because the switch buttons used the
    //  broken UnityAction constructor, nothing clickable). The injection is gone.
    //  The same switches are now available as the chat command  /toggle <ac|fps|radar|music>  (and listed by /status).
    // ============================================================================
    public static class TheFACMenuControls
    {
        public static bool AntiCheatActive = true;
        public static bool PerformanceModeActive = true;
        public static bool VisualRadarActive = true;
        public static bool MusicPlayerActive = true;

        /// <summary>Flips one switch and returns a one-line description for the chat feedback.</summary>
        public static string Toggle(string key)
        {
            switch ((key ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "ac":
                case "anticheat":
                    AntiCheatActive = !AntiCheatActive;
                    return "Anti-Cheat scanners (physics shield): " + (AntiCheatActive ? "ON" : "OFF");

                case "fps":
                case "fpsunlock":
                    PerformanceModeActive = !PerformanceModeActive;
                    try { QualitySettings.vSyncCount = PerformanceModeActive ? 0 : 1; } catch { }
                    return "FPS unlocker (vSync off): " + (PerformanceModeActive ? "ON" : "OFF");

                case "radar":
                case "visualradar":
                    VisualRadarActive = !VisualRadarActive;
                    return "Visual radar overlay: " + (VisualRadarActive ? "ON" : "OFF");

                case "music":
                    MusicPlayerActive = !MusicPlayerActive;
                    TheFACAssetEngine.isMusicEnabled = MusicPlayerActive;
                    try
                    {
                        if (!MusicPlayerActive && ExpertManagerPlugin.anticheatAudioSource != null) ExpertManagerPlugin.anticheatAudioSource.Stop();
                    }
                    catch { }
                    return "Jukebox music: " + (MusicPlayerActive ? "ON" : "OFF");

                case "gm":
                case "gamemaster":
                    return FACGameMaster.Toggle();

                default:
                    return "Unknown switch. Use: ac, fps, radar, music, gm";
            }
        }
    }
}
