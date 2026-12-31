using System;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Modifiers;
using Xunit;

namespace SuperNewRoles.Tests;

public class TelepathTests
{
    [Theory]
    [InlineData(1, true, true, true, false)]
    [InlineData(2, false, false, false, false)]
    [InlineData(2, true, false, false, true)]
    [InlineData(2, false, true, false, true)]
    [InlineData(3, false, false, true, true)]
    public void AssignmentRequiresPartnerAndEnabledInformation(int count, bool role, bool position, bool kill, bool expected)
        => Assert.Equal(expected, Telepath.CanAssign(count, role, position, kill));

    [Theory]
    [InlineData(false, 15, 0, false)]
    [InlineData(true, 0, 0, true)]
    [InlineData(true, 2, 3, false)]
    [InlineData(true, 3, 3, true)]
    [InlineData(true, 15, 3, true)]
    public void RoleRequiresCompletedMeetings(bool enabled, int completed, int required, bool expected)
        => Assert.Equal(expected, Telepath.RoleUnlocked(enabled, completed, required));

    [Fact]
    public void RoleDisplayChangesOnDeathRevivalAndVanillaRoleChange()
    {
        var living = new TelepathRoleInfo(RoleId.Impostor, RoleTypes.Impostor, true, ModifierRoleId.Telepath);
        var dead = living with { Alive = false };
        Assert.NotEqual(living, dead);
        Assert.Equal(living, dead with { Alive = true });
        Assert.NotEqual(living, living with { VanillaRole = RoleTypes.Shapeshifter });
        Assert.NotEqual(living, living with { Modifiers = ModifierRoleId.None });
    }

    [Fact]
    public void BulkSyncKeysAreUnique()
    {
        var ids = Enum.GetValues<ModifierRoleId>();
        Assert.Equal(ids.Length, ids.Select(RoleOptionManager.ModifierSyncKey).Distinct().Count());
    }

    [Fact]
    public void BulkSyncKeysUseBitPositionsAcrossByteBoundary()
    {
        for (int bit = 0; bit < sizeof(short) * 8; bit++)
        {
            var id = unchecked((ModifierRoleId)(1 << bit));
            Assert.Equal((byte)bit, RoleOptionManager.ModifierSyncKey(id));
        }
        Assert.Equal((byte)32, RoleOptionManager.ModifierSyncKey(ModifierRoleId.None));
    }
}
