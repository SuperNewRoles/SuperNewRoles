using UnityEngine;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Events;
using System;
using System.Linq;
using SuperNewRoles.Events.PCEvents;

namespace SuperNewRoles.Roles.Ability;

public class HawkAbility : CustomButtonBase, IButtonEffect
{
    private readonly float _coolDown;
    private readonly float _duration;
    private readonly float _zoomMagnification;
    private readonly bool _cannotWalkInEffect;
    private const float DEFAULT_ZOOM_SIZE = 3f;

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("HawkHawkEye.png");
    public override string buttonText => ModTranslation.GetString("HawkButtonText");
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer => _coolDown;

    // IButtonEffect
    public float EffectDuration => _duration;
    public Action OnEffectEnds => RestoreLocalState;
    private bool _effectActive;
    public bool isEffectActive
    {
        get => _effectActive;
        set
        {
            if (_effectActive == value) return;
            _effectActive = value;
            if (!_cannotWalkInEffect) return;
            if (value) Player.BlockMovement(this);
            else Player.UnblockMovement(this);
        }
    }
    public float EffectTimer { get; set; }

    public HawkAbility(float coolDown, float duration, float zoomMagnification, bool cannotWalkInEffect)
    {
        _coolDown = coolDown;
        _duration = duration;
        _zoomMagnification = zoomMagnification;
        _cannotWalkInEffect = cannotWalkInEffect;
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(HawkEvent.Instance, OnHawk);
        SubscribeWithAbility(MeetingStartEvent.Instance, _ => ResetTimer());
        SubscribeWithAbility(DieEvent.Instance, data =>
        {
            if (data.player == Player && Player.AmOwner)
                ResetTimer();
        });
    }

    public override void DetachToLocalPlayer()
    {
        EndHawk();
        base.DetachToLocalPlayer();
    }

    public override void OnClick()
    {
        FastDestroyableSingleton<HudManager>.Instance.ShadowQuad.gameObject.SetActive(false);
        if (_cannotWalkInEffect)
        {
            PlayerControl.LocalPlayer.MyPhysics.body.velocity = Vector2.zero;
        }
    }

    private void OnHawk(HawkEventData data)
    {
        if (!isEffectActive || MeetingHud.Instance != null || Player.IsDead()) return;
        data.RefCancelZoom = true;
        data.RefZoomSize = (int)(DEFAULT_ZOOM_SIZE * _zoomMagnification);
        data.RefAcceleration = true;
    }

    private void EndHawk()
    {
        if (!isEffectActive) return;
        isEffectActive = false;
        RestoreLocalState();
    }

    public override void ResetTimer()
    {
        EndHawk();
        base.ResetTimer();
    }

    private static void RestoreLocalState()
    {
        var local = ExPlayerControl.LocalPlayer;
        if (local == null || local.IsDead() || local.GetAbilities<HawkAbility>().Any(hawk => hawk.isEffectActive)) return;
        var hud = HudManager.Instance;
        if (hud != null && hud.ShadowQuad != null)
            hud.ShadowQuad.gameObject.SetActive(true);
    }

    public override bool CheckIsAvailable()
    {
        return PlayerControl.LocalPlayer.CanMove && !PlayerControl.LocalPlayer.Data.IsDead;
    }
}
