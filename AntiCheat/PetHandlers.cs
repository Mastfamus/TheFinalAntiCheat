#nullable enable
using System;
using Hazel;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // Pet: a client pets ITS OWN pet. A player with no pet equipped cannot send it (heuristic tier: the outfit may lag behind on the host).
    internal sealed class PetHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.Pet;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled()) return true;
            PlayerControl player = sender!;

            try
            {
                if (player.CurrentOutfit == null) return true;
                if (player.CurrentOutfit.PetId == PetData.EmptyId)
                    return Violation(player, "Pet RPC from a player with no pet equipped", FACViolationTier.Heuristic);
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Pet Check]: {ex.Message}");
            }
            return true;
        }
    }
}