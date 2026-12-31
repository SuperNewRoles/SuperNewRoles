using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Modifiers;
using SuperNewRoles.Roles.Neutral;
using UnityEngine;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Roles.Ability;

namespace SuperNewRoles.Modules;

public enum WinType
{
    // クルーとかの普通のやつ
    Default,
    // 単独勝利
    SingleNeutral,
    // 乗っ取り勝利
    Hijackers,
    // ノー勝者
    NoWinner,
    SpecialImpostor
}
public static class EndGamer
{
    private sealed record PendingWin(CustomGameOverReason Reason, HashSet<ExPlayerControl> Winners, Color32 Color, string Title, string Text);
    private static PendingWin pendingWin;
    private static LateTask pendingResolution;
    private static bool pendingImpostorWin;
    internal static bool HasPendingWin => pendingWin != null || pendingImpostorWin;

    internal static void ResetPendingWin()
    {
        pendingResolution?.Cancel();
        pendingResolution = null;
        pendingWin = null;
        pendingImpostorWin = false;
    }

    private static int CompetingWinPriority(CustomGameOverReason reason) => reason switch
    {
        CustomGameOverReason.TeruteruWin => 1,
        CustomGameOverReason.FalseChargesWin => 2,
        CustomGameOverReason.LoversBreakerWin => 4,
        CustomGameOverReason.HitmanWin => 5,
        _ => 0
    };

    private static void QueueCompetingWin(CustomGameOverReason reason, ExPlayerControl[] winners, Color32 color, string title, string text)
    {
        if (pendingWin == null || CompetingWinPriority(reason) < CompetingWinPriority(pendingWin.Reason))
            pendingWin = new PendingWin(reason, winners.ToHashSet(), color, title, text);
        else if (reason == pendingWin.Reason && reason != CustomGameOverReason.HitmanWin)
            pendingWin.Winners.UnionWith(winners);

        pendingResolution ??= new LateTask(ResolveCompetingWin, 0f, nameof(ResolveCompetingWin));
    }

    private static void ResolveCompetingWin()
    {
        var candidate = pendingWin;
        pendingResolution = null;
        if (!HasPendingWin || AmongUsClient.Instance == null || !AmongUsClient.Instance.AmHost ||
            AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Started)
        {
            ResetPendingWin();
            return;
        }
        if (!CheckGameEndPatch.CanEvaluateVictory)
        {
            pendingResolution = new LateTask(ResolveCompetingWin, 0.1f, nameof(ResolveCompetingWin), log: false);
            return;
        }

        bool specialImpostorWin = pendingImpostorWin;
        pendingWin = null;
        pendingImpostorWin = false;
        if (specialImpostorWin)
        {
            if (ShipStatus.Instance != null)
                ShipStatus.Instance.enabled = false;
            var impostorWinners = ExPlayerControl.ExPlayerControls.Where(player => player.IsImpostorWinTeam()).ToHashSet();
            EndGame(GameOverReason.ImpostorsByKill, WinType.SpecialImpostor, impostorWinners, Palette.ImpostorRed, "ImpostorWin");
            return;
        }
        if (CheckGameEndPatch.TryResolveBlackHatHackerVictory(gameContinues: false)) return;
        if (candidate == null) return;
        if (CompetingWinPriority(candidate.Reason) > 3 && CheckGameEndPatch.TryGetWinningLoversCouple() != null)
        {
            CheckGameEndPatch.EndGame(VictoryType.LoversSolo);
            return;
        }

        if (ShipStatus.Instance != null)
            ShipStatus.Instance.enabled = false;
        EndGame((GameOverReason)candidate.Reason, WinType.SingleNeutral, candidate.Winners, candidate.Color, candidate.Title, candidate.Text);
    }
    /*
    public static void EndGame(GameOverReason reason)
    {
        List<ExPlayerControl> winners = new();
        Color32 color = Color.white;
        string upperText = null;
        switch (reason)
        {
            case GameOverReason.ImpostorsByKill:
            case GameOverReason.ImpostorsByVote:
            case GameOverReason.ImpostorsBySabotage:
                winners = ExPlayerControl.ExPlayerControls.Where(x => x.IsImpostorWinTeam()).ToList();
                color = Palette.ImpostorRed;
                upperText = "ImpostorWin";
                break;
            case GameOverReason.CrewmatesByTask:
            case GameOverReason.CrewmatesByVote:
                winners = ExPlayerControl.ExPlayerControls.Where(x => x.IsCrewmate()).ToList();
                color = Palette.CrewmateBlue;
                upperText = "CrewmateWin";
                break;
        }
        EndGame(reason, winners, color, upperText);
    }*/
    public static void EndGame(GameOverReason reason, WinType winType, HashSet<ExPlayerControl> winners, Color32 color, string upperText, string winText = null)
    {
        // 終了演出中に別の勝利条件が成立しても、生死や勝者を再同期しない。
        if (EndGameManagerSetUpPatch.ResultFinalized) return;
        if (CustomOptionManager.DebugMode && CustomOptionManager.DebugModeNoGameEnd && reason != (GameOverReason)CustomGameOverReason.Haison)
        {
            Logger.Info("EndGame called but skipped due to DebugModeNoGameEnd. reason: " + reason);
            return;
        }
        HashSet<string> addWinners = new();

        // サボタージュ勝ちの時はインポスター以外死んだ判定で判定していく
        if (reason == GameOverReason.ImpostorsBySabotage)
        {
            foreach (ExPlayerControl player in ExPlayerControl.ExPlayerControls)
            {
                if (!player.IsImpostorWinTeam())
                    player.Data.IsDead = true;
            }
        }

        if (winType != WinType.NoWinner)
        {
            if (winType is not (WinType.SingleNeutral or WinType.SpecialImpostor) &&
                reason != (GameOverReason)CustomGameOverReason.LoversWin)
                UpdateHijackers(ref reason, ref winners, ref color, ref upperText, ref winText, ref winType);
            if (SchrodingersCatAbility.GetWinningFaction(reason) is { } winningFaction)
            {
                foreach (var player in ExPlayerControl.ExPlayerControls)
                {
                    if (player.GetAbility<SchrodingersCatAbility>() is not { } cat) continue;
                    if (cat.WinsWith(winningFaction))
                        winners.Add(player);
                    else
                        winners.Remove(player);
                }
            }
            if (reason != (GameOverReason)CustomGameOverReason.LoversWin &&
                reason != (GameOverReason)CustomGameOverReason.Haison)
            {
                // 未所属の猫も、ここからラバーズの共勝利で勝者に加われる。
                winners.RemoveWhere(player => player.GetAbility<SchrodingersCatAbility>()?.CurrentTeam ==
                    SchrodingersCatTeam.SchrodingersCat);
            }
            UpdateAdditionalWinners(ref winners, out addWinners, ref winText,
                winType is not (WinType.SingleNeutral or WinType.SpecialImpostor) && reason != GameOverReason.ImpostorsBySabotage,
                reason == (GameOverReason)CustomGameOverReason.LoversWin);
        }
        if (winType == WinType.NoWinner && reason != (GameOverReason)CustomGameOverReason.Haison)
        {
            winners.RemoveWhere(player => player.GetAbility<SchrodingersCatAbility>() != null);
        }
        Logger.Info("----------- Finished EndGame Start -----------");
        Logger.Info("reason: " + reason);
        Logger.Info("winners: " + winners.Count);
        Logger.Info("color: " + color);
        Logger.Info("upperText: " + upperText);
        Logger.Info("winText: " + winText);
        Logger.Info("----------- Finished EndGame End -----------");
        RpcSyncAlive(ExPlayerControl.ExPlayerControls.ToDictionary(x => x.PlayerId, x => x.IsDead()));
        string resolvedWinText = winText;
        // 単独勝利の場合、三人称単数になるので「wins」にする
        if (winType == WinType.SingleNeutral
            && winners.Count == 1
            && reason != (GameOverReason)CustomGameOverReason.LoversWin
            && (string.IsNullOrEmpty(resolvedWinText) || resolvedWinText == "WinText"))
        {
            resolvedWinText = "SingleNeutralWinText";
        }
        resolvedWinText ??= "WinText";
        EndGameManagerSetUpPatch.RpcEndGameWithCondition(reason, winners.Select(x => x.PlayerId).ToList(), upperText ?? reason.ToString(), addWinners.Select(x => x.ToString()).ToHashSet().ToList(), color, false, resolvedWinText);
    }
    public static void RpcHaison()
    {
        EndGameManagerSetUpPatch.RpcEndGameWithCondition((GameOverReason)CustomGameOverReason.Haison, ExPlayerControl.ExPlayerControls.Select(x => x.PlayerId).ToList(), "廃 of the 村", [], Color.white, true);
    }
    [CustomRPC]
    public static void RpcSyncAlive(Dictionary<byte, bool> dead)
    {
        if (EndGameManagerSetUpPatch.ResultFinalized) return;
        foreach (ExPlayerControl player in ExPlayerControl.ExPlayerControls)
        {
            if (dead.TryGetValue(player.PlayerId, out bool isDead))
                player.Data.IsDead = isDead;
        }
    }
    [CustomRPC]
    public static void RpcEndGameWithWinner(CustomGameOverReason reason, WinType winType, ExPlayerControl[] winners, Color32 color, string upperText, string winText = "")
    {
        if (CustomOptionManager.DebugMode && CustomOptionManager.DebugModeNoGameEnd)
            return;
        if (winType == WinType.SingleNeutral && reason != CustomGameOverReason.LoversWin)
        {
            winners = winners.Where(CanWinWithRole).ToArray();
            if (winners.Length == 0) return;
        }
        if (winType == WinType.SingleNeutral && CompetingWinPriority(reason) != 0)
        {
            if (AmongUsClient.Instance.AmHost)
                QueueCompetingWin(reason, winners, color, upperText, string.IsNullOrEmpty(winText) ? null : winText);
            return;
        }
        if (ShipStatus.Instance != null)
            ShipStatus.Instance.enabled = false;
        if (!AmongUsClient.Instance.AmHost) return;
        EndGame((GameOverReason)reason, winType, winners.ToHashSet(), color, upperText, string.IsNullOrEmpty(winText) || winText == "" ? null : winText);
    }
    [CustomRPC]
    public static void RpcEndGameImpostorWin()
    {
        if (!AmongUsClient.Instance.AmHost) return;
        EndGameImpostorWin();
    }
    public static void EndGameImpostorWin()
    {
        if (!AmongUsClient.Instance.AmHost || (CustomOptionManager.DebugMode && CustomOptionManager.DebugModeNoGameEnd)) return;
        pendingImpostorWin = true;
        pendingResolution ??= new LateTask(ResolveCompetingWin, 0f, nameof(ResolveCompetingWin));
    }
    private static bool IsConnectedAlive(ExPlayerControl player)
        => player?.Data != null && !player.Data.Disconnected && player.IsAlive();

    internal static bool CanWinWithRole(ExPlayerControl player)
        => player != null && (Lovers.LoversWinType != LoversWinType.Single || !player.IsLovers());

    private static void UpdateHijackers(ref GameOverReason reason, ref HashSet<ExPlayerControl> winners, ref Color32 color, ref string upperText, ref string winText, ref WinType winType)
    {
        if (reason == GameOverReason.ImpostorsBySabotage ||
            (GameSettingOptions.DisableHijackTaskWin && reason == GameOverReason.CrewmatesByTask))
            return;

        var alivePlayers = ExPlayerControl.ExPlayerControls.Where(IsConnectedAlive).ToArray();
        var players = alivePlayers.Where(CanWinWithRole).ToArray();
        (CustomGameOverReason Reason, Color32 Color, WinType Type, string Text)? result = null;
        var winningTitles = new List<string>();
        var candidates = new HashSet<ExPlayerControl>();
        var frankensteins = players.Where(p => p.Role == RoleId.Frankenstein &&
            p.GetAbility<FrankensteinAbility>() is { RemainingKillsToWin: <= 0 }).ToArray();
        var moiras = players.Where(p => p.Role == RoleId.Moira &&
            p.GetAbility<MoiraMeetingAbility>() is { HasCount: false }).ToArray();
        var allKillerDead = alivePlayers.All(p => !p.IsNonCrewKiller() && !p.IsJackalTeam());
        foreach (var team in TheThreeLittlePigs.Teams)
        {
            if (team == null || team.Count != 3) continue;
            var members = team.Select(id => ExPlayerControl.ById(id)).ToArray();
            if (!members.All(p => p != null && p.Data != null && !p.Data.Disconnected && TheThreeLittlePigs.IsLittlePig(p)))
                continue;
            if (members.All(IsConnectedAlive) || (allKillerDead && members.Any(IsConnectedAlive)))
                candidates.UnionWith(members.Where(CanWinWithRole));
        }
        bool pigsWin = candidates.Count != 0;
        if (pigsWin || frankensteins.Length != 0 || moiras.Length != 0)
        {
            candidates.UnionWith(frankensteins);
            candidates.UnionWith(moiras);
            if (frankensteins.Length != 0)
                SetResult(CustomGameOverReason.FrankensteinWin, Frankenstein.Instance.RoleColor, "Frankenstein", WinType.SingleNeutral);
            if (moiras.Length != 0)
                SetResult(CustomGameOverReason.MoiraWin, Moira.Instance.RoleColor, "Moira", WinType.SingleNeutral);
            if (pigsWin)
                SetResult(CustomGameOverReason.TheThreeLittlePigsWin, TheThreeLittlePigs.Instance.RoleColor, "TheThreeLittlePigs", WinType.SingleNeutral);
        }
        else
        {

            if (Tuna.EnableTunaSoloWin)
            {
                candidates.UnionWith(players.Where(p => p.Role == RoleId.Tuna));
                SetResultIfFirst(RoleId.Tuna, CustomGameOverReason.TunaWin, Tuna.Instance.RoleColor, "Tuna");
            }
            if (!Spelunker.SpelunkerIsAdditionalWin)
            {
                candidates.UnionWith(players.Where(p => p.Role == RoleId.Spelunker));
                SetResultIfFirst(RoleId.Spelunker, CustomGameOverReason.SpelunkerWin, Spelunker.Instance.RoleColor, "Spelunker");
            }
            foreach (var player in players)
            {
                if (player.Role != RoleId.OrientalShaman ||
                    (OrientalShaman.OrientalShamanNeededTaskComplete && !player.IsTaskComplete()) ||
                    !player.TryGetAbility<OrientalShamanAbility>(out var ability))
                    continue;
                candidates.Add(player);
                if (ability._servant?.Player is { Role: RoleId.ShermansServant } servant && CanWinWithRole(servant))
                    candidates.Add(servant);
                SetResultIfFirst(RoleId.OrientalShaman, CustomGameOverReason.OrientalShamanWin, OrientalShaman.Instance.RoleColor, "OrientalShaman");
            }
            if (candidates.Count == 0)
            {
                candidates.UnionWith(players.Where(p => p.Role == RoleId.God &&
                    (!God.GodNeededTask || p.IsTaskComplete())));
                if (candidates.Count != 0)
                    SetResult(CustomGameOverReason.GodWin, God.Instance.RoleColor, "God", text: "GodDescends");
            }
        }

        if (result is { } resolved)
        {
            reason = (GameOverReason)resolved.Reason;
            winners = candidates;
            color = resolved.Color;
            upperText = string.Join("\n", winningTitles);
            winText = resolved.Text;
            winType = resolved.Type;
        }

        void SetResultIfFirst(RoleId role, CustomGameOverReason winningReason, Color32 winningColor, string title)
        {
            if (candidates.Any(player => player.Role == role))
                SetResult(winningReason, winningColor, title);
        }
        void SetResult(CustomGameOverReason winningReason, Color32 winningColor, string title, WinType type = WinType.Hijackers, string text = null)
        {
            result ??= (winningReason, winningColor, type, text);
            if (!winningTitles.Contains(title))
                winningTitles.Add(title);
        }
    }

    internal static bool CompletesCupidPair(byte? first, byte? second, byte winnerId, HashSet<byte> livingWinners)
    {
        if (!first.HasValue || !second.HasValue || first == second) return false;
        return (winnerId == first || winnerId == second) &&
               livingWinners.Contains(first.Value) && livingWinners.Contains(second.Value);
    }

    private static void UpdateAdditionalWinners(ref HashSet<ExPlayerControl> winners, out HashSet<string> addWinners, ref string winText, bool allowSurvivalAdditions, bool loversSoloWin)
    {
        addWinners = new();
        bool loversMustWinAsPair = Lovers.LoversWinType == LoversWinType.Single;
        bool shareLoversWin = Lovers.LoversWinType == LoversWinType.Shared;
        if (loversMustWinAsPair && !loversSoloWin)
            winners.RemoveWhere(player => player.IsLovers());

        if (allowSurvivalAdditions)
        {
            foreach (var player in ExPlayerControl.ExPlayerControls.Where(IsConnectedAlive))
            {
                if (loversMustWinAsPair && player.IsLovers()) continue;
                if (player.Role == RoleId.Opportunist ||
                    (player.Role == RoleId.Tuna && !Tuna.EnableTunaSoloWin) ||
                    (player.Role == RoleId.Spelunker && Spelunker.SpelunkerIsAdditionalWin))
                {
                    if (winners.Add(player))
                        addWinners.Add(player.Role.ToString());
                }
            }
        }

        // 追加勝者も恋人・就職先になり得るため、新しく加わった勝者も処理する。
        var pending = new Queue<ExPlayerControl>(winners);
        var livingWinners = new HashSet<byte>();
        while (pending.TryDequeue(out var winner))
        {
            // 共勝利で後から加わる相方も、キューから取り出した時点で生存を確認する。
            bool winnerAlive = IsConnectedAlive(winner);
            if (winnerAlive) livingWinners.Add(winner.PlayerId);
            if (shareLoversWin && winnerAlive &&
                winner.GetAbility<LoversAbility>()?.couple is { } couple)
            {
                foreach (var lover in couple.lovers)
                {
                    if (IsConnectedAlive(lover.Player) && winners.Add(lover.Player))
                        pending.Enqueue(lover.Player);
                }
            }

            foreach (var player in ExPlayerControl.ExPlayerControls)
            {
                if (player.Data == null || player.Data.Disconnected || (loversMustWinAsPair && player.IsLovers())) continue;
                bool qualifies = player.Role switch
                {
                    RoleId.Cupid => winnerAlive && player.GetAbility<CupidAbility>() is { } cupid &&
                        CompletesCupidPair(cupid.Lovers1, cupid.Lovers2, winner.PlayerId, livingWinners),
                    RoleId.PartTimer => player.GetAbility<PartTimerAbility>() is { } partTimer &&
                        partTimer.Employer == winner &&
                        (!partTimer._data.needAliveToWin || IsConnectedAlive(player)),
                    _ => false
                };
                if (!qualifies) continue;
                addWinners.Add(player.Role.ToString());
                if (winners.Add(player))
                    pending.Enqueue(player);
            }
        }
        if (addWinners.Count != 0)
            winText = null;
    }
}
