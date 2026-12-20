using HarmonyLib;

namespace SuperNewRoles.Patches;

internal sealed class ApplicationQuitObserver : UnityEngine.MonoBehaviour
{
    // 終了が確定したときだけ記録する。ロビー退出や終了要求のキャンセルでは変更しない。
    internal static bool IsQuitting { get; private set; }

    public void OnApplicationQuit() => IsQuitting = true;
}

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

// 終了中の切断通知から ControllerManager が破棄済みの EOSManager を再生成するのを防ぐ。
// Show で UI が有効になる経路と、表示要求が既に保留されている経路の両方を止める。
[HarmonyPatch(typeof(DisconnectPopup), nameof(DisconnectPopup.Show))]
internal static class SuppressDisconnectPopupOnQuit
{
    private static bool Prefix() => !ApplicationQuitObserver.IsQuitting;
}

[HarmonyPatch(typeof(DisconnectPopup), nameof(DisconnectPopup.DoShow))]
internal static class SuppressPendingDisconnectPopupOnQuit
{
    private static bool Prefix() => !ApplicationQuitObserver.IsQuitting;
}

// 起動画面の破棄時にも OnDisable が EOSManager.Instance を参照する。
[HarmonyPatch(typeof(TimeOutableScreen), nameof(TimeOutableScreen.OnDisable))]
internal static class SuppressTimeoutScreenOnQuit
{
    private static bool Prefix() => !ApplicationQuitObserver.IsQuitting || DestroyableSingleton<EOSManager>.InstanceExists;
}
