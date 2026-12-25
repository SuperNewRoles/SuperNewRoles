using HarmonyLib;
using InnerNet;
using UnityEngine;
using SuperNewRoles.Modules;

namespace SuperNewRoles.Patches;

// IL2CPP の生成型名は環境ごとに異なるため、共通のプロパティ名で状態を操作する。
internal readonly struct LoginRoutine
{
    private readonly object instance;
    public LoginRoutine(object instance) => this.instance = instance;
    public System.IntPtr Pointer => ((Il2CppSystem.Object)instance).Pointer;
    public object Get(string name) => AccessTools.Property(instance.GetType(), name).GetValue(instance);
    public int State
    {
        get => (int)Get("__1__state");
        set => AccessTools.Property(instance.GetType(), "__1__state").SetValue(instance, value);
    }
    public void SetCurrent(Il2CppSystem.Object value) =>
        AccessTools.Property(instance.GetType(), "__2__current").SetValue(instance, value);
}

// 2026.12.2: コルーチン生成メソッドを経由しない呼び出しもあるため、実行側に適用する。
[HarmonyCoroutinePatch(typeof(InnerNetClient), nameof(InnerNetClient.CoConnect), RequiredProperty = "mode")]
internal static class LocalConnectionPatch
{
    private const float ProductIdTimeoutSeconds = 5f;
    // 2026.12.2 の本体の状態番号。-2 のみパッチ側で使用する。
    private const int Initial = 0;
    private const int Connecting = 1;
    private const int Finished = -1;
    private const int WaitingForProductId = -2;
    private static System.IntPtr waitingRoutine;
    private static float deadline;

    private static bool HasProductId()
    {
        if (!DestroyableSingleton<EOSManager>.InstanceExists) return false;
        var id = EOSManager.Instance.userId;
        return id != null && id.IsValid();
    }

    public static bool Prefix(object __instance, ref bool __result)
    {
        var routine = new LoginRoutine(__instance);
        if (routine.State == Initial && (InnerNetClient)routine.Get("__4__this") == AmongUsClient.Instance)
        {
            // 同じモードで再試行した場合も前の待機を無効化する。
            waitingRoutine = System.IntPtr.Zero;
            return true;
        }
        if (routine.State != WaitingForProductId) return true;

        __result = AdvanceProductIdWait(routine);
        return false;
    }

    // 戻り値は MoveNext の継続可否。古い待機から新しい接続の状態を変更しない。
    private static bool AdvanceProductIdWait(LoginRoutine routine)
    {
        if (waitingRoutine != routine.Pointer) return false;
        var client = (InnerNetClient)routine.Get("__4__this");
        if (ApplicationQuitObserver.IsQuitting || client == null || client != AmongUsClient.Instance ||
            !client.isConnecting || client.NetworkMode != NetworkModes.LocalGame || !client.mode.Equals(routine.Get("mode")))
        {
            EndWait(routine);
            return false;
        }

        if (HasProductId())
        {
            // 最初の yield で保留した CoConnect(token) だけを再生成する。
            waitingRoutine = System.IntPtr.Zero;
            routine.SetCurrent(client.CoConnect((string)routine.Get("matchmakerToken")).Cast<Il2CppSystem.Object>());
            routine.State = Connecting;
            Logger.Info("[LocalLogin] Product ID ready; resuming local connection.");
            return true;
        }
        if (Time.realtimeSinceStartup < deadline) return true;

        EndWait(routine);
        Logger.Warning("[LocalLogin] Timed out waiting for product ID.");
        client.HandleDisconnect(DisconnectReasons.NotAuthorized, null);
        return false;
    }

    private static void EndWait(LoginRoutine routine)
    {
        waitingRoutine = System.IntPtr.Zero;
        routine.State = Finished;
    }

    public static void Postfix(object __instance, bool __result)
    {
        var routine = new LoginRoutine(__instance);
        // 最初の MoveNext で本体が mode と isConnecting を設定する。
        // 子コルーチンが ProductUserId を読む前に、ID 未発行の場合だけ待つ。
        if (!__result || routine.State != Connecting) return;
        var client = (InnerNetClient)routine.Get("__4__this");
        if (client == null || client != AmongUsClient.Instance ||
            client.NetworkMode != NetworkModes.LocalGame || HasProductId()) return;

        waitingRoutine = routine.Pointer;
        deadline = Time.realtimeSinceStartup + ProductIdTimeoutSeconds;
        routine.SetCurrent(null);
        routine.State = WaitingForProductId;
        Logger.Info("[LocalLogin] Waiting for product ID before local connection.");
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
            var routine = new LoginRoutine(__instance);
            int state = routine.State;
            if (state is not (StoreInitial or WaitingForStoreData) || !IsLocalGame()) return true;
            if (ApplicationQuitObserver.IsQuitting)
            {
                __result = false;
                return false;
            }

            var store = StoreManager.Instance;
            if (state == StoreInitial) store.Initialize();
            routine.SetCurrent(null);
            __result = true;
            if (!store.FinishedInitializationFlow)
            {
                routine.State = WaitingForStoreData;
                return false;
            }

            InitializeStoreMenuIfReady();
            routine.State = StoreFinalFrame;
            return false;
        }
    }

    private static void InitializeStoreMenuIfReady()
    {
        var menu = FindExistingMenu<StoreMenu>();
        if (menu != null && menu.Initialized) return;

        // 画面がなければ復帰時の MainMenuManager.RunStartUp に任せる。
        if (menu == null || menu.dressMeUp == null || menu.dressMeUpCube == null ||
            menu.PurchaseBackground == null || menu.PriceText == null || menu.PriceTextCube == null ||
            menu.LoadingText == null)
        {
            Logger.Info("[LocalLogin] Store data ready; deferring UI initialization until the menu is available.");
            return;
        }
        menu.Initialize();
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
