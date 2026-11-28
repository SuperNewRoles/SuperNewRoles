using HarmonyLib;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(SceneChanger), nameof(SceneChanger.ExitGame))]
internal static class ApplicationExitTrace
{
    private static void Prefix()
    {
        SuperNewRolesPlugin.Logger?.LogInfo("[ApplicationExit] SceneChanger.ExitGame begin");
    }

    private static void Postfix()
    {
        SuperNewRolesPlugin.Logger?.LogInfo("[ApplicationExit] SceneChanger.ExitGame returned");
    }
}
