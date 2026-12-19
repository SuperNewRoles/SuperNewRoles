using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class NiceRedRidingHoodTests
{
    [Theory]
    [InlineData(10, false, false, 1, true)]
    [InlineData(10, true, false, 1, true)]
    [InlineData(5, true, false, 1, false)]
    [InlineData(null, true, false, 1, false)]
    [InlineData(null, true, true, 1, true)]
    [InlineData(5, false, true, 1, false)]
    [InlineData(10, true, true, 0, false)]
    public void ReviveAtMeetingEnd(int? exiled, bool killerDead, bool allowDeath, int remaining, bool expected)
    {
        var ability = new NiceRedRidingHoodReviveAbility(1, allowDeath) { Count = remaining };
        Assert.Equal(expected, ability.ShouldRevive(10, (byte?)exiled, killerDead));
    }
}
