using System;
using System.Collections.Generic;
using System.Reflection;
using AmongUs.GameOptions;
using HarmonyLib;

namespace SuperNewRoles.Patches;

[HarmonyPatch]
internal static class InGameSettingsSnapshot
{
    private static IGameOptions _startOptions;

    internal static void CaptureAtMatchStart()
    {
        _startOptions = null;

        try
        {
            var manager = GameOptionsManager.Instance;
            var options = manager?.CurrentGameOptions;
            if (options == null) return;

            var factory = manager.gameOptionsFactory;
            _startOptions = factory.FromBytes(factory.ToBytes(options, AprilFoolsMode.IsAprilFoolsModeToggledOn));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, nameof(InGameSettingsSnapshot));
        }
    }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(MatchInfoGuide), nameof(MatchInfoGuide.CreateNormalModeSettings));
        yield return AccessTools.Method(typeof(MatchInfoGuide), nameof(MatchInfoGuide.CreateHnSModeSettings));
    }

    private static void Prefix(out (GameOptionsManager Manager, IGameOptions Options,
        LogicOptionsNormal NormalLogic, NormalGameOptionsV12 NormalOptions) __state)
    {
        __state = default;
        if (_startOptions == null || AmongUsClient.Instance == null ||
            AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started)
            return;

        var manager = GameOptionsManager.Instance;
        if (manager == null) return;

        var normalOptions = _startOptions.TryCast<NormalGameOptionsV12>();
        var normalLogic = normalOptions != null ? GameManager.Instance?.LogicOptions?.TryCast<LogicOptionsNormal>() : null;

        // ガイドでは役職設定をマネージャー、通常設定の一部を試合ロジックから取得する。
        __state = (manager, manager.currentGameOptions, normalLogic, normalLogic?.GameOptions);
        manager.currentGameOptions = _startOptions;
        if (normalLogic != null)
            normalLogic.GameOptions = normalOptions;
    }

    private static void Finalizer((GameOptionsManager Manager, IGameOptions Options,
        LogicOptionsNormal NormalLogic, NormalGameOptionsV12 NormalOptions) __state)
    {
        if (__state.NormalLogic != null)
            __state.NormalLogic.GameOptions = __state.NormalOptions;
        if (__state.Manager != null)
            __state.Manager.currentGameOptions = __state.Options;
    }

    [HarmonyPatch(typeof(MatchInfoGuide), nameof(MatchInfoGuide.CreateSettingsEntry))]
    private static class ImpostorCountEntryPatch
    {
        private static void Prefix(StringNames settingName, ref string value)
        {
            // 本体はこの行だけ現在のプレイヤーの陣営から再集計する。
            if (settingName == StringNames.GameNumImpostors && _startOptions != null)
                value = _startOptions.NumImpostors.ToString();
        }
    }
}
