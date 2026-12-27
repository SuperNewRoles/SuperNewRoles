using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.CustomOptions.Categories;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.CrewMate;
using SuperNewRoles.Roles.Impostor;
using SuperNewRoles.Roles.Neutral;
using SuperNewRoles.Roles.Modifiers;
using UnityEngine;

namespace SuperNewRoles.Modules;

public static class NameText
{
    public static void Initialize(ExPlayerControl player)
    {
        var playerInfoText = player.PlayerInfoText;
        if (playerInfoText == null)
        {
            var nameText = player.Player.cosmetics.nameText;
            if (nameText == null)
            {
                Logger.Error($"nameText is null: {player.Player.name}");
            }
            playerInfoText = UnityEngine.Object.Instantiate(nameText, nameText.transform.parent);
            playerInfoText.fontSize *= 0.75f;
            playerInfoText.gameObject.name = "Info";
            player.PlayerInfoText = playerInfoText;
        }

        playerInfoText.transform.localPosition = player.Player.cosmetics.nameText.transform.localPosition + Vector3.up * 0.2f;

        var meetingInfo = player.MeetingInfoText;
        if (MeetingHud.Instance != null && player.VoteArea != null)
        {
            if (meetingInfo == null)
            {
                meetingInfo = Object.Instantiate(player.VoteArea.NameText, player.VoteArea.NameText.transform.parent);
                meetingInfo.transform.localPosition += Vector3.down * 0.1f;
                meetingInfo.fontSize = 1.5f;
                meetingInfo.gameObject.name = "Info";
                player.MeetingInfoText = meetingInfo;
            }
            if (meetingInfo != null)
            {
                var playerName = player.VoteArea.NameText;
                playerName.transform.localPosition = new Vector3(0.3384f, 0.0311f + 0.0683f, -0.1f);
            }
        }
    }
    private static bool ShouldShowVanillaRole(ExPlayerControl player)
    {
        return player?.Data?.Role != null
            && !player.Data.Role.IsSimpleRole
            && player.Role is RoleId.Crewmate or RoleId.Impostor;
    }
    private static Color GetFallbackRoleInfoColor(ExPlayerControl player)
    {
        return player?.Data?.Role?.TeamColor ?? Color.white;
    }
    private static string GetFallbackRoleInfoText(ExPlayerControl player)
    {
        return player?.Data?.Role?.NiceName ?? string.Empty;
    }
    internal static string GetVanillaRoleDisplayName(RoleTypes roleType, string niceName)
    {
        return roleType switch
        {
            RoleTypes.CrewmateGhost => ModTranslation.GetString(nameof(RoleId.Crewmate)),
            RoleTypes.ImpostorGhost => ModTranslation.GetString(nameof(RoleId.Impostor)),
            _ => niceName,
        };
    }
    private static Color GetRoleInfoColor(ExPlayerControl player)
    {
        if (ShouldShowVanillaRole(player))
            return player.Data.Role.TeamColor;
        return player?.roleBase?.RoleColor ?? GetFallbackRoleInfoColor(player);
    }
    private static string GetRoleInfoText(ExPlayerControl player)
    {
        if (ShouldShowVanillaRole(player))
            return ModHelpers.Cs(player.Data.Role.TeamColor, GetVanillaRoleDisplayName(player.Data.Role.Role, player.Data.Role.NiceName));
        return player?.roleBase != null
            ? ModHelpers.CsWithTranslation(player.roleBase.RoleColor, player.roleBase.Role.ToString())
            : ModHelpers.Cs(GetFallbackRoleInfoColor(player), GetFallbackRoleInfoText(player));
    }
    private static void SetPlayerNameColor(ExPlayerControl player, bool isRoleInfoVisible)
    {
        if (player.TryGetAbility<HideMyRoleWhenAliveAbility>(out var hmr) && hmr.IsHide(player).role)
        {
            // 生きている時は役職を自覚できない役の名前色を設定
            var roleColor = player.Data.Role.IsImpostor ? Impostor.Instance.RoleColor : Crewmate.Instance.RoleColor;
            player.Data.Role.NameColor = roleColor;
            SetNameTextColor(player, roleColor);
        }
        else
        { // 通常の役職表示
            if (isRoleInfoVisible)
            {
                Color roleInfoColor = GetRoleInfoColor(player);
                player.Data.Role.NameColor = roleInfoColor;
                SetNameTextColor(player, roleInfoColor, true);
            }
            else if (ExPlayerControl.LocalPlayer.IsImpostor() && player.IsImpostor())
            {
                player.Data.Role.NameColor = Palette.ImpostorRed;
                SetNameTextColor(player, Palette.ImpostorRed, true);
            }
            else
            {
                player.Data.Role.NameColor = Color.white;
                SetNameTextColor(player, Color.white, true);
            }
        }
    }
    private static bool? GetCommsState() => ShipStatus.Instance != null ? ModHelpers.IsComms() : null;

    private static string FormatTaskCount(int completed, int total, bool hideCompleted, string middle = null)
    {
        string progress = hideCompleted ? "?" : completed.ToString();
        return ModHelpers.Cs(Color.yellow, middle == null ? $"({progress}/{total})" : $"({progress}/{middle}/{total})");
    }

    public static void UpdateNameInfo(ExPlayerControl player)
        => RefreshNameInfo(player, GetCommsState() ?? false);

    private static string GetTaskText(ExPlayerControl player, bool commsActive)
    {
        string taskText = "";
        try
        {
            if (player.Role == RoleId.MadJester)
            {
                var (complete, total) = ModHelpers.TaskCompletedData(player.Data);
                if (total > 0)
                {
                    string requiredForFanaticism = SuperNewRoles.Roles.Madmates.MadJester.MadJesterCanKnowImpostors
                        ? System.Math.Min(SuperNewRoles.Roles.Madmates.MadJester.MadJesterKnowImpostorTaskCount, total).ToString()
                        : "—";
                    taskText = FormatTaskCount(complete, total, commsActive, requiredForFanaticism);
                }
            }
            else if (player.IsTaskTriggerRole())
            {
                var (complete, all) = player.GetAllTaskForShowProgress();
                taskText = FormatTaskCount(complete, all, commsActive);
            }
        }
        catch { }
        return taskText;
    }

    private static void RefreshNameInfo(ExPlayerControl player, bool commsActive, bool? playerVisible = null)
    {
        if (player == null || player.Player == null)
            return;
        Initialize(player);
        var viewer = ExPlayerControl.LocalPlayer;
        player.TelepathInfo = viewer.GetAbility<TelepathAbility>()?.GetRoleInfo(player);
        bool viaTelepath = player.TelepathInfo.HasValue;
        string taskText = viaTelepath ? "" : GetTaskText(player, commsActive);
        string roleName = GetRoleInfoText(player);

        // 生存中は秘匿される役職/モディファイアを、相方などの他人向け表示でも漏らさない
        var hideMyRoleAbilities = player.GetAbilities<HideMyRoleWhenAliveAbility>();
        foreach (var hideMyRoleAbility in hideMyRoleAbilities)
            hideMyRoleAbility.DisplayFalseRoleNameWhileAlive(player, ref roleName);

        // 幽霊役職の表示は役職可視性チェックに従う
        var hrg = viewer.GetAbility<HideRoleOnGhostAbility>();
        bool isRoleVisible = viewer.CanSeeRoleOf(player);
        if (!viaTelepath && isRoleVisible && player.GhostRole != GhostRoleId.None && player.GhostRoleBase != null)
            roleName = $"{ModHelpers.CsWithTranslation(player.GhostRoleBase.RoleColor, player.GhostRole.ToString())} ({roleName}) ";
        if (player.ModifierRoleBases.Count > 0 && player.TelepathInfo is not { Modifiers: ModifierRoleId.None })
        {
            roleName += " ";
            foreach (var modifier in player.ModifierRoleBases)
            {
                if (hideMyRoleAbilities.Any(hide => hide.IsModifierHiddenWhileAlive(player, modifier.ModifierRole))) continue;
                roleName = viaTelepath
                    ? roleName + ModHelpers.Cs(modifier.RoleColor, modifier.ModifierSymbol)
                    : modifier.ModifierMark(player).Replace("{0}", roleName);
            }
        }
        string playerInfoText = roleName + taskText;
        player.PlayerInfoText.text = playerInfoText;
        player.TaskCountCommsActive = taskText.Length > 0 ? commsActive : null;
        if (player.MeetingInfoText != null)
            player.MeetingInfoText.text = playerInfoText.Trim();
        player.cosmetics.nameText.text = player.Player.CurrentOutfit.PlayerName;
        if (player.VoteArea != null)
            player.VoteArea.NameText.text = player.Player.Data.DefaultOutfit.PlayerName;

        SetPlayerNameColor(player, isRoleVisible);

        UpdateVisible(player, hrg);
        NameTextUpdateEvent.Invoke(player, isRoleVisible);
        NameTextUpdateVisiableEvent.Invoke(player, playerVisible ?? isRoleVisible);

        // モイラの公開色は役職の可視性にかかわらず、名前欄にだけ適用する。
        if (player.GetAbility<MoiraMeetingAbility>() is { IsPubliclyRevealed: true })
        {
            var color = Moira.Instance.RoleColor;
            player.cosmetics.nameText.color = color;
            if (player.VoteArea != null)
                player.VoteArea.NameText.color = color;
        }
    }
    public static void SetCustomTaskCount(ExPlayerControl player, int completed, int total, bool showOnMeeting = false, bool showCompletedOnComms = false)
    {
        if (showOnMeeting)
            player.TaskCountCommsActive ??= GetCommsState() ?? false;
        bool hideCompleted = showOnMeeting ? player.TaskCountCommsActive == true : !showCompletedOnComms;
        string text = FormatTaskCount(completed, total, hideCompleted);
        if (player.PlayerInfoText != null)
            player.PlayerInfoText.text += text;
        if (player.MeetingInfoText != null && showOnMeeting)
            player.MeetingInfoText.text += text;
    }
    public static void SetNameTextColor(ExPlayerControl player, Color color, bool nonLog = false)
    {
        var viewer = ExPlayerControl.LocalPlayer;
        if (viewer != null && viewer.PlayerId != player.PlayerId && viewer.ShouldHideOtherRolesForGhostRole)
        {
            // 役職固有の表示イベントから色を再適用されても役職色を漏らさない。
            color = viewer.IsImpostor() && player.IsImpostor() ? Palette.ImpostorRed : Color.white;
            player.Data.Role.NameColor = color;
        }
        if (!nonLog)
            Logger.Info($"SetNameTextColor: {player.Data.PlayerName} {color}");
        player.Player.cosmetics.nameText.color = color;
        if (player.VoteArea != null)
            player.VoteArea.NameText.color = color;
    }
    public static void AddNameText(ExPlayerControl player, string text, bool checkContains = false)
    {
        if (checkContains)
        {
            if (player.Player.cosmetics.nameText.text.Contains(text))
                return;
        }
        player.Player.cosmetics.nameText.text += text;
        if (player.VoteArea != null && player.VoteArea.PlayerIcon?.cosmetics?.nameText != null)
            player.VoteArea.NameText.text += text;
    }
    public static void RegisterNameTextUpdateEvent()
    {
        TaskCompleteEvent.Instance.AddListener(new(x => UpdateNameInfo(x.player)));
        MurderEvent.Instance.AddListener(new(x =>
        {
            UpdateNameInfo(x.killer);
            UpdateNameInfo(x.target);
        }));
        DieEvent.Instance.AddListener(x => { if (x.player?.PlayerId == ExPlayerControl.LocalPlayer?.PlayerId) new LateTask(() => UpdateAllNameInfo(), 0.5f, "NameTextUpdateOnLocalDeath"); });
        WrapUpEvent.Instance.AddListener(x => UpdateAllNameInfo());
        MeetingStartEvent.Instance.AddListener(x => UpdateAllNameInfo());
        FixedUpdateEvent.Instance.AddListener(UpdateAllVisible);
    }
    private static void UpdateAllVisible()
    {
        // 通信妨害の種類や同期経路を問わず、個別更新後に即修理された場合も検出する。
        bool? commsState = GetCommsState();
        HideRoleOnGhostAbility hideRoleOnGhostAbility = ExPlayerControl.LocalPlayer.GetAbility<HideRoleOnGhostAbility>();
        var telepath = ExPlayerControl.LocalPlayer.GetAbility<TelepathAbility>();
        foreach (var player in ExPlayerControl.ExPlayerControls)
        {
            bool playerVisible = player?.Player != null && player.Player.Visible;
            if (player?.Player != null && (player.TelepathInfo != telepath?.GetRoleInfo(player) ||
                (commsState.HasValue && player.TaskCountCommsActive.HasValue && player.TaskCountCommsActive != commsState)))
            {
                // RefreshNameInfo 内で可視性の更新と通知も行う。
                RefreshNameInfo(player, commsState ?? false, playerVisible);
                continue;
            }
            UpdateVisible(player, hideRoleOnGhostAbility);
            // CanSeeRoleOf のあと毎フレーム再適用する。KnowOther / PartTimer 等が
            // 役職名表示を上書きするため、Visible 変化時だけだと翌フレームで消える。
            NameTextUpdateVisiableEvent.Invoke(player, playerVisible);
        }
    }
    public static void UpdateVisible(ExPlayerControl player, HideRoleOnGhostAbility localHideRoleOnGhostAbility)
    {
        if (player == null || player.Player == null)
            return;

        bool visiable = player.TelepathInfo.HasValue || ExPlayerControl.LocalPlayer.CanSeeRoleOf(player);
        UpdateVisible(player, visiable);
        if (!visiable && (ExPlayerControl.LocalPlayer.ShouldHideOtherRolesForGhostRole
            || (localHideRoleOnGhostAbility != null && localHideRoleOnGhostAbility.IsHideRole(player))))
        {
            // When role info is not visible, the name color may need to be updated (e.g. to red for fellow impostors).
            SetPlayerNameColor(player, visiable);
        }
    }
    public static void UpdateVisible(ExPlayerControl player, bool visiable)
    {
        if (player == null || player.Player == null)
            return;
        if (!player.Player.Visible)
            visiable = false;
        var viewer = ExPlayerControl.LocalPlayer;
        if (viewer != null && viewer.PlayerId != player.PlayerId && viewer.ShouldHideOtherRolesForGhostRole)
            visiable = false;
        if (visiable && player.PlayerInfoText == null)
            Initialize(player);

        if (player.PlayerInfoText != null && player.PlayerInfoText.gameObject.activeSelf != visiable)
            player.PlayerInfoText.gameObject.SetActive(visiable);
        if (player.MeetingInfoText != null && player.MeetingInfoText.gameObject.activeSelf != visiable)
            player.MeetingInfoText.gameObject.SetActive(visiable);
    }
    public static void UpdateAllNameInfo()
    {
        bool commsActive = GetCommsState() ?? false;
        foreach (var player in ExPlayerControl.ExPlayerControls)
            RefreshNameInfo(player, commsActive);
    }
}
