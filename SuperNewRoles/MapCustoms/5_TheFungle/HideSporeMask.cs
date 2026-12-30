using HarmonyLib;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Impostor;

namespace SuperNewRoles.MapCustoms;
public static class HideSporeMask
{
    internal static bool IsSporeEffectDisabled(bool hasGasMask, bool isFungle, bool fungleEnabled,
        bool disableSpores, bool impostorsOnly, bool isImpostor)
        => hasGasMask || (isFungle && fungleEnabled && disableSpores && (!impostorsOnly || isImpostor));

    [HarmonyPatch(typeof(Mushroom), nameof(Mushroom.FixedUpdate))]
    public static class MushroomFixedUpdatePatch
    {
        public static bool CanUseGasMask()
        {
            var player = ExPlayerControl.LocalPlayer;
            if (player == null) return false;
            return IsSporeEffectDisabled(
                player.Role == RoleId.Mushroomer && Mushroomer.MushroomerHasGasMask,
                MapCustomHandler.IsMapCustom(MapCustomHandler.MapCustomId.TheFungle, checkOption: false),
                MapEditSettingsOptions.TheFungleSetting, MapEditSettingsOptions.TheFungleHideSporeMask,
                MapEditSettingsOptions.TheFungleHideSporeMaskOnlyImpostor, player.IsImpostor());
        }
        public static void Postfix(Mushroom __instance)
        {
            if (CanUseGasMask())
                __instance.sporeMask.transform.localScale = new(0, 0, 0);
            else if (__instance.sporeMask.transform.localScale.x == 0)
                __instance.sporeMask.transform.localScale = new(2.4f, 2.4f, 1.2f);
        }
    }
}
