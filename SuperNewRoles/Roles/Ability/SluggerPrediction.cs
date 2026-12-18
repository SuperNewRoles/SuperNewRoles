using System;

namespace SuperNewRoles.Roles.Ability;

internal static class SluggerPrediction
{
    internal const float MaxTime = 0.1f;
    private const float MaxDistance = 0.25f;

    // 直近の物理更新2回と、最後の更新から攻撃確定までの移動を比較する。
    // 戻り値は直近1ステップの移動ベクトルに掛ける倍率。
    internal static float Scale(float prevX, float prevY, float x, float y,
        float extraX, float extraY, float stepTime, float halfPing)
    {
        if (stepTime <= 0 || halfPing <= 0) return 0;
        float previous = prevX * prevX + prevY * prevY;
        float current = x * x + y * y;
        float extra = extraX * extraX + extraY * extraY;
        const float maxStep = MaxDistance * MaxDistance;
        if (previous <= 0 || current <= 0 || previous > maxStep || current > maxStep || extra > maxStep)
            return 0;

        // 45度を超える方向転換・反転・急な速度変化では現在位置を優先する。
        if (prevX * x + prevY * y < MathF.Sqrt(previous * current * 0.5f) ||
            extraX * x + extraY * y < MathF.Sqrt(extra * current * 0.5f) ||
            current > previous * 4f || previous > current * 4f)
            return 0;

        return MathF.Min(MathF.Min(halfPing, MaxTime) / stepTime, MaxDistance / MathF.Sqrt(current));
    }
}
