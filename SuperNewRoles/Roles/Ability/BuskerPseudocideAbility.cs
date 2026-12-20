using System;
using UnityEngine;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Modules;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Roles.Crewmate;
using SuperNewRoles.Roles.Neutral;
using System.Linq;
using System.Collections;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using AmongUs.GameOptions;
using SuperNewRoles.MapDatabase;

namespace SuperNewRoles.Roles.Ability;

public class BuskerPseudocideAbility : CustomButtonBase, IButtonEffect
{
    public BuskerPseudocideAbility(float coolTime, float duration)
    {
        DefaultTimer = coolTime;
        EffectDuration = duration;
    }
    public override float DefaultTimer { get; }
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>(isEffectActive ? "BuskerRebornButton.png" : "BuskerPseudocideButton.png");
    protected override KeyType keytype => KeyType.Ability1;

    // IButtonEffect implementation
    public bool isEffectActive { get; set; } = false;
    public Action OnEffectEnds => ResolvePseudocide;
    public float EffectDuration { get; set; }
    public float EffectTimer { get; set; } = 0f;

    public bool effectCancellable => true;

    private DeadBody CurrentDeadbody;
    private PseudocideState state;

    // ミラージュの複製は同じ ParentId を持つため、偽装死で生成した実体だけを対象にする。
    internal static int GetPseudocideId(DeadBody body)
    {
        if (body == null) return 0;
        var busker = ExPlayerControl.ById(body.ParentId)?.GetAbility<BuskerPseudocideAbility>();
        return busker != null && busker.CurrentDeadbody == body ? busker.state.Id : 0;
    }

    // 他の端末では復活と利用の到着順が逆転するため、利用者は結果を先取りしない。
    internal static bool RequestBodyUse(DeadBody body, AbilityBase user, Vector2 origin = default)
    {
        int id = GetPseudocideId(body);
        if (id == 0) return false;
        var busker = ExPlayerControl.ById(body.ParentId)?.GetAbility<BuskerPseudocideAbility>();
        busker?.RpcRequestBodyUse(id, user.Player.PlayerId, user.AbilityId, origin, body.transform.position);
        return true;
    }

    [CustomRPC]
    private void RpcRequestBodyUse(int id, byte userId, ulong abilityId, Vector2 origin, Vector2 bodyPosition)
    {
        if (!Player.AmOwner || !state.CanFinish(id)) return;
        var user = ExPlayerControl.ById(userId);
        var body = CurrentDeadbody;
        if (user == null) return;
        var ability = user.GetAbility(abilityId);
        bool valid = MeetingHud.Instance == null && !user.IsDead() && body != null &&
            !body.Reported && body.gameObject.activeInHierarchy && (ability switch
        {
            MatryoshkaAbility matryoshka => matryoshka.CanWear(body),
            FrankensteinAbility monster => monster.CanStartMonster(body),
            EatDeadBodyAbility or PsychometristReadAbility => true,
            _ => false
        });
        if (valid) RpcResolveBodyUse(id, userId, abilityId, origin, bodyPosition);
        else if (ability is MatryoshkaAbility matryoshkaUser)
            RpcRejectWear(id, userId, matryoshkaUser.AbilityId);
    }

    [CustomRPC(AbilityOwnerOnly = true)]
    private void RpcRejectWear(int id, byte userId, ulong abilityId)
    {
        if (!state.CanFinish(id) || CurrentDeadbody == null) return;
        if (ExPlayerControl.ById(userId)?.GetAbility(abilityId) is MatryoshkaAbility matryoshka)
            matryoshka.CancelPendingWear(CurrentDeadbody);
    }

    internal void ApproveOwlStorage(OwlDeadBodyTransportAbility owl, int id)
    {
        if (!Player.AmOwner || !state.CanFinish(id) || CurrentDeadbody == null ||
            CurrentDeadbody != owl.DeadBodyInTransport) return;
        RpcResolveBodyUse(id, owl.Player.PlayerId, owl.AbilityId, default, default);
    }

    [CustomRPC(AbilityOwnerOnly = true)]
    private void RpcResolveBodyUse(int id, byte userId, ulong abilityId, Vector2 origin, Vector2 bodyPosition)
    {
        // 利用者が切断・役職変更済みでも、本人が確定した死亡は全端末で反映する。
        if (!state.TryFinish(id)) return;
        var body = CurrentDeadbody;
        CurrentDeadbody = null;
        FinishDeath();
        if (body == null) return;
        var user = ExPlayerControl.ById(userId);
        if (user == null || user.IsDead() || MeetingHud.Instance != null) return;
        switch (user.GetAbility(abilityId))
        {
            case MatryoshkaAbility matryoshka:
                matryoshka.WearBody(Player, body);
                break;
            case FrankensteinAbility monster:
                monster.StartMonster(body, origin, bodyPosition);
                break;
            case EatDeadBodyAbility vulture:
                vulture.EatConfirmedBody(body);
                break;
            case PsychometristReadAbility reader when user.AmOwner:
                reader.AnalyzeBody(body);
                break;
            case OwlDeadBodyTransportAbility owl:
                owl.StoreBody(body);
                break;
        }
    }

    [CustomRPC(AbilityOwnerOnly = true)]
    private void RpcExpirePseudocide(int id)
    {
        if (id == state.Id) OnPseudocideEnd();
    }

    private void ResolvePseudocide()
    {
        if (!Player.AmOwner || !state.Active) return;
        if (EffectTimer > 0 && CurrentDeadbody != null) OnReborn(state.Id);
        else RpcExpirePseudocide(state.Id);
    }

    private DisibleHauntAbility _disableHauntAbility;
    private HideRoleOnGhostAbility _hideRoleOnGhostAbility;

    public override bool CheckHasButton()
    {
        return Player == ExPlayerControl.LocalPlayer && (isEffectActive || ExPlayerControl.LocalPlayer.IsAlive());
    }

    public override bool CheckIsAvailable()
    {
        return !Player.Data.IsDead && !isEffectActive;
    }

    public bool IsEffectAvailable() =>
        (CurrentDeadbody != null && CurrentDeadbody.enabled && CurrentDeadbody.gameObject.activeInHierarchy && !CurrentDeadbody.Reported) &&
        (MapDatabase.MapDatabase.GetCurrentMapData()?.CheckMapArea(PlayerControl.LocalPlayer.transform.position) ?? false);

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStart);
        _disableHauntAbility = new DisibleHauntAbility(() => isEffectActive);
        _hideRoleOnGhostAbility = new HideRoleOnGhostAbility((player) => isEffectActive);
        Player.AttachAbility(_disableHauntAbility, new AbilityParentAbility(this));
        Player.AttachAbility(_hideRoleOnGhostAbility, new AbilityParentAbility(this));
    }

    public override void OnClick()
    {
        if (isEffectActive)
        {
            // 復活処理
            ResolvePseudocide();
        }
        else
        {
            // 偽装死処理
            StartPseudocide(state.Id + 1);
        }
    }

    private void GenerateDeadbody()
    {
        DeadBody deadBody = GameObject.Instantiate(GameManager.Instance.deadBodyPrefab.First());
        deadBody.enabled = true;
        deadBody.gameObject.SetActive(true);
        deadBody.ParentId = Player.PlayerId;
        foreach (SpriteRenderer b in deadBody.bodyRenderers)
        {
            Player.Player.SetPlayerMaterialColors(b);
        }
        Player.Player.SetPlayerMaterialColors(deadBody.bloodSplatter);
        Vector3 val = Player.Player.transform.position + Player.Player.KillAnimations.FirstOrDefault().BodyOffset;
        val.z = val.y / 1000f;
        deadBody.transform.position = val;
        CurrentDeadbody = deadBody;
    }
    private void CleanDeadbody()
    {
        if (CurrentDeadbody != null)
        {
            // 復活RPCを受けた各端末で、Destroy が反映される前に運搬を解除する。
            foreach (var player in ExPlayerControl.ExPlayerControls)
                player?.GetAbility<OwlDeadBodyTransportAbility>()?.ReleaseIfCarrying(CurrentDeadbody);
            CurrentDeadbody.gameObject.SetActive(false);
            GameObject.Destroy(CurrentDeadbody.gameObject);
        }
        CurrentDeadbody = null;
    }

    [CustomRPC(AbilityOwnerOnly = true)]
    private void StartPseudocide(int id)
    {
        if (!state.TryStart(id)) return;

        // 偽装死エフェクトを開始
        isEffectActive = true;
        EffectTimer = EffectDuration;

        // デバッグログを出力
        Logger.Debug($"{Player.Data?.PlayerName ?? "Unknown"} が偽装死を開始: isEffectActive={isEffectActive}, EffectTimer={EffectTimer}", "BuskerPseudocide");

        // プレイヤーを死亡状態にする（偽装）
        Player.CustomDeath(CustomDeathType.BuskerFakeDeath);
        GenerateDeadbody();
        RoleManager.Instance.SetRole(Player, RoleTypes.CrewmateGhost);
        SetHauntButtonVisible(false);

    }

    [CustomRPC(AbilityOwnerOnly = true)]
    private void OnReborn(int id)
    {
        // キャンセル時は共通ボタン側で先に isEffectActive が false になる。
        if (!state.TryFinish(id)) return;

        // 偽装死エフェクトを終了
        isEffectActive = false;
        EffectTimer = 0f;

        // デバッグログを出力
        Logger.Debug($"{Player.Data?.PlayerName ?? "Unknown"} が偽装死から復活: isEffectActive={isEffectActive}", "BuskerPseudocide");

        // プレイヤーを復活させる
        Player.Player.Revive();
        RoleManager.Instance.SetRole(Player, RoleTypes.Crewmate);
        CleanDeadbody();
        Player.MyPhysics.StartCoroutine(PlayExitVent(Player).WrapToIl2Cpp());

        // 名前色と役職表示をリセット
        NameText.UpdateAllNameInfo();

    }
    private static IEnumerator PlayExitVent(PlayerControl player)
    {
        PlayerAnimations anim = player.MyPhysics.Animations;
        yield return anim.CoPlayExitVentAnimation();
        if (anim.Animator.GetCurrentAnimation() != anim.group.ExitVentAnim)
            yield break;
        anim.PlayIdleAnimation();
    }
    private void OnPseudocideEnd()
    {
        // 共通ボタンが時間切れ時に先に isEffectActive を落とすため、確定済みかは別に判定する。
        if (!state.TryFinish(state.Id)) return;
        FinishDeath();
    }

    private void FinishDeath()
    {
        // 偽装死エフェクトを終了
        isEffectActive = false;
        EffectTimer = 0f;

        // デバッグログを出力
        Logger.Debug($"{Player.Data?.PlayerName ?? "Unknown"} の偽装死が終了し死亡確定", "BuskerPseudocide");

        // 死体が既に他の能力へ渡っていれば CleanDeadbody は何もしない。
        Player.CustomDeath(CustomDeathType.SuicideSecrets);
        CleanDeadbody();
        SetHauntButtonVisible(false);

    }

    private void SetHauntButtonVisible(bool visible)
    {
        if (!Player.AmOwner) return;
        if (FastDestroyableSingleton<HudManager>.Instance == null) return;
        var abilityButton = FastDestroyableSingleton<HudManager>.Instance.AbilityButton;
        if (abilityButton != null)
            abilityButton.gameObject.SetActive(visible);
    }

    public override void OnMeetingEnds()
    {
        EndForMeeting();
        base.OnMeetingEnds();
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();

        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
    }
    private void OnFixedUpdate()
    {
        if (CurrentDeadbody == null && isEffectActive && EffectTimer > 0.1f)
            EffectTimer = 0.00001f;
    }

    private void OnMeetingStart(MeetingStartEventData data)
    {
        EndForMeeting();
    }

    private void EndForMeeting()
    {
        // 会議開始が復活通知を追い越しても、他端末で先に死亡を確定しない。
        if (!state.Active) return;
        if (Player.AmOwner) RpcExpirePseudocide(state.Id);
        else if (Player.Data?.Disconnected == true) OnPseudocideEnd();
    }

    public override string buttonText => isEffectActive ?
        ModTranslation.GetString("BuskerRebornButtonName") :
        ModTranslation.GetString("BuskerPseudocideButtonName");

    public override ShowTextType showTextType => isEffectActive ? ShowTextType.ShowWithCount : ShowTextType.Hidden;

    public override string showText => isEffectActive ?
        string.Format(ModTranslation.GetString("BuskerReallyDeadTimeText"), Mathf.CeilToInt(EffectTimer)) :
        string.Empty;
}

internal struct PseudocideState
{
    public int Id { get; private set; }
    public bool Active { get; private set; }

    public bool TryStart(int id)
    {
        if (Active || id <= Id) return false;
        Id = id;
        Active = true;
        return true;
    }

    public bool CanFinish(int id) => Active && id == Id;

    public bool TryFinish(int id)
    {
        if (!CanFinish(id)) return false;
        Active = false;
        return true;
    }
}
