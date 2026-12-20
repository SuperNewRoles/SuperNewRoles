using System;
using System.Linq;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles.Ability.CustomButton;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SuperNewRoles.Roles.Ability;

public record OwlData(
    float KillCooldown,
    bool CanUseVent,
    int CanSpecialBlackoutDeadBodyCount,
    float SpecialBlackoutCool,
    float SpecialBlackoutTime,
    bool CanKillOutsideOfBlackout,
    bool CanTransportOutsideOfBlackout
);

public class OwlAbility : AbilityBase
{
    private readonly OwlData _data;
    private Vent _nestVent;
    private bool _hasNestVent;
    private int _deadBodyCount;

    private CustomKillButtonAbility _customKillButtonAbility;
    private CustomVentAbility _customVentAbility;
    private ImpostorVisionAbility _impostorVisionAbility;
    private OwlNestAbility _nestAbility;
    private OwlDeadBodyTransportAbility _deadBodyTransportAbility;
    private OwlSpecialBlackoutAbility _specialBlackoutAbility;

    public OwlAbility(OwlData data)
    {
        _data = data;
        _hasNestVent = false;
        _deadBodyCount = 0;
    }

    public override void AttachToAlls()
    {
        _customKillButtonAbility = new(
            () => _hasNestVent,
            () => _data.KillCooldown,
            () => false,
            isTargetable: target => _data.CanKillOutsideOfBlackout || ModHelpers.IsElectrical()
        );
        _customVentAbility = new(
            () => _data.CanUseVent
        );
        _impostorVisionAbility = new(
            () => ModHelpers.IsElectrical()
        );
        _nestAbility = new(
            vent => { if (!_hasNestVent) RpcSetNestVent(this, vent.Id); }
        );
        _deadBodyTransportAbility = new(
            () => _nestVent,
            () => RpcSetDeadBodyCount(this, _deadBodyCount + 1),
            () => _data.CanTransportOutsideOfBlackout || ModHelpers.IsElectrical()
        );
        _specialBlackoutAbility = new(
            _data.SpecialBlackoutCool,
            _data.SpecialBlackoutTime,
            () => _hasNestVent && _deadBodyCount >= _data.CanSpecialBlackoutDeadBodyCount
        );

        Player.AddAbility(_customKillButtonAbility, new AbilityParentAbility(this));
        Player.AddAbility(_customVentAbility, new AbilityParentAbility(this));
        Player.AddAbility(_impostorVisionAbility, new AbilityParentAbility(this));
        Player.AddAbility(_nestAbility, new AbilityParentAbility(this));
        Player.AddAbility(_deadBodyTransportAbility, new AbilityParentAbility(this));
        Player.AddAbility(_specialBlackoutAbility, new AbilityParentAbility(this));
    }

    [CustomRPC]
    public static void RpcSetNestVent(OwlAbility ability, int value)
    {
        ability._nestVent = Array.Find<Vent>(ShipStatus.Instance.AllVents, x => x.Id == value);
        ability._hasNestVent = true;
    }

    [CustomRPC]
    public static void RpcSetDeadBodyCount(OwlAbility ability, int value) => ability._deadBodyCount = value;
}

public class OwlNestAbility : VentTargetCustomButtonBase, IAbilityCount
{
    public override float DefaultTimer => 0f;
    public override string buttonText => ModTranslation.GetString("OwlNestButtonText");
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("OwlNestBuildingButton.png");
    protected override KeyType keytype => KeyType.Ability1;
    public override Color32 OutlineColor => ExPlayerControl.LocalPlayer.roleBase.RoleColor;
    public override bool IsFirstCooldownTenSeconds => false;

    private Action<Vent> _onNestBuilding;

    public OwlNestAbility(Action<Vent> onNestBuilding)
    {
        _onNestBuilding = onNestBuilding;
        Count = 1;
    }

    public override bool CheckIsAvailable() => ExPlayerControl.LocalPlayer.IsAlive() && TargetIsExist;

    public override bool CheckHasButton() => base.CheckHasButton() && HasCount;

    public override void OnClick()
    {
        if (!TargetIsExist) return;
        _onNestBuilding(Target);
        this.UseAbilityCount();
    }
}

public class OwlDeadBodyTransportAbility : CustomButtonBase, IButtonEffect
{
    public override float DefaultTimer => 0;
    public override string buttonText => DeadBodyInTransport != null && CanHideDeadBody() ? ModTranslation.GetString("OwlHideDeadBodyButton") : ModTranslation.GetString("OwlTransportButton");
    public override Sprite Sprite => DeadBodyInTransport != null && CanHideDeadBody() ? _hideDeadBodySprite : _transportSprite;
    protected override KeyType keytype => KeyType.Ability1;
    public override bool IsFirstCooldownTenSeconds => false;
    bool IButtonEffect.isEffectActive { get; set; }
    Action IButtonEffect.OnEffectEnds => OnEffectEnds;
    float IButtonEffect.EffectDuration => 0;
    float IButtonEffect.EffectTimer { get; set; }
    bool IButtonEffect.IsEffectDurationInfinity => true;
    bool IButtonEffect.effectCancellable => true;

    private readonly Sprite _transportSprite = AssetManager.GetAsset<Sprite>("OwlTransportButton.png");
    private readonly Sprite _hideDeadBodySprite = AssetManager.GetAsset<Sprite>("OwlHideDeadBodyButton.png");

    private readonly Func<Vent> _getNestVent;
    private Vent _nestVent = null;
    private bool _nestBuilt = false;
    private readonly Action _deadBodyCountIncrement;
    private readonly Func<bool> _canUse;

    private DeadBody _candidateTarget;
    private int pendingHideId;
    public DeadBody DeadBodyInTransport { get; private set; }


    public OwlDeadBodyTransportAbility(Func<Vent> nestVent, Action deadBodyCountIncrement, Func<bool> canUse)
    {
        _getNestVent = nestVent;
        _deadBodyCountIncrement = deadBodyCountIncrement;
        _canUse = canUse;
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
    }

    public override bool CheckIsAvailable()
    {
        if (!Player.Player.CanMove) return false;
        if (DeadBodyInTransport == null)
        {
            _candidateTarget = GetDeadBody();
            return _candidateTarget != null && _canUse();
        }
        return ((IButtonEffect)this).isEffectActive;
    }

    public override bool CheckHasButton()
    {
        if (!_nestBuilt)
        {
            _nestVent = _getNestVent();
            if (_nestVent == null) return false;
            _nestBuilt = true;
        }
        return base.CheckHasButton() && _canUse();
    }

    public override void OnClick()
    {
        if (_candidateTarget == null) return;
        RpcDeadBodyInTransport(this, _candidateTarget.ParentId, _candidateTarget.TruePosition,
            BuskerPseudocideAbility.GetPseudocideId(_candidateTarget));
    }

    public override void OnMeetingEnds() => RpcDeadBodyInTransport(this);

    void IButtonEffect.DoEffect(ActionButton actionButton, float effectStartTime) { }

    private void OnEffectEnds()
    {
        DeadBody body = DeadBodyInTransport;
        if (body != null && Player.IsAlive() && _canUse() && CanHideDeadBody())
        {
            int id = BuskerPseudocideAbility.GetPseudocideId(body);
            if (id == 0) RpcHideDeadBody(this, body.ParentId, 0);
            else
            {
                pendingHideId = id;
                RpcRequestHidePseudocide(this, body.ParentId, id);
            }
        }
        else
            RpcDeadBodyInTransport(this);
    }

    internal void ReleaseIfCarrying(DeadBody body)
    {
        if (_candidateTarget == body) _candidateTarget = null;
        if (DeadBodyInTransport == body) ReleaseBody();
    }

    private void ReleaseBody()
    {
        pendingHideId = 0;
        DeadBodyInTransport = null;
        _candidateTarget = null;
        // 復活などによる強制解除では OnEffectEnds を呼ばず、巣への収納を発生させない。
        if (Player.AmOwner) ResetTimer();
    }

    private void OnFixedUpdate()
    {
        if (DeadBodyInTransport == null && (pendingHideId != 0 || ((IButtonEffect)this).isEffectActive))
            ReleaseBody();
        if (DeadBodyInTransport != null)
        {
            if (Player.AmOwner && (!_canUse() || Player.IsDead() || IsHideRequestObsolete()))
            {
                RpcDeadBodyInTransport(this);
                return;
            }
            // 死体を自分の位置に移動
            DeadBodyInTransport.transform.position = Player.transform.position;
        }
    }

    private bool IsHideRequestObsolete()
    {
        if (pendingHideId == 0) return false;
        var target = ExPlayerControl.ById(DeadBodyInTransport.ParentId);
        return target?.Data == null || target.Data.Disconnected ||
            BuskerPseudocideAbility.GetPseudocideId(DeadBodyInTransport) != pendingHideId;
    }

    private DeadBody GetDeadBody()
    {
        Vector3 position = Player.transform.position;
        float minDistance = float.MaxValue;
        DeadBody result = null;
        foreach (DeadBody body in Object.FindObjectsOfType<DeadBody>())
        {
            // 既に誰かが運んでいる死体はスキップ
            if (ExPlayerControl.ExPlayerControls.Any(x =>
                (x.Role == RoleId.Matryoshka && x.GetAbility<MatryoshkaAbility>()?.currentWearingBody == body) ||
                (x.Role == RoleId.Owl && x.GetAbility<OwlDeadBodyTransportAbility>()?.DeadBodyInTransport == body)
            )) continue;

            float distance = Vector2.Distance(position, body.transform.position);
            if (distance <= 2f && distance < minDistance)
            {
                minDistance = distance;
                result = body;
            }
        }
        return result;
    }

    private bool CanHideDeadBody()
    {
        if (!_nestBuilt || _nestVent == null) return false;
        Vector2 center = Player.Player.Collider.bounds.center;
        Vector3 position = _nestVent.transform.position;
        if (Vector2.Distance(center, position) > _nestVent.UsableDistance) return false;
        if (!PhysicsHelpers.AnythingBetween(Player.Player.Collider, center, position, Constants.ShipOnlyMask, false))
            return true;
        return false;
    }

    [CustomRPC]
    public static void RpcDeadBodyInTransport(OwlDeadBodyTransportAbility ability, byte id = byte.MaxValue, Vector2 position = default, int pseudocideId = 0)
    {
        if (ability == null) return;
        if (id == byte.MaxValue)
        {
            ability.ReleaseBody();
            return;
        }
        ability.DeadBodyInTransport = FindBody(id, position, pseudocideId);
    }

    private static DeadBody FindBody(byte id, Vector2 position, int pseudocideId) =>
        Object.FindObjectsOfType<DeadBody>()
            .Where(body => body != null && body.ParentId == id && !DeadBodyVisibility.IsHiddenPosition(body.transform.position) &&
                BuskerPseudocideAbility.GetPseudocideId(body) == pseudocideId)
            .OrderBy(body => Vector2.SqrMagnitude(body.TruePosition - position))
            .FirstOrDefault();

    [CustomRPC]
    private static void RpcRequestHidePseudocide(OwlDeadBodyTransportAbility ability, byte id, int pseudocideId)
    {
        // 復活と収納が競合した場合に、復活RPCと同じ端末で先着順を確定する。
        if (PlayerControl.LocalPlayer == null || PlayerControl.LocalPlayer.PlayerId != id ||
            ability == null || pseudocideId == 0) return;
        if (ability.DeadBodyInTransport == null || ability.DeadBodyInTransport.ParentId != id ||
            BuskerPseudocideAbility.GetPseudocideId(ability.DeadBodyInTransport) != pseudocideId)
        {
            RpcCancelHide(ability, id, pseudocideId);
            return;
        }
        ExPlayerControl.LocalPlayer.GetAbility<BuskerPseudocideAbility>()?.ApproveOwlStorage(ability, pseudocideId);
    }

    [CustomRPC]
    private static void RpcCancelHide(OwlDeadBodyTransportAbility ability, byte id, int pseudocideId)
    {
        var body = ability?.DeadBodyInTransport;
        if (body != null && body.ParentId == id && BuskerPseudocideAbility.GetPseudocideId(body) == pseudocideId)
            ability.ReleaseBody();
    }

    [CustomRPC]
    public static void RpcHideDeadBody(OwlDeadBodyTransportAbility ability, byte id, int pseudocideId)
    {
        // 同じ ParentId の複製を取り直さず、現在掴んでいる死体だけを収納する。
        var body = ability?.DeadBodyInTransport;
        if (pseudocideId != 0 || body == null || body.ParentId != id || BuskerPseudocideAbility.GetPseudocideId(body) != 0) return;
        ability.StoreBody(body);
    }

    internal void StoreBody(DeadBody body)
    {
        if (DeadBodyInTransport == body) ReleaseBody();
        body.transform.position = DeadBodyVisibility.HiddenPosition;
        if (Player.AmOwner) _deadBodyCountIncrement();
    }
}

public class OwlSpecialBlackoutAbility : CustomButtonBase, IButtonEffect
{
    public override float DefaultTimer => _cooldown;
    public override string buttonText => ModTranslation.GetString("OwlSpecialBlackoutButton");
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("OwlSpecialBlackoutButton.png");
    protected override KeyType keytype => KeyType.Ability3;
    bool IButtonEffect.isEffectActive { get; set; }
    Action IButtonEffect.OnEffectEnds => OnEffectEnds;
    float IButtonEffect.EffectDuration => _effectDuration;
    float IButtonEffect.EffectTimer { get; set; }

    private readonly float _cooldown;
    private readonly float _effectDuration;
    private Func<bool> _canUse;
    public bool IsSpecialBlackout;
    private float _contractionTimer;


    public OwlSpecialBlackoutAbility(float cooldown, float effectDuration, Func<bool> canUse)
    {
        _cooldown = cooldown;
        _effectDuration = effectDuration;
        _canUse = canUse;
        IsSpecialBlackout = false;
        _contractionTimer = 1;
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStart);
    }

    public override void AttachToOthers()
    {
        base.AttachToOthers();
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
        SubscribeWithAbility(ShipStatusLightEvent.Instance, OnShipStatusLight);
    }

    public override bool CheckIsAvailable() => true;

    public override bool CheckHasButton() => base.CheckHasButton() && _canUse();

    public override void OnClick() => RpcSpecialBlackout(this, true);

    private void OnEffectEnds() => RpcSpecialBlackout(this, false);

    private void OnMeetingStart(MeetingStartEventData data) => OnEffectEnds();

    private void OnFixedUpdate()
    {
        if (IsSpecialBlackout ? _contractionTimer <= 0 : _contractionTimer >= 1) return;
        _contractionTimer = Mathf.Clamp01(_contractionTimer + (Time.fixedDeltaTime * 2 * (IsSpecialBlackout ? -1 : 1)));
    }

    private void OnShipStatusLight(ShipStatusLightEventData data)
    {
        ShipStatus status = ShipStatus.Instance;
        if (status == null) return;
        if (data.player == null || data.player.IsDead) return;
        if (((ExPlayerControl)data.player).HasImpostorVision()) return;
        if (!IsSpecialBlackout && _contractionTimer >= 1) return;
        data.lightRadius = LightPatch.GetNeutralLightRadius(status, false, _contractionTimer);
    }

    [CustomRPC]
    public static void RpcSpecialBlackout(OwlSpecialBlackoutAbility ability, bool isBlackout)
    {
        ability.IsSpecialBlackout = isBlackout;
        ability._contractionTimer = isBlackout ? 1 : 0;
    }
}
