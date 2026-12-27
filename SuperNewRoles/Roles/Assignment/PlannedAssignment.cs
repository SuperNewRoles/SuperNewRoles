using System;
using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Assignment;
using SuperNewRoles.Roles.Modifiers;
using Team = SuperNewRoles.Roles.AssignedTeamType;
using Fairness = SuperNewRoles.Roles.RoleAssignmentFairnessRuntime;

namespace SuperNewRoles.Roles;

public static partial class AssignRoles
{
    private static readonly Dictionary<byte, IReadOnlyList<byte>> AssignmentSets = new();
    internal static void ClearAssignmentSets() => AssignmentSets.Clear();
    internal static IReadOnlyList<byte> GetAssignmentSet(byte playerId) =>
        AssignmentSets.TryGetValue(playerId, out var members) ? members : Array.Empty<byte>();

    [CustomRPC]
    private static void RpcRegisterAssignmentSet(List<byte> players)
    {
        if (players == null || players.Count < 2 || players.Distinct().Count() != players.Count ||
            players.Any(AssignmentSets.ContainsKey)) return;
        var members = new List<byte>(players).AsReadOnly();
        foreach (byte id in players) AssignmentSets[id] = members;
    }

    private static List<PlayerControl> ConnectedPlayers() => PlayerControl.AllPlayerControls.ToArray()
        .Where(p => p != null && p.Data != null && !p.Data.Disconnected && !p.Data.IsDead).ToList();

    internal static bool AssignPlannedRoles() => AssignmentTransaction.Run(
        PrepareAssignment,
        reason =>
        {
            Logger.Warning($"新配役の仮抽選を破棄: {reason}");
            if (Fairness.MustStopAfterRoleRpcFailure) Fairness.AbortAssignment(reason, null);
        },
        () =>
        {
            foreach (var player in ConnectedPlayers())
                AssignRole(player, player.Data.Role?.IsImpostor == true ? RoleId.Impostor : RoleId.Crewmate);
        });

    private static Action PrepareAssignment()
    {
        var players = ConnectedPlayers();
        if (players.Count == 0 || players.Any(p => p.Data.Role == null)) return null;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        // シードだけを共通乱数から取得し、ログの値で同じ仮抽選を再現できるようにする。
        int seed = ModHelpers.GetRandomInt(int.MaxValue - 1);
        var random = new Random(seed);
        var impostors = players.Where(p => p.Data.Role.IsSimpleRole && p.Data.Role.IsImpostor).ToList();
        var crew = players.Where(p => p.Data.Role.IsSimpleRole && !p.Data.Role.IsImpostor).ToList();
        var fixedPlayers = players.Where(p => !p.Data.Role.IsSimpleRole).ToList();
        int fixedImpostors = fixedPlayers.Count(p => p.Data.Role.IsImpostor);
        var draws = RollModifiers(random, impostors.Count + fixedImpostors);
        RoleOptionManager.TryGetModifierRoleOption(ModifierRoleId.Lovers, out var loversOption);
        var pairRolls = Enumerable.Range(0, Math.Min(players.Count / 2, Lovers.LoversMaxCoupleCount))
            .Where(_ => random.Next(100) < Lovers.LoversSpawnChance).ToArray();
        var lovers = new ModifierDraw(ModifierRoleId.Lovers, pairRolls.Length,
            slot => slot.Role is not (RoleId.Cupid or RoleId.Truelover or RoleId.LoversBreaker) &&
                (slot.Team != Team.Impostor || Lovers.LoversIncludeImpostorsInSelection) &&
                (slot.Team != Team.Neutral || Lovers.LoversIncludeThirdTeamInSelection) &&
                !IsRoleFilteredByAssignFilter(slot.Role, loversOption?.AssignFilterList) &&
                !Lovers.Instance.DoNotAssignRoles.Contains(slot.Role), pairRolls);
        var limits = RoleOptionManager.ExclusivitySettings
            .Select(x => new AssignmentLimit(x.MaxAssign, x.Roles.ToHashSet())).ToList();
        var tickets = BuildTickets(lovers.Count > 0);
        int plannerSeed = random.Next();
        random = new Random(plannerSeed);
        Logger.Info($"新配役 seed={seed}, plannerSeed={plannerSeed}, map={GameOptionsManager.Instance.CurrentGameOptions.MapId}, " +
            $"players={string.Join(",", players.Select(p => $"{p.PlayerId}:{p.Data.Role.Role}"))}, fairness={Fairness.IsActive}, " +
            $"imp={impostors.Count}, crew={crew.Count}, fixedImp={fixedImpostors}, fixedCrew={fixedPlayers.Count - fixedImpostors}, " +
            $"caps(I/N/C)={MaxImpostors}/{MaxNeutrals}/{MaxCrews}, lovers={Lovers.LoversMaxCoupleCount}@{Lovers.LoversSpawnChance}%[{string.Join(",", pairRolls)}]");
        Logger.Info($"新配役 tickets={string.Join(", ", tickets.Select(t => $"{t.Id}:{t.Count}@{t.Chance}%"))}, " +
            $"limits={string.Join(", ", limits.Select(l => $"{l.Max}:[{string.Join("/", l.Roles)}]"))}");
        var slots = tickets.SelectMany(t => t.Members).Append(new AssignmentSlot(RoleId.Impostor, Team.Impostor))
            .Append(new AssignmentSlot(RoleId.Crewmate, Team.Crewmate)).Distinct().ToArray();
        foreach (var draw in draws.Append(lovers).Where(d => d.Count > 0))
            Logger.Info($"新配役 {draw.Id} x{draw.Count} eligible={string.Join(",", slots.Where(draw.Allows).Select(s => s.Role))}");
        var planner = new AssignmentPlanner(random, impostors.Count, crew.Count, fixedImpostors,
            fixedPlayers.Count - fixedImpostors, MaxImpostors, MaxNeutrals, MaxCrews,
            tickets, limits, draws, lovers);
        var plan = planner.Build();
        foreach (var id in plan.Cancelled)
            Logger.Info($"新配役: 成立条件を満たさない {id} を取り消して再抽選");
        Logger.Debug($"新配役: 当選モディファイア {draws.Sum(d => d.Count)} → 配布 {plan.Modifiers.Count}, ラバーズ {lovers.Count} → {plan.Couples.Count}組");

        // 配役が成立してから公平化の受取人抽選を行う。チーム内の順序もここで確定する。
        var recipients = new List<PlayerControl>();
        var teams = new Dictionary<int, ITeamRoleBase>();
        var sets = new List<List<byte>>();
        foreach (var group in plan.Groups)
        {
            if (CustomRoleManager.TryGetRoleById(group.Id, out var role) && role is ITeamRoleBase team)
            {
                var pool = group.Team == Team.Impostor ? impostors : crew;
                teams.Add(recipients.Count, team);
                if (!Fairness.TrySelectTeamRolePlayers(pool, team, out var selected, out var pending) ||
                    !Fairness.Record(pending))
                    selected = pool.OrderBy(_ => random.Next()).Take(team.TeamSize).ToList();
                recipients.AddRange(selected);
                pool.RemoveAll(candidate => selected.Any(player => player == candidate));
                continue;
            }
            int first = recipients.Count;
            foreach (var slot in group.Members)
            {
                var pool = slot.Team == Team.Impostor ? impostors : crew;
                if (!Fairness.TrySelectCustomRolePlayer(pool, slot.Role, out int index, out var pending) ||
                    !Fairness.Record(pending))
                    index = random.Next(pool.Count);
                recipients.Add(pool[index]);
                pool.RemoveAt(index);
            }
            if (group.Members.Length > 1)
                sets.Add(recipients.GetRange(first, group.Members.Length).Select(p => p.PlayerId).ToList());
        }
        recipients.AddRange(impostors.Concat(fixedPlayers.Where(p => p.Data.Role.IsImpostor)));
        recipients.AddRange(crew.Concat(fixedPlayers.Where(p => !p.Data.Role.IsImpostor)));
        var current = ConnectedPlayers();
        // IL2CPP の再列挙で管理ラッパーが変わるため、Unity の同一性比較を使う。
        if (current.Count != recipients.Count || recipients.Any(p => p == null || !current.Any(candidate => candidate == p)) ||
            recipients.Select(p => p.PlayerId).Distinct().Count() != recipients.Count ||
            recipients.Where((p, i) => p.Data.Role == null ||
                p.Data.Role.IsImpostor != (plan.Slots[i].Team == Team.Impostor) ||
                (!p.Data.Role.IsSimpleRole && plan.Slots[i].Role is not (RoleId.Impostor or RoleId.Crewmate))).Any())
            return null;

        return () => PublishAssignment(plan, recipients, teams, sets, timer);
    }

    private static void PublishAssignment(AssignmentPlan plan, List<PlayerControl> recipients,
        Dictionary<int, ITeamRoleBase> teams, List<List<byte>> sets, System.Diagnostics.Stopwatch timer)
    {
        // ここから先は RPC を送信するため、失敗時に別の配役で再試行しない。
        // OnSetRole からも自分のセットを参照できるよう、メンバー情報を先に同期する。
        foreach (var set in sets)
            RpcRegisterAssignmentSet(set);
        for (int i = 0; i < recipients.Count; i++)
        {
            if (teams.TryGetValue(i, out var team))
            {
                team.AssignTeam(recipients.GetRange(i, team.TeamSize));
                i += team.TeamSize - 1;
            }
            else
                AssignRole(recipients[i], plan.Slots[i].Role);
        }
        foreach (var (index, id) in plan.Modifiers)
            AssignModifier(recipients[index], id);
        LoversIndex = 0;
        foreach (var (first, second) in plan.Couples)
            RpcCustomSetLovers(recipients[first], recipients[second], LoversIndex, false);
        Logger.Info($"新配役完了 {timer.ElapsedMilliseconds}ms: " +
            string.Join(", ", recipients.Select((p, i) => $"{p.PlayerId}={plan.Slots[i].Role}+{((ExPlayerControl)p).ModifierRole}")));
    }

    private static List<AssignmentTicket> BuildTickets(bool rolledLovers)
    {
        var tickets = new List<AssignmentTicket>();
        var map = GameOptionsManager.Instance.CurrentGameOptions.MapId;
        var partners = CustomRoleManager.AllRoles.OfType<IAssignmentSet>()
            .SelectMany(set => set.Partners).Select(s => s.Role).ToHashSet();
        foreach (var option in RoleOptionManager.RoleOptions)
        {
            var id = option.RoleId;
            if (option.NumberOfCrews == 0 || option.Percentage < 10 || partners.Contains(id) ||
                !CustomRoleManager.TryGetRoleById(id, out var role) || role.HiddenOption ||
                (role.AvailableMaps.Length > 0 && !role.AvailableMaps.Any(m => (byte)m == map))) continue;
            var members = new List<AssignmentSlot>();
            if (role is ITeamRoleBase team)
            {
                if (team.TeamSize <= 0 || team.MemberRoleIds == null ||
                    (team.MemberRoleIds.Count != 1 && team.MemberRoleIds.Count != team.TeamSize))
                    continue;
                for (int i = 0; i < team.TeamSize; i++)
                    members.Add(new(team.MemberRoleIds[i % team.MemberRoleIds.Count], option.AssignTeam));
            }
            else
            {
                members.Add(new(id, option.AssignTeam));
                if (role is IAssignmentSet set)
                {
                    if (set.Partners.Count == 0) continue;
                    members.AddRange(set.Partners);
                }
            }
            var dependencies = new List<IAssignmentDependency>();
            if (role is IAssignmentDependency dependency) dependencies.Add(dependency);
            for (int i = 0; i < members.Count; i++)
            {
                var slot = members[i];
                var member = CustomRoleManager.GetRoleById(slot.Role);
                if (member == null || member is ITeamRoleBase || member.AssignedTeam != slot.Team ||
                    RoleReleaseLock.IsLocked(slot.Role) ||
                    (member.AvailableMaps.Length > 0 && !member.AvailableMaps.Any(m => (byte)m == map)))
                {
                    Logger.Warning($"新配役: メンバー {slot.Role} を配布できないため {id} を除外");
                    members.Clear();
                    break;
                }
                // フレンズも Jackal タグを持つため、第三陣営の本体だけを対象にする。
                members[i] = slot with { IsJackal = member.AssignedTeam == Team.Neutral && member.TeamTag == TeamTag.Jackal };
                if (slot.Role != id && member is IAssignmentDependency condition)
                    dependencies.Add(condition);
            }
            if (members.Count == 0) continue;
            Func<AssignmentPlan, bool> requirement = dependencies.Count == 0 ? null :
                plan => dependencies.All(d => d.IsSatisfied(plan));
            tickets.Add(new(id, option.AssignTeam, option.NumberOfCrews, option.Percentage, members.ToArray(), requirement));
        }
        if (!rolledLovers && !tickets.Any(t => t.Members.Any(m => m.Role is RoleId.Cupid or RoleId.Truelover)))
            tickets.RemoveAll(t => t.Id == RoleId.LoversBreaker);
        return tickets;
    }

    private static int Roll(Random random, int count, int chance) =>
        Enumerable.Range(0, count).Count(_ => random.Next(100) < chance);

    private static List<ModifierDraw> RollModifiers(Random random, int impostorCount)
    {
        var draws = new List<ModifierDraw>();
        foreach (var modifier in CustomRoleManager.AllModifiers)
        {
            var id = modifier.ModifierRole;
            if (id == ModifierRoleId.Telepath && !Telepath.CanAssign(impostorCount)) continue;
            if (modifier.HiddenOption || id == ModifierRoleId.Lovers ||
                !RoleOptionManager.TryGetModifierRoleOption(id, out var option)) continue;

            void Add(int count, int chance, Team? team = null)
            {
                int rolled = Roll(random, count, chance);
                if (rolled == 0) return;
                draws.Add(new(id, rolled, slot =>
                    (team.HasValue ? slot.Team == team : modifier.AssignedTeams.Count == 0 || modifier.AssignedTeams.Contains(slot.Team)) &&
                    !IsRoleFilteredByAssignFilter(slot.Role, option.AssignFilterList) &&
                    !modifier.DoNotAssignRoles.Contains(slot.Role)));
            }
            if (modifier.UseTeamSpecificAssignment)
            {
                Add(option.MaxImpostors, option.ImpostorChance, Team.Impostor);
                Add(option.MaxNeutrals, option.NeutralChance, Team.Neutral);
                Add(option.MaxCrewmates, option.CrewmateChance, Team.Crewmate);
            }
            else
                Add(option.NumberOfCrews, option.Percentage);
        }
        return draws;
    }
}
