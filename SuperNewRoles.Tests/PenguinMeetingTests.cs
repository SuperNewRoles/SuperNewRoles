using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class PenguinMeetingTests
{
    [Fact]
    public void TimeoutAndMeetingShareOneAttackEvenWhenGuarded()
    {
        PenguinGrabState grab = default;
        Assert.True(grab.TryStart(1));
        Assert.True(grab.TryResolve(1));
        Assert.False(grab.TryResolve(1));
        Assert.False(grab.TryStart(1));
        Assert.True(grab.TryStart(2));
        Assert.False(grab.TryResolve(1));
        Assert.True(grab.TryResolve(2));
    }

    [Fact]
    public void HostResultCanArriveBeforeGrabOnAnotherClient()
    {
        PenguinGrabState grab = default;
        Assert.True(grab.TryResolve(1));
        Assert.False(grab.TryStart(1));
        Assert.False(grab.TryResolve(1));
        Assert.True(grab.TryStart(2));
    }

    [Fact]
    public void AcceptsLateGrabUntilOpeningAnimationEnds()
    {
        var meeting = new PenguinMeetingState();
        Assert.True(meeting.CanAcceptGrab(false, false));
        meeting.OnCalled();
        Assert.True(meeting.CanAcceptGrab(false, false));
        Assert.True(meeting.CanAcceptGrab(true, false));
        meeting.OnStarted();
        Assert.True(meeting.CanAcceptGrab(true, true));
        Assert.False(meeting.CanAcceptGrab(true, false));
        Assert.False(meeting.CanAcceptGrab(false, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MeetingKillCannotRepeatEvenIfTargetSurvives(bool notificationFirst)
    {
        var meeting = new PenguinMeetingState();
        if (!notificationFirst) meeting.OnCalled();
        Assert.True(meeting.TryHandle());
        if (notificationFirst) meeting.OnCalled();
        meeting.OnStarted();
        Assert.False(meeting.CanAcceptGrab(true, true));
        Assert.False(meeting.TryHandle());
        meeting = default;
        Assert.False(meeting.InMeeting);
        Assert.True(meeting.CanAcceptGrab(false, false));
    }
}
