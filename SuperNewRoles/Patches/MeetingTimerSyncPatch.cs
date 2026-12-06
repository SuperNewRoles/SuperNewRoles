using HarmonyLib;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using UnityEngine;

namespace SuperNewRoles.Patches;

[HarmonyPatch]
public static class MeetingTimerSyncPatch
{
    // タイマーの同期を行う間隔。
    private const float SyncInterval = 1f;
    // これくらいのズレは許容する。これ以上のズレがある場合にのみ、ホストのタイマーに合わせる。
    private const float SnapThreshold = 0.35f;

    private static float syncTimer;

    [HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Start))]
    [HarmonyPostfix]
    public static void MeetingHudStartPostfix()
    {
        syncTimer = 0f;
    }

    [HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Close))]
    [HarmonyPostfix]
    public static void MeetingHudClosePostfix()
    {
        syncTimer = 0f;
    }

    [HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Update))]
    [HarmonyPostfix]
    public static void MeetingHudUpdatePostfix(MeetingHud __instance)
    {
        if (!AmongUsClient.Instance.AmHost || PlayerControl.LocalPlayer == null || !CanSendState(__instance.state))
            return;

        syncTimer -= Time.deltaTime;
        if (syncTimer > 0f)
            return;

        syncTimer = SyncInterval;
        RpcSyncMeetingTimer(MeetingStartEvent.MeetingCount, __instance.state, __instance.discussionTimer);
    }

    [CustomRPC]
    public static void RpcSyncMeetingTimer(int meetingCount, MeetingHud.MeetingStates hostState, float hostDiscussionTimer)
    {
        if (AmongUsClient.Instance.AmHost)
            return;

        MeetingHud meetingHud = MeetingHud.Instance;
        if (meetingHud == null || meetingCount != MeetingStartEvent.MeetingCount || !CanApplyState(meetingHud.state, hostState))
        {
            Logger.Error("Received invalid meeting timer sync RPC");
            Logger.Error($"MeetingCount: {meetingCount}, HostState: {hostState}, LocalState: {meetingHud?.state}");
            return;
        }

        if (Mathf.Abs(meetingHud.discussionTimer - hostDiscussionTimer) < SnapThreshold)
            return;

        meetingHud.discussionTimer = hostDiscussionTimer;
    }

    internal static void EnsureMinimumRemainingTime(MeetingHud meetingHud, int minimumSeconds)
    {
        if (minimumSeconds <= 0 || !IsVotingPhase(meetingHud.state))
            return;

        var options = GameManager.Instance?.LogicOptions?.TryCast<LogicOptionsNormal>();
        if (options == null) return;

        int votingTime = options.GetVotingTime();
        if (votingTime <= 0) return; // 投票時間が無制限なら延長は不要。

        // discussionTimer は議論開始からの経過時間。バニラと同じ計算で残り時間を求める。
        float meetingDuration = options.GetDiscussionTime() + votingTime;
        if (meetingDuration - meetingHud.discussionTimer >= minimumSeconds)
            return;

        meetingHud.discussionTimer = meetingDuration - minimumSeconds;
        syncTimer = SyncInterval;
        RpcSyncMeetingTimer(MeetingStartEvent.MeetingCount, meetingHud.state, meetingHud.discussionTimer);
    }

    private static bool CanSendState(MeetingHud.MeetingStates state)
    {
        return IsVotingPhase(state) || state == MeetingHud.MeetingStates.Results;
    }

    private static bool CanApplyState(MeetingHud.MeetingStates localState, MeetingHud.MeetingStates hostState)
    {
        if (!CanSendState(hostState))
            return false;

        if (localState == MeetingHud.MeetingStates.Animating)
            return IsVotingPhase(hostState);

        if (hostState == MeetingHud.MeetingStates.Results)
            return localState == MeetingHud.MeetingStates.Results;

        return IsVotingPhase(localState);
    }

    private static bool IsVotingPhase(MeetingHud.MeetingStates state)
    {
        return state is MeetingHud.MeetingStates.Discussion
            or MeetingHud.MeetingStates.NotVoted
            or MeetingHud.MeetingStates.Voted;
    }
}
