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
        Assert.Same(first, EndGameManagerSetUpPatch.FindWinnerRole(roles, 1, "A"));
        Assert.Same(second, EndGameManagerSetUpPatch.FindWinnerRole(roles, 2, "A"));
        Assert.Null(EndGameManagerSetUpPatch.FindWinnerRole(roles, null, "A"));
        Assert.Same(first, EndGameManagerSetUpPatch.FindWinnerRole([first], null, "A"));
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
        Assert.Equal(expected, EndGameManagerSetUpPatch.FormatGhostHistory([role], role, Label));
        Assert.Equal(expected, EndGameManagerSetUpPatch.FormatGhostHistory([], role, Label));
        Assert.Equal(expected, EndGameManagerSetUpPatch.FormatGhostHistory(null, role, Label));
    }

    [Fact]
    public void UnassignedPlayerHasNoGhostLabel()
    {
        const GhostRoleId none = GhostRoleId.None;
        Assert.Empty(EndGameManagerSetUpPatch.FormatGhostHistory([none], none, id => id.ToString()));
        Assert.Empty(EndGameManagerSetUpPatch.FormatGhostHistory([], none, id => id.ToString()));
    }

    [Fact]
    public void RemovalAndReassignmentPreserveOrderWithoutInternalNoneLabel()
    {
        var text = EndGameManagerSetUpPatch.FormatGhostHistory(
            [GhostRoleId.Cantera, GhostRoleId.None, GhostRoleId.Mirage], GhostRoleId.Mirage, id => id.ToString());
        Assert.Equal(" [Cantera → − → Mirage]", text);
    }
}
