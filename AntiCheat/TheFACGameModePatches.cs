#nullable enable
using System;
using HarmonyLib;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC GAME MODE HOOKS (v1.0.0): the Harmony side of TheFACGameModes.cs
    //
    //  Every hook runs on every client but does something on the HOST only (FACGameModes.Active checks it), and none of them sends anything:
    //  a prefix that returns false is the host answering "no" to a request, which is exactly how the vanilla host refuses a kill or a report.
    //  Every prefix is wrapped in try/catch and fails OPEN (returns true): a hook problem must never block a legit action.
    //
    //  Targets that are not confirmed by a type dump are patched BY NAME (PlayerControl.CheckMurder / Shapeshift / ReportDeadBody,
    //  ShipStatus.CloseDoorsOfType). If one of them does not exist in this game version, PatchAllIsolated prints "[THE FAC PATCH FAILED]" for that class
    //  and /apiscan lists it as MISSING with the closest real names; the other hooks keep working.
    // ============================================================================

    // ---------------------------------------------------------------------------- kills: the host decides (CheckMurder is the client's REQUEST)
    [HarmonyPatch(typeof(global::PlayerControl), "CheckMurder")]
    internal static class FACGameModeCheckMurderPatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        public static bool Prefix(global::PlayerControl __instance, [HarmonyArgument(0)] global::PlayerControl target)
        {
            try { return FACGameModes.OnCheckMurder(__instance, target); }
            catch { return true; }
        }
    }

    // ---------------------------------------------------------------------------- Shift & Seek: who did the seeker shapeshift into? (runs on every client)
    [HarmonyPatch(typeof(global::PlayerControl), "Shapeshift")]
    internal static class FACGameModeShapeshiftPatch
    {
        [HarmonyPostfix]
        public static void Postfix(global::PlayerControl __instance, [HarmonyArgument(0)] global::PlayerControl target)
        {
            try { FACGameModes.OnShapeshift(__instance, target); }
            catch { }
        }
    }

    // ---------------------------------------------------------------------------- reports + emergency button (a null target is the emergency button)
    [HarmonyPatch(typeof(global::PlayerControl), "ReportDeadBody")]
    internal static class FACGameModeReportPatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        public static bool Prefix(global::PlayerControl __instance, object[] __args)
        {
            try
            {
                bool emergency = __args == null || __args.Length == 0 || __args[0] == null;
                return FACGameModes.OnReportAttempt(__instance, emergency);
            }
            catch { return true; }
        }
    }

    // ---------------------------------------------------------------------------- sabotage menu (confirmed by the type dump: UpdateSystem(PlayerControl, MessageReader))
    // The payload of a Sabotage request is one byte: the SystemTypes of the sabotage that is asked for.
    [HarmonyPatch(typeof(global::SabotageSystemType), nameof(global::SabotageSystemType.UpdateSystem))]
    internal static class FACGameModeSabotagePatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        public static bool Prefix([HarmonyArgument(0)] global::PlayerControl player, [HarmonyArgument(1)] Hazel.MessageReader msgReader)
        {
            Hazel.MessageReader? peek = null;
            try
            {
                if (!FACGameModes.Active || msgReader == null) return true;

                // a COPY is read: the game's own reader stays untouched
                peek = Hazel.MessageReader.Get(msgReader);
                byte systemId = peek.ReadByte();
                return FACGameModes.OnSabotageAttempt(player, systemId);
            }
            catch { return true; } // fail open: never block on a parse problem
            finally { peek?.Recycle(); }
        }
    }

    // ---------------------------------------------------------------------------- door sabotage (confirmed by the type dump: CloseDoorsOfType(SystemTypes))
    [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.CloseDoorsOfType))]
    internal static class FACGameModeDoorsPatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        public static bool Prefix()
        {
            try { return FACGameModes.OnDoorClose(); }
            catch { return true; }
        }
    }

    // ---------------------------------------------------------------------------- lifecycle
    [HarmonyPatch]
    internal static class FACGameModeLifecycle
    {
        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart() => FACGameModes.OnLobbyStart();

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void OnRoundBegin() => FACGameModes.OnRoundBegin();
    }
}
