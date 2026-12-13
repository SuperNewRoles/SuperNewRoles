using System;
using UnityEngine;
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
        SubscribeWithAbility(PlayerPhysicsFixedUpdateEvent.Instance, PhysicsUpdate);
        SubscribeWithAbility(DieEvent.Instance, OnDie);
    }
    public override void DetachToAlls()
    {
        base.DetachToAlls();
        Active = false;
    }

    private void OnDie(DieEventData data)
    {
        if (data.player != Player) return;
        if (!Active) return;
        Active = false;
        if (!data.player.AmOwner) return;
        data.player.moveable = true;
        SetCameraLock(false);
    }

    public override void DetachToLocalPlayer()
    {
        base.DetachToLocalPlayer();
        if (Active)
        {
            Player.Player.moveable = true;
            SetCameraLock(false);
        }
    }

    public override void OnClick()
    {
        RpcSetWiseManStatus(true, Player.transform.position);
        SetCameraLock(true);
    }

    private static void SetCameraLock(bool locked)
    {
        var camera = Camera.main;
        if (camera != null && camera.TryGetComponent<FollowerCamera>(out var follower))
            follower.Locked = locked;
    }

    private void OnTryKill(TryKillEventData data)
    {
        if (!data.RefSuccess || Guarded) return;
        if (data.RefTarget != Player) return;
        if (data.Killer == data.RefTarget) return;
        if (!Active) return;
        data.RefSuccess = false;
        Guarded = true;

        // 波動砲自体は専用の反射処理に任せる。波動砲持ちの通常キルには反撃する。
        if (data.DeathType is not (CustomDeathType.WaveCannon or CustomDeathType.WaveCannonSanta))
        {
            // 反撃キルはホストのみがRPC送信し、クライアント間の死亡表示ズレを防ぐ
            if (AmongUsClient.Instance.AmHost && data.Killer != null && data.Killer.IsAlive())
            {
                data.Killer.RpcCustomDeath(CustomDeathType.Suicide);
            }
        }
    }

    public override bool CheckIsAvailable()
    {
        return PlayerControl.LocalPlayer.CanMove && !PlayerControl.LocalPlayer.Data.IsDead;
    }

    [CustomRPC]
    public void RpcSetWiseManStatus(bool isActive, Vector3 position)
    {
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
