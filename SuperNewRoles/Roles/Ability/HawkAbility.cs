using HarmonyLib;
using UnityEngine;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Events;
using System;
using System.Collections.Generic;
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
    public bool isEffectActive { get; set; }
    public float EffectTimer { get; set; }
    public bool BlocksMovement => isEffectActive && _cannotWalkInEffect;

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
        if (local == null || local.IsDead() || GetEffectState(local.GetAbilities<HawkAbility>()).Active) return;
        var hud = HudManager.Instance;
        if (hud != null && hud.ShadowQuad != null)
            hud.ShadowQuad.gameObject.SetActive(true);
    }

    internal static bool IsMovementBlocked(PlayerControl player)
    {
        var local = ExPlayerControl.LocalPlayer;
        if (local == null || local.Player != player) return false;
        if (!GetEffectState(local.GetAbilities<HawkAbility>()).BlocksMovement) return false;
        return player.AmOwner && local.IsAlive() && AmongUsClient.Instance != null &&
            AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started;
    }

    // 役職交換でモディファイアと重なった場合も、残っている効果を優先する。
    internal static (bool Active, bool BlocksMovement) GetEffectState(IReadOnlyList<HawkAbility> abilities)
    {
        bool active = false;
        for (int i = 0; i < abilities.Count; i++)
        {
            var ability = abilities[i];
            if (ability.BlocksMovement) return (true, true);
            active |= ability.isEffectActive;
        }
        return (active, false);
    }

    public override bool CheckIsAvailable()
    {
        return PlayerControl.LocalPlayer.CanMove && !PlayerControl.LocalPlayer.Data.IsDead;
    }
}

// 他の処理と共有する moveable は変更せず、ホークの効果中だけ移動を制限する。
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CanMove), MethodType.Getter)]
internal static class HawkCanMovePatch
{
    private static void Postfix(PlayerControl __instance, ref bool __result)
    {
        if (__result && HawkAbility.IsMovementBlocked(__instance))
            __result = false;
    }
}
