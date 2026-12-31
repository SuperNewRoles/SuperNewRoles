using Epic.OnlineServices;
using SuperNewRoles.Patches;
using Xunit;

namespace SuperNewRoles.Tests;

public class InventoryStarPatchTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    [InlineData(int.MaxValue)]
    public void SuccessfulReadAcceptsRepresentableBalance(int amount)
        => Assert.Equal<int?>(amount, InventoryStarPatch.ParseStarBalance(Result.Success, amount));

    [Theory]
    [InlineData(Result.NoConnection, 0L)]
    [InlineData(Result.NoConnection, 42L)]
    [InlineData(Result.Success, -1L)]
    [InlineData(Result.Success, (long)int.MaxValue + 1)]
    [InlineData(Result.Success, long.MaxValue)]
    public void FailedOrInvalidReadDoesNotSupplyReplacementBalance(Result result, long amount)
        => Assert.Null(InventoryStarPatch.ParseStarBalance(result, amount));
}
