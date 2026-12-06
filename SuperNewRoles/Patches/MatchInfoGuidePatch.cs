using HarmonyLib;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(MatchInfoGuide), nameof(MatchInfoGuide.CreateSettingsEntry))]
internal static class MatchInfoGuidePatch
{
    private static void Prefix(StringNames settingName, ref string value)
    {
        if (settingName != StringNames.GameNumImpostors) return;

        // 現在の陣営人数ではなく、ロビーで設定したインポスター数を表示する。
        var options = GameOptionsManager.Instance?.CurrentGameOptions;
        if (options != null)
            value = options.NumImpostors.ToString();
    }
}
