using System;
using System.Linq;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Mode;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.WaveCannonObj;
using UnityEngine;
using UnityEngine.Rendering;

namespace SuperNewRoles.Modules;

public static class CustomDeathExtensions
{
    [CustomRPC]
    public static void RpcCustomDeath(this ExPlayerControl player, CustomDeathType deathType)
    {
        player.CustomDeath(deathType);
    }
    public static void RpcCustomDeath(this ExPlayerControl source, ExPlayerControl target, CustomDeathType deathType)
    {
        if (deathType is CustomDeathType.Kill or CustomDeathType.TitanStomp)
        {
            // 通常ボタンはホスト、役職キルは操作端末で一度だけ判定する。
            if (source?.Player == null || target?.Player == null) return;
            var attempt = TryKillEvent.Evaluate(source, target, deathType);
            var decision = attempt.Decision;
            var flags = GetNormalKillResultFlags(source, attempt.RefTarget);
            int team = decision.NoKillActive ? NoKillActiveCode : (int)decision.CatTeam;
            if (deathType == CustomDeathType.TitanStomp)
                RpcTitanStomp(source, attempt.RefTarget, decision.Blocked, decision.AbilityId, team, flags);
            else
                RpcNormalKill(source, attempt.RefTarget, decision.Blocked, decision.AbilityId, team, flags);
            return;
        }
        RpcSpecialDeath(source, target, deathType);
    }

    [CustomRPC]
    private static void RpcSpecialDeath(ExPlayerControl source, ExPlayerControl target, CustomDeathType deathType)
    {
        CustomDeath(target, deathType, source);
    }

    // 既存RPCの整数枠を維持し、猫の陣営値とイカのキル禁止中を区別する。
    private const int NoKillActiveCode = -1;

    [CustomRPC]
    private static void RpcNormalKill(ExPlayerControl source, ExPlayerControl target, bool blocked,
        ulong abilityId, int catTeam, MurderResultFlags flags)
        => ApplyKillResult(source, target, CustomDeathType.Kill, blocked, abilityId, catTeam, flags);

    [CustomRPC]
    private static void RpcTitanStomp(ExPlayerControl source, ExPlayerControl target, bool blocked,
        ulong abilityId, int catTeam, MurderResultFlags flags)
        => ApplyKillResult(source, target, CustomDeathType.TitanStomp, blocked, abilityId, catTeam, flags);

    private static void ApplyKillResult(ExPlayerControl source, ExPlayerControl target, CustomDeathType deathType,
        bool blocked, ulong abilityId, int catTeam, MurderResultFlags flags)
    {
        if (source?.Player == null || target?.Player == null) return;
        if (deathType == CustomDeathType.TitanStomp && target.IsDead()) return;
        LogDeath(target, deathType, source);
        ResolveNormalKill(source, target, deathType, new KillDecision(blocked, abilityId,
            catTeam == NoKillActiveCode ? default : (SchrodingersCatTeam)catTeam, catTeam == NoKillActiveCode), flags);
    }

    private static void ResolveNormalKill(ExPlayerControl source, ExPlayerControl target, CustomDeathType deathType,
        KillDecision? decision = null, MurderResultFlags? syncedFlags = null, bool suppressKillAnimation = false)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (decision is { } result)
        {
            KillResultEvent.Invoke(source, target, deathType, result);
            if (result.Blocked) return;
        }
        else if (!TryKillEvent.Invoke(source, ref target, deathType).RefSuccess) return;
        if (target?.Player == null) return;
        var flags = syncedFlags ?? GetNormalKillResultFlags(source, target);
        bool stomp = deathType == CustomDeathType.TitanStomp;
        if (stomp && flags.HasFlag(MurderResultFlags.Succeeded))
            TitanKillAnimation.PerformStomp(source, target, suppressKillAnimation);
        else
            source.Player.MurderPlayer(target.Player, flags);
        if (!flags.HasFlag(MurderResultFlags.Succeeded)) return;
        FinalStatusManager.SetFinalStatus(target, stomp ? FinalStatus.TitanStomp : FinalStatus.Kill);
        MurderDataManager.AddMurderData(source, target);
    }

    private static void LogDeath(ExPlayerControl player, CustomDeathType deathType, ExPlayerControl source)
    {
        string sourceName = source?.Player?.Data?.PlayerName ?? "NoPlayer";
        string sourceRoleStr = source != null ? source.Role.ToString() : "NoRole";
        Logger.Info($"[Death] {deathType}: {player.PlayerId}:{player.Player.Data.PlayerName}({player.Role}) killed by {source?.PlayerId ?? -1}:{sourceName}({sourceRoleStr})", "SNR.GameState");
    }

    public static void CustomDeath(this ExPlayerControl player, CustomDeathType deathType, ExPlayerControl source = null, bool suppressKillAnimation = false)
    {
        LogDeath(player, deathType, source);
        switch (deathType)
        {
            case CustomDeathType.Exile:
                if (!player.Data.IsDead && player.TryGetAbility<SafecrackerAbility>(out var safecracker) && safecracker.CanExiledGuard())
                {
                    safecracker.ConsumeExileGuard();
                    break;
                }
                player.Player.Exiled();
                if (ExileEvent.Invoke(player).RefCanceled)
                    break;
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Exiled);
                break;
            case CustomDeathType.FalseCharge:
                player.Player.Exiled();
                ExileEvent.Invoke(player);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.FalseCharge);
                break;
            case CustomDeathType.Revange:
                player.Player.Exiled();
                ExileEvent.Invoke(player);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Revange);
                break;
            case CustomDeathType.Kill:
            case CustomDeathType.TitanStomp:
                ResolveNormalKill(source, player, deathType, suppressKillAnimation: suppressKillAnimation);
                break;
            case CustomDeathType.KillWithoutKillAnimation:
                if (source == null)
                    throw new Exception("Source is null");
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                SpawnDeadBody(source, player);
                player.Player.Die(DeathReason.Kill, assignGhostRole: true);
                MurderEvent.Invoke(source, player, MurderResultFlags.Succeeded);
                ModeManager.OnPlayerDeath(player.Player, source.Player);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Kill);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.KilLWithoutDeadbodyAndTeleport:
                if (source == null)
                    throw new Exception("Source is null");
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                Vector2 pos = source.Player.GetTruePosition();
                MurderResultFlags teleportKillFlags = GetNormalKillResultFlags(source, player);
                source.Player.MurderPlayer(player.Player, teleportKillFlags);
                if (!teleportKillFlags.HasFlag(MurderResultFlags.Succeeded))
                    break;
                new LateTask(() =>
                {
                    DeadBody deadBody = GameObject.FindObjectsOfType<DeadBody>().FirstOrDefault(x => x.ParentId == player.PlayerId);
                    if (deadBody != null)
                        GameObject.Destroy(deadBody.gameObject);
                    source.Player.NetTransform.SnapTo(pos);
                    source.Player.MyPhysics.body.velocity = Vector2.zero;
                }, 0.1f, "CustomDeathTeleportKillCleanup");
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Kill);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.TitanReflected:
                if (player.IsDead()) break;
                // 賢者による反撃は従来どおり自滅扱い。死亡するタイタンにだけ専用演出を出す。
                if (player.AmOwner && !suppressKillAnimation && MeetingHud.Instance == null)
                    CustomKillAnimationManager.SetCurrentCustomKillAnimation(new TitanKillAnimation(player, source));
                goto case CustomDeathType.Suicide;
            case CustomDeathType.Suicide:
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Suicide);
                break;
            case CustomDeathType.LoversSuicide:
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.LoversSuicide);
                break;
            case CustomDeathType.LoversSuicideMurderWithoutDeadbody:
                player.Player.Exiled();
                MurderEvent.Invoke(source, player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.LoversSuicide);
                break;
            case CustomDeathType.WaveCannon:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.WaveCannon);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.WaveCannonSanta:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                // 被害者視点でのみカスタムキルアニメーションを設定する
                if (player != null && player.AmOwner)
                {
                    CustomKillAnimationManager.SetCurrentCustomKillAnimation(new SantaKillAnimation());
                }
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.WaveCannon);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.SuperWaveCannon:
                if (SchrodingersCatAbility.TryObserve(source, player, inMeeting: false, out _))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.WaveCannon);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.Samurai:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                var pos2 = player.Player.GetTruePosition();
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                player.Player.NetTransform.SnapTo(pos2);
                player.Player.MyPhysics.body.velocity = Vector2.zero;
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Samurai);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.BombBySelfBomb:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.BombBySelfBomb);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.SelfBomb:
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.SelfBomb);
                break;
            case CustomDeathType.Tuna:
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Tuna);
                break;
            case CustomDeathType.Push:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Push);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.Ignite:
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Ignite);
                break;
            case CustomDeathType.FalseCharges:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                MurderResultFlags falseChargesFlags = GetNormalKillResultFlags(source, player);
                source.Player.MurderPlayer(player.Player, falseChargesFlags);
                if (!falseChargesFlags.HasFlag(MurderResultFlags.Succeeded))
                    break;
                FinalStatusManager.SetFinalStatus(player, FinalStatus.FalseCharges);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.LaunchByRocket:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.LaunchByRocket);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.VampireKill:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.VampireKill);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.VampireWithDead:
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.VampireWithDead);
                break;
            case CustomDeathType.VampireWithDeadNonDeadbody:
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.VampireWithDead);
                break;
            case CustomDeathType.PenguinAfterMeeting:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                player.Player.Exiled();
                MurderEvent.Invoke(source, player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Kill);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.SuicideSecrets:
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Suicide);
                break;
            case CustomDeathType.BuskerFakeDeath:
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Suicide);
                break;
            case CustomDeathType.BansheeWhisper:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.BansheeWhisper);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.HappyGatling:
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                // 被害者視点でのみカスタムキルアニメーションを設定する
                if (player != null && player.AmOwner)
                {
                    CustomKillAnimationManager.SetCurrentCustomKillAnimation(new TriggerHappyKillAnimation(source));
                }
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.HappyGatling);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.SluggerSlug:
                if (source == null)
                    throw new Exception("Source is null");
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                player.Player.Exiled();
                FinalStatusManager.SetFinalStatus(player, FinalStatus.SluggerSlug);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.ConjurerMagic:
                if (source == null)
                    throw new Exception("Source is null");
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.ConjurerMagic);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.RocketLauncher:
                if (source == null)
                    throw new Exception("Source is null");
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                if (!suppressKillAnimation && player != null && player.AmOwner && MeetingHud.Instance == null)
                    CustomKillAnimationManager.SetCurrentCustomKillAnimation(new RocketLauncherKillAnimation());
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.RocketLauncher);
                MurderDataManager.AddMurderData(source, player);
                break;
            case CustomDeathType.KnifeKill:
                if (source == null)
                    throw new Exception("Source is null");
                if (!TryKillEvent.Invoke(source, ref player, deathType).RefSuccess)
                    break;
                if (IsProtectedByGuardianThisRound(player))
                    break;
                player.Player.MurderPlayer(player.Player, MurderResultFlags.Succeeded);
                FinalStatusManager.SetFinalStatus(player, FinalStatus.Kill);
                MurderDataManager.AddMurderData(source, player);
                break;
            default:
                throw new Exception($"Invalid death type: {deathType}");
        }
    }

    private static MurderResultFlags GetNormalKillResultFlags(ExPlayerControl source, ExPlayerControl target)
    {
        if (source?.Player == null || target?.Player == null)
            return MurderResultFlags.FailedError;

        // Preserve the protection state already synchronized by the vanilla game.
        // Clearing it here would make a protected target look unprotected on every client.
        return IsProtectedByGuardianThisRound(target)
            ? MurderResultFlags.FailedProtected
            : MurderResultFlags.Succeeded;
    }

    private static bool IsProtectedByGuardianThisRound(ExPlayerControl target)
    {
        return target?.Player != null && target.Player.protectedByGuardianThisRound;
    }

    internal static void CatObservationSuicide(this ExPlayerControl player)
    {
        SpawnDeadBody(player, player);
        player.Player.Die(DeathReason.Kill, assignGhostRole: true);
        MurderEvent.Invoke(player, player, MurderResultFlags.Succeeded);
        ModeManager.OnPlayerDeath(player.Player, player.Player);
        FinalStatusManager.SetFinalStatus(player, FinalStatus.Suicide);
    }

    private static void SpawnDeadBody(ExPlayerControl source, ExPlayerControl target)
    {
        DeadBody deadBody = GameObject.Instantiate(GameManager.Instance.GetDeadBody(source.Data.Role));
        deadBody.ParentId = target.PlayerId;
        foreach (SpriteRenderer renderer in deadBody.bodyRenderers)
        {
            target.Player.SetPlayerMaterialColors(renderer);
        }
        target.Player.SetPlayerMaterialColors(deadBody.bloodSplatter);

        Vector3 bodyOffset = Vector3.zero;
        KillAnimation[] killAnimations = source.Player.KillAnimations;
        if (killAnimations != null && killAnimations.Length > 0 && killAnimations[0] != null)
            bodyOffset = killAnimations[0].BodyOffset;

        Vector3 position = target.Player.transform.position + bodyOffset;
        position.z = position.y / 1000f;
        deadBody.transform.position = position;
        source.Data.Role.KillAnimSpecialSetup(deadBody, source.Player, target.Player);
        target.Data.Role.KillAnimSpecialSetup(deadBody, source.Player, target.Player);
    }

    public static void Register()
    {
        WrapUpEvent.Instance.AddListener(x =>
        {
            if (x.exiled == null)
                return;
            ExPlayerControl exPlayer = (ExPlayerControl)x.exiled;
            exPlayer.CustomDeath(CustomDeathType.Exile);
        });
    }
}
public enum CustomDeathType
{
    Exile,
    Kill,
    KillWithoutKillAnimation,
    KnifeKill,
    Revange,
    FalseCharge,
    Suicide,
    WaveCannon,
    Samurai,
    BombBySelfBomb,
    SelfBomb,
    Tuna,
    Push,
    Ignite,
    FalseCharges,
    LoversSuicide,
    LoversSuicideMurderWithoutDeadbody,
    LaunchByRocket,
    VampireKill,
    VampireWithDead,
    VampireWithDeadNonDeadbody,
    KilLWithoutDeadbodyAndTeleport,
    PenguinAfterMeeting,
    SuicideSecrets,
    BuskerFakeDeath,
    SuperWaveCannon,
    BansheeWhisper,
    HappyGatling,
    SluggerSlug,
    WaveCannonSanta,
    ConjurerMagic,
    RocketLauncher,
    TitanStomp,
    TitanReflected,
}
