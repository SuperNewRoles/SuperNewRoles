using System;
using System.Collections.Generic;
using System.Linq;
using SuperNewRoles.Roles;
using PlayerRoleInfo = SuperNewRoles.Patches.AdditionalTempData.PlayerRoleInfo;

namespace SuperNewRoles.Patches;

internal static class ResultRoles
{
    internal static PlayerRoleInfo FindWinnerRole(
        IReadOnlyList<PlayerRoleInfo> roles, int? playerId, string playerName)
    {
        if (playerId.HasValue)
            return roles.FirstOrDefault(role => role.PlayerId == playerId.Value);

        // 勝者IDを取得できない場合も、同名の別人の役職を表示しない。
        PlayerRoleInfo match = null;
        foreach (var role in roles)
        {
            if (role.PlayerName != playerName) continue;
            if (match != null) return null;
            match = role;
        }
        return match;
    }

    internal static string BuildFinalRoleText(PlayerRoleInfo roleInfo)
    {
        string text = RoleLabel(roleInfo.RoleId);
        if (roleInfo.GhostRoleId != GhostRoleId.None)
            text = $"{GhostRoleLabel(roleInfo.GhostRoleId)} ({text})";
        return ApplyModifierMarks(text, roleInfo.modifierMarks);
    }

    internal static string BuildRoleHistoryText(PlayerRoleInfo roleInfo)
    {
        var history = roleInfo.RoleHistory;
        string roleChain = history is { Count: > 0 }
            ? string.Join(" → ", history.Select(RoleLabel))
            : RoleLabel(roleInfo.RoleId);
        roleChain += FormatGhostHistory(roleInfo.GhostRoleHistory, roleInfo.GhostRoleId, GhostRoleLabel);
        return ApplyModifierMarks(roleChain, roleInfo.modifierMarks);
    }

    private static string ApplyModifierMarks(string text, List<string> marks)
    {
        if (marks == null || marks.Count == 0) return text;
        text += " ";
        foreach (var mark in marks)
            text = mark.Replace("{0}", text);
        return text;
    }

    private static string RoleLabel(RoleId id)
        => CustomRoleManager.TryGetRoleById(id, out var role)
            ? ModHelpers.CsWithTranslation(role.RoleColor, id.ToString())
            : id.ToString();

    private static string GhostRoleLabel(GhostRoleId id)
        => CustomRoleManager.TryGetGhostRoleById(id, out var role)
            ? ModHelpers.CsWithTranslation(role.RoleColor, id.ToString())
            : id.ToString();

    internal static string FormatGhostHistory(IReadOnlyList<GhostRoleId> history, GhostRoleId current,
        Func<GhostRoleId, string> label)
    {
        // 切断時など履歴が空なら、保存されている最終役職を使う。
        if (history == null || history.Count == 0)
            return current == GhostRoleId.None ? "" : $" [{label(current)}]";
        if (history.All(id => id == GhostRoleId.None)) return "";

        // 解除は履歴に残し、通常の未割り当てとは区別する。
        var parts = history.Select(id => id == GhostRoleId.None ? "−" : label(id));
        return $" [{string.Join(" → ", parts)}]";
    }
}
