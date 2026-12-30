using System;
using System.IO;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes;
using AmongUs.GameOptions;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace AmongUsPCMod
{
    public static class TheFACLocalLoader
    {
        public static readonly string DataFolder = Path.Combine(UnityEngine.Application.persistentDataPath, "TheFAC_Data");

               /// <summary>
        /// The most powerful translator
        /// From c++ to C# 
        /// </summary>
        public static bool TheFACTryCast<T>(this Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase obj, out T casted) 
            where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
        {
            try {
                if (obj == null) {
                    casted = default;
                    return false;
                }
                
                // Насилствено преобразуваме C++ адреса от RAM паметта към легален C# тип
                casted = obj.TryCast<T>();
                return casted != null;
            } 
            catch {
                casted = default;
                return false;
            }
        }
        public static UnityEngine.Sprite LoadTheFACSprite(string fileName, float pixelsPerUnit = 100f)
        {
            try {
                string filePath = Path.Combine(DataFolder, fileName);
                if (!File.Exists(filePath)) return null;

                byte[] fileData = File.ReadAllBytes(filePath);
                UnityEngine.Texture2D texture = new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, false);
                
                FACIl2Cpp.LoadImage(texture, fileData);
                texture.filterMode = UnityEngine.FilterMode.Bilinear;
                texture.wrapMode = UnityEngine.TextureWrapMode.Clamp;
                texture.Apply(false, true);

                UnityEngine.Rect rect = new UnityEngine.Rect(0, 0, texture.width, texture.height);
                UnityEngine.Vector2 pivot = new UnityEngine.Vector2(0.5f, 0.5f);
                return UnityEngine.Sprite.Create(texture, rect, pivot, pixelsPerUnit);
            } catch { return null; }
        }

        public static UnityEngine.AudioClip LoadTheFACAudio(string folderName, string extensionPattern)
        {
            try {
                string targetFolder = Path.Combine(DataFolder, folderName);
                if (!Directory.Exists(targetFolder)) Directory.CreateDirectory(targetFolder);

                string trackPath = Directory.GetFiles(targetFolder, extensionPattern).FirstOrDefault();
                if (string.IsNullOrEmpty(trackPath) || !File.Exists(trackPath)) return null;

                byte[] audioBytes = File.ReadAllBytes(trackPath);
                
                UnityEngine.AudioClip clip = UnityEngine.AudioClip.Create(
                    Path.GetFileNameWithoutExtension(trackPath), 
                    audioBytes.Length / 4, 
                    2, 
                    44100, 
                    false
                );
                return clip;
            } catch { return null; }
        }
    }

     // ============================================================================
    //  THE FAC SOVEREIGN INTEROP HELPERS: DIRECT TOP-LEVEL DECODERS 
    // ============================================================================
    public static class TheFACHelpers
    {
        // Преобразува GameId числото от паметта в 6-буквения код на Innersloth (Поправен от RoomCode на GameCode)
        public static string GetRoomCode(this GameStartManager instance)
        {
            if (AmongUsClient.Instance != null && AmongUsClient.Instance.GameId != 0)
            {
                return global::InnerNet.GameCode.IntToGameName(AmongUsClient.Instance.GameId);
            }
            return "UNKNOWN";
        }

        // Обхожда ролевия префаб на Innersloth нативно през правилния v2026 клас
        public static bool GetIsImpostor(this global::NetworkedPlayerInfo pInfo)
        {
            if (pInfo == null || pInfo.Role == null) return false;
            return pInfo.Role.IsImpostor;
        }
    }
}

// ============================================================================
// 🧱 СИНТАКТИЧНИ РАЗШИРЕНИЯ (Превърнати в свойства чрез GET, за да няма грешки!)
// ============================================================================
public static class GameStartManagerExtensions
{
    public static string LobbyCode(this GameStartManager instance) => AmongUsPCMod.TheFACHelpers.GetRoomCode(instance);
    public static string RoomCode(this GameStartManager instance) => AmongUsPCMod.TheFACHelpers.GetRoomCode(instance);
}

public static class AmongUsClientExtensions
{
    public static int MaxPlayers(this AmongUsClient client) => global::GameOptionsManager.Instance != null ? global::GameOptionsManager.Instance.CurrentGameOptions.MaxPlayers : 15;
    public static int maxPlayers(this AmongUsClient client) => global::GameOptionsManager.Instance != null ? global::GameOptionsManager.Instance.CurrentGameOptions.MaxPlayers : 15;
}

public static class NetworkedPlayerInfoExtensions
{
    public static bool IsImpostor(this global::NetworkedPlayerInfo pInfo) => AmongUsPCMod.TheFACHelpers.GetIsImpostor(pInfo);
}
