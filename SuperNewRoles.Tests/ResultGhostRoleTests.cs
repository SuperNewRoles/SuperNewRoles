using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using Xunit;

namespace SuperNewRoles.Tests;

public class ResultGhostRoleTests
{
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
