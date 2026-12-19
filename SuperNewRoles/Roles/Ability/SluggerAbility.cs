using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.Ability;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using UnityEngine;
using SuperNewRoles.CustomObject;

namespace SuperNewRoles.Roles.Ability;

public class SluggerAbility : CustomButtonBase, IButtonEffect
{
    private readonly bool isMultiKill;
    private readonly bool isSyncKillCoolTime;
    private readonly bool canKillWhileCharging;
    private KillableAbility _killableAbility;
    public bool isEffectActive { get; set; }
    public float EffectTimer { get; set; }
    public float EffectDuration { get; }
    public Action OnEffectEnds => OnChargeComplete;
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("SluggerButton.png");
    public override string buttonText => ModTranslation.GetString("SluggerButtonName");
    protected override KeyType keytype => KeyType.Ability1;
    public override float DefaultTimer { get; } // クールタイムはオプションで調整可
    private CustomPlayerAnimationSimple _chargeAnimation;
    private AudioSource _chargeAudio;
    private const float AudioMaxDistance = 5f;
    private const float AudioMinDistance = 1f;

    // 全10コマのうち振り始めの4コマをチャージ時間に含める。
    private const int AttackFrameRate = 25;
    private const float SwingLead = 4f / AttackFrameRate;
    private float swingAt;
    private bool swingPending;
    private CustomPlayerAnimationSimple swingAnimation;
    private readonly Dictionary<byte, (Vector2 position, Vector2 step, Vector2 previous)> movement = new();

    private static float HalfPing => AmongUsClient.Instance == null ? 0f :
        Mathf.Clamp(AmongUsClient.Instance.Ping * 0.0005f, 0f, SluggerPrediction.MaxTime);

    public SluggerAbility(float coolTime, float chargeTime, bool isMultiKill, bool isSyncKillCoolTime, bool canKillWhileCharging)
    {
        DefaultTimer = coolTime;
        EffectDuration = chargeTime;
        this.isMultiKill = isMultiKill;
        this.isSyncKillCoolTime = isSyncKillCoolTime;
        this.canKillWhileCharging = canKillWhileCharging;
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        SubscribeWithAbility(MurderEvent.Instance, OnMurder);
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStart);
        SubscribeWithAbility(DieEvent.Instance, OnDie);
        SubscribeWithAbility(FixedUpdateEvent.Instance, UpdateSwing);
        if (!canKillWhileCharging)
        {
            _killableAbility = new KillableAbility(() => !isEffectActive);
            Player.AttachAbility(_killableAbility, new AbilityParentAbility(this));
        }
    }

    public override void DetachToAlls()
    {
        base.DetachToAlls();
        CleanupChargeEffects(cancelEffect: true);
    }
    public override void OnClick()
    {
        movement.Clear();
        RpcSluggerChargeStart(EffectDuration, HalfPing);
    }

    private void OnMeetingStart(MeetingStartEventData _)
    {
        CleanupChargeEffects(cancelEffect: true);
    }

    private void OnDie(DieEventData data)
    {
        if (data.player?.PlayerId != Player?.PlayerId) return;
        CleanupChargeEffects(cancelEffect: true);
    }

    private void OnMurder(MurderEventData data)
    {
        if (!isSyncKillCoolTime) return;
        if (data.killer != Player || !Player.AmOwner) return;
        if (isEffectActive)
        {
            CancelCharge();
        }
        ResetTimer();
    }

    private void CancelCharge()
    {
        RpcSluggerChargeStop();
        if (actionButton != null)
            actionButton.cooldownTimerText.color = Palette.EnabledColor;
    }

    private void CleanupChargeEffects(bool cancelEffect)
    {
        if (cancelEffect)
        {
            if (swingAnimation != null)
                GameObject.Destroy(swingAnimation.gameObject);
            swingAnimation = null;
            isEffectActive = false;
            EffectTimer = 0f;
        }

        swingPending = false;
        if (_chargeAnimation != null)
        {
            GameObject.Destroy(_chargeAnimation.gameObject);
            _chargeAnimation = null;
        }

        if (_chargeAudio != null)
        {
            _chargeAudio.Stop();
            _chargeAudio = null;
        }
    }

    private void PlayChargeAnimation(PlayerControl player)
    {
        // チャージアニメーション（4フレーム、ループ）
        var sprites = CustomPlayerAnimationSimple.GetSprites("tame_{0}.png", 1, 4, zeroPadding: 3);
        var option = new CustomPlayerAnimationSimpleOption(
            Sprites: sprites,
            PlayerFlipX: true,
            IsLoop: true,
            frameRate: 12,
            Adaptive: false,
            DestroyOnMeeting: true,
            localPosition: new(-0.5f, -0.2f, -1),
            localScale: Vector3.one * 0.8f
        );
        _chargeAnimation = CustomPlayerAnimationSimple.Spawn(player, option);
        var chargeClip = AssetManager.GetAsset<AudioClip>("Slugger_Charge.mp3");
        if (chargeClip != null && _chargeAnimation != null)
        {
            var attenuatedAudio = AttenuatedAudioSourceUtility.SetupSimple(_chargeAnimation.gameObject, chargeClip, loop: true, maxDistance: AudioMaxDistance, minDistance: AudioMinDistance);
            _chargeAudio = attenuatedAudio.GetComponent<AudioSource>();
            _chargeAudio.Play();
        }
    }

    private void PlayAttackAnimation(PlayerControl player)
    {
        // 攻撃アニメーション（10フレーム、1回再生）
        var sprites = CustomPlayerAnimationSimple.GetSprites("harisen_{0}.png", 1, 10, zeroPadding: 3);
        var option = new CustomPlayerAnimationSimpleOption(
            Sprites: sprites,
            PlayerFlipX: true,
            IsLoop: false,
            frameRate: AttackFrameRate,
            Adaptive: false,
            DestroyOnMeeting: true,
            localScale: Vector3.one * 0.6f,
            UpdatePlayerFlipX: false
        );
        swingAnimation = CustomPlayerAnimationSimple.Spawn(player, option);
    }

    private void UpdateSwing()
    {
        if (Player.AmOwner && isEffectActive && EffectTimer <= SwingLead + SluggerPrediction.MaxTime)
        {
            // リモートの物理速度は補間中に実際の移動量と異なるため、直近2区間の移動を使う。
            foreach (var p in ExPlayerControl.ExPlayerControls)
            {
                if (p?.Player == null || p.AmOwner || p.IsDead()) continue;
                var position = p.Player.GetTruePosition();
                var delta = movement.TryGetValue(p.PlayerId, out var last) ? position - last.position : Vector2.zero;
                movement[p.PlayerId] = (position, delta, last.step);
            }
        }
        if (!swingPending || MeetingHud.Instance != null || Player.IsDead()) return;
        if (Player.AmOwner ? !isEffectActive || EffectTimer > SwingLead : Time.time < swingAt) return;
        StartSwing();
    }

    private void StartSwing()
    {
        if (!swingPending) return;
        CleanupChargeEffects(cancelEffect: false);
        PlayAttackAnimation(Player.Player);
    }

    private Vector2 PredictOffset(PlayerControl target)
    {
        if (target.inVent || !movement.TryGetValue(target.PlayerId, out var sample)) return Vector2.zero;
        var current = target.GetTruePosition();
        var extra = current - sample.position;
        var scale = SluggerPrediction.Scale(sample.previous.x, sample.previous.y, sample.step.x, sample.step.y,
            extra.x, extra.y, Time.fixedDeltaTime, HalfPing);
        var offset = sample.step * scale;
        if (offset.sqrMagnitude == 0f || PhysicsHelpers.AnyNonTriggersBetween(
                current, offset.normalized, offset.magnitude, Constants.ShipAndObjectsMask))
            return Vector2.zero;
        return offset;
    }

    private void OnChargeComplete()
    {
        var localPlayer = ExPlayerControl.LocalPlayer;
        if (localPlayer != Player || Player.IsDead() || MeetingHud.Instance != null)
        {
            CleanupChargeEffects(cancelEffect: true);
            return;
        }
        // 低フレームレートで予備動作を飛び越えた場合も一度だけ再生する。
        RpcSluggerAttackAnimation();
        // 範囲内のターゲットを取得
        List<ExPlayerControl> targets = new();
        float killRadius = 1.5f;
        if (isMultiKill)
        {
            foreach (var player in ExPlayerControl.ExPlayerControls)
            {
                if (player?.Player == null || player.PlayerId == localPlayer.PlayerId || player.IsDead()) continue;
                var position = (Vector2)player.Player.transform.position + PredictOffset(player.Player);
                if (Vector2.Distance(localPlayer.Player.transform.position, position) > killRadius) continue;
                targets.Add(player);
            }
        }
        else
        {
            var target = TargetCustomButtonBase.SetTarget(onlyCrewmates: false, targetPlayersInVents: false, positionOffset: PredictOffset);
            if (target != null)
            {
                ExPlayerControl exTarget = target;
                if (exTarget != null && !exTarget.IsDead())
                    targets.Add(exTarget);
            }
        }
        // キル処理
        RpcSluggerKill(targets);

        // キルクール同期は「ハリセンを振り終わった瞬間」に合わせる
        if (isSyncKillCoolTime && localPlayer.AmOwner)
        {
            // チャージ中キル不可の場合、この時点では通常キルボタンがまだ非表示のため、
            // 表示状態を確認する ResetKillCooldown ではなく通常キルタイマーを直接更新する。
            var options = GameOptionsManager.Instance.CurrentGameOptions;
            var killCoolTime = options.GetFloat(FloatOptionNames.KillCooldown);
            localPlayer.SetKillTimerUnchecked(killCoolTime, killCoolTime);
        }

        ResetTimer();
    }

    [CustomRPC]
    public void RpcSluggerAttackAnimation()
    {
        if (MeetingHud.Instance != null || Player.IsDead()) return;
        StartSwing();
        PlaySpatialOneShot(Player.Player, AssetManager.GetAsset<AudioClip>("Slugger_Hit.mp3"));
    }

    [CustomRPC]
    public void RpcSluggerChargeStart(float duration, float senderHalfPing)
    {
        if (MeetingHud.Instance != null || Player.IsDead()) return;
        PlayChargeAnimation(Player.Player);
        swingPending = true;
        swingAt = Time.time + Mathf.Max(0f, duration - SwingLead - senderHalfPing - HalfPing);
    }

    [CustomRPC]
    public void RpcSluggerChargeStop()
    {
        CleanupChargeEffects(cancelEffect: true);
    }

    [CustomRPC]
    public void RpcSluggerKill(List<ExPlayerControl> targets)
    {
        foreach (var target in targets)
        {
            if (target?.Player == null || target.IsDead()) continue;
            target.CustomDeath(CustomDeathType.SluggerSlug, source: Player);
            // CustomDeathで死亡していない場合があるので、実際に死亡していない場合は除外
            if (target.IsDead())
                SluggerDeadbody.Spawn(Player, target.Player);
        }
    }

    public override bool CheckIsAvailable()
    {
        return PlayerControl.LocalPlayer.CanMove && !isEffectActive;
    }

    private void PlaySpatialOneShot(PlayerControl player, AudioClip clip)
    {
        if (player == null || clip == null) return;

        var audioObject = new GameObject("SluggerHitAudio");
        audioObject.transform.SetParent(player.transform, worldPositionStays: false);
        var attenuatedAudio = AttenuatedAudioSourceUtility.SetupSimple(audioObject, clip, loop: false, maxDistance: AudioMaxDistance, minDistance: AudioMinDistance);
        var audioSource = attenuatedAudio.GetComponent<AudioSource>();
        audioSource.Play();
        UnityEngine.Object.Destroy(audioObject, clip.length + 0.1f);
    }
}

internal static class SluggerPrediction
{
    internal const float MaxTime = 0.1f;
    private const float MaxDistance = 0.25f;

    // 直近の物理更新2回と、最後の更新から攻撃確定までの移動を比較する。
    // 戻り値は直近1ステップの移動ベクトルに掛ける倍率。
    internal static float Scale(float prevX, float prevY, float x, float y,
        float extraX, float extraY, float stepTime, float halfPing)
    {
        if (stepTime <= 0 || halfPing <= 0) return 0;
        float previous = prevX * prevX + prevY * prevY;
        float current = x * x + y * y;
        float extra = extraX * extraX + extraY * extraY;
        const float maxStep = MaxDistance * MaxDistance;
        if (previous <= 0 || current <= 0 || previous > maxStep || current > maxStep || extra > maxStep)
            return 0;

        // 45度を超える方向転換・反転・急な速度変化では現在位置を優先する。
        if (prevX * x + prevY * y < MathF.Sqrt(previous * current * 0.5f) ||
            extraX * x + extraY * y < MathF.Sqrt(extra * current * 0.5f) ||
            current > previous * 4f || previous > current * 4f)
            return 0;

        return MathF.Min(MathF.Min(halfPing, MaxTime) / stepTime, MaxDistance / MathF.Sqrt(current));
    }
}
