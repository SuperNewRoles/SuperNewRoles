using AmongUs.GameOptions;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using System.Collections;
using UnityEngine;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using System;
using SuperNewRoles.Roles.Impostor;

namespace SuperNewRoles.Roles.Ability;

public class ShapeshiftButtonAbility : CustomButtonBase, IButtonEffect
{
    public float DurationTime;
    public float CoolTime;
    public int MaxUseCount;

    public override Sprite Sprite => SpriteName != null ? AssetManager.GetAsset<Sprite>(SpriteName) : FastDestroyableSingleton<RoleManager>.Instance.GetRole(RoleTypes.Shapeshifter).Ability.Image;
    public override string buttonText => FastDestroyableSingleton<TranslationController>.Instance.GetString(StringNames.ShapeshiftAbility);
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer => CoolTime;

    public bool isEffectActive { get; set; }

    public Action OnEffectEnds => () =>
    {
        _shapeTarget = null;
        PlayerControl.LocalPlayer.RpcShapeshift(PlayerControl.LocalPlayer, true); // Revert shape
        ResetTimer(); // Start cooldown
    };

    public float EffectDuration => DurationTime;
    public float EffectTimer { get; set; }
    public bool effectCancellable => true; // Allow cancelling the shapeshift early

    private PlayerControl _shapeTarget;
    public PlayerControl ShapeTarget => _shapeTarget;

    public override ShowTextType showTextType => MaxUseCount > 0 ? ShowTextType.ShowWithCount : ShowTextType.Hidden;
    public string SpriteName { get; }

    public ShapeshiftButtonAbility(float coolTime, float durationTime, int maxUseCount = -1, string spriteName = null)
    {
        DurationTime = durationTime;
        CoolTime = coolTime;
        MaxUseCount = maxUseCount;
        Count = maxUseCount;
        SpriteName = spriteName;
    }

    public override void OnClick()
    {
        if (MaxUseCount > 0 && Count <= 0)
            return;

        RoleTypes baseRole = ExPlayerControl.LocalPlayer.Data.Role.Role;
        float killTimer = PlayerControl.LocalPlayer.killTimer;
        RoleManager.Instance.SetRole(Player, RoleTypes.Shapeshifter);
        try
        {
            ExPlayerControl.LocalPlayer.Data.Role.TryCast<ShapeshifterRole>()?.UseAbility();

            // ShapeshifterMinigame checks the current vanilla role while selecting a target.
            // Restoring the role here leaves the minigame open and the player unable to move.
            // Keep the temporary role until the target is selected or the minigame is cancelled.
            if (Minigame.Instance?.TryCast<ShapeshifterMinigame>() != null)
                FastDestroyableSingleton<HudManager>.Instance.StartCoroutine(RestoreBaseRoleAfterMinigame(baseRole, killTimer).WrapToIl2Cpp());
            else
                RestoreBaseRole(baseRole, killTimer);
        }
        catch
        {
            RestoreBaseRole(baseRole, killTimer);
            throw;
        }

        new LateTask(() =>
        {
            isEffectActive = false;
            Timer = 0.0001f;
            actionButton.cooldownTimerText.color = Palette.EnabledColor;
        }, 2f / 60f, "ShapeshiftButtonAbility");
    }

    private IEnumerator RestoreBaseRoleAfterMinigame(RoleTypes baseRole, float killTimer)
    {
        while (Minigame.Instance?.TryCast<ShapeshifterMinigame>() != null)
            yield return null;

        RestoreBaseRole(baseRole, killTimer);
    }

    private void RestoreBaseRole(RoleTypes baseRole, float killTimer)
    {
        // Do not overwrite a role changed by another game flow while the minigame was open.
        if (Player?.Data?.Role?.Role == RoleTypes.Shapeshifter)
            RoleManager.Instance.SetRole(Player, baseRole);
        if (PlayerControl.LocalPlayer != null)
            PlayerControl.LocalPlayer.killTimer = killTimer;
    }

    public override bool CheckIsAvailable()
    {
        if (!ExPlayerControl.LocalPlayer.IsAlive()) return false;
        if (!PlayerControl.LocalPlayer.CanMove) return false;
        return true;
    }

    public override bool CheckHasButton()
    {
        return ExPlayerControl.LocalPlayer.IsAlive() && (MaxUseCount <= 0 || Count > 0);
    }

    private void OnShapeshift(ShapeshiftEventData data)
    {
        // Only react if this player is the one shapeshifting and not reverting
        if (data.shapeshifter != Player || data.shapeshifter == data.target) return;

        _shapeTarget = data.target;
        if (Count > 0)
            Count--;
        if (!Player.AmOwner) return;
        ResetTimer();
        isEffectActive = true;
        EffectTimer = DurationTime;
        actionButton.cooldownTimerText.color = IButtonEffect.color;
    }

    private void OnMeetingStart(MeetingStartEventData data)
    {
        // 会議開始時には強制退出で inVent が既に解除されている場合がある。
        if (_shapeTarget == null && !isEffectActive) return;

        _shapeTarget = null;
        isEffectActive = false;
        EffectTimer = 0;
        PlayerControl.LocalPlayer.RpcShapeshiftModded(ExPlayerControl.LocalPlayer, false);
    }

    private void OnWrapUp(WrapUpEventData data)
    {
        // Ensure player is reverted at the end of the round
        if (isEffectActive)
        {
            isEffectActive = false;
            _shapeTarget = null;
            EffectTimer = 0;
        }
        PlayerControl.LocalPlayer.RpcShapeshiftModded(ExPlayerControl.LocalPlayer, false);
        ResetTimer(); // Reset cooldown for next round
    }


    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(ShapeshiftEvent.Instance, OnShapeshift);
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStart);
        SubscribeWithAbility(WrapUpEvent.Instance, OnWrapUp);
    }

    public override void DetachToLocalPlayer()
    {
        base.DetachToLocalPlayer();

        // Ensure player reverts shape if the ability is detached while active
        if (isEffectActive)
        {
            isEffectActive = false;
            _shapeTarget = null;
            PlayerControl.LocalPlayer.RpcShapeshiftModded(ExPlayerControl.LocalPlayer, false);
        }
    }
}

