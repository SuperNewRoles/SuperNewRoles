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

    internal static void Reset() => _startOptions = null;

    internal static void Capture()
    {
        if (_startOptions != null) return;

        try
        {
            var manager = GameOptionsManager.Instance;
            var options = manager?.CurrentGameOptions;
            if (options == null) return;

            var factory = manager.gameOptionsFactory;
            _startOptions = factory.FromBytes(factory.ToBytes(options, options.AprilFoolsOnMode));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, nameof(InGameSettingsSnapshot));
        }
    }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(LobbyViewSettingsPane), nameof(LobbyViewSettingsPane.DrawNormalTab));
        yield return AccessTools.Method(typeof(LobbyViewSettingsPane), nameof(LobbyViewSettingsPane.DrawRolesTab));
    }

    private static void Prefix(out (GameOptionsManager Manager, IGameOptions Options) __state)
    {
        __state = default;
        if (_startOptions == null || AmongUsClient.Instance == null ||
            AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started)
            return;

        var manager = GameOptionsManager.Instance;
        if (manager == null) return;

        // 描画中だけスナップショットを参照する。設定の保存やモード切替を行う setter は通さない。
        __state = (manager, manager.currentGameOptions);
        manager.currentGameOptions = _startOptions;
    }

    private static void Finalizer((GameOptionsManager Manager, IGameOptions Options) __state)
    {
        if (__state.Manager != null)
            __state.Manager.currentGameOptions = __state.Options;
    }
}
