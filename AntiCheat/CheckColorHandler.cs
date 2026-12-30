#nullable enable
using System;
using Hazel;
using InnerNet;

namespace AmongUsPCMod.AntiCheat.Handlers
{
    // CheckColor (RPC 7) = Client -> Host color request in lobby: [byte colorId]
    internal sealed class CheckColorHandler : SecureRPCHandler
    {
        internal override byte CallId => (byte)RpcCalls.CheckColor;

        internal override bool BetterHandle(PlayerControl? sender, MessageReader reader)
        {
            if (!ShouldJudge(sender) || !Settled(8f) || FACGameModes.Active) return true;
            PlayerControl player = sender!;

            try
            {
                if (AmongUsClient.Instance != null && AmongUsClient.Instance.GameState == InnerNetClient.GameStates.Started)
                    return Violation(player, "Color change request (CheckColor) during a live round", FACViolationTier.Heuristic);

                if (reader.BytesRemaining >= 1)
                {
                    byte colorId = reader.ReadByte();
                    if (Palette.PlayerColors != null && colorId >= Palette.PlayerColors.Length)
                        return Violation(player, $"Out-of-bounds color ID requested ({colorId})", FACViolationTier.Provable);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC Color Check]: {ex.Message}");
            }
            return true;
        }
    }
}
