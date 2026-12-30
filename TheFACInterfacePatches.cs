using System;
using HarmonyLib;
using UnityEngine;
using TMPro;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC INTERFACE PATCHES: VRAM STAMP & CURSOR
    // ============================================================================
    [HarmonyPatch]
    public static class TheFACInterfacePatches
    {

        /// <summary>
        ///  old mod stamp hook
        /// </summary>
        [HarmonyPatch(typeof(global::MainMenuManager), nameof(global::MainMenuManager.Start))]
        [HarmonyPostfix]
        public static void MainMenuManager_Start_Postfix()
        {
        }

        /// <summary>
        /// Old unused hook for the cursur
        /// </summary>
        [HarmonyPatch(typeof(global::GameStartManager), nameof(global::GameStartManager.Start))]
        [HarmonyPostfix]
        public static void GameStartManager_Start_Postfix() { }
    }
}
