using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Roles.Impostor;
using UnityEngine;

namespace SuperNewRoles.Roles.Neutral;

class Moira : RoleBase<Moira>
{
    public override RoleId Role { get; } = RoleId.Moira;
    public override Color32 RoleColor { get; } = new(201, 127, 219, byte.MaxValue);
    public override List<Func<AbilityBase>> Abilities { get; } = [() => new MoiraMeetingAbility(MoiraAbilityLimit)];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override RoleTypes IntroSoundType { get; } = RoleTypes.Shapeshifter;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Neutral;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Neutral;
    public override TeamTag TeamTag { get; } = TeamTag.Neutral;
    public override RoleTag[] RoleTags { get; } = [RoleTag.Information];
    public override RoleOptionMenuType OptionTeam { get; } = RoleOptionMenuType.Neutral;
    public override RoleId[] RelatedRoleIds { get; } = [];

    [CustomOptionInt("MoiraAbilityLimit", 1, 10, 1, 5)]
    public static int MoiraAbilityLimit;

    [CustomOptionBool("MoiraSwapVoteCount", true)]
    public static bool MoiraSwapVoteCount;

    [CustomOptionBool(nameof(MoiraDisallowRepeatTargets), false)]
    public static bool MoiraDisallowRepeatTargets;
}

public class MoiraMeetingAbility : CustomMeetingButtonBase, IAbilityCount
{
    private const float LimitTextScale = 0.5f;
    private ExPlayerControl firstTarget;
    private TMPro.TextMeshPro limitText;
    private (byte First, byte Second)? pendingSwap;
    private static readonly List<(MoiraMeetingAbility Owner, byte First, byte Second)> lockedSwaps = new();
    private long confirmedAt;
    private bool selectionLocked;
    private static readonly List<(MoiraMeetingAbility Owner, byte First, byte Second)> swapHistory = new();
    private static readonly Dictionary<byte, ExPlayerControl.MoiraRoleState> disconnectedRoles = new();
    internal static IEnumerable<PromoteOnParentDeathAbility> SavedPromotionAbilities =>
        disconnectedRoles.Values.SelectMany(state => state.PromotionAbilities);
    private static int? lockedMeeting;
    private static int? votingResultMeeting;
    private static readonly HashSet<byte> rollbackTargets = new();
    private static readonly Dictionary<byte, TaskProgress> tasksAtVoting = new();

    internal static void ResetSwapHistory()
    {
        swapHistory.Clear();
        lockedSwaps.Clear();
        lockedMeeting = null;
        votingResultMeeting = null;
        tasksAtVoting.Clear();
        rollbackTargets.Clear();
        disconnectedRoles.Clear();
    }

    internal static void PreserveDisconnectedRole(ExPlayerControl player)
    {
        if (disconnectedRoles.ContainsKey(player.PlayerId)) return;
        // 切断通知がホストの選択確定RPCより先に届く場合にも備える。
        if (NeedsDisconnectedRole(player.PlayerId) ||
            (!AmongUsClient.Instance.AmHost && MeetingHud.Instance != null &&
             lockedMeeting != MeetingStartEvent.MeetingCount && MeetingAbilities().Any()))
            disconnectedRoles[player.PlayerId] = new ExPlayerControl.MoiraRoleState(player);
    }

    private static bool NeedsDisconnectedRole(byte id)
        => HasSwapHistory(id) ||
            lockedSwaps.Any(pair => pair.First == id || pair.Second == id);

    private static bool HasSwapHistory(byte id)
        => swapHistory.Any(pair => pair.First == id || pair.Second == id);
    private readonly HashSet<byte> usedTargets = new();

    internal static bool IsAwaitingParentTransfer(AbilityParentRole owner)
        => IsAwaitingParentTransfer(state => state.OwnsPromotion(owner));

    internal static bool IsAwaitingParentTransfer(ShermansServantAbility servant)
        => IsAwaitingParentTransfer(state => state.OwnsServant(servant));

    private static bool IsAwaitingParentTransfer(Func<ExPlayerControl.MoiraRoleState, bool> ownsChild)
    {
        int meeting = MeetingStartEvent.MeetingCount;
        foreach (var (id, state) in disconnectedRoles)
        {
            if (!ownsChild(state)) continue;
            if (rollbackTargets.Contains(id) || lockedSwaps.Any(pair => pair.First == id || pair.Second == id))
                return true;
            if (MeetingHud.Instance == null || state.CapturedMeeting != meeting) continue;
            if (!AmongUsClient.Instance.AmHost && lockedMeeting != meeting)
                return true;
            // 交換順が届いても、追放結果が届くまでは過去の交換を戻すか判定できない。
            if (votingResultMeeting != meeting && HasSwapHistory(id))
                return true;
        }
        return false;
    }

    public MoiraMeetingAbility(int maxUses)
    {
        Count = maxUses;
    }

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("MoiraButton.png");
    public override bool HasButtonLocalPlayer => false;
    internal bool IsPubliclyRevealed => Player.IsAlive() && !HasCount && !lockedSwaps.Any(pair => pair.Owner == this);

    public override bool CheckHasButton(ExPlayerControl player)
    {
        return Player.IsAlive()
            && IsEligibleTarget(player)
            && player != firstTarget
            && HasCount
            && pendingSwap == null
            && !selectionLocked;
    }

    private bool IsEligibleTarget(ExPlayerControl player)
    {
        return player != null && player != Player && player.IsAlive() && !player.Data.Disconnected &&
            (!Moira.MoiraDisallowRepeatTargets || !usedTargets.Contains(player.PlayerId));
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(MeetingStartEvent.Instance, OnMeetingStartAll);
        SubscribeWithAbility(DisconnectEvent.Instance, OnDisconnect);
    }

    public override bool CheckIsAvailable(ExPlayerControl player)
    {
        return CheckHasButton(player);
    }

    public override void OnMeetingStart()
    {
        ResetMeetingSelection();
        RefreshLimitText();
    }

    private void OnMeetingStartAll(MeetingStartEventData data)
    {
        ResetMeetingSelection();
    }

    private void ResetMeetingSelection()
    {
        pendingSwap = null;
        selectionLocked = false;
        firstTarget = null;
        if (Moira.MoiraDisallowRepeatTargets && ExPlayerControl.ExPlayerControls.Count(IsEligibleTarget) <= 1)
            usedTargets.Clear();
    }

    private void OnDisconnect(DisconnectEventData data)
    {
        if (data.disconnectedPlayer == null) return;

        byte disconnectedPlayerId = data.disconnectedPlayer.PlayerId;
        if (firstTarget?.PlayerId == disconnectedPlayerId)
            firstTarget = null;
        if (pendingSwap is { } pair && (pair.First == disconnectedPlayerId || pair.Second == disconnectedPlayerId))
            pendingSwap = null;
    }

    public override void OnMeetingUpdate()
    {
        if (ExPlayerControl.LocalPlayer.IsDead())
        {
            firstTarget = null;
            DestroyLimitText();
        }
        else
        {
            RefreshLimitText();
        }

        base.OnMeetingUpdate();
    }

    public override void OnMeetingClose()
    {
        firstTarget = null;
        DestroyLimitText();
    }

    private static IEnumerable<MoiraMeetingAbility> MeetingAbilities()
        => ExPlayerControl.ExPlayerControls.OrderBy(player => player.PlayerId)
            .Select(player => player.GetAbility<MoiraMeetingAbility>())
            .Where(ability => ability != null);

    private bool CanResolveSwap((byte First, byte Second) pair)
        => Player.IsAlive() && IsEligibleTarget(ExPlayerControl.ById(pair.First)) &&
            IsEligibleTarget(ExPlayerControl.ById(pair.Second));

    internal static void LockSelections()
    {
        if (!AmongUsClient.Instance.AmHost || lockedMeeting == MeetingStartEvent.MeetingCount) return;

        var abilities = MeetingAbilities().Where(ability => !ability.selectionLocked)
            .OrderBy(ability => ability.confirmedAt).ThenBy(ability => ability.Player.PlayerId).ToArray();

        // 集計したホストと同じ交換を全端末で適用する。
        var selections = new List<byte>();
        foreach (var ability in abilities)
        {
            if (ability.pendingSwap is not { } pair || !ability.CanResolveSwap(pair)) continue;
            selections.Add(ability.Player.PlayerId);
            selections.Add(pair.First);
            selections.Add(pair.Second);
        }
        RpcLockSelections(MeetingStartEvent.MeetingCount, selections);
    }

    [CustomRPC]
    private static void RpcLockSelections(int meetingCount, List<byte> selections)
    {
        if (meetingCount != MeetingStartEvent.MeetingCount || lockedMeeting == meetingCount || MeetingHud.Instance == null) return;

        lockedMeeting = meetingCount;
        lockedSwaps.Clear();
        foreach (var ability in MeetingAbilities())
        {
            ability.selectionLocked = true;
            ability.pendingSwap = null;
        }

        for (int i = 0; i + 2 < selections.Count; i += 3)
        {
            var ability = ExPlayerControl.ById(selections[i])?.GetAbility<MoiraMeetingAbility>();
            lockedSwaps.Add((ability, selections[i + 1], selections[i + 2]));
        }
        foreach (var id in disconnectedRoles.Keys.Where(id => !NeedsDisconnectedRole(id)).ToArray())
            disconnectedRoles.Remove(id);
    }

    internal static byte GetVoteTarget(byte target)
    {
        if (!Moira.MoiraSwapVoteCount) return target;

        foreach (var pair in lockedSwaps)
        {
            if (target == pair.First)
                target = pair.Second;
            else if (target == pair.Second)
                target = pair.First;
        }
        return target;
    }

    internal static void ResolveVoting(MeetingHud meeting, NetworkedPlayerInfo exiled)
    {
        votingResultMeeting = MeetingStartEvent.MeetingCount;
        rollbackTargets.Clear();
        var owner = exiled == null ? null : ExPlayerControl.ById(exiled.PlayerId)?.GetAbility<MoiraMeetingAbility>();
        if (owner != null)
        {
            var history = swapHistory.Concat(lockedSwaps).ToList();
            for (int i = history.Count - 1; i >= 0; i--)
            {
                if (history[i].Owner != owner) continue;
                var (first, second) = GetRollbackTargets(history, i);
                rollbackTargets.Add(first);
                rollbackTargets.Add(second);
                history.RemoveAt(i);
            }
        }
        // 追放演出が先に終わったホストから交換済みの進捗が届く前に、交換元を確定する。
        tasksAtVoting.Clear();
        var targets = new HashSet<byte>(rollbackTargets);
        foreach (var pair in lockedSwaps)
        {
            targets.Add(pair.First);
            targets.Add(pair.Second);
        }
        foreach (byte id in targets)
        {
            if (disconnectedRoles.ContainsKey(id)) continue;
            var player = ExPlayerControl.ById(id);
            if (player?.Player != null && player.Data != null)
                tasksAtVoting[id] = TaskProgress.Capture(player);
        }
        if (lockedSwaps.Count == 0) return;

        var areas = meeting.playerStates.Where(area => area != null).ToDictionary(area => (byte)area.PlayerId);
        var destinations = areas.ToDictionary(entry => entry.Key, entry => entry.Value.transform.localPosition);
        foreach (var pair in lockedSwaps)
        {
            if (!destinations.ContainsKey(pair.First) || !destinations.ContainsKey(pair.Second))
                continue;

            (destinations[pair.First], destinations[pair.Second]) = (destinations[pair.Second], destinations[pair.First]);
        }

        foreach (var (id, destination) in destinations)
        {
            var area = areas[id];
            var banner = area.transform;
            var start = banner.localPosition;
            if (start == destination) continue;

            if (Moira.MoiraSwapVoteCount && area.TryGetComponent<VoteSpreader>(out var spreader) &&
                spreader.Votes != null && spreader.Votes.Count > 0)
                AnchorVotes(spreader, banner, destination);

            meeting.StartCoroutine(Effects.Slide3D(banner, start, destination, 1.5f));
        }
    }

    private static void AnchorVotes(VoteSpreader spreader, Transform banner, Vector3 destination)
    {
        // バナーの移動先で票を並べ続ける。票アイコンはバナーのアニメーションに追従させない。
        var anchor = new GameObject("MoiraVotes") { layer = banner.gameObject.layer };
        anchor.transform.SetParent(banner.parent, false);
        anchor.transform.localPosition = destination;
        anchor.transform.localRotation = banner.localRotation;
        anchor.transform.localScale = banner.localScale;
        var layout = anchor.AddComponent<VoteSpreader>();
        layout.Votes = spreader.Votes;
        layout.VoteRange = spreader.VoteRange;
        layout.maxVotesBeforeSmoosh = spreader.maxVotesBeforeSmoosh;
        layout.CounterY = spreader.CounterY;
        layout.adjustRate = spreader.adjustRate;
        spreader.enabled = false;
        foreach (var vote in layout.Votes)
        {
            if (vote != null)
                vote.transform.SetParent(anchor.transform, false);
        }
    }

    internal static void ApplyWrapUp(NetworkedPlayerInfo exiled)
    {
        var exiledMoira = exiled == null ? null : ExPlayerControl.ById(exiled.PlayerId)?.GetAbility<MoiraMeetingAbility>();
        var pendingRoles = new Dictionary<byte, SwapRoleState>();
        var separatedDependents = new HashSet<AbilityBase>();
        foreach (var pair in lockedSwaps)
        {
            if (!ApplySwap(pair.First, pair.Second, pendingRoles, separatedDependents)) continue;

            swapHistory.Add(pair);
            var ability = pair.Owner;
            if (ability == null) continue;
            ability.usedTargets.Add(pair.First);
            ability.usedTargets.Add(pair.Second);
            ability.Count--;
        }
        lockedSwaps.Clear();

        if (exiledMoira != null)
        {
            for (int i = swapHistory.Count - 1; i >= 0; i--)
            {
                var swap = swapHistory[i];
                if (swap.Owner != exiledMoira) continue;
                // 後続の交換をたどり、この交換で移動した役職の現在位置を求める。
                var (first, second) = GetRollbackTargets(swapHistory, i);
                if (ApplySwap(first, second, pendingRoles, separatedDependents))
                    swapHistory.RemoveAt(i);
            }
        }

        rollbackTargets.Clear();
        tasksAtVoting.Clear();
        if (pendingRoles.Count == 0) return;
        foreach (var (id, state) in pendingRoles)
            state.Apply(ExPlayerControl.ById(id));
        var movedPlayers = pendingRoles.Keys.ToHashSet();
        ResolveDependentDeaths(movedPlayers, separatedDependents);
        NameText.UpdateAllNameInfo();
    }

    private static byte MoveThroughSwap(byte id, byte first, byte second)
        => id == first ? second : id == second ? first : id;

    private static (byte, byte) GetRollbackTargets(List<(MoiraMeetingAbility Owner, byte First, byte Second)> history, int index)
    {
        var (_, first, second) = history[index];
        for (int j = index + 1; j < history.Count; j++)
        {
            var later = history[j];
            first = MoveThroughSwap(first, later.First, later.Second);
            second = MoveThroughSwap(second, later.First, later.Second);
        }
        return (first, second);
    }

    private static bool ApplySwap(byte first, byte second, Dictionary<byte, SwapRoleState> pendingRoles,
        HashSet<AbilityBase> separatedDependents)
    {
        bool firstLeft = disconnectedRoles.TryGetValue(first, out var firstState);
        bool secondLeft = disconnectedRoles.TryGetValue(second, out var secondState);
        if (!firstLeft && !secondLeft) return SwapRoles((first, second), pendingRoles);
        if (firstLeft && secondLeft)
        {
            disconnectedRoles[first] = secondState;
            disconnectedRoles[second] = firstState;
            return true;
        }
        byte liveId = firstLeft ? second : first;
        var player = ExPlayerControl.ById(liveId);
        if (player?.Player == null) return false;
        var outgoing = new ExPlayerControl.MoiraRoleState(player, GetPendingRole(player, pendingRoles));
        outgoing.DetachForTransfer(player, separatedDependents);
        disconnectedRoles[firstLeft ? first : second] = outgoing;
        (firstLeft ? firstState : secondState).Restore(player);
        pendingRoles[liveId] = (firstLeft ? firstState : secondState).SwapState;
        return true;
    }

    private static bool SwapRoles((byte First, byte Second) pair, Dictionary<byte, SwapRoleState> pendingRoles)
    {
        var first = ExPlayerControl.ById(pair.First);
        var second = ExPlayerControl.ById(pair.Second);
        if (first?.Player == null || second?.Player == null || first.Data.Disconnected || second.Data.Disconnected)
            return false;

        var firstState = GetPendingRole(first, pendingRoles);
        pendingRoles[first.PlayerId] = GetPendingRole(second, pendingRoles);
        pendingRoles[second.PlayerId] = firstState;
        first.ReverseRoleForMoira(second);
        return true;
    }

    private static SwapRoleState GetPendingRole(ExPlayerControl player, Dictionary<byte, SwapRoleState> pendingRoles)
        => pendingRoles.TryGetValue(player.PlayerId, out var state) ? state : new SwapRoleState(player);

    internal sealed class TaskProgress
    {
        internal readonly byte[] TaskIndices;
        internal readonly int[] CompletedPositions;

        internal TaskProgress(IEnumerable<(uint Id, byte Index, bool IsComplete)> tasks, IReadOnlyDictionary<uint, bool> progress)
        {
            // 元の配布インデックスを残せば、未完了のコモン・ロング・ショートの内訳も維持できる。
            // 表示順や非表示タスクの有無によらず、再配布後のIDを各端末で揃える。
            var ordered = tasks.DistinctBy(task => task.Id).OrderBy(task => task.Id).ToArray();
            TaskIndices = new byte[ordered.Length];
            var completed = new List<int>();
            for (int i = 0; i < ordered.Length; i++)
            {
                var (id, index, isComplete) = ordered[i];
                TaskIndices[i] = index;
                if (progress.GetValueOrDefault(id, isComplete)) completed.Add(i);
            }
            CompletedPositions = completed.ToArray();
        }

        internal static TaskProgress Capture(ExPlayerControl player)
        {
            // タスクバーと同じ同期済みの完了情報を優先し、切断時などに欠けている分だけ本体を参照する。
            var progress = new Dictionary<uint, bool>();
            if (player.Data.Tasks != null)
                foreach (var info in player.Data.Tasks.ToArray())
                    if (info != null) progress[info.Id] = info.Complete;
            var tasks = player.Player.myTasks.ToArray()
                .Where(task => task != null && task.TryCast<NormalPlayerTask>() != null)
                .Select(task => (task.Id, Index: (byte)task.Index, task.IsComplete));
            if (player.GetAbility<SaunerAbility>() is { } sauner)
                tasks = tasks.Concat(sauner.HiddenTasks);
            return new TaskProgress(tasks, progress);
        }

        internal void Restore(ExPlayerControl player)
        {
            player.Data.SetTasks(TaskIndices);
            if (CompletedPositions.Length == 0) return;
            // 再配布後のIDで集計と本人のタスクリストを揃える。CompleteTask は能力の完了イベントも発火する。
            var completedIds = new HashSet<uint>();
            foreach (int i in CompletedPositions)
            {
                if (i >= player.Data.Tasks.Count) continue;
                var info = player.Data.Tasks[i];
                if (info == null) continue;
                info.Complete = true;
                completedIds.Add(info.Id);
            }
            foreach (var task in player.Player.myTasks.ToArray())
            {
                if (task == null || !completedIds.Contains(task.Id)) continue;
                var normal = task.TryCast<NormalPlayerTask>();
                if (normal == null) continue;
                normal.taskStep = normal.MaxStep;
                normal.LocationDirty = true;
                if (player.AmOwner) normal.UpdateArrowAndLocation();
            }
        }
    }

    internal readonly record struct SwapRoleState(RoleTypes Alive, RoleTypes Ghost, GhostRoleId CustomGhost, TaskProgress Tasks)
    {
        internal SwapRoleState(ExPlayerControl player) : this(GetAliveRole(player),
            RoleManager.IsGhostRole(player.Data.Role.Role) ? player.Data.Role.Role : player.Data.Role.DefaultGhostRole,
            player.GhostRole, tasksAtVoting.TryGetValue(player.PlayerId, out var saved) ? saved : TaskProgress.Capture(player)) { }

        internal void Apply(ExPlayerControl player)
        {
            SetVanillaRole(player, Alive, Ghost);
            Tasks.Restore(player);
            GhostAssignRole.RestoreAfterMoiraSwap(player, CustomGhost);
        }
    }

    internal static RoleTypes GetAliveRole(ExPlayerControl player)
    {
        if (!RoleManager.IsGhostRole(player.Data.Role.Role)) return player.Data.Role.Role;
        var previous = player.Data.RoleWhenAlive;
        if (previous.HasValue && !RoleManager.IsGhostRole(previous.Value)) return previous.Value;
        return player.Data.Role.IsImpostor ? RoleTypes.Impostor : RoleTypes.Crewmate;
    }

    internal static void SetVanillaRole(ExPlayerControl player, RoleTypes aliveRole, RoleTypes ghostRole)
    {
        RoleTypes role = player.IsDead() ? ghostRole : aliveRole;
        if (player.Data.Role.Role != role)
            RoleManager.Instance.SetRole(player.Player, role);
        player.Data.RoleWhenAlive = new Il2CppSystem.Nullable<RoleTypes>(aliveRole);
    }

    private static void ResolveDependentDeaths(HashSet<byte> movedPlayers, HashSet<AbilityBase> separatedDependents)
    {
        var player = ExPlayerControl.LocalPlayer;
        if (player == null || !player.IsAlive()) return;

        var servant = player.GetAbility<ShermansServantAbility>();
        var dependent = player.GetAbility<VampireDependentAbility>();
        if (dependent != null && dependent.vampire == null &&
            (separatedDependents.Contains(dependent) || (movedPlayers.Contains(player.PlayerId) &&
             disconnectedRoles.Values.Any(state => state.OwnsDependent(dependent)))))
        {
            player.RpcCustomDeath(CustomDeathType.Exile);
            return;
        }
        if (servant != null && servant.TransformParent == null &&
            (separatedDependents.Contains(servant) || movedPlayers.Contains(player.PlayerId)))
        {
            player.RpcCustomDeath(CustomDeathType.Exile);
            return;
        }
        ExPlayerControl parent = dependent?.vampire?.Player ?? servant?.TransformParent;
        if (parent != null && parent.IsDead() &&
            (movedPlayers.Contains(player.PlayerId) || movedPlayers.Contains(parent.PlayerId)))
            player.RpcCustomDeath(CustomDeathType.Exile);
    }

    public override void OnClick(ExPlayerControl exPlayer, GameObject button)
    {
        var meeting = MeetingHud.Instance;
        if (meeting == null || !IsSelectionPhase(meeting.state) || !CheckHasButton(exPlayer)) return;

        if (!IsEligibleTarget(firstTarget))
        {
            firstTarget = exPlayer;
            button.SetActive(false);
            return;
        }

        RpcUsedMoira(MeetingStartEvent.MeetingCount, firstTarget, exPlayer);
        firstTarget = null;
        base.OnMeetingUpdate();
    }

    [CustomRPC]
    public void RpcUsedMoira(int meetingCount, ExPlayerControl first, ExPlayerControl second)
    {
        var meeting = MeetingHud.Instance;
        if (meeting == null || meetingCount != MeetingStartEvent.MeetingCount || !IsSelectionPhase(meeting.state) ||
            selectionLocked || !Player.IsAlive() || !HasCount || pendingSwap != null || first == second ||
            !IsEligibleTarget(first) || !IsEligibleTarget(second))
            return;

        pendingSwap = (first.PlayerId, second.PlayerId);
        if (AmongUsClient.Instance.AmHost)
            confirmedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private static bool IsSelectionPhase(MeetingHud.MeetingStates state)
        => state is MeetingHud.MeetingStates.Discussion or MeetingHud.MeetingStates.NotVoted or MeetingHud.MeetingStates.Voted;

    private void RefreshLimitText()
    {
        if (ExPlayerControl.LocalPlayer == null || ExPlayerControl.LocalPlayer.IsDead()) return;

        if (limitText == null)
        {
            limitText = GameObject.Instantiate(FastDestroyableSingleton<HudManager>.Instance.KillButton.cooldownTimerText, MeetingHud.Instance.transform);
            limitText.enableWordWrapping = false;
            limitText.transform.localScale = Vector3.one * LimitTextScale;
            limitText.transform.localPosition = new Vector3(-3.58f, 2.27f, -10);
            limitText.alignment = TMPro.TextAlignmentOptions.Left;
        }

        limitText.text = ModTranslation.GetString("RemainingText", Math.Max(0, Count));
        limitText.gameObject.SetActive(true);
    }

    private void DestroyLimitText()
    {
        if (limitText == null) return;
        GameObject.Destroy(limitText.gameObject);
        limitText = null;
    }
}
