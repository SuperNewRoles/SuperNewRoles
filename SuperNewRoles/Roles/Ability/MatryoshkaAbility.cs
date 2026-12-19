using System;
using System.Collections.Generic;
using System.Linq;
using Hazel;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Roles.Impostor;
using UnityEngine;

namespace SuperNewRoles.Roles.Ability;

public record MatryoshkaData(bool WearReport, int WearLimit, float WearTime, float AdditionalKillCoolTime, float CoolTime);
public class MatryoshkaAbility : CustomButtonBase, IButtonEffect, IAbilityCount
{
    public DeadBody currentWearingBody { get; private set; }
    // Unity 側で死体が破棄されても、着用解除まで管理参照は残る。
    private bool IsWearing => currentWearingBody is not null;
    private DeadBody targetBody;
    private DeadBody pendingBody;
    public bool IsEffectAvailable() => pendingBody is null;

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>(currentWearingBody != null ? "MatryoshkaTakeOffButton.png" : "MatryoshkaPutOnButton.png");
    public override string buttonText => currentWearingBody != null ? ModTranslation.GetString("MatryoshkaTakeOffButtonName") : ModTranslation.GetString("MatryoshkaPutOnButtonName");
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer => Data.CoolTime;

    public MatryoshkaData Data { get; }

    public bool isEffectActive { get; set; }

    public Action OnEffectEnds => () => RpcSetMatryoshkaDeadBody(this, null, false, Player.transform.position);
    public float EffectDuration => Data.WearTime;
    public virtual bool effectCancellable => true;

    public float EffectTimer { get; set; }

    private int Counter = 0;

    private CustomKillButtonAbility customKillButtonAbility;


    public override ShowTextType showTextType => ShowTextType.ShowWithCount;

    public MatryoshkaAbility(MatryoshkaData data) : base()
    {
        Data = data;
        Count = Data.WearLimit;
    }

    public override bool CheckIsAvailable()
    {
        targetBody = GetClosestDeadBody();
        return targetBody != null && PlayerControl.LocalPlayer.CanMove;
    }
    public override bool CheckHasButton()
    {
        return base.CheckHasButton() && (HasCount || isEffectActive);
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        customKillButtonAbility = new CustomKillButtonAbility(
            canKill: () => true,
            killCooldown: () => GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.KillCooldown) + Data.AdditionalKillCoolTime * Counter,
            onlyCrewmates: () => true
        );

        Player.AttachAbility(customKillButtonAbility, new AbilityParentAbility(this));

        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
        SubscribeWithAbility(DieEvent.Instance, OnDie);
        SubscribeWithAbility(CalledMeetingEvent.Instance, OnCalledMeeting);
        SubscribeWithAbility(MeetingStartEvent.Instance, _ => UnlockMatryoshka(this, Vector3.zero));
    }

    public override void DetachToAlls()
    {
        UnlockMatryoshka(this, Player.transform.position);
        base.DetachToAlls();
    }

    private void OnFixedUpdate()
    {
        if (pendingBody is not null && (BuskerPseudocideAbility.GetPseudocideId(pendingBody) == 0 ||
            !pendingBody.gameObject.activeInHierarchy || pendingBody.Reported || !isEffectActive ||
            MeetingHud.Instance != null || Player.IsDead() || ExPlayerControl.ById(pendingBody.ParentId)?.Data?.Disconnected != false))
        {
            pendingBody = null;
            ResetTimer();
        }
        if (pendingBody is not null) EffectTimer = EffectDuration;
        if (currentWearingBody != null)
            // 死体を自分の位置に移動
            currentWearingBody.transform.position = Player.transform.position;
    }

    internal void CancelPendingWear(DeadBody body)
    {
        if (pendingBody != body || !Player.AmOwner) return;
        pendingBody = null;
        ResetTimer();
    }

    private void OnDie(DieEventData data)
    {
        if (!Player.AmOwner || data.player?.PlayerId != Player.PlayerId) return;
        if (IsWearing)
            RpcSetMatryoshkaDeadBody(this, null, false, Player.transform.position);
    }

    private void OnCalledMeeting(CalledMeetingEventData data)
    {
        if (Player.AmOwner && IsWearing)
            RpcSetMatryoshkaDeadBody(this, null, false, Vector3.zero);
    }
    public override void OnClick()
    {
        if (targetBody == null) return;

        PlayerControl localPlayer = PlayerControl.LocalPlayer;
        bool isWearing = currentWearingBody != null;

        if (isWearing)
        {
            // 着用している死体を脱ぐ
            RpcSetMatryoshkaDeadBody(this, null, false, localPlayer.transform.position);
        }
        else
        {
            // 新しい死体を着る
            DeadBody selectedBody = targetBody;
            if (selectedBody == null || IsDeadBodyInUse(selectedBody)) return;

            ExPlayerControl target = ExPlayerControl.ById(selectedBody.ParentId);
            if (target == null) return;

            if (BuskerPseudocideAbility.GetPseudocideId(selectedBody) != 0)
            {
                pendingBody = selectedBody;
                BuskerPseudocideAbility.RequestBodyUse(selectedBody, this);
                return;
            }
            RpcSetMatryoshkaDeadBody(this, target, true, selectedBody.transform.position);
        }
    }

    private DeadBody GetClosestDeadBody()
    {
        var localPlayer = PlayerControl.LocalPlayer;
        float closestDistance = float.MaxValue;
        DeadBody result = null;

        // 既に着用中の場合は、その死体を返す
        if (currentWearingBody != null)
        {
            return currentWearingBody;
        }

        // 死体を探す
        DeadBody[] deadBodies = UnityEngine.Object.FindObjectsOfType<DeadBody>();
        foreach (DeadBody body in deadBodies)
        {
            // 既に誰かが着用している死体はスキップ
            if (IsDeadBodyInUse(body)) continue;

            float distance = Vector2.Distance(localPlayer.transform.position, body.transform.position);
            if (distance <= 2f && distance < closestDistance)
            {
                closestDistance = distance;
                result = body;
            }
        }

        return result;
    }

    private static bool IsDeadBodyInUse(DeadBody body)
    {
        return ExPlayerControl.ExPlayerControls.Any(x =>
            (x.Role == RoleId.Matryoshka && x.GetAbility<MatryoshkaAbility>()?.currentWearingBody == body) ||
            (x.Role == RoleId.Owl && x.GetAbility<OwlDeadBodyTransportAbility>()?.DeadBodyInTransport == body));
    }

    private static void UnlockMatryoshka(MatryoshkaAbility source, Vector3 position)
    {
        if (!source.IsWearing) return;
        DeadBody deadBody = source.currentWearingBody;
        source.currentWearingBody = null;
        source.Player.Player.setOutfit(source.Player.Data);

        if (deadBody != null)
        {
            // 報告可能に戻す
            deadBody.Reported = false;

            // レンダラーを表示する
            foreach (SpriteRenderer renderer in deadBody.bodyRenderers)
            {
                renderer.enabled = true;
            }

            deadBody.myCollider.enabled = true;
            deadBody.transform.position = position;
        }
    }

    [CustomRPC]
    public static void RpcSetMatryoshkaDeadBody(MatryoshkaAbility source, ExPlayerControl target, bool isWearing, Vector3 position, int pseudocideId = 0)
    {
        if (source == null) return;

        if (!isWearing)
        {
            UnlockMatryoshka(source, position);
        }
        else
        {
            // 新しい死体を着用
            if (target == null || pseudocideId != 0) return;

            DeadBody targetBody = UnityEngine.Object.FindObjectsOfType<DeadBody>()
                .Where(body => body.ParentId == target.PlayerId && BuskerPseudocideAbility.GetPseudocideId(body) == pseudocideId && !IsDeadBodyInUse(body))
                .OrderBy(body => Vector2.Distance(position, body.transform.position))
                .FirstOrDefault();

            if (targetBody == null) return;

            source.WearBody(target, targetBody);
        }
    }

    internal bool CanWear(DeadBody body) => !IsWearing && HasCount && !IsDeadBodyInUse(body);

    internal void WearBody(ExPlayerControl target, DeadBody body)
    {
        if (IsWearing) return;
        if (pendingBody is not null) EffectTimer = EffectDuration;
        pendingBody = null;
        Player.Player.setOutfit(target.Data);
        body.Reported = !Data.WearReport;
        foreach (SpriteRenderer renderer in body.bodyRenderers)
            renderer.enabled = false;
        body.myCollider.enabled = Data.WearReport;
        currentWearingBody = body;
        if (Player.AmOwner)
        {
            Counter++;
            this.UseAbilityCount();
        }
    }

    public override void OnMeetingEnds()
    {
        base.OnMeetingEnds();

        // 会議終了時に自動的に死体を脱ぐ
        if (IsWearing)
        {
            RpcSetMatryoshkaDeadBody(this, null, false, Vector3.zero);
        }
    }
}
