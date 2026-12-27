using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.Roles.Neutral;
using SuperNewRoles.Roles.Crewmate;
using SuperNewRoles.Roles.Ability;
using UnityEngine;

namespace SuperNewRoles.Events;

public class WrapUpEventData : IEventData
{
    public NetworkedPlayerInfo exiled { get; }
    public WrapUpEventData(NetworkedPlayerInfo exiled)
    {
        this.exiled = exiled;
    }
}

public class WrapUpEvent : EventTargetBase<WrapUpEvent, WrapUpEventData>
{
    public static void Invoke(NetworkedPlayerInfo exiled)
    {
        MeetingStartEvent.CompletedCount = MeetingStartEvent.MeetingCount + 1;
        PostMeetingSpawnTracker.AwaitLocalSpawn();
        MoiraMeetingAbility.ApplyWrapUp(exiled);
        var data = new WrapUpEventData(exiled);
        Instance.Awake(data);
    }
}

internal static class PostMeetingSpawnTracker
{
    private static int awaitingMeeting = -1;
    private static int latestCompletedMeeting = -1;
    private static int continuedMeeting = -1;

    internal static void Reset()
    {
        awaitingMeeting = -1;
        latestCompletedMeeting = -1;
        continuedMeeting = -1;
    }

    internal static void AwaitLocalSpawn() => awaitingMeeting = MeetingStartEvent.MeetingCount;

    internal static bool HasCompletedSpawnSince(int meeting) => latestCompletedMeeting >= meeting;

    internal static void ConfirmMeetingContinued()
    {
        if (latestCompletedMeeting == continuedMeeting || latestCompletedMeeting != MeetingStartEvent.MeetingCount ||
            !AmongUsClient.Instance.AmHost || MeetingHud.Instance != null || ExileController.Instance != null) return;
        continuedMeeting = latestCompletedMeeting;
        foreach (var player in ExPlayerControl.ExPlayerControls)
            player?.GetAbility<PartTimerAbility>()?.OnMeetingContinued();
    }

    internal static void CheckLocalSpawn()
    {
        if (awaitingMeeting < 0 || awaitingMeeting != MeetingStartEvent.MeetingCount ||
            !CheckGameEndPatch.CouldCheckEndGame || MeetingHud.Instance != null || ExileController.Instance != null ||
            Minigame.Instance?.TryCast<SpawnInMinigame>() != null)
            return;

        var player = PlayerControl.LocalPlayer;
        if (player == null || player.Data == null || player.Data.IsDead || !player.CanMove)
            return;

        int meeting = awaitingMeeting;
        awaitingMeeting = -1;
        RpcConfirmSpawnCompleted(meeting, player.PlayerId);
    }

    [CustomRPC]
    public static void RpcConfirmSpawnCompleted(int meeting, byte playerId)
    {
        if (AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost ||
            meeting != MeetingStartEvent.MeetingCount)
            return;

        var player = ExPlayerControl.ById(playerId);
        if (player?.Data != null && !player.Data.Disconnected && player.IsAlive())
            latestCompletedMeeting = meeting;
    }
}

public class AdditionalMeetingExileEvent : EventTargetBase<AdditionalMeetingExileEvent, WrapUpEventData> { }

[HarmonyPatch(typeof(ExileController), nameof(ExileController.WrapUp))]
public static class WrapUpPatch
{
    public static void Postfix(ExileController __instance)
    {
        if (BalancerAbility.IsAdditionalExileController(__instance)) return;
        WrapUpEvent.Invoke(__instance.initData.networkedPlayer);
        CheckGameEndPatch.CouldCheckEndGame = false;
        new LateTask(() =>
        {
            CheckGameEndPatch.CouldCheckEndGame = true;
        }, 0.5f, "WrapUpEnableCouldCheckEndGame");
    }
}

[HarmonyCoroutinePatch(typeof(AirshipExileController), nameof(AirshipExileController.WrapUpAndSpawn))]
public static class AirshipWrapUpPatch
{
    // スレッドセーフなHashSetを使用して処理済みインスタンスを管理
    private static readonly HashSet<int> _processedInstances = new();

    // 古いエントリを定期的にクリアするためのタイマー
    private static DateTime _lastCleanup = DateTime.UtcNow;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);

    public static void Postfix(object __instance)
    {
        AirshipExileController airshipExileController = HarmonyCoroutinePatchProcessor.GetParentFromCoroutine<AirshipExileController>(__instance);
        if (airshipExileController == null || BalancerAbility.IsAdditionalExileController(airshipExileController)) return;

        var instanceId = airshipExileController.GetInstanceID();

        // より効率的な重複チェック
        if (!_processedInstances.Add(instanceId))
        {
            return; // 既に処理済み
        }

        Logger.Info("AirshipWrapUpPatch 開始");
        WrapUpEvent.Invoke(airshipExileController.initData.networkedPlayer);
        CheckGameEndPatch.CouldCheckEndGame = false;
        new LateTask(() =>
        {
            CheckGameEndPatch.CouldCheckEndGame = true;
        }, 0.5f, "AirshipWrapUpEnableCouldCheckEndGame");
    }
}
