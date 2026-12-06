using FluentAssertions;
using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class SchrodingersCatAbilityTests
{
    [Theory]
    [InlineData(true, true, SchrodingersCatTeam.Jackal, false, false, false)] // Friends
    [InlineData(true, true, SchrodingersCatTeam.Jackal, true, false, true)] // Jackal or Sidekick
    [InlineData(true, true, SchrodingersCatTeam.Pavlovs, false, false, false)] // Owner
    [InlineData(true, true, SchrodingersCatTeam.Pavlovs, false, true, true)] // Dog
    [InlineData(true, true, SchrodingersCatTeam.Impostor, false, false, true)]
    [InlineData(true, true, SchrodingersCatTeam.Crewmate, false, false, false)]
    [InlineData(false, true, SchrodingersCatTeam.Impostor, false, false, false)]
    [InlineData(true, false, SchrodingersCatTeam.Impostor, false, false, false)]
    public void ObservationSuicide_RequiresEligibleKillerAndEnabledSettings(bool catHasKill,
        bool suicideEnabled, SchrodingersCatTeam faction, bool isJackalOrSidekick, bool isPavlovsDog, bool expected)
    {
        SchrodingersCatAbility.ShouldTriggerObservationSuicide(catHasKill, suicideEnabled,
            faction, isJackalOrSidekick, isPavlovsDog).Should().Be(expected);
    }

    [Theory]
    [InlineData(0f, 0f, true)]
    [InlineData(1.5f, 0f, true)]
    [InlineData(3.5f, 0f, true)]
    [InlineData(0f, 3.5f, true)]
    [InlineData(3.51f, 0f, false)]
    [InlineData(4f, 0f, false)]
    [InlineData(20f, 0f, false)]
    public void ShouldSnapKillerToTarget_OnlyWithinMeleeDistance(float deltaX, float deltaY, bool expected)
    {
        SchrodingersCatAbility.ShouldSnapKillerToTarget(0f, 0f, deltaX, deltaY).Should().Be(expected);
    }

    [Fact]
    public void MaxMeleeKillSnapDistance_IsInclusiveBoundary()
    {
        SchrodingersCatAbility.MaxMeleeKillSnapDistance.Should().Be(3.5f);
    }
}
