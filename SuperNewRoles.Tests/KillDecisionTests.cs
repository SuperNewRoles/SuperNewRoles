using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class KillDecisionTests
{
    private static KillResultEventData Replay(KillDecision decision)
        => new(null, null, CustomDeathType.Kill, decision);

    [Fact]
    public void FirstGuardWinsAndOnlySelectedGuardApplies()
    {
        var attempt = new TryKillEventData(null, null, CustomDeathType.Kill);
        attempt.Guard(11);
        attempt.Guard(12);
        attempt.ObserveCat(13, SchrodingersCatTeam.Crewmate);
        Assert.False(attempt.RefSuccess);

        var result = Replay(attempt.Decision);
        Assert.True(result.AppliesTo(11));
        Assert.False(result.AppliesTo(12));
        Assert.False(result.AppliesTo(13));
    }

    [Fact]
    public void LateGuardCannotCancelSuccessfulKill()
    {
        var result = Replay(default);
        Assert.False(result.AppliesTo(0));
        Assert.False(result.AppliesTo(11));
        Assert.False(result.Decision.Blocked);
    }

    [Fact]
    public void MissingGuardDoesNotUndoBlock()
    {
        var result = Replay(new KillDecision(true, 11));
        Assert.False(result.AppliesTo(12));
        Assert.True(result.Decision.Blocked);
    }

    [Theory]
    [InlineData(SchrodingersCatTeam.SchrodingersCat, false)]
    [InlineData(SchrodingersCatTeam.Crewmate, true)]
    public void CatObservationPreservesFactionAndKillOutcome(SchrodingersCatTeam team, bool blocked)
    {
        var attempt = new TryKillEventData(null, null, CustomDeathType.Kill);
        attempt.ObserveCat(11, team);
        var result = Replay(attempt.Decision);
        Assert.True(result.AppliesTo(11));
        Assert.Equal(blocked, result.Decision.Blocked);
        Assert.Equal(team, result.Decision.CatTeam);
    }

    [Fact]
    public void SquidNoKillDoesNotConsumeAnotherVigilance()
    {
        var attempt = new TryKillEventData(null, null, CustomDeathType.Kill);
        attempt.Guard(11, noKillActive: true);
        attempt.Guard(12);
        Assert.True(attempt.Decision.NoKillActive);
        Assert.False(attempt.RefSuccess);
        Assert.False(Replay(attempt.Decision).AppliesTo(12));
    }
}
