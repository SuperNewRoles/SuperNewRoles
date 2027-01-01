using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using SuperNewRoles.CustomOptions;
using SuperNewRoles.Events;
using SuperNewRoles.Events.PCEvents;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Ability;
using SuperNewRoles.Roles.Ability.CustomButton;
using UnityEngine;

namespace SuperNewRoles.Roles.Impostor;

class Revenant : GhostRoleBase<Revenant>
{
    public override GhostRoleId Role { get; } = GhostRoleId.Revenant;
    public override Color32 RoleColor { get; } = Palette.ImpostorRed;
    public override List<Func<AbilityBase>> Abilities { get; } = [
        () => new RevenantAbility(
        new(
            RequiredTasks: Necromancer.RevenantRequiredTasks,
            HauntDuration: Necromancer.RevenantHauntDuration,
            HauntVision: Necromancer.RevenantHauntVision,
            CannotReportWhileHaunted: Necromancer.RevenantCannotReportWhileHaunted
        )),
    ];

    public override QuoteMod QuoteMod { get; } = QuoteMod.SuperNewRoles;
    public override short IntroNum { get; } = 1;

    public override AssignedTeamType AssignedTeam { get; } = AssignedTeamType.Impostor;
    public override WinnerTeamType WinnerTeam { get; } = WinnerTeamType.Impostor;
    public override TeamTag TeamTag { get; } = TeamTag.Impostor;
    public override RoleTag[] RoleTags { get; } = [RoleTag.GhostRole];
    public override RoleId[] RelatedRoleIds => [RoleId.Necromancer];
    public override bool HiddenOption => true;
}

public record RevenantAbilityData(int RequiredTasks, int HauntDuration, float HauntVision, bool CannotReportWhileHaunted);
class RevenantAbility : TargetCustomButtonBase
{
    internal ExPlayerControl.AmnesiacRoleState OriginalInheritance { get; set; }

    public RevenantAbilityData Data { get; }
    private List<(ExPlayerControl player, Arrow arrow)> Arrows { get; } = [];

    public override Color32 OutlineColor => Palette.ImpostorRed;

    public override bool OnlyCrewmates => true;

    public override float DefaultTimer => 0f;

    public override string buttonText => ModTranslation.GetString("RevenantHauntButtonText");

    public override Sprite Sprite => AssetManager.GetAsset<Sprite>("RevenantButton.png");

    protected override KeyType keytype => KeyType.Ability1;

    public override ShowTextType showTextType => ShowTextType.ShowWithCount;

    private byte checkcount;

    private CustomTaskAbility customTaskAbility;
    private TaskOptionData taskOptionData;
    private bool waitingForTaskReset;


    public List<(float time, ExPlayerControl player)> HauntedPlayers { get; } = [];
    public bool AmHaunted { get; private set; } = false;

    public override bool CheckHasButton()
        => Player == ExPlayerControl.LocalPlayer && PlayerControl.LocalPlayer.Data.IsDead;

    public override Func<ExPlayerControl, bool> IsTargetable => (player) => !player.IsImpostor();

    public Dictionary<ExPlayerControl, GameObject> NecromancerHitodamas = [];

    private CustomHauntToAbility customHauntToAbility;

    public RevenantAbility(RevenantAbilityData data)
    {
        Data = data;
        taskOptionData = new TaskOptionData(100, 100, 100);
    }
    public override void AttachToAlls()
    {
        base.AttachToAlls();

        customTaskAbility = new CustomTaskAbility(
            isTaskTrigger: () => true,
            countsForCrewWin: () => false,
            requiredTaskCount: () => Data.RequiredTasks,
            taskOptions: () => taskOptionData,
            priority: AbilityPriority.GhostRole
        );
        customHauntToAbility = new CustomHauntToAbility(() => HauntedPlayers?.FirstOrDefault().player);
        Player.AttachAbility(customTaskAbility, new AbilityParentAbility(this));
        Player.AttachAbility(customHauntToAbility, new AbilityParentAbility(this));
        Player.AttachAbility(new DisibleHauntAbility(() => Player.GhostRole == GhostRoleId.Revenant), new AbilityParentAbility(this));

        if (Player.AmOwner)
            ReassignTasks();

        SubscribeWithAbility(ShipStatusLightEvent.Instance, OnShipStatusLight);
        SubscribeWithAbility(TaskCompleteEvent.Instance, OnTaskComplete);
        SubscribeWithAbility(EmergencyCheckEvent.Instance, OnEmergencyCheck);
        SubscribeWithAbility(HudUpdateEvent.Instance, OnHudManagerUpdate);
        SubscribeWithAbility(WrapUpEvent.Instance, OnWrapUp);
        NecromancerHitodamas = new();
    }
    public override void DetachToAlls()
    {
        base.DetachToAlls();
        HauntedPlayers.Clear();
        AmHaunted = false;
        foreach (var hitodama in NecromancerHitodamas.Values)
        {
            if (hitodama != null)
                GameObject.Destroy(hitodama);
        }
        NecromancerHitodamas.Clear();
    }
    public override void AttachToLocalPlayer()
    {
        base.AttachToLocalPlayer();
        Arrows.Clear();
        RecheckArrows();
        UpdateArrows();
        SubscribeWithAbility(FixedUpdateEvent.Instance, FixedUpdate);
        waitingForTaskReset = false;
        Count = 0;
    }
    public override void DetachToLocalPlayer()
    {
        waitingForTaskReset = false;
        base.DetachToLocalPlayer();
        foreach (var arrow in Arrows)
        {
            if (arrow.arrow != null)
            {
                GameObject.Destroy(arrow.arrow.arrow);
            }
        }
        Arrows.Clear();
    }
    private void OnWrapUp(WrapUpEventData data)
    {
        if (!Player.AmOwner) return;
        // ホスト離脱などで完了確認が届かなかった場合は、会議終了時に再配布する。
        CompletePendingTaskReset();
        foreach (var haunted in HauntedPlayers.ToArray())
        {
            RpcSetRevenantStatus(this, haunted.player, false);
        }
    }
    private void OnTaskComplete(TaskCompleteEventData data)
    {
        if (data.player != Player.Player || !CanResetTasks()) return;

        if (Player.AmOwner)
        {
            if (waitingForTaskReset || !Player.IsAllTasksCompleted()) return;
            Count++;
            if (AmongUsClient.Instance.AmHost)
                ReassignTasks();
            else
                waitingForTaskReset = true;
            return;
        }

        // ゲストの完了通知より再配布RPCが先着すると、前の完了が新しい同一IDに反映される。
        // ホストが最後のタスクを処理してから、本人に再配布を許可する。
        if (!AmongUsClient.Instance.AmHost) return;
        var (completed, total) = ModHelpers.TaskCompletedData(Player.Data);
        if (total > 0 && completed == total)
            RpcConfirmRevenantTasks();
    }

    private bool CanResetTasks()
        => Player.GhostRole == GhostRoleId.Revenant && Player.Data != null &&
           Player.Data.IsDead && !Player.Data.Disconnected;

    [CustomRPC(onlyOtherPlayer: true, HostOnly = true)]
    public void RpcConfirmRevenantTasks() => CompletePendingTaskReset();

    private void CompletePendingTaskReset()
    {
        if (!Player.AmOwner || !waitingForTaskReset || !CanResetTasks()) return;
        waitingForTaskReset = false;
        ReassignTasks();
    }
    public void FixedUpdate()
    {
        checkcount++;
        if (checkcount % 20 == 0)
        {
            RecheckArrows();
            checkcount = 0;
        }
        UpdateArrows();
        List<(float time, ExPlayerControl player)> hauntedPlayersFinished = null;
        foreach (var haunted in HauntedPlayers)
        {
            if (haunted.time <= Time.time)
            {
                if (hauntedPlayersFinished == null)
                    hauntedPlayersFinished = new List<(float time, ExPlayerControl player)>();
                hauntedPlayersFinished.Add(haunted);
            }
        }
        if (hauntedPlayersFinished != null)
        {
            foreach (var haunted in hauntedPlayersFinished)
                RpcSetRevenantStatus(this, haunted.player, false);
        }
    }
    private void UpdateArrows()
    {
        if (Arrows.Count <= 0) return;
        foreach (var arrow in Arrows)
        {
            arrow.arrow.Update(arrow.player.transform.position);
        }
    }
    private void RecheckArrows()
    {
        for (int i = Arrows.Count - 1; i >= 0; i--)
        {
            var arrow = Arrows[i];
            if (arrow.arrow != null && arrow.player != null && arrow.player.Role == RoleId.Necromancer)
                continue;

            if (arrow.arrow?.arrow != null)
                GameObject.Destroy(arrow.arrow.arrow);
            Arrows.RemoveAt(i);
        }
        foreach (ExPlayerControl player in ExPlayerControl.ExPlayerControls)
        {
            if (player.Role == RoleId.Necromancer && !Arrows.Any(arrow => arrow.player == player))
                Arrows.Add((player, new Arrow(Necromancer.Instance.RoleColor)));
        }
    }
    private void ReassignTasks()
    {
        Logger.Info("ReassignTasks");
        int vanillaLong = GameOptionsManager.Instance.CurrentGameOptions.GetInt(Int32OptionNames.NumLongTasks);
        int vanillaShort = GameOptionsManager.Instance.CurrentGameOptions.GetInt(Int32OptionNames.NumShortTasks);
        int vanillaCommon = GameOptionsManager.Instance.CurrentGameOptions.GetInt(Int32OptionNames.NumCommonTasks);
        List<string> taskTypeList = [];

        for (int i = 0; i < vanillaCommon; i++)
            taskTypeList.Add("Common");
        for (int i = 0; i < vanillaShort; i++)
            taskTypeList.Add("Short");
        for (int i = 0; i < vanillaLong; i++)
            taskTypeList.Add("Long");

        taskOptionData.Short = taskOptionData.Common = taskOptionData.Long = 0;
        taskTypeList.Shuffle();
        for (int i = 0; i < Data.RequiredTasks; i++)
        {
            if (taskTypeList.Count <= i)
                taskOptionData.Short++;
            else if (taskTypeList[i] == "Common")
                taskOptionData.Common++;
            else if (taskTypeList[i] == "Short")
                taskOptionData.Short++;
            else if (taskTypeList[i] == "Long")
                taskOptionData.Long++;
        }

        customTaskAbility.AssignTasks();
    }

    public override bool CheckIsAvailable()
    {
        return Count > 0 && Target != null;
    }

    public override void OnClick()
    {
        if (Count <= 0) return;
        Logger.Info("Haunt to " + Target.Player.CurrentOutfit.PlayerName);
        Count--;
        RpcSetRevenantStatus(this, Target.Player, true);
    }
    private void OnShipStatusLight(ShipStatusLightEventData data)
    {
        if (data.player?.Object?.AmOwner == false) return;
        if (!AmHaunted) return;
        // 呪われたプレイヤーの光量を減らす
        data.lightRadius = Data.HauntVision;
    }
    private void OnEmergencyCheck(EmergencyCheckEventData data)
    {
        if (!AmHaunted) return;
        if (Data.CannotReportWhileHaunted)
        {
            data.RefEnabledEmergency = false;
            data.RefEmergencyTexts.Add(ModTranslation.GetString("RevenantCannotReportWhileHaunted"));
        }
    }
    [CustomRPC]
    public static void RpcSetRevenantStatus(RevenantAbility ability, ExPlayerControl player, bool isHaunted)
    {
        SetRevenantStatusLocal(ability, player, isHaunted);
    }

    public static void ClearHauntedStatus(ExPlayerControl player)
    {
        if (player == null) return;

        foreach (var revenant in ExPlayerControl.ExPlayerControls)
        {
            foreach (var ability in revenant.GetAbilities<RevenantAbility>())
            {
                SetRevenantStatusLocal(ability, player, false);
            }
        }
    }

    private static void SetRevenantStatusLocal(RevenantAbility ability, ExPlayerControl player, bool isHaunted)
    {
        if (isHaunted)
        {
            if (player.AmOwner)
                ability.AmHaunted = true;
            ability.HauntedPlayers.RemoveAll(haunted => haunted.player == player);
            ability.HauntedPlayers.Add((Time.time + ability.Data.HauntDuration, player));
            if (ExPlayerControl.LocalPlayer.Role == RoleId.Necromancer || ExPlayerControl.LocalPlayer.GhostRole == GhostRoleId.Revenant)
            {
                if (ability.NecromancerHitodamas.TryGetValue(player, out var existingHitodama))
                    GameObject.Destroy(existingHitodama);

                ability.NecromancerHitodamas[player] = GameObject.Instantiate(AssetManager.GetAsset<GameObject>("NecromancerHitodama"));
                ability.NecromancerHitodamas[player].transform.SetParent(player.transform);
                ability.NecromancerHitodamas[player].transform.localPosition = new(0, 0.6f, -0.0001f);
                ability.NecromancerHitodamas[player].transform.localScale = Vector3.one * 0.8f;
            }
        }
        else
        {
            if (player.AmOwner)
                ability.AmHaunted = false;
            ability.HauntedPlayers.RemoveAll(haunted => haunted.player == player);
            if (ability.NecromancerHitodamas.ContainsKey(player) && (ExPlayerControl.LocalPlayer.Role == RoleId.Necromancer || ExPlayerControl.LocalPlayer.GhostRole == GhostRoleId.Revenant))
            {
                GameObject.Destroy(ability.NecromancerHitodamas[player]);
                ability.NecromancerHitodamas.Remove(player);
            }
        }
    }
    private void OnHudManagerUpdate()
    {
        if (AmHaunted && Data.CannotReportWhileHaunted)
            HudManager.Instance.ReportButton.SetDisabled();
    }
}
