using System;
using System.Collections.Generic;
using SuperNewRoles.Ability;
using SuperNewRoles.CustomObject;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.HelpMenus;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using UnityEngine;
using MapData = SuperNewRoles.MapDatabase.MapDatabase;

namespace SuperNewRoles.Roles.Ability;

public record TitanData(
    float CoolTime,
    float StompRange,
    float StompDelay,
    bool RevealFootColor,
    bool FriendlyFire,
    bool CanUseNormalKill,
    bool IgnoreWiseManGuard
);

public class TitanAbility : CustomButtonBase
{
    private const int VanillaBlackColorId = 6;
    private const float MaxHalfPing = 0.25f;

    private readonly TitanData _data;
    private readonly OpacityFadeController _opacityFader = new();
    private readonly TitanOverviewCamera _overview = new();
    private readonly HashSet<byte> _hitPlayers = new();
    private int _aimStartFrame;
    private TitanFoot _foot;

    /// <summary>
    /// このプレイヤー自身が巨大化で姿を消しているか。
    /// 役職ではなくこの状態で判定することで、同じ役職の別プレイヤーは通常どおり踏み潰せる。
    /// </summary>
    public bool IsVanished { get; private set; }
    internal bool IgnoreWiseManGuard => _data.IgnoreWiseManGuard;
    internal int FootColorId => _data.RevealFootColor ? Player.Data.DefaultOutfit.ColorId : VanillaBlackColorId;
    private bool IsBusy => IsVanished || _foot != null;

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("TitanButton.png");
    public override string buttonText => ModTranslation.GetString("TitanButtonText");
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer => _data.CoolTime;
    public override bool IsFirstCooldownTenSeconds => DefaultTimer > 0f;
    protected override bool ResetTimerOnClick => false;

    private static float HalfPing => AmongUsClient.Instance == null ? 0f :
        Mathf.Clamp(AmongUsClient.Instance.Ping * 0.0005f, 0f, MaxHalfPing);

    public TitanAbility(TitanData data)
    {
        _data = data;
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(HawkEvent.Instance, _overview.ApplyZoom);
        SubscribeWithAbility(MovementCheckEvent.Instance, data =>
        {
            if (IsVanished) data.Block();
        });
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(HudUpdateEvent.Instance, OnHudUpdate);
        SubscribeWithAbility(FixedUpdateEvent.Instance, OnFixedUpdate);
        SubscribeWithAbility(TryKillEvent.Instance, OnTryKill);
        SubscribeWithAbility(PreCalledMeetingEvent.Instance, _ => Finish());
        SubscribeWithAbility(MeetingStartEvent.Instance, _ => Finish());
        SubscribeWithAbility(DieEvent.Instance, data =>
        {
            if (data.player == Player) Finish();
        });
        SubscribeWithAbility(DisconnectEvent.Instance, data =>
        {
            if (data.disconnectedPlayer != null && data.disconnectedPlayer.PlayerId == Player.PlayerId) Finish();
        });
        Player.AttachAbility(new KillableAbility(() => _data.CanUseNormalKill && !IsVanished), new AbilityParentAbility(this));
    }

    public override void DetachToAlls()
    {
        base.DetachToAlls();
        // 復帰のフェード中に役職を失っても、半透明のまま残さない。
        if (_foot != null && !IsVanished && Player?.Player != null)
            ModHelpers.SetOpacity(Player.Player, 1f);
        Finish();
        _opacityFader.StopAll();
    }

    public override bool CheckIsAvailable()
        => !IsBusy && PlayerControl.LocalPlayer.CanMove;

    public override void OnClick()
        => RpcVanish();

    private void OnHudUpdate()
    {
        if (_foot != null)
        {
            var frame = _foot.Update();
            if (frame.Finished)
            {
                Finish();
                return;
            }
            if (frame.ShouldReturn)
            {
                if (IsVanished)
                {
                    IsVanished = false;
                    // 他の端末での復帰と無敵解除は従来の時刻。本人の表示はカメラに合わせる。
                    if (!Player.AmOwner)
                    {
                        _overview.ShowPlayers();
                        _opacityFader.Apply(Player, 1f);
                    }
                }
                if (Player.AmOwner) _overview.Return(Player, frame);
            }
            // カメラが戻った後も、足が消えるまでは新しく入った人を踏み潰す。
            if (frame.CanCrush && Player.AmOwner) CrushNewVictims();
            return;
        }
        // ボタンを押したクリックそのものを、踏み潰す場所の指定として扱わない。
        if (!IsVanished || !Player.AmOwner || Time.frameCount <= _aimStartFrame) return;
        if (!Input.GetMouseButtonDown(0)) return;

        var pointer = Input.mousePosition;
        if (IsPointingAtUi(pointer)) return;
        RpcStomp(Camera.main.ScreenToWorldPoint(pointer), HalfPing);
    }

    private void OnFixedUpdate()
    {
        if (!IsVanished) return;

        if (!Player.AmOwner) _overview.SetVanishedPlayerHidden(Player, VanishedOpacity == 0f);
        _opacityFader.Apply(Player, VanishedOpacity, forceSnap: true);
    }

    private void OnTryKill(TryKillEventData data)
    {
        // 踏み潰し中の無敵判定は送信側で確定する。受信時に再判定すると復帰の前後で生死がずれる。
        if (data.DeathType == CustomDeathType.TitanStomp || data.RefTarget != Player || !IsVanished) return;
        data.Guard(AbilityId);
    }

    [CustomRPC]
    public void RpcVanish()
    {
        if (MeetingHud.Instance != null || Player.IsDead() || IsVanished) return;

        // CTが0のとき、通信遅延で次の発動が前の足の消滅より先に届くことがある。
        if (_foot != null) Finish();
        IsVanished = true;
        _aimStartFrame = Time.frameCount;
        _opacityFader.Apply(Player, VanishedOpacity);
        if (!Player.AmOwner)
        {
            _overview.SetVanishedPlayerHidden(Player, VanishedOpacity == 0f);
            return;
        }

        Player.MyPhysics.body.velocity = Vector2.zero;
        _overview.Enter(Player);
    }

    [CustomRPC]
    public void RpcStomp(Vector2 position, float senderHalfPing)
    {
        if (!IsVanished || _foot != null || MeetingHud.Instance != null) return;

        float latency = Player.AmOwner ? 0f : senderHalfPing + HalfPing;
        float delay = TitanStompFrame.LandingDelay(_data.StompDelay, latency);
        _hitPlayers.Clear();
        _foot = new TitanFoot(position, _data.StompRange, delay, FootColorId);
    }

    private void CrushNewVictims()
    {
        List<ExPlayerControl> victims = null;
        float rangeSquared = _data.StompRange * _data.StompRange;
        foreach (var player in ExPlayerControl.ExPlayerControls)
        {
            if (player?.Player == null || player.PlayerId == Player.PlayerId || _hitPlayers.Contains(player.PlayerId)) continue;
            if (player.IsDead() || (_foot.Position - player.GetTruePosition()).sqrMagnitude > rangeSquared) continue;
            if (!_data.FriendlyFire && player.IsImpostor()) continue;
            if (player.TryGetAbility<TitanAbility>(out var titan) && titan.IsVanished) continue;
            // ガードで生き残っても、同じ足で防御を何度も消費しない。
            _hitPlayers.Add(player.PlayerId);
            (victims ??= new()).Add(player);
        }
        // 反射で足が消えても同じフレームに踏んだ対象は処理する。防御の判定は送信側で一度だけ行う。
        if (victims == null) return;
        foreach (var victim in victims)
            Player.RpcCustomDeath(victim, CustomDeathType.TitanStomp);
    }

    private void Finish()
    {
        if (!IsBusy) return;
        _foot?.Destroy();
        _foot = null;
        if (IsVanished || Player.AmOwner)
        {
            IsVanished = false;
            _opacityFader.StopAll();
            if (Player?.Player != null) ModHelpers.SetOpacity(Player.Player, 1f);
        }
        if (Player.AmOwner)
        {
            _overview.RestoreView(Player);
            ResetTimer();
        }
        else _overview.ShowPlayers();
    }

    // 生存者からは本人も含めて完全に見えない。幽霊には居場所が分かるよう薄く見せる。
    private static float VanishedOpacity => ExPlayerControl.LocalPlayer.IsDead() ? 0.4f : 0f;

    private static bool IsPointingAtUi(Vector3 pointer)
    {
        var hud = FastDestroyableSingleton<HudManager>.Instance;
        if (hud.Chat.IsOpenOrOpening || hud.GameMenu.IsOpen || hud.KillOverlay.IsOpen) return true;
        if (Minigame.Instance != null || HelpMenuObjectManager.IsHelpMenuActive) return true;
        if (MapBehaviour.Instance != null && MapBehaviour.Instance.IsOpen) return true;

        Vector2 position = hud.UICamera.ScreenToWorldPoint(pointer);
        foreach (var collider in Physics2D.OverlapPointAll(position, 1 << LayerExpansion.GetUILayer()))
        {
            if (collider.GetComponentInParent<PassiveUiElement>() != null) return true;
            if (collider.GetComponentInParent<VirtualJoystick>() != null) return true;
        }
        return false;
    }
}

/// <summary>
/// 巨大化中の本人にだけ適用する、マップ全体を見渡すカメラ。他のプレイヤーは映さない。
/// </summary>
internal sealed class TitanOverviewCamera
{
    private const float FallbackZoomSize = 15f;
    private const float BoundsMargin = 1f;

    private readonly List<Renderer> _hiddenRenderers = new();
    private TitanCameraAnchor _anchor;
    private Vector2? _returnFrom;
    private GameObject _roomLabel;
    private MeshRenderer _shadowQuad;
    private MaterialPropertyBlock _shadowFade;
    private MaterialPropertyBlock _originalShadow;
    private int _hiddenLayers;
    private int _zoomSize;

    public void Enter(ExPlayerControl player)
    {
        Bounds bounds = GetMapBounds(player.transform.position);
        _zoomSize = TitanOverviewZoom.GetSize(bounds.size.x, bounds.size.y, (float)Screen.width / Screen.height);
        _anchor = TitanCameraAnchor.Create(bounds.center);

        var hud = FastDestroyableSingleton<HudManager>.Instance;
        hud.PlayerCam.Target = _anchor;
        if (hud.ShadowQuad.gameObject.activeSelf)
        {
            _shadowQuad = hud.ShadowQuad;
            _shadowQuad.gameObject.SetActive(false);
        }

        HidePlayers();
        // 日本語はTMPの子メッシュにも描画される。カメラが戻るまでラベル全体を隠す。
        var label = hud.roomTracker?.text?.gameObject;
        if (label != null && label.activeSelf)
        {
            _roomLabel = label;
            label.SetActive(false);
        }
    }

    public void Return(ExPlayerControl player, TitanStompFrame frame)
    {
        if (!frame.CameraReturned)
        {
            var camera = FastDestroyableSingleton<HudManager>.Instance.PlayerCam;
            _returnFrom ??= camera.centerPosition;
            // 追従の内部位置も更新しないと、対象を本人に切り替えた次のフレームに引き戻される。
            camera.centerPosition = Vector2.Lerp(_returnFrom.Value, player.transform.position, frame.CameraProgress);
            _anchor.transform.position = camera.centerPosition;
            camera.SnapToTarget();
            return;
        }

        RestoreCamera(player);
        float opacity = frame.ViewOpacity;
        ModHelpers.SetOpacity(player.Player, opacity);
        if (_shadowQuad == null) return;

        // 共有マテリアルの色は変更せず、視界の影だけを薄い状態から戻す。
        if (_shadowFade == null)
        {
            _shadowFade = new MaterialPropertyBlock();
            if (_shadowQuad.HasPropertyBlock())
            {
                _originalShadow = new MaterialPropertyBlock();
                _shadowQuad.GetPropertyBlock(_originalShadow);
                _shadowQuad.GetPropertyBlock(_shadowFade);
            }
        }
        var color = _shadowQuad.sharedMaterial.color;
        color.a *= opacity;
        _shadowFade.SetColor("_Color", color);
        _shadowQuad.SetPropertyBlock(_shadowFade);
        if (!_shadowQuad.gameObject.activeSelf) _shadowQuad.gameObject.SetActive(true);
    }

    public void RestoreView(ExPlayerControl player)
    {
        RestoreCamera(player);
        if (_shadowQuad != null)
        {
            if (_shadowFade != null) _shadowQuad.SetPropertyBlock(_originalShadow);
            if (player.IsAlive()) _shadowQuad.gameObject.SetActive(true);
        }
        _shadowQuad = null;
        _shadowFade = _originalShadow = null;
    }

    private void RestoreCamera(ExPlayerControl player)
    {
        if (_anchor == null) return;

        var camera = FastDestroyableSingleton<HudManager>.Instance.PlayerCam;
        camera.centerPosition = player.transform.position;
        camera.SetTarget(player.Player);
        GameObject.Destroy(_anchor.gameObject);
        _anchor = null;
        _returnFrom = null;
        // 反射や会議で中断された場合も、位置と倍率を確定してから表示を許可する。
        Patches.HawkZoom.SnapToManualTarget();
        ShowPlayers();
        if (_roomLabel != null) _roomLabel.SetActive(true);
        _roomLabel = null;
    }

    public void ApplyZoom(HawkEventData data)
    {
        if (_anchor == null || _returnFrom.HasValue) return;
        data.RefCancelZoom = true;
        data.RefAcceleration = true;
        data.RefZoomSize = _zoomSize;
        data.RefMaxZoomSize = Mathf.Max(data.RefMaxZoomSize, _zoomSize);
    }

    // 透明化など他の能力が管理する表示状態には触れず、このカメラに映さないだけにする。
    private void HidePlayers()
    {
        var camera = Camera.main;
        _hiddenLayers = camera.cullingMask & Constants.PlayersOnlyMask;
        camera.cullingMask &= ~_hiddenLayers;

        // カスタムハット・バイザーはプレイヤー用レイヤーに無く、カメラから外すだけでは残ってしまう。
        foreach (var player in ExPlayerControl.ExPlayerControls)
        {
            if (player?.Player == null) continue;
            HideRenderers(player);
        }
    }

    // 生存者の画面ではコスメのアニメーションがアルファ値を上書きしても表示させない。
    public void SetVanishedPlayerHidden(ExPlayerControl player, bool hidden)
    {
        if (hidden == (_hiddenRenderers.Count > 0)) return;
        if (hidden) HideRenderers(player);
        else ShowPlayers();
    }

    private void HideRenderers(ExPlayerControl player)
    {
        foreach (var renderer in player.Player.GetComponentsInChildren<Renderer>(true))
        {
            if ((_hiddenLayers & (1 << renderer.gameObject.layer)) != 0 || renderer.forceRenderingOff) continue;
            renderer.forceRenderingOff = true;
            _hiddenRenderers.Add(renderer);
        }
    }

    public void ShowPlayers()
    {
        if (_hiddenLayers != 0) Camera.main.cullingMask |= _hiddenLayers;
        _hiddenLayers = 0;
        foreach (var renderer in _hiddenRenderers)
        {
            if (renderer != null)
                renderer.forceRenderingOff = false;
        }
        _hiddenRenderers.Clear();
    }

    private static Bounds GetMapBounds(Vector2 fallbackCenter)
    {
        Bounds? bounds = null;
        if (MapData.TryGetSpawnScanBoundsForCurrentMap(out var min, out var max))
            bounds = new Bounds((min + max) / 2f, max - min);

        // 参照点だけでは部屋の端が切れることがあるので、部屋の領域も含める。
        foreach (var room in ShipStatus.Instance.AllRooms)
        {
            if (room?.roomArea == null) continue;
            var area = room.roomArea.bounds;
            if (bounds is { } current)
            {
                current.Encapsulate(area);
                bounds = current;
            }
            else
            {
                bounds = area;
            }
        }

        if (bounds is not { } result)
            return new Bounds(fallbackCenter, Vector3.one * (FallbackZoomSize * 2f));
        result.Expand(BoundsMargin * 2f);
        return result;
    }
}

internal static class TitanOverviewZoom
{
    /// <summary>
    /// 指定した広さ全体が画面に収まるorthographicSize(画面の縦半分の長さ)を返す。
    /// </summary>
    internal static int GetSize(float width, float height, float aspect)
        => (int)Math.Ceiling(Math.Max(height, width / aspect) / 2f);
}
