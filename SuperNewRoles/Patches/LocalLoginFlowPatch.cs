using System.Collections;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using InnerNet;
using UnityEngine;
using SuperNewRoles.Modules;

namespace SuperNewRoles.Patches;

// IL2CPP の生成型名は環境ごとに異なるため、共通のプロパティ名で状態を操作する。
internal readonly struct StoreRoutine
{
    private readonly object instance;
    public StoreRoutine(object instance) => this.instance = instance;
    public int State
    {
        get => (int)AccessTools.Property(instance.GetType(), "__1__state").GetValue(instance);
        set => AccessTools.Property(instance.GetType(), "__1__state").SetValue(instance, value);
    }
    public void SetCurrent(Il2CppSystem.Object value) =>
        AccessTools.Property(instance.GetType(), "__2__current").SetValue(instance, value);
}

[HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.Connect))]
internal static class LocalConnectionPatch
{
    private const float ProductIdTimeoutSeconds = 5f;
    private static int connectionAttempt;

    private static bool HasProductId()
    {
        if (!DestroyableSingleton<EOSManager>.InstanceExists) return false;
        var id = EOSManager.Instance.userId;
        return id != null && id.IsValid();
    }

    private static bool Prefix(InnerNetClient __instance, MatchMakerModes mode, string matchmakerToken)
    {
        if (__instance != AmongUsClient.Instance) return true;

        // 同じモードでの再試行やオンライン接続でも古い待機を無効化する。
        int attempt = ++connectionAttempt;
        if (__instance.NetworkMode != NetworkModes.LocalGame || HasProductId()) return true;

        // 本体の WaitForConnectionOrFail が Connect 直後に終了しないようにする。
        if (__instance.mode != MatchMakerModes.None)
            __instance.DisconnectInternal(DisconnectReasons.NewConnection, null);
        __instance.isConnecting = true;
        __instance.StartCoroutine(WaitForProductId(__instance, mode, matchmakerToken, attempt).WrapToIl2Cpp());
        return false;
    }

    private static IEnumerator WaitForProductId(InnerNetClient client, MatchMakerModes mode, string token, int attempt)
    {
        Logger.Info("[LocalLogin] Waiting for product ID before local connection.");
        float deadline = Time.realtimeSinceStartup + ProductIdTimeoutSeconds;
        while (attempt == connectionAttempt && client != null && client.isConnecting)
        {
            if (ApplicationQuitObserver.IsQuitting || client != AmongUsClient.Instance ||
                client.NetworkMode != NetworkModes.LocalGame || client.mode != MatchMakerModes.None)
            {
                if (client.mode == MatchMakerModes.None) client.isConnecting = false;
                yield break;
            }

            if (HasProductId())
            {
                // Connect 本体と同じ呼び出し。Connect に付く他のパッチは二重実行しない。
                Logger.Info("[LocalLogin] Product ID ready; resuming local connection.");
                client.StartCoroutine(client.CoConnect(mode, token));
                yield break;
            }
            if (Time.realtimeSinceStartup >= deadline)
            {
                Logger.Warning("[LocalLogin] Timed out waiting for product ID.");
                client.HandleDisconnect(DisconnectReasons.NotAuthorized, null);
                yield break;
            }
            yield return null;
        }
    }
}

[HarmonyPatch]
internal static class LocalLoginFlowPatch
{
    // 2026.12.2 の InitializeStore の状態番号。
    private const int StoreInitial = 0;
    private const int WaitingForStoreData = 1;
    private const int StoreFinalFrame = 2;

    // Instance 単独の参照は画面遷移後に空の GameObject を生成する。
    private static T FindExistingMenu<T>() where T : MonoBehaviour =>
        DestroyableSingleton<T>.InstanceExists ? DestroyableSingleton<T>.Instance : Object.FindObjectOfType<T>();

    private static bool IsLocalGame()
    {
        var client = AmongUsClient.Instance;
        return client != null && client.NetworkMode == NetworkModes.LocalGame;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.BeginFinalPartsOfLoginFlow))]
    private static bool BeforeBeginFinalParts(EOSManager __instance)
    {
        if (!IsLocalGame()) return true;
        if (ApplicationQuitObserver.IsQuitting || __instance == null) return false;

        // ローカル入室とログイン完了が前後すると、メニューが既に破棄されている場合がある。
        var menu = Object.FindObjectOfType<MainMenuManager>();
        var eject = menu != null ? menu.ejectMenu : null;
        if (eject != null && eject.gameObject.activeInHierarchy) return true;

        // 2026.12.2 の本体処理から StartEjectCountdown だけを省き、保存待ち以降は本体に任せる。
        __instance.StartCoroutine(__instance.WaitForStorageToSave());
        return false;
    }

    [HarmonyCoroutinePatch(typeof(EOSManager), nameof(EOSManager.InitializeStore))]
    private static class InitializeStorePatch
    {
        public static bool Prefix(object __instance, ref bool __result)
        {
            if (!IsLocalGame()) return true;
            if (ApplicationQuitObserver.IsQuitting)
            {
                __result = false;
                return false;
            }

            // メニュー復帰後も NetworkMode はローカルのまま残る。待機中に画面が
            // 戻った場合も、状態番号に触れずその時点から本体の処理に任せる。
            if (HasUsableStoreMenu()) return true;

            var routine = new StoreRoutine(__instance);
            int state = routine.State;
            if (state is not (StoreInitial or WaitingForStoreData)) return true;

            var store = StoreManager.Instance;
            if (state == StoreInitial) store.Initialize();
            routine.SetCurrent(null);
            __result = true;
            if (!store.FinishedInitializationFlow)
            {
                routine.State = WaitingForStoreData;
                return false;
            }

            // 画面の初期化は復帰時の MainMenuManager.RunStartUp に任せる。
            Logger.Info("[LocalLogin] Store data ready; deferring UI initialization until the menu is available.");
            routine.State = StoreFinalFrame;
            return false;
        }
    }

    private static bool HasUsableStoreMenu()
    {
        var menu = FindExistingMenu<StoreMenu>();
        return menu != null && (menu.Initialized ||
            (menu.dressMeUp != null && menu.dressMeUpCube != null && menu.PurchaseBackground != null &&
             menu.PriceText != null && menu.PriceTextCube != null && menu.LoadingText != null));
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.CloseStartupWaitScreen))]
    private static bool BeforeCloseStartupWaitScreen()
    {
        if (!IsLocalGame()) return true;

        // 本体は待機表示を非表示にするだけ。画面遷移後にUIを再生成しない。
        if (ApplicationQuitObserver.IsQuitting) return false;
        var account = FindExistingMenu<AccountManager>();
        return account != null && account.waitingText != null;
    }
}
