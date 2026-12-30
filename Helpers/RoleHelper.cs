#nullable enable
using System;
using System.Collections.Generic;
using AmongUs.GameOptions;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC ROLE HELPER: COMPLETE COMPATIBLE ROLE REGISTER (v2.2.0 - FIXED)
    // ============================================================================
    public static class RoleHelper
    {
        private static readonly Dictionary<RoleTypes, string> roleColors = new()
        {
            { RoleTypes.CrewmateGhost, "#8CFFFF" },
            { RoleTypes.GuardianAngel, "#8CFFDB" },
            { RoleTypes.Crewmate, "#8CFFFF" },
            { RoleTypes.Scientist, "#ec7678" },
            { RoleTypes.Engineer, "#22c6cc" },
            { RoleTypes.Noisemaker, "#FFFBC9" },
            { RoleTypes.Tracker, "#eef11d" },
            { RoleTypes.Detective, "#4b81be" },
            { RoleTypes.Judge, "#6B2FBB" },
            { RoleTypes.ImpostorGhost, "#be0a0a" },
            { RoleTypes.Impostor, "#942020e5" },
            { RoleTypes.Shapeshifter, "#d60d0d" },
            { RoleTypes.Phantom, "#dd3d3d" },
            { RoleTypes.Viper, "#0bd136e8" },
            { (RoleTypes)21, "#71491e" }

        };

        // The interop shipped with the project predates game v19.0.0: it has no RoleTypes.SpiritGuide / Influencer member
        // (CS0117). The role is therefore looked up BY NAME at runtime. Null = this interop does not know the role.
        public static readonly RoleTypes? InfluencerRole = ResolveInfluencerRole();

        static RoleHelper()
        {
            if (InfluencerRole.HasValue) roleColors[InfluencerRole.Value] = "#71491e";
        }

        private static RoleTypes? ResolveInfluencerRole()
        {
            try
            {
                foreach (string candidate in new[] { "Influencer", "SpiritGuide" })
                {
                    foreach (string name in Enum.GetNames(typeof(RoleTypes)))
                    {
                        if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase))
                            return (RoleTypes)Enum.Parse(typeof(RoleTypes), name);
                    }
                }
            }
            catch { }
            return null;
        }

        public static bool IsInfluencer(RoleTypes role)
        {
            return InfluencerRole.HasValue && role == InfluencerRole.Value;
        }

        public static RoleTypes GetRoleType(byte id)
        {
            return (RoleTypes)id;
        }

        public static bool IsImpostor(this RoleTypes role)
        {
            return role is RoleTypes.Impostor 
                or RoleTypes.Shapeshifter 
                or RoleTypes.Phantom 
                or RoleTypes.ImpostorGhost 
                or RoleTypes.Viper;
        }

        public static bool IsGhost(RoleTypes role)
        {
            return role is RoleTypes.ImpostorGhost or RoleTypes.CrewmateGhost or RoleTypes.GuardianAngel || IsInfluencer(role);
        }

        public static string GetRoleName(RoleTypes role)
        {
            // The game's internal name was "Spirit Guide"; players see "Influencer"
            if (IsInfluencer(role)) return "Influencer";

         string roleKey = Enum.GetName(typeof(RoleTypes), role) ?? "Crewmate";
            return AmongUsPCMod.TheFACLocalizer.GetText(roleKey, roleKey); // fall back to the role's OWN name (it used to say "Crewmate" for every role without a translation)
        }

        public static Color GetRoleColor(RoleTypes role)
        {
            roleColors.TryGetValue(role, out var hexColor);
            _ = ColorUtility.TryParseHtmlString(hexColor ?? "#FFFFFF", out var c);
            return c;
        }

        public static string GetRoleColorCode(RoleTypes role)
        {
            roleColors.TryGetValue(role, out var hexColor);
            return hexColor ?? "#FFFFFF";
        }

        public static string GetRoleInfoForVanilla(this RoleTypes role, bool roleHelp = false)
        {
            string text = role.ToString();
            // TheFACLocalizer has GetText(key, fallback), not GetString
            return AmongUsPCMod.TheFACLocalizer.GetText($"{text}Blurb", string.Empty);
        }
    }
}
