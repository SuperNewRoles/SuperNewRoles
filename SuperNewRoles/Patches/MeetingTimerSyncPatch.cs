using HarmonyLib;
using SuperNewRoles.CustomOptions.Categories;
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
    // バニラの MeetingHud は残り10秒から lastSecond を1ずつ減らして通知する。
    private const int CountdownStart = 10;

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
        var action = meetingHud == null || meetingCount != MeetingStartEvent.MeetingCount
            ? TimerSyncAction.Invalid
            : GetSyncAction(meetingHud.state, hostState);
        if (action == TimerSyncAction.IgnoreTransition) return;
        if (action == TimerSyncAction.Invalid)
        {
            Logger.Error("Received invalid meeting timer sync RPC");
            Logger.Error($"MeetingCount: {meetingCount}, HostState: {hostState}, LocalState: {meetingHud?.state}");
            return;
        }

        if (Mathf.Abs(meetingHud.discussionTimer - hostDiscussionTimer) < SnapThreshold)
            return;

        if (IsVotingPhase(hostState) && TryGetMeetingDuration(out float duration))
            AlignCountdown(meetingHud, duration, hostDiscussionTimer, GameSettingOptions.GuesserMinimumMeetingTime);
        meetingHud.discussionTimer = hostDiscussionTimer;
    }

    private static bool TryGetMeetingDuration(out float duration)
    {
        duration = 0;
        var options = GameManager.Instance?.LogicOptions?.TryCast<LogicOptionsNormal>();
        if (options == null) return false;
        int votingTime = options.GetVotingTime();
        if (votingTime <= 0) return false;
        duration = options.GetDiscussionTime() + votingTime;
        return true;
    }

    private static void AlignCountdown(MeetingHud hud, float duration, float nextTimer, int minimumSeconds)
    {
        hud.lastSecond = NextCountdownSecond(hud.lastSecond, duration - hud.discussionTimer,
            duration - nextTimer, minimumSeconds);
    }

    internal static int NextCountdownSecond(int lastSecond, float before, float after, int minimumSeconds)
    {
        int displayed = System.Math.Clamp((int)System.MathF.Ceiling(after), 0, CountdownStart);
        // 延長時はホストが整数秒の保証時間をそのまま送信する。通常の同期ずれでは巻き戻さない。
        if (minimumSeconds > 0 && after == minimumSeconds && System.MathF.Ceiling(before) < after)
            return displayed;

        // 投票済みの間や同期で飛ばした秒を連続再生せず、再生済みの秒は維持する。
        return System.Math.Min(lastSecond, displayed);
    }

    internal static void ResetVotesAfterShot(byte? victimId, byte? deadShooterId = null)
    {
        var hud = MeetingHud.Instance;
        if (hud == null || (victimId == null && deadShooterId == null))
            return;

        // 射撃通知より先に結果画面へ移った端末でも死亡表示は反映する。
        foreach (PlayerVoteArea area in hud.playerStates)
        {
            if (area.PlayerId == victimId || area.PlayerId == deadShooterId)
            {
                area.SetDead(true);
                area.Overlay.gameObject.SetActive(true);
            }
        }

        if (!IsVotingPhase(hud.state)) return;

        foreach (PlayerVoteArea area in hud.playerStates)
            area.UnsetVote();
        hud.ClearVote(PlayerControl.LocalPlayer.PlayerId, true);

        // 相討ちでも射撃1回につき、投票終了の判定前に一度だけ残り時間を補う。
        bool isHost = AmongUsClient.Instance.AmHost;
        ApplyMinimumMeetingTime(hud, isHost);
        if (isHost)
            hud.CheckForEndVoting();
    }

    internal static float TimerAfterShot(float timer, float duration, int minimumSeconds, bool isHost)
    {
        if (!isHost || minimumSeconds <= 0) return timer;
        return System.MathF.Min(timer, duration - minimumSeconds);
    }

    private static void ApplyMinimumMeetingTime(MeetingHud meetingHud, bool isHost)
    {
        if (!TryGetMeetingDuration(out float duration))
            return;

        int minimumSeconds = GameSettingOptions.GuesserMinimumMeetingTime;
        float timer = TimerAfterShot(meetingHud.discussionTimer, duration, minimumSeconds, isHost);
        AlignCountdown(meetingHud, duration, timer, minimumSeconds);
        if (timer == meetingHud.discussionTimer) return;

        meetingHud.discussionTimer = timer;
        syncTimer = SyncInterval;
        RpcSyncMeetingTimer(MeetingStartEvent.MeetingCount, meetingHud.state, meetingHud.discussionTimer);
    }

    private static bool CanSendState(MeetingHud.MeetingStates state)
    {
        return IsVotingPhase(state) || state == MeetingHud.MeetingStates.Results;
    }

    internal enum TimerSyncAction { Apply, IgnoreTransition, Invalid }

    internal static TimerSyncAction GetSyncAction(MeetingHud.MeetingStates localState, MeetingHud.MeetingStates hostState)
    {
        if (localState == MeetingHud.MeetingStates.Animating && IsVotingPhase(hostState))
            return TimerSyncAction.Apply;
        if (!CanSendState(localState) || !CanSendState(hostState))
            return TimerSyncAction.Invalid;

        // 定期同期が投票結果の通知と前後しても、別のフェーズの時計は適用しない。
        return IsVotingPhase(localState) == IsVotingPhase(hostState)
            ? TimerSyncAction.Apply
            : TimerSyncAction.IgnoreTransition;
    }

    private static bool IsVotingPhase(MeetingHud.MeetingStates state)
    {
        return state is MeetingHud.MeetingStates.Discussion
            or MeetingHud.MeetingStates.NotVoted
            or MeetingHud.MeetingStates.Voted;
    }
}
