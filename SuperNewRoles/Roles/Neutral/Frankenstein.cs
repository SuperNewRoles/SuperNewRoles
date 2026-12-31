using System;
using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Roles.Impostor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SuperNewRoles.Roles.Neutral;

internal sealed class Frankenstein : RoleBase<Frankenstein>
{
    public override RoleId Role { get; } = RoleId.Frankenstein;
    public override Sprite RoleIcon => AssetManager.GetAsset<Sprite>("FrankensteinRoleIcon.png");
    private static readonly Color32 roleColor = new(122, 169, 146, byte.MaxValue);
    public override Color32 RoleColor { get; } = roleColor;
    public override List<Func<AbilityBase>> Abilities { get; } = [
        () => new FrankensteinAbility(new FrankensteinData(
            CreateCooldown: FrankensteinCreateCoolTime,
            WinKillCount: FrankensteinWinKillCount,
            MonsterHasImpostorVision: FrankensteinMonsterImpostorLight,
            MonsterCanUseVent: FrankensteinMonsterCanVent
        )),
        () => new DeadBodyArrowsAbility(() => true, arrowColor: roleColor),
    ];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Neutral;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Neutral;
    public override TeamTag TeamTag { get; } = TeamTag.Neutral;
    public override RoleTag[] RoleTags { get; } = [];
    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Neutral;
    public override RoleId[] RelatedRoleIds { get; } = [];

    [CustomOptionFloat("FrankensteinCreateCoolTimeSetting", 2.5f, 60f, 2.5f, 30f)]
    public static float FrankensteinCreateCoolTime;

    [CustomOptionInt("FrankensteinWinKillCountSetting", 1, 10, 1, 3)]
    public static int FrankensteinWinKillCount;

    [CustomOptionBool("FrankensteinMonsterImpostorLightSetting", true, translationName: "HasImpostorVision")]
    public static bool FrankensteinMonsterImpostorLight;

    [CustomOptionBool("FrankensteinMonsterCanVentSetting", true, translationName: "CanUseVent")]
    public static bool FrankensteinMonsterCanVent;
}

public sealed record FrankensteinData(
    float CreateCooldown,
    int WinKillCount,
    bool MonsterHasImpostorVision,
    bool MonsterCanUseVent
);

public sealed class FrankensteinAbility : AbilityBase
{
    private readonly FrankensteinData _data;

    private FrankensteinCreateMonsterButtonAbility _createButton;
    private CustomKillButtonAbility _killButton;
    private CustomVentAbility _ventAbility;
    private ImpostorVisionAbility _impostorVisionAbility;

    private DeadBody _monsterBody;
    private byte _monsterBodyPlayerId = byte.MaxValue;
    private bool _isMonsterKillInProgress;
    private float _killReturnDeadline;
    private Vector2 _playerOriginalPosition;
    private Vector2 _bodyOriginalPosition;

    public int RemainingKillsToWin { get; private set; }
    public bool IsMonster => _monsterBodyPlayerId != byte.MaxValue;

    public FrankensteinAbility(FrankensteinData data)
    {
        _data = data;
        RemainingKillsToWin = Mathf.Max(0, _data.WinKillCount);
    }

    public override void AttachToAlls()
    {
        _createButton = new FrankensteinCreateMonsterButtonAbility(this, _data.CreateCooldown);
        _killButton = new CustomKillButtonAbility(
            canKill: () => IsMonster,
            killCooldown: () => 0f,
            onlyCrewmates: () => false,
            customKillHandler: target =>
            {
                if (!IsMonster) return true;
                if (target == null) return true;

                Vector2 dropPos = Player.Player.GetTruePosition();
                // Synchronize this state before the target death can trigger a counterattack RPC.
                RpcBeginMonsterKill(this);
                try
                {
                    ExPlayerControl.LocalPlayer.RpcCustomDeath(target, CustomDeathType.Kill);
                }
                finally
                {
                    RpcEndMonster(this, dropPos, decrementKill: ShouldDecrementKillOnMonsterEnd(target != null, target != null && target.IsDead()));
                }
                return true;
            }
        );
        _ventAbility = new CustomVentAbility(() => IsMonster && _data.MonsterCanUseVent);
        _impostorVisionAbility = new ImpostorVisionAbility(() => IsMonster && _data.MonsterHasImpostorVision);

        Player.AddAbility(_createButton, new AbilityParentAbility(this));
        Player.AddAbility(_killButton, new AbilityParentAbility(this));
        Player.AddAbility(_ventAbility, new AbilityParentAbility(this));
        Player.AddAbility(_impostorVisionAbility, new AbilityParentAbility(this));

        SubscribeWithAbility(TryKillEvent.Instance, OnTryKill);
        SubscribeWithAbility(KillResultEvent.Instance, OnKillResult);
        SubscribeWithAbility(HudUpdateEvent.Instance, FinishKillReturn);
        SubscribeWithAbility(PreCalledMeetingEvent.Instance, OnPreCalledMeeting);
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStart);
        SubscribeWithAbility(DieEvent.Instance, OnDie);
    }

    public override void DetachToAlls()
    {
        _killReturnDeadline = 0f;
        if (Player.AmOwner && IsMonster)
        {
            RpcEndMonster(this, _bodyOriginalPosition, decrementKill: false);
        }

        base.DetachToAlls();
    }

    private void OnTryKill(TryKillEventData data)
    {
        if (data.RefSuccess && data.RefTarget == Player && ShouldBlockIncomingKill(IsMonster, _isMonsterKillInProgress))
            data.Guard(AbilityId);
    }

    private void OnKillResult(KillResultEventData data)
    {
        if (data.Target != Player || !data.AppliesTo(AbilityId)) return;

        if (data.Killer.AmOwner)
        {
            if (Constants.ShouldPlaySfx())
                SoundManager.Instance.PlaySound(data.Killer.Player.KillSfx, false, 0.8f);
        }

        if (Player.AmOwner)
        {
            Vector2 dropPos = Player.Player.GetTruePosition();
            RpcEndMonster(this, dropPos, decrementKill: false);
        }
    }

    internal static bool ShouldBlockIncomingKill(bool isMonster, bool isMonsterKillInProgress)
    {
        return isMonster && !isMonsterKillInProgress;
    }

    internal static bool ShouldDecrementKillOnMonsterEnd(bool hasTarget, bool targetIsDead)
    {
        return hasTarget && targetIsDead;
    }

    private void OnPreCalledMeeting(CalledMeetingEventData data)
    {
        _killReturnDeadline = 0f;
        // 会議開始時の死体一覧は各クライアントで集計されるため、集計前にその場で復元する。
        if (IsMonster)
            RestoreMonsterBody(_bodyOriginalPosition);
    }

    private void OnMeetingStart(MeetingStartEventData data)
    {
        _killReturnDeadline = 0f;
        if (!Player.AmOwner) return;
        if (!IsMonster) return;

        RpcEndMonster(this, _bodyOriginalPosition, decrementKill: false);
    }

    private void OnDie(DieEventData data)
    {
        if (data.player?.PlayerId != Player.PlayerId) return;
        _killReturnDeadline = 0f;
        if (!Player.AmOwner) return;
        if (!IsMonster) return;

        RpcEndMonster(this, _bodyOriginalPosition, decrementKill: false);
    }

    internal DeadBody FindNearestAvailableDeadBody()
    {
        if (!Player.AmOwner) return null;

        Vector2 pos = PlayerControl.LocalPlayer.GetTruePosition();
        float maxDist = PlayerControl.LocalPlayer.MaxReportDistance;

        DeadBody best = null;
        float bestDist = float.MaxValue;

        foreach (Collider2D collider in Physics2D.OverlapCircleAll(pos, maxDist, Constants.PlayersOnlyMask))
        {
            if (!collider.CompareTag("DeadBody")) continue;
            DeadBody body = collider.GetComponent<DeadBody>();
            if (body == null) continue;
            if (!body.gameObject.activeInHierarchy) continue;
            if (body.Reported) continue;
            if (GameData.Instance?.GetPlayerById(body.ParentId)?.DefaultOutfit == null) continue;
            if (IsDeadBodyInUse(body)) continue;

            Vector2 bodyPos = body.TruePosition;
            float dist = Vector2.Distance(pos, bodyPos);
            if (dist > maxDist) continue;
            if (PhysicsHelpers.AnythingBetween(pos, bodyPos, Constants.ShipAndObjectsMask, false)) continue;

            if (dist < bestDist)
            {
                best = body;
                bestDist = dist;
            }
        }

        return best;
    }

    private static bool IsDeadBodyInUse(DeadBody body)
    {
        if (OrpheusMainAbility.IsManagedCorpseBody(body))
            return true;

        foreach (ExPlayerControl player in ExPlayerControl.ExPlayerControls)
        {
            if (player == null) continue;

            if (player.Role == RoleId.Matryoshka && player.TryGetAbility<MatryoshkaAbility>(out var matryoshka) && matryoshka.currentWearingBody == body)
                return true;

            if (player.Role == RoleId.Owl && player.TryGetAbility<OwlDeadBodyTransportAbility>(out var owl) && owl.DeadBodyInTransport == body)
                return true;

            if (player.Role == RoleId.Frankenstein && player.TryGetAbility<FrankensteinAbility>(out var franken) && franken._monsterBody == body)
                return true;
        }

        return false;
    }

    private static void SetDeadBodyActive(DeadBody body, bool active)
    {
        if (body == null) return;
        body.Reported = !active;
        if (body.myCollider != null)
            body.myCollider.enabled = active;
        if (body.bodyRenderers != null)
        {
            foreach (var renderer in body.bodyRenderers)
            {
                if (renderer != null)
                    renderer.enabled = active;
            }
        }
        body.gameObject.SetActive(active);
    }

    [CustomRPC]
    public static void RpcStartMonster(FrankensteinAbility ability, byte bodyPlayerId, Vector2 playerOriginalPosition, Vector2 bodyOriginalPosition, int pseudocideId)
    {
        if (ability == null || pseudocideId != 0) return;
        if (ability.IsMonster || ability.Player.IsDead() || MeetingHud.Instance != null || ExileController.Instance != null) return;

        // 同じIDの死体が複数ある場合も、送信側で選んだ位置に最も近いものを使う。
        DeadBody body = Object.FindObjectsOfType<DeadBody>()
            .Where(x => x != null && x.ParentId == bodyPlayerId && BuskerPseudocideAbility.GetPseudocideId(x) == 0)
            .OrderBy(x => ((Vector2)x.transform.position - bodyOriginalPosition).sqrMagnitude)
            .FirstOrDefault();
        if (body == null) return;
        if (body.Reported) return;
        if (IsDeadBodyInUse(body)) return;

        ability.StartMonster(body, playerOriginalPosition, bodyOriginalPosition);
    }

    internal bool CanStartMonster(DeadBody body) => !IsMonster && !Player.IsDead() && MeetingHud.Instance == null &&
        ExileController.Instance == null && !IsDeadBodyInUse(body) && GameData.Instance?.GetPlayerById(body.ParentId)?.DefaultOutfit != null;

    internal void StartMonster(DeadBody body, Vector2 playerOriginalPosition, Vector2 bodyOriginalPosition)
    {
        if (IsMonster || Player.IsDead() || MeetingHud.Instance != null || ExileController.Instance != null) return;
        NetworkedPlayerInfo info = GameData.Instance?.GetPlayerById(body.ParentId);
        if (info?.DefaultOutfit == null) return;

        Player.Player.setOutfit(info);
        SetDeadBodyActive(body, active: false);
        _killReturnDeadline = 0f;
        _playerOriginalPosition = playerOriginalPosition;
        _bodyOriginalPosition = bodyOriginalPosition;
        _monsterBody = body;
        _monsterBodyPlayerId = body.ParentId;
        _isMonsterKillInProgress = false;
    }

    [CustomRPC]
    public static void RpcBeginMonsterKill(FrankensteinAbility ability)
    {
        if (ability == null) return;
        if (!ability.IsMonster) return;

        ability._isMonsterKillInProgress = true;
    }

    [CustomRPC]
    public static void RpcEndMonster(FrankensteinAbility ability, Vector2 dropPosition, bool decrementKill)
    {
        if (ability == null) return;
        if (!ability.IsMonster) return;

        ability.RestoreMonsterBody(dropPosition);
        ability.Player.Player.setOutfit(ability.Player.Data);

        if (decrementKill)
            ability.RemainingKillsToWin = Mathf.Max(0, ability.RemainingKillsToWin - 1);

        ability._monsterBody = null;
        ability._monsterBodyPlayerId = byte.MaxValue;
        ability._isMonsterKillInProgress = false;

        // 各端末のキル演出は独立して進む。本人の位置同期が先に届く端末でも
        // 演出終了後にローカルの移動先を補正する。
        if (ability.Player.AmOwner || decrementKill)
        {
            ability.ReturnToOrigin();
            if (decrementKill)
                ability._killReturnDeadline = Time.time + 3f;
        }

        ability._createButton?.ResetTimer();
    }

    private void FinishKillReturn()
    {
        if (_killReturnDeadline == 0f) return;
        if (Time.time >= _killReturnDeadline || Player.Player == null || Player.IsDead() ||
            MeetingHud.Instance != null || IsMonster || Player.Player.inVent || Player.Player.inMovingPlat || Player.Player.onLadder)
        {
            _killReturnDeadline = 0f;
            return;
        }
        if (Player.Player.isKilling || !Player.moveable) return;

        _killReturnDeadline = 0f;
        if (((Vector2)Player.Player.transform.position - _playerOriginalPosition).sqrMagnitude > 0.01f)
            ReturnToOrigin();
    }

    private void ReturnToOrigin()
    {
        if (Player.AmOwner)
            Player.Player.NetTransform.RpcSnapTo(_playerOriginalPosition);
        else
            Player.Player.NetTransform.SnapTo(_playerOriginalPosition);
        Player.Player.MyPhysics.body.velocity = Vector2.zero;
    }

    private void RestoreMonsterBody(Vector2 position)
    {
        DeadBody body = _monsterBody;
        // 使用した死体が破棄された場合、同じプレイヤーの別の死体は動かさない。
        if (body == null) return;

        body.transform.position = new Vector3(position.x, position.y, position.y / 1000f);
        SetDeadBodyActive(body, active: true);
    }
}

public sealed class FrankensteinCreateMonsterButtonAbility : CustomButtonBase
{
    private readonly FrankensteinAbility _ability;
    private readonly float _cooldown;

    private DeadBody _targetBody;

    public override float DefaultTimer => _cooldown;
    public override string buttonText => ModTranslation.GetString("FrankensteinCreateMonsterButtonName");
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("FrankensteinCreateMonsterButton.png");
    protected override KeyType keytype => KeyType.Ability1;

    public FrankensteinCreateMonsterButtonAbility(FrankensteinAbility ability, float cooldown)
    {
        _ability = ability;
        _cooldown = cooldown;
    }

    public override bool CheckIsAvailable()
    {
        if (!PlayerControl.LocalPlayer.CanMove) return false;
        if (MeetingHud.Instance != null || ExileController.Instance != null) return false;
        if (_ability.IsMonster) return false;

        _targetBody = _ability.FindNearestAvailableDeadBody();
        return _targetBody != null;
    }

    public override bool CheckHasButton()
    {
        return base.CheckHasButton() && !_ability.IsMonster;
    }

    public override void OnClick()
    {
        if (_targetBody == null || !_targetBody.gameObject.activeInHierarchy || _targetBody.Reported) return;

        // RpcSnapTo は足元ではなく transform の座標を受け取る。
        Vector2 playerPos = PlayerControl.LocalPlayer.transform.position;
        Vector2 bodyPos = _targetBody.transform.position;

        if (!BuskerPseudocideAbility.RequestBodyUse(_targetBody, _ability, playerPos))
            FrankensteinAbility.RpcStartMonster(_ability, _targetBody.ParentId, playerPos, bodyPos, 0);
    }
}
