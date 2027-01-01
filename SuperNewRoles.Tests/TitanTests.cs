using System.Reflection;
using SuperNewRoles.CustomObject;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Impostor;
using Xunit;

namespace SuperNewRoles.Tests;

public class TitanTests
{
    [Theory]
    [InlineData(0f, 2f, 5f, 1f)]
    [InlineData(2f, 2f, 0f, 1f)]
    [InlineData(2.1f, 2f, 0f, 0f)]
    [InlineData(2.2f, 2f, 5f, 0.9025f)]
    [InlineData(4f, 2f, 5f, 0.25f)]
    [InlineData(5f, 2f, 5f, 0.0625f)]
    [InlineData(6f, 2f, 5f, 0f)]
    [InlineData(7f, 2f, 5f, 0f)]
    [InlineData(8f, 6f, 5f, 0.25f)]
    [InlineData(10f, 6f, 5f, 0f)]
    [InlineData(2.4f, 2f, 1f, 0.25f)]
    [InlineData(7f, 2f, 1f, 0f)]
    public void RumbleFadesFromShadowEdgeWithLocalVision(float distance, float radius, float vision, float expected)
    {
        Assert.Equal(expected, TitanFoot.RumbleVolume(distance, radius, vision), 5);
    }

    [Theory]
    [InlineData(0.2f)]
    [InlineData(0.5f)]
    [InlineData(1.5f)]
    [InlineData(5f)]
    public void RumbleBuildsFasterNearImpactAtAnyDelay(float delay)
    {
        var far = TitanFoot.RumblePlayback(0.1f, delay);
        var halfway = TitanFoot.RumblePlayback(0.5f, delay);
        var near = TitanFoot.RumblePlayback(0.9f, delay);

        Assert.True(far.Volume > 0f && far.Volume < halfway.Volume);
        Assert.True(near.Volume - halfway.Volume > halfway.Volume - far.Volume);
        Assert.True(far.Pitch < 1f && far.Pitch < halfway.Pitch && near.Pitch > 1f);
        Assert.True(near.Pitch - halfway.Pitch > halfway.Pitch - far.Pitch);
        Assert.Equal(0f, TitanFoot.RumblePlayback(0f, delay).Volume);
        Assert.Equal(0f, TitanFoot.RumblePlayback(1f, delay).Volume);
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(25f, true)]
    public void ZeroCooldownAlsoSkipsTheInitialWait(float cooldown, bool useInitialCooldown)
    {
        var ability = new TitanAbility(new TitanData(cooldown, 2f, 1.5f, true, true, true, false));
        Assert.Equal(cooldown, ability.DefaultTimer);
        Assert.Equal(useInitialCooldown, ability.IsFirstCooldownTenSeconds);
    }

    [Theory]
    [InlineData(0f, 0f, 0.2f)]
    [InlineData(0f, 0.3f, 0.2f)]
    [InlineData(0.5f, 0.4f, 0.2f)]
    [InlineData(1.5f, 0f, 1.5f)]
    [InlineData(1.5f, 0.2f, 1.3f)]
    public void LandingAlwaysIncludesTheFall(float delay, float latency, float expected)
    {
        Assert.Equal(expected, TitanStompFrame.LandingDelay(delay, latency), 5);
    }

    [Theory]
    [InlineData(-0.2f, 0f, false, false, false)]
    [InlineData(-0.1f, 0.25f, false, false, false)]
    [InlineData(0f, 1f, true, false, false)]
    [InlineData(0.5f, 1f, true, true, false)]
    [InlineData(0.875f, 0.75f, true, true, false)]
    [InlineData(1.05f, 0f, false, true, true)]
    [InlineData(1.5f, 0f, false, true, true)]
    public void FootIsLethalFromImpactUntilFullyRetracted(float time, float length, bool lethal, bool returned, bool finished)
    {
        var frame = new TitanStompFrame(time);
        Assert.Equal(length, frame.Length, 5);
        Assert.Equal(lethal, frame.CanCrush);
        Assert.Equal(returned, frame.ShouldReturn);
        Assert.Equal(finished, frame.Finished);
    }

    [Theory]
    [InlineData(0.5f, 0f, 0f)]
    [InlineData(0.7f, 0.75f, 0f)]
    [InlineData(0.9f, 1f, 0f)]
    [InlineData(0.975f, 1f, 0.5f)]
    [InlineData(1.05f, 1f, 1f)]
    public void ViewFadesInOnlyAfterCameraReturns(float time, float progress, float opacity)
    {
        var frame = new TitanStompFrame(time);
        Assert.Equal(progress, frame.CameraProgress, 5);
        Assert.Equal(opacity, frame.ViewOpacity, 5);
        Assert.Equal(time >= 0.9f, frame.CameraReturned);
        Assert.Equal(time < 1.05f, frame.CanCrush);
    }

    [Theory]
    [InlineData(32f, 18f, 16f / 9f, 9)] // 画面と同じ比率ならどちらの辺でも同じ
    [InlineData(64f, 18f, 16f / 9f, 18)] // 横長のマップは横幅に合わせる
    [InlineData(32f, 40f, 16f / 9f, 20)] // 縦長のマップは高さに合わせる
    [InlineData(30f, 19f, 16f / 9f, 10)] // 端が切れないよう切り上げる
    public void OverviewZoomFitsWholeMap(float width, float height, float aspect, int expected)
    {
        Assert.Equal(expected, TitanOverviewZoom.GetSize(width, height, aspect));
    }

    [Theory]
    [InlineData(nameof(Titan.TitanRevealFootColor))]
    [InlineData(nameof(Titan.TitanFriendlyFire))]
    [InlineData(nameof(Titan.TitanCanUseNormalKill))]
    public void BooleanOptionsAreEnabledByDefault(string field)
    {
        var option = typeof(Titan).GetField(field)!.GetCustomAttribute<CustomOptionBoolAttribute>()!;
        Assert.True(option.DefaultValue);
    }

    [Fact]
    public void WiseManCanReflectStompByDefault()
    {
        var field = typeof(Titan).GetField(nameof(Titan.TitanIgnoreWiseManGuard))!;
        Assert.False(field.GetCustomAttribute<CustomOptionBoolAttribute>()!.DefaultValue);
    }

    [Theory]
    [InlineData(nameof(Titan.TitanCoolTime), 0f, 60f, 2.5f, 25f)]
    [InlineData(nameof(Titan.TitanStompRange), 0.5f, 10f, 0.5f, 2f)]
    [InlineData(nameof(Titan.TitanStompDelay), 0f, 5f, 0.5f, 1.5f)]
    public void NumericOptionsMatchSpecification(string field, float min, float max, float step, float defaultValue)
    {
        var option = typeof(Titan).GetField(field)!.GetCustomAttribute<CustomOptionFloatAttribute>()!;
        Assert.Equal(min, option.Min);
        Assert.Equal(max, option.Max);
        Assert.Equal(step, option.Step);
        Assert.Equal(defaultValue, option.Min + option.Step * option.GenerateDefaultSelection());
    }
}
