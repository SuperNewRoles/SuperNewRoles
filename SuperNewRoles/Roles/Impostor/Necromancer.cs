using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using UnityEngine;

namespace SuperNewRoles.Roles.Impostor;

class Necromancer : RoleBase<Necromancer>
{
    public override RoleId Role { get; } = RoleId.Necromancer;
    public override Sprite RoleIcon => AssetManager.GetAsset<Sprite>("NecromancerRoleIcon.png");
    public override Color32 RoleColor { get; } = Palette.ImpostorRed;
    public override List<Func<AbilityBase>> Abilities { get; } = [
        () => new VisibleGhostAbility(() => true),
        () => new NecromancerCurseButtonAbility(new NecromancerCurseButtonData(NecromancerMaxRevenants, NecromancerCurseCooldown)),
        () => new NecromancerRevenantArrowAbility()];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override RoleTypes IntroSoundType { get; } = RoleTypes.Impostor;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Impostor;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Impostor;
    public override TeamTag TeamTag { get; } = TeamTag.Impostor;
    public override RoleTag[] RoleTags { get; } = [];
    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Impostor;

    [CustomOptionFloat("NecromancerCurseCooldown", 2.5f, 60f, 2.5f, 30f)]
    public static float NecromancerCurseCooldown;

    [CustomOptionInt("NecromancerMaxRevenants", 1, 15, 1, 1)]
    public static int NecromancerMaxRevenants;

    [CustomOptionInt("RevenantRequiredTasks", 0, 15, 1, 3)]
    public static int RevenantRequiredTasks;

    [CustomOptionInt("RevenantHauntDuration", 1, 15, 1, 5)]
    public static int RevenantHauntDuration;

    [CustomOptionFloat("RevenantHauntVision", 0f, 1.0f, 0.1f, 0.1f)]
    public static float RevenantHauntVision;

    [CustomOptionBool("RevenantCannotReportWhileHaunted", true)]
    public static bool RevenantCannotReportWhileHaunted;
}
public record NecromancerCurseButtonData(int MaxCurseCount, float cooldown);
public class NecromancerCurseButtonAbility : TargetCustomButtonBase, IAbilityCount
{
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("NecromancerButton.png");
    public override Color32 OutlineColor => Palette.ImpostorRed;
    public override bool OnlyCrewmates => false;
    public override Func<bool> IsDeadPlayerOnly => () => true;
    public override Func<ExPlayerControl, bool> IsTargetable => (player) => player.GhostRole != GhostRoleId.Revenant;
    public override bool CheckIsAvailable() => Target != null && ExPlayerControl.LocalPlayer.Player.CanMove;
    protected override KeyType keytype => KeyType.Ability1;

    public override float DefaultTimer => Data.cooldown;
    public override string buttonText => ModTranslation.GetString("NecromancerCurseButtonText");

    public NecromancerCurseButtonData Data { get; }

    public override ShowTextType showTextType => ShowTextType.ShowWithCount;

    public NecromancerCurseButtonAbility(NecromancerCurseButtonData data)
    {
        Data = data;
        Count = Data.MaxCurseCount;
    }

    public override bool CheckHasButton()
        => base.CheckHasButton() && HasCount;

    public override void OnClick()
    {
        var target = Target;
        if (!HasCount || !CanAssign(target)) return;
        var (tasks, completed) = CaptureTasks(target);
        if (!IsValidTaskSnapshot(tasks, completed)) return;
        this.UseAbilityCount();
        RpcAssignRevenantWithTasks(target, tasks, completed);
    }

    private static bool CanAssign(ExPlayerControl player) =>
        player?.Player != null && player.Data?.Role != null && player.Data.IsDead &&
        !player.Data.Disconnected && player.GhostRole != GhostRoleId.Revenant;

    private static (List<byte> Tasks, List<uint> Completed) CaptureTasks(ExPlayerControl player)
    {
        var tasks = new List<byte>();
        var completed = new List<uint>();
        // ゲストの Data.Tasks は TypeId が全て 0 の場合がある。通常の忘却者と同じ実タスクを参照する。
        foreach (var task in player.Player.myTasks)
        {
            if (task == null || task.TryCast<NormalPlayerTask>() == null) continue;
            // SetTasks は配列の添字を新しいタスク ID にする。
            if (task.IsComplete) completed.Add((uint)tasks.Count);
            tasks.Add((byte)task.Index);
        }
        return (tasks, completed);
    }

    // 旧RPCの受信経路を残す。新規の付与では再配布前の同じタスク情報を全端末に送る。
    [CustomRPC]
    public static void RpcAssignRevenant(ExPlayerControl player)
    {
        if (!CanAssign(player)) return;
        var (tasks, completed) = CaptureTasks(player);
        AssignRevenant(player, tasks, completed);
    }

    [CustomRPC]
    private void RpcAssignRevenantWithTasks(ExPlayerControl player, List<byte> tasks, List<uint> completed)
    {
        if (!CanAssign(player) || !IsValidTaskSnapshot(tasks, completed)) return;
        AssignRevenant(player, tasks, completed);
    }

    private static bool IsValidTaskSnapshot(List<byte> tasks, List<uint> completed)
    {
        if (tasks == null || completed == null || completed.Count > tasks.Count) return false;
        var ship = ShipStatus.Instance;
        if (ship == null || tasks.Any(id => ship.GetTaskById(id) == null)) return false;
        for (int i = 0; i < completed.Count; i++)
        {
            if (completed[i] >= tasks.Count || (i > 0 && completed[i] <= completed[i - 1])) return false;
        }
        return true;
    }

    private static void AssignRevenant(ExPlayerControl player, List<byte> tasks, List<uint> completed)
    {
        // 通常役職の解除とレヴェナント用タスクの再配布より前に記録する。
        var original = new ExPlayerControl.AmnesiacRoleState(player, tasks, completed);
        RevenantAbility.ClearHauntedStatus(player);

        // SetGhostRole handles the haunt menu before the ability button is hidden.
        var minigame = Minigame.Instance;
        if (player.AmOwner && minigame != null && minigame.TryCast<HauntMenuMinigame>() == null)
            minigame.Close();
        bool isImpostorTeam = player.IsImpostor();
        player.SetRole(isImpostorTeam ? RoleId.Impostor : RoleId.Crewmate);
        player.SetGhostRole(GhostRoleId.Revenant);
        if (player.TryGetAbility<RevenantAbility>(out var revenant))
            revenant.OriginalInheritance = original;
        RoleManager.Instance.SetRole(player, isImpostorTeam ? RoleTypes.ImpostorGhost : RoleTypes.CrewmateGhost);
        NameText.UpdateNameInfo(player);
    }
}

public class NecromancerRevenantArrowAbility : AbilityBase
{
    private List<(ExPlayerControl player, Arrow arrow)> _arrows = [];
    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
        SubscribeWithAbility(MeetingCloseEvent.Instance, OnMeetingClose);
        _arrows = [];
    }

    public void OnMeetingClose(MeetingCloseEventData _)
    {
        RemoveInvalidArrows();
    }

    private void RemoveInvalidArrows()
    {
        for (int i = _arrows.Count - 1; i >= 0; i--)
        {
            var data = _arrows[i];
            if (IsActiveRevenant(data.player)) continue;

            if (data.arrow?.arrow != null)
                GameObject.Destroy(data.arrow.arrow);
            _arrows.RemoveAt(i);
        }
    }

    private static bool IsActiveRevenant(ExPlayerControl player)
        => player != null &&
           player.Data != null &&
           !player.Data.Disconnected &&
           ExPlayerControl.ById(player.PlayerId) == player &&
           player.GhostRole == GhostRoleId.Revenant;

    public override void DetachToLocalPlayer()
    {
        foreach (var data in _arrows)
        {
            if (data.arrow?.arrow != null)
                GameObject.Destroy(data.arrow.arrow);
        }
        _arrows.Clear();
        base.DetachToLocalPlayer();
    }

    public void OnFixedUpdate()
    {
        RemoveInvalidArrows();
        if (ExPlayerControl.LocalPlayer.IsDead()) return;
        foreach (ExPlayerControl player in ExPlayerControl.ExPlayerControls)
        {
            if (player.GhostRole != GhostRoleId.Revenant) continue;
            var arrow = _arrows.FirstOrDefault(arrow => arrow.player == player);
            if (arrow == default)
                _arrows.Add((player, new Arrow(Necromancer.Instance.RoleColor)));
            else
                arrow.arrow.Update(player.transform.position);
        }
    }
}
