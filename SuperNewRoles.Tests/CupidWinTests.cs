using System.Collections.Generic;
using SuperNewRoles.Modules;
using Xunit;

namespace SuperNewRoles.Tests;

public class CupidWinTests
{
    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    public void OnlyTheSecondLivingWinnerCompletesThePair(byte firstWinner, byte secondWinner)
    {
        var livingWinners = new HashSet<byte> { firstWinner };
        Assert.False(EndGamer.CompletesCupidPair(0, 2, firstWinner, livingWinners));

        livingWinners.Add(secondWinner);
        Assert.True(EndGamer.CompletesCupidPair(0, 2, secondWinner, livingWinners));

        livingWinners.Add(3);
        Assert.False(EndGamer.CompletesCupidPair(0, 2, 3, livingWinners));
        Assert.False(EndGamer.CompletesCupidPair(1, 3, 3, livingWinners));
    }

    [Fact]
    public void MissingOrDuplicateTargetsCannotWin()
    {
        var livingWinners = new HashSet<byte> { 0, 2 };
        Assert.False(EndGamer.CompletesCupidPair(null, 2, 2, livingWinners));
        Assert.False(EndGamer.CompletesCupidPair(0, null, 0, livingWinners));
        Assert.False(EndGamer.CompletesCupidPair(2, 2, 2, livingWinners));
    }
}
