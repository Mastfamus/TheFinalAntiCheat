#nullable enable
using System;
using BepInEx.Configuration;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC TACTICAL CONFIG (v1.0.0): the cfg switches of the tactical HUD
    //
    //  Used by:  NameplateInfoPatch (role tag + T:/K: counters, ghost view)   VisualAndTactics.cs
    //            FACMapOverlay (device pictures on the open map, ghost dots)   TheFACMapOverlay.cs
    //            TheFACInGameUI (chat stays open in a round)                   TheFACInGameUI.cs
    //            FACFeatureReport (/status)                                    TheFACFeatureReport.cs
    //
    //  cfg section "9. Tactical HUD" (com.Mastfamus.The-Final-Anti-Cheat.cfg). Every switch is ON by default.
    //  The entries are bound once, from ExpertManagerPlugin.Load (InitConfig) or - when something asks earlier - lazily by Ensure().
    //  A switch that could not be bound (config not ready) reads as ON, so the HUD never silently disappears.
    //  Client-only, display only: nothing here sends anything.
    // ============================================================================
    internal static class FACTacticalConfig
    {
        internal static ConfigEntry<bool>? ShowCounters;
        internal static ConfigEntry<bool>? GhostSeesEveryone;
        internal static ConfigEntry<bool>? MapSystemMarkers;
        internal static ConfigEntry<bool>? GhostMapTracking;
        internal static ConfigEntry<bool>? KeepChatOpenInRound;
        internal static ConfigEntry<float>? MapIconSize;

        private static bool bound;

        internal static void InitConfig(ConfigFile config)
        {
            if (config == null || bound) return;

            const string section = "9. Tactical HUD";
            ShowCounters = config.Bind(section, "ShowCounters", true, "True = a live T:done/total (tasks) or K:kills counter next to your role tag during a round (and next to everybody's tag while you are dead and GhostSeesEveryone is on).");
            GhostSeesEveryone = config.Bind(section, "GhostSeesEveryone", true, "True = while you are dead every player's role and counter is shown above their name. Local display only.");
            MapSystemMarkers = config.Bind(section, "MapSystemMarkers", true, "True = the open map shows small pictures of the real devices: Admin table, Vitals, cameras / door log / binoculars,the sabotage repair panels and vents.");
            GhostMapTracking = config.Bind(section, "GhostMapTracking", true, "True = while you are dead the open map shows a dot for every player.");
            KeepChatOpenInRound = config.Bind(section, "KeepChatOpenInRound", true, "True = the chat button / box stays available inside a lobby or match (the game hides it in a few places).");
            MapIconSize = config.Bind(section, "MapIconSize", 0.38f, "Size of the device pictures on the map, in map units (the 'you are here' marker is about 0.3). 0.2 - 1.0.");
            bound = true;
        }

        /// <summary>Binds the entries on first use. Cheap to call every frame.</summary>
        internal static void Ensure()
        {
            if (bound) return;

            try
            {
                var plugin = ExpertManagerPlugin.Instance;
                if (plugin != null) InitConfig(plugin.Config);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Tactical]: config binding failed: " + ex.Message);
            }
        }

        /// <summary>The value of a switch; a switch that is not bound yet counts as ON.</summary>
        internal static bool On(ConfigEntry<bool>? entry)
        {
            return entry == null || entry.Value;
        }

        /// <summary>Size of the map pictures, clamped to a sane range.</summary>
        internal static float IconSize()
        {
            float value = MapIconSize != null ? MapIconSize.Value : 0.38f;
            return value < 0.2f ? 0.2f : (value > 1f ? 1f : value);
        }
    }
}
