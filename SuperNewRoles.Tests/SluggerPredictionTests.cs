using SuperNewRoles.Roles.Ability;
using Xunit;

namespace SuperNewRoles.Tests;

public class SluggerPredictionTests
{
    [Theory]
    [InlineData(0.02f, 0.02f, 0.04f, 0.04f)]
    [InlineData(-0.02f, -0.02f, 0.04f, -0.04f)]
    [InlineData(0.02f, 0.02f, 1f, 0.1f)]
    [InlineData(0.1f, 0.1f, 1f, 0.25f)]
    [InlineData(0.02f, 0.02f, 0f, 0f)]
    [InlineData(0.02f, 0f, 0.1f, 0f)]
    [InlineData(0.02f, -0.02f, 0.1f, 0f)]
    [InlineData(0.32f, 0.2f, 0.1f, 0f)]
    [InlineData(0.05f, 0.2f, 0.1f, 0f)]
    public void LimitsExtrapolation(float previous, float step, float ping, float expected)
    {
        float scale = SluggerPrediction.Scale(previous, 0, step, 0, 0, 0, 0.02f, ping);
        Assert.Equal(expected, step * scale, 5);
    }

    [Fact]
    public void RejectsTurnsAndLatePositionChanges()
    {
        Assert.Equal(0f, SluggerPrediction.Scale(0.1f, 0, 0, 0.1f, 0, 0, 0.02f, 0.1f));
        Assert.Equal(0f, SluggerPrediction.Scale(0.1f, 0, 0.1f, 0, -0.01f, 0, 0.02f, 0.1f));
        Assert.Equal(0f, SluggerPrediction.Scale(0.1f, 0, 0.1f, 0, 1f, 0, 0.02f, 0.1f));
    }
}
