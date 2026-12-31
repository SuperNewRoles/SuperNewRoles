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
    public bool HasReply(int id) => replies.ContainsKey(id);
    public bool Confirmed(int id) => replies.TryGetValue(id, out var match) && match;
    public bool BlocksStart(int id, HashSet<int> warningOnly) =>
        !warningOnly.Contains(id) && replies.TryGetValue(id, out var match) && !match;

    public bool NeedsResend(HashSet<int> warningOnly)
    {
        foreach (int id in replies.Keys)
            if (BlocksStart(id, warningOnly)) return true;
        return false;
    }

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

    // 再送だけでは不一致は解消しない。旧世代の応答を無効にし、再確認まで不一致を保持する。
    public void Retry()
    {
        Revision = unchecked(Revision + 1);
    }

    public void Forget(int id) => replies.Remove(id);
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
    private static readonly HashSet<int> WarningOnly = new();
    private static float nextCheck, nextProbe, nextResend, nextWarning, nextMismatchNotice;
    private static float? waitingSince;
    private static bool countdown;

    internal static void Reset()
    {
        Members.Clear();
        Current.Clear();
        WarningOnly.Clear();
        countdown = false;
        Round.Begin(0);
        waitingSince = null;
        nextCheck = nextProbe = nextResend = nextWarning = nextMismatchNotice = 0;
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
        CollectMembers(client.NetworkMode);
        if (Current.Count == 0)
        {
            if (Members.Count != 0) Reset();
            return false;
        }

        // 役職設定の遅延送信前に照合すると、正常なゲストも不一致と判定してしまう。
        if (RoleOptionManager.HasPendingSync) return starting;

        RefreshRound(Fingerprint(false));
        bool blocked = Round.NeedsResend(WarningOnly);
        ResendIfNeeded(now, blocked);

        // 再確認で未応答になっても開始は許可する。明示的な不一致は再送後も保持する。
        if (beginCountdown && !blocked) Round.Begin(Round.Expected);
        if (beginCountdown || now >= nextProbe)
            SendProbe(now, !blocked && Members.Keys.All(Round.HasReply) ? ConfirmedInterval : RetryInterval);
        if (Members.Keys.All(Round.Confirmed)) waitingSince = null;
        else NotifyIfWaiting(now, starting, blocked);
        return blocked;
    }

    private static bool TryGetOwner(NetworkedPlayerInfo info, PlayerControl player, out int id, out bool reported)
    {
        reported = SyncVersion.VersionData.ReportedClientByPlayer.TryGetValue(info.PlayerId, out id);
        if (player == null) return reported;
        reported = reported && id == player.OwnerId;
        id = player.OwnerId;
        return true;
    }

    private static void CollectMembers(NetworkModes mode)
    {
        Current.Clear();
        WarningOnly.Clear();
        byte localId = PlayerControl.LocalPlayer.PlayerId;
        foreach (var info in GameData.Instance.AllPlayers)
        {
            if (info == null || info.Disconnected || info.PlayerId == localId) continue;
            var player = info.Object;
            if (!TryGetOwner(info, player, out int id, out bool reported)) continue;
            // ローカルではSNRのバージョンを報告した参加者だけが確認対象。
            if (mode == NetworkModes.LocalGame && !reported) continue;
            // CanHostStartGame と同じく、DLL ハッシュだけが異なる場合は警告に留める。
            // 異なる設定項目による不一致は再送しても解消できない。
            if (reported && SyncVersion.VersionData.IsError.TryGetValue(info.PlayerId, out var error)
                && error == SyncErrorType.HashMismatch)
                WarningOnly.Add(id);
            // 生成待ちだけで開始を止めず、同一参加者の既知の不一致も消さない。
            Current[id] = player != null ? player.NetId : Members.GetValueOrDefault(id);
        }
    }

    private static void RefreshRound(uint expected)
    {
        if (expected == Round.Expected && Current.Count == Members.Count &&
            Current.All(pair => Members.TryGetValue(pair.Key, out uint netId) && netId == pair.Value))
            return;

        if (expected != Round.Expected)
            Round.Begin(expected);
        else
        {
            // 他の参加者の入退室で、残っている参加者の不一致を解除しない。
            foreach (var pair in Members)
                if (!Current.TryGetValue(pair.Key, out uint netId) || netId != pair.Value)
                    Round.Forget(pair.Key);
            Round.Retry();
        }
        Members.Clear();
        foreach (var pair in Current) Members.Add(pair.Key, pair.Value);
        waitingSince = null;
        nextProbe = 0;
    }

    private static void ResendIfNeeded(float now, bool blocked)
    {
        // 入室時の一括送信を待ち、明示的な不一致だけを再送対象にする。
        if (CustomOptionManager.AmongUsClientOnPlayerJoinedPatch.IsSyncPending)
            nextResend = Math.Max(nextResend, now + JoinSyncGrace);
        if (!blocked || now < nextResend) return;

        nextResend = now + ResendInterval;
        Round.Retry();
        CustomOptionManager.SyncAllSettings();
        nextProbe = 0;
    }

    private static void SendProbe(float now, float interval)
    {
        nextProbe = now + interval;
        RpcCheckLobbyOptions(Round.Revision);
    }

    private static void NotifyIfWaiting(float now, bool starting, bool blocked)
    {
        waitingSince ??= now;
        if (!starting && now - waitingSince.Value < NoticeInterval) return;
        if (now < (blocked ? nextMismatchNotice : nextWarning) || HudManager.Instance == null) return;

        var names = new List<string>();
        foreach (var info in GameData.Instance.AllPlayers)
        {
            if (info == null || info.Disconnected) continue;
            if (!TryGetOwner(info, info.Object, out int id, out _)) continue;
            if (!Members.ContainsKey(id) || Round.Confirmed(id)) continue;
            if (blocked && !Round.BlocksStart(id, WarningOnly)) continue;
            names.Add((info.PlayerName ?? info.PlayerId.ToString()).Replace('<', '＜').Replace('>', '＞'));
        }
        if (names.Count == 0) return;
        if (blocked) nextMismatchNotice = now + NoticeInterval;
        else nextWarning = now + NoticeInterval;
        HudManager.Instance.Notifier.AddDisconnectMessage(
            ModTranslation.GetString(blocked ? "LobbyOptionSyncWaiting" : "LobbyOptionSyncWarning", string.Join(" / ", names)));
    }

    [CustomRPC(onlyOtherPlayer: true, HostOnly = true)]
    public static void RpcCheckLobbyOptions(uint revision)
    {
        var client = AmongUsClient.Instance;
        if (!Active(client) || client.AmHost || PlayerControl.LocalPlayer == null) return;
        RpcReportLobbyOptions(revision, Fingerprint(true));
    }

    [CustomRPC(onlyOtherPlayer: true)]
    public static void RpcReportLobbyOptions(uint revision, uint actual)
    {
        var client = AmongUsClient.Instance;
        if (Active(client) && client.AmHost && CustomRPCManager.ReceivedOwnerId is int owner && Members.ContainsKey(owner))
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
