#nullable enable
using System;
using InnerNet;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC PLAYER LOOKUP (v1.0.0)
    //
    //  One place that resolves  PlayerControl <-> connection (ClientData) <-> PUID.
    //
    //  PlayerControl.PlayerId is the 0..15 player SLOT.
    //  ClientData.Id / InnerNetObject.OwnerId is the per-session CLIENT id.
    //  They are different numbers: never compare one against the other (that is how the old
    //  `c.Id == player.PlayerId` lookups ended up pointing at the wrong connection).
    //
    //  Local bookkeeping only: nothing in here sends an RPC or touches the network.
    // ============================================================================
    internal static class FACPlayerLookup
    {
        /// <summary>The connection that owns this player, or null if it can't be resolved.</summary>
        internal static ClientData? FindClient(PlayerControl? player)
        {
            try
            {
                if (player == null || AmongUsClient.Instance == null || AmongUsClient.Instance.allClients == null) return null;

                var clients = AmongUsClient.Instance.allClients.ToArray();

                // 1) canonical: the object's OwnerId is the owning client's id
                foreach (var client in clients)
                {
                    if (client != null && client.Id == player.OwnerId) return client;
                }

                // 2) fallback: the client's Character points back at the player's slot
                foreach (var client in clients)
                {
                    if (client != null && client.Character != null && client.Character.PlayerId == player.PlayerId) return client;
                }
            }
            catch { }

            return null;
        }
        
         /// <summary>
/// Resolves a player by 0..15 slot ID or partial/exact name.
/// Returns the matched PlayerControl, or null with a descriptive reason when not found or ambiguous.
/// </summary>
internal static PlayerControl? ResolvePlayer(string query, out string error)
{
    error = string.Empty;
    if (string.IsNullOrWhiteSpace(query))
    {
        error = "No player ID or name provided.";
        return null;
    }

    string trimmed = query.Trim();

    try
    {
        var allPlayers = PlayerControl.AllPlayerControls != null
            ? PlayerControl.AllPlayerControls.ToArray()
            : Array.Empty<PlayerControl>();

        if (int.TryParse(trimmed, out int slotId))
        {
            foreach (var p in allPlayers)
            {
                if (p != null && p.Data != null && p.PlayerId == slotId) return p;
            }
            error = $"Player ID {slotId} was not found.";
            return null;
        }

        var partialMatches = new System.Collections.Generic.List<PlayerControl>();
        foreach (var p in allPlayers)
        {
            if (p == null || p.Data == null) continue;
            string pName = p.Data.PlayerName ?? string.Empty;

            if (string.Equals(pName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return p; // Exact match wins immediately
            }

            if (pName.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                partialMatches.Add(p);
            }
        }

        if (partialMatches.Count == 0)
        {
            error = $"No player matching '{trimmed}'.";
            return null;
        }

        if (partialMatches.Count > 1)
        {
            var labels = new System.Collections.Generic.List<string>();
            foreach (var m in partialMatches)
            {
                labels.Add($"{m.Data.PlayerName} ({m.PlayerId})");
            }
            error = $"Multiple matches for '{trimmed}': {string.Join(", ", labels)}. Use ID.";
            return null;
        }

        return partialMatches[0];
    }
    catch (Exception ex)
    {
        error = "Lookup failed: " + ex.Message;
        return null;
    }
}

        /// <summary>
        /// The player's real Product User Id (lower-case, trimmed), or "" when unknown.
        /// Same value TheFACAdmins_AntiBlackscreenPatch.GetProductUserId produces for the admin list.
        /// </summary>
        internal static string GetPuid(PlayerControl? player)
{
    try
    {
        if (player == null) return string.Empty;

        string puid = string.Empty;

        // 1. Check ClientData.ProductUserId (same source FACBotGuard uses)
        var client = FindClient(player);
        if (client != null && !string.IsNullOrWhiteSpace(client.ProductUserId))
        {
            puid = client.ProductUserId.Trim().ToLowerInvariant();
        }

        // 2. Fallback to PlayerControl.Puid
        if (puid.Length < 32 && !string.IsNullOrWhiteSpace(player.Puid))
        {
            puid = player.Puid.Trim().ToLowerInvariant();
        }

        // 3. Fallback to NetworkedPlayerInfo.Puid
        if (puid.Length < 32 && player.Data != null && !string.IsNullOrWhiteSpace(player.Data.Puid))
        {
            puid = player.Data.Puid.Trim().ToLowerInvariant();
        }

        if (puid.Length >= 16)
        {
            // Ensures the 9-char token -> 32-char raw PUID link is saved to id_vault.json
            AmongUsPCMod.AntiCheat.FACIdentityRegistry.ComputeMaskedToken(puid);
            return puid;
        }
    }
    catch { }

    return string.Empty;
}


        /// <summary>Finds the player that owns a PlayerControl, PlayerPhysics or CustomNetworkTransform with this netId.</summary>
        internal static PlayerControl? FindPlayerByNetId(uint netId)
        {
            try
            {
                foreach (var p in PlayerControl.AllPlayerControls.ToArray())
                {
                    if (p == null) continue;
                    if (p.NetId == netId) return p;
                    if (p.MyPhysics != null && p.MyPhysics.NetId == netId) return p;
                    if (p.NetTransform != null && p.NetTransform.NetId == netId) return p;
                }
            }
            catch { }

            return null;
        }

        /// <summary>Finds the player whose CustomNetworkTransform (movement data) has this netId.</summary>
        internal static PlayerControl? FindPlayerByTransformNetId(uint netId)
        {
            try
            {
                foreach (var p in PlayerControl.AllPlayerControls.ToArray())
                {
                    if (p != null && p.NetTransform != null && p.NetTransform.NetId == netId) return p;
                }
            }
            catch { }

            return null;
        }
    }
}
