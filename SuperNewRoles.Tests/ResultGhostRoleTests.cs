using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using Xunit;

namespace SuperNewRoles.Tests;

public class ResultGhostRoleTests
{
    [Fact]
    public void WinnerRoleUsesPlayerIdEvenWhenNamesMatch()
    {
        var first = new AdditionalTempData.PlayerRoleInfo { PlayerId = 1, PlayerName = "A" };
        var second = new AdditionalTempData.PlayerRoleInfo { PlayerId = 2, PlayerName = "A", GhostRoleId = GhostRoleId.Mirage };
        var roles = new[] { first, second };
        Assert.Same(first, ResultRoles.FindWinnerRole(roles, 1, "A"));
        Assert.Same(second, ResultRoles.FindWinnerRole(roles, 2, "A"));
        Assert.Null(ResultRoles.FindWinnerRole(roles, null, "A"));
        Assert.Same(first, ResultRoles.FindWinnerRole([first], null, "A"));
    }

    [Theory]
    [InlineData(GhostRoleId.Cantera)]
    [InlineData(GhostRoleId.Revenant)]
    [InlineData(GhostRoleId.Mirage)]
    [InlineData(GhostRoleId.GhostMechanic)]
    public void SingleAssignmentUsesFormattedLabelEvenWithoutHistory(GhostRoleId role)
    {
        string Label(GhostRoleId id) => $"<color=red>{id}</color>";
        string expected = $" [{Label(role)}]";
        Assert.Equal(expected, ResultRoles.FormatGhostHistory([role], role, Label));
        Assert.Equal(expected, ResultRoles.FormatGhostHistory([], role, Label));
        Assert.Equal(expected, ResultRoles.FormatGhostHistory(null, role, Label));
    }

    [Fact]
    public void UnassignedPlayerHasNoGhostLabel()
    {
        const GhostRoleId none = GhostRoleId.None;
        Assert.Empty(ResultRoles.FormatGhostHistory([none], none, id => id.ToString()));
        Assert.Empty(ResultRoles.FormatGhostHistory([], none, id => id.ToString()));
    }

    [Fact]
    public void RemovalAndReassignmentPreserveOrderWithoutInternalNoneLabel()
    {
        var text = ResultRoles.FormatGhostHistory(
            [GhostRoleId.Cantera, GhostRoleId.None, GhostRoleId.Mirage], GhostRoleId.Mirage, id => id.ToString());
        Assert.Equal(" [Cantera → − → Mirage]", text);
    }
}
