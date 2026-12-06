using HarmonyLib;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.SetRole))]
internal static class CloseHauntOnRoleChangePatch
{
    private static void Prefix([HarmonyArgument(0)] PlayerControl player) => CloseHaunt(player);

    internal static void CloseHaunt(PlayerControl player)
    {
        if (player == null || player != PlayerControl.LocalPlayer) return;

        // The new role can hide the ability button and interrupt the menu's close animation.
        var hauntMenu = Minigame.Instance?.TryCast<HauntMenuMinigame>();
        if (hauntMenu == null) return;
        if (hauntMenu.amClosing == Minigame.CloseState.None)
            hauntMenu.ForceClose();
        else
            UnityEngine.Object.Destroy(hauntMenu.gameObject);
    }
}
