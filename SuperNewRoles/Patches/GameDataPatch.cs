using HarmonyLib;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles;

namespace SuperNewRoles.Patches;

[HarmonyPatch(typeof(GameData), nameof(GameData.RecomputeTaskCounts))]
public static class GameDataRecomputeTaskCountsPatch
{
    public static bool Prefix()
    {
        // ホストでは下のPostfixが両カウンターを全て再集計するため、本体の走査は不要。
        // 集計をPostfixに残し、本体をスキップした場合も従来と同じ結果を設定する。
        return !AmongUsClient.Instance.AmHost;
    }

    public static void Postfix(GameData __instance)
    {
        if (!AmongUsClient.Instance.AmHost) return;
        // 集計途中の例外や未同期のタスクで、前回値や一部の人数だけで勝利させない。
        __instance.TotalTasks = 1;
        __instance.CompletedTasks = 0;
        int total = 0;
        int completed = 0;
        foreach (var player in ExPlayerControl.ExPlayerControls)
        {
            NetworkedPlayerInfo playerInfo = player.Data;
            if (playerInfo == null) return;
            // 切断していないクルーメイトのタスクのみカウント
            if (!playerInfo.Disconnected && player.roleBase?.WinnerTeam == WinnerTeamType.Crewmate && player.IsCountTask())
            {
                var (playerCompleted, playerTotal) = player.GetAllTaskForShowProgress();
                if (playerCompleted < 0 || playerTotal < 0) return;
                total += playerTotal;
                completed += System.Math.Min(playerCompleted, playerTotal);
            }
        }
        if (total == 0) return;
        __instance.TotalTasks = completed == total ? total : total + 2;
        __instance.CompletedTasks = completed;
    }
}
