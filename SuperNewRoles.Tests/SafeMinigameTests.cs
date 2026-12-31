using System;
using SuperNewRoles.Patches;
using Xunit;

namespace SuperNewRoles.Tests;

public class SafeMinigameTests
{
    [Theory]
    [InlineData(405f, 45f)] // 本体が45度を加えて「2」の90度と比較する
    [InlineData(-315f, 45f)]
    [InlineData(360f, 0f)]
    [InlineData(-1f, 359f)]
    [InlineData(315f, 315f)]
    [InlineData(412.5f, 52.5f)]
    public void DragRotationMatchesDisplayedRotation(float raw, float displayed)
    {
        Assert.Equal(displayed, SafeDial.NormalizeRotation(raw));
    }

    [Theory]
    [InlineData(53f, 8f, 1f, 90, 45f)]
    [InlineData(172f, -8f, -1f, -225, 180f)]
    [InlineData(352f, -8f, -1f, -45, 0f)]
    [InlineData(323f, 8f, 1f, 360, 315f)]
    [InlineData(58f, 8f, 1f, 90, 50f)]
    public void ReversalUsesLastAlignedPosition(float current, float degrees, float direction, int expected, float previous)
    {
        float delta = degrees * (MathF.PI / 180f);
        Assert.True(SafeDial.TryGetReversalRotation(current, delta, direction, expected, out float result));
        Assert.Equal(previous, result, 4);
    }

    [Theory]
    [InlineData(53f, 8f, 1f, 135)] // 別の番号
    [InlineData(37f, -8f, -1f, 90)] // 指定と逆の向きから到達
    [InlineData(37f, -8f, 1f, 90)] // 同じ向きに通過
    [InlineData(53f, 8f, 0f, 90)] // 操作開始直後
    [InlineData(46f, 1f, 1f, 90)] // 正解範囲内の揺れ
    [InlineData(59f, 8f, 1f, 90)] // 反転前も正解範囲外
    public void OtherInputKeepsVanillaJudgment(float current, float degrees, float direction, int expected)
    {
        Assert.False(SafeDial.TryGetReversalRotation(current, degrees * (MathF.PI / 180f), direction, expected, out _));
    }
}
