using System;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability.CustomButton;
using SuperNewRoles.Roles.Crewmate;
using UnityEngine;

namespace SuperNewRoles.Roles.Ability;

internal sealed class CollatorAbility : TargetCustomButtonBase
{
    private readonly CollatorSamples samples = new(Collator.CollatorCapacity, Collator.CollatorTotalChecks);
    private CollatorView view;

    public override Color32 OutlineColor => Collator.Instance.RoleColor;
    public override bool OnlyCrewmates => false;
    public override Func<ExPlayerControl, bool> IsTargetable { get; }
    public override float DefaultTimer => Collator.CollatorCooldown;
    public override string buttonText => ModTranslation.GetString("CollatorSampling");
    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("CollatorButtonSampling.png");
    protected override KeyType keytype => KeyType.Ability1;

    public CollatorAbility() => IsTargetable = CanCollect;

    private bool CanCollect(ExPlayerControl target) =>
        target != null && target != Player && target.IsAlive() && samples.CanCollect(target.PlayerId);

    public override bool CheckIsAvailable() => !MeetingHud.Instance && Player.IsAlive() &&
        Player.Player.CanMove && CanCollect(Target);

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        SubscribeWithAbility(MeetingStartEvent.Instance, _ =>
        {
            samples.RecordOwner(MeetingStartEvent.MeetingCount, Player.PlayerId);
            if (!Player.AmOwner || Player.IsDead() || samples.InMeeting) return;
            samples.StartMeeting(Collator.CollatorChecks);
            view.OpenMeeting();
        });
    }

    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        view = new CollatorView(samples, Select);
        SubscribeWithAbility(MeetingCloseEvent.Instance, _ => CloseMeeting());
        SubscribeWithAbility(SetRoleEvent.Instance, e =>
        {
            if (samples.HasSample(e.player.PlayerId)) samples.UpdateTeams(ResolveTeam);
        });
        SubscribeWithAbility(DieEvent.Instance, e =>
        {
            if (e.player == Player.Player) Clear();
            else if (e.player != null) samples.Deselect(e.player.PlayerId);
        });
        SubscribeWithAbility(DisconnectEvent.Instance, e =>
        {
            if (e.disconnectedPlayer != null) samples.Deselect(e.disconnectedPlayer.PlayerId);
        });
    }

    public override void OnClick()
    {
        if (!CheckIsAvailable()) return;
        var outfit = Target.Data.DefaultOutfit;
        var sample = new CollatorSample(Target.PlayerId, outfit.PlayerName, outfit.ColorId)
        {
            Team = Collator.GetTeam(Target)
        };
        if (samples.Add(sample)) view.Refresh(animateLast: true);
    }

    public override void OnUpdate()
    {
        base.OnUpdate();
        if (view == null) return;
        if (Player.IsDead())
        {
            if (samples.InMeeting || samples.Tubes.Count > 0) Clear();
            else view.Hide();
            return;
        }
        // 切断後に対象のデータが消えても直近の判定を使えるようにする。
        samples.UpdateTeams(ResolveTeam);
        view.Update(actionButton != null && actionButton.gameObject.activeInHierarchy);
    }

    private static RoleId? ResolveTeam(byte id)
    {
        var target = ExPlayerControl.ById(id);
        if (target?.Player == null || target.Data == null || target.Data.Disconnected || target.Data.Role == null) return null;
        return Collator.GetTeam(target);
    }

    private void Select(byte id)
    {
        if (!samples.CanCompare || Player.IsDead() || !CollatorView.CanInteract) return;
        samples.UpdateTeams(ResolveTeam);
        var result = samples.Select(id);
        view.Refresh();
        if (result is not { } pair) return;
        RpcSyncCollatorRemaining(Player, MeetingStartEvent.MeetingCount, samples.GameRemaining);
        string key = pair.First.Team == pair.Second.Team ? "CollatorSame" : "CollatorDifferent";
        HudManager.Instance.Chat.AddChat(Player.Player,
            ModTranslation.GetString("CollatorResult", pair.First.Name, pair.Second.Name, ModTranslation.GetString(key)));
    }

    [CustomRPC(onlyOtherPlayer: true, RequireSenderAsFirstArgument = true)]
    public static void RpcSyncCollatorRemaining(ExPlayerControl sender, int meeting, int remaining)
    {
        if (sender == null || meeting != MeetingStartEvent.MeetingCount) return;
        // 交換後に届いた場合も、会議開始時の所有者から元の能力を特定する。
        foreach (var player in ExPlayerControl.ExPlayerControls)
        foreach (var ability in player.GetAbilities<CollatorAbility>())
            if (ability.samples.SyncRemaining(meeting, sender.PlayerId, remaining))
                return;
    }

    private void CloseMeeting()
    {
        if (!samples.InMeeting) return;
        samples.EndMeeting(Collator.CollatorKeepSamples);
        view.CloseMeeting();
    }

    public override void OnMeetingEnds()
    {
        CloseMeeting();
        base.OnMeetingEnds();
    }

    private void Clear()
    {
        samples.EndMeeting(false);
        view?.Dispose();
    }

    public override void DetachToLocalPlayer()
    {
        Clear();
        view = null;
        base.DetachToLocalPlayer();
    }
}
