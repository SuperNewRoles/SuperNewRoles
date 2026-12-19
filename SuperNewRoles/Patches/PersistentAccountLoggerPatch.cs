using HarmonyLib;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(PersistentAccountLogger), nameof(PersistentAccountLogger.Start))]
internal static class PersistentAccountLoggerPatch
{
    private static void Postfix(PersistentAccountLogger __instance)
    {
        // 多重起動などで persLog.log を開けなくても、バニラは終了時に sw.Close() を呼ぶ。
        // 起動時のエラーログは残し、失敗した端末だけ破棄用の出力先を使う。
        __instance.sw ??= new Il2CppSystem.IO.StreamWriter(Il2CppSystem.IO.Stream.Null);
    }
}
