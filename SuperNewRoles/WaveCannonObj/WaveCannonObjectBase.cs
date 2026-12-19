using System;
using System.Collections.Generic;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Modules.Events.Bases;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Mode;
using SuperNewRoles.CustomOptions.Categories;
using UnityEngine;
using UnityEngine.PlayerLoop;

namespace SuperNewRoles.WaveCannonObj;

public abstract class WaveCannonObjectBase
{
    protected EventListener fixedUpdateEvent;
    protected WaveCannonAbility ability;
    public abstract void OnAnimationUpdateCharging();
    public abstract void OnAnimationUpdateShooting();
    public abstract void OnAnimationShoot();
    public abstract void OnAnimationWiseMan(float distanceX, Vector3 position, float angle);
    public abstract Collider2D[] HitColliders { get; }
    public abstract SpriteRenderer ShootRenderer { get; }
    public abstract float ShootTime { get; }
    public abstract GameObject WaveCannonObject { get; }
    public abstract bool HidePlayer { get; }
    public virtual Vector3 startPositionOffset => Vector3.zero;
    public virtual bool EnabledWiseMan => true;
    public virtual ICustomKillAnimation GetCustomKillAnimation() => null;
    public virtual CustomDeathType GetWaveCannonDeathType(ExPlayerControl victim) => CustomDeathType.WaveCannon;
    private bool isShooting = false;
    private Vector3 startPosition { get; }
    private float timer;
    private bool detached = false;
    private bool isResetKillCooldown;
    private ExPlayerControl _touchedWiseman;
    private bool isShootingStarted = false;
    internal int ShotId { get; private set; }
    private const float ContactGrace = 0.4f;
    private readonly HashSet<byte> reportedHits = new();
    private readonly HashSet<byte> resolvedHits = new();
    public bool checkedWiseman = false;
    public bool willCheckWiseman = false;
    private readonly List<ExPlayerControl> killedPlayers = new();
    private readonly List<ExPlayerControl> _sortedTargets = new();
    private Comparison<ExPlayerControl> _targetDistanceComparison;
    private float _sortOriginX;

    public WaveCannonObjectBase(WaveCannonAbility ability, bool isFlipX, Vector3 startPosition, bool isResetKillCooldown)
    {
        this.ability = ability;
        new LateTask(() =>
        {
            if (!detached) fixedUpdateEvent = FixedUpdateEvent.Instance.AddListener(OnFixedUpdate);
        }, 0f, "WaveCannonObjectAddFixedUpdateListener");
        isShooting = false;
        this.startPosition = startPosition;
        if (ability.Player.AmOwner) ability.Player.NetTransform.RpcSnapTo(startPosition);
        OnFixedUpdate();
        timer = ShootTime;
        this.isResetKillCooldown = isResetKillCooldown;
    }
    private void OnFixedUpdate()
    {
        if (detached) return;
        if (ability.Player.IsDead() || MeetingHud.Instance != null)
        {
            Detach();
            return;
        }
        if (HidePlayer)
        {
            ability.Player.cosmetics.currentBodySprite.BodySprite.gameObject.SetActive(false);
            ability.Player.cosmetics.gameObject.SetActive(false);
        }
        if (ability.Player.AmOwner)
        {
            ability.Player.MyPhysics.body.velocity = Vector2.zero;
            ability.Player.Player.moveable = false;
        }
        ability.Player.transform.position = startPosition;
        ability.Player.NetTransform.SnapTo(startPosition);
        if (isShooting)
        {
            if (isShootingStarted)
                OnAnimationUpdateShooting();
            else if (ability.Player.AmOwner)
            {
                isShootingStarted = true;
                OnAnimationShoot();
            }
            else
            {
                // 反射位置が確定するまでは直進ビームを表示・判定しない。
                OnAnimationUpdateCharging();
                return;
            }

            if (ability.Player.AmOwner && !checkedWiseman)
            {
                // 発射直後はまだ物理判定が更新されていない。
                if (willCheckWiseman)
                    ResolveReflection();
                willCheckWiseman = true;
            }
            else if (checkedWiseman)
            {
                CheckLocalContacts();
            }

            if (!ability.Player.AmOwner) return;
            timer -= Time.deltaTime;
            if (timer <= 0)
            {
                Detach();
            }
            PlayKillSounds();
        }
        else
        {
            OnAnimationUpdateCharging();
        }
    }

    private bool CanHit(ExPlayerControl target)
    {
        if (target == null || target.Player == null || target.IsDead() ||
            target.PlayerId == ability.Player.PlayerId || target == _touchedWiseman)
            return false;
        if (ability.friendlyFire) return true;
        if (ModeManager.IsMode(ModeId.WCBattleRoyal))
            return !WCBattleRoyalMode.Instance.IsOnSameTeam(ability.Player.Player, target.Player);
        return !(ability.Player.IsImpostor() && target.IsImpostor() ||
                 ability.Player.IsCrewmate() && target.IsCrewmate() ||
                 ability.Player.IsJackal() && target.IsJackal());
    }

    private void ResolveReflection()
    {
        if (EnabledWiseMan)
        {
            FillSortedTargets();
            foreach (var player in _sortedTargets)
            {
                if (!CanHit(player) || !player.TryGetAbility<WiseManAbility>(out var wise) ||
                    !wise.Active || wise.Guarded) continue;
                foreach (var collider in HitColliders)
                {
                    if (collider == null || !collider.IsTouching(player.Player.Collider)) continue;
                    RpcWaveCannonWiseMan(ability, ShotId, player, player.transform.position, GetRandomAngle());
                    return;
                }
            }
        }
        RpcWaveCannonNoWiseMan(ability, ShotId);
    }

    private static bool OwnsContact(ExPlayerControl source, ExPlayerControl target)
    {
        // 通信相手のいない練習用ダミーだけは発射側で判定する。
        return target.Player.isDummy ? source.AmOwner : target == ExPlayerControl.LocalPlayer;
    }

    protected virtual bool IsContact(Collider2D collider, ExPlayerControl target)
        => collider != null && collider.isActiveAndEnabled && collider.IsTouching(target.Player.Collider);

    internal bool CanContinueSanta => detached && ability.FinishedShots.TryGetValue(ShotId, out var shot) &&
        shot == this && MeetingHud.Instance == null && ability.Player.IsAlive();

    internal void CheckLocalContacts(Collider2D projectile = null)
    {
        foreach (var target in ExPlayerControl.ExPlayerControls)
        {
            if (target == null || target.Player == null || !OwnsContact(ability.Player, target) ||
                reportedHits.Contains(target.PlayerId) || !CanHit(target)) continue;
            if (projectile != null ? !IsContact(projectile, target) : !TouchesBeam(target)) continue;
            reportedHits.Add(target.PlayerId);
            if (ability.Player.AmOwner)
                ResolveHit(target);
            else
                RpcReportContact(target, ability.Player, ShotId);
        }
    }

    private bool TouchesBeam(ExPlayerControl target)
    {
        foreach (var collider in HitColliders)
            if (IsContact(collider, target)) return true;
        return false;
    }

    // 発射側は位置を再判定せず target の死亡を確定するため、別のプレイヤーを
    // 被弾者として扱わないよう、受信側でも報告元と target の一致を確認する。
    [CustomRPC(onlyOtherPlayer: true, RequireSenderAsFirstArgument = true)]
    public static void RpcReportContact(ExPlayerControl target, ExPlayerControl source, int id)
    {
        if (source == null || !source.AmOwner || target == null) return;
        var cannon = source.GetAbility<WaveCannonAbility>();
        if (cannon == null) return;
        var shot = cannon.WaveCannonObject;
        if (shot?.ShotId != id && !cannon.FinishedShots.TryGetValue(id, out shot)) return;
        shot.ResolveHit(target);
    }

    private void ResolveHit(ExPlayerControl target)
    {
        // 発射側では位置を再判定せず、死亡処理・ガード・キル音を一度だけ確定する。
        if (!checkedWiseman || MeetingHud.Instance != null || ability.Player.IsDead() ||
            !CanHit(target) || !resolvedHits.Add(target.PlayerId)) return;
        ExecuteCustomDeath(target, this is WaveCannonObjectBullet ? CustomDeathType.SuperWaveCannon : GetWaveCannonDeathType(target));
        if (detached) PlayKillSounds();
    }

    private void ExecuteCustomDeath(ExPlayerControl target, CustomDeathType deathType)
    {
        // 波動砲の死亡処理は被弾者の自殺として通知されるため、処理中の対象だけを数える。
        bool recorded = false;
        var listener = MurderEvent.Instance.AddListener(data =>
        {
            if (recorded || data.target?.PlayerId != target.PlayerId ||
                !data.resultFlags.HasFlag(MurderResultFlags.Succeeded)) return;
            recorded = true;
            killedPlayers.Add(target);
        });
        try
        {
            ability.Player.RpcCustomDeath(target, deathType);
        }
        finally
        {
            MurderEvent.Instance.RemoveListener(listener);
        }
    }

    public void OnShoot()
    {
        isShooting = true;
    }
    [CustomRPC(true)]
    public static void RpcDetach(ExPlayerControl source, int id)
    {
        WaveCannonAbility ability = source?.GetAbility<WaveCannonAbility>();
        if (ability == null) return;
        WaveCannonObjectBase obj = ability.WaveCannonObject;
        if (obj == null || obj.ShotId != id) return;
        obj.Detach();
    }
    private void FillSortedTargets()
    {
        _sortedTargets.Clear();
        byte selfId = ability.Player.PlayerId;
        foreach (var x in ExPlayerControl.ExPlayerControls)
        {
            if (x == null || x.IsDead() || x.PlayerId == selfId) continue;
            _sortedTargets.Add(x);
        }
        if (_sortedTargets.Count <= 1) return;
        _sortOriginX = ability.Player.transform.position.x;
        _targetDistanceComparison ??= CompareTargetDistance;
        _sortedTargets.Sort(_targetDistanceComparison);
    }

    private int CompareTargetDistance(ExPlayerControl a, ExPlayerControl b)
    {
        // 賢者より後ろのプレイヤーを防ぐためなので、ビームからの単純なx距離で比較する
        float da = Mathf.Abs(_sortOriginX - a.transform.position.x);
        float db = Mathf.Abs(_sortOriginX - b.transform.position.x);
        int compared = da.CompareTo(db);
        if (compared != 0)
            return compared;
        // List.Sort は安定ソートではないため、同距離は PlayerId で決定的に並べる
        return a.PlayerId.CompareTo(b.PlayerId);
    }

    private static readonly float[] WiseManAngles = { 135f, 90f, 270f, 225f };
    private static float GetRandomAngle()
    {
        return WiseManAngles[UnityEngine.Random.Range(0, WiseManAngles.Length)];
    }
    [CustomRPC]
    public static void RpcWaveCannonWiseMan(WaveCannonAbility ability, int id, ExPlayerControl wiseMan, Vector3 position, float angle)
    {
        WaveCannonObjectBase obj = ability?.WaveCannonObject;
        if (obj == null || obj.ShotId != id || obj.checkedWiseman) return;
        obj._touchedWiseman = wiseMan;
        if (!obj.isShootingStarted)
            obj.OnAnimationShoot();
        obj.isShootingStarted = true;
        obj.checkedWiseman = true;
        obj.OnAnimationWiseMan(Mathf.Max(0f, Mathf.Abs(obj.startPosition.x - position.x) - 0.8f), position, angle);

        if (wiseMan?.Player == null) return;
        RoleEffectAnimation roleEffectAnimation = GameObject.Instantiate<RoleEffectAnimation>(DestroyableSingleton<RoleManager>.Instance.protectAnim, wiseMan.Player.gameObject.transform);
        roleEffectAnimation.SetMaskLayerBasedOnWhoShouldSee(shouldBeVisible: true);
        roleEffectAnimation.Play(wiseMan, null, wiseMan.cosmetics.FlipX, RoleEffectAnimation.SoundType.Global);
        if (wiseMan.TryGetAbility<WiseManAbility>(out var wiseManAbility))
        {
            wiseManAbility.Guarded = true;
        }
    }
    [CustomRPC]
    public static void RpcWaveCannonNoWiseMan(WaveCannonAbility ability, int id)
    {
        WaveCannonObjectBase obj = ability?.WaveCannonObject;
        if (obj == null || obj.ShotId != id || obj.checkedWiseman) return;
        if (!obj.isShootingStarted)
            obj.OnAnimationShoot();
        obj.isShootingStarted = true;
        obj.checkedWiseman = true;
    }
    public virtual void Detach()
    {
        if (detached) return;
        detached = true;
        bool santa = this is WaveCannonObjectSanta;
        if (checkedWiseman && MeetingHud.Instance == null && ability.Player.IsAlive() &&
            (santa || (ability.Player.AmOwner && timer <= 0f)))
        {
            // 後続の発射と区別し、残ったサンタと消滅直前の接触通知を処理する。
            ability.FinishedShots[ShotId] = this;
            float delay = ContactGrace + (santa ? WCSantaHandler.FlightTime : 0f);
            new LateTask(() => ability.FinishedShots.Remove(ShotId), delay, "WaveCannonFinishContacts");
        }
        if (ability.Player.AmOwner)
            RpcDetach(ability.Player, ShotId);
        if (fixedUpdateEvent != null) FixedUpdateEvent.Instance.RemoveListener(fixedUpdateEvent);
        if (WaveCannonObject != null)
            GameObject.Destroy(WaveCannonObject);
        if (HidePlayer)
        {
            ability.Player.cosmetics.currentBodySprite.BodySprite.gameObject.SetActive(true);
            ability.Player.cosmetics.gameObject.SetActive(true);
        }
        ability.DetachWaveCannonObject();
        ability.Player.Player.moveable = true;
        ability.Player.MyPhysics.Animations.PlayIdleAnimation();
        if (ability.Player.AmOwner && isResetKillCooldown)
            ExPlayerControl.LocalPlayer.ResetKillCooldown();
    }

    private void PlayKillSounds()
    {
        if (killedPlayers.Count == 0) return;
        if (!ability.Player.AmOwner) return; // 打っている人視点限定

        // 役職に応じた設定を取得
        bool shouldPlayKillSound = ability.KillSound;
        bool shouldDistributeSound = ability.distributedKillSound;

        if (!shouldPlayKillSound) return;

        if (shouldDistributeSound && killedPlayers.Count > 1)
        {
            // 分散再生：0.1秒間隔で音を鳴らす
            PlayKillSoundsDistributed();
        }
        else
        {
            // 通常再生：一度だけ音を鳴らす
            SoundManager.Instance.PlaySound(PlayerControl.LocalPlayer.KillSfx, loop: false, 0.8f);
        }
        killedPlayers.Clear();
    }

    private void PlayKillSoundsDistributed()
    {
        for (int i = 0; i < killedPlayers.Count; i++)
        {
            int soundIndex = i; // クロージャ問題を回避するためのローカル変数
            if (i == 0)
            {
                SoundManager.Instance.PlaySound(PlayerControl.LocalPlayer.KillSfx, loop: false, 0.8f);
            }
            else
            {
                new LateTask(() =>
                {
                    SoundManager.Instance.PlaySound(PlayerControl.LocalPlayer.KillSfx, loop: false, 0.8f);
                }, soundIndex * 0.1f, $"WaveCannonKillSound_{soundIndex}");
            }
        }
    }

    [CustomRPC]
    public static void RpcSpawnFromType(ExPlayerControl source, WaveCannonType type, bool isFlipX, Vector3 startPosition, int shotId)
    {
        Logger.Info($"[WaveCannon] RpcSpawnFromType called - source: {source?.Player?.name}, type: {type}, isFlipX: {isFlipX}, position: {startPosition}");

        if (source?.Player == null || source.IsDead() || MeetingHud.Instance != null) return;

        // AbilityIdではなく、WaveCannonAbilityタイプで検索
        WaveCannonAbility waveCannonAbility = source.GetAbility<WaveCannonAbility>();
        if (waveCannonAbility == null)
        {
            Logger.Error($"[WaveCannon] WaveCannonAbility not found for player: {source.Player.name}");
            return;
        }

        if (waveCannonAbility.WaveCannonObject != null) return;
        Logger.Info($"[WaveCannon] WaveCannonAbility found, spawning object...");
        WaveCannonObjectBase obj = SpawnFromType(type, waveCannonAbility, isFlipX, startPosition, waveCannonAbility.isResetKillCooldown);
        obj.ShotId = shotId;
        waveCannonAbility.SpawnedWaveCannonObject(obj);
        Logger.Info($"[WaveCannon] Wave cannon object spawned successfully");
    }
    public static WaveCannonObjectBase SpawnFromType(WaveCannonType type, WaveCannonAbility ability, bool isFlipX, Vector3 startPosition, bool isResetKillCooldown = false)
    {
        switch (type)
        {
            case WaveCannonType.Tank:
                return new WaveCannonObjectTank(ability, isFlipX, startPosition, isResetKillCooldown);
            case WaveCannonType.Santa:
                return new WaveCannonObjectSanta(ability, isFlipX, startPosition, isResetKillCooldown);
            case WaveCannonType.Bullet:
                return new WaveCannonObjectBullet(ability, isFlipX, startPosition, isResetKillCooldown);
            default:
                throw new Exception($"Invalid wave cannon type: {type}");
        }
    }
}
