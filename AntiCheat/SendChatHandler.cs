#nullable enable
using System;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // SendChat: ordinary player chat. The chat word kicker lives in ToxicChatHandler (AddChat prefix, whole-word match, immune list); this handler used to
    // run a second, broken copy of it (it read FAC_KickWords, a list nothing ever filled) and banned any living player who chatted in a round, which
    // also hit people whose message was sent a moment before the round / meeting changed on the host.
    // Now: only a living player chatting in a live round, only after the phase has been stable for 5 s, heuristic tier.
    internal sealed class SendChatHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)global::RpcCalls.SendChat;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled(5f)) return true;
            PlayerControl player = sender!;

            try
            {
                if (AmongUsClient.Instance.GameState != InnerNetClient.GameStates.Started || global::MeetingHud.Instance != null) return true;
                if (player.Data.IsDead) return true;                       // ghost chat is vanilla
                if (FACAdminProxyEngine.IsVip(player)) return true;        // VIP commands (/rules1 ...) may be typed in a round by the FAC chat

                return Violation(player, "Living player sent a chat line during a live round", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Chat Shield]: {ex.Message}");
            }
            return true;
        }
    }
}