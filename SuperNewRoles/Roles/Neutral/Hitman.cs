using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using Hazel;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using TMPro;
using UnityEngine;

namespace SuperNewRoles.Roles.Neutral;

class Hitman : RoleBase<Hitman>
{
    public override RoleId Role { get; } = RoleId.Hitman;
    public override Color32 RoleColor { get; } = new Color32(86, 41, 18, 255); // 茶色
    public override List<Func<AbilityBase>> Abilities { get; } = [
        () => new HitmanAbility(new HitmanData(
            KillCooldown: HitmanKillCooldown,
            ChangeTargetTime: HitmanChangeTargetTime,
            WinKillCount: HitmanWinKillCount,
            IsOutMission: HitmanIsOutMission,
            OutMissionLimit: HitmanOutMissionLimit,
            CanUseVent: HitmanCanUseVent,
            HasImpostorVision: HitmanHasImpostorVision,
            ResetTargetOnMeeting: HitmanResetTargetOnMeeting
        ))
    ];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override RoleTypes IntroSoundType { get; } = RoleTypes.Impostor;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Neutral;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Neutral;
    public override TeamTag TeamTag { get; } = TeamTag.Neutral;
    public override RoleTag[] RoleTags { get; } = [];
    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Neutral;
    public override RoleId[] RelatedRoleIds { get; } = [];

    // 殺し屋の設定
    [CustomOptionFloat("HitmanKillCooldown", 2.5f, 60f, 2.5f, 30f, translationName: "CoolTime")]
    public static float HitmanKillCooldown;

    [CustomOptionFloat("HitmanChangeTargetTime", 10f, 60f, 2.5f, 60f)]
    public static float HitmanChangeTargetTime;

    [CustomOptionInt("HitmanWinKillCount", 1, 10, 1, 3)]
    public static int HitmanWinKillCount;

    [CustomOptionBool("HitmanIsOutMission", false)]
    public static bool HitmanIsOutMission;

    [CustomOptionInt("HitmanOutMissionLimit", 0, 10, 1, 3, parentFieldName: nameof(HitmanIsOutMission))]
    public static int HitmanOutMissionLimit;

    [CustomOptionBool("HitmanCanUseVent", false, translationName: "CanUseVent")]
    public static bool HitmanCanUseVent;
    [CustomOptionBool("HitmanHasImpostorVision", false, translationName: "HasImpostorVision")]
    public static bool HitmanHasImpostorVision;
    [CustomOptionBool("HitmanResetTargetOnMeeting", true)]
    public static bool HitmanResetTargetOnMeeting;

}

public record HitmanData(
    float KillCooldown,
    float ChangeTargetTime,
    int WinKillCount,
    int OutMissionLimit,
    bool CanUseVent,
    bool IsOutMission,
    bool HasImpostorVision,
    bool ResetTargetOnMeeting
);

public class HitmanAbility : AbilityBase
{
    private CustomKillButtonAbility _killButtonAbility;
    private CustomVentAbility _ventAbility;
    private ShowPlayerUIAbility _showPlayerUIAbility;
    private ImpostorVisionAbility _impostorVisionAbility;

    public HitmanData Data { get; set; }

    private ExPlayerControl _currentTarget;
    private readonly List<ExPlayerControl> _uiTargets = new(1);

    private int _failedCount;
    private int _successCount;
    private float _timer;

    private Arrow ArrowToTarget;

    public HitmanAbility(HitmanData data)
    {
        Data = data;
        _timer = Data.ChangeTargetTime;
    }
    public override void AttachToAlls()
    {
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
        SubscribeWithAbility(MurderEvent.Instance, OnMurder);
        SubscribeWithAbility(MeetingCloseEvent.Instance, OnMeetingClose);
        _killButtonAbility = new CustomKillButtonAbility(
            canKill: () => true,
            killCooldown: () => Data.KillCooldown,
            onlyCrewmates: () => false,
            showTextType: () => ShowTextType.Show,
            showText: () => ModTranslation.GetString("HitmanFaildTimer", _timer.ToString("F1"))
        );
        _ventAbility = new CustomVentAbility(
            canUseVent: () => Data.CanUseVent
        );
        _showPlayerUIAbility = new ShowPlayerUIAbility(
            getPlayerList: GetUiTargets
        );
        _impostorVisionAbility = new ImpostorVisionAbility(
            hasImpostorVision: () => Data.HasImpostorVision
        );

        Player.AttachAbility(_killButtonAbility, new AbilityParentAbility(this));
        Player.AttachAbility(_ventAbility, new AbilityParentAbility(this));
        Player.AttachAbility(_showPlayerUIAbility, new AbilityParentAbility(this));
        Player.AttachAbility(_impostorVisionAbility, new AbilityParentAbility(this));

        SubscribeWithAbility(NameTextUpdateEvent.Instance, OnNameTextUpdate);
    }
    private List<ExPlayerControl> GetUiTargets()
    {
        if (_uiTargets.Count == 1 && _uiTargets[0] == _currentTarget)
            return _uiTargets;
        _uiTargets.Clear();
        if (_currentTarget != null)
            _uiTargets.Add(_currentTarget);
        return _uiTargets;
    }
    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        ArrowToTarget = new Arrow(Color.red);
    }
    public override void DetachToLocalPlayer()
    {
        GameObject.Destroy(ArrowToTarget?.arrow.gameObject);
        ArrowToTarget = null;
    }
    private void OnNameTextUpdate(NameTextUpdateEventData data)
    {
        if (data.Player != Player) return;
        if (!data.Player.Player.Visible) return;
        string hitmanText = ModHelpers.Cs(Color.cyan, $"({_successCount}/{Data.WinKillCount})");
        if (Data.IsOutMission)
            hitmanText += ModHelpers.Cs(Color.red, $"({_failedCount}/{Data.OutMissionLimit})");
        Player.PlayerInfoText.text += hitmanText;
        if (Player.MeetingInfoText != null)
            Player.MeetingInfoText.text += hitmanText;
    }
    private void OnFixedUpdate()
    {
        if (Player.IsDead()) return;
        if (FastDestroyableSingleton<HudManager>.Instance.IsIntroDisplayed || MeetingHud.Instance != null || ExileController.Instance != null) return;
        if (Player.AmOwner && _currentTarget != null && _currentTarget.IsAlive())
            ArrowToTarget?.Update(_currentTarget.transform.position);
        if (!AmongUsClient.Instance.AmHost)
        {
            if (Player.AmOwner && _currentTarget != null && _currentTarget.IsAlive())
                _timer = Mathf.Max(0f, _timer - Time.fixedDeltaTime);
            return;
        }
        if (_currentTarget == null || _currentTarget == Player || _currentTarget.IsDead())
        {
            bool hadTarget = _currentTarget != null;
            reSelect();
            if (hadTarget || _currentTarget != null) SyncMission();
            return;
        }
        _timer -= Time.fixedDeltaTime;
        if (_timer <= 0)
        {
            IncreaseFailedCount();
            reSelect();
            SyncMission();
        }
    }
    private void OnMeetingClose(MeetingCloseEventData _)
    {
        if (!AmongUsClient.Instance.AmHost || !Data.ResetTargetOnMeeting || Player.IsDead()) return;

        // 会議でのターゲット変更は成功・失敗のどちらにも数えない。
        reSelect();
        _timer = Data.ChangeTargetTime;
        SyncMission();
    }
    private void reSelect()
    {
        var candidates = ExPlayerControl.ExPlayerControls.Where(p => p != Player && p.IsAlive() && !p.Data.Disconnected).ToList();
        _currentTarget = candidates.Count == 0 ? null : ModHelpers.GetRandom(candidates);
    }
    private void IncreaseFailedCount()
    {
        _timer = Data.ChangeTargetTime;
        _failedCount++;
        if (Data.IsOutMission && _failedCount >= Data.OutMissionLimit)
            Player.RpcCustomDeath(CustomDeathType.Suicide);
    }
    public void OnMurder(MurderEventData data)
    {
        if (!AmongUsClient.Instance.AmHost || Player.IsDead()) return;
        if (data.killer != Player) return;
        if (!data.resultFlags.HasFlag(MurderResultFlags.Succeeded)) return;
        if (_currentTarget == data.target)
            SuccessfulKill();
        else
        {
            IncreaseFailedCount();
            SyncMission();
        }
    }

    private void SuccessfulKill()
    {
        _timer = Data.ChangeTargetTime;
        _successCount++;
        if (_successCount >= Data.WinKillCount)
        {
            EndGamer.RpcEndGameWithWinner(CustomGameOverReason.HitmanWin, WinType.SingleNeutral, [Player], Hitman.Instance.RoleColor, "Hitman", string.Empty);
        }
        reSelect();
        SyncMission();
    }
    private void SyncMission()
    {
        RpcSyncMission(this, _successCount, _failedCount, _currentTarget?.PlayerId ?? byte.MaxValue, _timer);
    }

    [CustomRPC(HostOnly = true)]
    public static void RpcSyncMission(HitmanAbility ability, int successCount, int failedCount, byte targetId, float timer)
    {
        if (ability == null) return;
        ability._successCount = successCount;
        ability._failedCount = failedCount;
        ability._timer = timer;
        ability._currentTarget = targetId == byte.MaxValue ? null : ExPlayerControl.ById(targetId);
        if (ability.Player.AmOwner)
            NameText.UpdateNameInfo(ability.Player);
    }
}
