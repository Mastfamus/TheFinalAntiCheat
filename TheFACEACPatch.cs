using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using InnerNet;

namespace AmongUsPCMod
{
  //=================================================================================
  // The FAC's EAC patch: External ban list (EAC --> External Anti Cheat). This file ensures players that have been banned globally get removed from every
  // lobby with this plugin on joining. The file gets auto downloaded on every launch first by TheFACCloudEngine (TheFACFileDownloader.cs), cached during statrtup/loading and enforced until the end of the session.
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerJoined))]
    public static class EACAntiCheatPatch
    {
        private static readonly HashSet<string> bannedIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object bannedIdentitiesLock = new object();
        private static readonly HashSet<int> enforcedClientIds = new HashSet<int>();

        [HarmonyPostfix]
        public static void Postfix([HarmonyArgument(0)] ClientData clientData)
        {
            if (clientData == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;

            try
            {
                TheFACCloudEngine.EnsureEacSync();
                LoadCachedEacList();
                EnforceForClient(clientData);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[EAC Enforcement Error]: " + ex.Message);
            }
        }

        public static bool UpdateEacList(string contents)
        {
            if (string.IsNullOrWhiteSpace(contents)) return false;

            HashSet<string> parsed = ParseIdentities(contents, out bool hasRecognizedContent);
            if (!hasRecognizedContent) return false;

            try
            {
                string eacFilePath = GetEacCachePath();
                Directory.CreateDirectory(Path.GetDirectoryName(eacFilePath));
                File.WriteAllText(eacFilePath, contents, System.Text.Encoding.UTF8);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[EAC Cache Error]: Could not save downloaded list: " + ex.Message);
            }

            lock (bannedIdentitiesLock)
            {
                bannedIdentities.Clear();
                foreach (string identity in parsed) bannedIdentities.Add(identity);
            }

            ScanCurrentLobby();
            System.Console.WriteLine($"[EAC ENFORCER]: Loaded {parsed.Count} friend-code/PUID identities.");
            return true;
        }

        public static void ScanCurrentLobby()
        {
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost || AmongUsClient.Instance.allClients == null) return;

            try
            {
                foreach (ClientData client in AmongUsClient.Instance.allClients.ToArray())
                {
                    if (client != null) EnforceForClient(client);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[EAC Lobby Scan Error]: " + ex.Message);
            }
        }

        public static void LoadCachedEacList()
        {
            try
            {
                string eacFilePath = GetEacCachePath();
                if (!File.Exists(eacFilePath)) return;

                string contents = File.ReadAllText(eacFilePath, System.Text.Encoding.UTF8);
                HashSet<string> parsed = ParseIdentities(contents, out bool hasRecognizedContent);
                if (!hasRecognizedContent) return;

                lock (bannedIdentitiesLock)
                {
                    bannedIdentities.Clear();
                    foreach (string identity in parsed) bannedIdentities.Add(identity);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[EAC Cache Error]: Could not read cached list: " + ex.Message);
            }
        }

        // internal: the 1 Hz lobby radar (FACStateValidationCore) calls this too, because at join time the character / friend code does not exist yet
    internal static void EnforceForClient(ClientData clientData)
{
    if (clientData?.Character?.Data == null || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return;
    if (clientData.Id == AmongUsClient.Instance.ClientId) return;

    string friendCode = Normalize(clientData.Character.Data.FriendCode);
    string puid = FACPlayerLookup.GetPuid(clientData.Character);
    if (string.IsNullOrEmpty(puid))
        puid = Normalize(Convert.ToString(clientData.ProductUserId));

    string puidToken = AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(puid);

    bool isBanned = false;
    string matchReason = "";

    lock (bannedIdentitiesLock)
    {
        if (friendCode.Length > 0 && bannedIdentities.Contains(friendCode))
        {
            isBanned = true;
            matchReason = "FriendCode";
        }
        else if (puid.Length > 0 && bannedIdentities.Contains(puid))
        {
            isBanned = true;
            matchReason = "Raw PUID";
        }
        else if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsMaskedToken(puidToken) && bannedIdentities.Contains(puidToken))
        {
            string vaultedRawPuid = AmongUsPCMod.AntiCheat.FACIdentityRegistry.ResolveFromVault(puidToken);

            if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsValidRawPuid(vaultedRawPuid))
            {
                if (string.Equals(vaultedRawPuid, puid, StringComparison.OrdinalIgnoreCase))
                {
                    isBanned = true;
                    matchReason = "Vault-Verified PUID";
                }
            }
            else if (AmongUsPCMod.AntiCheat.FACIdentityRegistry.IsValidRawPuid(puid))
            {
                AmongUsPCMod.AntiCheat.FACIdentityRegistry.StoreInVault(puidToken, puid);
                isBanned = true;
                matchReason = "PUID Token (Bound to Vault)";
            }
        }
    }

    if (!isBanned || !enforcedClientIds.Add(clientData.Id)) return;

    ExpertManagerPlugin.PunishPlayer(clientData, $"EAC list match ({matchReason})", 0);
    ExpertManagerPlugin.AppendRuntimeLog($"[EACMatch] Reason={matchReason} ClientId={clientData.Id} FriendCode={friendCode} Token={puidToken} RawPUID={puid}");
    System.Console.WriteLine($"[EAC ENFORCER]: Matched and kicked client {clientData.Id} ({matchReason}).");
}


        [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
        [HarmonyPostfix]
        public static void OnPlayerLeft([HarmonyArgument(0)] ClientData clientData)
        {
            if (clientData != null) enforcedClientIds.Remove(clientData.Id);
        }

        private static HashSet<string> ParseIdentities(string contents, out bool hasRecognizedContent)
        {
            var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            hasRecognizedContent = false;

            foreach (string rawLine in contents.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    hasRecognizedContent = true;
                    continue;
                }

                foreach (string rawField in line.Split('|', ';'))
                {
                    string field = rawField.Trim();
                    if (field.Length == 0) continue;

                    int separator = field.IndexOfAny(new[] { ':', '=' });
                    if (separator > 0)
                    {
                        string key = field.Substring(0, separator).Trim().Replace(" ", "").ToLowerInvariant();
                        string value = Normalize(field.Substring(separator + 1));
                        if (value.Length == 0) continue;

                        if (key.Contains("friendcode") || key == "fc" || key.Contains("puid") || key.Contains("productuserid"))
                        {
                            results.Add(value);
                            hasRecognizedContent = true;
                        }

                        continue;
                    }

                    string identity = Normalize(field);
                    if (identity.Length > 0)
                    {
                        results.Add(identity);
                        hasRecognizedContent = true;
                    }
                }
            }

            return results;
        }

        private static string GetEacCachePath()
        {
            return Path.Combine(ExpertManagerPlugin.FAC_DataFolder, TheFACCloudEngine.EacFileName);
        }

        private static string Normalize(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();
        }
    }
}
