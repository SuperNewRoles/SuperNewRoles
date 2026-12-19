using SuperNewRoles.Roles.Crewmate;
using Xunit;

namespace SuperNewRoles.Tests;

public class MeetingSheriffCountTests
{
    [Theory]
    [InlineData(10, 1, 10, 0, 1)]
    [InlineData(10, 1, 9, 1, 0)]
    [InlineData(10, 1, 9, 0, 1)]
    [InlineData(10, 5, 8, 2, 3)]
    [InlineData(10, 5, 1, 1, 1)]
    [InlineData(10, 5, 0, 0, 0)]
    public void RemainingShotsRespectsBothLimits(int total, int perMeeting, int left, int fired, int expected)
    {
        var data = new MeetingSheriffAbilityData(total, perMeeting, SheriffSuicideMode.Default,
            false, true, false, false, false);
        var ability = new MeetingSheriffAbility(data);
        Assert.Equal(total, ability.Count);
        Assert.Equal(expected, data.RemainingShots(left, fired));
    }
}
