using SuperNewRoles.MapCustoms;
using Xunit;

namespace SuperNewRoles.Tests;

public class SporeVisibilityTests
{
    [Theory]
    [InlineData(false, true, true, false, true, false)] // Airship
    [InlineData(true, false, true, false, true, false)] // ファングル設定OFF
    [InlineData(true, true, false, true, true, false)]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(true, true, true, true, false, false)]
    [InlineData(true, true, true, true, true, true)]
    public void FungleOptionsRespectMapAndTeam(bool fungle, bool enabled, bool disableSpores,
        bool impostorsOnly, bool impostor, bool expected)
    {
        Assert.Equal(expected, HideSporeMask.IsSporeEffectDisabled(false, fungle, enabled,
            disableSpores, impostorsOnly, impostor));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GasMaskWorksIndependentlyOfMapOptions(bool fungle)
    {
        Assert.True(HideSporeMask.IsSporeEffectDisabled(true, fungle, false, false, false, true));
    }
}
