using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Neutral;

namespace SuperNewRoles.Roles.Ability;

public class SafecrackerAbility : AbilityBase
{
    public float KillGuardTaskRate { get; }
    public int MaxKillGuardCount { get; }
    public float ExiledGuardTaskRate { get; }
    public int MaxExiledGuardCount { get; }
    public float UseVentTaskRate { get; }
    public float UseSaboTaskRate { get; }
    public float ImpostorLightTaskRate { get; }
    public float CheckImpostorTaskRate { get; }
    public bool ChangeTaskPrefab { get; }

    private static readonly List<string> GuardedExileNames = new();

    private int _killGuardCount;
    private int _exiledGuardCount;
    private readonly HashSet<CheckTasks> _unlockedAbilities = new();
    private readonly TaskSelectionExclusionConfig _taskSelectionExclusionConfig;
    private readonly TaskOptionData _task;

    public enum CheckTasks
    {
        KillGuard,
        ExiledGuard,
        UseVent,
        UseSabo,
        ImpostorLight,
        CheckImpostor
    }

    public SafecrackerAbility(
        float killGuardTaskRate,
        int maxKillGuardCount,
        float exiledGuardTaskRate,
        int maxExiledGuardCount,
        float useVentTaskRate,
        float useSaboTaskRate,
        float impostorLightTaskRate,
        float checkImpostorTaskRate,
        bool changeTaskPrefab,
        TaskSelectionExclusionConfig taskSelectionExclusion,
        TaskOptionData task)
    {
        KillGuardTaskRate = killGuardTaskRate;
        MaxKillGuardCount = maxKillGuardCount;
        ExiledGuardTaskRate = exiledGuardTaskRate;
        MaxExiledGuardCount = maxExiledGuardCount;
        UseVentTaskRate = useVentTaskRate;
        UseSaboTaskRate = useSaboTaskRate;
        ImpostorLightTaskRate = impostorLightTaskRate;
        CheckImpostorTaskRate = checkImpostorTaskRate;
        ChangeTaskPrefab = changeTaskPrefab;
        _taskSelectionExclusionConfig = taskSelectionExclusion;
        _task = task;
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        _unlockedAbilities.Clear();
        _killGuardCount = 0;
        _exiledGuardCount = 0;

        SubscribeWithAbility(TryKillEvent.Instance, OnTryKill);
        SubscribeWithAbility(KillResultEvent.Instance, OnKillResult);
        SubscribeWithAbility(TaskCompleteEvent.Instance, OnTaskComplete);
        Player.AttachAbility(new CustomTaskAbility(
            isTaskTrigger: () => true,
            countsForCrewWin: () => false,
            taskOptions: () => _task,
            taskSelectionExclusionConfig: _taskSelectionExclusionConfig), new AbilityParentAbility(this));
        Player.AttachAbility(new CustomTaskTypeAbility(TaskTypes.UnlockSafe, ChangeTaskPrefab, MapNames.Airship), new AbilityParentAbility(this));
        CheckAllAbilities(GetTaskProgress());
    }

    private (int completed, int total) GetTaskProgress()
    {
        var data = Player.Player.Data;
        // 配布途中の空欄を完了扱いしないよう、分母は割り当てられた枠数を使う。
        return (ModHelpers.TaskCompletedData(data).completed, data?.Tasks?.Count ?? 0);
    }

    // 割合を先に小数へ変換すると、25件の60%などで必要数が1件多くなる。
    internal static bool MeetsTaskRate(int completed, int total, float rate)
        => rate == 0f || (rate > 0f && total > 0 && completed * 100 >= total * rate);

    private bool CheckTaskProgress(CheckTasks taskType, (int completed, int total)? progress = null)
    {
        if (_unlockedAbilities.Contains(taskType)) return true;
        float requiredRate = taskType switch
        {
            CheckTasks.KillGuard => KillGuardTaskRate,
            CheckTasks.ExiledGuard => ExiledGuardTaskRate,
            CheckTasks.UseVent => UseVentTaskRate,
            CheckTasks.UseSabo => UseSaboTaskRate,
            CheckTasks.ImpostorLight => ImpostorLightTaskRate,
            CheckTasks.CheckImpostor => CheckImpostorTaskRate,
            _ => throw new System.ArgumentOutOfRangeException(nameof(taskType))
        };
        if (requiredRate <= 0f) return MeetsTaskRate(0, 0, requiredRate);
        var (completed, total) = progress ?? GetTaskProgress();
        if (!MeetsTaskRate(completed, total, requiredRate)) return false;
        _unlockedAbilities.Add(taskType);
        return true;
    }

    public bool CanKillGuard() => CheckTaskProgress(CheckTasks.KillGuard) && _killGuardCount < MaxKillGuardCount;

    public bool CanExiledGuard() => CheckTaskProgress(CheckTasks.ExiledGuard) && _exiledGuardCount < MaxExiledGuardCount;

    public bool CanUseVent() => CheckTaskProgress(CheckTasks.UseVent);

    public bool CanUseSabo() => CheckTaskProgress(CheckTasks.UseSabo);

    public bool HasImpostorLight() => CheckTaskProgress(CheckTasks.ImpostorLight);

    public bool CanCheckImpostor() => CheckTaskProgress(CheckTasks.CheckImpostor);

    private void OnTaskComplete(TaskCompleteEventData data)
    {
        if (data.player != Player) return;

        var progress = GetTaskProgress();
        CheckAllAbilities(progress);

        if (progress.total <= 0 || progress.completed < progress.total) return;
        if (AmongUsClient.Instance.AmHost && !Player.Data.IsDead)
            EndGamer.RpcEndGameWithWinner(Patches.CustomGameOverReason.SafecrackerWin, WinType.SingleNeutral, [Player], Safecracker.Instance.RoleColor, "Safecracker", "WinText");
    }

    private void OnTryKill(TryKillEventData data)
    {
        if (data.RefSuccess && data.RefTarget == Player && CanKillGuard())
            data.Guard(AbilityId);
    }

    private void OnKillResult(KillResultEventData data)
    {
        if (data.Target == Player && data.AppliesTo(AbilityId))
        {
            if (_killGuardCount < MaxKillGuardCount) _killGuardCount++;
            if (data.Killer.AmOwner)
                ExPlayerControl.LocalPlayer.ResetKillCooldown();

            if (Player.AmOwner)
            {
                // TODO: Add translation key
                HudManager.Instance.ShowPopUp(ModTranslation.GetString("SafecrackerKillGuardActivated"));
            }
        }
    }

    internal static bool TryGuardMeetingExile(NetworkedPlayerInfo candidate)
    {
        if (!AmongUsClient.Instance.AmHost || candidate == null || candidate.IsDead || candidate.Disconnected) return false;
        var player = ExPlayerControl.ById(candidate.PlayerId);
        if (player == null || !player.TryGetAbility<SafecrackerAbility>(out var ability) ||
            !ability.CanExiledGuard()) return false;

        RpcConsumeExileGuard(player);
        return true;
    }

    [CustomRPC]
    private static void RpcConsumeExileGuard(ExPlayerControl player)
    {
        if (player == null || !player.TryGetAbility<SafecrackerAbility>(out var ability)) return;

        GuardedExileNames.Add(player.Data.PlayerName);
        ability.ConsumeExileGuard();
    }

    internal static void ClearGuardedExileNames() => GuardedExileNames.Clear();

    internal static void ApplyGuardedExileText(ExileController controller)
    {
        if (controller.initData == null || controller.initData.networkedPlayer != null ||
            GuardedExileNames.Count == 0) return;

        controller.completeString = string.Join("\n", GuardedExileNames.Select(
            name => ModTranslation.GetString("SafecrackerExilePrevented", name)));
    }

    internal void ConsumeExileGuard()
    {
        _exiledGuardCount++;
        if (Player.AmOwner)
            HudManager.Instance.ShowPopUp(ModTranslation.GetString("SafecrackerExiledGuardActivated"));
    }

    private void CheckAllAbilities((int completed, int total) progress)
    {
        CheckTaskProgress(CheckTasks.KillGuard, progress);
        CheckTaskProgress(CheckTasks.ExiledGuard, progress);
        if (CheckTaskProgress(CheckTasks.UseVent, progress) && !Player.HasAbility<CustomVentAbility>())
        {
            Player.AttachAbility(new CustomVentAbility(() => true), new AbilityParentAbility(this));
        }
        if (CheckTaskProgress(CheckTasks.UseSabo, progress) && !Player.HasAbility<CustomSaboAbility>())
        {
            Player.AttachAbility(new CustomSaboAbility(() => true), new AbilityParentAbility(this));
        }

        if (CheckTaskProgress(CheckTasks.ImpostorLight, progress) && !Player.HasAbility<ImpostorVisionAbility>())
        {
            Player.AttachAbility(new ImpostorVisionAbility(() => HasImpostorLight()), new AbilityParentAbility(this));
        }
        if (CheckTaskProgress(CheckTasks.CheckImpostor, progress) && !Player.HasAbility<KnowImpostorAbility>())
        {
            Player.AttachAbility(new KnowImpostorAbility(() => CanCheckImpostor()), new AbilityParentAbility(this));
        }
    }
}
