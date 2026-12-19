using System;
using System.Collections.Generic;
using System.Linq;
using Team = SuperNewRoles.Roles.AssignedTeamType;

namespace SuperNewRoles.Roles.Assignment;

internal static class AssignmentTransaction
{
    // 参加者が変わった場合だけ再計算する。送信開始後は二重配役を避けるため再試行しない。
    internal static bool Run(Func<Action> prepare, Action<string> discard, Action fallback, Action<Exception> publishFailed)
    {
        bool Publish(Action send)
        {
            try
            {
                send();
                return true;
            }
            catch (Exception ex)
            {
                publishFailed(ex);
                return false;
            }
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            Action publish;
            try
            {
                publish = prepare();
            }
            catch (Exception ex)
            {
                discard(ex.ToString());
                break;
            }
            if (publish == null)
            {
                discard("ParticipantsChanged");
                continue;
            }
            return Publish(publish);
        }
        Publish(fallback);
        return false;
    }
}

// セットの先頭は抽選元。残りは独立抽選せず、同時に各陣営の枠を消費する。
internal interface IAssignmentSet
{
    IReadOnlyList<AssignmentSlot> Partners { get; }
}

internal interface IAssignmentDependency
{
    bool IsSatisfied(AssignmentPlan plan);
}

internal readonly record struct AssignmentSlot(RoleId Role, Team Team, bool IsJackal = false);
internal sealed record AssignmentTicket(RoleId Id, Team Team, int Count, int Chance,
    AssignmentSlot[] Members, Func<AssignmentPlan, bool> Requirement = null);
internal sealed record ModifierDraw(ModifierRoleId Id, int Count, Func<AssignmentSlot, bool> Allows,
    IReadOnlyList<int> WinningPairIndices = null)
{
    // 候補が減った場合は先頭から成立可能な組数分だけを使い、再抽選でも同じ乱数結果を使う。
    internal int PairsFor(int capacity) => WinningPairIndices == null
        ? Math.Min(Count, capacity)
        : WinningPairIndices.Count(index => index < capacity);
}
internal sealed record AssignmentLimit(int Max, HashSet<RoleId> Roles);

internal sealed class AssignmentPlan
{
    // 各チケットのメンバーを定義順に並べ、末尾に素役職を置く。添字は配役確定までの仮枠。
    internal readonly List<AssignmentTicket> Groups = new();
    internal readonly List<AssignmentSlot> Slots = new();
    internal readonly List<(int First, int Second)> Couples = new();
    internal readonly List<(int Index, ModifierRoleId Id)> Modifiers = new();
    internal bool Has(RoleId id) => Slots.Any(slot => slot.Role == id);
    internal bool HasLoverSource => Couples.Count > 0 || Has(RoleId.Cupid) || Has(RoleId.Truelover);
    internal readonly List<RoleId> Cancelled = new();
}

// Unity や実プレイヤーを参照せず、同じ抽選条件と乱数シードで再現できる。
internal sealed class AssignmentPlanner
{
    private readonly Random random;
    private readonly int impostors, crew;
    private readonly Dictionary<Team, int> caps;
    private readonly List<AssignmentLimit> limits;
    private readonly List<ModifierDraw> modifiers;
    private readonly ModifierDraw lovers;
    private readonly List<AssignmentTicket> tickets;
    private readonly int fixedImpostors, fixedCrew;
    private static readonly Team[] Order = { Team.Impostor, Team.Neutral, Team.Crewmate };

    internal AssignmentPlanner(Random random, int impostors, int crew, int fixedImpostors, int fixedCrew,
        int maxImpostors, int maxNeutrals, int maxCrew, List<AssignmentTicket> tickets,
        List<AssignmentLimit> limits, List<ModifierDraw> modifiers, ModifierDraw lovers)
    {
        this.random = random;
        this.impostors = impostors;
        this.crew = crew;
        this.fixedImpostors = fixedImpostors;
        this.fixedCrew = fixedCrew;
        caps = new() { [Team.Impostor] = Math.Min(impostors, maxImpostors),
            [Team.Neutral] = Math.Min(crew, maxNeutrals), [Team.Crewmate] = Math.Min(crew, maxCrew) };
        this.tickets = tickets;
        this.limits = limits;
        this.modifiers = modifiers;
        this.lovers = lovers;
    }

    internal AssignmentPlan Build()
    {
        var plan = new AssignmentPlan();
        var cancelled = new List<RoleId>();
        var excluded = new HashSet<RoleId>();
        // 再抽選中は不成立の依存元を除外し、各周回で必ず候補を減らす。
        while (true)
        {
            Fill(plan, excluded);
            Complete(plan);
            // 第三陣営の引き直しでジャッカルが出ることがあるため、下流の依存判定は後回しにする。
            var invalid = plan.Groups.Where(g => g.Requirement != null && !g.Requirement(plan))
                .OrderBy(g => Array.IndexOf(Order, g.Team)).FirstOrDefault();
            if (invalid == null) break;
            cancelled.Add(invalid.Id);
            excluded.Add(invalid.Id);
            // 後続陣営の排他枠も解放する。先行陣営から予約されたセットは一組のまま残す。
            int stage = Array.IndexOf(Order, invalid.Team);
            plan.Groups.RemoveAll(g => g.Id == invalid.Id || Array.IndexOf(Order, g.Team) > stage);
        }

        plan = ImproveModifierPlacement(plan, excluded);
        foreach (var id in cancelled)
        {
            var ticket = tickets.First(t => t.Id == id);
            if (ticket.Chance >= 100)
                plan = RestoreGuaranteed(plan, ticket);
            if (!plan.Groups.Any(g => g.Id == id)) plan.Cancelled.Add(id);
        }
        Validate(plan);
        return plan;
    }

    // 再抽選で依存先が成立した場合（例: Cupid）、同陣営の通常抽選枠より確定枠を優先する。
    // 再抽選ループには戻さず、全依存条件を満たす置換だけを採用する。
    private AssignmentPlan RestoreGuaranteed(AssignmentPlan plan, AssignmentTicket ticket)
    {
        if (!ticket.Requirement(plan)) return plan;
        for (int n = 0; n < ticket.Count; n++)
        {
            AssignmentPlan restored = null;
            for (int i = plan.Groups.Count; i >= 0; i--)
            {
                var candidate = new AssignmentPlan();
                candidate.Groups.AddRange(plan.Groups);
                if (i < plan.Groups.Count)
                {
                    var other = plan.Groups[i];
                    if (other.Team != ticket.Team || other.Chance >= 100) continue;
                    candidate.Groups.RemoveAt(i);
                }
                if (!Fits(candidate.Groups, ticket)) continue;
                candidate.Groups.Add(ticket);
                Complete(candidate);
                if (!RequirementsMet(candidate)) continue;
                restored = candidate;
                break;
            }
            if (restored == null) break;
            plan = restored;
        }
        return plan;
    }

    private AssignmentPlan ImproveModifierPlacement(AssignmentPlan plan, HashSet<RoleId> excluded)
    {
        if (plan.Groups.Count == 0 ||
            (plan.Couples.Count == lovers.Count && plan.Modifiers.Count == modifiers.Sum(m => m.Count)))
            return plan;
        // 設定人数が実際の候補数を超える場合、到達不能な人数を目標に再抽選しない。
        var possible = tickets.Where(t => !excluded.Contains(t.Id)).SelectMany(t => t.Members)
            .Append(new AssignmentSlot(RoleId.Impostor, Team.Impostor))
            .Append(new AssignmentSlot(RoleId.Crewmate, Team.Crewmate)).Distinct().ToArray();
        int Capacity(Func<AssignmentSlot, bool> allows)
        {
            int total = 0;
            if (possible.Any(s => s.Team == Team.Impostor && allows(s))) total += impostors + fixedImpostors;
            if (possible.Any(s => s.Team == Team.Crewmate && allows(s))) total += crew + fixedCrew;
            else if (possible.Any(s => s.Team == Team.Neutral && allows(s))) total += caps[Team.Neutral];
            return total;
        }
        int requested = modifiers.Sum(m => Math.Min(m.Count, Capacity(m.Allows))) +
            lovers.PairsFor(Capacity(lovers.Allows) / 2) * 2;
        static int Score(AssignmentPlan p) => p.Modifiers.Count + p.Couples.Count * 2;
        static int GuaranteedSlots(AssignmentPlan p, Team team) =>
            p.Groups.Where(g => g.Chance >= 100).Sum(g => g.Members.Count(m => m.Team == team));

        // 1枠ずつではペアが成立しない場合に備え、複数枠を同時に入れ替える。
        // 抽選済みのモディファイア数は固定し、100%役職の配布人数を減らさない。
        var original = plan.Groups.ToArray();
        if (Score(plan) >= requested) return plan;
        var tried = new HashSet<string>();
        int attempts = Math.Min(48, original.Length * 4);
        for (int i = 0; i < attempts && Score(plan) < requested; i++)
        {
            int count = Math.Min(original.Length, 1 + i / original.Length);
            var removed = i < original.Length ? new[] { original[i] } :
                original.OrderBy(_ => random.Next()).Take(count).ToArray();
            var alternative = new AssignmentPlan();
            alternative.Groups.AddRange(original);
            var blocked = new HashSet<RoleId>(excluded);
            foreach (var group in removed)
            {
                alternative.Groups.Remove(group);
                blocked.Add(group.Id);
            }
            Fill(alternative, blocked);
            if (Order.Any(team => GuaranteedSlots(alternative, team) < GuaranteedSlots(plan, team))) continue;
            // 同じ役職構成ではフィルターを通る人数と最大ペア数は変わらない。
            if (!tried.Add(string.Join(",", alternative.Groups.Select(g => (int)g.Id).OrderBy(id => id)))) continue;
            Complete(alternative);
            if (Score(alternative) > Score(plan) && RequirementsMet(alternative))
                plan = alternative;
        }
        return plan;
    }

    private void Fill(AssignmentPlan plan, HashSet<RoleId> excluded)
    {
        foreach (var team in Order)
        {
            var pool = tickets.Where(t => t.Team == team && t.Chance >= 10 && t.Count > 0 &&
                t.Members.Length > 0 && !excluded.Contains(t.Id)).ToList();
            while (pool.Count != 0)
            {
                pool.RemoveAll(t => plan.Groups.Count(g => g.Id == t.Id) >= t.Count ||
                    !Fits(plan.Groups, t));
                if (pool.Count == 0) break;
                var guaranteed = pool.Where(t => t.Chance >= 100).ToList();
                if (guaranteed.Count > 0)
                {
                    plan.Groups.Add(guaranteed[random.Next(guaranteed.Count)]);
                    continue;
                }
                int roll = random.Next(pool.Sum(t => t.Chance / 10));
                foreach (var ticket in pool)
                {
                    roll -= ticket.Chance / 10;
                    if (roll >= 0) continue;
                    plan.Groups.Add(ticket);
                    break;
                }
            }
        }
    }

    private bool Fits(List<AssignmentTicket> groups, AssignmentTicket next)
    {
        int imp = 0, neutral = 0, crewmates = 0;
        for (int i = 0; i <= groups.Count; i++)
        {
            var group = i == groups.Count ? next : groups[i];
            foreach (var member in group.Members)
            {
                switch (member.Team)
                {
                    case Team.Impostor: imp++; break;
                    case Team.Neutral: neutral++; break;
                    case Team.Crewmate: crewmates++; break;
                    default: return false;
                }
            }
        }
        if (neutral + crewmates > crew || imp > caps[Team.Impostor] ||
            neutral > caps[Team.Neutral] || crewmates > caps[Team.Crewmate]) return false;
        foreach (var limit in limits)
        {
            bool InGroup(AssignmentTicket g) => limit.Roles.Contains(g.Id) ||
                g.Members.Any(m => limit.Roles.Contains(m.Role));
            if (!InGroup(next)) continue;
            var existing = groups.SelectMany(g => g.Members.Select(m => m.Role).Append(g.Id))
                .Where(limit.Roles.Contains).ToHashSet();
            if (existing.Count >= limit.Max)
                return false;
            existing.UnionWith(next.Members.Select(m => m.Role).Append(next.Id).Where(limit.Roles.Contains));
            if (existing.Count > limit.Max) return false;
        }
        return true;
    }

    private void Complete(AssignmentPlan plan)
    {
        plan.Slots.Clear();
        plan.Couples.Clear();
        plan.Modifiers.Clear();
        plan.Slots.AddRange(plan.Groups.SelectMany(g => g.Members));
        int usedImpostors = plan.Slots.Count(s => s.Team == Team.Impostor);
        int usedCrew = plan.Slots.Count - usedImpostors;
        plan.Slots.AddRange(Enumerable.Repeat(new AssignmentSlot(RoleId.Impostor, Team.Impostor),
            impostors - usedImpostors + fixedImpostors));
        plan.Slots.AddRange(Enumerable.Repeat(new AssignmentSlot(RoleId.Crewmate, Team.Crewmate),
            crew - usedCrew + fixedCrew));

        // 同じモディファイアは一人一回。陣営別の当選枠は最終陣営にだけ割り当てる。
        var indices = Enumerable.Range(0, plan.Slots.Count).ToArray();
        foreach (var draw in modifiers)
        {
            var eligible = indices.Where(i => draw.Allows(plan.Slots[i])).OrderBy(_ => random.Next());
            foreach (int index in eligible.Take(draw.Count))
                plan.Modifiers.Add((index, draw.Id));
        }

        if (lovers.Count == 0) return;
        var available = indices.Where(i => lovers.Allows(plan.Slots[i])).ToList();
        int impostorCount = available.Count(i => plan.Slots[i].Team == Team.Impostor);
        int jackalCount = available.Count(i => plan.Slots[i].IsJackal);
        int target = lovers.PairsFor(Math.Min(available.Count / 2,
            available.Count - Math.Max(impostorCount, jackalCount)));

        for (int remaining = target - 1; remaining >= 0; remaining--)
        {
            // 残りの各禁止グループに対し、組める相手が必要数残るペアだけを等確率で選ぶ。
            var choices = new List<(int First, int Second)>();
            int maxGroup = available.Count - 2 - remaining;
            for (int i = 0; i < available.Count; i++)
            for (int j = i + 1; j < available.Count; j++)
            {
                var a = plan.Slots[available[i]];
                var b = plan.Slots[available[j]];
                if (a.Team == Team.Impostor && b.Team == Team.Impostor || a.IsJackal && b.IsJackal) continue;
                int impLeft = impostorCount - (a.Team == Team.Impostor || b.Team == Team.Impostor ? 1 : 0);
                int jackalLeft = jackalCount - (a.IsJackal || b.IsJackal ? 1 : 0);
                if (Math.Max(impLeft, jackalLeft) <= maxGroup)
                    choices.Add((available[i], available[j]));
            }
            var pair = choices[random.Next(choices.Count)];
            plan.Couples.Add(pair);
            foreach (int index in new[] { pair.First, pair.Second })
            {
                available.Remove(index);
                if (plan.Slots[index].Team == Team.Impostor) impostorCount--;
                if (plan.Slots[index].IsJackal) jackalCount--;
            }
        }
    }

    private static bool RequirementsMet(AssignmentPlan plan) =>
        plan.Groups.All(g => g.Requirement == null || g.Requirement(plan));

    private void Validate(AssignmentPlan plan)
    {
        var verified = new List<AssignmentTicket>();
        foreach (var group in plan.Groups)
        {
            if (!Fits(verified, group) || verified.Count(g => g.Id == group.Id) >= group.Count)
                throw new InvalidOperationException($"Invalid assignment group: {group.Id}");
            verified.Add(group);
        }
        foreach (var draw in modifiers)
        {
            int assigned = plan.Modifiers.Count(m => m.Id == draw.Id && draw.Allows(plan.Slots[m.Index]));
            if (assigned > draw.Count) throw new InvalidOperationException($"Modifier limit exceeded: {draw.Id}");
        }
        foreach (var (first, second) in plan.Couples)
        {
            var a = plan.Slots[first];
            var b = plan.Slots[second];
            if (!lovers.Allows(a) || !lovers.Allows(b) || (a.Team == Team.Impostor && b.Team == Team.Impostor) ||
                (a.IsJackal && b.IsJackal))
                throw new InvalidOperationException("Invalid lovers pair");
        }
        if (plan.Slots.Count != impostors + crew + fixedImpostors + fixedCrew ||
            plan.Slots.Count(s => s.Team == Team.Impostor) != impostors + fixedImpostors ||
            plan.Modifiers.Any(m => !modifiers.Any(d => d.Id == m.Id && d.Allows(plan.Slots[m.Index]))) ||
            plan.Couples.Count > lovers.Count ||
            plan.Slots.Any(s => s.Role == RoleId.None) || !RequirementsMet(plan) ||
            plan.Modifiers.Distinct().Count() != plan.Modifiers.Count ||
            plan.Couples.SelectMany(c => new[] { c.First, c.Second }).Distinct().Count() != plan.Couples.Count * 2)
            throw new InvalidOperationException("Invalid final role assignment");
    }
}
