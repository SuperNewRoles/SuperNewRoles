using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.Roles.Neutral;

namespace SuperNewRoles.Modules;

internal sealed class TaskProgress
{
    internal readonly byte[] TaskIndices;
    internal readonly int[] CompletedPositions;

    internal TaskProgress(IEnumerable<(uint Id, byte Index, bool IsComplete)> tasks, IReadOnlyDictionary<uint, bool> progress)
    {
        // 元の配布インデックスを残せば、未完了のコモン・ロング・ショートの内訳も維持できる。
        // 表示順や非表示タスクの有無によらず、再配布後のIDを各端末で揃える。
        var ordered = tasks.DistinctBy(task => task.Id).OrderBy(task => task.Id).ToArray();
        TaskIndices = new byte[ordered.Length];
        var completed = new List<int>();
        for (int i = 0; i < ordered.Length; i++)
        {
            var (id, index, isComplete) = ordered[i];
            TaskIndices[i] = index;
            if (progress.GetValueOrDefault(id, isComplete)) completed.Add(i);
        }
        CompletedPositions = completed.ToArray();
    }

    internal static TaskProgress Capture(ExPlayerControl player)
    {
        // タスクバーと同じ同期済みの完了情報を優先し、切断時などに欠けている分だけ本体を参照する。
        var progress = new Dictionary<uint, bool>();
        if (player.Data.Tasks != null)
            foreach (var info in player.Data.Tasks.ToArray())
                if (info != null) progress[info.Id] = info.Complete;
        var tasks = player.Player.myTasks.ToArray()
            .Where(task => task != null && task.TryCast<NormalPlayerTask>() != null)
            .Select(task => (task.Id, Index: (byte)task.Index, task.IsComplete));
        if (player.GetAbility<SaunerAbility>() is { } sauner)
            tasks = tasks.Concat(sauner.HiddenTasks);
        return new TaskProgress(tasks, progress);
    }

    internal void Restore(ExPlayerControl player)
    {
        player.Data.SetTasks(TaskIndices);
        if (CompletedPositions.Length == 0) return;
        // 再配布後のIDで集計と本人のタスクリストを揃える。CompleteTask は能力の完了イベントも発火する。
        var completedIds = new HashSet<uint>();
        foreach (int i in CompletedPositions)
        {
            if (i >= player.Data.Tasks.Count) continue;
            var info = player.Data.Tasks[i];
            if (info == null) continue;
            info.Complete = true;
            completedIds.Add(info.Id);
        }
        foreach (var task in player.Player.myTasks.ToArray())
        {
            if (task == null || !completedIds.Contains(task.Id)) continue;
            var normal = task.TryCast<NormalPlayerTask>();
            if (normal == null) continue;
            normal.taskStep = normal.MaxStep;
            normal.LocationDirty = true;
            if (player.AmOwner) normal.UpdateArrowAndLocation();
        }
    }
}
