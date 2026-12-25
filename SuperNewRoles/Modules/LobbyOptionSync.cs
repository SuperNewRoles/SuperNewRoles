using System;
using System.Collections.Generic;
using System.Linq;
using InnerNet;
using SuperNewRoles.Mode;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using UnityEngine;

namespace SuperNewRoles.Modules;

internal sealed class LobbyOptionRound
{
    private readonly Dictionary<int, bool> replies = new();
    public uint Revision { get; private set; }
    public uint Expected { get; private set; }
    public bool NeedsResend => replies.Values.Any(match => !match);
    public bool Confirmed(int id) => replies.TryGetValue(id, out var match) && match;

    public void Begin(uint expected)
    {
        Expected = expected;
        Revision = unchecked(Revision + 1);
        replies.Clear();
    }

    public void Reply(int id, uint revision, uint actual)
    {
        if (revision == Revision) replies[id] = actual == Expected;
    }
}

internal static class LobbyOptionSync
{
    private const float CheckInterval = 1f;
    private const float RetryInterval = 2f;
    private const float ConfirmedInterval = 10f;
    private const float JoinSyncGrace = 3f;
    private const float ResendInterval = 5f;
    private const float NoticeInterval = 10f;

    private static readonly LobbyOptionRound Round = new();
    private static readonly Dictionary<int, uint> Members = new();
    private static readonly Dictionary<int, uint> Current = new();
    private static float nextCheck, nextProbe, nextResend, nextNotice;
    private static float? waitingSince;
    private static bool countdown;

    internal static void Reset()
    {
        Members.Clear();
        Current.Clear();
        countdown = false;
        Round.Begin(0);
        waitingSince = null;
        nextCheck = nextProbe = nextResend = nextNotice = 0;
    }

    private static bool Active(AmongUsClient client) =>
        client != null && client.GameState == InnerNetClient.GameStates.Joined &&
        (client.NetworkMode == NetworkModes.OnlineGame || client.NetworkMode == NetworkModes.LocalGame);

    internal static void Update(bool inCountdown)
    {
        bool beginCountdown = inCountdown && !countdown;
        countdown = inCountdown;
        if (beginCountdown || Time.realtimeSinceStartup >= nextCheck)
            Check(starting: false, beginCountdown: beginCountdown);
    }

    // 開始操作とカウントダウン終了時は定期確認の間隔にかかわらず最新状態を確認する。
    internal static bool ShouldBlockStart() => Check(starting: true, beginCountdown: false);

    private static bool Check(bool starting, bool beginCountdown)
    {
        var client = AmongUsClient.Instance;
        float now = Time.realtimeSinceStartup;
        nextCheck = now + CheckInterval;
        if (!Active(client) || !client.AmHost || ModeManager.IsMode(ModeId.BattleRoyal))
        {
            if (Members.Count != 0) Reset();
            return false;
        }
        if (GameData.Instance == null || PlayerControl.LocalPlayer == null) return starting;
        if (!CollectMembers(client.NetworkMode, starting)) return true;
        if (Current.Count == 0)
        {
            if (Members.Count != 0) Reset();
            return false;
        }

        // 役職設定の遅延送信前に照合すると、正常なゲストも不一致と判定してしまう。
        if (RoleOptionManager.HasPendingSync) return starting;

        RefreshRound(Fingerprint(false));
        ResendIfNeeded(now);

        if (Members.Keys.All(Round.Confirmed))
        {
            // 通常のカウントダウン開始時だけ、全員に再確認を求める。
            if (beginCountdown) Round.Begin(Round.Expected);
            waitingSince = beginCountdown ? now : null;
            if (beginCountdown || now >= nextProbe)
                SendProbe(now, beginCountdown ? RetryInterval : ConfirmedInterval);
            return false;
        }

        if (now >= nextProbe) SendProbe(now, RetryInterval);
        NotifyIfWaiting(now, starting);
        return true;
    }

    private static bool CollectMembers(NetworkModes mode, bool starting)
    {
        Current.Clear();
        byte localId = PlayerControl.LocalPlayer.PlayerId;
        foreach (var info in GameData.Instance.AllPlayers)
        {
            if (info == null || info.Disconnected || info.PlayerId == localId) continue;
            var player = info.Object;
            if (player == null)
            {
                if (starting && mode == NetworkModes.OnlineGame) return false;
                continue;
            }
            // ローカルではSNRのバージョンを報告した参加者だけが確認対象。
            int id = player.OwnerId;
            if (mode == NetworkModes.LocalGame &&
                (!SyncVersion.VersionData.ReportedClientByPlayer.TryGetValue(info.PlayerId, out int owner) ||
                 owner != id)) continue;
            Current[id] = player.NetId;
        }
        return true;
    }

    private static void RefreshRound(uint expected)
    {
        if (expected == Round.Expected && Current.Count == Members.Count &&
            Current.All(pair => Members.TryGetValue(pair.Key, out uint netId) && netId == pair.Value))
            return;

        Members.Clear();
        foreach (var pair in Current) Members.Add(pair.Key, pair.Value);
        Round.Begin(expected);
        waitingSince = null;
        nextProbe = 0;
    }

    private static void ResendIfNeeded(float now)
    {
        // 入室時の一括送信を待ち、明示的な不一致だけを再送対象にする。
        if (CustomOptionManager.AmongUsClientOnPlayerJoinedPatch.IsSyncPending)
            nextResend = Math.Max(nextResend, now + JoinSyncGrace);
        if (!Round.NeedsResend || now < nextResend) return;

        nextResend = now + ResendInterval;
        Round.Begin(Round.Expected);
        CustomOptionManager.SyncAllSettings();
        nextProbe = 0;
    }

    private static void SendProbe(float now, float interval)
    {
        nextProbe = now + interval;
        RpcCheckLobbyOptions(Round.Revision);
    }

    private static void NotifyIfWaiting(float now, bool starting)
    {
        waitingSince ??= now;
        if (!starting && now - waitingSince.Value < NoticeInterval) return;
        if (now < nextNotice || HudManager.Instance == null) return;

        nextNotice = now + NoticeInterval;
        var names = new List<string>();
        foreach (var info in GameData.Instance.AllPlayers)
        {
            if (info == null || info.Disconnected) continue;
            var player = info.Object;
            if (player == null || !Members.ContainsKey(player.OwnerId) || Round.Confirmed(player.OwnerId)) continue;
            names.Add((info.PlayerName ?? info.PlayerId.ToString()).Replace('<', '＜').Replace('>', '＞'));
        }
        HudManager.Instance.Notifier.AddDisconnectMessage(
            ModTranslation.GetString("LobbyOptionSyncWaiting", string.Join(" / ", names)));
    }

    [CustomRPC(onlyOtherPlayer: true, HostOnly = true)]
    public static void RpcCheckLobbyOptions(uint revision)
    {
        var client = AmongUsClient.Instance;
        if (!Active(client) || client.AmHost || PlayerControl.LocalPlayer == null) return;
        RpcReportLobbyOptions(client.ClientId, revision, Fingerprint(true));
    }

    [CustomRPC(onlyOtherPlayer: true)]
    public static void RpcReportLobbyOptions(int owner, uint revision, uint actual)
    {
        var client = AmongUsClient.Instance;
        if (Active(client) && client.AmHost && Members.ContainsKey(owner))
            Round.Reply(owner, revision, actual);
    }

    // Stable across languages and process-specific hash seeds. Only include fields sent by full sync.
    private static uint Fingerprint(bool remote)
    {
        uint hash = 2166136261;
        void Add(int value) => hash = unchecked((hash ^ (uint)value) * 16777619u);
        void AddList(List<RoleId> roles)
        {
            if (roles.Count == 1) Add((int)roles[0]);
            else if (roles.Count > 1)
                foreach (var role in roles.OrderBy(id => id)) Add((int)role);
            Add(-1);
        }
        foreach (var option in CustomOptionManager.OptionsByIndex)
        {
            Add(option.IndexId);
            Add(option.GetCurrentSelection(remote));
        }
        foreach (var role in RoleOptionManager.RoleOptions.OrderBy(o => o.RoleId))
        {
            Add((int)role.RoleId);
            Add(role.NumberOfCrews);
            Add(role.Percentage);
        }
        foreach (var mod in RoleOptionManager.ModifierRoleOptions.OrderBy(o => o.ModifierRoleId))
        {
            Add((int)mod.ModifierRoleId);
            Add(mod.NumberOfCrews);
            Add(mod.Percentage);
            Add(mod.MaxImpostors);
            Add(mod.ImpostorChance);
            Add(mod.MaxNeutrals);
            Add(mod.NeutralChance);
            Add(mod.MaxCrewmates);
            Add(mod.CrewmateChance);
            AddList(mod.AssignFilterList);
        }
        foreach (var ghost in RoleOptionManager.GhostRoleOptions.OrderBy(o => o.RoleId))
        {
            Add((int)ghost.RoleId);
            Add(ghost.NumberOfCrews);
            Add(ghost.Percentage);
        }
        foreach (var group in RoleOptionManager.ExclusivitySettings)
        {
            Add(group.MaxAssign);
            AddList(group.Roles);
        }
        foreach (var category in CustomOptionManager.OptionCategories.Where(c => c.HasModifierAssignFilter)
                     .OrderBy(c => c.Name, StringComparer.Ordinal))
            AddList(category.ModifierAssignFilter);
        return hash;
    }
}
