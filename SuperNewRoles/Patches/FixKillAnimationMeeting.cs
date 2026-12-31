using System.Collections.Generic;
using HarmonyLib;
using SuperNewRoles.CustomCosmetics;
using SuperNewRoles.CustomCosmetics.CosmeticsPlayer;
using SuperNewRoles.Modules;

namespace SuperNewRoles.Patches;

internal static class KillOverlayPlayerDataPatch
{
    internal readonly record struct Accessories(string Hat2, string Visor2, bool HideVisors);

    // ネイティブ側のキューを経由しても、同じ初期化データの装備を参照できるようにする。
    private static readonly Dictionary<nint, (KillOverlayInitData Data, Accessories Killer, Accessories Victim)> Pending = new();

    private static (Accessories Killer, Accessories Victim)? currentAccessories;

    [HarmonyPatch(typeof(KillOverlay), nameof(KillOverlay.ShowKillAnimation), [typeof(NetworkedPlayerInfo), typeof(NetworkedPlayerInfo)])]
    private static class CaptureDefaultAnimationPatch
    {
        private static void Prefix(NetworkedPlayerInfo killer, NetworkedPlayerInfo victim,
            out (Accessories Killer, Accessories Victim)? __state)
            => CapturePlayersPatch.Prefix(killer, victim, out __state);

        private static void Finalizer((Accessories Killer, Accessories Victim)? __state) => currentAccessories = __state;
    }

    [HarmonyPatch(typeof(KillOverlay), nameof(KillOverlay.ShowKillAnimation), [typeof(OverlayKillAnimation), typeof(NetworkedPlayerInfo), typeof(NetworkedPlayerInfo)])]
    private static class CapturePlayersPatch
    {
        internal static void Prefix(NetworkedPlayerInfo killer, NetworkedPlayerInfo victim,
            out (Accessories Killer, Accessories Victim)? __state)
        {
            __state = currentAccessories;
            currentAccessories = CustomCosmeticsLoader.IsRuntimeEnabled ? (Capture(killer), Capture(victim)) : null;
        }

        private static void Finalizer((Accessories Killer, Accessories Victim)? __state) => currentAccessories = __state;
    }

    [HarmonyPatch(typeof(KillOverlay), nameof(KillOverlay.ShowKillAnimation), [typeof(OverlayKillAnimation), typeof(KillOverlayInitData)])]
    private static class QueueAnimationPatch
    {
        private static void Prefix(KillOverlayInitData initData)
        {
            if (initData != null && currentAccessories is { } accessories)
                Pending[initData.Pointer] = (initData, accessories.Killer, accessories.Victim);
        }
    }

    internal static (Accessories Killer, Accessories Victim) Take(KillOverlayInitData data)
        => Pending.Remove(data.Pointer, out var accessories)
            ? (accessories.Killer, accessories.Victim)
            : currentAccessories ?? (FindAccessories(data.killerOutfit), FindAccessories(data.victimOutfit));

    private static Accessories FindAccessories(NetworkedPlayerInfo.PlayerOutfit outfit)
    {
        if (outfit == null || PlayerControl.AllPlayerControls == null) return default;
        PlayerControl match = null;
        foreach (var player in PlayerControl.AllPlayerControls)
        {
            if (player == null || player.CurrentOutfit?.Pointer != outfit.Pointer) continue;
            if (match != null) return default;
            match = player;
        }
        return Capture(match?.Data);
    }

    internal static void Clear() => Pending.Clear();

    private static Accessories Capture(NetworkedPlayerInfo player)
    {
        bool hideVisors = player?.Role?.IsImpostor == true && ModHelpers.IsHnS();
        var source = player?.Object;
        if (source == null || source.cosmetics == null) return new(null, null, hideVisors);

        var layer = CustomCosmeticsLayers.ExistsOrInitialize(source.cosmetics);
        var hatLayer = layer?.hat2;
        var visorLayer = layer?.visor2;
        string hat2 = hatLayer?.Hat?.ProdId;
        string visor2 = visorLayer?.Visor?.ProdId;
        if (source == PlayerControl.LocalPlayer && source.CurrentOutfitType == PlayerOutfitType.Default)
        {
            if (hatLayer?.CurrentHatType == CustomOutfitType.Default && string.IsNullOrEmpty(hat2))
                hat2 = CustomCosmeticsSaver.CurrentHat2Id;
            if (visorLayer?.CurrentVisorType == CustomOutfitType.Default && string.IsNullOrEmpty(visor2))
                visor2 = CustomCosmeticsSaver.CurrentVisor2Id;
        }
        return new(hat2, visor2, hideVisors);
    }
}
[HarmonyPatch(typeof(OverlayKillAnimation), nameof(OverlayKillAnimation.Initialize))]
public static class OverlayKillAnimationInitializePatch
{
    public static void Postfix(OverlayKillAnimation __instance, KillOverlayInitData initData)
    {
        if (CustomCosmeticsLoader.IsRuntimeEnabled && initData != null)
        {
            var (killer, victim) = KillOverlayPlayerDataPatch.Take(initData);
            ApplyCosmetics(__instance.victimParts?.cosmetics, initData.victimOutfit, victim, __instance.LeftFacingVictim);
            ApplyCosmetics(__instance.killerParts?.cosmetics, initData.killerOutfit, killer, faceLeft: false);
        }
        if (MeetingHud.Instance == null) return;
        ModHelpers.UpdateMeetingHudMaskAreas(false);
    }

    private static void ApplyCosmetics(CosmeticsLayer cosmetics, NetworkedPlayerInfo.PlayerOutfit outfit, KillOverlayPlayerDataPatch.Accessories accessories, bool faceLeft)
    {
        if (cosmetics == null || outfit == null) return;
        var layer = CustomCosmeticsLayers.ExistsOrInitialize(cosmetics);
        if (layer == null) return;
        layer.hat2.SetShouldFaceLeft(faceLeft);
        layer.hat2.SetHat(accessories.Hat2, outfit.ColorId);
        layer.AttachKillOverlayVisors(faceLeft);
        layer.visor1.SetVisor(accessories.HideVisors ? VisorData.EmptyId : outfit.VisorId ?? string.Empty, outfit.ColorId);
        layer.visor2.SetVisor(accessories.HideVisors ? VisorData.EmptyId : accessories.Visor2 ?? string.Empty, outfit.ColorId);
        layer.hat2.Visible = true;
        layer.visor1.Visible = !accessories.HideVisors;
        layer.visor2.Visible = !accessories.HideVisors;
    }
}
[HarmonyPatch(typeof(OverlayKillAnimation), nameof(OverlayKillAnimation.OnDestroy))]
public static class OverlayKillAnimationOnDestroyPatch
{
    public static void Postfix(OverlayKillAnimation __instance)
    {
        if (MeetingHud.Instance == null) return;
        ModHelpers.UpdateMeetingHudMaskAreas(true);
    }
}
