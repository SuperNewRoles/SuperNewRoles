using AmongUs.GameOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Impostor;

namespace SuperNewRoles.Roles.Ability;

public class AmnesiacAbility : AbilityBase
{
    private ExPlayerControl _reportedPlayer;

    public override void AttachToLocalPlayer()
    {
        SubscribeWithAbility(CalledMeetingEvent.Instance, OnCalledMeeting);
        SubscribeWithAbility(MeetingCloseEvent.Instance, OnMeetingClose);
    }

    private void OnCalledMeeting(CalledMeetingEventData data)
    {
        _reportedPlayer = null;
        if (data.reporter == null || data.reporter.PlayerId != Player.PlayerId || data.target == null) return;
        if (OrpheusMainAbility.WasRitualCorpseReported(data.target.PlayerId)) return;
        _reportedPlayer = ExPlayerControl.ById(data.target.PlayerId);
    }

    public override void DetachToLocalPlayer() => _reportedPlayer = null;

    private void OnMeetingClose(MeetingCloseEventData data)
    {
        var target = _reportedPlayer;
        _reportedPlayer = null;
        if (target?.Player == null || Player.IsDead()) return;
        RpcChangeRole(Player, target);
    }

    [CustomRPC]
    public static void RpcChangeRole(ExPlayerControl amnesiac, ExPlayerControl deadPlayer)
    {
        if (amnesiac?.Player == null || amnesiac.Role != RoleId.Amnesiac || amnesiac.IsDead() ||
            amnesiac.Data.Role == null || deadPlayer?.Player == null || deadPlayer.Data?.Role == null ||
            amnesiac == deadPlayer) return;

        // レヴェナントの現在の役職・能力・タスクは交換せず、忘却者だけを変更する。
        if (deadPlayer.GhostRole == GhostRoleId.Revenant)
        {
            var original = deadPlayer.GetAbility<RevenantAbility>()?.OriginalInheritance;
            if (original == null)
            {
                Logger.Warning($"Amnesiac: missing original role for Revenant {deadPlayer.PlayerId}");
                return;
            }
            original.Apply(amnesiac);
        }
        else
            InheritCurrentRole(amnesiac, deadPlayer);

        new LateTask(NameText.UpdateAllNameInfo, 0.1f, "AmnesiacAbilityUpdateNameInfo");
    }

    private static void InheritCurrentRole(ExPlayerControl amnesiac, ExPlayerControl deadPlayer)
    {
        RoleId targetRoleId = deadPlayer.Role;

        // 忘却者の役職を変更
        var tasks = TaskProgress.Capture(deadPlayer);
        amnesiac.ReverseRole(deadPlayer, isMoiraSwap: false);

        RoleTypes newRole = deadPlayer.Data.Role.Role switch
        {
            RoleTypes.CrewmateGhost => RoleTypes.Crewmate,
            RoleTypes.ImpostorGhost => RoleTypes.Impostor,
            _ => deadPlayer.Data.Role.Role,
        };
        FastDestroyableSingleton<RoleManager>.Instance.SetRole(amnesiac.Player, newRole);

        deadPlayer.SetRole(targetRoleId, recordHistory: false);
        tasks.Restore(amnesiac);
        NameText.UpdateNameInfo(amnesiac);
        NameText.UpdateNameInfo(deadPlayer);
    }
}
