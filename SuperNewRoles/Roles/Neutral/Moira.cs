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
    private (byte First, byte Second)? resolvedSwap;
    private bool selectionLocked;
    private static readonly List<(MoiraMeetingAbility Owner, byte First, byte Second)> swapHistory = new();
    private static readonly Dictionary<byte, ExPlayerControl.MoiraRoleState> disconnectedRoles = new();

    internal static void ResetSwapHistory()
    {
        swapHistory.Clear();
        disconnectedRoles.Clear();
    }

    internal static void PreserveDisconnectedRole(ExPlayerControl player)
    {
        if (swapHistory.Any(swap => swap.First == player.PlayerId || swap.Second == player.PlayerId))
            disconnectedRoles[player.PlayerId] = new ExPlayerControl.MoiraRoleState(player);
    }
    private readonly HashSet<byte> usedTargets = new();

    public MoiraMeetingAbility(int maxUses)
    {
        Count = maxUses;
    }

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("MoiraButton.png");
    public override bool HasButtonLocalPlayer => false;
    internal bool IsPubliclyRevealed => Player.IsAlive() && !HasCount && resolvedSwap == null;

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
        resolvedSwap = null;
        selectionLocked = false;
        firstTarget = null;
        if (Moira.MoiraDisallowRepeatTargets && !ExPlayerControl.ExPlayerControls.Any(IsEligibleTarget))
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
        if (!AmongUsClient.Instance.AmHost) return;

        var abilities = MeetingAbilities().Where(ability => !ability.selectionLocked).ToArray();
        if (abilities.Length == 0) return;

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
        if (meetingCount != MeetingStartEvent.MeetingCount || MeetingHud.Instance == null) return;

        foreach (var ability in MeetingAbilities())
        {
            ability.selectionLocked = true;
            ability.pendingSwap = null;
            ability.resolvedSwap = null;
        }

        for (int i = 0; i + 2 < selections.Count; i += 3)
        {
            var ability = ExPlayerControl.ById(selections[i])?.GetAbility<MoiraMeetingAbility>();
            if (ability != null)
                ability.resolvedSwap = (selections[i + 1], selections[i + 2]);
        }
    }

    internal static byte GetVoteTarget(byte target)
    {
        if (!Moira.MoiraSwapVoteCount) return target;

        foreach (var ability in MeetingAbilities())
        {
            if (ability.resolvedSwap is not { } pair) continue;
            if (target == pair.First)
                target = pair.Second;
            else if (target == pair.Second)
                target = pair.First;
        }
        return target;
    }

    internal static void ResolveVoting(MeetingHud meeting)
    {
        var abilities = MeetingAbilities().Where(ability => ability.resolvedSwap != null).ToArray();
        if (abilities.Length == 0) return;

        var areas = meeting.playerStates.Where(area => area != null).ToDictionary(area => (byte)area.PlayerId);
        var destinations = areas.ToDictionary(entry => entry.Key, entry => entry.Value.transform.localPosition);
        foreach (var ability in abilities)
        {
            if (ability.resolvedSwap is not { } pair ||
                !destinations.ContainsKey(pair.First) || !destinations.ContainsKey(pair.Second))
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
        var abilities = MeetingAbilities().ToArray();
        var exiledMoira = abilities.FirstOrDefault(ability => ability.Player.PlayerId == exiled?.PlayerId);
        var movedPlayers = new HashSet<byte>();
        foreach (var ability in abilities)
        {
            if (ability.resolvedSwap is not { } pair) continue;
            ability.resolvedSwap = null;
            if (!SwapRoles(pair, movedPlayers)) continue;

            swapHistory.Add((ability, pair.First, pair.Second));
            ability.usedTargets.Add(pair.First);
            ability.usedTargets.Add(pair.Second);
            ability.Count--;
        }

        if (exiledMoira != null)
        {
            for (int i = swapHistory.Count - 1; i >= 0; i--)
            {
                var swap = swapHistory[i];
                if (swap.Owner != exiledMoira) continue;
                // 後続の交換をたどり、この交換で移動した役職の現在位置を求める。
                byte first = swap.First, second = swap.Second;
                for (int j = i + 1; j < swapHistory.Count; j++)
                {
                    var later = swapHistory[j];
                    first = MoveThroughSwap(first, later.First, later.Second);
                    second = MoveThroughSwap(second, later.First, later.Second);
                }
                if (RestoreSwap(first, second, movedPlayers))
                    swapHistory.RemoveAt(i);
            }
        }

        if (movedPlayers.Count == 0) return;
        ResolveDependentDeaths(movedPlayers);
        NameText.UpdateAllNameInfo();
    }

    private static byte MoveThroughSwap(byte id, byte first, byte second)
        => id == first ? second : id == second ? first : id;

    private static bool RestoreSwap(byte first, byte second, HashSet<byte> movedPlayers)
    {
        bool firstLeft = disconnectedRoles.TryGetValue(first, out var firstState);
        bool secondLeft = disconnectedRoles.TryGetValue(second, out var secondState);
        if (!firstLeft && !secondLeft) return SwapRoles((first, second), movedPlayers);
        if (firstLeft && secondLeft)
        {
            disconnectedRoles[first] = secondState;
            disconnectedRoles[second] = firstState;
            return true;
        }
        byte liveId = firstLeft ? second : first;
        var player = ExPlayerControl.ById(liveId);
        if (player?.Player == null) return false;
        disconnectedRoles[firstLeft ? first : second] = new ExPlayerControl.MoiraRoleState(player);
        (firstLeft ? firstState : secondState).Restore(player);
        movedPlayers.Add(liveId);
        return true;
    }

    private static bool SwapRoles((byte First, byte Second) pair, HashSet<byte> movedPlayers)
    {
        var first = ExPlayerControl.ById(pair.First);
        var second = ExPlayerControl.ById(pair.Second);
        if (first?.Player == null || second?.Player == null || first.Data.Disconnected || second.Data.Disconnected)
            return false;

        RoleTypes firstAliveRole = GetAliveRole(first);
        RoleTypes secondAliveRole = GetAliveRole(second);
        RoleTypes firstGhostRole = RoleManager.IsGhostRole(first.Data.Role.Role) ? first.Data.Role.Role : first.Data.Role.DefaultGhostRole;
        RoleTypes secondGhostRole = RoleManager.IsGhostRole(second.Data.Role.Role) ? second.Data.Role.Role : second.Data.Role.DefaultGhostRole;

        SetVanillaRole(first, secondAliveRole, secondGhostRole);
        SetVanillaRole(second, firstAliveRole, firstGhostRole);
        first.ReverseRole(second, preserveRoleState: true);
        var firstCustomGhost = first.GhostRole;
        var secondCustomGhost = second.GhostRole;
        GhostAssignRole.RestoreAfterMoiraSwap(first, secondCustomGhost);
        GhostAssignRole.RestoreAfterMoiraSwap(second, firstCustomGhost);
        first.ReverseTask(second);
        movedPlayers.Add(pair.First);
        movedPlayers.Add(pair.Second);
        return true;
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

    private static void ResolveDependentDeaths(HashSet<byte> movedPlayers)
    {
        var player = ExPlayerControl.LocalPlayer;
        if (player == null || !player.IsAlive()) return;

        ExPlayerControl parent = player.GetAbility<VampireDependentAbility>()?.vampire?.Player ??
            player.GetAbility<ShermansServantAbility>()?.TransformParent;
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
