using System;
using System.Collections.Generic;
using UnityEngine;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.Events;
using AmongUs.GameOptions;
using SuperNewRoles.Roles.Impostor;
using SuperNewRoles.Ability;
using SuperNewRoles.SuperTrophies;

namespace SuperNewRoles.Roles.Ability;

public class PenguinAbility : TargetCustomButtonBase, IButtonEffect
{
    private float coolDown;
    // IButtonEffect
    private float effectDuration;
    public float EffectDuration => effectDuration;
    public Action OnEffectEnds => () =>
    {
        if (meeting.InMeeting || MeetingHud.Instance != null) return;
        if (Player == null || Player.IsDead() || targetPlayer == null || targetPlayer.IsDead())
        {
            EndPenguin();
            return;
        }
        RpcRequestTimeout(grab.Id);
    };
    public bool isEffectActive { get; set; }
    public float EffectTimer { get; set; }
    public bool effectCancellable => false;
    private readonly bool meetingKill;
    private PenguinMeetingState meeting;
    private PenguinGrabState grab;
    public override Sprite Sprite => _sprite;
    public override string buttonText => ModTranslation.GetString("PenguinButtonText");
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer => coolDown;
    public override Color32 OutlineColor => Penguin.Instance.RoleColor;

    public override bool OnlyCrewmates => true;

    private ExPlayerControl targetPlayer;
    internal bool IsCarrying(PlayerControl target) => targetPlayer?.Player == target;

    private KillableAbility customKillButtonAbility;
    private bool CanDefaultKill;
    private Sprite _sprite;
    public PenguinAbility(float coolDown, float effectDuration, bool meetingKill, bool CanDefaultKill)
    {
        this.coolDown = coolDown;
        this.effectDuration = effectDuration;
        this.meetingKill = meetingKill;
        this.CanDefaultKill = CanDefaultKill;
        _sprite = AssetManager.GetAsset<Sprite>($"PenguinButton_{ModHelpers.GetRandomInt(min: 1, max: 2)}.png");
    }

    public override void OnClick()
    {
        RpcStartPenguin(Target, grab.Id + 1);
        new LateTask(() =>
        {
            if (targetPlayer != null && Player?.AmOwner == true && !meeting.InMeeting && MeetingHud.Instance == null)
                Player.SetKillTimerUnchecked(0.00001f, 0.00001f);
        }, 0f, "PenguinAbilitySetKillTimer");
        ResetTimer();
    }
    private void OnFixedUpdate()
    {
        if (targetPlayer == null) return;
        // 死亡しても掴んでいる問題の対策
        if (targetPlayer.IsDead() || Player.IsDead())
        {
            EndPenguin();
            return;
        }
        if (meeting.InMeeting || MeetingHud.Instance != null || ExileController.Instance != null) return;
        // 拉致通知とベント進入が行き違った場合は、退出が済むまで移動を上書きしない。
        if (targetPlayer.Player.inVent || targetPlayer.Player.walkingToVent)
        {
            targetPlayer.ExitVentIfEntryBlocked();
            return;
        }
        targetPlayer.NetTransform.SnapTo(Player.transform.position);
    }
    public override bool CheckIsAvailable()
    {
        return targetPlayer == null && !meeting.InMeeting && MeetingHud.Instance == null && ExileController.Instance == null &&
            PlayerControl.LocalPlayer.CanMove && Target != null && Target.IsAlive() &&
            !Target.Player.inVent && !Target.Player.walkingToVent;
    }
    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SyncKillCoolTimeAbility.CreateAndAttach(this);
        SubscribeWithAbility(PreCalledMeetingEvent.Instance, OnPreCalledMeeting);
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStarted);
        customKillButtonAbility = new KillableAbility(() => CanDefaultKill || (targetPlayer != null && targetPlayer.IsAlive()));
        Player.AttachAbility(customKillButtonAbility, new AbilityParentAbility(this));
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
        SubscribeWithAbility(WrapUpEvent.Instance, OnWrapUp);
        SubscribeWithAbility(DieEvent.Instance, OnDie);
        SubscribeWithAbility(TryKillEvent.Instance, OnTryKill);
    }

    public override void DetachToAlls()
    {
        meeting = default;
        EndPenguin();
        base.DetachToAlls();
    }

    private void OnTryKill(TryKillEventData data)
    {
        if (data.IsEvaluating || data.Killer != Player || data.RefTarget != targetPlayer) return;
        EndPenguin();
    }

    private void OnDie(DieEventData data)
    {
        if (targetPlayer == null) return;
        ExPlayerControl deadPlayer = data.player;
        if (deadPlayer != Player && deadPlayer != targetPlayer) return;
        // 死亡通知は全端末で発生する。別の拉致に遅れて解除通知が届かないようローカルで解除する。
        EndPenguin();
    }

    private void OnPreCalledMeeting(CalledMeetingEventData data)
    {
        meeting.OnCalled();
        TryMeetingKill();
    }

    private void OnMeetingStarted(MeetingStartEventData data)
    {
        meeting.OnStarted();
        TryMeetingKill();
    }

    private void TryMeetingKill()
    {
        if (!meetingKill || meeting.Handled || !AmongUsClient.Instance.AmHost || targetPlayer == null ||
            Player.IsDead() || targetPlayer.IsDead()) return;

        RpcResolveGrab(grab.Id, targetPlayer, CustomDeathType.KillWithoutKillAnimation);
    }

    private void OnWrapUp(WrapUpEventData data)
    {
        meeting = default;
        if (targetPlayer == null) return;
        if (meetingKill || data.exiled?.PlayerId == Player.PlayerId || Player.IsDead() || targetPlayer.IsDead())
            EndPenguin();
        else if (AmongUsClient.Instance.AmHost)
            RpcResolveGrab(grab.Id, targetPlayer, CustomDeathType.PenguinAfterMeeting);
    }
    [CustomRPC]
    public void RpcStartPenguin(PlayerControl target, int id)
    {
        ExPlayerControl victim = target;
        var hud = MeetingHud.Instance;
        if (!grab.TryStart(id)) return;
        if (victim == null || victim.IsDead() || Player.IsDead() || ExileController.Instance != null ||
            !meeting.CanAcceptGrab(hud != null, hud != null && hud.state == MeetingHud.MeetingStates.Animating))
        {
            // 開始通知が遅れてホストで受理できなかった場合も、対象のベント制限を残さない。
            if (AmongUsClient.Instance.AmHost) RpcEndPenguin(id);
            return;
        }
        if (targetPlayer != victim)
        {
            targetPlayer?.UnblockVentEntry(this);
            targetPlayer = victim;
            victim.BlockVentEntry(this);
        }
        // 通報処理の後にゲストの拉致開始通知が届いた場合も、会議導入中ならキルを判定する。
        if (meeting.InMeeting || hud != null)
            TryMeetingKill();
    }

    [CustomRPC(HostOnly = true)]
    private void RpcEndPenguin(int id)
    {
        if (grab.TryResolve(id)) EndPenguin();
    }

    private void EndPenguin()
    {
        targetPlayer?.UnblockVentEntry(this);
        targetPlayer = null;
        isEffectActive = false;
        EffectTimer = EffectDuration;
    }

    // 時間切れも会議招集もホストで順序を決める。会議中は会議設定に従う。
    [CustomRPC]
    private void RpcRequestTimeout(int id)
    {
        if (!AmongUsClient.Instance.AmHost || id != grab.Id || grab.Resolved) return;
        if (targetPlayer == null)
        {
            RpcEndPenguin(id);
            return;
        }
        if (meeting.InMeeting || MeetingHud.Instance != null || ExileController.Instance != null) return;
        RpcResolveGrab(id, targetPlayer, CustomDeathType.Kill);
    }

    [CustomRPC(HostOnly = true)]
    private void RpcResolveGrab(int id, ExPlayerControl target, CustomDeathType cause)
    {
        // 防御で生き残った場合や死亡イベントから再入した場合も再攻撃しない。
        if (!grab.TryResolve(id)) return;
        if (cause == CustomDeathType.KillWithoutKillAnimation)
            meeting.TryHandle();
        var source = Player;
        EndPenguin();
        if (source != null && source.IsAlive() && target != null && target.IsAlive())
            target.CustomDeath(cause, source: source);
    }
}

// 会議終了時にも番号を保持し、前の拉致の通知が次の拉致に作用しないようにする。
internal struct PenguinGrabState
{
    public int Id { get; private set; }
    public bool Resolved { get; private set; }

    public bool TryStart(int id)
    {
        if (id <= Id) return false;
        Id = id;
        Resolved = false;
        return true;
    }

    public bool TryResolve(int id)
    {
        // 他ゲストではホストの確定通知がペンギンの開始通知を追い越すことがある。
        if (id <= 0 || id < Id || (id == Id && Resolved)) return false;
        Id = id;
        Resolved = true;
        return true;
    }
}

internal struct PenguinMeetingState
{
    public bool InMeeting { get; private set; }
    public bool Handled { get; private set; }
    private bool hudStarted;

    public void OnCalled() => InMeeting = true;
    public void OnStarted() => InMeeting = hudStarted = true;

    // 通報から HUD 初期化までの間と開始演出中は、通報直前の拉致が届くことがある。
    public bool CanAcceptGrab(bool hasHud, bool animating)
        => !Handled && (animating || (!hudStarted && (!hasHud || InMeeting)));

    public bool TryHandle()
    {
        if (Handled) return false;
        InMeeting = Handled = true;
        return true;
    }
}

public class PenguinKillTrophy : SuperTrophyAbility<PenguinKillTrophy>
{
    public override TrophiesEnum TrophyId => TrophiesEnum.PenguinKill;
    public override TrophyRank TrophyRank => TrophyRank.Bronze;

    public override Type[] TargetAbilities => new Type[] { typeof(PenguinAbility) };

    private PenguinAbility _penguinAbility;
    private EventListener<MurderEventData> _onMurderEvent;

    public override void OnRegister()
    {
        // ペンギン能力の取得
        _penguinAbility = ExPlayerControl.LocalPlayer.GetAbility<PenguinAbility>();

        // 殺害イベントのリスナーを登録
        _onMurderEvent = MurderEvent.Instance.AddListener(HandleMurderEvent);
    }

    private void HandleMurderEvent(MurderEventData data)
    {
        // ローカルプレイヤーによるアクション以外は無視する
        if (data.killer != PlayerControl.LocalPlayer)
        {
            return;
        }

        // ペンギンの能力によるキルかどうか確認
        if (_penguinAbility != null && _penguinAbility.isEffectActive)
        {
            // 1回ペンギンでキルした実績を解除
            Complete();
        }
    }

    public override void OnDetached()
    {
        if (_onMurderEvent != null)
        {
            MurderEvent.Instance.RemoveListener(_onMurderEvent);
            _onMurderEvent = null;
        }
    }
}

public class PenguinHundredKillTrophy : SuperTrophyAbility<PenguinHundredKillTrophy>
{
    public override TrophiesEnum TrophyId => TrophiesEnum.PenguinHundredKill;
    public override TrophyRank TrophyRank => TrophyRank.Gold;

    public override Type[] TargetAbilities => new Type[] { typeof(PenguinAbility) };

    private PenguinAbility _penguinAbility;
    private EventListener<MurderEventData> _onMurderEvent;

    private const int RequiredKills = 100;

    public override void OnRegister()
    {
        // ペンギン能力の取得
        _penguinAbility = ExPlayerControl.LocalPlayer.GetAbility<PenguinAbility>();

        // 殺害イベントのリスナーを登録
        _onMurderEvent = MurderEvent.Instance.AddListener(HandleMurderEvent);
    }

    private void HandleMurderEvent(MurderEventData data)
    {
        // ローカルプレイヤーによるアクション以外は無視する
        if (data.killer != PlayerControl.LocalPlayer)
        {
            return;
        }

        // ペンギンの能力によるキルかどうか確認
        if (_penguinAbility != null && _penguinAbility.isEffectActive)
        {
            // キルカウントを増やす
            TrophyData++;

            // 100回達成したらトロフィー獲得
            if (TrophyData >= RequiredKills)
            {
                Complete();
            }
        }
    }

    public override void OnDetached()
    {
        if (_onMurderEvent != null)
        {
            MurderEvent.Instance.RemoveListener(_onMurderEvent);
            _onMurderEvent = null;
        }
    }
}
