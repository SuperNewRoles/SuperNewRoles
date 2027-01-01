using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using AmongUs.Data;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using TMPro;
using UnityEngine;
using BepInEx.Logging;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Compatibility;
using SuperNewRoles.Patches;
using SuperNewRoles.Safety.Identity;
using SuperNewRoles.Safety;
using SuperNewRoles.Roles;
using SuperNewRoles.CustomOptions;
using UnityEngine.EventSystems;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.HelpMenus;
using SuperNewRoles.MapCustoms;
using SuperNewRoles.SuperTrophies;
using SuperNewRoles.CustomCosmetics.UI;
using SuperNewRoles.CustomCosmetics;
using SuperNewRoles.CustomCosmetics.CosmeticsPlayer;
using SuperNewRoles.CustomObject;
using SuperNewRoles.API;
using AmongUs.Data.Player;
using SuperNewRoles.RequestInGame;
using System.Diagnostics;
using UnityEngine.SceneManagement;
using AmongUs.GameOptions;
using Il2CppInterop.Runtime;
using SuperNewRoles.WaveCannonObj;
using static SuperNewRoles.Patches.CursedTasks.CursedBuildSandcastleTask;
using SuperNewRoles.Roles.Impostor;

namespace SuperNewRoles;

[BepInAutoPlugin(PluginConfig.Id, PluginConfig.Name)]
[BepInProcess(PluginConfig.ProcessName)]
[BepInDependency(LevelImposterSupport.ReactorPluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(LevelImposterSupport.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInIncompatibility("com.emptybottle.townofhost")]
[BepInIncompatibility("me.eisbison.theotherroles")]
[BepInIncompatibility("me.yukieiji.extremeroles")]
[BepInIncompatibility("com.tugaru.TownOfPlus")]
public partial class SuperNewRolesPlugin : BasePlugin
{
    public Harmony Harmony { get; } = new Harmony(PluginConfig.Id);
    public static SuperNewRolesPlugin Instance;
    public static ManualLogSource Logger { get; private set; }
    public static bool IsAnnouncementImageSupported { get; private set; } = true;

    public static int MainThreadId { get; private set; }
    private readonly List<Action> _mainThreadActions = new();
    private readonly object _mainThreadActionsLock = new();

    public static Assembly Assembly { get; private set; } = Assembly.GetExecutingAssembly();
    private static Assembly _announcementImageDecoderAssembly;

    private static string _currentSceneName;

    public static bool IsEpic => Constants.GetPurchasingPlatformType() == PlatformConfig.EpicGamesStoreName;
    public static string BaseDirectory
        => Path.GetFullPath(Path.Combine(
            string.IsNullOrEmpty(BepInEx.Paths.BepInExRootPath) ? AppContext.BaseDirectory : BepInEx.Paths.BepInExRootPath,
            "../SuperNewRolesNext"));
    public static string SecretDirectory => Path.GetFullPath(Path.Combine(UnityEngine.Application.persistentDataPath, "SuperNewRolesNextSecrets"));
    private static Task TaskRunIfWindows(Action action)
    {
        // Android は UnityMain で同期実行する。バックグラウンドの Harmony パッチは
        // SafeHook trampoline の W^X と競合して SEGV_ACCERR になる。
        if (ModHelpers.IsAndroid())
        {
            action();
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            if (IL2CPP.il2cpp_thread_current() != IntPtr.Zero)
            {
                action();
                return;
            }

            // ThreadPool のスレッドは Task の終了後も残るため、自分で行った登録は必ず解除する。
            IntPtr thread = IL2CPP.il2cpp_thread_attach(IL2CPP.il2cpp_domain_get());
            try
            {
                action();
            }
            finally
            {
                if (thread != IntPtr.Zero)
                    IL2CPP.il2cpp_thread_detach(thread);
            }
        });
    }

    // 複数起動中の場合に絶対に重複しない数
    private static int ProcessNumber = 0;

    public static Task HarmonyPatchAllTask;
    public static Task CustomRPCManagerLoadTask;

    public override void Load()
    {
        var loadTimer = Stopwatch.StartNew();
        long previousStageMilliseconds = 0;
        void ReportLoadStage(string stage)
        {
            long elapsed = loadTimer.ElapsedMilliseconds;
            Logger.LogInfo($"[Load] {stage}: {elapsed - previousStageMilliseconds} ms (total {elapsed} ms)");
            previousStageMilliseconds = elapsed;
        }
        Assembly = Assembly.GetExecutingAssembly();
        BepInEx.Logging.Logger.Listeners.Add(new SNRLogListener());

        MainThreadId = Thread.CurrentThread.ManagedThreadId;
        Logger = Log;

        Instance = this;
        Encryption.SetEncryptKey();

        LoadAnnouncementImageDecoder();
        LevelImposterSupport.Initialize();

        SuperNewRoles.Logger.Info($"BaseDirectory: {BaseDirectory}");
        SuperNewRoles.Logger.Info($"SecretDirectory: {SecretDirectory}");

        SuperNewRoles.Logger.Info($"Current version: {Constants.GetBroadcastVersion()}");
        SuperNewRoles.Logger.Info($"Build time (UTC): {BuildTimeInfo.BuildTimeUtc}");
        SuperNewRoles.Logger.Info($"Build time (JST): {BuildTimeInfo.BuildTimeJst}");

        SuperNewRoles.Patches.CursedTasks.Main.ClearAndReload();

        RegisterCustomObjects();
        ReportLoadStage("Bootstrap / RegisterCustomObjects");
        HarmonyPatchAllTask = TaskRunIfWindows(() => PatchAll(Harmony));
        ReportLoadStage("PatchAll dispatch (Android: synchronous)");

        if (!Directory.Exists(BaseDirectory))
            Directory.CreateDirectory(BaseDirectory);
        if (!Directory.Exists(SecretDirectory))
            Directory.CreateDirectory(SecretDirectory);

        ConfigRoles.Init();
        ReportLoadStage("ConfigRoles");
        CustomCosmeticsLoader.TryStartHttpPrefetch();
        UpdateCPUProcessorAffinity();
        CustomRoleManager.Load();
        ReportLoadStage("Prefetch dispatch / affinity / roles");
        AssetManager.Load();
        ReportLoadStage("AssetManager");
        ModTranslation.Load();
        ReportLoadStage("ModTranslation");
        var tasks = CustomRPCManager.Load();
        ReportLoadStage("RPC discovery / registration");
        CustomOptionManager.Load();
        ReportLoadStage("CustomOptionManager");
        SyncVersion.Load();
        EventListenerManager.Load();
        SuperTrophyManager.Load();
        CustomCosmeticsSaver.Load();
        CustomColors.Load();
        ApiServerManager.Initialize();
        RequestInGameManager.Load();
        PlayerIdentityStore.TryLoad();
        FixOver15();
        StartGameHandlerManager.Load();

        CustomServer.UpdateRegions();

        CheckStarts();
        ReportLoadStage("Remaining managers");

        CustomRPCManagerLoadTask = TaskRunIfWindows(() =>
        {
            var rpcPatchTimer = Stopwatch.StartNew();
            foreach (var task in tasks)
            {
                task();
            }
            CustomRPCManager.ActivateWovenRpc();
            Logger.LogInfo($"[LoadTiming] RPC patches: {tasks.Count}, elapsed: {rpcPatchTimer.ElapsedMilliseconds} ms");
        });

        Logger.LogInfo("Waiting for Harmony patch");

        HarmonyPatchAllTask?.Wait();
        CustomRPCManagerLoadTask?.Wait();
        AddComponent<ApplicationQuitObserver>();
        ReportLoadStage("RPC patching / pending patch waits");

        Logger.LogInfo("SuperNewRoles loaded");
        Logger.LogInfo("--------------------------------");
        Logger.LogInfo(ModTranslation.GetString("WelcomeNextSuperNewRoles"));
        Logger.LogInfo("--------------------------------");
    }

    private static void LoadAnnouncementImageDecoder()
    {
        const string assemblyName = "SixLabors.ImageSharp";
        const string resourceName = "SuperNewRoles.Dependencies.SixLabors.ImageSharp.dll";

        try
        {
            _announcementImageDecoderAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal));
            if (_announcementImageDecoderAssembly != null)
                return;

            using var stream = Assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                Logger.LogWarning($"Embedded announcement image decoder was not found: {resourceName}");
                return;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            _announcementImageDecoderAssembly = Assembly.Load(buffer.ToArray());
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Failed to load announcement image decoder: {ex}");
        }
    }

    public void PatchAll(Harmony harmony)
    {
        var patchTimer = Stopwatch.StartNew();
        var assembly = Assembly;
#if SNR_HARMONY_BATCHING
        StartupHarmonyPatcher.PatchAll(harmony, assembly);
        HarmonyCoroutinePatchProcessor.ProcessCoroutinePatches(harmony, assembly);
#else
        if (ModHelpers.IsAndroid())
        {
            harmony.PatchAll(assembly);
            // コルーチンパッチを処理
            HarmonyCoroutinePatchProcessor.ProcessCoroutinePatches(harmony, assembly);
        }
        else
        {
            List<Task> tasks = new();
            AccessTools.GetTypesFromAssembly(assembly).Do(delegate (Type type)
            {
                //tasks.Add(Task.Run(() => ));
                harmony.CreateClassProcessor(type).Patch();
            });
            Task.WhenAll(tasks.ToArray()).Wait();

            // コルーチンパッチを処理
            HarmonyCoroutinePatchProcessor.ProcessCoroutinePatches(harmony, assembly);
        }
#endif
        Logger.LogInfo($"[LoadTiming] Harmony PatchAll: {patchTimer.ElapsedMilliseconds} ms");
    }
    private void FixOver15()
    {
        int[] ints = new int[255];
        for (int i = 0; i < 255; i++)
        {
            ints[i] = 255;
        }
        NormalGameOptionsV07.MaxImpostors = ints;
        NormalGameOptionsV08.MaxImpostors = ints;
        NormalGameOptionsV09.MaxImpostors = ints;
        NormalGameOptionsV10.MaxImpostors = ints;
        NormalGameOptionsV11.MaxImpostors = ints;
        NormalGameOptionsV12.MaxImpostors = ints;
    }

    // CPUのコア割当を変更してパフォーマンスを改善する
    public static void UpdateCPUProcessorAffinity()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;

        ulong affinity = ConfigRoles._ProcessorAffinityMask.Value;
        if (!ConfigRoles._isCPUProcessorAffinity.Value || affinity == 0)
        {
            Logger.LogWarning("UpdateCPUProcessorAffinity: IsCPUProcessorAffinity is false");
            return;
        }

        Logger.LogInfo("Start UpdateCPUProcessorAffinity");
        if (Environment.ProcessorCount > 1)
        {
            Logger.LogInfo($"Environment.ProcessorCount: {Environment.ProcessorCount}");
            Process currentProcess = Process.GetCurrentProcess();
            Logger.LogInfo($"Current ProcessorAffinity: {currentProcess.ProcessorAffinity}");
            // コア数上限突破の場合は全てのコアを使う
            if (Environment.ProcessorCount < System.Numerics.BitOperations.Log2(affinity))
            {
                affinity = 1;
                for (int i = 1; i < Environment.ProcessorCount; i++)
                {
                    affinity |= (ulong)1 << i;
                }
            }
            currentProcess.ProcessorAffinity = (IntPtr)affinity;
        }
        Logger.LogInfo($"UpdatedCPUProcessorAffinity To: {affinity}");
    }

    // 起動中に他クライアントに上書きされないようにDisposeせずに持っておく
    private static FileStream _fs;

    private static void CheckStarts()
    {
        // Androidはよっぽどのことがない限り1起動で済むので
        if (ModHelpers.IsAndroid())
        {
            ProcessNumber = 0;
            return;
        }
        // SuperNewRolesNext/Startsディレクトリのパスを取得
        string startsDir = BaseDirectory + "/Starts";
        // ディレクトリが存在しなければ作成
        if (!Directory.Exists(startsDir))
        {
            Directory.CreateDirectory(startsDir);
        }
        int index = 0;
        while (true)
        {
            try
            {
                // 書き込み可能かチェックするため、独占モードでファイルをオープン
                string filePath = Path.Combine(startsDir, $"{index}.txt");
                _fs = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.Write);

                // 書き込みテストとして内容を記述する
                byte[] content = Encoding.UTF8.GetBytes("Process check");
                _fs.Write(content, 0, content.Length);

                // 書き込みに成功したので、そのインデックスをProcessNumberに設定
                ProcessNumber = index;
                SuperNewRoles.Logger.Info($"Started AmongUs {index} times");
                break;
            }
            catch (IOException)
            {
                // 書き込み不可の場合は次のファイル番号を試す
                SuperNewRoles.Logger.Warning($"Checking ProcessNumber: {index}");
                index++;
            }
        }
    }
    private static void RegisterCustomObjects()
    {
        bool isAndroid = ModHelpers.IsAndroid();
        if (!isAndroid)
        {
            Type videoPlayerType = Type.GetType("UnityEngine.Video.VideoPlayer, UnityEngine.VideoModule")
                ?? Type.GetType("UnityEngine.Video.VideoPlayer, UnityEngine.CoreModule");

            if (videoPlayerType == null)
            {
                DisableAnnouncementImageSupport("VideoPlayer type is not available in this build.");
            }
        }

        ClassInjector.RegisterTypeInIl2Cpp<RightClickDetector>();
        ClassInjector.RegisterTypeInIl2Cpp<FadeCoroutine>();
        ClassInjector.RegisterTypeInIl2Cpp<HelpMenuObjectComponent>();
        ClassInjector.RegisterTypeInIl2Cpp<GotTrophyUI.SlideAnimator>();
        ClassInjector.RegisterTypeInIl2Cpp<CustomCosmeticsCostumeSlot>();
        ClassInjector.RegisterTypeInIl2Cpp<CustomCosmeticsLayerOwner>();
        ClassInjector.RegisterTypeInIl2Cpp<CustomHatLayer>();
        ClassInjector.RegisterTypeInIl2Cpp<CustomVisorLayer>();
        ClassInjector.RegisterTypeInIl2Cpp<PushedPlayerDeadbody>();
        ClassInjector.RegisterTypeInIl2Cpp<CustomPlayerAnimationSimple>();
        ClassInjector.RegisterTypeInIl2Cpp<CustomAnimationObject>();
        ClassInjector.RegisterTypeInIl2Cpp<DestroyOnAnimationEndObject>();
        ClassInjector.RegisterTypeInIl2Cpp<SelectButtonsMenuCloseAnimation>();
        ClassInjector.RegisterTypeInIl2Cpp<SelectButtonsMenuOpenAnimation>();
        ClassInjector.RegisterTypeInIl2Cpp<LoadingUIComponent>();
        ClassInjector.RegisterTypeInIl2Cpp<ActionOnEsc>();
        ClassInjector.RegisterTypeInIl2Cpp<RequestInGameDraftAutoSaver>();
        ClassInjector.RegisterTypeInIl2Cpp<ChatMessageLinkHandler>();
        ClassInjector.RegisterTypeInIl2Cpp<RocketDeadbody>();
        ClassInjector.RegisterTypeInIl2Cpp<VersionUpdatesComponent>();
        ClassInjector.RegisterTypeInIl2Cpp<ReleaseNoteComponent>();
        ClassInjector.RegisterTypeInIl2Cpp<PatcherUpdaterComponent>();
        ClassInjector.RegisterTypeInIl2Cpp<PresetFilePickerAndroidCallbackReceiver>();
        ClassInjector.RegisterTypeInIl2Cpp<Lantern>();
        ClassInjector.RegisterTypeInIl2Cpp<Drone>();
        ClassInjector.RegisterTypeInIl2Cpp<WormHole>();
        ClassInjector.RegisterTypeInIl2Cpp<SluggerDeadbody>();
        ClassInjector.RegisterTypeInIl2Cpp<TriggerHappyGatlingGun>();
        ClassInjector.RegisterTypeInIl2Cpp<TriggerHappyBullet>();
        ClassInjector.RegisterTypeInIl2Cpp<AttenuatedAudioSource>();
        ClassInjector.RegisterTypeInIl2Cpp<BuildSandcastleMinigamePatch.CursedSandcastleBucketRootMarker>();
        ClassInjector.RegisterTypeInIl2Cpp<BuildSandcastleMinigamePatch.CursedSandcastleBucketCloneMarker>();
        ClassInjector.RegisterTypeInIl2Cpp<WCSantaHandler>();
        ClassInjector.RegisterTypeInIl2Cpp<AnnouncementSelectMenuMarker>();
        ClassInjector.RegisterTypeInIl2Cpp<OrpheusRitualCorpseMarker>();
        ClassInjector.RegisterTypeInIl2Cpp<RocketLauncherProjectile>();
        ClassInjector.RegisterTypeInIl2Cpp<RocketLauncherHeldPlayer>();
        ClassInjector.RegisterTypeInIl2Cpp<TitanCameraAnchor>();
        ClassInjector.RegisterTypeInIl2Cpp<LoadingTextFadeRunner>();
        ClassInjector.RegisterTypeInIl2Cpp<SafetyPopupHost>();
        ClassInjector.RegisterTypeInIl2Cpp<SafetyMarkdownLinks>();

        try
        {
            if (IsAnnouncementImageSupported)
            {
                if (isAndroid)
                {
                    ClassInjector.RegisterTypeInIl2Cpp<AnnouncementImageRendererAndroid>();
                    ClassInjector.RegisterTypeInIl2Cpp<AnnouncementImageViewerController>();
                }
                else
                {
                    ClassInjector.RegisterTypeInIl2Cpp<AnnouncementImageRenderer>();
                    ClassInjector.RegisterTypeInIl2Cpp<AnnouncementImageSpinner>();
                    ClassInjector.RegisterTypeInIl2Cpp<AnnouncementImageViewerController>();
                }
            }
        }
        catch (Exception ex)
        {
            DisableAnnouncementImageSupport($"failed to register announcement image renderer types: {ex}");
        }
        // lassInjector.RegisterTypeInIl2Cpp<AddressableReleaseOnDestroy>();
    }

    public static void DisableAnnouncementImageSupport(string reason = null)
    {
        if (!IsAnnouncementImageSupported)
            return;

        IsAnnouncementImageSupported = false;
        if (Logger != null)
        {
            if (string.IsNullOrWhiteSpace(reason))
                Logger.LogWarning("Announcement image support disabled.");
            else
                Logger.LogWarning($"Announcement image support disabled: {reason}");
        }
    }

    public void ExecuteInMainThread(Action action)
    {
        if (Thread.CurrentThread.ManagedThreadId == MainThreadId)
        {
            action();
        }
        else
        {
            lock (_mainThreadActionsLock)
            {
                _mainThreadActions.Add(action);
            }
        }
    }

    public void Update()
    {
        if (_mainThreadActions.Count > 0)
        {
            List<Action> actionsToExecute;
            lock (_mainThreadActionsLock)
            {
                actionsToExecute = new List<Action>(_mainThreadActions);
                _mainThreadActions.Clear();
            }

            foreach (var action in actionsToExecute)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Logger.LogError($"Error executing action on main thread: {e}");
                }
            }
        }
    }

    [HarmonyPatch(typeof(PlayerBanData), nameof(PlayerBanData.IsBanned), MethodType.Getter)]
    public static class PlayerBanDataIsBannedPatch
    {
        public static bool Prefix(ref bool __result)
        {
            __result = false;
            return false;
        }
    }
    // https://github.com/yukieiji/ExtremeRoles/blob/master/ExtremeRoles/Patches/Manager/AuthManagerPatch.cs
    [HarmonyPatch(typeof(AuthManager), nameof(AuthManager.CoConnect))]
    public static class AuthManagerCoConnectPatch
    {
        public static bool Prefix(AuthManager __instance)
        {
            if (!ModHelpers.IsCustomServer() ||
                FastDestroyableSingleton<ServerManager>.Instance.CurrentRegion.Servers.Any(x => x.UseDtls))
                return true;
            if (__instance.connection != null)
                __instance.connection.Dispose();
            __instance.connection = null;
            return false;
        }
    }
    [HarmonyPatch(typeof(Constants), nameof(Constants.GetBroadcastVersion))]
    class GetBroadcastVersionPatch
    {
        public static void Postfix(ref int __result)
        {
            if (AmongUsClient.Instance.NetworkMode is NetworkModes.LocalGame or NetworkModes.FreePlay) return;
            __result = Statics.ApplyDisableServerAuthorityFlag(__result);
        }
    }
    [HarmonyPatch(typeof(Constants), nameof(Constants.IsVersionModded))]
    public static class ConstantsVersionModdedPatch
    {
        public static bool Prefix(ref bool __result)
        {
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(ChatController), nameof(ChatController.Update))]
    public static class ChatControllerAwakePatch
    {
        public static void Prefix()
        {
            DataManager.Settings.Multiplayer.ChatMode = InnerNet.QuickChatModes.FreeChatOrQuickChat;
        }
        public static void Postfix(ChatController __instance)
        {
            DataManager.Settings.Multiplayer.ChatMode = InnerNet.QuickChatModes.FreeChatOrQuickChat;

            if (Input.GetKeyDown(KeyCode.F1))
            {
                if (!__instance.isActiveAndEnabled) return;
                __instance.Toggle();
            }
            else if (Input.GetKeyDown(KeyCode.F2))
            {
                __instance.SetVisible(false);
                new LateTask(() =>
                {
                    __instance.SetVisible(true);
                }, 0f, "AntiChatBug");
            }
            if (__instance.IsOpenOrOpening)
            {
                __instance.banButton.MenuButton.enabled = !__instance.IsAnimating;
            }
        }
    }

    [HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Update))]
    public static class PlayerCountChange
    {
        public static void Prefix(GameStartManager __instance)
        {
            __instance.MinPlayers = 1;
        }
    }

    [HarmonyPatch(typeof(AbstractUserSaveData), nameof(AbstractUserSaveData.HandleSave))]
    public static class BlockSaveUserDataPatch
    {
        public static bool Prefix() => ProcessNumber == 0;
    }
}
