#nullable enable
using Hazel;
using InnerNet;
using UnityEngine;
using System.Linq;
using System.Collections.Generic;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // ============================================================================
    //  SECURE RPC HANDLER (base class of every validator)  v2.0.0
    //
    //  A handler is a VALIDATOR: BetterHandle answers "let the packet through" (true) or "drop it" (false). The vanilla game does the real work, a
    //  handler never re-executes a kill / protect / shapeshift itself. Verdicts go through Violation() (one funnel, see FACRpcRouterRegistry.Report):
    //  alarm + HUD line + log always, a kick only when the tier is enforced in the cfg.
    // ============================================================================
    internal abstract class SecureRPCHandler
    {
        internal virtual byte CallId => byte.MaxValue;
        internal virtual byte GameDataTag => byte.MaxValue;

        /// <summary>
        /// true = the handler is intentionally NOT registered (its RPC id / payload is unverified, or it needs a hook that does not exist yet).
        /// The registry then reports it as dormant instead of a "duplicate CallId" warning.
        /// </summary>
        internal virtual bool IsDormant => false;
        
         private static readonly System.Collections.Generic.Dictionary<(byte playerId, byte callId), (float windowStart, int count)> _cosmeticBurst = new();

protected bool CheckCosmeticRateLimit(PlayerControl player, string slotName)
{
    if (!Settled(8f)) return true; // Ignore initial lobby join / scene load burst

    float now = UnityEngine.Time.realtimeSinceStartup;
    var key = (player.PlayerId, CallId);

    if (ExpertManagerPlugin.BlockCosmeticSpam)
    {
        if (_cosmeticBurst.TryGetValue(key, out var entry) && (now - entry.windowStart) < 7f)
        {
            entry.count++;
            _cosmeticBurst[key] = entry;

            // Allow up to 4 changes in 2.5s to absorb host lag spikes where packets arrive in the same frame
            if (entry.count >= 7)
            {
                if (ExpertManagerPlugin.KickCosmeticSpammers)
                {
                    var client = FACPlayerLookup.FindClient(player);
                    if (client != null)
                        ExpertManagerPlugin.PunishPlayer(client, $"[THE FAC RPC Handlers]: Cosmetic {slotName} spam ({entry.count} changes in {now - entry.windowStart:0.1}s)", 1);
                    return false;
                }
                return Violation(player, $"Cosmetic {slotName} spam ({entry.count} changes in {now - entry.windowStart:0.1}s)", FACViolationTier.Heuristic);
            }
        }
        else
        {
            _cosmeticBurst[key] = (now, 1);
        }
    }

    if (!FACGameModes.Active &&
        AmongUsClient.Instance != null &&
        AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started)
    {
        return Violation(player, $"Cosmetic {slotName} change during a live round", FACViolationTier.Heuristic);
    }

    return true;
}

        /// <summary>
        ///  ANTI-HOST SPOOF GATE for RPCs that only the HOST ever sends (FACRpcRouterRegistry.IsHostOnlyRpc: BootFromVent, MurderPlayer, ProtectPlayer).
        ///  A remote sender of one of those is a spoof attempt.
        ///  For every other id (CheckMurder, CompleteTask, EnterVent, ReportDeadBody ...) a vanilla CLIENT legitimately sends the RPC to the host, so the
        ///  gate lets it through: the old version treated every non-admin sender as a spoof, which would have kicked every impostor that kills.
        ///  True = fine, false = drop the packet.
        /// </summary>
        protected bool VerifyCommandAuthority(PlayerControl? sender, byte callId)
        {
            if (sender == null || sender.Data == null || AmongUsClient.Instance == null) return false;

            // Local machine bypass
            if (sender.AmOwner) return true;

            // Enforce Host-Only restriction rules
            if (!AmongUsClient.Instance.AmHost) return true;

            // a client -> host request: nothing to gate here
            if (!FACRpcRouterRegistry.IsHostOnlyRpc(callId)) return true;

            // staff / global operators are never judged (same rule as ExpertManagerPlugin.PunishPlayer)
            string friendCode = (sender.Data.FriendCode ?? "").Trim().ToLowerInvariant();
            string puid = FACPlayerLookup.GetPuid(sender);
            if (ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, puid)) return true;

            // Fail-open if the connection can't be resolved: never punish on a failed lookup.
            var senderClient = FACPlayerLookup.FindClient(sender);
            if (senderClient == null || senderClient.Id == AmongUsClient.Instance.HostId) return true;

            System.Console.WriteLine($"[FAC ANTI-SPOOF]: Threat '{sender.Data.PlayerName}' sent a host-only RPC {callId}.");
            return Violation(sender, $"{sender.Data.PlayerName} tried to gain host authority when they weren't the host. Packets have been blocked! (RPC: {callId})", FACViolationTier.Provable);
        }

        /// <summary>Reports a violation. Returns what BetterHandle should return: true = let the packet through, false = drop it.</summary>
        protected static bool Violation(PlayerControl sender, string reason, FACViolationTier tier)
        {
            return FACRpcRouterRegistry.Report(sender, reason, tier);
        }

        /// <summary>
        /// True when the game has been in the same phase (lobby / round / intro / meeting / exile) for at least this long. State-dependent checks only run
        /// then: right after a phase change the host and the sender disagree about the state for a moment.
        /// </summary>
        protected static bool Settled(float seconds = 4f)
        {
            return FACRpcRouterRegistry.SettledFor(seconds);
        }
         private static readonly Dictionary<byte, float> _lastTransitionAt = new();
private static float _lastMeetingStartedAt = -10f;
private const float TransitionGraceSeconds = 3.0f;

/// <summary>
/// Records when a player enters/exits a vent, ladder, moving platform, or meeting
/// so delayed packets arriving up to 3.0s later don't trigger false positives.
/// </summary>
protected static void MarkTransitionState(byte playerId)
{
    _lastTransitionAt[playerId] = Time.realtimeSinceStartup;
}

protected static bool IsInTransitionGrace(PlayerControl player)
{
    float now = Time.realtimeSinceStartup;

    if (GameState.IsMeeting || GameState.IsExilling)
    {
        _lastMeetingStartedAt = now;
        return true;
    }

    // Also allow 3.0s right after a meeting ends / exile finishes
    if (now - _lastMeetingStartedAt <= TransitionGraceSeconds)
        return true;

    if (player.inVent || player.inMovingPlat || player.onLadder)
    {
        _lastTransitionAt[player.PlayerId] = now;
        return true;
    }

    return _lastTransitionAt.TryGetValue(player.PlayerId, out float lastAt) &&
           (now - lastAt) <= TransitionGraceSeconds;
}
           
        private static readonly Dictionary<(byte playerId, byte broadcastCallId), float> _approvedBroadcasts = new();

/*
/// <summary>
/// Call this in Check* handlers (CheckMurder, CheckProtect, CheckShapeshift, CheckVanish, CheckAppear)
/// when a client's request passes validation, so the host's resulting broadcast isn't flagged as an injection.
/// </summary>
protected static void ApproveHostBroadcast(byte playerId, RpcCalls broadcastRpc, float windowSeconds = 2.5f)
{
    _approvedBroadcasts[(playerId, (byte)broadcastRpc)] = Time.realtimeSinceStartup + windowSeconds;
}

/// <summary>
/// Call this in Host -> All broadcast handlers (MurderPlayer, ProtectPlayer, Shapeshift, RejectShapeshift, StartVanish, StartAppear).
/// Returns true if the host legitimately approved this broadcast recently; false if a hacker injected it directly.
/// </summary>
protected static bool ConsumeHostBroadcastApproval(byte playerId, byte broadcastCallId)
{
    var key = (playerId, broadcastCallId);
    if (_approvedBroadcasts.TryGetValue(key, out float expiresAt))
    {
        if (Time.realtimeSinceStartup <= expiresAt)
            return true;

        _approvedBroadcasts.Remove(key);
    }
    return false;
}


*/
               protected static bool ShouldJudge(PlayerControl? sender)
        {
            if (sender == null || sender.Data == null || sender.AmOwner) return false;
            if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost) return false;
            if (ExpertManagerPlugin.PassiveMode) return false;

            string friendCode = (sender.Data.FriendCode ?? "").Trim().ToLowerInvariant();
            string puid = FACPlayerLookup.GetPuid(sender);
            if (ExpertManagerPlugin.IsProtectedFromPunishment(friendCode, puid)) return false;

            return true;
        }


        internal virtual void Handle(PlayerControl? sender, MessageReader reader) { }
        internal virtual void HandleGameData(MessageReader reader) { }
        internal virtual bool HandleAntiCheatCancel(PlayerControl? sender, MessageReader reader) => true;
        internal virtual void HandleAntiCheat(PlayerControl? sender, MessageReader reader) { }
        internal virtual bool BetterHandle(PlayerControl? sender, MessageReader reader) => true;
    }
}
