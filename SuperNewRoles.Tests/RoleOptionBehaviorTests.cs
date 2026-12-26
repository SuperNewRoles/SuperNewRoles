using AmongUs.GameOptions;
using FluentAssertions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.CrewMate;
using SuperNewRoles.Roles.Impostor;
using SuperNewRoles.Roles.Neutral;
using Xunit;

namespace SuperNewRoles.Tests;

public class RoleOptionBehaviorTests
{
    [Fact]
    public void Orpheus_ChatRestrictionFollowsDeathSyncAndExpiry()
    {
        var chat = new OrpheusMainAbility.ReviveChatState();
        chat.AwaitSync(1);
        chat.ShouldHide(1, false, true).Should().BeTrue();
        chat.ShouldHide(2, false, true).Should().BeFalse();
        chat.Sync(1, true);
        chat.ShouldHide(1, true, true).Should().BeTrue();
        chat.ShouldHide(1, true, false).Should().BeFalse();
        chat.Sync(1, false);
        chat.ShouldHide(1, false, true).Should().BeFalse();
    }

    [Fact]
    public void Orpheus_ReservedRevivalKeepsChatHiddenUntilCancelledOrRevived()
    {
        var chat = new OrpheusMainAbility.ReviveChatState();
        chat.Reserve(1);
        chat.Sync(2, false);
        chat.EndSyncWait();
        chat.ShouldHide(1, true, false).Should().BeTrue();
        chat.Sync(1, false);
        chat.ShouldHide(1, false, true).Should().BeFalse();
    }

    [Theory]
    [InlineData(7, 3, true)]
    [InlineData(3, 7, true)]
    [InlineData(3, 4, false)]
    public void NiceRedRidingHood_KeepsChatHiddenWhileAwaitingReviveAfterDoubleExile(
        byte first, byte second, bool expected)
    {
        const byte killer = 7;
        bool waiting = NiceRedRidingHoodReviveAbility.KeepWaitingForRevive(false, killer, first);
        waiting.Should().Be(first == killer);
        waiting = NiceRedRidingHoodReviveAbility.KeepWaitingForRevive(waiting, killer, second);
        NiceRedRidingHoodReviveAbility.ShouldHideGhostChat(1, false, true, false, false, waiting)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(1, true, 2, true, true)]
    [InlineData(1, true, 1, true, false)]
    [InlineData(1, true, 2, false, false)]
    [InlineData(1, false, 2, true, false)]
    [InlineData(1, false, 2, false, false)]
    public void HideGhostChatAbility_OnlyFiltersOtherGhosts(
        byte receiver, bool receiverDead, byte sender, bool senderDead, bool expected)
    {
        HideGhostChatAbility.IsOtherGhostMessage(receiver, receiverDead, sender, senderDead)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(1, false, true, true, false, false, true)]
    [InlineData(0, false, true, true, true, false, false)]
    [InlineData(1, false, false, false, true, false, false)]
    [InlineData(1, true, false, false, false, false, true)]
    [InlineData(1, false, true, false, false, false, false)]
    [InlineData(1, false, true, false, true, false, true)]
    [InlineData(1, false, true, false, false, true, true)]
    public void NiceRedRidingHood_HidesGhostChatOnlyWhileRevivalIsPossible(
        int remaining, bool resolving, bool revivable, bool killerAlive, bool reviveOnDeath,
        bool killerBeingExiled, bool expected)
    {
        NiceRedRidingHoodReviveAbility.ShouldHideGhostChat(remaining, resolving, revivable,
            killerAlive, reviveOnDeath, killerBeingExiled).Should().Be(expected);
    }

    [Theory]
    [InlineData(BlackHatHackerInfectionScopeType.Short, 1f)]
    [InlineData(BlackHatHackerInfectionScopeType.Medium, 1.8f)]
    [InlineData(BlackHatHackerInfectionScopeType.Long, 2.5f)]
    public void BlackHatHackerInfectionScope_UsesConfiguredDistance(
        BlackHatHackerInfectionScopeType scope,
        float expected)
    {
        BlackHatHackerInfectionScope.GetDistance(scope).Should().Be(expected);
    }

    [Theory]
    [InlineData(false, false, RoleId.Bullet)]
    [InlineData(false, true, RoleId.Bullet)]
    [InlineData(true, false, RoleId.Jackal)]
    [InlineData(true, true, RoleId.WaveCannonJackal)]
    public void BulletPromotion_RespectsWaveCannonInheritanceSetting(
        bool canPromote,
        bool hasWaveCannon,
        RoleId expected)
    {
        JackalAbility.GetBulletPromoteRole(canPromote, hasWaveCannon).Should().Be(expected);
    }

    [Theory]
    [InlineData(TaskTypes.ResetReactor, true, false, true, true, false)]
    [InlineData(TaskTypes.ResetSeismic, true, false, true, true, false)]
    [InlineData(TaskTypes.RestoreOxy, true, false, true, true, false)]
    [InlineData(TaskTypes.StopCharles, true, false, true, true, false)]
    [InlineData(TaskTypes.FixLights, true, true, false, true, false)]
    [InlineData(TaskTypes.FixComms, true, true, true, false, false)]
    [InlineData(TaskTypes.FixComms, true, false, false, true, true)]
    [InlineData(TaskTypes.FixComms, false, true, true, true, false)]
    [InlineData(TaskTypes.FixLights, true, true, true, true, true)]
    [InlineData(TaskTypes.MushroomMixupSabotage, true, false, false, false, true)]
    [InlineData(TaskTypes.ResetReactor, false, true, true, true, false)]
    [InlineData(TaskTypes.UploadData, true, true, true, true, false)]
    public void TaskmasterInstantRepair_RespectsChildSettings(
        TaskTypes taskType,
        bool enabled,
        bool reactorOxygenElevator,
        bool lights,
        bool comms,
        bool expected)
    {
        Taskmaster.CanFixSabotageInstantly(
            taskType,
            enabled,
            reactorOxygenElevator,
            lights,
            comms
        ).Should().Be(expected);
    }
}
