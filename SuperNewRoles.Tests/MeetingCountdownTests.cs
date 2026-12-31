using SuperNewRoles.Patches;
using Xunit;
using State = MeetingHud.MeetingStates;
using SyncAction = SuperNewRoles.Patches.MeetingTimerSyncPatch.TimerSyncAction;

namespace SuperNewRoles.Tests;

public class MeetingCountdownTests
{
    [Fact]
    public void TimerSyncIgnoresResultsCrossingVotingComplete()
    {
        Assert.Equal(SyncAction.IgnoreTransition, MeetingTimerSyncPatch.GetSyncAction(State.NotVoted, State.Results));
        Assert.Equal(SyncAction.IgnoreTransition, MeetingTimerSyncPatch.GetSyncAction(State.Voted, State.Results));
        Assert.Equal(SyncAction.IgnoreTransition, MeetingTimerSyncPatch.GetSyncAction(State.Results, State.NotVoted));
    }

    [Fact]
    public void TimerSyncPreservesValidStatesAndRejectsInvalidOnes()
    {
        Assert.Equal(SyncAction.Apply, MeetingTimerSyncPatch.GetSyncAction(State.Results, State.Results));
        Assert.Equal(SyncAction.Apply, MeetingTimerSyncPatch.GetSyncAction(State.NotVoted, State.Voted));
        Assert.Equal(SyncAction.Apply, MeetingTimerSyncPatch.GetSyncAction(State.Animating, State.Discussion));
        Assert.Equal(SyncAction.Invalid, MeetingTimerSyncPatch.GetSyncAction(State.Animating, State.Results));
        Assert.Equal(SyncAction.Invalid, MeetingTimerSyncPatch.GetSyncAction(State.Voted, State.Animating));
    }

    [Theory]
    [InlineData(30f, 15, true, 30f)]
    [InlineData(15f, 15, true, 15f)]
    [InlineData(14.75f, 15, true, 15f)]
    [InlineData(5f, 15, true, 15f)]
    [InlineData(5f, 0, true, 5f)]
    [InlineData(5f, 15, false, 5f)]
    public void ShotGuaranteesRemainingTimeOnlyOnHost(float remaining, int minimum, bool isHost, float expected)
    {
        const float duration = 120f;
        float timer = MeetingTimerSyncPatch.TimerAfterShot(duration - remaining, duration, minimum, isHost);
        Assert.Equal(expected, duration - timer);
    }

    [Theory]
    [InlineData(2, 2.8f, 15f, 15, 10)]
    [InlineData(2, 2.8f, 10f, 10, 10)]
    [InlineData(2, 2.8f, 5f, 5, 5)]
    [InlineData(3, 4f, 5f, 5, 5)]
    [InlineData(4, 4.2f, 5f, 5, 4)] // 5秒の音を再生した直後の発砲
    [InlineData(4, 5f, 5f, 5, 4)]
    [InlineData(10, 3.2f, 3.2f, 0, 4)] // 投票解除、延長なし
    [InlineData(3, 3.2f, 3.2f, 0, 3)]
    [InlineData(2, 2.8f, 5.4f, 15, 2)] // 通常の同期で時計が戻る
    [InlineData(2, 2.8f, 5f, 0, 2)]
    [InlineData(8, 8.9f, 3.1f, 15, 4)] // 通常の同期で時計が進む
    [InlineData(-1, 0f, 0f, 0, -1)]
    [InlineData(-1, 0f, 5f, 5, 5)]
    public void AlignsNextSound(int lastSecond, float before, float after, int minimumSeconds, int expected)
    {
        Assert.Equal(expected, MeetingTimerSyncPatch.NextCountdownSecond(lastSecond, before, after, minimumSeconds));
    }
}
