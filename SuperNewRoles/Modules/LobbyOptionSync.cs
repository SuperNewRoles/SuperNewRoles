using System;
using System.Collections.Generic;
using System.Linq;
using InnerNet;
using SuperNewRoles.Mode;
using SuperNewRoles.Patches;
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
    private static readonly LobbyOptionRound Round = new();
    private static Dictionary<int, uint> members = new();
    private static float nextCheck, nextProbe, nextResend, nextNotice;
    private static float? waitingSince;
    private static bool countdown;

    internal static void Reset()
    {
        members.Clear();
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
        Check(beginCountdown: beginCountdown);
    }

    // Recompute on every start path, including the last frame of the countdown.
    internal static bool Check(bool starting = false, bool beginCountdown = false)
    {
        var client = AmongUsClient.Instance;
        float now = Time.realtimeSinceStartup;
        if (!starting && !beginCountdown && now < nextCheck) return false;
        nextCheck = now + 1f;
        if (!Active(client) || !client.AmHost || ModeManager.IsMode(ModeId.BattleRoyal))
        {
            if (members.Count != 0) Reset();
            return false;
        }
        if (GameData.Instance == null || PlayerControl.LocalPlayer == null) return starting;

        var current = new Dictionary<int, uint>();
        var names = new Dictionary<int, string>();
        foreach (var info in GameData.Instance.AllPlayers)
        {
            if (info == null || info.Disconnected || info.PlayerId == PlayerControl.LocalPlayer.PlayerId) continue;
            var player = info.Object;
            if (player == null)
            {
                if (starting && client.NetworkMode == NetworkModes.OnlineGame) return true;
                continue;
            }
            // Local games can include vanilla clients and dummies without SNR RPCs.
            if (client.NetworkMode == NetworkModes.LocalGame &&
                (!SyncVersion.VersionData.ReportedClientByPlayer.TryGetValue(info.PlayerId, out int owner) ||
                 owner != player.OwnerId)) continue;
            current[player.OwnerId] = player.NetId;
            names[player.OwnerId] = info.PlayerName ?? info.PlayerId.ToString();
        }
        if (current.Count == 0)
        {
            if (members.Count != 0) Reset();
            return false;
        }

        uint expected = Fingerprint(false);
        if (expected != Round.Expected || current.Count != members.Count ||
            current.Any(pair => !members.TryGetValue(pair.Key, out uint netId) || netId != pair.Value))
        {
            members = current;
            Round.Begin(expected);
            waitingSince = null;
            nextProbe = 0;
        }

        // Coalesce negative replies. Silence alone only warrants another small probe.
        if (CustomOptionManager.AmongUsClientOnPlayerJoinedPatch.IsSyncPending)
            nextResend = Math.Max(nextResend, now + 3f);
        if (Round.NeedsResend && now >= nextResend)
        {
            nextResend = now + 5f;
            Round.Begin(expected);
            CustomOptionManager.RpcSyncOptionsAll();
            RoleOptionManager.RpcSyncRoleOptionsAll();
            nextProbe = 0;
        }
        var pending = current.Keys.Where(id => !Round.Confirmed(id)).ToArray();
        // Recheck during the countdown so a stale lobby acknowledgment cannot carry
        // through to the final start after a delayed settings packet.
        if (pending.Length == 0 && beginCountdown)
        {
            Round.Begin(expected);
            nextProbe = now + 2f;
            waitingSince = now;
            RpcCheckLobbyOptions(Round.Revision);
            return false;
        }
        if (now >= nextProbe)
        {
            nextProbe = now + (pending.Length == 0 ? 10f : 2f);
            RpcCheckLobbyOptions(Round.Revision);
        }
        if (pending.Length == 0)
        {
            waitingSince = null;
            return false;
        }
        waitingSince ??= now;
        if ((starting || now - waitingSince.Value >= 10f) && now >= nextNotice && HudManager.Instance != null)
        {
            nextNotice = now + 10f;
            string players = string.Join(" / ", pending.Select(id => names[id].Replace('<', '＜').Replace('>', '＞')));
            HudManager.Instance.Notifier.AddDisconnectMessage(string.Format(ModTranslation.GetString("LobbyOptionSyncWaiting"), players));
        }
        return true;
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
        if (Active(client) && client.AmHost && members.ContainsKey(owner))
            Round.Reply(owner, revision, actual);
    }

    // Stable across languages and process-specific hash seeds. Only include fields sent by full sync.
    private static uint Fingerprint(bool remote)
    {
        uint hash = 2166136261;
        void Add(int value) => hash = unchecked((hash ^ (uint)value) * 16777619u);
        void AddList(IEnumerable<int> values)
        {
            foreach (int value in values.OrderBy(v => v)) Add(value);
            Add(-1);
        }
        foreach (var option in CustomOptionManager.CustomOptions.OrderBy(o => o.IndexId))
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
            AddList(mod.AssignFilterList.Select(id => (int)id));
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
            AddList(group.Roles.Select(id => (int)id));
        }
        foreach (var category in CustomOptionManager.OptionCategories.Where(c => c.HasModifierAssignFilter)
                     .OrderBy(c => c.Name, StringComparer.Ordinal))
            AddList(category.ModifierAssignFilter.Select(id => (int)id));
        return hash;
    }
}
