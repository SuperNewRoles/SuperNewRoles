using System.Collections;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using UnityEngine.Events;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.Start))]
internal static class LocalLoginFlowPatch
{
    // オフラインを選んだ場合も本体が完了フラグを立てる。オンライン用IDの有効性は要求しない。
    private static bool LoginFinished =>
        DestroyableSingleton<EOSManager>.InstanceExists && EOSManager.Instance.HasFinishedLoginFlow();

    private static void Postfix(MainMenuManager __instance)
    {
        var button = __instance.playLocalButton;
        if (button == null || button.OnClick == null) return;

        var original = button.OnClick;
        int request = 0;
        button.OnClick = new();
        button.OnClick.AddListener((UnityAction)(() =>
        {
            if (ApplicationQuitObserver.IsQuitting) return;
            int current = ++request;
            if (LoginFinished)
            {
                original.Invoke();
                return;
            }

            // ボタンの非表示で待機も終了する。再表示後のクリックは新規要求として扱う。
            button.StartCoroutine(WaitForLogin(current).WrapToIl2Cpp());
        }));

        IEnumerator WaitForLogin(int current)
        {
            while (current == request && !ApplicationQuitObserver.IsQuitting && button != null && button.isActiveAndEnabled)
            {
                if (LoginFinished)
                {
                    original.Invoke();
                    yield break;
                }
                yield return null;
            }
        }
    }
}
