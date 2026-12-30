using HarmonyLib;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Impostor;
using UnityEngine;

namespace SuperNewRoles.MapCustoms;

public static class HideSporeMask
{
    internal static bool IsSporeEffectDisabled(bool hasGasMask, bool isFungle, bool fungleEnabled,
        bool disableSpores, bool impostorsOnly, bool isImpostor)
        => hasGasMask || (isFungle && fungleEnabled && disableSpores && (!impostorsOnly || isImpostor));

    private static bool CanSeeThroughSpores()
    {
        var player = ExPlayerControl.LocalPlayer;
        if (player?.Data == null || player.Data.Role == null) return false;
        bool impostorsOnly = MapEditSettingsOptions.TheFungleHideSporeMaskOnlyImpostor;
        return IsSporeEffectDisabled(
            player.Role == RoleId.Mushroomer && Mushroomer.MushroomerHasGasMask,
            MapCustomHandler.IsMapCustom(MapCustomHandler.MapCustomId.TheFungle, checkOption: false),
            MapEditSettingsOptions.TheFungleSetting,
            MapEditSettingsOptions.TheFungleHideSporeMask,
            impostorsOnly, impostorsOnly && player.IsImpostor());
    }

    internal static void Apply(Mushroom mushroom)
    {
        if (mushroom.sporeMask == null) return;
        var mask = mushroom.sporeMask.transform;
        bool hideMask = CanSeeThroughSpores();
        bool alreadyHidden = mask.localScale.x == 0f;
        if (hideMask != alreadyHidden)
            mask.localScale = hideMask ? Vector3.zero : new Vector3(2.4f, 2.4f, 1.2f);
    }

    [HarmonyPatch(typeof(Mushroom), nameof(Mushroom.FixedUpdate))]
    public static class MushroomFixedUpdatePatch
    {
        public static void Postfix(Mushroom __instance)
        {
            // 発動中の役職変更にも追従する。待機中は設定・陣営の判定を省く。
            if (__instance.sporeMask != null && __instance.sporeMask.activeSelf)
                Apply(__instance);
        }
    }

    [HarmonyPatch(typeof(Mushroom), nameof(Mushroom.TriggerSpores))]
    public static class MushroomTriggerSporesPatch
    {
        public static void Postfix(Mushroom __instance) => Apply(__instance);
    }
}
