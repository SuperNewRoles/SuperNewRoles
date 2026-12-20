using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class BuskerPseudocideTests
{
    [Fact]
    public void PendingRequestsDoNotReserveTheBodyOrSurviveResolution()
    {
        PseudocideState state = default;
        Assert.True(state.TryStart(1));
        Assert.True(state.CanFinish(1));
        Assert.True(state.CanFinish(1));
        Assert.True(state.TryFinish(1));
        Assert.False(state.CanFinish(1));
        Assert.True(state.TryStart(2));
        Assert.False(state.CanFinish(1));
        Assert.True(state.CanFinish(2));
    }

    [Fact]
    public void OnlyFirstResolutionOfTheBodyIsAccepted()
    {
        PseudocideState state = default;
        Assert.False(state.TryFinish(0));
        Assert.True(state.TryStart(1));
        Assert.False(state.TryStart(2));
        Assert.True(state.TryFinish(1));
        Assert.False(state.TryFinish(1));
        Assert.False(state.Active);
    }

    [Fact]
    public void DelayedMessagesCannotAffectNextBody()
    {
        PseudocideState state = default;
        Assert.True(state.TryStart(1));
        Assert.True(state.TryFinish(1));
        Assert.False(state.TryStart(1));
        Assert.True(state.TryStart(2));
        Assert.False(state.TryFinish(1));
        Assert.False(state.TryFinish(0));
        Assert.True(state.Active);
        Assert.True(state.TryFinish(2));
    }
}
