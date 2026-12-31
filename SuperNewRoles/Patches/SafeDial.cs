using System;

namespace SuperNewRoles.Patches;

internal static class SafeDial
{
    private const float DialOffset = 45f;
    private const float PreviewTolerance = 5f;
    internal const float ReversalThresholdRadians = 0.15f;

    // ドラッグ中の生の角度を、指を離したときに本体が使う表示角度にそろえる。
    internal static float NormalizeRotation(float rotation)
    {
        float angle = rotation % 360f;
        return angle < 0f ? angle + 360f : angle;
    }

    internal static bool TryGetReversalRotation(float rotation, float deltaRadians, float lastDirection,
        int expected, out float previousRotation)
    {
        previousRotation = 0f;
        // 本体の回転方向は入力差分と逆符号。正しい方向から反転した場合だけ補正する。
        if (lastDirection != Math.Sign(expected) || deltaRadians * lastDirection <= 0f)
            return false;

        // 正解表示の範囲内に留まる微小な揺れは本体の判定に任せる。
        if (IsInPreview(rotation, expected))
            return false;

        previousRotation = NormalizeRotation(rotation - deltaRadians * (180f / MathF.PI));
        return IsInPreview(previousRotation, expected);
    }

    private static bool IsInPreview(float rotation, int expected)
    {
        float difference = rotation + DialOffset - Math.Abs(expected);
        return MathF.Abs(MathF.IEEERemainder(difference, 360f)) <= PreviewTolerance;
    }
}
