using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Neutral;
using UnityEngine;
using SuperNewRoles.Roles.Modifiers;
using Hazel;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Mode;

namespace SuperNewRoles.Modules;

public enum VictoryType
{
    None,
    LoversSolo,
    ImpostorKill,
    ImpostorVote,
    ImpostorSabotage,
    TaskerTask,
    CrewmateTask,
    CrewmateVote,
    JackalDomination,
    PavlovsWin,
    OwlWin,

    HitmanDomination
}

public enum SabotageSystemType
{
    LifeSupport,
    Critical
}

[HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.CoStartGame))]
public static class CoStartGamePatch
{
    public static void Postfix()
    {
        CheckGameEndPatch.ResetForMatch();
        DiscordResultWebhook.BeginMatch();
        SuperNewRoles.Events.PostMeetingSpawnTracker.Reset();
    }
}

// 通報時のバニラ判定は勝者の同期を経由せずに RpcEndGame を呼ぶ。
[HarmonyPatch(typeof(GameManager), nameof(GameManager.CheckTaskCompletion))]
public static class CheckTaskCompletionPatch
{
    public static bool Prefix(ref bool __result)
    {
        __result = false;
        if (CustomOptionManager.DebugMode && CustomOptionManager.DebugModeNoGameEnd) return false;
        if (DestroyableSingleton<TutorialManager>.InstanceExists || ModHelpers.IsHnS()) return true;
        if (!AmongUsClient.Instance.AmHost) return false;

        CheckGameEndPatch.CheckNormalGame(beforeMeeting: true);
        __result = CheckGameEndPatch.IsEnding;
        return false;
    }
}

[HarmonyPatch(typeof(LogicGameFlowHnS), nameof(LogicGameFlowHnS.CheckEndCriteria))]
public static class CheckGameEndPatchHnS
{
    public static bool Prefix(LogicGameFlowHnS __instance)
    {
        if (!CheckGameEndPatch.CanEvaluateVictory) return false;
        try
        {
            if (!DestroyableSingleton<TutorialManager>.InstanceExists && __instance.AllTimersExpired())
            {
                CheckGameEndPatch.EndGame(VictoryType.CrewmateVote);
                return false;
            }
            return CheckGameEndPatch.HandleGameEndCheck(true);
        }
        catch (Exception ex)
        {
            Logger.Error($"ゲーム終了チェック中にエラーが発生: {ex}");
            return true; // エラー時はバニラの処理に任せる
        }
    }
}
[HarmonyPatch(typeof(LogicGameFlowNormal), nameof(LogicGameFlowNormal.CheckEndCriteria))]
public static class CheckGameEndPatch
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(0.15);
    private static float _nextCheckTime;
    public static bool CouldCheckEndGame = true;
    // 最後のインポスターが追放されても、交換先に役職が移るまで人数は未確定。
    internal static bool CanEvaluateVictory => CouldCheckEndGame && !MoiraMeetingAbility.HasPendingRoleTransfer;
    internal static bool IsEnding => EndGamer.HasPendingWin || EndGameManagerSetUpPatch.ResultFinalized;

    internal static void ResetForMatch()
    {
        _nextCheckTime = 0f;
        CouldCheckEndGame = true;
        EndGameManagerSetUpPatch.ResetResult();
        EndGamer.ResetPendingWin();
    }

    public static bool Prefix()
    {
        CheckNormalGame(beforeMeeting: false);
        return false;
    }

    internal static void CheckNormalGame(bool beforeMeeting)
    {
        if (!CanEvaluateVictory || IsEnding) return;
        try
        {
            if (beforeMeeting)
            {
                if (GameData.Instance == null) return;
                GameData.Instance.RecomputeTaskCounts();
                if (GameSettingOptions.DisableTaskWin || !GameState.AreCrewTasksComplete()) return;
                // 定期判定の待ち時間中でも会議開始前に通常の勝利優先度を適用する。
                _nextCheckTime = 0f;
            }
            HandleGameEndCheck(false);
        }
        catch (Exception ex)
        {
            Logger.Error($"ゲーム終了チェック中にエラーが発生: {ex}");
        }
    }

    public static bool HandleGameEndCheck(bool isHnS)
    {
        if (!CanEvaluateVictory || IsEnding) return false;
        if (CustomOptionManager.DebugMode && CustomOptionManager.DebugModeNoGameEnd)
        {
            SuperNewRoles.Events.PostMeetingSpawnTracker.ConfirmMeetingContinued();
            return false;
        }
        if (!ShouldCheckEndGame()) return false;

        using var gameState = new GameState();
        if (!gameState.IsValid) return false;

        // ModeManagerの勝利判定を最優先でチェック
        if (ModeManager.IsModeActive && ModeManager.CheckWinCondition())
        {
            return false; // ModeManagerが勝利処理を行うため、ここで終了
        }

        var victoryType = DetermineVictoryType(gameState, isHnS);
        if (victoryType == VictoryType.None)
            SuperNewRoles.Events.PostMeetingSpawnTracker.ConfirmMeetingContinued();
        if (!isHnS && TryResolveBlackHatHackerVictory(victoryType == VictoryType.None))
            return false;
        if (victoryType != VictoryType.None)
        {
            EndGame(victoryType);
            return false;
        }

        return false;
    }

    private static bool ShouldCheckEndGame()
    {
        if (Time.time < _nextCheckTime) return false;

        _nextCheckTime = Time.time + (float)CheckInterval.TotalSeconds;

        return GameData.Instance != null &&
               !DestroyableSingleton<TutorialManager>.InstanceExists;
    }

    private static VictoryType DetermineVictoryType(GameState state, bool isHnS)
    {
        if (!state.IsValid) return VictoryType.None;

        var victory = (isHnS ? null : DeterminePriorityVictory(state)) ??
                     DeterminePlayerBasedVictory(state, isHnS) ??
                     VictoryType.None;
        return victory;
    }

    internal static bool TryResolveBlackHatHackerVictory(bool gameContinues)
    {
        if (!AmongUsClient.Instance.AmHost || !CanEvaluateVictory || IsEnding || ShipStatus.Instance == null ||
            MeetingHud.Instance != null || ExileController.Instance != null)
            return false;

        var winner = ExPlayerControl.ExPlayerControls.FirstOrDefault(player =>
            EndGamer.CanWinWithRole(player) && player.GetAbility<BlackHatHackerAbility>()?.CanWin(gameContinues) == true);
        if (winner == null) return false;

        EndGamer.EndGame((GameOverReason)CustomGameOverReason.BlackHatHackerWin, WinType.SingleNeutral,
            [winner], BlackHatHacker.Instance.RoleColor, "BlackHatHacker");
        return IsEnding;
    }

    private static VictoryType? DeterminePriorityVictory(GameState state)
    {
        bool sabotage = state.IsSabotageActive();
        if (TryGetWinningLoversCouple(sabotage) != null)
            return VictoryType.LoversSolo;

        // サボタージュとタスク完了は他の勝利条件より優先
        // このメソッドは、サボタージュがアクティブであるか、すべてのタスクが完了しているかをチェックします。
        // これらの条件が満たされた場合、他の勝利条件よりも優先されます。
        if (sabotage)
            return VictoryType.ImpostorSabotage;

        if (IsTaskerWin())
            return VictoryType.TaskerTask;

        if (state.IsAllTasksCompleted() && !GameSettingOptions.DisableTaskWin)
            return VictoryType.CrewmateTask;

        return null;
    }

    private static bool IsTaskerWin()
    {
        return ExPlayerControl.ExPlayerControls.Any(player =>
            player != null &&
            player.Role == RoleId.Tasker &&
            player.IsAlive() &&
            player.IsTaskComplete());
    }
    private static VictoryType? DeterminePlayerBasedVictory(GameState state, bool isHnS)
    {
        var stats = new PlayerStatistics(isHnS);

        // インポスター勝利
        if (stats.IsImpostorDominating)
            return GameData.LastDeathReason == DeathReason.Kill
                ? VictoryType.ImpostorKill
                : VictoryType.ImpostorVote;

        // ジャッカル勝利
        if (stats.IsJackalDominating)
            return VictoryType.JackalDomination;

        // パブロフ勝利
        if (stats.IsPavlovsWin)
            return VictoryType.PavlovsWin;

        // 殺し屋勝利
        if (stats.IsHitmanDominating)
            return VictoryType.HitmanDomination;

        // クルーメイト勝利
        if (stats.IsCrewmateVictory)
            return VictoryType.CrewmateVote;

        // フクロウ勝利
        if (stats.IsOwlWin)
            return VictoryType.OwlWin;

        return null;
    }

    public static void EndGame(VictoryType victoryType)
    {
        if (IsEnding || !AmongUsClient.Instance.AmHost) return;

        var reason = MapVictoryTypeToGameOverReason(victoryType);
        (var winners, var color, var upperText) = GetEndGameData(victoryType);
        var winType = GetWinType(victoryType);

        EndGamer.EndGame(reason, winType, winners, color, upperText);
    }

    private static (HashSet<ExPlayerControl> winners, Color32 color, string upperText) GetEndGameData(VictoryType victoryType)
    {
        switch (victoryType)
        {
            case VictoryType.LoversSolo:
            {
                var loversCouple = TryGetWinningLoversCouple();
                if (loversCouple == null)
                    throw new ArgumentException($"Invalid lovers victory state: {victoryType}");
                return (loversCouple.lovers.Select(ability => ability.Player).ToHashSet(), Lovers.Instance.RoleColor, "Lovers");
            }
            case VictoryType.ImpostorKill:
            case VictoryType.ImpostorVote:
            case VictoryType.ImpostorSabotage:
                return (ExPlayerControl.ExPlayerControls.Where(player => player.IsImpostorWinTeam()).ToHashSet(), Palette.ImpostorRed, "ImpostorWin");
            case VictoryType.TaskerTask:
                return (ExPlayerControl.ExPlayerControls.Where(player => player.IsImpostorWinTeam()).ToHashSet(), Palette.ImpostorRed, "TaskerWinText");
            case VictoryType.CrewmateTask:
            case VictoryType.CrewmateVote:
                return (ExPlayerControl.ExPlayerControls.Where(player => player.IsCrewmateWin()).ToHashSet(), Palette.CrewmateBlue, "CrewmateWin");
            case VictoryType.JackalDomination:
                // Include Jackal, Sidekick, and Jackal-aligned friends in winners
                return (ExPlayerControl.ExPlayerControls.Where(player => player.IsJackalTeamWins()).ToHashSet(), Jackal.Instance.RoleColor, "Jackal");
            case VictoryType.PavlovsWin:
                return (ExPlayerControl.ExPlayerControls.Where(player => player.IsPavlovsTeam()).ToHashSet(), PavlovsDog.Instance.RoleColor, "Pavlovs");
            case VictoryType.OwlWin:
                return (ExPlayerControl.ExPlayerControls.Where(player => player.Role == RoleId.Owl).ToHashSet(), Owl.Instance.RoleColor, "Owl");
            case VictoryType.HitmanDomination:
                return (ExPlayerControl.ExPlayerControls.Where(player => player.Role == RoleId.Hitman && player.IsAlive()).ToHashSet(), Hitman.Instance.RoleColor, "Hitman");
            default:
                throw new ArgumentException($"Invalid victory type: {victoryType}");
        }
    }

    private static GameOverReason MapVictoryTypeToGameOverReason(VictoryType victoryType) => victoryType switch
    {
        VictoryType.LoversSolo => (GameOverReason)CustomGameOverReason.LoversWin,
        VictoryType.ImpostorKill => GameOverReason.ImpostorsByKill,
        VictoryType.ImpostorVote => GameOverReason.ImpostorsByVote,
        VictoryType.ImpostorSabotage => GameOverReason.ImpostorsBySabotage,
        VictoryType.TaskerTask => (GameOverReason)CustomGameOverReason.TaskerWin,
        VictoryType.CrewmateTask => GameOverReason.CrewmatesByTask,
        VictoryType.CrewmateVote => GameOverReason.CrewmatesByVote,
        VictoryType.JackalDomination => (GameOverReason)CustomGameOverReason.JackalWin,
        VictoryType.PavlovsWin => (GameOverReason)CustomGameOverReason.PavlovsWin,
        VictoryType.OwlWin => (GameOverReason)CustomGameOverReason.OwlWin,
        VictoryType.HitmanDomination => (GameOverReason)CustomGameOverReason.HitmanWin,
        _ => throw new ArgumentException($"無効な勝利タイプ: {victoryType}")
    };

    private static WinType GetWinType(VictoryType victoryType) => victoryType switch
    {
        VictoryType.LoversSolo => WinType.SingleNeutral,
        _ => WinType.Default
    };

    internal static LoversCouple TryGetWinningLoversCouple()
    {
        using var state = new GameState();
        return TryGetWinningLoversCouple(state.IsSabotageActive());
    }

    private static LoversCouple TryGetWinningLoversCouple(bool sabotage)
    {
        return ExPlayerControl.ExPlayerControls
            .Where(player => player != null && player.IsAlive() && player.IsLovers())
            .Select(player => player.GetAbility<LoversAbility>()?.couple)
            .Where(couple => couple != null)
            .Distinct()
            .FirstOrDefault(couple => couple.CanSoloWin() &&
                (!sabotage || couple.lovers.All(lover => lover.Player.IsImpostor())));
    }
}

public sealed class GameState : IDisposable
{
    private readonly ShipStatus _shipStatus;
    private bool _disposed;

    public bool IsValid => !_disposed && _shipStatus != null && _shipStatus.Systems != null;

    public GameState()
    {
        _shipStatus = ShipStatus.Instance;
    }

    public bool IsSabotageActive() =>
        IsValid && (IsSabotageActiveOfType(SabotageSystemType.LifeSupport) ||
                   IsSabotageActiveOfType(SabotageSystemType.Critical));

    public bool IsAllTasksCompleted() => AreCrewTasksComplete();

    internal static bool AreCrewTasksComplete() =>
        GameData.Instance != null && GameData.Instance.TotalTasks > 0 &&
        GameData.Instance.TotalTasks <= GameData.Instance.CompletedTasks;

    private bool IsSabotageActiveOfType(SabotageSystemType type)
    {
        return type switch
        {
            SabotageSystemType.LifeSupport => CheckLifeSupportSabotage(),
            SabotageSystemType.Critical => CheckCriticalSabotage(),
            _ => false
        };
    }

    private bool CheckLifeSupportSabotage()
    {
        if (!_shipStatus.Systems.ContainsKey(SystemTypes.LifeSupp)) return false;

        var lifeSupp = _shipStatus.Systems[SystemTypes.LifeSupp].TryCast<LifeSuppSystemType>();
        return lifeSupp != null && lifeSupp.Countdown < 0f;
    }

    private bool CheckCriticalSabotage()
    {
        var systemTypes = new[] { SystemTypes.HeliSabotage, SystemTypes.Laboratory, SystemTypes.Reactor };
        return systemTypes.Any(type => IsCriticalSystemSabotaged(type));
    }

    private bool IsCriticalSystemSabotaged(SystemTypes type)
    {
        if (!_shipStatus.Systems.ContainsKey(type)) return false;

        var system = _shipStatus.Systems[type].TryCast<ICriticalSabotage>();
        return system != null && system.Countdown < 0f;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }
}

public class PlayerStatistics
{
    public int TeamImpostorsAlive { get; }
    public int CrewAlive { get; }
    public int TotalAlive { get; }
    public int TeamJackalAlive { get; }
    public int PavlovsDogAlive { get; }
    public int PavlovsOwnerAlive { get; }
    public bool PavlovsOwnerRemaining { get; }
    public int TeamPavlovsAlive { get; }
    public int TotalKiller { get; }
    public int ArsonistAlive { get; }
    public int OwlAlive { get; }
    public int HitmanAlive { get; }

    public bool IsKillerExist => TotalKiller > 0 || PavlovsOwnerRemaining;
    public bool IsImpostorDominating { get; }
    public bool IsJackalDominating { get; }
    public bool IsPavlovsWin { get; }
    public bool IsHitmanDominating { get; }
    public bool IsCrewmateVictory => !IsKillerExist;
    public bool IsOwlWin => IsKillerWin(OwlAlive) && OwlAlive == 1;
    private bool isHnS;

    public PlayerStatistics(bool isHnS)
    {
        this.isHnS = isHnS;
        int teamImpostorsAlive = 0, crewAlive = 0, totalAlive = 0;
        int teamJackalAlive = 0, jackalRoleAlive = 0;
        int pavlovsDogAlive = 0, pavlovsOwnerAlive = 0, pavlovsOwnerRemaining = 0;
        int arsonistAlive = 0, owlAlive = 0, hitmanAlive = 0, totalKiller = 0;
        bool hasLoversImpostorTeam = false, hasLoversJackalTeam = false, hasLoversPavlovsTeam = false;
        bool isLoversBlock = Lovers.LoversWinType is LoversWinType.Normal or LoversWinType.Single;

        var players = ExPlayerControl.ExPlayerControls;
        foreach (var player in players)
        {
            if (player == null || player.IsDead()) continue;
            if (player.Role != RoleId.OrientalShaman)
                totalAlive++;

            bool countsAsImpostor = player.IsImpostor() || (isHnS && player.IsMadRoles());
            bool countsAsJackal = player.IsJackalTeam();
            if (player.IsCrewmate()) crewAlive++;
            if (countsAsJackal) teamJackalAlive++;
            if (player.IsJackal()) jackalRoleAlive++;
            if (player.IsPavlovsDog()) pavlovsDogAlive++;
            if (player.Role == RoleId.PavlovsOwner)
            {
                pavlovsOwnerAlive++;
                var ability = player.GetAbility<PavlovsOwnerAbility>();
                if (ability != null && ability.HasRemainingDogCount()) pavlovsOwnerRemaining++;
            }
            if (player.Role == RoleId.Arsonist) arsonistAlive++;
            if (player.Role == RoleId.Owl) owlAlive++;
            if (player.Role == RoleId.Hitman) hitmanAlive++;
            if (player.Role != RoleId.VampireDependent && (player.IsNonCrewKiller() || countsAsJackal)) totalKiller++;

            // 覚醒直前のマッドキラーを昇格済みとして計上する。
            // FixedUpdate より先に試合終了チェックが走るタイミングバグへの対処。
            // HnS では IsMadRoles() で既に teamImpostorsAlive に含まれるため二重計上を避ける。
            if (!isHnS && player.Role == RoleId.MadKiller && !player.IsImpostor())
            {
                var mkAbility = player.GetAbility<MadKillerAbility>();
                if (mkAbility != null && !mkAbility.IsAwakened && mkAbility.TryGetOwnerPlayer(out var ownerPlayer))
                {
                    if (ownerPlayer == null || ownerPlayer.IsDead() || ownerPlayer.Role != RoleId.SideKiller)
                    {
                        countsAsImpostor = true;
                        totalKiller++;
                    }
                }
            }
            
            if (countsAsImpostor) teamImpostorsAlive++;
            if (isLoversBlock && player.IsLovers() &&
                player.GetAbility<LoversAbility>()?.couple?.lovers.Any(lover =>
                    lover?.Player != null && lover.Player != player && lover.Player.IsAlive()) == true)
            {
                if (countsAsImpostor) hasLoversImpostorTeam = true;
                if (countsAsJackal) hasLoversJackalTeam = true;
                if (player.IsPavlovsTeam()) hasLoversPavlovsTeam = true;
            }
        }

        TeamImpostorsAlive = teamImpostorsAlive;
        CrewAlive = crewAlive;
        TeamJackalAlive = teamJackalAlive;
        PavlovsDogAlive = pavlovsDogAlive;
        PavlovsOwnerAlive = pavlovsOwnerAlive;
        PavlovsOwnerRemaining = pavlovsOwnerRemaining > 0 && pavlovsDogAlive <= 0;
        TeamPavlovsAlive = pavlovsDogAlive > 0
            ? pavlovsDogAlive + pavlovsOwnerAlive
            : pavlovsOwnerRemaining;
        ArsonistAlive = arsonistAlive;
        OwlAlive = owlAlive;
        HitmanAlive = hitmanAlive;
        TotalAlive = totalAlive;
        TotalKiller = totalKiller;

        bool impostorWin = IsKillerWin(teamImpostorsAlive);
        bool jackalWin = IsKillerWin(teamJackalAlive);
        // オーナーはキラーではないため、キラーの数判定に含めない
        bool pavlovWin = IsKillerWin(TeamPavlovsAlive, PavlovsOwnerAlive);
        // 殺し屋はそれぞれ独立した陣営なので、他の殺し屋は人数勝利を阻止する。
        bool hitmanWin = hitmanAlive == 1 && IsKillerWin(1);

        if (isLoversBlock && impostorWin && hasLoversImpostorTeam)
        {
            Logger.Info("Lovers追加勝利判定（Impostor）: ラバーズを含むため勝利取消");
            impostorWin = false;
        }
        if (isLoversBlock && jackalWin && hasLoversJackalTeam)
        {
            Logger.Info("Lovers追加勝利判定（Jackal）: ラバーズを含むため勝利取消");
            jackalWin = false;
        }
        if (isLoversBlock && pavlovWin && TeamPavlovsAlive > 1 && hasLoversPavlovsTeam)
        {
            Logger.Info("Lovers追加勝利判定（Pavlovs）: ラバーズを含むため勝利取消");
            pavlovWin = false;
        }
        IsImpostorDominating = impostorWin;
        IsJackalDominating = jackalWin;
        IsPavlovsWin = pavlovWin;
        IsHitmanDominating = hitmanWin;
    }

    private bool IsKillerWin(int teamAlive, int nonKillerAlive = 0)
    {
        return isHnS ? teamAlive >= TotalAlive : (teamAlive >= TotalAlive - teamAlive)
            && TotalKiller <= (teamAlive - nonKillerAlive)
            && teamAlive != 0
            && !(PavlovsDogAlive <= 0 && TeamPavlovsAlive > 0)
            && !PavlovsOwnerRemaining;
    }
}
