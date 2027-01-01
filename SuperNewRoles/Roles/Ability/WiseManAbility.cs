using System;
using UnityEngine;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Events;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Events.PCEvents;

namespace SuperNewRoles.Roles.Ability;

public class WiseManAbility : CustomButtonBase, IButtonEffect
{
    private readonly float _coolDown;
    private readonly float _duration;
    private readonly bool _enableWalk;

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("WiseManButton.png");
    public override string buttonText => ModTranslation.GetString("WiseManButtonText");
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer => _coolDown;

    // IButtonEffect
    public float EffectDuration => _duration;
    public Action OnEffectEnds => () =>
    {
        // エフェクト終了時の処理
        RpcSetWiseManStatus(false, Player.transform.position);
        SetCameraLock(false);
    };
    public bool isEffectActive { get; set; }
    public float EffectTimer { get; set; }

    public bool Active { get; private set; }
    private Vector3 position;
    public bool Guarded { get; set; }

    public WiseManAbility(float coolDown, float duration, bool enableWalk)
    {
        _coolDown = coolDown;
        _duration = duration;
        _enableWalk = enableWalk;
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(TryKillEvent.Instance, OnTryKill);
        SubscribeWithAbility(KillResultEvent.Instance, OnKillResult);
        SubscribeWithAbility(PlayerPhysicsFixedUpdateEvent.Instance, PhysicsUpdate);
        SubscribeWithAbility(DieEvent.Instance, OnDie);
        SubscribeWithAbility(MeetingStartEvent.Instance, _ => ClearShield(restoreMovement: false));
    }
    public override void DetachToAlls()
    {
        base.DetachToAlls();
        ClearShield();
    }

    private void OnDie(DieEventData data)
    {
        if (data.player == Player) ClearShield();
    }

    private void ClearShield(bool restoreMovement = true)
    {
        if (Active && Player?.Player != null && Player.AmOwner)
        {
            if (restoreMovement) Player.Player.moveable = true;
            SetCameraLock(false);
        }
        Active = false;
        Guarded = false;
        isEffectActive = false;
    }

    public override void OnClick()
    {
        if (Player.IsDead() || MeetingHud.Instance != null) return;
        RpcSetWiseManStatus(true, Player.transform.position);
        if (Active) SetCameraLock(true);
    }

    private static void SetCameraLock(bool locked)
    {
        var camera = Camera.main;
        if (camera != null && camera.TryGetComponent<FollowerCamera>(out var follower))
            follower.Locked = locked;
    }

    private void OnTryKill(TryKillEventData data)
    {
        if (!Active || Guarded || !data.RefSuccess || data.RefTarget != Player || data.Killer == Player) return;
        if (data.DeathType == CustomDeathType.TitanStomp &&
            data.Killer != null && data.Killer.TryGetAbility<TitanAbility>(out var titan) && titan.IgnoreWiseManGuard)
            return;
        data.Guard(AbilityId);
    }

    private void OnKillResult(KillResultEventData data)
    {
        if (data.Target != Player || !data.AppliesTo(AbilityId) || Guarded) return;
        Guarded = true;

        // 波動砲自体は専用の反射処理に任せる。波動砲持ちの通常キルには反撃する。
        if (data.DeathType is CustomDeathType.WaveCannon or CustomDeathType.WaveCannonSanta) return;
        if (!AmongUsClient.Instance.AmHost || data.Killer?.IsAlive() != true) return;
        if (data.DeathType == CustomDeathType.TitanStomp)
            Player.RpcCustomDeath(data.Killer, CustomDeathType.TitanReflected);
        else
            data.Killer.RpcCustomDeath(CustomDeathType.Suicide);
    }

    public override bool CheckIsAvailable()
    {
        return PlayerControl.LocalPlayer.CanMove && !PlayerControl.LocalPlayer.Data.IsDead;
    }

    [CustomRPC]
    public void RpcSetWiseManStatus(bool isActive, Vector3 position)
    {
        if (isActive && (Player.IsDead() || MeetingHud.Instance != null)) return;
        Active = isActive;
        this.position = position;
        Guarded = false;
    }

    private void PhysicsUpdate(PlayerPhysicsFixedUpdateEventData data)
    {
        if (!Active) return;
        if (data.Instance.myPlayer != Player) return;
        if (Player.IsDead()) return;
        if (_enableWalk)
        {
            // 賢者ステップを意図的にする
            Player.MyPhysics.body.velocity = new(1, 0);
            Player.transform.position = position;
        }
        // 自視点のみじゃないと有効にしたタイミングでむっちゃ不自然になる
        else if (Player.AmOwner)
        {
            Player.MyPhysics.body.velocity = Vector2.zero;
            Player.transform.position = position;
        }
    }

    public override void OnMeetingEnds()
    {
        base.OnMeetingEnds();
        // CustomButtonBase が WrapUpEvent で呼び出すため、解除通知はここだけで送る。
        RpcSetWiseManStatus(false, Player.transform.position);
        SetCameraLock(false);
    }
}
