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
        this.UseAbilityCount();
        RpcAssignRevenant(Target);
    }

    [CustomRPC]
    public static void RpcAssignRevenant(ExPlayerControl player)
    {
        RevenantAbility.ClearHauntedStatus(player);

        if (player.AmOwner) CloseMinigameForRevenant();
        bool isImpostorTeam = player.IsImpostor();
        player.SetRole(isImpostorTeam ? RoleId.Impostor : RoleId.Crewmate);
        player.SetGhostRole(GhostRoleId.Revenant);
        RoleManager.Instance.SetRole(player, isImpostorTeam ? RoleTypes.ImpostorGhost : RoleTypes.CrewmateGhost);
        NameText.UpdateNameInfo(player);
    }

    private static void CloseMinigameForRevenant()
    {
        var game = Minigame.Instance;
        // 憑依画面は役職変更時の専用処理で閉じる。
        if (game == null || game.TryCast<HauntMenuMinigame>() != null) return;

        try
        {
            StopOxygenTaskLoops(game);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to stop oxygen task sound: {ex}", "Necromancer");
        }

        try
        {
            // Closing 中は本体の Close が終了演出を再開せず、そのまま破棄する。
            game.Close();
        }
        catch (Exception ex)
        {
            // 本人の画面終了に失敗しても、他端末と同じくレヴェナントの付与を続ける。
            Logger.Warning($"Failed to close minigame on Revenant assignment: {ex}", "Necromancer");
            if (game != null) UnityEngine.Object.Destroy(game.gameObject);
        }
    }

    private static void StopOxygenTaskLoops(Minigame game)
    {
        var monitor = game.TryCast<MonitorOxyMinigame>();
        var canisters = game.TryCast<FillCanistersGame>();
        if (monitor == null && canisters == null) return;

        // Close の終了演出中に Update や Run がループ音を再開しないようにする。
        // タスク完了直後に予約された CoStartClose もここで取り消す。
        game.enabled = false;
        game.StopAllCoroutines();

        if (canisters != null)
        {
            StopTaskLoop(canisters.FillLoop);
            return;
        }

        // 本体の Close は最後の ActiveSound しか停止しない。
        var clips = monitor.DragSounds;
        if (clips == null) return;
        foreach (var clip in clips)
            StopTaskLoop(clip);
    }

    private static void StopTaskLoop(AudioClip clip)
    {
        var sounds = SoundManager.Instance;
        if (clip == null || sounds == null || sounds.allSources == null) return;
        if (sounds.allSources.TryGetValue(clip, out var source) && source != null && source.loop && source.clip == clip)
            source.Stop();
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
