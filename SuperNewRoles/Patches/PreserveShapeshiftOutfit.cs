using System;
using HarmonyLib;

namespace SuperNewRoles.Patches;

internal static class PreserveShapeshiftOutfit
{
    private const PlayerOutfitType Shifted = PlayerOutfitType.Shapeshifted;

    // Deserialize は Outfits を作り直した直後、戻る前に ResetAnimState を呼ぶ。
    // その呼び出しの間だけ、同期前の変身衣装を同じプレイヤーに引き継ぐ。
    [ThreadStatic]
    private static (NetworkedPlayerInfo Data, NetworkedPlayerInfo.PlayerOutfit Outfit) pending;

    [HarmonyPatch(typeof(NetworkedPlayerInfo), nameof(NetworkedPlayerInfo.Deserialize))]
    private static class DeserializePatch
    {
        private static void Prefix(NetworkedPlayerInfo __instance, bool initialState,
            out (NetworkedPlayerInfo Data, NetworkedPlayerInfo.PlayerOutfit Outfit) __state)
        {
            __state = pending;
            pending = default;
            if (initialState || __instance.Object == null || __instance.Object.CurrentOutfitType != Shifted)
                return;

            var outfits = __instance.Outfits;
            if (outfits != null && outfits.ContainsKey(Shifted))
                pending = (__instance, outfits[Shifted]);
        }

        private static void Finalizer((NetworkedPlayerInfo Data, NetworkedPlayerInfo.PlayerOutfit Outfit) __state)
            => pending = __state;
    }

    [HarmonyPatch(typeof(PlayerPhysics), nameof(PlayerPhysics.ResetAnimState))]
    private static class ResetAnimStatePatch
    {
        private static void Prefix(PlayerPhysics __instance)
        {
            var (data, outfit) = pending;
            if (data == null || outfit == null) return;
            var player = __instance.myPlayer;
            if (player == null || player.Data != data || player.CurrentOutfitType != Shifted) return;

            // ホストから変身衣装も届いた場合は受信した内容を優先する。
            var outfits = data.Outfits;
            if (outfits != null && !outfits.ContainsKey(Shifted))
                outfits[Shifted] = outfit;
        }
    }
}
