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
    private float shootDelayTimer = 0f;
    private const float SHOOT_DELAY_TIME = 0.5f;
    public bool checkedWiseman = false;
    public bool willCheckWiseman = false;
    private readonly List<ExPlayerControl> killedPlayers = new();
    private readonly HashSet<byte> countedKillTargets = new();
    protected readonly HashSet<byte> observedCatTargets = new();
    private readonly List<ExPlayerControl> _sortedTargets = new();
    private Comparison<ExPlayerControl> _targetDistanceComparison;
    private float _sortOriginX;
    private EventListener<MurderEventData> murderEventListener;
    private bool isExecutingKill;
    private bool killRecordedForCurrentExecution;
    private ExPlayerControl currentKillTarget;

    public WaveCannonObjectBase(WaveCannonAbility ability, bool isFlipX, Vector3 startPosition, bool isResetKillCooldown)
    {
        this.ability = ability;
        murderEventListener = MurderEvent.Instance.AddListener(OnMurder);
        new LateTask(() => this.fixedUpdateEvent = FixedUpdateEvent.Instance.AddListener(OnFixedUpdate), 0f, "WaveCannonObjectAddFixedUpdateListener");
        isShooting = false;
        this.startPosition = startPosition;
        ability.Player.NetTransform.RpcSnapTo(startPosition);
        OnFixedUpdate();
        timer = ShootTime;
        this.isResetKillCooldown = isResetKillCooldown;
    }
    private void OnFixedUpdate()
    {
        if (detached) return;
        if (((ExPlayerControl)ability.Player).IsDead() || MeetingHud.Instance != null)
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
            ability.Player.transform.position = startPosition;
            ability.Player.MyPhysics.body.velocity = Vector2.zero;
            ability.Player.Player.moveable = false;
        }
        ability.Player.transform.position = startPosition;
        ability.Player.NetTransform.SnapTo(startPosition);
        if (isShooting)
        {
            // 賢者のRpcを待機する(ちらつきを防ぐため)
            if (isShootingStarted)
            {
                OnAnimationUpdateShooting();
            }
            else if (!ability.Player.AmOwner)
            {
                shootDelayTimer += Time.deltaTime;
                if (shootDelayTimer >= SHOOT_DELAY_TIME)
                {
                    isShootingStarted = true;
                    OnAnimationShoot();
                }
                else
                {
                    OnAnimationUpdateCharging();
                    return;
                }
            }
            else if (ability.Player.AmOwner)
            {
                isShootingStarted = true;
                OnAnimationShoot();
            }

            if (!ability.Player.AmOwner) return;
            FillSortedTargets();
            foreach (var collider in HitColliders)
            {
                foreach (ExPlayerControl player in _sortedTargets)
                {
                    if (collider == null) continue;
                    if (player.IsDead()) continue;
                    if (observedCatTargets.Contains(player.PlayerId)) continue;
                    if (player.PlayerId == ability.Player.PlayerId) continue;
                    if (!collider.IsTouching(player.Player.Collider)) continue;
                    if (player == _touchedWiseman) continue;

                    if (!ability.friendlyFire)
                    {
                        if (ModeManager.IsMode(ModeId.WCBattleRoyal))
                        {
                            if (WCBattleRoyalMode.Instance.IsOnSameTeam(ability.Player.Player, player.Player))
                            {
                                continue;
                            }
                        }
                        else
                        {
                            if (ability.Player.IsImpostor() && player.IsImpostor())
                            {
                                continue;
                            }
                            else if (ability.Player.IsCrewmate() && player.IsCrewmate())
                            {
                                continue;
                            }
                            else if (ability.Player.IsJackal() && player.IsJackal())
                            {
                                continue;
                            }
                        }
                    }

                    // Bulletタイプの波動砲の場合、賢者の能力を貫通する
                    if (this is WaveCannonObjectBullet)
                    {
                        ExecuteCustomDeath(player, CustomDeathType.SuperWaveCannon);
                        continue;
                    }

                    // 通常の波動砲の場合、賢者に対してはTryKillEventを通して処理する
                    if (EnabledWiseMan && !checkedWiseman && _touchedWiseman == null && player.TryGetAbility<WiseManAbility>(out var wiseManAbility) && wiseManAbility.Active && !wiseManAbility.Guarded)
                    {
                        // 賢者の能力がアクティブかつガードされていない場合、エフェクトを表示して攻撃を防ぐ
                        if (wiseManAbility.Active && !wiseManAbility.Guarded)
                        {
                            _touchedWiseman = player;
                            RpcWaveCannonWiseMan(ability, player, GetRandomAngle());
                            continue;
                        }

                        // 賢者の能力がアクティブでない場合のみTryKillEventを呼び出す
                        var playerRef = player;
                        var tryKillData = TryKillEvent.Invoke(ability.Player, ref playerRef);
                        if (tryKillData.RefSuccess)
                        {
                            ExecuteCustomDeath(playerRef, GetWaveCannonDeathType(playerRef));
                        }
                        continue;
                    }

                    // 通常の波動砲で賢者以外の場合
                    ExecuteCustomDeath(player, GetWaveCannonDeathType(player));
                }
            }
            if (!willCheckWiseman)
            {
                willCheckWiseman = true;
            }
            else if (!checkedWiseman && _touchedWiseman == null)
            {
                RpcWaveCannonNoWiseMan(ability);
            }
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

    private void ExecuteCustomDeath(ExPlayerControl target, CustomDeathType deathType)
    {
        killRecordedForCurrentExecution = false;
        currentKillTarget = target;
        isExecutingKill = true;
        try
        {
            var cat = target.GetAbility<SchrodingersCatAbility>();
            bool wasUnobserved = cat?.CurrentTeam == SchrodingersCatTeam.SchrodingersCat;
            ExPlayerControl.LocalPlayer.RpcCustomDeath(target, deathType);
            // 観測で生き残った猫には、同じ発射の当たり判定を繰り返さない。
            if (wasUnobserved && target.IsAlive() && cat.CurrentTeam != SchrodingersCatTeam.SchrodingersCat)
                observedCatTargets.Add(target.PlayerId);
        }
        finally
        {
            isExecutingKill = false;
            currentKillTarget = null;
        }
    }

    private void OnMurder(MurderEventData data)
    {
        if (!isExecutingKill || killRecordedForCurrentExecution || currentKillTarget == null ||
            !data.resultFlags.HasFlag(MurderResultFlags.Succeeded) || data.target == null ||
            data.target.PlayerId != currentKillTarget.PlayerId)
            return;

        killRecordedForCurrentExecution = true;
        if (countedKillTargets.Add(data.target.PlayerId))
            killedPlayers.Add(data.target);
    }

    public void OnShoot()
    {
        isShooting = true;
    }
    [CustomRPC(true)]
    public static void RpcDetach(ExPlayerControl source)
    {
        WaveCannonAbility ability = source.GetAbility<WaveCannonAbility>();
        if (ability == null) return;
        WaveCannonObjectBase obj = ability.WaveCannonObject;
        if (obj == null) return;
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
    public static void RpcWaveCannonWiseMan(WaveCannonAbility ability, ExPlayerControl wiseMan, float angle)
    {
        WaveCannonObjectBase obj = ability.WaveCannonObject;
        if (obj == null) return;
        obj._touchedWiseman = wiseMan;
        if (!obj.isShootingStarted)
            obj.OnAnimationShoot();
        obj.isShootingStarted = true;
        obj.checkedWiseman = true;
        obj.OnAnimationWiseMan(Mathf.Abs(ability.Player.transform.position.x - wiseMan.transform.position.x) - 0.8f, wiseMan.transform.position, angle);

        RoleEffectAnimation roleEffectAnimation = GameObject.Instantiate<RoleEffectAnimation>(DestroyableSingleton<RoleManager>.Instance.protectAnim, wiseMan.Player.gameObject.transform);
        roleEffectAnimation.SetMaskLayerBasedOnWhoShouldSee(shouldBeVisible: true);
        roleEffectAnimation.Play(wiseMan, null, wiseMan.cosmetics.FlipX, RoleEffectAnimation.SoundType.Global);
        if (ability.Player.AmOwner || wiseMan.AmOwner)
            obj.OnAnimationShoot();
        if (wiseMan.TryGetAbility<WiseManAbility>(out var wiseManAbility))
        {
            wiseManAbility.Guarded = true;
        }
    }
    [CustomRPC]
    public static void RpcWaveCannonNoWiseMan(WaveCannonAbility ability)
    {
        WaveCannonObjectBase obj = ability.WaveCannonObject;
        if (obj == null) return;
        if (!obj.isShootingStarted)
            obj.OnAnimationShoot();
        obj.isShootingStarted = true;
        obj.checkedWiseman = true;
    }
    public virtual void Detach()
    {
        if (murderEventListener != null)
        {
            MurderEvent.Instance.RemoveListener(murderEventListener);
            murderEventListener = null;
        }
        if (ability?.Player?.AmOwner == true)
            RpcDetach(ability.Player);
        new LateTask(() => FixedUpdateEvent.Instance.RemoveListener(fixedUpdateEvent), 0f, "WaveCannonObjectRemoveFixedUpdateListener");
        detached = true;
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
    public static void RpcSpawnFromType(ExPlayerControl source, WaveCannonType type, bool isFlipX, Vector3 startPosition)
    {
        Logger.Info($"[WaveCannon] RpcSpawnFromType called - source: {source?.Player?.name}, type: {type}, isFlipX: {isFlipX}, position: {startPosition}");

        if (source == null)
        {
            Logger.Error("[WaveCannon] source is null!");
            return;
        }

        // AbilityIdではなく、WaveCannonAbilityタイプで検索
        WaveCannonAbility waveCannonAbility = source.GetAbility<WaveCannonAbility>();
        if (waveCannonAbility == null)
        {
            Logger.Error($"[WaveCannon] WaveCannonAbility not found for player: {source.Player.name}");
            return;
        }

        Logger.Info($"[WaveCannon] WaveCannonAbility found, spawning object...");
        WaveCannonObjectBase obj = SpawnFromType(type, waveCannonAbility, isFlipX, startPosition, waveCannonAbility.isResetKillCooldown);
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
